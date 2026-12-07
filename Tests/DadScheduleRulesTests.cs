using dad.Models;
using Xunit;

namespace dad.Tests;

public sealed class DadScheduleRulesTests
{
    [Fact]
    public void ExecutingEntryUsesExactIdsInsteadOfStaleIndexOrRepeatedPresetSelection()
    {
        var schedule = new DadScheduleDefinition
        {
            ScheduleId = "schedule",
            Entries =
            [
                new() { EntryId = "entry-a", GroupId = "preset", RepeatCount = 3 },
                new() { EntryId = "entry-b", GroupId = "preset", RepeatCount = 3 },
            ],
        };
        var run = new DadScheduleRunState
        {
            ScheduleId = "SCHEDULE", CurrentEntryId = "ENTRY-B", CurrentGroupId = "PRESET",
            Status = DadScheduleRunStatus.Running, Phase = DadScheduleRunPhase.WaitingForDadRun,
            CurrentEntryIndex = 0, RepeatIteration = 2,
        };

        var executing = Assert.Single(schedule.Entries, entry => DadScheduleRules.IsExecutingEntry(schedule, entry, run));

        Assert.Same(schedule.Entries[1], executing);
        var editedSchedule = schedule.Clone();
        editedSchedule.ScheduleId = "other-schedule";
        Assert.DoesNotContain(editedSchedule.Entries, entry => DadScheduleRules.IsExecutingEntry(editedSchedule, entry, run));
        Assert.Equal("ENTRY-B", run.CurrentEntryId);
        Assert.Equal(2, run.RepeatIteration);
    }

    [Theory]
    [InlineData(DadScheduleRunPhase.StartingEntry)]
    [InlineData(DadScheduleRunPhase.WaitingForScheduler)]
    [InlineData(DadScheduleRunPhase.WaitingForDadRun)]
    public void ExecutingEntryFollowsEveryActiveSchedulePhase(DadScheduleRunPhase phase)
    {
        var schedule = new DadScheduleDefinition { ScheduleId = "schedule" };
        var entry = new DadScheduleEntry { EntryId = "entry", GroupId = "preset" };
        var run = new DadScheduleRunState
        {
            ScheduleId = schedule.ScheduleId, CurrentEntryId = entry.EntryId, CurrentGroupId = entry.GroupId,
            Status = DadScheduleRunStatus.Running, Phase = phase,
        };

        Assert.True(DadScheduleRules.IsExecutingEntry(schedule, entry, run));
    }

    [Theory]
    [InlineData("different-schedule")]
    [InlineData("different-entry")]
    [InlineData("different-preset")]
    [InlineData("missing-schedule")]
    [InlineData("missing-entry")]
    [InlineData("missing-preset")]
    [InlineData("dry-run")]
    [InlineData("idle")]
    [InlineData("completed")]
    [InlineData("cancelled")]
    [InlineData("blocked")]
    public void ExecutingEntryNeverMarksUnrelatedUnknownOrTerminalWork(string scenario)
    {
        var schedule = new DadScheduleDefinition { ScheduleId = "schedule" };
        var entry = new DadScheduleEntry { EntryId = "entry", GroupId = "preset" };
        var run = new DadScheduleRunState
        {
            ScheduleId = schedule.ScheduleId, CurrentEntryId = entry.EntryId, CurrentGroupId = entry.GroupId,
            CurrentEntryIndex = 0, Status = DadScheduleRunStatus.Running, Phase = DadScheduleRunPhase.WaitingForDadRun,
        };
        switch (scenario)
        {
            case "different-schedule": run.ScheduleId = "other"; break;
            case "different-entry": run.CurrentEntryId = "other"; break;
            case "different-preset": run.CurrentGroupId = "other"; break;
            case "missing-schedule": run.ScheduleId = string.Empty; break;
            case "missing-entry": run.CurrentEntryId = string.Empty; break;
            case "missing-preset": run.CurrentGroupId = string.Empty; break;
            case "dry-run": run.DryRun = true; break;
            case "idle": run.Status = DadScheduleRunStatus.Idle; break;
            case "completed": run.Status = DadScheduleRunStatus.Completed; break;
            case "cancelled": run.Status = DadScheduleRunStatus.Cancelled; break;
            case "blocked": run.Status = DadScheduleRunStatus.Blocked; break;
        }

        Assert.False(DadScheduleRules.IsExecutingEntry(schedule, entry, run));
    }

