# DAD

### Daily rotation planning foundation (backend only)

The opt-in policy/evidence models and pure planner, timing ledger and occurrence rules are documented in
[DAILY_ROTATION_CORE.md](DAILY_ROTATION_CORE.md). This is a backend foundation, not a live scheduling feature:
there is no UI, saved-configuration migration, automatic preset replacement or scheduler activation in this change.
No duration or account defaults are seeded; hosts must supply reviewed evidence and user estimates.

### Global pre-duty repair routes

Open `/dad config` > **Safety & Finish** > **Pre-duty repair** on the run coordinator.
Enable **Repair equipped gear before queue-capable duties**, select the durability threshold and repair route.
The coordinator freezes this policy into each new run; existing live runs and saved presets are not rewritten.
The setting remains disabled by default.

Existing route IDs remain unchanged: Self, NPC excluding inns, and Nearby NPC without teleport/inn.
Additional choices are **NPC, allowing inn fallback** (`npc`) and **NPC repair, then enter inn** (`npc-yes-inn`).
Both traveling NPC modes offer Automatic (ADS), Ul'dah, Gridania, Limsa Lominsa, Ishgard, the Crystarium,
Old Sharlayan and Tuliyollal destinations. Explicit destinations use ADS's corresponding
`npc-yes-inn-<destination>` or `npc-no-inn-<destination>` contract. New no-inn city requests require the
exact token in ADS's advertised `repairModes`; an older provider receives no substituted request.
ADS owns native unlock checks, eligible starting-city fallback, travel and optional inn entry.
DAD does not implement a separate NPC catalog.

For repair-then-inn and selected-city no-inn trips, sufficient durability alone does not release preparation while the observed or requested
ADS repair utility is still running. DAD keeps polling until the utility is idle and durability is sufficient,
within the existing overall 1200-second limit; unavailable/unreadable status fails closed. Healthy gear without
an active repair does not start an unnecessary inn trip. Legacy routes retain their durability-based behavior.
This does not repair FrenRider's independent repair/exit lifecycle or establish live inn-route acceptance.

All assigned DAD workers must support worker-command schema 6 for the additional enabled routes, and schema 7
for an enabled city-specific no-inn route. Older workers reject an unsupported command rather than silently
discarding the city or normalizing the mode to Self. Existing disabled policies and unchanged routes retain
their prior schemas. LAN cloning and AutoParty mode conversion preserve the selected destination;
unsupported inbound mode strings are rejected explicitly. ADS must support the selected route on each worker.

#### Bounded recovery after an ADS repair failure

An accepted repair is not blindly replayed. DAD recognizes a terminal failure only after observing the
exact requested ADS route running (including the inn destination), followed by a fresh idle failure/completion timestamp after its own start and no earlier than that latest running observation.
Old, future, missing or contradictory metadata, unrelated utility work, and uncertain IPC acceptance do
not authorize another repair. Older ADS status contracts retain conservative no-replay behavior.
ADS versions that report only the generic repair-then-inn mode cannot prove a specific inn destination;
those observations do not authorize automatic recovery for an explicitly selected inn.

When ADS reports a proven idle failure and durability is still low, DAD sends one more repair request immediately. ADS handles the NPC dialog and travel. DAD keeps the original 1200-second preparation deadline and its three initial attempts when ADS explicitly declines the request.

### Serial party invitations

Ordinary DAD LAN crews invite one missing member at a time in Slot2→SlotN order. This changes
recipient scheduling only: the original SameWorld/CrossWorld native selection and guarded alternate
branch on retries remain in force, including exact-instance handling. No CrossWorld-only policy is
forced on ordinary runs. Only authoritative party membership
advances the sequence; a successful native send does not. Already-present exact members are skipped,
and the remaining target is recalculated from each snapshot rather than a retained cursor.
Every recipient identity is frozen before the first serial send, including already-present members and later slots. Existing five-second retry guards, frozen identity checks, cancellation and coordinator wait/warning
behavior remain unchanged. This is not the debug test's 120-second deadline or GroupReady hold:
normal runs proceed to their configured duty once the exact group is ready.
Authenticated registered-island invitation contracts and alliance recruiting are unchanged.
This reduces concurrent invite dispatch but does not prove that a game-side stale invite cannot recur.

### Manual invite timing comparison (debug only)

Enable `/dad debug on` on every crew client, select a saved regular-party preset on its Slot1 coordinator,
and leave every selected character online, ready and solo, outside duties/queues. Stop schedules first.
The comparison uses the existing authenticated **Crew Formation** path and holds at **GroupReady**;
it never queues a dungeon. It rejects offline/registered-island/alliance rosters and does not persist
the test policy or change the saved preset. Requested jobs and character-load instructions are disabled
on the runtime copy for this timing comparison.
Formation-only requests keep module `None` through preparation and coordinator admission even when
the saved preset carries a roulette/dungeon task. Runtime cloning restores the formation flag before
normalization. The invite comparison also clears requested jobs from resolved preview rows, so scheduler
binding cannot restore them; ordinary presets retain their job preparation and task module behavior.

- `/dad test invites mixed`: legacy parallel alternating same-world/cross-world baseline, normal slot order.
- `/dad test invites cross`: cross-world Content ID only, normal parallel slot order.
- `/dad test invites serial`: cross-world only, one recipient at a time in Slot2→SlotN order.
- `/dad test invites reverse`: the same sequential test in SlotN→Slot2 order.
- `/dad test invites status`: local result; `/dad report` includes the bounded UTC timeline.
- `/dad test invites stop`: revoke the comparison and cancel only its exact owned formation using existing cleanup.

Each sequential step waits for authoritative membership, not a successful native return. Runs are capped
at 120 seconds including preparation; debug/plugin disable, reset and cancellation revoke their request-scoped
policy. After a successful test use `stop`, wait for cleanup and all members to be solo, then start the next mode.
No automatic cycling or fresh run occurs on reload. Existing identity, invitation freshness, prompt ownership
and five-second retry guards remain in force. Explicit comparison requests retain their selected strategy,
including parallel Mixed/Cross, rather than inheriting ordinary Serial selection.

Debug-enabled clients passively keep up to 256 in-memory invite events (no new disk logger). Reports distinguish
native send return, receiver invitation visibility/eligibility, response attempts and confirmed membership.
Native success is **not** proof of delivery. Export `/dad report` separately on the sender and receivers to compare
the same request IDs and UTC timestamps; no new automatic report collection or clock synchronization is provided.
Names and Content IDs are omitted from this new timeline; recipient numbers follow the chosen test order.
Real game/server cooldown behavior still requires a manual in-game comparison.

Window appearance offers **Auto / Picker / LCARS / Glassmorphism / Spatial / Cyberpunk** across Main, Mini, Settings and support windows. Picker and each new material keep independent Background, Controls and Text colours, with individual and palette resets. LCARS has separate background and three bar colours; its UI tones start muted, with one saved mute choice shared by Settings and LCARS titlebar speakers. Glass animation starts enabled, with a numeric speed control and three independently editable wave colours; wave editing also works with animation off.

DAD is a duty planner and multibox coordinator for FFXIV. Build reusable crews, ready the right characters,
assemble and verify parties, queue supported duties and roulettes, and chain proven presets into schedules.

Party recovery preserves the frozen run and inviter. If assembly is interrupted by a disband, another validated
JoinParty instruction can reopen acceptance after sustained safe solo proof; passive party loss does not.
Native InviteTime values identify invitations rather than order them, so a shorter invitation lifetime cannot
stall a new invitation behind an earlier larger value. Consumed invitation identities remain blocked, and
bounded `Party reassembly wait` logs expose the actual blocker. During managed LAN teardown, reachable exact
members clean up independently; a disconnected member or coordinator remains pending through logout/login queues
without party actions or a terminal schedule failure. Reconnect time pauses the 60-second native-mutation budget,
not the seven-attempt cap or eight-second command throttle. Exact returning identity and sustained authoritative
solo proof are required before finishing; contradictory identity still fails closed. Stop/cancellation remains
available while waiting. A completed duty is not queued again merely because cleanup is waiting for reconnect.
Managed LAN cleanup also keeps native timeouts and raced party-menu/dialog mutations pending instead of recording
a terminal participant failure. A 30-second mutation-free backoff precedes each fresh identity-checked pass;
each pass retains the seven-command, eight-second throttle and 60-second active budget. Native solo proof can
settle cleanup during backoff. Identity/authority/foreign-party contradictions still fail closed; Stop cancels
pending retries. An unresolved cleanup remains visibly blocking, never an invented successful completion.

Cold Duty Support starts open the native window before requiring initialized agent data. Opens are throttled
and initialization is bounded to 30 seconds. Saved Wake/relog NPC presets may prepare the exact offline character
when requested-job levels are unknown; fresh job and duty-level checks still precede execution. Explicit zero
or insufficient levels, invalid/limited jobs, ambiguous identities and Already-online-only policies remain
blocking. Proven offline LevelSeek targets still skip before logging in.

Saved presets and schedules have **Member shopping & final commands** rows. Each exact member can have an optional ADS list, an independent final slash command, or both. Empty choices are off. **Apply this row to all members** copies the choices to the displayed rows; each row retains its own identity and shopping credits. The shopping wizard also updates one member without replacing the others.

Final commands wait for the entire successful round and applicable shopping. A schedule waits for every preset entry and repeat. For a member appearing in several presets, the last nonblank preset command applies; a nonblank schedule command takes priority. Earlier members retain their captured client identity even if they are absent from the last preset. Global/preset completion actions also wait for that round boundary, with duplicate commands removed. Existing AutoRetainer delivery still follows verified shopping fulfillment.

Member choices and exact account/character/CID/session routing are frozen for the round. Existing single-shopper data, fulfillment credits and completed non-repeatable rows remain readable and migrate when member choices are saved. Sharing uses schema 5 and includes every member command in the existing import confirmation. Worker schema 5 is required for independent shoppers or final commands, so older workers reject the contract before running a legacy post-shopping command early. Remote clients require their existing remote-command permission. Acknowledgement confirms registered command submission; the external command's effect is not independently verified. Missing recipients, incomplete shopping, cancellation and uncertain delivery remain visible, and uncertain submissions are never blindly replayed after reload.

[Read the player-friendly Aethertek guide](DAD_AETHERTEK.md) for supported activities, setup, safety,
integrations, and everyday commands.

## What DAD does

- Plans repeatable solo or multibox duty runs from saved presets and role-based templates.
- Shows live readiness, blockers, queue state, reconnect progress, and scoped cancellation controls.
- Coordinates launch or relog preparation, requested jobs, verified party formation, and supported queues.
- Runs presets immediately or in ordered manual and daily-reset schedules.
- Keeps future planner lanes visibly separate from activities that have guarded live execution today.

Requested jobs use an existing matching job gearset first. If none exists, DAD can equip a valid base-class
gearset, equip the requested job's owned soul crystal from the Armoury Chest or inventory, then update that
gearset after observing the requested job. This covers every class-to-job promotion, including Arcanist to
Summoner or Scholar. The character must meet the game's job unlock and level requirements. If equipped inventory is
temporarily unavailable, DAD rechecks it within the five-second preparation window. A slot with a requested job waits
until the worker reports that job. If preparation fails, the readiness blocker shows the reason.

Schedules offer **Stay on visited world/DC between presets**, off by default. When enabled, successive
presets using the exact same character keep the existing Wake/relog takeover and AutoRetainer pause
between entries. A character change still releases that takeover and returns home as required. The
schedule releases retained ownership on completion, cancellation, failure or an unconsumed skipped entry;
fresh identity and readiness checks still apply to the next preset. The choice is included in schedule
cloning and sharing.

Cancelling an accepted LAN multibox run now keeps its exact client assignments until cleanup finishes:
stop the run-owned workers, disband through frozen Slot1, confirm every follower has left or is solo,
then release run contexts and scheduler wake ownership. Schedule Cancel reaches its exact active planner run;
new execution waits for cleanup acknowledgements. Missing or unsafe clients remain visible blockers, not a
reason to rebind identities or force a duty exit. Repeated Cancel does not restart cleanup, and cancelled
runs do not submit successful-round completion actions. This orderly Cancel boundary does not replace the
existing immediate emergency **Stop All** behavior or registered-island cleanup. Targeted automated coverage
and a plugin build do not establish four-client live acceptance.

