namespace dad.Models;

// Pure, time-driven gate. The caller owns live-state reads and the one unsafe gearset mutation gateway.
public sealed class DadRequestedJobPreparationGate
{
    // Only an actual invocation of the gearset mutation gateway consumes an attempt.
    public const int MaxAttemptCount = 3;
    public static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan VerificationTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SoulCrystalRetryInterval = TimeSpan.FromSeconds(2);
    internal const uint Arcanist = 26;
    private const uint Summoner = 27;
    private const uint Scholar = 28;
    private const int ArcanistAttemptsPerStone = 2;

    private readonly Dictionary<DadRequestedJobPreparationKey, DadRequestedJobPreparationProof> proofs =
        new(DadRequestedJobPreparationKeyComparer.Instance);

    public bool NeedsGearsetCatalog(
        DadRequestedJobPreparationKey expected,
        DadRequestedJobPreparationObservation observation,
        DateTime nowUtc)
    {
        if (!expected.IsValid ||
            !expected.RequiredJobId.HasValue ||
            !DadRequestedJobPreparationKeyRules.Matches(expected, observation.Identity) ||
            observation.CurrentJobId == expected.RequiredJobId.Value ||
            !observation.IsSafeToEquip)
        {
            return false;
        }

        if (!proofs.TryGetValue(expected, out var proof))
            return true;

        return proof.Status == DadRequestedJobPreparationStatus.Pending &&
               (!proof.LastAttemptAtUtc.HasValue || nowUtc - proof.LastAttemptAtUtc.Value >= RetryInterval);
    }

