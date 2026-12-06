using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using dad.Models;

namespace dad.Services;

public sealed class DadPresenceService
{
    private readonly Configuration configuration;
    private readonly ConfigManager configManager;
    private readonly DadVermaxionIpcService vermaxion;
    private readonly DadAutoRetainerIpcService autoRetainer;
    private readonly DadLifestreamIpcService lifestream;
    private readonly InfoProxyPartyInviteGateway partyInviteGateway;
    private readonly DadPartyTeardownService partyTeardownService;
    private readonly DadRequestedJobPreparationGate requestedJobPreparationGate;
    private readonly IDadClassJobGearsetGateway classJobGearsetGateway;
    private readonly IPluginLog log;
    private readonly Func<DadLiveRuntimeObservation> observeLiveRuntime;
    private DadCombatRotationService? combatRotationService;
    private Func<DadWorkerSessionId, DadParticipantSnapshot?> participantResolver = static _ => null;
    private Func<DadDependencySnapshot> dependencySnapshotProvider = static () => DadDependencySnapshot.CreateChecking();
    private Func<DadAutoPartyLanPresence> autoPartyPresenceProvider = static () => new();
    private Func<bool> lootGoblinReadinessProvider = static () => false;
    private string currentRunId = string.Empty;
    private DadWorkerSessionId currentAuthorityWorkerSessionId = new(string.Empty);
    private DadAuthorityMode currentAuthorityMode = DadAuthorityMode.ServerDad;
    private DadAccountKey requiredAccountKey = new(string.Empty);
    private DadCharacterKey requiredCharacterKey = new(string.Empty);
    private ulong requiredContentId;
    private string assignedSlotId = string.Empty;
    private DadRequestedJobPreparationKey? requestedJobPreparationKey;
    private string lastRequestedJobPreparationTransition = string.Empty;
    private DateTime? lastRequestedJobCharacterWindowOpenAtUtc;
    private readonly DadImmutableCommandRegistry assignmentCommandRegistry = new();
    private readonly DadImmutableCommandRegistry travelTargetCommandRegistry = new();
    private readonly DadRunCancellationLedger cancelledAssignmentRuns = new(StringComparer.Ordinal);
    private readonly DadClientTravelGate clientTravelGate = new();
    private Func<DadAccountKey, DadOceTravelCapacityProof> oceTravelCapacityProofProvider = static account => new DadOceTravelCapacityProof
    {
        AccountKey = account,
        Summary = "Local XADB OCE capacity proof provider is not configured.",
    };
    private DadWakeRequestDto? currentTravelAssignment;
    private DadOceTravelCapacityProof? cachedOceTravelCapacityProof;
    private DateTime nextOceTravelCapacityRefreshUtc = DateTime.MinValue;
    private string lastTravelTransition = string.Empty;
    private string partyTeardownRunId = string.Empty;
    private string partyTeardownInstructionPayload = string.Empty;
    private DateTime? partyTeardownRetryAtUtc;
    private DateTime? partyTeardownIdentityWaitStartedUtc;
    private string partyTeardownIdentityWaitPayload = string.Empty;
    private string authenticatedAutoPartyRunId = string.Empty;
    private string authenticatedAutoPartySlotId = string.Empty;
    private bool requestedJobPreparationBypassesPostAr;

    internal DadPresenceService(
        Configuration configuration,
        ConfigManager configManager,
        DadVermaxionIpcService vermaxion,
        DadAutoRetainerIpcService autoRetainer,
        DadLifestreamIpcService lifestream,
        InfoProxyPartyInviteGateway partyInviteGateway,
        DadPartyTeardownService partyTeardownService,
        DadRequestedJobPreparationGate requestedJobPreparationGate,
        IDadClassJobGearsetGateway classJobGearsetGateway,
        IPluginLog log,
        Func<DadLiveRuntimeObservation>? observeLiveRuntime = null)
    {
        this.configuration = configuration;
        this.configManager = configManager;
        this.vermaxion = vermaxion;
        this.autoRetainer = autoRetainer;
        this.lifestream = lifestream;
        this.partyInviteGateway = partyInviteGateway;
        this.partyTeardownService = partyTeardownService;
        this.requestedJobPreparationGate = requestedJobPreparationGate;
        this.classJobGearsetGateway = classJobGearsetGateway;
        this.log = log;
        this.observeLiveRuntime = observeLiveRuntime ?? CaptureLiveRuntime;
        ClientInstanceId = $"dad-{Environment.ProcessId:X}-{Guid.NewGuid():N}"[..16];
        WorkerSessionId = ClientInstanceId;
        CurrentParticipant = new DadParticipantSnapshot
        {
            ClientInstanceId = ClientInstanceId,
            WorkerSessionId = WorkerSessionId,
            MachineName = Environment.MachineName,
            ProcessId = Environment.ProcessId,
            WorkerRole = GetConfiguredWorkerRole(),
            State = DadParticipantState.Idle,
            ManagedAccountKey = DadSchedulerRoutingRules.ResolveStableClientAccount(configuration.ClientAccountId),
            StatusText = "Waiting for first local snapshot.",
        };
    }

    public string ClientInstanceId { get; }

    public DadWorkerSessionId WorkerSessionId { get; }

    public DadParticipantSnapshot CurrentParticipant { get; private set; }

    public void ConfigureParticipantResolver(Func<DadWorkerSessionId, DadParticipantSnapshot?> resolver)
        => participantResolver = resolver ?? (static _ => null);

    public void ConfigureDependencySnapshotProvider(Func<DadDependencySnapshot> provider)
        => dependencySnapshotProvider = provider ?? (static () => DadDependencySnapshot.CreateChecking());

    public void ConfigureAutoPartyPresenceProvider(Func<DadAutoPartyLanPresence> provider)
        => autoPartyPresenceProvider = provider ?? (static () => new DadAutoPartyLanPresence());

    public void ConfigureLootGoblinReadinessProvider(Func<bool> provider)
        => lootGoblinReadinessProvider = provider ?? (static () => false);

    public void ConfigureOceTravelCapacityProofProvider(Func<DadAccountKey, DadOceTravelCapacityProof> provider)
        => oceTravelCapacityProofProvider = provider ?? oceTravelCapacityProofProvider;

    internal void ConfigureCombatRotationService(DadCombatRotationService service)
        => combatRotationService = service;

    internal void ObserveAuthenticatedAutoPartyWake(string runId, string slotId)
    {
        if (string.IsNullOrWhiteSpace(runId) || string.IsNullOrWhiteSpace(slotId))
            return;
        authenticatedAutoPartyRunId = runId.Trim();
        authenticatedAutoPartySlotId = slotId.Trim();
    }

    public void Update(DadCharacterPool pool, string endpoint = "")
    {
        var nowUtc = DadClock.UtcNow;
        // Stored/XADB rows describe the roster, not the character currently loaded in this client.
        // Falling back to one of them would keep a relogging client falsely available under the old identity.
        var observation = observeLiveRuntime();
        var localCharacter = RefreshLocalRuntimeJobTruth(
            pool.Characters.FirstOrDefault(static character => character.Source == DadCharacterSource.LocalRuntime), observation);
        if (localCharacter != null &&
            DadWorldLocationRuntime.TryResolveWorld(localCharacter.WorldId, nowUtc, out var homeLocation))
        {
            localCharacter.DataCenterId = homeLocation.DataCenterId;
            localCharacter.DataCenterName = homeLocation.DataCenterName;
        }
        var currentLocation = observation.CurrentLocation?.Clone();
        var availableCharacterKeys = BuildAvailableCharacterKeys(localCharacter);
        var managedAccountKey = DadSchedulerRoutingRules.ResolveStableClientAccount(configuration.ClientAccountId);
        var managedAccountAlias = configManager.GetCurrentAccountAlias();
        var vermaxionStatus = vermaxion.Inspect();
        var autoRetainerStatus = autoRetainer.Inspect();
        var worldReadyStable = EvaluateBasePostArReady(localCharacter, observation);
        var postArReady = DadExternalAutomationRules.ApplyPostArReadiness(
                              worldReadyStable,
                              vermaxionStatus) &&
                          !autoRetainerStatus.IsSuppressed;
        var workerRole = GetConfiguredWorkerRole();
        var nextState = ResolveParticipantState(localCharacter, postArReady);
        var autoPartyPresence = autoPartyPresenceProvider();

        CurrentParticipant = new DadParticipantSnapshot
        {
            ClientInstanceId = ClientInstanceId,
            WorkerSessionId = WorkerSessionId,
            MachineName = Environment.MachineName,
            ProcessId = Environment.ProcessId,
            Endpoint = endpoint,
            RegisteredIslandId = autoPartyPresence.RegisteredIslandId,
            AutoPartyEndpointFingerprint = autoPartyPresence.EndpointFingerprint,
            AutoPartyPairingHealth = autoPartyPresence.PairingHealth,
            RunId = currentRunId,
            AuthorityMode = currentAuthorityMode,
            Role = CurrentParticipant.Role,
            WorkerRole = workerRole,
            State = nextState,
            ClaimState = CurrentParticipant.ClaimState,
            LeaseState = CurrentParticipant.LeaseState,
            CancellationState = CurrentParticipant.CancellationState,
            IsLocalClient = true,
            IsAuthority = configuration.RunAsServerDad,
            IsAvailable = localCharacter != null,
            IsEligibleForRun = CurrentParticipant.State is not DadParticipantState.Stale,
            PostArReady = postArReady,
            WorldReadyStable = worldReadyStable,
            AutoRetainerAvailable = autoRetainerStatus.Available,
            AutoRetainerBusy = autoRetainerStatus.IsBusy,
            AutoRetainerMultiModeEnabled = autoRetainerStatus.MultiModeEnabled,
            ExternalAutomationHeld = vermaxionStatus.IsHeld,
            ExternalAutomationActivity = vermaxionStatus.Activity,
            ExternalAutomationState = vermaxionStatus.State,
            ExternalAutomationSummary = vermaxionStatus.Summary,
            Dependencies = dependencySnapshotProvider(),
            LastHeartbeatUtc = nowUtc,
            ManagedAccountKey = managedAccountKey,
            ManagedAccountAlias = managedAccountAlias,
            ActiveCharacterKey = new DadCharacterKey(localCharacter?.CharacterKey ?? string.Empty),
            AvailableCharacterKeys = availableCharacterKeys,
            Character = localCharacter?.Clone() ?? new DadAcquiredCharacter
            {
                Source = DadCharacterSource.LocalRuntime,
                Freshness = DadSnapshotFreshness.Unknown,
                Readiness = DadReadinessState.Unknown,
                CharacterKey = string.Empty,
                Blockers = ["No local character snapshot."],
            },
            CurrentLocation = currentLocation,
            AssignedSlotId = assignedSlotId,
            DesiredCharacterKey = requiredCharacterKey.ToString(),
            RequestedJobPreparation = CurrentParticipant.RequestedJobPreparation?.Clone(),
            LeaseIssuedUtc = CurrentParticipant.LeaseIssuedUtc,
            LeaseRenewedUtc = CurrentParticipant.LeaseRenewedUtc,
            LeaseExpiresUtc = CurrentParticipant.LeaseExpiresUtc,
            Warnings = [..CurrentParticipant.Warnings],
            StatusText = BuildStatusText(localCharacter, postArReady, nextState, vermaxionStatus),
        };

        AdvanceCoordinatorTravel(localCharacter, vermaxionStatus, autoRetainerStatus, nowUtc);
        AdvanceRequestedJobPreparation(localCharacter, observation.ObjectTableJobId);
    }

    public void MarkLeader(string runId, DadAuthorityMode authorityMode, string summary)
        => MarkCoordinator(runId, authorityMode, summary);