Questionable leveling interruptions select a curated Duty Support dungeon automatically for the equipped class/job,
using its actual level, equipped item level and duty unlocks. Before reading item level, DAD equips recommended gear
and updates the valid current gearset once. Preparation errors or a five-second timeout log once and continue the duty
without retrying. Limited jobs (BLU/BST) cannot use NPC leveling. No saved preset is needed. Each request runs one dungeon;
Questionable requests another while below its quest target. Its stop request sends `/ads leave` once and DAD keeps
**Leaving duty** visible until exit and loading finish. A rejected leave stays visible as a blocker for manual exit.
In **Plans**, **Built-in leveling preset** creates an editable one-run preset for the current character and equipped job.
The standard route is automatic; Porta Decumana's cutscene route is available for manual selection only.

### WigglyQuest duty provider

Select **DAD** in WigglyQuest's **Plugins > Duties** section. FrenRider and ADS remain required.
`dad.Duty.ApiVersion() -> (int Major, int Minor)` returns `(1, 0)`, independently of the existing integer
`dad.ApiVersion`. The seven existing duty gates keep their names and signatures.
`dad.Duty.GetLastFailure() -> string` exposes configuration, preflight and runner failures; a new accepted run
or successful completion clears the last failure. Stopping alone does not erase a failure.

`LootTreasure`, `LootBossTreasureOnly` and `LootMethodEnum` are real in-memory compatibility values.
Bare, `DutyConfig.` and `Meta.` key names address the same values. Writes do not start work or save ADS settings.
Each accepted `Run` freezes the requested loot settings for that session and validates them through the companion
`ADS.Duty.ValidateLootPolicy` endpoint before queueing. The request is single-use: after a run or a terminal path,
write-only restoration updates compatibility readback without enabling another override. WigglyQuest's next
loot capture (`GetConfig` while stopped) followed by valid writes opens a fresh request. Reads alone do not enable
an override; reads/writes during an active run do not change its frozen policy. Initial values remain
`True`, `False`, `AutoDuty`; a restored run followed by a run without force publishes `"active":false`.
ADS reads `dad.Duty.GetLootPolicyJson()` only for the exact active territory/CFC. Completion, stop, failure,
replacement and disposal release the temporary policy. Current saved ADS preferences then take effect, including
edits made during the run; no saved chest or roll preference is overwritten.

WigglyQuest gearing's `True`, `False`, `AutoDuty` combination forces ADS chest collection and Need rolls with
native eligibility/fallback rules. `False` disables ADS chest collection; `Pandora` assigns chest opening to that
external provider without enabling it, and leaves ADS's saved roll policy in use. `All` includes ADS collection.
ADS cannot reliably identify boss-only coffers, so an ADS-owned `LootTreasure=True`/`LootBossTreasureOnly=True`
request is rejected before queueing with an IPC-visible explanation. Invalid values and an older ADS build also
reject the run; they cannot silently acknowledge forced loot.

`bareMode` means no preset pre-loop, between-loop or termination actions. Every direct DAD duty bridge run already
bypasses those preset hooks, for either flag value. Queueing, combat handoff and owned-resource cleanup still run.
The log records the flag and these semantics; the flag does not suppress loot-policy release.

Every duty bridge run, including unforced leveling, acquires FrenRider's existing native runtime settings overlay through
`FrenRider.Dad.ApplyQuestionableDutySettings`, using the DAD session ID as owner. Its supported fixed settings
enable ADS solo/four-player handoff at maturity 0 (10/2-second readiness delays), select ADS-managed departure
after 20 seconds, and suppress native completion/empty-party exits. `/ads leave` performs ADS's final-coffer sweep
and outstanding-loot wait before departure; 20 seconds is the request delay, not a deadline for finishing loot.
The matching owner is released on completion, stop, failure, replacement and disposal through
`FrenRider.Dad.ReleaseQuestionableDutySettings`. This overlay never saves a FrenRider profile. An unavailable or
rejected overlay refuses the bridge run before queueing and exposes the reason through `GetLastFailure()`.

`ContentHasPath` queries `ADS.Duty.GetMaturityJson(territoryTypeId, contentFinderConditionId)` for exact catalog identity. **Maturity 0 is blocked; 1, 2 and 3 are eligible in every QST mode**, including Duty Support, leveling, gearing and unsynced. No higher mode-specific threshold or support-level restriction is added. Missing, unreadable, invalid or mismatched maturity is unavailable, not permission to queue; update ADS if its query endpoint is missing. Direct `Run` rechecks maturity, and leveling filters ineligible candidates before selecting a duty. The Duty IPC debug status, diagnostics and bridge-start logs report the maturity and the reason for refusal. Clearance is recorded evidence, not a guarantee of completion. FrenRider's temporary threshold remains 0; DAD performs this QST eligibility check before entry.

Requires ADS 2.0.0.18 or later and a FrenRider build providing those existing native runtime-overlay endpoints.
The local regression replays WigglyQuest's duty, leveling, gearing and unforced-duty sequences on one DAD
instance, followed by the solo overleveled unsynced E sequence through the local-duty executor. In-game A–E proof runs, final-chest observation and DAD/ADS log excerpts remain unverified.

DAD marks duty-running FrenRider remote profile requests as duty-only. A compatible FrenRider receiver prepares an exported copy with Duty only selected while retaining saved profiles; formation-only requests retain the stored activation choice. The existing exact-duty enable endpoint also selects Duty only, and temporary overlays restore local mode/Run intent on release. This requires a FrenRider build supporting activation modes; it uses the existing profile transport and acceptance rules.

With the Questionable bridge enabled and **Use FrenRider** selected, entering a solo duty that exactly matches
Questionable's current quest step applies the temporary ADS settings and enables FrenRider once. This also works
when Questionable is paused at that step. ADS starts after FrenRider's existing ten seconds of continuous readiness;
loading, cutscenes and death reset that delay. `/fr off` remains stopped for the current entry; unrelated duties are
not enabled by this solo handoff.

## Appearance and compact mode

Hindi uses installed shaping fonts. The source now leaves other languages usable when the Hindi menu caption is unavailable, showing a disabled ASCII `Hindi (unavailable)` option. Required text for a selected Hindi UI still requires full validation; on failure, the readable status offers **Use English**, saving English only after an explicit press. Native verification and Linux/Wine acceptance remain pending for this change.

Settings owns shared colour, UI language, compact spacing and window transparency/fade; optional Main selectors change the same saved preferences. Main branding and Main/Mini Status titles use the packaged DAD icon in its original colours, including collapsed titles. Configure presets, crews and schedules through their existing pages; appearance choices retain run, job and crew settings.

The native Main titlebar provides colour and language controls; Appearance settings can also show Compact and Transparency shortcuts.
Settings mirrors these choices. They are saved in DAD's existing configuration and shared by
all its windows: English, Deutsch, Français, Español, Italiano, Русский, 日本語, 한국어, 简体中文,
Tiếng Việt, Português (Brasil), Bahasa Indonesia, Polski, Türkçe and हिन्दी.
Compact mode reduces spacing and row heights while keeping the Mini Status window separate.
Long translated groups wrap or scroll; stored crew identities, optional columns and run settings are retained.

Main/Home, Mini Status and Quick Commands follow the approved DAD regular/compact mockups.
Plan, Schedules, Crew, Clients, Status, Settings, guides, shopping/batch wizards, connection and
AutoParty windows retain their functional layouts with the shared typography, colours and localization.
Accent changes recolour decorative surfaces, fields and borders; success, warning and stop colours retain
independent meanings. Preferences default to `UiLanguage=en`, `UiAccentRgb=0xFFAF74` and `UiCompact=true`.

The UI uses bundled Selawik regular, semibold and bold fonts with Dalamud-owned CJK and game symbols.
Hindi uses Windows-shaped Nirmala UI text at the original font-role heights, including retained text editors.
Font loading or required-glyph failures appear explicitly; Windows font files are never distributed.
Native game font rendering and final mockup fidelity require mcvaxius's game screenshot acceptance.

Local plugin builds also require a compatible AethertekUI checkout, pinned to 0.3.7 in CI, at `../../aethertekUI` relative
to `dad.csproj`, SDK **10.0.201**, Windows x64 and Dalamud API 15. The existing DAD batch launcher enters
the library environment and builds the plugin directly. CI checks out the library separately using this
repository's read-only `AETHERTEKUI_DEPLOY_KEY`; its compiled library DLL is included in plugin artifacts.

## Integrated lifecycle verification

`Headless/Dad.Headless.csproj` compiles the same lifecycle services as the plugin and is driven by the standalone lab in
AutoParty's `src/AutoParty.LifecycleLab`. DAD instances run in separate processes with synthetic identities and temporary
runtime data. The lab substitutes game/native observations, IPC responses and the clock; production coordinator, worker,
queue, handler and update-order decisions remain shared. AutoParty's production registration, pairing, directory,
mailbox, security and SQLite services use a simulated Discord HTTP provider on loopback. No running game client or
Discord bot is needed. Virtual results do not establish live game or Discord acceptance.

The focused I305 fixtures seed coordinator routing after exact local and authenticated remote wake ownership is
acknowledged. Production presence and normal lifecycle updates run, but planner/scheduler admission and party formation
remain outside these fixtures. Ordinary Cancel stays held when a crashed member's party settlement is unproved;
explicit emergency Stop All verifies process cleanup without proving orderly party teardown. `unexecutedSteps` lists
unbound update callbacks, not coverage of startup phases.

Headless requires Microsoft.NETCore.App 10.0.14 or later on the .NET 10 branch, including its self-contained runtime pack,
for the native Brotli security fix. The plugin requires the same patched .NET 10 host and rejects startup before creating
services on an older or unsupported runtime. It uses the runtime supplied by Dalamud/XIVLauncher; rebuilding the DLL or
updating system dotnet cannot update that host runtime. Update Dalamud/XIVLauncher and restart FFXIV before loading DAD
on an affected host.

### Development prerequisites and checkout paths

