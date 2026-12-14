using AethertekUI;
using AethertekUI.Dalamud;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Utility;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ManagedFontAtlas;
using System.Numerics;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Collections.Immutable;
using AutoParty.Contracts;
using Dalamud.Game.Command;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.IoC;
using Dalamud.Interface.Windowing;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using ClassJob = Lumina.Excel.Sheets.ClassJob;
using dad.Models;
using dad.Services;
using dad.Windows;

namespace dad;

public sealed partial class Plugin : IDalamudPlugin
{
    private static readonly TimeSpan RemoteAuthorityStatusRefreshInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RemoteAuthorityStatusStaleThreshold = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan EndpointApplyAuthorityRefreshSuppression = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan PlannerUiCacheSlowRebuildThreshold = TimeSpan.FromMilliseconds(25);
    private static readonly TimeSpan PlannerUiCacheSlowRebuildLogCooldown = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DebouncedUiWriteDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PairedDirectoryRefreshCooldown = TimeSpan.FromSeconds(60);

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static IPartyList PartyList { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static IDutyState DutyState { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IKeyState KeyState { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static IToastGui ToastGui { get; private set; } = null!;
    [PluginService] internal static IDtrBar DtrBar { get; private set; } = null!;
    [PluginService] internal static IGameInteropProvider GameInteropProvider { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static INotificationManager NotificationManager { get; private set; } = null!;

    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;

    internal static string? ReadNativePartyPrompt(uint row)
        => DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRowOrDefault(row)?.Text.ToMacroString();

    private MaterialTextHost shapedText = null!;
    private DadFonts uiFonts = null!;
    private UiText uiText = null!;
    private MaterialTheme uiTheme = null!;
    private readonly MaterialUiSoundPlayer uiSounds = new();
    private readonly Dictionary<Window, TitleBarButton> soundTitleButtons = new();
    private MaterialOptions<string> languageOptions = null!;
    private string appliedLanguage = string.Empty;
    private uint appliedAccent;
    private Vector3 accentDraft;
    private MaterialColorSettings colorDraft = new();
    private MaterialColorSettings? appliedSavedColors;
    private MaterialColorSettings? appliedColors;
    private int checkedFontGeneration = -1;
    private bool fontIssueLogged;
    private MaterialGlassRenderer? backgroundGlass;
    private readonly FileDialogManager glassImagePicker = new();
    internal bool BackgroundBlurEnabled => Configuration.UiStylingEnabled &&
        Configuration.UiColors.HasBackgroundBlur(Configuration.UiColors.Mode);
    private readonly MaterialWindowFold fontStatusFold = new();
    private readonly MaterialWindowDecorations fontStatusDecorations = new();
    private readonly Dictionary<string, MaterialWindowOpacity> windowOpacities = new();
    private readonly Action<ImGuiWindowPtr> prepareFontStatusDecorations;

    public Configuration Configuration { get; }
    public ConfigManager ConfigManager { get; }
    public DadDependencyService DependencyService { get; }
    public DadExternalPluginCapabilityService ExternalPluginCapabilityService { get; }
    public DadXadbClient XadbClient { get; }
    internal InfoProxyPartyInviteGateway PartyInviteGateway { get; }
    internal DadPartyTeardownService PartyTeardownService { get; }
    public DadPresenceService PresenceService { get; }
    public DadVermaxionIpcService VermaxionIpcService { get; }
    public DadAutoRetainerIpcService AutoRetainerIpcService { get; }
    public DadLifestreamIpcService LifestreamIpcService { get; }
    public DadTitleMenuReadinessService TitleMenuReadinessService { get; }
    public DadWakeTakeoverService WakeTakeoverService { get; }
    public DadRouletteRewardProbeService RouletteRewardProbeService { get; }
    public DadClaimService ClaimService { get; }
    public DadTransportService TransportService { get; }
    public DadAutoPartyService AutoPartyService { get; }
    public DadAutoPartyEndpointService AutoPartyEndpointService { get; }
    internal DadAutoPartyParticipantBridge AutoPartyParticipantBridge { get; }
    public DadAlliancePartyFinderService AlliancePartyFinderService { get; }
    public DadAutoPartyFleetMatrixService AutoPartyFleetMatrixService { get; }
    public DadPresetBatchWizardService PresetBatchWizardService { get; }
    public DadCharacterIntelligenceService CharacterIntelligenceService { get; }
    public DadRosterCatalogService RosterCatalogService { get; }
    public DadProfileDirectoryService ProfileDirectoryService { get; }
    public DadKrangleService KrangleService { get; }
    internal DadKranglerPrivacyLeaseService KranglerPrivacyLeaseService { get; }
    public DadShareService ShareService { get; }
    internal DadCharacterFilterSessionState CharacterFilterSessionState { get; } = new();
    public DadPresetPlannerOptions PlannerOptions => Configuration.PlannerOptions;
    public IReadOnlyList<DadPlannerGroup> PlannerGroups => Configuration.PlannerGroups;
    public DadPresetProviderService PresetProviderService { get; }
    public DadModuleRegistry ModuleRegistry { get; }
    public DadPlannerService PlannerService { get; }
    public DadPartyAssemblyService PartyAssemblyService { get; }
    public DadDutyQueueService DutyQueueService { get; }
    public DadLocalDutyQueueService LocalDutyQueueService { get; }
    public DadNpcDutyQueueService NpcDutyQueueService { get; }
    public DadDutySupportAdsService DutySupportAdsService { get; }
    public DadCombatRotationService CombatRotationService { get; }
    internal DadFrenRiderProfileTransferService FrenRiderProfileTransferService { get; }
    public DadMogtomeIpcService MogtomeIpcService { get; }
    public DadLootGoblinIpcService LootGoblinIpcService { get; }
    public DadGatherBuddyService GatherBuddyService { get; }
    public DadQueueExecutionService QueueExecutionService { get; }
    public DadWorkerExecutionService WorkerExecutionService { get; }
    public DadSchedulerService SchedulerService { get; }
    public DadCoordinatorService RunCoordinatorService { get; }
    public DadDutyIpcService DutyIpcService { get; }
    public WindowSystem WindowSystem { get; } = new(PluginInfo.InternalName);
    public string LastIssueReportStatus { get; private set; } = "No Dad issue report generated this session.";
    public string LastIssueReportPath { get; private set; } = string.Empty;
    public DateTime? LastIssueReportUtc { get; private set; }

    public bool PairedDirectoryRefreshInProgress => pairedDirectoryRefreshTask is { IsCompleted: false };

    public TimeSpan PairedDirectoryRefreshCooldownRemaining
    {
        get
        {
            var remaining = nextPairedDirectoryRefreshUtc - DateTime.UtcNow;
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }
    }

    public DadPairedDirectoryRefreshResult LastPairedDirectoryRefresh => lastPairedDirectoryRefresh;

    private readonly MainWindow mainWindow;
    private readonly ConfigWindow configWindow;
    private readonly SetupWizardWindow setupWizardWindow;
    private readonly DadShoppingWizardWindow shoppingWizardWindow;
    private readonly DadMiniStatusWindow miniStatusWindow;
    private readonly DadQuickPanelWindow quickPanelWindow;
    private readonly DadClientReconnectWindow clientReconnectWindow;
    private readonly DadDependenciesWindow dependenciesWindow;
    private readonly DadAutoPartyFleetMatrixWindow autoPartyFleetMatrixWindow;
    private readonly DadPresetBatchWizardWindow presetBatchWizardWindow;
    private readonly DadAutoPartyWindow autoPartyWindow;
    private readonly DadIpcService dadIpcService;
    private readonly DadBackgroundTaskObserver backgroundTasks;
    private readonly DadConfigurationPersistenceCoordinator configurationPersistence;
    private readonly CancellationTokenSource backgroundCancellation = new();
    private readonly DadAutoPartyInboundRuntime autoPartyInboundRuntime;
    private readonly object authorityCacheGate = new();
    private IDtrBarEntry? dtrEntry;
    private DadRunResult? cachedAuthorityRun;
    private string cachedAuthorityEndpoint = string.Empty;
    private DateTime nextAuthorityStatusRefreshUtc = DateTime.MinValue;
    private DateTime suppressRemoteAuthorityRefreshUntilUtc = DateTime.MinValue;
    private DateTime? lastAuthorityRefreshSucceededUtc;
    private DateTime? lastAuthorityRefreshAttemptUtc;
    private bool authorityRefreshInFlight;
    private DateTime nextPairedDirectoryRefreshUtc = DateTime.MinValue;
    private Task? pairedDirectoryRefreshTask;
    private DadPairedDirectoryRefreshResult lastPairedDirectoryRefresh =
        DadPairedDirectoryRefreshResult.NotRun();
    private string lastAuthorityRefreshFailure = string.Empty;
    private string lastLoggedAuthorityEndpointKey = string.Empty;
    private string lastLoggedAuthorityRefreshKey = string.Empty;
    private string lastLoggedAuthorityViewKey = string.Empty;
    private string lastCoordinatorProvenanceDiagnostic = string.Empty;
    private string cachedPlannerPreviewSignature = string.Empty;
    private string cachedPlannerPreviewRequestId = string.Empty;
    private DateTime cachedPlannerPreviewRequestedAtUtc = DateTime.MinValue;
    private readonly DadProjectionCache<DadPlannerUiCacheKey, DadPlannerUiSnapshot> plannerUiProjectionCache = new();
    private readonly DadProjectionCache<DadPlannerSchedulerCacheKey, DadSchedulerPreview>
        plannerSchedulerProjectionCache = new();
    private readonly DadSemanticRevisionTracker<DadPlannerRunSemantic> plannerRunRevisionTracker = new();
    private readonly DadSemanticRevisionTracker<DadPlannerDependencySemantic> plannerDependencyRevisionTracker = new();
    private long lastPlannerDependencyLocalRevision = -1;
    private long lastPlannerDependencyTransportRevision = -1;
    private readonly Dictionary<string, DadLevelSeekDisplayState> cachedScheduleLevelSeekDisplays = new(StringComparer.OrdinalIgnoreCase);
    private (long Roster, long Catalog, long Transport) cachedScheduleLevelSeekRevision;
    private long plannerUiCacheGeneration;
    private string plannerUiCacheInvalidationReason = "cold";
    private DateTime lastSlowPlannerUiCacheLogUtc = DateTime.MinValue;
    private long plannerUiCacheHitCount;
    private long plannerUiCacheMissCount;
    private long plannerSchedulerCacheHitCount;
    private long plannerSchedulerCacheMissCount;
    private double plannerUiCacheLastRebuildMilliseconds;
    private double plannerUiCacheMaxRebuildMilliseconds;
    private DateTime plannerUiCacheLastRebuiltAtUtc = DateTime.MinValue;
    private string plannerUiCacheLastRebuildReason = "cold";
    private DadPlannerValidationFeedback? plannerValidationFeedback;
    private readonly DadRosterKnowledgeLearningCursor rosterKnowledgeLearningCursor = new();
    private readonly Dictionary<string, DebouncedUiWrite> debouncedUiWrites = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> pendingAccountAliasDrafts = new(StringComparer.OrdinalIgnoreCase);
    private readonly DadLocalLifecycleCleanup localLifecycleCleanup;
    private readonly DadRuntimeReadinessObserver runtimeReadinessObserver;
    private readonly DadAutoPartyRuntimeBindingStore autoPartyRuntimeBindingStore = new();
    private readonly DadAutoPartyInboundAdmissionService autoPartyInboundAdmissionService;
    private readonly DadAutoPartyRelayPump autoPartyRelayPump;
    private IReadOnlyList<DadLevelingJobDescriptor>? levelingJobCatalog;
    private bool standaloneCrewDisbandActive;
    private string standaloneCrewDisbandSummary = "No standalone disband is active.";
    private const string LocalNpcProjectionBuildMarker = "serial-native-fallback-recovery-20261029-03";
    private readonly DateTime pluginLoadedAtUtc = DateTime.UtcNow;

    private sealed class DebouncedUiWrite
    {
        public DateTime DueAtUtc { get; init; }
        public Type ValueType { get; init; } = typeof(object);
        public object? Baseline { get; init; }
        public Func<bool> Commit { get; init; } = static () => false;
    }

    private sealed class CrewFormationSelection
    {
        public DadPlannerGroup SourceGroup { get; init; } = new();
        public DadPlannerGroup EffectiveGroup { get; init; } = new();
        public DadPlannerRunRequestPreview RequestPreview { get; init; } = new();
        public DadActivityPreset AlliancePreview { get; init; } = new();
        public DadCrewFormationClassification Classification { get; init; } =
            new(DadCrewFormationMode.Unavailable, "Unavailable", "Crew Formation is unavailable.");
    }

    public Plugin()
    {
        var hostRuntime = Environment.Version;
        if (hostRuntime.Major != 10 || hostRuntime < new Version(10, 0, 14))
        {
            throw new NotSupportedException(
                $"DAD requires the Dalamud/XIVLauncher .NET 10 host runtime 10.0.14 or later " +
                $"to address CVE-2026-111497. Current host runtime: {hostRuntime}. " +
                "Update Dalamud/XIVLauncher and restart FFXIV.");
        }

        DadWorldLocationRuntime.ClearCache();
        prepareFontStatusDecorations = fontStatusDecorations.Prepare;
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        var autoPartyIdentityStore = new DadAutoPartyDpapiEndpointIdentityStore(
            Path.Combine(PluginInterface.ConfigDirectory.FullName, "autoparty", "identity"));
        var autoPartyWebhookStore = new DadAutoPartyDpapiWebhookCredentialStore(
            Path.Combine(PluginInterface.ConfigDirectory.FullName, "autoparty", "mailbox"));
        var configurationChanged = DadAutoPartyConfigurationMigration.Migrate(
            Configuration,
            autoPartyIdentityStore,
            autoPartyWebhookStore);
        configurationChanged |= Configuration.ApplyCompactDefaults();
        backgroundTasks = new DadBackgroundTaskObserver(Log, "plugin");
        configurationPersistence = new DadConfigurationPersistenceCoordinator(
            () => PluginInterface.SavePluginConfig(Configuration),
            onFailure: OnConfigurationPersistenceFailure);
        Configuration.AttachPersistenceCoordinator(configurationPersistence);
        // Translation/theme initialization can fail. Do it before acquiring native
        // callbacks or opening transport sockets: Dalamud cannot call Dispose on
        // a plugin instance whose constructor never completed.
        ApplyAppearance();
        var obsoleteDailyProofs = Configuration.DailyRouletteCompletions?.Count(row => row != null &&
            row.Proof == DadDailyRouletteProof.RewardReceived &&
            row.RewardTextProofVersion != DadRouletteRewardProbeIdentityRules.CurrentRewardTextProofVersion) ?? 0;
        if (obsoleteDailyProofs > 0)
            Log.Warning("[dad] Ignoring {Count} obsolete visibility-only Daily receipts; these cannot skip entries and require fresh exact localized status inspection.", obsoleteDailyProofs);
        if (configurationChanged)
            Configuration.Save();
        var historyChanged = Configuration.RunHistory == null;
        Configuration.RunHistory ??= [];
        historyChanged |= DadRunHistoryPersistenceRules.CompactLegacyHistory(Configuration.RunHistory);
        if (historyChanged)
            Configuration.Save();
        EnsureClientAccountId();
        ConfigManager = new ConfigManager(PluginInterface, Log);
        ConfigManager.EnsureAccountSelected(Configuration.ClientAccountId, "Dad client");
        DependencyService = new DadDependencyService(PluginInterface, Log);
        ExternalPluginCapabilityService = new DadExternalPluginCapabilityService();
        XadbClient = new DadXadbClient(PluginInterface, Log);
        VermaxionIpcService = new DadVermaxionIpcService(PluginInterface, Log);
        AutoRetainerIpcService = new DadAutoRetainerIpcService(PluginInterface, Log);
        LifestreamIpcService = new DadLifestreamIpcService(PluginInterface);
        TitleMenuReadinessService = new DadTitleMenuReadinessService(
            Framework,
            ClientState,
            Condition,
            KeyState);
        PartyInviteGateway = new InfoProxyPartyInviteGateway(Configuration, Framework, PlayerState, PartyList, Condition, Log);
        PartyTeardownService = new DadPartyTeardownService(Configuration, PartyList, PlayerState, Condition, Log);
        var requestedJobPreparationGate = new DadRequestedJobPreparationGate();
        var classJobGearsetGateway = new DadClassJobGearsetGateway(Framework);
        PresenceService = new DadPresenceService(
            Configuration,
            ConfigManager,
            VermaxionIpcService,
            AutoRetainerIpcService,
            LifestreamIpcService,
            PartyInviteGateway,
            PartyTeardownService,
            requestedJobPreparationGate,
            classJobGearsetGateway,
            Log);
        PresenceService.ConfigureDependencySnapshotProvider(() => DependencyService.Snapshot);
        WakeTakeoverService = new DadWakeTakeoverService(
            new DadWakeTakeoverTarget(
                Configuration,
                ConfigManager,
                PresenceService,
                AutoRetainerIpcService,
                LifestreamIpcService,
                VermaxionIpcService,
                TitleMenuReadinessService,
                CommandManager,
                Log),
            preCommitBudget: TimeSpan.FromSeconds(Configuration.AutoRetainerBusyTimeoutSeconds),
            diagnostic: message => Log.Information("[dad] Wake takeover epoch transition {Diagnostic}.", message));
        VermaxionIpcService.ReservationGranted += WakeTakeoverService.OnVermaxionReservationGranted;
        AutoRetainerIpcService.CharacterPostprocessReady += WakeTakeoverService.OnCharacterPostprocessReady;
        ClaimService = new DadClaimService();
        RouletteRewardProbeService = new DadRouletteRewardProbeService(Framework, PresenceService, Log);
        TransportService = new DadTransportService(
            Configuration,
            PresenceService,
            ClaimService,
            WakeTakeoverService,
            RouletteRewardProbeService,
            Log);
        var autoPartyLegacyTokenStore = new DadAutoPartyDpapiDiscordTokenStore(
            Path.Combine(PluginInterface.ConfigDirectory.FullName, "autoparty", "discord"));
        AutoPartyService = new DadAutoPartyService(
            Configuration.AutoParty,
            autoPartyIdentityStore,
            () => Configuration.PluginEnabled,
            Configuration.Save,
            () => Configuration.PluginEnabled,
            autoPartyWebhookStore);
        configurationChanged |= Configuration.ApplyCompactDefaults();
        FrenRiderProfileTransferService = new DadFrenRiderProfileTransferService(PluginInterface, Log);
        AutoPartyParticipantBridge = new DadAutoPartyParticipantBridge(
            Configuration.AutoParty,
            GetCurrentAutoPartyRemoteBindings,
            GetCurrentAutoPartyCrewCandidates,
            () => Configuration.CombatRotationMode == DadCombatRotationMode.UseFrenRider,
            FrenRiderProfileTransferService.ResolveAndEncode);
        AutoPartyEndpointService = new DadAutoPartyEndpointService(
            Configuration.AutoParty,
            autoPartyWebhookStore,
            autoPartyLegacyTokenStore,
            AutoPartyService.Connector,
            Configuration.Save,
            safeCode => Log.Warning("[dad] AutoParty endpoint transition {SafeCode}.", safeCode),
            identityStore: autoPartyIdentityStore,
            listingPublicationProvider: BuildAutoPartyListingPublication,
            prepareListingPublication: RefreshAutoPartyPublicationRoster,
            persistConfiguration: PersistConfigurationNow,
            isConfigurationPersisted: IsConfigurationPersisted);
        AutoPartyService.ConfigureListingPublicationChanged(
            AutoPartyEndpointService.ScheduleListingPublication);
        autoPartyInboundAdmissionService = DadRuntimeHandlers.CreateAutoPartyAdmission(
            Configuration, PresenceService, TransportService, WakeTakeoverService, ClaimService);
        autoPartyRelayPump = new DadAutoPartyRelayPump(
            Configuration.AutoParty,
            autoPartyIdentityStore,
            AutoPartyService.Connector,
            AutoPartyService,
            AutoPartyParticipantBridge,
            new DadAutoPartyFilePendingOperationStore(
                Path.Combine(PluginInterface.ConfigDirectory.FullName, "autoparty", "pending")),
            inboundProposalStore: new DadAutoPartyFileInboundProposalStore(
                Path.Combine(PluginInterface.ConfigDirectory.FullName, "autoparty", "pending")),
            inboundListingPublicationProvider: BuildAutoPartyListingPublication,
            inboundAdmissionWithPublication: autoPartyInboundAdmissionService.Admit,
            restoreInboundProposal: autoPartyInboundAdmissionService.RestoreProposal,
            renewInboundProposal: (proposal, previousExpiresAt, newExpiresAt) =>
                AutoPartyService.RenewOwnedProposal(proposal, previousExpiresAt, newExpiresAt).Allowed,
            expiredRuntimeTargetHandler: target => autoPartyInboundRuntime!.ReleaseExpiredInboundFrenRiderProfile(target),
            diagnostic: safeCode => Log.Warning("[dad] AutoParty relay transition {SafeCode}.", safeCode),
            saveConfiguration: Configuration.Save);
        AutoPartyParticipantBridge.ConfigureDirectoryAuthorityGate(
            autoPartyRelayPump.GetRemoteAuthorityBlocker);
        PresenceService.ConfigureAutoPartyPresenceProvider(AutoPartyEndpointService.GetLanPresence);
        PresenceService.ConfigureParticipantResolver(workerSessionId =>
            TransportService.CurrentTransport.KnownParticipants
                .SingleOrDefault(participant => string.Equals(
                    participant.WorkerSessionId.Value,
                    workerSessionId.Value,
                    StringComparison.OrdinalIgnoreCase))
                ?.Clone());
        CharacterIntelligenceService = new DadCharacterIntelligenceService(ConfigManager, XadbClient, TransportService, Log);
        RosterCatalogService = new DadRosterCatalogService(Configuration, ConfigManager, XadbClient, TransportService, PresenceService, Log);
        PresenceService.ConfigureOceTravelCapacityProofProvider(RosterCatalogService.BuildLocalOceTravelCapacityProof);
        ProfileDirectoryService = new DadProfileDirectoryService(Configuration, ConfigManager, PresenceService, TransportService, Log);
        KrangleService = new DadKrangleService(Configuration);
        KranglerPrivacyLeaseService = new DadKranglerPrivacyLeaseService(PluginInterface, Log);
        ShareService = new DadShareService(forceKrangle: KrangleService.KrangleName);
        ModuleRegistry = new DadModuleRegistry();
        PresetProviderService = new DadPresetProviderService(
            ModuleRegistry,
            () => RosterCatalogService.GetAccountDirectory(),
            GetCurrentAutoPartyRemoteBindings);
        PlannerService = new DadPlannerService(
            PresetProviderService,
            ModuleRegistry,
            Configuration,
            GetCurrentAutoPartyRemoteBindings);
        PartyAssemblyService = new DadPartyAssemblyService();
        DutyQueueService = new DadDutyQueueService(ExternalPluginCapabilityService);
        DutySupportAdsService = new DadDutySupportAdsService(PluginInterface, Log);
        var shoppingService = new DadShoppingRuntimeService(DutySupportAdsService, PresenceService, Log);
        var preDutyRepairService = new DadPreDutyRepairRuntimeService(DutySupportAdsService, Log,
            readRetrySafety: () => DadDutySupportAdsService.ReadRepairRetrySafety(LifestreamIpcService.Inspect()));
        LocalDutyQueueService = new DadLocalDutyQueueService(Log, PresenceService.BuildLiveSafetySnapshot,
            PresenceService.BuildLiveQueueConfirmationSnapshot);
        NpcDutyQueueService = new DadNpcDutyQueueService(Log);
        CharacterIntelligenceService.ConfigureTrustObservation(NpcDutyQueueService.CaptureTrustProgress);
        RosterCatalogService.ConfigureTrustRefresh(NpcDutyQueueService);
        CombatRotationService = new DadCombatRotationService(Configuration, PluginInterface, Log);
        PresenceService.ConfigureCombatRotationService(CombatRotationService);
        MogtomeIpcService = new DadMogtomeIpcService(PluginInterface);
        LootGoblinIpcService = new DadLootGoblinIpcService(PluginInterface);
        GatherBuddyService = new DadGatherBuddyService(PluginInterface, PresenceService);
        DadRuntimeHandlers.ConfigureGathering(TransportService, GatherBuddyService);
        PresenceService.ConfigureLootGoblinReadinessProvider(LootGoblinIpcService.IsReady);
        QueueExecutionService = new DadQueueExecutionService(
            ModuleRegistry,
            MogtomeIpcService,
            LootGoblinIpcService,
            DutyQueueService,
            LocalDutyQueueService,
            NpcDutyQueueService,
            DutySupportAdsService,
            CombatRotationService,
            GatherBuddyService);
        WorkerExecutionService = new DadWorkerExecutionService(
            QueueExecutionService,
            PresenceService,
            CombatRotationService,
            DutySupportAdsService,
            shoppingService,
            preDutyRepairService,
            Condition,
            Log);
        SchedulerService = new DadSchedulerService(
            Configuration,
            ConfigManager,
            ProfileDirectoryService,
            CharacterIntelligenceService,
            PresenceService,
            TransportService,
            WakeTakeoverService,
            RosterCatalogService,
            Log);
        AutoPartyFleetMatrixService = new DadAutoPartyFleetMatrixService(
            Configuration,
            GetShareMutationBlocker,
            Configuration.Save);
        PresetBatchWizardService = new DadPresetBatchWizardService(
            Configuration,
            GetShareMutationBlocker,
            Configuration.Save);
        TransportService.ConfigureRuntimeReadinessHandler(OnRemoteRuntimeReadinessChanged);
        RunCoordinatorService = new DadCoordinatorService(
            Configuration,
            ConfigManager,
            CharacterIntelligenceService,
            RosterCatalogService,
            PresenceService,
            TransportService,
            ClaimService,
            PartyAssemblyService,
            PartyInviteGateway,
            PartyTeardownService,
            QueueExecutionService,
            WorkerExecutionService,
            PlannerService,
            Log,
            GetCurrentAutoPartyRemoteBindings,
            AutoPartyParticipantBridge);
        KranglerPrivacyLeaseService.SetDesired(IsKranglerPrivacyLeaseDesired());
        autoPartyInboundRuntime = new(Configuration, autoPartyRelayPump, autoPartyInboundAdmissionService,
            PresenceService, TransportService, WorkerExecutionService, PartyInviteGateway,
            FrenRiderProfileTransferService, CombatRotationService, Log);
        DadRuntimeHandlers.ConfigureAutoPartyExecution(autoPartyRelayPump, AutoPartyService,
            autoPartyInboundRuntime, WorkerExecutionService);
        AlliancePartyFinderService = new DadAlliancePartyFinderService(
            PresenceService,
            TransportService,
            AutoPartyEndpointService,
            new DadAlliancePartyFinderNativeGateway(
                Configuration,
                Framework,
                Condition,
                PartyList,
                ObjectTable,
                PresenceService,
                new DadNativeGameCommandExecutor(),
                DataManager,
                ToastGui,
                GameInteropProvider,
                Log),
            new DadAlliancePfAuditLog(
                PluginInterface.ConfigDirectory.FullName,
                exception => Log.Warning(exception, "[dad] Alliance PF audit append failed.")),
            BuildAlliancePartyFinderConflictBlocker,
            () => string.IsNullOrWhiteSpace(Configuration.AutoParty.RegisteredIslandId)
                ? PresenceService.WorkerSessionId.Value
                : Configuration.AutoParty.RegisteredIslandId,
            Log,
            GetCurrentAutoPartyRemoteBindings,
            GetCurrentAutoPartyCrewCandidates);
        AutoPartyService.ConfigureOwnerStop(_ => RunCoordinatorService.CancelActiveRun());
        SchedulerService.ConfigureLevelingMode(
            (source, iteration, minimum) => BuildLevelingChild(source, BuildPlannerPool(), iteration, minimum),
            () => RunCoordinatorService.CancelActiveRun());
        DadRuntimeHandlers.ConfigureScheduledRunCancellation(SchedulerService, RunCoordinatorService);
        SchedulerService.ConfigureAutoPartyAuthorizationGate(
            AutoPartyService.EvaluateSchedulerAuthorization);
        SchedulerService.ConfigureAdmissionBlocker(GetSchedulerAdmissionBlocker);
        SchedulerService.ConfigureLocalDutySupportAdmission(GetLocalDutySupportAdmissionBlocker);
        runtimeReadinessObserver = new(PresenceService, CharacterIntelligenceService, TransportService,
            SchedulerService, AutoRetainerIpcService, WakeTakeoverService, InvalidatePlannerPreviewCache);
        SchedulerService.ConfigureCrewFormation(
            StartCrewRegularParty,
            (runId, group, preview) =>
                AlliancePartyFinderService.CreateCrewFormationParty(runId, group, preview),
            AlliancePartyFinderService.GetStatus,
            AlliancePartyFinderService.GrabDads,
            AlliancePartyFinderService.Stop);
        DadRuntimeHandlers.ConfigureCore(TransportService, RunCoordinatorService,
            RosterCatalogService, CharacterIntelligenceService, PresenceService,
            ProfileDirectoryService, ConfigManager, WorkerExecutionService);
        localLifecycleCleanup = new(Configuration, SchedulerService, RunCoordinatorService,
            WakeTakeoverService, ClaimService, WorkerExecutionService, QueueExecutionService, PresenceService,
            Log, CancelStandaloneCrewDisband, AutoPartyService, AlliancePartyFinderService,
            reason => DutyIpcService?.Cancel(reason), TitleMenuReadinessService.CancelConnectionRecovery,
            NpcDutyQueueService.CancelTrustRosterRefresh);
        TitleMenuReadinessService.ConfigureConnectionRecovery(Configuration,
            CaptureConnectionRecoveryIdentity, IsConnectionRecoveryLoginOwnedElsewhere,
            DataManager, GameInteropProvider, Log);
        TransportService.ConfigureStopAllHandler(RunLocalLifecycleCleanup);
        DadRuntimeHandlers.ConfigureAlliance(TransportService, AlliancePartyFinderService);

        if (!string.IsNullOrWhiteSpace(Configuration.ClientAccountId))
            ConfigManager.EnsureAccountSelected(Configuration.ClientAccountId);

        ClientState.Login += OnLogin;

        mainWindow = new MainWindow(this);
        configWindow = new ConfigWindow(this);
        setupWizardWindow = new SetupWizardWindow(this);
        shoppingWizardWindow = new DadShoppingWizardWindow(this);
        miniStatusWindow = new DadMiniStatusWindow(this);
        quickPanelWindow = new DadQuickPanelWindow(this);
        clientReconnectWindow = new DadClientReconnectWindow(this);
        dependenciesWindow = new DadDependenciesWindow(this);
        autoPartyFleetMatrixWindow = new DadAutoPartyFleetMatrixWindow(this);
        presetBatchWizardWindow = new DadPresetBatchWizardWindow(this);
        autoPartyWindow = new DadAutoPartyWindow(this);
        WindowSystem.AddWindow(mainWindow);
        WindowSystem.AddWindow(configWindow);
        WindowSystem.AddWindow(setupWizardWindow);
        WindowSystem.AddWindow(shoppingWizardWindow);
        WindowSystem.AddWindow(miniStatusWindow);
        WindowSystem.AddWindow(quickPanelWindow);
        WindowSystem.AddWindow(clientReconnectWindow);
        WindowSystem.AddWindow(dependenciesWindow);
        WindowSystem.AddWindow(autoPartyFleetMatrixWindow);
        WindowSystem.AddWindow(presetBatchWizardWindow);
        WindowSystem.AddWindow(autoPartyWindow);
        OpenSetupWizardOnce();

        var plannerLaneCount = PresetProviderService.GetPlannerLaneDefinitions().Count();
        var buildVersion = GetType().Assembly.GetName().Version?.ToString() ?? "0.0.0.0";
        Log.Information("[dad] Planner lane panel enabled with {LaneCount} planner lanes. Build {BuildVersion}.", plannerLaneCount, buildVersion);

        CommandManager.AddHandler(PluginInfo.Command, new CommandInfo(OnCommand)
        {
            HelpMessage = $"Open {PluginInfo.DisplayName}. Use {PluginInfo.Command} mini, {PluginInfo.Command} quick, {PluginInfo.Command} config, {PluginInfo.Command} batch, {PluginInfo.Command} fleet, {PluginInfo.Command} wizard, {PluginInfo.Command} shopping, {PluginInfo.Command} debug, {PluginInfo.Command} on, {PluginInfo.Command} off, {PluginInfo.Command} status, {PluginInfo.Command} run planner, {PluginInfo.Command} test profiles, {PluginInfo.Command} test workers, {PluginInfo.Command} test duty-ipc current, {PluginInfo.Command} style [on|off], {PluginInfo.Command} lock, {PluginInfo.Command} unlock, or {PluginInfo.Command} cancel.",
        });

        PluginInterface.UiBuilder.Draw += DrawUi;
        PluginInterface.UiBuilder.ResizeBuffers += ReleaseBackgroundGlassResources;
        PluginInterface.UiBuilder.OpenConfigUi += ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;
        lifecycleUpdateLoop = new DadLifecycleUpdateLoop(CreateLifecycleSteps(), RunFrameworkStep, requireAllSteps: true);
        Framework.Update += OnFrameworkUpdate;
        backgroundTasks.Track(
            RunAuthorityStatusPollLoopAsync(backgroundCancellation.Token),
            "authority status poll loop");

        SetupDtrBar();
        UpdateDtrBar();

        dadIpcService = new DadIpcService(
            PluginInterface,
            this,
            RunCoordinatorService,
            PresenceService,
            TransportService,
            ModuleRegistry,
            PresetProviderService,
            Log);
        DutyIpcService = new DadDutyIpcService(
            PluginInterface,
            PresetProviderService,
            LocalDutyQueueService,
            NpcDutyQueueService,
            DutySupportAdsService,
            CombatRotationService,
            Log);

        Log.Information("[dad] Plugin loaded. build=I490-solo-01; ui=devhub-I503-I512-import-20261009-02; diagnosticBuild={DiagnosticBuild}; loadedAt={LoadedAt}; pid={Pid}; worker={Worker}.",
            LocalNpcProjectionBuildMarker, pluginLoadedAtUtc, Environment.ProcessId, PresenceService.WorkerSessionId);
    }

    private readonly System.Collections.Generic.Dictionary<Dalamud.Interface.Windowing.Window, AethertekUI.Dalamud.MaterialAppearanceTitleBar> appearanceTitleBars = new();

    private void PrepareAppearanceTitleBars()
    {
        foreach (var owner in WindowSystem.Windows.OfType<Dalamud.Interface.Windowing.Window>())
        {
            if ((owner.Flags & ImGuiWindowFlags.NoTitleBar) != 0 || appearanceTitleBars.ContainsKey(owner)) continue;
            var actions = AethertekUI.Dalamud.MaterialAppearanceTitleBar.Register(owner,
                () => new(UiText.T("Language"), UiText.T("Compact mode"), UiText.T("Transparency"), UiText.T("Color")),
                () => DrawAppearanceSelector(includeAccent: false),
                () => { Configuration.UiCompact = !Configuration.UiCompact; Configuration.Save(); },
                DrawWindowAppearanceEditor, DrawTitleColour,
                () => owner is MainWindow
                    ? new(Configuration.UiLanguageVisibleOnMainWindow, Configuration.UiCompactVisibleOnMainWindow, Configuration.UiTransparencyVisibleOnMainWindow, true)
                    : new(true, true, true, true));
            actions.RegisterWindowControls(
                () => { Configuration.UiStylingEnabled = !Configuration.UiStylingEnabled; Configuration.Save(); },
                () => UiText.T(Configuration.UiStylingEnabled ? "Use native UI" : "Use styled UI"),
                () => { Configuration.UiWindowsLocked = !Configuration.UiWindowsLocked; Configuration.Save(); },
                () => UiText.T(Configuration.UiWindowsLocked ? "Unlock windows" : "Lock windows"));
            appearanceTitleBars.Add(owner, actions);
            var speaker = new TitleBarButton
            {
                Icon = Dalamud.Interface.FontAwesomeIcon.VolumeMute,
                Priority = owner.TitleBarButtons.Count == 0 ? -1 : owner.TitleBarButtons.Min(button => button.Priority) - 1,
                IconOffset = new(2, 1),
                Click = button => { if (button == ImGuiMouseButton.Left) SetUiSoundsMuted(!Configuration.UiLcarsSoundsMuted); },
                ShowTooltip = () => MaterialText.SetTooltip(UiText.T(Configuration.UiLcarsSoundsMuted ? "Unmute UI sounds" : "Mute UI sounds")),
            };
            soundTitleButtons.Add(owner, speaker);
        }
    }

    private void DrawAppearanceTitleBarPopups()
    {
        var (status, miniStatus) = BuildTitlebarStatuses();
        foreach (var owner in appearanceTitleBars.Keys)
        {
            if (!owner.IsOpen) continue;
            var title = owner is MainWindow ? PluginInfo.DisplayName + " " + (typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "0.0.0.0")
                : UiText.T(owner.WindowName.Split("##", 2)[0]);
            UiGui.PaintTitleWithImageAndStatus(owner, title, owner is DadMiniStatusWindow ? miniStatus : status);
        }
        foreach (var (owner, actions) in appearanceTitleBars)
        {
            PrepareBackgroundOpacity(owner);
            actions.DrawPopups();
        }
    }

    private (MaterialTitlebarStatus? Standard, MaterialTitlebarStatus? Mini) BuildTitlebarStatuses()
    {
        if (!Configuration.UiShowTitlebarStatus || !appearanceTitleBars.Keys.Any(owner => owner.IsOpen))
            return (null, null);

        var snapshot = BuildMiniStatusSnapshot();
        var run = snapshot.DisplayRun;
        var state = UiText.T(run.Status.ToString());
        var stage = UiText.T(DadOperatorPhaseText.GetPhaseLabel(run));
        var progress = run.TotalTaskCount > 0 ? $"{run.CompletedTaskCount}/{run.TotalTaskCount}" : string.Empty;
        var scheduler = snapshot.SchedulerQueue.ActiveState;
        var slots = scheduler.Slots;
        var crew = scheduler.IsActive && slots.Count > 0
            ? UiText.T("Crew ready") + $": {slots.Count(slot => slot.Ready)}/{slots.Count}" : string.Empty;
        var action = FormatOperatorTextForChat(UiText.T(run.ActiveTaskName));
        Vector4? color = run.Status is DadRunStatus.Failed or DadRunStatus.TimedOut ? MaterialTheme.Current.Colors.Error : null;

        var standard = BuildStatus(progress, state);
        if (!miniStatusWindow.IsOpen)
            return (standard, null);

        var schedule = snapshot.Schedule.ActiveRun;
        var showSchedule = schedule.IsActive || (schedule.Status == DadScheduleRunStatus.Blocked && !IsBusy(run));
        var scheduleProgress = showSchedule && schedule.TotalEntryExecutions > 0
            ? $"s:{schedule.CompletedEntryExecutions}/{schedule.TotalEntryExecutions}" : string.Empty;
        var belongsToScheduleEntry = !string.IsNullOrEmpty(run.RequestId)
            && (run.RequestId == schedule.ActivePlannerRequestId
                || (scheduler.JobId == schedule.ActiveSchedulerJobId && run.RequestId == scheduler.PlannerRequestId));
        var presetProgress = progress.Length > 0 && (!showSchedule || belongsToScheduleEntry)
            ? $"p:{progress}" : string.Empty;
        var miniProgress = string.Join(" ", new[] { presetProgress, scheduleProgress }.Where(value => value.Length > 0));
        return (standard, BuildStatus(miniProgress, miniProgress.Length > 0 ? miniProgress : state));

        MaterialTitlebarStatus BuildStatus(string counter, string shortText)
        {
            var concise = string.Join(" | ", new[] { state, counter, crew }.Where(value => !string.IsNullOrWhiteSpace(value)));
            var detailed = string.Join(" | ", new[] { concise, stage, action, UiText.T(run.BlockedReason) }.Where(value => !string.IsNullOrWhiteSpace(value)));
            var tooltip = FormatOperatorTextForChat(string.Join("\n", detailed, UiText.T(run.ActiveTaskStatus), UiText.T(run.Summary),
                UiText.T(run.BlockedReason), UiText.T(run.FailureReason), UiText.T(scheduler.Summary),
                UiText.T(scheduler.BlockedReason)));
            return new(Configuration.UiDetailedTitlebarStatus ? detailed : concise, shortText, tooltip, color);
        }
    }

    private bool DrawColourEditor(string id)
    {
        var contrast = Configuration.UiHighlightContrastPercent;
        bool contrastChanged;
        ImGui.PushID(id);
        try
        {
            if (MaterialSettings.Field("##UiHighlightContrastPercent", UiText.T("Highlight contrast"), 180 * MaterialTheme.Metrics.Scale,
                native => { using var field = MaterialSkin.NativeFieldStyle(); return ImGui.SliderInt(native, ref contrast, 0, 100, "%d%%", ImGuiSliderFlags.AlwaysClamp); }))
                Configuration.UiHighlightContrastPercent = contrast;
            contrastChanged = ImGui.IsItemDeactivatedAfterEdit();
            MaterialText.Text(UiText.T("Makes controls and selection states more distinct."), Math.Max(1, ImGui.GetContentRegionAvail().X));
            ImGui.Spacing();
        }
        finally { ImGui.PopID(); }
        var changed = contrastChanged;
        changed |= MaterialAppearanceSelector.DrawColors(id, ref colorDraft, ref accentDraft,
            new(UiText.T("Color"), UiText.T("Language"), UiText.T("Teal"), UiText.T("Blue"), UiText.T("Pink"), UiText.T("Custom RGB")),
            new(UiText.T("Auto"), UiText.T("Picker"), UiText.T("Default"), UiText.T("Background, controls and text follow your theme."), UiText.T("Theme colour"), UiText.T("Choose each colour independently."), UiText.T("Background"), UiText.T("Controls"), UiText.T("Text"), UiText.T("Aa  Preview text"), UiText.T("Control"), UiText.T("Switch to Picker to set each colour yourself."), UiText.T("Switch back to Auto to use the automatic theme."))
            {
                Lcars = UiText.T("LCARS"),
                LcarsHelp = UiText.T("LCARS panels and outlined controls. Picker colours are retained."),
                Glassmorphism = UiText.T("Glassmorphism"), Spatial = UiText.T("Spatial"), Cyberpunk = UiText.T("Cyberpunk"),
                LcarsBar1 = UiText.T("LCARS bar 1"), LcarsBar2 = UiText.T("LCARS bar 2"), LcarsBar3 = UiText.T("LCARS bar 3"),
                Reset = UiText.T("Reset"), ResetColors = UiText.T("Reset colours"),
                Animation = UiText.T("Animation"), AnimationSpeed = UiText.T("Animation speed (0.1–10x; default 1x)"),
                WaveColors = UiText.T("Wave colours"),
                GlassWave1 = UiText.T("Wave colour 1"), GlassWave2 = UiText.T("Wave colour 2"), GlassWave3 = UiText.T("Wave colour 3"),
                ResetWaveColors = UiText.T("Reset wave colours"),
                BackgroundMode = UiText.T("Background mode"), Waves = UiText.T("Waves"), Lights = UiText.T("Lights"), Image = UiText.T("Image"),
                LightEffect = UiText.T("Light effect"), AmbientGlows = UiText.T("Ambient glows"),
                SweepingBeams = UiText.T("Sweeping beams"), PointerGlow = UiText.T("Mouse-following glow"),
                LightColors = UiText.T("Light colours"), GlassLight1 = UiText.T("Light colour 1"),
                GlassLight2 = UiText.T("Light colour 2"), GlassLight3 = UiText.T("Light colour 3"), ResetLightColors = UiText.T("Reset light colours"),
                ImageFile = UiText.T("Image file"), BrowseImage = UiText.T("Browse..."), LoadImage = UiText.T("Load image"),
                ImageHelp = UiText.T("The image fills the window. Blur (%) applies to the image."),
                BackgroundBlur = UiText.T("Background blur"), BlurPercent = UiText.T("Blur (%)"),

            }, new MaterialColorSettings(), MaterialColorSettings.Rgb(DadPresentation.ReferenceAccent), BrowseBackgroundImage, Configuration.UiCompact ? 298 : 316);
        if (backgroundGlass?.ImageProblem is { } problem) UiGui.TextWrapped(problem);
        DrawScreenshotPause(id + "-screenshots");
        if (!changed) return false;
        Configuration.UiColors = colorDraft;
        Configuration.UiAccentRgb = MaterialColorSettings.ToRgb(accentDraft);
        return true;
    }

    private void DrawTitleColour()
    {
        using var controls = MaterialControls.Push(DadPresentation.Controls(28, 18));
        if (DrawColourEditor("titlebar-colour")) Configuration.Save();
    }


    private void BrowseBackgroundImage()
        => glassImagePicker.OpenFileDialog(UiText.T("Choose background image") + "###DadBackgroundImagePicker",
            UiText.T("Images") + "{.png,.jpg,.jpeg,.bmp,.gif,.webp,.tif,.tiff,.dds,.tga},.*",
            (accepted, path) =>
            {
                if (!accepted || path == Configuration.UiColors.GlassImagePath) return;
                Configuration.UiColors = colorDraft = Configuration.UiColors with { GlassImagePath = path };
                Configuration.Save();
            });

    private void DrawScreenshotPause(string id)
    {
        if (colorDraft.Mode == MaterialColorMode.Glassmorphism && colorDraft.GlassBackground == MaterialGlassBackground.Image)
        { UiGui.TextWrapped("Image backgrounds remain visible to screenshots."); return; }
        var paused = backgroundGlass?.ScreenshotsPaused == true;
        ImGui.BeginDisabled(!paused && backgroundGlass?.CanPauseForScreenshots != true);
        try
        {
            if (UiGui.Checkbox("Pause backdrop for screenshots###" + id, ref paused))
                backgroundGlass?.TrySetScreenshotsPaused(paused);
        }
        finally { ImGui.EndDisabled(); }
    }

    private void ReleaseBackgroundGlassResources() => backgroundGlass?.ReleaseResources();

    private void DisposeBackgroundGlass()
    {
        backgroundGlass?.Dispose();
        backgroundGlass = null;
    }

    internal void DrawWindowBackdrop(Window window)
    {
        PrepareBackgroundOpacity(window);
        MaterialSkin.Backdrop();
    }

    private void PrepareBackgroundOpacity(Window owner)
    {
        if (backgroundGlass == null) return;
        var native = ImGuiP.FindWindowByName(owner.WindowName);
        backgroundGlass.Opacity = !Configuration.UiTransparencyEnabled ? 1 :
            !native.IsNull && !native.Appearing && windowOpacities.TryGetValue(owner.WindowName, out var opacity)
                ? opacity.CurrentOpacity : Configuration.UiWindowOpacityPercent / 100f;
    }


    private void DrawUi()
    {
        try { DrawUiFrame(); }
        catch
        {
            backgroundGlass?.EndFrame(false);
            throw;
        }
    }

    private void DrawUiFrame()
    {
        ApplyAppearance();
        glassImagePicker.Draw();
        if (!WindowSystem.Windows.Any(window => window.IsOpen))
        {
            ReleaseWindowFonts();
            DisposeBackgroundGlass();
            return;
        }

        EnsureWindowFonts();
        using var text = uiText.Enter();
        using var shaping = shapedText.Push();
        if (!uiFonts.Ready)
        {
            DisposeBackgroundGlass();
            if (!fontIssueLogged && uiFonts.LoadException is { } error)
            { Log.Error(error,"[dad] Required UI fonts failed to load."); fontIssueLogged=true; }
            DrawFontStatus(uiFonts.LoadException is null);
            return;
        }
        if (checkedFontGeneration != uiFonts.Generation)
        {
            try
            {
                var generation=uiFonts.Generation;
                uiFonts.CheckGlyphs(uiText.RequiredText, shapedText.Renderer);
                var hindiLabel = UiText.Languages.Single(l => l.Code == "hi").Name;
                var hindiAvailable = true;
                foreach (var size in uiFonts.Roles)
                    hindiAvailable &= shapedText.Renderer.TryCheckGlyphs([hindiLabel], DadPresentation.AtlasHeight(size) * ImGui.GetIO().FontGlobalScale, out _);
                languageOptions.Replace(UiText.Languages.Select(l => new MaterialOption<string>(l.Code, l.Code,
                    l.Code == "hi" && !hindiAvailable ? "Hindi (unavailable)" : l.Name,
                    l.Code == "hi" && !hindiAvailable)).ToArray());
                checkedFontGeneration=generation;
            }
            catch (Exception error)
            {
                DisposeBackgroundGlass();
                if (!fontIssueLogged) { Log.Error(error,"[dad] Required UI glyph coverage failed."); fontIssueLogged=true; }
                DrawFontStatus(false);return;
            }
        }
        var useGlass = BackgroundBlurEnabled;
        var useImage = Configuration.UiStylingEnabled && colorDraft.Mode == MaterialColorMode.Glassmorphism &&
            colorDraft.GlassBackground == MaterialGlassBackground.Image;
        if (useGlass || useImage)
        {
            backgroundGlass ??= new(PluginInterface, Log);
            backgroundGlass.BeginFrame(useGlass, useImage);
            backgroundGlass.ConfigureImage(TextureProvider, useImage, colorDraft.GlassImagePath);
        }
        else DisposeBackgroundGlass();
        var completed = false;
        try
        {
            using var background = MaterialSkin.PushBackgroundRenderer(useGlass || useImage ? backgroundGlass : null,
                useGlass, colorDraft.BackgroundBlurPercent / 100f);
            DadPresentation.Compact=Configuration.UiCompact;
            using var theme=MaterialTheme.Push(uiTheme,ImGuiHelpers.GlobalScale, Configuration.UiStylingEnabled ? MaterialStyleMode.ColorsOnly : MaterialStyleMode.Native);
            using var geometry=new MaterialStyleScope();
            var scale=ImGuiHelpers.GlobalScale;
            if (Configuration.UiStylingEnabled)
            {
                geometry.Style(ImGuiStyleVar.WindowPadding,new Vector2(Configuration.UiCompact?10:14)*scale);
                geometry.Style(ImGuiStyleVar.FramePadding,new Vector2(Configuration.UiCompact?8:12,Configuration.UiCompact?4:6)*scale);
                geometry.Style(ImGuiStyleVar.ItemSpacing,new Vector2(Configuration.UiCompact?8:12,Configuration.UiCompact?5:8)*scale);
                geometry.Style(ImGuiStyleVar.CellPadding,new Vector2(Configuration.UiCompact?8:12,Configuration.UiCompact?5:8)*scale);
                geometry.Style(ImGuiStyleVar.FrameRounding,4*scale);
                geometry.Style(ImGuiStyleVar.ChildRounding,4*scale);
                geometry.Style(ImGuiStyleVar.FrameBorderSize,scale);
            }
            using var font=uiFonts.Push(UiFontRole.Body);
            using var chrome = MaterialWindowChrome.Push();
            PrepareAppearanceTitleBars();
            foreach (var actions in appearanceTitleBars.Values) { actions.SetLcarsIcons(uiTheme.IsLcars); actions.RefreshVisibility(); }
            foreach (var (owner, speaker) in soundTitleButtons)
            {
                speaker.Icon = Configuration.UiLcarsSoundsMuted ? Dalamud.Interface.FontAwesomeIcon.VolumeMute : Dalamud.Interface.FontAwesomeIcon.VolumeUp;
                if (!uiTheme.IsLcars) owner.TitleBarButtons.Remove(speaker);
                else if (!owner.TitleBarButtons.Contains(speaker)) owner.TitleBarButtons.Add(speaker);
            }
            foreach (var window in WindowSystem.Windows) window.AllowBackgroundBlur = false;
            using (MaterialSkin.BackdropStyle()) WindowSystem.Draw();
            DrawAppearanceTitleBarPopups();
            foreach (var window in WindowSystem.Windows)
                if (window.IsOpen) ApplyWindowOpacity(window.WindowName);
            completed = true;
        }
        finally { backgroundGlass?.EndFrame((useGlass || useImage) && completed); }
    }

    private void DrawFontStatus(bool loading)
    {
        using var theme = MaterialTheme.Push(uiTheme, ImGuiHelpers.GlobalScale, Configuration.UiStylingEnabled ? MaterialStyleMode.ColorsOnly : MaterialStyleMode.Native);
        using var chrome = MaterialWindowChrome.Push();
        ImGui.SetNextWindowSize(new Vector2(460*ImGuiHelpers.GlobalScale,0));
        fontStatusFold.PreDraw("DAD##FontStatus", null, null, !Configuration.UiStylingEnabled,
            Configuration.UiStylingEnabled ? prepareFontStatusDecorations : null);
        bool visible;
        using (MaterialSkin.BackdropStyle())
            visible = ImGui.Begin("DAD##FontStatus", ImGuiWindowFlags.AlwaysAutoResize |
                (Configuration.UiWindowsLocked ? ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize : ImGuiWindowFlags.None));
        try
        {
            if (visible)
            {
                if (Configuration.UiStylingEnabled) fontStatusDecorations.Paint();
                MaterialSkin.Backdrop();
                if (uiTheme.IsLcars) MaterialLcars.Header("DAD");
                ImGui.TextWrapped(appliedLanguage == "hi" && !loading ? "Hindi UI fonts are unavailable. Use English to continue."
                    : loading ? "Loading UI fonts..." : "UI fonts failed to load. See the plugin log.");
                if (appliedLanguage == "hi" && !loading)
                {
                    using var fontStatusButtons = MaterialSkin.NativeButtonStyle();
                    bool useEnglish;
                    if (DadPresentation.IsMaterial)
                    {
                        var draw = ImGui.GetWindowDrawList();
                        draw.ChannelsSplit(2);
                        try
                        {
                            draw.ChannelsSetCurrent(1);
                            using (MaterialSkin.TransparentButtonFace()) useEnglish = ImGui.Button("Use English");
                            var min = ImGui.GetItemRectMin();
                            var max = ImGui.GetItemRectMax();
                            draw.ChannelsSetCurrent(0);
                            MaterialSkin.PaintButton(min, max);
                        }
                        finally { draw.ChannelsMerge(); }
                    }
                    else useEnglish = ImGui.Button("Use English");
                    if (useEnglish)
                    {
                        Configuration.UiLanguage = "en";
                        Configuration.Save();
                    }
                }
            }
        }
        finally
        {
            ImGui.End();
            if (Configuration.UiStylingEnabled) fontStatusDecorations.Paint();
            fontStatusFold.PostDraw();
            ApplyWindowOpacity("DAD##FontStatus");
        }
    }

    private void EnsureWindowFonts()
    {
        if (uiFonts is not null) return;

        shapedText ??= new(TextureProvider);
        var ranges = uiText.GlyphRanges();
        var atlas = PluginInterface.UiBuilder.CreateFontAtlas(FontAtlasAutoRebuildMode.OnNewFrame, true, "DAD UI");
        uiFonts = new(atlas, ranges, appliedLanguage, PluginInterface.AssemblyLocation.DirectoryName!);
    }

    private void ReleaseWindowFonts()
    {
        uiFonts?.Dispose();
        uiFonts = null!;
        shapedText?.Dispose();
        shapedText = null!;
        checkedFontGeneration = -1;
        fontIssueLogged = false;
    }

    private void ApplyAppearance()
    {
        var language = UiText.Languages.Any(l => l.Code == Configuration.UiLanguage) ? Configuration.UiLanguage : "en";
        if (language != appliedLanguage)
        {
            ReleaseWindowFonts();
            uiText?.Dispose();
            uiText = new(language, role => uiFonts.Push(role));
            languageOptions = new(UiText.Languages.Select(l => new MaterialOption<string>(l.Code, l.Code, l.Name)).ToArray());
            appliedLanguage = language;
        }
        var savedColors = Configuration.UiColors ??= new MaterialColorSettings();
        if (savedColors != appliedSavedColors)
        {
            colorDraft = savedColors;
            appliedSavedColors = savedColors;
        }
        if (uiTheme is null || appliedAccent != (Configuration.UiAccentRgb & 0xFFFFFF) || colorDraft != appliedColors)
        {
            appliedAccent = Configuration.UiAccentRgb & 0xFFFFFF;
            appliedColors = colorDraft;
            uiTheme = DadPresentation.Theme(appliedAccent, colorDraft);
            uiTheme.Feedback = PlayUiSound;
            if (!uiTheme.IsLcars) uiSounds.Stop();
            var rgb = DadPresentation.Rgb(appliedAccent);
            accentDraft = new(rgb.X, rgb.Y, rgb.Z);
        }
        uiTheme.HighlightContrastPercent = Configuration.UiHighlightContrastPercent;
        uiTheme.Density = Configuration.UiCompact ? MaterialDensity.Compact : MaterialDensity.Standard;
    }

    private void PlayUiSound(MaterialUiSoundCue cue)
    {
        if (Configuration.UiStylingEnabled && colorDraft.Mode == MaterialColorMode.Lcars && !Configuration.UiLcarsSoundsMuted) uiSounds.TryPlay(cue);
    }

    private void SetUiSoundsMuted(bool muted)
    {
        Configuration.UiLcarsSoundsMuted = muted;
        if (muted) uiSounds.Stop();
        Configuration.Save();
        if (!muted) PlayUiSound(MaterialUiSoundCue.Preview);
    }

    private float AppearanceLanguageWidth()
        => Math.Max(112,UiText.Languages.Max(language=>MaterialText.Measure(languageOptions.LabelFor(language.Code)).X)/MaterialTheme.Metrics.Scale+44);

    public float AppearanceSelectorWidth() => AppearanceLanguageWidth();

    public void DrawAppearanceSelector(bool includeAccent = true)
    {
        var language = appliedLanguage;
        using var controls = MaterialControls.Push(DadPresentation.Controls(28,18));
        var colorChanged = includeAccent && DrawColourEditor("appearance");
        var languageChanged = MaterialAppearanceSelector.DrawLanguage("appearance", ref language, languageOptions, AppearanceLanguageWidth());
        if (languageChanged) Configuration.UiLanguage = language;
        if (colorChanged || languageChanged) Configuration.Save();
    }

    public void DrawCompactPreference()
    {
        var compact=Configuration.UiCompact;
        if (ImGui.Checkbox("C##dad-compact",ref compact)) { Configuration.UiCompact=compact;Configuration.Save(); }
        if (ImGui.IsItemHovered()) MaterialText.SetTooltip(UiText.T("Compact mode"));
    }

    public void Dispose()
    {
        RunLocalLifecycleCleanup(new DadStopAllRequest
        {
            OperationId = $"unload-{Guid.NewGuid():N}",
            RequestedByWorkerSessionId = PresenceService.WorkerSessionId,
            RequestedAtUtc = DateTime.UtcNow,
            Reason = "DAD unloading.",
        });
        autoPartyInboundRuntime.ReleaseAllInboundFrenRiderProfiles();
        CombatRotationService.ReleaseOwnedDungeonRsrAggro();
        KranglerPrivacyLeaseService.Dispose();
        backgroundCancellation.Cancel();
        backgroundTasks.Dispose();
        PartyInviteGateway.Reset();
        Framework.Update -= OnFrameworkUpdate;
        ClientState.Login -= OnLogin;
        PluginInterface.UiBuilder.Draw -= DrawUi;
        PluginInterface.UiBuilder.ResizeBuffers -= ReleaseBackgroundGlassResources;
        DisposeBackgroundGlass();
        uiSounds.Dispose();
        ReleaseWindowFonts();
        uiText?.Dispose();
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;
        CommandManager.RemoveHandler(PluginInfo.Command);
        FlushDebouncedUiWrites(force: true);
        RosterCatalogService.FlushPendingPersistence();
        Configuration.Save();
        configurationPersistence.ForceFlush();
        // After persistence is forced, close/cancel transport work without synchronously waiting on the framework thread.
        // Its observer continues consuming late completions with Dalamud logging suppressed.
        AlliancePartyFinderService.Dispose();
        AutoPartyEndpointService.Dispose();
        _ = autoPartyRelayPump.DisposeAsync();
        AutoPartyService.Dispose();
        TransportService.Dispose();
        RouletteRewardProbeService.Dispose();
        DependencyService.Dispose();
        WindowSystem.RemoveAllWindows();
        DutyIpcService.Dispose();
        dadIpcService.Dispose();
        ProfileDirectoryService.Dispose();
        LocalDutyQueueService.Dispose();
        NpcDutyQueueService.Dispose();
        AutoRetainerIpcService.CharacterPostprocessReady -= WakeTakeoverService.OnCharacterPostprocessReady;
        VermaxionIpcService.ReservationGranted -= WakeTakeoverService.OnVermaxionReservationGranted;
        TitleMenuReadinessService.Dispose();
        WakeTakeoverService.Dispose();
        AutoRetainerIpcService.Dispose();
        VermaxionIpcService.Dispose();
        backgroundCancellation.Dispose();
        dtrEntry?.Remove();
    }

    public void ToggleMainUi() => mainWindow.Toggle();

    public void OpenMainUi() => mainWindow.IsOpen = true;

    public void ToggleMiniStatusUi() => miniStatusWindow.Toggle();

    public void OpenMiniStatusUi() => miniStatusWindow.IsOpen = true;

    public void ToggleQuickPanelUi() => quickPanelWindow.Toggle();

    public void DisableDadFromReconnectWindow()
    {
        SetPluginEnabled(false);
        clientReconnectWindow.IsOpen = false;
    }

    public void ToggleConfigUi() => configWindow.Toggle();

    public void OpenConfigUi() => configWindow.IsOpen = true;

    public void ToggleAutoPartyFleetMatrixUi() => autoPartyFleetMatrixWindow.Toggle();

    public void TogglePresetBatchWizardUi() => presetBatchWizardWindow.Toggle();

    public void ToggleAutoPartyUi() => autoPartyWindow.Toggle();

    public void OpenAutoPartyUi() => autoPartyWindow.IsOpen = true;

    internal void OpenAutoPartyUi(DadAutoPartySection section) => autoPartyWindow.OpenSection(section);

    public void OpenSetupWizard() => setupWizardWindow.OpenLanding();

    public void OpenShoppingWizard(DadShoppingAssociationOwnerKind? destinationKind = null, string? destinationId = null)
        => shoppingWizardWindow.Open(destinationKind, destinationId);

    public void OpenSetupWizard(DadGuideFlow flow) => setupWizardWindow.OpenFlow(flow);

    public void OpenMainTab(DadMainWindowTab tab, DadPresetsWindowTab? presetsTab = null)
        => mainWindow.OpenTab(tab, presetsTab);

    public void PrintStatus(string message) => ChatGui.Print($"[{PluginInfo.DisplayName}] {message}");

    internal DadConfigurationPersistenceState GetConfigurationPersistenceState()
        => configurationPersistence.GetState();

    internal void QueueConfigurationPersistenceRetry()
        => configurationPersistence.QueueManualRetry();

    private static void OnConfigurationPersistenceFailure(DadConfigurationPersistenceFailure failure)
    {
        if (failure.IsInvalidHandle)
        {
            Log.Error(
                failure.Exception,
                "[dad] Configuration persistence latched after native error 6 (invalid handle). Changes are memory-only until Retry save succeeds.");
            return;
        }

        if (failure.WillRetry)
        {
            Log.Warning(
                failure.Exception,
                "[dad] Configuration persistence attempt {Attempt} failed; retry scheduled for {NextRetryAtUtc}.",
                failure.ConsecutiveFailureCount,
                failure.NextRetryAtUtc?.ToString("O", CultureInfo.InvariantCulture) ?? "(unknown)");
            return;
        }

        Log.Error(
            failure.Exception,
            "[dad] Configuration persistence exhausted automatic retries. Changes are memory-only until Retry save succeeds.");
    }

    public void QueueDebouncedUiWrite<T>(
        string key,
        T committedValue,
        Func<T> getCurrentValue,
        Action<T> commitValue,
        Func<T, T, bool>? areEqual = null)
    {
        key = key?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(key))
            return;

        var valueType = typeof(T);
        var baseline = debouncedUiWrites.TryGetValue(key, out var existing) && existing.ValueType == valueType
            ? (T)existing.Baseline!
            : committedValue;
        var equals = areEqual ?? EqualityComparer<T>.Default.Equals;

        debouncedUiWrites[key] = new DebouncedUiWrite
        {
            DueAtUtc = DateTime.UtcNow.Add(DebouncedUiWriteDelay),
            ValueType = valueType,
            Baseline = baseline,
            Commit = () =>
            {
                var current = getCurrentValue();
                if (equals(baseline, current))
                    return false;

                commitValue(current);
                return true;
            },
        };
    }

    public void QueueDebouncedConfigurationSave(
        string key,
        string committedSignature,
        Func<string> currentSignature,
        Action? afterSave = null)
    {
        QueueDebouncedUiWrite(
            $"config:{key}",
            committedSignature,
            currentSignature,
            _ =>
            {
                Configuration.Save();
                afterSave?.Invoke();
            },
            static (left, right) => string.Equals(left, right, StringComparison.Ordinal));
    }

    public void QueueDebouncedPlannerOptionsSave(
        string key,
        string committedSignature,
        Func<string> currentSignature)
    {
        QueueDebouncedUiWrite(
            $"planner-options:{key}",
            committedSignature,
            currentSignature,
            _ => SavePlannerOptions(),
            static (left, right) => string.Equals(left, right, StringComparison.Ordinal));
    }

    public void QueueDebouncedPlannerGroupTouch(
        DadPlannerGroup group,
        string key,
        string committedSignature,
        Func<DadPlannerGroup, string> currentSignature)
    {
        var groupId = group.GroupId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(groupId))
            return;

        QueueDebouncedUiWrite(
            $"planner-group:{groupId}:{key}",
            committedSignature,
            () =>
            {
                var currentGroup = ResolvePlannerGroup(groupId);
                return currentGroup == null ? committedSignature : currentSignature(currentGroup);
            },
            _ =>
            {
                var currentGroup = ResolvePlannerGroup(groupId);
                if (currentGroup != null)
                    TouchPlannerGroup(currentGroup);
            },
            static (left, right) => string.Equals(left, right, StringComparison.Ordinal));
    }

    public void QueueDebouncedPlannerGroupSlotTouch(
        DadPlannerGroup group,
        DadPlannerGroupSlot slot,
        string key,
        string committedSignature,
        Func<DadPlannerGroupSlot, string> currentSignature)
    {
        var groupId = group.GroupId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(groupId))
            return;

        QueueDebouncedUiWrite(
            $"planner-group:{groupId}:slot:{key}",
            committedSignature,
            () =>
            {
                var currentGroup = ResolvePlannerGroup(groupId);
                return currentGroup == null || !currentGroup.Slots.Any(candidate => ReferenceEquals(candidate, slot))
                    ? committedSignature
                    : currentSignature(slot);
            },
            _ =>
            {
                var currentGroup = ResolvePlannerGroup(groupId);
                if (currentGroup != null && currentGroup.Slots.Any(candidate => ReferenceEquals(candidate, slot)))
                    TouchPlannerGroup(currentGroup);
            },
            static (left, right) => string.Equals(left, right, StringComparison.Ordinal));
    }

    public void QueueDebouncedLaunchProfileUpdate(
        DadLaunchProfile profile,
        string committedSignature,
        Func<DadLaunchProfile, string> currentSignature,
        Action<string>? setStatus = null)
    {
        var profileId = profile.ProfileId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(profileId))
            return;

        var expectedRevision = profile.Revision;
        QueueDebouncedUiWrite(
            $"launch-profile:{profileId}",
            committedSignature,
            () => currentSignature(profile),
            _ =>
            {
                var ack = SchedulerService.UpdateLaunchProfile(new DadLaunchProfileUpdateRequest
                {
                    ExpectedRevision = expectedRevision,
                    Profile = profile,
                });
                setStatus?.Invoke(ack.Summary);
            },
            static (left, right) => string.Equals(left, right, StringComparison.Ordinal));
    }

