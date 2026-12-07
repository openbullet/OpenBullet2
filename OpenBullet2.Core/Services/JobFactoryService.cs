using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenBullet2.Core.Helpers;
using OpenBullet2.Core.Models.Hits;
using OpenBullet2.Core.Models.Jobs;
using OpenBullet2.Core.Models.Proxies;
using RuriLib.Logging;
using RuriLib.Models.Bots;
using RuriLib.Models.Jobs;
using RuriLib.Models.Proxies;
using RuriLib.Providers.RandomNumbers;
using RuriLib.Providers.UserAgents;
using RuriLib.Services;
using System;
using System.Linq;

namespace OpenBullet2.Core.Services;

/// <summary>
/// Factory that creates a <see cref="Job"/> from <see cref="JobOptions"/>.
/// </summary>
public class JobFactoryService
{
    private readonly ConfigService _configService;
    private readonly RuriLibSettingsService _settingsService;
    private readonly HitStorageService _hitStorage;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ProxyCheckOutputFactory _proxyCheckOutputFactory;
    private readonly ProxyReloadService _proxyReloadService;
    private readonly IRandomUAProvider _randomUaProvider;
    private readonly IRNGProvider _rngProvider;
    private readonly IJobLogger _logger;
    private readonly PluginRepository _pluginRepo;

    /// <summary>
    /// The maximum amount of bots that a job can use.
    /// </summary>
    public int BotLimit { get; init; } = 200;

    public JobFactoryService(ConfigService configService, RuriLibSettingsService settingsService, PluginRepository pluginRepo,
        HitStorageService hitStorage, IServiceScopeFactory scopeFactory, ProxyCheckOutputFactory proxyCheckOutputFactory,
        ProxyReloadService proxyReloadService, IRandomUAProvider randomUaProvider, IRNGProvider rngProvider, IJobLogger logger,
        IConfiguration config)
    {
        _configService = configService;
        _settingsService = settingsService;
        _pluginRepo = pluginRepo;
        _hitStorage = hitStorage;
        _scopeFactory = scopeFactory;
        _proxyCheckOutputFactory = proxyCheckOutputFactory;
        _proxyReloadService = proxyReloadService;
        _randomUaProvider = randomUaProvider;
        _rngProvider = rngProvider;
        _logger = logger;

        var botLimit = config.GetSection("Resources")["BotLimit"];

        if (botLimit is not null)
        {
            BotLimit = int.Parse(botLimit);
        }
    }

    /// <summary>
    /// Creates a <see cref="Job"/> with the provided <paramref name="id"/> and <paramref name="ownerId"/>
    /// from <see cref="JobOptions"/>.
    /// </summary>
    /// <param name="id">The ID of the newly created job, must be unique</param>
    /// <param name="ownerId">The ID of the user who owns the job. 0 for admin</param>
    /// <param name="options">The options to create the job from</param>
    public Job FromOptions(int id, int ownerId, JobOptions options, JobLastRunOutcome lastRunOutcome = JobLastRunOutcome.None)
    {
        Job job = options switch
        {
            MultiRunJobOptions x => MakeMultiRunJob(x),
            ProxyCheckJobOptions x => MakeProxyCheckJob(x),
            _ => throw new NotImplementedException()
        };

        job.Id = id;
        job.OwnerId = ownerId;

        if (lastRunOutcome != JobLastRunOutcome.None)
        {
            job.RestoreLastRunOutcome(lastRunOutcome);
        }

        return job;
    }

