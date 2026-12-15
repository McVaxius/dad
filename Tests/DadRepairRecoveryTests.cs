using dad.Models;
using Xunit;

namespace dad.Tests;

public sealed class DadRepairRecoveryTests
{
    private static readonly DateTime Now = new(2026, 10, 29, 13, 0, 0, DateTimeKind.Utc);
    private static readonly DadPreDutyRepairPolicy Policy = new()
        { Enabled = true, ThresholdPercent = 35, Mode = DadPreDutyRepairMode.NpcWithInnFallback };
    private static readonly DadAdsRepairObservation Running = DadAdsRepairObservation.Running(true, "NPC repair", "npc");
    private static DadAdsRepairObservation Failure(int seconds = 10) => DadAdsRepairObservation.Idle("Unowned NPC UI appeared during repair") with
        { LastFailure = "Unowned NPC UI appeared during repair", CompletedAtUtc = Now.AddSeconds(seconds) };
    private static DadPreDutyRepairDecision Tick(DadPreDutyRepairGate gate, int seconds, DadAdsRepairObservation ads,
        int durability = 30)
        => gate.Evaluate(Policy, DadModuleId.DutySupport, new(), DadEquippedDurabilityObservation.ReadableAt(durability),
            ads, Now.AddSeconds(seconds));

    private static DadPreDutyRepairGate Started()
    {
        var gate = new DadPreDutyRepairGate();
        Assert.Equal(DadPreDutyRepairAction.InvokeAds, Tick(gate, 0, DadAdsRepairObservation.Idle()).Action);
        gate.RecordInvocationResult(new(DadAdsRepairInvocationOutcome.Accepted, "accepted"), Now);
        Tick(gate, 1, Running);
        return gate;
    }

