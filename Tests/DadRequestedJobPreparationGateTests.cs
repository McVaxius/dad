using dad.Models;
using Xunit;

namespace dad.Tests;

public sealed class DadRequestedJobPreparationGateTests
{
    private static readonly DateTime Start = new(2026, 7, 13, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(1u, 19u)]
    [InlineData(2u, 20u)]
    [InlineData(3u, 21u)]
    [InlineData(4u, 22u)]
    [InlineData(5u, 23u)]
    [InlineData(6u, 24u)]
    [InlineData(7u, 25u)]
    [InlineData(26u, 27u)]
    [InlineData(26u, 28u)]
    [InlineData(29u, 30u)]
    public void MissingJobGearsetPromotesItsBaseClassThenSavesOnlyAfterJobProof(uint baseClass, uint job)
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key(job);
        var catalog = PromotionCatalog(baseClass, job);
        var actions = new List<string>();
        DadClassJobEquipAttemptResult Act(string action, int gearset)
        {
            Assert.Equal(7, gearset);
            actions.Add(action);
            return DadClassJobEquipAttemptResult.Success();
        }
        DadRequestedJobPreparationProof Tick(uint currentJob, int milliseconds)
            => gate.Advance(key, Observation(key, currentJob, catalog: catalog), Start.AddMilliseconds(milliseconds),
                id => Act("class gearset", id), id => Act("soul crystal", id), id => Act("save gearset", id));

        var preparingClass = Tick(99, 0);
        Assert.Equal(DadRequestedJobPreparationStatus.AwaitingVerification, preparingClass.Status);
        Assert.Equal(baseClass, preparingClass.PromotionBaseClassJobId);
        Assert.Equal(["class gearset"], actions);
        Tick(99, 100);
        Assert.Single(actions);

        var preparingJob = Tick(baseClass, 200);
        Assert.True(preparingJob.SoulCrystalEquipSubmitted);
        Assert.Equal(["class gearset", "soul crystal"], actions);
        Assert.False(DadRequestedJobPreparationProofRules.PermitsReadiness(preparingJob, key, baseClass));
        Tick(baseClass, 300);
        Assert.Equal(2, actions.Count);

