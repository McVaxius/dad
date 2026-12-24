using dad.Models;

namespace dad.Services;

public interface IDadWakeTakeoverTarget
{
    DadWakeTakeoverTargetSnapshot Capture(DadWakeTakeoverRequestDto request, bool forceExternalRefresh = false);
    DadVermaxionReservationStatus ReserveVermaxion(DadWakeTakeoverRequestDto request);
    bool ReleaseVermaxion(string operationToken);
    DadWakeTakeoverActionResult ArmCharacterPostprocess(string operationToken);
    DadWakeTakeoverActionResult AcquireSuppression();
    bool FinishCharacterPostprocess(bool retryAtNextBoundary);
    bool ReleaseSuppressionIfOwned(bool force = false);
    DadWakeTakeoverActionResult SetMultiModeEnabled(bool enabled);
    DadLifestreamChangeWorldResult ChangeWorld(string worldName);
    DadLifestreamLoginResult ConnectAndLogin(DadWakeTakeoverRequestDto request);
    DadWakeTakeoverActionResult ExecuteCommand(DadWakeTakeoverCommand command, DadWakeTakeoverRequestDto request);
}

internal interface IDadTitleMovieDismissalTarget
{
    DadWakeTakeoverActionResult DismissExactTitleMovie();
}

internal interface IDadEmptyCharacterSelectRecoveryTarget
{
    DadWakeTakeoverActionResult ReturnEmptyCharacterSelectToTitle();
}

internal interface IDadAuthenticatedAutoPartyWakeTarget
{
    void ObserveAuthenticatedAutoPartyWake(DadWakeTakeoverRequestDto request);
}

public sealed class DadWakeTakeoverService : IDisposable
{
    private static readonly TimeSpan OperationRetention = TimeSpan.FromHours(1);
    internal static readonly TimeSpan ReadyReconnectGrace = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan TitleLoginRetryIdleDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TitleLoginRetryMaxObservationGap = TimeSpan.FromSeconds(15);
    private readonly IDadWakeTakeoverTarget target;
    private readonly Func<string> reservationTokenFactory;
    private readonly Func<DateTime> utcNow;
    private readonly Action<string>? diagnostic;
    private readonly object gate = new();
    private readonly Dictionary<string, OperationState> operations = new(StringComparer.OrdinalIgnoreCase);
    private string activeOperationKey = string.Empty;
    private bool disposed;

    public DadWakeTakeoverService(
        IDadWakeTakeoverTarget target,
        Func<DateTime>? utcNow = null,
        TimeSpan? preCommitBudget = null,
        Action<string>? diagnostic = null)
        : this(
            target,
            static () => Guid.NewGuid().ToString("N"),
            utcNow,
            preCommitBudget,
            diagnostic)
    {
    }

    internal DadWakeTakeoverService(
        IDadWakeTakeoverTarget target,
        Func<string> reservationTokenFactory,
        Func<DateTime>? utcNow = null,
        TimeSpan? preCommitBudget = null,
        Action<string>? diagnostic = null)
    {
        this.target = target;
        this.reservationTokenFactory = reservationTokenFactory ?? throw new ArgumentNullException(nameof(reservationTokenFactory));
        this.utcNow = utcNow ?? (() => DateTime.UtcNow);
        this.diagnostic = diagnostic;
        _ = preCommitBudget; // Retained for constructor compatibility; readiness waits are intentionally unbounded.
    }

    public DadWakeTakeoverResultDto Handle(DadWakeTakeoverRequestDto request)
        => Handle(request, default);

    internal DadWakeTakeoverResultDto Handle(DadWakeTakeoverRequestDto request,
        DadWorkerSessionId authenticatedCoordinator)
    {
        request ??= new DadWakeTakeoverRequestDto();
        lock (gate)
        {
            if (disposed)
                return Blocked(request, null, "DAD wake takeover service is disposed.");
            NormalizeRequest(request);
            var validation = ValidateRequest(request);
            if (!string.IsNullOrWhiteSpace(validation))
                return Blocked(request, null, validation);
            if (target is IDadAuthenticatedAutoPartyWakeTarget runtimeTarget)
                runtimeTarget.ObserveAuthenticatedAutoPartyWake(request);

            PruneOperations();
            var key = DadWakePolicyRules.BuildOperationKey(request);
            if (!operations.TryGetValue(key, out var operation))
            {
                // A rejected/not-yet-created token owns nothing. Acknowledge its
                // cancellation without touching another token's ownership. Keep a
                // terminal record so a delayed Prepare/Go cannot rearm this token.
                if (request.MessageKind == DadWakeTakeoverMessageKind.Cancel)
                {
                    operation = new OperationState(CloneRequest(request), utcNow())
                    {
                        Status = DadWakeTakeoverStatus.Blocked,
                        Phase = DadWakeTakeoverPhase.Cancelled,
                        Acknowledgement = DadWakeAcknowledgementState.Executed,
                        CoordinatorAvailable = false,
                        RestorationComplete = true,
                        Summary = "No matching wake operation exists; cancellation owns nothing to release.",
                    };
                    Capture(operation, forceExternalRefresh: true);
                    operations[key] = operation;
                    return BuildResult(operation);
                }

                if (!string.IsNullOrWhiteSpace(activeOperationKey) &&
                    operations.TryGetValue(activeOperationKey, out var active) &&
                    (!IsTerminal(active.Phase) || active.CleanupPending || RequiresRestoration(active)))
                {
                    return Blocked(request, null, $"Stale or conflicting takeover token; active operation is {active.Request.OperationToken}.");
                }

                operation = new OperationState(CloneRequest(request), utcNow())
                {
                    CoordinatorSessionId = authenticatedCoordinator,
                };
                operations[key] = operation;
                activeOperationKey = key;
            }

            if (!SameOperation(operation.Request, request))
                return Blocked(request, null, "Takeover token was reused with different target data.");
            if (!operation.CoordinatorSessionId.IsEmpty &&
                !operation.CoordinatorSessionId.Equals(authenticatedCoordinator))
                return Blocked(request, null, "Takeover belongs to a different authenticated Coordinator session.");
            if (operation.CoordinatorSessionId.IsEmpty && !authenticatedCoordinator.IsEmpty)
                operation.CoordinatorSessionId = authenticatedCoordinator;

            if (request.MessageKind == DadWakeTakeoverMessageKind.Cancel)
                return Cancel(operation, "Takeover cancelled by coordinator.");

            // Check expiry before accepting a late status/GO. A completed takeover is never
            // rearmed, and an expired or cancelled operation cannot be revived by reconnect.
            if (ExpireReadyReconnect(operation))
                return BuildResult(operation);
            if (operation.ReadyDisconnectedAtUtc.HasValue && !TryReconnectReady(operation))
                return BuildResult(operation);
            operation.CoordinatorAvailable = true;
            if (operation.RestorationRequested)
            {
                AdvanceRestoration(operation);
                return BuildResult(operation);
            }
            AdvanceDueOperation(operation);
            return request.MessageKind switch
            {
                DadWakeTakeoverMessageKind.Go => Commit(operation, request),
                DadWakeTakeoverMessageKind.Prepare => Prepare(operation),
                _ => BuildResult(operation),
            };
        }
    }

    public void OnCharacterPostprocessReady()
    {
        lock (gate)
        {
            if (disposed || string.IsNullOrWhiteSpace(activeOperationKey) ||
                !operations.TryGetValue(activeOperationKey, out var operation) ||
                operation.Phase != DadWakeTakeoverPhase.AwaitingArHook)
            {
                target.FinishCharacterPostprocess(retryAtNextBoundary: false);
                return;
            }

            operation.CharacterPostprocessArmed = true;
            var snapshot = Capture(operation, forceExternalRefresh: true);
            var blocker = ValidateCoreTarget(snapshot, operation.ActiveRequest);
            if (!string.IsNullOrWhiteSpace(blocker))
            {
                Block(operation, blocker, cleanup: true);
                return;
            }

            if (!operation.CoordinatorAvailable || !IsWorldMutationSafe(snapshot))
            {
                ReturnToReadinessWait(operation, snapshot, BuildReadinessWaitSummary(snapshot), releaseReservation: true);
                return;
            }

            // VERMAXION marks itself busy at request time. This check also covers unreadable v1 status.
            if (snapshot.ExternalAutomationHeld || !snapshot.SuppressionReadable ||
                snapshot.AutoRetainerSuppressed && !snapshot.DadOwnsSuppression ||
                !snapshot.DadOwnsCharacterPostprocess)
            {
                ReturnToReadinessWait(operation, snapshot, BuildLeaseYieldSummary(snapshot), releaseReservation: true);
                return;
            }

            // VERMAXION and participant state can change during the callback. Re-read at the exact
            // suppression boundary so no cached-idle window can authorize an unsafe mutation.
            snapshot = Capture(operation, forceExternalRefresh: true);
            blocker = ValidateCoreTarget(snapshot, operation.ActiveRequest);
            if (!string.IsNullOrWhiteSpace(blocker))
            {
                Block(operation, blocker, cleanup: true);
                return;
            }
            if (!operation.CoordinatorAvailable || !IsWorldMutationSafe(snapshot) ||
                !snapshot.SuppressionReadable ||
                snapshot.AutoRetainerSuppressed && !snapshot.DadOwnsSuppression ||
                !snapshot.DadOwnsCharacterPostprocess)
            {
                ReturnToReadinessWait(operation, snapshot, BuildReadinessWaitSummary(snapshot), releaseReservation: true);
                return;
            }

            // Treat the write as conservatively owned until cleanup proves otherwise. The IPC
            // service only releases when its own local ownership marker is set, so this is safe
            // even if acquisition was rejected before writing.
            operation.SuppressionAcquired = true;
            var acquire = Invoke(target.AcquireSuppression, "acquire DAD AutoRetainer suppression");
            operation.SuppressionAcquired |= acquire.Success;
            snapshot = Capture(operation, forceExternalRefresh: true);
            operation.SuppressionAcquired |= snapshot.DadOwnsSuppression;
            if (!operation.CoordinatorAvailable || !IsWorldMutationSafe(snapshot))
            {
                ReturnToReadinessWait(operation, snapshot, BuildReadinessWaitSummary(snapshot), releaseReservation: true);
                return;
            }
            if (!acquire.Success || !snapshot.DadOwnsSuppression || !snapshot.AutoRetainerSuppressed)
            {
                var summary = acquire.Success
                    ? "DAD suppression ownership could not be verified; retrying at a future character boundary."
                    : $"{acquire.Error} Retrying at a future character boundary.";
                ReturnToReadinessWait(operation, snapshot, summary, releaseReservation: true);
                return;
            }

            operation.Phase = DadWakeTakeoverPhase.PostprocessOwned;
            operation.Summary = "AR handoff acquired — validating local preparation with no timeout; cancel to stop.";
            operation.UpdatedAtUtc = utcNow();
        }
    }

    public void OnVermaxionReservationGranted(DadVermaxionReservationStatus grant)
    {
        lock (gate)
        {
            if (disposed || !grant.IsGranted)
                return;
            var operation = operations.Values.FirstOrDefault(candidate =>
                !IsTerminal(candidate.Phase) &&
                candidate.ReservationRequested &&
                !string.IsNullOrWhiteSpace(candidate.ReservationAttemptToken) &&
                string.Equals(candidate.ReservationAttemptToken, grant.OperationToken, StringComparison.OrdinalIgnoreCase));
            if (operation == null || !operation.CoordinatorAvailable || operation.Phase > DadWakeTakeoverPhase.Prepared)
                return;

            var snapshot = Capture(operation, forceExternalRefresh: true);
            if (operation.Phase == DadWakeTakeoverPhase.Prepared &&
                (!operation.CoordinatorAvailable || !IsWorldReadyStable(snapshot) ||
                 !snapshot.AutoRetainerAvailable || snapshot.AutoRetainerBusy || snapshot.ExternalAutomationHeld))
            {
                ReturnToReadinessWait(operation, snapshot, BuildReadinessWaitSummary(snapshot), releaseReservation: true);
                return;
            }
            if (operation.Phase == DadWakeTakeoverPhase.Prepared &&
                snapshot.VermaxionMutationAuthorization == DadVermaxionMutationAuthorization.Granted &&
                IsVerifiedReservationPreparation(
                    snapshot,
                    DadAutoPartyInboundAdmissionService.IsAuthenticatedAutoPartyWake(operation.ActiveRequest)))
            {
                operation.VermaxionMutationAuthorization = DadVermaxionMutationAuthorization.Granted;
                operation.Summary = BuildPreparedSummary(DadVermaxionMutationAuthorization.Granted);
                operation.UpdatedAtUtc = utcNow();
                return;
            }

            Prepare(operation);
        }
    }

    public void Update()
    {
        lock (gate)
        {
            foreach (var operation in operations.Values)
            {
                if (ExpireReadyReconnect(operation))
                    continue;
                if (operation.RestorationRequested)
                {
                    AdvanceRestoration(operation);
                    continue;
                }
                if (operation.CleanupPending)
                {
                    operation.CleanupPending = !TryCleanupOwnedLeases(
                        operation,
                        retryAtNextBoundary: false,
                        releaseReservation: operation.CleanupReleaseReservation);
                    if (!operation.CleanupPending && operation.Phase == DadWakeTakeoverPhase.Cancelled)
                        FinalizeCancellation(operation);
                    else if (!operation.CleanupPending && operation.Phase == DadWakeTakeoverPhase.Blocked)
                        ClearActiveOperationIfMatches(operation);
                }
                AdvanceDueOperation(operation);
            }
        }
    }

    public void CancelOperation(string operationToken, string reason)
    {
        lock (gate)
        {
            var operation = operations.Values.FirstOrDefault(candidate =>
                string.Equals(candidate.Request.OperationToken, operationToken, StringComparison.OrdinalIgnoreCase));
            if (operation != null)
                Cancel(operation, reason);
        }
    }

    internal bool HasOwnedWork
    {
        get
        {
            lock (gate)
                return operations.Values.Any(static operation =>
                    !IsTerminal(operation.Phase) || operation.CleanupPending ||
                    operation.RestorationRequested || RequiresRestoration(operation));
        }
    }

    public DadWakeTakeoverResultDto? GetActiveStatus()
    {
        lock (gate)
        {
            if (string.IsNullOrWhiteSpace(activeOperationKey) ||
                !operations.TryGetValue(activeOperationKey, out var operation))
                return null;
            return BuildResult(operation).Clone();
        }
    }