    public void MarkCoordinator(string runId, DadAuthorityMode authorityMode, string summary)
    {
        if (!string.Equals(currentRunId, runId, StringComparison.Ordinal))
        {
            ResetRequestedJobPreparation();
            ResetClientTravel();
        }

        currentRunId = runId;
        currentAuthorityWorkerSessionId = WorkerSessionId;
        currentAuthorityMode = authorityMode;
        requiredAccountKey = new DadAccountKey(string.Empty);
        requiredCharacterKey = new DadCharacterKey(string.Empty);
        requiredContentId = 0;
        assignedSlotId = string.Empty;
        CurrentParticipant.Role = DadOrchestrationRole.Leader;
        CurrentParticipant.WorkerRole = GetConfiguredWorkerRole();
        CurrentParticipant.State = DadParticipantState.Ready;
        CurrentParticipant.ClaimState = DadClaimState.None;
        CurrentParticipant.LeaseState = DadParticipantLeaseState.None;
        CurrentParticipant.CancellationState = DadRunCancellationState.None;
        CurrentParticipant.IsAuthority = true;
        CurrentParticipant.StatusText = summary;
    }

    internal bool BeginRequestedJobPreparation(
        string runId,
        DadFrozenRunSlot slot,
        out string blocker)
    {
        blocker = string.Empty;
        if (!slot.RequiredJobId.HasValue)
        {
            ResetRequestedJobPreparation();
            return true;
        }

        var key = new DadRequestedJobPreparationKey(
            runId,
            slot.WorkerSessionId,
            slot.SlotId,
            slot.AccountKey,
            slot.CharacterKey,
            slot.ContentId,
            slot.RequiredJobId);
        if (!key.IsValid ||
            !string.Equals(key.WorkerSessionId.Value, WorkerSessionId.Value, StringComparison.Ordinal))
        {
            blocker = $"Requested-job preparation has an invalid or non-local frozen assignment for {slot.SlotId}.";
            return false;
        }

        requiredAccountKey = slot.AccountKey;
        requiredCharacterKey = slot.CharacterKey;
        requiredContentId = slot.ContentId;
        assignedSlotId = slot.SlotId;
        SetRequestedJobPreparation(key);
        return true;
    }

    public void SetLeaderState(string runId, DadParticipantState state, string summary)
    {
        if (!string.Equals(currentRunId, runId, StringComparison.Ordinal))
            currentRunId = runId;

        CurrentParticipant.Role = DadOrchestrationRole.Leader;
        CurrentParticipant.WorkerRole = GetConfiguredWorkerRole();
        CurrentParticipant.State = state;
        CurrentParticipant.StatusText = summary;
    }

    public DadParticipantReadyDto HandleWakeRequest(DadWakeRequestDto request)
    {
        var commandId = $"{request.RunId}:{request.AssignedSlotId}:{WorkerSessionId.Value}:job-assignment";
        var coreRequest = request.Clone();
        coreRequest.CoordinatorTravelTarget = null;
        var payload = DadIpcJson.Serialize(coreRequest);
        var registration = assignmentCommandRegistry.Register(
            commandId,
            payload,
            payload,
            $"{request.AuthorityWorkerSessionId.Value}/{request.AuthorityMode}->{WorkerSessionId.Value}");
        if (registration.Disposition == DadImmutableCommandDisposition.Collision)
        {
            log.Error(
                "[dad] Immutable requested-job assignment collision command={CommandId} originalProducerRoute={OriginalProducerRoute} incomingProducerRoute={IncomingProducerRoute} originalPayload={OriginalPayload} incomingPayload={IncomingPayload}.",
                registration.CommandId,
                registration.OriginalProducerRoute,
                registration.IncomingProducerRoute,
                registration.OriginalPayload,
                registration.IncomingPayload);
            return BuildReadyResponse(
                blockerSummary: $"Immutable requested-job assignment collision for {commandId}.",
                acceptedAssignment: false);
        }

        if (request.CoordinatorTravelTarget != null)
        {
            var target = request.CoordinatorTravelTarget;
            if (!target.IsComplete ||
                !string.Equals(target.RunId, request.RunId, StringComparison.Ordinal) ||
                !TravelTargetMatchesWorldCatalog(target))
            {
                return BuildReadyResponse(
                    blockerSummary: "Slot1 assembly target is incomplete or contradicts the assignment run.",
                    acceptedAssignment: false);
            }

            var travelCommandId = $"{request.RunId}:{request.AssignedSlotId}:{WorkerSessionId.Value}:coordinator-travel-target";
            var targetPayload = DadIpcJson.Serialize(request);
            var travelRegistration = travelTargetCommandRegistry.Register(
                travelCommandId,
                targetPayload,
                targetPayload,
                $"{request.AuthorityWorkerSessionId.Value}/{request.AuthorityMode}->{WorkerSessionId.Value}");
            if (travelRegistration.Disposition == DadImmutableCommandDisposition.Collision)
            {
                log.Error(
                    "[dad] Immutable Slot1 assembly-target collision command={CommandId} originalProducerRoute={OriginalProducerRoute} incomingProducerRoute={IncomingProducerRoute} originalPayload={OriginalPayload} incomingPayload={IncomingPayload}.",
                    travelRegistration.CommandId,
                    travelRegistration.OriginalProducerRoute,
                    travelRegistration.IncomingProducerRoute,
                    travelRegistration.OriginalPayload,
                    travelRegistration.IncomingPayload);
                return BuildReadyResponse(
                    blockerSummary: $"Immutable Slot1 assembly-target collision for {travelCommandId}.",
                    acceptedAssignment: false);
            }
        }

        if (!cancelledAssignmentRuns.CanAccept(request.RunId))
        {
            return BuildReadyResponse(
                blockerSummary: $"Requested-job assignment belongs to cancelled run {request.RunId}.",
                acceptedAssignment: false);
        }

        if (!string.Equals(currentRunId, request.RunId, StringComparison.Ordinal))
        {
            ResetRequestedJobPreparation();
            ResetClientTravel();
        }

        partyInviteGateway.BeginParticipantRun(request.RunId);
        currentRunId = request.RunId;
        currentAuthorityWorkerSessionId = request.AuthorityWorkerSessionId;
        currentAuthorityMode = request.AuthorityMode;
        requiredAccountKey = request.RequiredAccountKey;
        requiredCharacterKey = request.RequiredCharacterKey;
        requiredContentId = request.RequiredContentId;
        assignedSlotId = request.AssignedSlotId;
        requestedJobPreparationBypassesPostAr =
            !request.RequirePostArReady && IsAuthenticatedAutoPartyRun(request.RunId, request.AssignedSlotId);
        if (request.CoordinatorTravelTarget != null)
            currentTravelAssignment = request.Clone();
        CurrentParticipant.Role = DadOrchestrationRole.Participant;
        CurrentParticipant.WorkerRole = GetConfiguredWorkerRole();
        CurrentParticipant.State = DadParticipantState.Assigned;
        CurrentParticipant.ClaimState = DadClaimState.None;
        CurrentParticipant.LeaseState = DadParticipantLeaseState.None;
        CurrentParticipant.CancellationState = DadRunCancellationState.None;

        if (request.RequiredJobId.HasValue)
        {
            var key = new DadRequestedJobPreparationKey(
                request.RunId,
                WorkerSessionId,
                request.AssignedSlotId,
                request.RequiredAccountKey,
                request.RequiredCharacterKey,
                request.RequiredContentId,
                request.RequiredJobId);
            if (!key.IsValid)
            {
                const string invalid = "Requested-job assignment is missing its exact run/session/slot/account/character/Content ID/job identity.";
                AddWarning(invalid);
                CurrentParticipant.StatusText = invalid;
                return BuildReadyResponse(blockerSummary: invalid, acceptedAssignment: false);
            }

            SetRequestedJobPreparation(key);
        }
        else
        {
            ResetRequestedJobPreparation();
        }

        var acceptsAccount = requiredAccountKey.IsEmpty ||
                             string.Equals(CurrentParticipant.ManagedAccountKey, requiredAccountKey.ToString(), StringComparison.OrdinalIgnoreCase);
        var acceptsCharacter = requiredCharacterKey.IsEmpty ||
                               string.Equals(CurrentParticipant.ActiveCharacterKey, requiredCharacterKey.ToString(), StringComparison.OrdinalIgnoreCase);
        var acceptsContentId = request.RequiredContentId == 0 ||
                               CurrentParticipant.Character.ContentId == request.RequiredContentId;

        if (!acceptsAccount)
        {
            var mismatch = $"Wrong account active: need {requiredAccountKey}, have {CurrentParticipant.ManagedAccountKey}.";
            AddWarning(mismatch);
            CurrentParticipant.State = DadParticipantState.Assigned;
            CurrentParticipant.StatusText = mismatch;
            return BuildReadyResponse(blockerSummary: mismatch, acceptedAssignment: true);
        }

        if (!acceptsCharacter || !acceptsContentId)
        {
            var mismatch = $"Waiting for required character {requiredCharacterKey} Content ID {request.RequiredContentId}; " +
                           $"active {CurrentParticipant.ActiveCharacterKey} Content ID {CurrentParticipant.Character.ContentId}.";
            AddWarning(mismatch);
            CurrentParticipant.State = DadParticipantState.WaitingForRequiredCharacter;
            CurrentParticipant.StatusText = mismatch;
            return BuildReadyResponse(blockerSummary: mismatch, acceptedAssignment: true);
        }

        if (request.RequirePostArReady && !CurrentParticipant.PostArReady)
        {
            CurrentParticipant.State = DadParticipantState.WaitingForPostArReady;
            CurrentParticipant.StatusText = "Waiting for post-AR readiness.";
            return BuildReadyResponse(blockerSummary: CurrentParticipant.StatusText, acceptedAssignment: true);
        }

        if (currentTravelAssignment?.CoordinatorTravelTarget is { } travelTarget &&
            !CurrentLocationMatchesTarget(CurrentParticipant.CurrentLocation, travelTarget))
        {
            CurrentParticipant.PostArReady = false;
            CurrentParticipant.State = DadParticipantState.WaitingForPostArReady;
            CurrentParticipant.StatusText =
                $"Waiting for guarded travel and fresh {travelTarget.LocationRequirement} proof at {travelTarget.WorldName} / {travelTarget.DataCenterName} ({travelTarget.RegionName}).";
            return BuildReadyResponse(blockerSummary: CurrentParticipant.StatusText, acceptedAssignment: true);
        }

        if (request.ModuleId == DadModuleId.LootGoblin &&
            DadPlannerSlotRules.IsLeaderSlot(request.AssignedSlotId) &&
            !lootGoblinReadinessProvider())
        {
            CurrentParticipant.State = DadParticipantState.Assigned;
            CurrentParticipant.StatusText = "Frozen Slot1 is waiting for LootGoblin IPC readiness.";
            return BuildReadyResponse(
                blockerSummary: CurrentParticipant.StatusText,
                acceptedAssignment: true);
        }

        CurrentParticipant.State = DadParticipantState.Ready;
        CurrentParticipant.StatusText = "Worker ready for Dad Coordinator lease.";
        return BuildReadyResponse(blockerSummary: string.Empty, acceptedAssignment: true);
    }

