namespace dad.Models;

public enum DadRotationParticipation { NotUsed, RotatingPool, FixedHelper }
public enum DadRotationAllocation { RequiredFirst, RemainingBudget }
public enum DadRotationPaceMode { Fixed, Learned }
public enum DadRotationReward { Unknown, Available, Received }
public enum DadRotationRole { Tank, Healer, Damage }
public enum DadRotationOutcome { Completed, Skipped, Failed, Cancelled }
public enum DadRotationCycleStatus { Prepared, Started, Completed }
public enum DadRotationOccurrenceAction { Wait, Prepare, ReusePrepared, AlreadyHandled, Blocked }

/// <summary>Backend-only policy. No runtime or UI enables it implicitly.</summary>
public sealed record DadRotationPolicy
{
    public Guid PolicyId { get; init; }
    public bool Enabled { get; init; }
    public bool PairLowestFirst { get; init; }
    public bool AllowPartnerReuse { get; init; }
    public IReadOnlyList<DadRotationAccount> Accounts { get; init; } = [];
    public IReadOnlyList<DadRotationRoulette> Roulettes { get; init; } = [];
}

public sealed record DadRotationAccount
{
    public string AccountKey { get; init; } = string.Empty;
    public DadRotationParticipation Participation { get; init; }
    public uint JobId { get; init; }
    public int? TargetLevel { get; init; }
    public HashSet<string> CharacterKeys { get; init; } = [];
    public HashSet<string> DataCenters { get; init; } = [];
    public HashSet<string> Worlds { get; init; } = [];
    public IReadOnlyDictionary<string, string> FixedCharacters { get; init; } = new Dictionary<string, string>();
}

public sealed record DadRotationRoulette
{
    public uint RouletteId { get; init; }
    public int Priority { get; init; }
    public DadRotationAllocation Allocation { get; init; }
    public DadRotationPaceMode PaceMode { get; init; }
    public bool PrioritizeLowestGroups { get; init; }
    public TimeSpan? InitialDuration { get; init; }
    public IReadOnlyDictionary<string, TimeSpan> DataCenterDurations { get; init; } = new Dictionary<string, TimeSpan>();
}

/// <summary>Resolved by the existing queue-capability owner, not inferred from roulette IDs.</summary>
public sealed record DadRotationCapability
{
    public uint RouletteId { get; init; }
    public bool Supported { get; init; }
    public string UnsupportedReason { get; init; } = string.Empty;
    public string ExecutionContext { get; init; } = string.Empty;
    public int PartySize { get; init; }
    public int Tanks { get; init; }
    public int Healers { get; init; }
    public int Damage { get; init; }
}

/// <summary>One exact account/character/job observation supplied by a provider adapter.</summary>
public sealed record DadRotationCharacter
{
    public string AccountKey { get; init; } = string.Empty;
    public string CharacterKey { get; init; } = string.Empty;
    public string DataCenter { get; init; } = string.Empty;
    public string World { get; init; } = string.Empty;
    public uint JobId { get; init; }
    public int Level { get; init; }
    public decimal ExperienceProgress { get; init; }
    public DadRotationRole Role { get; init; }
    /// <summary>Time of the combined roster/eligibility/reward observation; must fall in RewardResetUtc's cycle.</summary>
    public DateTimeOffset ObservedUtc { get; init; }
    public DateTimeOffset RewardResetUtc { get; init; }
    public HashSet<uint> EligibleRoulettes { get; init; } = [];
    public IReadOnlyDictionary<uint, DadRotationReward> Rewards { get; init; } = new Dictionary<uint, DadRotationReward>();
}

public sealed record DadRotationTimingSample
{
    public string ExecutionKey { get; init; } = string.Empty;
    public uint RouletteId { get; init; }
    public string DataCenter { get; init; } = string.Empty;
    public string ExecutionContext { get; init; } = string.Empty;
    public DateTimeOffset StartedUtc { get; init; }
    public DateTimeOffset CompletedUtc { get; init; }
    public DadRotationOutcome Outcome { get; init; }
}

public sealed record DadRotationTimingOptions
{
    public int MinimumSamples { get; init; } = 3;
    public int MaximumSamples { get; init; } = 1000;
    public TimeSpan Retention { get; init; } = TimeSpan.FromDays(7);
    public decimal UpperOutlierFactor { get; init; } = 2.5m;
}

public sealed record DadRotationEstimate(TimeSpan Admission, TimeSpan Forecast, int SampleCount, bool Learned);
public sealed record DadRotationWindow(DateTimeOffset StartUtc, DateTimeOffset FinishUtc,
    DateTimeOffset RewardResetUtc, TimeSpan Reserve, TimeSpan ExtraTransition);
public sealed record DadRotationCandidate(string CandidateId, uint RouletteId, string DataCenter,
    IReadOnlyList<DadRotationCharacter> Members);
public sealed record DadRotationPlanEntry(DadRotationCandidate Candidate, DadRotationAllocation Allocation,
    DadRotationEstimate Estimate, TimeSpan BudgetCost, TimeSpan ForecastCost);

public sealed record DadRotationPlan
{
    public Guid PolicyId { get; init; }
    public DateTimeOffset RewardResetUtc { get; init; }
    public IReadOnlyList<DadRotationPlanEntry> Entries { get; init; } = [];
    public IReadOnlyList<string> Errors { get; init; } = [];
    public int OmittedGroups { get; init; }
    public int BudgetExcludedGroups { get; init; }
    public TimeSpan UnusedBudget { get; init; }
    public DateTimeOffset? BudgetedFinishUtc { get; init; }
    public DateTimeOffset? ForecastFinishUtc { get; init; }
    public bool Valid => Errors.Count == 0;
}

/// <summary>Persist separately from generated preset IDs; round-trips with System.Text.Json.</summary>
public sealed record DadRotationOccurrenceState(Guid PolicyId, string OccurrenceKey,
    DateTimeOffset RewardResetUtc, DadRotationCycleStatus Status);
public sealed record DadRotationOccurrenceDecision(DadRotationOccurrenceAction Action, string Reason);
