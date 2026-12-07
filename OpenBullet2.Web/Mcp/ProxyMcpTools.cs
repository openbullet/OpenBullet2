using System.ComponentModel;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenBullet2.Core.Entities;
using OpenBullet2.Core.Repositories;
using OpenBullet2.Core.Services;
using OpenBullet2.Web.Dtos.Proxy;
using OpenBullet2.Web.Dtos.ProxyGroup;
using OpenBullet2.Web.Interfaces;
using RuriLib.Models.Proxies;

namespace OpenBullet2.Web.Mcp;

/// <summary>
/// MCP tools for managing proxy groups and proxies.
/// </summary>
[McpServerToolType]
public sealed class ProxyMcpTools
{
    /// <summary>
    /// Lists all proxy groups.
    /// </summary>
    [McpServerTool(Name = "list_proxy_groups"),
     Description("Lists all proxy groups in OpenBullet 2.")]
    public async Task<string> ListProxyGroups(
        IProxyGroupRepository proxyGroupRepo,
        IObjectMapper mapper,
        CancellationToken cancellationToken)
    {
        var entities = await proxyGroupRepo.GetAll()
            .Include(g => g.Owner)
            .ToListAsync(cancellationToken);

        var dtos = mapper.Map<IEnumerable<ProxyGroupDto>>(entities);
        return JsonSerializer.Serialize(dtos, McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Creates a new proxy group.
    /// </summary>
    [McpServerTool(Name = "create_proxy_group"),
     Description("Creates a new proxy group. Requires McpSettings.AllowDataModification.")]
    public async Task<string> CreateProxyGroup(
        string name,
        OpenBulletSettingsService settingsService,
        IProxyGroupRepository proxyGroupRepo,
        IObjectMapper mapper,
        CancellationToken cancellationToken)
    {
        McpPermissionHelper.EnsureDataModificationAllowed(settingsService);

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new McpException("Proxy group name cannot be empty.");
        }

        var entity = new ProxyGroupEntity { Name = name.Trim() };
        await proxyGroupRepo.AddAsync(entity, cancellationToken);

        var dto = mapper.Map<ProxyGroupDto>(entity);
        return JsonSerializer.Serialize(dto, McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Deletes a proxy group and its proxies.
    /// </summary>
    [McpServerTool(Name = "delete_proxy_group"),
     Description("Deletes a proxy group by ID along with all its proxies. Requires McpSettings.AllowDataModification.")]
    public async Task<string> DeleteProxyGroup(
        int proxyGroupId,
        OpenBulletSettingsService settingsService,
        IProxyGroupRepository proxyGroupRepo,
        IProxyRepository proxyRepo,
        CancellationToken cancellationToken)
    {
        McpPermissionHelper.EnsureDataModificationAllowed(settingsService);

        var entity = await proxyGroupRepo.GetAsync(proxyGroupId, cancellationToken)
            ?? throw new McpException($"Proxy group {proxyGroupId} was not found.");

        var proxies = await proxyRepo.GetAll()
            .Where(p => p.Group != null && p.Group.Id == proxyGroupId)
            .ToListAsync(cancellationToken);

        await proxyRepo.DeleteAsync(proxies, cancellationToken);
        await proxyGroupRepo.DeleteAsync(entity, cancellationToken);

        return JsonSerializer.Serialize(
            new { deleted = true, proxyGroupId, deletedProxies = proxies.Count },
            McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Lists proxies with optional filtering by group ID and status.
    /// </summary>
    [McpServerTool(Name = "list_proxies"),
     Description("Lists proxies with optional groupId and status filters, paginated.")]
    public async Task<string> ListProxies(
        IProxyRepository proxyRepo,
        IObjectMapper mapper,
        int? proxyGroupId = null,
        ProxyWorkingStatus? status = null,
        int pageNumber = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        pageNumber = Math.Max(1, pageNumber);
        pageSize = Math.Clamp(pageSize, 1, 500);

        var query = proxyRepo.GetAll().Include(p => p.Group).AsQueryable();

        if (proxyGroupId.HasValue)
        {
            query = query.Where(p => p.Group != null && p.Group.Id == proxyGroupId.Value);
        }

        if (status.HasValue)
        {
            query = query.Where(p => p.Status == status.Value);
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderBy(p => p.Id)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var result = new
        {
            totalCount,
            pageNumber,
            pageSize,
            items = mapper.Map<IEnumerable<ProxyDto>>(items)
        };

        return JsonSerializer.Serialize(result, McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Adds proxies to a proxy group from a newline-separated list.
    /// </summary>
    [McpServerTool(Name = "add_proxies"),
     Description("Adds proxies to a proxy group from lines (e.g. host:port or type://host:port). Requires McpSettings.AllowDataModification.")]
    public async Task<string> AddProxies(
        int proxyGroupId,
        string[] proxies,
        OpenBulletSettingsService settingsService,
        IProxyGroupRepository proxyGroupRepo,
        IProxyRepository proxyRepo,
        ProxyType defaultType = ProxyType.Http,
        string defaultUsername = "",
        string defaultPassword = "",
        CancellationToken cancellationToken = default)
    {
        McpPermissionHelper.EnsureDataModificationAllowed(settingsService);

        var groupEntity = await proxyGroupRepo.GetAsync(proxyGroupId, cancellationToken)
            ?? throw new McpException($"Proxy group {proxyGroupId} was not found.");

        var entities = new List<ProxyEntity>();

        foreach (var line in proxies)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (!Proxy.TryParse(line.Trim(), out var parsed, defaultType, defaultUsername, defaultPassword) || parsed is null)
            {
                continue;
            }

            entities.Add(new ProxyEntity
            {
                Host = parsed.Host,
                Port = parsed.Port,
                Type = parsed.Type,
                Username = parsed.Username,
                Password = parsed.Password,
                Group = groupEntity,
                Status = ProxyWorkingStatus.Untested
            });
        }

        await proxyRepo.AddAsync(entities, cancellationToken);
        var duplicatesCount = await proxyRepo.RemoveDuplicatesAsync(proxyGroupId);

        return JsonSerializer.Serialize(
            new { addedCount = entities.Count - duplicatesCount, duplicatesRemoved = duplicatesCount },
            McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Deletes proxies matching a group ID and optional status.
    /// </summary>
    [McpServerTool(Name = "delete_proxies"),
     Description("Deletes proxies in a proxy group (optionally filtered by working status). Requires McpSettings.AllowDataModification.")]
    public async Task<string> DeleteProxies(
        int proxyGroupId,
        OpenBulletSettingsService settingsService,
        IProxyRepository proxyRepo,
        ProxyWorkingStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        McpPermissionHelper.EnsureDataModificationAllowed(settingsService);

        var query = proxyRepo.GetAll()
            .Where(p => p.Group != null && p.Group.Id == proxyGroupId);

        if (status.HasValue)
        {
            query = query.Where(p => p.Status == status.Value);
        }

        var entities = await query.ToListAsync(cancellationToken);
        await proxyRepo.DeleteAsync(entities, cancellationToken);

        return JsonSerializer.Serialize(
            new { deletedCount = entities.Count },
            McpPermissionHelper.JsonSerializerOptions);
    }
}
