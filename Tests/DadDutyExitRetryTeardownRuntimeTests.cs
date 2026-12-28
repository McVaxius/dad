extern alias DadRuntime;
extern alias DalamudApi;

using System.Reflection;
using System.Runtime.CompilerServices;
using DalamudApi::Dalamud.Plugin.Services;
using Xunit;
using Coordinator = DadRuntime::dad.Services.DadCoordinatorService;
using Presence = DadRuntime::dad.Services.DadPresenceService;
using Transport = DadRuntime::dad.Services.DadTransportService;
using M = DadRuntime::dad.Models;

namespace dad.Tests;

public sealed class DadDutyExitRetryTeardownRuntimeTests
{
    [Theory]
    [InlineData("matched")]
    [InlineData("job")]
    [InlineData("schedule-run")]
    [InlineData("entry")]
    [InlineData("revision")]
    [InlineData("request")]
    [InlineData("not-started")]
    [InlineData("dry-run")]
    [InlineData("cancelled")]
    [InlineData("pending-restart")]
    [InlineData("disabled")]
    [InlineData("client-role")]
    [InlineData("repeat")]
    public void AcceptedPlannerHandoffStillSettlesTeardownBeforeScheduleBookkeepingCatchesUp(string scenario)
    {
        var coordinator = Fixture(allTeardownsSucceeded: true);
        var config = (DadRuntime::dad.Configuration)Get(coordinator, "configuration")!;
        config.PluginEnabled = true;
        var run = coordinator.CurrentResult;
        run.Request!.RequestId = run.RequestId;
        config.ActiveScheduleRun = new()
        {
            RunId = "schedule-run", ScheduleId = "schedule", ScheduleRevisionAtStart = 1,
            Status = M.DadScheduleRunStatus.Running, Phase = M.DadScheduleRunPhase.WaitingForScheduler,
            ActiveSchedulerJobId = "job", CurrentEntryId = "entry", CurrentGroupId = "group",
            CurrentEntryIndex = 0,
        };
        config.Schedules.Add(new()
        {
            ScheduleId = "schedule", Revision = 1,
            Entries = [new() { EntryId = "entry", GroupId = "group" }],
        });
        var log = DispatchProxy.Create<IPluginLog, DadScheduleDutyExitRetryRuntimeTests.QuietLog>();
        var liveState = config.ActiveScheduleRun.Clone();
        var scheduler = new DadRuntime::dad.Services.DadSchedulerService(
            config, null!, null!, null!, null!, null!, null!, null!, log);
        // Simulate admission after construction, not a persisted run at plugin load.
        config.ActiveScheduleRun = liveState;
        Set(scheduler, "currentState", new M.DadSchedulerPresetState
        {
            SchedulerRunId = "takeover", JobId = "job", GroupId = "group",
            ScheduleId = "schedule", ScheduleRunId = "schedule-run", ScheduleEntryId = "entry",
            ScheduleEntryIndex = 0, ScheduleRepeatIteration = 1, Phase = M.DadSchedulerPresetPhase.StartedPlanner,
            PlannerStarted = true, PlannerRequestId = run.RequestId,
        });
        Set(scheduler, "frozenPlannerRequest", run.Request!.Clone());
        var handlers = typeof(Coordinator).Assembly.GetType("dad.Services.DadRuntimeHandlers")!;
        handlers.GetMethod("ConfigureScheduledRunCancellation", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [scheduler, coordinator]);

        var handoff = (M.DadSchedulerPresetState)Get(scheduler, "currentState")!;
        switch (scenario)
        {
            case "job": handoff.JobId = "other-job"; break;
            case "schedule-run": handoff.ScheduleRunId = "other-run"; break;
            case "entry": handoff.ScheduleEntryId = "other-entry"; break;
            case "revision": config.Schedules[0].Revision++; break;
            case "request": handoff.PlannerRequestId = "other-request"; break;
            case "not-started": handoff.PlannerStarted = false; break;
            case "dry-run": handoff.DryRun = true; break;
            case "cancelled": config.ActiveScheduleRun.Status = M.DadScheduleRunStatus.Cancelled; break;
            case "pending-restart": config.ActiveScheduleRun.PartialFailureRestartPendingSinceUtc = DateTime.UtcNow; break;
            case "disabled": config.PluginEnabled = false; break;
            case "client-role": config.RunAsServerDad = false; break;
            case "repeat": handoff.ScheduleRepeatIteration = 2; break;
        }

        if (scenario != "matched")
        {
            Assert.False((bool)Invoke(coordinator, "TryBeginDutyExitRetryTeardown", new M.DadRunStepResultDto())!);
            Assert.Null(Get(coordinator, "pendingDutyExitFailure"));
            Assert.False((bool)Get(coordinator, "successfulPartyBoundarySettled")!);
            return;
        }

        Assert.True((bool)Invoke(coordinator, "TryBeginDutyExitRetryTeardown", new M.DadRunStepResultDto())!);
        Assert.True((bool)Get(coordinator, "successfulPartyBoundarySettled")!);
        Assert.NotNull(Get(coordinator, "pendingDutyExitFailure"));
        Assert.Equal(M.DadScheduleRunPhase.WaitingForScheduler, config.ActiveScheduleRun.Phase);
        Assert.Empty(config.ActiveScheduleRun.ActivePlannerRequestId);
        Assert.Equal("schedule-run", config.ActiveScheduleRun.RunId);
    }

