using System.Security.Cryptography;
using System.Text;
using dad.Models;

namespace dad.Services;

/// <summary>Pure planning only: never starts work, edits configuration or modifies its inputs.</summary>
public static class DadRotationPlanner
{
    public static DadRotationPlan Plan(DadRotationPolicy policy, DadRotationWindow window,
        IReadOnlyList<DadRotationCharacter> characters, IReadOnlyList<DadRotationCapability> capabilities,
        IReadOnlyList<DadRotationTimingSample> timings, DateTimeOffset now,
        TimeSpan maximumEvidenceAge, DadRotationTimingOptions? timingOptions = null)
    {
        var errors = new List<string>();
        var entries = new List<DadRotationPlanEntry>();
        var omitted = 0;
        var excluded = 0;
        // Waiting for idle workers must not leave the original, larger budget available.
        var admissionStart = now > window.StartUtc ? now : window.StartUtc;
        DadRotationPlan Result(TimeSpan unused = default) => new()
        {
            PolicyId = policy.PolicyId, RewardResetUtc = window.RewardResetUtc,
            Errors = errors.Distinct(StringComparer.Ordinal).ToArray(),
            Entries = errors.Count == 0 ? entries.ToArray() : [],
            OmittedGroups = omitted, BudgetExcludedGroups = excluded, UnusedBudget = unused,
            BudgetedFinishUtc = errors.Count == 0 ? admissionStart + Sum(entries.Select(e => e.BudgetCost)) : null,
            ForecastFinishUtc = errors.Count == 0 ? admissionStart + Sum(entries.Select(e => e.ForecastCost)) : null,
        };

        if (policy.PolicyId == Guid.Empty || policy.Accounts.Count is < 1 or > 24 ||
            policy.Roulettes.Count is < 1 or > 64 || characters.Count > 10000 || capabilities.Count > 256 || timings.Count > 10000)
            errors.Add("Missing identity or invalid bounded policy/snapshot size.");
        if (maximumEvidenceAge <= TimeSpan.Zero || maximumEvidenceAge > TimeSpan.FromDays(7) ||
            window.FinishUtc <= admissionStart || window.FinishUtc - window.StartUtc > TimeSpan.FromDays(7) ||
            window.RewardResetUtc > window.StartUtc || window.RewardResetUtc > now ||
            window.Reserve < TimeSpan.Zero || window.ExtraTransition < TimeSpan.Zero ||
            window.Reserve > window.FinishUtc - admissionStart || window.ExtraTransition > TimeSpan.FromDays(1))
            errors.Add("Invalid resolved window, reward cycle, reserve, transition or evidence freshness.");
        if (policy.Accounts.Any(a => string.IsNullOrWhiteSpace(a.AccountKey) || !Enum.IsDefined(a.Participation)) ||
            policy.Accounts.Select(a => a.AccountKey).Distinct(StringComparer.Ordinal).Count() != policy.Accounts.Count)
            errors.Add("Each account must have one unique, explicit participation assignment.");
        var rotators = policy.Accounts.Where(a => a.Participation == DadRotationParticipation.RotatingPool).ToArray();
        var helpers = policy.Accounts.Where(a => a.Participation == DadRotationParticipation.FixedHelper).ToArray();
        if (rotators.Length == 0) errors.Add("At least one rotating account is required.");
        if (rotators.Concat(helpers).Any(a => a.JobId == 0 || a.TargetLevel is < 1 or > 1000) ||
            helpers.Any(a => a.TargetLevel != null))
            errors.Add("Participating accounts need an intended job; only rotators may define a level goal.");
        if (policy.Roulettes.Any(r => r.RouletteId == 0 || !Enum.IsDefined(r.Allocation) ||
                !Enum.IsDefined(r.PaceMode) || r.Priority < 0 || r.InitialDuration is not { Ticks: > 0 } ||
                r.InitialDuration > TimeSpan.FromDays(1) || r.DataCenterDurations.Any(p =>
                    string.IsNullOrWhiteSpace(p.Key) || p.Value <= TimeSpan.Zero || p.Value > TimeSpan.FromDays(1))) ||
            policy.Roulettes.Select(r => r.RouletteId).Distinct().Count() != policy.Roulettes.Count)
            errors.Add("Roulettes need unique IDs, valid priority/mode and positive user-supplied duration estimates.");
        if (characters.Where(c => rotators.Concat(helpers).Any(a => a.AccountKey == c.AccountKey))
            .GroupBy(c => (c.AccountKey, c.CharacterKey, c.JobId)).Any(g => g.Count() != 1))
            errors.Add("Ambiguous account/character/job observations.");
        if (errors.Count != 0) return Result();

        var blocks = new List<(DadRotationRoulette Rule, DadRotationCapability Capability, List<DadRotationCandidate> Groups)>();
        foreach (var rule in policy.Roulettes.OrderBy(r => r.Allocation).ThenBy(r => r.Priority).ThenBy(r => r.RouletteId))
        {
            var matches = capabilities.Where(c => c.RouletteId == rule.RouletteId).ToArray();
            if (matches.Length != 1 || !matches[0].Supported)
            {
                errors.Add($"Roulette {rule.RouletteId} has no unique supported queue capability.");
                continue;
            }
            var capability = matches[0];
            if (capability.PartySize is < 1 or > 24 || capability.Tanks < 0 || capability.Healers < 0 ||
                capability.Damage < 0 || capability.Tanks + capability.Healers + capability.Damage != capability.PartySize ||
                rotators.Length > capability.PartySize || string.IsNullOrWhiteSpace(capability.ExecutionContext))
            {
                errors.Add($"Roulette {rule.RouletteId} has invalid content-derived party requirements.");
                continue;
            }
            var pools = rotators.Select(a => characters.Where(c => c.AccountKey == a.AccountKey &&
                c.JobId == a.JobId && InScope(a, c) && c.EligibleRoulettes.Contains(rule.RouletteId)).ToArray()).ToArray();
            if (pools.Any(p => p.Length == 0))
            {
                errors.Add($"Roulette {rule.RouletteId}: a rotating pool has no proven eligible character.");
                continue;
            }
            if (pools.SelectMany(p => p).Any(c => !Fresh(c, window, now, maximumEvidenceAge)))
            {
                errors.Add($"Roulette {rule.RouletteId}: missing, stale or wrong-cycle character evidence.");
                continue;
            }
            var groups = new List<DadRotationCandidate>();
            foreach (var dc in pools.SelectMany(p => p).Select(c => c.DataCenter).Distinct().Order(StringComparer.Ordinal))
            {
                var compatible = pools.Select(p => p.Where(c => c.DataCenter == dc).ToArray()).ToArray();
                if (compatible.Any(p => p.Length == 0))
                {
                    errors.Add($"Roulette {rule.RouletteId} / {dc}: every rotating account needs a compatible character.");
                    continue;
                }
                if (compatible.Where((p, i) => p.Any(c => BelowGoal(rotators[i], c) &&
                        Reward(c, rule.RouletteId) == DadRotationReward.Unknown)).Any())
                {
                    errors.Add($"Roulette {rule.RouletteId} / {dc}: daily reward evidence is unknown.");
                    continue;
                }
                var active = compatible.Select((p, i) => Sort(p.Where(c => BelowGoal(rotators[i], c) &&
                    Reward(c, rule.RouletteId) == DadRotationReward.Available), policy.PairLowestFirst).ToArray()).ToArray();
                var complete = compatible.Select((p, i) => p.Count(c => !BelowGoal(rotators[i], c))).ToArray();
                omitted += complete.Min();
                var count = active.Max(p => p.Length);
                for (var index = 0; index < count; index++)
                {
                    var members = new List<DadRotationCharacter>();
                    for (var i = 0; i < active.Length; i++)
                    {
                        var selected = index < active[i].Length ? active[i][index] : policy.AllowPartnerReuse
                            ? Sort(compatible[i].Where(c => !BelowGoal(rotators[i], c) ||
                                Reward(c, rule.RouletteId) == DadRotationReward.Received), false).FirstOrDefault() ?? active[i].FirstOrDefault()
                            : null;
                        if (selected == null)
                        {
                            errors.Add($"Roulette {rule.RouletteId} / {dc}: unmatched rotator; partner reuse is unavailable.");
                            break;
                        }
                        members.Add(selected);
                    }
                    if (members.Count != rotators.Length) break;
                    var requirements = new[] { capability.Tanks, capability.Healers, capability.Damage };
                    foreach (var c in members) requirements[(int)c.Role]--;
                    if (requirements.Any(n => n < 0))
                    {
                        errors.Add($"Roulette {rule.RouletteId} / {dc}: rotating jobs do not match content roles.");
                        break;
                    }
                    foreach (var helper in helpers)
                    {
                        if (!helper.FixedCharacters.TryGetValue(dc, out var key)) continue;
                        var character = characters.SingleOrDefault(c => c.AccountKey == helper.AccountKey &&
                            c.CharacterKey == key && c.JobId == helper.JobId && c.DataCenter == dc);
                        if (character == null || !Fresh(character, window, now, maximumEvidenceAge) ||
                            !character.EligibleRoulettes.Contains(rule.RouletteId)) continue;
                        var role = (int)character.Role;
                        if (requirements[role] <= 0) continue;
                        requirements[role]--;
                        members.Add(character);
                    }
                    if (requirements.Any(n => n != 0) || members.Count != capability.PartySize)
                    {
                        errors.Add($"Roulette {rule.RouletteId} / {dc}: exact fixed helpers cannot fill the required party roles.");
                        break;
                    }
                    groups.Add(new(CandidateId(policy.PolicyId, rule.RouletteId, dc, members), rule.RouletteId, dc, members.ToArray()));
                    if (groups.Count > 10000) { errors.Add("Generated candidate limit exceeded."); break; }
                }
            }
            if (rule.PrioritizeLowestGroups)
                groups = groups.OrderBy(g => g.Members.Take(rotators.Length).Max(c => c.Level))
                    .ThenBy(g => g.Members.Take(rotators.Length).Sum(c => c.ExperienceProgress))
                    .ThenBy(g => g.CandidateId, StringComparer.Ordinal).ToList();
            blocks.Add((rule, capability, groups));
            if (blocks.Sum(b => b.Groups.Count) > 10000) { errors.Add("Generated plan limit exceeded."); break; }
        }
        if (errors.Count != 0) return Result();

        var remaining = window.FinishUtc - admissionStart - window.Reserve;
        var optionalFull = false;
        try
        {
            foreach (var block in blocks)
            foreach (var group in block.Groups)
            {
                var estimate = DadRotationTimingLedger.Estimate(block.Rule, group.DataCenter,
                    block.Capability.ExecutionContext, timings, now, timingOptions ?? new());
                var cost = estimate.Admission + window.ExtraTransition;
                if (cost > remaining || optionalFull && block.Rule.Allocation == DadRotationAllocation.RemainingBudget)
                {
                    if (block.Rule.Allocation == DadRotationAllocation.RequiredFirst)
                    {
                        errors.Add("Required dailies exceed the resolved time budget; no partial required plan is admitted.");
                        return Result();
                    }
                    optionalFull = true; // Strict priority: never bypass a candidate that does not fit.
                    excluded++;
                    continue;
                }
                entries.Add(new(group, block.Rule.Allocation, estimate, cost, estimate.Forecast + window.ExtraTransition));
                remaining -= cost;
            }
            return Result(remaining);
        }
        catch (ArgumentException exception)
        {
            errors.Add(exception.Message);
            return Result();
        }
    }

