using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using dad.Models;

namespace dad.Services;

public sealed class DadDutyIpcStatus
{
    public bool Registered { get; set; }
    public string RegistrationState { get; set; } = string.Empty;
    public uint LastTerritoryType { get; set; }
    public string LastMode { get; set; } = "Support";
    public string LastRunId { get; set; } = string.Empty;
    public bool LastBareMode { get; set; }
    public string LastFailure { get; set; } = string.Empty;
    public string LastAdsMaturity { get; set; } = "Not queried.";
    public string SessionState { get; set; } = "Stopped";
    public uint LastContentHasPathTerritoryType { get; set; }
    public bool? LastContentHasPathResult { get; set; }
    public int LastContentHasPathCandidateCount { get; set; }
    public int LastContentHasPathCompatibleCandidateCount { get; set; }
    public uint LastContentHasPathSelectedContentFinderConditionId { get; set; }
    public string LastContentHasPathSelectedDutyName { get; set; } = string.Empty;
    public string LastContentHasPathBlocker { get; set; } = string.Empty;
    public DateTime? LastContentHasPathUtc { get; set; }
    public DateTime? LastCleanupUtc { get; set; }
    public string LastCleanupResult { get; set; } = "Not run.";
    public List<string> LastCleanupFailedCommands { get; set; } = [];
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public DadDutyIpcStatus Clone()
        => new()
        {
            Registered = Registered,
            RegistrationState = RegistrationState,
            LastTerritoryType = LastTerritoryType,
            LastMode = LastMode,
            LastRunId = LastRunId,
            LastBareMode = LastBareMode,
            LastFailure = LastFailure,
            LastAdsMaturity = LastAdsMaturity,
            SessionState = SessionState,
            LastContentHasPathTerritoryType = LastContentHasPathTerritoryType,
            LastContentHasPathResult = LastContentHasPathResult,
            LastContentHasPathCandidateCount = LastContentHasPathCandidateCount,
            LastContentHasPathCompatibleCandidateCount = LastContentHasPathCompatibleCandidateCount,
            LastContentHasPathSelectedContentFinderConditionId = LastContentHasPathSelectedContentFinderConditionId,
            LastContentHasPathSelectedDutyName = LastContentHasPathSelectedDutyName,
            LastContentHasPathBlocker = LastContentHasPathBlocker,
            LastContentHasPathUtc = LastContentHasPathUtc,
            LastCleanupUtc = LastCleanupUtc,
            LastCleanupResult = LastCleanupResult,
            LastCleanupFailedCommands = [.. LastCleanupFailedCommands],
            UpdatedAtUtc = UpdatedAtUtc,
        };
}

public sealed class DadDutyIpcDiagnostic
{
    public string AdsMaturity { get; set; } = string.Empty;
    public string Query { get; set; } = string.Empty;
    public bool Registered { get; set; }
    public string RegistrationState { get; set; } = string.Empty;
    public string Mode { get; set; } = "Support";
    public string Route { get; set; } = string.Empty;
    public uint TerritoryType { get; set; }
    public uint RequestedContentFinderConditionId { get; set; }
    public string RequestedDutyName { get; set; } = string.Empty;
    public bool? RequestedDutyRouteMatch { get; set; }
    public string RequestedDutyBlocker { get; set; } = string.Empty;
    public bool ContentHasPathResult { get; set; }
    public int CandidateCount { get; set; }
    public int CompatibleCandidateCount { get; set; }
    public uint ContentHasPathSelectedContentFinderConditionId { get; set; }
    public string ContentHasPathSelectedDutyName { get; set; } = string.Empty;
    public string ContentHasPathBlocker { get; set; } = string.Empty;
    public bool RouteAvailable { get; set; }
    public uint RouteContentFinderConditionId { get; set; }
    public string RouteDutyName { get; set; } = string.Empty;
    public string RouteBlocker { get; set; } = string.Empty;
    public string Blocker { get; set; } = string.Empty;
}

public sealed class DadDutyIpcService : IDisposable
{
    // Existing native FrenRider runtime overlay; never saves a character profile.
    private const string FrenRiderDutySettings = """
        {"AdsSoloEnabled":true,"AdsSoloMaturityThreshold":0,"AdsSoloHandoffDelaySeconds":10,
         "AdsFourManEnabled":true,"AdsFourManMaturityThreshold":0,"AdsFourManHandoffDelaySeconds":2,
         "UseAdsLeaveAfterAdsDuty":true,"ExitAfterDutyEnds":false,"LeaveWhenAllLeft":false,"ExitAfterDutySeconds":20}
        """;
    private static readonly string[] SuccessfulSessionCleanupCommands =
    [
        "/fr off",
        "/wrath auto off",
    ];

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly DadPresetProviderService presetProviderService;
    private readonly DadDutySupportExecutor dutySupportExecutor;
    private readonly DadLocalDutyExecutor localDutyExecutor;
    private readonly DadCombatRotationService combatRotationService;
    private readonly IPluginLog log;
    private readonly DadDutySupportAdsService adsService;
    private readonly IDadDutyFinderNativeAccess game;
    private readonly Func<DadDutyLevelingPlayer> readLevelingPlayer;
    private readonly Func<uint, bool?> readDutyUnlocked;
    private readonly DadLevelingGearPreparation gearPreparation;
    private readonly List<Action> disposeActions = [];
    private readonly DadDutyIpcStatus status = new();
    private readonly DadDutyLootSettings lootSettings = new();
    private string activeLootPolicyJson = DadDutyLootSettings.InactiveJson;
    private string frenRiderSettingsOwner = string.Empty;

    private string dutyMode = "Support";
    private bool unsynced;
    private string leveling = "None";
    private string autoDutyMode = "Looping";
    private bool leaveAttempted;
    private bool disposed;
    private DadDutyIpcSessionStage sessionStage = DadDutyIpcSessionStage.Stopped;
    private IDadModuleExecutor? activeExecutor;
    private DadPlannerDutyOption? activeDuty;
    private DadDutyIpcRoute activeRoute;
    private bool activeUnsynced;
    private string ownedSessionId = string.Empty;
    private int requestedLoops;
    private int completedLoops;
    private DateTime nextRegistrationAttemptUtc = DateTime.MinValue;

    private sealed class DadDutyContentPathProbe
    {
        public uint TerritoryType { get; init; }
        public bool Result { get; init; }
        public int CandidateCount { get; init; }
        public int CompatibleCandidateCount { get; init; }
        public uint SelectedContentFinderConditionId { get; init; }
        public string SelectedDutyName { get; init; } = string.Empty;
        public string Blocker { get; init; } = string.Empty;
    }