    [Fact]
    public void RealCoordinatorSettlesAllFourTeardownsBeforePublishingRetryEvidence()
    {
        var coordinator = Fixture(allTeardownsSucceeded: true);
        var failure = new M.DadRunStepResultDto { FailureReason = "Duty exited without completion.", Summary = "Abandoned duty." };
        Assert.True((bool)Invoke(coordinator, "TryBeginDutyExitRetryTeardown", failure)!);
        Assert.Equal(M.DadRunPhase.Finalizing, coordinator.CurrentResult.Phase);
        Assert.False(coordinator.CurrentResult.IsTerminal);
        Assert.False(coordinator.CurrentResult.CurrentExecutorStatus.DutyExitPartyTeardownCompleted);
        Assert.True((bool)Get(coordinator, "successfulPartyBoundarySettled")!);

        // Stop at the existing worker-cancellation boundary: this headless test
        // neither sends game commands nor pretends to acknowledge native cleanup.
        Set(coordinator, "localWorkerFinalizationPending", true);
        Invoke(coordinator, "UpdateDutyExitRetryTeardown");
        Assert.True(coordinator.CurrentResult.CurrentExecutorStatus.DutyExitPartyTeardownCompleted);
        Assert.True(coordinator.CurrentResult.CurrentExecutorStatus.DutyExitedWithoutCompletion);
        Assert.NotEqual(M.DadRunStatus.Completed, coordinator.CurrentResult.Status);
        var pending = Get(coordinator, "pendingDutyExitFailure")!;
        Assert.Equal(M.DadRunStatus.PartialFailure, pending.GetType().GetProperty("Status")!.GetValue(pending));
    }

