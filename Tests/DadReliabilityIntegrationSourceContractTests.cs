using Xunit;

namespace dad.Tests;

public sealed class DadReliabilityIntegrationSourceContractTests
{
    [Fact]
    public void RequestedJobReadinessAndEquipmentUseLocalPlayerState()
    {
        var presence = ReadRepositorySource("Services", "DadPresenceService.cs");
        Assert.Contains("var currentJob = Plugin.PlayerState.ClassJob;", presence);
        Assert.Contains("var currentJobId = currentJob.IsValid ? (uint?)currentJob.RowId : null;", presence);
        Assert.Contains("CurrentJobId = currentJobId,", presence);
        var gateway = ReadRepositorySource("Services", "DadClassJobGearsetGateway.cs");
        Assert.Contains("Plugin.PlayerState.ClassJob.RowId != promotion.BaseClassJobId", gateway);
        Assert.Contains("Plugin.PlayerState.ClassJob.RowId != expectedJobId", gateway);
    }

    [Fact]
    public void AcceptedJobEquipOpensCharacterWindowAndChecksVisibility()
    {
        var presence = ReadRepositorySource("Services", "DadPresenceService.cs");
        Assert.Contains("proof.PromotionBaseClassJobId == null || proof.SoulCrystalEquipSubmitted", presence);
        Assert.Contains("safeToEquip && proof.Status == DadRequestedJobPreparationStatus.AwaitingVerification", presence);
        Assert.Contains("nowUtc - lastRequestedJobCharacterWindowOpenAtUtc.Value >= DadRequestedJobPreparationGate.RetryInterval", presence);
        Assert.Contains("classJobGearsetGateway.ObserveCharacterWindow(openIfClosed)", presence);

        var gateway = ReadRepositorySource("Services", "DadClassJobGearsetGateway.cs");
        var observe = gateway.IndexOf("public bool ObserveCharacterWindow(", StringComparison.Ordinal);
        Assert.True(observe >= 0);
        var visible = gateway.IndexOf("if (addon != null && addon->IsVisible)", observe, StringComparison.Ordinal);
        var show = gateway.IndexOf("agent->Show();", observe, StringComparison.Ordinal);
        var verified = gateway.IndexOf("return addon != null && addon->IsVisible && addon->IsReady;", observe, StringComparison.Ordinal);
        Assert.True(visible > observe && show > visible && verified > show);
    }

    [Fact]
    public void FinalAnyJobReadinessWaitIsClassifiedBeforeAdmissionAndHandledBeforeTerminalHistory()
    {
        var coordinator = ReadRepositorySource("Services", "DadCoordinatorService.cs");
        var bind = coordinator.IndexOf("DadRunSlotManifestRules.TryBindWorkerSessions(", StringComparison.Ordinal);
        var deferred = coordinator.IndexOf("DadRunResult.StartReadinessPending(request, rejectionReason)", bind, StringComparison.Ordinal);
        var claim = coordinator.IndexOf("activeSlotManifest =", deferred, StringComparison.Ordinal);
        Assert.True(bind >= 0 && deferred > bind && claim > deferred);
        var scheduler = ReadRepositorySource("Services", "DadSchedulerService.cs");
        var response = scheduler.IndexOf("result ??= DadRunResult.Rejected(strictRequest", StringComparison.Ordinal);
        var wait = scheduler.IndexOf("TryReleaseUnacceptedReadinessStart(strictRequest, result)", response, StringComparison.Ordinal);
        var history = scheduler.IndexOf("RecordTerminalResult(currentState);", wait, StringComparison.Ordinal);
        Assert.True(response >= 0 && wait > response && history > wait);
        var boundary = scheduler[wait..scheduler.IndexOf("currentState.PlannerStarted = result.Status", wait, StringComparison.Ordinal)];
        Assert.Contains("nextRefreshUtc = currentState.UpdatedAtUtc + RefreshInterval;", boundary);
        Assert.Contains("postWakeLevelTargetsEvaluated = false;", boundary);
        Assert.DoesNotContain("CancelNonTerminalTakeovers", boundary);
        Assert.DoesNotContain("RecordTerminalResult", boundary);
    }