    public DadDutyIpcService(
        IDalamudPluginInterface pluginInterface,
        DadPresetProviderService presetProviderService,
        DadLocalDutyQueueService localDutyQueueService,
        DadNpcDutyQueueService npcDutyQueueService,
        DadDutySupportAdsService dutySupportAdsService,
        DadCombatRotationService combatRotationService,
        IPluginLog log)
        : this(pluginInterface, presetProviderService, localDutyQueueService, npcDutyQueueService,
            dutySupportAdsService, combatRotationService, log, new DadDutyFinderNativeAccess(),
            DadDutySupportLevelingPresets.ReadPlayer, DadDutySupportLevelingPresets.ReadUnlocked) { }

    internal DadDutyIpcService(
        IDalamudPluginInterface pluginInterface, DadPresetProviderService presetProviderService,
        DadLocalDutyQueueService localDutyQueueService, DadNpcDutyQueueService npcDutyQueueService,
        DadDutySupportAdsService dutySupportAdsService, DadCombatRotationService combatRotationService,
        IPluginLog log, IDadDutyFinderNativeAccess game,
        Func<DadDutyLevelingPlayer> readLevelingPlayer, Func<uint, bool?> readDutyUnlocked,
        DadLevelingGearPreparation? gearPreparation = null)
    {
        this.pluginInterface = pluginInterface;
        this.presetProviderService = presetProviderService;
        this.combatRotationService = combatRotationService;
        localDutyExecutor = new DadLocalDutyExecutor(localDutyQueueService, combatRotationService);
        dutySupportExecutor = new DadDutySupportExecutor(npcDutyQueueService, dutySupportAdsService, combatRotationService);
        this.log = log;
        adsService = dutySupportAdsService;
        this.game = game;
        this.readLevelingPlayer = readLevelingPlayer;
        this.readDutyUnlocked = readDutyUnlocked;
        this.gearPreparation = gearPreparation ?? new DadLevelingGearPreparation(log);

        EnsureRegistered();
    }

    public void Dispose()
    {
        if (disposed) return;
        Cancel("Dad duty IPC disposed.");
        disposed = true;
        Unregister();
    }

    public DadDutyIpcStatus GetStatus()
    {
        RefreshStatus();
        return status.Clone();
    }

    public void EnsureRegistered()
    {
        if (disposed || status.Registered || DateTime.UtcNow < nextRegistrationAttemptUtc)
            return;

        nextRegistrationAttemptUtc = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        Register();
    }

    public void Update()
    {
        if (disposed) return;
        if (sessionStage == DadDutyIpcSessionStage.Preparing)
        {
            if (gearPreparation.Update(DadClock.UtcNow))
                SelectLevelingDuty();
            return;
        }
        if (sessionStage == DadDutyIpcSessionStage.Leaving)
        {
            UpdateLeaving();
            return;
        }
        if (sessionStage != DadDutyIpcSessionStage.Running)
            return;

        if (activeExecutor == null)
        {
            StartNextLoop();
            return;
        }

        try
        {
            activeExecutor.Update();
            HandleActiveExecutorStatus();
        }
        catch (Exception ex)
        {
            FailSession(ex.Message);
            log.Warning(ex, "[dad][DutyIpc] Bridge executor update failed.");
        }
    }

    public DadDutyIpcDiagnostic DiagnoseCurrentTerritory()
    {
        if (!Plugin.ClientState.IsLoggedIn)
        {
            return BuildUnavailableDiagnostic(
                "current",
                0,
                0,
                null,
                "Current territory unavailable; log in before running this diagnostic.");
        }

        return DiagnoseTerritory(Plugin.ClientState.TerritoryType, "current", null, 0);
    }

    public DadDutyIpcDiagnostic DiagnoseTerritory(uint territoryType)
    {
        return DiagnoseTerritory(territoryType, $"territory {territoryType}", null, 0);
    }

    public DadDutyIpcDiagnostic DiagnoseContentFinderCondition(uint contentFinderConditionId)
    {
        var duty = presetProviderService.GetPlannerDutyOption(contentFinderConditionId);
        if (duty == null)
        {
            return BuildUnavailableDiagnostic(
                $"cfc {contentFinderConditionId}",
                0,
                contentFinderConditionId,
                null,
                $"Dad planner catalog has no ContentFinderCondition row #{contentFinderConditionId}.");
        }

        return DiagnoseTerritory(duty.TerritoryType, $"cfc {contentFinderConditionId}", duty, contentFinderConditionId);
    }

    private void Register()
    {
        try
        {
            RegisterFunc<uint, bool>(DadDutyIpcContract.ContentHasPath, ContentHasPath);
            RegisterFunc<string, string>(DadDutyIpcContract.GetConfig, GetConfig);
            RegisterAction<string, string, object>(DadDutyIpcContract.SetConfig, SetConfig);
            RegisterAction<uint, int, bool, object>(DadDutyIpcContract.Run, Run);
            RegisterAction<bool, object>(DadDutyIpcContract.Start, Start);
            RegisterFunc<bool>(DadDutyIpcContract.IsStopped, IsStopped);
            RegisterAction<object>(DadDutyIpcContract.Stop, Stop);
            // Duty-provider compatibility version, independent of the general DAD API.
            RegisterFunc<(int Major, int Minor)>(DadDutyIpcContract.ApiVersion, () => (1, 0));
            RegisterFunc<string>(DadDutyIpcContract.GetLastFailure, () => status.LastFailure);
            RegisterFunc<string>(DadDutyIpcContract.GetLootPolicyJson, GetLootPolicyJson);

            status.Registered = true;
            status.RegistrationState = "Dad duty IPC registered.";
            status.LastFailure = string.Empty;
            log.Information("[dad][DutyIpc] Registered Dad duty IPC.");
        }
        catch (Exception ex)
        {
            Unregister();
            status.RegistrationState = "Registration failed.";
            status.LastFailure = ex.Message;
            log.Warning(ex, "[dad][DutyIpc] Failed to register Dad duty IPC.");
        }
        finally
        {
            status.UpdatedAtUtc = DateTime.UtcNow;
        }
    }

    private static string NormalizeConfigKey(string key)
    {
        var trimmed = key.Trim();
        if (trimmed.StartsWith("Meta.", StringComparison.OrdinalIgnoreCase))
            return trimmed[5..];
        return trimmed.StartsWith("DutyConfig.", StringComparison.OrdinalIgnoreCase) ? trimmed[11..] : trimmed;
    }

    private string GetConfig(string key)
        => lootSettings.Get(NormalizeConfigKey(key), beginRequest: sessionStage == DadDutyIpcSessionStage.Stopped)
           ?? (NormalizeConfigKey(key).ToLowerInvariant() switch
        {
            "leveling" => leveling,
            "autodutymodeenum" => autoDutyMode,
            "unsynced" => unsynced.ToString(),
            "dutymodeenum" => dutyMode,
            _ => DadQuestionableAutoDutyConfigResolver.Resolve(NormalizeConfigKey(key), combatRotationService.CombatRotationMode),
        });