    [Fact]
    public void ScheduleElapsedIncludesPausesAndStopsAtRecordedCompletion()
    {
        var start = new DateTime(2026, 10, 25, 1, 0, 0, DateTimeKind.Utc);
        var run = new DadScheduleRunState
        {
            RunId = "timed-run", StartedAtUtc = start, UpdatedAtUtc = start.AddMinutes(5),
            Status = DadScheduleRunStatus.Running, Phase = DadScheduleRunPhase.WaitingForScheduler,
        };

        Assert.Equal(TimeSpan.FromHours(2), DadScheduleRules.GetElapsed(run, start.AddHours(2)));
        Assert.Equal(start.AddMinutes(5), run.UpdatedAtUtc);
        run.CompletedAtUtc = start.AddHours(3);
        Assert.Equal(TimeSpan.FromHours(3), DadScheduleRules.GetElapsed(run, start.AddHours(5)));
    }

    [Fact]
    public void ScheduleElapsedDoesNotInventAnUnknownStart()
    {
        var now = new DateTime(2026, 10, 25, 1, 0, 0, DateTimeKind.Utc);
        Assert.Null(DadScheduleRules.GetElapsed(new DadScheduleRunState(), now));
        Assert.Null(DadScheduleRules.GetElapsed(new DadScheduleRunState { RunId = "timed-run", StartedAtUtc = default }, now));
        Assert.Equal(TimeSpan.Zero, DadScheduleRules.GetElapsed(
            new DadScheduleRunState { RunId = "timed-run", StartedAtUtc = now.AddMinutes(1) }, now));
    }

    [Fact]
    public void CompletedPresetAverageUsesExecutionDurationsAndRetainedSampleCount()
    {
        var run = new DadScheduleRunState { RunId = "timed-run", ScheduleId = "schedule", CompletedEntryExecutions = 318 };
        var first = TimingResult();
        var second = TimingResult();
        second.JobId = "leveling-job";
        second.JobType = DadSchedulerJobType.LevelingOperation;
        second.CompletedAtUtc = second.StartedAtUtc.AddMinutes(30);

        var timing = DadScheduleRules.GetCompletedPresetTiming(run, [first, second]);

        Assert.Equal(TimeSpan.FromMinutes(20), timing.AverageDuration);
        Assert.Equal(2, timing.SampleCount);
        Assert.Equal(318, run.CompletedEntryExecutions);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("cancelled")]
    [InlineData("skipped")]
    [InlineData("handoff")]
    [InlineData("unsuccessful")]
    [InlineData("other-schedule")]
    [InlineData("other-run")]
    [InlineData("child")]
    [InlineData("roster-update")]
    [InlineData("unknown-start")]
    [InlineData("reversed-time")]
    [InlineData("dry-run")]
    public void CompletedPresetAverageExcludesUnfinishedUnrelatedAndInvalidSamples(string scenario)
    {
        var run = new DadScheduleRunState { RunId = "timed-run", ScheduleId = "schedule" };
        var result = TimingResult();
        switch (scenario)
        {
            case "failed": result.FinalPhase = DadSchedulerPresetPhase.Blocked; break;
            case "cancelled": result.FinalPhase = DadSchedulerPresetPhase.Cancelled; break;
            case "skipped": result.FinalPhase = DadSchedulerPresetPhase.Skipped; break;
            case "handoff": result.FinalPhase = DadSchedulerPresetPhase.StartedPlanner; break;
            case "unsuccessful": result.Success = false; break;
            case "other-schedule": result.ScheduleId = "other"; break;
            case "other-run": result.ScheduleRunId = "other"; break;
            case "child": result.JobType = DadSchedulerJobType.LevelingChild; result.ParentOperationJobId = "outer"; break;
            case "roster-update": result.JobType = DadSchedulerJobType.RosterUpdate; break;
            case "unknown-start": result.StartedAtUtc = default; break;
            case "reversed-time": result.CompletedAtUtc = result.StartedAtUtc.AddMinutes(-1); break;
            case "dry-run": run.DryRun = true; break;
        }

        var timing = DadScheduleRules.GetCompletedPresetTiming(run, [result]);

        Assert.Null(timing.AverageDuration);
        Assert.Equal(0, timing.SampleCount);
        Assert.Null(DadScheduleRules.GetCompletedPresetTiming(run, []).AverageDuration);
    }

