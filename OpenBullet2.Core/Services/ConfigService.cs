using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Scripting.Utils;
using OpenBullet2.Core.Models.Settings;
using OpenBullet2.Core.Repositories;
using RuriLib.Models.Configs;
using System;
using System.Linq;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using System.IO.Compression;
using RuriLib.Helpers;
using System.IO;
using RuriLib.Functions.Conversion;
using System.Threading;

namespace OpenBullet2.Core.Services;

// TODO: The config service should also be in charge of calling methods of the IConfigRepository
/// <summary>
/// Manages the list of available configs.
/// </summary>
public class ConfigService
{
    private readonly object configsLock = new();
    private int reloadVersion;
    private readonly ILogger<ConfigService> logger;
    private readonly SemaphoreSlim remoteRefreshLock = new(1, 1);
    private CancellationTokenSource? autoSyncCts;
    private Task? autoSyncTask;

    /// <summary>
    /// The list of available configs.
    /// </summary>
    public List<Config> Configs { get; set; } = [];

    /// <summary>
    /// Called when a new config is selected.
    /// </summary>
    public event EventHandler<Config>? OnConfigSelected;

    /// <summary>
    /// Called when all configs from configured remote endpoints are loaded.
    /// </summary>
    public event EventHandler? OnRemotesLoaded;

    private Config selectedConfig = null!;
    private readonly IConfigRepository configRepo;
    private readonly OpenBulletSettingsService openBulletSettingsService;

    public ConfigService(
        IConfigRepository configRepo,
        OpenBulletSettingsService openBulletSettingsService,
        ILogger<ConfigService>? logger = null)
    {
        this.configRepo = configRepo;
        this.openBulletSettingsService = openBulletSettingsService;
        this.logger = logger ?? NullLogger<ConfigService>.Instance;

        // NOTE: the auto-sync loop is NOT started here, since settings may be
        // edited at runtime. Hosts should call SyncAutoSyncWithSettings()
        // after startup and whenever remote settings change; the loop also
        // re-reads the settings every iteration, so toggling works live.
    }

    /// <summary>
    /// Starts or stops the background auto-sync loop so it matches the current
    /// <see cref="RemoteSettings.AutoSyncRemoteConfigs"/> setting. Safe to call
    /// multiple times (e.g. on startup and after settings are saved).
    /// </summary>
    public void SyncAutoSyncWithSettings()
    {
        var enabled = openBulletSettingsService.Settings.RemoteSettings.AutoSyncRemoteConfigs;

        lock (configsLock)
        {
            if (enabled && autoSyncCts is null)
            {
                autoSyncCts = new CancellationTokenSource();
                var token = autoSyncCts.Token;
                autoSyncTask = Task.Run(() => AutoSyncLoopAsync(token), token);
                logger.LogDebug("Remote config auto-sync started");
            }
            else if (!enabled && autoSyncCts is not null)
            {
                autoSyncCts.Cancel();
                autoSyncCts.Dispose();
                autoSyncCts = null;
                autoSyncTask = null;
                logger.LogDebug("Remote config auto-sync stopped");
            }
        }
    }

