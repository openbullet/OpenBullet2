using System.Net;
using OpenBullet2.Core.Services;
using OpenBullet2.Web.Exceptions;
using OpenBullet2.Web.Extensions;
using OpenBullet2.Web.Models.Identity;

namespace OpenBullet2.Web.Middleware;

internal class McpAuthorizationMiddleware
{
    private readonly RequestDelegate _next;
    private readonly OpenBulletSettingsService _obSettingsService;

    public McpAuthorizationMiddleware(RequestDelegate next, OpenBulletSettingsService obSettingsService)
    {
        _next = next;
        _obSettingsService = obSettingsService;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/mcp", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        var mcpSettings = _obSettingsService.Settings.McpSettings;

        if (!mcpSettings.Enabled)
        {
            throw new ForbiddenException(
                ErrorCode.McpDisabled, "The MCP server is disabled in settings");
        }

        var remoteIp = context.Connection.RemoteIpAddress;
        var isLocal = remoteIp is null || IPAddress.IsLoopback(remoteIp);

        if (mcpSettings.LocalhostOnly && !isLocal)
        {
            throw new ForbiddenException(
                ErrorCode.McpLocalhostOnly, "The MCP server is restricted to localhost connections");
        }

        if (!_obSettingsService.Settings.SecuritySettings.RequireAdminLogin)
        {
            await _next(context);
            return;
        }

        if (mcpSettings.AllowLocalhostWithoutAuth && isLocal)
        {
            await _next(context);
            return;
        }

        var apiUser = context.GetApiUser();
        if (apiUser.Role is not UserRole.Admin)
        {
            throw new ForbiddenException(
                ErrorCode.NotAdmin, "You must be an admin user to access the MCP server");
        }

        await _next(context);
    }
}