    [Fact]
    public void ExplicitOwnedFailureImmediatelyRequestsAnAdsRetry()
    {
        var gate = new DadPreDutyRepairGate();
        Assert.Equal(DadPreDutyRepairAction.InvokeAds, Tick(gate, 0, DadAdsRepairObservation.Idle()).Action);
        gate.RecordInvocationResult(new(DadAdsRepairInvocationOutcome.Accepted, "accepted"), Now);
        Tick(gate, 1, Running);
        var decision = Tick(gate, 10, Failure());
        Assert.Equal(DadPreDutyRepairAction.InvokeAds, decision.Action);
        Assert.Contains("Unowned NPC UI", decision.Summary);
        Assert.Contains("recovery", decision.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SecondAcceptedAttemptDoesNotReplayAgainAfterFailure()
    {
        var gate = Started();
        Assert.Equal(DadPreDutyRepairAction.InvokeAds, Tick(gate, 10, Failure()).Action);
        gate.RecordInvocationResult(new(DadAdsRepairInvocationOutcome.Accepted, "accepted retry"), Now.AddSeconds(10));
        Assert.Equal(DadPreDutyRepairAction.Wait, Tick(gate, 17, Running).Action);
        var rejected = Tick(gate, 20, Failure(20));
        Assert.Equal(DadPreDutyRepairAction.Reject, rejected.Action);
        Assert.Contains("failed again", rejected.Summary);
        Assert.Contains("Unowned NPC UI", rejected.Summary);
        Assert.Equal(DadPreDutyRepairAction.Reject, Tick(gate, 21, Failure(20)).Action);
        Assert.Equal(2, gate.InvocationCount);
    }

    [Theory]
    [InlineData("old")]
    [InlineData("future")]
    [InlineData("missing")]
    [InlineData("success")]
    [InlineData("contradictory-status")]
    [InlineData("no-running-proof")]
    [InlineData("foreign-utility")]
    public void AmbiguousOrStaleTerminalMetadataCannotAuthorizeReplay(string scenario)
    {
        var gate = Started();
        if (scenario == "no-running-proof")
        {
            gate = new(); Tick(gate, 0, DadAdsRepairObservation.Idle());
            gate.RecordInvocationResult(new(DadAdsRepairInvocationOutcome.Accepted, "accepted"), Now);
        }
        if (scenario == "foreign-utility") Tick(gate, 2, DadAdsRepairObservation.Running(false, "extract materia", ""));
        var failure = scenario switch
        {
            "old" => Failure(-10), "future" => Failure(90), "missing" => Failure() with { CompletedAtUtc = null },
            "success" => Failure() with { LastSuccess = "a different task succeeded" },
            "contradictory-status" => Failure() with { Summary = "Idle" }, _ => Failure(),
        };
        for (var second = 10; second < 25; second++)
            Assert.Equal(DadPreDutyRepairAction.Wait, Tick(gate, second, failure).Action);
        Assert.Equal(1, gate.InvocationCount);
    }

    [Fact]
    public void HealthyGearContinuesWithoutAnotherAdsRequest()
    {
        var gate = Started();
        Assert.Equal(DadPreDutyRepairAction.Ready, Tick(gate, 10, Failure(), durability: 100).Action);
        Assert.Equal(1, gate.InvocationCount);
    }

    [Theory]
    [InlineData(DadAdsRepairInvocationOutcome.ExplicitFalse)]
    [InlineData(DadAdsRepairInvocationOutcome.Uncertain)]
    public void DeclinedOrUncertainRecoveryInvocationIsNotRetriedAgain(DadAdsRepairInvocationOutcome result)
    {
        var gate = Started();
        Assert.Equal(DadPreDutyRepairAction.InvokeAds, Tick(gate, 10, Failure()).Action);
        gate.RecordInvocationResult(new(result, "recovery result"), Now.AddSeconds(16));
        Assert.Equal(DadPreDutyRepairAction.Reject, Tick(gate, 17, Failure()).Action);
        Assert.Equal(2, gate.InvocationCount);
    }

    [Fact]
    public void RetryDoesNotRefreshOriginalOverallDeadline()
    {
        var gate = Started();
        Assert.Equal(DadPreDutyRepairAction.InvokeAds, Tick(gate, 1190, Failure(1190)).Action);
        gate.RecordInvocationResult(new(DadAdsRepairInvocationOutcome.Accepted, "retry"), Now.AddSeconds(1190));
        var rejected = Tick(gate, 1200, Running);
        Assert.Equal(DadPreDutyRepairAction.Reject, rejected.Action);
        Assert.Contains("1200-second", rejected.Summary);
        Assert.Contains("Unowned NPC UI", rejected.Summary);
    }

    [Theory]
    [InlineData(DadPreDutyRepairMode.NpcThenInn, "npc-yes-inn-uldah", false)]
    [InlineData(DadPreDutyRepairMode.NpcThenInn, "npc-yes-inn", false)]
    [InlineData(DadPreDutyRepairMode.NpcThenInn, "npc-yes-inn-limsa", true)]
    [InlineData(DadPreDutyRepairMode.NpcWithInnFallback, "npc", true)]
    public void RecoveryRequiresTheExactRequestedRoute(DadPreDutyRepairMode mode, string observedMode, bool recover)
    {
        var policy = new DadPreDutyRepairPolicy
        {
            Enabled = true, ThresholdPercent = 35, Mode = mode, InnDestination = DadRepairInnDestination.Limsa,
        };
        var gate = new DadPreDutyRepairGate();
        DadPreDutyRepairDecision Observe(int seconds, DadAdsRepairObservation ads)
            => gate.Evaluate(policy, DadModuleId.DutySupport, new(),
                DadEquippedDurabilityObservation.ReadableAt(30), ads, Now.AddSeconds(seconds));
        Assert.Equal(DadPreDutyRepairAction.InvokeAds, Observe(0, DadAdsRepairObservation.Idle()).Action);
        gate.RecordInvocationResult(new(DadAdsRepairInvocationOutcome.Accepted, "accepted"), Now);
        Observe(1, DadAdsRepairObservation.Running(true, "NPC repair", observedMode));
        var recoveryRequested = Observe(10, Failure()).Action == DadPreDutyRepairAction.InvokeAds;
        Assert.Equal(recover, recoveryRequested);
        Assert.Equal(1, gate.InvocationCount);
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(10, true)]
    [InlineData(11, true)]
    public void FailureCompletionCannotPredateTheLatestRunningObservation(int completedSeconds, bool recover)
    {
        var gate = Started();
        Tick(gate, 10, Running);
        var recoveryRequested = Tick(gate, 11, Failure(completedSeconds)).Action == DadPreDutyRepairAction.InvokeAds;
        Assert.Equal(recover, recoveryRequested);
        Assert.Equal(1, gate.InvocationCount);
    }

    [Fact]
    public void StatusParserPreservesTerminalProofButNeverInventsMissingFields()
    {
        var parsed = DadAdsRepairStatusRules.Parse("""
            {"utilityRunning":false,"utilityStatus":"NPC failed","utilityLastFailure":"NPC failed",
             "utilityLastSuccess":"","utilityCompletedAtUtc":"2026-10-29T13:00:10Z"}
            """);
        Assert.Equal("NPC failed", parsed.LastFailure);
        Assert.Equal(Now.AddSeconds(10), parsed.CompletedAtUtc);
        var legacy = DadAdsRepairStatusRules.Parse("{\"utilityRunning\":false}");
        Assert.True(legacy.Readable);
        Assert.Null(legacy.CompletedAtUtc);
        Assert.Empty(legacy.LastFailure);
        Assert.False(DadAdsRepairStatusRules.Parse("[]").Readable);
        Assert.False(DadAdsRepairStatusRules.Parse("{bad").Readable);
        Assert.Null(DadAdsRepairStatusRules.Parse("{\"utilityRunning\":false,\"utilityCompletedAtUtc\":\"invalid\"}").CompletedAtUtc);
    }
}
