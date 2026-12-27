using System.Text.Json;
using dad.Models;
using dad.Services;
using Xunit;

namespace dad.Tests;

public sealed class DadRotationTimingAndOccurrenceTests
{
    private static readonly DateTimeOffset Now = new(2025, 2, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Id = Guid.Parse("22222222-2222-3333-4444-555555555555");
    private static DadRotationTimingSample Sample(string key, int seconds) => new()
    {
        ExecutionKey = key, RouletteId = 101, DataCenter = "Region-A", ExecutionContext = "normal-party",
        StartedUtc = Now.AddSeconds(-seconds - 1), CompletedUtc = Now.AddSeconds(-1), Outcome = DadRotationOutcome.Completed,
    };
    private static DadRotationRoulette Rule(bool learned) => new()
        { RouletteId = 101, InitialDuration = TimeSpan.FromSeconds(150), PaceMode = learned ? DadRotationPaceMode.Learned : DadRotationPaceMode.Fixed };

    [Theory]
    [InlineData(false, 150)]
    [InlineData(true, 100)]
    public void MeasuredForecastIsSeparateFromFixedAdmissionAndExcludesOutliers(bool learned, int admission)
    {
        var samples = new[] { Sample("one", 90), Sample("two", 100), Sample("three", 110), Sample("outlier", 900) };
        var result = DadRotationTimingLedger.Estimate(Rule(learned), "Region-A", "normal-party", samples, Now, new());
        Assert.Equal(TimeSpan.FromSeconds(admission), result.Admission);
        Assert.Equal(TimeSpan.FromSeconds(100), result.Forecast);
        Assert.Equal(3, result.SampleCount); Assert.Equal(learned, result.Learned);
    }

    [Fact]
    public void TimingEvidenceMustMatchRouletteRegionAndExecutionContextAndMinimumSampleCount()
    {
        var samples = new[] { Sample("one", 90), Sample("two", 100) with { DataCenter = "Region-B" },
            Sample("three", 110) with { ExecutionContext = "other" }, Sample("four", 120) with { RouletteId = 202 } };
        var result = DadRotationTimingLedger.Estimate(Rule(true), "Region-A", "normal-party", samples, Now, new());
        Assert.False(result.Learned); Assert.Equal(TimeSpan.FromSeconds(150), result.Forecast); Assert.Equal(1, result.SampleCount);
    }

    [Theory]
    [InlineData(DadRotationOutcome.Failed)]
    [InlineData(DadRotationOutcome.Cancelled)]
    [InlineData(DadRotationOutcome.Skipped)]
    public void UnsuccessfulRunsCannotReplaceSuccessfulTimingEvidence(DadRotationOutcome outcome)
    {
        var valid = Sample("same", 100);
        var ledger = DadRotationTimingLedger.Record([valid], valid with { Outcome = outcome }, Now, new());
        Assert.Single(ledger); Assert.Equal(valid, ledger[0]);
    }

    [Fact]
    public void LedgerDeduplicatesBoundsHistoryAndRejectsFutureExpiredAndUnboundedRuns()
    {
        var options = new DadRotationTimingOptions { MinimumSamples = 1, MaximumSamples = 2 };
        var ledger = DadRotationTimingLedger.Record([Sample("one", 90), Sample("two", 100), Sample("one", 90),
            Sample("old", 90) with { CompletedUtc = Now.AddDays(-9), StartedUtc = Now.AddDays(-9).AddSeconds(-90) },
            Sample("future", 90) with { CompletedUtc = Now.AddSeconds(1) },
            Sample("too-long", 90) with { StartedUtc = Now.AddDays(-2) }], Sample("three", 110), Now, options);
        Assert.Equal(2, ledger.Count); Assert.Equal(2, ledger.Select(s => s.ExecutionKey).Distinct().Count());
        Assert.DoesNotContain(ledger, s => s.ExecutionKey is "old" or "future" or "too-long");
        Assert.Equal(2, JsonSerializer.Deserialize<DadRotationTimingSample[]>(JsonSerializer.Serialize(ledger))!.Length);
    }

    [Fact]
    public void RegionalInitialEstimateOverridesGlobalUserValue()
    {
        var rule = Rule(false) with { DataCenterDurations = new Dictionary<string, TimeSpan> { ["Region-A"] = TimeSpan.FromSeconds(80) } };
        Assert.Equal(TimeSpan.FromSeconds(80), DadRotationTimingLedger.Estimate(rule, "Region-A", "normal-party", [], Now, new()).Admission);
        Assert.Throws<ArgumentException>(() => DadRotationTimingLedger.Estimate(rule, "Region-A", "normal-party", [], Now, new() { MinimumSamples = 0 }));
    }

    private static DadRotationWindow Window => new(Now.AddMinutes(-1), Now.AddHours(1), Now.AddHours(-2), TimeSpan.Zero, TimeSpan.Zero);
    private static DadRotationOccurrenceDecision Evaluate(DadRotationOccurrenceState? state, bool idle = true,
        DadRotationWindow? window = null, string key = "occurrence") => DadRotationOccurrenceRules.Evaluate(
            new() { PolicyId = Id, Enabled = true }, key, window ?? Window, state, Now, idle);

    [Theory]
    [InlineData(DadRotationCycleStatus.Started)]
    [InlineData(DadRotationCycleStatus.Completed)]
    public void ReloadAndRegeneratedPresetIdentitiesCannotReplayHandledRewardCycle(DadRotationCycleStatus status)
    {
        var state = new DadRotationOccurrenceState(Id, "old-generated-id", Window.RewardResetUtc, status);
        var restored = JsonSerializer.Deserialize<DadRotationOccurrenceState>(JsonSerializer.Serialize(state));
        Assert.Equal(DadRotationOccurrenceAction.AlreadyHandled, Evaluate(restored, key: "new-generated-id").Action);
    }

    [Fact]
    public void PreparedOccurrenceIsReusedOnlyWithSameIdentityAndSafeIdle()
    {
        var state = new DadRotationOccurrenceState(Id, "occurrence", Window.RewardResetUtc, DadRotationCycleStatus.Prepared);
        Assert.Equal(DadRotationOccurrenceAction.ReusePrepared, Evaluate(state).Action);
        Assert.Equal(DadRotationOccurrenceAction.Wait, Evaluate(state, idle: false).Action);
        Assert.Equal(DadRotationOccurrenceAction.Blocked, Evaluate(state, key: "changed").Action);
    }

    [Theory]
    [InlineData(DadRotationCycleStatus.Prepared)]
    [InlineData(DadRotationCycleStatus.Started)]
    public void NewResetDoesNotOverlapAnUnsettledPreviousOccurrence(DadRotationCycleStatus status)
        => Assert.Equal(DadRotationOccurrenceAction.Blocked,
            Evaluate(new(Id, "previous", Window.RewardResetUtc.AddDays(-1), status)).Action);

    [Fact]
    public void ActualNewResetPreparesOnceAndNewlyPersistedPreparationIsReused()
    {
        Assert.Equal(DadRotationOccurrenceAction.Prepare,
            Evaluate(new(Id, "previous", Window.RewardResetUtc.AddDays(-1), DadRotationCycleStatus.Completed)).Action);
        Assert.Equal(DadRotationOccurrenceAction.Prepare, Evaluate(null).Action);
        Assert.Equal(DadRotationOccurrenceAction.ReusePrepared,
            Evaluate(new(Id, "occurrence", Window.RewardResetUtc, DadRotationCycleStatus.Prepared)).Action);
    }

    [Fact]
    public void DisabledNotDueBusyExpiredForeignAndBackwardBoundariesDoNotStart()
    {
        Assert.Equal(DadRotationOccurrenceAction.Wait, DadRotationOccurrenceRules.Evaluate(new() { PolicyId = Id }, "key", Window, null, Now, true).Action);
        Assert.Equal(DadRotationOccurrenceAction.Wait, Evaluate(null, window: Window with { StartUtc = Now.AddSeconds(1) }).Action);
        Assert.Equal(DadRotationOccurrenceAction.Wait, Evaluate(null, idle: false).Action);
        Assert.Equal(DadRotationOccurrenceAction.Blocked, Evaluate(null, window: Window with { FinishUtc = Now }).Action);
        Assert.Equal(DadRotationOccurrenceAction.Blocked, Evaluate(new(Guid.NewGuid(), "key", Window.RewardResetUtc, DadRotationCycleStatus.Completed)).Action);
        Assert.Equal(DadRotationOccurrenceAction.Blocked, Evaluate(new(Id, "key", Window.RewardResetUtc.AddDays(1), DadRotationCycleStatus.Completed)).Action);
        Assert.Equal(DadRotationOccurrenceAction.Blocked, Evaluate(new(Id, "key", Window.RewardResetUtc, (DadRotationCycleStatus)99)).Action);
    }

    [Fact]
    public void LocalStartHandlesDstGapAndRepeatedTimeDeterministically()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        Assert.Equal(new DateTimeOffset(2025, 3, 30, 1, 0, 0, TimeSpan.Zero),
            DadRotationOccurrenceRules.ResolveLocalStart(new(2025, 3, 30), new(2, 30), zone));
        Assert.Equal(new DateTimeOffset(2025, 10, 26, 0, 30, 0, TimeSpan.Zero),
            DadRotationOccurrenceRules.ResolveLocalStart(new(2025, 10, 26), new(2, 30), zone));
    }
}