    private static DadScheduledCrewJobResult TimingResult()
        => new()
        {
            JobId = "timed-job", ScheduleId = "schedule", ScheduleRunId = "timed-run",
            JobType = DadSchedulerJobType.ScheduledPreset, Success = true, FinalPhase = DadSchedulerPresetPhase.Completed,
            StartedAtUtc = new DateTime(2026, 10, 25, 1, 0, 0, DateTimeKind.Utc),
            CompletedAtUtc = new DateTime(2026, 10, 25, 1, 10, 0, DateTimeKind.Utc),
        };

    [Fact]
    public void NormalizeScheduleClampsRepeatCountsAndFillsIds()
    {
        var schedule = DadScheduleRules.NormalizeSchedule(new DadScheduleDefinition
        {
            ScheduleId = " schedule ",
            DisplayName = "  Daily chain  ",
            Entries =
            [
                new DadScheduleEntry { EntryId = " entry ", GroupId = " preset-a ", RepeatCount = 0 },
                new DadScheduleEntry { GroupId = "preset-b", RepeatCount = DadScheduleRules.MaxRepeatCount + 20 },
            ],
        });

        Assert.Equal("schedule", schedule.ScheduleId);
        Assert.Equal("Daily chain", schedule.DisplayName);
        Assert.Equal("entry", schedule.Entries[0].EntryId);
        Assert.Equal("preset-a", schedule.Entries[0].GroupId);
        Assert.Equal(DadScheduleRules.MinRepeatCount, schedule.Entries[0].RepeatCount);
        Assert.False(string.IsNullOrWhiteSpace(schedule.Entries[1].EntryId));
        Assert.Equal(DadScheduleRules.MaxRepeatCount, schedule.Entries[1].RepeatCount);
    }

    [Fact]
    public void DailyResetDueUsesFfxivResetBoundary()
    {
        var schedule = new DadScheduleDefinition
        {
            Cadence = DadScheduleCadence.DailyReset,
            Entries = [new DadScheduleEntry { GroupId = "preset" }],
        };
        var beforeReset = new DateTime(2026, 6, 25, 14, 59, 0, DateTimeKind.Utc);
        var atReset = new DateTime(2026, 6, 25, 15, 0, 0, DateTimeKind.Utc);

        schedule.LastDailyResetUtc = DadScheduleRules.GetDailyResetBoundaryUtc(beforeReset);
        Assert.False(DadScheduleRules.IsDailyResetDue(schedule, beforeReset));
        Assert.True(DadScheduleRules.IsDailyResetDue(schedule, atReset));
        Assert.Equal(new DateTime(2026, 6, 25, 15, 0, 0, DateTimeKind.Utc), DadScheduleRules.GetDailyResetBoundaryUtc(atReset));
    }

    [Fact]
    public void VermaxionStyleDailyRunOwnsResetBoundaryEvenThoughItIsManualLaunch()
    {
        var acceptedAt = new DateTime(2026, 7, 15, 14, 55, 0, DateTimeKind.Utc);
        var schedule = new DadScheduleDefinition
        {
            Cadence = DadScheduleCadence.DailyReset,
            Entries = [new DadScheduleEntry { GroupId = "preset" }],
        };

        var state = DadScheduleRules.StartRun(
            schedule,
            dryRun: false,
            manualRun: true,
            requestedBy: "VERMAXION:token",
            nowUtc: acceptedAt);

        Assert.True(state.ManualRun);
        Assert.Equal(new DateTime(2026, 7, 14, 15, 0, 0, DateTimeKind.Utc), state.DailyResetUtc);
        Assert.True(DadScheduleRules.UpdateOwnedDailyResetBoundary(schedule, state, acceptedAt));
        Assert.Equal(state.DailyResetUtc, schedule.LastDailyResetUtc);
        Assert.False(DadScheduleRules.IsDailyResetDue(schedule, acceptedAt));
    }

