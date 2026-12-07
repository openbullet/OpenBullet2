using System.ComponentModel;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenBullet2.Core.Entities;
using OpenBullet2.Core.Repositories;
using OpenBullet2.Core.Services;
using OpenBullet2.Web.Dtos.Wordlist;
using OpenBullet2.Web.Interfaces;

namespace OpenBullet2.Web.Mcp;

/// <summary>
/// MCP tools for managing wordlists.
/// </summary>
[McpServerToolType]
public sealed class WordlistMcpTools
{
    /// <summary>
    /// Lists all wordlists.
    /// </summary>
    [McpServerTool(Name = "list_wordlists"),
     Description("Lists all wordlists registered in OpenBullet 2.")]
    public async Task<string> ListWordlists(
        IWordlistRepository wordlistRepo,
        IObjectMapper mapper,
        CancellationToken cancellationToken)
    {
        var entities = await wordlistRepo.GetAll()
            .Include(w => w.Owner)
            .ToListAsync(cancellationToken);

        var dtos = mapper.Map<IEnumerable<WordlistDto>>(entities);
        return JsonSerializer.Serialize(dtos, McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Gets a preview of the first lines of a wordlist.
    /// </summary>
    [McpServerTool(Name = "get_wordlist_preview"),
     Description("Gets the first N lines and file size of a wordlist by ID.")]
    public async Task<string> GetWordlistPreview(
        int wordlistId,
        IWordlistRepository wordlistRepo,
        int lineCount = 10,
        CancellationToken cancellationToken = default)
    {
        var entity = await wordlistRepo.GetAsync(wordlistId, cancellationToken)
            ?? throw new McpException($"Wordlist {wordlistId} was not found.");

        if (string.IsNullOrEmpty(entity.FileName) || !File.Exists(entity.FileName))
        {
            throw new McpException($"Wordlist file not found on disk: {entity.FileName}");
        }

        var lines = File.ReadLines(entity.FileName).Take(Math.Clamp(lineCount, 1, 200)).ToArray();
        var size = new FileInfo(entity.FileName).Length;

        return JsonSerializer.Serialize(
            new WordlistPreviewDto { FirstLines = lines, SizeInBytes = size },
            McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Registers a wordlist from an existing file path on the local machine.
    /// </summary>
    [McpServerTool(Name = "create_wordlist"),
     Description("Registers a wordlist from a local file path. Requires McpSettings.AllowDataModification.")]
    public async Task<string> CreateWordlist(
        string name,
        string filePath,
        string wordlistType,
        OpenBulletSettingsService settingsService,
        IWordlistRepository wordlistRepo,
        IObjectMapper mapper,
        string purpose = "",
        CancellationToken cancellationToken = default)
    {
        McpPermissionHelper.EnsureDataModificationAllowed(settingsService);

        if (!File.Exists(filePath))
        {
            throw new McpException($"File not found: {filePath}");
        }

        var lineCount = File.ReadLines(filePath).Count();
        var entity = new WordlistEntity
        {
            Name = name,
            FileName = filePath,
            Type = wordlistType,
            Purpose = purpose,
            Total = lineCount
        };

        await wordlistRepo.AddAsync(entity, cancellationToken);

        var dto = mapper.Map<WordlistDto>(entity);
        return JsonSerializer.Serialize(dto, McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Deletes a wordlist by ID.
    /// </summary>
    [McpServerTool(Name = "delete_wordlist"),
     Description("Deletes a wordlist by ID (optionally deleting the file on disk). Requires McpSettings.AllowDataModification.")]
    public async Task<string> DeleteWordlist(
        int wordlistId,
        OpenBulletSettingsService settingsService,
        IWordlistRepository wordlistRepo,
        bool deleteFile = false,
        CancellationToken cancellationToken = default)
    {
        McpPermissionHelper.EnsureDataModificationAllowed(settingsService);

        var entity = await wordlistRepo.GetAsync(wordlistId, cancellationToken)
            ?? throw new McpException($"Wordlist {wordlistId} was not found.");

        await wordlistRepo.DeleteAsync(entity, deleteFile, cancellationToken);

        return JsonSerializer.Serialize(
            new { deleted = true, wordlistId, deleteFile },
            McpPermissionHelper.JsonSerializerOptions);
    }
}
