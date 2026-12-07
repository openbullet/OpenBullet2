using System.ComponentModel;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenBullet2.Core.Repositories;
using OpenBullet2.Core.Services;
using OpenBullet2.Web.Dtos.Hit;
using OpenBullet2.Web.Interfaces;

namespace OpenBullet2.Web.Mcp;

/// <summary>
/// MCP tools for inspecting and managing hits.
/// </summary>
[McpServerToolType]
public sealed class HitMcpTools
{
    /// <summary>
    /// Lists hits with optional filtering and pagination.
    /// </summary>
    [McpServerTool(Name = "list_hits"),
     Description("Lists hits from the database with optional configName, type, searchTerm filters and pagination.")]
    public async Task<string> ListHits(
        IHitRepository hitRepo,
        IObjectMapper mapper,
        string? configName = null,
        string? type = null,
        string? searchTerm = null,
        int pageNumber = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        pageNumber = Math.Max(1, pageNumber);
        pageSize = Math.Clamp(pageSize, 1, 500);

        var query = hitRepo.GetAll().AsQueryable();

        if (!string.IsNullOrWhiteSpace(configName))
        {
            query = query.Where(h => h.ConfigName == configName);
        }

        if (!string.IsNullOrWhiteSpace(type))
        {
            query = query.Where(h => h.Type == type);
        }

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            query = query.Where(h =>
                h.Data.Contains(searchTerm) ||
                h.CapturedData.Contains(searchTerm));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(h => h.Date)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var result = new
        {
            totalCount,
            pageNumber,
            pageSize,
            items = mapper.Map<IEnumerable<HitDto>>(items)
        };

        return JsonSerializer.Serialize(result, McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Deletes a single hit by ID.
    /// </summary>
    [McpServerTool(Name = "delete_hit"),
     Description("Deletes a hit by ID. Requires McpSettings.AllowDataModification.")]
    public async Task<string> DeleteHit(
        int hitId,
        OpenBulletSettingsService settingsService,
        IHitRepository hitRepo,
        CancellationToken cancellationToken)
    {
        McpPermissionHelper.EnsureDataModificationAllowed(settingsService);

        var entity = await hitRepo.GetAsync(hitId, cancellationToken)
            ?? throw new McpException($"Hit {hitId} was not found.");

        await hitRepo.DeleteAsync(entity, cancellationToken);

        return JsonSerializer.Serialize(
            new { deleted = true, hitId },
            McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Purges all hits from the database.
    /// </summary>
    [McpServerTool(Name = "purge_hits"),
     Description("Purges all hits from the database. Requires McpSettings.AllowDataModification.")]
    public async Task<string> PurgeHits(
        OpenBulletSettingsService settingsService,
        IHitRepository hitRepo,
        CancellationToken cancellationToken)
    {
        McpPermissionHelper.EnsureDataModificationAllowed(settingsService);

        var count = await hitRepo.GetAll().LongCountAsync(cancellationToken);
        await hitRepo.PurgeAsync();

        return JsonSerializer.Serialize(
            new { purged = true, deletedCount = count },
            McpPermissionHelper.JsonSerializerOptions);
    }
}