    [Fact]
    public void LongDailyRunCrossingResetCompletesAll318OnceWithoutCursorRestart()
    {
        var acceptedAt = new DateTime(2026, 7, 15, 14, 55, 0, DateTimeKind.Utc);
        var crossedAt = new DateTime(2026, 7, 15, 15, 0, 0, DateTimeKind.Utc);
        var schedule = new DadScheduleDefinition
        {
            DisplayName = "318-entry chain",
            Cadence = DadScheduleCadence.DailyReset,
            Entries = Enumerable.Range(1, 318)
                .Select(index => new DadScheduleEntry
                {
                    EntryId = $"entry-{index}",
                    GroupId = $"preset-{index}",
                    PresetName = $"Preset {index}",
                    RepeatCount = 1,
                })
                .ToList(),
        }.Normalize();
        var state = DadScheduleRules.StartRun(
            schedule,
            dryRun: false,
            manualRun: true,
            requestedBy: "VERMAXION:long-run",
            nowUtc: acceptedAt);
        Assert.True(DadScheduleRules.UpdateOwnedDailyResetBoundary(schedule, state, acceptedAt));

        for (var completed = 0; completed < 318; completed++)
        {
            if (completed == 250)
            {
                state.Phase = DadScheduleRunPhase.WaitingForDadRun;
                state.ActiveSchedulerJobId = "job-250";
                state.ActivePlannerRequestId = "request-250";
                var runId = state.RunId;
                var entryId = state.CurrentEntryId;
                var groupId = state.CurrentGroupId;
                var presetName = state.CurrentPresetName;
                var entryIndex = state.CurrentEntryIndex;
                var repeatIteration = state.RepeatIteration;
                var total = state.TotalEntryExecutions;
                var completedCount = state.CompletedEntryExecutions;
                var skipped = state.SkippedEntryExecutions;
                var schedulerJob = state.ActiveSchedulerJobId;
                var plannerRequest = state.ActivePlannerRequestId;

                Assert.True(DadScheduleRules.UpdateOwnedDailyResetBoundary(schedule, state, crossedAt));
                Assert.Equal(new DateTime(2026, 7, 15, 15, 0, 0, DateTimeKind.Utc), state.DailyResetUtc);
                Assert.Equal(state.DailyResetUtc, schedule.LastDailyResetUtc);
                Assert.Equal(runId, state.RunId);
                Assert.Equal(entryId, state.CurrentEntryId);
                Assert.Equal(groupId, state.CurrentGroupId);
                Assert.Equal(presetName, state.CurrentPresetName);
                Assert.Equal(entryIndex, state.CurrentEntryIndex);
                Assert.Equal(repeatIteration, state.RepeatIteration);
                Assert.Equal(total, state.TotalEntryExecutions);
                Assert.Equal(completedCount, state.CompletedEntryExecutions);
                Assert.Equal(skipped, state.SkippedEntryExecutions);
                Assert.Equal(schedulerJob, state.ActiveSchedulerJobId);
                Assert.Equal(plannerRequest, state.ActivePlannerRequestId);
            }

            state = DadScheduleRules.AdvanceAfterEntry(
                state,
                schedule.Entries,
                entrySucceeded: true,
                terminalSummary: $"entry {completed + 1} complete",
                nowUtc: completed < 250
                    ? acceptedAt.AddSeconds(completed + 1)
                    : crossedAt.AddSeconds(completed - 249));
        }

        Assert.Equal(DadScheduleRunStatus.Completed, state.Status);
        Assert.Equal(318, state.CompletedEntryExecutions);
        Assert.Equal(318, state.TotalEntryExecutions);
        Assert.Equal(318, state.CurrentEntryIndex);
        Assert.False(DadScheduleRules.IsDailyResetDue(schedule, crossedAt.AddHours(1)));
        Assert.True(DadScheduleRules.IsDailyResetDue(schedule, crossedAt.AddDays(1)));
    }