    public string GetAccountAliasEditValue(DadAccountKey accountKey, string persistedAlias)
    {
        var key = NormalizeDebouncedAccountKey(accountKey);
        return !string.IsNullOrWhiteSpace(key) && pendingAccountAliasDrafts.TryGetValue(key, out var draft)
            ? draft
            : persistedAlias;
    }

    public void QueueDebouncedAccountAliasEdit(DadAccountKey accountKey, string persistedAlias, string alias)
    {
        var key = NormalizeDebouncedAccountKey(accountKey);
        if (string.IsNullOrWhiteSpace(key))
            return;

        pendingAccountAliasDrafts[key] = alias;
        QueueDebouncedUiWrite(
            $"account-alias:{key}",
            NormalizeAccountAlias(persistedAlias),
            () => pendingAccountAliasDrafts.TryGetValue(key, out var draft)
                ? NormalizeAccountAlias(draft)
                : NormalizeAccountAlias(persistedAlias),
            _ =>
            {
                if (!pendingAccountAliasDrafts.TryGetValue(key, out var draft))
                    return;

                var account = ConfigManager.GetAccount(new DadAccountKey(key));
                if (account == null)
                {
                    pendingAccountAliasDrafts.Remove(key);
                    return;
                }

                var normalized = NormalizeAccountAlias(draft);
                if (string.Equals(NormalizeAccountAlias(account.AccountAlias), normalized, StringComparison.Ordinal))
                {
                    pendingAccountAliasDrafts.Remove(key);
                    return;
                }

                if (ConfigManager.UpdateAccountAlias(new DadAccountKey(key), normalized))
                {
                    RosterCatalogService.RefreshCatalog(CharacterIntelligenceService.CurrentPool, new DadRosterRefreshPlan
                    {
                        IncludeHidden = true,
                        IncludeIgnored = true,
                        StaleAfterHours = (Configuration.RosterCatalog ??= new DadRosterCatalogConfiguration()).StaleAfterHours,
                    });
                }

                pendingAccountAliasDrafts.Remove(key);
            },
            static (left, right) => string.Equals(left, right, StringComparison.Ordinal));
    }

