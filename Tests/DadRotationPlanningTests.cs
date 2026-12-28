using System.Text.Json;
using dad.Models;
using dad.Services;
using Xunit;

namespace dad.Tests;

public sealed class DadRotationPlanningTests
{
    private static readonly DateTimeOffset Now = new(2025, 2, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid PolicyId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private sealed record Input(DadRotationPolicy Policy, DadRotationWindow Window,
        DadRotationCharacter[] Characters, DadRotationCapability[] Capabilities);

    private static DadRotationCharacter Character(string account, string key, int level,
        DadRotationRole role = DadRotationRole.Damage, uint job = 7, string dc = "Region-A") => new()
    {
        AccountKey = account, CharacterKey = key, DataCenter = dc, World = "World-A", JobId = job,
        Level = level, Role = role, ExperienceProgress = .25m, ObservedUtc = Now,
        RewardResetUtc = Now.AddHours(-1), EligibleRoulettes = [101, 202],
        Rewards = new Dictionary<uint, DadRotationReward> { [101] = DadRotationReward.Available, [202] = DadRotationReward.Available },
    };

    private static Input Fixture() => new(new()
    {
        PolicyId = PolicyId, Enabled = true,
        Accounts = [
            new() { AccountKey = "A", Participation = DadRotationParticipation.RotatingPool, JobId = 7, TargetLevel = 80 },
            new() { AccountKey = "B", Participation = DadRotationParticipation.RotatingPool, JobId = 7, TargetLevel = 80 },
            new() { AccountKey = "C", Participation = DadRotationParticipation.FixedHelper, JobId = 8,
                FixedCharacters = new Dictionary<string, string> { ["Region-A"] = "Tank" } },
            new() { AccountKey = "D", Participation = DadRotationParticipation.FixedHelper, JobId = 9,
                FixedCharacters = new Dictionary<string, string> { ["Region-A"] = "Healer" } },
            new() { AccountKey = "E", Participation = DadRotationParticipation.NotUsed },
        ],
        Roulettes = [new() { RouletteId = 101, InitialDuration = TimeSpan.FromSeconds(90) }],
    }, new(Now, Now.AddMinutes(20), Now.AddHours(-1), TimeSpan.Zero, TimeSpan.Zero),
    [Character("A", "A-high", 70), Character("A", "A-low", 20),
     Character("B", "B-high", 60), Character("B", "B-low", 10),
     Character("C", "Tank", 80, DadRotationRole.Tank, 8),
     Character("D", "Healer", 80, DadRotationRole.Healer, 9)],
    [new() { RouletteId = 101, Supported = true, PartySize = 4, Tanks = 1, Healers = 1, Damage = 2, ExecutionContext = "normal-party" },
     new() { RouletteId = 202, Supported = true, PartySize = 4, Tanks = 1, Healers = 1, Damage = 2, ExecutionContext = "normal-party" }]);

    private static DadRotationPlan Plan(Input f, IReadOnlyList<DadRotationTimingSample>? timings = null)
        => DadRotationPlanner.Plan(f.Policy, f.Window, f.Characters, f.Capabilities, timings ?? [], Now, TimeSpan.FromHours(2));

    [Theory]
    [InlineData(false, "A-high", "B-high")]
    [InlineData(true, "A-low", "B-low")]
    public void PairsCompatibleRotatorsInLevelOrderAndReusesOnlyFixedHelpers(bool lowest, string firstA, string firstB)
    {
        var f = Fixture();
        var plan = Plan(f with { Policy = f.Policy with { PairLowestFirst = lowest } });
        Assert.True(plan.Valid, string.Join(";", plan.Errors));
        Assert.Equal(2, plan.Entries.Count);
        Assert.Equal(firstA, plan.Entries[0].Candidate.Members[0].CharacterKey);
        Assert.Equal(firstB, plan.Entries[0].Candidate.Members[1].CharacterKey);
        Assert.All(plan.Entries, e => Assert.Equal(4, e.Candidate.Members.Select(c => c.AccountKey).Distinct().Count()));
        Assert.All(plan.Entries, e => Assert.Equal("Tank", e.Candidate.Members[2].CharacterKey));
    }

    [Fact]
    public void ExperienceBreaksEqualLevelTiesAndPlanningDoesNotMutateInputs()
    {
        var f = Fixture();
        f = f with { Characters = f.Characters.Select(c => c.AccountKey == "A"
            ? c with { Level = 40, ExperienceProgress = c.CharacterKey == "A-high" ? .9m : .1m } : c).ToArray() };
        var before = JsonSerializer.Serialize(f);
        var first = Plan(f); var second = Plan(f);
        Assert.Equal("A-high", first.Entries[0].Candidate.Members[0].CharacterKey);
        Assert.Equal(first.Entries.Select(e => e.Candidate.CandidateId), second.Entries.Select(e => e.Candidate.CandidateId));
        Assert.Equal(before, JsonSerializer.Serialize(f));
        Assert.NotEqual(first.Entries[0].Candidate.CandidateId, first.Entries[1].Candidate.CandidateId);
    }

    [Fact]
    public void ScopesAreIntersectedAndUnusedAccountEvidenceIsIrrelevant()
    {
        var f = Fixture();
        f = f with { Policy = f.Policy with { Accounts = f.Policy.Accounts.Select(a => a.Participation == DadRotationParticipation.RotatingPool
            ? a with { Worlds = ["World-A"], DataCenters = ["Region-A"], CharacterKeys = [a.AccountKey + "-high"] } : a).ToArray() },
            Characters = [.. f.Characters, Character("E", "irrelevant", 1) with { ObservedUtc = Now.AddDays(-30) }] };
        Assert.Single(Plan(f).Entries);
    }

    [Theory]
    [InlineData("stale")]
    [InlineData("future")]
    [InlineData("wrong-cycle")]
    [InlineData("unknown-reward")]
    [InlineData("invalid-role")]
    [InlineData("invalid-progress")]
    [InlineData("duplicate-observation")]
    [InlineData("wrong-job")]
    [InlineData("ineligible")]
    [InlineData("missing-dc-partner")]
    public void MissingOrUntrustworthyRotatorEvidenceFailsClosed(string kind)
    {
        var f = Fixture();
        f = f with { Characters = f.Characters.Select(c => c.AccountKey != "A" ? c : kind switch
        {
            "stale" => c with { ObservedUtc = Now.AddHours(-3) },
            "future" => c with { ObservedUtc = Now.AddSeconds(1) },
            "wrong-cycle" => c with { RewardResetUtc = Now.AddDays(-1) },
            "unknown-reward" => c with { Rewards = new Dictionary<uint, DadRotationReward>() },
            "invalid-role" => c with { Role = (DadRotationRole)99 },
            "invalid-progress" => c with { ExperienceProgress = 1m },
            "wrong-job" => c with { JobId = 700 },
            "ineligible" => c with { EligibleRoulettes = [] },
            "missing-dc-partner" => c with { DataCenter = "Region-B" },
            _ => c,
        }).ToArray() };
        if (kind == "duplicate-observation") f = f with { Characters = [.. f.Characters, f.Characters[0]] };
        var plan = Plan(f);
        Assert.False(plan.Valid); Assert.Empty(plan.Entries); Assert.NotEmpty(plan.Errors);
    }

    [Fact]
    public void HelpersAlreadyRewardedStillServeUnfinishedRotators()
    {
        var f = Fixture();
        f = f with { Characters = f.Characters.Select(c => c.AccountKey is "C" or "D"
            ? c with { Rewards = new Dictionary<uint, DadRotationReward> { [101] = DadRotationReward.Received } } : c).ToArray() };
        Assert.Equal(2, Plan(f).Entries.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnequalDailyPoolsRequireExplicitPartnerReuse(bool reuse)
    {
        var f = Fixture();
        f = f with { Policy = f.Policy with { AllowPartnerReuse = reuse },
            Characters = f.Characters.Select(c => c.CharacterKey == "A-high"
                ? c with { Rewards = new Dictionary<uint, DadRotationReward> { [101] = DadRotationReward.Received } } : c).ToArray() };
        var plan = Plan(f);
        Assert.Equal(reuse, plan.Valid);
        if (reuse)
        {
            Assert.Equal(2, plan.Entries.Count);
            Assert.All(plan.Entries, e => Assert.Contains(e.Candidate.Members, c => c.AccountKey == "B" && c.Rewards[101] == DadRotationReward.Available));
        }
    }

    [Fact]
    public void FullyGoalCompletePairsAreOmittedWithoutGeneratingPresets()
    {
        var f = Fixture();
        f = f with { Characters = f.Characters.Select(c => c.CharacterKey.EndsWith("high") ? c with { Level = 80 } : c).ToArray() };
        var plan = Plan(f);
        Assert.True(plan.Valid); Assert.Single(plan.Entries); Assert.Equal(1, plan.OmittedGroups);
        Assert.All(plan.Entries[0].Candidate.Members.Take(2), c => Assert.True(c.Level < 80));
    }

    [Theory]
    [InlineData("unsupported")]
    [InlineData("roles")]
    [InlineData("missing-helper")]
    [InlineData("stale-helper")]
    [InlineData("wrong-helper-job")]
    [InlineData("duplicate-account")]
    public void ContentCapabilitiesAndExactHelperIdentitiesAreMandatory(string kind)
    {
        var f = Fixture();
        if (kind == "unsupported") f = f with { Capabilities = f.Capabilities.Select(c => c with { Supported = false }).ToArray() };
        if (kind == "roles") f = f with { Capabilities = f.Capabilities.Select(c => c with { Tanks = 2, Damage = 1 }).ToArray() };
        if (kind == "missing-helper") f = f with { Characters = f.Characters.Where(c => c.AccountKey != "C").ToArray() };
        if (kind == "stale-helper") f = f with { Characters = f.Characters.Select(c => c.AccountKey == "C" ? c with { ObservedUtc = Now.AddDays(-2) } : c).ToArray() };
        if (kind == "wrong-helper-job") f = f with { Characters = f.Characters.Select(c => c.AccountKey == "C" ? c with { JobId = 99 } : c).ToArray() };
        if (kind == "duplicate-account") f = f with { Policy = f.Policy with { Accounts = [.. f.Policy.Accounts, f.Policy.Accounts[0]] } };
        Assert.False(Plan(f).Valid);
    }

    [Fact]
    public void PartySizeComesFromCapabilityAndWorksWithOneRotator()
    {
        var f = Fixture();
        f = f with { Policy = f.Policy with { Accounts = [f.Policy.Accounts[0]] }, Characters = f.Characters.Where(c => c.AccountKey == "A").ToArray(),
            Capabilities = [new() { RouletteId = 101, Supported = true, PartySize = 1, Damage = 1, ExecutionContext = "solo" }] };
        Assert.All(Plan(f).Entries, e => Assert.Single(e.Candidate.Members));
    }

    [Fact]
    public void RequiredWorkUsesWholePresetCostsThenOptionalWorkFillsRemainingMinutes()
    {
        var f = Fixture();
        f = f with { Policy = f.Policy with { Roulettes = [f.Policy.Roulettes[0], new()
            { RouletteId = 202, Allocation = DadRotationAllocation.RemainingBudget, InitialDuration = TimeSpan.FromSeconds(90) }] },
            Window = f.Window with { FinishUtc = Now.AddSeconds(400), Reserve = TimeSpan.FromSeconds(40), ExtraTransition = TimeSpan.FromSeconds(10) } };
        var plan = Plan(f);
        Assert.True(plan.Valid); Assert.Equal(3, plan.Entries.Count); Assert.Equal(1, plan.BudgetExcludedGroups);
        Assert.Equal(new uint[] { 101, 101, 202 }, plan.Entries.Select(e => e.Candidate.RouletteId));
        Assert.Equal(TimeSpan.FromSeconds(60), plan.UnusedBudget);
        Assert.Equal(Now.AddSeconds(300), plan.BudgetedFinishUtc);
    }

    [Fact]
    public void RequiredBudgetOverflowAdmitsNothing()
    {
        var f = Fixture();
        var plan = Plan(f with { Window = f.Window with { FinishUtc = Now.AddSeconds(179) } });
        Assert.False(plan.Valid); Assert.Empty(plan.Entries);
    }

    [Fact]
    public void OptionalBudgetNeverBypassesHigherPriorityGroupThatDoesNotFit()
    {
        var f = Fixture();
        f = f with { Policy = f.Policy with { Roulettes = [
            new() { RouletteId = 101, Allocation = DadRotationAllocation.RemainingBudget, InitialDuration = TimeSpan.FromSeconds(500) },
            new() { RouletteId = 202, Allocation = DadRotationAllocation.RemainingBudget, InitialDuration = TimeSpan.FromSeconds(20), Priority = 1 }] },
            Window = f.Window with { FinishUtc = Now.AddSeconds(400) } };
        var plan = Plan(f);
        Assert.True(plan.Valid); Assert.Empty(plan.Entries); Assert.Equal(4, plan.BudgetExcludedGroups);
    }

    [Fact]
    public void OptionalLowestGroupPriorityDoesNotChangeHighestPairing()
    {
        var f = Fixture();
        f = f with { Policy = f.Policy with { Roulettes = [f.Policy.Roulettes[0] with { PrioritizeLowestGroups = true }] } };
        var plan = Plan(f);
        Assert.Equal("A-low", plan.Entries[0].Candidate.Members[0].CharacterKey);
        Assert.Equal("B-low", plan.Entries[0].Candidate.Members[1].CharacterKey);
    }

    [Fact]
    public void NoUserTimingIsSeededAndUnsetDurationRejectsPlanning()
    {
        Assert.Null(new DadRotationRoulette().InitialDuration);
        Assert.Empty(new DadRotationRoulette().DataCenterDurations);
        var f = Fixture();
        Assert.False(Plan(f with { Policy = f.Policy with { Roulettes = [new() { RouletteId = 101 }] } }).Valid);
    }

    [Fact]
    public void PoliciesAndEvidenceRoundTripWithoutLosingPoolScope()
    {
        var f = Fixture();
        var policy = f.Policy with { Accounts = f.Policy.Accounts.Select(a => a with { Worlds = ["World-A"] }).ToArray() };
        var restored = JsonSerializer.Deserialize<DadRotationPolicy>(JsonSerializer.Serialize(policy))!;
        Assert.All(restored.Accounts, a => Assert.Contains("World-A", a.Worlds));
        Assert.True(Plan(f with { Policy = restored }).Valid);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 4)]
    public void PlannerUsesLearningOnlyWhenEnabledAndKeepsSeparateForecast(bool learned, int count)
    {
        var f = Fixture();
        f = f with { Policy = f.Policy with { Roulettes = [
            f.Policy.Roulettes[0] with { PaceMode = learned ? DadRotationPaceMode.Learned : DadRotationPaceMode.Fixed },
            new() { RouletteId = 202, Allocation = DadRotationAllocation.RemainingBudget, InitialDuration = TimeSpan.FromSeconds(90),
                PaceMode = learned ? DadRotationPaceMode.Learned : DadRotationPaceMode.Fixed }] },
            Window = f.Window with { FinishUtc = Now.AddSeconds(240) } };
        var samples = new uint[] { 101, 202 }.SelectMany(id => Enumerable.Range(0, 3).Select(i => new DadRotationTimingSample
        {
            ExecutionKey = $"execution-{id}-{i}", RouletteId = id, DataCenter = "Region-A", ExecutionContext = "normal-party",
            StartedUtc = Now.AddSeconds(-31), CompletedUtc = Now.AddSeconds(-1), Outcome = DadRotationOutcome.Completed,
        })).ToArray();
        var plan = Plan(f, samples);
        Assert.True(plan.Valid); Assert.Equal(count, plan.Entries.Count);
        Assert.All(plan.Entries, e => Assert.Equal(TimeSpan.FromSeconds(30), e.ForecastCost));
        Assert.All(plan.Entries, e => Assert.Equal(TimeSpan.FromSeconds(learned ? 30 : 90), e.BudgetCost));
    }

    [Fact]
    public void SeparateDataCentersNeverCrossPairAndRequireExactLocalHelpers()
    {
        var f = Fixture();
        var regionB = f.Characters.Select(c => c with { CharacterKey = c.CharacterKey + "-B", DataCenter = "Region-B" }).ToArray();
        f = f with { Characters = [.. f.Characters, .. regionB], Policy = f.Policy with
        {
            Accounts = f.Policy.Accounts.Select(a => a.Participation != DadRotationParticipation.FixedHelper ? a : a with
            {
                FixedCharacters = new Dictionary<string, string>(a.FixedCharacters) { ["Region-B"] = a.FixedCharacters["Region-A"] + "-B" },
            }).ToArray(),
        } };
        var plan = Plan(f);
        Assert.True(plan.Valid); Assert.Equal(4, plan.Entries.Count);
        Assert.All(plan.Entries, e => Assert.Single(e.Candidate.Members.Select(c => c.DataCenter).Distinct()));
    }

    [Fact]
    public void AllCompletedRotatorsProduceAnEmptyValidPlan()
    {
        var f = Fixture();
        f = f with { Characters = f.Characters.Select(c => c with { Level = 80 }).ToArray() };
        var plan = Plan(f);
        Assert.True(plan.Valid); Assert.Empty(plan.Entries); Assert.Equal(2, plan.OmittedGroups);
    }

    [Theory]
    [InlineData("expired-window")]
    [InlineData("reserve")]
    [InlineData("transition")]
    [InlineData("identity")]
    [InlineData("oversized-estimate")]
    public void InvalidBoundedPlanningInputsFailClosed(string kind)
    {
        var f = Fixture();
        f = kind switch
        {
            "expired-window" => f with { Window = f.Window with { FinishUtc = f.Window.StartUtc } },
            "reserve" => f with { Window = f.Window with { Reserve = TimeSpan.FromDays(2) } },
            "transition" => f with { Window = f.Window with { ExtraTransition = TimeSpan.FromSeconds(-1) } },
            "identity" => f with { Policy = f.Policy with { PolicyId = Guid.Empty } },
            _ => f with { Policy = f.Policy with { Roulettes = [f.Policy.Roulettes[0] with { InitialDuration = TimeSpan.FromDays(2) }] } },
        };
        Assert.False(Plan(f).Valid); Assert.Empty(Plan(f).Entries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LateIdleAdmissionCannotSpendTheEarlierConfiguredWindow(bool optional)
    {
        var f = Fixture();
        if (optional) f = f with { Policy = f.Policy with { Roulettes = [f.Policy.Roulettes[0] with
            { Allocation = DadRotationAllocation.RemainingBudget }] } };
        var late = f.Window.FinishUtc.AddSeconds(-30);
        Assert.Equal(DadRotationOccurrenceAction.Wait,
            DadRotationOccurrenceRules.Evaluate(f.Policy, "late-idle", f.Window, null, Now, false).Action);
        Assert.Equal(DadRotationOccurrenceAction.Prepare,
            DadRotationOccurrenceRules.Evaluate(f.Policy, "late-idle", f.Window, null, late, true).Action);
        var plan = DadRotationPlanner.Plan(f.Policy, f.Window, f.Characters, f.Capabilities, [], late, TimeSpan.FromHours(2));
        Assert.Empty(plan.Entries);
        Assert.Equal(optional, plan.Valid);
        if (optional)
        {
            Assert.Equal(2, plan.BudgetExcludedGroups);
            Assert.Equal(TimeSpan.FromSeconds(30), plan.UnusedBudget);
            Assert.Equal(late, plan.BudgetedFinishUtc);
            Assert.Equal(late, plan.ForecastFinishUtc);
        }
    }

    [Theory]
    [InlineData(-60)]
    [InlineData(0)]
    [InlineData(60)]
    [InlineData(1020)]
    public void FinishEstimatesUseLaterOfConfiguredStartAndPlanningTime(int elapsedSeconds)
    {
        var f = Fixture();
        var now = Now.AddSeconds(elapsedSeconds);
        f = f with { Characters = f.Characters.Select(c => c with { ObservedUtc = now }).ToArray() };
        var plan = DadRotationPlanner.Plan(f.Policy, f.Window, f.Characters, f.Capabilities, [], now, TimeSpan.FromHours(2));
        var effectiveStart = now > f.Window.StartUtc ? now : f.Window.StartUtc;
        Assert.True(plan.Valid, string.Join(";", plan.Errors)); Assert.Equal(2, plan.Entries.Count);
        Assert.Equal(effectiveStart.AddSeconds(180), plan.BudgetedFinishUtc);
        Assert.Equal(effectiveStart.AddSeconds(180), plan.ForecastFinishUtc);
        Assert.Equal(f.Window.FinishUtc - effectiveStart - TimeSpan.FromSeconds(180), plan.UnusedBudget);
    }

    [Fact]
    public void LateAdmissionPreservesReserveAndTransitionAllowance()
    {
        var f = Fixture();
        f = f with { Window = f.Window with { Reserve = TimeSpan.FromSeconds(100), ExtraTransition = TimeSpan.FromSeconds(10) } };
        var late = f.Window.FinishUtc.AddSeconds(-300);
        var plan = DadRotationPlanner.Plan(f.Policy, f.Window, f.Characters, f.Capabilities, [], late, TimeSpan.FromHours(2));
        Assert.True(plan.Valid); Assert.Equal(2, plan.Entries.Count); Assert.Equal(TimeSpan.Zero, plan.UnusedBudget);
        Assert.Equal(f.Window.FinishUtc - f.Window.Reserve, plan.BudgetedFinishUtc);
        Assert.Equal(plan.BudgetedFinishUtc, plan.ForecastFinishUtc);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(-30, 31)]
    public void ExpiredOrReservedRemainderCannotAdmitEvenAnEmptyPlan(int afterFinishSeconds, int reserveSeconds)
    {
        var f = Fixture();
        f = f with { Window = f.Window with { Reserve = TimeSpan.FromSeconds(reserveSeconds) },
            Characters = f.Characters.Select(c => c with { Level = 80 }).ToArray() };
        var plan = DadRotationPlanner.Plan(f.Policy, f.Window, f.Characters, f.Capabilities, [],
            f.Window.FinishUtc.AddSeconds(afterFinishSeconds), TimeSpan.FromHours(2));
        Assert.False(plan.Valid); Assert.Empty(plan.Entries);
        Assert.Null(plan.BudgetedFinishUtc); Assert.Null(plan.ForecastFinishUtc);
    }

    [Theory]
    [InlineData(-60, false)]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public void RewardSnapshotMustBeObservedWithinItsClaimedResetCycle(int secondsAfterReset, bool valid)
    {
        var f = Fixture();
        var observationTime = f.Window.RewardResetUtc.AddSeconds(secondsAfterReset);
        // The cycle label is current in every case; relabeling pre-reset evidence must not authorize work.
        f = f with { Characters = f.Characters.Select(c => c with { ObservedUtc = observationTime }).ToArray() };
        var restored = JsonSerializer.Deserialize<DadRotationCharacter[]>(JsonSerializer.Serialize(f.Characters))!;
        var plan = Plan(f with { Characters = restored });
        Assert.Equal(valid, plan.Valid);
        if (valid) Assert.Equal(2, plan.Entries.Count);
        else Assert.Empty(plan.Entries);
    }
}