    [Fact]
    public void RelogRecoveryReusesForcedSafetyAndStaysSeparateFromTitleLoginRecovery()
    {
        var wake = ReadRepositorySource("Services", "DadWakeTakeoverService.cs");
        Assert.Contains("ExecuteRelog(operation, retry: true)", wake);
        Assert.Contains("!operation.TitleIdleRelogCommandAttempted", wake);
        Assert.Contains("!operation.CoordinatorAvailable || !snapshot.SuppressionReadable", wake);
        Assert.Contains("operation.RelogRetryGate.Reset();", wake);
        Assert.Contains("operation.HomeWorldReturnGate.ResetIdleProof();", wake);
        var start = wake.IndexOf("private void ExecuteRelog(", StringComparison.Ordinal);
        var end = wake.IndexOf("private bool CanRetryRelog(", start, StringComparison.Ordinal);
        var relog = wake[start..end];
        Assert.Equal(2, relog.Split("Capture(operation, forceExternalRefresh: true)", StringSplitOptions.None).Length - 1);
        Assert.Equal(2, relog.Split("retry && !CanRetryRelog(operation, snapshot)", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("ConnectAndLogin", relog);
        Assert.DoesNotContain("Cancel", relog);
        var home = ReadRepositorySource("Services", "DadHomeWorldReturnRules.cs");
        Assert.DoesNotContain("MaxChangeWorldAttempts", home);
        Assert.Contains("safeIdleRetry.Observe(participant, nowUtc)", home);
        Assert.Contains("DadLifestreamChangeWorldOutcome.ExplicitFalse", home);
        var target = ReadRepositorySource("Services", "DadWakeTakeoverTarget.cs");
        Assert.Contains("presenceService.BuildLiveSafetySnapshot()", target);
        Assert.Contains("AutoRetainerBusy = ar.IsBusy", target);
        Assert.Contains("LifestreamBusy = lifestreamState.IsBusy", target);
    }

    [Fact]
    public void AcceptedTitleLoginRecoveryReentersFinalForcedSafetyWithoutCancellingTravel()
    {
        var wake = ReadRepositorySource("Services", "DadWakeTakeoverService.cs");
        var start = wake.IndexOf("private void VerifyDestination(", StringComparison.Ordinal);
        var end = wake.IndexOf("private static string BuildLiveDestinationWaitSummary(", start, StringComparison.Ordinal);
        var verify = wake[start..end];
        Assert.Contains("if (operation.TitleIdleRelogCommandAttempted)", verify);
        Assert.Contains("CanRetryAcceptedTitleLogin(operation, snapshot)", verify);
        Assert.Contains("PrepareAutoRetainerTitleIdleLogin(operation, snapshot, retryAccepted: true)", verify);
        start = wake.IndexOf("private DadWakeTakeoverResultDto? PrepareAutoRetainerTitleIdleLogin(", StringComparison.Ordinal);
        end = wake.IndexOf("private bool CanRetryAcceptedTitleLogin(", start, StringComparison.Ordinal);
        var prepare = wake[start..end];
        var forcedCapture = prepare.IndexOf("snapshot = Capture(operation, forceExternalRefresh: true)", StringComparison.Ordinal);
        var retry = prepare.IndexOf("if (retryAccepted)", forcedCapture, StringComparison.Ordinal);
        var finalProof = prepare.IndexOf("CanRetryAcceptedTitleLogin(operation, snapshot)", retry, StringComparison.Ordinal);
        var clearLatch = prepare.IndexOf("operation.TitleIdleRelogCommandAttempted = false;", finalProof, StringComparison.Ordinal);
        var dispatch = prepare.IndexOf("target.ConnectAndLogin(operation.ActiveRequest)", clearLatch, StringComparison.Ordinal);
        Assert.True(forcedCapture >= 0 && retry > forcedCapture && finalProof > retry && clearLatch > finalProof && dispatch > clearLatch);
        Assert.DoesNotContain("lifestream.Cancel", wake, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("title-login IPC outcome {Outcome}", ReadRepositorySource("Services", "DadWakeTakeoverTarget.cs"));
    }

    [Fact]
    public void TravelRecoveryUsesFreshProductionSafetyAndNeverCancelsLifestreamToMakeRoomForRetry()
    {
        var presence = ReadRepositorySource("Services", "DadPresenceService.cs");
        Assert.Contains("AdvanceCoordinatorTravel(localCharacter, vermaxionStatus, autoRetainerStatus, nowUtc);", presence);
        Assert.Contains("LifestreamAvailable = lifestreamStatus.Available", presence);
        Assert.Contains("LifestreamBusy = lifestreamStatus.IsBusy", presence);
        Assert.Contains("(ConditionFlag.Casting, \"casting\")", presence);
        var gate = ReadRepositorySource("Services", "DadCoordinatorTravelRules.cs");
        Assert.Contains("WaitWithoutIdleProof(\"Waiting for Lifestream to be available and idle", gate);
        Assert.Contains("now - safeIdleSinceUtc.Value < AcceptedIdleRetryDelay", gate);
        Assert.DoesNotContain("MaxChangeWorldAttempts", gate);
        Assert.DoesNotContain("AcceptedRecoveryTimeout", gate);
        var returnHome = ReadRepositorySource("Services", "DadHomeWorldReturnRules.cs");
        Assert.DoesNotContain("DadClientTravelGate.RetryInterval", returnHome);
        Assert.DoesNotContain("DadClientTravelGate.MaxChangeWorldAttempts", returnHome);
        Assert.Contains("currentTravelAssignment = null;", presence);
        Assert.Contains("if (assignment == null || target == null)", presence);
        Assert.DoesNotContain("lifestream.Cancel", gate);
        Assert.DoesNotContain("Lifestream.Abort", gate);
    }

    [Fact]
    public void ScheduledDutyExitRetryUsesStructuredEvidenceAndNormalAdmissionAndSkipPipeline()
    {
        var executor = ReadRepositorySource("Services", "DadPremadeDutyExecutor.cs");
        var exit = executor.IndexOf("exitDecision.Disposition == DadDutyExitDisposition.Abandoned", StringComparison.Ordinal);
        var evidence = executor.IndexOf("status.DutyExitedWithoutCompletion = true;", exit, StringComparison.Ordinal);
        Assert.True(exit >= 0 && evidence > exit);
        var coordinator = ReadRepositorySource("Services", "DadCoordinatorService.cs");
        Assert.Contains("workerStatus.StepResult.ExecutorStatus.DutyExitedWithoutCompletion", coordinator);
        Assert.Contains("uncompletedDutyExitFailures == failures.Count", coordinator);
        Assert.Contains("result.ExecutorStatus.DutyExitedWithoutCompletion = dutyExitedWithoutCompletion;", coordinator);
        var scheduler = ReadRepositorySource("Services", "DadSchedulerService.cs");
        Assert.Contains("DadScheduleDutyExitRetryRules.Reserve(state, run, now)", scheduler);
        Assert.Contains("GetAdmissionBlocker(localDutySupport: false)", scheduler);
        Assert.Contains("characterIntelligenceService.RequestPeerSnapshots();", scheduler);
        var pending = scheduler.IndexOf("if (state.DutyExitRetryPendingSinceUtc.HasValue &&", StringComparison.Ordinal);
        var next = scheduler.IndexOf("var run = ResolveScheduleDadRunResult", pending, StringComparison.Ordinal);
        Assert.Contains("MaterializeScheduleEntryJob(schedule, state, now);", scheduler[pending..next]);
        var selection = scheduler.IndexOf("DadScheduleDutyExitRetryRules.SameSelection", StringComparison.Ordinal);
        var start = scheduler.IndexOf("() => StartPreset(group, preview, nextJob.DryRun, nextJob)", selection, StringComparison.Ordinal);
        Assert.True(selection >= 0 && start > selection);
        Assert.Contains("var levelSeek = EvaluateLevelSeek(group, plannerRequestPreview);", scheduler);
        Assert.Contains("TryBeginDailyRewardPreflight(frozenLevelSeekGroup)", scheduler);
        Assert.Contains("scheduler.HasPendingDutyExitRetry", ReadRepositorySource("Services", "DadRuntimeHandlers.cs"));
    }

    [Fact]
    public void SuccessfulRunCompletionRequiresFreshPerRunPartyBoundaryProof()
    {
        var source = ReadRepositorySource("Services", "DadCoordinatorService.cs");
        Assert.Contains("DadLifecycleCleanupRules.ResolveCoordinatorModulePhase(", source);
        Assert.DoesNotContain("CurrentResult.Phase = result.ExecutorStatus.Phase;", source);
        var completion = source.IndexOf("private void CompleteRun()", StringComparison.Ordinal);
        var guard = source.IndexOf("if (!successfulPartyBoundarySettled)", completion, StringComparison.Ordinal);
        var finalization = source.IndexOf("FinalizeRun(DadRunStatus.Completed", completion, StringComparison.Ordinal);
        Assert.True(completion >= 0 && guard > completion && finalization > guard);
        Assert.True(source.Split("successfulPartyBoundarySettled = false;", StringSplitOptions.None).Length >= 3);
        var teardown = source.IndexOf("private void UpdatePartyTeardown()", StringComparison.Ordinal);
        var aggregate = source.IndexOf("if (aggregate.Success)", teardown, StringComparison.Ordinal);
        var proof = source.IndexOf("successfulPartyBoundarySettled = true;", aggregate, StringComparison.Ordinal);
        var terminal = source.IndexOf("Transition(DadRunPhase.Finalizing", aggregate, StringComparison.Ordinal);
        Assert.True(teardown >= 0 && aggregate > teardown && proof > aggregate && terminal > proof);
    }

    [Fact]
    public void AbandonedDutyKeepsAuthenticatedRunOwnershipThroughExistingExactTeardown()
    {
        var source = ReadRepositorySource("Services", "DadCoordinatorService.cs");
        Assert.Contains("if (TryBeginDutyExitRetryTeardown(result))", source);
        Assert.Contains("if (pendingDutyExitFailure != null)", source);
        var begin = source.IndexOf("private bool TryBeginDutyExitRetryTeardown", StringComparison.Ordinal);
        var end = source.IndexOf("private void FinishSuccessfulWork", begin, StringComparison.Ordinal);
        var cleanup = source[begin..end];
        Assert.Contains("DadScheduleDutyExitRetryRules.RequiresPartyTeardownBeforeRetry", cleanup);
        Assert.Contains("DadClock.UtcNow - failure.StartedAtUtc >= DadScheduleDutyExitRetryRules.ReadinessBudget", cleanup);
        Assert.Contains("CurrentResult.Phase == DadRunPhase.Finalizing && successfulPartyBoundarySettled", cleanup);
        Assert.Contains("CurrentResult.CurrentExecutorStatus.DutyExitPartyTeardownCompleted = true;", cleanup);
        Assert.Contains("FinalizeRun(failure.Status", cleanup);
        Assert.Contains("UpdatePartyTeardown();", cleanup);
        Assert.Contains("BeginPartyTeardown(", cleanup);
        Assert.DoesNotContain("DadRunStatus.Completed", cleanup);
        Assert.DoesNotContain("HandleCancelRun", cleanup);
        Assert.DoesNotContain("HandleWakeRequest", cleanup);
        Assert.True(source.Split("pendingDutyExitFailure = null;", StringSplitOptions.None).Length >= 3);
    }

    [Fact]
    public void TerminalPlannerCleanupSettlesWakeOwnershipEvenWithoutEarlyAssignments()
    {
        var source = ReadRepositorySource("Services", "DadSchedulerService.cs");
        var start = source.IndexOf("private void UpdateCompletedPlannerCleanup(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("private DadScheduledCrewJob? FindEquivalentActiveOrPendingJob", start, StringComparison.Ordinal);
        var cleanup = source[start..end];
        Assert.DoesNotContain("frozenEarlyAssignments.Count == 0", cleanup);
        Assert.Contains("!visibleRun.IsTerminal", cleanup);
        Assert.Contains("visibleRun.RequestId, frozenPlannerRequest.RequestId", cleanup);
        const string settle = "CancelNonTerminalTakeovers(reason, retainVisitedWorld: visibleRun.Status == DadRunStatus.Completed);";
        Assert.Contains(settle, cleanup);
        Assert.Contains("bool retainVisitedWorld = false", source);
        Assert.True(cleanup.IndexOf(settle, StringComparison.Ordinal) <
                    cleanup.IndexOf("frozenPlannerRequest = null;", StringComparison.Ordinal));
        Assert.Contains("CanStartNextQueuedJob(HasPendingCleanup)", source);
    }

    [Fact]
    public void ClientDutySupportPermissionIsWiredThroughUiQueueScheduleAndExactOwnedWake()
    {
        var plugin = ReadRepositorySource("Plugin.cs");
        var scheduler = ReadRepositorySource("Services", "DadSchedulerService.cs");
        var window = ReadRepositorySource("Windows", "MainWindow.cs");
        var handlers = ReadRepositorySource("Services", "DadRuntimeHandlers.cs");
        var headless = ReadRepositorySource("Headless", "RuntimeNode.cs");

        Assert.Contains("ConfigureLocalDutySupportAdmission(GetLocalDutySupportAdmissionBlocker)", plugin);
        Assert.Contains("ConfigureLocalDutySupportAdmission", headless);
        Assert.Contains("CanRunScheduleHere(schedule)", window);
        Assert.Contains("CanRunPresetHere(selectedGroup)", window);
        Assert.Contains(".Where(CanRunScheduleHere)", scheduler);
        Assert.Contains(".Where(CanRunPresetHere)", scheduler);
        Assert.Contains("DadLocalDutySupportRules.CanRunQueuedJob(", scheduler);
        Assert.Contains("if (!CanRunScheduleHere(schedule))", scheduler);
        Assert.Contains("HasLocalDutySupportSchedulerWork", handlers);
        Assert.Contains("DadRuntimeHandlers.UpdateWakeTakeover(", plugin);
        Assert.Contains("DadRuntimeHandlers.UpdateWakeTakeover(", headless);
        Assert.Contains("OwnsLocalDutySupportTakeover(wake.GetActiveStatus()?.SchedulerRunId)", handlers);
        Assert.Contains("currentState.SchedulerRunId, schedulerRunId", scheduler);
    }

    [Fact]
    public void CoordinatorCuratesRunStartPoolBeforePlanningAndManifestBinding()
    {
        var source = ReadRepositorySource("Services", "DadCoordinatorService.cs");
        var rawRefresh = source.IndexOf(
            "var rawPool = characterIntelligenceService.RefreshLocalCharacterPool(\"run-start\", logRefresh: false);",
            StringComparison.Ordinal);
        var curatedPool = source.IndexOf(
            "var pool = rosterCatalogService.BuildCuratedPool(rawPool);",
            rawRefresh,
            StringComparison.Ordinal);
        var planning = source.IndexOf(
            "plannerService.BuildPlan(",
            curatedPool,
            StringComparison.Ordinal);
        var manifestBinding = source.IndexOf(
            "var onlineParticipants = BuildOnlineParticipantSet(pool, liveCoordinatorTruth);",
            planning,
            StringComparison.Ordinal);
        var dependencyBinding = source.IndexOf(
            "var currentParticipants = BuildOnlineParticipantSet(pool, liveCoordinatorTruth);",
            manifestBinding,
            StringComparison.Ordinal);

        Assert.True(rawRefresh >= 0);
        Assert.True(curatedPool > rawRefresh);
        Assert.True(planning > curatedPool);
        Assert.True(manifestBinding > planning);
        Assert.True(dependencyBinding > manifestBinding);
        Assert.Contains(
            "private readonly DadRosterCatalogService rosterCatalogService;",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void PartyFinderObservesExactlyOneVisibleRendererListAndNeverScansNativeListingIds()
    {
        var source = ReadRepositorySource("Services", "DadAlliancePartyFinderNativeGateway.cs");
        var standardView = source.IndexOf(
            "ReadListingView(main->StandardViewList)",
            StringComparison.Ordinal);
        var compactView = source.IndexOf(
            "ReadListingView(main->CompactViewList)",
            standardView,
            StringComparison.Ordinal);
        var reader = source.IndexOf(
            "private static DadAlliancePfListingViewSnapshot ReadListingView(",
            compactView,
            StringComparison.Ordinal);
        var ownerNode = source.IndexOf(
            "var root = (AtkResNode*)list->OwnerNode;",
            reader,
            StringComparison.Ordinal);
        var rendererIndex = source.IndexOf(
            "renderer->ListItemIndex,",
            ownerNode,
            StringComparison.Ordinal);
        var recruiterNode = source.IndexOf(
            "renderer->GetTextNodeById(ListingRecruiterTextNodeId)",
            rendererIndex,
            StringComparison.Ordinal);
        var seString = source.IndexOf(
            "ReadSeStringNullTerminated((nint)value)",
            recruiterNode,
            StringComparison.Ordinal);

        Assert.True(standardView >= 0);
        Assert.True(compactView > standardView);
        Assert.True(reader > compactView);
        Assert.True(ownerNode > reader);
        Assert.True(rendererIndex > ownerNode);
        Assert.True(recruiterNode > rendererIndex);
        Assert.True(seString > recruiterNode);
        Assert.Contains(
            "private const uint ListingRecruiterTextNodeId = 28;",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "if (standardReady == compactReady)",
            ReadRepositorySource("Services", "DadAlliancePartyFinderJoinFlow.cs"),
            StringComparison.Ordinal);
        Assert.DoesNotContain("ListingIds", source, StringComparison.Ordinal);
        Assert.DoesNotContain("PopulateListingData", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ReadNativeListingView", source, StringComparison.Ordinal);
    }

    [Fact]
    public void SchedulerReevaluatesFrozenLevelSeekAfterReadinessAndJobAcknowledgementBeforeDispatch()
    {
        var source = ReadRepositorySource("Services", "DadSchedulerService.cs");
        var initialDailyPreflight = source.IndexOf(
            "if (TryBeginDailyRewardPreflight(effectiveGroup))",
            StringComparison.Ordinal);
        var initialLevelSeekSkip = source.IndexOf(
            "if (levelSeek.ShouldSkip)",
            StringComparison.Ordinal);
        var acknowledgement = source.IndexOf(
            "if (!assignmentsAcknowledged)",
            StringComparison.Ordinal);
        var postWakeCheck = source.IndexOf(
            "if (TrySkipSatisfiedPostWakeLevelTargets())",
            acknowledgement,
            StringComparison.Ordinal);
        var deferredDailyPreflight = source.IndexOf(
            "TryBeginDailyRewardPreflight(frozenLevelSeekGroup)",
            postWakeCheck,
            StringComparison.Ordinal);
        var plannerDispatch = source.IndexOf(
            "if (!DadSchedulerRoutingRules.TryInvokeCallback(",
            postWakeCheck,
            StringComparison.Ordinal);

        Assert.True(initialDailyPreflight >= 0);
        Assert.True(initialLevelSeekSkip >= 0);
        Assert.True(initialDailyPreflight > initialLevelSeekSkip);
        Assert.DoesNotContain("frozenLevelSeekGroup == null",
            source[..source.IndexOf("private DadSchedulerPresetState StartLevelingOperation(", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.True(acknowledgement >= 0);
        Assert.True(postWakeCheck > acknowledgement);
        Assert.True(deferredDailyPreflight > postWakeCheck);
        Assert.True(plannerDispatch > postWakeCheck);
        Assert.True(plannerDispatch > deferredDailyPreflight);
        Assert.Contains("if (dailyRewardPreflightAttempted)", source, StringComparison.Ordinal);
        Assert.Contains("dailyRewardPreflightAttempted = true;", source, StringComparison.Ordinal);
        Assert.Contains(
            "characterIntelligenceService.RequestPeerSnapshots()",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "DadLevelSeekEvaluationRules.Evaluate(",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void SchedulerDispatchesPreparedCrewBeforeOrdinaryStrictRevalidation()
    {
        var source = ReadRepositorySource("Services", "DadSchedulerService.cs");
        var acknowledgement = source.IndexOf(
            "if (!assignmentsAcknowledged)",
            StringComparison.Ordinal);
        var autoPartyAuthorization = source.IndexOf(
            "var autoPartyAuthorization = autoPartyAuthorizationGate?.Invoke(frozenPlannerRequest)",
            acknowledgement,
            StringComparison.Ordinal);
        var deniedAuthorization = source.IndexOf(
            "if (autoPartyAuthorization.State == DadAutoPartyAuthorizationState.Denied)",
            autoPartyAuthorization,
            StringComparison.Ordinal);
        var preparedCrewDispatch = source.IndexOf(
            "if (TryStartPreparedCrewFormation())",
            deniedAuthorization,
            StringComparison.Ordinal);
        var strictPreview = source.IndexOf(
            "() => plannerPreviewBuilder(currentState.GroupId)",
            preparedCrewDispatch,
            StringComparison.Ordinal);
        var frozenContract = source.IndexOf(
            "DadSchedulerRoutingRules.MatchesFrozenRequestContract(",
            strictPreview,
            StringComparison.Ordinal);
        var ordinaryStart = source.IndexOf(
            "() => startPlannerRequest(strictRequest, repeatBoundary)",
            frozenContract,
            StringComparison.Ordinal);

        Assert.True(acknowledgement >= 0);
        Assert.True(autoPartyAuthorization > acknowledgement);
        Assert.True(deniedAuthorization > autoPartyAuthorization);
        Assert.True(preparedCrewDispatch > deniedAuthorization);
        Assert.True(strictPreview > preparedCrewDispatch);
        Assert.True(frozenContract > strictPreview);
        Assert.True(ordinaryStart > frozenContract);
        Assert.Equal(1, source.Split("if (TryStartPreparedCrewFormation())", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void AlliancePartyFinderRetainsExactOwnedListingAfterCrewVerification()
    {
        var source = ReadRepositorySource("Services", "DadAlliancePartyFinderService.cs");
        var verification = source.IndexOf(
            "if (successful == coordinatorTargets.Count && successful > 0)",
            StringComparison.Ordinal);
        var nextMethod = source.IndexOf(
            "private void UpdateRemoteHostCoordinator",
            verification,
            StringComparison.Ordinal);
        var verificationBranch = source[verification..nextMethod];

        Assert.True(verification >= 0);
        Assert.True(nextMethod > verification);
        Assert.Contains("status.State = DadAllianceRecruitmentState.Complete;", verificationBranch, StringComparison.Ordinal);
        Assert.Contains("status.OwnsRecruitment = true;", verificationBranch, StringComparison.Ordinal);
        Assert.Contains("retaining the owned recruitment for operator Stop.", verificationBranch, StringComparison.Ordinal);
        Assert.DoesNotContain("BeginCoordinatorCleanup(", verificationBranch, StringComparison.Ordinal);
        Assert.DoesNotContain("QueueDiscordCleanup()", verificationBranch, StringComparison.Ordinal);
    }

    [Fact]
    public void CoordinatorRefreshesAggregateEvidenceBeforePostRunStopDecision()
    {
        var source = ReadRepositorySource("Services", "DadCoordinatorService.cs");
        var loop = source.IndexOf(
            "private bool TryContinueStopPolicyLoop",
            StringComparison.Ordinal);
        var refresh = source.IndexOf(
            "RefreshStopProgressSummary(activePlan, refreshPool: true);",
            loop,
            StringComparison.Ordinal);
        var stopDecision = source.IndexOf(
            "if (stopProgress.StopReached)",
            refresh,
            StringComparison.Ordinal);
        var aggregateEvaluation = source.IndexOf(
            "DadResolvedLevelTargetRules.Evaluate(policy, pool)",
            StringComparison.Ordinal);

        Assert.True(loop >= 0);
        Assert.True(refresh > loop);
        Assert.True(stopDecision > refresh);
        Assert.True(aggregateEvaluation >= 0);
    }

    [Fact]
    public void CoordinatorCachesWorkerRetriesAndBuildsRepeatIdentityFromStartedAttempt()
    {
        var source = ReadRepositorySource("Services", "DadCoordinatorService.cs");
        var dispatchStart = source.IndexOf(
            "private void DispatchWorkerExecution",
            StringComparison.Ordinal);

        Assert.True(dispatchStart >= 0);
        var dispatchEnd = source.IndexOf(
            "private void UpdateWorkerExecution",
            dispatchStart,
            StringComparison.Ordinal);

        Assert.True(dispatchEnd > dispatchStart);
        var dispatch = source[dispatchStart..dispatchEnd];
        Assert.Contains(
            "if (!workerCommands.TryGetValue(participant.WorkerSessionId.Value, out var command))",
            dispatch,
            StringComparison.Ordinal);
        Assert.Contains("CommandId = DadWorkerCommandIdentityRules.Build(", dispatch, StringComparison.Ordinal);
        Assert.Contains("stopProgress.StartedRuns)", dispatch, StringComparison.Ordinal);
    }

    [Fact]
    public void PlannerActionsKeepDirectSchedulerAndCancellationOwnersSeparate()
    {
        var windowSource = ReadRepositorySource("Windows", "MainWindow.cs");
        var actionStart = windowSource.IndexOf(
            "private void DrawPlannerActionStrip(",
            StringComparison.Ordinal);
        var cancelOwnerStart = windowSource.IndexOf(
            "private void CancelOwnedOperation(",
            actionStart,
            StringComparison.Ordinal);
        var actionEnd = cancelOwnerStart;
        var action = windowSource[actionStart..actionEnd];

        var directLabel = action.IndexOf("Run now — online participants", StringComparison.Ordinal);
        var directStart = action.IndexOf("RunOnlineParticipants();", directLabel, StringComparison.Ordinal);
        var schedulerLabel = action.IndexOf("Wake/relog and run", directStart, StringComparison.Ordinal);
        var schedulerStart = action.IndexOf(
            "EnqueueSelectedPreset(DadSchedulerJobType.ScheduledPreset",
            schedulerLabel,
            StringComparison.Ordinal);
        var ownerAwareCancel = action.IndexOf(
            "CancelPresetOperation();",
            StringComparison.Ordinal);

        Assert.True(actionStart >= 0);
        Assert.True(actionEnd > actionStart);
        Assert.True(directLabel >= 0);
        Assert.True(directStart > directLabel);
        Assert.True(schedulerLabel > directStart);
        Assert.True(schedulerStart > schedulerLabel);
        Assert.Contains("plugin.SchedulerService.CanRunPresetHere(selectedGroup) &&", action, StringComparison.Ordinal);
        Assert.Contains("!cancellationCleanupPending", action, StringComparison.Ordinal);
        Assert.Contains("visibleCoordinatorCleanupPending", action, StringComparison.Ordinal);
        Assert.Contains("DadRunCancellationState.Cancelling", action, StringComparison.Ordinal);
        Assert.Contains("Cancel preset operation", action, StringComparison.Ordinal);
        Assert.True(ownerAwareCancel > schedulerStart);

        // Body and collapsed-title actions share fresh admission checks; scheduler
        // dispatch remains in the separate Wake/relog action above.
        var sharedStart = windowSource.IndexOf("private (bool CanRun, bool CanCancel,", actionStart, StringComparison.Ordinal);
        Assert.True(sharedStart > actionStart && sharedStart < cancelOwnerStart);
        var sharedActions = windowSource[sharedStart..cancelOwnerStart];
        Assert.Contains("if (CurrentPlannerActions().CanRun) plugin.StartPlannerRunFromShell();", sharedActions, StringComparison.Ordinal);
        Assert.Matches(@"Click = button => \{ if \(button == ImGuiMouseButton\.Left\) CancelPresetOperation\(\); \},\s+ShowTooltip = .*CurrentPlannerActions\(includeRunPreview: false\)\.CancelTooltip", windowSource);
        Assert.Contains("var preview = includeRunPreview ? plugin.BuildPlannerRunRequestPreview() : null;", sharedActions, StringComparison.Ordinal);
        Assert.Contains("var actions = CurrentPlannerActions(includeRunPreview: false);", sharedActions, StringComparison.Ordinal);
        Assert.Contains("if (actions.CanCancel) CancelOwnedOperation(actions.Job, \"Planner\");", sharedActions, StringComparison.Ordinal);
        Assert.Contains("HasPendingCancellationCleanup", sharedActions, StringComparison.Ordinal);
        Assert.Contains("DadRunCancellationState.Cancelling", sharedActions, StringComparison.Ordinal);
        Assert.Contains("!IsPlannerLocked(runState)", sharedActions, StringComparison.Ordinal);
        Assert.Contains("preview.CanStart", sharedActions, StringComparison.Ordinal);
        Assert.DoesNotContain("EnqueueSelectedPreset", sharedActions, StringComparison.Ordinal);

        var cancelOwnerEnd = windowSource.IndexOf(
            "private static string ResolveSchedulerJobPhase(",
            cancelOwnerStart,
            StringComparison.Ordinal);
        var cancelOwner = windowSource[cancelOwnerStart..cancelOwnerEnd];
        var exactSchedulerOwner = cancelOwner.IndexOf(
            "GetQueueSnapshot().ActiveJob ?? fallbackSchedulerJob",
            StringComparison.Ordinal);
        var exactJobId = cancelOwner.IndexOf(
            "JobId = schedulerJob.JobId",
            exactSchedulerOwner,
            StringComparison.Ordinal);
        var directCancel = cancelOwner.IndexOf(
            "plugin.CancelActiveRunFromShell();",
            StringComparison.Ordinal);

        Assert.True(cancelOwnerStart > actionStart);
        Assert.True(cancelOwnerEnd > cancelOwnerStart);
        Assert.True(exactSchedulerOwner >= 0);
        Assert.True(exactJobId > exactSchedulerOwner);
        Assert.True(directCancel >= 0);

        var shellHeaderStart = windowSource.IndexOf("private void DrawShellHeader(", StringComparison.Ordinal);
        var activeBannerStart = windowSource.IndexOf(
            "private void DrawActiveRunBanner(",
            shellHeaderStart,
            StringComparison.Ordinal);
        var configurationWarningStart = windowSource.IndexOf(
            "private void DrawConfigurationPersistenceWarning(",
            activeBannerStart,
            StringComparison.Ordinal);
        var shellHeader = windowSource[shellHeaderStart..activeBannerStart];
        var activeBanner = windowSource[activeBannerStart..configurationWarningStart];

        // The retained header contains navigation; cancellation remains in the
        // active-run banner and the independently guarded Planner action strip.
        Assert.DoesNotContain("CancelOwnedOperation(", shellHeader, StringComparison.Ordinal);
        Assert.Contains("CancelOwnedOperation();", activeBanner, StringComparison.Ordinal);
        Assert.DoesNotContain("CancelActiveRunFromShell", shellHeader, StringComparison.Ordinal);
        Assert.DoesNotContain("CancelActiveRunFromShell", activeBanner, StringComparison.Ordinal);

        var pluginSource = ReadRepositorySource("Plugin.cs");
        var enqueueStart = pluginSource.IndexOf(
            "public string EnqueueScheduledPresetFromJson(",
            StringComparison.Ordinal);
        var enqueueEnd = pluginSource.IndexOf(
            "public string CancelScheduledJobFromJson(",
            enqueueStart,
            StringComparison.Ordinal);
        var enqueue = pluginSource[enqueueStart..enqueueEnd];
        var clientGuard = enqueue.IndexOf("if (!Configuration.RunAsServerDad &&", StringComparison.Ordinal);
        var queueMutation = enqueue.IndexOf(
            "SchedulerService.EnqueueScheduledPresetWithDisposition(group, request)",
            StringComparison.Ordinal);

        Assert.True(clientGuard >= 0);
        Assert.True(queueMutation > clientGuard);
        Assert.Contains("request.JobType != DadSchedulerJobType.ScheduledPreset", enqueue, StringComparison.Ordinal);
        Assert.Contains("!SchedulerService.CanRunPresetHere(group)", enqueue, StringComparison.Ordinal);
        Assert.Contains("DadLocalDutySupportRules.CoordinatorOnlyReason", enqueue, StringComparison.Ordinal);

        var directMethodStart = pluginSource.IndexOf(
            "public DadRunResult StartPlannerRunFromShell()",
            StringComparison.Ordinal);
        var directMethodEnd = pluginSource.IndexOf(
            "private DadPlannerRunRequestPreview? BuildSchedulerPlannerPreview(",
            directMethodStart,
            StringComparison.Ordinal);
        var directMethod = pluginSource[directMethodStart..directMethodEnd];

        Assert.Contains(
            "StartDemoRunFromShell(\"Planner run\", requestPreview.Request)",
            directMethod,
            StringComparison.Ordinal);
        Assert.Contains("HasPendingCancellationCleanup", directMethod, StringComparison.Ordinal);
        Assert.DoesNotContain("EnqueueScheduledPreset", directMethod, StringComparison.Ordinal);

        var coordinatorSource = ReadRepositorySource("Services", "DadCoordinatorService.cs");
        var coordinatorStart = coordinatorSource.IndexOf(
            "private DadRunResult StartTasksCore(",
            StringComparison.Ordinal);
        var dependencyGate = coordinatorSource.IndexOf(
            "presenceService.BuildSnapshotCopy().Dependencies.IsReady",
            coordinatorStart,
            StringComparison.Ordinal);
        var cleanupGate = coordinatorSource.IndexOf(
            "if (HasPendingCancellationCleanup)",
            coordinatorStart,
            StringComparison.Ordinal);

        Assert.True(cleanupGate > coordinatorStart);
        Assert.True(dependencyGate > cleanupGate);
        Assert.Contains(
            "status == DadRunStatus.Cancelled && HasPendingCancellationCleanup",
            coordinatorSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "CurrentResult.CancellationState = DadRunCancellationState.Finalized;",
            coordinatorSource,
            StringComparison.Ordinal);
    }

    private static string ReadRepositorySource(params string[] pathParts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "dad.csproj")))
            directory = directory.Parent;
        var repositoryRoot = directory?.FullName ?? throw new DirectoryNotFoundException(
            "Could not locate the Dad repository root from the test output directory.");
        return File.ReadAllText(Path.Combine([repositoryRoot, .. pathParts]));
    }
}