    public DadRunStepResultDto HandleAssemblyInstruction(DadAssemblyInstructionDto instruction)
    {
        if (!string.Equals(currentRunId, instruction.RunId, StringComparison.Ordinal))
        {
            return new DadRunStepResultDto
            {
                RunId = instruction.RunId,
                ModuleId = instruction.ModuleId,
                StepName = "Assembly",
                ParticipantState = DadParticipantState.Failed,
                Summary = "Worker run mismatch during assembly.",
                FailureReason = "Assembly instruction targeted a different run.",
            };
        }

        var teardownIdentityWait = CheckPartyTeardownIdentityWait(instruction);
        if (teardownIdentityWait != null)
            return teardownIdentityWait;

        if (instruction.InstructionKind == DadAssemblyInstructionKind.ActivateFrenRider)
        {
            var authorityBlocker = ValidateFrozenPartyInstruction(instruction);
            if (!string.IsNullOrWhiteSpace(authorityBlocker))
                return BuildFrenRiderActivationFailure(instruction, authorityBlocker);
        }

        if (!string.IsNullOrWhiteSpace(instruction.RequiredCharacterKey) &&
            !string.Equals(CurrentParticipant.ActiveCharacterKey, instruction.RequiredCharacterKey.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            var reason = $"Waiting for required character {instruction.RequiredCharacterKey}; active {CurrentParticipant.ActiveCharacterKey}.";
            AddWarning(reason);
            CurrentParticipant.State = DadParticipantState.WaitingForRequiredCharacter;
            CurrentParticipant.StatusText = reason;
            return new DadRunStepResultDto
            {
                RunId = instruction.RunId,
                ModuleId = instruction.ModuleId,
                StepName = "Assembly",
                ParticipantState = CurrentParticipant.State,
                Summary = reason,
                FailureReason = reason,
            };
        }

        if (instruction.InstructionKind is DadAssemblyInstructionKind.FormParty
            or DadAssemblyInstructionKind.JoinParty
            or DadAssemblyInstructionKind.DisbandParty
            or DadAssemblyInstructionKind.LeaveParty)
        {
            var authorityBlocker = ValidateFrozenPartyInstruction(instruction);
            if (!string.IsNullOrWhiteSpace(authorityBlocker))
            {
                return new DadRunStepResultDto
                {
                    RunId = instruction.RunId,
                    ModuleId = instruction.ModuleId,
                    StepName = "Assembly",
                    ParticipantState = DadParticipantState.Failed,
                    Summary = authorityBlocker,
                    FailureReason = authorityBlocker,
                    BlockedReason = authorityBlocker,
                };
            }
        }

        if (instruction.InstructionKind is DadAssemblyInstructionKind.DisbandParty
            or DadAssemblyInstructionKind.LeaveParty)
            return HandlePartyTeardownInstruction(instruction);

        if (instruction.InstructionKind == DadAssemblyInstructionKind.ActivateFrenRider)
            return HandleFrenRiderActivationInstruction(instruction);

        var authenticatedAutoPartyInstruction =
            IsAuthenticatedAutoPartyRun(instruction.RunId, instruction.SlotId);
        if (!CurrentParticipant.PostArReady && !authenticatedAutoPartyInstruction)
        {
            CurrentParticipant.State = DadParticipantState.WaitingForPostArReady;
            CurrentParticipant.StatusText = "Waiting for post-AR readiness.";
            return new DadRunStepResultDto
            {
                RunId = instruction.RunId,
                ModuleId = instruction.ModuleId,
                StepName = "Assembly",
                ParticipantState = CurrentParticipant.State,
                Summary = CurrentParticipant.StatusText,
                FailureReason = CurrentParticipant.StatusText,
            };
        }

        var summary = instruction.Summary;
        if (instruction.InstructionKind == DadAssemblyInstructionKind.FormParty)
            return HandleFormPartyInstruction(instruction, authenticatedAutoPartyInstruction);

        if (instruction.InstructionKind == DadAssemblyInstructionKind.JoinParty)
        {
            var joinResult = TryArmNativePartyInvitationAcceptance(instruction.FrozenInviter);
            if (!joinResult.Success)
            {
                CurrentParticipant.State = DadParticipantState.AssemblyPending;
                CurrentParticipant.StatusText = joinResult.Summary;
                return new DadRunStepResultDto
                {
                    RunId = instruction.RunId,
                    ModuleId = instruction.ModuleId,
                    StepName = "Assembly",
                    ParticipantState = CurrentParticipant.State,
                    Deferred = true,
                    Summary = joinResult.Summary,
                    FailureReason = joinResult.Summary,
                    BlockedReason = joinResult.Summary,
                };
            }

            summary = joinResult.Summary;
        }

        CurrentParticipant.State = DadParticipantState.AssemblyConfirmed;
        CurrentParticipant.StatusText = summary;
        return new DadRunStepResultDto
        {
            RunId = instruction.RunId,
            ModuleId = instruction.ModuleId,
            StepName = "Assembly",
            ParticipantState = CurrentParticipant.State,
            Success = true,
            Summary = summary,
        };
    }

    private DadRunStepResultDto HandleFrenRiderActivationInstruction(DadAssemblyInstructionDto instruction)
    {
        var partyProof = ValidateFrenRiderPartyProof(instruction);
        if (partyProof != null)
            return partyProof;

        if (configuration.CombatRotationMode != DadCombatRotationMode.UseFrenRider)
        {
            return new DadRunStepResultDto
            {
                RunId = instruction.RunId,
                ModuleId = instruction.ModuleId,
                StepName = "GroupReadyFrenRiderNotRequired",
                ParticipantState = DadParticipantState.AssemblyConfirmed,
                Success = true,
                Summary = $"{configuration.CombatRotationMode} mode selected; DAD sent no FrenRider group-ready command.",
            };
        }

        if (combatRotationService == null)
        {
            const string unavailable = "DAD combat-rotation service is unavailable for group-ready FrenRider activation.";
            return new DadRunStepResultDto
            {
                RunId = instruction.RunId,
                ModuleId = instruction.ModuleId,
                StepName = "GroupReadyFrenRider",
                ParticipantState = DadParticipantState.Failed,
                Summary = unavailable,
                FailureReason = unavailable,
                BlockedReason = unavailable,
            };
        }

        var status = combatRotationService.TryEnableFrenRiderAfterGroupReady(
            instruction.RunId,
            instruction.ModuleId,
            DadClock.UtcNow,
            out var summary);
        var succeeded = status is DadFrenRiderEntryEnableStatus.Sent or
            DadFrenRiderEntryEnableStatus.AlreadySent;
        var deferred = status == DadFrenRiderEntryEnableStatus.PendingRetry;
        return new DadRunStepResultDto
        {
            RunId = instruction.RunId,
            ModuleId = instruction.ModuleId,
            StepName = "GroupReadyFrenRider",
            ParticipantState = succeeded
                ? DadParticipantState.AssemblyConfirmed
                : status == DadFrenRiderEntryEnableStatus.Failed
                    ? DadParticipantState.Failed
                    : DadParticipantState.AssemblyPending,
            Success = succeeded,
            Deferred = deferred,
            Summary = summary,
            FailureReason = status == DadFrenRiderEntryEnableStatus.Failed ? summary : string.Empty,
            BlockedReason = succeeded ? string.Empty : summary,
        };
    }

    private DadRunStepResultDto? ValidateFrenRiderPartyProof(DadAssemblyInstructionDto instruction)
    {
        var members = partyInviteGateway.ReadAuthoritativePartyMembersIncludingDuplicates();
        var expectedIds = instruction.InviteTargets
            .Select(static target => target.ContentId)
            .Append(instruction.FrozenInviter.ContentId)
            .ToHashSet();
        var observedIds = members.Select(static member => member.ContentId).ToList();
        var duplicateIds = observedIds
            .GroupBy(static contentId => contentId)
            .Where(static group => group.Key == 0 || group.Count() > 1)
            .Select(static group => group.Key)
            .ToList();
        var unexpectedIds = observedIds
            .Where(contentId => !expectedIds.Contains(contentId))
            .Distinct()
            .ToList();
        // The AutoParty wire deliberately gives registered-island followers only Slot1 plus their
        // own locator. Preserve that authenticated path by combining those exact identities with
        // the already-proven endpoint-plan party count; ordinary DAD and Slot1 still prove all CIDs.
        var authenticatedAutoPartyFollower =
            IsAuthenticatedAutoPartyRun(instruction.RunId, instruction.SlotId) &&
            !DadPlannerSlotRules.IsLeaderSlot(instruction.SlotId) &&
            instruction.InviteTargets.Count == 1 &&
            instruction.ExpectedPartySize is >= 2 and <= 8;

        if (expectedIds.Count != instruction.InviteTargets.Count + 1 ||
            expectedIds.Contains(0) ||
            duplicateIds.Count > 0 ||
            (unexpectedIds.Count > 0 &&
             (!authenticatedAutoPartyFollower || observedIds.Count > instruction.ExpectedPartySize)))
        {
            var reason = duplicateIds.Count > 0
                ? $"Authoritative PartyList contains duplicate or zero Content IDs: {string.Join(",", duplicateIds)}."
                : unexpectedIds.Count > 0
                    ? $"Authoritative PartyList contains extra Content IDs outside the frozen group: {string.Join(",", unexpectedIds)}."
                    : "Frozen FrenRider party identities are missing, duplicate, or contradictory.";
            return BuildFrenRiderActivationFailure(instruction, reason, members);
        }

        var observedSet = observedIds.ToHashSet();
        var missingIds = expectedIds.Except(observedSet).ToList();
        var missingAuthenticatedPartyMembers = authenticatedAutoPartyFollower &&
                                               observedIds.Count < instruction.ExpectedPartySize;
        if (missingIds.Count > 0 || missingAuthenticatedPartyMembers)
        {
            var expectedCount = authenticatedAutoPartyFollower
                ? instruction.ExpectedPartySize
                : expectedIds.Count;
            var missingSummary = missingIds.Count > 0
                ? $"; missing frozen Content IDs {string.Join(",", missingIds)}"
                : string.Empty;
            var summary = $"Waiting for exact authoritative PartyList membership {observedIds.Count}/{expectedCount}{missingSummary}.";
            CurrentParticipant.State = DadParticipantState.AssemblyPending;
            CurrentParticipant.StatusText = summary;
            return new DadRunStepResultDto
            {
                RunId = instruction.RunId,
                ModuleId = instruction.ModuleId,
                StepName = "GroupReadyFrenRider",
                ParticipantState = CurrentParticipant.State,
                Deferred = true,
                Summary = summary,
                BlockedReason = summary,
                AuthoritativePartyMembers = members.Select(static member => member.Clone()).ToList(),
            };
        }

        return null;
    }

    private DadRunStepResultDto BuildFrenRiderActivationFailure(
        DadAssemblyInstructionDto instruction,
        string reason,
        IReadOnlyList<DadPartyMemberSnapshot>? members = null)
    {
        CurrentParticipant.State = DadParticipantState.Failed;
        CurrentParticipant.StatusText = reason;
        return new DadRunStepResultDto
        {
            RunId = instruction.RunId,
            ModuleId = instruction.ModuleId,
            StepName = "GroupReadyFrenRider",
            ParticipantState = CurrentParticipant.State,
            Summary = reason,
            FailureReason = reason,
            BlockedReason = reason,
            AuthoritativePartyMembers = (members ?? partyInviteGateway.ReadAuthoritativePartyMembers())
                .Select(static member => member.Clone())
                .ToList(),
        };
    }

    private DadRunStepResultDto HandleFormPartyInstruction(
        DadAssemblyInstructionDto instruction,
        bool authenticatedAutoPartyInstruction)
    {
        var members = partyInviteGateway.ReadAuthoritativePartyMembers();
        var summaries = new List<string>();
        var selectionBlocker = string.Empty;
        var dispatchTargets = authenticatedAutoPartyInstruction
            ? instruction.InviteTargets
            : partyInviteGateway.SelectAssemblyInviteTargets(instruction.RunId, instruction.InviteTargets, members, out selectionBlocker);
        if (!string.IsNullOrWhiteSpace(selectionBlocker))
            return Reject(selectionBlocker);
        foreach (var target in dispatchTargets)
        {
            var alreadyJoined = members.Any(member => member.ContentId == target.ContentId);
            string blocker;
            string? attemptSummary;
            if (authenticatedAutoPartyInstruction)
            {
                attemptSummary = partyInviteGateway
                    .TryInviteAuthenticatedIsland(target, alreadyJoined, out blocker)
                    ?.Summary;
            }
            else
            {
                var attempt = partyInviteGateway.TryInvite(target, alreadyJoined, out blocker);
                attemptSummary = attempt == null
                    ? null
                    : attempt.DispatchResult
                        ? $"Invited {target.CharacterKey} with {attempt.InviteType} attempt {attempt.AttemptNumber}."
                        : $"Invite dispatch returned false for {target.CharacterKey}; guarded retry remains active.";
            }
            if (!string.IsNullOrWhiteSpace(blocker))
                return Reject(blocker);

            if (alreadyJoined)
                continue;
            if (!string.IsNullOrWhiteSpace(attemptSummary))
                summaries.Add(attemptSummary);
        }

        members = partyInviteGateway.ReadAuthoritativePartyMembers();
        var expectedIds = instruction.InviteTargets
            .Select(static target => target.ContentId)
            .Append(instruction.FrozenInviter.ContentId)
            .ToHashSet();
        var observedIds = members
            .Select(static member => member.ContentId)
            .Where(static contentId => contentId != 0)
            .ToHashSet();
        var complete = expectedIds.SetEquals(observedIds);
        if (complete)
            partyInviteGateway.ConfirmRunPartyMembership(instruction.RunId);

        CurrentParticipant.State = complete
            ? DadParticipantState.AssemblyConfirmed
            : DadParticipantState.AssemblyPending;
        var summary = complete
            ? $"Slot1 authoritative PartyList proves exact frozen membership {observedIds.Count}/{expectedIds.Count}."
            : summaries.Count > 0
                ? string.Join(" ", summaries)
                : $"Slot1 is waiting for exact PartyList membership {observedIds.Count}/{expectedIds.Count}.";
        CurrentParticipant.StatusText = summary;
        return new DadRunStepResultDto
        {
            RunId = instruction.RunId,
            ModuleId = instruction.ModuleId,
            StepName = "Assembly",
            ParticipantState = CurrentParticipant.State,
            Success = true,
            Deferred = !complete,
            Summary = summary,
            AuthoritativePartyMembers = members.Select(static member => member.Clone()).ToList(),
        };

        DadRunStepResultDto Reject(string blocker) => new()
        {
            RunId = instruction.RunId,
            ModuleId = instruction.ModuleId,
            StepName = "Assembly",
            ParticipantState = DadParticipantState.Failed,
            Summary = blocker,
            FailureReason = blocker,
            BlockedReason = blocker,
            AuthoritativePartyMembers = members.Select(static member => member.Clone()).ToList(),
        };
    }

    private DadRunStepResultDto HandlePartyTeardownInstruction(DadAssemblyInstructionDto instruction)
    {
        var teardownKey = $"{instruction.RunId}|{instruction.SlotId}|{instruction.InstructionKind}";
        var newTeardown = !string.Equals(partyTeardownRunId, teardownKey, StringComparison.Ordinal);
        var payload = DadIpcJson.Serialize(instruction);
        if (!newTeardown && !string.Equals(partyTeardownInstructionPayload, payload, StringComparison.Ordinal))
        {
            const string blocker = "The frozen teardown instruction changed during managed cleanup recovery.";
            CurrentParticipant.State = DadParticipantState.Failed;
            CurrentParticipant.StatusText = blocker;
            return new DadRunStepResultDto
            {
                RunId = instruction.RunId, ModuleId = instruction.ModuleId, StepName = "PartyTeardown",
                ParticipantState = CurrentParticipant.State, Summary = blocker, FailureReason = blocker, BlockedReason = blocker,
            };
        }
        if (newTeardown || partyTeardownRetryAtUtc is { } retryAt && DadClock.UtcNow >= retryAt)
        {
            partyTeardownService.Reset();
            partyTeardownRunId = teardownKey;
            partyTeardownInstructionPayload = payload;
            partyTeardownRetryAtUtc = null;
            var follower = instruction.InviteTargets.SingleOrDefault(target =>
                string.Equals(
                    target.WorkerSessionId.Value,
                    WorkerSessionId.Value,
                    StringComparison.OrdinalIgnoreCase));
            var mode = instruction.InstructionKind == DadAssemblyInstructionKind.DisbandParty
                ? DadPartyTeardownMutationMode.DisbandAsLeader
                : DadPartyTeardownMutationMode.LeaveAsFollower;
            var expectedLocalContentId = mode == DadPartyTeardownMutationMode.DisbandAsLeader
                ? instruction.FrozenInviter.ContentId
                : follower?.ContentId ?? 0;
            partyTeardownService.Begin(
                instruction.InviteTargets
                    .Select(static target => target.ContentId)
                    .Append(instruction.FrozenInviter.ContentId)
                    .Where(static contentId => contentId != 0)
                    .ToList(),
                instruction.FrozenInviter.ContentId,
                expectedLocalContentId,
                instruction.FrozenInviter.CharacterName,
                mode);
        }

        var decision = partyTeardownService.Update(reconcileOnly: partyTeardownRetryAtUtc != null);
        var complete = decision.Action == DadPartyTeardownAction.Complete;
        var retryable = decision.Action == DadPartyTeardownAction.Fail && decision.Retryable;
        var failed = decision.Action == DadPartyTeardownAction.Fail && !retryable;
        if (retryable)
            partyTeardownRetryAtUtc ??= DadClock.UtcNow + DadPartyTeardownController.ManagedRetryDelay;
        var summary = retryable
            ? $"Managed party cleanup is still pending; a fresh identity-checked pass may retry after {partyTeardownRetryAtUtc:O}. Last pass: {decision.Summary}"
            : decision.Summary;
        if (complete || failed)
        {
            partyTeardownRetryAtUtc = null;
            partyTeardownIdentityWaitStartedUtc = null;
            partyTeardownIdentityWaitPayload = string.Empty;
        }
        CurrentParticipant.State = complete
            ? DadParticipantState.AssemblyConfirmed
            : failed
                ? DadParticipantState.Failed
                : DadParticipantState.AssemblyPending;
        CurrentParticipant.StatusText = summary;
        return new DadRunStepResultDto
        {
            RunId = instruction.RunId,
            ModuleId = instruction.ModuleId,
            StepName = "PartyTeardown",
            ParticipantState = CurrentParticipant.State,
            Success = complete,
            Deferred = !complete && !failed,
            TimedOut = failed && decision.Summary.Contains("timed out", StringComparison.OrdinalIgnoreCase),
            Summary = summary,
            FailureReason = failed ? summary : string.Empty,
            BlockedReason = failed || retryable || partyTeardownRetryAtUtc != null ? summary : string.Empty,
            AuthoritativePartyMembers = partyInviteGateway.ReadAuthoritativePartyMembers()
                .Select(static member => member.Clone())
                .ToList(),
        };
    }

    // A loading/relog observation is not proof of a different character. Keep the
    // original assignment and a cancellable reconnect wait; never enter the native teardown
    // service until runtime identity is readable and matches it again.
    private DadRunStepResultDto? CheckPartyTeardownIdentityWait(DadAssemblyInstructionDto instruction)
    {
        if (instruction.InstructionKind is not (DadAssemblyInstructionKind.DisbandParty or DadAssemblyInstructionKind.LeaveParty))
            return null;

        var missingIdentity = CurrentParticipant.ActiveCharacterKey.IsEmpty || CurrentParticipant.Character.ContentId == 0;
        if (!missingIdentity && partyTeardownIdentityWaitStartedUtc == null)
            return null;

        var leader = instruction.InstructionKind == DadAssemblyInstructionKind.DisbandParty;
        var target = instruction.InviteTargets.FirstOrDefault(target =>
            string.Equals(target.WorkerSessionId.Value, WorkerSessionId.Value, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(target.SlotId, instruction.SlotId, StringComparison.OrdinalIgnoreCase));
        var expectedAccount = leader ? instruction.FrozenInviter.AccountKey : target?.AccountKey ?? new(string.Empty);
        var expectedCharacter = leader ? instruction.FrozenInviter.CharacterKey : target?.CharacterKey ?? new(string.Empty);
        var expectedContentId = leader ? instruction.FrozenInviter.ContentId : target?.ContentId ?? 0;
        var blocker = ValidateFrozenPartyInstruction(instruction, validateLiveCharacter: false);
        if (string.IsNullOrWhiteSpace(blocker) &&
            (currentAuthorityWorkerSessionId.IsEmpty || instruction.AuthorityWorkerSessionId.IsEmpty ||
             !string.Equals(currentAuthorityWorkerSessionId.Value, instruction.AuthorityWorkerSessionId.Value, StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(assignedSlotId, instruction.SlotId, StringComparison.OrdinalIgnoreCase) ||
             expectedAccount.IsEmpty || expectedCharacter.IsEmpty || expectedContentId == 0 ||
             !DadRosterIdentity.SameAccount(requiredAccountKey, expectedAccount) ||
             !DadRosterIdentity.SameAccount(CurrentParticipant.ManagedAccountKey, expectedAccount) ||
             requiredContentId != expectedContentId ||
             !string.Equals(requiredCharacterKey.Value, expectedCharacter.Value, StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(instruction.RequiredCharacterKey.Value, expectedCharacter.Value, StringComparison.OrdinalIgnoreCase) ||
             (!CurrentParticipant.ActiveCharacterKey.IsEmpty &&
              !string.Equals(CurrentParticipant.ActiveCharacterKey.Value, expectedCharacter.Value, StringComparison.OrdinalIgnoreCase)) ||
             (CurrentParticipant.Character.ContentId != 0 && CurrentParticipant.Character.ContentId != expectedContentId)))
            blocker = "Teardown identity wait contradicts the original frozen worker, authority, slot, account, character or Content ID.";

        var payload = DadIpcJson.Serialize(instruction);
        if (string.IsNullOrWhiteSpace(blocker) && partyTeardownIdentityWaitStartedUtc != null &&
            !string.Equals(partyTeardownIdentityWaitPayload, payload, StringComparison.Ordinal))
            blocker = "The frozen teardown instruction changed during its identity wait.";

        var now = DadClock.UtcNow;
        if (partyTeardownIdentityWaitStartedUtc is { } started && now < started && string.IsNullOrWhiteSpace(blocker))
            blocker = "The teardown reconnect clock moved backwards; refusing an uncertain recovery.";

        if (string.IsNullOrWhiteSpace(blocker) && !missingIdentity)
        {
            partyTeardownIdentityWaitStartedUtc = null;
            partyTeardownIdentityWaitPayload = string.Empty;
            return null; // The ordinary full live-identity/native checks still run.
        }

        var deferred = string.IsNullOrWhiteSpace(blocker);
        if (deferred && partyTeardownIdentityWaitStartedUtc == null)
        {
            partyTeardownIdentityWaitStartedUtc = now;
            partyTeardownIdentityWaitPayload = payload;
        }
        if (deferred)
            partyTeardownService.SuspendForIdentityWait();
        var summary = deferred
            ? "Waiting for the exact assigned character to reconnect before party teardown; the run remains owned and cancellation is available."
            : blocker;
        CurrentParticipant.State = deferred ? DadParticipantState.WaitingForRequiredCharacter : DadParticipantState.Failed;
        CurrentParticipant.StatusText = summary;
        return new DadRunStepResultDto
        {
            RunId = instruction.RunId, ModuleId = instruction.ModuleId, StepName = "PartyTeardown",
            ParticipantState = CurrentParticipant.State, Deferred = deferred,
            Summary = summary, BlockedReason = summary, FailureReason = deferred ? string.Empty : summary,
        };
    }

    private string ValidateFrozenPartyInstruction(DadAssemblyInstructionDto instruction, bool validateLiveCharacter = true)
    {
        var activation = instruction.InstructionKind == DadAssemblyInstructionKind.ActivateFrenRider;
        var teardown = instruction.InstructionKind is DadAssemblyInstructionKind.DisbandParty or DadAssemblyInstructionKind.LeaveParty;
        var validateAssignment = activation || teardown;
        if (validateAssignment &&
            (currentAuthorityWorkerSessionId.IsEmpty ||
             instruction.AuthorityWorkerSessionId.IsEmpty ||
             !string.Equals(
                 currentAuthorityWorkerSessionId.Value,
                 instruction.AuthorityWorkerSessionId.Value,
                 StringComparison.OrdinalIgnoreCase)))
        {
            return activation
                ? "Group-ready FrenRider authority contradicts the stored coordinator session."
                : "Party teardown authority contradicts the stored coordinator session.";
        }
        if (validateAssignment &&
            (string.IsNullOrWhiteSpace(assignedSlotId) ||
             !string.Equals(assignedSlotId, instruction.SlotId, StringComparison.OrdinalIgnoreCase)))
        {
            return activation
                ? "Group-ready FrenRider slot contradicts the stored frozen assignment."
                : "Party teardown slot contradicts the stored frozen assignment.";
        }
        if (validateAssignment &&
            (requiredAccountKey.IsEmpty ||
             requiredCharacterKey.IsEmpty ||
             requiredContentId == 0 ||
             !DadRosterIdentity.SameAccount(CurrentParticipant.ManagedAccountKey, requiredAccountKey) ||
              (validateLiveCharacter && !DadRosterIdentity.SameCharacter(
                 CurrentParticipant.ActiveCharacterKey,
                 CurrentParticipant.Character.ContentId,
                 requiredCharacterKey,
                  requiredContentId)) ||
             !string.Equals(
                 instruction.RequiredCharacterKey.Value,
                 requiredCharacterKey.Value,
                 StringComparison.OrdinalIgnoreCase)))
        {
            return activation
                ? "This worker no longer matches the stored group-ready account, character, and Content-ID assignment."
                : "This worker no longer matches the stored teardown account, character, and Content-ID assignment.";
        }

        var inviter = instruction.FrozenInviter;
        if (teardown)
        {
            if (string.IsNullOrWhiteSpace(inviter.RunId) || inviter.WorkerSessionId.IsEmpty ||
                inviter.AccountKey.IsEmpty || inviter.CharacterKey.IsEmpty || inviter.ContentId == 0)
                return "Party teardown requires the frozen inviter run, worker, account, character, and Content ID.";
        }
        else
        {
            var blocker = DadPartyInvitationAcceptanceTracker.Validate(inviter);
            if (!string.IsNullOrWhiteSpace(blocker))
                return blocker;
        }
        if (!string.Equals(inviter.RunId, instruction.RunId, StringComparison.Ordinal) ||
            (instruction.InstructionKind is DadAssemblyInstructionKind.FormParty or DadAssemblyInstructionKind.DisbandParty &&
             !string.Equals(inviter.WorkerSessionId.Value, WorkerSessionId.Value, StringComparison.OrdinalIgnoreCase)))
        {
            return "Frozen Slot1 inviter contradicts the assembly run or target worker.";
        }

        var duplicateTarget = instruction.InviteTargets
            .GroupBy(static target => target.ContentId)
            .FirstOrDefault(static group => group.Key == 0 || group.Count() > 1);
        var duplicateTargetCharacter = instruction.InviteTargets
            .GroupBy(static target => target.CharacterKey.Value, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(static group => string.IsNullOrWhiteSpace(group.Key) || group.Count() > 1);
        var duplicateTargetWorker = instruction.InviteTargets
            .GroupBy(static target => target.WorkerSessionId.Value, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(static group => string.IsNullOrWhiteSpace(group.Key) || group.Count() > 1);
        var duplicateTargetSlot = instruction.InviteTargets
            .GroupBy(static target => target.SlotId, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(static group => string.IsNullOrWhiteSpace(group.Key) || group.Count() > 1);
        if (duplicateTarget != null ||
            duplicateTargetCharacter != null ||
            duplicateTargetWorker != null ||
            duplicateTargetSlot != null ||
            instruction.InviteTargets.Any(target =>
                target.AccountKey.IsEmpty ||
                target.CharacterKey.IsEmpty ||
                target.WorkerSessionId.IsEmpty ||
                (!teardown && (string.IsNullOrWhiteSpace(target.CharacterName) || target.WorldId == 0)) ||
                target.ContentId == inviter.ContentId ||
                string.Equals(target.CharacterKey.Value, inviter.CharacterKey.Value, StringComparison.OrdinalIgnoreCase) ||
                target.ModuleId != instruction.ModuleId ||
                string.IsNullOrWhiteSpace(target.RunId) ||
                !string.Equals(target.RunId, instruction.RunId, StringComparison.Ordinal)))
        {
            return "Frozen Slot1 invite targets are missing, duplicate, include Slot1, or contradict the assembly run.";
        }

        var localIsSlotOne = instruction.InstructionKind is DadAssemblyInstructionKind.FormParty or DadAssemblyInstructionKind.DisbandParty ||
                             activation && DadPlannerSlotRules.IsLeaderSlot(instruction.SlotId);
        if (localIsSlotOne)
        {
            if (activation &&
                !string.Equals(inviter.WorkerSessionId.Value, WorkerSessionId.Value, StringComparison.OrdinalIgnoreCase))
            {
                return "Frozen Slot1 inviter does not match this group-ready worker session.";
            }
            if (!DadRosterIdentity.SameAccount(CurrentParticipant.ManagedAccountKey, inviter.AccountKey) ||
                (validateLiveCharacter && !DadRosterIdentity.SameCharacter(
                    CurrentParticipant.ActiveCharacterKey,
                    CurrentParticipant.Character.ContentId,
                    inviter.CharacterKey,
                    inviter.ContentId)))
            {
                return "This worker no longer matches the exact frozen Slot1 inviter identity.";
            }
        }
        else
        {
            var localTargets = instruction.InviteTargets.Where(target =>
                (!validateAssignment || string.Equals(target.SlotId, instruction.SlotId, StringComparison.OrdinalIgnoreCase)) &&
                string.Equals(target.WorkerSessionId.Value, WorkerSessionId.Value, StringComparison.OrdinalIgnoreCase) &&
                DadRosterIdentity.SameAccount(target.AccountKey, CurrentParticipant.ManagedAccountKey) &&
                (!validateLiveCharacter || DadRosterIdentity.SameCharacter(
                    target.CharacterKey,
                    target.ContentId,
                    CurrentParticipant.ActiveCharacterKey,
                    CurrentParticipant.Character.ContentId))).ToList();
            if (localTargets.Count != 1)
                return "This follower no longer matches exactly one frozen Slot1 invite target.";
        }

        return string.Empty;
    }

    public DadCancelAckDto HandleCancelRun(DadCancelCommandDto command)
    {
        cancelledAssignmentRuns.Record(command.RunId);
        if (!string.Equals(currentRunId, command.RunId, StringComparison.Ordinal))
        {
            return new DadCancelAckDto
            {
                RunId = command.RunId,
                WorkerSessionId = WorkerSessionId,
                CancellationState = DadRunCancellationState.Acknowledged,
                Acknowledged = true,
                Summary = "Cancel ignored; worker was on a different run.",
                Snapshot = BuildSnapshotCopy(),
            };
        }

        CurrentParticipant.CancellationState = DadRunCancellationState.Acknowledged;
        CurrentParticipant.State = DadParticipantState.Cancelled;
        CurrentParticipant.StatusText = string.IsNullOrWhiteSpace(command.Reason) ? "Cancelled by Dad Coordinator." : command.Reason;
        CurrentParticipant.ClaimState = DadClaimState.Released;
        CurrentParticipant.LeaseState = DadParticipantLeaseState.Released;
        CurrentParticipant.LeaseExpiresUtc = DadClock.UtcNow;
        var snapshot = BuildSnapshotCopy();
        ResetRunContext();

        return new DadCancelAckDto
        {
            RunId = command.RunId,
            WorkerSessionId = WorkerSessionId,
            CancellationState = DadRunCancellationState.Acknowledged,
            Acknowledged = true,
            Summary = "Worker acknowledged cancellation.",
            Snapshot = snapshot,
        };
    }

    public void ApplyClaimState(string runId, DadClaimState claimState, DadParticipantLeaseState leaseState, DadParticipantLeaseRecord? lease, string summary)
    {
        if (!string.IsNullOrWhiteSpace(runId))
            currentRunId = runId;

        CurrentParticipant.ClaimState = claimState;
        CurrentParticipant.LeaseState = leaseState;
        CurrentParticipant.AssignedSlotId = lease?.SlotId ?? assignedSlotId;
        CurrentParticipant.LeaseIssuedUtc = lease?.IssuedUtc;
        CurrentParticipant.LeaseRenewedUtc = lease?.RenewedUtc;
        CurrentParticipant.LeaseExpiresUtc = lease?.ExpiresUtc;
        CurrentParticipant.State = leaseState switch
        {
            DadParticipantLeaseState.Granted => DadParticipantState.Claimed,
            DadParticipantLeaseState.Pending => DadParticipantState.Assigned,
            DadParticipantLeaseState.Released => DadParticipantState.Ready,
            DadParticipantLeaseState.Stale => DadParticipantState.Stale,
            DadParticipantLeaseState.Denied or DadParticipantLeaseState.Collided => DadParticipantState.Assigned,
            _ => CurrentParticipant.State,
        };
        CurrentParticipant.StatusText = summary;
    }

    public void ResetToIdle()
    {
        ResetRunContext();
        CurrentParticipant.Role = DadOrchestrationRole.None;
        CurrentParticipant.WorkerRole = GetConfiguredWorkerRole();
        CurrentParticipant.State = DadParticipantState.Idle;
        CurrentParticipant.ClaimState = DadClaimState.None;
        CurrentParticipant.LeaseState = DadParticipantLeaseState.None;
        CurrentParticipant.CancellationState = DadRunCancellationState.None;
        CurrentParticipant.IsAuthority = configuration.RunAsServerDad;
        CurrentParticipant.StatusText = "Idle";
        CurrentParticipant.Warnings.Clear();
    }

    public DadParticipantSnapshot BuildSnapshotCopy()
    {
        var snapshot = CurrentParticipant.Clone();
        snapshot.Dependencies = dependencySnapshotProvider();
        return snapshot;
    }

    /// <summary>
    /// Builds a fail-closed, non-publishing safety projection directly from Dalamud's current
    /// client, object-table, player-state, and condition truth. Takeover command boundaries use
    /// this instead of the previous framework-tick participant snapshot.
    /// </summary>
    public DadParticipantSnapshot BuildLiveSafetySnapshot()
        => BuildLiveSafetySnapshot(allowQueueConfirmation: false);

    public DadParticipantSnapshot BuildLiveQueueConfirmationSnapshot()
        => BuildLiveSafetySnapshot(allowQueueConfirmation: true);

    private DadParticipantSnapshot BuildLiveSafetySnapshot(bool allowQueueConfirmation)
    {
        var snapshot = CurrentParticipant.Clone();
        snapshot.Dependencies = dependencySnapshotProvider();
        var managedAccountKey = DadSchedulerRoutingRules.ResolveStableClientAccount(configuration.ClientAccountId);
        snapshot.ClientInstanceId = ClientInstanceId;
        snapshot.WorkerSessionId = WorkerSessionId;
        snapshot.IsLocalClient = true;
        snapshot.IsAuthority = configuration.RunAsServerDad;
        snapshot.ManagedAccountKey = managedAccountKey;
        snapshot.ManagedAccountAlias = configManager.GetCurrentAccountAlias();
        try
        {
            var observation = observeLiveRuntime();
            var liveCharacter = observation.Character?.Clone();
            if (!observation.IsLoggedIn || liveCharacter == null)
                return MarkLiveSnapshotUnavailable(snapshot, "The local character is offline or between sessions.");
            var now = DadClock.UtcNow;
            var isLoggedIn = observation.IsLoggedIn;
            var characterKey = liveCharacter.CharacterKey;
            var contentId = liveCharacter.ContentId;
            var readiness = liveCharacter.Readiness;
            var unsafeConditionActive = allowQueueConfirmation
                ? observation.UnsafeConditionOutsideQueue ?? observation.UnsafeConditionActive
                : observation.UnsafeConditionActive;
            var worldReadyStable = DadParticipantWorldSafetyRules.IsWorldReadyStable(
                isLoggedIn,
                hasLocalPlayer: true,
                characterKey,
                contentId,
                readiness,
                unsafeConditionActive);

            snapshot.IsAvailable = readiness == DadReadinessState.Ready;
            snapshot.ActiveCharacterKey = new DadCharacterKey(characterKey);
            snapshot.Character = liveCharacter;
            snapshot.CurrentLocation = observation.CurrentLocation?.Clone();
            snapshot.WorldReadyStable = worldReadyStable;
            snapshot.PostArReady &= worldReadyStable;
            if (allowQueueConfirmation)
            {
                // A committed queue is itself unsafe for a new takeover, but must
                // not block its own commence. All other game and automation gates
                // still apply, with fresh IPC observations at this mutation boundary.
                var ar = autoRetainer.Inspect();
                var external = vermaxion.Inspect();
                snapshot.AutoRetainerAvailable = ar.Available;
                snapshot.AutoRetainerBusy = ar.IsBusy;
                snapshot.AutoRetainerMultiModeEnabled = ar.MultiModeEnabled;
                snapshot.ExternalAutomationHeld = external.IsHeld;
                snapshot.PostArReady = DadExternalAutomationRules.ApplyPostArReadiness(worldReadyStable, external) &&
                    (!ar.IsSuppressed || ar.SuppressionOwnedByDad || ar.CharacterPostprocessOwnedByDad);
            }
            snapshot.LastHeartbeatUtc = now;
            if (!worldReadyStable)
                snapshot.StatusText = "Live world safety is not stable for takeover mutation.";
            return snapshot;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[dad] Failed to build live takeover safety snapshot.");
            return MarkLiveSnapshotUnavailable(snapshot, "Live takeover safety could not be read.");
        }
    }

    private DadLiveRuntimeObservation CaptureLiveRuntime()
    {
            var isLoggedIn = Plugin.ClientState.IsLoggedIn;
            var player = Plugin.ObjectTable.LocalPlayer;
            if (!isLoggedIn || player == null)
                return new(isLoggedIn, null, true, null);

            var now = DadClock.UtcNow;
            var characterName = player.Name.ToString().Trim();
            var worldName = player.HomeWorld.Value.Name.ToString().Trim();
            var characterKey = BuildCharacterKey(characterName, worldName);
            var contentId = Plugin.PlayerState.ContentId;
            var currentJob = Plugin.PlayerState.ClassJob;
            var currentJobId = currentJob.IsValid ? (uint?)currentJob.RowId : null;
            var currentLevel = Plugin.PlayerState.EffectiveLevel;
            var readiness = contentId == 0 || string.IsNullOrWhiteSpace(characterName) || string.IsNullOrWhiteSpace(worldName)
                ? DadReadinessState.Blocked
                : DadReadinessState.Ready;
            var liveCharacter = new DadAcquiredCharacter
            {
                CharacterKey = characterKey,
                ContentId = contentId,
                CharacterName = characterName,
                WorldId = (uint)player.HomeWorld.RowId,
                WorldName = worldName,
                AccountId = DadSchedulerRoutingRules.ResolveStableClientAccount(configuration.ClientAccountId).Value,
                AccountAlias = configManager.GetCurrentAccountAlias(),
                Source = DadCharacterSource.LocalRuntime,
                Freshness = DadSnapshotFreshness.Live,
                LastSeenUtc = now,
                CurrentJobId = currentJobId,
                CurrentJobAbbrev = currentJob.IsValid ? currentJob.Value.Abbreviation.ToString() : string.Empty,
                CurrentLevel = currentLevel > 0 ? currentLevel : null,
                TerritoryId = Plugin.ClientState.TerritoryType,
                Readiness = readiness,
            };
            if (DadWorldLocationRuntime.TryResolveWorld(liveCharacter.WorldId, now, out var homeLocation))
            {
                liveCharacter.DataCenterId = homeLocation.DataCenterId;
                liveCharacter.DataCenterName = homeLocation.DataCenterName;
            }
            if (currentJobId.HasValue && currentLevel > 0)
                liveCharacter.JobLevels[currentJobId.Value] = currentLevel;
            if (readiness != DadReadinessState.Ready)
                liveCharacter.Blockers.Add("Exact live character identity is incomplete.");

            var unsafeConditionActive = TryGetUnsafeWorldCondition(out var unsafeConditionLabel);
            return new(isLoggedIn, liveCharacter, unsafeConditionActive, DadWorldLocationRuntime.CaptureCurrent(now), unsafeConditionLabel,
                TryGetUnsafeWorldCondition(out _, allowQueueConfirmation: true))
            {
                ObjectTableJobId = player.ClassJob.RowId,
            };
    }

    public DadParticipantStatusSnapshot BuildStatusSnapshot(
        IEnumerable<DadParticipantSnapshot> peers,
        DadTransportMode transportMode,
        bool localOnlyEnabled,
        DadWorkerSessionId authorityWorkerSessionId,
        string authorityEndpoint,
        string summary)
    {
        var participants = new List<DadParticipantSnapshot> { BuildSnapshotCopy() };
        participants.AddRange(peers
            .Where(peer => !string.Equals(peer.WorkerSessionId, WorkerSessionId.ToString(), StringComparison.Ordinal))
            .Select(static peer => peer.Clone()));

        return new DadParticipantStatusSnapshot
        {
            GeneratedAtUtc = DadClock.UtcNow,
            LocalClientInstanceId = ClientInstanceId,
            LocalWorkerSessionId = WorkerSessionId,
            LocalWorkerRole = GetConfiguredWorkerRole(),
            TransportMode = transportMode,
            LocalOnlyModeEnabled = localOnlyEnabled,
            AuthorityWorkerSessionId = authorityWorkerSessionId,
            AuthorityEndpoint = authorityEndpoint,
            Summary = summary,
            Participants = participants,
        };
    }

    private DadParticipantReadyDto BuildReadyResponse(string blockerSummary, bool acceptedAssignment)
        => new()
        {
            RunId = currentRunId,
            WorkerSessionId = WorkerSessionId,
            CharacterKey = CurrentParticipant.ActiveCharacterKey,
            State = CurrentParticipant.State,
            PostArReady = CurrentParticipant.PostArReady,
            AcceptedAssignment = acceptedAssignment,
            BlockerSummary = blockerSummary,
            StatusText = CurrentParticipant.StatusText,
            Snapshot = BuildSnapshotCopy(),
        };

    private DadParticipantState ResolveParticipantState(DadAcquiredCharacter? character, bool postArReady)
    {
        if (CurrentParticipant.CancellationState is DadRunCancellationState.Cancelling or DadRunCancellationState.Acknowledged)
            return DadParticipantState.Cancelled;

        if (string.IsNullOrWhiteSpace(currentRunId))
            return character?.Readiness == DadReadinessState.Ready ? DadParticipantState.Idle : DadParticipantState.Unknown;

        if (!requiredCharacterKey.IsEmpty &&
            !string.Equals(character?.CharacterKey, requiredCharacterKey.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            return DadParticipantState.WaitingForRequiredCharacter;
        }

        if (!requiredAccountKey.IsEmpty &&
            !string.Equals(configManager.GetCurrentAccountKey(), requiredAccountKey.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            return DadParticipantState.Assigned;
        }

        if (CurrentParticipant.LeaseState == DadParticipantLeaseState.Granted)
            return DadParticipantState.Claimed;

        if (!postArReady)
            return DadParticipantState.WaitingForPostArReady;

        return CurrentParticipant.State switch
        {
            DadParticipantState.AssemblyPending => DadParticipantState.AssemblyPending,
            DadParticipantState.AssemblyConfirmed => DadParticipantState.AssemblyConfirmed,
            DadParticipantState.QueuePending => DadParticipantState.QueuePending,
            DadParticipantState.Running => DadParticipantState.Running,
            _ => DadParticipantState.Ready,
        };
    }

    private List<DadCharacterKey> BuildAvailableCharacterKeys(DadAcquiredCharacter? localCharacter)
    {
        var keys = configManager.GetKnownCharacterKeysForCurrentAccount()
            .Select(static key => new DadCharacterKey(key))
            .ToList();

        if (localCharacter != null &&
            keys.All(key => !string.Equals(key, localCharacter.CharacterKey, StringComparison.OrdinalIgnoreCase)))
        {
            keys.Add(localCharacter.CharacterKey);
        }

        if (keys.Count == 0 && localCharacter != null)
            keys.Add(localCharacter.CharacterKey);

        return keys
            .DistinctBy(static key => key.Value, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static DadAcquiredCharacter? RefreshLocalRuntimeJobTruth(
        DadAcquiredCharacter? localCharacter, DadLiveRuntimeObservation observation)
    {
        if (localCharacter == null) return null;
        var refreshed = localCharacter.Clone();
        if (observation.Character is { } observed)
        {
            refreshed.CurrentJobId = observed.CurrentJobId;
            refreshed.CurrentJobAbbrev = observed.CurrentJobAbbrev;
            refreshed.CurrentLevel = observed.CurrentLevel;
            if (observed.CurrentJobId is > 0 && observed.CurrentLevel.HasValue)
                refreshed.JobLevels[observed.CurrentJobId.Value] = observed.CurrentLevel.Value;
        }
        return refreshed;
    }

    private DadWorkerRole GetConfiguredWorkerRole()
        => configuration.RunAsServerDad ? DadWorkerRole.ServerDad : DadWorkerRole.ClientDad;

    private static bool EvaluateBasePostArReady(
        DadAcquiredCharacter? character, DadLiveRuntimeObservation observation)
        => character != null && DadParticipantWorldSafetyRules.IsWorldReadyStable(
            observation.IsLoggedIn, observation.Character != null,
            character.CharacterKey, character.ContentId, character.Readiness,
            observation.UnsafeConditionActive);

    private static DadParticipantSnapshot MarkLiveSnapshotUnavailable(
        DadParticipantSnapshot snapshot,
        string status)
    {
        snapshot.IsAvailable = false;
        snapshot.ActiveCharacterKey = new DadCharacterKey(string.Empty);
        snapshot.Character = new DadAcquiredCharacter
        {
            Source = DadCharacterSource.LocalRuntime,
            Freshness = DadSnapshotFreshness.Unknown,
            Readiness = DadReadinessState.Blocked,
            Blockers = [status],
        };
        snapshot.CurrentLocation = null;
        snapshot.WorldReadyStable = false;
        snapshot.PostArReady = false;
        snapshot.LastHeartbeatUtc = DadClock.UtcNow;
        snapshot.StatusText = status;
        return snapshot;
    }

    private static string BuildCharacterKey(string? name, string? worldName)
    {
        var cleanName = string.IsNullOrWhiteSpace(name) ? string.Empty : name.Trim();
        var cleanWorld = string.IsNullOrWhiteSpace(worldName) ? string.Empty : worldName.Trim();
        return string.IsNullOrWhiteSpace(cleanName) || string.IsNullOrWhiteSpace(cleanWorld)
            ? string.Empty
            : $"{cleanName}@{cleanWorld}";
    }

    private static bool TryGetUnsafeWorldCondition(out string label, bool allowQueueConfirmation = false)
    {
        (ConditionFlag Flag, string Label)[] unsafeConditions =
        [
            (ConditionFlag.BoundByDuty, "bound by duty"),
            (ConditionFlag.BoundByDuty56, "bound by duty"),
            (ConditionFlag.InDutyQueue, "in the Duty Finder queue"),
            (ConditionFlag.WaitingForDuty, "waiting for duty"),
            (ConditionFlag.WaitingForDutyFinder, "waiting for Duty Finder"),
            (ConditionFlag.BetweenAreas, "between areas"),
            (ConditionFlag.BetweenAreas51, "between areas"),
            (ConditionFlag.InCombat, "in combat"),
            (ConditionFlag.Crafting, "crafting"),
            (ConditionFlag.Gathering, "gathering"),
            (ConditionFlag.Casting, "casting"),
            (ConditionFlag.Occupied, "occupied"),
            (ConditionFlag.Occupied30, "occupied"),
            (ConditionFlag.OccupiedInEvent, "occupied in an event"),
            (ConditionFlag.OccupiedInQuestEvent, "occupied in a quest event"),
            (ConditionFlag.OccupiedSummoningBell, "occupied at a summoning bell"),
            (ConditionFlag.Occupied33, "occupied"),
            (ConditionFlag.OccupiedInCutSceneEvent, "occupied in a cutscene"),
            (ConditionFlag.WatchingCutscene, "watching a cutscene"),
            (ConditionFlag.TradeOpen, "in a trade"),
            (ConditionFlag.Occupied38, "occupied"),
            (ConditionFlag.Occupied39, "occupied"),
        ];
        foreach (var condition in unsafeConditions)
        {
            if (allowQueueConfirmation && condition.Flag is
                ConditionFlag.InDutyQueue or ConditionFlag.WaitingForDuty or ConditionFlag.WaitingForDutyFinder)
                continue;
            if (!Plugin.Condition[condition.Flag])
                continue;
            label = condition.Label;
            return true;
        }

        label = string.Empty;
        return false;
    }

    private string BuildStatusText(
        DadAcquiredCharacter? character,
        bool postArReady,
        DadParticipantState state,
        DadVermaxionReadinessStatus vermaxionStatus)
    {
        if (character == null)
            return "Dad client connected; character offline or relogging.";

        if (!requiredAccountKey.IsEmpty &&
            !string.Equals(requiredAccountKey, configManager.GetCurrentAccountKey(), StringComparison.OrdinalIgnoreCase))
        {
            return $"Wrong account active: need {requiredAccountKey}.";
        }

        if (!requiredCharacterKey.IsEmpty &&
            !string.Equals(requiredCharacterKey, character.CharacterKey, StringComparison.OrdinalIgnoreCase))
        {
            return $"Waiting for required character {requiredCharacterKey}.";
        }

        if (vermaxionStatus.IsHeld)
        {
            var detail = string.Join(
                "/",
                new[] { vermaxionStatus.Activity, vermaxionStatus.State }
                    .Where(static value => !string.IsNullOrWhiteSpace(value)));
            return string.IsNullOrWhiteSpace(detail)
                ? "Waiting for VERMAXION status."
                : $"Waiting for VERMAXION — {detail}.";
        }

        if (!postArReady && !string.IsNullOrWhiteSpace(currentRunId))
            return "Waiting for post-AR readiness.";

        return state switch
        {
            DadParticipantState.Assigned => $"Assigned slot {assignedSlotId}.",
            DadParticipantState.Claimed => "Dad Coordinator lease granted.",
            DadParticipantState.AssemblyPending => "Assembly pending.",
            DadParticipantState.AssemblyConfirmed => "Assembly acknowledged.",
            DadParticipantState.QueuePending => "Queue pending.",
            DadParticipantState.Running => "Running Dad module work.",
            DadParticipantState.Cancelled => "Cancelled.",
            _ when string.IsNullOrWhiteSpace(currentRunId) => $"Idle on {character.CharacterKey}.",
            _ => CurrentParticipant.StatusText,
        };
    }

    private void AddWarning(string warning)
    {
        if (CurrentParticipant.Warnings.Any(existing => string.Equals(existing, warning, StringComparison.OrdinalIgnoreCase)))
            return;

        CurrentParticipant.Warnings.Add(warning);
        log.Warning("[dad] Presence warning for {WorkerSessionId}: {Warning}", WorkerSessionId, warning);
    }

    private (bool Success, string Summary) TryArmNativePartyInvitationAcceptance(DadExpectedPartyInviter expected)
    {
        if (!partyInviteGateway.TryArmAcceptance(expected, out var blocker))
        {
            if (DadPartyInvitationRetryRules.IsPersistentWarning(blocker))
                AddWarning(blocker);
            return (false, blocker);
        }

        return (true,
            $"Authoritative party state confirms the exact inviter {expected.CharacterKey} after guarded invitation acceptance.");
    }

    private void AdvanceCoordinatorTravel(
        DadAcquiredCharacter? localCharacter,
        DadVermaxionReadinessStatus vermaxionStatus,
        DadAutoRetainerState autoRetainerStatus,
        DateTime nowUtc)
    {
        var assignment = currentTravelAssignment;
        var target = assignment?.CoordinatorTravelTarget;
        if (assignment == null || target == null)
            return;

        DadWorldLocationObservation? homeLocation = null;
        if (localCharacter != null)
            DadWorldLocationRuntime.TryResolveWorld(localCharacter.WorldId, nowUtc, out homeLocation);

        DadOceTravelCapacityProof? oceProof = null;
        if (!CurrentLocationMatchesTarget(CurrentParticipant.CurrentLocation, target) &&
            target.RegionId == DadClientTravelGate.OceRegionId &&
            homeLocation?.RegionId != DadClientTravelGate.OceRegionId)
        {
            oceProof = GetOceTravelCapacityProof(assignment.RequiredAccountKey, nowUtc);
        }

        var lifestreamStatus = CurrentLocationMatchesTarget(CurrentParticipant.CurrentLocation, target)
            ? new DadLifestreamState(true, false, false, "Lifestream travel not required.")
            : lifestream.Inspect();
        var decision = clientTravelGate.Evaluate(
            new DadClientTravelContext
            {
                Assignment = assignment.Clone(),
                Participant = CurrentParticipant.Clone(),
                HomeRegionId = homeLocation?.RegionId ?? 0,
                HomeRegionName = homeLocation?.RegionName ?? string.Empty,
                OceCapacityProof = oceProof,
                Safety = new DadClientTravelSafetyEvidence
                {
                    VermaxionSafe = vermaxionStatus.Kind is DadVermaxionReadinessKind.Idle or DadVermaxionReadinessKind.NotLoaded,
                    AutoRetainerAvailable = autoRetainerStatus.Available,
                    AutoRetainerBusy = autoRetainerStatus.IsBusy,
                    AutoRetainerMultiModeEnabled = autoRetainerStatus.MultiModeEnabled,
                    LifestreamAvailable = lifestreamStatus.Available,
                    LifestreamBusy = lifestreamStatus.IsBusy,
                },
            },
            nowUtc);

        if (decision.Action == DadClientTravelAction.InvokeLifestream)
        {
            log.Information(
                "[dad] Guarded Client Dad travel invoking Lifestream.ChangeWorld request={RequestId} slot={SlotId} account={AccountKey} character={CharacterKey} contentId={ContentId} targetWorld={WorldName} targetDc={DataCenterName} targetRegion={RegionName} attempt={Attempt} (no attempt limit).",
                assignment.RunId,
                assignment.AssignedSlotId,
                assignment.RequiredAccountKey,
                assignment.RequiredCharacterKey,
                assignment.RequiredContentId,
                decision.DestinationWorldName,
                target.DataCenterName,
                target.RegionName,
                decision.AttemptNumber);
            var result = lifestream.ChangeWorld(decision.DestinationWorldName);
            clientTravelGate.RecordInvocationResult(result, nowUtc);
            decision = new DadClientTravelDecision
            {
                Action = result.Outcome == DadLifestreamChangeWorldOutcome.Uncertain
                    ? DadClientTravelAction.Reject
                    : DadClientTravelAction.Wait,
                AttemptNumber = decision.AttemptNumber,
                DestinationWorldName = decision.DestinationWorldName,
                Summary = result.Summary,
            };
        }

        ApplyClientTravelDecision(decision, assignment, target);
    }

    private DadOceTravelCapacityProof GetOceTravelCapacityProof(DadAccountKey accountKey, DateTime nowUtc)
    {
        if (cachedOceTravelCapacityProof == null ||
            !DadRosterIdentity.SameAccount(cachedOceTravelCapacityProof.AccountKey, accountKey) ||
            nowUtc >= nextOceTravelCapacityRefreshUtc)
        {
            try
            {
                cachedOceTravelCapacityProof = oceTravelCapacityProofProvider(accountKey)?.Clone() ?? new DadOceTravelCapacityProof
                {
                    AccountKey = accountKey,
                    Summary = "Local XADB OCE capacity proof provider returned no proof.",
                };
            }
            catch (Exception ex)
            {
                cachedOceTravelCapacityProof = new DadOceTravelCapacityProof
                {
                    AccountKey = accountKey,
                    ObservedAtUtc = nowUtc,
                    Summary = $"Local XADB OCE capacity proof failed: {ex.Message}",
                };
            }

            nextOceTravelCapacityRefreshUtc = nowUtc + TimeSpan.FromSeconds(10);
        }

        return cachedOceTravelCapacityProof.Clone();
    }

    private void ApplyClientTravelDecision(
        DadClientTravelDecision decision,
        DadWakeRequestDto assignment,
        DadCoordinatorTravelTarget target)
    {
        var transition = $"{decision.Action}|{decision.AttemptNumber}|{decision.Summary}";
        if (!string.Equals(transition, lastTravelTransition, StringComparison.Ordinal))
        {
            lastTravelTransition = transition;
            log.Information(
                "[dad] Guarded Client Dad travel transition request={RequestId} slot={SlotId} account={AccountKey} character={CharacterKey} contentId={ContentId} target={WorldName}/{DataCenterName}/{RegionName} action={Action} attempt={Attempt} summary={Summary}.",
                assignment.RunId,
                assignment.AssignedSlotId,
                assignment.RequiredAccountKey,
                assignment.RequiredCharacterKey,
                assignment.RequiredContentId,
                target.WorldName,
                target.DataCenterName,
                target.RegionName,
                decision.Action,
                decision.AttemptNumber,
                decision.Summary);
        }

        if (decision.Action == DadClientTravelAction.Ready)
            return;

        CurrentParticipant.PostArReady = false;
        CurrentParticipant.State = DadParticipantState.WaitingForPostArReady;
        CurrentParticipant.StatusText = decision.Summary;
        if (decision.Action == DadClientTravelAction.Reject)
            AddWarning(decision.Summary);
    }

    private static bool CurrentLocationMatchesTarget(
        DadWorldLocationObservation? current,
        DadCoordinatorTravelTarget target)
        => DadCoordinatorTravelRules.IsFreshComplete(current, DadClock.UtcNow) &&
           DadCoordinatorTravelRules.MatchesTarget(current, target);

    private static bool TravelTargetMatchesWorldCatalog(DadCoordinatorTravelTarget target)
    {
        if (!DadWorldLocationRuntime.TryResolveWorld(target.WorldId, DadClock.UtcNow, out var resolved))
            return false;

        return string.Equals(resolved.WorldName, target.WorldName, StringComparison.OrdinalIgnoreCase) &&
               resolved.DataCenterId == target.DataCenterId &&
               string.Equals(resolved.DataCenterName, target.DataCenterName, StringComparison.OrdinalIgnoreCase) &&
               resolved.RegionId == target.RegionId &&
               string.Equals(resolved.RegionName, target.RegionName, StringComparison.OrdinalIgnoreCase);
    }

    private void SetRequestedJobPreparation(DadRequestedJobPreparationKey key)
    {
        if (requestedJobPreparationKey.HasValue &&
            DadRequestedJobPreparationKeyRules.Matches(requestedJobPreparationKey.Value, key))
        {
            return;
        }

        requestedJobPreparationGate.Reset();
        requestedJobPreparationKey = key;
        CurrentParticipant.RequestedJobPreparation = null;
        lastRequestedJobPreparationTransition = string.Empty;
        lastRequestedJobCharacterWindowOpenAtUtc = null;
    }

    private void AdvanceRequestedJobPreparation(DadAcquiredCharacter? localCharacter, uint? objectTableJobId)
    {
        if (!requestedJobPreparationKey.HasValue)
        {
            CurrentParticipant.RequestedJobPreparation = null;
            return;
        }

        var expected = requestedJobPreparationKey.Value;
        if (localCharacter == null)
        {
            // Logout/loading is an ordinary wait. Retain the exact assignment,
            // proof, and actual-call allowance so a reconnect cannot gain extra
            // equip attempts or lose a previously terminal best-effort result.
            CurrentParticipant.RequestedJobPreparation = requestedJobPreparationGate.TryGet(expected, out var retained)
                ? retained
                : null;
            return;
        }

        var observedIdentity = new DadRequestedJobPreparationKey(
            currentRunId,
            WorkerSessionId,
            assignedSlotId,
            CurrentParticipant.ManagedAccountKey,
            CurrentParticipant.ActiveCharacterKey,
            CurrentParticipant.Character.ContentId,
            expected.RequiredJobId);

        // A worker may accept a wake while AutoRetainer is still loading the requested character.
        // Wrong/loading characters are ordinary waits and consume no attempts.
        // A retained proof is never projected as readiness for the wrong slot
        // identity by the frozen manifest boundary.
        if (!DadRequestedJobPreparationKeyRules.Matches(expected, observedIdentity))
        {
            CurrentParticipant.RequestedJobPreparation = requestedJobPreparationGate.TryGet(expected, out var retained)
                ? retained
                : null;
            return;
        }

        var postArReady = CurrentParticipant.PostArReady ||
                          requestedJobPreparationBypassesPostAr && CurrentParticipant.WorldReadyStable;
        if (!postArReady &&
            !requestedJobPreparationGate.TryGet(expected, out _))
        {
            CurrentParticipant.RequestedJobPreparation = null;
            return;
        }

        var (safeToEquip, unsafeReason) = postArReady
            ? EvaluateRequestedJobEquipSafety(localCharacter)
            : (false, "The exact character is waiting for post-AR readiness.");
        var nowUtc = DadClock.UtcNow;
        var observation = new DadRequestedJobPreparationObservation(
            observedIdentity,
            CurrentParticipant.Character.CurrentJobId.GetValueOrDefault(),
            safeToEquip,
            GearsetCatalog: null,
            unsafeReason);
        if (requestedJobPreparationGate.NeedsGearsetCatalog(expected, observation, nowUtc))
            observation = observation with { GearsetCatalog = classJobGearsetGateway.ReadCatalog() };

        var previousProof = CurrentParticipant.RequestedJobPreparation;
        var proof = requestedJobPreparationGate.Advance(
            expected,
            observation,
            nowUtc,
            expected.RequiredJobId.HasValue
                ? gearsetId => classJobGearsetGateway.TryEquip(gearsetId, expected.RequiredJobId.Value)
                : null,
            expected.RequiredJobId.HasValue
                ? gearsetId => classJobGearsetGateway.TryEquipSoulCrystal(gearsetId, expected.RequiredJobId.Value)
                : null,
            expected.RequiredJobId.HasValue
                ? gearsetId => classJobGearsetGateway.TryUpdatePromotedGearset(gearsetId, expected.RequiredJobId.Value)
                : null);
        CurrentParticipant.RequestedJobPreparation = proof;

        // A promotion first equips the base gearset. Refresh after the job-changing equip.
        var verifyCharacterWindow = proof.EquipAcceptedAtUtc.HasValue &&
            (proof.PromotionBaseClassJobId == null || proof.SoulCrystalEquipSubmitted) &&
            (proof.Status == DadRequestedJobPreparationStatus.AwaitingVerification ||
             previousProof?.Status == DadRequestedJobPreparationStatus.AwaitingVerification);
        var characterWindow = "unchecked";
        if (verifyCharacterWindow)
        {
            if (proof.EquipAcceptedAtUtc != previousProof?.EquipAcceptedAtUtc)
                lastRequestedJobCharacterWindowOpenAtUtc = null;

            var openIfClosed = safeToEquip && proof.Status == DadRequestedJobPreparationStatus.AwaitingVerification &&
                (!lastRequestedJobCharacterWindowOpenAtUtc.HasValue ||
                 nowUtc - lastRequestedJobCharacterWindowOpenAtUtc.Value >= DadRequestedJobPreparationGate.RetryInterval);
            if (openIfClosed)
                lastRequestedJobCharacterWindowOpenAtUtc = nowUtc;
            characterWindow = classJobGearsetGateway.ObserveCharacterWindow(openIfClosed) ? "ready" : "not ready";
        }
        var transition = string.Join(
            "|",
            proof.Status,
            proof.AttemptCount,
            proof.Summary,
            proof.SelectedGearsetId,
            proof.FailureReason,
            characterWindow);
        if (!string.Equals(transition, lastRequestedJobPreparationTransition, StringComparison.Ordinal))
        {
            lastRequestedJobPreparationTransition = transition;
            var permitsReadiness = DadRequestedJobPreparationProofRules.PermitsReadiness(
                proof,
                expected,
                CurrentParticipant.Character.CurrentJobId.GetValueOrDefault());
            log.Information(
                "[dad] Requested-job preparation outcome request={RequestId} slot={SlotId} account={AccountKey} character={CharacterKey} contentId={ContentId} worker={WorkerSessionId} requestedJob={RequestedJobId} currentJob={CurrentJobId} objectTableJob={ObjectTableJobId} characterWindow={CharacterWindow} status={Status} terminal={Terminal} permitsParty={PermitsParty} gearset={GearsetId} attempt={AttemptCount}/{MaxAttemptCount} summary={Summary}.",
                expected.RunId,
                expected.SlotId,
                expected.AccountKey,
                expected.CharacterKey,
                expected.ContentId,
                expected.WorkerSessionId,
                expected.RequiredJobId?.ToString() ?? "(current)",
                CurrentParticipant.Character.CurrentJobId.GetValueOrDefault(),
                objectTableJobId.GetValueOrDefault(),
                characterWindow,
                proof.Status,
                DadRequestedJobPreparationProofRules.IsTerminal(proof.Status),
                permitsReadiness,
                proof.SelectedGearsetId?.ToString() ?? "(none)",
                proof.AttemptCount,
                DadRequestedJobPreparationGate.MaxAttemptCount,
                proof.Summary);
            var warningPrefix = $"{expected.SlotId} could not complete preparation for requested job {expected.RequiredJobId}: ";
            if (proof.Status == DadRequestedJobPreparationStatus.SoftFailed)
            {
                AddWarning(warningPrefix + proof.FailureReason);
            }
            else if (permitsReadiness && previousProof?.Status == DadRequestedJobPreparationStatus.SoftFailed)
            {
                CurrentParticipant.Warnings.Remove(warningPrefix + previousProof.FailureReason);
            }
            else if (proof.Status == DadRequestedJobPreparationStatus.Cancelled)
            {
                log.Warning(
                    "[dad] Requested-job preparation cancelled for {RunId}/{SlotId}/{CharacterKey}: {Reason}",
                    expected.RunId,
                    expected.SlotId,
                    expected.CharacterKey,
                    proof.FailureReason);
            }
        }

        if (proof.Status is DadRequestedJobPreparationStatus.Pending or DadRequestedJobPreparationStatus.AwaitingVerification ||
            (proof.Status is DadRequestedJobPreparationStatus.AlreadyMatched or DadRequestedJobPreparationStatus.Switched &&
             previousProof != null && CurrentParticipant.StatusText == previousProof.Summary))
            CurrentParticipant.StatusText = proof.Summary;
    }

    private (bool Safe, string Reason) EvaluateRequestedJobEquipSafety(DadAcquiredCharacter? localCharacter)
    {
        var observation = observeLiveRuntime();
        if (!observation.IsLoggedIn || observation.Character == null || localCharacter == null)
            return (false, "The local character is not fully logged in.");

        if (observation.UnsafeConditionActive)
            return (false, $"The client is {observation.UnsafeConditionLabel}.");

        return (true, string.Empty);
    }

    private void ResetRequestedJobPreparation()
    {
        requestedJobPreparationGate.Reset();
        requestedJobPreparationKey = null;
        requestedJobPreparationBypassesPostAr = false;
        CurrentParticipant.RequestedJobPreparation = null;
        lastRequestedJobPreparationTransition = string.Empty;
        lastRequestedJobCharacterWindowOpenAtUtc = null;
    }

    private void ResetRunContext()
    {
        partyInviteGateway.Reset();
        partyTeardownService.Reset();
        partyTeardownRunId = string.Empty;
        partyTeardownInstructionPayload = string.Empty;
        partyTeardownRetryAtUtc = null;
        partyTeardownIdentityWaitStartedUtc = null;
        partyTeardownIdentityWaitPayload = string.Empty;
        ResetRequestedJobPreparation();
        ResetClientTravel();
        currentRunId = string.Empty;
        currentAuthorityWorkerSessionId = new DadWorkerSessionId(string.Empty);
        currentAuthorityMode = configuration.LocalOnlyModeEnabled ? DadAuthorityMode.LocalOnly : DadAuthorityMode.ServerDad;
        requiredAccountKey = new DadAccountKey(string.Empty);
        requiredCharacterKey = new DadCharacterKey(string.Empty);
        requiredContentId = 0;
        assignedSlotId = string.Empty;
        authenticatedAutoPartyRunId = string.Empty;
        authenticatedAutoPartySlotId = string.Empty;
    }

    private bool IsAuthenticatedAutoPartyRun(string runId, string slotId)
        => string.Equals(authenticatedAutoPartyRunId, runId?.Trim(), StringComparison.Ordinal) &&
           string.Equals(authenticatedAutoPartySlotId, slotId?.Trim(), StringComparison.OrdinalIgnoreCase);

    private void ResetClientTravel()
    {
        clientTravelGate.Reset();
        currentTravelAssignment = null;
        cachedOceTravelCapacityProof = null;
        nextOceTravelCapacityRefreshUtc = DateTime.MinValue;
        lastTravelTransition = string.Empty;
    }
}
