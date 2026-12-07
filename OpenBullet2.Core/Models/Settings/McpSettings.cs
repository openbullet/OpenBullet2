namespace OpenBullet2.Core.Models.Settings;

/// <summary>
/// Settings related to the built-in MCP (Model Context Protocol) server.
/// </summary>
public class McpSettings
{
    /// <summary>
    /// Whether the MCP server endpoint (<c>/mcp</c>) is enabled.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Whether to restrict MCP server access to local loopback connections only.
    /// </summary>
    public bool LocalhostOnly { get; set; } = true;

    /// <summary>
    /// Whether to allow local loopback MCP clients to connect without admin authentication
    /// even when <see cref="SecuritySettings.RequireAdminLogin"/> is enabled.
    /// </summary>
    public bool AllowLocalhostWithoutAuth { get; set; } = false;

    /// <summary>
    /// Whether MCP tools are allowed to control jobs (create, start, pause, resume, stop, abort, delete).
    /// </summary>
    public bool AllowJobControl { get; set; } = true;

    /// <summary>
    /// Whether MCP tools are allowed to modify data (configs, proxies, wordlists, hits, plugins).
    /// </summary>
    public bool AllowDataModification { get; set; } = true;

    /// <summary>
    /// Whether MCP tools are allowed to update OpenBullet 2 and RuriLib settings.
    /// </summary>
    public bool AllowSettingsWrite { get; set; } = true;
}
