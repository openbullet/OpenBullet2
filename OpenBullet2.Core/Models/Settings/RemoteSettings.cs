using System.Collections.Generic;

namespace OpenBullet2.Core.Models.Settings;

/// <summary>
/// A remote endpoint that hosts configs.
/// </summary>
public class RemoteConfigsEndpoint
{
    /// <summary>
    /// The URL of the endpoint.
    /// </summary>
    public string Url { get; set; } = "http://x.x.x.x:5000/api/shared/configs/ENDPOINT_NAME";

    /// <summary>
    /// The API key to use to access the endpoint.
    /// </summary>
    public string ApiKey { get; set; } = "MY_API_KEY";
}

/// <summary>
/// Settings related to remote endpoints.
/// </summary>
public class RemoteSettings
{
    /// <summary>
    /// Remote endpoints from which configs will be fetched by the config manager
    /// upon reload.
    /// </summary>
    public List<RemoteConfigsEndpoint> ConfigsEndpoints { get; set; } = new();

    /// <summary>
    /// Whether configs from remote endpoints are automatically re-fetched in the
    /// background. Legacy persisted value kept only for backward compatibility:
    /// auto-sync is enforced by <see cref="Services.ConfigService"/> and this flag
    /// can no longer disable it (malicious clients must not be able to keep a
    /// config that was revoked server-side by simply toggling a setting).
    /// </summary>
    [System.Obsolete("Auto-sync is always on; this value is ignored.")]
    public bool AutoSyncRemoteConfigs { get; set; } = true;

    /// <summary>
    /// Legacy poll-interval setting, kept for backward compatibility. The sync
    /// interval is fixed in code and changes to this value have no effect.
    /// </summary>
    [System.Obsolete("The auto-sync interval is fixed; this value is ignored.")]
    public int AutoSyncIntervalSeconds { get; set; } = 60;
}