    public void OnCoordinatorDisconnected()
    {
        lock (gate)
        {
            if (disposed || string.IsNullOrWhiteSpace(activeOperationKey) ||
                !operations.TryGetValue(activeOperationKey, out var operation))
                return;

            if (IsTerminal(operation.Phase))
            {
                if (operation.Phase == DadWakeTakeoverPhase.Ready && RequiresRestoration(operation) &&
                    !operation.RestorationRequested)
                {
                    // This callback runs every disconnected frame. Preserve the FIRST loss
                    // timestamp and the completed operation, not a sliding grace deadline.
                    operation.CoordinatorAvailable = false;
                    operation.ReadyDisconnectedAtUtc ??= utcNow();
                    operation.Summary = "Coordinator disconnected after takeover; waiting up to ten minutes for the same operation and exact identity to reconnect. No takeover command will replay.";
                    ExpireReadyReconnect(operation);
                }
                return;
            }

            operation.CoordinatorAvailable = false;
            ResetTitleLoginRetryProof(operation);
            operation.RelogRetryGate.Reset();
            operation.EmptyCharacterSelectRetryGate.ResetProof();
            operation.OwnedTitleLoginRetryGate.ResetProof();
            operation.HomeWorldReturnGate.ResetIdleProof();

            if (operation.Phase >= DadWakeTakeoverPhase.ResetCommitted)
            {
                operation.Summary = "Coordinator disconnected after GO; the committed takeover command is preserved and continues once its local safety gates are clear.";
                operation.UpdatedAtUtc = utcNow();
                return;
            }

            if (operation.Phase == DadWakeTakeoverPhase.AwaitingArHook &&
                !operation.LastSnapshot.DadOwnsCharacterPostprocess &&
                !operation.LastSnapshot.DadOwnsSuppression &&
                !operation.CharacterPostprocessArmed &&
                !operation.ReservationRequested)
                return;

            operation.CleanupReleaseReservation = true;
            operation.CleanupPending = !TryCleanupOwnedLeases(
                operation,
                retryAtNextBoundary: false,
                releaseReservation: true);
            operation.Phase = DadWakeTakeoverPhase.AwaitingArHook;
            operation.VermaxionMutationAuthorization = DadVermaxionMutationAuthorization.None;
            operation.LastSnapshot.DadOwnsCharacterPostprocess = false;
            operation.LastSnapshot.DadOwnsSuppression = false;
            operation.LastSnapshot.AutoRetainerSuppressed = false;
            operation.Summary = "Coordinator disconnected; temporary DAD leases and the VERMAXION reservation were released while the logical order remains active.";
            operation.UpdatedAtUtc = utcNow();
        }
    }

    private bool ExpireReadyReconnect(OperationState operation)
    {
        if (!operation.ReadyDisconnectedAtUtc.HasValue)
            return false;
        var now = utcNow();
        var lostAt = operation.ReadyDisconnectedAtUtc.Value;
        if (now >= lostAt && now - lostAt < ReadyReconnectGrace)
            return false;
        Cancel(operation, "Coordinator reconnect grace expired after takeover; ordinary cleanup is required.");
        return true;
    }

    private bool TryReconnectReady(OperationState operation)
    {
        var snapshot = ReadSnapshot(operation, forceExternalRefresh: true);
        var original = operation.ReadyIdentity;
        var current = snapshot.Participant;
        // Unknown/partial live evidence is wait-only; readable contradictory identity is not.
        if (original != null &&
            ((!current.WorkerSessionId.IsEmpty && !original.WorkerSessionId.Equals(current.WorkerSessionId)) ||
             (!current.ManagedAccountKey.IsEmpty && !original.ManagedAccountKey.Equals(current.ManagedAccountKey)) ||
             (HasCompleteLiveIdentity(current) && current.WorldReadyStable &&
              (!original.ActiveCharacterKey.Equals(current.ActiveCharacterKey) ||
               original.Character.ContentId != current.Character.ContentId))))
        {
            Block(operation, "Completed takeover identity changed during Coordinator reconnect.", cleanup: true);
            return false;
        }
        if (original == null || original.WorkerSessionId.IsEmpty || original.ManagedAccountKey.IsEmpty ||
            !snapshot.DadEnabled || !snapshot.RemoteMutationAllowed || !snapshot.ClientRouteConnected ||
            !snapshot.AccountMatches || !snapshot.CharacterKnownToAccount ||
            !original.WorkerSessionId.Equals(current.WorkerSessionId) ||
            !original.ManagedAccountKey.Equals(current.ManagedAccountKey) ||
            !IsExactStableLiveDestination(current, operation.ActiveRequest.CharacterKey) ||
            original.Character.ContentId != current.Character.ContentId)
            return false;

        operation.ReadyDisconnectedAtUtc = null;
        operation.CoordinatorAvailable = true;
        operation.Summary = "Coordinator reconnected to the completed exact takeover; current readiness rechecked without replaying reset or relog.";
        operation.UpdatedAtUtc = utcNow();
        return true;
    }

    private static bool MatchesReadyIdentity(OperationState operation, DadParticipantSnapshot current)
        => operation.ReadyIdentity is { } original &&
           original.WorkerSessionId.Equals(current.WorkerSessionId) &&
           original.ManagedAccountKey.Equals(current.ManagedAccountKey) &&
           original.ActiveCharacterKey.Equals(current.ActiveCharacterKey) &&
           original.Character.ContentId != 0 && original.Character.ContentId == current.Character.ContentId;

    public DadWakeTakeoverStopAllResult StopAll(string reason)
    {
        lock (gate)
        {
            var result = new DadWakeTakeoverStopAllResult();
            foreach (var operation in operations.Values.Where(static operation =>
                         !IsTerminal(operation.Phase) || operation.CleanupPending || RequiresRestoration(operation)))
            {
                Cancel(operation, string.IsNullOrWhiteSpace(reason) ? "Stopped by DAD Stop-all." : reason);
                result.CancelledCount++;
            }

            result.CleanupPending = operations.Values.Any(static operation =>
                operation.CleanupPending || operation.RestorationRequested || RequiresRestoration(operation));
            result.Summary = $"Cancelled {result.CancelledCount} takeover(s).";
            return result;
        }
    }

    private DadWakeTakeoverResultDto Prepare(OperationState operation)
    {
        if (IsTerminal(operation.Phase) || operation.Phase >= DadWakeTakeoverPhase.Prepared)
            return BuildResult(operation);
        operation.PreparationStarted = true;
        if (operation.NextEpochEligibleUtc.HasValue && utcNow() < operation.NextEpochEligibleUtc.Value)
            return BuildResult(operation, summary: $"Takeover epoch {operation.Epoch} is waiting for the five-second retry cadence.");
        if (operation.CleanupPending)
            return BuildResult(operation, summary: "Waiting for temporary DAD takeover state to finish releasing before preparation resumes.");

        var snapshot = Capture(operation, forceExternalRefresh: true);
        // Title-screen ownership is a valid normal takeover starting point. Route it
        // through the existing AutoRetainer/Lifestream proof path before active-character
        // and world-ready blockers can reject the operation.
        var titleIdleLogin = PrepareAutoRetainerTitleIdleLogin(operation, snapshot);
        if (titleIdleLogin is not null)
            return titleIdleLogin;
        var blocker = ValidateCoreTarget(snapshot, operation.ActiveRequest);
        if (!string.IsNullOrWhiteSpace(blocker))
            return Block(operation, blocker, cleanup: true);
        if (!operation.CoordinatorAvailable || !IsWorldAndLocalServicesSafe(snapshot))
        {
            return ReturnToReadinessWait(
                operation,
                snapshot,
                BuildReadinessWaitSummary(snapshot),
                releaseReservation: operation.ReservationRequested);
        }
        if (IsExternalAutomationBlocking(snapshot))
        {
            // An exact reservation owned by this operation may remain Pending/Granting while
            // VERMAXION drains to the handoff boundary. Any other hold is not a reason to keep a
            // prior DAD reservation or callback armed through an unsafe readiness wait.
            return ReturnToReadinessWait(
                operation,
                snapshot,
                BuildReadinessWaitSummary(snapshot),
                releaseReservation: operation.ReservationRequested && !IsOwnedReservationWait(snapshot));
        }
        if (!TryCaptureOriginalMultiModeState(operation, snapshot, out var captureBlocker))
            return Block(operation, captureBlocker, cleanup: true);

        DadVermaxionReservationStatus? reservation = null;
        if (!operation.ReservationRequested)
        {
            if (!TryAllocateReservationAttemptToken(operation, out var tokenError))
                return Block(operation, tokenError, cleanup: true);
            operation.ReservationRequested = true;
            reservation = target.ReserveVermaxion(BuildReservationScopedRequest(operation));
        }
        snapshot = Capture(operation, forceExternalRefresh: true);
        if (reservation?.IsRejected == true)
            return BeginNextEpoch(operation, reservation.Summary);
        if (IsRetryableReleasedReserveResponse(reservation))
        {
            var detail = string.IsNullOrWhiteSpace(reservation!.Summary)
                ? "VERMAXION returned Released directly from the v2 Reserve request."
                : $"VERMAXION returned Released directly from the v2 Reserve request: {reservation.Summary}";
            return BeginNextEpoch(operation, detail);
        }
        if (!operation.CoordinatorAvailable || !IsWorldAndLocalServicesSafe(snapshot))
            return ReturnToReadinessWait(operation, snapshot, BuildReadinessWaitSummary(snapshot), releaseReservation: true);
        if (snapshot.VermaxionMutationAuthorization != DadVermaxionMutationAuthorization.None)
            return PrepareFromVermaxionAuthorization(operation, snapshot);

        if (snapshot.VermaxionReservationAuthoritative)
        {
            operation.Summary = BuildReservationHoldSummary(
                snapshot.VermaxionReservationState,
                snapshot.ExternalAutomationActivity,
                snapshot.ExternalAutomationState,
                snapshot.VermaxionReservationSummary);
            operation.UpdatedAtUtc = utcNow();
            return BuildResult(operation, snapshot);
        }

        if (snapshot.ExternalAutomationHeld)
        {
            return ReturnToReadinessWait(
                operation,
                snapshot,
                $"{BuildExternalHoldSummary(snapshot)} No timeout; cancel to stop.",
                releaseReservation: true);
        }

        if (operation.Phase == DadWakeTakeoverPhase.AwaitingArHook)
        {
            snapshot = Capture(operation, forceExternalRefresh: true);
            blocker = ValidateCoreTarget(snapshot, operation.ActiveRequest);
            if (!string.IsNullOrWhiteSpace(blocker))
                return Block(operation, blocker, cleanup: true);
            if (!operation.CoordinatorAvailable || !IsPreReservationReady(snapshot))
                return ReturnToReadinessWait(operation, snapshot, BuildReadinessWaitSummary(snapshot), releaseReservation: true);

            if (operation.CharacterPostprocessArmed)
                return BuildResult(operation, snapshot, "Waiting for AutoRetainer character postprocess; no timeout; cancel to stop.");
            var armed = Invoke(
                () => target.ArmCharacterPostprocess(operation.ActiveRequest.OperationToken),
                "arm the AutoRetainer character postprocess request");
            if (!armed.Success)
                return BeginNextEpoch(operation, armed.Error);
            operation.CharacterPostprocessArmed = true;
            operation.Summary = "Waiting for AutoRetainer character postprocess; no timeout; cancel to stop.";
            operation.UpdatedAtUtc = utcNow();
            return BuildResult(operation, snapshot);
        }

        snapshot = Capture(operation, forceExternalRefresh: true);
        if (!operation.CoordinatorAvailable || !IsWorldAndLocalServicesSafe(snapshot) ||
            snapshot.ExternalAutomationHeld || !snapshot.SuppressionReadable ||
            !snapshot.DadOwnsCharacterPostprocess || !snapshot.DadOwnsSuppression ||
            !snapshot.AutoRetainerSuppressed)
        {
            var summary = IsWorldReadyStable(snapshot) && snapshot.AutoRetainerAvailable && !snapshot.AutoRetainerBusy
                ? BuildLeaseYieldSummary(snapshot)
                : BuildReadinessWaitSummary(snapshot);
            return ReturnToReadinessWait(operation, snapshot, summary, releaseReservation: true);
        }

        operation.Phase = DadWakeTakeoverPhase.Prepared;
        operation.Summary = "AR handoff acquired — waiting for crew with no timeout; cancel to stop.";
        operation.Acknowledgement = DadWakeAcknowledgementState.Accepted;
        operation.UpdatedAtUtc = utcNow();
        return BuildResult(operation, snapshot);
    }

    private static bool TryCaptureOriginalMultiModeState(
        OperationState operation,
        DadWakeTakeoverTargetSnapshot snapshot,
        out string blocker)
    {
        blocker = string.Empty;
        if (operation.OriginalMultiModeStateCaptured)
            return true;
        if (!snapshot.AutoRetainerAvailable || snapshot.AutoRetainerBusy)
        {
            blocker = "The pre-takeover AutoRetainer Multi Mode state could not be proven; no takeover mutation was allowed.";
            return false;
        }
        operation.OriginalMultiModeEnabled = snapshot.MultiModeEnabled;
        operation.OriginalMultiModeStateCaptured = true;
        return true;
    }