    private void DropDebouncedUiWrite(string key)
    {
        key = key?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(key))
            debouncedUiWrites.Remove(key);
    }

    private void DropDebouncedUiWrites(string prefix)
    {
        prefix ??= string.Empty;
        foreach (var key in debouncedUiWrites.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).ToList())
            debouncedUiWrites.Remove(key);
    }

    private void DropDebouncedAccountAlias(DadAccountKey accountKey)
    {
        var key = NormalizeDebouncedAccountKey(accountKey);
        if (string.IsNullOrWhiteSpace(key))
            return;

        pendingAccountAliasDrafts.Remove(key);
        DropDebouncedUiWrite($"account-alias:{key}");
    }

    private void ClearDebouncedAccountAliases()
    {
        pendingAccountAliasDrafts.Clear();
        DropDebouncedUiWrites("account-alias:");
    }

    private void FlushDebouncedUiWrites(bool force)
    {
        if (debouncedUiWrites.Count == 0)
            return;

        var now = DateTime.UtcNow;
        foreach (var pair in debouncedUiWrites.ToArray())
        {
            if (!force && pair.Value.DueAtUtc > now)
                continue;
            if (!debouncedUiWrites.TryGetValue(pair.Key, out var current) || !ReferenceEquals(current, pair.Value))
                continue;

            try
            {
                current.Commit();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[dad] Debounced UI write failed for {Key}.", pair.Key);
            }
            finally
            {
                debouncedUiWrites.Remove(pair.Key);
            }
        }
    }

    private static string NormalizeDebouncedAccountKey(DadAccountKey accountKey)
        => accountKey.Value?.Trim() ?? string.Empty;

    private static string NormalizeAccountAlias(string alias)
        => string.IsNullOrWhiteSpace(alias) ? "Account" : alias.Trim();

    private void EnsureClientAccountId()
    {
        var clientAccountId = Configuration.ClientAccountId?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(clientAccountId))
        {
            if (!string.Equals(Configuration.ClientAccountId, clientAccountId, StringComparison.Ordinal))
            {
                Configuration.ClientAccountId = clientAccountId;
                Configuration.Save();
            }

            return;
        }

        Configuration.ClientAccountId = $"dad-client-{Guid.NewGuid():N}";
        Configuration.Save();
        Log.Information("[dad] Generated client account id {ClientAccountId}.", Configuration.ClientAccountId);
    }

    public bool DeleteDadAccount(DadAccountKey accountKey)
    {
        var account = ConfigManager.GetAccount(accountKey);
        var resolvedAccountKey = new DadAccountKey(account?.AccountId ?? accountKey.Value);
        if (resolvedAccountKey.IsEmpty)
            return false;

        DropDebouncedAccountAlias(resolvedAccountKey);
        DropDebouncedUiWrites("launch-profile:");
        var deletedConfig = ConfigManager.DeleteAccount(resolvedAccountKey);
        if (account != null && !deletedConfig)
            return false;

        var purgedRoster = RosterCatalogService.PurgeAccount(resolvedAccountKey);
        ProfileDirectoryService.PurgeAccount(resolvedAccountKey);
        var clearedLastAccount = false;
        if (string.Equals(Configuration.LastAccountId, resolvedAccountKey.Value, StringComparison.OrdinalIgnoreCase))
        {
            Configuration.LastAccountId = string.Empty;
            clearedLastAccount = true;
        }

        if (clearedLastAccount)
            Configuration.Save();

        if (!deletedConfig && !purgedRoster && !clearedLastAccount)
            return false;

        PresenceService.Update(CharacterIntelligenceService.CurrentPool, TransportService.CurrentTransport.ListenerEndpoint);
        RosterCatalogService.RefreshCatalog(CharacterIntelligenceService.CurrentPool, new DadRosterRefreshPlan
        {
            IncludeHidden = true,
            IncludeIgnored = true,
            StaleAfterHours = Configuration.RosterCatalog.StaleAfterHours,
        });
        return true;
    }

    public bool ForgetDadAccountCopies(DadAccountKey accountKey)
    {
        var purged = RosterCatalogService.PurgeAccount(accountKey);
        ProfileDirectoryService.PurgeAccount(accountKey);
        return purged;
    }

    public bool NameClientDad(string alias, out string status)
    {
        var accountId = Configuration.ClientAccountId?.Trim() ?? string.Empty;
        if (!DadClientNamingRules.TryValidate(alias, accountId, out var normalizedAlias, out status))
            return false;

        var accountKey = new DadAccountKey(accountId);
        if (accountKey.IsEmpty || ConfigManager.GetAccount(accountKey) == null)
        {
            status = "The stable local DAD account is unavailable.";
            return false;
        }

        DropDebouncedAccountAlias(accountKey);
        if (!ConfigManager.UpdateAccountAlias(accountKey, normalizedAlias))
        {
            status = "Could not save this DAD's name.";
            return false;
        }

        RosterCatalogService.NotifyAccountPresentationChanged(accountKey, normalizedAlias);
        PresenceService.Update(CharacterIntelligenceService.CurrentPool, TransportService.CurrentTransport.ListenerEndpoint);
        TransportService.NotifyLocalRosterChanged("Local DAD account alias changed.");
        status = $"Named this DAD '{normalizedAlias}'.";
        return true;
    }

    public DadAccountDataClearResult ClearAllDadAccountData()
    {
        ClearDebouncedAccountAliases();
        DropDebouncedUiWrites("launch-profile:");
        var result = ConfigManager.ClearAllAccounts();
        result.Merge(RosterCatalogService.ClearAccountData());

        result.LastAccountIdCleared = !string.IsNullOrWhiteSpace(Configuration.LastAccountId);
        Configuration.LastAccountId = string.Empty;
        if (!string.IsNullOrWhiteSpace(Configuration.ClientAccountId))
            ConfigManager.EnsureAccountSelected(Configuration.ClientAccountId, "Dad client");
        result.PlannerAccountRefsCleared = ClearPlannerOptionsAccountData(Configuration.PlannerOptions);
        result.PlannerGroupSlotRefsCleared = ClearPlannerGroupAccountData(Configuration.PlannerGroups);
        result.LaunchProfileRefsCleared = ClearLaunchProfileAccountData(Configuration.LaunchProfiles);
        result.SchedulerJobsCleared = SchedulerService.ClearAccountData();

        Configuration.Save();
        InvalidatePlannerPreviewCache("account data cleared");

        var pool = CharacterIntelligenceService.RefreshLocalCharacterPool("account-reset", logRefresh: false);
        PresenceService.Update(pool, TransportService.CurrentTransport.ListenerEndpoint);
        RosterCatalogService.RefreshCatalog(pool, new DadRosterRefreshPlan
        {
            IncludeHidden = true,
            IncludeIgnored = true,
            StaleAfterHours = Configuration.RosterCatalog.StaleAfterHours,
        });

        Log.Information("[dad] {Summary}", result.ToStatusMessage());
        return result;
    }

    private static int ClearPlannerOptionsAccountData(DadPresetPlannerOptions options)
    {
        options.IncludedAccountKeys ??= [];
        var cleared = options.IncludedAccountKeys.Count(static key => !key.IsEmpty);
        options.IncludedAccountKeys.Clear();
        return cleared;
    }

    private static int ClearPlannerGroupAccountData(List<DadPlannerGroup> groups)
    {
        groups ??= [];
        var cleared = 0;
        var now = DateTime.UtcNow;
        foreach (var group in groups)
        {
            group.Slots ??= [];
            var groupChanged = false;
            foreach (var slot in group.Slots)
            {
                if (!slot.RequiredAccountKey.IsEmpty)
                {
                    slot.RequiredAccountKey = new DadAccountKey(string.Empty);
                    cleared++;
                    groupChanged = true;
                }

                if (!slot.RequiredCharacterKey.IsEmpty)
                {
                    slot.RequiredCharacterKey = new DadCharacterKey(string.Empty);
                    cleared++;
                    groupChanged = true;
                }

                if (!string.IsNullOrWhiteSpace(slot.LaunchProfileId))
                {
                    slot.LaunchProfileId = string.Empty;
                    cleared++;
                    groupChanged = true;
                }
            }

            if (groupChanged)
                group.UpdatedAtUtc = now;
        }

        return cleared;
    }

    private static int ClearLaunchProfileAccountData(List<DadLaunchProfile> launchProfiles)
    {
        launchProfiles ??= [];
        var cleared = 0;
        foreach (var profile in launchProfiles)
        {
            profile.Normalize();
            if (!profile.AccountKey.IsEmpty)
            {
                profile.AccountKey = new DadAccountKey(string.Empty);
                cleared++;
            }

            cleared += profile.ExpectedCharacterKeys.Count(static key => !key.IsEmpty);
            profile.ExpectedCharacterKeys.Clear();
        }

        return cleared;
    }

    public void ApplyEndpointConfiguration(bool endpointChanged)
    {
        if (!endpointChanged)
            return;

        TransportService.RestartTransport();
        ResetAuthorityCache(clearFreshness: false);
        lock (authorityCacheGate)
            suppressRemoteAuthorityRefreshUntilUtc = DateTime.UtcNow + EndpointApplyAuthorityRefreshSuppression;
    }

    public bool SetRunAsServerDad(bool runAsServerDad)
    {
        if (Configuration.RunAsServerDad == runAsServerDad)
            return false;

        Configuration.RunAsServerDad = runAsServerDad;
        Configuration.Save();
        ApplyTransportRoleConfiguration();
        return true;
    }

    public bool ApplyTransportEndpoint(string host, int port)
    {
        host = NormalizeTransportHost(host);
        port = NormalizeTransportPort(port);
        var endpointChanged = Configuration.RunAsServerDad
            ? !string.Equals(Configuration.ServerListenHost, host, StringComparison.Ordinal) ||
              Configuration.ServerListenPort != port
            : !string.Equals(Configuration.ServerDadHost, host, StringComparison.Ordinal) ||
              Configuration.ServerDadPort != port;
        if (!endpointChanged)
            return false;

        if (Configuration.RunAsServerDad)
        {
            Configuration.ServerListenHost = host;
            Configuration.ServerListenPort = port;
        }
        else
        {
            Configuration.ServerDadHost = host;
            Configuration.ServerDadPort = port;
        }

        Configuration.Save();
        ApplyEndpointConfiguration(endpointChanged: true);
        return true;
    }

    public bool SetTransportSharedSecret(string sharedSecret)
    {
        sharedSecret = (sharedSecret ?? string.Empty).Trim();
        if (string.Equals(Configuration.TransportSharedSecret, sharedSecret, StringComparison.Ordinal))
            return false;

        Configuration.TransportSharedSecret = sharedSecret;
        Configuration.Save();
        ApplyTransportRoleConfiguration();
        return true;
    }

    public string GenerateAndApplyTransportSharedSecret()
    {
        var sharedSecret = GenerateTransportSharedSecret();
        SetTransportSharedSecret(sharedSecret);
        return sharedSecret;
    }

    private static string GenerateTransportSharedSecret()
        => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static string NormalizeTransportHost(string host)
        => string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host.Trim();

    private static int NormalizeTransportPort(int port)
        => Math.Clamp(port, 1, 65535);

    public void ApplyTransportRoleConfiguration()
    {
        TransportService.RestartTransport();
        PresenceService.Update(CharacterIntelligenceService.CurrentPool, string.Empty);
        ResetAuthorityCache(clearFreshness: true);
        lock (authorityCacheGate)
            suppressRemoteAuthorityRefreshUntilUtc = DateTime.UtcNow + EndpointApplyAuthorityRefreshSuppression;
    }

    public DadActivityPreset BuildPlannerPreview()
    {
        var pool = BuildPlannerPool();
        return PresetProviderService.BuildPlannerPreview(pool, PlannerOptions, GetSelectedPlannerGroup());
    }

    public string BuildPlannerSummary()
        => BuildPlannerPreview().PlannerSummary;

    public DadPlannerRunRequestPreview BuildPlannerRunRequestPreview()
    {
        var pool = BuildPlannerPool();
        var selectedGroup = GetSelectedPlannerGroup();
        var plannerPreview = PresetProviderService.BuildPlannerPreview(pool, PlannerOptions, selectedGroup);
        return BuildPlannerRunRequestPreview(pool, PlannerOptions, plannerPreview, selectedGroup, useStableIdentity: true);
    }

    public DadPlannerRunRequestPreview BuildPlannerRunRequestPreview(
        DadPresetPlannerOptions options,
        DadActivityPreset? plannerPreviewOverride = null,
        DadPlannerGroup? selectedGroup = null)
    {
        var pool = BuildPlannerPool();
        var plannerPreview = plannerPreviewOverride ?? PresetProviderService.BuildPlannerPreview(pool, options, selectedGroup);
        return BuildPlannerRunRequestPreview(pool, options, plannerPreview, selectedGroup, useStableIdentity: false);
    }

    private DadPlannerRunRequestPreview BuildPlannerRunRequestPreview(
        DadCharacterPool pool,
        DadPresetPlannerOptions options,
        DadActivityPreset plannerPreview,
        DadPlannerGroup? selectedGroup,
        bool useStableIdentity)
    {
        if (selectedGroup?.LevelingMode?.Enabled == true)
            return BuildLevelingPlannerPreview(BuildLevelingChild(selectedGroup, pool, iteration: 1));

        string? requestId = null;
        DateTime? requestedAtUtc = null;
        if (useStableIdentity)
        {
            var signature = BuildPlannerPreviewSignature(options, plannerPreview);
            var identity = ResolvePlannerPreviewIdentity(signature);
            requestId = identity.RequestId;
            requestedAtUtc = identity.RequestedAtUtc;
        }

        var requestPreview = PresetProviderService.BuildPlannerRunRequestPreview(
            pool,
            options,
            requestId,
            requestedAtUtc,
            plannerPreviewOverride: plannerPreview,
            selectedGroup: selectedGroup,
            completionFallback: Configuration.CompletionActions);
        return ApplyPlannerRuntimeTruth(requestPreview, pool, selectedGroup);
    }

    public string BuildPlannerRequestJson()
    {
        var requestPreview = BuildPlannerRunRequestPreview();
        return requestPreview.RequestJson;
    }

    public void SavePlannerOptions()
    {
        Configuration.Save();
        InvalidatePlannerPreviewCache("planner options saved");
    }

    public string GetShareMutationBlocker()
        => DadShareService.GetMutationBlocker(
            IsBusy(GetVisibleRunState().VisibleRun),
            SchedulerService.CurrentState.IsActive ||
            SchedulerService.IsCrewFormationActive ||
            standaloneCrewDisbandActive,
            Configuration.ActiveScheduleRun?.IsActive == true);

    public bool TrySavePlanShoppingAssociation(string groupId, DadShoppingAssociation draft, out string error)
        => SaveOneMemberAssignment(DadShoppingAssociationOwnerKind.Plan, groupId, draft, out error);

    public bool RemovePlanShoppingAssociation(string groupId, out string error)
    {
        error = GetShareMutationBlocker();
        if (!string.IsNullOrWhiteSpace(error))
            return false;
        var matches = Configuration.PlannerGroups.Where(group => string.Equals(
            group.GroupId,
            groupId,
            StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count != 1)
        {
            error = matches.Count == 0 ? "Plan was not found." : "Plan ID is duplicated.";
            return false;
        }
        if (matches[0].ShoppingAssociation == null)
        {
            error = string.Empty;
            return true;
        }
        matches[0].ShoppingAssociation = null;
        matches[0].UpdatedAtUtc = DateTime.UtcNow;
        Configuration.Save();
        InvalidatePlannerPreviewCache("Plan shopping association removed");
        error = string.Empty;
        return true;
    }

    public bool TrySaveScheduleShoppingAssociation(string scheduleId, DadShoppingAssociation draft, out string error)
        => SaveOneMemberAssignment(DadShoppingAssociationOwnerKind.Schedule, scheduleId, draft, out error);

    private bool ValidateShoppingCatalog(DadShoppingAssociation candidate, out string error)
    {
        var result = DutySupportAdsService.GetShopListPresets();
        var matches = result.Catalog?.Presets.Where(preset => preset.PresetId == candidate.PresetId).ToList();
        if (!result.Readable || matches?.Count != 1)
        {
            error = $"The selected ADS list is unavailable. Refresh ADS lists. {result.Summary}";
            return false;
        }
        candidate.PresetName = matches[0].Name;
        error = string.Empty;
        return true;
    }

    public bool RemoveScheduleShoppingAssociation(string scheduleId, out string error)
    {
        error = GetShareMutationBlocker();
        if (!string.IsNullOrWhiteSpace(error))
            return false;
        var matches = Configuration.Schedules.Where(schedule => string.Equals(
            schedule.ScheduleId,
            scheduleId,
            StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count != 1)
        {
            error = matches.Count == 0 ? "Schedule was not found." : "Schedule ID is duplicated.";
            return false;
        }
        if (matches[0].ShoppingAssociation == null)
        {
            error = string.Empty;
            return true;
        }
        var updated = matches[0].Clone();
        updated.ShoppingAssociation = null;
        if (SchedulerService.UpdateSchedule(updated) == null)
        {
            error = "Schedule changed before its shopping association could be removed.";
            return false;
        }
        error = string.Empty;
        return true;
    }

    public IReadOnlyList<DadShoppingFailureRecord> GetShoppingFailures(
        DadShoppingAssociationOwnerKind ownerKind,
        string ownerId)
        => (Configuration.ShoppingFailures ?? [])
            .Where(failure => failure.OwnerKind == ownerKind && string.Equals(
                failure.OwnerId,
                ownerId,
                StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(static failure => failure.ObservedAtUtc)
            .Take(DadShoppingAssociationRules.MaximumFailureRecords)
            .Select(static failure => failure.Clone())
            .ToList();

    public bool MarkShoppingFailureReviewed(string failureId, out string error)
    {
        error = GetShareMutationBlocker();
        if (!string.IsNullOrWhiteSpace(error))
            return false;
        var matches = (Configuration.ShoppingFailures ?? []).Where(failure => string.Equals(
            failure.FailureId,
            failureId,
            StringComparison.Ordinal)).ToList();
        if (matches.Count != 1)
        {
            error = matches.Count == 0 ? "Shopping failure was not found." : "Shopping failure ID is duplicated.";
            return false;
        }
        if (!matches[0].Reviewed)
        {
            matches[0].Reviewed = true;
            Configuration.Save();
        }
        error = string.Empty;
        return true;
    }

    private static bool TryPrepareShoppingAssociation(
        DadShoppingAssociation? draft,
        DadShoppingAssociation? existing,
        out DadShoppingAssociation candidate,
        out string error)
    {
        candidate = draft?.Clone().Normalize() ?? new DadShoppingAssociation().Normalize();
        if (!string.IsNullOrWhiteSpace(draft?.PresetId) && string.IsNullOrWhiteSpace(DadShoppingAssociationRules.NormalizeAdsGuid(draft.PresetId)))
        { error = "The ADS preset ID is invalid."; return false; }
        error = string.Empty;
        if (existing != null && string.Equals(candidate.AssociationId, existing.AssociationId, StringComparison.Ordinal))
        {
            var prior = existing.Clone().Normalize();
            if (Guid.TryParseExact(prior.AssociationId, "N", out var priorId) && priorId != Guid.Empty)
                candidate.AssociationId = priorId.ToString("N");
            candidate.CompletedNonRepeatableRowIds = [..prior.CompletedNonRepeatableRowIds];
            candidate.CreditedQuantities = prior.CreditedQuantities == null ? null : new(prior.CreditedQuantities);
            candidate.NonRepeatableRowsFulfilled = prior.NonRepeatableRowsFulfilled;
            candidate.FulfilledAtUtc = prior.FulfilledAtUtc;
        }
        else
        {
            candidate.ResetCompletionState();
        }

        if (!Guid.TryParseExact(candidate.AssociationId, "N", out var associationId) || associationId == Guid.Empty)
        {
            error = "Shopping AssociationId must be a canonical GUID.";
            return false;
        }
        candidate.AssociationId = associationId.ToString("N");
        candidate.PresetId = DadShoppingAssociationRules.NormalizeAdsGuid(candidate.PresetId);
        if (string.IsNullOrWhiteSpace(candidate.PresetId) && string.IsNullOrWhiteSpace(candidate.CustomCommand))
        {
            error = "Select a stable ADS shopping preset.";
            return false;
        }
        if (!string.IsNullOrWhiteSpace(candidate.CustomCommand))
        {
            if (!DadCompletionCommandRules.TryNormalizeCustomCommand(
                    candidate.CustomCommand,
                    out var normalizedCommand,
                    out error))
            {
                return false;
            }
            candidate.CustomCommand = normalizedCommand;
        }
        return true;
    }

    public DadScheduleAttachmentResult AttachSavedPlanToSchedule(string scheduleId, DadPlannerGroup group)
        => SchedulerService.AttachSavedPlanToSchedule(
            scheduleId,
            group,
            !string.IsNullOrWhiteSpace(GetShareMutationBlocker()));

    public bool TryExportSelectedPlan(out string encoded, out string error)
    {
        var selected = GetSelectedPlannerGroup();
        if (selected == null)
        {
            encoded = string.Empty;
            error = "Select a saved Plan before exporting.";
            return false;
        }

        return ShareService.TryExportPlan(
            selected,
            BuildShareKnownIdentities(),
            Configuration.CompletionActions,
            out encoded,
            out error);
    }

    public bool TryExportSchedule(string scheduleId, out string encoded, out string error)
    {
        var matches = Configuration.Schedules
            .Where(schedule => string.Equals(schedule.ScheduleId, scheduleId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count != 1)
        {
            encoded = string.Empty;
            error = matches.Count == 0
                ? "Select a saved Schedule before exporting."
                : "Schedule ID is duplicated; repair it before export.";
            return false;
        }

        return ShareService.TryExportSchedule(
            matches[0],
            Configuration.PlannerGroups,
            BuildShareKnownIdentities(),
            Configuration.CompletionActions,
            out encoded,
            out error);
    }

    public bool TryDecodeShare(
        string encoded,
        string expectedKind,
        out DadShareEnvelopeDto? envelope,
        out string error)
        => ShareService.TryDecode(encoded, expectedKind, out envelope, out error);

    public DadShareApplyResult ApplyShareImport(
        DadShareEnvelopeDto envelope,
        bool commandValuesConfirmed)
        => ApplyShareEnvelope(envelope, DadShareApplyMode.ReplaceMatching, commandValuesConfirmed);

    public DadShareApplyResult InstallStarterShareBundle()
    {
        var blocker = GetShareMutationBlocker();
        if (!string.IsNullOrWhiteSpace(blocker))
            return new DadShareApplyResult { Summary = blocker };
        if (!DadStarterShareBundle.TryCreateEncoded(ShareService, out var encoded, out var error))
            return new DadShareApplyResult { Summary = error };
        if (!ShareService.TryDecode(encoded, DadShareConstants.ScheduleKind, out var envelope, out error) || envelope == null)
            return new DadShareApplyResult { Summary = error };
        return ApplyShareEnvelope(envelope, DadShareApplyMode.SkipExisting, commandValuesConfirmed: true);
    }

    public DadShareRenameResult RenamePlanId(string currentId, string requestedId)
    {
        var blocker = GetShareMutationBlocker();
        if (!string.IsNullOrWhiteSpace(blocker))
            return new DadShareRenameResult { Summary = blocker };

        var result = ShareService.RenamePlanId(
            Configuration.PlannerGroups,
            Configuration.Schedules,
            Configuration.SchedulerQueue,
            PlannerOptions,
            currentId,
            requestedId);
        if (!result.Success)
            return result;

        DropDebouncedUiWrites($"planner-group:{currentId}:");
        Configuration.Save();
        InvalidatePlannerPreviewCache("Plan ID changed");
        return result;
    }

    public DadShareRenameResult RenameScheduleId(string currentId, string requestedId)
    {
        var blocker = GetShareMutationBlocker();
        if (!string.IsNullOrWhiteSpace(blocker))
            return new DadShareRenameResult { Summary = blocker };

        var result = ShareService.RenameScheduleId(
            Configuration.Schedules,
            Configuration.SchedulerQueue,
            Configuration.ActiveScheduleRun,
            currentId,
            requestedId);
        if (!result.Success)
            return result;

        Configuration.Save();
        InvalidatePlannerPreviewCache("Schedule ID changed");
        return result;
    }

    private DadShareApplyResult ApplyShareEnvelope(
        DadShareEnvelopeDto envelope,
        DadShareApplyMode mode,
        bool commandValuesConfirmed)
    {
        var blocker = GetShareMutationBlocker();
        if (!string.IsNullOrWhiteSpace(blocker))
            return new DadShareApplyResult { Summary = blocker };

        var result = ShareService.Apply(
            envelope,
            Configuration.PlannerGroups,
            Configuration.Schedules,
            mode,
            commandValuesConfirmed);
        if (!result.Success)
            return result;

        var changed = result.AddedPlanCount > 0 ||
                      result.ReplacedPlanCount > 0 ||
                      result.ScheduleAdded ||
                      result.ScheduleReplaced;
        if (!changed)
            return result;

        // Replacement invalidates delayed callbacks that captured the old Plan
        // objects. Leave unrelated account/profile/config drafts alone.
        var transferredPlanIds = envelope.Kind == DadShareConstants.PlanKind
            ? new[] { envelope.Plan!.GroupId }
            : envelope.Plans.Select(static plan => plan.GroupId);
        var replacedPlanIds = mode == DadShareApplyMode.ReplaceMatching
            ? transferredPlanIds.Where(planId => Configuration.PlannerGroups.Any(plan => string.Equals(
                plan.GroupId,
                planId,
                StringComparison.OrdinalIgnoreCase)))
            : [];
        foreach (var planId in replacedPlanIds)
            DropDebouncedUiWrites($"planner-group:{planId}:");
        if (envelope.Kind == DadShareConstants.PlanKind)
            DropDebouncedUiWrites("planner-options:");
        Configuration.PlannerGroups = result.PlannerGroups;
        Configuration.Schedules = result.Schedules;
        if (envelope.Kind == DadShareConstants.PlanKind)
        {
            var selected = Configuration.PlannerGroups.Single(plan =>
                string.Equals(plan.GroupId, result.ResultId, StringComparison.OrdinalIgnoreCase));
            ApplyPlannerGroupDefaults(selected, PlannerOptions);
        }
        else if (mode == DadShareApplyMode.ReplaceMatching &&
                 envelope.Plans.Any(plan => string.Equals(
                     plan.GroupId,
                     PlannerOptions.SelectedPlannerGroupId,
                     StringComparison.OrdinalIgnoreCase)))
        {
            var selected = Configuration.PlannerGroups.Single(plan => string.Equals(
                plan.GroupId,
                PlannerOptions.SelectedPlannerGroupId,
                StringComparison.OrdinalIgnoreCase));
            ApplyPlannerGroupDefaults(selected, PlannerOptions);
        }

        Configuration.Save();
        InvalidatePlannerPreviewCache(mode == DadShareApplyMode.SkipExisting
            ? "starter bundle installed"
            : "share imported");
        return result;
    }

    private IReadOnlyList<DadShareKnownIdentity> BuildShareKnownIdentities()
        => CharacterIntelligenceService.CurrentPool.Characters
            .Select(static character => new DadShareKnownIdentity
            {
                AccountKey = character.AccountId,
                AccountAlias = character.AccountAlias,
                CharacterKey = character.CharacterKey,
                CharacterName = character.CharacterName,
            })
            .ToList();

    public DadCharacterPool BuildPlannerPool()
        => RosterCatalogService.BuildCuratedPool(CharacterIntelligenceService.CurrentPool);

    internal IReadOnlyList<DadAutoPartyCrewCandidate> GetCurrentAutoPartyCrewCandidates()
        => ReconcileAutoPartyCrew().Candidates;

    public bool TryStartPairedDirectoryRefresh()
    {
        if (PairedDirectoryRefreshInProgress || PairedDirectoryRefreshCooldownRemaining > TimeSpan.Zero)
            return false;

        nextPairedDirectoryRefreshUtc = DateTime.UtcNow + PairedDirectoryRefreshCooldown;
        pairedDirectoryRefreshTask = RunPairedDirectoryRefreshAsync();
        return true;
    }

    private async Task RunPairedDirectoryRefreshAsync()
    {
        try
        {
            lastPairedDirectoryRefresh = await AutoPartyEndpointService
                .RefreshPairedDirectoryAsync(backgroundCancellation.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (backgroundCancellation.IsCancellationRequested)
        {
            lastPairedDirectoryRefresh = new(
                false,
                "dad-paired-directory-refresh-cancelled",
                0,
                0,
                DateTime.UtcNow);
        }
        catch (Exception exception)
        {
            Log.Warning(exception, "[dad] Paired directory refresh failed.");
            lastPairedDirectoryRefresh = new(
                false,
                "dad-paired-directory-refresh-failed",
                0,
                0,
                DateTime.UtcNow);
        }
    }

    private DadAutoPartyListingPublication BuildAutoPartyListingPublication(DateTime utcNow)
    {
        var crew = ReconcileAutoPartyCrew(utcNow);
        return DadAutoPartyListingPublicationRules.Build(
            Configuration.AutoParty,
            crew.Candidates,
            Configuration.PlannerGroups,
            utcNow);
    }

    private bool RefreshAutoPartyPublicationRoster()
    {
        var pool = CharacterIntelligenceService.RefreshLocalCharacterPool(
            "autoparty-publication",
            logRefresh: false);
        var catalog = RosterCatalogService.RefreshCatalog(pool);
        return catalog.IsFullRosterAvailable && catalog.XadbContractVersion.GetValueOrDefault() >= 6;
    }

    private bool PersistConfigurationNow()
    {
        Configuration.Save();
        _ = configurationPersistence.ForceFlush();
        return IsConfigurationPersisted();
    }

    private bool IsConfigurationPersisted()
    {
        var state = configurationPersistence.GetState();
        return !state.IsDirty && !state.HasFault;
    }

    private DadAutoPartyCrewReconciliation ReconcileAutoPartyCrew(DateTime? utcNow = null)
        => DadRuntimeHandlers.ReconcileAutoPartyCrew(Configuration, RosterCatalogService,
            CharacterIntelligenceService, PresenceService, TransportService, utcNow ?? DateTime.UtcNow);

    internal DadPlannerUiSnapshot GetPlannerUiSnapshot(DadVisibleRunState runState)
    {
        var now = DateTime.UtcNow;
        var sourcePool = CharacterIntelligenceService.CurrentPool;
        var schedulerRevision = SchedulerService.GetPlannerUiRevision();
        var rosterRevision = CharacterIntelligenceService.PlannerSemanticRevision;
        var catalogRevision = RosterCatalogService.GetPlannerSemanticRevision();
        var runRevision = plannerRunRevisionTracker.Revision;
        var dependencyRevision = plannerDependencyRevisionTracker.Revision;
        var cacheKey = BuildPlannerUiCacheKey(
            rosterRevision,
            catalogRevision,
            schedulerRevision.LaunchProfilesRevision,
            TransportService.TransportRevision);
        Stopwatch? stopwatch = null;
        var rebuildReason = string.Empty;
        DadPlannerUiSnapshot heavyweightSnapshot;

        if (!plannerUiProjectionCache.TryGet(cacheKey, now, out heavyweightSnapshot))
        {
            plannerUiCacheMissCount++;
            stopwatch = Stopwatch.StartNew();
            rebuildReason = string.IsNullOrWhiteSpace(plannerUiCacheInvalidationReason)
                ? "planner inputs changed"
                : plannerUiCacheInvalidationReason;
            heavyweightSnapshot = plannerUiProjectionCache.GetOrCreate(cacheKey, () =>
            {
                var rosterSnapshot = RosterCatalogService.BuildPlannerRosterSnapshot(sourcePool);
                var pool = rosterSnapshot.CuratedPool;
                var selectedGroup = GetSelectedPlannerGroup();
                var selectedDuty = PresetProviderService.GetPlannerSelectedDuty(PlannerOptions);
                var selectedRoulette = PresetProviderService.GetPlannerSelectedRoulette(PlannerOptions);
                var plannerPreview = PresetProviderService.BuildPlannerPreview(pool, PlannerOptions, selectedGroup);
                var requestPreview = BuildPlannerRunRequestPreview(
                    pool,
                    PlannerOptions,
                    plannerPreview,
                    selectedGroup,
                    useStableIdentity: true);
                var launchProfiles = SchedulerService.GetLaunchProfiles()
                    .OrderBy(static profile => profile.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(static profile => profile.ProfileId, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var groups = Configuration.PlannerGroups
                    .OrderBy(static group => group.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(static group => group.GroupId, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var lanePreviews = Configuration.DebugUiEnabled
                    ? BuildPlannerLanePreviews(pool, requestPreview)
                    : [];
                return new DadPlannerUiSnapshot
                {
                    Generation = plannerUiCacheGeneration,
                    RebuiltAtUtc = now,
                    RebuildReason = rebuildReason,
                    CuratedPool = pool,
                    PlannerPreview = plannerPreview,
                    RequestPreview = requestPreview,
                    AccountOptions = rosterSnapshot.AccountOptions,
                    LaunchProfiles = launchProfiles,
                    PlannerGroups = groups,
                    SelectedGroup = selectedGroup,
                    LanePreviews = lanePreviews,
                    CharactersByAccountKey = BuildPlannerCharactersByAccountKey(pool),
                    SelectedDuty = selectedDuty,
                    RouletteOptions = PresetProviderService.GetPlannerRouletteOptions(),
                    SelectedRoulette = selectedRoulette.Option,
                    RouletteConflictIndex = DadRoulettePresetConflictRules.BuildIndex(groups),
                };
            }, now);
            plannerUiCacheInvalidationReason = string.Empty;
        }
        else
        {
            plannerUiCacheHitCount++;
        }

        var schedulerCacheKey = new DadPlannerSchedulerCacheKey(
            cacheKey,
            schedulerRevision.SchedulerRevision,
            runRevision,
            dependencyRevision);
        DadSchedulerPreview schedulerPreview;
        if (!plannerSchedulerProjectionCache.TryGet(schedulerCacheKey, now, out schedulerPreview))
        {
            plannerSchedulerCacheMissCount++;
            stopwatch ??= Stopwatch.StartNew();
            if (string.IsNullOrWhiteSpace(rebuildReason))
                rebuildReason = "scheduler inputs changed";
            schedulerPreview = plannerSchedulerProjectionCache.GetOrCreate(
                schedulerCacheKey,
                () => BuildPlannerSchedulerProjection(heavyweightSnapshot),
                now,
                schedulerRevision.ValidUntilUtc);
        }
        else
        {
            plannerSchedulerCacheHitCount++;
        }

        if (stopwatch != null)
        {
            stopwatch.Stop();
            RecordPlannerUiCacheRebuild(stopwatch.Elapsed, rebuildReason);
        }

        return heavyweightSnapshot with { SchedulerPreview = schedulerPreview };
    }

    private DadPlannerUiCacheKey BuildPlannerUiCacheKey(
        long rosterRevision,
        long catalogRevision,
        long launchProfilesRevision,
        long transportRevision)
        => new(
            plannerUiCacheGeneration,
            Configuration.DebugUiEnabled,
            Configuration.PluginEnabled,
            Configuration.LocalOnlyModeEnabled,
            (int)Configuration.CombatRotationMode,
            rosterRevision,
            catalogRevision,
            launchProfilesRevision,
            transportRevision);

    private DadSchedulerPreview BuildPlannerSchedulerProjection(DadPlannerUiSnapshot heavyweightSnapshot)
    {
        var selectedGroup = GetSelectedPlannerGroup();
        if (selectedGroup?.LevelingMode?.Enabled == true)
        {
            var build = BuildLevelingChild(selectedGroup, heavyweightSnapshot.CuratedPool, iteration: 1);
            if (build.Compilation.CanStartChild && build.Compilation.ChildGroup != null && build.PlannerPreview != null)
                return SchedulerService.BuildPreview(build.Compilation.ChildGroup, build.PlannerPreview);

            var complete = build.Compilation.Status == DadLevelingCompilationStatus.Complete;
            return new DadSchedulerPreview
            {
                GroupId = selectedGroup.GroupId,
                PresetName = selectedGroup.DisplayName,
                Phase = complete ? DadSchedulerPresetPhase.Completed : DadSchedulerPresetPhase.Blocked,
                CanStart = complete,
                ReadyToStart = complete,
                StatusSummary = build.Compilation.Summary,
                BlockedReason = complete ? string.Empty : build.Compilation.Summary,
                PlannerRequestPreview = BuildLevelingPlannerPreview(build),
            };
        }

        var schedulerRequestPreview = selectedGroup == null
            ? heavyweightSnapshot.RequestPreview
            : BuildPlannerGroupRunRequestPreview(heavyweightSnapshot.CuratedPool, selectedGroup.GroupId, null);
        return SchedulerService.BuildPreview(selectedGroup, schedulerRequestPreview);
    }

    private DadPlannerDependencySemantic BuildDependencySemantic()
    {
        var participants = new List<DadParticipantSnapshot> { PresenceService.BuildSnapshotCopy() };
        participants.AddRange(TransportService.CurrentTransport.KnownParticipants
            .OrderBy(static participant => participant.WorkerSessionId.Value, StringComparer.OrdinalIgnoreCase));
        return new DadPlannerDependencySemantic(new DadOrderedSemantic<DadPlannerDependencyEntrySemantic>(
            participants.Select(static participant => new DadPlannerDependencyEntrySemantic(
                participant.WorkerSessionId.Value,
                participant.Dependencies.SchemaVersion,
                participant.Dependencies.Revision,
                participant.Dependencies.AggregateState,
                participant.Dependencies.IsReady))));
    }

    private void AdvancePlannerDependencyRevision()
    {
        var localRevision = DependencyService.Snapshot.Revision;
        var transportRevision = TransportService.TransportRevision;
        if (localRevision == lastPlannerDependencyLocalRevision &&
            transportRevision == lastPlannerDependencyTransportRevision)
        {
            return;
        }

        lastPlannerDependencyLocalRevision = localRevision;
        lastPlannerDependencyTransportRevision = transportRevision;
        plannerDependencyRevisionTracker.Observe(BuildDependencySemantic());
    }

    private static DadPlannerRunSemantic BuildPlannerRunSemantic(DadVisibleRunState runState)
        => new(
            BuildPlannerRunValueSemantic(runState.LocalRun),
            BuildPlannerRunValueSemantic(runState.AuthorityRun),
            BuildPlannerRunValueSemantic(runState.VisibleRun),
            runState.IsRemoteAuthorityView,
            runState.AuthorityView.Kind,
            runState.AuthorityView.HasRemoteAuthority);

    private static DadPlannerRunValueSemantic BuildPlannerRunValueSemantic(DadRunResult run)
        => new(
            run.RequestId,
            run.Status,
            run.Phase,
            run.ModuleId,
            run.CancellationState,
            run.CompletedTaskCount,
            run.ActiveTaskIndex,
            run.TotalTaskCount,
            run.ActiveTaskName,
            run.ActiveTaskStatus,
            run.BlockedReason,
            run.FailureReason,
            run.CurrentExecutorStatus.ModuleId,
            run.CurrentExecutorStatus.Status,
            run.CurrentExecutorStatus.Phase,
            run.CurrentExecutorStatus.BlockedReason,
            run.Participants.Count,
            run.StepResults.Count);

    private IReadOnlyList<DadPlannerLanePreviewSnapshot> BuildPlannerLanePreviews(
        DadCharacterPool pool,
        DadPlannerRunRequestPreview selectedRequestPreview)
    {
        var previews = new List<DadPlannerLanePreviewSnapshot>();
        foreach (var family in PresetProviderService.GetPlannerRunFamilies())
        {
            var lane = PlannerOptions.RunFamily == family
                ? PresetProviderService.GetPlannerLaneDefinition(PlannerOptions.ActivityMode)
                : PresetProviderService.GetPlannerLaneDefinition(PresetProviderService.GetDefaultPlannerSubmode(family));
            var selected = IsSamePlannerLane(PlannerOptions.ActivityMode, lane.ActivityMode);
            var laneRequestPreview = selected ? selectedRequestPreview : BuildPlannerLaneRequestPreview(pool, lane);
            previews.Add(new DadPlannerLanePreviewSnapshot(lane, selected, laneRequestPreview));
        }

        return previews;
    }

    private DadPlannerRunRequestPreview BuildPlannerLaneRequestPreview(DadCharacterPool pool, DadPlannerLaneDefinition lane)
    {
        var laneOptions = ClonePlannerOptionsForLane(PlannerOptions, lane);
        var lanePreview = PresetProviderService.BuildPlannerPreview(pool, laneOptions);
        return BuildPlannerRunRequestPreview(
            pool,
            laneOptions,
            lanePreview,
            selectedGroup: null,
            useStableIdentity: false);
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<DadAcquiredCharacter>> BuildPlannerCharactersByAccountKey(DadCharacterPool pool)
    {
        var map = new Dictionary<string, List<DadAcquiredCharacter>>(StringComparer.OrdinalIgnoreCase);
        foreach (var character in pool.Characters
                     .Where(static character => character.RosterVisibility == DadRosterVisibility.Active && !character.NeedsRosterUpdate)
                     .OrderBy(static character => character.CharacterKey, StringComparer.OrdinalIgnoreCase))
        {
            AddPlannerCharacterKey(map, character.AccountId, character);
            AddPlannerCharacterKey(map, character.AccountAlias, character);
        }

        return map.ToDictionary(
            static pair => pair.Key,
            static pair => (IReadOnlyList<DadAcquiredCharacter>)pair.Value,
            StringComparer.OrdinalIgnoreCase);
    }

    private static void AddPlannerCharacterKey(
        Dictionary<string, List<DadAcquiredCharacter>> map,
        string accountKey,
        DadAcquiredCharacter character)
    {
        var key = accountKey?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(key))
            return;

        if (!map.TryGetValue(key, out var characters))
        {
            characters = [];
            map[key] = characters;
        }

        if (characters.Any(existing =>
                string.Equals(existing.CharacterKey, character.CharacterKey, StringComparison.OrdinalIgnoreCase) &&
                existing.ContentId == character.ContentId))
        {
            return;
        }

        characters.Add(character);
    }

    public void InvalidatePlannerPreviewCache(string reason)
    {
        plannerUiCacheGeneration++;
        plannerUiCacheInvalidationReason = string.IsNullOrWhiteSpace(reason) ? "explicit" : reason.Trim();
        plannerUiProjectionCache.Invalidate();
        plannerSchedulerProjectionCache.Invalidate();
        cachedScheduleLevelSeekDisplays.Clear();
        plannerValidationFeedback = null;
        InvalidatePlannerPreviewIdentity();
    }

    internal DadPlannerUiCacheStats GetPlannerUiCacheStats()
        => new()
        {
            Generation = plannerUiCacheGeneration,
            HitCount = plannerUiCacheHitCount,
            MissCount = plannerUiCacheMissCount,
            SchedulerHitCount = plannerSchedulerCacheHitCount,
            SchedulerMissCount = plannerSchedulerCacheMissCount,
            LastRebuildMilliseconds = plannerUiCacheLastRebuildMilliseconds,
            MaxRebuildMilliseconds = plannerUiCacheMaxRebuildMilliseconds,
            LastRebuiltAtUtc = plannerUiCacheLastRebuiltAtUtc,
            LastRebuildReason = plannerUiCacheLastRebuildReason,
        };

    private void RecordPlannerUiCacheRebuild(TimeSpan elapsed, string reason)
    {
        plannerUiCacheLastRebuildMilliseconds = elapsed.TotalMilliseconds;
        plannerUiCacheMaxRebuildMilliseconds = Math.Max(plannerUiCacheMaxRebuildMilliseconds, elapsed.TotalMilliseconds);
        plannerUiCacheLastRebuiltAtUtc = DateTime.UtcNow;
        plannerUiCacheLastRebuildReason = string.IsNullOrWhiteSpace(reason) ? "inputs changed" : reason;

        if (elapsed < PlannerUiCacheSlowRebuildThreshold)
            return;

        var now = DateTime.UtcNow;
        if (now - lastSlowPlannerUiCacheLogUtc < PlannerUiCacheSlowRebuildLogCooldown)
            return;

        lastSlowPlannerUiCacheLogUtc = now;
        Log.Debug(
            "[dad] Planner UI cache rebuild took {ElapsedMs} ms ({Reason}, generation {Generation}).",
            elapsed.TotalMilliseconds,
            reason,
            plannerUiCacheGeneration);
    }

    private DadPresetPlannerOptions ClonePlannerOptionsForLane(
        DadPresetPlannerOptions source,
        DadPlannerLaneDefinition lane)
        => new()
        {
            PresetName = source.PresetName,
            RunFamily = lane.RunFamily,
            ActivityMode = lane.ActivityMode,
            ActivityName = lane.DisplayName,
            OperatorMode = source.OperatorMode,
            ConnectedOnly = source.ConnectedOnly,
            SameDatacenterOnly = source.SameDatacenterOnly,
            AllowStaleForPlanning = source.AllowStaleForPlanning,
            TransportOwner = lane.DefaultTransportOwner,
            QueueAuthority = lane.DefaultQueueAuthority,
            InviteAuthority = DadInviteAuthority.PresetLeader,
            DutyContentFinderConditionId = source.DutyContentFinderConditionId,
            DutyDisplayName = source.DutyDisplayName,
            DutyUnsynced = source.DutyUnsynced,
            DutyExpectedPartySize = source.DutyExpectedPartySize,
            RouletteTarget = source.RouletteTarget?.Clone() ?? new DadQueueTarget { Kind = DadQueueTargetKind.Roulette },
            MogtomePreset = source.MogtomePreset,
            MogtomeDutyPolicy = source.MogtomeDutyPolicy,
            GatherParty = source.GatherParty?.Clone() ?? new(),
            RefreshTrustNpcLevels = source.RefreshTrustNpcLevels,
            TrustParty = source.TrustParty?.Clone(),
            StopPolicy = source.StopPolicy.Clone(),
            CompletionActions = source.CompletionActions?.Clone(),
            IncludedAccountKeys = [..source.IncludedAccountKeys],
        };

    private static bool IsSamePlannerLane(DadPlannerActivityMode selectedMode, DadPlannerActivityMode laneMode)
        => NormalizePlannerLane(selectedMode) == NormalizePlannerLane(laneMode);

    private static DadPlannerActivityMode NormalizePlannerLane(DadPlannerActivityMode activityMode)
        => activityMode switch
        {
            DadPlannerActivityMode.DutyPremade => DadPlannerActivityMode.PremadeDuty,
            _ => activityMode,
        };

    public DadPlannerGroup? GetSelectedPlannerGroup()
        => ResolvePlannerGroup(PlannerOptions.SelectedPlannerGroupId);

    public DadPlannerGroup? ResolvePlannerGroup(string groupIdOrName)
        // Review M9: use the same ambiguity-rejecting resolver as the IPC path so duplicate
        // GroupIds/DisplayNames return null instead of an arbitrary list-order pick (wrong roster).
        => TryResolvePlannerGroupForIpc(groupIdOrName, out var group, out _) ? group : null;

    private bool TryResolvePlannerGroupForIpc(
        string groupIdOrName,
        out DadPlannerGroup? group,
        out string rejectionReason)
    {
        group = null;
        var key = groupIdOrName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(key))
        {
            rejectionReason = "Planner group id or name is required.";
            return false;
        }

        var idMatches = Configuration.PlannerGroups
            .Where(candidate => string.Equals(candidate.GroupId, key, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (idMatches.Count == 1)
        {
            group = idMatches[0];
            rejectionReason = string.Empty;
            return true;
        }

        if (idMatches.Count > 1)
        {
            rejectionReason = $"Planner group id '{key}' matched multiple groups; repair saved Dad planner groups before starting.";
            return false;
        }

        var nameMatches = Configuration.PlannerGroups
            .Where(candidate => string.Equals(candidate.DisplayName, key, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (nameMatches.Count == 1)
        {
            group = nameMatches[0];
            rejectionReason = string.Empty;
            return true;
        }

        rejectionReason = nameMatches.Count > 1
            ? $"Planner group name '{key}' matches {nameMatches.Count} groups; use the stable GroupId instead."
            : $"Planner group '{key}' was not found.";
        return false;
    }

    public void ClearPlannerGroupSelection()
    {
        PlannerOptions.SelectedPlannerGroupId = string.Empty;
        Configuration.Save();
        InvalidatePlannerPreviewCache("planner group selection cleared");
    }

    public bool SelectPlannerGroup(string groupIdOrName)
    {
        var group = ResolvePlannerGroup(groupIdOrName);
        if (group == null)
        {
            ClearPlannerGroupSelection();
            return false;
        }

        ApplyPlannerGroupDefaults(group, PlannerOptions);
        Configuration.Save();
        InvalidatePlannerPreviewCache("planner group selected");
        return true;
    }

    public DadPlannerGroup? CreateBuiltInLevelingPreset(DadDutySupportLevelingPreset entry, out string blocker)
    {
        blocker = GetShareMutationBlocker();
        if (!string.IsNullOrWhiteSpace(blocker)) return null;
        var duty = DadDutySupportLevelingPresets.Resolve(entry,
            PresetProviderService.GetPlannerDutyOptionsForTerritory, out blocker);
        if (duty == null) return null;
        var pool = CharacterIntelligenceService.RefreshLocalCharacterPool("built-in-leveling-preset", logRefresh: false);
        var character = pool.Characters.FirstOrDefault(character =>
            character.Source == DadCharacterSource.LocalRuntime && character.IsLiveConnected);
        if (character == null)
        {
            blocker = "Log in on the character that should run this Duty Support preset.";
            return null;
        }
        var group = DadDutySupportLevelingPresets.CreateManual(duty, character);
        NormalizePlannerGroupForStorage(group);
        Configuration.PlannerGroups.Add(group);
        SelectPlannerGroup(group.GroupId);
        return group;
    }

    public DadPlannerGroup? SaveCurrentPlannerGroup(
        string displayName,
        out bool created,
        out string rejectionReason)
    {
        created = false;
        rejectionReason = string.Empty;

        var selected = GetSelectedPlannerGroup();
        if (selected == null && PlannerOptions.ActivityMode == DadPlannerActivityMode.Msq)
        {
            rejectionReason = DadLegacyActivityRules.MsqUnsupportedBlocker;
            return null;
        }
        DadAcquiredCharacter? localNpcRunner = null;
        if (selected == null &&
            PlannerOptions.ActivityMode is DadPlannerActivityMode.DutySupport
            or DadPlannerActivityMode.Trust
            or DadPlannerActivityMode.DutySupportLeveling
            or DadPlannerActivityMode.TrustLeveling)
        {
            var refreshedPool = CharacterIntelligenceService.RefreshLocalCharacterPool("planner-group-save", logRefresh: false);
            localNpcRunner = refreshedPool.Characters.FirstOrDefault(static character =>
                character.Source == DadCharacterSource.LocalRuntime &&
                character.IsLiveConnected);
            if (localNpcRunner == null)
            {
                rejectionReason = "Cannot save Duty Support/Trust preset: no ready local character is logged in.";
                return null;
            }

            RosterCatalogService.RefreshCatalog(refreshedPool);
        }

        var candidate = BuildPlannerGroupFromCurrentPlanner(
            displayName,
            localNpcRunner,
            includeSlots: selected == null);
        NormalizePlannerGroupForStorage(candidate);
        DadPlannerGroup savedGroup;
        if (selected == null)
        {
            Configuration.PlannerGroups.Add(candidate);
            savedGroup = candidate;
            created = true;
        }
        else
        {
            DadPlannerGroupUpdateRules.ApplyPlannerFields(selected, candidate, DateTime.UtcNow);
            savedGroup = selected;
        }

        PlannerOptions.SelectedPlannerGroupId = savedGroup.GroupId;
        PlannerOptions.StopPolicy = savedGroup.StopPolicy.Clone();
        PlannerOptions.CompletionActions = savedGroup.CompletionActions?.Clone();
        PlannerOptions.RouletteTarget = savedGroup.RouletteTarget?.Clone() ?? new DadQueueTarget { Kind = DadQueueTargetKind.Roulette };
        PlannerOptions.IncludedAccountKeys = DadPlannerSlotRules.NormalizeGroupSlots(savedGroup.Slots)
            .Select(static slot => slot.RequiredAccountKey)
            .Where(static key => !key.IsEmpty)
            .DistinctBy(static key => key.Value, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Configuration.Save();
        InvalidatePlannerPreviewCache(created ? "planner group created" : "planner group updated");
        return savedGroup;
    }

    public DadPlannerGroup? DuplicateSelectedPlannerGroup(string displayName)
    {
        var selected = GetSelectedPlannerGroup();
        if (selected == null)
            return null;

        var duplicate = ClonePlannerGroup(selected);
        duplicate.GroupId = Guid.NewGuid().ToString("N");
        foreach (var association in DadShoppingAssociationRules.PlanAssignments(duplicate))
        {
            association.AssociationId = Guid.NewGuid().ToString("N");
            association.ResetCompletionState();
        }
        duplicate.DisplayName = string.IsNullOrWhiteSpace(displayName)
            ? $"{selected.DisplayName} Copy"
            : displayName.Trim();
        duplicate.CreatedAtUtc = DateTime.UtcNow;
        duplicate.UpdatedAtUtc = duplicate.CreatedAtUtc;
        NormalizePlannerGroupForStorage(duplicate);
        Configuration.PlannerGroups.Add(duplicate);
        PlannerOptions.SelectedPlannerGroupId = duplicate.GroupId;
        Configuration.Save();
        InvalidatePlannerPreviewCache("planner group duplicated");
        return duplicate;
    }

    // Feature batch B: create a reusable template from the selected group (drops character bindings).
    public DadPlannerGroup? CreateTemplateFromSelectedPlannerGroup(string templateName)
    {
        var selected = GetSelectedPlannerGroup();
        if (selected == null)
            return null;

        var template = DadPresetTemplateService.CreateTemplateFrom(selected, templateName, DateTime.UtcNow);
        NormalizePlannerGroupForStorage(template);
        Configuration.PlannerGroups.Add(template);
        PlannerOptions.SelectedPlannerGroupId = template.GroupId;
        Configuration.Save();
        InvalidatePlannerPreviewCache("planner template created");
        return template;
    }

    // Feature batch B: instantiate the selected template into a concrete group, auto-assigning the
    // live roster to slots by role (no per-run character wiring).
    public DadPlannerGroup? InstantiateSelectedPlannerTemplate()
    {
        var selected = GetSelectedPlannerGroup();
        if (selected is not { IsTemplate: true })
            return null;

        var instance = DadPresetTemplateService.Instantiate(selected, BuildPlannerPool(), DateTime.UtcNow);
        NormalizePlannerGroupForStorage(instance);
        Configuration.PlannerGroups.Add(instance);
        PlannerOptions.SelectedPlannerGroupId = instance.GroupId;
        Configuration.Save();
        InvalidatePlannerPreviewCache("planner template instantiated");
        return instance;
    }

    public bool RenameSelectedPlannerGroup(string displayName)
    {
        var selected = GetSelectedPlannerGroup();
        if (selected == null || string.IsNullOrWhiteSpace(displayName))
            return false;

        selected.DisplayName = displayName.Trim();
        selected.UpdatedAtUtc = DateTime.UtcNow;
        Configuration.Save();
        InvalidatePlannerPreviewCache("planner group renamed");
        return true;
    }

    public bool DeleteSelectedPlannerGroup()
    {
        var selected = GetSelectedPlannerGroup();
        if (selected == null)
            return false;

        DropDebouncedUiWrites($"planner-group:{selected.GroupId}:");
        Configuration.PlannerGroups.Remove(selected);
        PlannerOptions.SelectedPlannerGroupId = string.Empty;
        Configuration.Save();
        InvalidatePlannerPreviewCache("planner group deleted");
        return true;
    }

    public void TouchPlannerGroup(DadPlannerGroup group)
    {
        NormalizePlannerGroupForStorage(group);
        group.UpdatedAtUtc = DateTime.UtcNow;
        Configuration.Save();
        InvalidatePlannerPreviewCache("planner group touched");
    }

    internal DadLevelingModeActivationResult SetPlannerGroupLevelingMode(
        DadPlannerGroup group,
        bool enabled)
    {
        var draft = BuildPlannerGroupFromCurrentPlanner(
            group.DisplayName,
            localNpcRunner: null,
            includeSlots: false);
        var result = DadLevelingModeActivationRules.Apply(group, draft, enabled, DateTime.UtcNow);
        if (!result.Accepted)
            return result;

        Configuration.Save();
        InvalidatePlannerPreviewCache(enabled
            ? "Leveling Mode enabled from planner draft"
            : "Leveling Mode disabled");
        return result;
    }

    public void ReplaceSelectedPlannerGroupSlotsFromCurrentPreview()
    {
        var selected = GetSelectedPlannerGroup();
        if (selected == null)
            return;

        var preview = BuildPlannerPreview();
        selected.Slots = DadPlannerGroupUpdateRules.RefreshSlotsPreservingOperationalSettings(
            selected.Slots,
            BuildPlannerGroupSlotsFromPreview(preview));
        NormalizePlannerGroupForStorage(selected);
        selected.UpdatedAtUtc = DateTime.UtcNow;
        Configuration.Save();
        InvalidatePlannerPreviewCache("planner group slots replaced");
    }

    public IReadOnlyList<DadPlannerGroupSummary> GetPlannerGroupSummaries()
        => Configuration.PlannerGroups
            .Select(BuildPlannerGroupSummary)
            .OrderBy(static summary => summary.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public string GetPlannerGroupsJson()
        => DadIpcJson.Serialize(new
        {
            groups = Configuration.PlannerGroups,
            summaries = GetPlannerGroupSummaries(),
        });

    public string GetPlannerGroupPreviewJson(string groupIdOrName)
        => DadIpcJson.Serialize(BuildPlannerGroupRunRequestPreview(groupIdOrName, null));

    public string StartPlannerGroupFromJson(string json)
    {
        var startRequest = DadIpcJson.Deserialize<DadPlannerGroupStartRequest>(json);
        if (startRequest == null)
        {
            var fallbackId = (json ?? string.Empty).Trim().Trim('"');
            startRequest = new DadPlannerGroupStartRequest { GroupId = fallbackId };
        }

        var cleanupBlocker = SchedulerService.HasPendingCancellationCleanup
            ? "Scheduler cancellation cleanup is still awaiting exact acknowledgement."
            : RunCoordinatorService.HasPendingCancellationCleanup
                ? "Coordinator cancellation cleanup is still awaiting exact acknowledgement."
                : string.Empty;
        if (!string.IsNullOrWhiteSpace(cleanupBlocker))
            return DadIpcJson.Serialize(DadRunResult.Rejected(null, cleanupBlocker));

        if (TryResolvePlannerGroupForIpc(startRequest.GroupId, out var levelingGroup, out _) &&
            levelingGroup?.LevelingMode?.Enabled == true)
        {
            return StartSchedulerPresetFromJson(DadIpcJson.Serialize(new DadSchedulerStartRequest
            {
                GroupId = levelingGroup.GroupId,
                DryRun = startRequest.DryRun,
                RequestedBy = string.IsNullOrWhiteSpace(startRequest.RequestedBy)
                    ? "leveling-mode"
                    : startRequest.RequestedBy.Trim(),
            }));
        }

        var preview = BuildPlannerGroupRunRequestPreview(startRequest.GroupId, startRequest);
        if (preview.Request != null && !string.IsNullOrWhiteSpace(startRequest.RequestedBy))
            preview.Request.RequestedBy = startRequest.RequestedBy.Trim();

        if (preview.Request == null)
            return DadIpcJson.Serialize(DadRunResult.Rejected(null, preview.StatusSummary));

        if (startRequest.DryRun)
        {
            if (!preview.CanStart)
            {
                var blockedReason = string.IsNullOrWhiteSpace(preview.BlockedReason)
                    ? preview.StatusSummary
                    : preview.BlockedReason;
                return DadIpcJson.Serialize(DadRunResult.Rejected(
                    preview.Request,
                    $"Planner group dry run blocked: {blockedReason}"));
            }

            var dryRunSummary = $"Planner group dry run ready: {preview.StatusSummary}";
            return DadIpcJson.Serialize(DadRunResult.FromRequest(preview.Request, DadRunStatus.Idle, dryRunSummary));
        }

        if (!preview.CanStart)
            return DadIpcJson.Serialize(DadRunResult.Rejected(preview.Request, preview.BlockedReason));

        var result = RunCoordinatorService.StartTasks(preview.Request);
        return DadIpcJson.Serialize(result);
    }

    public string GetSchedulerPreviewJson()
        => DadIpcJson.Serialize(BuildSchedulerPreview());

    public DadSchedulerPreview BuildSchedulerPreview()
    {
        var selectedGroup = GetSelectedPlannerGroup();
        if (selectedGroup?.LevelingMode?.Enabled == true)
        {
            var build = BuildLevelingChild(selectedGroup, iteration: 1);
            if (build.Compilation.CanStartChild && build.Compilation.ChildGroup != null && build.PlannerPreview != null)
                return SchedulerService.BuildPreview(build.Compilation.ChildGroup, build.PlannerPreview);

            var complete = build.Compilation.Status == DadLevelingCompilationStatus.Complete;
            return new DadSchedulerPreview
            {
                GroupId = selectedGroup.GroupId,
                PresetName = selectedGroup.DisplayName,
                Phase = complete ? DadSchedulerPresetPhase.Completed : DadSchedulerPresetPhase.Blocked,
                CanStart = complete,
                ReadyToStart = complete,
                StatusSummary = build.Compilation.Summary,
                BlockedReason = complete ? string.Empty : build.Compilation.Summary,
                PlannerRequestPreview = BuildLevelingPlannerPreview(build),
            };
        }

        var requestPreview = selectedGroup == null
            ? BuildPlannerRunRequestPreview()
            : BuildPlannerGroupRunRequestPreview(selectedGroup.GroupId, null);
        return SchedulerService.BuildPreview(selectedGroup, requestPreview);
    }

    internal DadCrewToolsSnapshot BuildCrewToolsSnapshot(DadPlannerUiSnapshot plannerSnapshot)
    {
        var formation = SchedulerService.GetCrewFormationStatus();
        var disbandPreflight = PartyTeardownService.GetCurrentPartyDisbandPreflight();
        var snapshot = new DadCrewToolsSnapshot
        {
            Formation = formation,
            DisbandPreflight = disbandPreflight,
            StandaloneDisbandActive = standaloneCrewDisbandActive,
            DisbandSummary = standaloneCrewDisbandSummary,
            SelectedPresetName = formation.IsActive
                ? formation.SourcePresetName
                : plannerSnapshot.SelectedGroup?.DisplayName ?? "(select a saved preset)",
            ResolvedPresetName = formation.IsActive
                ? formation.EffectivePresetName
                : "(unresolved)",
            ResolvedMode = formation.IsActive ? formation.Mode : DadCrewFormationMode.Unavailable,
            LiveState = standaloneCrewDisbandActive
                ? $"Disbanding | {standaloneCrewDisbandSummary}"
                : formation.IsActive
                    ? $"{formation.Phase} | {formation.Summary}"
                    : formation.Phase is DadCrewFormationPhase.Completed
                        or DadCrewFormationPhase.Blocked
                        or DadCrewFormationPhase.Cancelled
                        ? $"{formation.Phase} | {formation.Summary}"
                        : "Idle",
        };

        if (formation.IsActive)
        {
            var heldRegularRun = formation.Mode == DadCrewFormationMode.RegularParty &&
                                 formation.Phase == DadCrewFormationPhase.RegularGroupReady &&
                                 DadCrewToolsRules.IsExactRegularGroupReady(
                                     RunCoordinatorService.GetLocalResult(),
                                     formation.RequestId);
            snapshot.CanDisband = heldRegularRun;
            snapshot.FirstBlocker = heldRegularRun
                ? string.Empty
                : formation.BlockedReason;
            return snapshot;
        }

        var selectedGroup = plannerSnapshot.SelectedGroup;
        if (selectedGroup != null)
        {
            var requestPreview = selectedGroup.LevelingMode?.Enabled == true
                ? plannerSnapshot.SchedulerPreview.PlannerRequestPreview
                : plannerSnapshot.RequestPreview;
            var activityPreview = requestPreview.PlannerPreview;
            var allianceValidation = DadAlliancePartyFinderRules.ValidateEffectiveSlots(
                activityPreview.SelectedCharacters);
            var classification = DadCrewToolsRules.Classify(
                activityPreview.ActivityMode,
                allianceValidation.AllianceACount,
                allianceValidation.AllianceBCount,
                allianceValidation.AllianceCCount,
                DadPlannerSlotRules.CountPrimarySlots(selectedGroup.Slots));
            snapshot.ResolvedPresetName = FirstNonEmpty(
                plannerSnapshot.SchedulerPreview.PresetName,
                activityPreview.SelectedPlannerGroupName,
                activityPreview.DisplayName,
                selectedGroup.DisplayName);
            snapshot.ResolvedMode = classification.Mode;
            var createBlocker = FirstNonEmpty(
                classification.BlockedReason,
                requestPreview.CanSchedule && requestPreview.Request != null
                    ? string.Empty
                    : FirstNonEmpty(
                        requestPreview.BlockedReason,
                        requestPreview.StatusSummary,
                        "The selected preset is not schedulable."),
                BuildCrewFormationOperationalBlocker(classification.Mode));
            snapshot.FirstBlocker = createBlocker;
            snapshot.CanCreateGroup = string.IsNullOrWhiteSpace(createBlocker);
        }
        else
        {
            snapshot.FirstBlocker = "Select a saved preset before using Crew Tools.";
        }

        var disbandBlocker = BuildStandaloneCrewDisbandBlocker();
        snapshot.DisbandSummary = FirstNonEmpty(
            disbandBlocker,
            disbandPreflight.BlockedReason,
            standaloneCrewDisbandSummary);
        snapshot.CanDisband = string.IsNullOrWhiteSpace(disbandBlocker) &&
                              disbandPreflight.CanDisband;
        return snapshot;
    }

    internal DadCrewFormationStatus StartCrewFormationFromPlanner()
    {
        var pool = BuildPlannerPool();
        if (!TryBuildCrewFormationSelection(pool, out var selection, out var blocker))
        {
            PrintStatus(blocker);
            return new DadCrewFormationStatus
            {
                Phase = DadCrewFormationPhase.Blocked,
                Summary = blocker,
                BlockedReason = blocker,
                CompletedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow,
            };
        }

        blocker = FirstNonEmpty(
            BuildCrewSelectionBlocker(selection),
            BuildCrewFormationOperationalBlocker(selection.Classification.Mode));
        if (!string.IsNullOrWhiteSpace(blocker))
        {
            PrintStatus(blocker);
            return new DadCrewFormationStatus
            {
                SourceGroupId = selection.SourceGroup.GroupId,
                SourcePresetName = selection.SourceGroup.DisplayName,
                EffectiveGroupId = selection.EffectiveGroup.GroupId,
                EffectivePresetName = selection.EffectiveGroup.DisplayName,
                Mode = selection.Classification.Mode,
                Phase = DadCrewFormationPhase.Blocked,
                Summary = blocker,
                BlockedReason = blocker,
                CompletedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow,
            };
        }

        var status = SchedulerService.StartCrewFormation(
            selection.SourceGroup,
            selection.EffectiveGroup,
            selection.RequestPreview,
            selection.AlliancePreview,
            selection.Classification);
        PrintStatus(status.Summary);
        InvalidatePlannerPreviewCache("Crew Formation started");
        return status;
    }

    internal DadCrewFormationStatus StartAutoPartyFreeformFormation(
        DadAutoPartyFreeformFormation formation)
    {
        ArgumentNullException.ThrowIfNull(formation);
        if (!autoPartyRuntimeBindingStore.TryStage(formation, out var blocker))
            return BlockFreeformFormation(formation.Group, blocker);

        var source = DadCrewToolsRules.BuildRuntimeFormationGroup(formation.Group);
        var pool = BuildPlannerPool();
        var options = BuildPlannerOptionsForGroup(source, null);
        var activity = PresetProviderService.BuildPlannerPreview(pool, options, source);
        var requestPreview = ApplyPlannerRuntimeTruth(
            PresetProviderService.BuildPlannerRunRequestPreview(
                pool,
                options,
                plannerPreviewOverride: activity,
                selectedGroup: source,
                completionFallback: Configuration.CompletionActions),
            pool,
            source);
        var allianceValidation = DadAlliancePartyFinderRules.ValidateEffectiveSlots(
            activity.SelectedCharacters);
        var expectedPartySize = DadPlannerSlotRules.CountPrimarySlots(source.Slots);
        var classification = DadCrewToolsRules.Classify(
            source.ActivityMode,
            allianceValidation.AllianceACount,
            allianceValidation.AllianceBCount,
            allianceValidation.AllianceCCount,
            expectedPartySize);
        var selection = new CrewFormationSelection
        {
            SourceGroup = source,
            EffectiveGroup = source,
            RequestPreview = requestPreview,
            AlliancePreview = activity,
            Classification = classification,
        };
        blocker = FirstNonEmpty(
            BuildCrewSelectionBlocker(selection),
            BuildCrewFormationOperationalBlocker(classification.Mode));
        if (!string.IsNullOrWhiteSpace(blocker))
        {
            autoPartyRuntimeBindingStore.Clear(source.GroupId);
            return BlockFreeformFormation(source, blocker, classification.Mode);
        }

        var status = SchedulerService.StartCrewFormation(
            source,
            source,
            requestPreview,
            activity,
            classification);
        if (!status.IsActive)
            autoPartyRuntimeBindingStore.Clear(source.GroupId);
        PrintStatus(status.Summary);
        InvalidatePlannerPreviewCache("AutoParty freeform Crew Formation started");
        return status;
    }

    internal string RequestAutoPartyFormationDisband()
    {
        if (!CanDisbandAutoPartyFormation(out var unavailable))
        {
            PrintStatus(unavailable);
            return unavailable;
        }
        return RequestCrewToolsDisband();
    }

    internal bool CanDisbandAutoPartyFormation(out string blocker)
    {
        var formation = SchedulerService.GetCrewFormationStatus();
        var exactFreeform = formation.IsActive &&
                            DadAutoPartyFreeformRules.IsFreeformGroupId(formation.SourceGroupId) &&
                            string.Equals(formation.SourceGroupId, formation.EffectiveGroupId, StringComparison.Ordinal) &&
                            string.Equals(
                                formation.SourceGroupId,
                                autoPartyRuntimeBindingStore.StagedGroupId,
                                StringComparison.Ordinal);
        if (!exactFreeform)
        {
            blocker = "No exact AutoParty freeform formation is active for guarded disband.";
            return false;
        }
        if (formation.Mode != DadCrewFormationMode.RegularParty ||
            formation.Phase != DadCrewFormationPhase.RegularGroupReady)
        {
            blocker = "Guarded disband becomes available when the exact AutoParty formation reaches GroupReady.";
            return false;
        }
        if (!DadCrewToolsRules.IsExactRegularGroupReady(
                RunCoordinatorService.GetLocalResult(),
                formation.RequestId))
        {
            blocker = "The local coordinator does not hold the exact AutoParty formation run at GroupReady.";
            return false;
        }

        blocker = string.Empty;
        return true;
    }

    private DadCrewFormationStatus BlockFreeformFormation(
        DadPlannerGroup group,
        string blocker,
        DadCrewFormationMode mode = DadCrewFormationMode.RegularParty)
    {
        blocker = FirstNonEmpty(blocker, "AutoParty freeform formation is unavailable.");
        PrintStatus(blocker);
        return new DadCrewFormationStatus
        {
            SourceGroupId = group.GroupId,
            SourcePresetName = group.DisplayName,
            EffectiveGroupId = group.GroupId,
            EffectivePresetName = group.DisplayName,
            Mode = mode,
            Phase = DadCrewFormationPhase.Blocked,
            Summary = blocker,
            BlockedReason = blocker,
            CompletedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow,
        };
    }

    private IReadOnlyList<DadAutoPartyRemoteBinding> GetCurrentAutoPartyRemoteBindings()
        => autoPartyRuntimeBindingStore.Snapshot(Configuration.AutoParty.RemoteBindings);

    private void ReconcileAutoPartyRuntimeBindings()
    {
        var stagedGroupId = autoPartyRuntimeBindingStore.StagedGroupId;
        if (string.IsNullOrWhiteSpace(stagedGroupId))
            return;

        var formation = SchedulerService.GetCrewFormationStatus();
        if (formation.IsActive &&
            string.Equals(formation.SourceGroupId, stagedGroupId, StringComparison.Ordinal))
            return;
        if (RunCoordinatorService.IsBusy)
            return;
        if (autoPartyRuntimeBindingStore.Clear(stagedGroupId))
            InvalidatePlannerPreviewCache("AutoParty freeform runtime bindings cleared");
    }

    internal string RequestCrewToolsDisband()
    {
        var formation = SchedulerService.GetCrewFormationStatus();
        if (formation.IsActive)
        {
            if (formation.Mode != DadCrewFormationMode.RegularParty ||
                formation.Phase != DadCrewFormationPhase.RegularGroupReady)
            {
                const string unavailable = "Disband is unavailable until the exact regular Crew Formation run reaches GroupReady.";
                PrintStatus(unavailable);
                return unavailable;
            }

            var coordinatorBlocker = RunCoordinatorService.TryBeginCrewFormationTeardown(formation.RequestId);
            if (!string.IsNullOrWhiteSpace(coordinatorBlocker))
            {
                PrintStatus(coordinatorBlocker);
                return coordinatorBlocker;
            }

            var schedulerBlocker = SchedulerService.MarkCrewFormationDisbanding(formation.RequestId);
            if (!string.IsNullOrWhiteSpace(schedulerBlocker))
            {
                PrintStatus(schedulerBlocker);
                return schedulerBlocker;
            }

            const string started = "Guarded disband started for the exact held Crew Formation party.";
            PrintStatus(started);
            return started;
        }

        var blocker = BuildStandaloneCrewDisbandBlocker();
        if (!string.IsNullOrWhiteSpace(blocker))
        {
            PrintStatus(blocker);
            return blocker;
        }

        if (!PartyTeardownService.TryBeginCurrentParty(out var preflight))
        {
            PrintStatus(preflight.BlockedReason);
            return preflight.BlockedReason;
        }

        standaloneCrewDisbandActive = true;
        standaloneCrewDisbandSummary = preflight.Summary;
        PrintStatus(preflight.Summary);
        return preflight.Summary;
    }

    private bool TryBuildCrewFormationSelection(
        DadCharacterPool pool,
        out CrewFormationSelection selection,
        out string blocker)
    {
        selection = new CrewFormationSelection();
        var source = GetSelectedPlannerGroup();
        if (source == null)
        {
            blocker = "Select a saved preset before using Crew Tools.";
            return false;
        }

        var runtimeSource = DadCrewToolsRules.BuildRuntimeFormationGroup(source);

        DadPlannerGroup effective;
        DadPlannerRunRequestPreview requestPreview;
        if (runtimeSource.LevelingMode?.Enabled == true)
        {
            var child = BuildLevelingChild(runtimeSource, pool, iteration: 1);
            if (!child.Compilation.CanStartChild ||
                child.Compilation.ChildGroup == null ||
                child.PlannerPreview == null)
            {
                blocker = FirstNonEmpty(
                    child.Compilation.Summary,
                    "Leveling Mode could not compile its first effective child.");
                return false;
            }

            effective = child.Compilation.ChildGroup;
            requestPreview = child.PlannerPreview;
        }
        else
        {
            effective = runtimeSource;
            var options = BuildPlannerOptionsForGroup(effective, null);
            var activity = PresetProviderService.BuildPlannerPreview(pool, options, effective);
            requestPreview = ApplyPlannerRuntimeTruth(
                PresetProviderService.BuildPlannerRunRequestPreview(
                    pool,
                    options,
                    plannerPreviewOverride: activity,
                    selectedGroup: effective,
                    completionFallback: Configuration.CompletionActions),
                pool,
                effective);
        }

        var effectiveOptions = BuildPlannerOptionsForGroup(effective, null);
        var alliancePreview = PresetProviderService.BuildPlannerPreview(
            pool,
            effectiveOptions,
            effective);
        var allianceValidation = DadAlliancePartyFinderRules.ValidateEffectiveSlots(
            alliancePreview.SelectedCharacters);
        var expectedPartySize = DadPlannerSlotRules.CountPrimarySlots(effective.Slots);
        var classification = DadCrewToolsRules.Classify(
            effective.ActivityMode,
            allianceValidation.AllianceACount,
            allianceValidation.AllianceBCount,
            allianceValidation.AllianceCCount,
            expectedPartySize);
        selection = new CrewFormationSelection
        {
            SourceGroup = source,
            EffectiveGroup = effective,
            RequestPreview = requestPreview,
            AlliancePreview = alliancePreview,
            Classification = classification,
        };
        blocker = string.Empty;
        return true;
    }

    private static string BuildCrewSelectionBlocker(CrewFormationSelection selection)
    {
        if (!string.IsNullOrWhiteSpace(selection.Classification.BlockedReason))
            return selection.Classification.BlockedReason;
        if (selection.RequestPreview.CanSchedule &&
            selection.RequestPreview.Request != null)
        {
            return string.Empty;
        }

        return FirstNonEmpty(
            selection.RequestPreview.BlockedReason,
            selection.RequestPreview.StatusSummary,
            "The selected preset is not schedulable.");
    }

    private string BuildCrewFormationOperationalBlocker(DadCrewFormationMode mode)
    {
        if (!Configuration.PluginEnabled)
            return "Enable DAD before using Crew Tools.";
        if (!Configuration.RunAsServerDad)
            return "Crew Tools must run on the active Dad Coordinator.";
        if (standaloneCrewDisbandActive)
            return "A standalone guarded disband is already active.";
        var schedulerBlocker = SchedulerService.GetCrewFormationSchedulerBlocker();
        if (!string.IsNullOrWhiteSpace(schedulerBlocker))
            return schedulerBlocker;
        if (RunCoordinatorService.IsBusy)
            return "A DAD coordinator run is already active.";
        if (DadAlliancePartyFinderRules.CanStop(AlliancePartyFinderService.GetStatus()))
            return "An unrelated Alliance Party Finder operation is already active.";
        if (mode == DadCrewFormationMode.AlliancePartyFinder)
        {
            if (Configuration.LocalOnlyModeEnabled)
                return "Alliance Crew Formation requires the authenticated DAD hub, not Local Only mode.";
            if (string.IsNullOrWhiteSpace(Configuration.TransportSharedSecret))
                return "Configure the DAD hub shared secret before alliance Crew Formation.";
            if (!TransportService.IsReady)
                return "Wait for the DAD Coordinator hub to become ready.";
        }
        return string.Empty;
    }

    private string BuildStandaloneCrewDisbandBlocker()
    {
        if (!Configuration.PluginEnabled)
            return "Enable DAD before using Crew Tools.";
        if (!Configuration.RunAsServerDad)
            return "Disband must run on the active Dad Coordinator.";
        if (standaloneCrewDisbandActive)
            return "A guarded disband is already active.";
        if (SchedulerService.IsCrewFormationActive)
            return "Disband is unavailable while Crew Formation is still preparing or forming a group.";
        var schedulerBlocker = SchedulerService.GetCrewFormationSchedulerBlocker();
        if (!string.IsNullOrWhiteSpace(schedulerBlocker))
            return schedulerBlocker;
        if (RunCoordinatorService.IsBusy)
            return "An unrelated DAD coordinator run is active.";
        if (DadAlliancePartyFinderRules.CanStop(AlliancePartyFinderService.GetStatus()))
            return "An Alliance Party Finder operation is still active.";
        return string.Empty;
    }

    private DadRunResult StartCrewRegularParty(DadRunRequest request)
    {
        var result = RunCoordinatorService.StartTasks(request);
        PrimeAuthorityCacheFromRun(request, result);
        if (result.Status != DadRunStatus.Rejected)
            InvalidatePlannerPreviewCache("Crew Formation coordinator started");
        return result;
    }

    private void UpdateStandaloneCrewDisband()
    {
        if (!standaloneCrewDisbandActive)
            return;

        var decision = PartyTeardownService.Update();
        standaloneCrewDisbandSummary = decision.Summary;
        if (decision.Action is DadPartyTeardownAction.Complete
            or DadPartyTeardownAction.Fail)
        {
            standaloneCrewDisbandActive = false;
            PartyTeardownService.Reset();
        }
    }

    private void CancelStandaloneCrewDisband(string reason)
    {
        if (!standaloneCrewDisbandActive)
            return;

        standaloneCrewDisbandActive = false;
        standaloneCrewDisbandSummary = string.IsNullOrWhiteSpace(reason)
            ? "Standalone disband cancelled."
            : reason.Trim();
        PartyTeardownService.Reset();
    }

    private static string FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value))?.Trim()
           ?? string.Empty;

    internal DadLevelSeekDisplayState BuildScheduleLevelSeekDisplay(
        DadPlannerGroup? group,
        bool rowVisible,
        ref DadCharacterPool? pool)
    {
        if (group == null || group.LevelingMode?.Enabled == true)
            return DadLevelSeekDisplayState.None;
        if (group.Slots?.Any(static slot => slot?.LevelSeekTarget is > 0) != true)
            return DadLevelSeekDisplayState.NoTargets;

        var revision = (CharacterIntelligenceService.PlannerSemanticRevision,
            RosterCatalogService.GetPlannerSemanticRevision(), TransportService.TransportRevision);
        if (cachedScheduleLevelSeekRevision != revision)
        {
            cachedScheduleLevelSeekDisplays.Clear();
            cachedScheduleLevelSeekRevision = revision;
        }

        if (cachedScheduleLevelSeekDisplays.TryGetValue(group.GroupId, out var cached))
            return cached;
        if (!rowVisible)
            return DadLevelSeekDisplayState.None;

        // A level badge needs resolved roster evidence only. Runtime validation can call live module IPC.
        var requestPreview = BuildPlannerGroupRunRequestPreview(
            pool ??= BuildPlannerPool(), group.GroupId, null, validateRuntime: false);
        var display = DadLevelSeekDisplayRules.Build(SchedulerService.EvaluateLevelSeek(group, requestPreview));
        cachedScheduleLevelSeekDisplays[group.GroupId] = display;
        return display;
    }

    public string ValidateSelectedPlannerPresetReadOnly()
    {
        InvalidatePlannerPreviewCache("manual readiness recheck");
        DependencyService.ForceInspect(Configuration.PluginEnabled);
        var selectedGroup = GetSelectedPlannerGroup();
        if (selectedGroup == null)
        {
            const string missing = "Select a saved preset before validating it.";
            PrintStatus(missing);
            return missing;
        }

        var snapshot = GetPlannerUiSnapshot(GetVisibleRunState());
        var requestPreview = snapshot.RequestPreview;
        var schedulerPreview = snapshot.SchedulerPreview;
        var schedulerStatus = schedulerPreview.CanStart
            ? schedulerPreview.ReadyToStart
                ? $"ready: {schedulerPreview.StatusSummary}"
                : $"schedulable: {schedulerPreview.StatusSummary}"
            : $"blocked: {schedulerPreview.BlockedReason}";
        var plannerStatus = requestPreview.CanStart
            ? $"ready: {requestPreview.StatusSummary}"
            : requestPreview.CanSchedule
                ? $"schedulable: {requestPreview.ReadinessSummary}"
                : $"blocked: {requestPreview.BlockedReason}";
        var status = $"Validation for preset '{selectedGroup.DisplayName}' (read-only) | Planner {plannerStatus} | Scheduler {schedulerStatus}";
        plannerValidationFeedback = new DadPlannerValidationFeedback(
            snapshot.Generation,
            selectedGroup.GroupId,
            status,
            plannerStatus,
            schedulerStatus,
            DateTime.UtcNow);
        PrintStatus(status);
        return status;
    }

    internal DadPlannerValidationFeedback? GetPlannerValidationFeedback(long generation, string groupId)
        => plannerValidationFeedback is { } feedback &&
           feedback.Generation == generation &&
           string.Equals(feedback.GroupId, groupId, StringComparison.OrdinalIgnoreCase)
            ? feedback
            : null;

    private string GetSchedulerAdmissionBlocker()
        => DadRuntimeHandlers.SchedulerAdmissionBlocker(Configuration, SchedulerService,
            RunCoordinatorService, standaloneCrewDisbandActive, GetVisibleRunState().VisibleRun);

    private string GetLocalDutySupportAdmissionBlocker()
        => DadRuntimeHandlers.SchedulerAdmissionBlocker(Configuration, SchedulerService,
            RunCoordinatorService, standaloneCrewDisbandActive, GetVisibleRunState().VisibleRun, localDutySupport: true);

    private bool CanAdmitSchedulerWork()
        => string.IsNullOrWhiteSpace(SchedulerService.HasLocalDutySupportSchedulerWork
            ? GetLocalDutySupportAdmissionBlocker()
            : GetSchedulerAdmissionBlocker());

    private bool CanUpdateSchedulerLifecycle()
        => DadRuntimeHandlers.CanUpdateScheduler(Configuration, SchedulerService,
            RunCoordinatorService, standaloneCrewDisbandActive, GetVisibleRunState().VisibleRun);

    public string StartSchedulerPresetFromJson(string json)
    {
        var startRequest = DadIpcJson.Deserialize<DadSchedulerStartRequest>(json);
        if (startRequest == null)
        {
            var fallbackId = (json ?? string.Empty).Trim().Trim('"');
            startRequest = new DadSchedulerStartRequest { GroupId = fallbackId };
        }

        var groupId = string.IsNullOrWhiteSpace(startRequest.GroupId)
            ? PlannerOptions.SelectedPlannerGroupId
            : startRequest.GroupId;
        if (!TryResolvePlannerGroupForIpc(groupId, out var group, out var rejectionReason) || group == null)
        {
            return DadIpcJson.Serialize(DadRunResult.Rejected(null, rejectionReason));
        }

        var admissionBlocker = !Configuration.RunAsServerDad && SchedulerService.CanRunPresetHere(group)
            ? GetLocalDutySupportAdmissionBlocker()
            : GetSchedulerAdmissionBlocker();
        if (!string.IsNullOrWhiteSpace(admissionBlocker))
            return DadIpcJson.Serialize(DadRunResult.Rejected(null, admissionBlocker));

        var preview = BuildPlannerGroupRunRequestPreview(group.GroupId, new DadPlannerGroupStartRequest
        {
            GroupId = group.GroupId,
            RequestedBy = string.IsNullOrWhiteSpace(startRequest.RequestedBy)
                ? "scheduler"
                : startRequest.RequestedBy.Trim(),
        });
        if (preview.Request != null)
            preview.Request.RequestedBy = string.IsNullOrWhiteSpace(startRequest.RequestedBy)
                ? $"scheduler:{group.DisplayName}"
                : startRequest.RequestedBy.Trim();

        var schedulerRequestedBy = string.IsNullOrWhiteSpace(startRequest.RequestedBy)
            ? "scheduler"
            : startRequest.RequestedBy.Trim();
        var state = SchedulerService.StartPreset(group, preview, startRequest.DryRun, new DadScheduledCrewJob
        {
            JobType = DadSchedulerJobType.ScheduledPreset,
            GroupId = group.GroupId,
            PresetName = group.DisplayName,
            DryRun = startRequest.DryRun,
            RequestedBy = schedulerRequestedBy,
            CreatedAtUtc = DateTime.UtcNow,
        });
        if (!startRequest.DryRun && state.IsActive && CanUpdateSchedulerLifecycle())
        {
            SchedulerService.UpdateWithScheduleRepeatBoundary(
                ResolvePlannerGroup,
                BuildSchedulerPlannerPreview,
                StartScheduledPlannerRequest);
            state = SchedulerService.CurrentState;
        }

        return DadIpcJson.Serialize(state.ToRunResult(preview.Request));
    }

    public string GetLaunchProfilesJson()
        => DadIpcJson.Serialize(SchedulerService.GetLaunchProfiles());

    public string GetProfileCatalogJson()
        => DadIpcJson.Serialize(ProfileDirectoryService.GetCatalogs());

    public string GetAccountDirectoryJson()
        => ProfileDirectoryService.GetAccountDirectoryJson();

    public string UpdateProfileFromJson(string json)
    {
        var request = DadIpcJson.Deserialize<DadProfileUpdateRequest>(json);
        return DadIpcJson.Serialize(request == null
            ? new DadProfileUpdateAck { Summary = "Unreadable profile update payload." }
            : ProfileDirectoryService.UpdateProfile(request));
    }

    public string UpdateLaunchProfileFromJson(string json)
    {
        var request = DadIpcJson.Deserialize<DadLaunchProfileUpdateRequest>(json);
        return DadIpcJson.Serialize(!Configuration.RunAsServerDad
            ? new DadLaunchProfileUpdateAck { Summary = "Only Dad Coordinator may update launch profiles." }
            : request == null
            ? new DadLaunchProfileUpdateAck { Summary = "Unreadable launch profile update payload." }
            : SchedulerService.UpdateLaunchProfile(request));
    }

    public string GetWorkerExecutionStatusJson()
        => DadIpcJson.Serialize(WorkerExecutionService.GetStatus());

    public string GetRosterCatalogJson()
        => DadIpcJson.Serialize(RosterCatalogService.RefreshCatalog(CharacterIntelligenceService.CurrentPool, new DadRosterRefreshPlan
        {
            IncludeHidden = Configuration.RosterCatalog.ShowHiddenInRoster,
            IncludeIgnored = Configuration.RosterCatalog.ShowHiddenInRoster,
            LogDiagnostics = true,
            DiagnosticsReason = "json local roster refresh",
        }));

    public string RefreshPeerRosterCatalogJson()
        => DadIpcJson.Serialize(RosterCatalogService.RefreshCatalog(
            CharacterIntelligenceService.CurrentPool,
            DadRosterRefreshPlan.ConnectedDads("json connected roster refresh")));

    public string SetRosterVisibilityFromJson(string json)
    {
        var request = DadIpcJson.Deserialize<DadRosterVisibilityChangeRequest>(json)
                      ?? new DadRosterVisibilityChangeRequest();
        return DadIpcJson.Serialize(RosterCatalogService.SetVisibility(request, CharacterIntelligenceService.CurrentPool));
    }

    public string ChangeRosterAssignmentFromJson(string json)
    {
        var request = DadIpcJson.Deserialize<DadRosterAssignmentChangeRequest>(json)
                      ?? new DadRosterAssignmentChangeRequest();
        return DadIpcJson.Serialize(RosterCatalogService.ChangeAssignment(request, CharacterIntelligenceService.CurrentPool));
    }

    public string EnqueueRosterUpdateFromJson(string json)
    {
        var plan = DadIpcJson.Deserialize<DadRosterRefreshPlan>(json) ?? new DadRosterRefreshPlan();
        plan.CharacterRefs ??= [];
        plan.AccountKeys ??= [];
        plan.CharacterKeys ??= [];
        var catalog = RosterCatalogService.RefreshCatalog(CharacterIntelligenceService.RequestPeerSnapshots(), new DadRosterRefreshPlan
        {
            ForcePeerRefresh = true,
            IncludeHidden = true,
            IncludeIgnored = true,
            CharacterRefs = plan.CharacterRefs.Select(static reference => reference.Clone()).ToList(),
            AccountKeys = [..plan.AccountKeys],
            CharacterKeys = [..plan.CharacterKeys],
            DryRun = plan.DryRun,
        });
        SchedulerService.EnqueueRosterUpdate(plan, catalog);
        if (CanAdmitSchedulerWork())
        {
            SchedulerService.UpdateWithScheduleRepeatBoundary(
                ResolvePlannerGroup,
                BuildSchedulerPlannerPreview,
                StartScheduledPlannerRequest);
        }
        return DadIpcJson.Serialize(SchedulerService.GetQueueSnapshot());
    }

    public string GetCrewStatusJson()
        => DadIpcJson.Serialize(new
        {
            roster = RosterCatalogService.CurrentCatalog,
            queue = SchedulerService.GetQueueSnapshot(),
            scheduler = SchedulerService.CurrentState,
        });

    public string GetSchedulerQueueJson()
        => DadIpcJson.Serialize(SchedulerService.GetQueueSnapshot());

    public string GetSchedulesJson()
        => DadIpcJson.Serialize(SchedulerService.GetScheduleSnapshot());

    public string StartScheduleFromJson(string json)
    {
        var request = DadIpcJson.Deserialize<DadScheduleStartRequest>(json);
        if (request == null)
        {
            var fallbackId = (json ?? string.Empty).Trim().Trim('"');
            request = new DadScheduleStartRequest { ScheduleId = fallbackId };
        }

        return DadIpcJson.Serialize(StartScheduleRunFromShell(
            request.ScheduleId,
            request.DryRun,
            string.IsNullOrWhiteSpace(request.RequestedBy) ? "ipc-schedule" : request.RequestedBy.Trim()));
    }

    public string CancelScheduleFromJson(string json)
    {
        var request = DadIpcJson.Deserialize<DadScheduleCancelRequest>(json);
        if (request == null)
        {
            var fallbackId = (json ?? string.Empty).Trim().Trim('"');
            request = new DadScheduleCancelRequest { RunId = fallbackId };
        }

        var cancelled = !string.IsNullOrWhiteSpace(request.RunId) && SchedulerService.CancelScheduleRun(
            request.RunId,
            string.IsNullOrWhiteSpace(request.Reason) ? "Schedule cancelled through IPC." : request.Reason.Trim());
        var snapshot = SchedulerService.GetScheduleSnapshot();
        return DadIpcJson.Serialize(new DadScheduleCancelResult
        {
            RunId = request.RunId,
            Cancelled = cancelled,
            Summary = cancelled
                ? $"Cancelled schedule run {request.RunId}."
                : $"No active schedule run matched {request.RunId}.",
            ActiveRun = snapshot.ActiveRun,
        });
    }

    public DadScheduleRunState StartScheduleRunFromShell(string scheduleId, bool dryRun, string requestedBy)
    {
        var state = SchedulerService.StartScheduleRun(scheduleId, dryRun, requestedBy);
        if (CanAdmitSchedulerWork())
        {
            SchedulerService.UpdateWithScheduleRepeatBoundary(
                ResolvePlannerGroup,
                BuildSchedulerPlannerPreview,
                StartScheduledPlannerRequest,
                () => GetVisibleRunState().VisibleRun);
            state = SchedulerService.GetScheduleSnapshot().ActiveRun;
        }

        PrintStatus(state.Summary);
        return state;
    }

    public bool CancelScheduleRunFromShell(string reason)
    {
        var cancelled = SchedulerService.CancelScheduleRun(reason);
        PrintStatus(cancelled ? "Schedule cancelled." : "No active schedule run to cancel.");
        return cancelled;
    }

    public string EnqueueScheduledPresetFromJson(string json)
    {
        var request = DadIpcJson.Deserialize<DadScheduledPresetRequest>(json);
        if (request == null)
        {
            var fallbackId = (json ?? string.Empty).Trim().Trim('"');
            request = new DadScheduledPresetRequest { GroupId = fallbackId };
        }

        var groupId = string.IsNullOrWhiteSpace(request.GroupId)
            ? PlannerOptions.SelectedPlannerGroupId
            : request.GroupId;
        if (!TryResolvePlannerGroupForIpc(groupId, out var group, out var rejectionReason) || group == null)
        {
            return DadIpcJson.Serialize(new DadSchedulerQueueSnapshot
            {
                Summary = rejectionReason,
                ActiveState = SchedulerService.CurrentState,
                PendingJobs = SchedulerService.GetQueueSnapshot().PendingJobs,
            });
        }

        if (!Configuration.RunAsServerDad &&
            (request.JobType != DadSchedulerJobType.ScheduledPreset || !SchedulerService.CanRunPresetHere(group)))
        {
            var rejected = SchedulerService.GetQueueSnapshot();
            rejected.Summary = DadLocalDutySupportRules.CoordinatorOnlyReason;
            return DadIpcJson.Serialize(rejected);
        }

        var enqueue = SchedulerService.EnqueueScheduledPresetWithDisposition(group, request);
        if (enqueue.Disposition == DadSchedulerEnqueueDisposition.Added && CanAdmitSchedulerWork())
        {
            SchedulerService.UpdateWithScheduleRepeatBoundary(
                ResolvePlannerGroup,
                BuildSchedulerPlannerPreview,
                StartScheduledPlannerRequest);
        }

        var snapshot = SchedulerService.GetQueueSnapshot();
        var disposition = DadSchedulerSubmissionRules.ResolveAfterUpdate(
            enqueue.Disposition,
            enqueue.Job.JobId,
            snapshot);
        snapshot.Summary = DadSchedulerSubmissionRules.BuildFeedback(
            disposition,
            enqueue.Job,
            snapshot);
        return DadIpcJson.Serialize(snapshot);
    }

    public string CancelScheduledJobFromJson(string json)
    {
        var request = DadIpcJson.Deserialize<DadCancelScheduledJobRequest>(json);
        if (request == null)
        {
            var fallbackId = (json ?? string.Empty).Trim().Trim('"');
            request = new DadCancelScheduledJobRequest { JobId = fallbackId };
        }

        var cancelled = SchedulerService.CancelScheduledJob(request.JobId, request.Reason);
        var snapshot = SchedulerService.GetQueueSnapshot();
        snapshot.Summary = cancelled
            ? SchedulerService.IsPendingTakeoverCleanupJob(request.JobId)
                ? $"Cancellation cleanup pending for scheduler Job ID {request.JobId}; retry remains blocked until the wake takeover acknowledges full cleanup."
                : $"Cancelled scheduler Job ID {request.JobId}."
            : $"No active or pending scheduler job matched Job ID {request.JobId}.";
        return DadIpcJson.Serialize(snapshot);
    }

    public int ImportLaunchProfilesFromBootDirectory()
    {
        var imported = SchedulerService.ImportLaunchProfilesFromBootDirectory();
        if (imported > 0)
            InvalidatePlannerPreviewCache("launch profiles imported");
        PrintStatus(imported == 0
            ? $"No new launch profiles found in {Configuration.ClientBootDirectory}."
            : $"Imported {imported} launch profile candidate(s) from {Configuration.ClientBootDirectory}.");
        return imported;
    }

    private DadPlannerRunRequestPreview BuildPlannerGroupRunRequestPreview(
        string groupIdOrName,
        DadPlannerGroupStartRequest? startRequest)
        => BuildPlannerGroupRunRequestPreview(BuildPlannerPool(), groupIdOrName, startRequest);

    private DadPlannerRunRequestPreview BuildPlannerGroupRunRequestPreview(
        DadCharacterPool pool,
        string groupIdOrName,
        DadPlannerGroupStartRequest? startRequest,
        bool validateRuntime = true)
    {
        if (!TryResolvePlannerGroupForIpc(groupIdOrName, out var group, out var rejectionReason) || group == null)
        {
            return BuildBlockedPlannerGroupPreview(rejectionReason);
        }

        if (group.LevelingMode?.Enabled == true)
            return BuildLevelingPlannerPreview(BuildLevelingChild(group, pool, iteration: 1));

        var options = BuildPlannerOptionsForGroup(group, startRequest);
        var preview = PresetProviderService.BuildPlannerPreview(pool, options, group);
        var requestPreview = PresetProviderService.BuildPlannerRunRequestPreview(
            pool,
            options,
            plannerPreviewOverride: preview,
            selectedGroup: group);
        return validateRuntime ? ApplyPlannerRuntimeTruth(requestPreview, pool, group) : requestPreview;
    }

    private static DadPlannerRunRequestPreview BuildBlockedPlannerGroupPreview(string reason)
    {
        var contractPreview = new DadPlannerRequestContractPreview
        {
            Startability = "Blocked",
            CanStart = false,
            CanSchedule = false,
            StaticBlockers = [reason],
            Blockers = [reason],
        };

        return new DadPlannerRunRequestPreview
        {
            CanStart = false,
            CanSchedule = false,
            StatusSummary = reason,
            BlockedReason = reason,
            StaticBlockers = [reason],
            ContractPreview = contractPreview,
            ContractPreviewJson = DadIpcJson.Serialize(contractPreview),
            ModuleBlockers =
            [
                new DadModuleBlockerDto
                {
                    ModuleId = DadModuleId.None,
                    Capability = "PlannerGroup",
                    Severity = DadModuleBlockerSeverity.Blocked,
                    Summary = reason,
                },
            ],
        };
    }

    private DadPlannerGroup BuildPlannerGroupFromCurrentPlanner(
        string displayName,
        DadAcquiredCharacter? localNpcRunner,
        bool includeSlots)
    {
        var preview = includeSlots && localNpcRunner == null ? BuildPlannerPreview() : null;
        var stopPolicy = includeSlots && localNpcRunner == null
            ? preview!.StopPolicy.Clone().Normalize()
            : PlannerOptions.StopPolicy.Clone().Normalize();
        if (localNpcRunner != null && stopPolicy.Mode == DadPlannerStopMode.TargetLevel)
        {
            stopPolicy.TargetCharacterKey = new DadCharacterKey(localNpcRunner.CharacterKey);
            stopPolicy.TargetCharacterLabel = string.IsNullOrWhiteSpace(localNpcRunner.CharacterName) ||
                                              string.IsNullOrWhiteSpace(localNpcRunner.WorldName)
                ? localNpcRunner.CharacterKey
                : $"{localNpcRunner.CharacterName}@{localNpcRunner.WorldName}";
        }
        // Row-level targets are resolved against the effective selected roster for each request.
        // Saved groups retain only their row inputs and scalar compatibility fields.
        stopPolicy.ResolvedLevelTargets = [];

        var now = DateTime.UtcNow;
        return new DadPlannerGroup
        {
            GroupId = Guid.NewGuid().ToString("N"),
            DisplayName = string.IsNullOrWhiteSpace(displayName)
                ? $"{PresetProviderService.GetPlannerLaneDefinition(PlannerOptions.ActivityMode).DisplayName} Group"
                : displayName.Trim(),
            RunFamily = PlannerOptions.RunFamily,
            ActivityMode = PlannerOptions.ActivityMode,
            OperatorMode = PlannerOptions.OperatorMode,
            ConnectedOnly = PlannerOptions.ConnectedOnly,
            SameDatacenterOnly = PlannerOptions.SameDatacenterOnly,
            AllowStaleForPlanning = PlannerOptions.AllowStaleForPlanning,
            TransportOwner = PlannerOptions.TransportOwner,
            QueueAuthority = PlannerOptions.QueueAuthority,
            InviteAuthority = DadInviteAuthority.PresetLeader,
            DutyContentFinderConditionId = PlannerOptions.DutyContentFinderConditionId,
            DutyDisplayName = PlannerOptions.DutyDisplayName,
            DutyUnsynced = PlannerOptions.DutyUnsynced,
            DutyExpectedPartySize = PlannerOptions.DutyExpectedPartySize,
            RouletteTarget = PlannerOptions.RouletteTarget?.Clone() ?? new DadQueueTarget { Kind = DadQueueTargetKind.Roulette },
            MogtomePreset = PlannerOptions.MogtomePreset,
            MogtomeDutyPolicy = PlannerOptions.MogtomeDutyPolicy,
            GatherParty = PlannerOptions.GatherParty?.Clone() ?? new(),
            RefreshTrustNpcLevels = PlannerOptions.RefreshTrustNpcLevels,
            TrustParty = PlannerOptions.TrustParty?.Clone(),
            StopPolicy = stopPolicy,
            CompletionActions = DadCompletionActionSnapshots.Resolve(PlannerOptions.CompletionActions, Configuration.CompletionActions),
            Slots = !includeSlots
                ? []
                : localNpcRunner == null
                    ? BuildPlannerGroupSlotsFromPreview(preview!)
                    :
                [
                    new DadPlannerGroupSlot
                    {
                        SlotId = DadPlannerSlotRules.LeaderSlotId,
                        RequiredRole = DadPartyRole.Any,
                        RequiredAccountKey = ResolvePlannerAccountKey(localNpcRunner),
                        RequiredCharacterKey = new DadCharacterKey(localNpcRunner.CharacterKey),
                        AllowSubstitution = false,
                    },
                ],
            ScheduleCadenceHours = PlannerOptions.ActivityMode == DadPlannerActivityMode.CustomDuty ? 18 : 0,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };
    }

    private static DadPlannerGroupSlot ClonePlannerGroupSlot(DadPlannerGroupSlot source)
        => new()
        {
            SlotId = source.SlotId,
            IsSubstitute = source.IsSubstitute,
            AllianceAssignment = source.AllianceAssignment,
            RequiredRole = source.RequiredRole,
            RequiredAccountKey = source.RequiredAccountKey,
            RequiredCharacterKey = source.RequiredCharacterKey,
            RequiredJobId = source.RequiredJobId,
            AdsLootMode = source.AdsLootMode,
            LevelSeekTarget = source.LevelSeekTarget,
            WakePolicy = source.WakePolicy,
            LaunchProfileId = source.LaunchProfileId,
            CharacterLoadInstruction = source.CharacterLoadInstruction?.Clone() ?? new DadCharacterLoadInstruction(),
            SharedIdentity = source.SharedIdentity?.Clone(),
            AllowSubstitution = source.AllowSubstitution,
        };

    private List<DadPlannerGroupSlot> BuildPlannerGroupSlotsFromPreview(DadActivityPreset preview)
    {
        return DadPlannerSlotRules.NormalizeGroupSlots(preview.SelectedCharacters.Select(slot =>
        {
            var character = preview.AvailableCharacters.FirstOrDefault(candidate =>
                string.Equals(candidate.CharacterKey, slot.CharacterKey, StringComparison.OrdinalIgnoreCase) &&
                (slot.RequiredAccountKey.IsEmpty || MatchesPlannerSlotAccount(candidate, slot.RequiredAccountKey)));
            var accountKey = !slot.RequiredAccountKey.IsEmpty
                ? slot.RequiredAccountKey
                : character == null
                    ? new DadAccountKey(string.Empty)
                    : ResolvePlannerAccountKey(character);
            return new DadPlannerGroupSlot
            {
                SlotId = slot.SlotId,
                IsSubstitute = false,
                AllianceAssignment = slot.AllianceAssignment,
                RequiredRole = slot.RequiredRole,
                RequiredAccountKey = accountKey,
                RequiredCharacterKey = string.IsNullOrWhiteSpace(slot.CharacterKey)
                    ? new DadCharacterKey(string.Empty)
                    : new DadCharacterKey(slot.CharacterKey),
                RequiredJobId = slot.RequiredJobId,
                AdsLootMode = slot.AdsLootMode,
                LevelSeekTarget = slot.LevelSeekTarget,
                WakePolicy = DadSchedulerWakePolicy.LaunchIfOffline,
                AllowSubstitution = false,
            };
        }));
    }

    private static bool MatchesPlannerSlotAccount(DadAcquiredCharacter character, DadAccountKey accountKey)
        => (!string.IsNullOrWhiteSpace(character.AccountId)
            && string.Equals(character.AccountId, accountKey.Value, StringComparison.OrdinalIgnoreCase))
           || (!string.IsNullOrWhiteSpace(character.AccountAlias)
               && string.Equals(character.AccountAlias, accountKey.Value, StringComparison.OrdinalIgnoreCase));

    private DadPlannerGroupSummary BuildPlannerGroupSummary(DadPlannerGroup group)
    {
        var lane = PresetProviderService.GetPlannerLaneDefinition(group.ActivityMode);
        var normalizedSlots = DadPlannerSlotRules.NormalizeGroupSlots(group.Slots);
        var primarySlotCount = normalizedSlots.Count(static slot => !slot.IsSubstitute);
        var requiredAccounts = normalizedSlots
            .Select(static slot => slot.RequiredAccountKey.Value)
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        var requiredCharacters = normalizedSlots
            .Where(static slot => !slot.RequiredCharacterKey.IsEmpty)
            .Select(static slot => $"{slot.RequiredAccountKey.Value}:{slot.RequiredCharacterKey.Value}")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        return new DadPlannerGroupSummary
        {
            GroupId = group.GroupId,
            DisplayName = group.DisplayName,
            ActivityMode = group.ActivityMode,
            Lane = lane.DisplayName,
            SlotCount = primarySlotCount,
            RequiredAccountCount = requiredAccounts,
            RequiredCharacterCount = requiredCharacters,
            Summary = $"{lane.DisplayName} | {primarySlotCount} slot(s) | accounts {requiredAccounts} | characters {requiredCharacters}",
        };
    }

    private DadPresetPlannerOptions BuildPlannerOptionsForGroup(DadPlannerGroup group, DadPlannerGroupStartRequest? startRequest)
        => PresetProviderService.BuildOptionsForGroup(group, startRequest);

    private static DadPlannerGroup ClonePlannerGroup(DadPlannerGroup source)
        => new()
        {
            GroupId = source.GroupId,
            DisplayName = source.DisplayName,
            RunFamily = source.RunFamily,
            ActivityMode = source.ActivityMode,
            OperatorMode = source.OperatorMode,
            ConnectedOnly = source.ConnectedOnly,
            SameDatacenterOnly = source.SameDatacenterOnly,
            AllowStaleForPlanning = source.AllowStaleForPlanning,
            TransportOwner = source.TransportOwner,
            QueueAuthority = source.QueueAuthority,
            InviteAuthority = DadInviteAuthority.PresetLeader,
            DutyContentFinderConditionId = source.DutyContentFinderConditionId,
            DutyDisplayName = source.DutyDisplayName,
            DutyUnsynced = source.DutyUnsynced,
            DutyExpectedPartySize = source.DutyExpectedPartySize,
            RouletteTarget = source.RouletteTarget?.Clone() ?? new DadQueueTarget { Kind = DadQueueTargetKind.Roulette },
            MogtomePreset = source.MogtomePreset,
            MogtomeDutyPolicy = source.MogtomeDutyPolicy,
            GatherParty = source.GatherParty?.Clone() ?? new(),
            RefreshTrustNpcLevels = source.RefreshTrustNpcLevels,
            TrustParty = source.TrustParty?.Clone(),
            StopPolicy = source.StopPolicy.Clone(),
            LevelingMode = source.LevelingMode?.Clone() ?? new DadLevelingModeOptions(),
            SharedStopTargetIdentityToken = source.SharedStopTargetIdentityToken,
            CompletionActions = source.CompletionActions?.Clone(),
            ShoppingAssociation = source.ShoppingAssociation?.Clone(),
            ShoppingAssociations = (source.ShoppingAssociations ?? []).Select(static value => value.Clone()).ToList(),
            Slots = source.Slots.Select(static slot => new DadPlannerGroupSlot
            {
                SlotId = slot.SlotId,
                IsSubstitute = slot.IsSubstitute,
                AllianceAssignment = slot.AllianceAssignment,
                RequiredRole = slot.RequiredRole,
                RequiredAccountKey = slot.RequiredAccountKey,
                RequiredCharacterKey = slot.RequiredCharacterKey,
                RequiredJobId = slot.RequiredJobId,
                AdsLootMode = slot.AdsLootMode,
                LevelSeekTarget = slot.LevelSeekTarget,
                SkipIfDailyRouletteRewardReceived = slot.SkipIfDailyRouletteRewardReceived,
                WakePolicy = slot.WakePolicy,
                LaunchProfileId = slot.LaunchProfileId,
                CharacterLoadInstruction = slot.CharacterLoadInstruction.Clone(),
                SharedIdentity = slot.SharedIdentity?.Clone(),
                AllowSubstitution = slot.AllowSubstitution,
            }).ToList(),
            ScheduleEnabled = source.ScheduleEnabled,
            ScheduleCadenceHours = source.ScheduleCadenceHours,
            NextEligibleTimeUtc = source.NextEligibleTimeUtc,
            ScheduleRequester = source.ScheduleRequester,
            SchedulePriority = source.SchedulePriority,
            MapRunTemplate = source.MapRunTemplate,
            MapMode = source.MapMode,
            CreatedAtUtc = source.CreatedAtUtc,
            UpdatedAtUtc = source.UpdatedAtUtc,
        };

    private static void ApplyPlannerGroupDefaults(DadPlannerGroup group, DadPresetPlannerOptions options)
    {
        options.SelectedPlannerGroupId = group.GroupId;
        options.PresetName = group.DisplayName;
        options.RunFamily = group.RunFamily;
        options.ActivityMode = group.ActivityMode;
        options.OperatorMode = group.OperatorMode;
        options.ConnectedOnly = group.ConnectedOnly;
        options.SameDatacenterOnly = group.SameDatacenterOnly;
        options.AllowStaleForPlanning = group.AllowStaleForPlanning;
        options.TransportOwner = group.TransportOwner;
        options.QueueAuthority = group.QueueAuthority;
        options.InviteAuthority = DadInviteAuthority.PresetLeader;
        options.DutyContentFinderConditionId = group.DutyContentFinderConditionId;
        options.DutyDisplayName = group.DutyDisplayName;
        options.DutyUnsynced = group.DutyUnsynced;
        options.DutyExpectedPartySize = group.DutyExpectedPartySize;
        options.RouletteTarget = group.RouletteTarget?.Clone() ?? new DadQueueTarget { Kind = DadQueueTargetKind.Roulette };
        options.MogtomePreset = group.MogtomePreset;
        options.MogtomeDutyPolicy = group.MogtomeDutyPolicy;
        options.GatherParty = group.GatherParty?.Clone() ?? new();
        options.RefreshTrustNpcLevels = group.RefreshTrustNpcLevels;
        options.TrustParty = group.TrustParty?.Clone();
        options.StopPolicy = group.StopPolicy.Clone();
        options.CompletionActions = group.CompletionActions?.Clone();
        options.IncludedAccountKeys = DadPlannerSlotRules.NormalizeGroupSlots(group.Slots)
            .Select(static slot => slot.RequiredAccountKey)
            .Where(static key => !key.IsEmpty)
            .DistinctBy(static key => key.Value, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void NormalizePlannerGroupForStorage(DadPlannerGroup group)
    {
        group.InviteAuthority = DadInviteAuthority.PresetLeader;
        group.RouletteTarget ??= new DadQueueTarget { Kind = DadQueueTargetKind.Roulette };
        group.LevelingMode ??= new DadLevelingModeOptions();
        group.LevelingMode.Normalize();
        group.Slots = DadPlannerSlotRules.NormalizeGroupSlots(group.Slots);
        group.ShoppingAssociation?.Normalize();
        group.ShoppingAssociations = (group.ShoppingAssociations ?? []).Where(static value => value != null)
            .Select(static value => value.Normalize()).ToList();
    }

    private static DadAccountKey ResolvePlannerAccountKey(DadAcquiredCharacter character)
        => !string.IsNullOrWhiteSpace(character.AccountId)
            ? new DadAccountKey(character.AccountId)
            : !string.IsNullOrWhiteSpace(character.AccountAlias)
                ? new DadAccountKey(character.AccountAlias)
                : new DadAccountKey(string.Empty);

    public string ToggleKrangleOperatorNames()
    {
        var status = KrangleService.Toggle(CharacterIntelligenceService.CurrentPool);
        PrintStatus(status);
        return status;
    }

    public DadRunResult StartDemoRunFromShell()
        => StartLocalDemoRunFromShell();

    public DadRunResult StartLocalDemoRunFromShell()
        => StartDemoRunFromShell("Local demo", BuildLocalSastashaDemoRequest());

    public DadRunResult StartServerDemoRunFromShell()
        => StartDemoRunFromShell("Server demo", BuildServerSastashaDemoRequest());

    public DadRunResult StartDailyMsqDemoRunFromShell()
        => StartDemoRunFromShell("Daily Roulette demo", BuildDailyMsqDemoRequest());

    public DadRunResult StartCommendationDemoRunFromShell()
        => StartDemoRunFromShell("Commendation demo", BuildCommendationDemoRequest());

    public DadRunResult StartPlannerRunFromShell()
    {
        var cleanupBlocker = SchedulerService.HasPendingCancellationCleanup
            ? "Scheduler cancellation cleanup is still awaiting exact acknowledgement."
            : RunCoordinatorService.HasPendingCancellationCleanup
                ? "Coordinator cancellation cleanup is still awaiting exact acknowledgement."
                : string.Empty;
        if (!string.IsNullOrWhiteSpace(cleanupBlocker))
        {
            var result = DadRunResult.Rejected(null, cleanupBlocker);
            PrintStatus(result.Summary);
            return result;
        }

        var requestPreview = BuildPlannerRunRequestPreview();
        if (!requestPreview.CanStart || requestPreview.Request == null)
        {
            var result = DadRunResult.Rejected(null, requestPreview.StatusSummary);
            PrintStatus(result.Summary);
            return result;
        }

        var startResult = StartDemoRunFromShell("Planner run", requestPreview.Request);
        if (startResult.Status != DadRunStatus.Rejected)
        {
            InvalidatePlannerPreviewCache("planner run started");
        }

        return startResult;
    }

    private DadPlannerRunRequestPreview? BuildSchedulerPlannerPreview(string groupId)
    {
        var group = ResolvePlannerGroup(groupId);
        return group == null ? null : BuildPlannerGroupRunRequestPreview(group.GroupId, null);
    }

    private DadLevelingChildBuild BuildLevelingChild(DadPlannerGroup source, int iteration)
        => BuildLevelingChild(source, BuildPlannerPool(), iteration);

    internal DadLevelingCompilation BuildLevelingModeCompilation(
        DadPlannerGroup source,
        DadCharacterPool pool)
        => CompileLevelingMode(source, pool, iteration: 1);

    private DadLevelingChildBuild BuildLevelingChild(
        DadPlannerGroup source,
        DadCharacterPool pool,
        int iteration,
        DateTime? minimumTrustObservedAtUtc = null)
        => DadLevelingRuntime.BuildChild(source, pool, iteration, GetLevelingJobCatalog(),
            PresetProviderService, Configuration.CompletionActions, ApplyPlannerRuntimeTruth, minimumTrustObservedAtUtc);

    private DadLevelingCompilation CompileLevelingMode(
        DadPlannerGroup source,
        DadCharacterPool pool,
        int iteration)
        => DadLevelingRuntime.Compile(source, pool, iteration, GetLevelingJobCatalog(), PresetProviderService);

    internal IReadOnlyList<DadLevelingJobDescriptor> GetLevelingJobCatalog()
    {
        if (levelingJobCatalog != null)
            return levelingJobCatalog;

        levelingJobCatalog = DataManager.GetExcelSheet<ClassJob>()
            .Where(static row => row.RowId > 0)
            .Select(static row =>
            {
                var jobType = (int)row.JobType;
                return new DadLevelingJobDescriptor
                {
                    JobId = row.RowId,
                    Abbreviation = row.Abbreviation.ToString().Trim(),
                    Role = row.IsLimitedJob || DadRosterCharacterMerge.IsLimitedJob(row.RowId) ? DadPartyRole.Limited : jobType switch
                    {
                        1 => DadPartyRole.Tank,
                        2 or 6 => DadPartyRole.Healer,
                        3 => DadPartyRole.Melee,
                        4 => DadPartyRole.PhysicalRanged,
                        5 => DadPartyRole.Caster,
                        _ => DadPartyRole.Any,
                    },
                    IsFullCombatJob = row.CanQueueForDuty && row.JobIndex > 0 && jobType is >= 1 and <= 6,
                    IsLimitedJob = row.IsLimitedJob || DadRosterCharacterMerge.IsLimitedJob(row.RowId),
                };
            })
            .ToList();
        return levelingJobCatalog;
    }

    private static DadPlannerRunRequestPreview BuildLevelingPlannerPreview(DadLevelingChildBuild build)
        => DadLevelingRuntime.Preview(build);

    private DadRunResult StartScheduledPlannerRequest(
        DadRunRequest request,
        DadScheduleRepeatBoundary repeatBoundary)
    {
        var result = RunCoordinatorService.StartScheduledTasks(request, repeatBoundary);
        PrimeAuthorityCacheFromRun(request, result);
        if (result.Status != DadRunStatus.Rejected)
            InvalidatePlannerPreviewCache("scheduled planner started");
        return result;
    }

    private (string RequestId, DateTime RequestedAtUtc) ResolvePlannerPreviewIdentity(string signature)
    {
        if (!string.Equals(cachedPlannerPreviewSignature, signature, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(cachedPlannerPreviewRequestId))
        {
            cachedPlannerPreviewSignature = signature;
            cachedPlannerPreviewRequestId = Guid.NewGuid().ToString("N");
            cachedPlannerPreviewRequestedAtUtc = DateTime.UtcNow;
        }

        return (cachedPlannerPreviewRequestId, cachedPlannerPreviewRequestedAtUtc);
    }

    private void InvalidatePlannerPreviewIdentity()
    {
        cachedPlannerPreviewSignature = string.Empty;
        cachedPlannerPreviewRequestId = string.Empty;
        cachedPlannerPreviewRequestedAtUtc = DateTime.MinValue;
    }

    private DadPlannerRunRequestPreview ApplyPlannerRuntimeTruth(
        DadPlannerRunRequestPreview requestPreview,
        DadCharacterPool pool,
        DadPlannerGroup? selectedGroup = null)
        => DadPlannerRuntimeValidation.Apply(requestPreview, pool, selectedGroup,
            PlannerService, QueueExecutionService, PresenceService.BuildLiveSafetySnapshot,
            (request, truth) => LogCoordinatorProvenance("planner-validation", request, truth));

    private void LogCoordinatorProvenance(
        string boundary,
        DadRunRequest request,
        DadParticipantSnapshot liveTruth)
    {
        var resolved = DadFullPartyExecutionRules.TryResolveActiveCoordinatorCharacter(
            liveTruth,
            out var character,
            out var blocker);
        var diagnostic = string.Join(
            "|",
            boundary,
            liveTruth.WorkerSessionId.Value,
            liveTruth.ClientInstanceId,
            liveTruth.ManagedAccountKey.Value,
            liveTruth.ActiveCharacterKey.Value,
            liveTruth.Character.ContentId,
            liveTruth.WorldReadyStable,
            resolved,
            blocker);
        if (string.Equals(diagnostic, lastCoordinatorProvenanceDiagnostic, StringComparison.Ordinal))
            return;

        lastCoordinatorProvenanceDiagnostic = diagnostic;
        Log.Information(
            "[dad] Coordinator provenance boundary={Boundary} request={RequestId} localWorker={LocalWorkerSessionId} localClient={LocalClientInstanceId} managedAccount={ManagedAccountKey} character={CharacterKey} contentId={ContentId} source={Source} available={Available} worldReadyStable={WorldReadyStable} resolved={Resolved} blocker={Blocker}.",
            boundary,
            request.RequestId,
            liveTruth.WorkerSessionId,
            liveTruth.ClientInstanceId,
            liveTruth.ManagedAccountKey,
            liveTruth.ActiveCharacterKey.IsEmpty ? "(none)" : liveTruth.ActiveCharacterKey.Value,
            liveTruth.Character.ContentId,
            liveTruth.Character.Source,
            liveTruth.IsAvailable,
            liveTruth.WorldReadyStable,
            resolved,
            resolved ? "(none)" : blocker);
    }

    private static string BuildPlannerPreviewSignature(DadPresetPlannerOptions options, DadActivityPreset plannerPreview)
    {
        var accountKeys = string.Join(",", options.IncludedAccountKeys
            .Select(static key => key.Value.Trim())
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static value => value, StringComparer.OrdinalIgnoreCase));
        var selectedSlots = string.Join(",", plannerPreview.SelectedCharacters.Select(static slot =>
            $"{slot.SlotId}:{slot.AllianceAssignment}:{slot.RequiredRole}:{slot.AssignmentMode}:{slot.RequiredAccountKey}:{slot.CharacterKey}:{slot.ContentId}:{slot.RequiredJobId?.ToString() ?? "current"}:{slot.AllowSubstitution}:{slot.IsSubstitution}"));
        var selectedCharacters = string.Join(",", plannerPreview.SelectedCharacters
            .Where(static slot => !string.IsNullOrWhiteSpace(slot.CharacterKey))
            .Select(static slot => $"{slot.RequiredAccountKey.Value.Trim()}:{slot.CharacterKey.Trim()}:{slot.ContentId}")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static value => value, StringComparer.OrdinalIgnoreCase));

        return string.Join("|", new[]
        {
            $"family={options.RunFamily}",
            $"activity={options.ActivityMode}",
            $"group={options.SelectedPlannerGroupId.Trim()}:{plannerPreview.SelectedPlannerGroupId.Trim()}",
            $"operator={options.OperatorMode}",
            $"transport={options.TransportOwner}",
            $"queue={options.QueueAuthority}",
            $"invite={options.InviteAuthority}",
            $"connected={options.ConnectedOnly}",
            $"datacenter={options.SameDatacenterOnly}",
            $"stale={options.AllowStaleForPlanning}",
            $"accounts={accountKeys}",
            $"duty={options.DutyContentFinderConditionId}:{options.DutyDisplayName.Trim()}:{options.DutyUnsynced}:{options.DutyExpectedPartySize}",
            $"roulette={options.RouletteTarget?.SchemaVersion ?? 0}:{options.RouletteTarget?.Kind}:{options.RouletteTarget?.RouletteId ?? 0}:{options.RouletteTarget?.Key?.Trim()}:{options.RouletteTarget?.DisplayName?.Trim()}",
            $"mogtome={options.MogtomePreset.Trim()}:{options.MogtomeDutyPolicy.Trim()}",
            $"gather={DadIpcJson.Serialize(options.GatherParty)}",
            $"trustRefresh={options.RefreshTrustNpcLevels}",
            $"trustParty={DadIpcJson.Serialize(options.TrustParty)}",
            $"stop={plannerPreview.StopPolicy.Mode}:{plannerPreview.StopPolicy.AfterRuns}:{plannerPreview.StopPolicy.TargetLevel}:{plannerPreview.StopPolicy.TargetCharacterKey}:{plannerPreview.StopPolicy.SafetyCap}",
            $"completion={BuildCompletionActionSignature(options.CompletionActions)}",
            "blunderville=emote-run",
            $"leader={plannerPreview.LeaderCharacterKey}",
            $"slots={selectedSlots}",
            $"selected={selectedCharacters}",
        });
    }

    private static string BuildCompletionActionSignature(DadCompletionActions? actions)
    {
        if (actions == null)
            return "global-defaults";

        var utilities = actions.Utilities ?? new DadPostRunUtilities();
        return string.Join(":", new[]
        {
            actions.PlaySound.ToString(),
            actions.SoundEffectId.ToString(CultureInfo.InvariantCulture),
            actions.RunCommands.ToString(),
            string.Join("\n", actions.Commands ?? []),
            actions.KillMode.ToString(),
            utilities.OpenGearCoffers.ToString(),
            utilities.RegisterTripleTriadCards.ToString(),
            utilities.SellTripleTriadCards.ToString(),
            utilities.GrandCompanyHandInViaAutoRetainer.ToString(),
            utilities.GrandCompanyHandInCommand,
        });
    }

    public bool HasServerDadAuthority()
    {
        if (RunCoordinatorService.IsServerDad)
            return TransportService.IsReady && !string.IsNullOrWhiteSpace(TransportService.CurrentTransport.ListenerEndpoint);

        return TransportService.IsReady &&
               !TransportService.CurrentTransport.AuthorityWorkerSessionId.IsEmpty;
    }

    internal bool IsTasking
        => RunCoordinatorService.IsBusy || SchedulerService.HasActiveTask || standaloneCrewDisbandActive ||
           WorkerExecutionService.HasOwnedWork || WakeTakeoverService.HasOwnedWork ||
           DadCompletionActionRunner.HasPendingWork;

    public DadVisibleRunState GetVisibleRunState(bool forceAuthorityRefresh = false)
    {
        LogAuthorityTransportChanges();
        var localRun = RunCoordinatorService.GetLocalResult();
        var authorityRun = GetAuthorityRunForUi(localRun, forceAuthorityRefresh);
        var authorityView = BuildAuthorityView(localRun, authorityRun);
        var isRemoteAuthorityView = authorityView.Kind is not DadAuthorityViewKind.LocalOnly and not DadAuthorityViewKind.NoRemoteAuthority;
        var visibleRun = localRun.Status != DadRunStatus.Idle ? localRun : authorityView.PreferredRun;
        var runState = new DadVisibleRunState(localRun, authorityRun, visibleRun, isRemoteAuthorityView, authorityView);
        plannerRunRevisionTracker.Observe(BuildPlannerRunSemantic(runState));
        LogVisibleRunStateTransition(runState);
        return runState;
    }

    public DadMiniStatusSnapshot BuildMiniStatusSnapshot()
    {
        var runState = GetVisibleRunState(forceAuthorityRefresh: false);
        var schedulerQueue = SchedulerService.GetQueueSnapshot();
        var schedule = SchedulerService.GetScheduleSnapshot();
        var activityDisplay = DadActivityDisplaySelector.Select(
            runState,
            schedulerQueue.ActiveState,
            schedule.ActiveRun);
        var snapshot = DadMiniStatusSnapshotBuilder.BuildWithActivityDisplay(
            RunCoordinatorService.IsServerDad,
            runState.AuthorityView,
            TransportService.CurrentTransport,
            runState.VisibleRun,
            schedulerQueue,
            schedule,
            WorkerExecutionService.GetStatus(),
            PresenceService.BuildSnapshotCopy(),
            TransportService.LatestStopAllStatus,
            Configuration.RunHistory,
            WakeTakeoverService.GetActiveStatus(),
            activityDisplay);
        snapshot.AutoParty = BuildMiniAutoPartySnapshot();
        return snapshot;
    }

    internal DadMiniAutoPartySnapshot BuildMiniAutoPartySnapshot()
    {
        var canDisband = CanDisbandAutoPartyFormation(out var disbandBlocker);
        return DadMiniAutoPartyProjection.Build(
            Configuration.PluginEnabled,
            Configuration.AutoParty,
            AutoPartyEndpointService.Snapshot,
            AutoPartyService.GetDirectorySnapshot(),
            SchedulerService.GetCrewFormationStatus(),
            PairedDirectoryRefreshInProgress,
            PairedDirectoryRefreshCooldownRemaining,
            LastPairedDirectoryRefresh,
            canDisband,
            disbandBlocker);
    }

    public DadStopAllStatus RequestStopAll()
        => TransportService.RequestStopAll(new DadStopAllRequest
        {
            OperationId = Guid.NewGuid().ToString("N"),
            RequestedByWorkerSessionId = PresenceService.WorkerSessionId,
            RequestedAtUtc = DateTime.UtcNow,
            Reason = "Stopped from DAD mini window.",
        });

    public void CancelActiveRunFromMini()
    {
        RunCoordinatorService.CancelActiveRun();
        DutyIpcService.Cancel("Cancelled from DAD mini window.");
    }

    public bool CancelActiveScheduleFromMini()
        => SchedulerService.CancelScheduleRun("Cancelled from DAD mini window.");

    public bool CancelSchedulerJobFromMini(string jobId)
        => SchedulerService.CancelScheduledJob(jobId, "Cancelled from DAD mini window.");

    private string BuildAlliancePartyFinderConflictBlocker(
        DadAlliancePartyFinderActionContext actionContext)
    {
        var exactCrewFormation =
            DadCrewToolsRules.IsExactCrewPartyFinderContext(
                actionContext,
                SchedulerService.GetCrewFormationStatus().RunId) &&
            SchedulerService.IsActiveCrewFormationRun(
                actionContext.CrewFormationRunId);
        if (actionContext.Source == DadAlliancePartyFinderActionSource.CrewFormation &&
            !exactCrewFormation)
        {
            return "Alliance Party Finder Crew authorization does not match the exact active Crew Formation run.";
        }
        if (actionContext.Source == DadAlliancePartyFinderActionSource.Debug &&
            !Configuration.DebugUiEnabled)
            return "Alliance Party Finder is available only while /dad debug is enabled.";
        if (!Configuration.PluginEnabled)
            return "Enable DAD before creating an alliance recruitment.";
        if (!Configuration.RunAsServerDad)
            return "The alliance PF creator must be the active Dad Coordinator.";
        if (Configuration.LocalOnlyModeEnabled)
            return "Alliance PF coordination requires the authenticated DAD hub, not Local Only mode.";
        if (string.IsNullOrWhiteSpace(Configuration.TransportSharedSecret))
            return "Configure the DAD hub shared secret before alliance PF coordination.";
        if (!TransportService.IsReady)
            return "Wait for the DAD Coordinator hub to become ready.";
        if (RunCoordinatorService.IsBusy)
            return "A DAD run is already active.";
        if (!exactCrewFormation &&
            (SchedulerService.CurrentState.IsActive ||
             SchedulerService.IsCrewFormationActive))
            return "A scheduler preset is already active.";
        return string.Empty;
    }

    private DadStopAllWorkerResult RunLocalLifecycleCleanup(DadStopAllRequest request)
        => localLifecycleCleanup.RunLocalLifecycleCleanup(request);

    public static bool IsBusy(DadRunResult result)
        => result.Status is DadRunStatus.Queued or DadRunStatus.WaitingForParticipants or DadRunStatus.Running;

    public bool IsRemoteAuthorityView(DadRunResult localRun, DadRunResult authorityRun)
        => BuildAuthorityView(localRun, authorityRun).Kind is not DadAuthorityViewKind.LocalOnly and not DadAuthorityViewKind.NoRemoteAuthority;

    private DadAuthorityViewState BuildAuthorityView(DadRunResult localRun, DadRunResult authorityRun)
    {
        DateTime? lastRefreshSucceededUtc;
        lock (authorityCacheGate)
            lastRefreshSucceededUtc = lastAuthorityRefreshSucceededUtc;

        return DadAuthorityViewBuilder.Build(
            localRun,
            authorityRun,
            TransportService.CurrentTransport,
            PresenceService.WorkerSessionId,
            Configuration.LocalOnlyModeEnabled,
            lastRefreshSucceededUtc,
            DateTime.UtcNow,
            RemoteAuthorityStatusStaleThreshold);
    }

    private async Task RunAuthorityStatusPollLoopAsync(CancellationToken cancellationToken)
    {
        await Task.Yield();
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await RefreshAuthorityStatusCacheFromBackgroundAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (DadBackgroundTaskObserver.IsExpectedShutdownException(ex))
            {
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "[dad] Authority status poll failed.");
            }

            await Task.Delay(RemoteAuthorityStatusRefreshInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RefreshAuthorityStatusCacheFromBackgroundAsync(CancellationToken cancellationToken)
    {
        if (RunCoordinatorService.IsServerDad || !Configuration.PluginEnabled || Configuration.LocalOnlyModeEnabled)
            return;

        var transport = TransportService.CurrentTransport;
        var authorityEndpoint = TransportService.GetPreferredAuthorityEndpoint();
        if (!transport.AuthorityRoutable || transport.AuthorityWorkerSessionId.IsEmpty)
        {
            lock (authorityCacheGate)
            {
                authorityRefreshInFlight = false;
                lastAuthorityRefreshFailure = string.IsNullOrWhiteSpace(transport.ConnectionStatus)
                    ? "Dad Coordinator is offline; reconnecting."
                    : transport.ConnectionStatus;
            }
            return;
        }

        var now = DateTime.UtcNow;
        lock (authorityCacheGate)
        {
            if (!string.Equals(cachedAuthorityEndpoint, authorityEndpoint, StringComparison.OrdinalIgnoreCase))
            {
                cachedAuthorityRun = null;
                cachedAuthorityEndpoint = authorityEndpoint;
                nextAuthorityStatusRefreshUtc = DateTime.MinValue;
            }

            if (now < suppressRemoteAuthorityRefreshUntilUtc || now < nextAuthorityStatusRefreshUtc)
                return;

            nextAuthorityStatusRefreshUtc = now + RemoteAuthorityStatusRefreshInterval;
            authorityRefreshInFlight = true;
            lastAuthorityRefreshAttemptUtc = now;
        }

        DadRunResult? remote = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            remote = await TransportService.QueryAuthorityStatusAsync(cancellationToken).ConfigureAwait(false);
            if (remote == null)
            {
                lock (authorityCacheGate)
                    lastAuthorityRefreshFailure = "Dad Coordinator route became unavailable during status refresh.";
                LogAuthorityRefreshFailure(authorityEndpoint, transport.AuthorityWorkerSessionId);
                return;
            }

            ApplyKnownAuthorityMetadata(remote);
            lock (authorityCacheGate)
            {
                cachedAuthorityRun = remote.Clone();
                cachedAuthorityEndpoint = authorityEndpoint;
                lastAuthorityRefreshSucceededUtc = DateTime.UtcNow;
                lastAuthorityRefreshFailure = string.Empty;
            }

            LogAuthorityRefreshSuccess(remote);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            lock (authorityCacheGate)
                lastAuthorityRefreshFailure = ex.Message;
            LogAuthorityRefreshFailure(authorityEndpoint, transport.AuthorityWorkerSessionId);
        }
        finally
        {
            lock (authorityCacheGate)
                authorityRefreshInFlight = false;
        }
    }

    private DadRunResult GetAuthorityRunForUi(DadRunResult localRun, bool forceRefresh)
    {
        if (RunCoordinatorService.IsServerDad || !Configuration.PluginEnabled || Configuration.LocalOnlyModeEnabled)
        {
            ResetAuthorityCache(clearFreshness: true);
            return localRun.Clone();
        }

        var transport = TransportService.CurrentTransport;
        var authorityEndpoint = TransportService.GetPreferredAuthorityEndpoint();
        var hasRemoteAuthority = transport.AuthorityRoutable && !transport.AuthorityWorkerSessionId.IsEmpty;
        if (!hasRemoteAuthority)
        {
            ResetAuthorityCache(clearFreshness: true);
            return BuildUnavailableAuthorityResult(
                "Dad Coordinator offline; reconnecting.",
                string.IsNullOrWhiteSpace(transport.ConnectionStatus)
                    ? "No routable Dad Coordinator hub session is connected."
                    : transport.ConnectionStatus,
                authorityEndpoint,
                transport.AuthorityWorkerSessionId,
                transport.AuthorityRole);
        }

        DadRunResult? cached;
        DateTime suppressUntilUtc;
        bool refreshInFlight;
        string refreshFailure;
        lock (authorityCacheGate)
        {
            if (!string.Equals(cachedAuthorityEndpoint, authorityEndpoint, StringComparison.OrdinalIgnoreCase))
            {
                cachedAuthorityRun = null;
                cachedAuthorityEndpoint = authorityEndpoint;
                nextAuthorityStatusRefreshUtc = DateTime.MinValue;
            }

            if (forceRefresh)
                nextAuthorityStatusRefreshUtc = DateTime.MinValue;

            cached = cachedAuthorityRun?.Clone();
            suppressUntilUtc = suppressRemoteAuthorityRefreshUntilUtc;
            refreshInFlight = authorityRefreshInFlight;
            refreshFailure = lastAuthorityRefreshFailure;
        }

        if (!forceRefresh && DateTime.UtcNow < suppressUntilUtc)
        {
            return BuildUnavailableAuthorityResult(
                "Dad Coordinator status refresh deferred.",
                "Dad Coordinator status refresh deferred while endpoint changes settle.",
                authorityEndpoint,
                transport.AuthorityWorkerSessionId,
                transport.AuthorityRole);
        }

        if (cached != null)
        {
            ApplyKnownAuthorityMetadata(cached);
            return cached;
        }

        return BuildUnavailableAuthorityResult(
            refreshInFlight ? "Dad Coordinator status refresh pending." : "Dad Coordinator status refresh unavailable.",
            refreshInFlight
                ? "Dad Coordinator status refresh is in progress."
                : string.IsNullOrWhiteSpace(refreshFailure)
                    ? "Dad Coordinator status refresh has not completed yet."
                    : refreshFailure,
            authorityEndpoint,
            transport.AuthorityWorkerSessionId,
            transport.AuthorityRole);
    }

    private void ResetAuthorityCache(bool clearFreshness)
    {
        lock (authorityCacheGate)
        {
            cachedAuthorityRun = null;
            cachedAuthorityEndpoint = string.Empty;
            nextAuthorityStatusRefreshUtc = DateTime.MinValue;
            if (clearFreshness)
            {
                lastAuthorityRefreshSucceededUtc = null;
            }
        }
    }

    private DadRunResult BuildUnavailableAuthorityResult(
        string summary,
        string blockedReason,
        string authorityEndpoint,
        DadWorkerSessionId authorityWorkerSessionId,
        DadWorkerRole authorityRole)
    {
        var unavailable = DadRunResult.Idle();
        unavailable.WorkerRole = authorityRole;
        unavailable.AuthorityMode = DadAuthorityMode.ServerDad;
        unavailable.AuthorityEndpoint = authorityEndpoint;
        unavailable.AuthorityWorkerSessionId = authorityWorkerSessionId;
        unavailable.Summary = summary;
        unavailable.ActiveTaskStatus = summary;
        unavailable.BlockedReason = blockedReason;
        if (!string.IsNullOrWhiteSpace(blockedReason))
            unavailable.Warnings.Add(blockedReason);
        return unavailable;
    }

    private void ApplyKnownAuthorityMetadata(DadRunResult authorityRun)
    {
        if (string.IsNullOrWhiteSpace(authorityRun.AuthorityEndpoint))
            authorityRun.AuthorityEndpoint = TransportService.GetPreferredAuthorityEndpoint();
        if (authorityRun.AuthorityWorkerSessionId.IsEmpty)
            authorityRun.AuthorityWorkerSessionId = TransportService.CurrentTransport.AuthorityWorkerSessionId;
        if (authorityRun.WorkerRole == DadWorkerRole.None && !authorityRun.AuthorityWorkerSessionId.IsEmpty)
            authorityRun.WorkerRole = TransportService.CurrentTransport.AuthorityRole != DadWorkerRole.None
                ? TransportService.CurrentTransport.AuthorityRole
                : DadWorkerRole.ServerDad;
    }

    private DadRunResult StartDemoRunFromShell(string label, DadRunRequest request)
    {
        var result = RunCoordinatorService.StartTasks(request);
        PrimeAuthorityCacheFromRun(request, result);
        PrintStatus(BuildShellRunSummary(label, request, result));
        if (DadCoordinatorService.RequiresServerDadAuthority(request))
        {
            var authorityView = GetVisibleRunState(forceAuthorityRefresh: false).AuthorityView;
            PrintStatus($"Authority: {authorityView.TimelineText} | {authorityView.FreshnessText}");
        }

        return result;
    }

    private static DadRunRequest BuildLocalSastashaDemoRequest()
        => new()
        {
            RequestedBy = "shell",
            Orchestration = new DadOrchestrationIntent
            {
                LocalOnlyOverride = true,
                RosterIntent = new DadRosterIntent
                {
                    ExpectedPartySize = 1,
                    RequireRemoteParticipants = false,
                },
            },
            Dungeon = new DadDungeonTask
            {
                Count = 1,
                Frequency = DadRunRequestOptions.FrequencyPerArRun,
                ContentFinderConditionId = 4,
                SelectedDungeon = "Sastasha",
                ExecutionPreference = DadRunRequestOptions.TrustThenDutySupport,
            },
        };

    private static DadRunRequest BuildServerSastashaDemoRequest()
        => new()
        {
            RequestedBy = "shell",
            Orchestration = BuildServerDadPartyIntent(),
            Dungeon = new DadDungeonTask
            {
                Count = 1,
                Frequency = DadRunRequestOptions.FrequencyPerArRun,
                ContentFinderConditionId = 4,
                SelectedDungeon = "Sastasha",
                ExecutionPreference = DadRunRequestOptions.TrustThenDutySupport,
                QueueViaLanParty = true,
            },
        };

    private static DadRunRequest BuildDailyMsqDemoRequest()
        => new()
        {
            RequestedBy = "shell",
            Orchestration = BuildServerDadPartyIntent(),
            DailyMsq = new DadDailyMsqTask
            {
                LanPartyPreset = "Daily Roulette",
                QueueTarget = new DadQueueTarget
                {
                    Kind = DadQueueTargetKind.Roulette,
                    RouletteId = DadRouletteCatalogProjection.MainScenarioRouletteId,
                    Key = DadRouletteCatalogProjection.BuildCanonicalKey(DadRouletteCatalogProjection.MainScenarioRouletteId),
                    DisplayName = "Main Scenario",
                },
            },
        };

    private static DadRunRequest BuildCommendationDemoRequest()
        => new()
        {
            RequestedBy = "shell",
            Orchestration = BuildServerDadPartyIntent(),
            Commendation = new DadCommendationTask
            {
                Attempts = 1,
            },
        };

    private static DadOrchestrationIntent BuildServerDadPartyIntent()
        => new()
        {
            LocalOnlyOverride = false,
            AuthorityMode = DadAuthorityMode.ServerDad,
            TransportMode = DadTransportMode.ServerHub,
            QueueAuthority = DadQueueAuthority.Leader,
            RosterIntent = new DadRosterIntent
            {
                ExpectedPartySize = 4,
                RequireRemoteParticipants = true,
            },
        };

    public DadRunResult CancelActiveRunFromShell()
    {
        var result = RunCoordinatorService.CancelActiveRun();
        DutyIpcService.Cancel("Cancelled from DAD command or UI.");
        PrintStatus(result.Summary);
        return result;
    }

    public DadCharacterPool RefreshCharacterPoolFromShell()
    {
        var pool = CharacterIntelligenceService.RefreshLocalCharacterPool("shell");
        RosterCatalogService.RefreshCatalog(pool, new DadRosterRefreshPlan
        {
            LogDiagnostics = true,
            DiagnosticsReason = "shell character pool refresh",
        });
        PrintStatus($"dad pool refreshed. {pool.LastSummary}");
        return pool;
    }

    public DadCharacterPool SaveLocalCharacterToXadbFromShell()
    {
        var pool = CharacterIntelligenceService.SaveLocalToXadb();
        RosterCatalogService.RefreshCatalog(pool, new DadRosterRefreshPlan
        {
            LogDiagnostics = true,
            DiagnosticsReason = "shell XADB save refresh",
        });
        PrintStatus($"dad XADB save requested. {pool.XadbStatus.LastStatus}");
        return pool;
    }

    public DadCharacterPool RequestPeerSnapshotsFromShell()
    {
        var pool = CharacterIntelligenceService.RequestPeerSnapshots();
        RosterCatalogService.RefreshCatalog(
            pool,
            DadRosterRefreshPlan.ConnectedDads("shell connected roster refresh"));
        PrintStatus($"dad peer snapshot request status: {pool.PeerTransport.LastRequestStatus}");
        return pool;
    }

    public void SetPluginEnabled(bool enabled, bool printStatus = true)
    {
        var wasEnabled = Configuration.PluginEnabled;
        if (!enabled && wasEnabled)
        {
            RunLocalLifecycleCleanup(new DadStopAllRequest
            {
                OperationId = $"disable-{Guid.NewGuid():N}",
                RequestedByWorkerSessionId = PresenceService.WorkerSessionId,
                RequestedAtUtc = DateTime.UtcNow,
                Reason = "DAD disabled by operator.",
            });
        }
        Configuration.PluginEnabled = enabled;
        KranglerPrivacyLeaseService.SetDesired(IsKranglerPrivacyLeaseDesired());
        if (enabled && !wasEnabled)
            DependencyService.MarkDirty("DAD was enabled; checking required plugins.");
        Configuration.Save();
        TransportService.SetPluginEnabled(enabled);
        InvalidatePlannerPreviewCache("plugin enabled state changed");
        UpdateDtrBar();
        dependenciesWindow.Sync();

        if (printStatus)
            PrintStatus(enabled ? "dad enabled." : "dad disabled.");
    }

    public void SetConnectionRecoveryEnabled(bool enabled)
    {
        Configuration.ConnectionRecoveryEnabled = enabled;
        if (!enabled) TitleMenuReadinessService.CancelConnectionRecovery("Connection recovery switched off.");
        Configuration.Save();
    }

    private DadConnectionRecoveryIdentity? CaptureConnectionRecoveryIdentity()
    {
        if (!ClientState.IsLoggedIn || ObjectTable.LocalPlayer is not { } player || PlayerState.ContentId == 0)
            return null;
        var name = player.Name.ToString();
        var homeWorld = player.HomeWorld.Value.Name.ToString();
        var current = DataManager.GetExcelSheet<Lumina.Excel.Sheets.World>().GetRow(PlayerState.CurrentWorld.RowId);
        if (!ConfigManager.HasCharacterInAccount(new DadAccountKey(Configuration.ClientAccountId),
                new DadCharacterKey($"{name}@{homeWorld}"))) return null;
        return new(Configuration.ClientAccountId, name, homeWorld, current.Name.ToString(),
            current.DataCenter.RowId, PlayerState.ContentId);
    }

    private bool IsConnectionRecoveryLoginOwnedElsewhere()
    {
        var wake = WakeTakeoverService.GetActiveStatus();
        if (wake != null && wake.Phase is not (DadWakeTakeoverPhase.Ready or DadWakeTakeoverPhase.Cancelled or DadWakeTakeoverPhase.Blocked))
            return true;
        var ar = AutoRetainerIpcService.Inspect();
        var login = LifestreamIpcService.Inspect();
        return ar.Available && (ar.IsBusy || ar.MultiModeEnabled || ar.CharacterPostprocessOwnedByDad) ||
               login.Available && login.IsBusy;
    }

    public void SetDebugUiEnabled(bool enabled)
    {
        Configuration.DebugUiEnabled = enabled;
        if (!enabled)
            StopInviteDiagnostics("Debug mode disabled.");
        Configuration.Save();
        setupWizardWindow.OnDebugUiChanged();
        InvalidatePlannerPreviewCache("debug UI changed");
        PrintStatus(enabled
            ? "dad debug UI enabled. Verbose planner/runtime diagnostics are visible."
            : "dad debug UI disabled. Operator UI is compact.");
    }

    public void SetKranglerPrivacyLeaseEnabled(bool enabled)
    {
        Configuration.KranglerPrivacyLeaseEnabled = enabled;
        Configuration.Save();
        KranglerPrivacyLeaseService.SetDesired(IsKranglerPrivacyLeaseDesired());
    }

    private bool IsKranglerPrivacyLeaseDesired()
        => Configuration.PluginEnabled &&
           Configuration.KranglerPrivacyLeaseEnabled &&
           (RunCoordinatorService.HasActiveRegisteredIslandWork ||
            SchedulerService.HasActiveRegisteredIslandWork);

    public void ToggleDebugUi()
        => SetDebugUiEnabled(!Configuration.DebugUiEnabled);

    public void ResetWindowPositions()
    {
        mainWindow.ResetToOrigin();
        configWindow.ResetToOrigin();
        setupWizardWindow.ResetToOrigin();
        miniStatusWindow.ResetToOrigin();
        quickPanelWindow.ResetToOrigin();
        clientReconnectWindow.ResetToOrigin();
        dependenciesWindow.ResetToOrigin();
        presetBatchWizardWindow.ResetToOrigin();
        mainWindow.IsOpen = true;
        configWindow.IsOpen = true;
        setupWizardWindow.IsOpen = true;
        miniStatusWindow.IsOpen = true;
        quickPanelWindow.IsOpen = true;
        if (!Configuration.RunAsServerDad)
            clientReconnectWindow.IsOpen = true;
        PrintStatus("Reset dad window positions to 1,1.");
    }

    public void JumpWindowsToRandomVisibleLocation()
    {
        mainWindow.QueueRandomVisibleJump();
        configWindow.QueueRandomVisibleJump();
        setupWizardWindow.QueueRandomVisibleJump();
        miniStatusWindow.QueueRandomVisibleJump();
        quickPanelWindow.QueueRandomVisibleJump();
        clientReconnectWindow.QueueRandomVisibleJump();
        dependenciesWindow.QueueRandomVisibleJump();
        mainWindow.IsOpen = true;
        configWindow.IsOpen = true;
        setupWizardWindow.IsOpen = true;
        miniStatusWindow.IsOpen = true;
        quickPanelWindow.IsOpen = true;
        if (!Configuration.RunAsServerDad)
            clientReconnectWindow.IsOpen = true;
        PrintStatus("Queued random visible positions for the dad windows.");
    }

    public void OpenExternalLink(string url, string description)
    {
        PrintStatus($"{description}: {url}");
    }

    public void PrintStatusReport()
    {
        var profile = ConfigManager.GetActiveConfig();
        var runState = GetVisibleRunState(forceAuthorityRefresh: true);
        var localRun = runState.LocalRun;
        var authorityRun = runState.AuthorityRun;
        var authorityView = runState.AuthorityView;
        var characterPool = CharacterIntelligenceService.CurrentPool;
        var plannerPreview = BuildPlannerPreview();
        var dutyIpcStatus = DutyIpcService.GetStatus();
        PrintStatus(
            $"IPC {(RunCoordinatorService.IsReady ? "ready" : "not ready")} | " +
            $"This instance {DadStatusText.FormatWorkerRole(localRun.WorkerRole)} | " +
            $"Authority view {authorityView.StateText} | " +
            $"Client {authorityView.ClientPerspectiveText} | " +
            $"{authorityView.FreshnessText} | " +
            $"Local-only {(localRun.LocalOnlyEnabled ? "on" : "off")} | " +
            $"Dad duty IPC {FormatDutyIpcStatus(dutyIpcStatus)} | " +
            $"Debug UI {(Configuration.DebugUiEnabled ? "on" : "off")} | " +
            $"Profile {(profile.Enabled ? "armed" : "off")} | " +
            $"Dad starts {(profile.AllowIpcStarts ? "allowed" : "blocked")} | " +
            $"Pool {characterPool.Characters.Count} row(s) / XADB {characterPool.XadbStatus.Availability} / peers {characterPool.PeerTransport.ConnectedPeerCount}");
        PrintStatus($"Dad duty IPC probe: {FormatDutyIpcProbeStatus(dutyIpcStatus)}");
        PrintStatus($"Dad duty IPC run: {FormatDutyIpcFailureStatus(dutyIpcStatus)}");
        PrintStatus($"Dad duty IPC cleanup: {FormatDutyIpcCleanupStatus(dutyIpcStatus)}");
        PrintStatus($"Authority timeline: {FormatOperatorTextForChat(authorityView.TimelineText)}");
        PrintStatus($"Authority owner: {FormatOperatorTextForChat(authorityView.OwnershipText)}");
        PrintStatus($"Local run: {FormatRunStatusForChat(localRun)} | Payload {FormatOperatorTextForChat(FormatTaskPayload(localRun))}");
        PrintStatus($"Authority run: {FormatRunStatusForChat(authorityRun)} | Payload {FormatOperatorTextForChat(authorityView.PayloadText)}");
        PrintStatus($"Planner: {FormatOperatorTextForChat(plannerPreview.PlannerSummary)}");
        PrintStatus($"Planner request: {BuildPlannerRunRequestPreview().StatusSummary}");
    }

    private static string FormatDutyIpcStatus(DadDutyIpcStatus status)
    {
        var state = status.Registered
            ? "registered"
            : string.IsNullOrWhiteSpace(status.RegistrationState)
                ? "not registered"
                : status.RegistrationState;
        return $"{state} | {status.SessionState} | mode {status.LastMode}";
    }

    private static string FormatDutyIpcProbeStatus(DadDutyIpcStatus status)
    {
        if (!status.LastContentHasPathResult.HasValue)
            return "no ContentHasPath probe yet";

        var territory = status.LastContentHasPathTerritoryType == 0
            ? "none"
            : status.LastContentHasPathTerritoryType.ToString();
        var result = status.LastContentHasPathResult.Value ? "true" : "false";
        var selected = FormatDutyIpcDuty(status.LastContentHasPathSelectedContentFinderConditionId, status.LastContentHasPathSelectedDutyName);
        var blocker = string.IsNullOrWhiteSpace(status.LastContentHasPathBlocker)
            ? "none"
            : status.LastContentHasPathBlocker;
        return $"ContentHasPath({territory})={result} | candidates {status.LastContentHasPathCandidateCount} / compatible {status.LastContentHasPathCompatibleCandidateCount} | selected {selected} | blocker {blocker}";
    }

    private static string FormatDutyIpcFailureStatus(DadDutyIpcStatus status)
    {
        var runId = string.IsNullOrWhiteSpace(status.LastRunId) ? "none" : status.LastRunId;
        var territory = status.LastTerritoryType == 0 ? "none" : status.LastTerritoryType.ToString();
        var failure = string.IsNullOrWhiteSpace(status.LastFailure) ? "none" : status.LastFailure;
        return $"run {runId} | territory {territory} | bareMode {status.LastBareMode} | failure {failure}";
    }

    private static string FormatDutyIpcCleanupStatus(DadDutyIpcStatus status)
    {
        var cleanupUtc = status.LastCleanupUtc?.ToString("O") ?? "never";
        var failedCommands = status.LastCleanupFailedCommands.Count == 0
            ? "none"
            : string.Join(", ", status.LastCleanupFailedCommands);
        return $"{status.LastCleanupResult} | at {cleanupUtc} | failed {failedCommands}";
    }

    private static string FormatDutyIpcDuty(uint contentFinderConditionId, string dutyName)
    {
        if (contentFinderConditionId == 0)
            return "none";

        return string.IsNullOrWhiteSpace(dutyName)
            ? $"#{contentFinderConditionId}"
            : $"#{contentFinderConditionId} {dutyName}";
    }

    private string FormatRunStatusForChat(DadRunResult run)
    {
        var requestId = string.IsNullOrWhiteSpace(run.RequestId) ? "(none)" : run.RequestId;
        var taskName = string.IsNullOrWhiteSpace(run.ActiveTaskName)
            ? "(none)"
            : $"{run.ActiveTaskIndex}/{run.TotalTaskCount} {run.ActiveTaskName}";
        var taskDetail = string.IsNullOrWhiteSpace(run.ActiveTaskStatus) ? run.Summary : run.ActiveTaskStatus;
        var blocker = string.IsNullOrWhiteSpace(run.BlockedReason)
            ? string.Empty
            : $" | {(DadOperatorPhaseText.HasBlockingFailure(run) ? "Blocked" : "Note")} {run.BlockedReason}";
        var operatorPhase = DadOperatorPhaseText.GetPhaseLabel(run);
        var phasePrefix = string.IsNullOrWhiteSpace(operatorPhase)
            ? string.Empty
            : $"DAD: {operatorPhase} | ";
        return FormatOperatorTextForChat($"{phasePrefix}{run.Status} / {run.Phase} / {run.ModuleId} | {taskDetail} | Task {taskName}{blocker} | Request {requestId}");
    }

    private static string FormatTaskPayload(DadRunResult run)
        => run.Request?.DescribeRequestedWork() ?? "No active dad task payload.";

    private string FormatOperatorTextForChat(string value)
        => KrangleService.FormatOperatorText(value, CharacterIntelligenceService.CurrentPool);

    private string BuildShellRunSummary(string label, DadRunRequest request, DadRunResult result)
    {
        var operatorPhase = DadOperatorPhaseText.GetPhaseLabel(result);
        var phaseText = string.IsNullOrWhiteSpace(operatorPhase)
            ? $"{result.Status}/{result.Phase}/{result.ModuleId}"
            : $"DAD: {operatorPhase} | {result.Status}/{result.Phase}/{result.ModuleId}";
        return $"{label}: {BuildShellRoutingText(request, result)} | Payload {request.DescribeRequestedWork()} | Result {phaseText} | {result.Summary}";
    }

    private static string BuildShellRoutingText(DadRunRequest request, DadRunResult result)
    {
        var routedToServerDad = DadCoordinatorService.RequiresServerDadAuthority(request);
        if (!routedToServerDad)
        {
            return result.Status == DadRunStatus.Rejected
                ? "local request rejected"
                : "local request accepted";
        }

        return result.Status == DadRunStatus.Rejected
            ? "forwarded to Dad Coordinator, rejected"
            : "forwarded to Dad Coordinator, accepted";
    }

    private void PrimeAuthorityCacheFromRun(DadRunRequest request, DadRunResult result)
    {
        if (!DadCoordinatorService.RequiresServerDadAuthority(request) || Configuration.LocalOnlyModeEnabled)
            return;

        ApplyKnownAuthorityMetadata(result);
        if (string.IsNullOrWhiteSpace(result.AuthorityEndpoint) && result.AuthorityWorkerSessionId.IsEmpty)
            return;

        lock (authorityCacheGate)
        {
            cachedAuthorityRun = result.Clone();
            cachedAuthorityEndpoint = result.AuthorityEndpoint;
            nextAuthorityStatusRefreshUtc = DateTime.UtcNow + RemoteAuthorityStatusRefreshInterval;
            lastAuthorityRefreshSucceededUtc = DateTime.UtcNow;
        }
    }

    private bool TryAppearanceCommand(string args)
    {
        if (!ApplyAppearanceCommand(Configuration, args)) return false;
        Configuration.Save();
        return true;
    }

    internal static bool ApplyAppearanceCommand(Configuration configuration, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "lock": configuration.UiWindowsLocked = true; return true;
            case "unlock": configuration.UiWindowsLocked = false; return true;
            case "style":
            case "styling": configuration.UiStylingEnabled = !configuration.UiStylingEnabled; return true;
            case "style on":
            case "styling on": configuration.UiStylingEnabled = true; return true;
            case "style off":
            case "styling off": configuration.UiStylingEnabled = false; return true;
            default: return false;
        }
    }

    private void OnCommand(string command, string arguments)
    {
        if (TryAppearanceCommand(arguments)) return;
        var trimmed = arguments.Trim();
        if (trimmed.Equals("dtron", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("dtroff", StringComparison.OrdinalIgnoreCase))
        {
            Configuration.DtrBarEnabled = trimmed.Equals("dtron", StringComparison.OrdinalIgnoreCase);
            Configuration.Save();
            UpdateDtrBar();
            return;
        }

        if (trimmed.Equals("config", StringComparison.OrdinalIgnoreCase))
        {
            ToggleConfigUi();
            return;
        }

        if (trimmed.Equals("mini", StringComparison.OrdinalIgnoreCase))
        {
            ToggleMiniStatusUi();
            return;
        }

        if (trimmed.Equals("quick", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("qp", StringComparison.OrdinalIgnoreCase))
        {
            ToggleQuickPanelUi();
            return;
        }

        if (trimmed.Equals("batch", StringComparison.OrdinalIgnoreCase))
        {
            TogglePresetBatchWizardUi();
            return;
        }

        if (trimmed.Equals("fleet", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("matrix", StringComparison.OrdinalIgnoreCase))
        {
            ToggleAutoPartyFleetMatrixUi();
            return;
        }

        if (trimmed.Equals("autoparty", StringComparison.OrdinalIgnoreCase))
        {
            ToggleAutoPartyUi();
            return;
        }

        if (trimmed.Equals("shopping", StringComparison.OrdinalIgnoreCase))
        {
            OpenShoppingWizard();
            return;
        }
        if (trimmed.Equals("wizard", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("setup", StringComparison.OrdinalIgnoreCase))
        {
            OpenSetupWizard();
            return;
        }

        if (trimmed.Equals("on", StringComparison.OrdinalIgnoreCase))
        {
            SetPluginEnabled(true);
            return;
        }

        if (trimmed.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            SetPluginEnabled(false);
            return;
        }

        if (trimmed.Equals("debug", StringComparison.OrdinalIgnoreCase))
        {
            ToggleDebugUi();
            return;
        }

        if (trimmed.Equals("debug on", StringComparison.OrdinalIgnoreCase))
        {
            SetDebugUiEnabled(true);
            return;
        }

        if (trimmed.Equals("debug off", StringComparison.OrdinalIgnoreCase))
        {
            SetDebugUiEnabled(false);
            return;
        }

        // Feature batch A: gate for advanced/legacy options.
        if (trimmed.Equals("advanced", StringComparison.OrdinalIgnoreCase))
        {
            Configuration.AdvancedModeEnabled = !Configuration.AdvancedModeEnabled;
            Configuration.Save();
            PrintStatus($"Dad advanced mode {(Configuration.AdvancedModeEnabled ? "enabled - advanced options visible" : "disabled - advanced options hidden")}.");
            return;
        }

        if (trimmed.Equals("advanced on", StringComparison.OrdinalIgnoreCase))
        {
            Configuration.AdvancedModeEnabled = true;
            Configuration.Save();
            PrintStatus("Dad advanced mode enabled - advanced options visible.");
            return;
        }

        if (trimmed.Equals("advanced off", StringComparison.OrdinalIgnoreCase))
        {
            Configuration.AdvancedModeEnabled = false;
            Configuration.Save();
            PrintStatus("Dad advanced mode disabled - advanced options hidden.");
            return;
        }

        // Feature batch A: anonymized diagnostic dump for GitHub issues.
        if (trimmed.Equals("report", StringComparison.OrdinalIgnoreCase))
        {
            GenerateIssueReport();
            return;
        }

        if (trimmed.Equals("ws", StringComparison.OrdinalIgnoreCase))
        {
            ResetWindowPositions();
            return;
        }

        if (trimmed.Equals("j", StringComparison.OrdinalIgnoreCase))
        {
            JumpWindowsToRandomVisibleLocation();
            return;
        }

        if (trimmed.Equals("status", StringComparison.OrdinalIgnoreCase))
        {
            PrintStatusReport();
            return;
        }

        if (trimmed.Equals("krangle", StringComparison.OrdinalIgnoreCase))
        {
            ToggleKrangleOperatorNames();
            return;
        }

        if (trimmed.Equals("refresh", StringComparison.OrdinalIgnoreCase))
        {
            RefreshCharacterPoolFromShell();
            return;
        }

        if (trimmed.Equals("save", StringComparison.OrdinalIgnoreCase))
        {
            SaveLocalCharacterToXadbFromShell();
            return;
        }

        if (trimmed.Equals("peers", StringComparison.OrdinalIgnoreCase))
        {
            RequestPeerSnapshotsFromShell();
            return;
        }

        if (trimmed.Equals("run", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("run local", StringComparison.OrdinalIgnoreCase))
        {
            StartLocalDemoRunFromShell();
            return;
        }

        if (trimmed.Equals("run coordinator", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("run server", StringComparison.OrdinalIgnoreCase))
        {
            StartServerDemoRunFromShell();
            return;
        }

        if (trimmed.Equals("run roulette", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("run msq", StringComparison.OrdinalIgnoreCase))
        {
            StartDailyMsqDemoRunFromShell();
            return;
        }

        if (trimmed.Equals("run commend", StringComparison.OrdinalIgnoreCase))
        {
            StartCommendationDemoRunFromShell();
            return;
        }

        if (trimmed.Equals("run planner", StringComparison.OrdinalIgnoreCase))
        {
            StartPlannerRunFromShell();
            return;
        }

        if (trimmed.Equals("test planner-groups", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("test groups", StringComparison.OrdinalIgnoreCase))
        {
            RunPlannerGroupIpcDiagnosticsFromShell();
            return;
        }

        if (trimmed.Equals("test invites", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("test invites ", StringComparison.OrdinalIgnoreCase))
        {
            RunInviteDiagnosticsCommand(trimmed["test invites".Length..]);
            return;
        }

        if (trimmed.Equals("test profiles", StringComparison.OrdinalIgnoreCase))
        {
            RunProfileDiagnosticsFromShell();
            return;
        }

        if (trimmed.Equals("test launch-profiles", StringComparison.OrdinalIgnoreCase))
        {
            if (!DadDebugUiRules.CanRunLaunchProfileDiagnostics(Configuration.DebugUiEnabled))
                PrintStatus("Launch-profile diagnostics are hidden. Enable them with /dad debug, then run /dad test launch-profiles again.");
            else
                RunLaunchProfileDiagnosticsFromShell();
            return;
        }

        if (trimmed.Equals("test workers", StringComparison.OrdinalIgnoreCase))
        {
            RunWorkerDiagnosticsFromShell();
            return;
        }

        if (trimmed.StartsWith("test duty-ipc", StringComparison.OrdinalIgnoreCase))
        {
            RunDutyIpcDiagnosticsFromShell(trimmed["test duty-ipc".Length..].Trim());
            return;
        }

        if (trimmed.Equals("cancel", StringComparison.OrdinalIgnoreCase))
        {
            CancelActiveRunFromShell();
            return;
        }

        ToggleMainUi();
    }

    private void RunProfileDiagnosticsFromShell()
    {
        var catalogs = ProfileDirectoryService.GetCatalogs();
        var accounts = catalogs.Sum(static catalog => catalog.Accounts.Count);
        var characters = catalogs.Sum(static catalog => catalog.Accounts.Sum(static account => account.Characters.Count));
        var offline = catalogs.Count(static catalog => !catalog.OwnerOnline);
        PrintStatus($"Profiles: {catalogs.Count} owner catalog(s), {accounts} account(s), {characters} character profile(s), {offline} offline/read-only catalog(s).");
        foreach (var catalog in catalogs)
        {
            PrintStatus($"Profiles owner {catalog.OwnerClientInstanceId}/{catalog.OwnerWorkerSessionId}: online={catalog.OwnerOnline}, readOnly={catalog.ReadOnly}, accounts={catalog.Accounts.Count}, generated={catalog.GeneratedAtUtc:O}.");
        }
    }

    private void RunLaunchProfileDiagnosticsFromShell()
    {
        var profiles = SchedulerService.GetLaunchProfiles();
        PrintStatus($"Launch profiles: {profiles.Count} candidate(s).");
        foreach (var profile in profiles)
        {
            var pathState = File.Exists(profile.BatchPath) ? "exists" : "missing";
            var allowed = false;
            try
            {
                allowed = Path.GetExtension(profile.BatchPath).Equals(".bat", StringComparison.OrdinalIgnoreCase) &&
                          Path.GetFullPath(profile.BatchPath).StartsWith(
                              Path.GetFullPath(Configuration.ClientBootDirectory) + Path.DirectorySeparatorChar,
                              StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                allowed = false;
            }
            PrintStatus($"Launch {profile.DisplayName} rev {profile.Revision}: account={profile.AccountKey}, enabled={profile.Enabled}, auto={profile.AllowAutoStart}, dry={profile.DryRun}, path={pathState}/{(allowed ? "allowed" : "blocked")}, expected={profile.ExpectedCharacterKeys.Count}.");
        }
    }

    private void RunWorkerDiagnosticsFromShell()
    {
        var status = WorkerExecutionService.GetStatus();
        var transport = TransportService.CurrentTransport;
        var authProtocol = string.IsNullOrWhiteSpace(transport.LastAuthOrProtocolError) ? "(none)" : transport.LastAuthOrProtocolError;
        var publishEpoch = string.IsNullOrWhiteSpace(transport.HubRosterPublishEpochId) ? "(none)" : transport.HubRosterPublishEpochId;
        PrintStatus($"Worker local {status.WorkerSessionId}: run={status.RunId}, role={status.Role}, state={status.State}, terminal={status.IsTerminal}, summary={status.Summary}");
        PrintStatus($"Worker peers: {transport.KnownParticipants.Count} discovered, authority={transport.AuthorityWorkerSessionId}, endpoint={transport.AuthorityEndpoint}.");
        PrintStatus($"LAN transport: configured={transport.ConfiguredEndpoint}, advertised={transport.AdvertisedEndpoint}, secretRequired={transport.SharedSecretRequired}, secretConfigured={transport.SharedSecretConfigured}, authProtocol={authProtocol}, publish={publishEpoch}/{transport.HubRosterPublishGeneration}, published={transport.PublishedParticipantCount}, known={transport.KnownParticipantCount}.");
        foreach (var participant in transport.KnownParticipants)
            PrintStatus($"Worker peer {participant.WorkerSessionId}: {participant.ActiveCharacterKey}, state={participant.State}, heartbeat={participant.LastHeartbeatUtc:O}, route=Dad Coordinator hub.");
    }

    private void RunDutyIpcDiagnosticsFromShell(string arguments)
    {
        var tokens = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        DadDutyIpcDiagnostic diagnostic;
        if (tokens.Length == 0 || tokens[0].Equals("current", StringComparison.OrdinalIgnoreCase))
        {
            diagnostic = DutyIpcService.DiagnoseCurrentTerritory();
        }
        else if (tokens.Length == 2 &&
                 tokens[0].Equals("territory", StringComparison.OrdinalIgnoreCase) &&
                 uint.TryParse(tokens[1], out var territoryType))
        {
            diagnostic = DutyIpcService.DiagnoseTerritory(territoryType);
        }
        else if (tokens.Length == 2 &&
                 tokens[0].Equals("cfc", StringComparison.OrdinalIgnoreCase) &&
                 uint.TryParse(tokens[1], out var contentFinderConditionId))
        {
            diagnostic = DutyIpcService.DiagnoseContentFinderCondition(contentFinderConditionId);
        }
        else
        {
            PrintStatus("Dad duty IPC diagnostics usage: /dad test duty-ipc current | territory <id> | cfc <id>");
            return;
        }

        PrintStatus($"Dad duty IPC diag state: {FormatDutyIpcDiagnosticState(diagnostic)}");
        PrintStatus($"Dad duty IPC diag probe: {FormatDutyIpcDiagnosticProbe(diagnostic)}");
        PrintStatus($"Dad duty IPC diag route: {FormatDutyIpcDiagnosticRoute(diagnostic)}");
        if (!string.IsNullOrWhiteSpace(diagnostic.Blocker))
            PrintStatus($"Dad duty IPC diag blocker: {diagnostic.Blocker}");
    }

    private static string FormatDutyIpcDiagnosticState(DadDutyIpcDiagnostic diagnostic)
    {
        var ipc = diagnostic.Registered
            ? "ipc registered"
            : $"ipc {FormatDutyIpcDiagnosticText(diagnostic.RegistrationState, "not registered")}";
        return $"{diagnostic.Query} | {ipc} | mode {diagnostic.Mode}";
    }

    private static string FormatDutyIpcDiagnosticProbe(DadDutyIpcDiagnostic diagnostic)
    {
        var result = diagnostic.ContentHasPathResult ? "true" : "false";
        var selected = FormatDutyIpcDuty(diagnostic.ContentHasPathSelectedContentFinderConditionId, diagnostic.ContentHasPathSelectedDutyName);
        var blocker = FormatDutyIpcDiagnosticText(diagnostic.ContentHasPathBlocker, "none");
        var requested = diagnostic.RequestedContentFinderConditionId == 0
            ? string.Empty
            : $" | requested {FormatDutyIpcDuty(diagnostic.RequestedContentFinderConditionId, diagnostic.RequestedDutyName)} route {FormatDutyIpcRouteMatch(diagnostic)}";
        return $"territory {diagnostic.TerritoryType} | ContentHasPath={result} | candidates {diagnostic.CandidateCount} / compatible {diagnostic.CompatibleCandidateCount} | selected {selected} | blocker {blocker}{requested}";
    }

    private static string FormatDutyIpcDiagnosticRoute(DadDutyIpcDiagnostic diagnostic)
    {
        var availability = diagnostic.RouteAvailable ? "available" : "blocked";
        var selected = FormatDutyIpcDuty(diagnostic.RouteContentFinderConditionId, diagnostic.RouteDutyName);
        var blocker = FormatDutyIpcDiagnosticText(diagnostic.RouteBlocker, "none");
        return $"{diagnostic.Route} | {availability} | selected {selected} | blocker {blocker}";
    }

    private static string FormatDutyIpcRouteMatch(DadDutyIpcDiagnostic diagnostic)
    {
        if (!diagnostic.RequestedDutyRouteMatch.HasValue)
            return "unknown";

        if (diagnostic.RequestedDutyRouteMatch.Value)
            return "match";

        return $"blocked ({FormatDutyIpcDiagnosticText(diagnostic.RequestedDutyBlocker, "no matching route")})";
    }

    private static string FormatDutyIpcDiagnosticText(string value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value;

    private void RunPlannerGroupIpcDiagnosticsFromShell()
    {
        var checks = new List<(string Name, string Status, string Detail)>();

        checks.Add(CheckBlockedPlannerGroupPreview(
            "missing group preview",
            GetPlannerGroupPreviewJson(string.Empty),
            "required"));
        checks.Add(CheckBlockedPlannerGroupPreview(
            "unknown group preview",
            GetPlannerGroupPreviewJson("__dad_missing_planner_group__"),
            "not found"));

        var groups = PlannerGroups.ToList();
        var selectedGroup = GetSelectedPlannerGroup() ?? groups.FirstOrDefault();
        if (selectedGroup == null)
        {
            checks.Add(("valid group preview", "SKIP", "No saved planner groups."));
            checks.Add(("dry-run DTO start", "SKIP", "No saved planner groups."));
        }
        else
        {
            checks.Add(CheckReadablePlannerGroupPreview(
                $"valid group preview ({selectedGroup.DisplayName})",
                GetPlannerGroupPreviewJson(selectedGroup.GroupId),
                selectedGroup.GroupId));
            checks.Add(CheckPlannerGroupDryRun(
                $"dry-run DTO start ({selectedGroup.DisplayName})",
                StartPlannerGroupFromJson(DadIpcJson.Serialize(new DadPlannerGroupStartRequest
                {
                    GroupId = selectedGroup.GroupId,
                    DryRun = true,
                    RequestedBy = "dad-self-test",
                }))));
        }

        var duplicateName = groups
            .Select(static group => group.DisplayName.Trim())
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .GroupBy(static name => name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(static group => group.Count() > 1)
            ?.Key;
        checks.Add(string.IsNullOrWhiteSpace(duplicateName)
            ? ("ambiguous name preview", "SKIP", "No duplicate planner group display names.")
            : CheckBlockedPlannerGroupPreview(
                $"ambiguous name preview ({duplicateName})",
                GetPlannerGroupPreviewJson(duplicateName),
                "matches"));

        foreach (var check in checks)
            PrintStatus($"Planner group IPC diag {check.Status}: {check.Name} - {check.Detail}");

        var failedCount = checks.Count(static check => check.Status == "FAIL");
        var skippedCount = checks.Count(static check => check.Status == "SKIP");
        var passedCount = checks.Count(static check => check.Status == "PASS");
        PrintStatus($"Planner group IPC diagnostics done: {passedCount} pass, {failedCount} fail, {skippedCount} skip.");
    }

    private static (string Name, string Status, string Detail) CheckBlockedPlannerGroupPreview(
        string name,
        string previewJson,
        string expectedText)
    {
        var preview = DadIpcJson.Deserialize<DadPlannerRunRequestPreview>(previewJson);
        if (preview == null)
            return (name, "FAIL", "Preview JSON was unreadable.");

        var reasonText = string.Join(" | ", new[]
            {
                preview.StatusSummary,
                preview.BlockedReason,
                preview.ContractPreview.Startability,
            }
            .Concat(preview.ContractPreview.Blockers)
            .Concat(preview.ModuleBlockers.Select(static blocker => blocker.Summary))
            .Where(static value => !string.IsNullOrWhiteSpace(value)));
        var blocked = !preview.CanStart &&
                      !preview.ContractPreview.CanStart &&
                      string.Equals(preview.ContractPreview.Startability, "Blocked", StringComparison.OrdinalIgnoreCase);
        var hasContract = !string.IsNullOrWhiteSpace(preview.ContractPreviewJson) &&
                          preview.ContractPreview.Blockers.Count > 0;
        var hasExpectedReason = reasonText.Contains(expectedText, StringComparison.OrdinalIgnoreCase);
        if (blocked && hasContract && hasExpectedReason)
            return (name, "PASS", preview.StatusSummary);

        return (name, "FAIL", $"Expected blocked contract containing '{expectedText}', got '{reasonText}'.");
    }

    private static (string Name, string Status, string Detail) CheckReadablePlannerGroupPreview(
        string name,
        string previewJson,
        string expectedGroupId)
    {
        var preview = DadIpcJson.Deserialize<DadPlannerRunRequestPreview>(previewJson);
        if (preview == null)
            return (name, "FAIL", "Preview JSON was unreadable.");

        if (string.Equals(preview.PlannerPreview.SelectedPlannerGroupId, expectedGroupId, StringComparison.OrdinalIgnoreCase) &&
            preview.PlannerPreview.UsingPlannerGroup &&
            !string.IsNullOrWhiteSpace(preview.ContractPreviewJson))
        {
            return (name, "PASS", preview.StatusSummary);
        }

        return (name, "FAIL", "Preview did not echo selected group id or contract JSON.");
    }

    private static (string Name, string Status, string Detail) CheckPlannerGroupDryRun(
        string name,
        string resultJson)
    {
        var result = DadIpcJson.Deserialize<DadRunResult>(resultJson);
        if (result == null)
            return (name, "FAIL", "Result JSON was unreadable.");

        if (result.Status is DadRunStatus.Idle or DadRunStatus.Rejected &&
            string.Equals(result.RequestedBy, "dad-self-test", StringComparison.OrdinalIgnoreCase))
        {
            return (name, "PASS", $"{result.Status}: {result.Summary}");
        }

        return (name, "FAIL", $"Expected idle/rejected dry-run result, got {result.Status}: {result.Summary}");
    }

    private void SetupDtrBar()
    {
        dtrEntry = DtrBar.Get(PluginInfo.DisplayName);
        dtrEntry.OnClick = _ => SetPluginEnabled(!Configuration.PluginEnabled, printStatus: false);
    }

    private void OpenSetupWizardOnce()
    {
        if (Configuration.SetupWizardLoaded)
            return;

        setupWizardWindow.OpenLanding();
        Configuration.SetupWizardLoaded = true;
        Configuration.Save();
    }

    public void UpdateDtrBar()
    {
        if (dtrEntry == null)
            return;

        dtrEntry.Shown = Configuration.DtrBarEnabled;
        if (!Configuration.DtrBarEnabled)
            return;

        var runState = GetVisibleRunState();
        var glyph = Configuration.PluginEnabled ? Configuration.DtrIconEnabled : Configuration.DtrIconDisabled;
        var stateText = GetDtrStateText(runState);

        var textOnly = $"DAD: {stateText}";
        var iconAndText = $"{glyph} DAD: {stateText}";

        dtrEntry.Text = Configuration.DtrBarMode switch
        {
            1 => new SeString(new TextPayload(iconAndText)),
            2 => new SeString(new TextPayload(glyph)),
            _ => new SeString(new TextPayload(textOnly)),
        };

        dtrEntry.Tooltip = new SeString(new TextPayload($"{PluginInfo.DisplayName} {stateText}: {runState.AuthorityView.TimelineText} {runState.AuthorityView.FreshnessText} Click to toggle."));
    }

    private string GetDtrStateText(DadVisibleRunState runState)
    {
        if (!Configuration.PluginEnabled)
            return "Off";

        return runState.AuthorityView.DtrText;
    }

    private void LogAuthorityTransportChanges()
    {
        var transport = TransportService.CurrentTransport;
        var worker = transport.AuthorityWorkerSessionId.IsEmpty ? "(none)" : transport.AuthorityWorkerSessionId.ToString();
        var discoveredEndpoint = string.IsNullOrWhiteSpace(transport.AuthorityEndpoint) ? "(none)" : transport.AuthorityEndpoint;
        var preferredEndpoint = string.IsNullOrWhiteSpace(TransportService.GetPreferredAuthorityEndpoint()) ? "(none)" : TransportService.GetPreferredAuthorityEndpoint();
        var key = $"{worker}|{discoveredEndpoint}|{preferredEndpoint}|{transport.AuthorityRole}";
        if (string.Equals(lastLoggedAuthorityEndpointKey, key, StringComparison.OrdinalIgnoreCase))
            return;

        lastLoggedAuthorityEndpointKey = key;
        Log.Information("[dad] Authority transport changed: {Worker} discovered @ {DiscoveredEndpoint} | target {PreferredEndpoint} ({Role})",
            worker,
            discoveredEndpoint,
            preferredEndpoint,
            DadStatusText.FormatWorkerRole(transport.AuthorityRole));
    }

    private void LogAuthorityRefreshSuccess(DadRunResult authorityRun)
    {
        var key = $"ok|{authorityRun.RequestId}|{authorityRun.Status}|{authorityRun.Phase}|{authorityRun.ModuleId}|{authorityRun.AuthorityWorkerSessionId}|{authorityRun.AuthorityEndpoint}";
        if (string.Equals(lastLoggedAuthorityRefreshKey, key, StringComparison.OrdinalIgnoreCase))
            return;

        lastLoggedAuthorityRefreshKey = key;
        Log.Information("[dad] Remote status refresh succeeded: {Status}/{Phase}/{Module} request {RequestId} via {Worker} @ {Endpoint}",
            authorityRun.Status,
            authorityRun.Phase,
            authorityRun.ModuleId,
            string.IsNullOrWhiteSpace(authorityRun.RequestId) ? "(none)" : authorityRun.RequestId,
            authorityRun.AuthorityWorkerSessionId.IsEmpty ? "(none)" : authorityRun.AuthorityWorkerSessionId.ToString(),
            string.IsNullOrWhiteSpace(authorityRun.AuthorityEndpoint) ? "(none)" : authorityRun.AuthorityEndpoint);
    }

    private void LogAuthorityRefreshFailure(string authorityEndpoint, DadWorkerSessionId authorityWorkerSessionId)
    {
        var key = $"fail|{authorityWorkerSessionId}|{authorityEndpoint}";
        if (string.Equals(lastLoggedAuthorityRefreshKey, key, StringComparison.OrdinalIgnoreCase))
            return;

        lastLoggedAuthorityRefreshKey = key;
        Log.Warning("[dad] Remote status refresh failed for {Worker} @ {Endpoint}; cached authority snapshot will be marked stale until refresh succeeds.",
            authorityWorkerSessionId.IsEmpty ? "(none)" : authorityWorkerSessionId.ToString(),
            string.IsNullOrWhiteSpace(authorityEndpoint) ? "(none)" : authorityEndpoint);
    }

    private void LogVisibleRunStateTransition(DadVisibleRunState runState)
    {
        var trackedRequest = runState.AuthorityRun.Request?.RequestedBy == "shell"
            ? runState.AuthorityRun
            : runState.LocalRun.Request?.RequestedBy == "shell"
                ? runState.LocalRun
                : null;
        if (trackedRequest == null)
            return;

        var key = $"{trackedRequest.RequestId}|{runState.AuthorityView.Kind}|{trackedRequest.Status}|{trackedRequest.Phase}|{trackedRequest.ModuleId}|{runState.AuthorityView.PayloadText}";
        if (string.Equals(lastLoggedAuthorityViewKey, key, StringComparison.OrdinalIgnoreCase))
            return;

        lastLoggedAuthorityViewKey = key;
        Log.Information("[dad] Visible run state -> {Kind}: {Timeline} | Freshness {Freshness}",
            runState.AuthorityView.Kind,
            runState.AuthorityView.TimelineText,
            runState.AuthorityView.FreshnessText);
    }

    // Feature batch A: write an anonymized diagnostic dump for GitHub issues (/dad report).
    public void GenerateIssueReport()
    {
        try
        {
            LastIssueReportStatus = "Generating anonymized Dad issue report...";
            var pool = CharacterIntelligenceService.CurrentPool;
            var version = GetType().Assembly.GetName().Version?.ToString() ?? "unknown";
            var lines = new List<string>
            {
                $"# Dad issue report ({DateTime.UtcNow:u})",
                $"{PluginInfo.DisplayName} v{version} — character names / account ids anonymized (numpty0 / acct0 / ...).",
                $"Diagnostic build: {LocalNpcProjectionBuildMarker}; loadedAtUtc={pluginLoadedAtUtc:O}; pid={Environment.ProcessId}.",
                string.Empty,
                "## Config",
                $"- PluginEnabled={Configuration.PluginEnabled} ServerDad={Configuration.RunAsServerDad} LocalOnly={Configuration.LocalOnlyModeEnabled} Advanced={Configuration.AdvancedModeEnabled} PartyValidationOverride={Configuration.PartyValidationOverrideEnabled} AllowRemoteCmd={Configuration.AllowRemoteCommandExecution}",
                $"- CombatRotationMode={Configuration.CombatRotationMode} DtrBarEnabled={Configuration.DtrBarEnabled}",
                $"- Transport role={(Configuration.RunAsServerDad ? "server" : "client")} listen={Configuration.ServerListenHost}:{Configuration.ServerListenPort} server={Configuration.ServerDadHost}:{Configuration.ServerDadPort} protocol={DadHubProtocol.CurrentVersion} sharedSecretConfigured={!string.IsNullOrWhiteSpace(Configuration.TransportSharedSecret)}",
                $"- RunHistory={Configuration.RunHistory?.Count ?? 0} PlannerGroups={Configuration.PlannerGroups?.Count ?? 0}" +
                (Configuration.DebugUiEnabled ? $" LaunchProfiles={Configuration.LaunchProfiles?.Count ?? 0}" : string.Empty),
                string.Empty,
                "## Transport",
                "```json",
                DadIpcJson.Serialize(TransportService.CurrentTransport),
                "```",
                "## Current run",
                "```json",
                DadIpcJson.Serialize(RunCoordinatorService.GetLocalResult()),
                "```",
                "## Character pool",
                "```json",
                DadIpcJson.Serialize(pool),
                "```",
            };

            lines.Add("## Invite comparison and local receiver timeline (bounded; UTC)");
            lines.Add("Native return does not prove delivery or membership. Recipient numbers follow the selected test order; normal sends retain slot labels. Receiver names/Content IDs are not recorded.");
            lines.Add("```text");
            lines.Add(PartyInviteGateway.Diagnostics.Report());
            lines.Add("```");
            var anonymized = DadIssueReport.Anonymize(string.Join("\n", lines), DadIssueReport.BuildAnonymizationMap(pool, Configuration, PresenceService));
            var path = Path.Combine(PluginInterface.ConfigDirectory.FullName, $"dad-issue-report-{DateTime.UtcNow:yyyyMMdd-HHmmss}.md");
            File.WriteAllText(path, anonymized);
            LastIssueReportPath = path;
            LastIssueReportUtc = DateTime.UtcNow;
            LastIssueReportStatus = $"Dad issue report written: {path}";
            PrintStatus($"Dad issue report written (char names anonymized): {path}");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[dad] Failed to generate issue report.");
            LastIssueReportStatus = $"Failed to generate Dad issue report: {ex.Message}";
            LastIssueReportPath = string.Empty;
            LastIssueReportUtc = DateTime.UtcNow;
            PrintStatus("Failed to generate Dad issue report; see /xllog for detail.");
        }
    }

    // Per-frame step isolation (review H7): one faulting service must not throw out of the
    // Dalamud framework tick (which can auto-unsubscribe the handler and silently freeze the plugin).
    private void RunFrameworkStep(string stepName, Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[dad] Framework step '{Step}' threw; continuing.", stepName);
        }
    }

    private void ObserveLocalRuntimeReadiness() => runtimeReadinessObserver.ObserveLocal();

    private void OnRemoteRuntimeReadinessChanged(DadWorkerSessionId workerSessionId, long revision)
        => runtimeReadinessObserver.ObserveRemote(workerSessionId, revision);

    private void LearnRetainedTransportRosterKnowledge()
    {
        var revision = TransportService.RosterCatalogCacheRevision;
        var pool = CharacterIntelligenceService.CurrentPool;
        if (!rosterKnowledgeLearningCursor.TryAdvance(revision, pool.LastUpdatedUtc))
            return;

        RosterCatalogService.LearnRetainedTransportKnowledge(pool);
    }

    private void AttachAutoPartyRelayAfterValidatedBootstrap()
        => DadRuntimeHandlers.AttachAutoPartyRelayAfterValidatedBootstrap(
            Configuration.AutoParty, AutoPartyEndpointService, autoPartyRelayPump, AutoPartyService);

    private readonly DadLifecycleUpdateLoop lifecycleUpdateLoop;

    private void OnFrameworkUpdate(IFramework framework)
        => lifecycleUpdateLoop.Update();

    private Dictionary<string, Action> CreateLifecycleSteps() => new()
    {
        ["FlushDebouncedUiWrites"] = () => FlushDebouncedUiWrites(force: false),
        ["UpdateDtrBar"] = UpdateDtrBar,
        ["RuntimeIdentity"] = () =>
        {
            if (ClientState.IsLoggedIn && ObjectTable.LocalPlayer != null)
            {
                var player = ObjectTable.LocalPlayer;
                ConfigManager.EnsureRuntimeIdentity(
                    player.Name.ToString(),
                    player.HomeWorld.Value.Name.ToString(),
                    Configuration.ClientAccountId);

                if (!string.IsNullOrWhiteSpace(ConfigManager.CurrentAccountId)
                    && !string.Equals(Configuration.LastAccountId, ConfigManager.CurrentAccountId, StringComparison.Ordinal))
                {
                    Configuration.LastAccountId = ConfigManager.CurrentAccountId;
                    Configuration.Save();
                }
            }
        },
        ["Dependencies"] = () => DependencyService.Update(Configuration.PluginEnabled),
        ["KranglerPrivacyLease"] = () => KranglerPrivacyLeaseService.Update(
            IsKranglerPrivacyLeaseDesired()),
        ["DependencyWindow"] = dependenciesWindow.Sync,
        ["CharacterIntelligence"] = () => { NpcDutyQueueService.UpdateTrustRosterRefresh(); CharacterIntelligenceService.Update(); },
        ["VermaxionReservation"] = VermaxionIpcService.Update,
        ["Presence"] = () => PresenceService.Update(CharacterIntelligenceService.CurrentPool, TransportService.CurrentTransport.ListenerEndpoint),
        ["PartyInviteAcceptance"] = PartyInviteGateway.UpdateAcceptance,
        ["WakeTakeover"] = () => DadRuntimeHandlers.UpdateWakeTakeover(
            Configuration, SchedulerService, TransportService, WakeTakeoverService),
        ["RuntimeReadinessEdges"] = ObserveLocalRuntimeReadiness,
        ["TransportHeartbeat"] = () => TransportService.UpdateHeartbeat(
            PresenceService.BuildSnapshotCopy(),
            Configuration.PluginEnabled,
            Configuration.LocalOnlyModeEnabled),
        ["PlannerDependencyRevision"] = AdvancePlannerDependencyRevision,
        ["AutoPartyRelayAttach"] = AttachAutoPartyRelayAfterValidatedBootstrap,
        ["AutoPartyEndpoint"] = () => AutoPartyEndpointService.Update(Configuration.PluginEnabled),
        ["AlliancePartyFinder"] = AlliancePartyFinderService.Update,
        ["AutoParty"] = () => AutoPartyService.Update(Configuration.PluginEnabled),
        ["PendingTakeoverCancellation"] = SchedulerService.UpdatePendingTakeoverCancellations,
        ["PendingEarlyAssignmentCancellation"] = SchedulerService.UpdatePendingEarlyAssignmentCancellations,
        ["PendingRewardProbeCancellation"] = SchedulerService.UpdatePendingRewardProbeCancellations,
        ["RetainedRosterKnowledge"] = LearnRetainedTransportRosterKnowledge,
        ["DeferredRosterPersistence"] = RosterCatalogService.UpdateDeferredPersistence,
        ["ClientReconnectWindow"] = () =>
        {
            var showReconnect = Configuration.PluginEnabled &&
                                !Configuration.RunAsServerDad &&
                                !Configuration.LocalOnlyModeEnabled &&
                                !TransportService.CurrentTransport.AuthorityRoutable;
            clientReconnectWindow.IsOpen = showReconnect;
        },
        ["ProfileDirectory"] = () => ProfileDirectoryService.Update(),
        ["WorkerExecution"] = () => WorkerExecutionService.Update(),
        ["SchedulerEnqueue"] = () =>
        {
            if (!standaloneCrewDisbandActive)
                SchedulerService.TickScheduleEnqueue();
        },
        ["SchedulerUpdate"] = () => DadRuntimeHandlers.UpdateScheduler(Configuration, SchedulerService,
            RunCoordinatorService, standaloneCrewDisbandActive, () => GetVisibleRunState().VisibleRun,
            ResolvePlannerGroup, BuildSchedulerPlannerPreview, StartScheduledPlannerRequest),
        ["Coordinator"] = () => { UpdateInviteDiagnostics(); RunCoordinatorService.Update(); UpdateGatherPreview(); },
        ["AutoPartyRuntimeBindings"] = ReconcileAutoPartyRuntimeBindings,
        ["CrewToolsDisband"] = UpdateStandaloneCrewDisband,
        ["CompletionActions"] = () => DadCompletionActionRunner.Update(Configuration, Log),
        ["DutyIpc"] = () => DutyIpcService.Update(),
        ["DutyIpcRegister"] = () => DutyIpcService.EnsureRegistered(),
        ["ConfigurationPersistence"] = () => configurationPersistence.Update(),
    };

    private void OnLogin()
    {
        UpdateDtrBar();
        CharacterIntelligenceService.RefreshLocalCharacterPool("login", logRefresh: false);
        RosterCatalogService.RefreshCatalog(CharacterIntelligenceService.CurrentPool);
        PresenceService.Update(CharacterIntelligenceService.CurrentPool, TransportService.CurrentTransport.ListenerEndpoint);
    }

    private void ApplyWindowOpacity(string windowName)
    {
        if (!windowOpacities.TryGetValue(windowName, out var opacity))
            windowOpacities.Add(windowName, opacity = new MaterialWindowOpacity());
        opacity.Apply(windowName, Configuration.UiWindowOpacityPercent / 100f,
            Configuration.UiTransparencyEnabled, Configuration.UiAutoFade,
            Configuration.UiFadedOpacityPercent / 100f, Configuration.UiUnfocusedDelaySeconds);
    }

    internal void DrawTransparencyToggle()
    {
        var enabled = Configuration.UiTransparencyEnabled;
        if (UiGui.Checkbox("Transparency##MainWindow", ref enabled))
        { Configuration.UiTransparencyEnabled = enabled; Configuration.Save(); }
    }

    internal void DrawWindowAppearanceSettings() => DrawWindowAppearanceEditor(grouped: true);

    private void DrawWindowAppearanceEditor() => DrawWindowAppearanceEditor(grouped: false);

    private void DrawWindowAppearanceEditor(bool grouped)
    {
        using var controls = MaterialControls.Push(MaterialControlContext.Dense);
        void DrawThemeAndLanguage()
        {
            DrawCompactPreference();
            ImGui.SameLine();
            MaterialText.Text(UiText.T("Compact mode"));
            DrawAppearanceSelector();
            if (colorDraft.Mode == MaterialColorMode.Lcars)
            {
                var muted = Configuration.UiLcarsSoundsMuted;
                if (UiGui.Checkbox("Mute UI sounds", ref muted)) SetUiSoundsMuted(muted);
                if (uiSounds.Error is not null) UiGui.TextDisabled("Audio output is unavailable.");
            }
        }
        void DrawMainWindowControls()
        {
            var styling = Configuration.UiStylingEnabled;
            if (UiGui.Checkbox("UI styling###UiStylingEnabled", ref styling))
            { Configuration.UiStylingEnabled = styling; Configuration.Save(); }
            var locked = Configuration.UiWindowsLocked;
            if (UiGui.Checkbox("Lock window movement and resizing###UiWindowsLocked", ref locked))
            { Configuration.UiWindowsLocked = locked; Configuration.Save(); }
            var showStatus = Configuration.UiShowTitlebarStatus;
            if (UiGui.Checkbox("Show titlebar status###UiShowTitlebarStatus", ref showStatus))
            { Configuration.UiShowTitlebarStatus = showStatus; Configuration.Save(); }
            var detailedStatus = Configuration.UiDetailedTitlebarStatus;
            if (UiGui.Checkbox("Detailed titlebar status###UiDetailedTitlebarStatus", ref detailedStatus))
            { Configuration.UiDetailedTitlebarStatus = detailedStatus; Configuration.Save(); }
            var compactVisible = Configuration.UiCompactVisibleOnMainWindow;
            if (UiGui.Checkbox("Compact visible on main window", ref compactVisible))
            { Configuration.UiCompactVisibleOnMainWindow = compactVisible; Configuration.Save(); }
            var transparencyVisible = Configuration.UiTransparencyVisibleOnMainWindow;
            if (UiGui.Checkbox("Transparency visible on main window", ref transparencyVisible))
            { Configuration.UiTransparencyVisibleOnMainWindow = transparencyVisible; Configuration.Save(); }
            var languageVisible = Configuration.UiLanguageVisibleOnMainWindow;
            if (UiGui.Checkbox("Language visible on main window", ref languageVisible))
            { Configuration.UiLanguageVisibleOnMainWindow = languageVisible; Configuration.Save(); }
        }
        void DrawOpacity()
        {
            var blur = Configuration.UiColors.HasBackgroundBlur(Configuration.UiColors.Mode);
            if (UiGui.Checkbox("Background blur###UiBackgroundBlur", ref blur))
            { Configuration.UiColors = colorDraft = Configuration.UiColors.WithBackgroundBlur(Configuration.UiColors.Mode, blur); Configuration.Save(); }
            ImGui.BeginDisabled(!blur);
            try
            {
                MaterialText.Text(UiText.T("Blur (%)"));
                var percent = Configuration.UiColors.BackgroundBlurPercent;
                ImGui.SetNextItemWidth(180 * MaterialTheme.Metrics.Scale);
                if (ImGui.SliderInt("##UiBackgroundBlurPercent", ref percent, 0, 100, "%d%%", ImGuiSliderFlags.AlwaysClamp))
                { Configuration.UiColors = colorDraft = Configuration.UiColors with { BackgroundBlurPercent = percent }; Configuration.Save(); }
            }
            finally { ImGui.EndDisabled(); }
            DrawScreenshotPause("transparency-screenshots");
            var enabled = Configuration.UiTransparencyEnabled;
            if (UiGui.Checkbox("Transparency", ref enabled))
            { Configuration.UiTransparencyEnabled = enabled; Configuration.Save(); }
            MaterialText.Text(UiText.T("Opacity (%)"));
            ImGui.SetNextItemWidth(MaterialLayout.FitNextItemWidth(160 * MaterialTheme.Metrics.Scale, 80 * MaterialTheme.Metrics.Scale));
            var normalOpacity = Configuration.UiWindowOpacityPercent;
            if (ImGui.InputInt("##UiWindowOpacityPercent", ref normalOpacity))
            { Configuration.UiWindowOpacityPercent = normalOpacity; Configuration.Save(); }
        }
        void DrawUnfocused()
        {
            var autoFade = Configuration.UiAutoFade;
            if (UiGui.Checkbox("Auto-fade when unfocused", ref autoFade))
            { Configuration.UiAutoFade = autoFade; Configuration.Save(); }
            ImGui.BeginDisabled(!autoFade);
            MaterialText.Text(UiText.T("Unfocused opacity (%)"));
            ImGui.SetNextItemWidth(MaterialLayout.FitNextItemWidth(160 * MaterialTheme.Metrics.Scale, 80 * MaterialTheme.Metrics.Scale));
            var fadedOpacity = Configuration.UiFadedOpacityPercent;
            if (ImGui.InputInt("##UiFadedOpacityPercent", ref fadedOpacity))
            { Configuration.UiFadedOpacityPercent = fadedOpacity; Configuration.Save(); }
            MaterialText.Text(UiText.T("Unfocused delay (seconds)"));
            ImGui.SetNextItemWidth(MaterialLayout.FitNextItemWidth(160 * MaterialTheme.Metrics.Scale, 80 * MaterialTheme.Metrics.Scale));
            var delay = Configuration.UiUnfocusedDelaySeconds;
            if (ImGui.InputInt("##UiUnfocusedDelaySeconds", ref delay))
            { Configuration.UiUnfocusedDelaySeconds = delay; Configuration.Save(); }
            ImGui.EndDisabled();
        }
        if (grouped)
        {
            var scale = MaterialTheme.Metrics.Scale;
            var labels = new MaterialAppearanceSections(UiText.T("Theme & language"), UiText.T("Main window controls"),
                UiText.T("Window opacity"), UiText.T("When unfocused"));
            var checkboxWidth = new[] { "UI styling", "Lock window movement and resizing", "Pause backdrop for screenshots", "Background blur", "Show titlebar status", "Detailed titlebar status", "Compact visible on main window",
                "Transparency visible on main window", "Language visible on main window", "Transparency", "Auto-fade when unfocused" }
                .Max(label =>
                {
                    var translated = UiText.T(label);
                    using var height = MaterialText.PushLineHeight(translated);
                    return ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X
                        + Math.Max(ImGui.CalcTextSize(label).X, MaterialText.Measure(translated).X);
                });
            var compactWidth = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize("C").X
                + ImGui.GetStyle().ItemSpacing.X + MaterialText.Measure(UiText.T("Compact mode")).X;
            var minimumColumn = Math.Max((Configuration.UiCompact ? 298 : 316) * scale, Math.Max(checkboxWidth, compactWidth));
            minimumColumn = Math.Max(minimumColumn,
                new[] { labels.ThemeAndLanguage, labels.MainWindowControls, labels.WindowOpacity, labels.WhenUnfocused }
                    .Max(label => MaterialText.Measure(label).X));
            // The selector accepts logical units; column bounds and measured captions are pixels.
            using (MaterialControls.Push(DadPresentation.Controls(28, 18)))
            {
                var metrics = MaterialControls.Metrics;
                var languageMinimum = UiText.Languages.Max(language => MaterialText.Measure(languageOptions.LabelFor(language.Code)).X)
                    + metrics.Height + 3 * metrics.Gap + Math.Min(metrics.IconSize, metrics.Height);
                minimumColumn = Math.Max(minimumColumn, Math.Max(AppearanceLanguageWidth() * scale, languageMinimum));
                var pickerEditor = Math.Max(100 * scale, ImGui.CalcTextSize("#FFFFFF").X + 2 * ImGui.GetStyle().FramePadding.X)
                    + ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X;
                var pickerLabels = new[] { "Background", "Controls", "Text", "LCARS bar 1", "LCARS bar 2", "LCARS bar 3",
                    "Wave colour 1", "Wave colour 2", "Wave colour 3", "Light colour 1", "Light colour 2", "Light colour 3", "Background mode", "Light effect", "Image file" }.Max(label => MaterialText.Measure(UiText.T(label)).X);
                var resetWidth = MaterialText.Measure(UiText.T("Reset")).X + 2 * ImGui.GetStyle().FramePadding.X;
                minimumColumn = Math.Max(minimumColumn, pickerLabels + pickerEditor + resetWidth + 3 * ImGui.GetStyle().ItemSpacing.X);
                minimumColumn = Math.Max(minimumColumn, new[] { "Reset colours", "Reset wave colours", "Animation",
                    "Animation speed (0.1–10x; default 1x)", "Wave colours" }.Max(label => MaterialText.Measure(UiText.T(label)).X)
                    + 2 * ImGui.GetStyle().FramePadding.X);
            }
            MaterialAppearanceTab.Draw("dad-window-appearance-groups", labels, MathF.Ceiling(minimumColumn),
                DrawThemeAndLanguage, DrawMainWindowControls, DrawOpacity, DrawUnfocused);
        }
        else
        {
            DrawThemeAndLanguage();
            DrawMainWindowControls();
            DrawOpacity();
            DrawUnfocused();
        }
    }
}
