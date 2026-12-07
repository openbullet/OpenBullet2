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
    /// Legacy persisted value kept only so old settings files still deserialize.
    /// Remote configs are no longer polled in the background (they load on
    /// startup/rescan); running configs are revoked by the OB2RemoteGuard
    /// plugin block instead. This value is ignored.
    /// </summary>
    [System.Obsolete("Background remote sync was removed; this value is ignored.")]
    public bool AutoSyncRemoteConfigs { get; set; } = false;

    /// <summary>
    /// Legacy poll-interval setting, kept for backward compatibility with old
    /// settings files. No background polling exists anymore; ignored.
    /// </summary>
    [System.Obsolete("Background remote sync was removed; this value is ignored.")]
    public int AutoSyncIntervalSeconds { get; set; } = 60;
}