    public DadRequestedJobPreparationProof Advance(
        DadRequestedJobPreparationKey expected,
        DadRequestedJobPreparationObservation observation,
        DateTime nowUtc,
        Func<int, DadClassJobEquipAttemptResult>? tryEquip,
        Func<int, DadClassJobEquipAttemptResult>? tryEquipSoulCrystal = null,
        Func<int, DadClassJobEquipAttemptResult>? tryUpdateGearset = null,
        Func<int, uint, DadClassJobEquipAttemptResult>? tryEquipArcanist = null)
    {
        if (!expected.IsValid)
            return CancelInvalid(expected, nowUtc);

        var proof = GetOrCreate(expected, nowUtc);

        if (!DadRequestedJobPreparationKeyRules.Matches(expected, observation.Identity))
            return proof.Clone();

        if (!expected.RequiredJobId.HasValue)
            return proof.Clone();

        var requiredJobId = expected.RequiredJobId.Value;

        if (proof.Status == DadRequestedJobPreparationStatus.Cancelled)
            return proof.Clone();

        if (observation.CurrentJobId == requiredJobId)
        {
            if (proof.Status is not (DadRequestedJobPreparationStatus.AlreadyMatched or DadRequestedJobPreparationStatus.Switched))
            {
                if (proof.Status == DadRequestedJobPreparationStatus.AwaitingVerification && proof.PromotionBaseClassJobId.HasValue)
                    proof.GearsetSaveAttemptsRemaining = MaxAttemptCount;

                proof.Status = proof.Status is DadRequestedJobPreparationStatus.AwaitingVerification or DadRequestedJobPreparationStatus.SoftFailed
                    ? DadRequestedJobPreparationStatus.Switched
                    : DadRequestedJobPreparationStatus.AlreadyMatched;
                proof.UpdatedAtUtc = nowUtc;
                proof.FailureReason = string.Empty;
                proof.Summary = proof.Status == DadRequestedJobPreparationStatus.Switched
                    ? $"Switched to requested class/job {requiredJobId}."
                    : $"Already on requested class/job {requiredJobId}.";
            }

            TrySavePromotedGearset(proof, observation, nowUtc, tryUpdateGearset);
            return proof.Clone();
        }

        if (proof.Status == DadRequestedJobPreparationStatus.SoftFailed)
            return proof.Clone();

        if (proof.Status is DadRequestedJobPreparationStatus.AlreadyMatched or DadRequestedJobPreparationStatus.Switched)
        {
            return SoftFail(
                proof,
                nowUtc,
                $"The active class/job changed to {observation.CurrentJobId} after preparation completed.");
        }

        if (proof.Status == DadRequestedJobPreparationStatus.AwaitingVerification && proof.PromotionBaseClassJobId.HasValue)
            return proof.PromotionBaseClassJobId == Arcanist && requiredJobId is Summoner or Scholar && tryEquipArcanist != null
                ? AdvanceArcanistPromotion(proof, observation, nowUtc, requiredJobId, tryEquipArcanist)
                : AdvancePromotion(proof, observation, nowUtc, tryEquipSoulCrystal);

        if (proof.Status == DadRequestedJobPreparationStatus.AwaitingVerification)
        {
            if (proof.EquipAcceptedAtUtc.HasValue &&
                nowUtc - proof.EquipAcceptedAtUtc.Value < VerificationTimeout)
            {
                return proof.Clone();
            }

            proof.EquipAcceptedAtUtc = null;
            var verificationFailure =
                $"The game accepted gearset {proof.SelectedGearsetId?.ToString() ?? "?"}, but class/job {requiredJobId} was not observed within five seconds.";
            if (proof.AttemptCount >= MaxAttemptCount)
                return SoftFail(proof, nowUtc, verificationFailure);

            return RecordWait(proof, nowUtc, verificationFailure);
        }

        if (proof.LastAttemptAtUtc.HasValue && nowUtc - proof.LastAttemptAtUtc.Value < RetryInterval)
            return proof.Clone();

        if (!observation.IsSafeToEquip)
        {
            return RecordWait(
                proof,
                nowUtc,
                string.IsNullOrWhiteSpace(observation.UnsafeReason)
                    ? "The client is not currently safe for a class/job change."
                    : observation.UnsafeReason.Trim());
        }

        var catalog = observation.GearsetCatalog;
        if (catalog?.Available != true)
        {
            return RecordWait(
                proof,
                nowUtc,
                catalog?.FailureReason ?? "The gearset catalog is unavailable.");
        }

        var gearsetId = DadClassJobGearsetSelectionRules.SelectFirstMatching(catalog.Gearsets, requiredJobId);
        proof.PromotionBaseClassJobId = null;
        if (!gearsetId.HasValue)
        {
            var promotion = catalog.Promotions.FirstOrDefault(row => row.JobId == requiredJobId &&
                row.BaseClassJobId != 0 && row.BaseClassJobId != requiredJobId && row.SoulCrystalItemId != 0);
            gearsetId = DadClassJobGearsetSelectionRules.SelectFirstMatching(catalog.Gearsets, promotion.BaseClassJobId);
            if (gearsetId.HasValue)
                proof.PromotionBaseClassJobId = promotion.BaseClassJobId;
        }
        if (!gearsetId.HasValue)
        {
            return SoftFail(
                proof,
                nowUtc,
                $"No valid saved gearset exists for requested class/job {requiredJobId}.");
        }

        proof.SelectedGearsetId = gearsetId;

        if (tryEquip == null)
            return RecordWait(proof, nowUtc, "The gearset mutation gateway is unavailable.");

        DadClassJobEquipAttemptResult attempt;
        // Count before invocation because a throwing gateway still performed the
        // legitimate mutation call whose outcome is unknown.
        proof.AttemptCount++;
        proof.LastAttemptAtUtc = nowUtc;
        proof.UpdatedAtUtc = nowUtc;
        try
        {
            attempt = tryEquip(gearsetId.Value);
        }
        catch (Exception ex)
        {
            return CompleteAttemptFailure(
                proof,
                nowUtc,
                $"The gearset mutation gateway threw {ex.GetType().Name}: {ex.Message}");
        }

        if (!attempt.Accepted)
            return CompleteAttemptFailure(proof, nowUtc, attempt.FailureReason);

        proof.Status = DadRequestedJobPreparationStatus.AwaitingVerification;
        proof.EquipAcceptedAtUtc = nowUtc;
        proof.FailureReason = string.Empty;
        proof.Summary = $"Gearset {gearsetId.Value} was accepted; waiting to observe class/job {requiredJobId}.";
        return proof.Clone();
    }

