using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using OpenBullet2.Core.Services;
using OpenBullet2.Web.Dtos.Settings;
using OpenBullet2.Web.Interfaces;
using OpenBullet2.Web.Utils;
using RuriLib.Models.Settings;
using RuriLib.Services;

namespace OpenBullet2.Web.Mcp;

/// <summary>
/// MCP tools related to OpenBullet 2 and RuriLib settings.
/// </summary>
[McpServerToolType]
public sealed class SettingsMcpTools
{
    /// <summary>
    /// Gets the current OpenBullet 2 settings.
    /// </summary>
    [McpServerTool(Name = "get_settings"),
     Description("Gets the current OpenBullet 2 settings as a JSON object.")]
    public string GetSettings(
        OpenBulletSettingsService settingsService,
        IObjectMapper mapper)
    {
        var dto = mapper.Map<OpenBulletSettingsDto>(settingsService.Settings);

        return JsonSerializer.Serialize(dto, McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Updates the OpenBullet 2 settings.
    /// </summary>
    [McpServerTool(Name = "update_settings"),
     Description("Updates the OpenBullet 2 settings and saves them to disk. Requires McpSettings.AllowSettingsWrite.")]
    public async Task<string> UpdateSettings(
        OpenBulletSettingsDto settings,
        OpenBulletSettingsService settingsService,
        IObjectMapper mapper)
    {
        McpPermissionHelper.EnsureSettingsWriteAllowed(settingsService);

        WebMappingMethods.ApplyOpenBulletSettings(settings, settingsService.Settings, mapper);
        await settingsService.SaveAsync();

        var updated = mapper.Map<OpenBulletSettingsDto>(settingsService.Settings);
        return JsonSerializer.Serialize(updated, McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Gets the current RuriLib settings.
    /// </summary>
    [McpServerTool(Name = "get_rurilib_settings"),
     Description("Gets the current RuriLib settings as a JSON object.")]
    public string GetRuriLibSettings(RuriLibSettingsService settingsService)
        => JsonSerializer.Serialize(settingsService.RuriLibSettings, McpPermissionHelper.JsonSerializerOptions);

    /// <summary>
    /// Updates the RuriLib settings.
    /// </summary>
    [McpServerTool(Name = "update_rurilib_settings"),
     Description("Updates the RuriLib settings and saves them to disk. Requires McpSettings.AllowSettingsWrite.")]
    public async Task<string> UpdateRuriLibSettings(
        GlobalSettings settings,
        RuriLibSettingsService settingsService,
        OpenBulletSettingsService obSettingsService,
        IObjectMapper mapper)
    {
        McpPermissionHelper.EnsureSettingsWriteAllowed(obSettingsService);

        WebMappingMethods.ApplyRuriLibSettings(settings, settingsService.RuriLibSettings, mapper);
        await settingsService.Save();

        return JsonSerializer.Serialize(settingsService.RuriLibSettings, McpPermissionHelper.JsonSerializerOptions);
    }
}
