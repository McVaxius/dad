# Daily rotation planning core

Status: backend foundation for review. No UI, provider adapter, scheduler wiring or live activation.
Existing manual presets, schedules, launch profiles, runtime history and configuration are untouched.

## Ownership and inputs

`DadRotationPlanningModels` defines a separate, opt-in policy. Every account explicitly participates as
`NotUsed`, `RotatingPool` or `FixedHelper`; the same account cannot appear twice. Rotators select roster
characters through intersected character/data-center/world scopes and an intended job, optionally with a
level goal. Empty scope sets mean all characters in that dimension. Helpers name an exact character per
compatible data center and intended job. Helpers do not consume rotation progress or have a level goal.

The future host must obtain party size, role counts and an execution-context identifier from the existing
queue-capability owner. The core does not infer a party size from a hardcoded roulette ID. It accepts a
unique supported capability, rejects unsupported content, and fills exact roles from distinct accounts.

The provider adapter must supply account/character/job-scoped eligibility, level, fractional EXP, observation
time and reset-bound daily-reward evidence. The planner does not guess whether missing/stale/unknown evidence
means a daily reward is available. Fixed helpers need fresh identity/eligibility evidence but their daily reward
status does not suppress unfinished rotators. Scope and account identifiers use ordinal, case-sensitive equality;
the host must provide canonical roster keys. This change contains no personal accounts, routes or timings.

`ObservedUtc` is the timestamp of this combined roster/eligibility/reward snapshot, not merely a cache-read time.
It must be at or after the reset boundary it claims and no later than planning time, as well as within the evidence
age limit. Relabeling a pre-reset snapshot with a new `RewardResetUtc` cannot make it eligible. There is no provider
adapter in this draft that reuses older roster evidence with a separately refreshed reward observation. Such an
adapter must add independently validated timestamps instead of relabeling or retimestamping old reward data.

## Pure grouping and allocation

`DadRotationPlanner.Plan` has no IO or execution side effects. It groups only characters with a common data
center, ordering each rotating pool by level then fractional EXP (highest first by default, optionally lowest
first). Character keys break ties deterministically. Each under-goal, unclaimed rotator is scheduled once per
selected roulette. Reusing an already-rewarded, goal-complete or earlier assigned partner requires the explicit
`AllowPartnerReuse` setting; an incomplete unmatched pool otherwise produces an error rather than losing a
character silently. Fully goal-complete groups generate no preset candidate. Fixed helpers can be reused.

Roulettes have required-first or remaining-budget allocation and explicit priority. Optional work may prioritize
the lowest resulting groups without changing the configured within-pool pairing order. Required work must fit
in full; otherwise the result contains errors and no admitted entries. Optional work fits only whole presets,
and the first group that cannot fit prevents lower-priority optional work from bypassing it. Required and
optional costs include an explicit extra transition allowance; the configured reserve stays outside admission.
The supplied preset duration must already cover the host's intended setup/login/party/queue/duty/cleanup scope.
Do not double-count setup in both that duration and the additional transition allowance.

The resolved window has UTC start/finish/reset boundaries. Admission uses the later of its configured start and
the supplied planning/admission `now`, including after waiting for idle workers. Only the time remaining from that
instant to the deadline, less the reserve, is available. Both finish estimates start at that same effective instant;
at/after the deadline or with less time left than the reserve the plan is invalid, even if it would otherwise be empty.
Planning before the configured start remains a preview from that future start, not permission to start early.
Forecast and admission finishes are separate outputs;
the finish excludes the reserved idle margin. Candidate IDs are deterministic and policy-bound, with length-prefixed
account/character/job fields; they are identifiers, not authorization or a substitute for occurrence persistence.
The host must deep-copy or freeze an accepted plan before asynchronous execution; the core does not mutate inputs.

## Timing evidence

`DadRotationTimingLedger` is a pure reducer over a persistable bounded list. It accepts only completed successful
executions with a nonempty stable execution key, positive elapsed time no longer than one day, nonfuture completion
and in-retention timestamps. Failed, skipped and cancelled attempts are not successful-duration samples and cannot
overwrite an existing successful sample. Duplicate keys count once. Retries must carry distinct execution keys.
Duration estimates are scoped to the same roulette, data center and execution context. Minimum sample count,
history cap, retention and upper-outlier factor are bounded options. Measurements above median times the outlier
factor are excluded; the remaining mean is used only after the minimum count is met.

`InitialDuration` is unset by default. Users must supply a positive initial estimate; optional per-data-center
overrides take precedence. `Fixed` keeps that admission estimate but still reports a measured forecast when enough
evidence exists. `Learned` uses the scoped measured estimate for both. The core does not silently change a user's
fixed budget, learn from unrelated content, or infer a deadline from another user's schedule.

## Reset and occurrence persistence contract

`DadRotationOccurrenceRules.Evaluate` returns an action; it does not persist or enqueue anything. A durable
`DadRotationOccurrenceState` stores policy ID, occurrence key, actual reward-reset boundary and Prepared/Started/
Completed status independently of generated preset IDs. System.Text.Json round trips are covered by tests.

- A Started or Completed state for the same reward reset remains handled even if regenerated IDs change.
  Reloading the DLL or restarting a client must not manufacture a new reward-reset boundary.
- A Prepared occurrence is reused only with the same identity and safe idle; changed identity blocks replacement.
- A genuinely newer reset may prepare only after the prior occurrence is Completed and the host proves safe idle.
  Unsettled previous work blocks overlap. Disabled/not-yet-due/busy evaluations wait; expired, foreign-policy,
  backwards-clock and invalid boundaries fail closed.
- The host must atomically persist preparation before creating/enqueueing work, serialize evaluations per policy,
  and persist start/completion acknowledgement. Repeated evaluation without persisting the returned decision is
  **not** exactly-once execution. Crash reconciliation, migration of already-completed schedules, cancellation,
  next-reset cursor reset and retries remain the existing scheduler owner's responsibility.

`ResolveLocalStart` resolves a supplied local date/time in an explicit timezone. Invalid DST times advance to the
next valid minute; ambiguous times choose the earlier UTC occurrence. No timezone or wall-clock start is seeded.

## Integration deliberately not included

This foundation does not add a public setting, schema to `Configuration`, reset detector, storage writer,
roster/XA/IPC provider, generated-preset ownership reconciler, atomic schedule replacement, runtime pace collection,
live remaining-time replanning, UI, commands or schedule startup. It does not import any private planner scripts.
Those need a follow-up that uses existing scheduler admission/cleanup and profile-preserving configuration APIs.
Merely merging this core cannot start, regenerate or delete presets in a running installation.

## Verification

Synthetic tests cover role-derived groups, multiple rotators and a single-rotator capability, scopes, level/EXP
order, helper reuse, daily/goal handling, rejected evidence, whole-preset budgets/reserves/transitions, strict optional
priority, deterministic IDs, nonmutation, timing learning/limits, persistence and reset/DST rules. These tests are
not proof of live-game behavior or an integrated daily scheduler. No public UI or live test is claimed.

Review regressions also cover late admission following an idle wait, insufficient remaining required/optional
budget, actual-start finish estimates, reserve/transition preservation, an expired empty plan, and combined reward
snapshots just before/at/after their claimed reset boundary (including JSON persistence).