    private static DadRequestedJobPreparationProof AdvancePromotion(
        DadRequestedJobPreparationProof proof,
        DadRequestedJobPreparationObservation observation,
        DateTime nowUtc,
        Func<int, DadClassJobEquipAttemptResult>? tryEquipSoulCrystal)
    {
        var requiredJobId = proof.Key.RequiredJobId!.Value;
        var gearsetId = proof.SelectedGearsetId!.Value;
        if (!observation.IsSafeToEquip)
        {
            proof.UpdatedAtUtc = nowUtc;
            proof.Summary = "Class/job promotion is waiting for safe equipment state.";
            return proof.Clone();
        }

        if (!proof.SoulCrystalEquipSubmitted && observation.CurrentJobId == proof.PromotionBaseClassJobId)
        {
            if (proof.FailureReason.Length > 0 && nowUtc - proof.LastAttemptAtUtc < SoulCrystalRetryInterval)
                return proof.Clone();

            // Only an explicit rejection or a blocked preflight can reopen the equip attempt.
            proof.SoulCrystalEquipSubmitted = true;
            var equipped = InvokePromotionAction(tryEquipSoulCrystal, gearsetId, "Equipping the requested soul crystal");
            if (equipped.CanRetry)
            {
                proof.SoulCrystalEquipSubmitted = false;
                proof.LastAttemptAtUtc = nowUtc;
                proof.UpdatedAtUtc = nowUtc;
                proof.FailureReason = equipped.FailureReason;
                if (equipped.WasNativeEquipRejected)
                {
                    proof.FirstSoulCrystalWaitAtUtc = null;
                    if (++proof.SoulCrystalRejectionCount >= MaxAttemptCount)
                        return SoftFail(proof, nowUtc, equipped.FailureReason);

                    proof.Summary = $"Soul-crystal equip attempt {proof.SoulCrystalRejectionCount}/{MaxAttemptCount} rejected. Waiting to retry. {equipped.FailureReason}";
                }
                else
                {
                    proof.FirstSoulCrystalWaitAtUtc ??= nowUtc;
                    if (nowUtc - proof.FirstSoulCrystalWaitAtUtc >= VerificationTimeout)
                        return SoftFail(proof, nowUtc, equipped.FailureReason);

                    proof.Summary = equipped.FailureReason;
                }

                return proof.Clone();
            }

            if (!equipped.Accepted)
                return SoftFail(proof, nowUtc, equipped.FailureReason);
            proof.EquipAcceptedAtUtc = nowUtc;
            proof.UpdatedAtUtc = nowUtc;
            proof.FailureReason = string.Empty;
            proof.Summary = $"Soul crystal equip was accepted; waiting to observe class/job {requiredJobId}.";
            return proof.Clone();
        }

        if (proof.EquipAcceptedAtUtc.HasValue && nowUtc - proof.EquipAcceptedAtUtc.Value >= VerificationTimeout)
            return SoftFail(proof, nowUtc, $"Class/job promotion did not reach {(proof.SoulCrystalEquipSubmitted ? requiredJobId : proof.PromotionBaseClassJobId)} within five seconds; the gearset was not updated.");
        return proof.Clone();
    }

