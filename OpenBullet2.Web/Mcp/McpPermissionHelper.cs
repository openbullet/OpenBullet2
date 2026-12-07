using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol;
using OpenBullet2.Core.Services;

namespace OpenBullet2.Web.Mcp;

internal static class McpPermissionHelper
{
    public static readonly JsonSerializerOptions JsonSerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static void EnsureJobControlAllowed(OpenBulletSettingsService settingsService)
    {
        if (!settingsService.Settings.McpSettings.AllowJobControl)
        {
            throw new McpException("Job control via MCP is disabled in settings (McpSettings.AllowJobControl).");
        }
    }

    public static void EnsureDataModificationAllowed(OpenBulletSettingsService settingsService)
    {
        if (!settingsService.Settings.McpSettings.AllowDataModification)
        {
            throw new McpException("Data modification via MCP is disabled in settings (McpSettings.AllowDataModification).");
        }
    }

    public static void EnsureSettingsWriteAllowed(OpenBulletSettingsService settingsService)
    {
        if (!settingsService.Settings.McpSettings.AllowSettingsWrite)
        {
            throw new McpException("Settings modification via MCP is disabled in settings (McpSettings.AllowSettingsWrite).");
        }
    }
}