    private bool ContentHasPath(uint territoryType)
    {
        try
        {
            var probe = EvaluateContentHasPath(territoryType);
            RecordContentHasPathProbe(probe);

            log.Debug(
                "[dad][DutyIpc] ContentHasPath territory={TerritoryType} result={Result} candidates={CandidateCount} compatible={CompatibleCandidateCount} selected={SelectedContentFinderConditionId}:{SelectedDutyName} blocker={Blocker}.",
                territoryType,
                probe.Result,
                probe.CandidateCount,
                probe.CompatibleCandidateCount,
                probe.SelectedContentFinderConditionId,
                probe.SelectedDutyName,
                probe.Blocker);
            return probe.Result;
        }
        catch (Exception ex)
        {
            RecordContentHasPathFailure(territoryType, ex.Message);
            log.Warning(ex, "[dad][DutyIpc] ContentHasPath failed for territory {TerritoryType}.", territoryType);
            return false;
        }
    }

    private void SetConfig(string key, string value)
    {
        var normalizedKey = NormalizeConfigKey(key);
        var normalizedValue = value.Trim();

        if (lootSettings.Set(normalizedKey, normalizedValue))
        {
            if (!string.IsNullOrEmpty(lootSettings.Failure))
                status.LastFailure = lootSettings.Failure;
            status.UpdatedAtUtc = DateTime.UtcNow;
            return;
        }

        if (normalizedKey.Equals("Unsynced", StringComparison.OrdinalIgnoreCase))
        {
            if (bool.TryParse(normalizedValue, out var parsed))
                unsynced = parsed;
            else
                status.LastFailure = $"Unable to parse Dad duty IPC Unsynced config value '{value}'.";
        }
        else if (normalizedKey.Equals("dutyModeEnum", StringComparison.OrdinalIgnoreCase))
        {
            dutyMode = string.IsNullOrWhiteSpace(normalizedValue) ? "Support" : normalizedValue;
        }
        else if (normalizedKey.Equals("leveling", StringComparison.OrdinalIgnoreCase))
        {
            leveling = normalizedValue;
        }
        else if (normalizedKey.Equals("AutoDutyModeEnum", StringComparison.OrdinalIgnoreCase))
        {
            autoDutyMode = normalizedValue;
        }
        else
        {
            log.Debug(
                "[dad][DutyIpc] Ignored unknown SetConfig key {Key}={Value}.",
                normalizedKey,
                normalizedValue);
        }

        status.LastMode = BuildModeStatusText();
        status.UpdatedAtUtc = DateTime.UtcNow;
    }

    private void Run(uint territoryType, int loops, bool bareMode)
    {
        if (disposed || sessionStage == DadDutyIpcSessionStage.Leaving)
        {
            if (sessionStage != DadDutyIpcSessionStage.Leaving || string.IsNullOrWhiteSpace(status.LastFailure))
                status.LastFailure = disposed ? "DAD duty IPC is disposed." : "DAD is still waiting for the previous duty to exit.";
            return;
        }
        StopBridgeSession("Replaced by a new Dad duty IPC run.", clearFailure: true, preserveLootRequest: true);
        if (!string.IsNullOrEmpty(status.LastFailure))
        {
            lootSettings.EndRequest();
            return;
        }

        status.LastTerritoryType = territoryType;
        status.LastBareMode = bareMode;
        status.LastMode = BuildModeStatusText();
        status.LastRunId = $"duty-ipc-{Guid.NewGuid():N}";
        status.UpdatedAtUtc = DateTime.UtcNow;

        try
        {
            var route = ResolveRoute();
            var loopCount = Math.Max(1, loops);
            if (!string.IsNullOrEmpty(lootSettings.Failure))
            {
                FailSession(lootSettings.Failure);
                return;
            }
            if (!TryResolveDuty(territoryType, route, logAmbiguousSelection: true, out var duty, out var blocker) || duty == null)
            {
                FailSession(blocker);
                log.Warning(
                    "[dad][DutyIpc] Run rejected territory={TerritoryType} route={Route}: {Blocker}",
                    territoryType,
                    route,
                    blocker);
                return;
            }

            var useLootOverride = lootSettings.Configured;
            var lootPolicy = lootSettings.BuildPolicy(status.LastRunId, duty.TerritoryType, duty.ContentFinderConditionId);
            if (useLootOverride && !adsService.TryValidateDutyLootPolicy(lootPolicy, out var lootFailure))
            {
                FailSession(lootFailure);
                return;
            }

            if (!TryApplyFrenRiderDutySettings(status.LastRunId, out var exitFailure))
            {
                FailSession(exitFailure);
                return;
            }

            ownedSessionId = status.LastRunId;
            activeDuty = duty;
            activeRoute = route;
            activeUnsynced = unsynced;
            requestedLoops = loopCount;
            completedLoops = 0;
            sessionStage = DadDutyIpcSessionStage.Running;
            activeLootPolicyJson = lootPolicy;
            status.LastFailure = string.Empty;

            log.Information(
                "[dad][DutyIpc] Starting bridge session territory={TerritoryType} cfc={ContentFinderConditionId} route={Route} loops={Loops} bareMode={BareMode}; {AdsMaturity}.",
                territoryType,
                duty.ContentFinderConditionId,
                route,
                loopCount,
                bareMode,
                status.LastAdsMaturity);
            log.Information("[dad][DutyIpc] Bare mode semantics: bridge runs have no preset pre-loop, between-loop or termination actions; combat handoff and owned-resource cleanup remain active. Temporary loot override={LootOverride}.", useLootOverride);

            StartNextLoop();
        }
        catch (Exception ex)
        {
            FailSession(ex.Message);
            log.Warning(ex, "[dad][DutyIpc] Run failed for territory {TerritoryType}.", territoryType);
        }
    }

    private bool IsStopped()
        => sessionStage == DadDutyIpcSessionStage.Stopped;

    private string GetLootPolicyJson()
        => !disposed && sessionStage == DadDutyIpcSessionStage.Running
            ? activeLootPolicyJson
            : DadDutyLootSettings.InactiveJson;

    private void Stop()
        => Cancel("Stopped by Dad duty IPC.");