    [Fact]
    public void RealCoordinatorDoesNotPublishRetryProofWhenAnyFollowerTeardownFails()
    {
        var coordinator = Fixture(allTeardownsSucceeded: false);
        Set(coordinator, "localWorkerFinalizationPending", true);
        Assert.True((bool)Invoke(coordinator, "TryBeginDutyExitRetryTeardown", new M.DadRunStepResultDto())!);
        Assert.False((bool)Get(coordinator, "successfulPartyBoundarySettled")!);
        Assert.False(coordinator.CurrentResult.CurrentExecutorStatus.DutyExitPartyTeardownCompleted);
        Assert.NotEqual(M.DadRunStatus.Completed, coordinator.CurrentResult.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RealCoordinatorDoesNotStartRecoveryTeardownForUnrelatedOrContradictoryFailures(bool unknownLeader)
    {
        var coordinator = Fixture(allTeardownsSucceeded: true);
        if (unknownLeader)
            coordinator.CurrentResult.ScheduleFailureKind = M.DadScheduleFailureKind.MissingOrUnknownLeaderState;
        else
            coordinator.CurrentResult.CurrentExecutorStatus.DutyExitedWithoutCompletion = false;
        Assert.False((bool)Invoke(coordinator, "TryBeginDutyExitRetryTeardown", new M.DadRunStepResultDto())!);
        Assert.Null(Get(coordinator, "pendingDutyExitFailure"));
        Assert.False((bool)Get(coordinator, "successfulPartyBoundarySettled")!);
    }

    internal static Coordinator Fixture(bool allTeardownsSucceeded)
    {
        var config = new DadRuntime::dad.Configuration { RunAsServerDad = true };
        var presence = (Presence)RuntimeHelpers.GetUninitializedObject(typeof(Presence));
        Set(presence, "<WorkerSessionId>k__BackingField", new M.DadWorkerSessionId("worker-0"));
        var transport = (Transport)RuntimeHelpers.GetUninitializedObject(typeof(Transport));
        Set(transport, "<CurrentTransport>k__BackingField", new M.DadPeerTransportSnapshot());
        var log = DispatchProxy.Create<IPluginLog, DadScheduleDutyExitRetryRuntimeTests.QuietLog>();
        var constructor = typeof(Coordinator).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
        var args = constructor.GetParameters().Select(parameter => parameter.Name switch
        {
            "configuration" => (object)config,
            "presenceService" => presence,
            "transportService" => transport,
            "claimService" => new DadRuntime::dad.Services.DadClaimService(),
            "log" => log,
            _ => null,
        }).ToArray();
        var coordinator = (Coordinator)constructor.Invoke(args);
        var run = DadScheduleDutyExitRetryRuntimeTests.FailedRun();
        run.Status = M.DadRunStatus.Running;
        run.Phase = M.DadRunPhase.TearingDownParty;
        run.CompletedAtUtc = null;
        run.CurrentExecutorStatus.DutyExitPartyTeardownCompleted = false;
        typeof(Coordinator).GetProperty("CurrentResult")!.SetValue(coordinator, run);
        config.ActiveScheduleRun = new()
        {
            Status = M.DadScheduleRunStatus.Running, Phase = M.DadScheduleRunPhase.WaitingForDadRun,
            ActivePlannerRequestId = run.RequestId,
        };
        Set(coordinator, "activePlan", new M.DadRunPlan
        {
            Request = run.Request!, Orchestration = run.Request!.Orchestration,
            CompositeModuleId = M.DadModuleId.PremadeDuty, RequiredParticipantCount = 4,
        });
        var manifestType = typeof(Coordinator).Assembly.GetType("dad.Models.DadRunSlotManifest")!;
        Set(coordinator, "activeSlotManifest", Activator.CreateInstance(manifestType)!);
        var instructions = Enumerable.Range(1, 4).Select(index => new M.DadAssemblyInstructionDto
        {
            RunId = run.RequestId, SlotId = $"Slot{index}",
            InstructionKind = index == 1 ? M.DadAssemblyInstructionKind.DisbandParty : M.DadAssemblyInstructionKind.LeaveParty,
        }).ToList();
        Set(coordinator, "activePartyTeardownInstructions", instructions);
        var results = (Dictionary<string, M.DadRunStepResultDto>)Get(coordinator, "partyTeardownTerminalResults")!;
        foreach (var instruction in instructions)
            results[instruction.SlotId] = new()
            {
                RunId = run.RequestId, Success = allTeardownsSucceeded || instruction.SlotId != "Slot4",
                Summary = "Exact native teardown response.",
            };
        return coordinator;
    }

    private static object? Invoke(object instance, string method, params object[] arguments)
        => instance.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(instance, arguments);
    private static object? Get(object instance, string field)
        => instance.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(instance);
    private static void Set(object instance, string field, object value)
        => instance.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(instance, value);
}