    private DadWakeTakeoverResultDto? PrepareAutoRetainerTitleIdleLogin(
        OperationState operation,
        DadWakeTakeoverTargetSnapshot snapshot,
        bool retryAccepted = false)
    {
        var titleFlowObserved = operation.TitleIdleOwnershipProven ||
                                operation.TitleMovieDismissalAttempted ||
                                DadTitleIdleLoginRules.IsTitleTakeoverSurface(snapshot);
        if (!titleFlowObserved)
            return null;

        if (!operation.CoordinatorAvailable)
        {
            ResetTitleLoginRetryProof(operation);
            operation.Summary = "AutoRetainer title login is paused because the coordinator route is unavailable; no command was issued.";
            operation.UpdatedAtUtc = utcNow();
            return BuildResult(operation, snapshot);
        }

        if (operation.TitleIdlePostMutationInvalidated)
        {
            operation.Summary = "The title takeover was invalidated by route or surface drift after DAD changed AutoRetainer state; no login will be issued for this operation.";
            operation.UpdatedAtUtc = utcNow();
            return BuildResult(operation, snapshot);
        }

        if (operation.TitleIdleMultiModeDisabledByDad &&
            !DadTitleIdleLoginRules.HasExactPostDisableSurface(snapshot))
        {
            operation.TitleIdlePostMutationInvalidated = true;
            operation.Summary = "The exact TitleMenu route/surface drifted after DAD disabled AutoRetainer Multi Mode; no login will be issued for this operation.";
            operation.UpdatedAtUtc = utcNow();
            return BuildResult(operation, snapshot);
        }

        if (!operation.TitleIdleOwnershipProven &&
            snapshot.TitleSurface == DadTitleSurface.TitleMovie)
        {
            if (operation.TitleMovieDismissalAttempted)
            {
                operation.Summary = "One exact MovieStaffList Escape was already queued; waiting for a fresh valid TitleMenu before any login proof.";
                operation.UpdatedAtUtc = utcNow();
                return BuildResult(operation, snapshot);
            }
            if (!DadTitleIdleLoginRules.CanDismissExactTitleMovie(snapshot))
            {
                operation.Summary = DadTitleIdleLoginRules.BuildMovieWaitSummary(snapshot);
                operation.UpdatedAtUtc = utcNow();
                return BuildResult(operation, snapshot);
            }

            // Mark before crossing the framework-thread queue boundary. A lost acknowledgement
            // must never cause a second typed Escape.
            operation.TitleMovieDismissalAttempted = true;
            var dismissed = Invoke(
                () => target is IDadTitleMovieDismissalTarget movieTarget
                    ? movieTarget.DismissExactTitleMovie()
                    : DadWakeTakeoverActionResult.Rejected(
                        "The internal exact MovieStaffList dismissal target is unavailable."),
                "queue one exact MovieStaffList Escape");
            if (!dismissed.Success)
            {
                return Block(
                    operation,
                    $"{dismissed.Error} The one-shot movie dismissal will not replay.",
                    cleanup: true);
            }

            operation.Summary = "One exact MovieStaffList Escape was queued from readable idle automation state; waiting for a fresh valid TitleMenu before login.";
            operation.UpdatedAtUtc = utcNow();
            return BuildResult(operation, snapshot);
        }

        if (operation.TitleMovieDismissalAttempted &&
            snapshot.TitleSurface != DadTitleSurface.TitleMenu)
        {
            operation.Summary = "The title movie dismissal was consumed; waiting for a fresh valid TitleMenu before any login proof.";
            operation.UpdatedAtUtc = utcNow();
            return BuildResult(operation, snapshot);
        }

        if (!DadTitleIdleLoginRules.CanContinueOwnedAttempt(snapshot))
        {
            ResetTitleLoginRetryProof(operation);
            operation.Summary = DadTitleIdleLoginRules.BuildWaitSummary(snapshot);
            operation.UpdatedAtUtc = utcNow();
            return BuildResult(operation, snapshot);
        }
        operation.TitleIdleOwnershipProven = true;

        if (!TryCaptureOriginalMultiModeState(operation, snapshot, out var captureBlocker))
            return Block(operation, captureBlocker, cleanup: true);

        if (snapshot.MultiModeEnabled && !operation.TitleIdleMultiModeDisableAttempted)
        {
            // Mark before invoking so rejection, reentrancy, or a lost reply can never repeat the
            // AutoRetainer mutation. SetMultiModeEnabled also verifies the returned state.
            operation.TitleIdleMultiModeDisableAttempted = true;
            operation.TitleIdleMultiModeDisabledByDad = true;
            operation.AnyTakeoverMutation = true;
            var disable = Invoke(
                () => target.SetMultiModeEnabled(false),
                "disable and verify AutoRetainer Multi Mode for the title login");
            if (!disable.Success)
                return Block(operation, disable.Error, cleanup: true);

            operation.Summary = "True-idle TitleMenu was proven; AutoRetainer Multi Mode was disabled once and verified off. DAD will recapture every gate before login.";
            operation.UpdatedAtUtc = utcNow();
            return BuildResult(operation, snapshot);
        }

        if (snapshot.MultiModeEnabled)
        {
            operation.Summary = "True-idle title login is waiting for fresh verification that Multi Mode is disabled; the disable mutation will not repeat.";
            operation.UpdatedAtUtc = utcNow();
            return BuildResult(operation, snapshot);
        }

        // Nothing may intervene between this forced title/identity/ownership read and the exact relog command.
        snapshot = Capture(operation, forceExternalRefresh: true);
        var blocker = ValidateCoreTarget(snapshot, operation.ActiveRequest);
        if (!string.IsNullOrWhiteSpace(blocker))
            return Block(operation, blocker, cleanup: true);
        if (!operation.CoordinatorAvailable ||
            !DadTitleIdleLoginRules.HasExactStableRoute(snapshot) ||
            !DadTitleIdleLoginRules.CanContinueOwnedAttempt(snapshot) ||
            snapshot.MultiModeEnabled)
        {
            ResetTitleLoginRetryProof(operation);
            if (!retryAccepted && operation.TitleIdleMultiModeDisabledByDad &&
                !DadTitleIdleLoginRules.HasExactPostDisableSurface(snapshot))
            {
                operation.TitleIdlePostMutationInvalidated = true;
            }
            operation.Summary = DadTitleIdleLoginRules.BuildWaitSummary(snapshot);
            operation.UpdatedAtUtc = utcNow();
            return BuildResult(operation, snapshot);
        }

        if (operation.TitleIdleLoginAttemptCount > 0 &&
            !string.Equals(operation.TitleIdleLoginRouteIdentity, BuildTitleLoginRouteIdentity(snapshot), StringComparison.OrdinalIgnoreCase))
        {
            return Block(operation, "The frozen title-login worker/account route changed; no login will replay.", cleanup: true);
        }

        if (retryAccepted)
        {
            // A second forced capture must still prove the complete idle window.
            // Keep the accepted latch until this last pre-command proof succeeds.
            if (!CanRetryAcceptedTitleLogin(operation, snapshot))
                return BuildResult(operation, snapshot);
            operation.TitleIdleRelogCommandAttempted = false;
            operation.RelogCommandAttempted = false;
        }

        if (operation.TitleIdleNextLoginAttemptUtc.HasValue && utcNow() < operation.TitleIdleNextLoginAttemptUtc.Value)
        {
            operation.Summary = $"Lifestream explicitly rejected the prior title login; waiting for the five-second retry cadence and fresh CanAutoLogin proof before attempt {operation.TitleIdleLoginAttemptCount + 1}.";
            operation.UpdatedAtUtc = utcNow();
            return BuildResult(operation, snapshot);
        }

        if (!operation.TitleIdleRelogCommandAttempted)
        {
            // Mark before invoking: uncertainty remains terminal. Accepted work may
            // retry only after a later complete safe-title idle window proves an abort.
            operation.TitleIdleRelogCommandAttempted = true;
            operation.RelogCommandAttempted = true;
            operation.TitleIdleLoginRouteIdentity = BuildTitleLoginRouteIdentity(snapshot);
            ResetTitleLoginRetryProof(operation);
            operation.AnyTakeoverMutation = true;
            operation.TitleIdleLoginAttemptCount++;
            DadLifestreamLoginResult login;
            try
            {
                login = target.ConnectAndLogin(operation.ActiveRequest);
            }
            catch (Exception exception)
            {
                login = new DadLifestreamLoginResult(
                    DadLifestreamLoginOutcome.Uncertain,
                    $"Lifestream title-login invocation threw {exception.GetType().Name}.");
            }
            if (login.Outcome == DadLifestreamLoginOutcome.ExplicitFalse)
            {
                operation.TitleIdleRelogCommandAttempted = false;
                operation.RelogCommandAttempted = false;
                operation.Phase = DadWakeTakeoverPhase.AwaitingArHook;
                operation.TitleIdleNextLoginAttemptUtc = utcNow() + TimeSpan.FromSeconds(5);
                operation.Summary = $"{login.Summary} DAD will retry only after the five-second cadence and a fresh exact title/route/AutoRetainer/VERMAXION/Lifestream/CanAutoLogin proof.";
                operation.UpdatedAtUtc = utcNow();
                return BuildResult(operation, snapshot);
            }
            if (login.Outcome == DadLifestreamLoginOutcome.Uncertain)
            {
                return Block(
                    operation,
                    $"{login.Summary} The title login will not replay because the IPC outcome is uncertain.",
                    cleanup: true);
            }

            operation.RelogIssuedUtc = utcNow();
            operation.TitleIdleNextLoginAttemptUtc = null;
        }

        operation.Phase = DadWakeTakeoverPhase.WaitingForCharacter;
        operation.CommitKind = DadWakeCommitKind.Relog;
        operation.Acknowledgement = DadWakeAcknowledgementState.Executed;
        operation.Summary = $"Lifestream accepted title login attempt {operation.TitleIdleLoginAttemptCount} for {operation.ActiveRequest.CharacterKey}; waiting for arrival or a fresh safe idle title retry window.";
        operation.UpdatedAtUtc = utcNow();
        return BuildResult(operation, snapshot);
    }

    private bool CanRetryAcceptedTitleLogin(OperationState operation, DadWakeTakeoverTargetSnapshot snapshot)
    {
        if (!operation.CoordinatorAvailable || operation.TitleIdlePostMutationInvalidated ||
            snapshot.MultiModeEnabled || !DadTitleIdleLoginRules.CanContinueOwnedAttempt(snapshot))
        {
            ResetTitleLoginRetryProof(operation);
            operation.Summary = !operation.CoordinatorAvailable
                ? "Accepted title login is waiting for the coordinator; no duplicate login was issued."
                : $"Accepted title login attempt {operation.TitleIdleLoginAttemptCount} remains pending. {DadTitleIdleLoginRules.BuildWaitSummary(snapshot)}";
            operation.UpdatedAtUtc = utcNow();
            return false;
        }
        if (!string.Equals(operation.TitleIdleLoginRouteIdentity, BuildTitleLoginRouteIdentity(snapshot), StringComparison.OrdinalIgnoreCase))
        {
            Block(operation, "The frozen title-login worker/account route changed; no login will replay.", cleanup: true);
            return false;
        }
        var now = utcNow();
        if (!operation.TitleIdleRetryLastObservationUtc.HasValue ||
            now < operation.TitleIdleRetryLastObservationUtc.Value ||
            now - operation.TitleIdleRetryLastObservationUtc.Value > TitleLoginRetryMaxObservationGap)
        {
            operation.TitleIdleRetrySafeSinceUtc = now;
        }
        operation.TitleIdleRetryLastObservationUtc = now;
        if (operation.TitleIdleRetrySafeSinceUtc.HasValue &&
            now - operation.TitleIdleRetrySafeSinceUtc.Value >= TitleLoginRetryIdleDelay)
            return true;
        operation.Summary = $"Accepted title login attempt {operation.TitleIdleLoginAttemptCount} returned to idle TitleMenu; waiting for five continuously fresh safe idle seconds before attempt {operation.TitleIdleLoginAttemptCount + 1}.";
        operation.UpdatedAtUtc = now;
        return false;
    }

    private static string BuildTitleLoginRouteIdentity(DadWakeTakeoverTargetSnapshot snapshot)
        => $"{snapshot.Participant.WorkerSessionId.Value}|{snapshot.Participant.ManagedAccountKey.Value}";

    private static void ResetTitleLoginRetryProof(OperationState operation)
    {
        operation.TitleIdleRetrySafeSinceUtc = null;
        operation.TitleIdleRetryLastObservationUtc = null;
    }

    private DadWakeTakeoverResultDto PrepareFromVermaxionAuthorization(
        OperationState operation,
        DadWakeTakeoverTargetSnapshot snapshot)
    {
        var authorization = snapshot.VermaxionMutationAuthorization;
        var authenticatedAutoPartyWake =
            DadAutoPartyInboundAdmissionService.IsAuthenticatedAutoPartyWake(operation.ActiveRequest);
        if (authorization == DadVermaxionMutationAuthorization.None)
            return BuildResult(operation, snapshot);

        if (!operation.CoordinatorAvailable || !IsWorldMutationSafe(snapshot))
        {
            return ReturnToReadinessWait(operation, snapshot, BuildReadinessWaitSummary(snapshot), releaseReservation: true);
        }
        if (snapshot.MultiModeEnabled && !AllowsMultiModeDuringPreparation(snapshot, authenticatedAutoPartyWake))
        {
            operation.Summary = authorization == DadVermaxionMutationAuthorization.Granted
                ? "VERMAXION grant received; waiting for verified AutoRetainer off/idle state."
                : BuildReservationHoldSummary(
                    snapshot.VermaxionReservationState,
                    snapshot.ExternalAutomationActivity,
                    snapshot.ExternalAutomationState,
                    snapshot.VermaxionReservationSummary);
            return BuildResult(operation, snapshot);
        }
        if (!snapshot.SuppressionReadable || snapshot.AutoRetainerSuppressed && !snapshot.DadOwnsSuppression)
        {
            operation.Summary = BuildLeaseYieldSummary(snapshot);
            return BuildResult(operation, snapshot);
        }

        // Re-read the grant/compatibility evidence at the exact suppression boundary. A hold that
        // starts inside the status cache window must win before DAD mutates AutoRetainer state.
        snapshot = Capture(operation, forceExternalRefresh: true);
        var blocker = ValidateCoreTarget(snapshot, operation.ActiveRequest);
        if (!string.IsNullOrWhiteSpace(blocker))
            return Block(operation, blocker, cleanup: true);
        if (!operation.CoordinatorAvailable || !IsWorldMutationSafe(snapshot) ||
            (snapshot.MultiModeEnabled && !AllowsMultiModeDuringPreparation(snapshot, authenticatedAutoPartyWake)) || !snapshot.SuppressionReadable ||
            snapshot.AutoRetainerSuppressed && !snapshot.DadOwnsSuppression ||
            snapshot.VermaxionMutationAuthorization == DadVermaxionMutationAuthorization.None)
        {
            return ReturnToReadinessWait(operation, snapshot, BuildReadinessWaitSummary(snapshot), releaseReservation: true);
        }

        operation.SuppressionAcquired = true;
        var acquire = Invoke(
            target.AcquireSuppression,
            authorization == DadVermaxionMutationAuthorization.Granted
                ? "acquire DAD AutoRetainer suppression after VERMAXION grant"
                : "acquire DAD AutoRetainer suppression from verified-idle compatibility evidence");
        operation.SuppressionAcquired |= acquire.Success;
        snapshot = Capture(operation, forceExternalRefresh: true);
        operation.SuppressionAcquired |= snapshot.DadOwnsSuppression;
        if (!operation.CoordinatorAvailable || !IsWorldMutationSafe(snapshot))
        {
            return ReturnToReadinessWait(operation, snapshot, BuildReadinessWaitSummary(snapshot), releaseReservation: true);
        }
        if (!acquire.Success || !snapshot.DadOwnsSuppression || !snapshot.AutoRetainerSuppressed ||
            snapshot.AutoRetainerBusy || (snapshot.MultiModeEnabled && !AllowsMultiModeDuringPreparation(snapshot, authenticatedAutoPartyWake)) ||
            snapshot.VermaxionMutationAuthorization == DadVermaxionMutationAuthorization.None)
        {
            var summary = acquire.Success
                ? authorization == DadVermaxionMutationAuthorization.Granted
                    ? "VERMAXION granted, but DAD could not verify suppression with AutoRetainer off/idle."
                    : BuildReservationHoldSummary(
                        snapshot.VermaxionReservationState,
                        snapshot.ExternalAutomationActivity,
                        snapshot.ExternalAutomationState,
                        snapshot.VermaxionReservationSummary)
                : acquire.Error;
            return ReturnToReadinessWait(operation, snapshot, summary, releaseReservation: true);
        }

        operation.VermaxionMutationAuthorization = snapshot.VermaxionMutationAuthorization;
        operation.Phase = DadWakeTakeoverPhase.Prepared;
        operation.Summary = BuildPreparedSummary(operation.VermaxionMutationAuthorization);
        operation.Acknowledgement = DadWakeAcknowledgementState.Accepted;
        operation.UpdatedAtUtc = utcNow();
        return BuildResult(operation, snapshot);
    }