    private static DadRequestedJobPreparationProof AdvanceArcanistPromotion(
        DadRequestedJobPreparationProof proof,
        DadRequestedJobPreparationObservation observation,
        DateTime nowUtc,
        uint requiredJobId,
        Func<int, uint, DadClassJobEquipAttemptResult> equip)
    {
        if (!observation.IsSafeToEquip)
        {
            proof.Summary = "Arcanist promotion is waiting for safe equipment state.";
            return proof.Clone();
        }
        if (nowUtc < proof.NextArcanistEquipAtUtc)
            return proof.Clone();

        const int fallbackEnd = ArcanistAttemptsPerStone * 2;
        var sibling = requiredJobId == Summoner ? Scholar : Summoner;
        var attempts = proof.ArcanistCrystalAttempts;
        var gearset = proof.SelectedGearsetId!.Value;

        if (proof.ArcanistGearsetResetPending)
        {
            var reset = InvokePromotionAction(id => equip(id, Arcanist), gearset, "Re-equipping the Arcanist gearset");
            if (!reset.Accepted)
            {
                proof.FirstSoulCrystalWaitAtUtc ??= nowUtc;
                if (!reset.CanRetry || nowUtc - proof.FirstSoulCrystalWaitAtUtc >= VerificationTimeout)
                    return SoftFail(proof, nowUtc, reset.FailureReason);
                proof.NextArcanistEquipAtUtc = nowUtc + SoulCrystalRetryInterval;
                proof.Summary = reset.FailureReason;
                return proof.Clone();
            }

            proof.ArcanistGearsetResetPending = false;
            proof.FirstSoulCrystalWaitAtUtc = null;
            proof.EquipAcceptedAtUtc = nowUtc;
            proof.NextArcanistEquipAtUtc = nowUtc + SoulCrystalRetryInterval;
            proof.Summary = "Arcanist gearset was accepted; waiting for equipment to settle.";
            return proof.Clone();
        }

        if (proof.SoulCrystalEquipSubmitted)
        {
            if (attempts > ArcanistAttemptsPerStone && attempts <= fallbackEnd && observation.CurrentJobId == sibling)
            {
                proof.ArcanistCrystalAttempts = fallbackEnd;
                return ResetArcanist($"Alternate class/job {sibling} confirmed; restoring requested class/job {requiredJobId}.");
            }
            if (proof.EquipAcceptedAtUtc is { } acceptedAt && nowUtc - acceptedAt < VerificationTimeout)
                return proof.Clone();
            var expiredJob = attempts > ArcanistAttemptsPerStone && attempts <= fallbackEnd ? sibling : requiredJobId;
            return RetryOrFail($"The game accepted the crystal, but class/job {expiredJob} was not observed within five seconds.");
        }

        if (observation.CurrentJobId != Arcanist)
            return proof.EquipAcceptedAtUtc is { } gearsetAcceptedAt && nowUtc - gearsetAcceptedAt >= VerificationTimeout
                ? SoftFail(proof, nowUtc, "The selected gearset did not return to Arcanist within five seconds.")
                : proof.Clone();

        var crystalJob = attempts >= ArcanistAttemptsPerStone && attempts < fallbackEnd ? sibling : requiredJobId;
        var attempt = attempts % ArcanistAttemptsPerStone + 1;
        var result = InvokePromotionAction(id => equip(id, crystalJob), gearset, $"Equipping the crystal for class/job {crystalJob}");
        if (result.CanRetry && !result.WasNativeEquipRejected)
        {
            proof.FirstSoulCrystalWaitAtUtc ??= nowUtc;
            if (nowUtc - proof.FirstSoulCrystalWaitAtUtc < VerificationTimeout)
            {
                proof.NextArcanistEquipAtUtc = nowUtc + SoulCrystalRetryInterval;
                proof.Summary = result.FailureReason;
                return proof.Clone();
            }
        }

        ++proof.ArcanistCrystalAttempts;
        proof.FirstSoulCrystalWaitAtUtc = null;
        if (!result.Accepted)
            return RetryOrFail($"Class/job {crystalJob} crystal attempt {attempt}/{ArcanistAttemptsPerStone}: {result.FailureReason}");

        proof.SoulCrystalEquipSubmitted = true;
        proof.EquipAcceptedAtUtc = nowUtc;
        proof.UpdatedAtUtc = nowUtc;
        proof.FailureReason = string.Empty;
        proof.Summary = $"Class/job {crystalJob} crystal attempt {attempt}/{ArcanistAttemptsPerStone} accepted; waiting to observe the job.";
        return proof.Clone();

        DadRequestedJobPreparationProof RetryOrFail(string reason)
            => proof.ArcanistCrystalAttempts == fallbackEnd || proof.ArcanistCrystalAttempts == fallbackEnd + ArcanistAttemptsPerStone
                ? SoftFail(proof, nowUtc, reason)
                : ResetArcanist(reason);

        DadRequestedJobPreparationProof ResetArcanist(string summary)
        {
            proof.SoulCrystalEquipSubmitted = false;
            proof.ArcanistGearsetResetPending = true;
            proof.FirstSoulCrystalWaitAtUtc = null;
            proof.NextArcanistEquipAtUtc = nowUtc + SoulCrystalRetryInterval;
            proof.UpdatedAtUtc = nowUtc;
            proof.Summary = summary;
            return proof.Clone();
        }
    }