    private MultiRunJob MakeMultiRunJob(MultiRunJobOptions options)
    {
        using var scope = _scopeFactory.CreateScope();
        var proxySourceFactory = scope.ServiceProvider.GetRequiredService<ProxySourceFactoryService>();
        var dataPoolFactory = scope.ServiceProvider.GetRequiredService<DataPoolFactoryService>();
        var config = _configService.Configs.FirstOrDefault(c => c.Id == options.ConfigId);

        var hitOutputsFactory = new HitOutputFactory(_hitStorage);

        var job = new MultiRunJob(_settingsService, _pluginRepo, _logger)
        {
            Config = config,
            CreationTime = DateTime.Now,
            ProxyMode = options.ProxyMode,
            ShuffleProxies = options.ShuffleProxies,
            NoValidProxyBehaviour = options.NoValidProxyBehaviour,
            NeverBanProxies = options.NeverBanProxies,
            NeverMarkProxiesAsBad = options.NeverMarkProxiesAsBad,
            MarkAsToCheckOnAbort = options.MarkAsToCheckOnAbort,
            ProxyBanTime = TimeSpan.FromSeconds(options.ProxyBanTimeSeconds),
            ConcurrentProxyMode = options.ConcurrentProxyMode,
            PeriodicReloadInterval = TimeSpan.FromSeconds(options.PeriodicReloadIntervalSeconds),
            CacheHits = options.CacheHits,
            StartCondition = options.StartCondition,
            Name = options.Name,
            // BotLimit here is the GLOBAL ceiling; MultiRunJob.EffectiveBotLimit
            // further caps it at the config's SuggestedBots, and the Bots setter
            // clamps options.Bots into [1, EffectiveBotLimit]. Setting Bots
            // after Config (assigned above) guarantees the clamp sees the cap.
            BotLimit = BotLimit,
            Bots = options.Bots,
            CurrentBotDatas = new BotData[BotLimit],
            Skip = options.Skip,
            HitOutputs = options.HitOutputs.Select(o => hitOutputsFactory.FromOptions(o)).ToList(),
            CustomInputsAnswers = CustomInputAnswerHelper.FilterAnswers(config, options.CustomInputsAnswers),
            ProxySources = options.ProxySources.Select(s => proxySourceFactory.FromOptions(s).Result).ToList(),
            Providers = new(_settingsService)
            {
                RandomUA = _settingsService.RuriLibSettings.GeneralSettings.UseCustomUserAgentsList
                    ? new DefaultRandomUAProvider(_settingsService)
                    : _randomUaProvider,
                RNG = _rngProvider
            },
            DataPool = dataPoolFactory.FromOptionsAsync(options.DataPool).Result
        };

        return job;
    }

    private ProxyCheckJob MakeProxyCheckJob(ProxyCheckJobOptions options)
    {
        var job = new ProxyCheckJob(_settingsService, _pluginRepo, _logger)
        {
            StartCondition = options.StartCondition,
            Bots = options.Bots,
            Name = options.Name,
            BotLimit = BotLimit,
            CheckOnlyUntested = options.CheckOnlyUntested,
            Url = options.Target.Url,
            SuccessKey = options.Target.SuccessKey,
            Timeout = TimeSpan.FromMilliseconds(options.TimeoutMilliseconds),
            UseProxyJudge = options.UseProxyJudge,
            ProxyJudge = new AzenvProxyJudge(),
            GeoProvider = new DBIPProxyGeolocationProvider("dbip-country-lite.mmdb")
        };

        job.Proxies = _proxyReloadService.ReloadAsync(options.GroupId, job.OwnerId).Result;

        // Update the stats
        var proxies = options.CheckOnlyUntested
            ? job.Proxies.Where(p => p.WorkingStatus == ProxyWorkingStatus.Untested)
            : job.Proxies;

        var proxiesList = proxies.ToList();
        job.Total = proxiesList.Count;
        job.Tested = proxiesList.Count(p => p.WorkingStatus != ProxyWorkingStatus.Untested);
        job.Working = proxiesList.Count(p => p.WorkingStatus == ProxyWorkingStatus.Working);
        job.NotWorking = proxiesList.Count(p => p.WorkingStatus == ProxyWorkingStatus.NotWorking);
        job.ProxyOutput = _proxyCheckOutputFactory.FromOptions(new DatabaseProxyCheckOutputOptions());

        return job;
    }
}