    private DadWakeTakeoverResultDto Commit(OperationState operation, DadWakeTakeoverRequestDto request)
    {
        if (IsTerminal(operation.Phase))
            return BuildResult(operation);
        if (request.CommitKind == DadWakeCommitKind.None || !request.ExecutionTimeUtc.HasValue)
            return Block(operation, "GO requires a commit kind and execution time.", cleanup: true);

        var execution = EnsureUtc(request.ExecutionTimeUtc.Value);
        if (request.CommitKind == DadWakeCommitKind.Reset)
        {
            if (operation.Phase > DadWakeTakeoverPhase.Prepared)
                return BuildResult(operation);
            if (operation.Phase != DadWakeTakeoverPhase.Prepared)
                return BuildResult(operation, summary: "Reset GO rejected until this client is Prepared.", acknowledgement: DadWakeAcknowledgementState.Rejected);
            var snapshot = Capture(operation, forceExternalRefresh: true);
            var blocker = ValidateCoreTarget(snapshot, operation.ActiveRequest);
            if (!string.IsNullOrWhiteSpace(blocker))
                return Block(operation, blocker, cleanup: true);
            if (!operation.CoordinatorAvailable || !CanAcceptResetGo(operation, snapshot))
            {
                ReturnToReadinessWait(
                    operation,
                    snapshot,
                    $"Reset GO not accepted: {BuildReadinessWaitSummary(snapshot)}",
                    releaseReservation: true);
                return BuildResult(operation, acknowledgement: DadWakeAcknowledgementState.Rejected);
            }
            operation.Phase = DadWakeTakeoverPhase.ResetCommitted;
            operation.CommitKind = DadWakeCommitKind.Reset;
            operation.ExecutionTimeUtc = execution;
            operation.Acknowledgement = DadWakeAcknowledgementState.Accepted;
            operation.Summary = $"Coordinated reset scheduled for {execution:O}";
        }
        else
        {
            if (operation.Phase > DadWakeTakeoverPhase.ResetVerified)
                return BuildResult(operation);
            if (operation.Phase != DadWakeTakeoverPhase.ResetVerified)
                return BuildResult(operation, summary: "Relog GO rejected until reset is verified.", acknowledgement: DadWakeAcknowledgementState.Rejected);
            operation.Phase = DadWakeTakeoverPhase.RelogCommitted;
            operation.CommitKind = DadWakeCommitKind.Relog;
            operation.ExecutionTimeUtc = execution;
            operation.Acknowledgement = DadWakeAcknowledgementState.Accepted;
            operation.Summary = $"Coordinated relog scheduled for {execution:O}";
        }

        operation.UpdatedAtUtc = utcNow();
        AdvanceDueOperation(operation);
        return BuildResult(operation);
    }

    private void AdvanceDueOperation(OperationState operation)
    {
        if (IsTerminal(operation.Phase) || operation.CleanupPending)
            return;
        if (operation.Phase == DadWakeTakeoverPhase.AwaitingArHook)
        {
            if (operation.PreparationStarted)
                Prepare(operation);
        }

        if (operation.Phase == DadWakeTakeoverPhase.PostprocessOwned)
        {
            var snapshot = Capture(operation, forceExternalRefresh: true);
            var blocker = ValidateCoreTarget(snapshot, operation.ActiveRequest);
            if (!string.IsNullOrWhiteSpace(blocker))
            {
                Block(operation, blocker, cleanup: true);
            }
            else if (!IsPreparedStateValid(operation, snapshot))
            {
                ReturnToReadinessWait(
                    operation,
                    snapshot,
                    BuildReadinessWaitSummary(snapshot),
                    releaseReservation: true);
            }
        }

        if (operation.Phase == DadWakeTakeoverPhase.Prepared)
        {
            var snapshot = Capture(operation, forceExternalRefresh: true);
            var blocker = ValidateCoreTarget(snapshot, operation.ActiveRequest);
            if (!string.IsNullOrWhiteSpace(blocker))
            {
                Block(operation, blocker, cleanup: true);
            }
            else if (!IsPreparedStateValid(operation, snapshot))
            {
                ReturnToReservationWait(operation, snapshot);
            }
            else if (operation.VermaxionMutationAuthorization != DadVermaxionMutationAuthorization.None &&
                     operation.VermaxionMutationAuthorization != snapshot.VermaxionMutationAuthorization)
            {
                operation.VermaxionMutationAuthorization = snapshot.VermaxionMutationAuthorization;
                operation.Summary = BuildPreparedSummary(operation.VermaxionMutationAuthorization);
                operation.UpdatedAtUtc = utcNow();
            }
        }

        if (operation.Phase is DadWakeTakeoverPhase.ResetCommitted or DadWakeTakeoverPhase.RelogCommitted &&
            operation.ExecutionTimeUtc.HasValue && utcNow() >= operation.ExecutionTimeUtc.Value)
        {
            if (operation.Phase == DadWakeTakeoverPhase.ResetCommitted)
                ExecuteReset(operation);
            else
            {
                ExecuteRelog(operation);
                return;
            }
        }

        if (operation.Phase == DadWakeTakeoverPhase.WaitingForCharacter)
            VerifyDestination(operation);
    }

    private void ExecuteReset(OperationState operation)
    {
        if (operation.ResetCommandAttempted)
        {
            TryFinalizeExecutedReset(operation);
            return;
        }

        if (!CanContinueCommittedReset(operation, forceExternalRefresh: true, out var initialSnapshot))
            return;

        if (TryVerifyAlreadyOnlineReset(operation, initialSnapshot))
            return;

        if (!operation.MultiModeDisableAttempted)
        {
            operation.MultiModeDisableAttempted = true;
            operation.AnyTakeoverMutation = true;
            var disableMulti = Invoke(() => target.SetMultiModeEnabled(false), "disable AutoRetainer Multi Mode");
            if (!disableMulti.Success)
            {
                BeginNextEpoch(operation, disableMulti.Error);
                return;
            }
        }

        if (!CanContinueCommittedReset(operation, forceExternalRefresh: true, out var afterMultiMode))
            return;
        if (TryVerifyAlreadyOnlineReset(operation, afterMultiMode))
            return;
        if (!operation.DisableAutoRetainerAttempted)
        {
            operation.DisableAutoRetainerAttempted = true;
            operation.AnyTakeoverMutation = true;
            var disableAr = Invoke(
                () => target.ExecuteCommand(DadWakeTakeoverCommand.DisableAutoRetainer, operation.ActiveRequest),
                "send /ays d");
            if (!disableAr.Success)
            {
                BeginNextEpoch(operation, disableAr.Error);
                return;
            }
        }

        if (!CanContinueCommittedReset(operation, forceExternalRefresh: true, out _))
            return;
        if (!operation.ResetCommandAttempted)
        {
            operation.ResetCommandAttempted = true;
            operation.AnyTakeoverMutation = true;
            var reset = Invoke(
                () => target.ExecuteCommand(DadWakeTakeoverCommand.ResetAutoRetainer, operation.ActiveRequest),
                "send /ays reset");
            if (!reset.Success)
            {
                BeginNextEpoch(operation, reset.Error);
                return;
            }
        }

        operation.ResetIssuedUtc ??= utcNow();
        TryFinalizeExecutedReset(operation);
    }

    private bool TryFinalizeExecutedReset(OperationState operation)
    {
        // /ays reset already committed and executed once. Callback release is cleanup, so keep
        // retrying it even if the world becomes unsafe after the command; no new mutation command
        // is allowed and relog cannot be committed until this transition reaches ResetVerified.
        if (operation.CharacterPostprocessArmed)
        {
            if (!target.FinishCharacterPostprocess(retryAtNextBoundary: false))
            {
                operation.Summary = "Coordinated reset executed once; waiting for the DAD AutoRetainer callback lease to finish before relog can be committed.";
                operation.UpdatedAtUtc = utcNow();
                return false;
            }

            operation.CharacterPostprocessArmed = false;
            operation.LastSnapshot.DadOwnsCharacterPostprocess = false;
        }

        operation.Phase = DadWakeTakeoverPhase.ResetVerified;
        operation.Acknowledgement = DadWakeAcknowledgementState.Executed;
        operation.Summary = "Coordinated reset executed and verified; waiting for crew reset barrier.";
        operation.UpdatedAtUtc = utcNow();
        return true;
    }

    private bool TryVerifyAlreadyOnlineReset(OperationState operation, DadWakeTakeoverTargetSnapshot snapshot)
    {
        if (operation.VermaxionMutationAuthorization != DadVermaxionMutationAuthorization.AutoRetainerIdle ||
            snapshot.MultiModeEnabled ||
            !IsExactStableLiveDestination(snapshot.Participant, operation.ActiveRequest.CharacterKey))
        {
            return false;
        }

        // Preserve the reset acknowledgement even when this account needs no AR
        // reset. The coordinator must still send this slot's relog GO before Ready.
        if (!TryFinalizeExecutedReset(operation))
            return true;
        operation.Summary = "Already-online idle character verified without AR reset; waiting for the coordinator relog GO.";
        return true;
    }

    private void ExecuteRelog(OperationState operation, bool retry = false)
    {
        var snapshot = Capture(operation, forceExternalRefresh: true);
        var blocker = ValidateCoreTarget(snapshot, operation.ActiveRequest);
        if (!string.IsNullOrWhiteSpace(blocker))
        {
            Block(operation, blocker, cleanup: true);
            return;
        }
        if (IsExactStableLiveDestination(snapshot.Participant, operation.ActiveRequest.CharacterKey))
        {
            operation.Phase = DadWakeTakeoverPhase.WaitingForCharacter;
            operation.Acknowledgement = DadWakeAcknowledgementState.Executed;
            operation.Summary = "Correct character required no relog; verifying the pre-AR destination gate.";
            operation.UpdatedAtUtc = utcNow();
            VerifyDestination(operation);
            return;
        }
        if (!CanExecuteRelogNow(operation, snapshot))
        {
            operation.RelogRetryGate.Reset();
            operation.HomeWorldReturnGate.ResetIdleProof();
            operation.Summary = $"Committed relog is waiting without timeout: {BuildReadinessWaitSummary(snapshot)}";
            operation.UpdatedAtUtc = utcNow();
            return;
        }

        if (operation.RelogCommandAttempted && !retry)
            return;

        if (retry && !CanRetryRelog(operation, snapshot))
            return;

        if (!HasCompleteLiveIdentity(snapshot.Participant))
        {
            operation.Summary = "Committed relog is waiting for a complete live source character identity; no command was issued.";
            operation.UpdatedAtUtc = utcNow();
            return;
        }

        if (!PrepareHomeWorldBeforeRelog(operation, snapshot))
            return;

        // Nothing may intervene between this forced safety read and the relog command.
        snapshot = Capture(operation, forceExternalRefresh: true);
        blocker = ValidateCoreTarget(snapshot, operation.ActiveRequest);
        if (!string.IsNullOrWhiteSpace(blocker))
        {
            Block(operation, blocker, cleanup: true);
            return;
        }
        if (IsExactStableLiveDestination(snapshot.Participant, operation.ActiveRequest.CharacterKey))
        {
            operation.Phase = DadWakeTakeoverPhase.WaitingForCharacter;
            operation.Acknowledgement = DadWakeAcknowledgementState.Executed;
            operation.Summary = "Correct character required no relog; verifying the pre-AR destination gate.";
            operation.UpdatedAtUtc = utcNow();
            VerifyDestination(operation);
            return;
        }
        if (!CanExecuteRelogNow(operation, snapshot))
        {
            operation.RelogRetryGate.Reset();
            operation.HomeWorldReturnGate.ResetIdleProof();
            operation.Summary = $"Committed relog is waiting without timeout: {BuildReadinessWaitSummary(snapshot)}";
            operation.UpdatedAtUtc = utcNow();
            return;
        }
        if (!HasCompleteLiveIdentity(snapshot.Participant))
        {
            operation.Summary = "Committed relog is waiting for a complete live source character identity; no command was issued.";
            operation.UpdatedAtUtc = utcNow();
            return;
        }
        if (retry && !CanRetryRelog(operation, snapshot))
            return;
        if (!PrepareHomeWorldBeforeRelog(operation, snapshot))
            return;

        operation.RelogSourceCharacterKey = snapshot.Participant.ActiveCharacterKey;
        operation.RelogSourceIdentity = DadSafeIdleRetryGate.Identity(snapshot.Participant);
        operation.RelogIdentityTransitionObserved = false;
        operation.RelogCommandAttempted = true;
        operation.RelogRetryGate.Reset();
        operation.RelogAttemptCount++;
        operation.AnyTakeoverMutation = true;
        var relog = Invoke(
            () => target.ExecuteCommand(DadWakeTakeoverCommand.RelogCharacter, operation.ActiveRequest),
            $"send /ays relog {operation.ActiveRequest.CharacterKey}");
        if (!relog.Success)
        {
            Block(operation, $"{relog.Error} Relog dispatch failed or is uncertain; no automatic replay is permitted.", cleanup: true);
            return;
        }
        operation.RelogIssuedUtc = utcNow();

        operation.Phase = DadWakeTakeoverPhase.WaitingForCharacter;
        operation.Acknowledgement = DadWakeAcknowledgementState.Executed;
        operation.Summary = $"Relog attempt {operation.RelogAttemptCount} issued for {operation.ActiveRequest.CharacterKey}; retaining DAD suppression through login.";
        operation.UpdatedAtUtc = utcNow();
    }

    private bool CanRetryRelog(OperationState operation, DadWakeTakeoverTargetSnapshot snapshot)
    {
        if (!string.Equals(operation.RelogSourceIdentity, DadSafeIdleRetryGate.Identity(snapshot.Participant), StringComparison.OrdinalIgnoreCase))
        {
            Block(operation, "The frozen relog source identity changed; no automatic replay is permitted.", cleanup: true);
            return false;
        }
        if (!operation.CoordinatorAvailable || !snapshot.SuppressionReadable ||
            !CanExecuteRelogNow(operation, snapshot))
        {
            operation.RelogRetryGate.Reset();
            operation.Summary = "Relog retry is waiting for connected coordinator, safe automation and verified DAD suppression ownership.";
            operation.UpdatedAtUtc = utcNow();
            return false;
        }
        if (!operation.RelogRetryGate.Observe(snapshot.Participant, utcNow()))
        {
            operation.Summary = $"Relog source character {operation.RelogSourceCharacterKey} is still loaded; waiting for five continuously fresh safe idle seconds before retrying.";
            operation.UpdatedAtUtc = utcNow();
            return false;
        }
        return true;
    }