    private void Start(bool startFromZero)
    {
        if (disposed || sessionStage != DadDutyIpcSessionStage.Stopped)
        {
            if (sessionStage != DadDutyIpcSessionStage.Leaving || string.IsNullOrWhiteSpace(status.LastFailure))
                status.LastFailure = disposed ? "DAD duty IPC is disposed." : "DAD already has an active duty IPC session.";
            return;
        }
        try
        {
            if (!leveling.Equals("Support", StringComparison.OrdinalIgnoreCase) ||
                !autoDutyMode.Equals("Looping", StringComparison.OrdinalIgnoreCase))
            {
                FailSession($"Dad duty Start requires leveling=Support and AutoDutyModeEnum=Looping (received {leveling}, {autoDutyMode}).");
                return;
            }
            status.LastFailure = string.Empty;
            sessionStage = DadDutyIpcSessionStage.Preparing;
            gearPreparation.Reset(enabled: true);
            Update();
        }
        catch (Exception ex)
        {
            FailSession($"Duty Support leveling start failed: {ex.Message}");
        }
    }

    private void SelectLevelingDuty()
    {
        try
        {
            var duty = DadDutySupportLevelingPresets.Select(readLevelingPlayer(),
                territory => presetProviderService.GetPlannerDutyOptionsForTerritory(territory)
                    .Where(IsMatureDutyCandidate).ToList(), readDutyUnlocked, out var blocker);
            if (duty == null) { FailSession($"{blocker} {status.LastAdsMaturity}"); return; }
            // Questionable owns the quest target and asks again after this one dungeon.
            // Do not inherit unsync or job-selection settings from another bridge call.
            dutyMode = "Support";
            unsynced = false;
            Run(duty.TerritoryType, 1, bareMode: false);
        }
        catch (Exception ex)
        {
            FailSession($"Duty Support leveling start failed: {ex.Message}");
            log.Warning(ex, "[dad][DutyIpc] Leveling selection failed.");
        }
    }

    public void Cancel(string reason)
    {
        activeLootPolicyJson = DadDutyLootSettings.InactiveJson;
        lootSettings.EndRequest();
        ReleaseFrenRiderDutySettings();
        gearPreparation.Reset();
        leveling = "None";
        if (sessionStage == DadDutyIpcSessionStage.Leaving) return;
        if (activeDuty == null)
        {
            StopBridgeSession(reason, clearFailure: false);
            return;
        }

        // Release runner/queue ownership before ADS begins its one-shot leave operation.
        // Loading or an accepted queue may still deliver entry after the stop request.
        sessionStage = DadDutyIpcSessionStage.Leaving;
        leaveAttempted = false;
        var executor = activeExecutor;
        activeExecutor = null;
        requestedLoops = completedLoops = 0;
        try
        {
            if (executor is DadDutySupportExecutor support)
                leaveAttempted = support.ReleaseForBridgeStop(reason);
            else
                executor?.Cancel(reason);
        }
        catch (Exception ex)
        {
            status.LastFailure = $"Duty runner release failed: {ex.Message}";
            log.Warning(ex, "[dad][DutyIpc] Bridge release failed.");
        }
        UpdateLeaving();
    }

    private void UpdateLeaving()
    {
        try
        {
            if (!game.IsLoggedIn || !game.HasLocalPlayer || activeDuty == null) return;
            var loading = game.Condition(Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas) ||
                          game.Condition(Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas51);
            if (game.TerritoryType == activeDuty.TerritoryType)
            {
                if (!leaveAttempted && !loading)
                {
                    leaveAttempted = true;
                    if (!adsService.TryLeave(out var failure))
                        status.LastFailure = $"{failure}. Leave the duty manually; DAD is waiting for confirmed exit.";
                }
                return;
            }
            if (loading || game.QueueStateActive ||
                game.Condition(Dalamud.Game.ClientState.Conditions.ConditionFlag.BoundByDuty) ||
                game.Condition(Dalamud.Game.ClientState.Conditions.ConditionFlag.BoundByDuty56)) return;
            var failureToPreserve = status.LastFailure;
            EndSessionWithoutCleanup();
            status.LastFailure = failureToPreserve;
        }
        catch (Exception ex)
        {
            status.LastFailure = $"Cannot confirm duty exit: {ex.Message}";
        }
    }

    private void StartNextLoop()
    {
        if (sessionStage != DadDutyIpcSessionStage.Running)
            return;

        if (activeDuty == null)
        {
            FailSession("Dad duty IPC session has no resolved duty.");
            return;
        }

        try
        {
            var loopNumber = completedLoops + 1;
            var plan = BuildExecutorPlan(activeDuty, activeRoute, loopNumber);
            IDadModuleExecutor executor = activeRoute == DadDutyIpcRoute.DutySupport
                ? dutySupportExecutor
                : localDutyExecutor;
            activeExecutor = executor;
            activeExecutor.Start(plan, BuildLocalParticipants(plan.Request.RequestId));
            HandleActiveExecutorStatus();
        }
        catch (Exception ex)
        {
            FailSession(ex.Message);
            log.Warning(ex, "[dad][DutyIpc] Failed to start bridge executor.");
        }
    }

    private void HandleActiveExecutorStatus()
    {
        if (activeExecutor == null)
            return;

        var executorStatus = activeExecutor.GetStatus();
        status.UpdatedAtUtc = DateTime.UtcNow;

        switch (executorStatus.Status)
        {
            case DadRunStatus.Completed:
                activeExecutor = null;
                completedLoops++;
                if (completedLoops >= requestedLoops)
                    CompleteSession();
                break;
            case DadRunStatus.Cancelled:
                status.LastFailure = ResolveExecutorFailure(executorStatus);
                EndSessionWithoutCleanup();
                break;
            case DadRunStatus.Rejected:
            case DadRunStatus.PartialFailure:
            case DadRunStatus.TimedOut:
            case DadRunStatus.Failed:
                FailSession(ResolveExecutorFailure(executorStatus));
                break;
        }
    }

    private void CompleteSession()
    {
        log.Information("[dad][DutyIpc] Completed bridge session {SessionId}; loops={CompletedLoops}; releasing temporary ADS loot policy.", ownedSessionId, completedLoops);
        status.LastFailure = string.Empty;
        RunSuccessfulSessionCleanup();
        EndSessionWithoutCleanup();
    }

    private void EndSessionWithoutCleanup()
    {
        activeLootPolicyJson = DadDutyLootSettings.InactiveJson;
        lootSettings.EndRequest();
        ReleaseFrenRiderDutySettings();
        activeExecutor = null;
        activeDuty = null;
        ownedSessionId = string.Empty;
        requestedLoops = 0;
        completedLoops = 0;
        sessionStage = DadDutyIpcSessionStage.Stopped;
        status.UpdatedAtUtc = DateTime.UtcNow;
    }

