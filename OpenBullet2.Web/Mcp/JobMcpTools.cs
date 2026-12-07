using System.ComponentModel;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using OpenBullet2.Core.Entities;
using OpenBullet2.Core.Models.Jobs;
using OpenBullet2.Core.Repositories;
using OpenBullet2.Core.Services;
using OpenBullet2.Web.Dtos.Job;
using OpenBullet2.Web.Dtos.Job.MultiRun;
using OpenBullet2.Web.Dtos.Job.ProxyCheck;
using OpenBullet2.Web.Interfaces;
using RuriLib.Models.Jobs;
using RuriLib.Models.Jobs.StartConditions;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace OpenBullet2.Web.Mcp;

/// <summary>
/// MCP tools for inspecting and controlling OpenBullet 2 jobs.
/// </summary>
[McpServerToolType]
public sealed class JobMcpTools
{
    /// <summary>
    /// Lists all jobs with their current status and key statistics.
    /// </summary>
    [McpServerTool(Name = "list_jobs"),
     Description("Lists all jobs in OpenBullet 2 with their status, bots, and progress/stats.")]
    public string ListJobs(JobManagerService jobManager)
    {
        var jobs = jobManager.Jobs
            .OrderBy(j => j.Id)
            .Select(MapJobSummary)
            .ToList();

        return JsonSerializer.Serialize(jobs, McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Gets detailed information about a specific job by ID.
    /// </summary>
    [McpServerTool(Name = "get_job"),
     Description("Gets detailed status, configuration, and statistics for a job by its ID.")]
    public string GetJob(int jobId, JobManagerService jobManager)
    {
        var job = GetJobOrThrow(jobManager, jobId);

        object details = job switch
        {
            MultiRunJob mrj => new
            {
                mrj.Id,
                mrj.Name,
                Type = JobType.MultiRun,
                mrj.Status,
                mrj.LastRunOutcome,
                mrj.Bots,
                ConfigId = mrj.Config?.Id,
                ConfigName = mrj.Config?.Metadata?.Name,
                mrj.ProxyMode,
                mrj.StartTime,
                mrj.Elapsed,
                mrj.Remaining,
                mrj.Progress,
                mrj.CPM,
                mrj.DataTested,
                mrj.DataHits,
                mrj.DataCustom,
                mrj.DataFails,
                mrj.DataInvalid,
                mrj.DataRetried,
                mrj.DataBanned,
                mrj.DataToCheck,
                mrj.DataErrors,
                mrj.ProxiesTotal,
                mrj.ProxiesAlive,
                mrj.ProxiesBanned,
                mrj.ProxiesBad
            },
            ProxyCheckJob pcj => new
            {
                pcj.Id,
                pcj.Name,
                Type = JobType.ProxyCheck,
                pcj.Status,
                pcj.LastRunOutcome,
                pcj.Bots,
                pcj.Url,
                pcj.SuccessKey,
                pcj.CheckOnlyUntested,
                pcj.StartTime,
                pcj.Elapsed,
                pcj.Remaining,
                pcj.Progress,
                pcj.CPM,
                pcj.Total,
                pcj.Tested,
                pcj.Working,
                pcj.NotWorking
            },
            _ => MapJobSummary(job)
        };

        return JsonSerializer.Serialize(details, McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Gets active bot details for a MultiRun job.
    /// </summary>
    [McpServerTool(Name = "get_job_bot_details"),
     Description("Gets the current bot details (status, data line, proxy, last action) for a MultiRun job.")]
    public string GetJobBotDetails(int jobId, JobManagerService jobManager)
    {
        var job = GetJobOrThrow(jobManager, jobId);

        if (job is not MultiRunJob mrj)
        {
            throw new McpException($"Job {jobId} is not a MultiRunJob.");
        }

        var bots = mrj.CurrentBotDatas
            .Take(mrj.Bots)
            .Where(b => b is not null)
            .Select(b => new BotDetailsDto
            {
                Id = b.BOTNUM,
                Data = b.Line.Data,
                Proxy = b.Proxy?.ToString() ?? string.Empty,
                Info = b.ExecutionInfo
            })
            .ToList();

        return JsonSerializer.Serialize(bots, McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Creates a new MultiRun job.
    /// </summary>
    [McpServerTool(Name = "create_multi_run_job"),
     Description("Creates a new MultiRun job and returns its ID and summary. Requires McpSettings.AllowJobControl.")]
    public async Task<string> CreateMultiRunJob(
        CreateMultiRunJobDto options,
        OpenBulletSettingsService settingsService,
        IJobRepository jobRepo,
        JobFactoryService jobFactory,
        JobManagerService jobManager,
        IObjectMapper mapper,
        CancellationToken cancellationToken)
    {
        McpPermissionHelper.EnsureJobControlAllowed(settingsService);

        var jobOptions = mapper.Map<MultiRunJobOptions>(options);
        var jsonSettings = new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.Auto };
        var wrapper = new JobOptionsWrapper { Options = jobOptions };

        var entity = new JobEntity
        {
            CreationDate = DateTime.UtcNow,
            JobType = JobType.MultiRun,
            JobOptions = JsonConvert.SerializeObject(wrapper, jsonSettings)
        };

        await jobRepo.AddAsync(entity, cancellationToken);

        try
        {
            var job = jobFactory.FromOptions(entity.Id, 0, jobOptions);
            jobManager.AddJob(job);
            return JsonSerializer.Serialize(MapJobSummary(job), McpPermissionHelper.JsonSerializerOptions);
        }
        catch
        {
            await jobRepo.DeleteAsync(entity, cancellationToken);
            throw;
        }
    }

    /// <summary>
    /// Creates a new ProxyCheck job.
    /// </summary>
    [McpServerTool(Name = "create_proxy_check_job"),
     Description("Creates a new ProxyCheck job with database output and returns its ID and summary. Requires McpSettings.AllowJobControl.")]
    public async Task<string> CreateProxyCheckJob(
        string name,
        OpenBulletSettingsService settingsService,
        IJobRepository jobRepo,
        JobFactoryService jobFactory,
        JobManagerService jobManager,
        int bots = 10,
        int groupId = -1,
        bool checkOnlyUntested = true,
        int timeoutMilliseconds = 10000,
        string targetUrl = "",
        string successKey = "",
        bool useProxyJudge = true,
        CancellationToken cancellationToken = default)
    {
        McpPermissionHelper.EnsureJobControlAllowed(settingsService);

        var defaultTarget = settingsService.Settings.GeneralSettings.ProxyCheckTargets.FirstOrDefault()
            ?? new OpenBullet2.Core.Models.Settings.ProxyCheckTarget();

        var resolvedTarget = string.IsNullOrWhiteSpace(targetUrl)
            ? defaultTarget
            : new OpenBullet2.Core.Models.Settings.ProxyCheckTarget(targetUrl, successKey);

        var jobOptions = new ProxyCheckJobOptions
        {
            Name = name,
            Bots = bots,
            GroupId = groupId,
            CheckOnlyUntested = checkOnlyUntested,
            TimeoutMilliseconds = timeoutMilliseconds,
            Target = resolvedTarget,
            UseProxyJudge = useProxyJudge,
            StartCondition = new RelativeTimeStartCondition { StartAfter = TimeSpan.Zero },
            CheckOutput = new OpenBullet2.Core.Models.Proxies.DatabaseProxyCheckOutputOptions()
        };

        var jsonSettings = new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.Auto };
        var wrapper = new JobOptionsWrapper { Options = jobOptions };

        var entity = new JobEntity
        {
            CreationDate = DateTime.UtcNow,
            JobType = JobType.ProxyCheck,
            JobOptions = JsonConvert.SerializeObject(wrapper, jsonSettings)
        };

        await jobRepo.AddAsync(entity, cancellationToken);

        try
        {
            var job = jobFactory.FromOptions(entity.Id, 0, jobOptions);
            jobManager.AddJob(job);
            return JsonSerializer.Serialize(MapJobSummary(job), McpPermissionHelper.JsonSerializerOptions);
        }
        catch
        {
            await jobRepo.DeleteAsync(entity, cancellationToken);
            throw;
        }
    }

    /// <summary>
    /// Starts a job.
    /// </summary>
    [McpServerTool(Name = "start_job"),
     Description("Starts a job by ID. Optionally waits for startup/completion. Requires McpSettings.AllowJobControl.")]
    public async Task<string> StartJob(
        int jobId,
        bool wait,
        OpenBulletSettingsService settingsService,
        JobManagerService jobManager)
    {
        McpPermissionHelper.EnsureJobControlAllowed(settingsService);
        var job = GetJobOrThrow(jobManager, jobId);

        if (wait)
        {
            await job.Start();
        }
        else
        {
            _ = job.Start();
        }

        return JsonSerializer.Serialize(MapJobSummary(job), McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Stops a running job.
    /// </summary>
    [McpServerTool(Name = "stop_job"),
     Description("Stops a running job by ID. Requires McpSettings.AllowJobControl.")]
    public async Task<string> StopJob(
        int jobId,
        bool wait,
        OpenBulletSettingsService settingsService,
        JobManagerService jobManager)
    {
        McpPermissionHelper.EnsureJobControlAllowed(settingsService);
        var job = GetJobOrThrow(jobManager, jobId);

        if (wait)
        {
            await job.Stop();
        }
        else
        {
            _ = job.Stop();
        }

        return JsonSerializer.Serialize(MapJobSummary(job), McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Pauses a running job.
    /// </summary>
    [McpServerTool(Name = "pause_job"),
     Description("Pauses a running job by ID. Requires McpSettings.AllowJobControl.")]
    public async Task<string> PauseJob(
        int jobId,
        bool wait,
        OpenBulletSettingsService settingsService,
        JobManagerService jobManager)
    {
        McpPermissionHelper.EnsureJobControlAllowed(settingsService);
        var job = GetJobOrThrow(jobManager, jobId);

        if (wait)
        {
            await job.Pause();
        }
        else
        {
            _ = job.Pause();
        }

        return JsonSerializer.Serialize(MapJobSummary(job), McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Resumes a paused job.
    /// </summary>
    [McpServerTool(Name = "resume_job"),
     Description("Resumes a paused job by ID. Requires McpSettings.AllowJobControl.")]
    public async Task<string> ResumeJob(
        int jobId,
        bool wait,
        OpenBulletSettingsService settingsService,
        JobManagerService jobManager)
    {
        McpPermissionHelper.EnsureJobControlAllowed(settingsService);
        var job = GetJobOrThrow(jobManager, jobId);

        if (wait)
        {
            await job.Resume();
        }
        else
        {
            _ = job.Resume();
        }

        return JsonSerializer.Serialize(MapJobSummary(job), McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Aborts a job immediately.
    /// </summary>
    [McpServerTool(Name = "abort_job"),
     Description("Aborts a job immediately by ID. Requires McpSettings.AllowJobControl.")]
    public async Task<string> AbortJob(
        int jobId,
        bool wait,
        OpenBulletSettingsService settingsService,
        JobManagerService jobManager)
    {
        McpPermissionHelper.EnsureJobControlAllowed(settingsService);
        var job = GetJobOrThrow(jobManager, jobId);

        if (wait)
        {
            await job.Abort();
        }
        else
        {
            _ = job.Abort();
        }

        return JsonSerializer.Serialize(MapJobSummary(job), McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Skips a waiting job's start delay.
    /// </summary>
    [McpServerTool(Name = "skip_wait_job"),
     Description("Skips the start delay of a waiting job by ID. Requires McpSettings.AllowJobControl.")]
    public string SkipWaitJob(
        int jobId,
        OpenBulletSettingsService settingsService,
        JobManagerService jobManager)
    {
        McpPermissionHelper.EnsureJobControlAllowed(settingsService);
        var job = GetJobOrThrow(jobManager, jobId);
        job.SkipWait();

        return JsonSerializer.Serialize(MapJobSummary(job), McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Changes the number of bots for a job.
    /// </summary>
    [McpServerTool(Name = "change_job_bots"),
     Description("Changes the number of bots for a MultiRun or ProxyCheck job. Requires McpSettings.AllowJobControl.")]
    public async Task<string> ChangeJobBots(
        int jobId,
        int bots,
        OpenBulletSettingsService settingsService,
        JobManagerService jobManager)
    {
        McpPermissionHelper.EnsureJobControlAllowed(settingsService);

        if (bots < 1)
        {
            throw new McpException("Bots must be at least 1.");
        }

        var job = GetJobOrThrow(jobManager, jobId);

        switch (job)
        {
            case MultiRunJob mrj:
                await mrj.ChangeBots(bots);
                break;
            case ProxyCheckJob pcj:
                await pcj.ChangeBots(bots);
                break;
            default:
                throw new McpException($"Job {jobId} does not support changing bots.");
        }

        return JsonSerializer.Serialize(MapJobSummary(job), McpPermissionHelper.JsonSerializerOptions);
    }

    /// <summary>
    /// Deletes an idle job.
    /// </summary>
    [McpServerTool(Name = "delete_job"),
     Description("Deletes an idle job by ID. Requires McpSettings.AllowJobControl.")]
    public async Task<string> DeleteJob(
        int jobId,
        OpenBulletSettingsService settingsService,
        IJobRepository jobRepo,
        JobManagerService jobManager,
        CancellationToken cancellationToken)
    {
        McpPermissionHelper.EnsureJobControlAllowed(settingsService);

        var job = GetJobOrThrow(jobManager, jobId);

        if (job.Status is not JobStatus.Idle)
        {
            throw new McpException($"Job {jobId} is not idle (current status: {job.Status}). Stop or abort it first.");
        }

        var entity = await jobRepo.GetAll()
            .FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken)
            ?? throw new McpException($"Job entity {jobId} was not found in the database.");

        await jobRepo.DeleteAsync(entity, cancellationToken);
        jobManager.RemoveJob(job);

        return JsonSerializer.Serialize(new { deleted = true, jobId }, McpPermissionHelper.JsonSerializerOptions);
    }

    private static Job GetJobOrThrow(JobManagerService jobManager, int jobId)
        => jobManager.Jobs.FirstOrDefault(j => j.Id == jobId)
            ?? throw new McpException($"Job with ID {jobId} was not found.");

    private static object MapJobSummary(Job job)
        => job switch
        {
            MultiRunJob mrj => new
            {
                mrj.Id,
                mrj.Name,
                Type = JobType.MultiRun,
                mrj.Status,
                mrj.LastRunOutcome,
                mrj.Bots,
                mrj.Progress,
                mrj.CPM,
                mrj.DataTested,
                mrj.DataToCheck,
                mrj.DataHits,
                mrj.DataCustom,
                mrj.DataFails,
                mrj.DataBanned
            },
            ProxyCheckJob pcj => new
            {
                pcj.Id,
                pcj.Name,
                Type = JobType.ProxyCheck,
                pcj.Status,
                pcj.LastRunOutcome,
                pcj.Bots,
                pcj.Progress,
                pcj.CPM,
                pcj.Tested,
                pcj.Total,
                pcj.Working,
                pcj.NotWorking
            },
            _ => new
            {
                job.Id,
                job.Name,
                Type = JobType.MultiRun,
                job.Status,
                job.LastRunOutcome
            }
        };
}