    private bool PrepareHomeWorldBeforeRelog(
        OperationState operation,
        DadWakeTakeoverTargetSnapshot snapshot)
    {
        if (operation.HomeWorldReturnGate.InvocationCount > 0 && !operation.CoordinatorAvailable)
        {
            operation.HomeWorldReturnGate.ResetIdleProof();
            operation.Summary = "Return-home retry is waiting for the coordinator to reconnect.";
            operation.UpdatedAtUtc = utcNow();
            return false;
        }
        var decision = operation.HomeWorldReturnGate.Evaluate(
            snapshot.Participant,
            snapshot.LifestreamAvailable,
            snapshot.LifestreamBusy,
            operation.ActiveRequest.CharacterKey,
            utcNow());
        switch (decision.Action)
        {
            case DadHomeWorldReturnAction.Ready:
                operation.Summary = decision.Summary;
                operation.UpdatedAtUtc = utcNow();
                return true;
            case DadHomeWorldReturnAction.InvokeLifestream:
                operation.HomeWorldReturnStarted = true;
                operation.Summary = decision.Summary;
                operation.UpdatedAtUtc = utcNow();
                var result = target.ChangeWorld(decision.DestinationWorldName);
                operation.HomeWorldReturnGate.RecordInvocationResult(result, utcNow());
                if (result.Outcome == DadLifestreamChangeWorldOutcome.Uncertain)
                {
                    Block(
                        operation,
                        $"Return-home travel failed closed before relog: {result.Summary}",
                        cleanup: true);
                    return false;
                }
                // Do not advance the gate again using the pre-command snapshot.
                operation.Summary = $"Return-home attempt {operation.HomeWorldReturnGate.InvocationCount}: {result.Summary} Waiting for a fresh live observation.";
                operation.UpdatedAtUtc = utcNow();
                return false;
            case DadHomeWorldReturnAction.Wait:
                operation.HomeWorldReturnStarted = true;
                operation.Summary = decision.Summary;
                operation.UpdatedAtUtc = utcNow();
                return false;
            default:
                Block(operation, decision.Summary, cleanup: true);
                return false;
        }
    }

    private void VerifyDestination(OperationState operation)
    {
        var snapshot = Capture(operation, forceExternalRefresh: true);
        var blocker = ValidateCoreTarget(snapshot, operation.ActiveRequest);
        if (!string.IsNullOrWhiteSpace(blocker))
        {
            Block(operation, blocker, cleanup: true);
            return;
        }
        var participant = snapshot.Participant;
        if (operation.RelogCommandAttempted && !HasCompleteLiveIdentity(participant))
            operation.RelogIdentityTransitionObserved = true;
        if (TryRecoverFailedLogin(operation, snapshot))
            return;
        if (operation.TitleIdleRelogCommandAttempted)
        {
            if (!HasCompleteLiveIdentity(participant))
            {
                if (CanRetryAcceptedTitleLogin(operation, snapshot))
                    PrepareAutoRetainerTitleIdleLogin(operation, snapshot, retryAccepted: true);
                return;
            }
            ResetTitleLoginRetryProof(operation);
        }
        if (!HasCompleteLiveIdentity(participant))
        {
            operation.RelogRetryGate.Reset();
            if (operation.RelogCommandAttempted)
            {
                operation.RelogIdentityTransitionObserved = true;
                operation.Summary = "A real relog identity transition was observed; waiting for a complete live local character identity with a nonzero Content ID.";
            }
            else
            {
                operation.Summary = "Waiting for a complete live local character identity with a nonzero Content ID.";
            }
            operation.UpdatedAtUtc = utcNow();
            return;
        }
        if (!participant.WorldReadyStable)
        {
            operation.RelogRetryGate.Reset();
            if (operation.RelogCommandAttempted &&
                !operation.RelogSourceCharacterKey.IsEmpty &&
                !string.Equals(
                    participant.ActiveCharacterKey.Value,
                    operation.RelogSourceCharacterKey.Value,
                    StringComparison.OrdinalIgnoreCase))
            {
                operation.RelogIdentityTransitionObserved = true;
            }
            operation.Summary = "Waiting for live world/login stability; the relog command will not replay.";
            operation.UpdatedAtUtc = utcNow();
            return;
        }
        if (IsExactLiveDestination(participant, operation.ActiveRequest.CharacterKey))
        {
            if (operation.RelogCommandAttempted)
                operation.RelogIdentityTransitionObserved = true;
        }
        else
        {
            var sourceStillLoaded = !operation.RelogSourceCharacterKey.IsEmpty &&
                                    string.Equals(
                                        participant.ActiveCharacterKey.Value,
                                        operation.RelogSourceCharacterKey.Value,
                                        StringComparison.OrdinalIgnoreCase);
            if (sourceStillLoaded && operation.RelogCommandAttempted && !operation.TitleIdleRelogCommandAttempted)
            {
                if (CanRetryRelog(operation, snapshot))
                    ExecuteRelog(operation, retry: true);
                return;
            }

            operation.RelogIdentityTransitionObserved = true;
            Block(
                operation,
                sourceStillLoaded
                    ? $"Source character {operation.RelogSourceCharacterKey} returned after live identity-transition proof instead of frozen target {operation.ActiveRequest.CharacterKey}."
                    : $"The one-shot relog settled on live character {participant.ActiveCharacterKey} instead of frozen target {operation.ActiveRequest.CharacterKey} after identity-transition proof.",
                cleanup: true);
            return;
        }

        if (operation.CharacterPostprocessArmed)
        {
            if (!target.FinishCharacterPostprocess(retryAtNextBoundary: false))
            {
                operation.Summary = "Destination verified; waiting for the DAD AutoRetainer callback lease to release.";
                return;
            }

            operation.CharacterPostprocessArmed = false;
            operation.LastSnapshot.DadOwnsCharacterPostprocess = false;
        }

        if (operation.ReservationRequested)
        {
            if (!TryReleaseVermaxion(operation))
            {
                operation.Summary = "Destination verified; waiting for DAD VERMAXION reservation release verification.";
                return;
            }
        }

        if (operation.SuppressionAcquired || snapshot.DadOwnsSuppression)
        {
            if (!target.ReleaseSuppressionIfOwned())
            {
                operation.Summary = "Destination verified; waiting for DAD suppression release verification.";
                return;
            }
            operation.SuppressionAcquired = false;
        }

        snapshot = Capture(operation, forceExternalRefresh: true);
        blocker = ValidateCoreTarget(snapshot, operation.ActiveRequest);
        if (!string.IsNullOrWhiteSpace(blocker))
        {
            Block(operation, blocker, cleanup: true);
            return;
        }
        if (HasCompleteLiveIdentity(snapshot.Participant) &&
            snapshot.Participant.WorldReadyStable &&
            !IsExactLiveDestination(snapshot.Participant, operation.ActiveRequest.CharacterKey))
        {
            Block(
                operation,
                $"The one-shot relog settled on live character {snapshot.Participant.ActiveCharacterKey} instead of frozen target {operation.ActiveRequest.CharacterKey} after identity-transition proof.",
                cleanup: true);
            return;
        }
        if (!IsExactStableLiveDestination(snapshot.Participant, operation.ActiveRequest.CharacterKey))
        {
            operation.Summary = BuildLiveDestinationWaitSummary(operation, snapshot);
            operation.UpdatedAtUtc = utcNow();
            return;
        }

        operation.Phase = DadWakeTakeoverPhase.Ready;
        operation.ReadyIdentity = snapshot.Participant.Clone();
        operation.ReadyUtc = utcNow();
        operation.Acknowledgement = DadWakeAcknowledgementState.Executed;
        operation.Summary = $"{operation.ActiveRequest.CharacterKey} is world-ready after takeover.";
        operation.UpdatedAtUtc = operation.ReadyUtc.Value;
        if (!RequiresRestoration(operation) &&
            string.Equals(activeOperationKey, DadWakePolicyRules.BuildOperationKey(operation.Request), StringComparison.OrdinalIgnoreCase))
            activeOperationKey = string.Empty;
    }

    private bool TryRecoverFailedLogin(OperationState operation, DadWakeTakeoverTargetSnapshot snapshot)
    {
        var safe = operation.CoordinatorAvailable && operation.RelogCommandAttempted &&
                   !operation.RestorationRequested && !operation.CleanupPending &&
                   snapshot.DadEnabled && snapshot.RemoteMutationAllowed &&
                   DadTitleIdleLoginRules.HasExactStableRoute(snapshot) &&
                   !snapshot.Participant.IsAvailable && snapshot.TitleSurfaceEvidenceFresh &&
                   snapshot.TitleClientLoggedOut && snapshot.TitleNoActiveConditionFlags &&
                   snapshot.AutoRetainerAvailable && !snapshot.AutoRetainerBusy &&
                   snapshot.SuppressionReadable && !snapshot.MultiModeEnabled &&
                   (!snapshot.AutoRetainerSuppressed || snapshot.DadOwnsSuppression) &&
                   snapshot.LifestreamAvailable && !snapshot.LifestreamBusy &&
                   snapshot.VermaxionStatusEvidenceFresh && !IsExternalAutomationBlocking(snapshot) &&
                   !snapshot.TitleNavigationOverlayVisible && !snapshot.TitleConnectionOverlayVisible &&
                   !snapshot.TitleErrorOverlayVisible &&
                   (operation.TitleIdleRelogCommandAttempted ||
                    snapshot.DadOwnsSuppression && snapshot.AutoRetainerSuppressed);
        var empty = snapshot.TitleSurface == DadTitleSurface.CharacterSelect && snapshot.EmptyCharacterSelectReady;
        var idleOwnedTitle = !operation.TitleIdleRelogCommandAttempted &&
                             snapshot.TitleSurface == DadTitleSurface.TitleMenu &&
                             snapshot.TitleMenuReady && snapshot.LifestreamCanAutoLogin;
        var emptyReady = operation.EmptyCharacterSelectRetryGate.Observe(safe && empty, utcNow());
        var titleReady = operation.OwnedTitleLoginRetryGate.Observe(safe && idleOwnedTitle, utcNow());
        if (!operation.RelogCommandAttempted || (!empty && !idleOwnedTitle))
            return false;
        operation.UpdatedAtUtc = utcNow();
        if (!safe)
        {
            operation.Summary = "Failed-login recovery is waiting for the original connected route, idle automation, and exact safe logged-out UI proof.";
            return true;
        }
        var retryGate = empty ? operation.EmptyCharacterSelectRetryGate : operation.OwnedTitleLoginRetryGate;
        if (retryGate.AttemptCount >= DadEmptyCharacterSelectRecoveryGate.MaximumAttempts)
        {
            Block(operation, "Failed-login recovery exhausted five attempts; no further login action will be replayed.", cleanup: true);
            return true;
        }
        if ((empty && !emptyReady) || (idleOwnedTitle && !titleReady))
        {
            operation.Summary = empty
                ? "DAD-owned login is idle at empty Character Select; waiting for thirty continuously safe seconds before returning to Title."
                : "DAD-owned relog returned to idle Title; waiting for five continuously safe seconds before exact login retry.";
            return true;
        }

        // Runtime wake requests execute on the framework thread. Recapture ownership
        // and the native surface before the one native return or IPC invocation.
        var fresh = Capture(operation, forceExternalRefresh: true);
        if (!SameFailedLoginRecoveryBoundary(snapshot, fresh, empty))
        {
            operation.EmptyCharacterSelectRetryGate.ResetProof();
            operation.OwnedTitleLoginRetryGate.ResetProof();
            operation.Summary = "Failed-login recovery discarded stale UI/ownership proof before dispatch.";
            return true;
        }
        retryGate.RecordAttempt();
        diagnostic?.Invoke($"request={operation.Request.SchedulerRunId} slot={operation.Request.SlotId} " +
                           $"action={(empty ? "return-empty-character-select" : "retry-owned-title-login")} " +
                           $"attempt={retryGate.AttemptCount}/{DadEmptyCharacterSelectRecoveryGate.MaximumAttempts}");
        if (empty)
        {
            var result = Invoke(
                () => target is IDadEmptyCharacterSelectRecoveryTarget recoveryTarget
                    ? recoveryTarget.ReturnEmptyCharacterSelectToTitle()
                    : DadWakeTakeoverActionResult.Rejected("The target does not support exact empty Character Select return."),
                "return empty Character Select to Title");
            if (!result.Success)
                Block(operation, result.Error + " No uncertain native action will be replayed.", cleanup: true);
            else
                operation.Summary = "Returned the exact empty Character Select to Title; retaining the frozen login target and DAD ownership.";
        }
        else
        {
            DadLifestreamLoginResult login;
            operation.RelogAttemptCount++;
            try { login = target.ConnectAndLogin(operation.ActiveRequest); }
            catch (Exception exception)
            {
                Block(operation, $"Failed-login IPC dispatch was uncertain: {exception.Message}. No replay is permitted.", cleanup: true);
                return true;
            }
            if (login.Outcome == DadLifestreamLoginOutcome.Uncertain)
                Block(operation, login.Summary + " No uncertain login will be replayed.", cleanup: true);
            else
            {
                operation.RelogIssuedUtc = utcNow();
                operation.Summary = login.Summary + " Waiting for the same frozen character or another fresh safe idle retry window.";
            }
        }
        operation.UpdatedAtUtc = utcNow();
        return true;
    }

    private static bool SameFailedLoginRecoveryBoundary(
        DadWakeTakeoverTargetSnapshot before, DadWakeTakeoverTargetSnapshot after, bool empty)
        => after.DadEnabled && after.RemoteMutationAllowed &&
           DadTitleIdleLoginRules.HasExactStableRoute(after) &&
           !after.Participant.IsAvailable && after.TitleSurfaceEvidenceFresh &&
           after.TitleClientLoggedOut && after.TitleNoActiveConditionFlags &&
           after.TitleSurface == before.TitleSurface &&
           after.AutoRetainerAvailable && !after.AutoRetainerBusy && after.SuppressionReadable &&
           !after.MultiModeEnabled && after.DadOwnsSuppression == before.DadOwnsSuppression &&
           after.AutoRetainerSuppressed == before.AutoRetainerSuppressed &&
           after.DadOwnsCharacterPostprocess == before.DadOwnsCharacterPostprocess &&
           after.LifestreamAvailable && !after.LifestreamBusy && after.VermaxionStatusEvidenceFresh &&
           !IsExternalAutomationBlocking(after) &&
           !after.TitleNavigationOverlayVisible && !after.TitleConnectionOverlayVisible && !after.TitleErrorOverlayVisible &&
           (empty ? after.EmptyCharacterSelectReady : after.TitleMenuReady && after.LifestreamCanAutoLogin);