    private void RunSuccessfulSessionCleanup()
    {
        var cleanupCommands = SuccessfulSessionCleanupCommands.ToList();
        var failedCommands = new List<string>();
        if (pluginInterface.InstalledPlugins.Any(plugin => plugin.IsLoaded && plugin.InternalName == "RotationSolver")
            && Plugin.CommandManager.Commands.ContainsKey("/rotation"))
            cleanupCommands.Insert(1, "/rotation cancel");
        if (combatRotationService.TryResolveBossModAiCommand(enabled: false, out var bossModCommand, out var bossModFailure))
            cleanupCommands.Insert(cleanupCommands.Count - 1, bossModCommand);
        else
        {
            failedCommands.Add("BossMod AI off");
            log.Warning("[dad][DutyIpc] Successful-session BossMod cleanup was retained: {Reason}", bossModFailure);
        }
        foreach (var command in cleanupCommands)
        {
            try
            {
                if (Plugin.CommandManager.ProcessCommand(command))
                    continue;

                failedCommands.Add(command);
                log.Warning("[dad][DutyIpc] Successful-session cleanup command was rejected: {Command}.", command);
            }
            catch (Exception ex)
            {
                failedCommands.Add(command);
                log.Warning(ex, "[dad][DutyIpc] Successful-session cleanup command threw: {Command}.", command);
            }
        }

        status.LastCleanupUtc = DateTime.UtcNow;
        status.LastCleanupFailedCommands = failedCommands;
        status.LastCleanupResult = failedCommands.Count == 0
            ? "Succeeded."
            : $"Completed with warnings; {failedCommands.Count} command(s) failed.";
        status.UpdatedAtUtc = status.LastCleanupUtc.Value;

        if (failedCommands.Count == 0)
        {
            log.Information(
                "[dad][DutyIpc] Successful final bridge session cleanup sent all issued commands: {Commands}.",
                string.Join(", ", cleanupCommands));
        }
        else
        {
            log.Warning(
                "[dad][DutyIpc] Successful final bridge session cleanup completed with failed command(s): {Commands}.",
                string.Join(", ", failedCommands));
        }
    }

    private void FailSession(string reason)
    {
        activeLootPolicyJson = DadDutyLootSettings.InactiveJson;
        lootSettings.EndRequest();
        status.LastFailure = string.IsNullOrWhiteSpace(reason) ? "Dad duty IPC executor failed." : reason;
        ReleaseFrenRiderDutySettings();
        log.Warning("[dad][DutyIpc] Bridge session failed: {Reason}", status.LastFailure);
        if (activeDuty != null)
        {
            Cancel(status.LastFailure);
            return;
        }
        var executor = activeExecutor;
        activeExecutor = null;
        activeDuty = null;
        ownedSessionId = string.Empty;
        requestedLoops = 0;
        completedLoops = 0;
        sessionStage = DadDutyIpcSessionStage.Stopped;
        status.UpdatedAtUtc = DateTime.UtcNow;

        if (executor == null)
            return;

        try
        {
            executor.Cancel(status.LastFailure);
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[dad][DutyIpc] Failed to cancel rejected bridge executor.");
        }
    }

    private void StopBridgeSession(string reason, bool clearFailure, bool preserveLootRequest = false)
    {
        activeLootPolicyJson = DadDutyLootSettings.InactiveJson;
        if (!preserveLootRequest) lootSettings.EndRequest();
        if (clearFailure) status.LastFailure = string.Empty;
        ReleaseFrenRiderDutySettings();
        gearPreparation.Reset();
        var executor = activeExecutor;
        activeExecutor = null;
        activeDuty = null;
        ownedSessionId = string.Empty;
        requestedLoops = 0;
        completedLoops = 0;
        sessionStage = DadDutyIpcSessionStage.Stopped;
        status.UpdatedAtUtc = DateTime.UtcNow;

        if (executor == null)
            return;

        try
        {
            executor.Cancel(reason);
        }
        catch (Exception ex)
        {
            status.LastFailure = ex.Message;
            status.UpdatedAtUtc = DateTime.UtcNow;
            log.Warning(ex, "[dad][DutyIpc] Failed to cancel bridge executor.");
        }
    }

    private bool TryApplyFrenRiderDutySettings(string runId, out string failure)
    {
        // Retain ownership before invoking: a thrown response may follow acceptance.
        frenRiderSettingsOwner = runId;
        try
        {
            if (pluginInterface.GetIpcSubscriber<string, string, bool>("FrenRider.Dad.ApplyQuestionableDutySettings")
                .InvokeFunc(runId, FrenRiderDutySettings))
            {
                log.Information("[dad][DutyIpc] Temporary FrenRider settings acquired for {SessionId}; ADS owns the final-loot departure path.", runId);
                failure = string.Empty;
                return true;
            }
            frenRiderSettingsOwner = string.Empty; // Rejection did not grant ownership.
            failure = "FrenRider rejected temporary duty settings; the duty bridge requires ADS handoff and ADS-managed departure.";
        }
        catch (Exception ex)
        {
            failure = $"FrenRider temporary duty settings IPC is unavailable; update FrenRider before running the duty bridge. {ex.Message}";
        }
        return false;
    }

    private void ReleaseFrenRiderDutySettings()
    {
        if (string.IsNullOrEmpty(frenRiderSettingsOwner)) return;
        var owner = frenRiderSettingsOwner;
        frenRiderSettingsOwner = string.Empty;
        try
        {
            if (!pluginInterface.GetIpcSubscriber<string, bool>("FrenRider.Dad.ReleaseQuestionableDutySettings").InvokeFunc(owner))
                throw new InvalidOperationException("FrenRider rejected the matching owner's release.");
            log.Information("[dad][DutyIpc] Temporary FrenRider settings released for {SessionId}.", owner);
        }
        catch (Exception ex)
        {
            frenRiderSettingsOwner = owner;
            var failure = $"Cannot release temporary FrenRider duty settings: {ex.Message}";
            status.LastFailure = string.IsNullOrEmpty(status.LastFailure) ? failure : $"{status.LastFailure} {failure}";
            log.Warning(ex, "[dad][DutyIpc] Temporary FrenRider settings release failed for {SessionId}.", owner);
        }
    }

    private static string ResolveExecutorFailure(DadModuleExecutionStatusDto executorStatus)
    {
        if (!string.IsNullOrWhiteSpace(executorStatus.FailureReason))
            return executorStatus.FailureReason;

        if (!string.IsNullOrWhiteSpace(executorStatus.BlockedReason))
            return executorStatus.BlockedReason;

        return string.IsNullOrWhiteSpace(executorStatus.Summary)
            ? "Dad duty IPC executor rejected the run."
            : executorStatus.Summary;
    }

    private DadDutyIpcRoute ResolveRoute()
        => unsynced || dutyMode.Equals("Regular", StringComparison.OrdinalIgnoreCase)
            ? DadDutyIpcRoute.LocalDuty
            : DadDutyIpcRoute.DutySupport;