        var completed = Tick(job, 400);
        Tick(job, 500);
        Assert.Equal(["class gearset", "soul crystal", "save gearset"], actions);
        Assert.Equal(DadRequestedJobPreparationStatus.Switched, completed.Status);
        Assert.True(DadRequestedJobPreparationProofRules.PermitsReadiness(completed, key, job));
    }

    [Fact]
    public void ExactJobGearsetTakesPriorityOverBaseClassPromotion()
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key();
        var catalog = PromotionCatalog(3, 21);
        catalog.Gearsets.Add(new(9, 21, true, true));
        var proof = gate.Advance(key, Observation(key, catalog: catalog), Start, id =>
        {
            Assert.Equal(9, id);
            return DadClassJobEquipAttemptResult.Success();
        });
        Assert.Null(proof.PromotionBaseClassJobId);
        var switched = gate.Advance(key, Observation(key, 21), Start.AddSeconds(1), null,
            _ => throw new Exception("No crystal mutation"), _ => throw new Exception("No gearset save"));
        Assert.Equal(DadRequestedJobPreparationStatus.Switched, switched.Status);
    }

    [Theory]
    [InlineData(27u, 28u, true)]
    [InlineData(28u, 27u, true)]
    [InlineData(27u, 28u, false)]
    [InlineData(28u, 27u, false)]
    public void ArcanistTriesRequestedCrystalTwiceBeforeSiblingAndRequiresRequestedJob(uint required, uint sibling, bool siblingActivates)
    {
        const uint arcanist = 26;
        var gate = new DadRequestedJobPreparationGate();
        var key = Key(required);
        var catalog = DadClassJobGearsetCatalogSnapshot.Success(
            [new DadClassJobGearsetSnapshot(7, arcanist, true, true)],
            [new DadClassJobPromotionSnapshot(required, arcanist, 10000 + required),
             new DadClassJobPromotionSnapshot(sibling, arcanist, 10000 + sibling)]);
        List<uint> actions = [];
        uint currentJob = arcanist;
        var saves = 0;

        DadClassJobEquipAttemptResult Equip(int gearset, uint job)
        {
            Assert.Equal(7, gearset);
            if (job != arcanist)
            {
                Assert.Equal(arcanist, currentJob);
                Assert.Equal(arcanist, actions[^1]);
            }
            actions.Add(job);
            var jobAttempts = actions.Count(action => action == job);
            if (job == arcanist || siblingActivates && (job == sibling && jobAttempts == 2 || job == required && jobAttempts == 4))
                currentJob = job;
            // Exercise both a native rejection and an accepted equip with no job change.
            return job != arcanist && jobAttempts == 1
                ? DadClassJobEquipAttemptResult.NativeEquipRejected("Crystal equip rejected.")
                : DadClassJobEquipAttemptResult.Success();
        }

        DadRequestedJobPreparationProof? proof = null;
        for (var second = 0; second < 65; second++)
        {
            var observedJob = currentJob;
            proof = gate.Advance(key, Observation(key, observedJob, catalog: catalog), Start.AddSeconds(second),
                id => Equip(id, arcanist), tryUpdateGearset: id =>
                {
                    Assert.Equal(7, id);
                    Assert.Equal(required, currentJob);
                    saves++;
                    return DadClassJobEquipAttemptResult.Rejected("Gearset save unavailable.");
                }, tryEquipArcanist: Equip);
            Assert.Equal(observedJob == required, DadRequestedJobPreparationProofRules.PermitsReadiness(proof, key, observedJob));
        }

        Assert.Equal(siblingActivates
            ? [arcanist, required, arcanist, required, arcanist, sibling, arcanist, sibling, arcanist, required, arcanist, required]
            : new uint[] { arcanist, required, arcanist, required, arcanist, sibling, arcanist, sibling }, actions);
        Assert.Equal(siblingActivates ? DadRequestedJobPreparationStatus.Switched : DadRequestedJobPreparationStatus.SoftFailed, proof!.Status);
        Assert.Equal(siblingActivates ? 1 : 0, saves);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PromotionRejectsWrongIdentityAndUnsafeStateBeforeEveryMutation(bool crystalSubmitted)
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key();
        var catalog = PromotionCatalog(3, 21);
        var calls = 0;
        DadClassJobEquipAttemptResult Act(int _) { calls++; return DadClassJobEquipAttemptResult.Success(); }
        gate.Advance(key, Observation(key, catalog: catalog), Start, Act, Act, Act);
        if (crystalSubmitted)
            gate.Advance(key, Observation(key, 3), Start.AddSeconds(1), Act, Act, Act);
        var before = calls;
        var currentJob = crystalSubmitted ? 21u : 3u;
        var wrongIdentity = gate.Advance(key, Observation(key with { ContentId = 9999 }, currentJob), Start.AddSeconds(2), Act, Act, Act);
        Assert.Equal(DadRequestedJobPreparationStatus.AwaitingVerification, wrongIdentity.Status);
        var waiting = gate.Advance(key, Observation(key, currentJob, isSafeToEquip: false), Start.AddSeconds(3), Act, Act, Act);
        Assert.Equal(before, calls);
        Assert.Equal(crystalSubmitted ? DadRequestedJobPreparationStatus.Switched : DadRequestedJobPreparationStatus.AwaitingVerification, waiting.Status);
        Assert.Equal(crystalSubmitted, DadRequestedJobPreparationProofRules.PermitsReadiness(waiting, key, currentJob));
        gate.Cancel(key, Start.AddSeconds(4), "cancelled");
        var cancelled = gate.Advance(key, Observation(key, currentJob), Start.AddSeconds(5), Act, Act, Act);
        Assert.Equal(DadRequestedJobPreparationStatus.Cancelled, cancelled.Status);
        Assert.Equal(before, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrUncertainSoulCrystalNeverSavesOrReplays(bool throws)
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key();
        gate.Advance(key, Observation(key, catalog: PromotionCatalog(3, 21)), Start,
            _ => DadClassJobEquipAttemptResult.Success());
        var crystalCalls = 0;
        var saves = 0;
        DadClassJobEquipAttemptResult Crystal(int _)
        {
            crystalCalls++;
            if (throws) throw new InvalidOperationException("unknown equip outcome");
            return DadClassJobEquipAttemptResult.Rejected("stone absent or job locked");
        }
        DadClassJobEquipAttemptResult Save(int _) { saves++; return DadClassJobEquipAttemptResult.Success(); }
        var failed = gate.Advance(key, Observation(key, 3), Start.AddSeconds(1), null, Crystal, Save);
        var corrected = gate.Advance(key, Observation(key, 21), Start.AddSeconds(2), null, Crystal, Save);
        Assert.Equal(DadRequestedJobPreparationStatus.SoftFailed, failed.Status);
        Assert.Equal(DadRequestedJobPreparationStatus.Switched, corrected.Status);
        Assert.Empty(corrected.FailureReason);
        Assert.Equal(1, crystalCalls);
        Assert.Equal(0, saves);
    }

    [Theory]
    [InlineData(false, "Equipped inventory is unavailable.")]
    [InlineData(true, "The game rejected equip of soul crystal 4544 from ArmorySoulCrystal with result 6.")]
    public void RetryableSoulCrystalFailureRetriesWithinPreparationWindow(bool nativeRejection, string failure)
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key();
        var calls = 0;
        gate.Advance(key, Observation(key, 3, catalog: PromotionCatalog(3, 21)), Start,
            _ => DadClassJobEquipAttemptResult.Success());

        DadClassJobEquipAttemptResult EquipCrystal(int _)
        {
            if (++calls > 1)
                return DadClassJobEquipAttemptResult.Success();
            return nativeRejection ? DadClassJobEquipAttemptResult.NativeEquipRejected(failure) : DadClassJobEquipAttemptResult.RetryableFailure(failure);
        }

        DadRequestedJobPreparationProof Tick(uint job, int milliseconds)
            => gate.Advance(key, Observation(key, job), Start.AddMilliseconds(milliseconds),
                null, EquipCrystal, _ => DadClassJobEquipAttemptResult.Success());

        var waiting = Tick(3, 100);
        Assert.Equal(DadRequestedJobPreparationStatus.AwaitingVerification, waiting.Status);
        Assert.Equal(failure, waiting.FailureReason);
        Assert.False(waiting.SoulCrystalEquipSubmitted);
        Assert.False(DadRequestedJobPreparationProofRules.PermitsReadiness(waiting, key, 3));
        Tick(3, 2099);
        Assert.Equal(1, calls);

        Assert.True(Tick(3, 2100).SoulCrystalEquipSubmitted);
        Tick(3, 4100);
        var completed = Tick(21, 4200);
        Assert.Equal(2, calls);
        Assert.Equal(1, completed.AttemptCount);
        Assert.Equal(DadRequestedJobPreparationStatus.Switched, completed.Status);
        Assert.True(DadRequestedJobPreparationProofRules.PermitsReadiness(completed, key, 21));
    }

    [Theory]
    [InlineData(false, 4, "Equipped inventory is unavailable.")]
    [InlineData(true, 3, "The game rejected equip of soul crystal 4544 from ArmorySoulCrystal with result 6.")]
    public void ExhaustedSoulCrystalRetriesBlockWrongJob(bool nativeRejection, int expectedCalls, string failure)
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key();
        var calls = 0;
        gate.Advance(key, Observation(key, 3, catalog: PromotionCatalog(3, 21)), Start,
            _ => DadClassJobEquipAttemptResult.Success());

        DadClassJobEquipAttemptResult RejectEquip(int _)
        {
            calls++;
            return nativeRejection ? DadClassJobEquipAttemptResult.NativeEquipRejected(failure) : DadClassJobEquipAttemptResult.RetryableFailure(failure);
        }

        gate.Advance(key, Observation(key, 3), Start, null, RejectEquip);
        gate.Advance(key, Observation(key, 3), Start.AddSeconds(2), null, RejectEquip);
        gate.Advance(key, Observation(key, 3), Start.AddSeconds(4), null, RejectEquip);
        var failed = gate.Advance(key, Observation(key, 3), Start.AddSeconds(6), null, RejectEquip);
        var corrected = gate.Advance(key, Observation(key, 21), Start.AddSeconds(7), null, RejectEquip);

        Assert.Equal(expectedCalls, calls);
        Assert.Equal(DadRequestedJobPreparationStatus.SoftFailed, failed.Status);
        Assert.Equal(failure, failed.FailureReason);
        Assert.False(failed.SoulCrystalEquipSubmitted);
        Assert.False(DadRequestedJobPreparationProofRules.PermitsReadiness(failed, key, 3));
        Assert.True(DadRequestedJobPreparationProofRules.PermitsReadiness(corrected, key, 21));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FirstCrystalRejectionAfterGearsetVerificationWindowStillRetries(bool equipmentInitiallyBusy)
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key();
        var calls = 0;
        gate.Advance(key, Observation(key, 3, catalog: PromotionCatalog(3, 21)), Start,
            _ => DadClassJobEquipAttemptResult.Success());

        var equipmentBusy = equipmentInitiallyBusy;
        DadClassJobEquipAttemptResult EquipCrystal(int _)
        {
            if (equipmentBusy)
                return DadClassJobEquipAttemptResult.RetryableFailure("Equipment change pending.");
            return ++calls == 1
                ? DadClassJobEquipAttemptResult.NativeEquipRejected("The game rejected soul-crystal equip with result 6.")
                : DadClassJobEquipAttemptResult.Success();
        }

        DadRequestedJobPreparationProof Tick(int ms, uint job = 3, bool safe = true)
            => gate.Advance(key, Observation(key, job, isSafeToEquip: safe), Start.AddMilliseconds(ms), null, EquipCrystal);

        Tick(100, safe: equipmentInitiallyBusy);
        equipmentBusy = false;
        Tick(4900, safe: false);
        Assert.Equal(0, calls);
        Assert.Equal(DadRequestedJobPreparationStatus.AwaitingVerification, Tick(5100).Status);
        Assert.Equal(DadRequestedJobPreparationStatus.AwaitingVerification, Tick(5200).Status);
        Tick(7099);
        Assert.Equal(1, calls);
        Tick(7100, safe: false);
        Assert.True(Tick(12200).SoulCrystalEquipSubmitted);
        Assert.Equal(2, calls);

        var completed = Tick(12300, job: 21);
        Assert.Equal(DadRequestedJobPreparationStatus.Switched, completed.Status);
        Assert.True(DadRequestedJobPreparationProofRules.PermitsReadiness(completed, key, 21));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void UnverifiedJobDoesNotUpdateOrRetryPromotion()
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key();
        gate.Advance(key, Observation(key, catalog: PromotionCatalog(3, 21)), Start,
            _ => DadClassJobEquipAttemptResult.Success());
        gate.Advance(key, Observation(key, 3), Start.AddSeconds(1), null,
            _ => DadClassJobEquipAttemptResult.Success());
        var failed = gate.Advance(key, Observation(key, 3), Start.AddSeconds(6),
            _ => throw new Exception("No second gearset equip"), _ => throw new Exception("No second crystal equip"),
            _ => throw new Exception("No unverified gearset save"));
        Assert.Equal(DadRequestedJobPreparationStatus.SoftFailed, failed.Status);
        Assert.Contains("not updated", failed.FailureReason);
    }

    [Theory]
    [InlineData(false, 0, 1)]
    [InlineData(true, 2, 2)]
    [InlineData(true, 0, 3)]
    public void GearsetSavingNeverBlocksTheLiveJobAndRetriesAreBounded(bool retryable, int successOnAttempt, int expectedCalls)
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key();
        gate.Advance(key, Observation(key, catalog: PromotionCatalog(3, 21)), Start,
            _ => DadClassJobEquipAttemptResult.Success());
        gate.Advance(key, Observation(key, 3), Start.AddSeconds(1), null,
            _ => DadClassJobEquipAttemptResult.Success());
        var calls = 0;
        DadClassJobEquipAttemptResult Save(int id)
        {
            Assert.Equal(7, id);
            if (++calls == successOnAttempt)
                return DadClassJobEquipAttemptResult.Success();
            return retryable
                ? DadClassJobEquipAttemptResult.RetryableFailure("Gearset save pending.")
                : DadClassJobEquipAttemptResult.Rejected("Gearset changed.");
        }

        DadRequestedJobPreparationProof Tick(int milliseconds, bool safe = true)
            => gate.Advance(key, Observation(key, 21, isSafeToEquip: safe), Start.AddMilliseconds(milliseconds),
                null, null, Save);

        var ready = Tick(2000);
        Assert.Equal(DadRequestedJobPreparationStatus.Switched, ready.Status);
        Assert.True(DadRequestedJobPreparationProofRules.PermitsReadiness(ready, key, 21));
        Assert.Empty(ready.FailureReason);
        Tick(2500);
        Tick(3000, safe: false);
        Assert.Equal(1, calls);
        Tick(3500);
        Tick(4500);
        Tick(5500);
        var final = Tick(8000);
        Assert.Equal(expectedCalls, calls);
        Assert.Equal(DadRequestedJobPreparationStatus.Switched, final.Status);
        Assert.Empty(final.FailureReason);
    }

    private static DadClassJobGearsetCatalogSnapshot PromotionCatalog(uint baseClass, uint job)
        => DadClassJobGearsetCatalogSnapshot.Success([new(7, baseClass, true, true)],
            [new DadClassJobPromotionSnapshot(job, baseClass, 10000 + job)]);

    [Fact]
    public void GearsetSelectionUsesLowestExistingValidExactJob()
    {
        var gearsetId = DadClassJobGearsetSelectionRules.SelectFirstMatching(
            [
                new DadClassJobGearsetSnapshot(22, 21, Exists: true, IsValid: true),
                new DadClassJobGearsetSnapshot(3, 21, Exists: true, IsValid: false),
                new DadClassJobGearsetSnapshot(12, 19, Exists: true, IsValid: true),
                new DadClassJobGearsetSnapshot(7, 21, Exists: false, IsValid: true),
                new DadClassJobGearsetSnapshot(9, 21, Exists: true, IsValid: true),
            ],
            requiredJobId: 21);

        Assert.Equal(9, gearsetId);
    }

    [Fact]
    public void AnyJobIsTerminalWithoutMutation()
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key(requiredJobId: null);
        var calls = 0;

        var proof = gate.Advance(
            key,
            Observation(key, currentJobId: 19),
            Start,
            _ =>
            {
                calls++;
                return DadClassJobEquipAttemptResult.Success();
            });

        Assert.Equal(DadRequestedJobPreparationStatus.NotRequested, proof.Status);
        Assert.Equal(0, calls);
        Assert.True(DadRequestedJobPreparationProofRules.PermitsReadiness(proof, key, 19));
    }

    [Fact]
    public void AlreadyMatchedIsIdempotentWithoutGearsetLookupOrMutation()
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key();
        var calls = 0;
        var observation = new DadRequestedJobPreparationObservation(
            key,
            CurrentJobId: 21,
            IsSafeToEquip: true,
            GearsetCatalog: null);

        var first = gate.Advance(key, observation, Start, _ =>
        {
            calls++;
            return DadClassJobEquipAttemptResult.Success();
        });
        var repeated = gate.Advance(key, observation, Start.AddSeconds(1), _ =>
        {
            calls++;
            return DadClassJobEquipAttemptResult.Success();
        });

        Assert.Equal(DadRequestedJobPreparationStatus.AlreadyMatched, first.Status);
        Assert.Equal(DadRequestedJobPreparationStatus.AlreadyMatched, repeated.Status);
        Assert.Equal(0, calls);
        Assert.True(DadRequestedJobPreparationProofRules.PermitsReadiness(repeated, key, 21));
    }

    [Fact]
    public void AcceptedFirstGearsetWaitsForAndThenVerifiesJob()
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key();
        var calls = new List<int>();

        var awaiting = gate.Advance(key, Observation(key), Start, gearsetId =>
        {
            calls.Add(gearsetId);
            return DadClassJobEquipAttemptResult.Success();
        });
        var switched = gate.Advance(
            key,
            Observation(key, currentJobId: 21),
            Start.AddSeconds(1),
            _ => throw new InvalidOperationException("must not equip twice"));

        Assert.Equal(DadRequestedJobPreparationStatus.AwaitingVerification, awaiting.Status);
        Assert.Equal(DadRequestedJobPreparationStatus.Switched, switched.Status);
        Assert.Equal([4], calls);
        Assert.Equal(1, switched.AttemptCount);
        Assert.True(DadRequestedJobPreparationProofRules.PermitsReadiness(switched, key, 21));
    }

    [Fact]
    public void MissingMatchingGearsetSoftFailsImmediately()
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key();
        var catalog = DadClassJobGearsetCatalogSnapshot.Success(
            [new DadClassJobGearsetSnapshot(2, 19, Exists: true, IsValid: true)]);

        var proof = gate.Advance(
            key,
            Observation(key, catalog: catalog),
            Start,
            _ => throw new InvalidOperationException("must not mutate"));

        Assert.Equal(DadRequestedJobPreparationStatus.SoftFailed, proof.Status);
        Assert.Equal(0, proof.AttemptCount);
        Assert.Contains("No valid saved gearset", proof.FailureReason);
        Assert.False(DadRequestedJobPreparationProofRules.PermitsReadiness(proof, key, 19));
    }

    [Fact]
    public void OnlyAllowedTerminalPreparationOutcomesPermitPartyReadiness()
    {
        var key = Key();

        Assert.False(DadRequestedJobPreparationProofRules.PermitsReadiness(null, key, currentJobId: 21));
        Assert.False(Permits(DadRequestedJobPreparationStatus.Pending, currentJobId: 19));
        Assert.False(Permits(DadRequestedJobPreparationStatus.AwaitingVerification, currentJobId: 19));
        Assert.False(Permits(DadRequestedJobPreparationStatus.Cancelled, currentJobId: 21));
        Assert.False(Permits(DadRequestedJobPreparationStatus.NotRequested, currentJobId: 21));
        Assert.True(Permits(DadRequestedJobPreparationStatus.AlreadyMatched, currentJobId: 21));
        Assert.True(Permits(DadRequestedJobPreparationStatus.Switched, currentJobId: 21));
        Assert.True(Permits(DadRequestedJobPreparationStatus.SoftFailed, currentJobId: 21));
        Assert.False(Permits(DadRequestedJobPreparationStatus.SoftFailed, currentJobId: 19));
        Assert.False(Permits(DadRequestedJobPreparationStatus.Switched, currentJobId: 19));

        bool Permits(DadRequestedJobPreparationStatus status, uint currentJobId)
            => DadRequestedJobPreparationProofRules.PermitsReadiness(
                new DadRequestedJobPreparationProof { Key = key, Status = status },
                key,
                currentJobId);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void OnlyActualMutationCallsConsumeTheThreeAttemptAllowance(
        bool catalogAvailable,
        bool safeToEquip)
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key();
        var calls = 0;
        DadRequestedJobPreparationProof? proof = null;

        for (var second = 0; second < 3; second++)
        {
            var catalog = catalogAvailable
                ? Catalog()
                : DadClassJobGearsetCatalogSnapshot.Unavailable("module unavailable");
            proof = gate.Advance(
                key,
                Observation(key, isSafeToEquip: safeToEquip, catalog: catalog),
                Start.AddSeconds(second),
                _ =>
                {
                    calls++;
                    if (catalogAvailable && safeToEquip)
                        throw new InvalidOperationException("native exception");
                    return DadClassJobEquipAttemptResult.Rejected("native -1");
                });

            if (!catalogAvailable || !safeToEquip || second < 2)
                Assert.Equal(DadRequestedJobPreparationStatus.Pending, proof.Status);
        }

        Assert.NotNull(proof);
        Assert.Equal(
            catalogAvailable && safeToEquip
                ? DadRequestedJobPreparationStatus.SoftFailed
                : DadRequestedJobPreparationStatus.Pending,
            proof!.Status);
        Assert.Equal(catalogAvailable && safeToEquip ? 3 : 0, proof.AttemptCount);
        Assert.Equal(catalogAvailable && safeToEquip ? 3 : 0, calls);
    }

    [Fact]
    public void RetryDoesNotRunBeforeOneSecond()
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key();
        var calls = 0;

        DadClassJobEquipAttemptResult Reject(int _)
        {
            calls++;
            return DadClassJobEquipAttemptResult.Rejected("native -1");
        }

        gate.Advance(key, Observation(key), Start, Reject);
        var early = gate.Advance(key, Observation(key), Start.AddMilliseconds(999), Reject);
        gate.Advance(key, Observation(key), Start.AddSeconds(1), Reject);

        Assert.Equal(2, calls);
        Assert.Equal(1, early.AttemptCount);
    }

    [Fact]
    public void CatalogReadIsDueOnlyForSafePendingRetry()
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key();
        var safe = Observation(key) with { GearsetCatalog = null };
        var unsafeObservation = safe with { IsSafeToEquip = false, UnsafeReason = "unsafe" };

        Assert.True(gate.NeedsGearsetCatalog(key, safe, Start));
        Assert.False(gate.NeedsGearsetCatalog(key, unsafeObservation, Start));

        gate.Advance(
            key,
            Observation(key),
            Start,
            _ => DadClassJobEquipAttemptResult.Rejected("native -1"));

        Assert.False(gate.NeedsGearsetCatalog(key, safe, Start.AddMilliseconds(999)));
        Assert.True(gate.NeedsGearsetCatalog(key, safe, Start.AddSeconds(1)));
    }

    [Fact]
    public void CatalogReadIsNeverDueDuringVerificationOrAfterTerminalResult()
    {
        var key = Key();
        var observationWithoutCatalog = Observation(key) with { GearsetCatalog = null };

        var awaitingGate = new DadRequestedJobPreparationGate();
        awaitingGate.Advance(key, Observation(key), Start, _ => DadClassJobEquipAttemptResult.Success());
        Assert.False(awaitingGate.NeedsGearsetCatalog(key, observationWithoutCatalog, Start.AddSeconds(1)));

        var terminalGate = new DadRequestedJobPreparationGate();
        terminalGate.Advance(
            key,
            Observation(
                key,
                catalog: DadClassJobGearsetCatalogSnapshot.Success(
                    [new DadClassJobGearsetSnapshot(1, 19, Exists: true, IsValid: true)])),
            Start,
            _ => throw new InvalidOperationException("must not equip"));
        Assert.False(terminalGate.NeedsGearsetCatalog(key, observationWithoutCatalog, Start.AddSeconds(1)));
    }

    [Fact]
    public void NativeMinusOneStyleRejectionSoftFailsOnThirdActualCall()
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key();
        var calls = 0;
        DadRequestedJobPreparationProof? proof = null;

        for (var second = 0; second < 3; second++)
        {
            proof = gate.Advance(key, Observation(key), Start.AddSeconds(second), _ =>
            {
                calls++;
                return DadClassJobEquipAttemptResult.Rejected("EquipGearset returned -1");
            });
        }

        Assert.NotNull(proof);
        Assert.Equal(DadRequestedJobPreparationStatus.SoftFailed, proof!.Status);
        Assert.Equal(3, proof.AttemptCount);
        Assert.Equal(3, calls);
        Assert.Contains("returned -1", proof.FailureReason);
    }

    [Fact]
    public void AcceptedEquipReturnsToRetryAndSoftFailsAfterThirdUnverifiedCall()
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key();

        gate.Advance(key, Observation(key), Start, _ => DadClassJobEquipAttemptResult.Success());
        var early = gate.Advance(
            key,
            Observation(key),
            Start.AddMilliseconds(4999),
            _ => throw new InvalidOperationException("must not equip twice"));
        var firstTimedOut = gate.Advance(
            key,
            Observation(key),
            Start.AddSeconds(5),
            _ => throw new InvalidOperationException("timeout transition must not equip"));

        var secondAwaiting = gate.Advance(key, Observation(key), Start.AddSeconds(6), _ => DadClassJobEquipAttemptResult.Success());
        var secondTimedOut = gate.Advance(key, Observation(key), Start.AddSeconds(11), _ => throw new InvalidOperationException("timeout transition must not equip"));
        var thirdAwaiting = gate.Advance(key, Observation(key), Start.AddSeconds(12), _ => DadClassJobEquipAttemptResult.Success());
        var final = gate.Advance(key, Observation(key), Start.AddSeconds(17), _ => throw new InvalidOperationException("timeout transition must not equip"));

        Assert.Equal(DadRequestedJobPreparationStatus.AwaitingVerification, early.Status);
        Assert.Equal(DadRequestedJobPreparationStatus.Pending, firstTimedOut.Status);
        Assert.Equal(DadRequestedJobPreparationStatus.AwaitingVerification, secondAwaiting.Status);
        Assert.Equal(DadRequestedJobPreparationStatus.Pending, secondTimedOut.Status);
        Assert.Equal(DadRequestedJobPreparationStatus.AwaitingVerification, thirdAwaiting.Status);
        Assert.Equal(DadRequestedJobPreparationStatus.SoftFailed, final.Status);
        Assert.Equal(3, final.AttemptCount);
        Assert.Contains("not observed within five seconds", final.FailureReason);
    }

    [Theory]
    [InlineData("run-other", "worker-1", "Slot1", "account-1", "Player One@Excalibur", 1234ul, 21u)]
    [InlineData("run-1", "worker-other", "Slot1", "account-1", "Player One@Excalibur", 1234ul, 21u)]
    [InlineData("run-1", "worker-1", "Slot2", "account-1", "Player One@Excalibur", 1234ul, 21u)]
    [InlineData("run-1", "worker-1", "Slot1", "account-other", "Player One@Excalibur", 1234ul, 21u)]
    [InlineData("run-1", "worker-1", "Slot1", "account-1", "Player Two@Excalibur", 1234ul, 21u)]
    [InlineData("run-1", "worker-1", "Slot1", "account-1", "Player One@Excalibur", 9999ul, 21u)]
    [InlineData("run-1", "worker-1", "Slot1", "account-1", "Player One@Excalibur", 1234ul, 19u)]
    public void AnyExactIdentityDriftWaitsWithoutMutationOrAttemptConsumption(
        string runId,
        string workerSessionId,
        string slotId,
        string accountKey,
        string characterKey,
        ulong contentId,
        uint requiredJobId)
    {
        var gate = new DadRequestedJobPreparationGate();
        var expected = Key();
        var observed = new DadRequestedJobPreparationKey(
            runId,
            new DadWorkerSessionId(workerSessionId),
            slotId,
            new DadAccountKey(accountKey),
            new DadCharacterKey(characterKey),
            contentId,
            requiredJobId);
        var calls = 0;

        var proof = gate.Advance(expected, Observation(observed), Start, _ =>
        {
            calls++;
            return DadClassJobEquipAttemptResult.Success();
        });

        Assert.Equal(DadRequestedJobPreparationStatus.Pending, proof.Status);
        Assert.Equal(0, proof.AttemptCount);
        Assert.Equal(0, calls);
        Assert.False(DadRequestedJobPreparationProofRules.PermitsReadiness(proof, expected, 19));
    }

    [Fact]
    public void LoadingOrWrongCharacterDoesNotResetConsumedActualCalls()
    {
        var gate = new DadRequestedJobPreparationGate();
        var expected = Key();
        var wrongCharacter = expected with
        {
            CharacterKey = new DadCharacterKey("Other Character@Excalibur"),
            ContentId = 4321,
        };

        var first = gate.Advance(
            expected,
            Observation(expected),
            Start,
            _ => DadClassJobEquipAttemptResult.Rejected("first actual call rejected"));
        var transition = gate.Advance(
            expected,
            Observation(wrongCharacter),
            Start.AddSeconds(10),
            _ => throw new InvalidOperationException("wrong character must not equip"));
        var second = gate.Advance(
            expected,
            Observation(expected),
            Start.AddSeconds(11),
            _ => DadClassJobEquipAttemptResult.Rejected("second actual call rejected"));

        Assert.Equal(1, first.AttemptCount);
        Assert.Equal(1, transition.AttemptCount);
        Assert.Equal(DadRequestedJobPreparationStatus.Pending, transition.Status);
        Assert.Equal(2, second.AttemptCount);
    }

    [Fact]
    public void CompletedProofBecomesSoftFailedIfCurrentJobDrifts()
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key();

        gate.Advance(key, Observation(key, currentJobId: 21), Start, null);
        var drifted = gate.Advance(key, Observation(key, currentJobId: 19), Start.AddSeconds(1), null);

        Assert.Equal(DadRequestedJobPreparationStatus.SoftFailed, drifted.Status);
        Assert.False(DadRequestedJobPreparationProofRules.PermitsReadiness(drifted, key, currentJobId: 19));
    }

    [Fact]
    public void ResetAllowsSameExactKeyToPrepareAgain()
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key();
        var calls = 0;

        gate.Advance(key, Observation(key), Start, _ =>
        {
            calls++;
            return DadClassJobEquipAttemptResult.Success();
        });
        gate.Reset();
        var second = gate.Advance(key, Observation(key), Start.AddSeconds(10), _ =>
        {
            calls++;
            return DadClassJobEquipAttemptResult.Success();
        });

        Assert.Equal(2, calls);
        Assert.Equal(1, second.AttemptCount);
        Assert.Equal(DadRequestedJobPreparationStatus.AwaitingVerification, second.Status);
    }

    [Fact]
    public void ProofCloneCannotCorruptStoredState()
    {
        var gate = new DadRequestedJobPreparationGate();
        var key = Key();
        var first = gate.Advance(key, Observation(key), Start, _ => DadClassJobEquipAttemptResult.Success());
        first.Status = DadRequestedJobPreparationStatus.SoftFailed;
        first.AttemptCount = 99;

        Assert.True(gate.TryGet(key, out var stored));
        Assert.Equal(DadRequestedJobPreparationStatus.AwaitingVerification, stored.Status);
        Assert.Equal(1, stored.AttemptCount);
    }

    private static DadRequestedJobPreparationKey Key(uint? requiredJobId = 21)
        => new(
            "run-1",
            new DadWorkerSessionId("worker-1"),
            "Slot1",
            new DadAccountKey("account-1"),
            new DadCharacterKey("Player One@Excalibur"),
            1234,
            requiredJobId);

    private static DadRequestedJobPreparationObservation Observation(
        DadRequestedJobPreparationKey identity,
        uint currentJobId = 19,
        bool isSafeToEquip = true,
        DadClassJobGearsetCatalogSnapshot? catalog = null)
        => new(
            identity,
            currentJobId,
            isSafeToEquip,
            catalog ?? Catalog(),
            isSafeToEquip ? string.Empty : "unsafe state");

    private static DadClassJobGearsetCatalogSnapshot Catalog()
        => DadClassJobGearsetCatalogSnapshot.Success(
            [
                new DadClassJobGearsetSnapshot(11, 21, Exists: true, IsValid: true),
                new DadClassJobGearsetSnapshot(4, 21, Exists: true, IsValid: true),
            ]);
}