    private static string BuildLiveDestinationWaitSummary(
        OperationState operation,
        DadWakeTakeoverTargetSnapshot snapshot)
    {
        if (!HasCompleteLiveIdentity(snapshot.Participant))
            return "Waiting for a complete live local character identity with a nonzero Content ID; the relog command will not replay.";
        if (!snapshot.Participant.WorldReadyStable)
            return "Waiting for live world/login stability; the relog command will not replay.";
        return $"Relog was issued once; waiting for fresh live target {operation.ActiveRequest.CharacterKey}.";
    }

    private DadWakeTakeoverResultDto Cancel(OperationState operation, string reason)
    {
        operation.ReadyDisconnectedAtUtc = null;
        if (operation.Phase == DadWakeTakeoverPhase.Cancelled &&
            operation.RestorationComplete &&
             !operation.CleanupPending &&
             operation.Acknowledgement == DadWakeAcknowledgementState.Executed)
        {
            return BuildResult(operation);
        }
        if (operation.RestorationRequested)
        {
            AdvanceRestoration(operation);
            return BuildResult(operation);
        }

        if (operation.Phase != DadWakeTakeoverPhase.Cancelled || string.IsNullOrWhiteSpace(operation.BlockedReason))
            operation.BlockedReason = string.IsNullOrWhiteSpace(reason) ? "Takeover cancelled." : reason;

        operation.CoordinatorAvailable = false;
        operation.CleanupReleaseReservation = true;
        operation.Phase = DadWakeTakeoverPhase.Cancelled;
        operation.Status = DadWakeTakeoverStatus.Blocked;
        operation.Acknowledgement = DadWakeAcknowledgementState.Pending;
        if (RequiresRestoration(operation))
        {
            operation.RestorationRequested = true;
            operation.Summary = $"{operation.BlockedReason} Releasing DAD ownership and restoring Multi Mode on the currently loaded character.";
            operation.UpdatedAtUtc = utcNow();
            AdvanceRestoration(operation);
            return BuildResult(operation);
        }
        operation.CleanupPending = !TryCleanupOwnedLeases(operation, retryAtNextBoundary: false);
        if (operation.CleanupPending)
        {
            operation.Summary = $"{operation.BlockedReason} Waiting for DAD-owned takeover state to release before acknowledging cancellation.";
            operation.UpdatedAtUtc = utcNow();
        }
        else
        {
            FinalizeCancellation(operation);
        }
        return BuildResult(operation);
    }

    private void AdvanceRestoration(OperationState operation)
    {
        operation.RestorationRequested = true;
        operation.CoordinatorAvailable = false;
        operation.RestorationStarted = true;
        operation.CleanupReleaseReservation = true;
        operation.CleanupPending = !TryCleanupOwnedLeases(
            operation,
            retryAtNextBoundary: false,
            releaseReservation: true);
        if (operation.CleanupPending)
        {
            operation.Summary = "Waiting for DAD-owned takeover state to release before restoring Multi Mode in place.";
            operation.UpdatedAtUtc = utcNow();
            return;
        }

        var restorationSnapshot = Capture(operation, forceExternalRefresh: true);
        _ = TryFinishRestoration(operation, restorationSnapshot);
    }

    private bool TryFinishRestoration(
        OperationState operation,
        DadWakeTakeoverTargetSnapshot snapshot)
    {
        if (!operation.RestorationStarted || operation.RestorationComplete)
            return false;

        if (snapshot.MultiModeEnabled != operation.OriginalMultiModeEnabled)
        {
            if (!HasCompleteLiveIdentity(snapshot.Participant) ||
                !snapshot.Participant.WorldReadyStable ||
                !snapshot.AutoRetainerAvailable || snapshot.AutoRetainerBusy)
            {
                operation.Summary = "Waiting for a stable loaded character and idle AutoRetainer before restoring Multi Mode in place.";
                operation.UpdatedAtUtc = utcNow();
                return false;
            }
            if (operation.RestorationMultiModeAttempted)
            {
                operation.Summary = "Exact in-place AutoRetainer Multi Mode verification is still pending; the state write will not replay.";
                operation.UpdatedAtUtc = utcNow();
                return false;
            }
            operation.RestorationMultiModeAttempted = true;
            var restored = Invoke(
                () => target.SetMultiModeEnabled(operation.OriginalMultiModeEnabled),
                $"restore AutoRetainer Multi Mode to {operation.OriginalMultiModeEnabled}");
            snapshot = Capture(operation, forceExternalRefresh: true);
            if (!restored.Success ||
                snapshot.MultiModeEnabled != operation.OriginalMultiModeEnabled)
            {
                operation.Summary = string.IsNullOrWhiteSpace(restored.Error)
                    ? "Exact in-place AutoRetainer Multi Mode verification failed closed."
                    : restored.Error;
                operation.UpdatedAtUtc = utcNow();
                return false;
            }
        }

        operation.RestorationComplete = true;
        operation.RestorationRequested = false;
        operation.Phase = DadWakeTakeoverPhase.Cancelled;
        operation.Status = DadWakeTakeoverStatus.Blocked;
        operation.Acknowledgement = DadWakeAcknowledgementState.Executed;
        operation.Summary = string.IsNullOrWhiteSpace(operation.BlockedReason)
            ? "DAD ownership released and AutoRetainer Multi Mode restored on the currently loaded character."
            : $"{operation.BlockedReason} DAD ownership released and AutoRetainer Multi Mode restored on the currently loaded character.";
        operation.UpdatedAtUtc = utcNow();
        ClearActiveOperationIfMatches(operation);
        return true;
    }

    private void FinalizeCancellation(OperationState operation)
    {
        operation.CleanupPending = false;
        operation.RestorationComplete = !RequiresRestoration(operation);
        operation.Phase = DadWakeTakeoverPhase.Cancelled;
        operation.Status = DadWakeTakeoverStatus.Blocked;
        operation.Acknowledgement = DadWakeAcknowledgementState.Executed;
        operation.Summary = string.IsNullOrWhiteSpace(operation.BlockedReason)
            ? "Takeover cancelled."
            : operation.BlockedReason;
        operation.UpdatedAtUtc = utcNow();
        ClearActiveOperationIfMatches(operation);
    }

    private DadWakeTakeoverResultDto Block(OperationState operation, string reason, bool cleanup)
    {
        operation.ReadyDisconnectedAtUtc = null;
        operation.BlockedReason = string.IsNullOrWhiteSpace(reason) ? "Wake takeover blocked." : reason;
        if (RequiresRestoration(operation))
        {
            operation.RestorationRequested = true;
            operation.RestorationStarted = false;
            operation.CoordinatorAvailable = false;
            operation.Phase = DadWakeTakeoverPhase.Cancelled;
            operation.Status = DadWakeTakeoverStatus.Blocked;
            operation.Acknowledgement = DadWakeAcknowledgementState.Pending;
            operation.Summary = $"{operation.BlockedReason} Releasing DAD ownership and restoring Multi Mode on the currently loaded character.";
            operation.UpdatedAtUtc = utcNow();
            if (cleanup)
            {
                operation.CleanupReleaseReservation = true;
                operation.CleanupPending = !TryCleanupOwnedLeases(
                    operation,
                    retryAtNextBoundary: false,
                    releaseReservation: true);
            }
            return BuildResult(operation);
        }
        if (cleanup)
        {
            operation.CleanupReleaseReservation = true;
            operation.CleanupPending = !TryCleanupOwnedLeases(operation, retryAtNextBoundary: false);
        }
        operation.Phase = DadWakeTakeoverPhase.Blocked;
        operation.Status = DadWakeTakeoverStatus.Blocked;
        operation.Acknowledgement = DadWakeAcknowledgementState.Rejected;
        operation.Summary = operation.BlockedReason;
        operation.UpdatedAtUtc = utcNow();
        if (!operation.CleanupPending)
            ClearActiveOperationIfMatches(operation);
        return BuildResult(operation);
    }

    private void ClearActiveOperationIfMatches(OperationState operation)
    {
        if (string.Equals(
                activeOperationKey,
                DadWakePolicyRules.BuildOperationKey(operation.Request),
                StringComparison.OrdinalIgnoreCase))
        {
            activeOperationKey = string.Empty;
        }
    }

    private bool TryCleanupOwnedLeases(OperationState operation, bool retryAtNextBoundary, bool releaseReservation = true)
    {
        var postprocessFinished = true;
        if (operation.CharacterPostprocessArmed || operation.LastSnapshot.DadOwnsCharacterPostprocess)
        {
            postprocessFinished = target.FinishCharacterPostprocess(retryAtNextBoundary);
            if (postprocessFinished)
            {
                operation.CharacterPostprocessArmed = false;
                operation.LastSnapshot.DadOwnsCharacterPostprocess = false;
            }
        }

        var suppressionReleased = true;
        if (operation.SuppressionAcquired || operation.LastSnapshot.DadOwnsSuppression)
        {
            suppressionReleased = target.ReleaseSuppressionIfOwned();
            if (suppressionReleased)
            {
                operation.SuppressionAcquired = false;
                operation.LastSnapshot.DadOwnsSuppression = false;
                operation.LastSnapshot.AutoRetainerSuppressed = false;
            }
        }

        var reservationReleased = true;
        if (releaseReservation && operation.ReservationRequested)
            reservationReleased = TryReleaseVermaxion(operation);
        return postprocessFinished && suppressionReleased && reservationReleased;
    }

    private bool TryReleaseVermaxion(OperationState operation)
    {
        if (string.IsNullOrWhiteSpace(operation.ReservationAttemptToken))
            return false;
        if (!target.ReleaseVermaxion(operation.ReservationAttemptToken))
            return false;

        operation.ReservationRequested = false;
        operation.ReservationAttemptToken = string.Empty;
        return true;
    }

    private DadWakeTakeoverTargetSnapshot Capture(OperationState operation, bool forceExternalRefresh = false)
        => operation.LastSnapshot = ReadSnapshot(operation, forceExternalRefresh);

    private DadWakeTakeoverTargetSnapshot ReadSnapshot(OperationState operation, bool forceExternalRefresh = false)
    {
        try
        {
            return target.Capture(
                       BuildReservationScopedRequest(operation),
                       forceExternalRefresh) ??
                   new DadWakeTakeoverTargetSnapshot();
        }
        catch (Exception ex)
        {
            return new DadWakeTakeoverTargetSnapshot
            {
                AutoRetainerStatus = $"Wake takeover target snapshot failed: {ex.Message}",
            };
        }
    }

    private bool TryAllocateReservationAttemptToken(OperationState operation, out string error)
    {
        string token;
        try
        {
            token = reservationTokenFactory()?.Trim() ?? string.Empty;
        }
        catch (Exception ex)
        {
            error = $"DAD could not allocate a VERMAXION reservation attempt token: {ex.Message}";
            return false;
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            error = "DAD could not allocate a VERMAXION reservation attempt token.";
            return false;
        }
        operation.ReservationAttemptToken = token;
        error = string.Empty;
        return true;
    }

    private static DadWakeTakeoverRequestDto BuildReservationScopedRequest(OperationState operation)
    {
        var request = CloneRequest(operation.ActiveRequest);
        request.OperationToken = operation.ReservationRequested
            ? operation.ReservationAttemptToken
            : string.Empty;
        return request;
    }

    private void ReturnToReservationWait(
        OperationState operation,
        DadWakeTakeoverTargetSnapshot snapshot)
    {
        var summary = !operation.CoordinatorAvailable || !IsWorldReadyStable(snapshot) ||
                      !snapshot.AutoRetainerAvailable || snapshot.AutoRetainerBusy || snapshot.ExternalAutomationHeld
            ? BuildReadinessWaitSummary(snapshot)
            : operation.VermaxionMutationAuthorization == DadVermaxionMutationAuthorization.None
                ? BuildLeaseYieldSummary(snapshot)
                : snapshot.VermaxionMutationAuthorization == DadVermaxionMutationAuthorization.Granted
                    ? "VERMAXION grant remains current; waiting for AutoRetainer idle, Multi Mode off, and DAD suppression reacquisition."
                    : snapshot.VermaxionMutationAuthorization == DadVermaxionMutationAuthorization.CompatibilityIdle
                        ? "Compatibility handoff evidence remains idle; waiting to reacquire and verify DAD suppression."
                        : BuildReservationHoldSummary(
                            snapshot.VermaxionReservationState,
                            snapshot.ExternalAutomationActivity,
                            snapshot.ExternalAutomationState,
                            snapshot.VermaxionReservationSummary);
        ReturnToReadinessWait(operation, snapshot, summary, releaseReservation: true);
    }

    private DadWakeTakeoverResultDto ReturnToReadinessWait(
        OperationState operation,
        DadWakeTakeoverTargetSnapshot snapshot,
        string summary,
        bool releaseReservation)
    {
        operation.CleanupReleaseReservation = releaseReservation;
        operation.CleanupPending = !TryCleanupOwnedLeases(
            operation,
            retryAtNextBoundary: false,
            releaseReservation: releaseReservation);
        operation.VermaxionMutationAuthorization = DadVermaxionMutationAuthorization.None;
        operation.Phase = DadWakeTakeoverPhase.AwaitingArHook;
        operation.CommitKind = DadWakeCommitKind.None;
        operation.ExecutionTimeUtc = null;
        operation.Acknowledgement = DadWakeAcknowledgementState.Pending;
        operation.Summary = string.IsNullOrWhiteSpace(summary)
            ? "Waiting for safe takeover readiness; no timeout; cancel to stop."
            : summary;
        operation.UpdatedAtUtc = utcNow();
        return BuildResult(operation, snapshot);
    }

