using dad.Models;

namespace dad.Services;

public static class DadRotationTimingLedger
{
    public static IReadOnlyList<DadRotationTimingSample> Record(
        IEnumerable<DadRotationTimingSample> existing, DadRotationTimingSample sample,
        DateTimeOffset now, DadRotationTimingOptions options)
    {
        Validate(options);
        // A later failure must not overwrite previously proven successful execution.
        var eligible = existing.Where(s => Eligible(s, now, options)).ToList();
        if (Eligible(sample, now, options))
        {
            eligible.RemoveAll(s => s.ExecutionKey == sample.ExecutionKey);
            eligible.Add(sample);
        }
        return eligible.GroupBy(s => s.ExecutionKey, StringComparer.Ordinal)
            .Select(g => g.OrderByDescending(s => s.CompletedUtc).First())
            .OrderBy(s => s.CompletedUtc).ThenBy(s => s.ExecutionKey, StringComparer.Ordinal)
            .TakeLast(options.MaximumSamples).ToArray();
    }

    public static DadRotationEstimate Estimate(DadRotationRoulette rule, string dataCenter, string context,
        IEnumerable<DadRotationTimingSample> samples, DateTimeOffset now, DadRotationTimingOptions options)
    {
        Validate(options);
        var initial = rule.DataCenterDurations.TryGetValue(dataCenter, out var regional) ? regional : rule.InitialDuration;
        if (initial is not { Ticks: > 0 }) throw new ArgumentException("A positive user-supplied duration is required.");
        var durations = samples.Where(s => Eligible(s, now, options) && s.RouletteId == rule.RouletteId &&
                s.DataCenter == dataCenter && s.ExecutionContext == context)
            .GroupBy(s => s.ExecutionKey, StringComparer.Ordinal)
            .Select(g => g.OrderByDescending(s => s.CompletedUtc).First())
            .OrderBy(s => s.CompletedUtc).TakeLast(options.MaximumSamples)
            .Select(s => (decimal)(s.CompletedUtc - s.StartedUtc).Ticks).Order().ToArray();
        if (durations.Length == 0) return new(initial.Value, initial.Value, 0, false);
        var median = (durations[(durations.Length - 1) / 2] + durations[durations.Length / 2]) / 2;
        var eligible = durations.Where(n => n <= median * options.UpperOutlierFactor).ToArray();
        if (eligible.Length < options.MinimumSamples) return new(initial.Value, initial.Value, eligible.Length, false);
        var measured = TimeSpan.FromTicks((long)decimal.Round(eligible.Average(), 0));
        var learned = rule.PaceMode == DadRotationPaceMode.Learned;
        return new(learned ? measured : initial.Value, measured, eligible.Length, learned);
    }

    private static bool Eligible(DadRotationTimingSample s, DateTimeOffset now, DadRotationTimingOptions o)
        => !string.IsNullOrWhiteSpace(s.ExecutionKey) && s.RouletteId > 0 && !string.IsNullOrWhiteSpace(s.DataCenter) &&
           !string.IsNullOrWhiteSpace(s.ExecutionContext) && s.Outcome == DadRotationOutcome.Completed &&
           s.StartedUtc < s.CompletedUtc && s.CompletedUtc - s.StartedUtc <= o.Retention &&
           s.CompletedUtc - s.StartedUtc <= TimeSpan.FromDays(1) &&
           s.CompletedUtc <= now && now - s.CompletedUtc <= o.Retention;

    private static void Validate(DadRotationTimingOptions o)
    {
        if (o.MinimumSamples < 1 || o.MaximumSamples < o.MinimumSamples || o.MaximumSamples > 10000 ||
            o.Retention <= TimeSpan.Zero || o.Retention > TimeSpan.FromDays(366) ||
            o.UpperOutlierFactor < 1 || o.UpperOutlierFactor > 100)
            throw new ArgumentException("Invalid bounded timing options.");
    }
}