    private DadDutyIpcDiagnostic DiagnoseTerritory(
        uint territoryType,
        string query,
        DadPlannerDutyOption? requestedDuty,
        uint requestedContentFinderConditionId)
    {
        DadDutyContentPathProbe probe;
        try
        {
            probe = EvaluateContentHasPath(territoryType);
        }
        catch (Exception ex)
        {
            probe = new DadDutyContentPathProbe
            {
                TerritoryType = territoryType,
                Result = false,
                Blocker = ex.Message,
            };
        }

        var route = ResolveRoute();
        DadPlannerDutyOption? routeDuty;
        string routeBlocker;
        bool routeAvailable;
        try
        {
            routeAvailable = TryResolveDuty(
                territoryType,
                route,
                logAmbiguousSelection: false,
                out routeDuty,
                out routeBlocker);
        }
        catch (Exception ex)
        {
            routeDuty = null;
            routeBlocker = ex.Message;
            routeAvailable = false;
        }
        var requestedRouteMatch = requestedDuty == null
            ? (bool?)null
            : DoesDutyMatchRoute(requestedDuty, route);
        var requestedDutyBlocker = requestedDuty == null || requestedRouteMatch == true
            ? string.Empty
            : BuildRequestedDutyBlocker(requestedDuty, route);
        if (requestedDuty != null && requestedRouteMatch == true && !IsMatureDutyCandidate(requestedDuty))
            requestedDutyBlocker = status.LastAdsMaturity;

        var blocker = ResolveDiagnosticBlocker(probe, routeAvailable, routeBlocker, requestedDutyBlocker);
        return new DadDutyIpcDiagnostic
        {
            AdsMaturity = status.LastAdsMaturity,
            Query = query,
            Registered = status.Registered,
            RegistrationState = status.RegistrationState,
            Mode = BuildModeStatusText(),
            Route = route.ToString(),
            TerritoryType = territoryType,
            RequestedContentFinderConditionId = requestedContentFinderConditionId,
            RequestedDutyName = requestedDuty?.DutyDisplayName ?? string.Empty,
            RequestedDutyRouteMatch = requestedRouteMatch,
            RequestedDutyBlocker = requestedDutyBlocker,
            ContentHasPathResult = probe.Result,
            CandidateCount = probe.CandidateCount,
            CompatibleCandidateCount = probe.CompatibleCandidateCount,
            ContentHasPathSelectedContentFinderConditionId = probe.SelectedContentFinderConditionId,
            ContentHasPathSelectedDutyName = probe.SelectedDutyName,
            ContentHasPathBlocker = probe.Blocker,
            RouteAvailable = routeAvailable,
            RouteContentFinderConditionId = routeDuty?.ContentFinderConditionId ?? 0,
            RouteDutyName = routeDuty?.DutyDisplayName ?? string.Empty,
            RouteBlocker = routeBlocker,
            Blocker = blocker,
        };
    }

    private DadDutyIpcDiagnostic BuildUnavailableDiagnostic(
        string query,
        uint territoryType,
        uint requestedContentFinderConditionId,
        DadPlannerDutyOption? requestedDuty,
        string blocker)
    {
        var route = ResolveRoute();
        return new DadDutyIpcDiagnostic
        {
            Query = query,
            Registered = status.Registered,
            RegistrationState = status.RegistrationState,
            Mode = BuildModeStatusText(),
            Route = route.ToString(),
            TerritoryType = territoryType,
            RequestedContentFinderConditionId = requestedContentFinderConditionId,
            RequestedDutyName = requestedDuty?.DutyDisplayName ?? string.Empty,
            RequestedDutyRouteMatch = requestedDuty == null ? (bool?)null : DoesDutyMatchRoute(requestedDuty, route),
            RequestedDutyBlocker = requestedDuty == null ? string.Empty : BuildRequestedDutyBlocker(requestedDuty, route),
            ContentHasPathResult = false,
            ContentHasPathBlocker = blocker,
            RouteAvailable = false,
            RouteBlocker = blocker,
            Blocker = blocker,
        };
    }

    private bool TryResolveDuty(
        uint territoryType,
        DadDutyIpcRoute route,
        bool logAmbiguousSelection,
        out DadPlannerDutyOption? duty,
        out string blocker)
    {
        var candidates = presetProviderService.GetPlannerDutyOptionsForTerritory(territoryType)
            .Where(IsDutyIpcCompatibleCandidate)
            .OrderBy(static option => option.ContentFinderConditionId)
            .ToList();

        var routeCandidates = route switch
        {
            DadDutyIpcRoute.DutySupport => candidates.Where(static option => option.SupportsDutySupport),
            _ => candidates.Where(option => !unsynced || option.AllowUndersized),
        };
        duty = routeCandidates.FirstOrDefault(IsMatureDutyCandidate);

        if (duty != null)
        {
            if (logAmbiguousSelection && candidates.Count > 1)
            {
                log.Information(
                    "[dad][DutyIpc] Territory {TerritoryType} matched {CandidateCount} CFC row(s); selected {DutyName} #{ContentFinderConditionId}.",
                    territoryType,
                    candidates.Count,
                    duty.DutyDisplayName,
                    duty.ContentFinderConditionId);
            }

            blocker = string.Empty;
            return true;
        }

        blocker = routeCandidates.Any()
            ? $"No QST-eligible ADS maturity for territory {territoryType}: {status.LastAdsMaturity}"
            : route == DadDutyIpcRoute.DutySupport
            ? $"Territory {territoryType} has no Dad Duty Support-compatible ContentFinderCondition row."
            : unsynced
                ? $"Territory {territoryType} has no Dad local duty row that allows undersized/unsynced queueing."
                : $"Territory {territoryType} has no Dad local duty ContentFinderCondition row.";
        return false;
    }

    private DadDutyContentPathProbe EvaluateContentHasPath(uint territoryType)
    {
        status.LastAdsMaturity = "No compatible catalog row for this territory.";
        var candidates = presetProviderService.GetPlannerDutyOptionsForTerritory(territoryType)
            .OrderBy(static option => option.ContentFinderConditionId)
            .ToList();
        var queriedCandidates = candidates
            .Where(IsDutyIpcCompatibleCandidate)
            .Select(option => (Duty: option, Maturity: ReadDutyMaturity(option)))
            .ToList();
        var compatibleCandidates = queriedCandidates
            .Where(candidate => candidate.Maturity.Eligible)
            .ToList();
        var selected = compatibleCandidates.FirstOrDefault();
        if (selected.Duty != null)
            status.LastAdsMaturity = $"{selected.Duty.DutyDisplayName} #{selected.Duty.ContentFinderConditionId}: {selected.Maturity.Summary}";
        return new DadDutyContentPathProbe
        {
            TerritoryType = territoryType,
            Result = selected.Duty != null,
            CandidateCount = candidates.Count,
            CompatibleCandidateCount = compatibleCandidates.Count,
            SelectedContentFinderConditionId = selected.Duty?.ContentFinderConditionId ?? 0,
            SelectedDutyName = selected.Duty?.DutyDisplayName ?? string.Empty,
            Blocker = selected.Duty == null
                ? $"No Dad-compatible duty with ADS maturity > 0 found for territory {territoryType}. {status.LastAdsMaturity}"
                : string.Empty,
        };
    }