    private async Task AutoSyncLoopAsync(CancellationToken cancellationToken)
    {
        // PeriodicTimer re-reads the interval every iteration so runtime
        // changes apply without restarting the loop.
        while (!cancellationToken.IsCancellationRequested)
        {
            var settings = openBulletSettingsService.Settings.RemoteSettings;
            var interval = TimeSpan.FromSeconds(Math.Max(10, settings.AutoSyncIntervalSeconds));

            try
            {
                await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (cancellationToken.IsCancellationRequested
                || !openBulletSettingsService.Settings.RemoteSettings.AutoSyncRemoteConfigs)
            {
                break;
            }

            try
            {
                await RefreshRemotesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                // Never let a failed poll kill the loop (endpoint down, etc.).
                // Individual endpoint failures are already logged by the fetcher.
                logger.LogWarning(ex, "Remote config auto-sync iteration failed");
            }
        }
    }

    /// <summary>
    /// Re-fetches configs from all remote endpoints and atomically replaces the
    /// remote portion of <see cref="Configs"/> (local configs and the currently
    /// selected config are preserved, unless the selected config was remote and
    /// no longer exists remotely, in which case the selection is cleared).
    /// Used by the auto-sync loop; also safe to call manually at any time.
    /// </summary>
    public async Task RefreshRemotesAsync(CancellationToken cancellationToken = default)
    {
        // Serialize refreshes so a manual rescan and an auto-sync tick cannot race.
        if (!await remoteRefreshLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            logger.LogDebug("Remote config refresh skipped: another refresh is in progress");
            return;
        }

        try
        {
            var remoteConfigs = await FetchRemoteConfigsAsync(cancellationToken).ConfigureAwait(false);

            bool selectionCleared;
            lock (configsLock)
            {
                var localConfigs = Configs.Where(c => !c.IsRemote).ToList();
                Configs = [.. localConfigs, .. remoteConfigs];

                selectionCleared = selectedConfig is not null
                    && selectedConfig.IsRemote
                    && !remoteConfigs.Any(c => c.Id == selectedConfig.Id);

                if (selectionCleared)
                {
                    selectedConfig = null!;
                }
            }

            if (selectionCleared)
            {
                OnConfigSelected?.Invoke(this, null!);
            }

            logger.LogDebug("Refreshed {RemoteConfigCount} remote config(s)", remoteConfigs.Count);
            OnRemotesLoaded?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            remoteRefreshLock.Release();
        }
    }

    /// <summary>
    /// The currently selected config.
    /// </summary>
    public Config SelectedConfig
    {
        get => selectedConfig;
        set
        {
            selectedConfig = value;
            OnConfigSelected?.Invoke(this, selectedConfig);
        }
    }

    /// <summary>
    /// Reloads all configs from the <see cref="IConfigRepository"/> and remote endpoints.
    /// </summary>
    public async Task ReloadConfigsAsync()
        => await ReloadConfigsAsync(CancellationToken.None);

    /// <summary>
    /// Reloads all configs from the <see cref="IConfigRepository"/> and remote endpoints.
    /// </summary>
    public async Task ReloadConfigsAsync(CancellationToken cancellationToken)
    {
        var currentReloadVersion = Interlocked.Increment(ref reloadVersion);
        logger.LogDebug("Reloading configs using reload version {ReloadVersion}", currentReloadVersion);

        // Load from the main repository
        var localConfigs = (await configRepo.GetAllAsync()).ToList();

        if (!TryPublishLocalConfigs(localConfigs, currentReloadVersion))
        {
            return;
        }

        // Load from remotes (fire and forget)
        _ = LoadFromRemotesAsync(currentReloadVersion, cancellationToken);
    }

    private async Task LoadFromRemotesAsync(int currentReloadVersion, CancellationToken cancellationToken)
    {
        var remoteConfigs = await FetchRemoteConfigsAsync(cancellationToken).ConfigureAwait(false);

        if (!TryPublishRemoteConfigs(remoteConfigs, currentReloadVersion))
        {
            return;
        }

        logger.LogDebug("Loaded {RemoteConfigCount} remote config(s) for reload version {ReloadVersion}",
            remoteConfigs.Count, currentReloadVersion);
        OnRemotesLoaded?.Invoke(this, EventArgs.Empty);
    }

    private async Task<List<Config>> FetchRemoteConfigsAsync(CancellationToken cancellationToken)
    {
        List<Config> remoteConfigs = [];

        var func = new Func<RemoteConfigsEndpoint, Task>(async endpoint =>
        {
            try
            {
                // Get the file
                using HttpClient client = new();
                client.DefaultRequestHeaders.Add("Api-Key", endpoint.ApiKey);
                using var response = await client.GetAsync(endpoint.Url, cancellationToken);

                if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    throw new UnauthorizedAccessException();
                }

                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    throw new FileNotFoundException();
                }

                var fileStream = await response.Content.ReadAsStreamAsync(cancellationToken);

                // Unpack the archive in memory
                await using ZipArchive archive = new(fileStream, ZipArchiveMode.Read);
                foreach (var entry in archive.Entries)
                {
                    if (!entry.Name.EndsWith(".opk"))
                    {
                        continue;
                    }

                    try
                    {
                        await using var entryStream = await entry.OpenAsync(cancellationToken);
                        var config = await ConfigPacker.UnpackAsync(entryStream);

                        // Calculate the hash of the metadata of the remote config to use as id.
                        // This is done to have a consistent id through successive pulls of configs
                        // from remotes, so that jobs can reference the id and retrieve the correct one
                        config.Id = HexConverter.ToHexString(config.Metadata.GetUniqueHash());
                        config.IsRemote = true;

                        // If a config with the same hash is not already present (e.g. same exact config
                        // from another source) add it to the list
                        if (!remoteConfigs.Any(c => c.Id == config.Id))
                        {
                            remoteConfigs.Add(config);
                        }
                    }
                    catch (Exception ex)
                    {
                        logger.LogDebug(ex, "Skipped invalid remote config entry {EntryName} from endpoint {EndpointUrl}",
                            entry.Name, endpoint.Url);
                    }
                }

            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to pull configs from remote endpoint {EndpointUrl}", endpoint.Url);
            }
        });

        var tasks = openBulletSettingsService.Settings.RemoteSettings.ConfigsEndpoints
            .Select(endpoint => func.Invoke(endpoint));

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return remoteConfigs;
    }

    private bool TryPublishLocalConfigs(List<Config> localConfigs, int currentReloadVersion)
    {
        lock (configsLock)
        {
            if (!IsLatestReload(currentReloadVersion))
            {
                return false;
            }

            Configs = localConfigs;
            selectedConfig = null!;
        }

        logger.LogDebug("Published {LocalConfigCount} local config(s) for reload version {ReloadVersion}",
            localConfigs.Count, currentReloadVersion);
        OnConfigSelected?.Invoke(this, selectedConfig);
        return true;
    }

    private bool TryPublishRemoteConfigs(List<Config> remoteConfigs, int currentReloadVersion)
    {
        lock (configsLock)
        {
            if (!IsLatestReload(currentReloadVersion))
            {
                return false;
            }

            var existingIds = Configs.Select(c => c.Id).ToHashSet();
            foreach (var config in remoteConfigs)
            {
                if (existingIds.Add(config.Id))
                {
                    Configs.Add(config);
                }
            }
        }

        return true;
    }

    private bool IsLatestReload(int currentReloadVersion)
        => Volatile.Read(ref reloadVersion) == currentReloadVersion;

    /// <summary>
    /// Saves a config through the configured repository.
    /// </summary>
    public Task SaveAsync(Config config)
        => configRepo.SaveAsync(config);

    /// <summary>
    /// Saves the currently selected config.
    /// </summary>
    public Task SaveSelectedConfigAsync()
    {
        if (selectedConfig is null)
        {
            throw new InvalidOperationException("No config selected");
        }

        return configRepo.SaveAsync(selectedConfig);
    }
}