    [Fact]
    public void ManualCadenceAndDailyDryRunDoNotOwnDailyResetBoundary()
    {
        var now = new DateTime(2026, 7, 15, 16, 0, 0, DateTimeKind.Utc);
        var manualSchedule = new DadScheduleDefinition
        {
            Cadence = DadScheduleCadence.Manual,
            Entries = [new DadScheduleEntry { GroupId = "manual" }],
        };
        var manual = DadScheduleRules.StartRun(manualSchedule, false, true, "manual", now);
        Assert.Null(manual.DailyResetUtc);
        Assert.False(DadScheduleRules.UpdateOwnedDailyResetBoundary(manualSchedule, manual, now));
        Assert.Null(manualSchedule.LastDailyResetUtc);

        var dailySchedule = new DadScheduleDefinition
        {
            Cadence = DadScheduleCadence.DailyReset,
            Entries = [new DadScheduleEntry { GroupId = "daily" }],
        };
        var dryRun = DadScheduleRules.StartRun(dailySchedule, true, true, "dry-run", now);
        Assert.Null(dryRun.DailyResetUtc);
        Assert.False(DadScheduleRules.UpdateOwnedDailyResetBoundary(dailySchedule, dryRun, now));
        Assert.Null(dailySchedule.LastDailyResetUtc);
    }

    [Fact]
    public void AdvanceAfterEntryHonorsRepeatsThenMovesToNextEntry()
    {
        var schedule = new DadScheduleDefinition
        {
            DisplayName = "Chain",
            Entries =
            [
                new DadScheduleEntry { EntryId = "a", GroupId = "preset-a", PresetName = "A", RepeatCount = 2 },
                new DadScheduleEntry { EntryId = "b", GroupId = "preset-b", PresetName = "B", RepeatCount = 1 },
            ],
        }.Normalize();
        var now = new DateTime(2026, 6, 25, 16, 0, 0, DateTimeKind.Utc);
        var state = DadScheduleRules.StartRun(schedule, dryRun: false, manualRun: true, requestedBy: "test", nowUtc: now);

        state = DadScheduleRules.AdvanceAfterEntry(state, schedule.Entries, true, "first done", now.AddMinutes(1));
        Assert.Equal(DadScheduleRunStatus.Running, state.Status);
        Assert.Equal(0, state.CurrentEntryIndex);
        Assert.Equal(2, state.RepeatIteration);
        Assert.Equal(1, state.CompletedEntryExecutions);

        state = DadScheduleRules.AdvanceAfterEntry(state, schedule.Entries, true, "second done", now.AddMinutes(2));
        Assert.Equal(DadScheduleRunStatus.Running, state.Status);
        Assert.Equal(1, state.CurrentEntryIndex);
        Assert.Equal(1, state.RepeatIteration);
        Assert.Equal("b", state.CurrentEntryId);
        Assert.Equal(2, state.CompletedEntryExecutions);

        state = DadScheduleRules.AdvanceAfterEntry(state, schedule.Entries, true, "all done", now.AddMinutes(3));
        Assert.Equal(DadScheduleRunStatus.Completed, state.Status);
        Assert.Equal(DadScheduleRunPhase.Completed, state.Phase);
        Assert.Equal(3, state.CompletedEntryExecutions);
    }

    [Fact]
    public void AdvanceAfterEntryStopsOnFailure()
    {
        var schedule = new DadScheduleDefinition
        {
            DisplayName = "Chain",
            Entries = [new DadScheduleEntry { GroupId = "preset-a", RepeatCount = 2 }],
        }.Normalize();
        var state = DadScheduleRules.StartRun(schedule, dryRun: false, manualRun: true, requestedBy: "test", nowUtc: DateTime.UtcNow);

        var blocked = DadScheduleRules.AdvanceAfterEntry(state, schedule.Entries, false, "preset failed", DateTime.UtcNow);

        Assert.Equal(DadScheduleRunStatus.Blocked, blocked.Status);
        Assert.Equal(DadScheduleRunPhase.Blocked, blocked.Phase);
        Assert.Equal("preset failed", blocked.BlockedReason);
        Assert.Equal(0, blocked.CompletedEntryExecutions);
    }

    [Fact]
    public void ValidateCurrentEntryBlocksMissingPreset()
    {
        var schedule = new DadScheduleDefinition
        {
            DisplayName = "Chain",
            Entries = [new DadScheduleEntry { GroupId = "missing-preset" }],
        }.Normalize();
        var state = DadScheduleRules.StartRun(schedule, dryRun: false, manualRun: true, requestedBy: "test", nowUtc: DateTime.UtcNow);

        var blocker = DadScheduleRules.ValidateCurrentEntry(
            state,
            schedule.Entries,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "other-preset" });