    private static void TrySavePromotedGearset(
        DadRequestedJobPreparationProof proof,
        DadRequestedJobPreparationObservation observation,
        DateTime nowUtc,
        Func<int, DadClassJobEquipAttemptResult>? tryUpdateGearset)
    {
        // Saving is independent of readiness and only runs shortly after observing the requested job.
        if (proof.GearsetSaveAttemptsRemaining == 0 || !observation.IsSafeToEquip ||
            nowUtc - proof.UpdatedAtUtc >= VerificationTimeout || nowUtc < proof.NextGearsetSaveAtUtc ||
            proof.SelectedGearsetId is not int gearsetId || tryUpdateGearset == null)
        {
            return;
        }

        var result = InvokePromotionAction(tryUpdateGearset, gearsetId, "Updating the promoted gearset");
        proof.GearsetSaveAttemptsRemaining = result.CanRetry ? proof.GearsetSaveAttemptsRemaining - 1 : 0;
        proof.NextGearsetSaveAtUtc = nowUtc + RetryInterval;
    }

    private static DadClassJobEquipAttemptResult InvokePromotionAction(
        Func<int, DadClassJobEquipAttemptResult>? action, int gearsetId, string description)
    {
        try
        {
            return action?.Invoke(gearsetId) ?? DadClassJobEquipAttemptResult.Rejected($"{description}: the equipment gateway is unavailable.");
        }
        catch (Exception ex)
        {
            return DadClassJobEquipAttemptResult.Rejected($"{description} threw {ex.GetType().Name}: {ex.Message}");
        }
    }

    public DadRequestedJobPreparationProof Cancel(
        DadRequestedJobPreparationKey expected,
        DateTime nowUtc,
        string reason)
    {
        var proof = GetOrCreate(expected, nowUtc);
        return CancelInternal(proof, nowUtc, reason);
    }

    public bool TryGet(
        DadRequestedJobPreparationKey expected,
        out DadRequestedJobPreparationProof proof)
    {
        if (proofs.TryGetValue(expected, out var stored))
        {
            proof = stored.Clone();
            return true;
        }

        proof = new DadRequestedJobPreparationProof();
        return false;
    }

    public void Reset() => proofs.Clear();

    private DadRequestedJobPreparationProof GetOrCreate(
        DadRequestedJobPreparationKey expected,
        DateTime nowUtc)
    {
        if (proofs.TryGetValue(expected, out var existing))
            return existing;

        var status = expected.RequiredJobId.HasValue
            ? DadRequestedJobPreparationStatus.Pending
            : DadRequestedJobPreparationStatus.NotRequested;
        var proof = new DadRequestedJobPreparationProof
        {
            Key = expected,
            Status = status,
            StartedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
            Summary = status == DadRequestedJobPreparationStatus.NotRequested
                ? "No class/job change was requested; keep the current class/job."
                : $"Waiting to prepare requested class/job {expected.RequiredJobId}.",
        };
        proofs[expected] = proof;
        return proof;
    }