- Clone both [DAD](https://github.com/McVaxius/dad) and [AutoParty](https://github.com/McVaxius/Autoparty).
  AutoParty is private; contributors need repository access and an authenticated GitHub checkout.
- Use Windows x64, PowerShell and a compatible [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
  AutoParty's `global.json` requests SDK `10.0.201` with `latestFeature` roll-forward and no preview SDKs.
- DAD's plugin, tests and headless executable require API 15 Dalamud development-reference assemblies, including
  `Dalamud.dll`, `FFXIVClientStructs.dll` and their companion assemblies. The default reference directory is
  `$env:APPDATA\XIVLauncher\addon\Hooks\dev`. If using another reference directory, set `$env:DALAMUD_HOME` to its
  absolute path in this PowerShell session. These are build references; the lab does not launch XIVLauncher or FFXIV.
- Restore needs access to NuGet and DAD's checked-in `.github/nuget` protocol package source. No global NuGet source
  configuration is needed.

Run **one** of the following path setups from the indicated repository root. These examples assume sibling checkouts;
replace the quoted companion path with its actual path if your layout differs. Keep both variables in the same
PowerShell session for the commands below; `Resolve-Path -LiteralPath` and quoted arguments support paths with spaces.

From DAD:

```powershell
$dadRoot = (Get-Location).Path
$autoPartyRoot = (Resolve-Path -LiteralPath '..\Autoparty').Path
```

From AutoParty:

```powershell
$autoPartyRoot = (Get-Location).Path
$dadRoot = (Resolve-Path -LiteralPath '..\dad').Path
```

Verify the selected roots before building:

```powershell
if (-not (Test-Path -LiteralPath (Join-Path $dadRoot 'Headless\Dad.Headless.csproj') -PathType Leaf)) {
    throw 'Select the DAD checkout root containing Headless/Dad.Headless.csproj.'
}
if (-not (Test-Path -LiteralPath (Join-Path $autoPartyRoot 'src\AutoParty.LifecycleLab\AutoParty.LifecycleLab.csproj') -PathType Leaf)) {
    throw 'Select the AutoParty checkout root containing src/AutoParty.LifecycleLab.'
}
```

### Build current development sources and run project tests

Restore and build both sides before using integrated results as evidence for source changes. Run these commands in
order and stop on a nonzero `$LASTEXITCODE`. Entering each checkout also applies its SDK selection rules.

```powershell
$packageSource = Join-Path $dadRoot '.github\nuget'
$nugetSource = 'https://api.nuget.org/v3/index.json'
Push-Location $dadRoot
try {
    dotnet restore '.\Headless\Dad.Headless.csproj' --source $packageSource --source $nugetSource
    if ($LASTEXITCODE -ne 0) { throw 'DAD headless restore failed.' }
    dotnet build '.\Headless\Dad.Headless.csproj' -c Debug --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'DAD headless build failed.' }
    dotnet restore '.\Tests\dad.Tests.csproj' --source $packageSource --source $nugetSource
    if ($LASTEXITCODE -ne 0) { throw 'DAD test restore failed.' }
    dotnet test '.\Tests\dad.Tests.csproj' -c Release -p:Platform=x64 --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'DAD tests failed; inspect the failures.' }
} finally { Pop-Location }

Push-Location $autoPartyRoot
try {
    dotnet restore '.\src\AutoParty.LifecycleLab\AutoParty.LifecycleLab.csproj' --locked-mode --source $nugetSource
    if ($LASTEXITCODE -ne 0) { throw 'AutoParty lab restore failed.' }
    dotnet build '.\src\AutoParty.LifecycleLab\AutoParty.LifecycleLab.csproj' -c Debug --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'AutoParty lab build failed.' }
    dotnet restore '.\tests\AutoParty.Tests\AutoParty.Tests.csproj' --locked-mode --source $nugetSource
    if ($LASTEXITCODE -ne 0) { throw 'AutoParty test restore failed.' }
    dotnet test '.\tests\AutoParty.Tests\AutoParty.Tests.csproj' -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'AutoParty tests failed; inspect the failures.' }
} finally { Pop-Location }

$lab = Join-Path $autoPartyRoot 'src\AutoParty.LifecycleLab\bin\Debug\net10.0-windows10.0.17763.0\AutoParty.LifecycleLab.exe'
$dad = Join-Path $dadRoot 'Headless\bin\Debug\net10.0-windows\Dad.Headless.exe'
```

For ordinary DAD work, select relevant DAD tests and lifecycle coverage for scheduling, coordination, workers, queues,
cancellation and recovery. For AutoParty work, select relevant `AutoParty.Tests` checks and lifecycle coverage for
registration, pairing, directory sharing, mailbox delivery, security, persistence and restart recovery. A focused
`dotnet test --filter` run can help during development; it does not replace the complete DAD Release suite required
below. Rebuild affected sources after changes. Shared lifecycle changes require `run all` in addition to relevant
project tests.

### CLI and browser lab

Use `list --json` to select scenarios from the current catalog's `components` and `coverage`. These examples exercise
one DAD queue flow and one AutoParty pairing/directory flow:

```powershell
& $lab list --json
& $lab run i305-queue-ready --seed 1 --json --dad $dad
& $lab run autoparty-pairing-directory --seed 1 --json --dad $dad
& $lab run all --seed 1 --json --dad $dad
& $lab ui --dad $dad
```

In the GUI, select `i305-queue-ready` and click **Run** for DAD, then select `autoparty-pairing-directory` and **Run**
for AutoParty. **Run All** runs the catalog. **Pause** stops at a virtual tick boundary; **Step** advances one tick and
stays paused; **Advance Time** advances one tick by the entered milliseconds; **Resume** continues. **Reset** cancels
the current run and clears session state. These controls act on virtual lifecycle tests. Inspect **Node states and
transitions**, **Assertions and outcomes**, and `unexecutedSteps` before claiming coverage. Synthetic participant inputs
are under **Scenario inputs / replay**; custom `preset` input is supported by `dad-direct-solo`.

**Export scenario + result** downloads replay inputs and evidence. To replay in the GUI, paste the exported JSON into
**Scenario inputs / replay**, click **Apply inputs**, then **Run**. For CLI replay, set `$replayFile` to that file's
absolute path and run:

```powershell
& $lab run --scenario-file $replayFile --json --dad $dad
```

Replay accepts a definition or a full export containing `definition`. Format 2 retains explicit time advances in
`definition.clockAdvances`; every required advance must be reached. The separate `clock` field records observed polling,
which can vary with asynchronous I/O. Legacy `tickMilliseconds` replay remains strict; export a fresh run for format 2.

Use `& $lab ui --no-browser --dad $dad` to start only the loopback server. Its startup JSON supplies the URL; `/` serves
the GUI and `/api/scenarios` serves the catalog. Stop a foreground server with Ctrl+C. Automation should stop only the
process it started. Results include aggregate `passed`, per-result assertions, build/node identities, substitutions and
unexecuted steps. Exit codes are **0** for passing verification, **1** for failed verification and **2** for invalid
invocation or an application error. Inspect expected versus observed assertions and errors, not just the exit code.

### Load the shared Codex skill

DAD maintains [.agents/skills/dad-autoparty-testing/SKILL.md](.agents/skills/dad-autoparty-testing/SKILL.md).
It supports ordinary development and regression verification from either checkout, including building and opening
the GUI. It resolves and verifies both checkout roots; supply the companion checkout location if it cannot be found.

1. **Work in DAD:** open the DAD checkout in Codex. Repository discovery loads the skill from `.agents/skills`, including
   when working in a subdirectory. Automatic selection is enabled for relevant DAD and AutoParty work.
2. **Work in AutoParty only:** after setting `$dadRoot` above, copy the maintained folder into your user skill directory:

   ```powershell
   $skillSource = Join-Path $dadRoot '.agents\skills\dad-autoparty-testing'
   $userSkills = Join-Path $HOME '.agents\skills'
   $skillDestination = Join-Path $userSkills 'dad-autoparty-testing'
   if (Test-Path -LiteralPath $skillDestination) {
       throw 'A skill already exists here. Review it before choosing to refresh or replace it.'
   }
   New-Item -ItemType Directory -Path $userSkills -Force | Out-Null
   Copy-Item -LiteralPath $skillSource -Destination $skillDestination -Recurse
   ```

   This user-level copy is available in AutoParty sessions without changing AutoParty. After updating DAD, refresh an
   unmodified copy with `Copy-Item -LiteralPath (Join-Path $skillSource 'SKILL.md') -Destination (Join-Path $skillDestination 'SKILL.md') -Force`.
   Review and reconcile local edits first. If an existing same-name skill is unrelated or customized, choose which
   installation to keep before replacing anything. Codex does not merge same-name skills; repository and user copies
   can both appear in selectors. DAD remains the maintained source. Restart Codex if discovery does not refresh.

Both installations support explicit invocation:

```text
$dad-autoparty-testing Verify my changes in this repository using the relevant project tests and integrated lifecycle scenarios.
```

See [OpenAI's skill discovery documentation](https://developers.openai.com/codex/skills/) for discovery locations.

### Supplied portable package

When supplied, extract `AutoParty.LifecycleLab-win-x64.zip` and run `AutoParty.LifecycleLab.exe` from the extracted
folder to open the GUI. Keep its adjacent `dad` folder and all other bundled files. The self-contained Windows x64
package needs no SDK, separate Dalamud reference installation, Discord setup or game client. It automatically finds
`dad\Dad.Headless.exe`; no `--dad` argument is needed:

```powershell
.\AutoParty.LifecycleLab.exe list --json
.\AutoParty.LifecycleLab.exe run i305-queue-ready --seed 1 --json
.\AutoParty.LifecycleLab.exe run autoparty-pairing-directory --seed 1 --json
.\AutoParty.LifecycleLab.exe ui --no-browser
```

A supplied package verifies its bundled revisions. Rebuild both development sources and pass `--dad` as above to
verify current working-tree changes; an older package does not test those edits.

## Build

```powershell
$packageSource = (Resolve-Path -LiteralPath '.\.github\nuget').Path
$nugetSource = 'https://api.nuget.org/v3/index.json'
$package = Join-Path $packageSource 'Dad.AutoParty.Protocol.0.2.0-preview.8.nupkg'
$expectedHash = '57180c2d3641cfaa664d4bff9acf5196e1fab72eef8d31e70116dab9f5f4a650'

if (-not (Test-Path -LiteralPath $package -PathType Leaf)) {
    throw 'The vendored Dad.AutoParty.Protocol package is missing.'
}

if ((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash.ToLowerInvariant() -ne $expectedHash) {
    throw 'The vendored Dad.AutoParty.Protocol package hash does not match this source revision.'
}

dotnet restore .\dad.csproj -r win --locked-mode --source $packageSource --source $nugetSource
dotnet restore .\Tests\dad.Tests.csproj --source $packageSource --source $nugetSource
dotnet build .\dad.csproj -c Debug -p:Platform=x64 --no-restore
dotnet build .\dad.csproj -c Release -p:Platform=x64 --no-restore
```

DAD pins [ECommons 3.2.1.15](https://www.nuget.org/packages/ECommons/3.2.1.15) for its stateless Party Finder
addon-readiness wrappers and UI-input helpers. DAD does not initialize the ECommons global service layer or use its
signature-dependent paths. The separate DAD-owned Party Finder preset loader resolves one fail-closed recruitment-editor
refresh function through Dalamud's game-interop service. ECommons is maintained by NightmareXIV and its contributors.

The build requires the current API 15 Dalamud development assemblies. Set `DALAMUD_HOME` to that directory when they are
not installed at the normal XIVLauncher development-hook location. Restore uses the checked-in AutoParty package and the
public NuGet feed explicitly; it does not require a machine-global AutoParty source. The committed lock file contains both
the base framework graph and the `win` runtime target required by the locked `-r win` restore.

## Test

```powershell
$packageSource = (Resolve-Path -LiteralPath '.\.github\nuget').Path
$nugetSource = 'https://api.nuget.org/v3/index.json'
dotnet restore .\Tests\dad.Tests.csproj --source $packageSource --source $nugetSource
dotnet test .\Tests\dad.Tests.csproj -c Release -p:Platform=x64 --no-restore
```

Run the complete unfiltered Release suite locally before publishing. The current CI workflow restores, builds and
packages the plugin; it does not run the test suite.

## Crew and persistence

- The top of Plans now has **Crew Tools** for deliberate party-only work from the selected saved preset. It shows the
  frozen/effective preset, resolved regular-versus-alliance mode, live state, and first blocker. Once the selected roster
  is structurally valid, **Create group** submits one in-memory formation request immediately. Offline, busy, post-AR,
  and relog readiness then wait in the ordinary scheduler instead of disabling the button. The request is single-active,
  is not persisted across restart, and does not change the saved preset. Leveling Mode uses only its compiled first
  effective child.
- Formation uses the exact number of selected primary crew slots even when the preset's duty or roulette normally expects
  a larger queue party. Missing or ambiguous identities, duplicate accounts/characters, invalid requested jobs,
  incompatible wake policy, exact Slot1 authority, dependency, transport, scheduler-conflict, and cancellation guards
  remain fail-closed. The Coordinator is the orchestration control plane and does not need its account or character in
  the crew. Ordinary Plan and Schedule validation still require their normal duty, roulette, queue, and stop policy fields.
- A regular crew starts the existing coordinator with only the runtime request's formation-only flag enabled and holds
  the verified party at `GroupReady`; it never queues. An effective preset with at least one resolved character in each
  of Alliance A, B, and C uses the existing private alliance PF path: Create once, wait for the exact owned listing,
  Grab once, then finish only after exact subgroup verification and recruitment-only cleanup. It never queues or automatically disbands
  the alliance.
- The exact frozen first primary slot is the party leader, inviter, queue executor, alliance PF host, and managed teardown
  authority. A remote Slot1 follows its saved wake/relog policy, receives the authenticated assembly request, and returns
  its authoritative PartyList for coordinator verification. Slot1 identity is fail-closed across worker, account,
  character, and Content ID; either executable invite-authority setting resolves to that same slot.
- With **STOP: Target level**, the bottom target applies only to the first selected primary character when that row is
  blank. A target on that row overrides the bottom value; every other nonblank row target is additive, and DAD stops or
  skips only when all resolved targets are proven. **Any** requires the loaded character's live current job and level,
  while a selected job reads that job's ledger. Missing evidence and observed levels 0 or 1 remain unknown and continue
  under the existing safety cap. DAD freezes the exact effective LevelSeek rows and resolved targets before wake/relog,
  then re-evaluates both after exact readiness and requested-job acknowledgement, before planner dispatch. It refreshes
  the same target evidence after each completed run.
- **Disband** routes a held regular Crew Formation through the exact frozen roster. Slot1 receives the guarded disband
  first; after its terminal response, every follower independently leaves or proves authoritative solo state. DAD waits
  for every exact worker and reports one partial failure naming all affected slots instead of treating Slot1 alone as
  complete.
  When no Crew Formation is active, it first freezes the current authoritative party membership and requires a stable,
  out-of-duty, out-of-queue state, at least two nonzero members, and proven local leadership. Existing seven-attempt,
  fresh-prompt, unexpected-member, and sustained-solo safeguards remain unchanged.
- Home includes a one-step **Name this DAD** guide. It gives the immutable local client account a meaningful alias;
  normal crew choices show the alias only, while the session-only **Details** checkbox also shows the stable ID.
- Crew account tools list each account's characters, can show every matching roster row by clearing secondary filters,
  and forget remote account copies immediately with Ctrl+Shift. **Build Connected Crew** uses current participant
  projections and suppresses the mirrored local worker while retaining distinct remote sessions.
- Character Profiles and launch-profile scaffolding remain operational but are visible only with Debug UI enabled.
  Per-row account assignment controls are not part of the normal Crew browser; the assigned/unassigned filter and
  existing compatibility contracts remain available.
- Configuration schema v12 retains the v4 removal of serialized remote profile catalogs. Online remote catalogs are
  session-only and reconcile every 60 seconds; durable per-account character profiles stay in their separate account JSON
  files. Passive roster learning coalesces disk writes, and Crew projections/filter results are revision-cached. Schema-10
  migration preserves registration, protected identity/mailbox references, epochs, keys, active and revoked routes,
  transcript hashes, grants, listings, bindings, Crew data, ordinary Plans/Schedules, Fleet Matrix, LAN, and unrelated DAD
  behavior while removing only obsolete pending one-sided pairing and confirmation-code state. Schema 9 and older retain
  the existing fail-closed AutoParty reset and former-token cleanup path.
- Shared configuration changes are coalesced at the end of the framework update after a 250 ms quiet period, with a
  one-second maximum delay. Storage failures stay outside window drawing, retry on a bounded cadence, and surface a
  memory-only warning with an explicit **Retry save** action; disposal makes one final write attempt.
- Per-account files load independently, so one corrupt account is reported and skipped without hiding later valid
  accounts. Required writes use a unique same-directory temporary file and atomic replacement; a failed write restores
  the prior in-memory account snapshot and revision. Account merge controls and CLR merge surfaces no longer exist;
  delete, forget remote copies, clear-all, and history behavior remain available.
- Durable run history keeps at most 50 compact completion snapshots. Status, timing, task/stop progress, step results,
  warnings, and scheduler failure evidence remain visible while requests, participants, leases, executor state, client
  and session IDs, and authority endpoints are removed from saved history.

## Central AutoParty bridge

### Test AutoParty with another DAD

This is a regular-user test with two participating DAD owners. You need compatible DAD/AutoParty versions, access to
the configured Discord server and its AutoParty bot, bot DMs enabled, and one character per owner that can party with
the other (compatible world/data centre, available outside duties, and free to join a party). Enable DAD and allow it
to automate each participating character; each character must be available in that owner's Crew roster. You do not
need to create a Discord bot or enter a bot token. Synthetic endpoint aliases below are **DAD Alder** and **DAD Birch**.

Open `/dad` and use the prominent AutoParty button beneath its header, or open `/dad autoparty` directly:

- **Red — AutoParty: Finish Discord setup** opens **Setup**, including while activation is pending.
- **Yellow — AutoParty: Pair with another DAD** opens **Pairing & sharing** after registration is active.
- **Green — AutoParty: Setup complete** opens **Party** when at least one pairing is active. Green means setup is
  complete; check the separate enabled/connection status and peer availability before use. An offline peer or disabled
  AutoParty does not erase completed setup. Opening the window does not enable AutoParty or start party formation.

1. **Register each DAD in Discord.** In **Setup**, enable AutoParty, enter an endpoint alias, and select
   **Generate registration challenge**. **Copy challenge**, then use the bot's `/autoparty register` command in the
   configured Discord server with the complete challenge. Copy the bot's complete bootstrap DM reply (or its raw
   `APB1` token) into **Encrypted bootstrap DM** and select **Import bootstrap**. Repeat on the other DAD, using its own
   challenge and reply. Expected: both report **Registration Active** and mailbox **Ready**. Import alone is pending
   activation; wait for the signed exchange to complete before pairing.
2. **Exchange fingerprints both ways.** In **Pairing & sharing**, DAD Alder copies **Your pairing fingerprint** to
   DAD Birch; Birch pastes it into **Peer pairing fingerprint**. Birch also copies its own fingerprint back to Alder.
   Each owner verifies that the peer fingerprint is current, chooses **This character** (while on the test character)
   or **One selected character** under **What this DAD shares**, and selects **Submit pairing**. Expected: after both
   submissions, each sees the other under **Paired DADs** as **active, online**. The first submission waits for the
   reciprocal one. Leave the separate collapsed **Community Available** section alone for this private test.
3. **Refresh and choose the two characters.** On both DADs, open **Party** and select
   **Refresh paired DAD character lists**. Wait for its result; refresh has a normal 60-second cooldown. Expected:
   shared characters from the other owner appear. On the DAD initiating the party, select its local character and the
   other owner's shared character; choose a permitted job if offered. In the selected order, use **Up**/**Down** so
   the intended inviter is labelled **Party leader**. Select only these two participants for this test.
4. **Create and inspect the party.** On the initiating DAD, select **Create party** once. Expected: the formation reaches
   **RegularGroupReady**, and both owners see the two intended characters in the actual in-game party, with the chosen
   leader. Check membership on both clients. **Create party performs formation only**: it does not queue or run a duty.
5. **Disband and inspect cleanup.** On the same DAD, use **Disband party** in **Party** once the exact formation is ready.
   Expected: guarded teardown finishes, the formation reaches **Completed**, both characters are out of that party,
   and temporary participant control/profile changes are released or restored. Verify this on both clients; an accepted
   request or a quiet queue alone is not evidence of cleanup. Disband refuses a party DAD does not own.

**Owner Stop** is always above the tab content. It immediately vetoes local AutoParty work and stops owned work; use it
when you need to stop automation. It is separate from the normal **Disband party** test and is not proof that in-game
party cleanup has completed. Check both clients after stopping.

If a step does not complete:

- **Closed DMs:** enable DMs from the configured server after `registration-dm-unavailable-enable-dms-and-retry`, then
  retry `/autoparty register`. The server's `registration-bootstrap-sent-check-dms` response is not the bootstrap token.
- **Pending activation:** keep AutoParty enabled and wait for mailbox connectivity. Pairing stays locked until Active
  and Ready. If the bootstrap expires or recovery is offered, use **Recover registration** and import the replacement DM.
- **Expired fingerprints:** they last ten minutes. Exchange the current fingerprints both ways and submit again; use
  **Regenerate fingerprint** or **Cancel attempt** for the current attempt as needed. Old copies will not pair.
- **Offline peer:** both owners should enable AutoParty and wait for their mailbox to become Ready, then refresh again
  after the cooldown. Active pairing survives offline periods, but offline peers expose no usable shared characters.
- **Missing characters:** confirm each owner's Crew roster and private sharing choice include the test character, that
  it is connected with a combat job, and that both owners refreshed. Clear the directory search. Check the refresh's
  published/received counts and local sharing status in `/dad`; Community Available does not widen private sharing.

The latest action result stays above the tabs; expandable **Diagnostics** retains technical codes for troubleshooting.
Visual layout and this live Discord/game test require separate acceptance; headless lifecycle results do not establish them.

### Bridge behaviour and protocol details

- AutoParty remains explicit local opt-in. One centrally operated service owns the Discord application, commands, Gateway,
  and webhook provisioning. DAD users create no bot, enter no token, and supply no Application ID. Local, LAN, public IPC,
  Plan, Schedule, Crew Formation, queue, and teardown behavior continues normally while AutoParty is disabled or unavailable.
- `/dad autoparty` generates a signed `APR1` registration challenge. Enable bot DMs, submit the complete token with the
  central bot's `/autoparty register` command, then paste either the raw endpoint-encrypted `APB1` bootstrap or the bot's
  exact complete `registration-bootstrap-ready` code-block DM into DAD. The guild response is only
  `registration-bootstrap-sent-check-dms`; the single DM has no attachment. If DMs are closed, enable them after
  `registration-dm-unavailable-enable-dms-and-retry` and retry; central provisioning is fully rolled back first. The
  bootstrap pins the relay identity and bot-provisioned UPLINK/DOWNLINK webhook mailbox; the route remains fail-closed
  until DAD and the relay complete the first signed epoch exchange. The bootstrap DM input is ordinary visible text, and
  the window keeps pairing and directory requests disabled while relay acknowledgement is pending. Extra prose, partial
  or multiple tokens, legacy registration packages, replay, expiry, tamper, and wrong-recipient input are rejected.
- A background REST adapter performs exact webhook-message fetch/edit, bounded `AP5` fragments, acknowledgements, retry,
  expiry, epoch rotation, and signed presence. Every protected mailbox credential records its originating protocol and
  requires exactly two UPLINK plus two DOWNLINK message references with one matching generation. It polls those pages
  every 10 seconds while idle and every 2 seconds while transfer, partial assembly, delivery, or acknowledgement work
  exists. It batches only contiguous fragments from one delivery below the 1,900-character ceiling, advances cursors only
  through gap-free receipts, consumes
  UPLINK acknowledgements before publishing, writes acknowledgements back to the slot matching their direction, and sends
  presence immediately at startup and every idle 10-second cycle. Network work stays off the Dalamud framework thread;
  framework updates consume bounded immutable snapshots. `IAutoPartyTransportAdapter` and the existing LAN/public IPC
  contracts are unchanged.
- The Discord transport channel is private machine infrastructure and explicitly denies `View Channel` to `@everyone`;
  the central service validates bot access before provisioning and never changes permissions. DAD neither reads nor
  depends on channel visibility. Its AutoParty window reports registration/connection state, last mailbox exchange,
  queue/epoch health, and operation results. Discord administrators may retain access, but encrypted AP5 frames are not
  notifications or an audit trail.
- Each DAD displays one read-only signed `APP1` pairing fingerprint with copy, regenerate, and exact cancellation controls.
  Each owner pastes the peer fingerprint, chooses an independent private sharing scope, and submits as local approval.
  The first reciprocal intent is silent to the peer; the inverse atomically establishes both routes. The fingerprint is
  stable while waiting, expires after exactly ten minutes, and is replaced after success, expiry, or acknowledged
  cancellation. Peer clipboard text is discarded after validated submission. Pairing may cross allowlisted guilds.
  Normal pairing and directory labels use endpoint aliases or **Paired DAD**; copyable internal island IDs are available
  only with `/dad debug`. Registration and active pairing survive ordinary same-protocol DAD and central-service restarts.
  Current reachability does not: each DAD starts offline until the central service accepts genuinely new authenticated
  activity, and more than
  60 seconds without accepted activity means offline. Active paired islands remain visible as online or offline; an
  offline island exposes no cached usable listings or route choices. Each endpoint independently shares one checked local
  character, selected checked characters, or all characters for that peer.
- A protocol bump automatically invalidates the mailbox registration and every pairing trust relationship. On startup, a
  missing or mismatched mailbox protocol stamp causes DAD to best-effort delete the protected credential and immediately
  clear registration IDs, epochs, relay trust, pairings, pending operations, grants, listings, routes, deauthentications,
  and pairing attempts even if file deletion fails. DAD advances its state generation and returns directly to ordinary
  new registration without a reset panel. It preserves the enabled setting, protected endpoint identity/keypair, owner and
  island IDs, fingerprint, alias, Crew identities, and local sharing preferences. Generate a fresh challenge, register,
  import the new bootstrap, and establish fresh reciprocal `APP1` pairings.
- Private directory rows carry registered route identity, the effective share mode and policy hash, plus opaque character
  handles/placeholders, permitted jobs/activities, availability, revision, and expiry. After a paired page arrives, DAD
  requests `CharacterName@World` labels directly in batches of at most 16 handles through the existing signed,
  X25519-sealed peer route. Decrypted labels remain in a process-local overlay tied to the active pairing and exact listing
  revision/expiry; the persisted directory and unpaired Community listings remain opaque. Content IDs and native invite
  locators appear only in short-lived endpoint-encrypted proposal traffic and remain in memory; they are never saved into
  Plans, Schedules, Fleet Matrix, logs, or public IPC.
- The planner and main window share one nonblocking paired-directory refresh. It refreshes the source roster, publishes
  every current authorized chunk and waits for all positive receipts, then issues a dedicated directory query and applies
  only complete validated pagination. The result reports accepted published characters and distinct actionable received
  characters; timeout, cancellation, reset, deregistration, and disposal remain terminal and truthful. The main button is
  disabled while processing and enforces the in-memory 60-second end-to-end cooldown.
- **Community Available** is a separate, default-empty selector for specific local characters. Its selected rows can be
  displayed to same-guild requesters, but cannot be selected, bound, or executed until the requester signs an exact
  policy access request and the relay returns the same short-lived endpoint identity attestation to both DAD islands.
  An active bilateral pairing always uses its private character policy instead of this community scope. Listing ownership
  and guild membership alone never establish a route.
- Saved remote slots keep opaque shared-identity tokens. At run admission DAD creates a new runtime-only proposal and sends
  authenticated registered-island commands while local slots stay on the LAN worker path. The sender advances each remote
  stage when its command is accepted; it does not request or wait for remote execution or completion receipts. Relay-control
  receipts and transport-fragment acknowledgements remain unchanged. Slot 1 remains inviter and queue authority.
- Receiving islands authenticate the frozen proposal and command locally, then run Form, Queue, and Settle against their
  production runtime truth without emitting operation receipts. The retained synthetic execution facade is constructed
  only by unit tests.
- **Create party** builds one in-memory formation-only group from selected local characters and current paired/community
  listings and submits it through existing Crew Formation. **Disband party** uses the guarded teardown for that exact active
  AutoParty formation, then settles/restores remote participants. Plans and Schedules use the same proposal/session path and
  continue through the normal duty lifecycle; no third scheduler or saved crew is created.
- Successful, failed, timed-out, and operator-cancelled registered-island runs send authenticated endpoint Cancel and Restore
  commands and advance when each command is accepted, without execution or completion receipts. Teardown locators remain
  encrypted and memory-only. Restore reports profile restoration only when a profile was actually applied.
- Local deauthentication immediately vetoes new work, ends affected sessions, removes peer routes, and sends a signed
  monotonic revocation. Deregistration is a signed receipt-first exchange before local mailbox cleanup. **Owner Stop** remains
  the immediate local veto, and delayed relay traffic cannot restore trust.
- P1219 remains implemented; the current public DAD version is `0.5.0.12`. This work does not claim a Discord smoke test,
  service operation, publication, or live FFXIV-client verification.
- `/dad fleet` opens the local Fleet/Crew Matrix. Its exact-schema TSV inventory is capped at 160 rows and protects
  spreadsheet formula prefixes; ordered Crew Sets are capped at 40 parties with eight members each. Reusable blueprints
  generate deterministic ordinary DAD Plans and manual or daily-reset Schedules through a non-mutating preview.
  Applying is separately disabled by default, refuses active DAD/Scheduler/Schedule work and unowned ID collisions, keeps
  queue authority local, updates Plans and Schedules as one revision, and stores one durable exact-undo snapshot.
- **GBR Gather Party** is an activity in the existing preset editor. Select directly connected DAD clients, then
  import a GatherBuddyReborn exported list or Teamcraft quantity-first text, or add MIN/BTN materials with the
  searchable item picker. Each row has an editable combined target, carried stock, remaining quantity and per-slot shares.
  **Refresh carried stock** reads the selected clients; **Even split** replaces edited allocations with an even split,
  and **Clear list** removes the list. Existing carried stock counts toward the target; retainers and other storage do not.
  Start refreshes stock and eligibility before freezing orders. For a target of 1,000 with no existing stock, three
  eligible clients receive 334/333/333. With starting stock 100/50/0, the 850 deficit splits 284/283/283 and each native
  GBR target becomes starting stock plus its share: 384/333/283. Edited shares must total the current deficit.
  Workers gather independently without forming or disbanding a party or preparing combat gear. Supported timed-node
  waits stay active. Each client needs a compatible loaded GatherBuddyReborn with IPC v2 and access to its assigned
  gathering locations. Stop independent GBR work before starting; DAD temporarily replaces enabled list selections
  with its owned finite list and restores only the selections it changed on cleanup.
  Progress and completion require actual carried counts; a native toggle or status message is insufficient.
  Orders never redistribute or replay automatically. A missing worker leaves its share unfinished; dispatched
  survivors may finish their own shares after coordinator loss, but cannot declare whole-group success. Stop only
  releases DAD-owned gathering. Failed cleanup remains visible and blocks another assignment until a later explicit
  Stop succeeds. Registered-island/AutoParty gathering is unsupported. Preset sharing preserves targets, preferred
  nodes and edited allocations. Current verification is synthetic lifecycle/adapter coverage; native GBR, timed-node,
  multiclient and game-window acceptance remain unverified.
- `/dad batch` (also **Open Batch Preset Wizard** on Plans) opens a separate session-draft generator for ordinary
  local Plans and Schedules. Choose ordered rotating account lanes and exact Active characters, ordered anchor
  account lanes with one exact character per named DC pool, non-overlapping DC groups and crew counts, then one or
  more existing Plan templates. Preview deterministically zips the same crew index across rotating lanes, appends
  anchors, reports shortages/unused rows and out-of-pool anchor warnings, blocks duplicate names/IDs and output above
  512, and never mutates the source templates. Apply appends the frozen preview as one configuration mutation only
  while DAD/Scheduler/Schedule mutation is safe. One session-only exact Undo is available until any Plan or Schedule
  changes; drift refuses Undo instead of overwriting newer work. Per-template Schedules are pool-major; the optional
  combined Schedule is pool, crew, then template order. A `DailyReset` template may set **Daily** on every generated
  primary row; leaving that option off preserves the template's existing row flags.
  For a four-account roulette setup, select two rotating accounts and two anchors with exact per-pool
  choices. **Use all matching characters** optionally derives each pool's crew count from its smallest selected
  rotating lane; excluded characters stay excluded, extras are reported unused, and an empty lane blocks generation.
  Manual counts remain available. **Keep template account slots** is initially selected when a chosen template has
  exactly the selected account set: each account retains its own slot, job, role and options regardless of lane order.
  Ambiguous or changed account mappings block Preview; unchecking uses the original rotating-then-anchor order.
  Expand a generated Plan in Preview to review its exact characters, slots, jobs and roles before Apply.
  The existing reward probe remains
  unchanged, so no checked rows means no probe and any
  unchecked, unknown, not-received, stale, contradictory, or unproven result still runs the ordinary preset.
- With `/dad debug` enabled, saved preset rows expose an explicit Alliance `A` through `G` assignment. Substitutes inherit
  their primary row; A-C remain required with one to eight effective characters each, optional D-G accept up to eight
  each, and a preset may contain three to 24 total.
  Status > Readiness > **Alliance Party Finder** validates a concrete selected preset and exact Alliance-A Slot1 host.
  **Create party** opens one private cross-world three-group recruitment for The Labyrinth of the Ancients on that local
  or authenticated remote worker; only after Slot1 reports its owned listing open does **Grab dads** dispatch every
  unresolved non-host target concurrently through the authenticated hub. Receivers open Party Finder only
  while hidden, select Private tab `2` and Raids category index `5`, and refresh once per retry cycle. DAD accepts exactly
  one standard or compact result list whose `OwnerNode` is visible and whose renderer storage is ready. For each visible
  renderer, DAD reads recruiter text node ID `28`, decodes its `NodeText` as a SeString, compares the plain `TextValue`
  exactly and ordinally with the Slot1 host name, and uses each bounded match's zero-based `ListItemIndex`. Missing,
  hidden, unready, ambiguous, unhydrated, differently cased, partial, and invalid rows send no listing callback; DAD waits
  under the existing five-second observation deadline instead of opening earlier unrelated rows. It opens the first
  matching row at or after its retained cursor and, after a same-name detail fails exact validation, closes it before
  trying the next matching row. Each requested row uses the exact ordered `[13, index]` then `[11, index]` group from the
  [raw callback source](Z:/logs/20260727.md:123): DAD validates the complete group, resolves `LookingForGroup` once, reuses
  that pointer, and fires both calls synchronously without lookup or observation between them.
  Integer-only callbacks retain the proven stack path; mixed subgroup callbacks retain a zeroed HGlobal `AtkValue` array
  with explicit null-terminated UTF-8 storage, and worker joining does not require ECommons global initialization. They
  accept only the exact leader and home world, Labyrinth duty, private flag, alliance mode, and three-party detail; listing
  comments are ignored. The exact detail is revalidated immediately before the one-shot A-G subgroup callback. Assignment
  A-G maps to zero-based selector and observed group indexes `0`-`6`; the callback is
  `LookingForGroupDetail`, `updateState=true`, payload `[12 + index, "Alliance X"]`, producing IDs `12`-`18`.
  B=`13` is user-observed; A=`12` and C=`14` through G=`18` are locally verified mappings only. A worker that enters
  recruitment mode or exposes the recruitment editor is blocked without callback retries or automatic cleanup.
  DAD requires no pre-existing Yes/No or private passcode prompt before that subgroup callback. Afterward, one fresh ready
  Yes/No may be acknowledged and clicked once before the private prompt, or a ready private prompt may appear directly and
  skip Yes. Simultaneous prompts and either visible-but-unready prompt send no callback and use the existing five-second
  retry. Revision 24's preserved acknowledgement flow then resolves only `LookingForGroupPrivate` and sends
  `[0, passcode]` with `updateState=true` once. It performs no further callback until a later snapshot shows that prompt
  gone. If the detail closed automatically, verification begins without a close callback; if a detail remains unready,
  DAD observes it without firing; and if it remains ready, DAD resolves it fresh and sends one raw signed `[-2]` with
  `updateState=false`, preserving the [captured callback values](Z:/logs/20260727.md:264). That deferred close must
  disappear before final exact subgroup verification, and early subgroup observation cannot bypass either acknowledgement.
  Transient search failures retry at a capped cadence until Stop, and a proven wrong subgroup is repaired only through
  guarded leave/rejoin.
  PF join, invite acceptance, participant departure, recruitment cleanup, and party teardown share one attempt-bound
  prompt rule: the prompt must be newly surfaced, visible, ready, operation-relevant, and still attached to unchanged
  frozen context. Unreadable or unmatched prompts fail closed. The global **Allow one fresh unproven prompt approval
  (unsafe)** setting is persisted and off by default; when enabled it permits only one fresh sole ready prompt for the
  current attempt, and every use emits explicit warning and audit evidence.
  Completion verifies every effective character, closes recruitment without disbanding the alliance, and never queues a
  duty. The preset's actual raid remains unchanged for the operator to queue manually afterward.
  Detailed local evidence is appended beneath
  `<plugin-config>\alliance-pf\logs`; native callback begin/returned markers contain only action, addon, ordinal, payload
  types, and update-state. The always-enabled **Check PFs** debug control writes a read-only UTF-8 addon-tree capture beneath
  `<plugin-config>\alliance-pf\diagnostics`; it may contain player or recruiter text and stays out of logs, hub/Discord
  transport, and public artifacts. Discord copies are deleted best-effort after completion or Stop. Creation clean-starts
  Party Finder by submitting only the fixed native `/pfinder` chat command and polls readiness at 250 ms. Current typed
  ClientStructs controls own Recruit Members/details and Submit; ECommons is limited to create-side stateless UI-input
  helpers. DAD dispatches Alliance, Raids, and the exact enabled Labyrinth row once each, requiring a later acknowledgement
  within five seconds after every action. If Alliance changes the stored group tab before the open editor reflects its radio,
  the same Create request closes conditions once. When typed Cancel resets `GroupTypeTab`, DAD restores Alliance tab `1`
  exactly once through its existing adapter and requires a later acknowledgement; this restore neither resends Alliance nor
  refreshes the preset. DAD then reuses or reopens the main PF window as needed, reopens conditions once, and requires the
  Alliance radio before continuing. A ready next action may dispatch on the next 250 ms poll. Duty selection lets the game
  populate the
  complete API-15 selector, including its opaque discriminator. DAD
  then captures the full current recruitment struct plus group tab and average-item-level state, overlays only the private
  passcode, API-15 cross-world byte `1`, no-duplicate-job setting, empty comment, Alliance A `3x8` membership, cleared stale
  members, and 23 unrestricted open slots, writes the full state once, and invokes one DAD-resolved editor refresh. The
  exact stored slot flags authorize unrestricted recruitment; the convenience checkbox remains diagnostic only. Objective,
  completion, language, loot, item-level, and opaque selector values remain game-owned. The
  implementation is source-adapted from PartyFinderPresets but does not discover, load, reflect into, call, or exchange IPC
  with that plugin. An unavailable refresh signature blocks before any agent write; an apply or refresh failure restores
  the complete original state. A mutation never advances the state machine by dispatch alone: a later snapshot must
  acknowledge the exact visible and stored editor state. A missing acknowledgement blocks that individual Create cycle
  without re-opening, redispatching, rewriting, refreshing, or submitting within the cycle. One **Create party** click may
  recover from the first pre-publication block only when condition `66` remains false: DAD runs the existing Stop-create
  close/reset path once, keeps the same request, preset, exact targets, and coordinator state, generates a fresh passcode,
  and runs the unchanged flow as final cycle 2. First-cycle success, an already-active recruitment, or Stop never starts
  cycle 2; a cycle-2 block remains blocked and never starts a third cycle. The conditions editor's temporary owner handle
  is never treated as publication authority. Success requires
  one Submit, the editor to close, full stored duty/password/group/slot/comment/open-slot-flag exactness,
  `UsingPartyFinder` condition `66`, and `ParticipatingInCrossWorldPartyOrAlliance` condition `84`; the opaque native PF
  owner handle may remain zero and is shown only as optional diagnostic data. Online-status row `26` is not recruitment
  authority. Creator solo/mutation safety applies only before
  Submit; later calls observe publication without another mutation gate. Exact success retains DAD ownership as
  `ListingOpen` and enables **Grab dads**; blocked, stopped, and unowned states keep Grab disabled.
  **Stop PF** beside Create/Grab uses DAD's existing Stop policy: it closes a pending or blocked editor or ends only DAD's
  owned recruitment through the acknowledged recruitment-only cleanup path; it never disbands or queues. Remote cleanup
  remains pending until the Slot1 host confirms that listing ownership is cleared, including when Stop races the first
  host response.
  Listing ownership is independent from the displayed PF state and survives Blocked/Stopped presentation until cleanup
  proves it cleared. Monotonic operation generations reject late asynchronous results; local and remote cleanup keep
  retrying within one fixed 60-second deadline, then surface terminal partial failure without hiding unresolved ownership.
  After that deadline DAD performs read-only, bounded-backoff observation only and clears the blocker when exact local or
  authenticated remote evidence proves that operator cleanup removed the listing.
  Stop and post-formation cleanup open the owned detail window, require a fresh
  recruitment-only confirmation, and acknowledge closure when condition `66` clears. Retained DAD ownership—not the
  diagnostic native owner handle—authorizes that cleanup.
  The local Create readiness row shows the first exact blocker and disables the button on Client Dads or any other failed
  prerequisite; rejected attempts remain visible and are audited.

## Trust

Use **Trust** in the main navigation for three separate workflows:

- **NPC leveling** balances the lowest eligible selected companions. Set an NPC target, optionally enable **Level my jobs too** with a separate player-job target, and choose the jobs DAD may use in each role. Multiple jobs per role are allowed. Jobs and companions already at their goals may support unfinished goals; each companion stops at its own cap.
- **Trust presets** save one player job, exactly three companions and a compatible dungeon. The dungeon list checks the whole party's roles, levels, unlocks and observed member eligibility. The saved group is kept exactly; an unavailable companion is never replaced.
- **NPC roster** shows the selected character's observed companions and compatible dungeons. Refresh levels on the client running that character. Unknown readings remain unknown, and observations stay with their owning character rather than being copied into presets.

Saving does not start a run. Save the setup or preset, then use **Start leveling**, **Run preset**, or **Schedule**. These use the existing presets, schedules, job/gear preparation and ordinary NPC executor. Automatic Trust leveling refreshes character-owned job and Trust observations after each completed run before choosing another party or declaring completion. General player-job leveling remains in **Plan**.

## Own-account Duty Support and Trust on Client Dads

Client Dads may start saved solo Duty Support or Trust presets and schedules containing only those presets for their own
stable account. Each preset must have one exact Slot1 character; any substitutes must stay on that same account.
This includes the existing local Wake/relog, requested-job, LevelSeek, repeat, cadence, cancellation and failed-entry
resume paths. A Coordinator connection is not required for a locally owned takeover; foreign takeover still yields
when its Coordinator disconnects. Mixed schedules, foreign/unbound accounts, multiplayer, templates, registered-island
identities, shopping-associated plans and non-preset queue jobs retain their Coordinator requirement.
This does not promote the Client to Coordinator, change hub ports or enable the global Local Only switch. Local NPC
execution continues to use its internal LocalOnly authority, with exact owner-aware roster validation.

For independent multibox leveling, keep each instance in the Client role and bind its saved presets to that
instance's own stable account ID, not merely a matching account alias. Select **Duty Support** or **Trust** with one primary
Slot1 character and party size 1. Build a schedule entirely from those saved presets; characters may differ between
entries as long as their account is the same. No shared Coordinator or port change is required for these solo runs.
Use **Wake/relog and run** for a saved preset, or **Run now** in Schedules. Keep the global **Keep runs on this client
only** setting off when using the normal typed Wake/relog pipeline. That setting is not the permission for Client
Duty Support/Trust and is not the same as the frozen solo request's internal `LocalOnly` authority.

Admission, queued-preset selection, automatic preset cadence, daily schedules and failed-entry resume all use the
same own-account policy. Missing or duplicate schedule references fail closed. If an active schedule becomes mixed
or loses its valid bindings, it stops with a visible blocker rather than dispatching Coordinator-only work.
Existing busy-run, party-formation, disband and cancellation-cleanup guards still apply. A locally owned takeover
must match the exact admitted run or its retained same-character schedule operation; this exception does not keep
a foreign Coordinator takeover alive.

If a Client cannot start, check the exact account binding and every schedule entry before changing transport
settings. Missing dependencies, stale or unavailable runtime truth, genuine character blockers and unfinished
cleanup still require resolution. After resolving an ordinary failed entry, use **Resume from failed entry** while
idle; cancelled schedules remain terminal. `/dad report` includes a diagnostic build marker, load time and process
ID to distinguish the running DLL from an older build. Review reports for personal data before sharing them.

## Operator status and cancellation

- A worker that temporarily loses post-AR/world readiness just before queue-leader admission can now return an exact
  **not accepted** readiness deferral. The Coordinator retains the same immutable command and already-accepted workers,
  rechecks at two-second intervals and waits only until the original participant-ready deadline (normally 300 seconds).
  Admission and native preparation still require fresh safety; no repair, queue or executor action is replayed while
  waiting. Wrong identities/jobs/roles, cancelled runs, payload collisions, contradictory/old acknowledgements and legacy
  untyped rejections remain failures. This handles the readiness race, not an unverified claim that NPC repair itself failed.

- New-run account binding excludes remote sessions explicitly marked Stale, even when an old plugin socket still
  routes. A current session is not made ambiguous by old heartbeat-timed-out instances of the same account. Two
  genuinely current sessions still block admission. Existing frozen-run discovery and exact cancellation retain
  their original session context; this does not redirect owned work, close connections or fabricate cleanup proof.

- A complete local game-client restart no longer leaves scheduler wake, early-job, reward-probe or coordinator
  process-owned cancellation waiting forever for the dead session. Transport retains bounded, in-memory evidence
  of the exact live local worker PID and process start identity. Only an offline route plus OS-confirmed original
  process termination (including PID reuse) retires that process-owned cleanup; it is not a worker acknowledgement
  and never redirects old commands to a replacement. Connection loss, same-process plugin reload, remote machines,
  missing evidence and access-denied process checks remain blocking. Native party teardown still requires its own
  guarded exact-roster proof; process death does not prove that the party disbanded. No cancelled schedule resumes
  automatically and no unrelated automation settings are rewritten.
- Stop All includes pending scheduler and coordinator cancellation in its completion decision, not just current
  worker and takeover replies. Repeated acknowledgement polls retry retained cleanup without replaying broad Stop
  All mutations. Unresolved cleanup stays visibly pending/partial instead of claiming success from current clients.

- `/dad status` keeps its existing behavior and prints the live shell report to chat.
- `/dad mini` toggles a compact, manually opened status window. It renders cached authority, run, scheduler,
  slot, queue, worker-heartbeat, failure, and Stop-all acknowledgement state without polling peers from Draw.
- `/dad quick` or `/dad qp` opens a session-only Coordinator panel for sending one registered, single-line slash
  command to one or all currently connected Client DADs. The **Allow authenticated Coordinator registered commands**
  setting defaults to on in new configurations. Saved choices are respected. The same setting governs Quick Commands,
  configured character-load commands, and per-member final commands.
  There are no key hooks, chat injection, retries, saved commands, or command history.
- The main activity banner, Status > Current Activity, and mini status project active scheduler work and active
  schedule/inter-entry work as `Running` when no DAD run is busy. This is display-only: runtime truth, authority,
  advancement, locking, cancellation, and transport behavior continue to use their existing state.
- An active Schedule shows the same `Running now` cursor in Status and in Schedules > Cadence & Actions:
  schedule and preset names, current entry/total entries, and current repeat/entry repeats. When the saved
  definition cannot supply a total, DAD omits that denominator instead of guessing.
- A blocked Schedule entry caused by an ordinary entry failure or coordinator/plugin reload can be resumed only
  through the operator's **Resume from failed entry** action. DAD creates a new run at the exact persisted cursor,
  retains prior history, and requires all clients and DAD/scheduler work to be idle. Reload abandonment never replays automatically.
  Cancelled runs remain terminal and cannot be resumed.
- Before blocking, a scheduled premade duty or daily roulette may make **one additional attempt per entry/repeat**
  when the exact queue leader proves an exit without matching `DutyCompleted` after the ten-second grace period.
  This is not a generic timeout retry. The failed attempt remains failed and does not increment completed entries.
  An accepted planner handoff is recognized even if the schedule tick still reports `WaitingForScheduler`.
  Recovery validates the exact frozen request, job, schedule run/revision, entry, group, index and repeat before
  projecting that boundary for the existing teardown checks; it does not advance or rewrite schedule bookkeeping.
  Before releasing the failed run, DAD uses guarded Slot1 disband plus exact follower leave/solo proof on every slot;
  failed cleanup or a five-minute teardown deadline blocks recovery. Thus a satisfied level/daily preflight can skip
  safely without leaving the previous party behind. Ordinary skips do not disband unrelated parties.
  DAD persists the consumed retry budget, waits for acknowledged cleanup and fresh safe readiness of every original
  worker/account/character/Content ID, then uses a fresh ordinary scheduler request. Level-target and enabled daily-reward
  skip checks run again, and normal party assembly runs if still needed. Recovery readiness is bounded to five minutes
  after reservation. Changed identities/duty/authority, Cancel, unrelated failures and already-partially-completed run loops
  do not auto-retry; another failure stops. Explicit resume does not replenish the entry's automatic budget. See
  [the schedule recovery guide](DAD_AETHERTEK.md) for the exact scope and exclusions.
- Scheduled worker commands with `TimeoutSeconds <= 0` have no outer command deadline and remain active until explicit
  cancellation or an executor/queue-pulse result completes them. Positive values begin at worker execution start and
  clamp to 30–7,200 seconds through preparation and queueing. After `Duty`, `Msq`, `DutySupport`, `Trust`, `PremadeDuty`,
  `DailyMsq`, `Mogtome`, `Commendation`, or `CustomDuty` proves duty entry, that outer deadline retires for the command;
  explicit cancellation and executor completion, abandonment, instance limits, and exit grace remain authoritative.
  Non-duty/task lanes retain the finite deadline; coordinator waits, IPC, scheduler advancement, and level-target
  skipping are unchanged.
- Worker commands are validated before serialization and immutable registration. One run owns all active and pending
  commands at a time; same-run work stays FIFO, cancellation drains that run completely, and historical duplicate status
  is returned without replacing the current globally visible worker state.
- Automatic schedule admission occurs only on the Coordinator and only while every conflicting scheduler/run/worker,
  queue, PF, formation, takeover, and cleanup owner is idle. Cadence advances only after admission or an explicit consumed
  skip; DAD performs fresh strict request validation immediately before dispatch. Cancellation and reward-probe cleanup
  retain their original acknowledgement deadlines and block conflicting admission until resolved.
- Regular Duty Finder starts from either a direct preset or a Schedule use the same exact-selection executor. Before
  Join, DAD requires the stable mapped row and character, callback ordinal, selected agent type/id, and interface-selected
  duty ID to agree. If API15 publishes the interface value late, DAD waits at most six seconds for two exact observations
  at least 250 milliseconds apart; contradiction or timeout restarts the full safe selection cycle.
- Regular and roulette queue mutations recapture strict local safety immediately before native writes and require visible,
  ready addons before callback or list dereference. Local and NPC queue ownership is released on entry and every owned
  terminal path. Local Duty, Duty Support, Trust, and Premade Duty use one lifecycle rule: after an unmatched duty exit they
  wait ten seconds for delayed matching `DutyCompleted` evidence before classifying abandonment, and completion wins even at
  the exact deadline. MOGTOME accepts only exact active-run results and preserves failed Stop responses.
  Durability ignores the soul-crystal slot but still treats zero-condition real gear as broken. Imported completion commands
  are shown verbatim and require explicit confirmation. Custom slash commands use Dalamud's registered-plugin command manager;
  only the AutoRetainer Grand Company command uses native chat input, and its exact root must be `/ays`. Control characters,
  plain text, multiline values, and every other GC root are rejected. A temporarily missing game UI module waits for at most
  five seconds and then exposes a typed failure. Historical close-client/shutdown values deserialize safely but are permanent
  no-ops and are not selectable.
- Questionable subscriber/gate reflection changes retain their exact pre-image before the first write and restore each still-
  owned value independently on failure, disable, reload drift, and disposal. AutoRetainer postprocess handoff now distinguishes
  Armed, RequestSent, and Owned generations; timeout re-arms only the same operation, late named callbacks are released, and
  DAD never calls the global finish channel for a merely pending request. Pilot receipt IO returns immutable results and applies
  its configuration path/save only from the framework update.
- Schedule preset rows turn orange when the scheduler's current effective-crew LevelSeek evaluation proves that every
  targeted row already meets its goal and would therefore be skipped. Hover the preset row for the same per-slot
  evidence used by execution. Pre-wake evaluation uses the planner's merged live and durable offline roster snapshot,
  including the selected job's XADB ledger, so proven satisfied targets can skip without logging in that character.
  NPC-duty preflight also checks the explicitly requested job rather than borrowing the currently equipped job's level.
  A local NPC job assignment's internal `LocalOnly` authority does not isolate its own runtime roster row: both worker
  and client IDs must exactly match the consuming client. Peer LocalOnly authority and stale, unavailable, ineligible,
  or genuinely blocked local truth remain blocking; the global Local Only switch is not changed by this rule.
  After required job changes and exact worker readiness, DAD repeats the frozen evaluation
  from fresh local/peer truth before it can dispatch; missing characters, unknown levels, missing presets, and
  untargeted rows stay normal.
- The selected Schedule's ordered preset rows show `SKIPPED` badges for exact skips in its active or latest non-dry run,
  aggregate repeated skips, explain them on hover, and disclose when bounded history retains fewer row details than the run's total skip count.
- Daily Roulette preset rows expose a per-character **Daily** checkbox, default off. It applies to direct preset
  starts, manual Schedule entries and `DailyReset` entries. An already proven offline LevelSeek target skips immediately
  without querying Daily. Otherwise Daily inspection runs early, including for entries with level targets, before
  ordinary party assembly, AutoParty authorization, or queue dispatch: only checked
  characters are woken for inspection; unchecked supporters are not required to form a party first.
  If Daily is unclaimed or unknown, ordinary readiness/job assignment resumes and frozen LevelSeek targets are still
  re-evaluated after every exact worker and requested job is ready, before dispatch.
  DAD prepares remaining checked effective characters concurrently on independent clients, never wakes unchecked rows
  for inspection, and runs the short exact reward inspections in order. Only one checked character per known worker
  is prepared at a time, even while an earlier ready character's UI inspection is pending; already-proved rows are not
  woken again. Without a current persisted receipt, DAD requires each checked character's own exact client to report two matching UI reward observations at least
  250 milliseconds apart after Duty Finder proves the exact live roulette selection. The ready `JournalDetail` must
  match the exact localized roulette title. The same visible status label can display both claimed and unclaimed:
  DAD compares its complete normalized text against the client's local Addon sheet rows 102588 (received) and 16469
  (unclaimed). Visibility alone, arbitrary text and substring matches are never completion proof. Missing/hidden,
  unrecognized or contradictory labels are unknown and cannot skip. `IsRouletteComplete` remains diagnostic only.
  When Daily is open, unknown, or times out, ordinary preparation retains exact checked-row wake tokens, pinned workers
  and already-issued reset/relog acknowledgements rather than replaying them from the preflight's original snapshot.
  Frozen plan settings are preserved and ordinary readiness still revalidates every row before dispatch.
  `Configuration.DailyRouletteCompletions` durably remembers exact account/character/Content ID/roulette evidence until
  the canonical next Daily reset at 15:00 UTC. A successful exact UI Received probe or a successfully completed Daily
  worker with its **own** matching native `DutyCompleted` witness creates a receipt. A leader's completion never credits
  a follower without its own witness; started, abandoned, failed, cancelled, unrelated-duty and legacy witness-less
  worker results do not count. Before any wake, current receipts satisfy only the corresponding checked rows; all checked
  rows must be proved to skip, and only missing proofs require live inspection. Receipts survive schedule/plugin restarts,
  but never cross a reset, identity change or roulette change. Runs/probes spanning reset are conservatively not credited;
  an in-flight preflight crossing reset cannot skip. No ambiguous old history is backfilled. The ledger deduplicates and
  retains at most 4096 current-period records, uses normal configuration persistence with an immediate flush, and warns
  if durable saving cannot be confirmed. Unknown evidence still takes the ordinary live path. Native gameplay acceptance
  of the new completion-receipt path remains distinct from unit/build/deployment verification.
  UI replies and UI-based receipts additionally require status-text proof version 2. Old visibility-only replies cannot
  skip, and old UI receipts are ignored immediately even before their eventual pruning; valid native completed-duty
  receipts are preserved. No live configuration rewrite is needed to invalidate old UI proof. Probe logs include the
  actual matched localized status text and proof version, so open vs claimed decisions can be audited.
  Each probe is authenticated and bound to the exact worker/account/character/Content ID; the Coordinator only aggregates
  checked-row results. Inspection replies and cancellation acknowledgements are timestamp-validated against the clock
  captured after transport returns, so a fresh synchronous local reply is not rejected as being in the future.
  Strict response identity and freshness limits remain unchanged. The Coordinator's
  own character need not be checked. DAD opens and hydrates Duty Finder when it owns a closed window, then
  closes only that owned window; a pre-existing window is preserved and is read only when it is already on the exact
  roulette. Any missing native state or route, identity or live-list drift, UI failure, timeout, stale or contradictory
  reply, unknown state, or not-received result runs the preset normally. A preflight that has started does not restart
  after its existing fail-open continuation. With `/dad debug` enabled, Status > Readiness also offers **Log Duty
  Roulette reward states**, which uses the same owned-UI path and logs every current live roulette row.
- Before a participant arms exact-inviter acceptance, DAD leaves an unrelated same- or cross-world party through a
  separate guarded recovery path and requires sustained authoritative solo state. Exact fresh invites keep their
  five-second retry cadence; a hidden invite prompt is restored from the notification list, and direct Yes is limited
  to the newly restored DAD-owned prompt or a prompt that proves the exact inviter. After the configured assembly
  window, DAD publishes a persistent warning but remains reachable and continues restore/accept retries without
  failing the entry, closing a client, or advancing the Schedule.
- Saved Duty Support, Trust, and Premade Duty presets can enable **Leveling Mode** with one plan goal, deterministic
  `Lowest first` or `Highest below goal` job rotation, and an ordered minimum-level-to-duty table. DAD requires exact
  fixed account/character identities and complete XADB job ledgers, excludes base classes, and admits BLU/BST only for
  an explicit **Limited** crew slot in Premade Duty. Duty Support, Trust, and automatic Any/DPS selection exclude limited jobs. DAD selects
  the threshold at or below the lowest selected party job, and never falls back when configuration or roster truth is
  uncertain. Each iteration is a new immutable, synced ordinary child run through the existing lane executor; success
  refreshes exact job truth before compiling the next child, while failure, timeout, or cancellation ends the outer
  operation without replay. Completed characters remain compatible fillers, parties are not retained between children,
  and fixed job/duty, LevelSeek, and ordinary stop settings are preserved but overridden only while the mode is enabled.
  The checkbox validates the currently visible Run Family/Submode draft and saves that lane into the selected preset in
  the same action, so a valid Leveling/NPC or Duty Finder/Premade selection does not require a separate preset update.
  Run Family and Submode remain locked until Leveling Mode is disabled.
  **Equip recommended gear and update current gearset** defaults on, including existing presets, and is preserved by
  saving, cloning, and sharing. Each worker prepares once after job selection and before repair/queueing; gear preparation
  errors or a five-second timeout log once and continue the duty without retrying. Cancellation stops pending preparation.
- **Recover game connections automatically** in **Settings -> Safety & Finish** defaults on for new and existing
  configurations. While DAD is loaded and this setting is on, lobby protection keeps eligible game errors from closing
  the client, including with automation stopped. Reconnecting requires DAD automation enabled; it clears disconnect
  dialogs and logs back into the exact locally observed character, retaining its account, content ID, world and data
  center. Service-account selection stays manual. Hold **Shift**, use **Stop all**, or disable DAD automation to discard
  pending reconnect actions while keeping lobby protection active. Switching recovery off or unloading DAD also disables
  protection. Unavailable native protection is reported in the status. After unload/reload, a new observed local session is required;
  stale recovery and abandoned duties/commands are never replayed. Another login owner retains control. If a named
  lobby-error layout has no proven acknowledgement, the status asks you to close that dialog before recovery continues.
- An already-owned DC/login recovery may return a proven empty Character Select to Title after 30 safe
  idle seconds, using the exact ready return button rather than guessed addon callback values. A populated
  or unreadable cached list, queue, loading/connection, locked lobby or dialog never authorizes this return.
  DAD retains the frozen account/character and existing automation ownership; a normal relog stranded at
  safe idle Title can retry exact Lifestream login after five seconds. These two new gates are capped at
  five attempts and never replay uncertain dispatches or bypass Stop/cancellation. Existing title-login
  and in-world source-character retry behavior remains intact. Native/live acceptance is still required.
- With `/dad debug`, **Schedules > Cadence & Actions > Restart Schedule on Partial Failure** adds an
  off-by-default, local per-schedule recovery policy for incomplete ordinary duty/roulette failures.
  It preserves the failed run, waits 30 seconds and for exact cleanup/admission (15-minute budget), then
  starts the whole schedule with fresh identities and unchanged level/daily checks. Earlier proven Daily
  completions may skip normally. Automatic rounds share a configurable 1–20 restart budget (default 3).
  Cancellation, manual Stop, dry-run, completed duties, unrelated/uncertain work and unresolved teardown
  are not permission to restart. Shared imports cannot enable this local debug policy. Game acceptance
  of the new debug controls and four-client recovery remains pending.
- When a Client Dad loses its Coordinator route, a separate `DAD Client` window opens automatically with the
  target, current attempt, next retry, and last disconnect. Reconnect uses capped backoff while DAD remains
  enabled in Client, non-local mode; it stops when the route returns or the role, mode, or enabled state changes.
  Expand `Edit Coordinator address` to edit the host/IP and port directly in that window; `Apply endpoint changes`
  saves the address and restarts the connection, while `Revert endpoint draft` discards unapplied edits.
  The guarded `Disable DAD` confirmation is the reconnect window's explicit stop action.
- Item-level cancel buttons require a confirming second click and affect only the selected run, schedule, or job.
- `Stop all` requires confirmation within five seconds. The Coordinator snapshots every routable Client Dad,
  drains DAD-owned scheduler/run/worker/executor and pre-commit takeover work locally, then sends the same
  operation ID to each snapshotted client. The acknowledgement panel distinguishes acknowledged, rejected,
  disconnected, and timed-out workers.
- Stop-all, Disable, and unload share one idempotent local cleanup path across scheduler, formation, AutoParty, PF,
  coordinator, takeover, claims, worker/queue execution, presence ownership, and best-effort VERMAXION release. Disable
  and unload never broadcast. A remote Stop-all is accepted while idle or only from the authenticated active Coordinator;
  every other sender is rejected without mutation.
- Stop-all never broadly stops unrelated AutoRetainer or VERMAXION work. A takeover at or beyond the existing
  reset/relog commit boundary is preserved and reported as a partial result.
- Client Dad preserves one coordinator-visible wake identity, but assigns every actual VERMAXION v2 reservation epoch
  a fresh internal opaque token. Renewals, authority snapshots, grant matching, and exact cleanup keep that epoch token
  until release is verified; a retry allocates its next token only after cleanup completes. VERMAXION finishes owned
  work, disables/drains AutoRetainer, and emits a matching local grant; stale grants from an earlier epoch are ignored,
  and DAD can then prepare immediately with verified AR-off suppression. If v2 is unavailable while loaded VERMAXION
  v1 explicitly reports idle, AutoRetainer is readable
  and idle with Multi Mode off, and suppression is clear or DAD-owned, DAD may prepare from that verified-idle
  compatibility evidence. It revalidates the evidence before reset; final readiness still requires the exact
  target character and the post-AR gate. When VERMAXION is confirmed not loaded, readable idle AutoRetainer and clear
  or DAD-owned suppression allow DAD to acquire and freshly verify its own suppression lease without waiting for a new
  character-postprocess callback. Multi Mode may remain on during that suppressed preparation and is disabled only
  after the account's reset GO. An already exact, stable target with Multi Mode off can acknowledge reset without
  unnecessary AR commands; that account still needs relog GO and final readiness. Account pipelines remain independent,
  and the actual run still waits for every required slot. Logical wake orders do not expire. The five-second coordinator cadence
  and mini-window snapshots affect status freshness only, not local ownership timing.
- An `Any` job slot still freezes its combat class/job only from the exact live character and Content ID. If world
  readiness disappears between scheduler preview and final Coordinator binding, the Coordinator returns structured
  pre-admission `RuntimeReadiness` evidence rather than accepting a run. The scheduler retains its exact request,
  ownership and schedule cursor, waits on its ordinary two-second refresh cadence and fully revalidates before
  another start attempt. It records no terminal job and consumes no duty-exit retry budget for this wait. Other slots'
  hard contradictions override readiness waits; wrong identity/CID, ambiguous routes and missing/noncombat live jobs
  remain rejected. An accepted start, ordinary rejection or uncertain callback never reopens the start claim. Cancel
  and strict frozen-contract validation remain authoritative; no preset class needs to be hard-coded as a workaround.
- World metadata uses the lobby's logical DC membership, validated against the world's region, for local and
  imported roster rows, login recovery and physical travel. The regional parent group is not a logical DC fallback;
  missing or contradictory sheet data cannot confirm a live location. The world-location cache is cleared on plugin
  initialization. Regional duty-party invitations retain their region requirement, while physical rendezvous still
  apply their existing DC or world requirement. In particular, EU/NA membership corrections do not require an extra
  DC journey for regional duty parties; OCE access retains its existing region/capacity checks.
- Guarded Client Dad data-center travel distinguishes accepted requests from confirmed arrival. Accepted travel that
  ends back on the wrong DC retries after five seconds of continuously fresh exact world-ready/automation-idle proof;
  explicit-false calls also retry every five seconds with fresh safety checks. There is no travel-specific attempt cap
  or total timeout while the assignment remains active. Busy travel, logout/login/loading/casting, stale observations or
  interrupted identity cannot trigger a duplicate journey. Recovery stops at arrival/cancellation; immutable identity
  contradictions and uncertain IPC still fail closed. DAD never cancels Lifestream to force a retry. See the travel
  integration notes in [DAD_AETHERTEK.md](DAD_AETHERTEK.md).
- Accepted in-world `/ays relog` commands likewise do not prove arrival. If the exact original source character
  remains or returns after an aborted attempt, DAD retries after five continuously fresh, same-location, world-stable
  idle seconds, without an attempt limit or total retry timeout. Every retry retains the existing operation's frozen
  target and ownership, requires a connected coordinator, readable DAD-owned suppression, Multi Mode off, and safe idle
  AutoRetainer/Lifestream/external automation, then forces another live safety read immediately before dispatch.
  Busy services, title/logout/login/loading/casting, stale or cached location observations, observation gaps and
  coordinator disconnection cannot authorize replay. A prerequisite return to the frozen home world uses the same
  guarded five-second recovery; explicit-false return-home IPC calls retry every five seconds. Different stable
  characters, changed source identity and uncertain dispatch still fail closed. Arrival/cancellation stops recovery;
  DAD does not cancel running travel or repeat AR reset just to retry. Unattended 24/7 gameplay remains a live-test
  acceptance criterion, not a guarantee provided by these guards.
- A connected Client Dad that is logged out can enter one separate title-idle login path only from a fresh exclusive
  ready `_TitleMenu`; Character Select is never eligible. The exact account route and requested catalog character must
  match, all condition flags must be clear, and title movies, connection/navigation, dialogs, multiple, unknown, or
  character-select surfaces remain wait-only. AutoRetainer must be readable and idle with clear ownership,
  VERMAXION must freshly report `Idle` or be confirmed `NotLoaded`, and Lifestream must be readable, idle, and freshly prove
  `CanAutoLogin`. If AutoRetainer Multi Mode is on, DAD disables and verifies it once, then recaptures every gate; if
  already off, it skips that mutation. DAD then calls only the acknowledged
  `Lifestream.ConnectAndLogin(Name, HomeWorld)` IPC. An accepted call is not proof of arrival: if it returns to a fresh
  exclusive ready `_TitleMenu`, DAD may retry after five continuously safe idle seconds, without an attempt cap while
  the same exact wake operation remains authorized. The original worker/account route and target stay frozen; every
  dispatch forces a final safety recapture. Any busy/unsafe observation, observation gap, clock rollback, or coordinator
  loss resets that idle window. Active login/Character Select/loading is wait-only; cancellation or target arrival stops
  retries. Explicit `false` may retry after five seconds and complete fresh proof; an exception or uncertain result
  blocks without replay. Multi Mode disable and movie Escape do not repeat for login retries. Exact
  `MovieStaffList` may receive one Escape only while Multi Mode is already off, AutoRetainer and Lifestream are
  readable and idle, and VERMAXION is freshly idle or confirmed absent. Login still waits for a later fresh valid
  `_TitleMenu`. Busy or unreadable automation keeps
  waiting without a new timeout. This recovery handles an existing active title-login order; it does not add automatic
  detection or recovery of a new disconnect during an already running duty. It remains separate from the guarded
  in-world relog retry above; a visiting source character's frozen identity, home destination, and relog target stay
  visible throughout Data Center return travel.
- The v2 wire format uses string reservation states (`Pending`, `Granting`, `Granted`, `Released`, `Rejected`). DAD
  also accepts the legacy VERMAXION numeric values `0` through `4` in that order. Unknown/malformed states fail
  closed; verified-idle compatibility is reserved for genuine v2 IPC unavailability, not invalid v2 responses. If
  `Reserve` directly returns a parsed v2 `Released` response, DAD cleans up, enters its existing five-second next
  epoch, and requests a fresh reservation without arming the AutoRetainer callback fallback. A transient unsafe
  world state still releases DAD suppression and VERMAXION ownership immediately, and no disable, reset, or relog
  command is sent until a replacement grant is verified.

## Deployment notes

- **Hub transport protocol is version 5.** Every paired dad — the Coordinator Dad
  and all Client Dads — should run the **same build**. Incompatible hub protocol versions are rejected with
  `protocol-mismatch`; exact assembly-build equality is not otherwise enforced.
- Non-loopback (LAN) connections require a matching `TransportSharedSecret` on every peer (HMAC-SHA256). Envelopes
  are now replay-resistant (signed nonce + timestamp); peers should keep clocks within ~30s of each other.
- A configured Coordinator endpoint is not presented as a live authority route until the authenticated handshake
  succeeds. Client liveness is checked from inbound frames, and a stale route is closed and reconnected.
- Transport dispatch binds authenticated source and target context to wake, claim, assembly, cancellation, PF, worker,
  roster/profile, and Stop-all mutations. Mutating IPC and roster/plugin state are framework-thread confined; bounded
  transport admission uses atomic capacity reservation. One production ingress normalizer handles transport requests,
  responses, and mutating CallGate inputs: optional null collections normalize compatibly, required identity/execution
  objects reject, malformed notifications drop with bounded diagnostics, and mutable request/status graphs are cloned.
  Signed AutoParty envelopes, share imports, account files, and helper projections retain their specialized validation
  paths; protocol/schema version and valid current/legacy wire shapes are unchanged.
- Remote worker status polling starts only after the worker returns a real acknowledgement matching the exact current
  run, command, worker, role, module, and frozen identity. A live status replaces the cached status only when its run
  and command match that assignment; an older reply is discarded and polled again, while a current-command role,
  module, worker, or identity contradiction still fails the strict validator. The newest exact cache is available only
  while that request is pending on an authenticated, routable connection; disconnected or non-pending requests return
  no substitute, leaving the existing missing-peer timeout active.
- Roster sync is passive: the Coordinator pushes a compact roster catalog (account / character / job→level) to all
  clients on connect, on change (incl. level-ups), and on a periodic reconcile. **Build Connected Crew** remains an
  explicit current-participant view; normal sync does not require a manual catalog pull.

See `changelog.txt` for the full history. Durable design/review notes live in the XIV KB under
`Dhog/Dad/` (e.g. `DAD_FIX_IMPLEMENTATION_GUIDE_2026-06-26.md`).

## Support logs

Use **Copy / ZIP Dalamud log** in Settings > About & Support to create a local ZIP and open its folder. At 100 MiB or above, the first click warns that logging may have stopped and recent activity may be missing; click **Export capped log anyway** only if you still want that snapshot. Share the ZIP manually and remove exports when no longer needed. **Open Export Folder** reopens the completed export’s folder.

When XA Slave is loaded, **Open XA Slave log tools** opens its **Utility > XA Mods** panel, which contains Dalamud Log Cleaner. The existing **Copy / ZIP Dalamud log** action remains separate. Opening the panel does not run cleanup or change XA Slave settings.

Compact mode defaults on. Main Compact and Transparency controls start hidden; Appearance settings keeps density, transparency and independent main-control visibility choices. A one-time migration preserves unrelated settings, and later loads retain your choices.

### XA Slave task status

Call `dad.GetTaskStatusJson` as a no-argument `string` IPC. Example response: `{"version":"2.1.0.35","tasking":true}`.

`tasking` covers this client's active coordinator run, scheduled presets and schedules, crew formation or disband, accepted worker assignments, owned wake and relog work, and pending completion actions. It stays true during an owned relog. An idle client and a preset awaiting its scheduled start report false. `version` is the loaded plugin assembly version.