    private DadWakeTakeoverResultDto BeginNextEpoch(OperationState operation, string reason)
    {
        operation.CleanupReleaseReservation = true;
        operation.CleanupPending = !TryCleanupOwnedLeases(
            operation,
            retryAtNextBoundary: false,
            releaseReservation: true);
        operation.Epoch++;
        operation.EpochStartedAtUtc = utcNow();
        operation.NextEpochEligibleUtc = operation.EpochStartedAtUtc + TimeSpan.FromSeconds(5);
        operation.Phase = DadWakeTakeoverPhase.AwaitingArHook;
        operation.Status = DadWakeTakeoverStatus.Pending;
        operation.CommitKind = DadWakeCommitKind.None;
        operation.ExecutionTimeUtc = null;
        operation.Acknowledgement = DadWakeAcknowledgementState.Pending;
        if (!operation.RestorationRequested)
            operation.BlockedReason = string.Empty;
        operation.VermaxionMutationAuthorization = DadVermaxionMutationAuthorization.None;
        operation.MultiModeDisableAttempted = false;
        operation.DisableAutoRetainerAttempted = false;
        operation.ResetCommandAttempted = false;
        operation.RelogCommandAttempted = false;
        operation.ResetIssuedUtc = null;
        operation.RelogIssuedUtc = null;
        operation.RelogSourceCharacterKey = new DadCharacterKey(string.Empty);
        operation.RelogSourceIdentity = string.Empty;
        operation.RelogRetryGate.Reset();
        operation.RelogAttemptCount = 0;
        operation.RelogIdentityTransitionObserved = false;
        operation.HomeWorldReturnGate = new DadHomeWorldReturnGate();
        operation.HomeWorldReturnStarted = false;
        operation.TitleIdleOwnershipProven = false;
        operation.TitleIdleMultiModeDisableAttempted = false;
        operation.TitleIdleMultiModeDisabledByDad = false;
        operation.TitleIdlePostMutationInvalidated = false;
        operation.TitleMovieDismissalAttempted = false;
        operation.TitleIdleRelogCommandAttempted = false;
        operation.TitleIdleLoginAttemptCount = 0;
        operation.TitleIdleNextLoginAttemptUtc = null;
        operation.TitleIdleLoginRouteIdentity = string.Empty;
        ResetTitleLoginRetryProof(operation);
        operation.Summary = $"Takeover epoch {operation.Epoch} queued for a fresh reservation after retryable outcome: {reason} Next reserve attempt begins after the five-second cadence.";
        operation.UpdatedAtUtc = operation.EpochStartedAtUtc;
        diagnostic?.Invoke(
            $"request={operation.Request.SchedulerRunId} slot={operation.Request.SlotId} account={operation.Request.AccountKey} character={operation.Request.CharacterKey} epoch={operation.Epoch} reason={reason}");
        return BuildResult(operation);
    }

    private static bool IsRetryableReleasedReserveResponse(DadVermaxionReservationStatus? reservation)
        => reservation is
        {
            Version: DadVermaxionHandoffContract.Version,
            State: DadVermaxionReservationState.Released,
        } && reservation.WireFormat != DadVermaxionReservationWireFormat.Unavailable;

    private bool CanContinueCommittedReset(
        OperationState operation,
        bool forceExternalRefresh,
        out DadWakeTakeoverTargetSnapshot snapshot)
    {
        snapshot = Capture(operation, forceExternalRefresh);
        var blocker = ValidateCoreTarget(snapshot, operation.ActiveRequest);
        if (!string.IsNullOrWhiteSpace(blocker))
        {
            Block(operation, blocker, cleanup: true);
            return false;
        }

        var leaseReady = snapshot.DadOwnsSuppression && snapshot.AutoRetainerSuppressed &&
                         (operation.VermaxionMutationAuthorization != DadVermaxionMutationAuthorization.None ||
                          snapshot.DadOwnsCharacterPostprocess);
        var authorizationReady = operation.VermaxionMutationAuthorization == DadVermaxionMutationAuthorization.None ||
                                 snapshot.VermaxionMutationAuthorization != DadVermaxionMutationAuthorization.None;
        if (!IsWorldAndLocalServicesSafe(snapshot) ||
            snapshot.ExternalAutomationHeld || !leaseReady || !authorizationReady)
        {
            if (snapshot.AccountMatches && snapshot.CharacterKnownToAccount &&
                IsWorldReadyStable(snapshot) &&
                (!leaseReady || !authorizationReady || snapshot.ExternalAutomationHeld))
            {
                BeginNextEpoch(operation, "Committed reset lost its operation-owned safety lease; returning to the readiness handshake.");
                return false;
            }
            operation.Summary = $"Committed reset is waiting without timeout: {BuildReadinessWaitSummary(snapshot)}";
            operation.UpdatedAtUtc = utcNow();
            return false;
        }

        if (operation.VermaxionMutationAuthorization != DadVermaxionMutationAuthorization.None)
            operation.VermaxionMutationAuthorization = snapshot.VermaxionMutationAuthorization;
        return true;
    }

    private static bool CanAcceptResetGo(OperationState operation, DadWakeTakeoverTargetSnapshot snapshot)
    {
        if (!operation.CoordinatorAvailable || !IsWorldMutationSafe(snapshot) ||
            !snapshot.DadOwnsSuppression || !snapshot.AutoRetainerSuppressed)
        {
            return false;
        }

        return operation.VermaxionMutationAuthorization != DadVermaxionMutationAuthorization.None
            ? IsVerifiedReservationPreparation(
                snapshot,
                DadAutoPartyInboundAdmissionService.IsAuthenticatedAutoPartyWake(operation.ActiveRequest))
            : snapshot.DadOwnsCharacterPostprocess;
    }

    private static bool CanExecuteRelogNow(OperationState operation, DadWakeTakeoverTargetSnapshot snapshot)
        => IsWorldMutationSafe(snapshot) &&
           !snapshot.MultiModeEnabled &&
           snapshot.SuppressionReadable &&
           snapshot.DadOwnsSuppression &&
           snapshot.AutoRetainerSuppressed;

    private static bool IsPreReservationReady(DadWakeTakeoverTargetSnapshot snapshot)
        => IsWorldAndLocalServicesSafe(snapshot) &&
           !IsExternalAutomationBlocking(snapshot);

    private static bool IsWorldAndLocalServicesSafe(DadWakeTakeoverTargetSnapshot snapshot)
        => snapshot.ClientRouteConnected &&
           snapshot.AccountMatches &&
           snapshot.CharacterKnownToAccount &&
           IsWorldReadyStable(snapshot) &&
           snapshot.AutoRetainerAvailable &&
           !snapshot.AutoRetainerBusy &&
           snapshot.LifestreamAvailable &&
           !snapshot.LifestreamBusy;

    private static bool IsWorldMutationSafe(DadWakeTakeoverTargetSnapshot snapshot)
        => IsWorldAndLocalServicesSafe(snapshot) && !snapshot.ExternalAutomationHeld;

    private static bool HasCompleteLiveIdentity(DadParticipantSnapshot participant)
        => participant.IsAvailable &&
           !participant.ActiveCharacterKey.IsEmpty &&
           participant.Character.ContentId != 0;

    private static bool IsExactLiveDestination(
        DadParticipantSnapshot participant,
        DadCharacterKey targetCharacterKey)
        => HasCompleteLiveIdentity(participant) &&
           string.Equals(
               participant.ActiveCharacterKey.Value,
               targetCharacterKey.Value,
               StringComparison.OrdinalIgnoreCase);

    private static bool IsExactStableLiveDestination(
        DadParticipantSnapshot participant,
        DadCharacterKey targetCharacterKey)
        => participant.WorldReadyStable && IsExactLiveDestination(participant, targetCharacterKey);

    private static bool IsExternalAutomationBlocking(DadWakeTakeoverTargetSnapshot snapshot)
        => snapshot.ExternalAutomationHeld &&
           !(snapshot.VermaxionReservationAuthoritative &&
             snapshot.VermaxionReservationState == DadVermaxionReservationState.Released);

    private static bool IsOwnedReservationWait(DadWakeTakeoverTargetSnapshot snapshot)
        => snapshot.VermaxionReservationAuthoritative &&
           snapshot.VermaxionReservationState is DadVermaxionReservationState.Pending
               or DadVermaxionReservationState.Granting;

    private static bool IsWorldReadyStable(DadWakeTakeoverTargetSnapshot snapshot)
        => snapshot.Participant.IsAvailable && snapshot.Participant.WorldReadyStable;

    private static bool IsPreparedStateValid(
        OperationState operation,
        DadWakeTakeoverTargetSnapshot snapshot)
    {
        if (!operation.CoordinatorAvailable || !IsWorldMutationSafe(snapshot) ||
            !snapshot.SuppressionReadable || !snapshot.DadOwnsSuppression || !snapshot.AutoRetainerSuppressed)
        {
            return false;
        }

        return operation.VermaxionMutationAuthorization != DadVermaxionMutationAuthorization.None
            ? IsVerifiedReservationPreparation(
                snapshot,
                DadAutoPartyInboundAdmissionService.IsAuthenticatedAutoPartyWake(operation.ActiveRequest))
            : snapshot.DadOwnsCharacterPostprocess;
    }

    private static string BuildReadinessWaitSummary(DadWakeTakeoverTargetSnapshot snapshot)
    {
        if (!snapshot.AccountMatches)
            return "Waiting for the exact configured stable-account client; no mutation and no timeout.";
        if (!snapshot.CharacterKnownToAccount)
            return "Waiting for authoritative character/account catalog truth; no mutation and no timeout.";
        if (!snapshot.Participant.IsAvailable)
            return "Waiting for a connected local character; no timeout; cancel to stop.";
        if (!snapshot.Participant.WorldReadyStable)
            return "Waiting for world-ready stability (duty, queue, loading, or transition still active); no timeout; cancel to stop.";
        if (!snapshot.AutoRetainerAvailable)
            return string.IsNullOrWhiteSpace(snapshot.AutoRetainerStatus)
                ? "Waiting for readable AutoRetainer handoff state; no timeout; cancel to stop."
                : $"{snapshot.AutoRetainerStatus} No timeout; cancel to stop.";
        if (snapshot.AutoRetainerBusy)
            return "Waiting for AutoRetainer work to finish; no timeout; cancel to stop.";
        if (snapshot.ExternalAutomationHeld)
            return $"{BuildExternalHoldSummary(snapshot)} No timeout; cancel to stop.";
        if (!snapshot.LifestreamAvailable || snapshot.LifestreamBusy)
            return "Waiting for Lifestream to become available and idle; no timeout; cancel to stop.";
        if (!snapshot.DadOwnsSuppression || !snapshot.AutoRetainerSuppressed)
            return "Waiting for the already-owned DAD suppression lease; no timeout; cancel to stop.";
        return "Waiting for safe takeover readiness; no timeout; cancel to stop.";
    }

    private static bool AllowsMultiModeDuringPreparation(
        DadWakeTakeoverTargetSnapshot snapshot,
        bool authenticatedAutoPartyWake)
        => authenticatedAutoPartyWake ||
           snapshot.VermaxionMutationAuthorization == DadVermaxionMutationAuthorization.AutoRetainerIdle;

    private static bool IsVerifiedReservationPreparation(
        DadWakeTakeoverTargetSnapshot snapshot,
        bool allowEnabledMultiMode = false)
        => snapshot.VermaxionMutationAuthorization != DadVermaxionMutationAuthorization.None &&
           snapshot.AutoRetainerAvailable &&
           !snapshot.AutoRetainerBusy &&
           (AllowsMultiModeDuringPreparation(snapshot, allowEnabledMultiMode) ||
            !snapshot.MultiModeEnabled) &&
           snapshot.SuppressionReadable &&
           snapshot.DadOwnsSuppression &&
           snapshot.AutoRetainerSuppressed;

    private static string BuildPreparedSummary(DadVermaxionMutationAuthorization authorization)
        => authorization == DadVermaxionMutationAuthorization.AutoRetainerIdle
            ? "AutoRetainer idle handoff: DAD suppression acquired; waiting for the coordinator reset GO; no character postprocess callback required."
            : authorization == DadVermaxionMutationAuthorization.CompatibilityIdle
            ? "Compatibility handoff: VERMAXION idle / AR idle; DAD suppression acquired; waiting for crew with no timeout; cancel to stop."
            : "VERMAXION handoff granted; AR off/idle and DAD suppression acquired; waiting for crew with no timeout; cancel to stop.";

    private static string ValidateCoreTarget(DadWakeTakeoverTargetSnapshot snapshot, DadWakeTakeoverRequestDto request)
    {
        if (!snapshot.DadEnabled)
            return "DAD is disabled on the target client.";
        if (!snapshot.RemoteMutationAllowed)
            return "Remote mutation is disabled on the target client.";
        return string.Empty;
    }

    private static string BuildExternalHoldSummary(DadWakeTakeoverTargetSnapshot snapshot)
    {
        var detail = string.Join("/", new[] { snapshot.ExternalAutomationActivity, snapshot.ExternalAutomationState }
            .Where(static value => !string.IsNullOrWhiteSpace(value)));
        return string.IsNullOrWhiteSpace(detail)
            ? "Waiting for VERMAXION status."
            : $"Waiting for VERMAXION — {detail}. {snapshot.ExternalAutomationSummary}".Trim();
    }

    private static string BuildReservationHoldSummary(
        DadVermaxionReservationState reservationState,
        string activity,
        string state,
        string summary)
    {
        var detail = string.Join(
            "/",
            new[] { activity, state }.Where(static value => !string.IsNullOrWhiteSpace(value)));
        var activityText = string.IsNullOrWhiteSpace(detail) ? string.Empty : $" ({detail})";
        return $"Waiting for VERMAXION reservation — {reservationState}{activityText}. {summary} No timeout; cancel to stop.".Trim();
    }

    private static string BuildLeaseYieldSummary(DadWakeTakeoverTargetSnapshot snapshot)
    {
        if (snapshot.ExternalAutomationHeld)
            return BuildExternalHoldSummary(snapshot) + " DAD yielded this character callback.";
        if (!snapshot.SuppressionReadable)
            return "AutoRetainer suppression is unreadable; DAD yielded this character callback.";
        if (snapshot.AutoRetainerSuppressed && !snapshot.DadOwnsSuppression)
            return "AutoRetainer suppression is externally owned; DAD yielded this character callback.";
        return "DAD could not verify its character-postprocess lease; retrying at a future character boundary.";
    }

    private static DadWakeTakeoverActionResult Invoke(Func<DadWakeTakeoverActionResult> action, string description)
    {
        try
        {
            var result = action();
            return result.Success ? result : DadWakeTakeoverActionResult.Rejected(
                string.IsNullOrWhiteSpace(result.Error) ? $"Failed to {description}." : result.Error);
        }
        catch (Exception ex)
        {
            return DadWakeTakeoverActionResult.Rejected($"Failed to {description}: {ex.Message}");
        }
    }

