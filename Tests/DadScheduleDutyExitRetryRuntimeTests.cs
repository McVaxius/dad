extern alias DadRuntime;
extern alias DalamudApi;

using System.Reflection;
using System.Text.Json;
using DalamudApi::Dalamud.Plugin.Services;
using dad.Models;
using Xunit;
using Scheduler = DadRuntime::dad.Services.DadSchedulerService;
using RuntimeState = DadRuntime::dad.Models.DadScheduleRunState;
using RuntimeRun = DadRuntime::dad.Models.DadRunResult;
using RuntimeSchedule = DadRuntime::dad.Models.DadScheduleDefinition;

namespace dad.Tests;

public sealed class DadScheduleDutyExitRetryRuntimeTests
{
    private static readonly DateTime Now = new(2026, 10, 19, 3, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ManualResumeFreezesCompletionSettingsForTheRetriedEntry()
    {
        var (scheduler, config, schedule) = Fixture();
        var failed = config.ActiveScheduleRun;
        failed.Status = DadRuntime::dad.Models.DadScheduleRunStatus.Blocked;
        failed.Phase = DadRuntime::dad.Models.DadScheduleRunPhase.Blocked;
        failed.FailureKind = DadRuntime::dad.Models.DadScheduleFailureKind.PreStartRejected;
        failed.CurrentEntryIndex = 1;
        failed.CurrentEntryId = "next";
        failed.CurrentGroupId = "next";
        failed.CompletedEntryExecutions = 1;
        failed.DutyExitRetryCount = 1;
        config.ScheduleHistory.Add(failed.ToResult(success: false));
        config.PlannerGroups.Add(new() { GroupId = "next", DisplayName = "Retry preset" });
        var request = new DadRuntime::dad.Models.DadScheduleRetryRequest { FailedRunId = failed.RunId };

        Assert.True(scheduler.EvaluateFailedEntryRetry(request, dadWorkActive: false).Eligible);
        Assert.Same(failed, config.ActiveScheduleRun);
        Assert.False(failed.HasFrozenMemberSettings);

        var result = scheduler.RetryFailedEntry(request, dadWorkActive: false);
        Assert.True(result.Retried, result.Summary);
        Assert.True(result.ActiveRun.HasFrozenMemberSettings);
        Assert.Contains("next", result.ActiveRun.FrozenCompletionActions.Keys);
        Assert.Equal(1, result.ActiveRun.CompletedEntryExecutions);
        Assert.Equal(1, result.ActiveRun.DutyExitRetryCount);
        Assert.Equal(failed.RunId, result.ActiveRun.RetriedFromRunId);

        Invoke(scheduler, "MaterializeScheduleEntryJob", schedule, config.ActiveScheduleRun, Now);
        var job = Assert.Single(config.SchedulerQueue);
        Assert.Equal(result.ActiveRun.RunId, job.ScheduleRunId);
        Assert.Equal("next", job.ScheduleEntryId);
        Assert.Single(config.ScheduleHistory);
    }

    [Theory]
    [InlineData("completed")]
    [InlineData("failed")]
    [InlineData("cancelled")]
    [InlineData("active")]
    [InlineData("wrong-request")]
    [InlineData("wrong-schedule")]
    [InlineData("wrong-run")]
    public void PresetTimingPromotesOnlyTheExactSuccessfullyCompletedHandoff(string scenario)
    {
        var (scheduler, config, schedule) = Fixture();
        config.ActiveScheduleRun.ActiveSchedulerJobId = "timed-job";
        var originalScheduleRun = config.ActiveScheduleRun.Clone();
        var schedulerState = scheduler.CurrentState;
        var started = new DadRuntime::dad.Models.DadScheduledCrewJobResult
        {
            JobId = "timed-job", Success = true,
            ScheduleId = scenario == "wrong-schedule" ? "other-schedule" : "schedule",
            ScheduleRunId = scenario == "wrong-run" ? "other-run" : "schedule-run",
            FinalPhase = DadRuntime::dad.Models.DadSchedulerPresetPhase.StartedPlanner,
            StartedAtUtc = Now.AddMinutes(-10), CompletedAtUtc = Now.AddMinutes(-5),
        };
        config.SchedulerHistory.Add(started);
        var run = new RuntimeRun
        {
            RequestId = scenario == "wrong-request" ? "other-request" : "failed-run",
            Status = scenario switch
            {
                "failed" => DadRuntime::dad.Models.DadRunStatus.Failed,
                "cancelled" => DadRuntime::dad.Models.DadRunStatus.Cancelled,
                "active" => DadRuntime::dad.Models.DadRunStatus.Queued,
                _ => DadRuntime::dad.Models.DadRunStatus.Completed,
            },
            CompletedAtUtc = Now.AddMinutes(10), Summary = "Preset completed.",
        };

        var definitions = config.Schedules;
        var history = new DadRuntime::dad.Models.DadScheduleRunResult { RunId = " earlier-run " };
        config.ScheduleHistory.Add(history);
        if (scenario == "active")
            Invoke(scheduler, "TryStartDueDailySchedule", Now);

        Invoke(scheduler, "UpdateActiveScheduleRun", run);

        Assert.Same(definitions, config.Schedules);
        if (scenario == "active")
        {
            Assert.Same(history, Assert.Single(config.ScheduleHistory));
            Assert.Equal(" earlier-run ", history.RunId);
            Assert.Equal("earlier-run", Assert.Single(scheduler.GetScheduleSnapshot().RecentResults).RunId);
        }

        var retained = Assert.Single(config.SchedulerHistory);
        Assert.Same(started, retained);
        Assert.Equal(Now.AddMinutes(-10), retained.StartedAtUtc);
        Assert.Equal(schedulerState.SchedulerRunId, scheduler.CurrentState.SchedulerRunId);
        Assert.Equal(schedulerState.Phase, scheduler.CurrentState.Phase);
        Assert.Empty(config.SchedulerQueue);
        var timing = DadRuntime::dad.Models.DadScheduleRules.GetCompletedPresetTiming(originalScheduleRun, config.SchedulerHistory);
        if (scenario == "completed")
        {
            Assert.Equal(DadRuntime::dad.Models.DadSchedulerPresetPhase.Completed, retained.FinalPhase);
            Assert.Equal(run.CompletedAtUtc, retained.CompletedAtUtc);
            Assert.Equal(TimeSpan.FromMinutes(20), timing.AverageDuration);
            Assert.Equal(1, timing.SampleCount);
            Assert.Equal(1, config.ActiveScheduleRun.CurrentEntryIndex);
            Assert.Equal(1, config.ActiveScheduleRun.CompletedEntryExecutions);
            Invoke(scheduler, "TryProcessWaitingDadRun", schedule, run, Now.AddMinutes(13));
            Assert.Single(config.SchedulerHistory);
            Assert.Equal(1, config.ActiveScheduleRun.CompletedEntryExecutions);
        }
        else
        {
            Assert.Equal(DadRuntime::dad.Models.DadSchedulerPresetPhase.StartedPlanner, retained.FinalPhase);
            Assert.Equal(Now.AddMinutes(-5), retained.CompletedAtUtc);
            Assert.Null(timing.AverageDuration);
            Assert.Equal(0, timing.SampleCount);
        }
    }

    [Fact]
    public void RealSchedulerReservesFirstExitFailureAndBlocksSecondWithoutCompletingEntry()
    {
        var (scheduler, config, schedule) = Fixture();
        var run = FailedRun();
        Invoke(scheduler, "TryProcessWaitingDadRun", schedule, run, Now);
        Assert.Equal(1, config.ActiveScheduleRun.DutyExitRetryCount);
        Assert.NotNull(config.ActiveScheduleRun.DutyExitRetrySource);
        Assert.Empty(config.SchedulerQueue);
        Assert.Empty(config.ScheduleHistory);
        Assert.Equal(0, config.ActiveScheduleRun.CompletedEntryExecutions);

        // Simulate the ordinary scheduler having admitted the reserved fresh request.
        config.ActiveScheduleRun.ActivePlannerRequestId = "retry-run";
        run.RequestId = "retry-run";
        Invoke(scheduler, "TryProcessWaitingDadRun", schedule, run, Now.AddMinutes(1));
        Assert.Equal(DadRuntime::dad.Models.DadScheduleRunStatus.Blocked, config.ActiveScheduleRun.Status);
        Assert.Equal(1, config.ActiveScheduleRun.DutyExitRetryCount);
        Assert.Equal(0, config.ActiveScheduleRun.CompletedEntryExecutions);
        Assert.Single(config.ScheduleHistory);
        Assert.Contains("already consumed", config.ActiveScheduleRun.Summary);
        Assert.Empty(config.SchedulerQueue);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RealSchedulerAdvancesOneEntryWhenNormalRetryPreflightSkipsAfterProvenPartyTeardown(bool dailyReward)
    {
        var (scheduler, config, schedule) = Fixture();
        Invoke(scheduler, "TryProcessWaitingDadRun", schedule, FailedRun(), Now);
        var state = config.ActiveScheduleRun;
        state.ActiveSchedulerJobId = "retry-job";
        state.Phase = DadRuntime::dad.Models.DadScheduleRunPhase.WaitingForScheduler;
        config.SchedulerHistory.Add(new()
        {
            JobId = "retry-job", Success = true,
            FinalPhase = DadRuntime::dad.Models.DadSchedulerPresetPhase.Skipped,
            SkipKind = dailyReward ? DadRuntime::dad.Models.DadSchedulerSkipKind.DailyRouletteReward
                : DadRuntime::dad.Models.DadSchedulerSkipKind.LevelSeek,
        });
        Invoke(scheduler, "ProcessScheduleSchedulerJob", schedule, state, RuntimeRun.Idle(), Now.AddSeconds(2));
        Assert.Equal(1, config.ActiveScheduleRun.CompletedEntryExecutions);
        Assert.Equal(1, config.ActiveScheduleRun.SkippedEntryExecutions);
        Assert.Equal(1, config.ActiveScheduleRun.CurrentEntryIndex);
        Assert.Equal(0, config.ActiveScheduleRun.DutyExitRetryCount);
        Assert.Null(config.ActiveScheduleRun.DutyExitRetrySource);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RealSchedulerNeverAdvancesRetrySkipWithoutPartyTeardownProof(bool dailyReward)
    {
        var (scheduler, config, schedule) = Fixture();
        Invoke(scheduler, "TryProcessWaitingDadRun", schedule, FailedRun(), Now);
        var state = config.ActiveScheduleRun;
        state.DutyExitRetrySource!.CurrentExecutorStatus.DutyExitPartyTeardownCompleted = false;
        state.ActiveSchedulerJobId = "retry-job";
        state.Phase = DadRuntime::dad.Models.DadScheduleRunPhase.WaitingForScheduler;
        config.SchedulerHistory.Add(new()
        {
            JobId = "retry-job", Success = true,
            FinalPhase = DadRuntime::dad.Models.DadSchedulerPresetPhase.Skipped,
            SkipKind = dailyReward ? DadRuntime::dad.Models.DadSchedulerSkipKind.DailyRouletteReward
                : DadRuntime::dad.Models.DadSchedulerSkipKind.LevelSeek,
        });
        Invoke(scheduler, "ProcessScheduleSchedulerJob", schedule, state, RuntimeRun.Idle(), Now.AddSeconds(2));
        Assert.Equal(DadRuntime::dad.Models.DadScheduleRunStatus.Blocked, config.ActiveScheduleRun.Status);
        Assert.Equal(0, config.ActiveScheduleRun.CompletedEntryExecutions);
        Assert.Equal(0, config.ActiveScheduleRun.SkippedEntryExecutions);
        Assert.Equal(0, config.ActiveScheduleRun.CurrentEntryIndex);
        Assert.Contains("teardown", config.ActiveScheduleRun.Summary);
    }

    [Fact]
    public void OrdinaryPreflightSkipDoesNotNeedOrRequestPartyTeardown()
    {
        var (scheduler, config, schedule) = Fixture();
        var state = config.ActiveScheduleRun;
        state.ActiveSchedulerJobId = "ordinary-job";
        config.SchedulerHistory.Add(new()
        {
            JobId = "ordinary-job", Success = true,
            FinalPhase = DadRuntime::dad.Models.DadSchedulerPresetPhase.Skipped,
            SkipKind = DadRuntime::dad.Models.DadSchedulerSkipKind.LevelSeek,
        });
        Invoke(scheduler, "ProcessScheduleSchedulerJob", schedule, state, RuntimeRun.Idle(), Now);
        Assert.Equal(1, config.ActiveScheduleRun.CurrentEntryIndex);
        Assert.Equal(1, config.ActiveScheduleRun.SkippedEntryExecutions);
    }

    [Fact]
    public void RealSchedulerMaterializesANewOrdinaryJobWithoutReusingFailedRequest()
    {
        var (scheduler, config, schedule) = Fixture();
        Invoke(scheduler, "TryProcessWaitingDadRun", schedule, FailedRun(), Now);
        var state = config.ActiveScheduleRun;
        var oldJobId = state.ActiveSchedulerJobId;
        config.PlannerGroups.Add(new() { GroupId = "preset", DisplayName = "Sastasha" });
        Invoke(scheduler, "MaterializeScheduleEntryJob", schedule, state, Now.AddSeconds(1));
        var job = Assert.Single(config.SchedulerQueue);
        Assert.NotEqual(oldJobId, job.JobId);
        Assert.Equal(DadRuntime::dad.Models.DadSchedulerJobType.ScheduledPreset, job.JobType);
        Assert.Equal("schedule-run", job.ScheduleRunId);
        Assert.Equal("entry", job.ScheduleEntryId);
        Assert.Equal(1, job.ScheduleRepeatIteration);
        Assert.Empty(state.ActivePlannerRequestId);
        Assert.Equal(1, state.DutyExitRetryCount);
        Assert.Equal(Now, state.DutyExitRetryPendingSinceUtc);
        Assert.Equal(0, state.CompletedEntryExecutions);
    }

    [Fact]
    public void RealSchedulerDoesNotRetryCancellationEvenWithOldExitEvidence()
    {
        var (scheduler, config, schedule) = Fixture();
        var run = FailedRun();
        run.Status = DadRuntime::dad.Models.DadRunStatus.Cancelled;
        run.ScheduleFailureKind = DadRuntime::dad.Models.DadScheduleFailureKind.Cancellation;
        Invoke(scheduler, "TryProcessWaitingDadRun", schedule, run, Now);
        Assert.Equal(0, config.ActiveScheduleRun.DutyExitRetryCount);
        Assert.Equal(DadRuntime::dad.Models.DadScheduleFailureKind.Cancellation, config.ActiveScheduleRun.FailureKind);
        Assert.Empty(config.SchedulerQueue);
    }

    [Fact]
    public void QueuedAutomaticRetryCannotStartAfterItsScheduleWasBlocked()
    {
        var (scheduler, config, schedule) = Fixture();
        Invoke(scheduler, "TryProcessWaitingDadRun", schedule, FailedRun(), Now);
        config.ActiveScheduleRun.Status = DadRuntime::dad.Models.DadScheduleRunStatus.Blocked;
        config.ActiveScheduleRun.Phase = DadRuntime::dad.Models.DadScheduleRunPhase.Blocked;
        var job = new DadRuntime::dad.Models.DadScheduledCrewJob { GroupId = "preset", Enabled = true };
        config.ActiveScheduleRun.ActiveSchedulerJobId = job.JobId;
        config.SchedulerQueue.Add(job);
        var callbacks = 0;
        Func<string, DadRuntime::dad.Models.DadPlannerGroup?> group = _ => { callbacks++; return null; };
        Func<string, DadRuntime::dad.Models.DadPlannerRunRequestPreview?> preview = _ => { callbacks++; return null; };
        Invoke(scheduler, "TryStartNextQueuedJob", group, preview);
        Assert.Empty(config.SchedulerQueue);
        Assert.Equal(0, callbacks);
    }

    private static (Scheduler, DadRuntime::dad.Configuration, RuntimeSchedule) Fixture()
    {
        var config = new DadRuntime::dad.Configuration { RunAsServerDad = true };
        var scheduler = new Scheduler(config, null!, null!, null!, null!, null!, null!, null!,
            DispatchProxy.Create<IPluginLog, QuietLog>());
        var schedule = new RuntimeSchedule
        {
            ScheduleId = "schedule", Revision = 1,
            Entries = [new() { EntryId = "entry", GroupId = "preset" }, new() { EntryId = "next", GroupId = "next" }],
        };
        config.Schedules.Add(schedule);
        config.ActiveScheduleRun = new RuntimeState
        {
            RunId = "schedule-run", ScheduleId = "schedule", ScheduleRevisionAtStart = 1,
            Status = DadRuntime::dad.Models.DadScheduleRunStatus.Running,
            Phase = DadRuntime::dad.Models.DadScheduleRunPhase.WaitingForDadRun,
            CurrentEntryId = "entry", CurrentGroupId = "preset", ActivePlannerRequestId = "failed-run", TotalEntryExecutions = 2,
        };
        return (scheduler, config, schedule);
    }

    internal static RuntimeRun FailedRun()
    {
        var rows = Enumerable.Range(1, 4).Select(i => new DadRosterCharacterRef
        {
            AccountKey = new($"account-{i}"), CharacterKey = new($"character-{i}"), ContentId = (ulong)i,
        }).ToList();
        var run = new DadRunResult
        {
            RequestId = "failed-run", Status = DadRunStatus.PartialFailure, ModuleId = DadModuleId.PremadeDuty,
            ScheduleFailureKind = DadScheduleFailureKind.EntryTerminalFailure, CompletedAtUtc = Now,
            CurrentExecutorStatus = new() { DutyExitedWithoutCompletion = true, DutyExitPartyTeardownCompleted = true },
            Request = new() { PremadeDuty = new() { ContentFinderConditionId = 4 },
                Orchestration = new() { RequiredRosterCharacters = rows } },
            Participants = rows.Select((row, i) => new DadParticipantSnapshot
            {
                WorkerSessionId = new($"worker-{i}"), ManagedAccountKey = row.AccountKey, ActiveCharacterKey = row.CharacterKey,
                Character = new() { ContentId = row.ContentId, CharacterKey = row.CharacterKey.Value },
            }).ToList(),
        };
        return JsonSerializer.Deserialize<RuntimeRun>(JsonSerializer.Serialize(run))!;
    }

    private static void Invoke(Scheduler scheduler, string method, params object[] arguments)
        => typeof(Scheduler).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(scheduler, arguments);

    public class QuietLog : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => targetMethod!.ReturnType == typeof(void) ? null : Activator.CreateInstance(targetMethod.ReturnType);
    }
}