    private void RecordContentHasPathProbe(DadDutyContentPathProbe probe)
    {
        status.LastTerritoryType = probe.TerritoryType;
        status.LastContentHasPathTerritoryType = probe.TerritoryType;
        status.LastContentHasPathResult = probe.Result;
        status.LastContentHasPathCandidateCount = probe.CandidateCount;
        status.LastContentHasPathCompatibleCandidateCount = probe.CompatibleCandidateCount;
        status.LastContentHasPathSelectedContentFinderConditionId = probe.SelectedContentFinderConditionId;
        status.LastContentHasPathSelectedDutyName = probe.SelectedDutyName;
        status.LastContentHasPathBlocker = probe.Blocker;
        status.LastContentHasPathUtc = DateTime.UtcNow;
        status.UpdatedAtUtc = status.LastContentHasPathUtc.Value;
    }

    private void RecordContentHasPathFailure(uint territoryType, string blocker)
    {
        status.LastTerritoryType = territoryType;
        status.LastContentHasPathTerritoryType = territoryType;
        status.LastContentHasPathResult = false;
        status.LastContentHasPathCandidateCount = 0;
        status.LastContentHasPathCompatibleCandidateCount = 0;
        status.LastContentHasPathSelectedContentFinderConditionId = 0;
        status.LastContentHasPathSelectedDutyName = string.Empty;
        status.LastContentHasPathBlocker = blocker;
        status.LastContentHasPathUtc = DateTime.UtcNow;
        status.UpdatedAtUtc = status.LastContentHasPathUtc.Value;
    }

    private string ResolveDiagnosticBlocker(
        DadDutyContentPathProbe probe,
        bool routeAvailable,
        string routeBlocker,
        string requestedDutyBlocker)
    {
        if (!status.Registered)
            return string.IsNullOrWhiteSpace(status.RegistrationState)
                ? "Dad duty IPC is not registered."
                : status.RegistrationState;

        if (!probe.Result)
            return probe.Blocker;

        if (!routeAvailable)
            return routeBlocker;

        return requestedDutyBlocker;
    }

    private bool DoesDutyMatchRoute(DadPlannerDutyOption option, DadDutyIpcRoute route)
    {
        if (!IsDutyIpcCompatibleCandidate(option))
            return false;

        return route switch
        {
            DadDutyIpcRoute.DutySupport => option.SupportsDutySupport,
            DadDutyIpcRoute.LocalDuty => !unsynced || option.AllowUndersized,
            _ => false,
        };
    }

    private string BuildRequestedDutyBlocker(DadPlannerDutyOption option, DadDutyIpcRoute route)
    {
        if (!IsDutyIpcCompatibleCandidate(option))
            return $"ContentFinderCondition #{option.ContentFinderConditionId} is not Dad-compatible.";

        return route switch
        {
            DadDutyIpcRoute.DutySupport when !option.SupportsDutySupport =>
                $"{option.DutyDisplayName} #{option.ContentFinderConditionId} is not marked as Duty Support content.",
            DadDutyIpcRoute.LocalDuty when unsynced && !option.AllowUndersized =>
                $"{option.DutyDisplayName} #{option.ContentFinderConditionId} does not allow undersized/unsynced queueing.",
            _ => string.Empty,
        };
    }

    private DadRunRequest BuildRunRequest(
        DadPlannerDutyOption duty,
        DadDutyIpcRoute route,
        bool runUnsynced)
    {
        var request = new DadRunRequest
        {
            RequestedAtUtc = DateTime.UtcNow,
            RequestedBy = "Dad duty IPC",
            StopPolicy = new DadRunStopPolicy
            {
                Mode = DadPlannerStopMode.AfterRuns,
                AfterRuns = 1,
                SafetyCap = 1,
            },
            Orchestration = new DadOrchestrationIntent
            {
                AuthorityMode = DadAuthorityMode.LocalOnly,
                LocalOnlyOverride = true,
                TransportMode = DadTransportMode.LocalOnly,
                QueueAuthority = DadQueueAuthority.LocalOnly,
                ModuleTarget = route == DadDutyIpcRoute.DutySupport ? DadModuleId.DutySupport : DadModuleId.Duty,
                RequirePostArReady = false,
                RosterIntent = new DadRosterIntent
                {
                    ExpectedPartySize = 1,
                    RequireRemoteParticipants = false,
                },
                ExecutionConstraintSummary = route == DadDutyIpcRoute.DutySupport
                    ? "DadDutyIpcDutySupport"
                    : runUnsynced
                        ? "DadDutyIpcLocalDutyUnsynced"
                        : "DadDutyIpcLocalDuty",
            },
        };

        if (route == DadDutyIpcRoute.DutySupport)
        {
            request.DutySupport = new DadDutySupportTask
            {
                ContentFinderConditionId = duty.ContentFinderConditionId,
                DutyName = duty.DutyDisplayName,
                Attempts = 1,
            };
        }
        else
        {
            request.Dungeon = new DadDungeonTask
            {
                Count = 1,
                Frequency = DadRunRequestOptions.FrequencyPerArRun,
                ContentFinderConditionId = duty.ContentFinderConditionId,
                SelectedDungeon = duty.DutyDisplayName,
                ExecutionPreference = DadRunRequestOptions.TrustThenDutySupport,
                QueueViaLanParty = false,
                Unsynced = runUnsynced,
            };
        }

        return request;
    }

    private DadRunPlan BuildExecutorPlan(
        DadPlannerDutyOption duty,
        DadDutyIpcRoute route,
        int loopNumber)
    {
        var request = BuildRunRequest(duty, route, activeUnsynced);
        request.RequestId = $"{ownedSessionId}-loop-{loopNumber}";
        var moduleId = route == DadDutyIpcRoute.DutySupport
            ? DadModuleId.DutySupport
            : DadModuleId.Duty;
        var displayName = route == DadDutyIpcRoute.DutySupport
            ? "Duty Support"
            : "Local Duty";

        return new DadRunPlan
        {
            Request = request,
            CompositeModuleId = moduleId,
            Orchestration = request.Orchestration,
            Summary = $"{displayName} {duty.DutyDisplayName}",
            RequiredParticipantCount = 1,
            RequiresRemoteParticipants = false,
            Modules =
            [
                new DadPlannedModuleExecution
                {
                    ModuleId = moduleId,
                    DisplayName = displayName,
                    OwnerLabel = "Dad duty IPC",
                    ExpectedPartySize = 1,
                    RequiresPeers = false,
                    Summary = $"{displayName} {duty.DutyDisplayName}",
                },
            ],
        };
    }