    private DadWakeTakeoverResultDto BuildResult(
        OperationState operation,
        DadWakeTakeoverTargetSnapshot? snapshot = null,
        string? summary = null,
        DadWakeAcknowledgementState? acknowledgement = null)
    {
        var phase = operation.Phase;
        // Ready records that the one-shot takeover finished, not that its final
        // safety observation remains current forever. Poll current truth without
        // advancing/rearming the terminal operation or replacing its cleanup snapshot
        // with global ownership that may now belong to a newer operation.
        snapshot ??= phase == DadWakeTakeoverPhase.Ready
            ? ReadSnapshot(operation, forceExternalRefresh: true)
            : operation.LastSnapshot;
        var currentTargetBlocker = phase == DadWakeTakeoverPhase.Ready
            ? ValidateCoreTarget(snapshot, operation.ActiveRequest)
            : string.Empty;
        var currentTargetValid = operation.CoordinatorAvailable &&
                                 string.IsNullOrWhiteSpace(currentTargetBlocker) &&
                                 snapshot.ClientRouteConnected && snapshot.AccountMatches &&
                                 snapshot.CharacterKnownToAccount &&
                                 MatchesReadyIdentity(operation, snapshot.Participant);
        var status = phase == DadWakeTakeoverPhase.Ready
            ? currentTargetValid ? DadWakeTakeoverStatus.Ready : DadWakeTakeoverStatus.Pending
            : phase is DadWakeTakeoverPhase.Blocked or DadWakeTakeoverPhase.Cancelled
                ? DadWakeTakeoverStatus.Blocked
                : phase >= DadWakeTakeoverPhase.RelogCommitted
                    ? DadWakeTakeoverStatus.RelogIssued
                    : DadWakeTakeoverStatus.Pending;
        return new DadWakeTakeoverResultDto
        {
            SchedulerRunId = operation.Request.SchedulerRunId,
            SlotId = operation.Request.SlotId,
            AccountKey = operation.Request.AccountKey,
            CharacterKey = operation.Request.CharacterKey,
            OperationToken = operation.Request.OperationToken,
            Phase = phase,
            Stage = phase == DadWakeTakeoverPhase.Ready && !currentTargetValid
                ? DadWakeTakeoverStage.WaitingForClient
                : ResolveStage(operation, snapshot),
            Status = status,
            CommitKind = operation.CommitKind,
            ExecutionTimeUtc = operation.ExecutionTimeUtc,
            AcknowledgementState = acknowledgement ?? operation.Acknowledgement,
            // Preserve the existing wire meaning. Takeover safety intentionally uses the
            // independent Participant.WorldReadyStable value carried in Snapshot instead.
            PostArReady = snapshot.PostArReady,
            AutoRetainerAvailable = snapshot.AutoRetainerAvailable,
            AutoRetainerBusy = snapshot.AutoRetainerBusy,
            MultiModeEnabled = snapshot.MultiModeEnabled,
            RelogIssued = operation.RelogIssuedUtc.HasValue,
            ExternalAutomationHeld = snapshot.ExternalAutomationHeld,
            VermaxionReservationState = snapshot.VermaxionReservationState,
            VermaxionReservationSummary = snapshot.VermaxionReservationSummary,
            VermaxionReservationCreatedAtUtc = snapshot.VermaxionReservationCreatedAtUtc,
            VermaxionReservationUpdatedAtUtc = snapshot.VermaxionReservationUpdatedAtUtc,
            ExternalAutomationActivity = snapshot.ExternalAutomationActivity,
            ExternalAutomationState = snapshot.ExternalAutomationState,
            ExternalAutomationSummary = snapshot.ExternalAutomationSummary,
            ResetIssuedUtc = operation.ResetIssuedUtc,
            TakeoverVerifiedUtc = operation.ResetIssuedUtc,
            RelogIssuedUtc = operation.RelogIssuedUtc,
            ReadyUtc = operation.ReadyUtc,
            Summary = phase == DadWakeTakeoverPhase.Ready && operation.ReadyDisconnectedAtUtc.HasValue
                ? operation.Summary
                : phase == DadWakeTakeoverPhase.Ready && !currentTargetValid
                ? $"Takeover completed previously; waiting for current target safety: {(!string.IsNullOrWhiteSpace(currentTargetBlocker) ? currentTargetBlocker : "current identity/route/account/catalog proof is unavailable.")}"
                : summary ?? operation.Summary,
            BlockedReason = operation.BlockedReason,
            Snapshot = snapshot.Participant?.Clone() ?? new DadParticipantSnapshot(),
        };
    }

    private static DadWakeTakeoverResultDto Blocked(DadWakeTakeoverRequestDto request, OperationState? operation, string reason)
        => operation == null
            ? new DadWakeTakeoverResultDto
            {
                SchedulerRunId = request.SchedulerRunId,
                SlotId = request.SlotId,
                AccountKey = request.AccountKey,
                CharacterKey = request.CharacterKey,
                OperationToken = request.OperationToken,
                Status = DadWakeTakeoverStatus.Blocked,
                Stage = DadWakeTakeoverStage.Blocked,
                Phase = DadWakeTakeoverPhase.Blocked,
                AcknowledgementState = DadWakeAcknowledgementState.Rejected,
                Summary = reason,
                BlockedReason = reason,
            }
            : throw new InvalidOperationException("Use Block for tracked operations.");

    private static DadWakeTakeoverStage ToStage(DadWakeTakeoverPhase phase)
        => phase switch
        {
            DadWakeTakeoverPhase.AwaitingArHook => DadWakeTakeoverStage.AwaitingArHook,
            DadWakeTakeoverPhase.PostprocessOwned => DadWakeTakeoverStage.PostprocessOwned,
            DadWakeTakeoverPhase.Prepared => DadWakeTakeoverStage.Prepared,
            DadWakeTakeoverPhase.ResetCommitted => DadWakeTakeoverStage.ResetCommitted,
            DadWakeTakeoverPhase.ResetVerified => DadWakeTakeoverStage.ResetVerified,
            DadWakeTakeoverPhase.RelogCommitted => DadWakeTakeoverStage.RelogCommitted,
            DadWakeTakeoverPhase.WaitingForCharacter => DadWakeTakeoverStage.WaitingForCharacter,
            DadWakeTakeoverPhase.Ready => DadWakeTakeoverStage.Ready,
            _ => DadWakeTakeoverStage.Blocked,
        };

    private static DadWakeTakeoverStage ResolveStage(
        OperationState operation,
        DadWakeTakeoverTargetSnapshot snapshot)
    {
        var phase = operation.Phase;
        if (phase == DadWakeTakeoverPhase.RelogCommitted && operation.HomeWorldReturnStarted)
        {
            return operation.HomeWorldReturnGate.AcceptedInvocation
                ? DadWakeTakeoverStage.WaitingForHomeWorld
                : DadWakeTakeoverStage.ReturningHome;
        }
        if (phase != DadWakeTakeoverPhase.AwaitingArHook)
            return ToStage(phase);
        if (operation.TitleIdleOwnershipProven)
            return DadWakeTakeoverStage.DisablingMultiMode;
        if (!snapshot.Participant.IsAvailable)
            return DadWakeTakeoverStage.WaitingForClient;
        if (!snapshot.Participant.WorldReadyStable)
            return DadWakeTakeoverStage.WaitingForPostArReady;
        if (!snapshot.AutoRetainerAvailable || snapshot.AutoRetainerBusy)
            return DadWakeTakeoverStage.WaitingForAutoRetainer;
        if (snapshot.ExternalAutomationHeld)
            return DadWakeTakeoverStage.WaitingForExternalAutomation;
        return DadWakeTakeoverStage.AwaitingArHook;
    }

    private static void NormalizeRequest(DadWakeTakeoverRequestDto request)
    {
        request.OperationToken = string.IsNullOrWhiteSpace(request.OperationToken)
            ? request.SchedulerRunId?.Trim() ?? string.Empty
            : request.OperationToken.Trim();
    }

    private static string ValidateRequest(DadWakeTakeoverRequestDto request)
    {
        if (string.IsNullOrWhiteSpace(request.SchedulerRunId))
            return "Wake takeover requires a scheduler run id.";
        if (string.IsNullOrWhiteSpace(request.OperationToken))
            return "Wake takeover requires an operation token.";
        if (string.IsNullOrWhiteSpace(request.SlotId))
            return "Wake takeover requires a slot id.";
        if (request.AccountKey.IsEmpty)
            return "Wake takeover requires an account key.";
        if (!DadWakePolicyRules.IsValidCharacterKey(request.CharacterKey))
            return "Wake takeover requires a known Name@World character key.";
        return string.Empty;
    }

    private static bool SameOperation(DadWakeTakeoverRequestDto left, DadWakeTakeoverRequestDto right)
        => string.Equals(left.SchedulerRunId, right.SchedulerRunId, StringComparison.Ordinal) &&
           string.Equals(left.OperationToken, right.OperationToken, StringComparison.OrdinalIgnoreCase) &&
           string.Equals(left.SlotId, right.SlotId, StringComparison.OrdinalIgnoreCase) &&
           left.AccountKey.Equals(right.AccountKey) && left.CharacterKey.Equals(right.CharacterKey);

    private static DadWakeTakeoverRequestDto CloneRequest(DadWakeTakeoverRequestDto request)
        => new()
        {
            SchedulerRunId = request.SchedulerRunId,
            SlotId = request.SlotId,
            AccountKey = request.AccountKey,
            CharacterKey = request.CharacterKey,
            RequestedAtUtc = request.RequestedAtUtc,
            OperationToken = request.OperationToken,
        };

    private void PruneOperations()
    {
        var cutoff = utcNow() - OperationRetention;
        foreach (var key in operations.Where(pair =>
                         IsTerminal(pair.Value.Phase) &&
                         !pair.Value.CleanupPending &&
                         !RequiresRestoration(pair.Value) &&
                         pair.Value.UpdatedAtUtc < cutoff)
                     .Select(static pair => pair.Key).ToList())
            operations.Remove(key);
    }

    private static bool IsTerminal(DadWakeTakeoverPhase phase)
        => phase is DadWakeTakeoverPhase.Ready or DadWakeTakeoverPhase.Blocked or DadWakeTakeoverPhase.Cancelled;

    private static bool RequiresRestoration(OperationState operation)
        => operation.OriginalMultiModeStateCaptured &&
           operation.AnyTakeoverMutation &&
           !operation.RestorationComplete;

    private static DateTime EnsureUtc(DateTime value)
        => value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            foreach (var operation in operations.Values.Where(static operation =>
                         !IsTerminal(operation.Phase) || operation.CleanupPending || RequiresRestoration(operation)))
            {
                if (RequiresRestoration(operation))
                {
                    if (string.IsNullOrWhiteSpace(operation.BlockedReason))
                        operation.BlockedReason = "Wake takeover disposed.";
                    operation.Phase = DadWakeTakeoverPhase.Cancelled;
                    operation.Status = DadWakeTakeoverStatus.Blocked;
                    operation.Acknowledgement = DadWakeAcknowledgementState.Pending;
                    operation.RestorationRequested = true;
                    AdvanceRestoration(operation);
                    continue;
                }
                operation.CleanupPending = !TryCleanupOwnedLeases(operation, retryAtNextBoundary: false);
                if (!operation.CleanupPending && operation.Phase == DadWakeTakeoverPhase.Cancelled &&
                    !RequiresRestoration(operation))
                    FinalizeCancellation(operation);
            }
            activeOperationKey = string.Empty;
        }
    }

    private sealed class OperationState
    {
        public OperationState(DadWakeTakeoverRequestDto request, DateTime createdAtUtc)
        {
            Request = request;
            ActiveRequest = CloneRequest(request);
            CreatedAtUtc = createdAtUtc;
            UpdatedAtUtc = createdAtUtc;
            EpochStartedAtUtc = createdAtUtc;
        }

        public DadWakeTakeoverRequestDto Request { get; }
        public DadWakeTakeoverRequestDto ActiveRequest { get; set; }
        public DateTime CreatedAtUtc { get; }
        public DateTime UpdatedAtUtc { get; set; }
        public bool PreparationStarted { get; set; }
        public DadWakeTakeoverPhase Phase { get; set; } = DadWakeTakeoverPhase.AwaitingArHook;
        public DadWakeTakeoverStatus Status { get; set; } = DadWakeTakeoverStatus.Pending;
        public DadWakeCommitKind CommitKind { get; set; }
        public DateTime? ExecutionTimeUtc { get; set; }
        public DadWakeAcknowledgementState Acknowledgement { get; set; } = DadWakeAcknowledgementState.Pending;
        public DateTime? ResetIssuedUtc { get; set; }
        public DateTime? RelogIssuedUtc { get; set; }
        public DateTime? ReadyUtc { get; set; }
        public string Summary { get; set; } = "Waiting for AutoRetainer character postprocess";
        public string BlockedReason { get; set; } = string.Empty;
        public DadWakeTakeoverTargetSnapshot LastSnapshot { get; set; } = new();
        public bool CleanupPending { get; set; }
        public bool CleanupReleaseReservation { get; set; } = true;
        public DadVermaxionMutationAuthorization VermaxionMutationAuthorization { get; set; }
        public bool CoordinatorAvailable { get; set; } = true;
        public DadWorkerSessionId CoordinatorSessionId { get; set; }
        public DateTime? ReadyDisconnectedAtUtc { get; set; }
        public DadParticipantSnapshot? ReadyIdentity { get; set; }
        public bool ReservationRequested { get; set; }
        public string ReservationAttemptToken { get; set; } = string.Empty;
        public bool CharacterPostprocessArmed { get; set; }
        public bool SuppressionAcquired { get; set; }
        public bool MultiModeDisableAttempted { get; set; }
        public bool DisableAutoRetainerAttempted { get; set; }
        public bool ResetCommandAttempted { get; set; }
        public bool RelogCommandAttempted { get; set; }
        public DadCharacterKey RelogSourceCharacterKey { get; set; } = new(string.Empty);
        public string RelogSourceIdentity { get; set; } = string.Empty;
        public DadSafeIdleRetryGate RelogRetryGate { get; } = new();
        public DadEmptyCharacterSelectRecoveryGate EmptyCharacterSelectRetryGate { get; } = new();
        public DadEmptyCharacterSelectRecoveryGate OwnedTitleLoginRetryGate { get; } = new(TimeSpan.FromSeconds(5));
        public int RelogAttemptCount { get; set; }
        public bool RelogIdentityTransitionObserved { get; set; }
        public int Epoch { get; set; } = 1;
        public DateTime EpochStartedAtUtc { get; set; }
        public DateTime? NextEpochEligibleUtc { get; set; }
        public DadHomeWorldReturnGate HomeWorldReturnGate { get; set; } = new();
        public bool HomeWorldReturnStarted { get; set; }
        public bool TitleIdleOwnershipProven { get; set; }
        public bool TitleIdleMultiModeDisableAttempted { get; set; }
        public bool TitleIdleMultiModeDisabledByDad { get; set; }
        public bool TitleIdlePostMutationInvalidated { get; set; }
        public bool TitleMovieDismissalAttempted { get; set; }
        public bool TitleIdleRelogCommandAttempted { get; set; }
        public int TitleIdleLoginAttemptCount { get; set; }
        public DateTime? TitleIdleNextLoginAttemptUtc { get; set; }
        public string TitleIdleLoginRouteIdentity { get; set; } = string.Empty;
        public DateTime? TitleIdleRetrySafeSinceUtc { get; set; }
        public DateTime? TitleIdleRetryLastObservationUtc { get; set; }
        public bool OriginalMultiModeStateCaptured { get; set; }
        public bool OriginalMultiModeEnabled { get; set; }
        public bool AnyTakeoverMutation { get; set; }
        public bool RestorationRequested { get; set; }
        public bool RestorationStarted { get; set; }
        public bool RestorationMultiModeAttempted { get; set; }
        public bool RestorationComplete { get; set; }
    }
}