    private static TimeSpan Sum(IEnumerable<TimeSpan> values) => TimeSpan.FromTicks(values.Sum(v => v.Ticks));
    private static bool InScope(DadRotationAccount a, DadRotationCharacter c)
        => (a.CharacterKeys.Count == 0 || a.CharacterKeys.Contains(c.CharacterKey)) &&
           (a.DataCenters.Count == 0 || a.DataCenters.Contains(c.DataCenter)) &&
           (a.Worlds.Count == 0 || a.Worlds.Contains(c.World));
    private static bool BelowGoal(DadRotationAccount a, DadRotationCharacter c) => a.TargetLevel == null || c.Level < a.TargetLevel;
    private static DadRotationReward Reward(DadRotationCharacter c, uint roulette)
        => c.Rewards.TryGetValue(roulette, out var result) && Enum.IsDefined(result) ? result : DadRotationReward.Unknown;
    private static bool Fresh(DadRotationCharacter c, DadRotationWindow w, DateTimeOffset now, TimeSpan age)
        => c.JobId > 0 && c.Level > 0 && c.ExperienceProgress is >= 0 and < 1 && Enum.IsDefined(c.Role) &&
           !string.IsNullOrWhiteSpace(c.CharacterKey) && !string.IsNullOrWhiteSpace(c.DataCenter) &&
           !string.IsNullOrWhiteSpace(c.World) && c.ObservedUtc <= now && now - c.ObservedUtc <= age &&
           c.RewardResetUtc == w.RewardResetUtc && c.ObservedUtc >= c.RewardResetUtc;
    private static IOrderedEnumerable<DadRotationCharacter> Sort(IEnumerable<DadRotationCharacter> rows, bool ascending)
        => (ascending ? rows.OrderBy(c => c.Level).ThenBy(c => c.ExperienceProgress)
            : rows.OrderByDescending(c => c.Level).ThenByDescending(c => c.ExperienceProgress))
            .ThenBy(c => c.CharacterKey, StringComparer.Ordinal);
    private static string CandidateId(Guid policyId, uint roulette, string dc, IEnumerable<DadRotationCharacter> members)
    {
        var parts = new[] { policyId.ToString("N"), roulette.ToString(System.Globalization.CultureInfo.InvariantCulture), dc }
            .Concat(members.SelectMany(c => new[] { c.AccountKey, c.CharacterKey, c.JobId.ToString(System.Globalization.CultureInfo.InvariantCulture) }));
        var canonical = string.Concat(parts.Select(p => $"{p.Length}:{p}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant()[..32];
    }
}
