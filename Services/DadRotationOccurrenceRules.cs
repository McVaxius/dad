using dad.Models;

namespace dad.Services;

public static class DadRotationOccurrenceRules
{
    public static DadRotationOccurrenceDecision Evaluate(DadRotationPolicy policy, string occurrenceKey,
        DadRotationWindow window, DadRotationOccurrenceState? state, DateTimeOffset now, bool safelyIdle)
    {
        if (!policy.Enabled || now < window.StartUtc) return new(DadRotationOccurrenceAction.Wait, "Not due or not enabled.");
        if (policy.PolicyId == Guid.Empty || string.IsNullOrWhiteSpace(occurrenceKey) ||
            window.RewardResetUtc > window.StartUtc || window.FinishUtc <= window.StartUtc ||
            now >= window.FinishUtc || state != null && (state.PolicyId != policy.PolicyId || !Enum.IsDefined(state.Status)))
            return new(DadRotationOccurrenceAction.Blocked, "Invalid or expired occurrence boundary.");
        if (state != null)
        {
            if (state.RewardResetUtc > window.RewardResetUtc)
                return new(DadRotationOccurrenceAction.Blocked, "The reward-reset clock moved backwards.");
            if (state.RewardResetUtc == window.RewardResetUtc)
            {
                if (state.Status is DadRotationCycleStatus.Started or DadRotationCycleStatus.Completed)
                    return new(DadRotationOccurrenceAction.AlreadyHandled, "This reward cycle was already started or completed.");
                if (state.OccurrenceKey != occurrenceKey)
                    return new(DadRotationOccurrenceAction.Blocked, "Do not replace an already prepared occurrence because its identity changed.");
                return safelyIdle ? new(DadRotationOccurrenceAction.ReusePrepared, "Reuse the durable prepared plan.")
                    : new(DadRotationOccurrenceAction.Wait, "Waiting for owned cleanup and idle workers.");
            }
            if (state.Status != DadRotationCycleStatus.Completed)
                return new(DadRotationOccurrenceAction.Blocked, "The previous occurrence is not settled.");
        }
        return safelyIdle ? new(DadRotationOccurrenceAction.Prepare, "Prepare once for the new reward-reset cycle.")
            : new(DadRotationOccurrenceAction.Wait, "Waiting for owned cleanup and idle workers.");
    }

    public static DateTimeOffset ResolveLocalStart(DateOnly date, TimeOnly time, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        // Resolve an invalid DST wall-clock start to the next valid minute.
        for (var i = 0; zone.IsInvalidTime(local); i++)
        {
            if (i >= 1440) throw new ArgumentException("No valid local start was found within one day.");
            local = local.AddMinutes(1);
        }
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