    private static IReadOnlyList<DadParticipantSnapshot> BuildLocalParticipants(string runId)
        =>
        [
            new DadParticipantSnapshot
            {
                RunId = runId,
                AuthorityMode = DadAuthorityMode.LocalOnly,
                Role = DadOrchestrationRole.Leader,
                WorkerRole = DadWorkerRole.ClientDad,
                State = DadParticipantState.Ready,
                ClaimState = DadClaimState.Granted,
                LeaseState = DadParticipantLeaseState.Granted,
                IsLocalClient = true,
                IsAuthority = true,
                IsAvailable = true,
                IsEligibleForRun = true,
                PostArReady = true,
                AssignedSlotId = DadPlannerSlotRules.LeaderSlotId,
                StatusText = "Dad duty IPC local participant.",
            },
        ];

    private string BuildModeStatusText()
    {
        var route = ResolveRoute();
        return route == DadDutyIpcRoute.LocalDuty
            ? unsynced
                ? "Regular / Unsynced"
                : "Regular"
            : "Support";
    }

    private void RefreshStatus()
    {
        status.SessionState = sessionStage == DadDutyIpcSessionStage.Leaving ? "Leaving duty" : sessionStage.ToString();
        if (status.Registered)
            status.RegistrationState = "Dad duty IPC registered.";
        else if (string.IsNullOrWhiteSpace(status.RegistrationState))
            status.RegistrationState = "Not registered.";

        status.LastMode = BuildModeStatusText();
        status.UpdatedAtUtc = DateTime.UtcNow;
    }

    private void RegisterFunc<TReturn>(string name, Func<TReturn> func)
    {
        var provider = pluginInterface.GetIpcProvider<TReturn>(name);
        provider.RegisterFunc(() => InvokeOnFrameworkThread(func));
        disposeActions.Add(provider.UnregisterFunc);
    }

    private void RegisterFunc<TArg1, TReturn>(string name, Func<TArg1, TReturn> func)
    {
        var provider = pluginInterface.GetIpcProvider<TArg1, TReturn>(name);
        provider.RegisterFunc(argument => InvokeOnFrameworkThread(() => func(argument)));
        disposeActions.Add(provider.UnregisterFunc);
    }

    private void RegisterAction<TReturn>(string name, Action action)
    {
        var provider = pluginInterface.GetIpcProvider<TReturn>(name);
        provider.RegisterAction(() => InvokeOnFrameworkThread(action));
        disposeActions.Add(provider.UnregisterAction);
    }

    private void RegisterAction<TArg1, TArg2, TReturn>(string name, Action<TArg1, TArg2> action)
    {
        var provider = pluginInterface.GetIpcProvider<TArg1, TArg2, TReturn>(name);
        provider.RegisterAction((argument1, argument2) =>
            InvokeOnFrameworkThread(() => action(argument1, argument2)));
        disposeActions.Add(provider.UnregisterAction);
    }

    private void RegisterAction<TArg1, TReturn>(string name, Action<TArg1> action)
    {
        var provider = pluginInterface.GetIpcProvider<TArg1, TReturn>(name);
        provider.RegisterAction(argument => InvokeOnFrameworkThread(() => action(argument)));
        disposeActions.Add(provider.UnregisterAction);
    }

    private void RegisterAction<TArg1, TArg2, TArg3, TReturn>(string name, Action<TArg1, TArg2, TArg3> action)
    {
        var provider = pluginInterface.GetIpcProvider<TArg1, TArg2, TArg3, TReturn>(name);
        provider.RegisterAction((argument1, argument2, argument3) =>
            InvokeOnFrameworkThread(() => action(argument1, argument2, argument3)));
        disposeActions.Add(provider.UnregisterAction);
    }

    private static T InvokeOnFrameworkThread<T>(Func<T> func)
        => Plugin.Framework.IsInFrameworkUpdateThread
            ? func()
            : Plugin.Framework.RunOnFrameworkThread(func).GetAwaiter().GetResult();

    private static void InvokeOnFrameworkThread(Action action)
    {
        if (Plugin.Framework.IsInFrameworkUpdateThread)
        {
            action();
            return;
        }

        Plugin.Framework.RunOnFrameworkThread(action).GetAwaiter().GetResult();
    }

    private void Unregister()
    {
        foreach (var disposeAction in disposeActions)
        {
            try
            {
                disposeAction();
            }
            catch (Exception ex)
            {
                log.Debug(ex, "[dad][DutyIpc] IPC unregister action failed.");
            }
        }

        disposeActions.Clear();
        status.Registered = false;
    }

    private static bool IsDutyIpcCompatibleCandidate(DadPlannerDutyOption option)
        => option.ContentFinderConditionId != 0 &&
           (option.SupportsDutySupport || option.SupportsTrust || !string.IsNullOrWhiteSpace(option.DutyDisplayName));

    private bool IsMatureDutyCandidate(DadPlannerDutyOption option)
        => ReadDutyMaturity(option).Eligible;

    private DadAdsDutyMaturity ReadDutyMaturity(DadPlannerDutyOption option)
    {
        var maturity = adsService.GetDutyMaturity(option.TerritoryType, option.ContentFinderConditionId);
        status.LastAdsMaturity = $"{option.DutyDisplayName} #{option.ContentFinderConditionId}: {maturity.Summary}";
        log.Debug("[dad][DutyIpc] {Maturity}", status.LastAdsMaturity);
        return maturity;
    }
}

internal enum DadDutyIpcRoute
{
    DutySupport,
    LocalDuty,
}

internal enum DadDutyIpcSessionStage
{
    Stopped,
    Running,
    Leaving,
    Preparing,
}

internal static class DadDutyIpcContract
{
    public const string ApiVersion = "dad.Duty.ApiVersion";
    public const string GetLastFailure = "dad.Duty.GetLastFailure";
    public const string GetLootPolicyJson = "dad.Duty.GetLootPolicyJson";
    public const string ContentHasPath = "dad.Duty.ContentHasPath";
    public const string GetConfig = "dad.Duty.GetConfig";
    public const string SetConfig = "dad.Duty.SetConfig";
    public const string Run = "dad.Duty.Run";
    public const string Start = "dad.Duty.Start";
    public const string IsStopped = "dad.Duty.IsStopped";
    public const string Stop = "dad.Duty.Stop";
}