    private DadRequestedJobPreparationProof CancelInvalid(
        DadRequestedJobPreparationKey expected,
        DateTime nowUtc)
    {
        var proof = GetOrCreate(expected, nowUtc);
        return CancelInternal(proof, nowUtc, "The requested class/job preparation identity is incomplete or invalid.");
    }

    private static DadRequestedJobPreparationProof CancelInternal(
        DadRequestedJobPreparationProof proof,
        DateTime nowUtc,
        string reason)
    {
        proof.Status = DadRequestedJobPreparationStatus.Cancelled;
        proof.UpdatedAtUtc = nowUtc;
        proof.FailureReason = NormalizeReason(reason, "Class/job preparation was cancelled.");
        proof.Summary = proof.FailureReason;
        return proof.Clone();
    }

    private static DadRequestedJobPreparationProof RecordWait(
        DadRequestedJobPreparationProof proof,
        DateTime nowUtc,
        string reason)
    {
        proof.UpdatedAtUtc = nowUtc;
        proof.Status = DadRequestedJobPreparationStatus.Pending;
        proof.FailureReason = NormalizeReason(reason, "Class/job preparation is waiting for safe runtime state.");
        proof.Summary = $"Class/job preparation is waiting without consuming an attempt: {proof.FailureReason}";
        return proof.Clone();
    }

    private static DadRequestedJobPreparationProof CompleteAttemptFailure(
        DadRequestedJobPreparationProof proof,
        DateTime nowUtc,
        string reason)
    {
        var normalizedReason = NormalizeReason(reason, "The class/job change attempt was rejected.");
        if (proof.AttemptCount >= MaxAttemptCount)
        {
            return SoftFail(
                proof,
                nowUtc,
                $"Class/job preparation soft-failed after {proof.AttemptCount} attempts: {normalizedReason}");
        }

        proof.Status = DadRequestedJobPreparationStatus.Pending;
        proof.FailureReason = normalizedReason;
        proof.Summary = $"Class/job preparation attempt {proof.AttemptCount}/{MaxAttemptCount} is pending retry: {normalizedReason}";
        return proof.Clone();
    }

    private static DadRequestedJobPreparationProof SoftFail(
        DadRequestedJobPreparationProof proof,
        DateTime nowUtc,
        string reason)
    {
        proof.GearsetSaveAttemptsRemaining = 0;
        proof.Status = DadRequestedJobPreparationStatus.SoftFailed;
        proof.UpdatedAtUtc = nowUtc;
        proof.FailureReason = NormalizeReason(reason, "Class/job preparation soft-failed.");
        proof.Summary = proof.FailureReason;
        return proof.Clone();
    }

    private static string NormalizeReason(string? reason, string fallback)
        => string.IsNullOrWhiteSpace(reason) ? fallback : reason.Trim();

    private sealed class DadRequestedJobPreparationKeyComparer : IEqualityComparer<DadRequestedJobPreparationKey>
    {
        public static DadRequestedJobPreparationKeyComparer Instance { get; } = new();

        public bool Equals(DadRequestedJobPreparationKey x, DadRequestedJobPreparationKey y)
            => DadRequestedJobPreparationKeyRules.Matches(x, y);

        public int GetHashCode(DadRequestedJobPreparationKey obj)
        {
            var hash = new HashCode();
            hash.Add(obj.RunId, StringComparer.Ordinal);
            hash.Add(obj.WorkerSessionId.Value, StringComparer.Ordinal);
            hash.Add(obj.SlotId, StringComparer.Ordinal);
            hash.Add(obj.AccountKey.Value, StringComparer.OrdinalIgnoreCase);
            hash.Add(obj.CharacterKey.Value, StringComparer.OrdinalIgnoreCase);
            hash.Add(obj.ContentId);
            hash.Add(obj.RequiredJobId);
            return hash.ToHashCode();
        }
    }
}
