using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenBullet2.Core.Services;
using RuriLib.Services;

namespace OpenBullet2.Web.Mcp;

/// <summary>
/// MCP tools for inspecting and managing loaded plugins.
/// </summary>
[McpServerToolType]
public sealed class PluginMcpTools
{
    /// <summary>
    /// Lists all active plugins.
    /// </summary>
    [McpServerTool(Name = "list_plugins"),
     Description("Lists all active plugins loaded in OpenBullet 2.")]
    public string ListPlugins(PluginRepository pluginRepository)
    {
        var plugins = pluginRepository.GetPluginNames()
            .Select(name => new { name })
            .ToList();

        return JsonSerializer.Serialize(plugins, McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Marks a plugin for deletion on next server restart.
    /// </summary>
    [McpServerTool(Name = "delete_plugin"),
     Description("Marks a plugin for deletion upon next server restart. Requires McpSettings.AllowDataModification.")]
    public string DeletePlugin(
        string name,
        OpenBulletSettingsService settingsService,
        PluginRepository pluginRepository)
    {
        McpPermissionHelper.EnsureDataModificationAllowed(settingsService);

        if (!pluginRepository.GetPluginNames().Contains(name))
        {
            throw new McpException($"Plugin '{name}' was not found.");
        }

        pluginRepository.DeletePlugin(name);

        return JsonSerializer.Serialize(
            new { markedForDeletion = true, name },
            McpPermissionHelper.JsonSerializerOptions);
    }
}