        Assert.Contains("missing preset", blocker);
        Assert.Contains("missing-preset", blocker);
    }

    [Fact]
    public void SchedulerJobAndResultClonePreserveScheduleMetadata()
    {
        var job = new DadScheduledCrewJob
        {
            ScheduleId = "schedule",
            ScheduleRunId = "run",
            ScheduleEntryId = "entry",
            ScheduleEntryIndex = 2,
            ScheduleRepeatIteration = 3,
        };
        var result = new DadScheduledCrewJobResult
        {
            ScheduleId = "schedule",
            ScheduleRunId = "run",
            ScheduleEntryId = "entry",
            ScheduleEntryIndex = 2,
            ScheduleRepeatIteration = 3,
        };

        var jobClone = job.Clone();
        var resultClone = result.Clone();

        Assert.Equal("schedule", jobClone.ScheduleId);
        Assert.Equal("run", jobClone.ScheduleRunId);
        Assert.Equal("entry", jobClone.ScheduleEntryId);
        Assert.Equal(2, jobClone.ScheduleEntryIndex);
        Assert.Equal(3, jobClone.ScheduleRepeatIteration);
        Assert.Equal("schedule", resultClone.ScheduleId);
        Assert.Equal("run", resultClone.ScheduleRunId);
        Assert.Equal("entry", resultClone.ScheduleEntryId);
        Assert.Equal(2, resultClone.ScheduleEntryIndex);
        Assert.Equal(3, resultClone.ScheduleRepeatIteration);
    }

    [Fact]
    public void SavedPlanAttachmentAppendsOneRepeatAndBumpsRevisionOnce()
    {
        var now = new DateTime(2026, 7, 15, 17, 0, 0, DateTimeKind.Utc);
        var schedule = new DadScheduleDefinition
        {
            ScheduleId = "schedule",
            Revision = 4,
            Entries = [new DadScheduleEntry { GroupId = "existing", RepeatCount = 3 }],
        };
        var group = new DadPlannerGroup { GroupId = "stable-plan", DisplayName = "Saved Plan" };

        var result = DadScheduleRules.AttachSavedPlan(schedule, group, now);

        Assert.Equal(DadScheduleAttachmentDisposition.Added, result.Disposition);
        Assert.True(result.Added);
        Assert.Equal(5, schedule.Revision);
        var attached = Assert.Single(schedule.Entries, entry => entry.GroupId == "stable-plan");
        Assert.Equal("Saved Plan", attached.PresetName);
        Assert.Equal(1, attached.RepeatCount);
        Assert.Equal(now, attached.CreatedAtUtc);
        Assert.Equal(now, schedule.UpdatedAtUtc);
    }

    [Fact]
    public void SavedPlanAttachmentIsIdempotentByStableGroupId()
    {
        var originalUpdated = new DateTime(2026, 7, 15, 16, 0, 0, DateTimeKind.Utc);
        var schedule = new DadScheduleDefinition
        {
            ScheduleId = "schedule",
            Revision = 9,
            UpdatedAtUtc = originalUpdated,
            Entries = [new DadScheduleEntry { GroupId = "stable-plan", RepeatCount = 7 }],
        };

        var result = DadScheduleRules.AttachSavedPlan(
            schedule,
            new DadPlannerGroup { GroupId = " STABLE-PLAN ", DisplayName = "Changed version" },
            originalUpdated.AddHours(1));

        Assert.Equal(DadScheduleAttachmentDisposition.AlreadyPresent, result.Disposition);
        Assert.False(result.Added);
        Assert.Equal(DadScheduleRules.DuplicatePlanAttachmentMessage, result.Summary);
        Assert.Equal(9, schedule.Revision);
        Assert.Equal(originalUpdated, schedule.UpdatedAtUtc);
        Assert.Single(schedule.Entries);
        Assert.Equal(7, schedule.Entries[0].RepeatCount);
    }

    [Theory]
    [InlineData(DadScheduleFailureKind.PreStartRejected)]
    [InlineData(DadScheduleFailureKind.EntryTerminalFailure)]
    [InlineData(DadScheduleFailureKind.CoordinatorReloadAbandonment)]
    public void RetryCreatesNewRunAtExactCursorAndPreservesAuditProgress(DadScheduleFailureKind failureKind)
    {
        var now = new DateTime(2026, 7, 15, 18, 0, 0, DateTimeKind.Utc);
        var reset = new DateTime(2026, 7, 15, 15, 0, 0, DateTimeKind.Utc);
        var schedule = RetrySchedule();
        var failed = RetryFailure(schedule, failureKind, reset);

        var allowed = DadScheduleRules.TryCreateRetryState(
            failed,
            schedule,
            "operator",
            now,
            out var retry,
            out var blocker);

        Assert.True(allowed, blocker);
        Assert.NotEqual(failed.RunId, retry.RunId);
        Assert.Equal(failed.RunId, retry.RetriedFromRunId);
        Assert.Equal(failed.CurrentEntryIndex, retry.CurrentEntryIndex);
        Assert.Equal(failed.CurrentEntryId, retry.CurrentEntryId);
        Assert.Equal(failed.CurrentGroupId, retry.CurrentGroupId);
        Assert.Equal(failed.RepeatIteration, retry.RepeatIteration);
        Assert.Equal(failed.TotalEntryExecutions, retry.TotalEntryExecutions);
        Assert.Equal(failed.CompletedEntryExecutions, retry.CompletedEntryExecutions);
        Assert.Equal(failed.SkippedEntryExecutions, retry.SkippedEntryExecutions);
        Assert.Equal(reset, retry.DailyResetUtc);
        Assert.Equal(schedule.Revision, retry.ScheduleRevisionAtStart);
        Assert.Empty(retry.ActiveSchedulerJobId);
        Assert.Empty(retry.ActivePlannerRequestId);
        Assert.Equal(DadScheduleRunStatus.Running, retry.Status);
        Assert.Equal(DadScheduleRunPhase.StartingEntry, retry.Phase);
        Assert.StartsWith("Resuming schedule entry", retry.Summary, StringComparison.Ordinal);
        Assert.Equal(failureKind, failed.FailureKind);
        Assert.Equal("failed-run", failed.RunId);
    }

    [Theory]
    [InlineData(DadScheduleFailureKind.MissingOrUnknownLeaderState)]
    [InlineData(DadScheduleFailureKind.SchedulerStateDisappeared)]
    [InlineData(DadScheduleFailureKind.Cancellation)]
    [InlineData(DadScheduleFailureKind.ScheduleRevisionChanged)]
    [InlineData(DadScheduleFailureKind.EntryIdentityChanged)]
    [InlineData(DadScheduleFailureKind.Unknown)]
    public void ProvenanceKindsOutsideOrdinaryEntryFailureAreNotRetryable(DadScheduleFailureKind failureKind)
    {
        var schedule = RetrySchedule();
        var failed = RetryFailure(schedule, failureKind, DateTime.UtcNow);

        Assert.False(DadScheduleRules.TryCreateRetryState(
            failed, schedule, "operator", DateTime.UtcNow, out _, out var blocker));
        Assert.Contains("cannot be resumed", blocker, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(true, false, false, 0, false)]
    [InlineData(false, true, false, 0, false)]
    [InlineData(false, false, true, 0, false)]
    [InlineData(false, false, false, 1, false)]
    [InlineData(false, false, false, 0, true)]
    public void ResumeRejectsEveryActiveWorkOwner(
        bool scheduleRunActive,
        bool schedulerActive,
        bool dadWorkActive,
        int queuedJobCount,
        bool pendingCleanup)
    {
        Assert.False(DadScheduleRules.TryValidateRetryAvailability(
            scheduleRunActive,
            schedulerActive,
            dadWorkActive,
            queuedJobCount,
            pendingCleanup,
            out var blocker));
        Assert.Contains("active work", blocker, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExplicitlySelectedCancellationResumesItsOwnEntryAndLeavesHistoryIntact()
    {
        var schedule = RetrySchedule();
        var now = DateTime.UtcNow;
        var older = RetryFailure(schedule, DadScheduleFailureKind.EntryTerminalFailure, now.AddDays(-3));
        var stopped = RetryFailure(schedule, DadScheduleFailureKind.Cancellation, now);
        stopped.RunId = "stopped-run";
        stopped.Status = DadScheduleRunStatus.Cancelled;
        stopped.CurrentEntryIndex = 0;
        stopped.CurrentEntryId = "entry-a";
        stopped.CurrentGroupId = "group-a";
        stopped.RepeatIteration = 1;
        Assert.False(DadScheduleRules.IsRetryableFailure(DadScheduleFailureKind.Cancellation));
        Assert.True(DadScheduleRules.IsExplicitResumeCandidate(older));
        Assert.True(DadScheduleRules.IsExplicitResumeCandidate(stopped));
        Assert.True(DadScheduleRules.TryCreateRetryState(stopped, schedule, "operator", now, out var resumed, out var blocker), blocker);
        Assert.Equal(stopped.RunId, resumed.RetriedFromRunId);
        Assert.Equal(stopped.CurrentEntryIndex, resumed.CurrentEntryIndex);
        Assert.Equal(stopped.CurrentEntryId, resumed.CurrentEntryId);
        Assert.Equal(stopped.RepeatIteration, resumed.RepeatIteration);
        Assert.Equal(DadScheduleRunStatus.Cancelled, stopped.Status);
        Assert.Equal(1, older.CurrentEntryIndex);
        schedule.Revision++;
        Assert.False(DadScheduleRules.TryCreateRetryState(stopped, schedule, "operator", now, out _, out blocker));
        Assert.Contains("revision changed", blocker, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RetryRejectsChangedScheduleRevisionOrEntryIdentity()
    {
        var schedule = RetrySchedule();
        var failed = RetryFailure(schedule, DadScheduleFailureKind.EntryTerminalFailure, DateTime.UtcNow);

        schedule.Revision++;
        Assert.False(DadScheduleRules.TryCreateRetryState(
            failed, schedule, "operator", DateTime.UtcNow, out _, out var revisionBlocker));
        Assert.Contains("revision changed", revisionBlocker, StringComparison.OrdinalIgnoreCase);

        schedule.Revision = failed.ScheduleRevisionAtStart;
        schedule.Entries[1].EntryId = "replacement-entry";
        Assert.False(DadScheduleRules.TryCreateRetryState(
            failed, schedule, "operator", DateTime.UtcNow, out _, out var identityBlocker));
        Assert.Contains("identity changed", identityBlocker, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, true, true)]
    [InlineData(2, true, false)]
    [InlineData(3, false, false)]
    public void InvalidRepeatCursorAlwaysFallsBackToStandaloneTeardown(
        int repeatIteration,
        bool expectedScheduleRun,
        bool expectedPreserveParty)
    {
        var entry = new DadScheduleEntry
        {
            EntryId = "entry-a",
            GroupId = "group-a",
            RepeatCount = 2,
        };

        var boundary = DadScheduleRules.ResolveRepeatBoundary(
            "schedule-run",
            entry.EntryId,
            repeatIteration,
            [entry]);

        Assert.Equal(expectedScheduleRun, boundary.IsScheduleRun);
        Assert.Equal(expectedPreserveParty, boundary.PreservePartyAfterCompletion);
    }

    private static DadScheduleDefinition RetrySchedule()
        => new DadScheduleDefinition
        {
            ScheduleId = "schedule",
            DisplayName = "Schedule",
            Revision = 7,
            Entries =
            [
                new DadScheduleEntry { EntryId = "entry-a", GroupId = "group-a", RepeatCount = 1 },
                new DadScheduleEntry { EntryId = "entry-b", GroupId = "group-b", PresetName = "Plan B", RepeatCount = 3 },
            ],
        }.Normalize();

    private static DadScheduleRunResult RetryFailure(
        DadScheduleDefinition schedule,
        DadScheduleFailureKind failureKind,
        DateTime dailyResetUtc)
        => new()
        {
            RunId = "failed-run",
            ScheduleId = schedule.ScheduleId,
            ScheduleName = schedule.DisplayName,
            Status = DadScheduleRunStatus.Blocked,
            FailureKind = failureKind,
            ScheduleRevisionAtStart = schedule.Revision,
            CurrentEntryIndex = 1,
            CurrentEntryId = "entry-b",
            CurrentGroupId = "group-b",
            CurrentPresetName = "Plan B",
            RepeatIteration = 2,
            TotalEntryExecutions = 4,
            CompletedEntryExecutions = 2,
            SkippedEntryExecutions = 1,
            DailyResetUtc = dailyResetUtc,
            ManualRun = true,
            StartedAtUtc = dailyResetUtc.AddMinutes(1),
            CompletedAtUtc = dailyResetUtc.AddMinutes(30),
            Summary = "original failure",
            BlockedReason = "original failure",
        };
}
