using AethertekUI.Dalamud;
using AethertekUI;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;
using dad.Models;
using dad.Services;
using Lumina.Excel.Sheets;

namespace dad.Windows;

public enum DadMainWindowTab
{
    Overview,
    Presets,
    Crew,
    Multiplayer,
    Status,
    Trust,
}

public enum DadPresetsWindowTab
{
    Planner,
    Scheduler,
    Queue,
    ActiveJob,
}

public sealed partial class MainWindow : Window, IDisposable
{
    private readonly MaterialWindowMotion motion = new();
    private readonly MaterialWindowLock movementLock = new();
    private enum DadStatusWindowTab
    {
        CurrentActivity,
        QueueHistory,
        Readiness,
    }

    private static readonly Vector2 MinimumWindowSize = new(760f, 600f);
    private const string ActiveScheduleBlocker = "A schedule is already running.";
    private const string RosterUnassignedAccountFilter = "__unassigned";
    private const string RosterNeedsUpdateFilter = "NeedsUpdate";
    private readonly Plugin plugin;
    private readonly DadPresetCrewEditor presetCrewEditor;
    private Vector2? pendingPosition;
    private bool resetPositionConditionNextDraw;
    private string plannerDutySearch = string.Empty;
    private DadPlannerActivityMode? cachedPlannerDutySearchMode;
    private string cachedPlannerDutySearchText = string.Empty;
    private IReadOnlyList<DadPlannerDutyOption> cachedPlannerDutySearchResults = [];
    private string plannerGroupNameBuffer = string.Empty;
    private bool plannerCrewDetails;
    private string pendingDeletePlannerGroupId = string.Empty;
    private string plannerShareStatus = string.Empty;
    private string plannerShareIdOwner = string.Empty;
    private string plannerShareIdEdit = string.Empty;
    private DadShareEnvelopeDto? pendingPlannerShareImport;
    private DadShareImportPreview? pendingPlannerSharePreview;
    private bool pendingPlannerShareCommandsConfirmed;
    private string selectedScheduleId = string.Empty;
    private string schedulerScheduleNameBuffer = "Dad Schedule";
    private string schedulerAddPresetGroupId = string.Empty;
    private bool addSavedPlanToSchedule;
    private string plannerAttachScheduleId = string.Empty;
    private string pendingDeleteScheduleId = string.Empty;
    private string pendingRetryScheduleRunId = string.Empty;
    private string scheduleShareStatus = string.Empty;
    private string scheduleShareIdOwner = string.Empty;
    private string scheduleShareIdEdit = string.Empty;
    private DadShareEnvelopeDto? pendingScheduleShareImport;
    private DadShareImportPreview? pendingScheduleSharePreview;
    private bool pendingScheduleShareCommandsConfirmed;
    private DadAdsShopListPresetCatalog? shoppingPresetCatalog;
    private string shoppingCatalogStatus = "Refresh ADS presets to configure shopping.";
    private string shoppingEditorStatus = string.Empty;
    private string pendingDeleteAccountId = string.Empty;
    private string rosterSearch = string.Empty;
    private string rosterAccountFilter = string.Empty;
    private string rosterAssignedFilter = string.Empty;
    private string rosterVisibilityFilter = DadRosterVisibility.Active.ToString();
    private string rosterWorldDcFilter = string.Empty;
    private string rosterSourceFilter = string.Empty;
    private string rosterClientFilter = string.Empty;
    private bool rosterStaleOnly;
    private bool rosterAccountInitialized;
    private readonly HashSet<string> rosterSelectedRows = new(StringComparer.OrdinalIgnoreCase);
    private RosterFilterCacheKey? rosterFilterCacheKey;
    private IReadOnlyList<DadRosterCharacter> rosterFilteredRows = [];
    // B1: last roster-catalog cache revision rendered; when the transport bumps it (a peer pull landed or the
    // coordinator pushed a fresh projection), the roster section re-merges from cache without a second click.
    private long lastRosterCatalogCacheRevision = -1;
    private readonly Dictionary<uint, string> classJobAbbrevCache = new();
    private string selectedProfileOwner = string.Empty;
    private string selectedProfileAccount = string.Empty;
    private string selectedProfileCharacter = string.Empty;
    private long selectedProfileAccountRevision;
    private long selectedProfileRevision;
    private CharacterConfig profileDraft = new();
    private string profileSaveStatus = string.Empty;
    private string draftPlannerCompletionCommands = string.Empty;
    private string plannerCompletionCommandValidation = string.Empty;
    private string plannerCompletionDraftOwner = string.Empty;
    private DadMainWindowTab? pendingMainTab;
    private DadPresetsWindowTab? pendingPresetsTab;
    private DadStatusWindowTab? pendingStatusTab;
    private DadMainWindowTab? deferredMainTab;
    private DadPresetsWindowTab? deferredPresetsTab;
    private DadStatusWindowTab? deferredStatusTab;
    private int selectedMainPage;

    private sealed record PlannerLaneCardView(
        DadPlannerLaneDefinition Lane,
        bool IsSelected,
        string MaturityLabel,
        string PartySizeLabel,
        string StartabilityLabel,
        string FirstBlockerLabel,
        int BlockerCount,
        string RuntimeLabel);

    private sealed record JobLevelDisplay(string Summary, string Tooltip);

    private sealed record JobLevelEntry(uint? JobId, string Abbreviation, int? Level);

    private sealed record RosterFilterCacheKey(
        long CatalogRevision,
        long TransportRevision,
        string Search,
        string Account,
        string Assigned,
        string Visibility,
        string WorldDc,
        string Source,
        string Client,
        bool StaleOnly);

    public MainWindow(Plugin plugin) : base($"{PluginInfo.DisplayName}##Main", ImGuiWindowFlags.HorizontalScrollbar)
    {
        this.plugin = plugin;
        presetCrewEditor = new DadPresetCrewEditor(plugin);
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = MinimumWindowSize,
            MaximumSize = new Vector2(1800f, 1600f),
        };
        Size = new Vector2(1080f,900f);
        SizeCondition = ImGuiCond.FirstUseEver;
        TitleBarButtons.Add(new()
        {
            Icon = FontAwesomeIcon.Cog, Priority = 0, IconOffset = new(2, 1),
            Click = button => { if (button == ImGuiMouseButton.Left) plugin.OpenConfigUi(); },
            ShowTooltip = () => UiGui.SetTooltip("Settings"),
        });
        TitleBarButtons.Add(new()
        {
            Icon = FontAwesomeIcon.WindowMinimize, Priority = -10, IconOffset = new(2, 1),
            Click = button => { if (button == ImGuiMouseButton.Left) plugin.OpenMiniStatusUi(); },
            ShowTooltip = () => UiGui.SetTooltip("DAD Mini Status"),
        });
        TitleBarButtons.Add(new()
        {
            Icon = FontAwesomeIcon.Terminal, Priority = -20, IconOffset = new(2, 1),
            Click = button => { if (button == ImGuiMouseButton.Left) plugin.ToggleQuickPanelUi(); },
            ShowTooltip = () => UiGui.SetTooltip("Quick Commands"),
        });
        TitleBarButtons.Add(new()
        {
            Icon = FontAwesomeIcon.PowerOff, Priority = -30, IconOffset = new(2, 1),
            Click = button => { if (button == ImGuiMouseButton.Left) plugin.SetPluginEnabled(!plugin.Configuration.PluginEnabled); },
            ShowTooltip = () => UiGui.SetTooltip(plugin.Configuration.PluginEnabled ? "Enabled" : "Disabled"),
        });
        TitleBarButtons.Add(new()
        {
            Icon = FontAwesomeIcon.Play, Priority = -40, IconOffset = new(2, 1),
            Click = button => { if (button == ImGuiMouseButton.Left) RunOnlineParticipants(); },
            ShowTooltip = () => MaterialText.SetTooltip(UiText.T("Run now — online participants") + "\n" + UiText.T(CurrentPlannerActions().RunTooltip)),
        });
        TitleBarButtons.Add(new()
        {
            Icon = FontAwesomeIcon.Stop, Priority = -50, IconOffset = new(2, 1),
            Click = button => { if (button == ImGuiMouseButton.Left) CancelPresetOperation(); },
            ShowTooltip = () => MaterialText.SetTooltip(UiText.T("Cancel preset operation") + "\n" + UiText.T(CurrentPlannerActions(includeRunPreview: false).CancelTooltip)),
        });
    }

    public void Dispose() { }

    public void ResetToOrigin() => QueuePosition(new Vector2(1f, 1f));

    public void OpenTab(DadMainWindowTab tab, DadPresetsWindowTab? presetsTab = null)
    {
        NormalizeNavigation(ref tab, ref presetsTab, out var statusTab);
        pendingMainTab = tab;
        pendingPresetsTab = presetsTab;
        pendingStatusTab = statusTab;
        IsOpen = true;
    }

    public void QueueRandomVisibleJump()
    {
        var viewport = ImGui.GetMainViewport();
        var minX = viewport.WorkPos.X + 1f;
        var minY = viewport.WorkPos.Y + 1f;
        var maxX = MathF.Max(minX, viewport.WorkPos.X + viewport.WorkSize.X - MinimumWindowSize.X - 24f);
        var maxY = MathF.Max(minY, viewport.WorkPos.Y + viewport.WorkSize.Y - MinimumWindowSize.Y - 24f);
        var x = minX + ((float)Random.Shared.NextDouble() * MathF.Max(1f, maxX - minX));
        var y = minY + ((float)Random.Shared.NextDouble() * MathF.Max(1f, maxY - minY));
        QueuePosition(new Vector2(x, y));
    }

    private void QueuePosition(Vector2 position)
    {
        pendingPosition = position;
        IsOpen = true;
    }

    private void ApplyPendingPositionChange()
    {
        if (pendingPosition is null)
        {
            if (resetPositionConditionNextDraw)
            {
                PositionCondition = ImGuiCond.FirstUseEver;
                resetPositionConditionNextDraw = false;
            }

            return;
        }

        Position = pendingPosition.Value;
        PositionCondition = ImGuiCond.Always;
        pendingPosition = null;
        resetPositionConditionNextDraw = true;
    }

    public override void PreDraw()
    {
        UiGui.ReserveTitleSpace(this, PluginInfo.DisplayName + " " + (typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "0.0.0.0"), MinimumWindowSize.X);
        motion.Prepare(this, reducedMotion: !plugin.Configuration.UiStylingEnabled, roundedCorners: plugin.Configuration.UiStylingEnabled);
        movementLock.Apply(this, plugin.Configuration.UiWindowsLocked);
    }

    public override void PostDraw()
    {
        movementLock.Restore(this);
        motion.Restore(this);
    }

    public override void Draw()
    {
        using var captions=new MaterialStyleScope();
        captions.Color(ImGuiCol.TextDisabled,DadUi.Muted);
        motion.DrawChrome();
        plugin.DrawWindowBackdrop(this);
        using var structuralBackgrounds = MaterialSkin.StructuralBackgroundStyle();
        if (MaterialTheme.Current.IsLcars) MaterialLcars.Header(UiText.T(WindowName.Split("##", 2)[0]));
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0.0";
        UiGui.TitleWithButtons(PluginInfo.DisplayName, $"{PluginInfo.DisplayName} {version}", this, showPluginIcon: true);
        ApplyPendingPositionChange();
        var windowRootId = ImGui.GetID("");

        var profile = plugin.ConfigManager.GetActiveConfig();
        var runState = plugin.GetVisibleRunState();
        var activityDisplay = DadActivityDisplaySelector.Select(
            runState,
            plugin.SchedulerService.CurrentState,
            plugin.Configuration.ActiveScheduleRun ?? new DadScheduleRunState());
        var characterPool = plugin.CharacterIntelligenceService.CurrentPool;

        if (deferredMainTab.HasValue)
        {
            pendingMainTab = deferredMainTab;
            pendingPresetsTab = deferredPresetsTab;
            pendingStatusTab = deferredStatusTab;
            deferredMainTab = null;
            deferredPresetsTab = null;
            deferredStatusTab = null;
        }

        DrawMainWorkspace(runState, profile, characterPool, activityDisplay.Run, windowRootId);

        DrawScheduleImportConfirmation();
        DrawPlannerImportConfirmation();

        pendingMainTab = null;
        pendingPresetsTab = null;
        pendingStatusTab = null;
    }

    private void DrawMainWorkspace(DadVisibleRunState runState, CharacterConfig profile,
        DadCharacterPool characterPool, DadRunResult displayRun, uint windowRootId)
    {
        var tabLabels = new[] { "Home", "Plan", "Trust", "Schedules", "Crew", "Clients", "Status" };
        if (pendingMainTab.HasValue)
            selectedMainPage = pendingMainTab.Value switch
            {
                DadMainWindowTab.Overview => 0,
                DadMainWindowTab.Presets => (pendingPresetsTab ?? DadPresetsWindowTab.Planner) == DadPresetsWindowTab.Planner ? 1 : 3,
                DadMainWindowTab.Trust => 2,
                DadMainWindowTab.Crew => 4,
                DadMainWindowTab.Multiplayer => 5,
                _ => 6,
            };

        // Reuse the bar and page roots for retained controls.
        var barRoot = ImGui.GetID("dad-main-tabs");
        DrawWorkspaceNavigation(tabLabels, barRoot, windowRootId);
        DrawConfigurationPersistenceWarning();
        if (ImGui.BeginChild("dad-main-workspace", Vector2.Zero, false, ImGuiWindowFlags.AlwaysUseWindowPadding))
        {
            ImGuiP.PushOverrideID(barRoot);
            var pageRoot = ImGui.GetID(tabLabels[selectedMainPage]);
            ImGui.PopID();
            ImGuiP.PushOverrideID(pageRoot);
            // The operator panel also keeps the shell's existing actions available from the other workspaces.
            DrawOperatorPanel(runState, profile, displayRun, windowRootId);
            switch (selectedMainPage)
            {
                case 0: DrawOverviewCompact(runState, windowRootId); break;
                case 1: DrawPresetPlannerTab(characterPool, runState); break;
                case 2: DrawTrustWorkspace(runState); break;
                case 3: DrawSchedulesTab(runState); break;
                case 4: DrawCrewTab(characterPool, runState); break;
                case 5: DrawMultiplayerTab(characterPool, runState); break;
                case 6: DrawStatusTab(characterPool, runState, profile, displayRun); break;
            }
            ImGui.PopID();
        }
        ImGui.EndChild();
    }

    private void DrawWorkspaceNavigation(string[] tabLabels, uint barRoot, uint windowRootId)
    {
        var scale = MaterialTheme.Metrics.Scale;
        using var controls = MaterialControls.Push(MaterialControlContext.Toolbar);
        using var font = UiText.Font(UiFontRole.BodyStrong);
        ImGuiP.PushOverrideID(barRoot);
        for (var index = 0; index < tabLabels.Length; index++)
        {
            var label = tabLabels[index];
            var width = DadUi.NavigationWidth(label);
            if (index > 0) DadUi.SameLineIfFits(width);
            if (DadUi.NavigationItem(label, selectedMainPage == index, width)) selectedMainPage = index;
        }
        ImGui.PopID();

        using var caption = UiText.Font(UiFontRole.Caption);
        var guideWidth = Math.Max(69, DadUi.ButtonWidth("Guide"));
        var settingsWidth = Math.Max(79, DadUi.ButtonWidth("Settings"));
        var moreWidth = Math.Max(75, DadUi.ButtonWidth("More"));
        var trailingWidth = (guideWidth + settingsWidth + moreWidth) * scale + ImGui.GetStyle().ItemSpacing.X * 2;
        AlignNextToRight(trailingWidth);
        if (UiGui.Button("Guide", new Vector2(guideWidth * scale, 0))) plugin.OpenSetupWizard();
        if (ImGui.IsItemHovered()) UiGui.SetTooltip("Open the seven guided DAD workflows at any time.");
        DadUi.SameLineIfFits(settingsWidth);
        if (UiGui.Button("Settings", new Vector2(settingsWidth * scale, 0))) plugin.ToggleConfigUi();
        DadUi.SameLineIfFits(moreWidth);
        if (UiGui.Button("More##dad-main-more", new Vector2(moreWidth * scale, 0))) ImGui.OpenPopup("dad-main-more-menu");
        if (ImGui.BeginPopup("dad-main-more-menu"))
        {
            ImGuiP.PushOverrideID(windowRootId);
            if (DadUi.IconButton("Support on Ko-fi", MaterialIcon.KoFi))
            {
                Util.OpenLink(PluginInfo.SupportUrl);
                ImGui.CloseCurrentPopup();
            }
            ImGui.PopID();
            ImGui.EndPopup();
        }
        ImGui.Separator();
    }

    private static bool AlignNextToRight(float width)
    {
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        if (ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X + width > right) return false;
        ImGui.SameLine();
        ImGui.SetCursorScreenPos(new Vector2(right - width, ImGui.GetCursorScreenPos().Y));
        return true;
    }

    private void DrawShellHeader(DadVisibleRunState runState)
    {
        var configuration = plugin.Configuration;
        var scale = MaterialTheme.Metrics.Scale;
        IReadOnlyList<DadScheduleDefinition> schedules = configuration.Schedules;
        var headerSchedule = EnsureScheduleSelection(schedules);
        var hasActiveSchedule = configuration.ActiveScheduleRun?.IsActive == true;
        ImGui.AlignTextToFramePadding();
        UiGui.TextUnformatted("Schedule");
        var preview = headerSchedule?.DisplayName ?? UiText.T("(none)");
        var comboWidth = Math.Max(218f * scale, MaterialText.Measure(preview).X + ImGui.GetFrameHeight() + ImGui.GetStyle().FramePadding.X * 2);
        comboWidth = Math.Min(comboWidth, ImGui.GetContentRegionAvail().X);
        DadUi.SameLineIfFits(comboWidth / scale);
        ImGui.SetNextItemWidth(MathF.Max(1, comboWidth));
        if (MaterialText.BeginCombo("##dad-header-schedule", preview))
        {
            foreach (var candidate in schedules)
            {
                var selected = string.Equals(candidate.ScheduleId, selectedScheduleId, StringComparison.OrdinalIgnoreCase);
                if (UiGui.Selectable($"{candidate.DisplayName}##dad-header-schedule-{candidate.ScheduleId}", selected))
                {
                    selectedScheduleId = candidate.ScheduleId;
                    schedulerScheduleNameBuffer = candidate.DisplayName;
                }
                if (selected)
                    ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
            headerSchedule = schedules.FirstOrDefault(candidate =>
                string.Equals(candidate.ScheduleId, selectedScheduleId, StringComparison.OrdinalIgnoreCase));
        }
        if (hasActiveSchedule)
        {
            DadUi.SameLineIfFits(DadUi.BadgeWidth("Active"));
            DadUi.Badge("Active", DadUiTone.Success, stayInline: true);
        }
        var canRunSchedule = false;
        if (!hasActiveSchedule && !Plugin.IsBusy(runState.VisibleRun) && headerSchedule != null &&
            headerSchedule.Entries.Count > 0 && plugin.SchedulerService.CanRunScheduleHere(headerSchedule))
        {
            var knownGroupIds = configuration.PlannerGroups.Select(static group => group.GroupId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            canRunSchedule = headerSchedule.Entries.All(entry => !string.IsNullOrWhiteSpace(entry.GroupId) && knownGroupIds.Contains(entry.GroupId));
        }
        var runWidth = MathF.Ceiling(Math.Max(99, DadUi.ButtonWidth("Run now")) * scale);
        var cancelWidth = MathF.Ceiling(Math.Max(175, DadUi.ButtonWidth("Cancel active schedule")) * scale);
        if (ImGui.GetWindowWidth() >= 780 * scale)
            AlignNextToRight(runWidth + cancelWidth + ImGui.GetStyle().ItemSpacing.X);
        ImGui.BeginDisabled(!canRunSchedule);
        if (UiGui.Button("Run now##dad-header-schedule-run", new Vector2(runWidth, 0)) && headerSchedule != null)
            plugin.StartScheduleRunFromShell(headerSchedule.ScheduleId, dryRun: false, requestedBy: "schedule-ui");
        ImGui.EndDisabled();
        DadUi.SameLineIfFits(cancelWidth / scale);
        ImGui.BeginDisabled(!hasActiveSchedule);
        if (UiGui.Button("Cancel active schedule##dad-header-schedule-cancel", new Vector2(cancelWidth, 0)))
            plugin.CancelScheduleRunFromShell("Schedule cancelled.");
        ImGui.EndDisabled();
    }

    private void DrawAutoPartySetupButton(Configuration configuration)
    {
        var setup = DadAutoPartyProgressProjection.Setup(configuration.AutoParty);
        var color = setup.Section switch
        {
            DadAutoPartySection.Setup => new Vector4(.82f, .20f, .18f, 1f),
            DadAutoPartySection.Pairing => new Vector4(.95f, .78f, .22f, 1f),
            _ => new Vector4(.24f, .72f, .36f, 1f),
        };
        ImGui.PushStyleColor(ImGuiCol.Text, setup.Section == DadAutoPartySection.Setup
            ? Vector4.One : new Vector4(.04f, .04f, .04f, 1f));
        ImGui.PushStyleColor(ImGuiCol.Button, color);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(color.X * .9f, color.Y * .9f, color.Z * .9f, 1f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(color.X * .8f, color.Y * .8f, color.Z * .8f, 1f));
        ImGui.PushStyleColor(ImGuiCol.NavHighlight, Vector4.One);
        if (UiGui.Button(setup.ButtonText, new Vector2(-1f, ImGui.GetFrameHeight() * 1.5f)))
            plugin.OpenAutoPartyUi(setup.Section);
        ImGui.PopStyleColor(5);
        if (ImGui.IsItemHovered())
            UiGui.SetTooltip("Open the next AutoParty setup section. Green means setup is complete; availability is shown separately.");
        var endpoint = plugin.AutoPartyEndpointService.Snapshot;
        UiGui.TextWrapped($"AutoParty: {(configuration.AutoParty.Enabled ? "Enabled" : "Disabled")} | " +
            $"Mailbox: {endpoint.State}. Setup completion is independent of peer availability.");
    }

    private void DrawActiveRunBanner(
        DadVisibleRunState runState,
        CharacterConfig profile,
        DadRunResult displayRun,
        uint windowRootId)
    {
        var configuration = plugin.Configuration;
        var run = displayRun.Status == DadRunStatus.Idle ? GetActiveRun(runState) : displayRun;
        var scale = MaterialTheme.Metrics.Scale;
        ImGuiP.PushOverrideID(windowRootId);
        var runBannerId = ImGui.GetID("dad-active-run-banner");
        ImGui.PopID();
        var role = configuration.RunAsServerDad ? "Coordinator" : "Client";
        DadUi.Badge(role, DadUiTone.Accent, stayInline: true);
        var enabled = configuration.PluginEnabled;
        var enabledWidth = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + MaterialText.Measure(UiText.T("DAD enabled")).X;
        DadUi.SameLineIfFits(enabledWidth / scale);
        ImGuiP.PushOverrideID(windowRootId);
        if (UiGui.Checkbox("DAD enabled", ref enabled)) plugin.SetPluginEnabled(enabled, printStatus: false);
        ImGui.PopID();

        var status = run.Status.ToString();
        var failed = DadOperatorPhaseText.HasBlockingFailure(run);
        DadUi.SameLineIfFits(DadUi.BadgeWidth(status));
        DadUi.Badge(status, failed ? DadUiTone.Warning : run.Status == DadRunStatus.Running ? DadUiTone.Success : DadUiTone.Neutral,
            stayInline: true);
        if (ImGui.IsItemHovered()) UiGui.SetTooltip(BuildActiveRunKeyStatus(run));
        if (run.Status != DadRunStatus.Idle)
        {
            var phase = UiText.T(FormatPhaseForDisplay(run));
            if (!string.IsNullOrWhiteSpace(run.ActiveTaskName)) phase += $" · {run.ActiveTaskName}";
            DadUi.SameLineIfFits(MaterialText.Measure(phase).X / scale);
            UiGui.TextWrappedRaw(phase);
        }
        if ((Plugin.IsBusy(runState.LocalRun) || Plugin.IsBusy(runState.AuthorityRun)) && IsPlannerLocked(runState))
        {
            var width = MathF.Ceiling(Math.Max(157, DadUi.ButtonWidth("Cancel active run")) * scale);
            AlignNextToRight(width);
            ImGuiP.PushOverrideID(runBannerId);
            if (DadUi.Button("Cancel active run##top-banner", DadUiTone.Danger, new Vector2(width, 0))) CancelOwnedOperation();
            ImGui.PopID();
        }

        if (selectedMainPage == 0)
        {
            var total = Math.Max(run.TotalTaskCount, run.RequestedTaskCount);
            if (total > 0)
            {
                DadUi.Caption("Task progress");
                var counter = $"{run.CompletedTaskCount} / {total}";
                DadUi.SameLineIfFits(MaterialText.Measure(counter).X / scale);
                MaterialText.Text(counter);
                DadUi.SameLineIfFits(132);
                DadUi.Progress((float)run.CompletedTaskCount / total, 132);
            }
            if (failed || run.Status == DadRunStatus.Idle) UiGui.TextWrapped(BuildActiveRunKeyStatus(run));
            var next = BuildOverviewNextAction(runState, profile, run);
            if (next == "Monitor duty progress. Runtime authority owns in-duty execution now.")
                next = "Monitor progress while DAD handles duty execution.";
            using var caption = UiText.Font(UiFontRole.Caption);
            if (total > 0 && !failed)
                DadUi.SameLineIfFits(MaterialText.Measure(UiText.T(next)).X / scale);
            UiGui.TextDisabled(next);
        }
    }

    private void DrawConfigurationPersistenceWarning()
    {
        var state = plugin.GetConfigurationPersistenceState();
        if (!state.HasFault)
            return;

        ImGui.Spacing();
        if (!DadUi.BeginCard("dad-configuration-persistence-warning"))
            return;

        ImGui.PushStyleColor(ImGuiCol.Text, DadUi.Warning);
        UiGui.TextWrapped("Configuration save failed. Changes are memory-only until a save succeeds.");
        ImGui.PopStyleColor();
        if (!string.IsNullOrWhiteSpace(state.FailureSummary))
            UiGui.TextDisabled(state.FailureSummary);
        if (state.NextRetryAtUtc.HasValue && !state.IsLatched)
            UiGui.TextDisabled($"Automatic retry scheduled for {state.NextRetryAtUtc.Value.ToLocalTime():T}.");
        if (DadUi.Button("Retry save", DadUiTone.Warning))
            plugin.QueueConfigurationPersistenceRetry();
        DadUi.EndCard();
    }

    private void DrawOperatorPanel(DadVisibleRunState runState, CharacterConfig profile, DadRunResult displayRun, uint windowRootId)
    {
        var minimumHeight = selectedMainPage == 0 ? DadPresentation.Compact ? 126 : 157 : 0;
        if (!DadUi.BeginCard("dad-home-current-activity", minimumHeight)) return;
        using (MaterialControls.Push(MaterialControlContext.Toolbar))
        {
            DrawActiveRunBanner(runState, profile, displayRun, windowRootId);
            ImGui.Separator();
            ImGuiP.PushOverrideID(windowRootId);
            DrawShellHeader(runState);
            ImGui.PopID();
        }
        DadUi.EndCard();
    }

    private void DrawStatusCurrentActivityDetails(
        DadVisibleRunState runState,
        CharacterConfig profile,
        DadRunResult displayRun)
    {
        var activeRun = displayRun;
        var localRun = runState.LocalRun;
        var authorityRun = runState.AuthorityRun;
        var authorityView = runState.AuthorityView;
        var localParticipant = plugin.PresenceService.CurrentParticipant;
        var activeWarnings = activeRun.Warnings
            .Where(static warning => !string.IsNullOrWhiteSpace(warning))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var progressTotal = Math.Max(activeRun.TotalTaskCount, activeRun.RequestedTaskCount);

        DrawSectionHeader("Authority Snapshot", "Current control-plane state and DTR-aligned operator phase.");
        DrawStatusRow("Operator phase", FormatPhaseForDisplay(activeRun));
        DrawStatusRow("Authority view", $"{authorityView.StateText} | {authorityView.ClientPerspectiveText}");
        DrawStatusRow("Authority timeline", authorityView.TimelineText);
        DrawStatusRow("Authority freshness", authorityView.FreshnessText);
        DrawStatusRow("Authority owner", authorityView.OwnershipText);
        DrawStatusRow("Authority worker", authorityView.AuthorityWorkerText);
        DrawStatusRow("Authority endpoint", authorityView.AuthorityEndpointText);
        DrawStatusRow("Authority payload", authorityView.PayloadText);
        DrawStatusRow("This instance", DadStatusText.FormatWorkerRole(plugin.PresenceService.CurrentParticipant.WorkerRole));
        DrawStatusRow("Local-only", localRun.LocalOnlyEnabled ? "Enabled" : "Disabled");
        DrawStatusRow("IPC ready", plugin.RunCoordinatorService.IsReady ? "Yes" : "No");
        DrawStatusRow("Duty IPC", FormatDutyIpcStatus(plugin.DutyIpcService.GetStatus()));

        DrawSectionHeader("Active Request / Run", "Live request truth from visible authority/local state.");
        if (activeRun.Status == DadRunStatus.Idle)
        {
            DrawMutedNotice("No active Dad request. Planner and runtime are idle.");
        }
        else
        {
            DrawStatusRow("Run status", activeRun.Summary);
            DrawStatusRow("Run state", $"{activeRun.Status} / {activeRun.Phase} / {activeRun.ModuleId}");
            DrawStatusRow("Request id", FormatText(activeRun.RequestId, "(none)"));
            DrawStatusRow("Requested by", FormatText(activeRun.RequestedBy, "(unknown)"));
            DrawStatusRow("Authority mode", DadStatusText.FormatAuthorityMode(activeRun.AuthorityMode));
            DrawStatusRow("Transport", activeRun.TransportMode.ToString());
            DrawStatusRow("Role / worker", $"{activeRun.Role} / {DadStatusText.FormatWorkerRole(activeRun.WorkerRole)}");
            DrawStatusRow("Leader client", FormatText(activeRun.LeaderClientInstanceId, "(none)"));
            DrawStatusRow("Cancellation", activeRun.CancellationState.ToString());
            DrawStatusRow("Payload", activeRun.Request?.DescribeRequestedWork() ?? authorityView.PayloadText);
        }

        DrawSectionHeader("Executor / Task Progress", "Existing runtime executor/task projection only.");
        if (activeRun.Status == DadRunStatus.Idle &&
            activeRun.CurrentExecutorStatus.ModuleId == DadModuleId.None &&
            string.IsNullOrWhiteSpace(activeRun.ActiveTaskName))
        {
            DrawMutedNotice("No active executor or task progress.");
        }
        else
        {
            DrawStatusRow("Task progress", $"{activeRun.CompletedTaskCount}/{Math.Max(1, progressTotal)} complete");
            DrawStatusRow("Active task", string.IsNullOrWhiteSpace(activeRun.ActiveTaskName) ? "(none)" : $"{activeRun.ActiveTaskIndex}/{Math.Max(1, activeRun.TotalTaskCount)} {activeRun.ActiveTaskName}");
            DrawStatusRow("Task detail", FormatText(activeRun.ActiveTaskStatus, activeRun.Summary));
            DrawStatusRow("Executor", FormatExecutorStatus(activeRun.CurrentExecutorStatus));
            DrawStatusRow("Participants", activeRun.Participants.Count.ToString(UiText.Current.Culture));
            DrawStatusRow("Local participant", $"{localParticipant.State} | {localParticipant.ClaimState} / {localParticipant.LeaseState}");
            DrawStatusRow("Local assignment", string.IsNullOrWhiteSpace(localParticipant.AssignedSlotId) ? "(none)" : localParticipant.AssignedSlotId);
            DrawStatusRow("Local participant status", FormatText(localParticipant.StatusText, "(none)"));
        }

        DrawDutySupportRuntimeSection(activeRun);

        DrawSectionHeader("Blockers And Warnings", "Real runtime blockers first; no fabricated warning state.");
        if (string.IsNullOrWhiteSpace(activeRun.BlockedReason) &&
            string.IsNullOrWhiteSpace(activeRun.FailureReason) &&
            activeWarnings.Count == 0)
        {
            DrawMutedNotice("No active blockers or warnings.");
        }
        else
        {
            if (DadOperatorPhaseText.HasBlockingFailure(activeRun) && !string.IsNullOrWhiteSpace(activeRun.BlockedReason))
                DrawStatusRow("Blocked", activeRun.BlockedReason);
            else if (!string.IsNullOrWhiteSpace(activeRun.BlockedReason))
                DrawStatusRow("Runtime note", activeRun.BlockedReason);
            if (!string.IsNullOrWhiteSpace(activeRun.FailureReason))
                DrawStatusRow("Failure", activeRun.FailureReason);
            if (activeWarnings.Count > 0)
                DrawStatusRow("Warnings", FormatOperatorText(string.Join(" | ", activeWarnings), "(none)"));
        }

        DrawSectionHeader("Operator Next Action", "Single next step aligned with current authority/runtime truth.");
        DrawStatusRow("Next action", BuildOverviewNextAction(runState, profile, displayRun));
        DrawStatusRow("Account", FormatOperatorAccountLabel(plugin.ConfigManager.GetCurrentAccount()?.AccountAlias, plugin.ConfigManager.CurrentAccountId));
        DrawStatusRow("Profile", FormatOperatorCharacterKey(plugin.ConfigManager.SelectedCharacterKey, "(Account default)"));
        DrawStatusRow("Profile notes", FormatOperatorText(profile.TargetNotes, "(none)"));
    }

    private void DrawHomeParticipantCards(DadCharacterPool pool, bool showDetails = true)
        => DrawAccountSummary(pool, showDetails);

    private void DrawOverviewCompact(DadVisibleRunState runState, uint windowRootId)
    {
        var homeRootId = ImGui.GetID("");
        DrawAccountSummary(plugin.CharacterIntelligenceService.CurrentPool, showDetails: true, operatorLayout: true);
        if (!UiGui.CollapsingHeader("Setup, shopping & help###Expert workspaces", centered: true)) return;
        ImGuiP.PushOverrideID(homeRootId);
        var scale=MaterialTheme.Metrics.Scale;
        var settingsWidth=ImGui.GetFrameHeight()+ImGui.GetStyle().ItemInnerSpacing.X+MaterialText.Measure(UiText.T("Allow DAD to automate this character")).X;
        var cardWidth=Math.Max(settingsWidth,UiGui.IconButtonWidth("Refresh paired DAD character lists"))+24*scale;
        var columns=ImGui.GetContentRegionAvail().X>=3*cardWidth?3:1;
        if (ImGui.BeginTable("dad-home-summary",columns,ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableNextColumn();
            if (DadUi.BeginCard("dad-home-settings",DadPresentation.CardHeight))
            {
                DadUi.IconHeading("DAD Settings",string.Empty,MaterialIcon.Settings);
                using (new DadPresentation.FontScaleScope(5f/6))
                using (var controls=new MaterialStyleScope())
                {
                    controls.Style(ImGuiStyleVar.FramePadding,new Vector2(6,1)*scale);
                    controls.Style(ImGuiStyleVar.ItemSpacing,new Vector2(8,6)*scale);
                    controls.Style(ImGuiStyleVar.ItemInnerSpacing,new Vector2(14*scale,ImGui.GetStyle().ItemInnerSpacing.Y));
                    // These controls originally lived in the shell, outside the Home tab and its cards.
                    ImGuiP.PushOverrideID(windowRootId);
                    if (DadUi.IconButton(plugin.KrangleService.Enabled?"Show character names":"Hide character names",MaterialIcon.Group,DadUiTone.Neutral,new Vector2(0,(DadPresentation.Compact?32:36)*scale))) plugin.ToggleKrangleOperatorNames();
                    if (ImGui.IsItemHovered()) UiGui.SetTooltip("Changes local operator labels only. Run contracts keep their real identities.");
                    ImGui.PopID();
                }
                DadUi.EndCard();
            }
            ImGui.TableNextColumn();
            if (DadUi.BeginCard("dad-home-autoparty",DadPresentation.CardHeight))
            {
                DadUi.IconHeading("AutoParty","Set up and manage AutoParty for DAD.",MaterialIcon.Group);
                using (new DadPresentation.FontScaleScope(5f/6))
                using (var controls=new MaterialStyleScope())
                {
                    controls.Style(ImGuiStyleVar.FramePadding,new Vector2(6,1)*scale);
                    controls.Style(ImGuiStyleVar.ItemSpacing,new Vector2(8,6)*scale);
                    ImGuiP.PushOverrideID(windowRootId);
                    var setup=DadAutoPartyProgressProjection.Setup(plugin.Configuration.AutoParty);
                    if (DadUi.Button(setup.ButtonText,setup.Section==DadAutoPartySection.Setup?DadUiTone.Warning:DadUiTone.Success,new Vector2(0,(DadPresentation.Compact?30:32)*scale)))
                        plugin.OpenAutoPartyUi(setup.Section);
                    ImGui.BeginDisabled(plugin.PairedDirectoryRefreshInProgress || plugin.PairedDirectoryRefreshCooldownRemaining>TimeSpan.Zero);
                    if (DadUi.IconButton("Refresh paired DAD character lists",MaterialIcon.Refresh,DadUiTone.Neutral,new Vector2(-1,(DadPresentation.Compact?34:36)*scale))) plugin.TryStartPairedDirectoryRefresh();
                    ImGui.EndDisabled();
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) UiGui.SetTooltip(plugin.PairedDirectoryRefreshInProgress?"Refreshing…":"Refresh paired DAD character lists");
                    ImGui.PopID();
                }
                DadUi.EndCard();
            }
            ImGui.TableNextColumn();
            if (DadUi.BeginCard("dad-home-run",DadPresentation.CardHeight))
            {
                DadUi.IconHeading("Current Run","Live status",MaterialIcon.Play,inlineSubtitle:true);
                var run=GetActiveRun(runState);
                using (var geometry=new MaterialStyleScope())
                {
                    geometry.Style(ImGuiStyleVar.CellPadding,new Vector2(12,DadPresentation.Compact?14:18)*scale);
                    geometry.Style(ImGuiStyleVar.ItemSpacing,new Vector2(ImGui.GetStyle().ItemSpacing.X,(DadPresentation.Compact?10:12)*scale));
                    if (ImGui.BeginTable("dad-home-run-state",3,ImGuiTableFlags.SizingStretchSame))
                    {
                        ImGui.TableNextRow(ImGuiTableRowFlags.None,(DadPresentation.Compact?86:96)*scale);
                        ImGui.TableNextColumn();DadUi.Caption("Phase");
                        using (UiText.Font(UiFontRole.BodyStrong)) UiGui.TextUnformatted(FormatPhaseForDisplay(run));
                        ImGui.TableNextColumn();
                        var moduleDivider=ImGui.GetCursorScreenPos().X-ImGui.GetStyle().CellPadding.X;
                        DadUi.Caption("Module");
                        using (UiText.Font(UiFontRole.BodyStrong)) UiGui.TextUnformatted(run.ModuleId==DadModuleId.None?"None":run.ModuleId.ToString());
                        ImGui.TableNextColumn();
                        var statusDivider=ImGui.GetCursorScreenPos().X-ImGui.GetStyle().CellPadding.X;
                        DadUi.Caption("Status");
                        var statusTone=run.Status switch
                        {
                            DadRunStatus.Failed or DadRunStatus.PartialFailure or DadRunStatus.TimedOut or DadRunStatus.Rejected => DadUiTone.Danger,
                            DadRunStatus.Queued or DadRunStatus.WaitingForParticipants or DadRunStatus.Cancelled => DadUiTone.Warning,
                            _ => DadUiTone.Success,
                        };
                        using (UiText.Font(UiFontRole.BodyStrong)) UiGui.TextColored(DadUi.ToneColor(statusTone),run.Status==DadRunStatus.Idle?"Ready":run.Status.ToString());
                        var table=ImGuiP.GetCurrentTable();
                        if (table.IsInsideRow) ImGuiP.TableEndRow(table);
                        var min=table.OuterRect.Min;
                        var max=new Vector2(table.OuterRect.Max.X,Math.Max(table.OuterRect.Max.Y,table.RowPosY2));
                        var colors=MaterialTheme.Current.Colors;
                        ImGuiP.TablePushBackgroundChannel();
                        MaterialCanvas.Surface(min,max,colors.SurfaceContainerLowest*new Vector4(.85f,.85f,.85f,1),4*scale);
                        var dividerColor=colors.Outline;
                        dividerColor.W*=.85f*ImGui.GetStyle().Alpha;
                        var dividerInset=(DadPresentation.Compact?18:24)*scale;
                        var drawList=ImGui.GetWindowDrawList();
                        drawList.AddLine(new Vector2(moduleDivider,min.Y+dividerInset),new Vector2(moduleDivider,max.Y-dividerInset),MaterialCanvas.Color(dividerColor),scale);
                        drawList.AddLine(new Vector2(statusDivider,min.Y+dividerInset),new Vector2(statusDivider,max.Y-dividerInset),MaterialCanvas.Color(dividerColor),scale);
                        ImGuiP.TablePopBackgroundChannel();
                        ImGui.EndTable();
                    }
                }
                DadUi.EndCard();
            }
            ImGui.EndTable();
        }
        ImGui.Spacing();
        ImGuiP.PushOverrideID(windowRootId);
        if (DadUi.Tile("Shopping List Wizard","Shopping List Wizard","Open the Shopping List Wizard to plan and gather materials for your runs.",MaterialIcon.Cart,DadPresentation.Compact?58:66,true)) plugin.OpenShoppingWizard();
        ImGui.PopID();
        ImGui.Spacing();
        if (DadUi.BeginCard("dad-home-guides"))
        {
            DadUi.IconHeading("Get Started with DAD","Follow these steps to set up and start using DAD. Click a card to learn more.",MaterialIcon.Sparkle,inlineSubtitle:true);
            ImGuiP.PushOverrideID(homeRootId);
            DrawHomeGuidedTasks();
            ImGui.PopID();DadUi.EndCard();
        }
        ImGui.Spacing();
        if (DadUi.BeginCard("dad-home-expert",DadPresentation.Compact?68:80))
        {
            var availableWidth=ImGui.GetContentRegionAvail().X;
            var spacing=ImGui.GetStyle().ItemSpacing.X;
            float headingWidth;
            using (UiText.Font(UiFontRole.BodyStrong)) headingWidth=MaterialText.Measure(UiText.T("Expert Shortcuts")).X+32*scale;
            headingWidth=Math.Max(headingWidth,Math.Max(230*scale,availableWidth*.3f));
            var buttonMinimum=new[]{"Plan a run","Schedules","Crew","Clients","Status"}.Max(label=>MathF.Ceiling(UiGui.IconButtonWidth(label)));
            var horizontal=availableWidth>=headingWidth+5*buttonMinimum+5*spacing;
            var buttonWidth=horizontal?MathF.Floor((availableWidth-headingWidth-5*spacing)/5):0;
            if (horizontal)
            {
                ImGui.BeginGroup();
                var headingOrigin=ImGui.GetCursorScreenPos();
                ImGui.Dummy(new Vector2(headingWidth,0));
                ImGui.SetCursorScreenPos(headingOrigin);
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+headingWidth);
            }
            DadUi.IconHeading("Expert Shortcuts","Jump directly to a specific area.",MaterialIcon.Wrench);
            if (horizontal) { ImGui.PopTextWrapPos();ImGui.EndGroup();ImGui.SameLine(); }
            ImGuiP.PushOverrideID(homeRootId);
            DrawHomeExpertShortcuts(buttonWidth/scale);
            ImGui.PopID();DadUi.EndCard();
        }
        ImGui.PopID();
    }

    private void DrawHomeGuidedTasks()
    {
        (DadGuideFlow Flow,string Title,string Detail,MaterialIcon Icon)[] flows=
        [
            (DadGuideFlow.NameDad,"Name DAD","Give your DAD a memorable name.",MaterialIcon.Edit),
            (DadGuideFlow.Coordinator,"Coordinator","Learn about the coordinator and how it manages your crew.",MaterialIcon.Crown),
            (DadGuideFlow.Client,"Client","Set up this character as a client.",MaterialIcon.Person),
            (DadGuideFlow.FirstPreset,"First Preset","Create your first preset for a run.",MaterialIcon.Document),
            (DadGuideFlow.Crew,"Crew","Add and manage your crew of DAD characters.",MaterialIcon.Group),
            (DadGuideFlow.Schedule,"Schedule","Set up schedules to run automatically.",MaterialIcon.Calendar),
            (DadGuideFlow.AutoParty,"AutoParty","Pair your DAD characters with AutoParty.",MaterialIcon.Link),
        ];
        var columns=ImGui.GetContentRegionAvail().X>=700*MaterialTheme.Metrics.Scale?2:1;
        using var geometry=new MaterialStyleScope();
        geometry.Style(ImGuiStyleVar.CellPadding,new Vector2(4,4)*MaterialTheme.Metrics.Scale);
        if (!ImGui.BeginTable("dad-home-guided-tasks",columns,ImGuiTableFlags.SizingStretchSame)) return;
        foreach (var entry in flows)
        {
            ImGui.TableNextColumn();
            var restricted=DadGuideReadiness.TryGetConnectionFlowRestriction(plugin,entry.Flow,out var restriction);
            ImGui.BeginDisabled(restricted);
            // Retain the original per-flow card's ID root without adding another visible card.
            ImGuiP.PushOverrideID(ImGui.GetID($"dad-home-guide-{entry.Flow}"));
            if (DadUi.Tile($"Open guide##dad-home-guide-open-{entry.Flow}",entry.Title,entry.Detail,entry.Icon,DadPresentation.GuideHeight)) plugin.OpenSetupWizard(entry.Flow);
            if (restricted && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) UiGui.SetTooltip(restriction);
            ImGui.PopID();
            ImGui.EndDisabled();
        }
        ImGui.EndTable();
    }

    private void DrawHomeExpertShortcuts(float logicalWidth=0)
    {
        (string Label,System.Action Open)[] actions=
        [
            ("Plan a run",()=>NavigateWithinMain(DadMainWindowTab.Presets,DadPresetsWindowTab.Planner)),
            ("Schedules",()=>NavigateWithinMain(DadMainWindowTab.Presets,DadPresetsWindowTab.Scheduler)),
            ("Crew",()=>NavigateWithinMain(DadMainWindowTab.Crew)),
            ("Clients",()=>NavigateWithinMain(DadMainWindowTab.Multiplayer)),
            ("Status",()=>NavigateToStatus(DadStatusWindowTab.CurrentActivity)),
        ];
        var actionsRootId = ImGui.GetID("dad-home-quick-actions");
        for (var index=0;index<actions.Length;index++)
        {
            var entry=actions[index];if (index>0) DadUi.SameLineIfFits(logicalWidth>0?logicalWidth:DadUi.IconButtonWidth(entry.Label));
            var id=index switch { 0=>"Open Plan##dad-home-plan",1=>"Open Schedules##dad-home-schedules",2=>"Manage Crew##dad-home-crew",3=>"View Clients##dad-home-clients",_=>"Open Status##dad-home-status" };
            ImGuiP.PushOverrideID(actionsRootId);
            ImGuiP.PushOverrideID(ImGui.GetID(id.Split("##",2)[1]));
            var icon=index switch { 0=>MaterialIcon.Document,1=>MaterialIcon.Calendar,2=>MaterialIcon.Group,3=>MaterialIcon.Person,_=>MaterialIcon.Chart };
            if (DadUi.IconAction(id,entry.Label,icon,logicalWidth)) entry.Open();
            ImGui.PopID();ImGui.PopID();
        }
    }

    private void NavigateWithinMain(DadMainWindowTab tab, DadPresetsWindowTab? presetsTab = null)
    {
        NormalizeNavigation(ref tab, ref presetsTab, out var statusTab);
        deferredMainTab = tab;
        deferredPresetsTab = presetsTab;
        deferredStatusTab = statusTab;
    }

    private void NavigateToStatus(DadStatusWindowTab statusTab)
    {
        deferredMainTab = DadMainWindowTab.Status;
        deferredPresetsTab = null;
        deferredStatusTab = statusTab;
    }

    private static void NormalizeNavigation(
        ref DadMainWindowTab tab,
        ref DadPresetsWindowTab? presetsTab,
        out DadStatusWindowTab? statusTab)
    {
        statusTab = tab == DadMainWindowTab.Status ? DadStatusWindowTab.CurrentActivity : null;
        if (tab != DadMainWindowTab.Presets || !presetsTab.HasValue)
            return;

        if (presetsTab == DadPresetsWindowTab.Queue)
        {
            tab = DadMainWindowTab.Status;
            presetsTab = null;
            statusTab = DadStatusWindowTab.QueueHistory;
        }
        else if (presetsTab == DadPresetsWindowTab.ActiveJob)
        {
            tab = DadMainWindowTab.Status;
            presetsTab = null;
            statusTab = DadStatusWindowTab.CurrentActivity;
        }
    }

    private void DrawMultiplayerTab(DadCharacterPool characterPool, DadVisibleRunState runState)
    {
        var participants = BuildVisibleParticipants(characterPool);
        DrawMultiplayerCompact(characterPool, runState, participants, GetActiveRun(runState));
    }

    private List<DadParticipantSnapshot> BuildVisibleParticipants(DadCharacterPool characterPool)
    {
        var participants = new List<DadParticipantSnapshot> { plugin.PresenceService.BuildSnapshotCopy() };
        participants.AddRange(characterPool.PeerTransport.KnownParticipants.Select(static participant => participant.Clone()));
        return participants
            .OrderBy(static participant => participant.ManagedAccountAlias, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static participant => participant.ActiveCharacterKey.Value, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static participant => participant.WorkerSessionId.Value, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void DrawStatusReadinessDetails(DadCharacterPool characterPool, DadVisibleRunState runState)
    {
        var localRun = runState.LocalRun;
        var authorityRun = runState.AuthorityRun;
        var authorityView = runState.AuthorityView;
        var xadbStatus = characterPool.XadbStatus;
        var peerTransport = characterPool.PeerTransport;
        var localParticipant = plugin.PresenceService.BuildSnapshotCopy();
        var participants = BuildVisibleParticipants(characterPool);
        var activeRun = GetActiveRun(runState);

        var authorityParticipant = authorityRun.Participants.FirstOrDefault(static participant => participant.IsAuthority)
                                  ?? participants.FirstOrDefault(candidate =>
                                      string.Equals(candidate.WorkerSessionId, authorityRun.AuthorityWorkerSessionId.ToString(), StringComparison.OrdinalIgnoreCase));
        var readyCount = participants.Count(static participant => participant.IsEligibleForRun);
        var postArReadyCount = participants.Count(static participant => participant.PostArReady);
        var staleCount = participants.Count(IsParticipantStale);
        var assignedParticipants = participants
            .Where(static participant => !string.IsNullOrWhiteSpace(participant.AssignedSlotId))
            .OrderBy(static participant => participant.AssignedSlotId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static participant => participant.WorkerSessionId.Value, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var leaseCount = authorityRun.Leases.Count;
        var partySnapshotCount = participants.Count(static participant => participant.Character.PartyRosterCount.HasValue);

        if (UiGui.SmallButton("Refresh local"))
            plugin.RefreshCharacterPoolFromShell();

        ImGui.SameLine();
        if (UiGui.SmallButton("Save local XADB"))
            plugin.SaveLocalCharacterToXadbFromShell();

        ImGui.SameLine();
        if (UiGui.SmallButton("Request peer snapshots"))
            plugin.RequestPeerSnapshotsFromShell();

        ImGui.SameLine();
        if (UiGui.SmallButton("Copy pool JSON"))
        {
            ImGui.SetClipboardText(plugin.CharacterIntelligenceService.GetCharacterPoolJson());
            plugin.PrintStatus("Copied Dad character pool JSON.");
        }

        DrawSectionHeader("Cancellation And Authority Summary", "Current runtime owner, cancellation state, and visible run truth.");
        DrawStatusRow("Operator phase", FormatPhaseForDisplay(activeRun));
        DrawStatusRow("Authority view", $"{authorityView.StateText} | {authorityView.ClientPerspectiveText}");
        DrawStatusRow("Authority timeline", authorityView.TimelineText);
        DrawStatusRow("Authority freshness", authorityView.FreshnessText);
        DrawStatusRow("Authority owner", authorityView.OwnershipText);
        DrawStatusRow("Authority status", DadStatusText.FormatAuthorityStatus(
            authorityParticipant?.WorkerRole ?? peerTransport.AuthorityRole,
            authorityRun.AuthorityWorkerSessionId,
            authorityRun.AuthorityEndpoint,
            authorityRun.AuthorityMode));
        DrawStatusRow("Visible run", $"{activeRun.Status} / {activeRun.Phase} / {activeRun.ModuleId}");
        DrawStatusRow("Cancellation", activeRun.CancellationState.ToString());
        DrawStatusRow("Task payload", activeRun.Request?.DescribeRequestedWork() ?? authorityView.PayloadText);
        DrawDutySupportRuntimeSection(activeRun);

        DrawSectionHeader("Readiness And Freshness", "Participant readiness, heartbeat freshness, and snapshot coverage.");
        DrawStatusRow("XADB local", xadbStatus.Availability);
        DrawStatusRow("Last save", FormatTime(xadbStatus.LastSaveUtc));
        DrawStatusRow("Snapshot version", xadbStatus.SnapshotVersion?.ToString(UiText.Current.Culture) ?? "?");
        DrawStatusRow("Snapshot quality", string.IsNullOrWhiteSpace(xadbStatus.SnapshotQuality) ? "(unknown)" : xadbStatus.SnapshotQuality);
        DrawStatusRow("Peer transport", peerTransport.Availability);
        DrawStatusRow("Connected peers", peerTransport.ConnectedPeerCount.ToString(UiText.Current.Culture));
        DrawStatusRow("Last peer request", FormatTime(peerTransport.LastRequestUtc));
        DrawStatusRow("Configured endpoint", FormatText(peerTransport.ConfiguredEndpoint, "(none)"));
        DrawStatusRow("Advertised endpoint", FormatText(peerTransport.AdvertisedEndpoint, "(none)"));
        DrawStatusRow("Listener", FormatText(peerTransport.ListenerEndpoint, "(none)"));
        DrawStatusRow("LAN secret", $"{(peerTransport.SharedSecretRequired ? "required" : "loopback optional")} | configured {(peerTransport.SharedSecretConfigured ? "yes" : "no")}");
        if (!string.IsNullOrWhiteSpace(peerTransport.LastAuthOrProtocolError))
            DrawStatusRow("Auth/protocol", peerTransport.LastAuthOrProtocolError);
        DrawStatusRow("Roster publish", $"epoch {FormatText(peerTransport.HubRosterPublishEpochId, "(none)")} | generation {peerTransport.HubRosterPublishGeneration.ToString(UiText.Current.Culture)}");
        DrawStatusRow("Hub roster", $"{peerTransport.PublishedParticipantCount.ToString(UiText.Current.Culture)} published | {peerTransport.KnownParticipantCount.ToString(UiText.Current.Culture)} known");
        DrawStatusRow("Transport queues", $"{peerTransport.PendingTransportEventCount.ToString(UiText.Current.Culture)} event(s) | {peerTransport.PendingOutboundOperationCount.ToString(UiText.Current.Culture)} outbound");
        DrawStatusRow("Last publish", $"{FormatTime(peerTransport.LastRosterPublishUtc)} | {FormatText(peerTransport.LastRosterPublishReason, "(none)")}");
        if (peerTransport.CoalescedRosterPublishCount > 0)
            DrawStatusRow("Coalesced publishes", peerTransport.CoalescedRosterPublishCount.ToString(UiText.Current.Culture));
        if (!string.IsNullOrWhiteSpace(peerTransport.LastTransportTimeoutSummary))
            DrawStatusRow("Transport timeout", peerTransport.LastTransportTimeoutSummary);
        DrawStatusRow("Participants discovered", participants.Count.ToString(UiText.Current.Culture));
        DrawStatusRow("Eligible for run", readyCount.ToString(UiText.Current.Culture));
        DrawStatusRow("Post-AR ready", postArReadyCount.ToString(UiText.Current.Culture));
        DrawStatusRow("Stale heartbeats", staleCount.ToString(UiText.Current.Culture));
        DrawStatusRow("Assigned slots", assignedParticipants.Count.ToString(UiText.Current.Culture));
        DrawStatusRow("Active leases", leaseCount.ToString(UiText.Current.Culture));

        DrawSectionHeader("Participant Table", "Runtime coordination view of workers, assignments, and current readiness.");
        if (participants.Count == 1 && !participants[0].IsAuthority && !participants[0].IsAvailable)
        {
            DrawMutedNotice("No Dad workers discovered yet.");
        }
        else if (ImGui.BeginTable("dad-participant-status", 10, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Role / owner");
            ImGui.TableSetupColumn("Account");
            ImGui.TableSetupColumn("Character");
            ImGui.TableSetupColumn("Assignment");
            ImGui.TableSetupColumn("Claim / lease");
            ImGui.TableSetupColumn("Eligibility");
            ImGui.TableSetupColumn("Fresh");
            ImGui.TableSetupColumn("Party");
            ImGui.TableSetupColumn("Worker");
            ImGui.TableSetupColumn("Status");
            UiGui.TableHeadersRow();

            foreach (var participant in participants)
            {
                var participantCharacter = ResolveParticipantCharacter(characterPool, participant);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(DadStatusText.FormatParticipantOwner(participant));
                ImGui.TableNextColumn();
                MaterialText.Text(FormatOperatorAccountLabel(participant.ManagedAccountAlias, participant.ManagedAccountKey.ToString()));
                ImGui.TableNextColumn();
                MaterialText.Text(FormatOperatorCharacterKey(participant.ActiveCharacterKey.ToString(), "(unknown)"));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(string.IsNullOrWhiteSpace(participant.AssignedSlotId) ? "(unassigned)" : participant.AssignedSlotId);
                ImGui.TableNextColumn();
                UiGui.TextUnformatted($"{participant.ClaimState} / {participant.LeaseState}");
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(participant.PostArReady ? "post-AR eligible" : participant.IsEligibleForRun ? "eligible / connected" : "waiting");
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(FormatParticipantFreshness(participant, participantCharacter));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(participantCharacter == null ? "-" : FormatParty(participantCharacter));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(participant.WorkerSessionId.ToString());
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(FormatOperatorText(FormatParticipantStatus(participant), "(none)"));
            }

            ImGui.EndTable();
        }

        DrawSectionHeader("Assignment / Slot State", "Slot ownership and participant assignment truth from current runtime models.");
        if (assignedParticipants.Count == 0)
        {
            if (activeRun.Status == DadRunStatus.Idle)
                DrawMutedNotice("No active slot assignments.");
            else
                DrawPlaceholderNotice("Placeholder: slot assignment rows will populate when runtime lane state issues assignments.");
        }
        else if (ImGui.BeginTable("dad-participant-assignments", 7, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Slot");
            ImGui.TableSetupColumn("Account");
            ImGui.TableSetupColumn("Character");
            ImGui.TableSetupColumn("Worker");
            ImGui.TableSetupColumn("State");
            ImGui.TableSetupColumn("Claim");
            ImGui.TableSetupColumn("Lease");
            UiGui.TableHeadersRow();

            foreach (var participant in assignedParticipants)
            {
                var participantCharacter = ResolveParticipantCharacter(characterPool, participant);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(participant.AssignedSlotId);
                ImGui.TableNextColumn();
                MaterialText.Text(FormatOperatorAccountLabel(participant.ManagedAccountAlias, participant.ManagedAccountKey.ToString()));
                ImGui.TableNextColumn();
                MaterialText.Text(FormatOperatorCharacterKey(participant.ActiveCharacterKey.ToString(), "(unknown)"));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(participant.WorkerSessionId.ToString());
                ImGui.TableNextColumn();
                UiGui.TextUnformatted($"{participant.State} | {FormatParticipantFreshness(participant, participantCharacter)}");
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(participant.ClaimState.ToString());
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(participant.LeaseState.ToString());
            }

            ImGui.EndTable();
        }

        DrawSectionHeader("Claim / Lease State", "Authority lease records only. Placeholder rows mark missing backend projections.");
        if (authorityRun.Leases.Count == 0)
        {
            if (activeRun.Status == DadRunStatus.Idle)
                DrawMutedNotice("No active leases.");
            else
                DrawPlaceholderNotice("Placeholder: lease detail appears once this run emits authority lease records.");
        }
        else if (ImGui.BeginTable("dad-lease-state", 7, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Slot");
            ImGui.TableSetupColumn("Account");
            ImGui.TableSetupColumn("Character");
            ImGui.TableSetupColumn("Worker");
            ImGui.TableSetupColumn("Issued");
            ImGui.TableSetupColumn("Expires");
            ImGui.TableSetupColumn("Summary");
            UiGui.TableHeadersRow();

            foreach (var lease in authorityRun.Leases.OrderBy(static lease => lease.SlotId, StringComparer.OrdinalIgnoreCase))
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(lease.SlotId);
                ImGui.TableNextColumn();
                MaterialText.Text(FormatOperatorAccountLabel("Account", lease.AssignedAccountKey.ToString()));
                ImGui.TableNextColumn();
                MaterialText.Text(FormatOperatorCharacterKey(lease.AssignedCharacterKey.ToString(), "(none)"));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(lease.OwningWorkerSessionId.ToString());
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(FormatTime(lease.IssuedUtc));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(FormatTime(lease.ExpiresUtc));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(FormatOperatorText(FormatText(lease.Summary, lease.State.ToString()), "(none)"));
            }

            ImGui.EndTable();
        }

        DrawSectionHeader("Party Verification Summary", "Use existing local party truth first; mark missing distributed verification as placeholder.");
        DrawStatusRow("PartyList", Plugin.PartyList.Length.ToString(UiText.Current.Culture));
        DrawStatusRow("Local participant", $"{localParticipant.State} | slot {FormatText(localParticipant.AssignedSlotId, "(none)")}");
        DrawStatusRow("Local character party", localParticipant.Character.ContentId == 0
            ? "(unknown)"
            : $"{FormatParty(localParticipant.Character)} | {FormatText(localParticipant.Character.TerritoryName, "unknown")}");
        DrawStatusRow("Worker snapshots with party data", partySnapshotCount.ToString(UiText.Current.Culture));
        DrawPlaceholderNotice("Placeholder: distributed party verification summary is not implemented yet. Current view uses PartyList/ObjectTable local truth plus worker snapshot party counts only.");
    }

    private void DrawMultiplayerCompact(
        DadCharacterPool characterPool,
        DadVisibleRunState runState,
        IReadOnlyList<DadParticipantSnapshot> participants,
        DadRunResult activeRun)
    {
        var configuration = plugin.Configuration;
        var profile = plugin.ConfigManager.GetActiveConfig();
        var transport = characterPool.PeerTransport;
        var readyCount = participants.Count(static participant => participant.IsEligibleForRun);
        var staleCount = participants.Count(IsParticipantStale);
        var assignedCount = participants.Count(static participant => !string.IsNullOrWhiteSpace(participant.AssignedSlotId));
        var endpoint = configuration.RunAsServerDad
            ? $"{configuration.ServerListenHost}:{configuration.ServerListenPort}"
            : $"{configuration.ServerDadHost}:{configuration.ServerDadPort}";
        var firstBlocker = !configuration.PluginEnabled
            ? "DAD is disabled."
            : !profile.Enabled
                ? "This character is not allowed."
                : transport.SharedSecretRequired && !transport.SharedSecretConfigured
                    ? "The LAN shared secret is missing."
                    : configuration.RunAsServerDad
                        ? string.IsNullOrWhiteSpace(transport.ListenerEndpoint)
                            ? "The Coordinator listener is not ready."
                            : transport.ConnectedPeerCount == 0 ? "No Client is connected yet." : string.Empty
                        : !transport.AuthorityRoutable && !plugin.HasServerDadAuthority()
                            ? FormatText(transport.LastAuthOrProtocolError, "The Coordinator authority is not authenticated or routable.")
                            : string.Empty;
        var nextAction = string.IsNullOrWhiteSpace(firstBlocker)
            ? "Connection is ready. Build or review the crew and preset."
            : firstBlocker;

        DadUi.Heading("CLIENTS", "Understand this client's role, route, security, connected crew, and first required action.");
        if (DadUi.Button(configuration.RunAsServerDad ? "Guide: Coordinator setup" : "Guide: Client connection", DadUiTone.Accent))
            plugin.OpenSetupWizard(configuration.RunAsServerDad ? DadGuideFlow.Coordinator : DadGuideFlow.Client);

        DrawSectionHeader("Connection", "The normal operator view; raw transport counters stay under /dad debug.");
        DrawStatusRow("Role", configuration.RunAsServerDad ? "Coordinator" : "Client");
        DrawStatusRow("Endpoint", endpoint);
        DrawStatusRow("Connection", FormatText(transport.ConnectionStatus, transport.Availability));
        DrawStatusRow("Security", transport.SharedSecretRequired
            ? transport.SharedSecretConfigured ? "LAN secret configured" : "LAN secret missing"
            : "Loopback; secret optional");
        DrawStatusRow("Connected clients", transport.ConnectedPeerCount.ToString(UiText.Current.Culture));
        DrawStatusRow("First blocker", FormatText(firstBlocker, "None"));
        DrawStatusRow("Next action", nextAction);
        DrawHomeParticipantCards(characterPool, showDetails: false);
        if (!UiGui.CollapsingHeader("Technical details")) return;
        DrawStatusRow("Authority", $"{runState.AuthorityView.StateText} | {runState.AuthorityView.FreshnessText}");
        DrawStatusRow("Visible run", activeRun.Status == DadRunStatus.Idle
            ? "Idle."
            : $"{activeRun.ModuleId} | {FormatPhaseForDisplay(activeRun)} | {activeRun.Status}");
        DrawStatusRow("Participants", $"{participants.Count} discovered | {readyCount} eligible | {assignedCount} assigned | {staleCount} stale");
        DrawStatusRow("First blocker", FormatText(firstBlocker, "None"));
        DrawStatusRow("Next action", nextAction);

        if (!string.IsNullOrWhiteSpace(activeRun.BlockedReason))
            DrawStatusRow(DadOperatorPhaseText.HasBlockingFailure(activeRun) ? "Blocker" : "Runtime note", activeRun.BlockedReason);

        DrawSectionHeader("Connected crew", "Account, character, and player-facing readiness for each visible participant.");
        if (participants.Count == 0)
        {
            DrawMutedNotice("No participants discovered. Open the connection guide to resolve the first route or security blocker.");
        }
        else if (ImGui.BeginTable("dad-clients-compact", 4, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Account");
            ImGui.TableSetupColumn("Character");
            ImGui.TableSetupColumn("Readiness");
            ImGui.TableSetupColumn("Status");
            UiGui.TableHeadersRow();
            foreach (var participant in participants)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                MaterialText.Text(FormatOperatorAccountLabel(participant.ManagedAccountAlias, participant.ManagedAccountKey.Value));
                ImGui.TableNextColumn();
                MaterialText.Text(FormatOperatorCharacterKey(participant.ActiveCharacterKey.Value, "(unknown)"));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(participant.IsEligibleForRun ? "Eligible" : participant.PostArReady ? "Post-AR ready" : "Waiting");
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(FormatText(participant.StatusText, participant.State.ToString()));
            }
            ImGui.EndTable();
        }

        DrawDutySupportRuntimeSection(activeRun);
    }

    private void DrawSchedulesTab(DadVisibleRunState runState)
    {
        DadUi.Heading("SCHEDULES", "Build an ordered chain, choose its cadence, then dry-run or start it deliberately.");
        if (DadUi.Button("Schedule Wizard", DadUiTone.Accent))
            plugin.OpenSetupWizard(DadGuideFlow.Schedule);
        ImGui.SameLine();
        UiGui.TextDisabled("Create, order, set cadence, validate, and dry-run with guidance.");
        DrawScheduleBuilderTab(runState);
    }

    private void DrawStatusTab(
        DadCharacterPool characterPool,
        DadVisibleRunState runState,
        CharacterConfig profile,
        DadRunResult displayRun)
    {
        DadUi.Heading("STATUS", "Follow live work, inspect durable history, and resolve detailed readiness in one place.");
        using var tabLineHeight=MaterialText.PushLineHeight(new[]{"Current Activity","Queue & History","Readiness"}.Select(UiText.T).ToArray());
        if (!ImGui.BeginTabBar("dad-status-tabs"))
            return;

        if (UiGui.BeginTabItem("Current Activity", BuildStatusTabFlags(DadStatusWindowTab.CurrentActivity)))
        {
            DrawCurrentActivitySummary(runState, profile, displayRun);
            DrawHomeParticipantCards(characterPool);
            DrawActiveScheduleStatus(plugin.SchedulerService.GetScheduleSnapshot());
            DrawCrewActiveJobSection();
            if (plugin.Configuration.DebugUiEnabled)
                DrawStatusCurrentActivityDetails(runState, profile, displayRun);
            ImGui.EndTabItem();
        }

        if (UiGui.BeginTabItem("Queue & History", BuildStatusTabFlags(DadStatusWindowTab.QueueHistory)))
        {
            DrawCrewQueueSection();
            DrawRunHistory();
            DrawScheduleRecentResults(plugin.SchedulerService.GetScheduleSnapshot(), string.Empty);
            ImGui.EndTabItem();
        }

        if (UiGui.BeginTabItem("Readiness", BuildStatusTabFlags(DadStatusWindowTab.Readiness)))
        {
            DrawStatusReadiness(characterPool, runState, profile);
            ImGui.EndTabItem();
        }

        ImGui.EndTabBar();
    }

    private void DrawCurrentActivitySummary(
        DadVisibleRunState runState,
        CharacterConfig profile,
        DadRunResult displayRun)
    {
        var activeRun = displayRun;
        DrawSectionHeader("Visible DAD run", "Current authority-aligned run state and the first operator action.");
        DrawStatusRow("Operator phase", FormatPhaseForDisplay(activeRun));
        DrawStatusRow("Run", activeRun.Status == DadRunStatus.Idle
            ? "Idle"
            : $"{activeRun.Status} / {activeRun.Phase} / {activeRun.ModuleId}");
        DrawStatusRow("Summary", BuildActiveRunKeyStatus(activeRun));
        if (!string.IsNullOrWhiteSpace(activeRun.ActiveTaskName))
            DrawStatusRow("Active task", $"{activeRun.ActiveTaskIndex}/{Math.Max(1, activeRun.TotalTaskCount)} {activeRun.ActiveTaskName} | {FormatText(activeRun.ActiveTaskStatus, activeRun.Summary)}");
        if (DadOperatorPhaseText.HasBlockingFailure(activeRun))
            DrawStatusRow("First blocker", FormatText(activeRun.BlockedReason, activeRun.FailureReason));
        DrawStatusRow("Next action", BuildOverviewNextAction(runState, profile, displayRun));
        DrawDutySupportRuntimeSection(activeRun);
    }

    private void DrawActiveScheduleStatus(DadScheduleSnapshot snapshot)
    {
        var activeRun = snapshot.ActiveRun;
        DrawSectionHeader("Schedule runner", "Live schedule progress and cancellation; terminal history is under Queue & History.");
        if (!activeRun.IsActive)
        {
            DrawMutedNotice(FormatText(activeRun.Summary, "No active schedule run."));
            return;
        }

        DrawStatusRow("Running now", DadScheduleCursorFormatter.Format(activeRun, snapshot.Schedules));
        DrawStatusRow("State", $"{activeRun.Status} / {activeRun.Phase}");
        DrawStatusRow("Progress", $"{activeRun.CompletedEntryExecutions}/{activeRun.TotalEntryExecutions} preset run(s)");
        DrawScheduleTiming(activeRun, plugin.SchedulerService.GetRecentSchedulerResults(), snapshot.GeneratedAtUtc);
        if (!string.IsNullOrWhiteSpace(activeRun.BlockedReason))
            DrawStatusRow("Blocker", activeRun.BlockedReason);
        if (DadUi.Button("Cancel active schedule", DadUiTone.Danger))
            plugin.CancelScheduleRunFromShell("Schedule cancelled from Status / Current Activity.");
    }

    private static void DrawScheduleTiming(
        DadScheduleRunState run,
        IEnumerable<DadScheduledCrewJobResult> schedulerHistory,
        DateTime nowUtc)
    {
        var elapsed = DadScheduleRules.GetElapsed(run, nowUtc);
        var timing = DadScheduleRules.GetCompletedPresetTiming(run, schedulerHistory);
        DrawStatusRow("Schedule elapsed (including pauses)", elapsed.HasValue ? FormatSchedulerElapsed(elapsed.Value) : "-");
        DrawStatusRow("Average preset duration", timing.AverageDuration.HasValue
            ? UiText.F("{0} | {1} completed preset(s) in retained history", FormatSchedulerElapsed(timing.AverageDuration.Value), timing.SampleCount)
            : "No completed presets in retained history.");
    }

    private void DrawStatusReadiness(
        DadCharacterPool characterPool,
        DadVisibleRunState runState,
        CharacterConfig profile)
    {
        var participants = BuildVisibleParticipants(characterPool);
        DrawMultiplayerCompact(characterPool, runState, participants, GetActiveRun(runState));

        var plannerOptions = plugin.PlannerOptions;
        var plannerSnapshot = plugin.GetPlannerUiSnapshot(runState);
        var requestPreview = plannerSnapshot.RequestPreview;
        var plannerPreview = requestPreview.PlannerPreview;
        var plannerLocked = IsPlannerLocked(runState);
        DrawPlannerLaneSummarySection(plannerPreview, requestPreview, runState, debugUi: true);
        DrawStatusRow(
            "Finish actions",
            BuildCompletionActionsSummary(requestPreview.ContractPreview.CompletionActions ?? plugin.Configuration.CompletionActions));
        DrawPlannerRosterSummarySection(plannerPreview, runState, debugUi: true);
        DrawPlannerValidationSection(plannerPreview, requestPreview);
        DrawSchedulerReadinessDetails(plannerSnapshot.SchedulerPreview);

        if (!plugin.Configuration.DebugUiEnabled)
            return;

        DrawStatusDebugTools(characterPool, runState, profile);
        DrawStatusReadinessDetails(characterPool, runState);
        DrawStatusPlannerAdvancedInputs(plannerSnapshot, plannerOptions, plannerPreview, plannerLocked);
        DrawPlannerDetailsSection(plannerSnapshot, plannerOptions, plannerPreview, requestPreview, runState, plannerLocked);
    }

    private void DrawSchedulerReadinessDetails(DadSchedulerPreview schedulerPreview)
    {
        var state = plugin.SchedulerService.CurrentState;
        DrawSectionHeader("Scheduler readiness", "Per-slot wake, relog, and preparation stages kept out of the task-focused Plan page.");
        DrawStatusRow("Preview", schedulerPreview.StatusSummary);
        DrawStatusRow("State", state.Summary);
        foreach (var slot in state.Slots)
            DrawStatusRow($"{slot.SlotId} stage", FormatSchedulerSlotStage(slot, state));
    }

    private void DrawStatusDebugTools(
        DadCharacterPool characterPool,
        DadVisibleRunState runState,
        CharacterConfig profile)
    {
        var configuration = plugin.Configuration;
        var localRun = runState.LocalRun;
        var authorityRun = runState.AuthorityRun;
        var canStartLocalDemo = CanStartLocalDemo(profile, localRun);
        var canStartRemoteDemo = canStartLocalDemo &&
                                 !configuration.LocalOnlyModeEnabled &&
                                 plugin.HasServerDadAuthority() &&
                                 !Plugin.IsBusy(authorityRun);
        DrawSectionHeader("Debug actions and raw diagnostics", "Shown only while /dad debug is enabled.");
        var dtrEnabled = configuration.DtrBarEnabled;
        if (UiGui.Checkbox("DTR Bar", ref dtrEnabled))
        {
            configuration.DtrBarEnabled = dtrEnabled;
            configuration.Save();
            plugin.UpdateDtrBar();
        }
        ImGui.SameLine();
        var allowIpcStarts = profile.AllowIpcStarts;
        if (UiGui.Checkbox("Allow DAD starts", ref allowIpcStarts))
            plugin.ConfigManager.UpdateActiveConfig(active => active.AllowIpcStarts = allowIpcStarts);
        ImGui.SameLine();
        var localOnlyMode = configuration.LocalOnlyModeEnabled;
        if (UiGui.Checkbox("Local-only mode", ref localOnlyMode))
        {
            configuration.LocalOnlyModeEnabled = localOnlyMode;
            configuration.Save();
        }
        ImGui.SameLine();
        if (DadUi.Button("Status to chat"))
            plugin.PrintStatusReport();

        DrawDemoButton("Run local demo", canStartLocalDemo, plugin.StartLocalDemoRunFromShell);
        ImGui.SameLine();
        DrawDemoButton("Run server demo", canStartRemoteDemo, plugin.StartServerDemoRunFromShell);
        ImGui.SameLine();
        DrawDemoButton("Run Daily Roulette demo", canStartRemoteDemo, plugin.StartDailyMsqDemoRunFromShell);
        ImGui.SameLine();
        DrawDemoButton("Run commend demo", canStartRemoteDemo, plugin.StartCommendationDemoRunFromShell);
        var rouletteDiagnostic = plugin.RouletteRewardProbeService.GetDiagnosticStatus();
        var dadOtherwiseIdle =
            !IsPlannerLocked(runState) &&
            !plugin.SchedulerService.CurrentState.IsActive;
        ImGui.BeginDisabled(!dadOtherwiseIdle || rouletteDiagnostic.IsPending);
        if (DadUi.Button("Log Duty Roulette reward states"))
        {
            if (!plugin.RouletteRewardProbeService.TryStartDiagnostic(dadOtherwiseIdle, out var diagnosticFailure))
                plugin.PrintStatus(diagnosticFailure);
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        UiGui.TextDisabled(rouletteDiagnostic.Summary);
        DrawAlliancePartyFinderDebug();
        var dutyIpc = plugin.DutyIpcService.GetStatus();
        DrawStatusRow("Name privacy", plugin.KrangleService.BuildStatus(characterPool));
        DrawStatusRow("Duty IPC", FormatDutyIpcStatus(dutyIpc));
        DrawStatusRow("Duty IPC ADS maturity", dutyIpc.LastAdsMaturity);
        DrawStatusRow("Duty IPC registration", $"{(dutyIpc.Registered ? "Registered" : FormatText(dutyIpc.RegistrationState, "Not registered"))} | mode {dutyIpc.LastMode}");
        DrawStatusRow("Duty IPC probe", dutyIpc.LastContentHasPathResult.HasValue
            ? $"territory {dutyIpc.LastContentHasPathTerritoryType} | result {dutyIpc.LastContentHasPathResult.Value} | candidates {dutyIpc.LastContentHasPathCandidateCount} / compatible {dutyIpc.LastContentHasPathCompatibleCandidateCount} | blocker {FormatText(dutyIpc.LastContentHasPathBlocker, "(none)")}"
            : "No ContentHasPath probe observed yet.");
        DrawStatusRow("Duty IPC run", $"run {FormatText(dutyIpc.LastRunId, "(none)")} | territory {dutyIpc.LastTerritoryType} | bare mode {dutyIpc.LastBareMode} | failure {FormatText(dutyIpc.LastFailure, "(none)")}");
        DrawStatusRow("Duty IPC cleanup", $"{dutyIpc.LastCleanupResult} | {FormatTime(dutyIpc.LastCleanupUtc)} | failed commands {(dutyIpc.LastCleanupFailedCommands.Count == 0 ? "(none)" : string.Join(", ", dutyIpc.LastCleanupFailedCommands))}");
        DrawStatusRow("Character pool", characterPool.LastSummary);
        DrawStatusRow("XADB", characterPool.XadbStatus.LastStatus);
        DrawStatusRow("Peer transport", characterPool.PeerTransport.LastRequestStatus);
        DrawStatusRow("Transport protocol", characterPool.PeerTransport.ProtocolVersion.ToString(UiText.Current.Culture));
    }

    private void DrawAlliancePartyFinderDebug()
    {
        var selectedGroup = plugin.GetSelectedPlannerGroup();
        var plannerPreview = plugin.BuildPlannerPreview();
        var live = plugin.AlliancePartyFinderService.GetStatus();
        var preflight = plugin.AlliancePartyFinderService.Preview(selectedGroup, plannerPreview);
        var display = DadAlliancePartyFinderCreatePreflight.SelectLocalDisplay(live, preflight);

        DrawSectionHeader(
            "Alliance Party Finder",
            "Debug-only preset formation through one private Labyrinth listing. Recruitment closes without queueing or disbanding.");
        DrawStatusRow("Preset", selectedGroup?.DisplayName ?? "(select a concrete preset)");
        DrawStatusRow(
            "Assignments",
            $"A {preflight.Validation.AllianceACount}/8 | B {preflight.Validation.AllianceBCount}/8 | " +
            $"C {preflight.Validation.AllianceCCount}/8 | D {preflight.Validation.AllianceDCount}/8 | " +
            $"E {preflight.Validation.AllianceECount}/8 | F {preflight.Validation.AllianceFCount}/8 | " +
            $"G {preflight.Validation.AllianceGCount}/8 | total {preflight.Validation.TotalCount}");
        DrawStatusRow("Validation", preflight.Validation.Summary);
        DrawStatusRow(
            "Create readiness",
            preflight.CreatePreflightReady
                ? "Ready on this Dad Coordinator."
                : preflight.CreatePreflightBlocker);
        if (display.CreateRejected)
            DrawStatusRow("Last Create attempt", $"Rejected: {display.Summary}");
        DrawStatusRow("Host / state", string.IsNullOrWhiteSpace(display.LeaderName)
            ? display.State.ToString()
            : $"{display.LeaderName} @ {display.LeaderWorld} | {display.State}");
        DrawStatusRow(
            "PF owner handle (diagnostic)",
            display.ListingId == 0
                ? "(none)"
                : display.ListingId.ToString(UiText.Current.Culture));
        DrawStatusRow("Private passcode", display.Passcode is >= 1000 and <= 9999
            ? display.Passcode.ToString("0000", UiText.Current.Culture)
            : "(generated on Create party)");
        if (!string.IsNullOrWhiteSpace(display.CreateStage))
        {
            DrawStatusRow("Create stage", display.CreateStage);
            DrawStatusRow("Create attempt", display.CreateAttempt.ToString(UiText.Current.Culture));
            DrawStatusRow("Create retry / observation deadline", display.CreateNextRetryUtc.HasValue
                ? display.CreateNextRetryUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", UiText.Current.Culture)
                : "(none)");
            DrawStatusRow("Create elapsed", $"{display.CreateElapsedMilliseconds:N0} ms");
            DrawStatusRow(
                "Create publication",
                $"active status {display.CreateActiveRecruitment} | " +
                $"editor visible {display.CreateEditorVisible} | " +
                $"Submit dispatched {display.CreateSubmitDispatched}");
            DrawStatusRow(
                "Configuration target",
                string.IsNullOrWhiteSpace(display.CreateConfigurationTarget)
                    ? "(none)"
                    : display.CreateConfigurationTarget);
            DrawStatusRow(
                "Observed PF settings",
                string.IsNullOrWhiteSpace(display.CreateObservedSettings)
                    ? "(not sampled)"
                    : display.CreateObservedSettings);
            DrawStatusRow("Last create error", string.IsNullOrWhiteSpace(display.CreateLastError)
                ? "(none)"
                : display.CreateLastError);
        }
        DrawStatusRow("Recruitment", display.Summary);

        var canCreate = preflight.CreatePreflightReady;
        ImGui.BeginDisabled(!canCreate);
        if (DadUi.Button("Create party", DadUiTone.Accent))
        {
            var result = plugin.AlliancePartyFinderService.CreateParty(selectedGroup, plannerPreview);
            plugin.PrintStatus(result.Summary);
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        var canStop = DadAlliancePartyFinderRules.CanStop(live);
        ImGui.BeginDisabled(!canStop);
        if (DadUi.Button("Stop PF", DadUiTone.Danger))
        {
            plugin.AlliancePartyFinderService.Stop(
                "Stopped from the Alliance Party Finder debug controls.");
            plugin.PrintStatus(
                plugin.AlliancePartyFinderService.GetStatus().Summary);
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        var canGrab = DadAlliancePartyFinderRules.CanGrabDads(live);
        ImGui.BeginDisabled(!canGrab);
        if (DadUi.Button("Grab dads", DadUiTone.Accent))
        {
            var result = plugin.AlliancePartyFinderService.GrabDads();
            plugin.PrintStatus(result.Summary);
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (DadUi.Button("Check PFs", DadUiTone.Neutral))
            _ = PrintPartyFinderDiagnosticsAsync();

        foreach (var result in display.Results
                     .OrderBy(static result => result.ExpectedAlliance)
                     .ThenBy(static result => result.TargetCharacterName, StringComparer.OrdinalIgnoreCase))
        {
            DrawStatusRow(
                $"{result.ExpectedAlliance} {FormatText(result.TargetCharacterName, result.TargetCharacterKey.Value)}",
                $"attempt {result.Attempt} | {result.ResultKind}/{result.State} | observed {result.ObservedAlliance} | {result.Summary}");
        }
    }

    private async Task PrintPartyFinderDiagnosticsAsync()
    {
        try
        {
            var message = await plugin.AlliancePartyFinderService
                .CheckPartyFinderDiagnosticsAsync()
                .ConfigureAwait(false);
            await Plugin.Framework
                .RunOnFrameworkThread(() => plugin.PrintStatus(message))
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            try
            {
                await Plugin.Framework
                    .RunOnFrameworkThread(
                        () => plugin.PrintStatus(
                            $"Party Finder diagnostics failed: {exception.Message}"))
                    .ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    private void DrawStatusPlannerAdvancedInputs(
        DadPlannerUiSnapshot plannerSnapshot,
        DadPresetPlannerOptions plannerOptions,
        DadActivityPreset plannerPreview,
        bool plannerLocked)
    {
        if (!UiGui.TreeNode("Advanced planner authority and roster filters"))
            return;

        ImGui.BeginDisabled(plannerLocked);
        DrawPlannerOperatorModeSelector(plannerOptions);
        ImGui.SameLine();
        DrawPlannerAccountFilterSelector(plannerSnapshot.AccountOptions, plannerOptions, plannerPreview.AccountFilterSummary);
        DrawPlannerTransportOwnerSelector(plannerOptions);
        ImGui.SameLine();
        DrawPlannerQueueAuthoritySelector(plannerOptions);

        var selectedGroup = plugin.GetSelectedPlannerGroup();
        if (selectedGroup != null)
        {
            if (UiGui.SmallButton("Refresh group slots from current planner"))
            {
                plugin.ReplaceSelectedPlannerGroupSlotsFromCurrentPreview();
                plugin.PrintStatus($"Updated preset '{selectedGroup.DisplayName}' slots from current preview.");
            }
            DrawPlannerGroupScheduleControls(selectedGroup);
        }

        var connectedOnly = plannerOptions.ConnectedOnly;
        if (UiGui.Checkbox("Connected only", ref connectedOnly))
        {
            plannerOptions.ConnectedOnly = connectedOnly;
            plugin.SavePlannerOptions();
        }
        ImGui.SameLine();
        var sameDatacenterOnly = plannerOptions.SameDatacenterOnly;
        if (UiGui.Checkbox("Same datacenter", ref sameDatacenterOnly))
        {
            plannerOptions.SameDatacenterOnly = sameDatacenterOnly;
            plugin.SavePlannerOptions();
        }
        ImGui.SameLine();
        var allowStale = plannerOptions.AllowStaleForPlanning;
        if (UiGui.Checkbox("Allow stale for planning", ref allowStale))
        {
            plannerOptions.AllowStaleForPlanning = allowStale;
            plugin.SavePlannerOptions();
        }
        ImGui.EndDisabled();
        ImGui.TreePop();
    }

    private void DrawCrewTab(DadCharacterPool characterPool, DadVisibleRunState runState)
    {
        var rosterSnapshot = plugin.RosterCatalogService.GetUiSnapshot();
        var catalog = rosterSnapshot.Catalog;
        var activeRows = catalog.Characters.Where(static row => row.Visibility == DadRosterVisibility.Active).ToList();
        var blockerCount = activeRows.Count(static row => row.AccountKey.IsEmpty || row.IsStale || row.NeedsRosterUpdate);
        DadUi.Heading("CREW", "Manage the accounts and characters DAD can use.");
        if (DadUi.Button("Guide: Build the Crew", DadUiTone.Accent))
            plugin.OpenSetupWizard(DadGuideFlow.Crew);
        ImGui.SameLine();
        DadUi.Badge(blockerCount == 0 && activeRows.Count > 0 ? "Roster ready" : $"{blockerCount} roster blocker(s)",
            blockerCount == 0 && activeRows.Count > 0 ? DadUiTone.Success : DadUiTone.Warning);
        if (plugin.Configuration.DebugUiEnabled)
        {
            var launchProfiles = plugin.GetPlannerUiSnapshot(runState).LaunchProfiles;
            ImGui.SameLine();
            DadUi.Badge($"{launchProfiles.Count(static profile => profile.Enabled)} launch profile(s) enabled",
                launchProfiles.Any(static profile => profile.Enabled) ? DadUiTone.Info : DadUiTone.Neutral);
        }

        using var tabLineHeight=MaterialText.PushLineHeight(new[]{"Roster","Character Profiles","Launch Profiles"}.Select(UiText.T).ToArray());

        if (!ImGui.BeginTabBar("dad-crew-tabs"))
            return;

        if (UiGui.BeginTabItem("Roster"))
        {
            DrawCrewRosterSection(characterPool, rosterSnapshot);
            ImGui.EndTabItem();
        }

        if (plugin.Configuration.DebugUiEnabled && UiGui.BeginTabItem("Character Profiles"))
        {
            var launchProfiles = plugin.GetPlannerUiSnapshot(runState).LaunchProfiles;
            DrawProfileTree(launchProfiles);
            ImGui.EndTabItem();
        }

        if (plugin.Configuration.DebugUiEnabled && UiGui.BeginTabItem("Launch Profiles"))
        {
            var launchProfiles = plugin.GetPlannerUiSnapshot(runState).LaunchProfiles;
            DrawLaunchProfileEditor(launchProfiles);
            ImGui.EndTabItem();
        }

        ImGui.EndTabBar();
    }

    private ImGuiTabItemFlags BuildPresetsTabFlags(DadPresetsWindowTab tab)
        => pendingPresetsTab == tab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;

    private ImGuiTabItemFlags BuildStatusTabFlags(DadStatusWindowTab tab)
        => pendingStatusTab == tab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;

    private void DrawAccountsProfilesSection(
        DadCharacterPool characterPool,
        DadAccountRosterCatalog catalog,
        DadVisibleRunState runState)
    {
        var launchProfiles = plugin.GetPlannerUiSnapshot(runState).LaunchProfiles;
        if (plugin.Configuration.DebugUiEnabled && UiGui.CollapsingHeader("Launch profiles", ImGuiTreeNodeFlags.DefaultOpen))
            DrawLaunchProfileEditor(launchProfiles);

        if (plugin.Configuration.DebugUiEnabled &&
            UiGui.CollapsingHeader("Account profile tree", ImGuiTreeNodeFlags.DefaultOpen))
            DrawProfileTree(launchProfiles);

        if (UiGui.CollapsingHeader("Roster state", ImGuiTreeNodeFlags.DefaultOpen))
            DrawCrewRosterSection(characterPool, plugin.RosterCatalogService.GetUiSnapshot());
    }

    private void DrawLaunchProfileEditor(IReadOnlyList<DadLaunchProfile> profiles)
    {
        if (UiGui.SmallButton("Import launch batches"))
            plugin.ImportLaunchProfilesFromBootDirectory();
        if (ImGui.IsItemHovered())
            UiGui.SetTooltip("Imports FFXIV client boot batch files from the configured boot directory.");
        ImGui.SameLine();
        UiGui.TextDisabled("Batch files remain read-only; imported profiles default disabled, auto-start off, dry-run on.");

        if (profiles.Count == 0)
        {
            UiGui.TextWrapped("No launch-profile metadata is imported. This debug scaffolding stores batch/account metadata, but DAD does not execute batch paths or start a missing game process.");
            if (DadUi.Button("Guide: import and map launch profiles"))
                plugin.OpenSetupWizard(DadGuideFlow.Crew);
            return;
        }

        using var profileControls = MaterialTable.PushControls();
        using var tightProfileRows = MaterialTable.PushTightRows();
        if (!ImGui.BeginTable("dad-unified-launch-profiles", 7, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable))
            return;

        ImGui.TableSetupColumn("On");
        ImGui.TableSetupColumn("Auto");
        ImGui.TableSetupColumn("Dry");
        ImGui.TableSetupColumn("Name");
        ImGui.TableSetupColumn("Account");
        ImGui.TableSetupColumn("Timeout");
        ImGui.TableSetupColumn("Batch / expected");
        UiGui.TableHeadersRow();
        foreach (var profile in profiles)
        {
            ImGui.TableNextRow();
            var changed = false;
            ImGui.TableNextColumn();
            var enabled = profile.Enabled;
            if (UiGui.Checkbox($"##launch-on-{profile.ProfileId}", ref enabled))
            {
                profile.Enabled = enabled;
                changed = true;
            }
            ImGui.TableNextColumn();
            var autoStart = profile.AllowAutoStart;
            if (UiGui.Checkbox($"##launch-auto-{profile.ProfileId}", ref autoStart))
            {
                profile.AllowAutoStart = autoStart;
                changed = true;
            }
            ImGui.TableNextColumn();
            var dryRun = profile.DryRun;
            if (UiGui.Checkbox($"##launch-dry-{profile.ProfileId}", ref dryRun))
            {
                profile.DryRun = dryRun;
                changed = true;
            }
            ImGui.TableNextColumn();
            var name = profile.DisplayName;
            ImGui.SetNextItemWidth(-1f);
            if (UiGui.InputText($"##launch-name-{profile.ProfileId}", ref name, 128))
            {
                var committedSignature = BuildLaunchProfileEditableSignature(profile);
                profile.DisplayName = name;
                plugin.QueueDebouncedLaunchProfileUpdate(
                    profile,
                    committedSignature,
                    BuildLaunchProfileEditableSignature,
                    status => profileSaveStatus = status);
            }
            ImGui.TableNextColumn();
            var accountKey = profile.AccountKey.Value;
            ImGui.SetNextItemWidth(-1f);
            if (UiGui.InputText($"##launch-account-{profile.ProfileId}", ref accountKey, 128))
            {
                var committedSignature = BuildLaunchProfileEditableSignature(profile);
                profile.AccountKey = new DadAccountKey(accountKey);
                plugin.QueueDebouncedLaunchProfileUpdate(
                    profile,
                    committedSignature,
                    BuildLaunchProfileEditableSignature,
                    status => profileSaveStatus = status);
            }
            ImGui.TableNextColumn();
            var timeout = profile.TimeoutSeconds;
            ImGui.SetNextItemWidth(-1f);
            if (UiGui.InputInt($"##launch-timeout-{profile.ProfileId}", ref timeout))
            {
                var committedSignature = BuildLaunchProfileEditableSignature(profile);
                profile.TimeoutSeconds = Math.Clamp(timeout, 30, 1800);
                plugin.QueueDebouncedLaunchProfileUpdate(
                    profile,
                    committedSignature,
                    BuildLaunchProfileEditableSignature,
                    status => profileSaveStatus = status);
            }
            ImGui.TableNextColumn();
            MaterialText.Text(profile.BatchPath);
            UiGui.TextWrapped(UiText.F("Expected: {0}",string.Join(", ",profile.ExpectedCharacterKeys.Select(static key=>key.Value))));

            if (changed)
            {
                var ack = plugin.SchedulerService.UpdateLaunchProfile(new DadLaunchProfileUpdateRequest
                {
                    ExpectedRevision = profile.Revision,
                    Profile = profile,
                });
                profileSaveStatus = ack.Summary;
            }
        }
        ImGui.EndTable();
    }

    private void DrawProfileTree(IReadOnlyList<DadLaunchProfile> launchProfiles)
    {
        var catalogs = plugin.ProfileDirectoryService.GetCatalogs();
        if (catalogs.Count == 0)
        {
            UiGui.TextWrapped("No owned character profiles are available yet. Refresh the roster and confirm account ownership so DAD can build the account/profile tree.");
            if (DadUi.Button("Guide: resolve account ownership"))
                plugin.OpenSetupWizard(DadGuideFlow.Crew);
            return;
        }

        foreach (var catalog in catalogs)
        {
            var ownerKey = catalog.OwnerWorkerSessionId.IsEmpty
                ? catalog.OwnerClientInstanceId
                : catalog.OwnerWorkerSessionId.Value;
            var ownerLabel = catalog.OwnerOnline
                ? $"{catalog.OwnerClientInstanceId} (online)"
                : $"{catalog.OwnerClientInstanceId} (offline cache)";
            if (!UiGui.TreeNode($"{ownerLabel}##profile-owner-{ownerKey}"))
                continue;

            foreach (var account in catalog.Accounts)
            {
                if (!UiGui.TreeNode($"{account.AccountAlias} [{account.AccountKey}]##profile-account-{ownerKey}-{account.AccountKey}"))
                    continue;

                DrawProfileSelectable(catalog, account, null, "(Account default)", account.DefaultProfile, account.DefaultProfile.Revision);
                foreach (var character in account.Characters)
                {
                    DrawProfileSelectable(
                        catalog,
                        account,
                        character,
                        character.CharacterKey.Value,
                        character.Profile,
                        character.Revision);
                }

                if (plugin.Configuration.DebugUiEnabled)
                    DrawPrimaryLaunchProfileEditor(catalog, account, launchProfiles);
                ImGui.TreePop();
            }

            ImGui.TreePop();
        }

        if (string.IsNullOrWhiteSpace(selectedProfileAccount))
            return;

        ImGui.Separator();
        UiGui.TextUnformatted(string.IsNullOrWhiteSpace(selectedProfileCharacter)
            ? $"Editing account default: {selectedProfileAccount}"
            : $"Editing character: {selectedProfileCharacter}");
        var enabled = profileDraft.Enabled;
        if (UiGui.Checkbox("Profile enabled##unified", ref enabled))
            profileDraft.Enabled = enabled;
        var allowStarts = profileDraft.AllowIpcStarts;
        if (UiGui.Checkbox("Allow Dad starts##unified", ref allowStarts))
            profileDraft.AllowIpcStarts = allowStarts;
        var emote = profileDraft.BlundervilleEmoteCommand;
        if (UiGui.InputText("Blunderville emote##unified", ref emote, 128))
            profileDraft.BlundervilleEmoteCommand = emote;
        var notes = profileDraft.TargetNotes;
        if (UiGui.InputTextMultiline("Operator notes##unified", ref notes, 1024, new Vector2(-1f, 100f)))
            profileDraft.TargetNotes = notes;

        var selectedCatalog = catalogs.FirstOrDefault(catalog =>
            string.Equals(
                catalog.OwnerWorkerSessionId.IsEmpty ? catalog.OwnerClientInstanceId : catalog.OwnerWorkerSessionId.Value,
                selectedProfileOwner,
                StringComparison.OrdinalIgnoreCase));
        var readOnly = selectedCatalog == null || selectedCatalog.ReadOnly || !selectedCatalog.OwnerOnline;
        if (readOnly)
            ImGui.BeginDisabled();
        if (UiGui.Button("Save profile"))
        {
            var ack = plugin.ProfileDirectoryService.UpdateProfile(new DadProfileUpdateRequest
            {
                AccountKey = new DadAccountKey(selectedProfileAccount),
                CharacterKey = new DadCharacterKey(selectedProfileCharacter),
                UpdateAccountDefault = string.IsNullOrWhiteSpace(selectedProfileCharacter),
                ExpectedAccountRevision = selectedProfileAccountRevision,
                ExpectedProfileRevision = selectedProfileRevision,
                Profile = profileDraft.Clone(),
            });
            profileSaveStatus = ack.Summary;
            if (ack.Accepted)
            {
                selectedProfileAccountRevision = ack.AccountRevision;
                selectedProfileRevision = ack.ProfileRevision;
                profileDraft.Revision = ack.ProfileRevision;
            }
        }
        if (readOnly)
            ImGui.EndDisabled();
        if (readOnly)
            UiGui.TextDisabled("Offline remote profiles are read-only.");
        if (!string.IsNullOrWhiteSpace(profileSaveStatus))
            UiGui.TextWrapped(profileSaveStatus);
    }

    private void DrawProfileSelectable(
        DadProfileCatalog catalog,
        DadAccountProfileRecord account,
        DadCharacterProfileRecord? character,
        string label,
        CharacterConfig profile,
        long profileRevision)
    {
        var ownerKey = catalog.OwnerWorkerSessionId.IsEmpty
            ? catalog.OwnerClientInstanceId
            : catalog.OwnerWorkerSessionId.Value;
        var characterKey = character?.CharacterKey.Value ?? string.Empty;
        var selected = string.Equals(selectedProfileOwner, ownerKey, StringComparison.OrdinalIgnoreCase) &&
                       string.Equals(selectedProfileAccount, account.AccountKey.Value, StringComparison.OrdinalIgnoreCase) &&
                       string.Equals(selectedProfileCharacter, characterKey, StringComparison.OrdinalIgnoreCase);
        if (!UiGui.Selectable($"{label}##profile-{ownerKey}-{account.AccountKey}-{characterKey}", selected))
            return;

        selectedProfileOwner = ownerKey;
        selectedProfileAccount = account.AccountKey.Value;
        selectedProfileCharacter = characterKey;
        selectedProfileAccountRevision = account.Revision;
        selectedProfileRevision = profileRevision;
        profileDraft = profile.Clone();
        profileSaveStatus = string.Empty;
    }

    private void DrawPrimaryLaunchProfileEditor(
        DadProfileCatalog catalog,
        DadAccountProfileRecord account,
        IReadOnlyList<DadLaunchProfile> launchProfiles)
    {
        var localOwner = string.Equals(
            catalog.OwnerWorkerSessionId.Value,
            plugin.PresenceService.WorkerSessionId.Value,
            StringComparison.OrdinalIgnoreCase);
        var profiles = launchProfiles
            .Where(profile => profile.AccountKey.IsEmpty || DadRosterIdentity.SameAccount(profile.AccountKey, account.AccountKey))
            .ToList();
        var current = profiles.FirstOrDefault(profile =>
            string.Equals(profile.ProfileId, account.PrimaryLaunchProfileId, StringComparison.OrdinalIgnoreCase));
        if (UiGui.BeginCombo($"Primary launch profile##{account.AccountKey}", current?.DisplayName ?? "(none)"))
        {
            if (UiGui.Selectable("(none)", string.IsNullOrWhiteSpace(account.PrimaryLaunchProfileId)))
                UpdatePrimaryLaunchProfile(catalog, account, string.Empty, localOwner);
            foreach (var profile in profiles)
            {
                if (UiGui.Selectable(profile.DisplayName, string.Equals(profile.ProfileId, account.PrimaryLaunchProfileId, StringComparison.OrdinalIgnoreCase)))
                    UpdatePrimaryLaunchProfile(catalog, account, profile.ProfileId, localOwner);
            }
            UiGui.EndCombo();
        }
    }

    private void UpdatePrimaryLaunchProfile(
        DadProfileCatalog catalog,
        DadAccountProfileRecord account,
        string profileId,
        bool localOwner)
    {
        if (!localOwner && (!catalog.OwnerOnline || catalog.ReadOnly))
        {
            profileSaveStatus = "Owning Client Dad is offline; launch mapping is read-only.";
            return;
        }

        var ack = plugin.ProfileDirectoryService.UpdateProfile(new DadProfileUpdateRequest
        {
            AccountKey = account.AccountKey,
            ExpectedAccountRevision = account.Revision,
            ExpectedProfileRevision = account.DefaultProfile.Revision,
            UpdatePrimaryLaunchProfile = true,
            PrimaryLaunchProfileId = profileId,
        });
        profileSaveStatus = ack.Summary;
    }

    private unsafe void DrawCrewRosterSection(DadCharacterPool characterPool, DadRosterUiSnapshot rosterSnapshot)
    {
        var catalog = rosterSnapshot.Catalog;
        // B1: complete-then-render. When the transport's roster-catalog cache revision advances (an async peer
        // pull landed, or the coordinator pushed a fresh projection (B2)), re-merge from cache once so the new
        // rows render themselves. Reads cache only (no network pull), so it cannot loop on the revision bump.
        var rosterCacheRevision = plugin.TransportService.RosterCatalogCacheRevision;
        if (lastRosterCatalogCacheRevision < 0)
        {
            lastRosterCatalogCacheRevision = rosterCacheRevision;
        }
        else if (rosterCacheRevision != lastRosterCatalogCacheRevision)
        {
            lastRosterCatalogCacheRevision = rosterCacheRevision;
            plugin.RosterCatalogService.RefreshCatalogFromCache(characterPool, "roster cache revision advanced");
            rosterSnapshot = plugin.RosterCatalogService.GetUiSnapshot();
            catalog = rosterSnapshot.Catalog;
        }

        DrawSectionHeader("Roster Accounts", "Pick an account first. Assigned Active rows feed normal crew slots.");
        if (UiGui.SmallButton("Refresh local roster"))
        {
            plugin.RosterCatalogService.RefreshCatalog(characterPool, new DadRosterRefreshPlan
            {
                IncludeHidden = true,
                IncludeIgnored = true,
                LogDiagnostics = true,
                DiagnosticsReason = "manual local roster refresh",
            });
            rosterSnapshot = plugin.RosterCatalogService.GetUiSnapshot();
            catalog = rosterSnapshot.Catalog;
            ResetRosterBrowseFilters(catalog, RosterBrowseResetMode.AllRows);
        }

        ImGui.SameLine();
        if (UiGui.SmallButton("Build Connected Crew"))
        {
            plugin.RosterCatalogService.RefreshCatalog(
                characterPool,
                DadRosterRefreshPlan.ConnectedDads("manual connected roster refresh"));
            rosterSnapshot = plugin.RosterCatalogService.GetUiSnapshot();
            catalog = rosterSnapshot.Catalog;
            ResetRosterBrowseFilters(catalog, RosterBrowseResetMode.AllRows);
        }
        if (ImGui.IsItemHovered())
            UiGui.SetTooltip("Builds the Crew view from current connected participants, suppressing this client's mirrored worker row.");

        EnsureRosterAccountSelection(catalog);
        ImGui.SetNextItemWidth(MathF.Min(260f, ImGui.GetContentRegionAvail().X));
        UiGui.InputText("Search", ref rosterSearch, 128);
        ImGui.SameLine();
        DrawRosterAccountSelector(catalog);

        var accountScoped = GetAccountScopedRosterCharacters(catalog.Characters).ToList();
        DrawStatusRow("Selected account", BuildSelectedRosterAccountSummary(catalog, accountScoped));
        DrawRosterVisibilityTabs(accountScoped);

        var showAdvanced = UiGui.CollapsingHeader("Advanced filters / Bulk tools");
        if (showAdvanced)
            DrawRosterAdvancedFilters(catalog);

        var filtered = GetCachedFilteredRosterRows(rosterSnapshot);
        TrimRosterSelection(catalog.Characters);
        var selectedFiltered = filtered
            .Where(character => rosterSelectedRows.Contains(BuildRosterSelectionKey(character)))
            .ToList();
        var activeFilters = BuildRosterActiveFilterSummary(catalog);
        DrawStatusRow("Catalog", $"{catalog.Summary} Showing {filtered.Count}/{catalog.Characters.Count} row(s).");
        if (!string.IsNullOrWhiteSpace(activeFilters) && filtered.Count < catalog.Characters.Count)
            DrawStatusRow("Filtered rows", $"{catalog.Characters.Count - filtered.Count} row(s) hidden by filters: {activeFilters}");
        if (plugin.Configuration.DebugUiEnabled)
        {
            DrawStatusRow("Roster preflight", BuildRosterPreflightStatus(catalog));
            var diagnostics = catalog.SourceDiagnostics;
            DrawStatusRow("XADB rows", $"snapshots {diagnostics.XadbSnapshotRows}, legacy {diagnostics.XadbLegacyRows}, merged {diagnostics.XadbMergedRows}");
            if (diagnostics.XadbMergedRows > diagnostics.LocalXadbAttributedRows)
                DrawStatusRow("XADB attribution", $"Merged rows {diagnostics.XadbMergedRows} exceed local attributed rows {diagnostics.LocalXadbAttributedRows}.");
            DrawStatusRow("XADB DCs", FormatRosterCountBreakdown(diagnostics.XadbDataCenterCounts));
            DrawStatusRow("XADB worlds", FormatRosterCountBreakdown(diagnostics.XadbWorldCounts, 12));
            DrawStatusRow("Local roster", $"XADB attributed {diagnostics.LocalXadbAttributedRows}, known {diagnostics.KnownRosterRows}, runtime {diagnostics.LocalRuntimeRows}, final {diagnostics.FinalLocalRows}");
            if (diagnostics.FinalLocalRows > catalog.Characters.Count)
                DrawStatusRow("Visibility filter", $"{diagnostics.FinalLocalRows - catalog.Characters.Count} local row(s) hidden by catalog visibility filters.");
            DrawStatusRow("Peer catalogs", $"{catalog.SourceDiagnostics.PeerCatalogCount} response(s), {catalog.SourceDiagnostics.PeerFullRosterCount} full roster, {catalog.SourceDiagnostics.PeerFullRosterRows} full-roster row(s)");
            DrawStatusRow("Passive sync", $"cache rev {plugin.TransportService.RosterCatalogCacheRevision}, dropped completions {plugin.TransportService.CurrentTransport.RosterCatalogDroppedCount}");
            DrawStatusRow("Roster counts", BuildRosterStatusCounts(catalog));
        }

        if (!catalog.IsFullRosterAvailable)
            DrawStatusRow("XADB roster", DadXadbClient.RosterIpcMissingWarning);
        if (catalog.Warnings.Count > 0)
            DrawStatusRow("Warnings", string.Join(" | ", catalog.Warnings.Distinct(StringComparer.OrdinalIgnoreCase)));
        DrawRosterSelectFiltered(filtered);

        if (filtered.Count == 0)
        {
            DrawEmptyRosterFilterNotice(catalog);
            return;
        }

        var showAccountColumn = string.IsNullOrWhiteSpace(rosterAccountFilter) ||
                                string.Equals(rosterAccountFilter, RosterUnassignedAccountFilter, StringComparison.OrdinalIgnoreCase);
        var showProvenance = plugin.Configuration.DebugUiEnabled;
        var columnCount = (showAccountColumn ? 9 : 8) + (showProvenance ? 3 : 0);
        var tableFlags = ImGuiTableFlags.Borders |
                         ImGuiTableFlags.RowBg |
                         ImGuiTableFlags.Resizable |
                         ImGuiTableFlags.SizingStretchProp |
                         ImGuiTableFlags.ScrollY |
                         ImGuiTableFlags.ScrollX;
        using var tightRosterRows = DadPresentation.Compact ? MaterialTable.PushTightRows() : default;
        if (!ImGui.BeginTable("dad-crew-roster", columnCount, tableFlags, new Vector2(0f, 430f), RosterTableMinimumWidth(showAccountColumn, showProvenance)))
            return;

        foreach (var column in RosterColumns(showAccountColumn, showProvenance))
            ImGui.TableSetupColumn(column.Heading, ImGuiTableColumnFlags.WidthFixed, column.Width);
        ImGui.TableSetupScrollFreeze(0, 1);
        UiGui.TableHeadersRow();

        var clipper = ImGui.ImGuiListClipper();
        var rosterRowHeight = RosterEnabledRowHeight();
        clipper.Begin(filtered.Count, rosterRowHeight);
        while (clipper.Step())
        {
            for (var rowIndex = clipper.DisplayStart; rowIndex < clipper.DisplayEnd; rowIndex++)
            {
                var character = filtered[rowIndex];
                var selectionKey = BuildRosterSelectionKey(character);
                ImGui.TableNextRow(ImGuiTableRowFlags.None, rosterRowHeight);
                ImGui.TableNextColumn();
                var selected = rosterSelectedRows.Contains(selectionKey);
                if (UiGui.Checkbox($"##dad-roster-select-{selectionKey}", ref selected))
                {
                    if (selected)
                        rosterSelectedRows.Add(selectionKey);
                    else
                        rosterSelectedRows.Remove(selectionKey);
                }
                if (showAccountColumn)
                {
                    ImGui.TableNextColumn();
                    UiGui.TextUnformatted(FormatRosterAccount(character));
                }
                ImGui.TableNextColumn();
                MaterialText.SingleLine(FormatOperatorCharacterKey(character.CharacterKey.Value, "(unknown)"));
                ImGui.TableNextColumn();
                DrawRosterEnabledCell(character);
                if (showProvenance)
                {
                    ImGui.TableNextColumn();
                    UiGui.TextUnformatted(character.ContentId == 0 ? "-" : character.ContentId.ToString(UiText.Current.Culture));
                }
                ImGui.TableNextColumn();
                MaterialText.Text(FormatRosterWorldDc(character));
                if (showProvenance)
                {
                    ImGui.TableNextColumn();
                    UiGui.TextUnformatted($"{FormatRosterFreshness(character)} | {FormatTime(character.LastSnapshotUtc)}");
                }
                ImGui.TableNextColumn();
                DrawJobLevelCell(BuildJobLevelDisplay(
                    character.JobLevels,
                    character.CurrentJobId,
                    character.CurrentJobAbbrev,
                    character.CurrentLevel));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(FormatRosterState(character));
                if (showProvenance)
                {
                    ImGui.TableNextColumn();
                    UiGui.TextUnformatted(FormatRosterSource(character));
                }
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(FormatOperatorText(FormatRosterBlockers(character), "(none)"));
                ImGui.TableNextColumn();
                DrawRosterRowActions(character, selectionKey);
            }
        }
        clipper.End();
        clipper.Destroy();

        ImGui.EndTable();
        DrawRosterBulkTools(filtered, selectedFiltered);
    }

    private void DrawScheduleBuilderTab(DadVisibleRunState runState)
    {
        var configuration = plugin.Configuration;
        IReadOnlyList<DadScheduleDefinition> schedules = configuration.Schedules;
        var selected = EnsureScheduleSelection(schedules);
        var generatedAtUtc = DadClock.UtcNow;
        var activeRun = configuration.ActiveScheduleRun?.Clone() ?? new DadScheduleRunState();
        var activeScheduleLocked = activeRun.IsActive;
        var groups = configuration.PlannerGroups
            .OrderBy(static group => group.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static group => group.GroupId, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var identityWidth = ImGui.GetContentRegionAvail().X;
        var identityFieldsShareRow = identityWidth >= ImGui.GetFontSize() * 36f;
        var identityActionsShareRow = identityWidth >= ImGui.GetFontSize() * 34f;

        DrawSectionHeader("Schedule", "Select or create the saved schedule, then edit its ordered work below.");
        ImGui.SetNextItemWidth(MathF.Min(280f, ImGui.GetContentRegionAvail().X));
        if (UiGui.BeginCombo("Schedule", selected?.DisplayName ?? "(none)"))
        {
            foreach (var candidate in schedules)
            {
                var isSelected = string.Equals(candidate.ScheduleId, selectedScheduleId, StringComparison.OrdinalIgnoreCase);
                if (UiGui.Selectable($"{candidate.DisplayName}##dad-header-schedule-{candidate.ScheduleId}", isSelected))
                {
                    selectedScheduleId = candidate.ScheduleId;
                    schedulerScheduleNameBuffer = candidate.DisplayName;
                }
                if (isSelected)
                    ImGui.SetItemDefaultFocus();
            }

            UiGui.EndCombo();
            selected = schedules.FirstOrDefault(candidate =>
                string.Equals(candidate.ScheduleId, selectedScheduleId, StringComparison.OrdinalIgnoreCase));
        }

        var schedule = selected?.Clone();
        if (identityFieldsShareRow)
            ImGui.SameLine();
        ImGui.SetNextItemWidth(MathF.Min(260f, MathF.Max(120f, ImGui.GetContentRegionAvail().X)));
        UiGui.InputText("Name", ref schedulerScheduleNameBuffer, 128);

        if (UiGui.SmallButton("Create"))
        {
            var created = plugin.SchedulerService.CreateSchedule(schedulerScheduleNameBuffer);
            selectedScheduleId = created.ScheduleId;
            schedulerScheduleNameBuffer = created.DisplayName;
            plugin.PrintStatus($"Created schedule '{created.DisplayName}'.");
        }

        var selectedScheduleIsActive = activeScheduleLocked && schedule != null &&
            string.Equals(activeRun.ScheduleId, schedule.ScheduleId, StringComparison.OrdinalIgnoreCase);
        ImGui.SameLine();
        ImGui.BeginDisabled(schedule == null || selectedScheduleIsActive);
        if (UiGui.SmallButton("Rename") && schedule != null)
        {
            schedule.DisplayName = schedulerScheduleNameBuffer;
            var updated = plugin.SchedulerService.UpdateSchedule(schedule);
            if (updated != null)
            {
                schedulerScheduleNameBuffer = updated.DisplayName;
                plugin.PrintStatus($"Renamed schedule to '{updated.DisplayName}'.");
            }
        }

        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.BeginDisabled(schedule == null);
        if (UiGui.SmallButton("Duplicate") && schedule != null)
        {
            var duplicate = plugin.SchedulerService.DuplicateSchedule(schedule.ScheduleId, $"{schedule.DisplayName} Copy");
            if (duplicate != null)
            {
                selectedScheduleId = duplicate.ScheduleId;
                schedulerScheduleNameBuffer = duplicate.DisplayName;
                plugin.PrintStatus($"Duplicated schedule '{duplicate.DisplayName}'.");
            }
        }

        ImGui.EndDisabled();

        if (identityActionsShareRow)
            ImGui.SameLine();
        ImGui.BeginDisabled(schedule == null || selectedScheduleIsActive);
        if (UiGui.SmallButton("Delete") && schedule != null)
        {
            pendingDeleteScheduleId = schedule.ScheduleId;
            ImGui.OpenPopup("Confirm delete schedule##dad-delete-schedule");
        }
        ImGui.EndDisabled();

        DrawDeleteSchedulePopup(schedules);
        DrawScheduleShareControls(schedule);

        if (schedule == null)
        {
            DrawMutedNotice(groups.Count == 0
                ? "No schedule can be populated yet because no saved presets exist. Create a preset or open Schedule Wizard for guided next steps."
                : "No schedule selected. Create one here or use Schedule Wizard.");
            if (DadUi.Button("Open Schedule Wizard", DadUiTone.Accent))
                plugin.OpenSetupWizard(DadGuideFlow.Schedule);
            return;
        }

        if (memberDraftOwner != (DadShoppingAssociationOwnerKind.Schedule, schedule.ScheduleId))
            memberDraftOwner = null;
        var scheduleRoot = ImGui.GetID("");

        var knownGroupIds = groups.Select(static group => group.GroupId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missingPresetCount = schedule.Entries.Count(entry =>
            string.IsNullOrWhiteSpace(entry.GroupId) || !knownGroupIds.Contains(entry.GroupId));
        var firstBlocker = schedule.Entries.Count == 0
            ? "Add at least one saved preset entry."
            : missingPresetCount > 0
                ? $"{missingPresetCount} entry/entries reference a missing preset."
                : activeScheduleLocked
                    ? ActiveScheduleBlocker
                    : Plugin.IsBusy(runState.VisibleRun)
                        ? "A DAD run is active."
                        : !plugin.SchedulerService.CanRunScheduleHere(schedule)
                            ? DadLocalDutySupportRules.CoordinatorOnlyReason
                            : string.Empty;
        var recentResults = plugin.SchedulerService.GetRecentScheduleResults();
        var lastDryRun = recentResults.FirstOrDefault(result =>
            result.DryRun && string.Equals(result.ScheduleId, schedule.ScheduleId, StringComparison.OrdinalIgnoreCase));
        var canRunSchedule = plugin.SchedulerService.CanRunScheduleHere(schedule) &&
                              schedule.Entries.Count > 0 &&
                              missingPresetCount == 0 &&
                              !activeScheduleLocked &&
                              !Plugin.IsBusy(runState.VisibleRun);
        var canChooseResumeRun = recentResults.Any(result =>
            string.Equals(result.ScheduleId, schedule.ScheduleId, StringComparison.OrdinalIgnoreCase) &&
            DadScheduleRules.IsExplicitResumeCandidate(result));
        var schedulerHistory = plugin.SchedulerService.GetRecentSchedulerResults();
        var skipBadges = DadScheduleSkipBadgeProjection.Build(
            schedule,
            activeRun,
            recentResults,
            schedulerHistory,
            generatedAtUtc);
        var openRetryFailedEntryPopup = false;
        if (!ImGui.BeginTable(
                "dad-schedule-workspace",
                1,
                ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings))
        {
            return;
        }

        ImGui.TableSetupColumn("Ordered presets", ImGuiTableColumnFlags.WidthStretch);

        ImGui.TableNextColumn();
        if (DadUi.BeginCard("dad-schedule-cadence-card", flat: true))
        {
            DadUi.Heading("CADENCE & ACTIONS", "Choose when this chain is eligible, then validate or run it.");
            ImGui.BeginDisabled(schedule.Entries.Count == 0 || missingPresetCount > 0 || activeScheduleLocked);
            if (UiGui.SmallButton("Dry-run"))
                plugin.StartScheduleRunFromShell(schedule.ScheduleId, dryRun: true, requestedBy: "schedule-ui-dry-run");
            ImGui.EndDisabled();
            DadUi.SameLineIfFits(DadUi.ButtonWidth("Run now"));
            ImGui.BeginDisabled(!canRunSchedule);
            if (UiGui.SmallButton("Run now"))
                plugin.StartScheduleRunFromShell(schedule.ScheduleId, dryRun: false, requestedBy: "schedule-ui");
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && !canRunSchedule)
                UiGui.SetTooltip(FormatText(firstBlocker, "Schedule is not ready."));
            ImGui.EndDisabled();
            DadUi.SameLineIfFits(DadUi.ButtonWidth("Cancel active schedule"));
            ImGui.BeginDisabled(!activeScheduleLocked);
            if (UiGui.SmallButton("Cancel active schedule"))
                plugin.CancelScheduleRunFromShell("Schedule cancelled from Schedules.");
            ImGui.EndDisabled();
            DadUi.SameLineIfFits(DadUi.ButtonWidth("Open Status"));
            if (UiGui.SmallButton("Open Status"))
                NavigateToStatus(activeScheduleLocked ? DadStatusWindowTab.CurrentActivity : DadStatusWindowTab.QueueHistory);
            DadUi.SameLineIfFits(DadUi.ButtonWidth("Resume from saved run"));
            ImGui.BeginDisabled(activeScheduleLocked || !canChooseResumeRun);
            if (UiGui.SmallButton("Resume from saved run"))
            {
                pendingRetryScheduleRunId = string.Empty;
                openRetryFailedEntryPopup = true;
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && !canChooseResumeRun)
                UiGui.SetTooltip("No blocked or cancelled runs to resume for this schedule.");
            ImGui.EndDisabled();

            if (activeScheduleLocked)
                DadUi.Badge("Locked while a schedule is active", DadUiTone.Warning);
            if (activeRun.IsActive)
            {
                DrawStatusRow("Running now", DadScheduleCursorFormatter.Format(activeRun, schedules));
                DrawScheduleTiming(activeRun, schedulerHistory, generatedAtUtc);
            }

            var stayVisited = schedule.StayOnVisitedWorldBetweenPresets;
            ImGui.BeginDisabled(activeScheduleLocked);
            if (UiGui.Checkbox("Stay on visited world/DC between presets", ref stayVisited))
            {
                schedule.StayOnVisitedWorldBetweenPresets = stayVisited;
                plugin.SchedulerService.UpdateSchedule(schedule);
            }
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                UiGui.SetTooltip("Keep the same character on the visited world/DC between presets. Changing characters still requires returning home. Restore AutoRetainer when the schedule ends, fails or is cancelled.");

            ImGui.BeginDisabled(activeScheduleLocked);
            var restartPartial = schedule.RestartOnPartialFailure;
            if (UiGui.Checkbox("Restart Schedule on Partial Failure", ref restartPartial))
            {
                schedule.RestartOnPartialFailure = restartPartial;
                plugin.SchedulerService.UpdateSchedule(schedule);
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                UiGui.SetTooltip("Restart the whole schedule after an incomplete duty and safe cleanup. Existing daily and level checks are preserved. Manual stops are never retried.");
            if (schedule.RestartOnPartialFailure)
            {
                var restartLimit = schedule.PartialFailureRestartLimit;
                ImGui.SetNextItemWidth(MathF.Ceiling(MaterialText.Measure("0000").X + ImGui.GetStyle().FramePadding.X * 2));
                if (UiGui.InputInt("Maximum partial-failure restarts", ref restartLimit))
                {
                    schedule.PartialFailureRestartLimit = Math.Clamp(restartLimit, 1, 20);
                    plugin.SchedulerService.UpdateSchedule(schedule);
                }
            }
            ImGui.EndDisabled();

            if (UiGui.CollapsingHeader("Cadence"))
            {
                var dailyMode = schedule.Cadence == DadScheduleCadence.DailyReset;
                ImGui.BeginDisabled(activeScheduleLocked);
                if (UiGui.Checkbox("Daily mode", ref dailyMode))
                {
                    schedule.Cadence = dailyMode ? DadScheduleCadence.DailyReset : DadScheduleCadence.Manual;
                    plugin.SchedulerService.UpdateSchedule(schedule);
                }
                ImGui.EndDisabled();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    UiGui.SetTooltip("Daily mode runs once per FFXIV daily reset window at 15:00 UTC.");

                DrawStatusRow("Cadence", schedule.Cadence == DadScheduleCadence.DailyReset
                    ? $"Daily reset at 15:00 UTC; next {FormatTime(DadScheduleRules.GetNextDailyResetUtc(DateTime.UtcNow))}"
                    : "Manual only");
            }
            DrawStatusRow("First blocker", FormatText(firstBlocker, "None"));
            DrawStatusRow("Last dry-run", lastDryRun == null
                ? "Not run"
                : $"{(lastDryRun.Success ? "Ready" : "Blocked")} | {FormatText(lastDryRun.BlockedReason, lastDryRun.Summary)}");
            DadUi.EndCard(flat: true);
        }

        ImGui.TableNextColumn();
        if (DadUi.BeginCard("dad-schedule-ordered-card", flat: true))
        {
            DadUi.Heading("ORDERED PRESETS", "Set the exact order and repeat count for each saved preset.");
            DrawScheduleEntryEditor(
                schedule,
                groups,
                activeRun,
                activeScheduleLocked,
                skipBadges,
                generatedAtUtc);
            DadUi.EndCard(flat: true);
        }

        if (UiGui.CollapsingHeader("MEMBER SHOPPING & FINAL COMMANDS"))
        {
            var memberSlots = DadShoppingAssociationRules.ResolveCommonScheduleShopperSlots(schedule, groups);
            ImGuiP.PushOverrideID(scheduleRoot);
            DrawMemberAssignmentsEditor(DadShoppingAssociationOwnerKind.Schedule, schedule.ScheduleId,
                schedule.DisplayName, schedule.ShoppingAssociation, memberSlots, activeScheduleLocked);
            ImGui.PopID();
        }

        ImGui.EndTable();
        if (openRetryFailedEntryPopup)
            ImGui.OpenPopup("Resume schedule run##dad-schedule-retry-confirm");
        DrawRetryFailedEntryPopup(runState, activeScheduleLocked, schedule.ScheduleId, recentResults);
    }

    private void DrawRetryFailedEntryPopup(DadVisibleRunState runState, bool activeScheduleLocked,
        string scheduleId, IReadOnlyList<DadScheduleRunResult> recentResults)
    {
        if (!UiGui.BeginConfirmationPopup(
                "Resume schedule run##dad-schedule-retry-confirm",
                ImGuiWindowFlags.AlwaysAutoResize))
        {
            return;
        }

        var candidates = recentResults.Where(result =>
            string.Equals(result.ScheduleId, scheduleId, StringComparison.OrdinalIgnoreCase) &&
            DadScheduleRules.IsExplicitResumeCandidate(result)).ToArray();
        var selected = candidates.FirstOrDefault(result =>
            string.Equals(result.RunId, pendingRetryScheduleRunId, StringComparison.OrdinalIgnoreCase));
        ImGui.SetNextItemWidth(540f);
        if (UiGui.BeginCombo("Saved run", selected == null ? UiText.T("Choose a run") : FormatScheduleResumeRun(selected)))
        {
            foreach (var candidate in candidates)
            {
                if (UiGui.Selectable($"{FormatScheduleResumeRun(candidate)}##resume-{candidate.RunId}", candidate == selected))
                {
                    pendingRetryScheduleRunId = candidate.RunId;
                    selected = candidate;
                }
                if (candidate == selected)
                    ImGui.SetItemDefaultFocus();
            }
            UiGui.EndCombo();
        }

        var request = new DadScheduleRetryRequest
        {
            FailedRunId = selected?.RunId ?? string.Empty,
            RequestedBy = "schedule-ui-retry",
        };
        var eligibility = activeScheduleLocked
            ? new DadScheduleRetryResult { Summary = ActiveScheduleBlocker }
            : selected == null
                ? new DadScheduleRetryResult { Summary = "Choose a run to resume." }
                : plugin.SchedulerService.EvaluateFailedEntryRetry(request, Plugin.IsBusy(runState.VisibleRun));
        if (selected != null)
            DrawStatusRow("Reason", FormatText(selected.BlockedReason, selected.Summary));
        DrawStatusRow("Eligibility", eligibility.Summary);

        ImGui.BeginDisabled(!eligibility.Eligible);
        if (UiGui.Button("Resume"))
        {
            var retried = plugin.SchedulerService.RetryFailedEntry(
                request,
                Plugin.IsBusy(runState.VisibleRun));
            plugin.PrintStatus(retried.Summary);
            if (retried.Retried)
            {
                pendingRetryScheduleRunId = string.Empty;
                ImGui.CloseCurrentPopup();
            }
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (UiGui.Button("Cancel"))
        {
            pendingRetryScheduleRunId = string.Empty;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    private static string FormatScheduleResumeRun(DadScheduleRunResult run)
    {
        var timestamp = run.CompletedAtUtc.ToLocalTime().ToString("G", UiText.Current.Culture);
        var status = UiText.T(run.Status.ToString());
        var preset = FormatText(run.CurrentPresetName, run.CurrentGroupId);
        return UiText.F($"{timestamp} · {status} · {preset} · Entry {run.CurrentEntryIndex + 1} · Repeat {run.RepeatIteration}");
    }

    private DadScheduleDefinition? EnsureScheduleSelection(IReadOnlyList<DadScheduleDefinition> schedules)
    {
        var selected = schedules.FirstOrDefault(schedule =>
            string.Equals(schedule.ScheduleId, selectedScheduleId, StringComparison.OrdinalIgnoreCase));
        if (selected != null)
        {
            if (string.IsNullOrWhiteSpace(schedulerScheduleNameBuffer))
                schedulerScheduleNameBuffer = selected.DisplayName;
            return selected;
        }

        selected = schedules.FirstOrDefault();
        selectedScheduleId = selected?.ScheduleId ?? string.Empty;
        schedulerScheduleNameBuffer = selected?.DisplayName ?? schedulerScheduleNameBuffer;
        return selected;
    }

    private void DrawDeleteSchedulePopup(IReadOnlyList<DadScheduleDefinition> schedules)
    {
        if (!UiGui.BeginConfirmationPopup("Confirm delete schedule##dad-delete-schedule", ImGuiWindowFlags.AlwaysAutoResize))
            return;

        var pending = schedules.FirstOrDefault(schedule =>
            string.Equals(schedule.ScheduleId, pendingDeleteScheduleId, StringComparison.OrdinalIgnoreCase));
        UiGui.TextWrapped(pending == null
            ? "Delete this schedule?"
            : $"Delete schedule '{pending.DisplayName}'?");

        if (UiGui.SmallButton("Delete##dad-confirm-delete-schedule"))
        {
            if (plugin.SchedulerService.DeleteSchedule(pendingDeleteScheduleId))
            {
                selectedScheduleId = string.Empty;
                plugin.PrintStatus("Deleted schedule.");
            }

            pendingDeleteScheduleId = string.Empty;
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (UiGui.SmallButton("Cancel"))
        {
            pendingDeleteScheduleId = string.Empty;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private void DrawScheduleShareControls(DadScheduleDefinition? schedule)
    {
        var mutationBlocker = plugin.GetShareMutationBlocker();
        var mutationLocked = !string.IsNullOrWhiteSpace(mutationBlocker);

        ImGui.Spacing();
        ImGui.BeginDisabled(schedule == null);
        if (UiGui.SmallButton("Export##dad-share-schedule-export") && schedule != null)
        {
            if (plugin.TryExportSchedule(schedule.ScheduleId, out var encoded, out var error))
            {
                ImGui.SetClipboardText(encoded);
                scheduleShareStatus = $"Copied Schedule '{schedule.DisplayName}' to the clipboard.";
            }
            else
            {
                scheduleShareStatus = error;
            }
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            UiGui.SetTooltip("Copies this Schedule and every referenced Plan exactly once. Base64 is transport encoding, not encryption; finish slash commands remain verbatim.");
        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.BeginDisabled(mutationLocked);
        if (UiGui.SmallButton("Import##dad-share-schedule-import"))
        {
            var clipboard = ImGui.GetClipboardText() ?? string.Empty;
            if (plugin.TryDecodeShare(clipboard, DadShareConstants.ScheduleKind, out var envelope, out var error) && envelope != null)
            {
                pendingScheduleShareImport = envelope;
                pendingScheduleSharePreview = plugin.ShareService.BuildImportPreview(
                    envelope,
                    plugin.Configuration.PlannerGroups,
                    plugin.Configuration.Schedules);
                pendingScheduleShareCommandsConfirmed = false;
                scheduleShareStatus = string.Empty;
            }
            else
            {
                scheduleShareStatus = error;
            }
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            UiGui.SetTooltip(mutationLocked
                ? mutationBlocker
                : "Reads a Schedule share from the clipboard. Matching IDs are replaced after confirmation; imported crew must be remapped locally.");
        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.BeginDisabled(schedule == null || mutationLocked);
        if (UiGui.SmallButton("ID##dad-share-schedule-id") && schedule != null)
        {
            scheduleShareIdOwner = schedule.ScheduleId;
            scheduleShareIdEdit = schedule.ScheduleId;
            ImGui.OpenPopup("Schedule share details##dad-share-schedule-details");
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            UiGui.SetTooltip(mutationLocked ? mutationBlocker : "View, copy, or safely change this Schedule's sharing ID.");
        ImGui.EndDisabled();

        if (!string.IsNullOrWhiteSpace(scheduleShareStatus))
            UiGui.TextDisabled(scheduleShareStatus);

        DrawScheduleShareDetailsPopup(schedule);
    }

    private void DrawScheduleShareDetailsPopup(DadScheduleDefinition? schedule)
    {
        bool popupVisible;
        using (MaterialSkin.BackdropStyle(popup: true))
            popupVisible = ImGui.BeginPopup("Schedule share details##dad-share-schedule-details", ImGuiWindowFlags.AlwaysAutoResize);
        if (!popupVisible)
            return;
        plugin.DrawWindowBackdrop(this);

        schedule = plugin.Configuration.Schedules.FirstOrDefault(candidate =>
            string.Equals(candidate.ScheduleId, scheduleShareIdOwner, StringComparison.OrdinalIgnoreCase)) ?? schedule;
        if (schedule == null)
        {
            UiGui.TextDisabled("The Schedule is no longer available.");
            ImGui.EndPopup();
            return;
        }

        UiGui.TextUnformatted("Share details");
        var currentId = schedule.ScheduleId;
        ImGui.SetNextItemWidth(310f);
        UiGui.InputText("Current ID##dad-share-schedule-current-id", ref currentId, 33, ImGuiInputTextFlags.ReadOnly);
        if (UiGui.SmallButton("Copy##dad-share-schedule-copy-id"))
        {
            ImGui.SetClipboardText(schedule.ScheduleId);
            scheduleShareStatus = "Copied Schedule ID.";
        }

        ImGui.SetNextItemWidth(310f);
        UiGui.InputText("New ID##dad-share-schedule-new-id", ref scheduleShareIdEdit, 33);
        var mutationBlocker = plugin.GetShareMutationBlocker();
        ImGui.BeginDisabled(!string.IsNullOrWhiteSpace(mutationBlocker));
        if (UiGui.SmallButton("Apply##dad-share-schedule-apply-id"))
        {
            var result = plugin.RenameScheduleId(schedule.ScheduleId, scheduleShareIdEdit);
            scheduleShareStatus = result.Summary;
            if (result.Success)
            {
                selectedScheduleId = result.NewId;
                scheduleShareIdOwner = result.NewId;
                scheduleShareIdEdit = result.NewId;
            }
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && !string.IsNullOrWhiteSpace(mutationBlocker))
            UiGui.SetTooltip(mutationBlocker);
        ImGui.EndDisabled();
        UiGui.TextDisabled("Use a unique canonical lowercase 32-hex GUID.");
        ImGui.EndPopup();
    }

    private void DrawScheduleImportConfirmation()
    {
        if (pendingScheduleShareImport == null)
            return;

        var open = true;
        ImGui.SetNextWindowSize(new Vector2(520 * MaterialTheme.Metrics.Scale, 0), ImGuiCond.Always);
        bool visible;
        using (MaterialSkin.BackdropStyle())
            visible = ImGui.Begin("Confirm Schedule import##dad-share-schedule-confirm", ref open,
                ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.HorizontalScrollbar | ImGuiWindowFlags.NoCollapse);
        if (!visible || !open)
        {
            ImGui.End();
            if (!open)
            {
                pendingScheduleShareImport = null;
                pendingScheduleSharePreview = null;
                pendingScheduleShareCommandsConfirmed = false;
            }
            return;
        }
        plugin.DrawWindowBackdrop(this);
        UiGui.Title("Confirm Schedule import");

        var preview = pendingScheduleSharePreview;
        if (preview == null || pendingScheduleShareImport == null)
        {
            UiGui.TextDisabled("The decoded Schedule share is no longer available.");
        }
        else
        {
            UiGui.TextWrapped($"Import Schedule '{preview.Name}'?");
            UiGui.TextUnformatted($"ID: {preview.Id}");
            UiGui.TextUnformatted($"Bundled Plans: {preview.BundledPlanCount.ToString(UiText.Current.Culture)}");
            DrawShareReplacementSummary(preview);
            DrawShareCommandReview(preview, ref pendingScheduleShareCommandsConfirmed);
            UiGui.TextWrapped("Imported crew identities are anonymous placeholders. Remap every row in the Plan crew editor before validation or run.");
            UiGui.TextWrapped("Base64 is not encryption. Finish slash commands are preserved verbatim; review them before running an imported Plan.");
        }

        var mutationBlocker = plugin.GetShareMutationBlocker();
        ImGui.BeginDisabled(preview == null || pendingScheduleShareImport == null ||
                            preview.RequiresCommandConfirmation && !pendingScheduleShareCommandsConfirmed ||
                            !string.IsNullOrWhiteSpace(mutationBlocker));
        if (UiGui.SmallButton("Import##dad-share-schedule-confirm-import"))
        {
            var result = plugin.ApplyShareImport(
                pendingScheduleShareImport!,
                pendingScheduleShareCommandsConfirmed);
            scheduleShareStatus = result.Summary;
            if (result.Success)
            {
                selectedScheduleId = result.ResultId;
                var imported = plugin.Configuration.Schedules.FirstOrDefault(candidate =>
                    string.Equals(candidate.ScheduleId, result.ResultId, StringComparison.OrdinalIgnoreCase));
                schedulerScheduleNameBuffer = imported?.DisplayName ?? schedulerScheduleNameBuffer;
            }
            pendingScheduleShareImport = null;
            pendingScheduleSharePreview = null;
            pendingScheduleShareCommandsConfirmed = false;
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (UiGui.SmallButton("Cancel##dad-share-schedule-confirm-cancel"))
        {
            pendingScheduleShareImport = null;
            pendingScheduleSharePreview = null;
            pendingScheduleShareCommandsConfirmed = false;
        }
        if (!string.IsNullOrWhiteSpace(mutationBlocker))
            UiGui.TextDisabled(mutationBlocker);
        ImGui.End();
    }

    private void DrawScheduleEntryEditor(
        DadScheduleDefinition schedule,
        IReadOnlyList<DadPlannerGroup> groups,
        DadScheduleRunState activeRun,
        bool activeScheduleLocked,
        DadScheduleSkipBadgeProjectionResult skipBadges,
        DateTime nowUtc)
    {
        var groupsById = groups.ToLookup(static group => group.GroupId, StringComparer.OrdinalIgnoreCase);
        var duplicateNames = groups
            .GroupBy(static group => group.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Where(static group => group.Count() > 1)
            .Select(static group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (groups.Count == 0)
        {
            DrawMutedNotice("No saved presets are available. Create a preset before adding schedule rows.");
            if (DadUi.Button("Guide: Create a Preset"))
                plugin.OpenSetupWizard(DadGuideFlow.FirstPreset);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(schedulerAddPresetGroupId) ||
                !groupsById.Contains(schedulerAddPresetGroupId))
            {
                schedulerAddPresetGroupId = groups[0].GroupId;
            }

            ImGui.BeginDisabled(activeScheduleLocked);
            DrawSchedulePresetCombo("Add preset", ref schedulerAddPresetGroupId,
                groupsById[schedulerAddPresetGroupId].FirstOrDefault(), groups, duplicateNames, "add");
            ImGui.SameLine();
            if (UiGui.SmallButton("Add"))
            {
                var group = groupsById[schedulerAddPresetGroupId].FirstOrDefault();
                if (group != null)
                {
                    schedule.Entries.Add(new DadScheduleEntry
                    {
                        GroupId = group.GroupId,
                        PresetName = group.DisplayName,
                        RepeatCount = 1,
                    });
                    plugin.SchedulerService.UpdateSchedule(schedule);
                }
            }
            ImGui.EndDisabled();
        }

        if (schedule.Entries.Count == 0)
        {
            DrawMutedNotice("No presets in this schedule.");
            return;
        }

        if (!string.IsNullOrWhiteSpace(skipBadges.HistoryNotice))
            DadUi.Badge(skipBadges.HistoryNotice, DadUiTone.Neutral);

        using var scheduleControls = MaterialTable.PushControls();
        using var tightScheduleRows = MaterialTable.PushTightRows();
        if (!ImGui.BeginTable("dad-schedule-entries", 4, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp))
            return;

        ImGui.TableSetupColumn("Order", ImGuiTableColumnFlags.WidthFixed, MaterialText.Measure("Order").X + 12f);
        ImGui.TableSetupColumn("Preset", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Repeats", ImGuiTableColumnFlags.WidthFixed, MaterialText.Measure("Repeats 999").X + 16f);
        ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed, MaterialText.Measure("Up Down Remove").X + 48f);
        UiGui.TableHeadersRow();

        DadCharacterPool? levelSeekPool = null;
        ILookup<string, ulong>? dailyRewardRoster = null;
        var dailyWindow = DadScheduleRules.GetDailyResetBoundaryUtc(nowUtc);
        var rewardReceipts = plugin.Configuration.DailyRouletteCompletions?
            .Where(receipt => receipt?.ResetBoundaryUtc == dailyWindow).ToArray() ?? [];
        const string completedLabel = "Already Completed";
        for (var index = 0; index < schedule.Entries.Count; index++)
        {
            var entry = schedule.Entries[index];
            var group = groupsById[entry.GroupId].FirstOrDefault();
            var executing = DadScheduleRules.IsExecutingEntry(schedule, entry, activeRun);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            UiGui.TextUnformatted((index + 1).ToString(UiText.Current.Culture));

            var rowVisible = ImGui.IsItemVisible();
            var levelSeekDisplay = activeScheduleLocked
                ? DadLevelSeekDisplayState.None
                : plugin.BuildScheduleLevelSeekDisplay(group, rowVisible, ref levelSeekPool);
            if (levelSeekDisplay.IsSkipIndicated)
            {
                ImGui.TableSetBgColor(
                    ImGuiTableBgTarget.RowBg0,
                    ImGui.GetColorU32(DadUi.WithAlpha(DadUi.Warning, 0.12f)));
            }
            if (executing)
                ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.GetColorU32(DadUi.WithAlpha(DadUi.Accent, 0.22f)));
            var alreadyCompleted = false;
            if (rowVisible && rewardReceipts.Length > 0 && group?.ActivityMode == DadPlannerActivityMode.DailyRoulette)
            {
                var roulette = plugin.PresetProviderService.ResolvePlannerRouletteTarget(group.RouletteTarget);
                if (roulette.IsAvailable)
                {
                    dailyRewardRoster ??= plugin.RosterCatalogService.GetUiSnapshot().Catalog.Characters.ToLookup(
                        static character => DadRosterIdentity.BuildKey(character.AccountKey, character.CharacterKey, 0),
                        static character => character.ContentId, StringComparer.OrdinalIgnoreCase);
                    alreadyCompleted = DadScheduleSkipBadgeProjection.HasCompletedDailyReward(
                        group, roulette.Target, dailyRewardRoster, rewardReceipts, nowUtc);
                }
            }
            skipBadges.Badges.TryGetValue(entry.EntryId, out var skipBadge);
            var badgeWidth = 0f;
            if (skipBadge != null)
                badgeWidth += DadUi.BadgeWidth(skipBadge.Label) * MaterialTheme.Metrics.Scale + ImGui.GetStyle().ItemSpacing.X;
            if (alreadyCompleted)
                badgeWidth += DadUi.BadgeWidth(completedLabel) * MaterialTheme.Metrics.Scale + ImGui.GetStyle().ItemSpacing.X;
            ImGui.TableNextColumn();
            var entryGroupId = entry.GroupId;
            ImGui.BeginDisabled(activeScheduleLocked);
            if (group == null)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, DadUi.Danger);
                UiGui.TextWrapped($"Missing preset: {FormatText(entry.PresetName, entry.GroupId)}");
                ImGui.PopStyleColor();
            }
            if (levelSeekDisplay.IsSkipIndicated)
                ImGui.PushStyleColor(ImGuiCol.Text, DadUi.Warning);
            bool presetChanged;
            using (UiGui.PushCellFields())
                presetChanged = DrawSchedulePresetCombo(
                    $"##schedule-entry-preset-{entry.EntryId}",
                    ref entryGroupId,
                    group,
                    groups,
                    duplicateNames,
                    entry.EntryId,
                    badgeWidth);
            if (levelSeekDisplay.IsSkipIndicated)
                ImGui.PopStyleColor();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) &&
                !string.IsNullOrWhiteSpace(levelSeekDisplay.Tooltip))
            {
                UiGui.SetTooltip(levelSeekDisplay.Tooltip);
            }
            if (presetChanged)
            {
                var selected = groupsById[entryGroupId].FirstOrDefault();
                if (selected != null)
                {
                    entry.GroupId = selected.GroupId;
                    entry.PresetName = selected.DisplayName;
                    entry.UpdatedAtUtc = DateTime.UtcNow;
                    plugin.SchedulerService.UpdateSchedule(schedule);
                }
            }
            ImGui.EndDisabled();
            if (skipBadge != null)
            {
                ImGui.SameLine();
                DadUi.Badge(skipBadge.Label, DadUiTone.Warning, stayInline: true);
                if (ImGui.IsItemHovered() && !string.IsNullOrWhiteSpace(skipBadge.Tooltip))
                    UiGui.SetTooltip(skipBadge.Tooltip);
            }
            if (alreadyCompleted)
            {
                ImGui.SameLine();
                DadUi.Badge(completedLabel, DadUiTone.Success, stayInline: true);
                if (ImGui.IsItemHovered())
                    UiGui.SetTooltip("Saved receipts show that every checked character already received this roulette’s reward in the current daily window.");
            }
            if (executing)
                DadUi.Badge("Running now", DadUiTone.Accent);

            ImGui.TableNextColumn();
            var repeat = entry.RepeatCount;
            ImGui.BeginDisabled(activeScheduleLocked);
            ImGui.SetNextItemWidth(-1f);
            if (UiGui.InputInt($"##schedule-entry-repeat-{entry.EntryId}", ref repeat))
            {
                entry.RepeatCount = Math.Clamp(repeat, DadScheduleRules.MinRepeatCount, DadScheduleRules.MaxRepeatCount);
                entry.UpdatedAtUtc = DateTime.UtcNow;
                plugin.SchedulerService.UpdateSchedule(schedule);
            }
            ImGui.EndDisabled();

            ImGui.TableNextColumn();
            var changedOrder = false;
            ImGui.BeginDisabled(activeScheduleLocked || index == 0);
            if (UiGui.SmallButton($"Up##schedule-entry-up-{entry.EntryId}"))
            {
                (schedule.Entries[index - 1], schedule.Entries[index]) = (schedule.Entries[index], schedule.Entries[index - 1]);
                plugin.SchedulerService.UpdateSchedule(schedule);
                changedOrder = true;
            }
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(activeScheduleLocked || index >= schedule.Entries.Count - 1);
            if (UiGui.SmallButton($"Down##schedule-entry-down-{entry.EntryId}"))
            {
                (schedule.Entries[index + 1], schedule.Entries[index]) = (schedule.Entries[index], schedule.Entries[index + 1]);
                plugin.SchedulerService.UpdateSchedule(schedule);
                changedOrder = true;
            }
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(activeScheduleLocked);
            if (UiGui.SmallButton($"Remove##schedule-entry-remove-{entry.EntryId}"))
            {
                schedule.Entries.RemoveAt(index);
                plugin.SchedulerService.UpdateSchedule(schedule);
                changedOrder = true;
            }
            ImGui.EndDisabled();
            if (changedOrder)
                break;
        }

        ImGui.EndTable();
    }

    private bool DrawSchedulePresetCombo(
        string label,
        ref string groupId,
        DadPlannerGroup? selectedGroup,
        IReadOnlyList<DadPlannerGroup> groups,
        IReadOnlySet<string> duplicateNames,
        string idSuffix,
        float reservedWidth = 0)
    {
        var currentGroupId = groupId;
        var preview = selectedGroup == null
            ? "(missing)"
            : FormatPlannerGroupChoice(selectedGroup.DisplayName, selectedGroup.GroupId, duplicateNames);
        var changed = false;
        ImGui.SetNextItemWidth(MathF.Min(360f, MathF.Max(ImGui.GetFrameHeight(), ImGui.GetContentRegionAvail().X - reservedWidth)));
        if (!UiGui.BeginCombo($"{label}##dad-schedule-preset-{idSuffix}", preview))
            return false;

        foreach (var group in groups)
        {
            var selected = string.Equals(group.GroupId, currentGroupId, StringComparison.OrdinalIgnoreCase);
            if (UiGui.Selectable(FormatPlannerGroupChoice(group.DisplayName, group.GroupId, duplicateNames), selected))
            {
                groupId = group.GroupId;
                currentGroupId = group.GroupId;
                changed = true;
            }
            if (selected)
                ImGui.SetItemDefaultFocus();
        }

        UiGui.EndCombo();
        return changed;
    }

    private void DrawScheduleRecentResults(DadScheduleSnapshot snapshot, string scheduleId)
    {
        ImGui.Separator();
        UiGui.TextUnformatted(string.IsNullOrWhiteSpace(scheduleId) ? "Schedule history" : "Recent schedule runs");
        var results = snapshot.RecentResults
            .Where(result => string.IsNullOrWhiteSpace(scheduleId) ||
                             string.Equals(result.ScheduleId, scheduleId, StringComparison.OrdinalIgnoreCase))
            .Take(string.IsNullOrWhiteSpace(scheduleId) ? 20 : 8)
            .ToList();
        if (results.Count == 0)
        {
            DrawMutedNotice("No terminal schedule runs recorded yet.");
            return;
        }

        using var tightHistoryRows = DadPresentation.Compact ? MaterialTable.PushTightRows() : default;
        if (!ImGui.BeginTable("dad-schedule-history", 5, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp))
            return;

        ImGui.TableSetupColumn("Done");
        ImGui.TableSetupColumn("Status");
        ImGui.TableSetupColumn("Mode");
        ImGui.TableSetupColumn("Progress");
        ImGui.TableSetupColumn("Summary");
        UiGui.TableHeadersRow();

        foreach (var result in results)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(FormatTime(result.CompletedAtUtc));
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(result.Status.ToString());
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(result.DryRun ? "dry-run" : result.ManualRun ? "manual" : "daily");
            ImGui.TableNextColumn();
            UiGui.TextUnformatted($"{result.CompletedEntryExecutions}/{result.TotalEntryExecutions}");
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(FormatText(result.BlockedReason, result.Summary));
        }

        ImGui.EndTable();
    }

    private void DrawCrewQueueSection()
    {
        var queue = plugin.SchedulerService.GetQueueSnapshot();
        DrawSectionHeader("Queue", "Dad Coordinator runs one active job; new requests wait behind it.");
        DrawStatusRow("Summary", queue.Summary);
        DrawStatusRow("Active owner", FormatText(queue.ActiveQueueOwner, "(none)"));

        if (queue.PendingJobs.Count == 0)
        {
            DrawMutedNotice("No queued scheduler jobs.");
        }
        else if (ImGui.BeginTable("dad-scheduler-queue", 9, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Type");
            ImGui.TableSetupColumn("Preset");
            ImGui.TableSetupColumn("Owner");
            ImGui.TableSetupColumn("Priority");
            ImGui.TableSetupColumn("Eligible");
            ImGui.TableSetupColumn("Map");
            ImGui.TableSetupColumn("Targets");
            ImGui.TableSetupColumn("Status");
            ImGui.TableSetupColumn("Edit");
            UiGui.TableHeadersRow();

            foreach (var job in queue.PendingJobs)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(job.JobType.ToString());
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(FormatText(job.PresetName, job.GroupId));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(FormatText(job.RequestedBy, "(scheduler)"));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(job.Priority.ToString(UiText.Current.Culture));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(job.NextEligibleTimeUtc.HasValue ? FormatTime(job.NextEligibleTimeUtc) : "now");
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(job.JobType == DadSchedulerJobType.MapCrew
                    ? $"{job.MapMode}{(string.IsNullOrWhiteSpace(job.MapRunTemplate) ? string.Empty : $" / {job.MapRunTemplate}")}"
                    : "-");
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(job.TargetCharacterKeys.Count == 0
                    ? FormatRosterTargets(job.TargetCharacters)
                    : FormatRosterTargets(job.TargetCharacters, plugin.KrangleService.FormatCharacterKeys(job.TargetCharacterKeys)));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(FormatText(job.StatusSummary, job.BlockedReason));
                ImGui.TableNextColumn();
                if (UiGui.SmallButton($"Cancel##dad-cancel-job-{job.JobId}"))
                    plugin.CancelScheduledJobFromJson(DadIpcJson.Serialize(new DadCancelScheduledJobRequest
                    {
                        JobId = job.JobId,
                        Reason = "Cancelled from Crew / Scheduler queue.",
                    }));
            }

            ImGui.EndTable();
        }

        DrawSchedulerRecentResults(queue);
    }

    private void DrawSchedulerRecentResults(DadSchedulerQueueSnapshot queue)
    {
        ImGui.Separator();
        UiGui.TextUnformatted("Recent terminal jobs");
        if (queue.RecentResults.Count == 0)
        {
            DrawMutedNotice("No terminal scheduler history recorded yet.");
            return;
        }

        using var tightSchedulerHistoryRows = DadPresentation.Compact ? MaterialTable.PushTightRows() : default;
        if (!ImGui.BeginTable("dad-scheduler-history", 7, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp))
            return;

        ImGui.TableSetupColumn("Done");
        ImGui.TableSetupColumn("Type");
        ImGui.TableSetupColumn("Preset");
        ImGui.TableSetupColumn("Owner");
        ImGui.TableSetupColumn("Phase");
        ImGui.TableSetupColumn("Result");
        ImGui.TableSetupColumn("Summary");
        UiGui.TableHeadersRow();

        foreach (var result in queue.RecentResults.Take(12))
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(FormatTime(result.CompletedAtUtc));
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(result.JobType.ToString());
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(FormatText(result.PresetName, result.GroupId));
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(FormatText(result.RequestedBy, "(scheduler)"));
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(result.FinalPhase.ToString());
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(result.Success ? "success" : "blocked");
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(FormatText(result.BlockedReason, result.Summary));
        }

        ImGui.EndTable();
    }

    private void DrawCrewActiveJobSection()
    {
        var state = plugin.SchedulerService.CurrentState;
        var queue = plugin.SchedulerService.GetQueueSnapshot();
        var run = plugin.RunCoordinatorService.GetLocalResult();
        var worker = plugin.WorkerExecutionService.GetStatus();
        DrawSectionHeader("Active Job", "Current orchestration, worker execution, typed wake takeover readiness, and durable results.");
        DrawStatusRow("Run", $"{run.Status} / {run.Phase} / {run.ModuleId}");
        DrawStatusRow("Run summary", run.Summary);
        DrawStatusRow("Worker", $"{worker.Role} / {worker.State} / {worker.Summary}");
        DrawStatusRow("Leases", run.Leases.Count == 0
            ? "(none)"
            : string.Join(" | ", run.Leases.Select(static lease => $"{lease.SlotId}:{lease.State}@{lease.ExpiresUtc:HH:mm:ss}")));
        DrawStatusRow("State", $"{state.JobType} | {state.Phase}");
        DrawStatusRow("Summary", state.Summary);
        DrawStatusRow("Job", FormatText(state.JobId, "(none)"));
        DrawStatusRow("Owner", FormatText(state.RequestedBy, "(scheduler)"));
        DrawStatusRow("Preset", FormatText(state.PresetName, "(none)"));
        if (!string.IsNullOrWhiteSpace(state.ScheduleRunId))
            DrawStatusRow("Schedule", $"entry {state.ScheduleEntryIndex + 1}, repeat {state.ScheduleRepeatIteration} | {state.ScheduleRunId}");
        if (queue.ActiveJob?.JobType == DadSchedulerJobType.MapCrew)
            DrawStatusRow("Map crew", $"{queue.ActiveJob.MapMode}{(string.IsNullOrWhiteSpace(queue.ActiveJob.MapRunTemplate) ? string.Empty : $" | {queue.ActiveJob.MapRunTemplate}")}");
        DrawStatusRow("Queue", queue.Summary);
        if (!string.IsNullOrWhiteSpace(state.BlockedReason))
            DrawStatusRow("Blocker", state.BlockedReason);

        if (state.Slots.Count == 0)
        {
            DrawMutedNotice("No active scheduler slot state.");
            return;
        }

        using var tightSlotRows = DadPresentation.Compact ? MaterialTable.PushTightRows() : default;
        if (!ImGui.BeginTable("dad-active-scheduler-slots", 8, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp))
            return;

        ImGui.TableSetupColumn("Slot");
        ImGui.TableSetupColumn("Account");
        ImGui.TableSetupColumn("Target");
        ImGui.TableSetupColumn("Active");
        ImGui.TableSetupColumn("Wake");
        ImGui.TableSetupColumn("Takeover");
        ImGui.TableSetupColumn("Ready");
        ImGui.TableSetupColumn("Status");
        UiGui.TableHeadersRow();

        foreach (var slot in state.Slots)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(slot.SlotId);
            ImGui.TableNextColumn();
            MaterialText.Text(slot.RequiredAccountKey.Value);
            ImGui.TableNextColumn();
            MaterialText.Text(FormatOperatorCharacterKey(slot.RequiredCharacterKey.Value, "(any)"));
            ImGui.TableNextColumn();
            MaterialText.Text(FormatOperatorCharacterKey(slot.ActiveCharacterKey.Value, "(offline)"));
            ImGui.TableNextColumn();
            UiGui.TextUnformatted($"{DadDebugUiRules.FormatWakePolicy(slot.WakePolicy, plugin.Configuration.DebugUiEnabled)} / {slot.RosterVisibility}{(slot.NeedsRosterUpdate ? " / needs update" : string.Empty)}");
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(slot.WakePolicy == DadSchedulerWakePolicy.LaunchIfOffline
                ? slot.TakeoverStage == DadWakeTakeoverStage.Ready && !slot.Ready
                    ? "heartbeat revalidation failed"
                    : $"{slot.TakeoverStatus} / {slot.TakeoverStage}{(slot.RelogIssued ? " / relog sent" : string.Empty)}"
                : slot.WakePolicy == DadSchedulerWakePolicy.LoadCharacterIfOnline
                    ? "stub / no commands"
                    : "none");
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(slot.Ready
                ? "ready"
                : slot.IsOnline && !slot.CorrectCharacter
                    ? $"mismatch: active {FormatOperatorCharacterKey(slot.ActiveCharacterKey.Value, "unknown")}"
                : slot.IsOnline
                    ? "target online / not ready"
                    : slot.ClientConnected
                        ? "client connected / character offline"
                        : "client missing");
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(FormatOperatorText(FormatText(slot.BlockedReason, slot.Summary), "(none)"));
        }

        ImGui.EndTable();
    }

    private void DrawRunHistory()
    {
        var history = plugin.Configuration.RunHistory ?? [];
        ImGui.Separator();
        UiGui.TextUnformatted("Run history");
        if (history.Count == 0)
        {
            UiGui.TextDisabled("No durable run results.");
            return;
        }

        using var tightRunHistoryRows = DadPresentation.Compact ? MaterialTable.PushTightRows() : default;
        if (!ImGui.BeginTable("dad-run-history", 5, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable))
            return;
        ImGui.TableSetupColumn("Completed");
        ImGui.TableSetupColumn("Module");
        ImGui.TableSetupColumn("Status");
        ImGui.TableSetupColumn("Request");
        ImGui.TableSetupColumn("Summary");
        UiGui.TableHeadersRow();
        foreach (var result in history)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(result.CompletedAtUtc?.ToLocalTime().ToString("g", UiText.Current.Culture) ?? "-");
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(result.ModuleId.ToString());
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(result.Status.ToString());
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(result.RequestId);
            ImGui.TableNextColumn();
            UiGui.TextWrapped(result.Summary);
        }
        ImGui.EndTable();
    }

    private void DrawRosterAccountSelector(DadAccountRosterCatalog catalog)
    {
        var options = GetRosterAccountOptions(catalog);
        var unassignedCount = catalog.Characters.Count(static character => character.AccountKey.IsEmpty);
        var accountOptionCount = options.Count;

        if (!string.IsNullOrWhiteSpace(rosterAccountFilter) &&
            !string.Equals(rosterAccountFilter, RosterUnassignedAccountFilter, StringComparison.OrdinalIgnoreCase) &&
            options.All(option => !MatchesRosterAccountOptionFilter(option, rosterAccountFilter)))
        {
            rosterAccountFilter = string.Empty;
        }

        var selected = options.FirstOrDefault(option => MatchesRosterAccountOptionFilter(option, rosterAccountFilter));
        var preview = string.Equals(rosterAccountFilter, RosterUnassignedAccountFilter, StringComparison.OrdinalIgnoreCase)
            ? $"Unassigned ({unassignedCount})"
            : selected == null
            ? $"All accounts ({accountOptionCount})"
            : $"{FormatRosterAccountOption(selected)} ({selected.AssignedCharacterCount})";

        ImGui.SetNextItemWidth(MathF.Min(280f, ImGui.GetContentRegionAvail().X));
        if (!UiGui.BeginCombo("Account", preview))
            return;

        if (UiGui.Selectable($"All accounts ({accountOptionCount})", string.IsNullOrWhiteSpace(rosterAccountFilter)))
        {
            rosterAccountFilter = string.Empty;
            rosterAccountInitialized = true;
        }
        if (string.IsNullOrWhiteSpace(rosterAccountFilter))
            ImGui.SetItemDefaultFocus();

        if (UiGui.Selectable($"Unassigned ({unassignedCount})", string.Equals(rosterAccountFilter, RosterUnassignedAccountFilter, StringComparison.OrdinalIgnoreCase)))
        {
            rosterAccountFilter = RosterUnassignedAccountFilter;
            rosterAccountInitialized = true;
        }
        if (string.Equals(rosterAccountFilter, RosterUnassignedAccountFilter, StringComparison.OrdinalIgnoreCase))
            ImGui.SetItemDefaultFocus();

        foreach (var option in options)
        {
            var isSelected = MatchesRosterAccountOptionFilter(option, rosterAccountFilter);
            if (UiGui.Selectable($"{FormatRosterAccountOption(option)} ({option.AssignedCharacterCount})", isSelected))
            {
                rosterAccountFilter = BuildRosterAccountFilterKey(option);
                rosterAccountInitialized = true;
            }
            if (isSelected)
                ImGui.SetItemDefaultFocus();
        }

        UiGui.EndCombo();
    }

    private enum RosterBrowseResetMode
    {
        AllRows,
        LocalAccount,
        KeepSelectedAccount,
    }

    private void ResetRosterBrowseFilters(DadAccountRosterCatalog catalog, RosterBrowseResetMode mode)
    {
        rosterSearch = string.Empty;
        rosterAssignedFilter = string.Empty;
        rosterVisibilityFilter = string.Empty;
        rosterWorldDcFilter = string.Empty;
        rosterSourceFilter = string.Empty;
        rosterClientFilter = string.Empty;
        rosterStaleOnly = false;
        rosterSelectedRows.Clear();

        switch (mode)
        {
            case RosterBrowseResetMode.LocalAccount:
                rosterAccountFilter = string.Empty;
                rosterAccountInitialized = false;
                EnsureRosterAccountSelection(catalog);
                break;
            case RosterBrowseResetMode.KeepSelectedAccount:
                EnsureRosterAccountSelection(catalog);
                break;
            default:
                rosterAccountFilter = string.Empty;
                rosterAccountInitialized = true;
                break;
        }
    }

    private List<DadRosterAccountOption> GetRosterAccountOptions(DadAccountRosterCatalog catalog)
    {
        var options = new Dictionary<string, DadRosterAccountOption>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in catalog.Accounts.Count > 0 ? catalog.Accounts : plugin.RosterCatalogService.GetAccountDirectory())
        {
            if (source.AccountKey.IsEmpty)
                continue;

            var accountKey = (source.AccountKey.Value ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(accountKey))
                continue;

            var candidate = source.Clone();
            candidate.AccountKey = new DadAccountKey(accountKey);
            candidate.AccountAlias = candidate.AccountAlias?.Trim() ?? string.Empty;
            candidate.DisplayName = ResolveRosterAccountDisplayName(candidate);
            candidate.SourceClientInstanceId = string.Empty;

            if (!options.TryGetValue(accountKey, out var existing))
            {
                options[accountKey] = candidate;
                continue;
            }

            if (ShouldUseRosterAccountDisplayName(existing, candidate))
            {
                existing.AccountAlias = candidate.AccountAlias;
                existing.DisplayName = candidate.DisplayName;
            }

            if (existing.SourceWorkerSessionId.IsEmpty)
                existing.SourceWorkerSessionId = candidate.SourceWorkerSessionId;
            existing.IsLocal |= candidate.IsLocal;
            existing.AssignedCharacterCount = Math.Max(existing.AssignedCharacterCount, candidate.AssignedCharacterCount);
        }

        foreach (var option in options.Values)
        {
            var count = catalog.Characters
                .Where(character => !character.AccountKey.IsEmpty &&
                                    DadRosterIdentity.SameAccount(character.AccountKey, option.AccountKey))
                .DistinctBy(DadRosterIdentity.BuildKey, StringComparer.OrdinalIgnoreCase)
                .Count();
            option.AssignedCharacterCount = Math.Max(option.AssignedCharacterCount, count);
        }

        return options.Values
            .OrderByDescending(static option => option.IsLocal)
            .ThenBy(static option => option.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static option => option.AccountKey.Value, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void EnsureRosterAccountSelection(DadAccountRosterCatalog catalog)
    {
        var options = GetRosterAccountOptions(catalog);
        var hasValidFilter = string.IsNullOrWhiteSpace(rosterAccountFilter) ||
                             string.Equals(rosterAccountFilter, RosterUnassignedAccountFilter, StringComparison.OrdinalIgnoreCase) ||
                             options.Any(option => MatchesRosterAccountOptionFilter(option, rosterAccountFilter));
        if (!hasValidFilter)
        {
            rosterAccountFilter = string.Empty;
            rosterAccountInitialized = false;
        }

        if (rosterAccountInitialized)
            return;

        var currentAccountId = plugin.Configuration.ClientAccountId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(currentAccountId))
            currentAccountId = plugin.ConfigManager.CurrentAccountId?.Trim() ?? string.Empty;
        var preferred = options.FirstOrDefault(option =>
                            option.IsLocal &&
                            !string.IsNullOrWhiteSpace(currentAccountId) &&
                            string.Equals(option.AccountKey.Value, currentAccountId, StringComparison.OrdinalIgnoreCase))
                        ?? options.FirstOrDefault(static option => option.IsLocal)
                        ?? options.FirstOrDefault(option =>
                            !string.IsNullOrWhiteSpace(currentAccountId) &&
                            string.Equals(option.AccountKey.Value, currentAccountId, StringComparison.OrdinalIgnoreCase))
                        ?? (options.Count == 1 ? options[0] : null);
        if (preferred != null)
        {
            rosterAccountFilter = BuildRosterAccountFilterKey(preferred);
            rosterAccountInitialized = true;
            return;
        }

        if (options.Count > 0 && !string.IsNullOrWhiteSpace(currentAccountId))
            rosterAccountInitialized = true;
    }

    private IEnumerable<DadRosterCharacter> GetAccountScopedRosterCharacters(IEnumerable<DadRosterCharacter> characters)
    {
        var accountFilter = rosterAccountFilter.Trim();
        return characters.Where(character => string.IsNullOrWhiteSpace(accountFilter) ||
                                             string.Equals(accountFilter, RosterUnassignedAccountFilter, StringComparison.OrdinalIgnoreCase) && character.AccountKey.IsEmpty ||
                                             MatchesRosterAccountFilter(character, accountFilter));
    }

    private string BuildSelectedRosterAccountSummary(DadAccountRosterCatalog catalog, IReadOnlyList<DadRosterCharacter> accountScoped)
    {
        var options = GetRosterAccountOptions(catalog);
        var selected = options.FirstOrDefault(option => MatchesRosterAccountOptionFilter(option, rosterAccountFilter));
        var label = string.Equals(rosterAccountFilter, RosterUnassignedAccountFilter, StringComparison.OrdinalIgnoreCase)
            ? "Unassigned"
            : string.IsNullOrWhiteSpace(rosterAccountFilter)
                ? "All accounts"
                : selected == null ? rosterAccountFilter : FormatRosterAccountOption(selected);
        var active = accountScoped.Count(static character => character.Visibility == DadRosterVisibility.Active);
        var hidden = accountScoped.Count(static character => character.Visibility == DadRosterVisibility.Hidden);
        var ignored = accountScoped.Count(static character => character.Visibility == DadRosterVisibility.Ignored);
        var needsUpdate = accountScoped.Count(static character => character.NeedsRosterUpdate);
        var stale = accountScoped.Count(static character => character.IsStale);
        return $"{label}: {accountScoped.Count} row(s), {active} active, {hidden} hidden, {ignored} ignored, {needsUpdate} need update, {stale} stale.";
    }

    private void DrawRosterVisibilityTabs(IReadOnlyList<DadRosterCharacter> accountScoped)
    {
        DrawRosterVisibilityTab("Active", DadRosterVisibility.Active.ToString(), accountScoped.Count(static character => character.Visibility == DadRosterVisibility.Active));
        ImGui.SameLine();
        DrawRosterVisibilityTab("Hidden", DadRosterVisibility.Hidden.ToString(), accountScoped.Count(static character => character.Visibility == DadRosterVisibility.Hidden));
        ImGui.SameLine();
        DrawRosterVisibilityTab("Ignored", DadRosterVisibility.Ignored.ToString(), accountScoped.Count(static character => character.Visibility == DadRosterVisibility.Ignored));
        ImGui.SameLine();
        DrawRosterVisibilityTab("Needs update", RosterNeedsUpdateFilter, accountScoped.Count(static character => character.NeedsRosterUpdate));
        ImGui.SameLine();
        DrawRosterVisibilityTab("All", string.Empty, accountScoped.Count);
    }

    private void DrawRosterVisibilityTab(string label, string value, int count)
    {
        var selected = string.IsNullOrWhiteSpace(value)
            ? string.IsNullOrWhiteSpace(rosterVisibilityFilter)
            : string.Equals(rosterVisibilityFilter, value, StringComparison.OrdinalIgnoreCase);
        if (UiGui.RadioButton($"{label} ({count})", selected))
            rosterVisibilityFilter = value;
    }

    private void DrawEmptyRosterFilterNotice(DadAccountRosterCatalog catalog)
    {
        if (catalog.Characters.Count == 0)
        {
            DrawMutedNotice("No roster characters available.");
            return;
        }

        var filters = BuildRosterActiveFilterSummary(catalog);
        if (string.IsNullOrWhiteSpace(filters))
        {
            DrawMutedNotice("No roster characters match current filters.");
            return;
        }

        DrawMutedNotice($"No roster characters match current filters: {filters}.");
        if (UiGui.SmallButton("Show all rows"))
            ResetRosterBrowseFilters(catalog, RosterBrowseResetMode.AllRows);
    }

    private void DrawRosterAdvancedFilters(DadAccountRosterCatalog catalog)
    {
        if (UiGui.SmallButton("Browse all accounts"))
        {
            rosterAccountFilter = string.Empty;
            rosterAccountInitialized = true;
        }

        ImGui.SameLine();
        if (UiGui.SmallButton("Use local account"))
        {
            rosterAccountInitialized = false;
            EnsureRosterAccountSelection(catalog);
        }

        ImGui.SameLine();
        if (UiGui.SmallButton("Copy roster JSON"))
        {
            ImGui.SetClipboardText(DadIpcJson.Serialize(catalog));
            plugin.PrintStatus("Copied Dad roster catalog JSON.");
        }

        DrawRosterAssignmentSelector(catalog);
        ImGui.SameLine();
        DrawRosterWorldDcSelector(catalog);
        ImGui.SameLine();
        DrawRosterSourceSelector(catalog);
        ImGui.SameLine();
        DrawRosterClientSelector(catalog);
        ImGui.SameLine();
        UiGui.Checkbox("Stale only", ref rosterStaleOnly);
        ImGui.SameLine();
        if (UiGui.SmallButton("Clear secondary filters"))
        {
            rosterSearch = string.Empty;
            rosterAssignedFilter = string.Empty;
            rosterVisibilityFilter = DadRosterVisibility.Active.ToString();
            rosterWorldDcFilter = string.Empty;
            rosterSourceFilter = string.Empty;
            rosterClientFilter = string.Empty;
            rosterStaleOnly = false;
        }

        DrawRosterAccountTools(catalog);
    }

    private void DrawRosterAccountTools(DadAccountRosterCatalog catalog)
    {
        ImGui.Separator();
        UiGui.TextUnformatted("Account tools");
        if (DrawClearAllAccountDataButton("dad-roster-clear-all-account-data"))
        {
            rosterAccountFilter = string.Empty;
            rosterAssignedFilter = string.Empty;
            rosterSelectedRows.Clear();
            rosterAccountInitialized = false;
            DrawDeleteAccountPopup(catalog);
            return;
        }

        var accountOptions = GetRosterAccountToolOptions(catalog);
        if (accountOptions.Count == 0)
        {
            UiGui.TextDisabled("No Dad roster accounts.");
            DrawDeleteAccountPopup(catalog);
            return;
        }

        using var accountControls = MaterialTable.PushControls();
        using var tightAccountRows = MaterialTable.PushTightRows();
        if (!ImGui.BeginTable("dad-roster-account-tools", 6, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp))
        {
            DrawDeleteAccountPopup(catalog);
            return;
        }

        ImGui.TableSetupColumn("Account key");
        ImGui.TableSetupColumn("Alias");
        ImGui.TableSetupColumn("Config");
        ImGui.TableSetupColumn("Rows");
        ImGui.TableSetupColumn("Characters");
        ImGui.TableSetupColumn("Actions");
        UiGui.TableHeadersRow();

        foreach (var option in accountOptions)
        {
            var accountKey = option.AccountKey;
            var accountId = accountKey.Value?.Trim() ?? string.Empty;
            var account = plugin.ConfigManager.GetAccount(accountKey);
            var rowCount = catalog.Characters
                .Where(character => !character.AccountKey.IsEmpty &&
                                    DadRosterIdentity.SameAccount(character.AccountKey, accountKey))
                .DistinctBy(DadRosterIdentity.BuildKey, StringComparer.OrdinalIgnoreCase)
                .Count();

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(accountId);
            ImGui.TableNextColumn();
            if (account != null)
            {
                var alias = plugin.GetAccountAliasEditValue(accountKey, account.AccountAlias);
                ImGui.SetNextItemWidth(-1f);
                if (UiGui.InputText($"##dad-roster-account-alias-{accountId}", ref alias, 96))
                    plugin.QueueDebouncedAccountAliasEdit(accountKey, account.AccountAlias, alias);
            }
            else
            {
                MaterialText.Text(ResolveRosterAccountDisplayName(option));
            }

            ImGui.TableNextColumn();
            UiGui.TextUnformatted(account == null ? "copy only" : "local");
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(rowCount.ToString(UiText.Current.Culture));
            ImGui.TableNextColumn();
            var characterLabels = GetRosterAccountCharacterLabels(catalog, accountKey, account);
            UiGui.TextWrapped(characterLabels.Count == 0 ? "(none)" : string.Join(", ", characterLabels));
            ImGui.TableNextColumn();
            if (UiGui.SmallButton($"Show in roster##dad-roster-show-account-{accountId}"))
                ShowAccountInRoster(accountKey);
            ImGui.SameLine();
            if (account != null)
            {
                if (DrawCtrlShiftSmallButton(
                        "Delete",
                        $"dad-roster-delete-account-{accountId}",
                        "Click to delete this local Dad account config and Dad roster metadata. XADB snapshots stay untouched.",
                        "Hold Ctrl+Shift to delete this local Dad account config and Dad roster metadata. XADB snapshots stay untouched."))
                {
                    pendingDeleteAccountId = account.AccountId;
                    ImGui.OpenPopup("Confirm delete account##dad-roster-delete-account");
                }
            }
            else if (DrawCtrlShiftSmallButton(
                         "Forget account copies",
                         $"dad-roster-forget-account-{accountId}",
                         "Click to forget local Dad roster metadata for this remote account. XADB snapshots and remote Dad data stay untouched.",
                         "Hold Ctrl+Shift to forget local Dad roster metadata for this remote account. XADB snapshots and remote Dad data stay untouched."))
            {
                ForgetAccountCopies(accountKey, ResolveRosterAccountDisplayName(option));
            }
        }

        ImGui.EndTable();
        DrawDeleteAccountPopup(catalog);
    }

    private IReadOnlyList<string> GetRosterAccountCharacterLabels(
        DadAccountRosterCatalog catalog,
        DadAccountKey accountKey,
        AccountConfig? account)
        => (account == null ? Enumerable.Empty<string>() : account.Characters.Keys)
            .Concat(catalog.Characters
                .Where(character => DadRosterIdentity.SameAccount(character.AccountKey, accountKey))
                .Select(static character => character.CharacterKey.Value))
            .Where(static key => !string.IsNullOrWhiteSpace(key))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(key => FormatOperatorCharacterKey(key, "(unknown)"))
            .ToList();

    private void ShowAccountInRoster(DadAccountKey accountKey)
    {
        var state = DadRosterBrowseFilterState.ShowAccount(accountKey);
        rosterSearch = state.Search;
        rosterAccountFilter = state.Account;
        rosterAssignedFilter = state.Assigned;
        rosterVisibilityFilter = state.Visibility;
        rosterWorldDcFilter = state.WorldDc;
        rosterSourceFilter = state.Source;
        rosterClientFilter = state.Client;
        rosterStaleOnly = state.StaleOnly;
        rosterSelectedRows.Clear();
        rosterAccountInitialized = true;
    }

    private void ForgetAccountCopies(DadAccountKey accountKey, string label)
    {
        var purged = plugin.ForgetDadAccountCopies(accountKey);
        if (MatchesRosterAccountFilterKey(accountKey.Value, rosterAccountFilter))
        {
            rosterAccountFilter = string.Empty;
            rosterAccountInitialized = true;
        }
        rosterSelectedRows.Clear();
        plugin.PrintStatus(purged
            ? $"Forgot local Dad roster copies for '{label}'. XADB snapshots and remote Dad data untouched."
            : $"No local Dad roster copies found for '{label}'.");
    }

    private List<DadRosterAccountOption> GetRosterAccountToolOptions(DadAccountRosterCatalog catalog)
    {
        var options = GetRosterAccountOptions(catalog);
        foreach (var account in plugin.ConfigManager.GetAllAccounts())
        {
            var accountKey = new DadAccountKey(account.AccountId);
            if (accountKey.IsEmpty ||
                options.Any(option => DadRosterIdentity.SameAccount(option.AccountKey, accountKey)))
            {
                continue;
            }

            options.Add(new DadRosterAccountOption
            {
                AccountKey = accountKey,
                AccountAlias = account.AccountAlias,
                DisplayName = string.IsNullOrWhiteSpace(account.AccountAlias)
                    ? account.AccountId
                    : account.AccountAlias.Trim(),
                IsLocal = true,
                OwnerOnline = true,
                AssignedCharacterCount = account.Characters.Count,
            });
        }

        return options
            .OrderByDescending(static option => option.IsLocal)
            .ThenBy(static option => ResolveRosterAccountDisplayName(option), StringComparer.OrdinalIgnoreCase)
            .ThenBy(static option => option.AccountKey.Value, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private bool DrawClearAllAccountDataButton(string id)
    {
        var enabled = ImGui.GetIO().KeyCtrl && ImGui.GetIO().KeyShift;
        ImGui.BeginDisabled(!enabled);
        var clicked = UiGui.SmallButton($"Clear all account data##{id}");
        ImGui.EndDisabled();

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            UiGui.SetTooltip(enabled
                ? "Click to clear Dad account data. XADB snapshots stay untouched."
                : "Hold Ctrl+Shift to enable. Deletes Dad account configs and clears roster/planner account assignments. XADB snapshots stay untouched.");
        }

        if (!clicked)
            return false;

        pendingDeleteAccountId = string.Empty;
        var result = plugin.ClearAllDadAccountData();
        plugin.PrintStatus(result.ToStatusMessage());
        return true;
    }

    private static bool DrawCtrlShiftSmallButton(
        string label,
        string id,
        string enabledTooltip,
        string disabledTooltip)
    {
        var enabled = ImGui.GetIO().KeyCtrl && ImGui.GetIO().KeyShift;
        ImGui.BeginDisabled(!enabled);
        var clicked = UiGui.SmallButton($"{label}##{id}");
        ImGui.EndDisabled();

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            UiGui.SetTooltip(enabled ? enabledTooltip : disabledTooltip);

        return clicked;
    }

    private void DrawDeleteAccountPopup(DadAccountRosterCatalog catalog)
    {
        bool popupVisible;
        using (MaterialSkin.BackdropStyle(popup: true))
            popupVisible = ImGui.BeginPopup("Confirm delete account##dad-roster-delete-account");
        if (!popupVisible)
            return;
        plugin.DrawWindowBackdrop(this);

        var account = plugin.ConfigManager.GetAccount(new DadAccountKey(pendingDeleteAccountId));
        if (account == null)
        {
            UiGui.TextUnformatted("No account selected.");
            if (UiGui.SmallButton("Close"))
                ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        var rowCount = catalog.Characters
            .Where(character => !character.AccountKey.IsEmpty &&
                                DadRosterIdentity.SameAccount(character.AccountKey, new DadAccountKey(account.AccountId)))
            .DistinctBy(DadRosterIdentity.BuildKey, StringComparer.OrdinalIgnoreCase)
            .Count();
        UiGui.TextWrapped($"Delete Dad account '{account.AccountAlias}' ({account.AccountId})?");
        UiGui.TextDisabled($"Removes local Dad config plus Dad roster metadata for {rowCount} row(s). XADB snapshots stay untouched.");
        if (DrawCtrlShiftSmallButton(
                "Delete account",
                "dad-roster-confirm-delete-account",
                "Click to delete this local Dad account config and Dad roster metadata. XADB snapshots stay untouched.",
                "Hold Ctrl+Shift to delete this local Dad account config and Dad roster metadata. XADB snapshots stay untouched."))
        {
            if (plugin.DeleteDadAccount(new DadAccountKey(account.AccountId)))
            {
                if (MatchesRosterAccountFilterKey(account.AccountId, rosterAccountFilter))
                {
                    rosterAccountFilter = string.Empty;
                    rosterAccountInitialized = false;
                }

                plugin.PrintStatus($"Deleted Dad account '{account.AccountAlias}' ({account.AccountId}).");
            }

            pendingDeleteAccountId = string.Empty;
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (UiGui.SmallButton("Cancel"))
        {
            pendingDeleteAccountId = string.Empty;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private void DrawRosterBulkTools(IReadOnlyList<DadRosterCharacter> filtered, IReadOnlyList<DadRosterCharacter> selectedFiltered)
        => DrawRosterToolbar(filtered);

    private void DrawRosterAssignmentSelector(DadAccountRosterCatalog catalog)
    {
        var assigned = catalog.Characters.Count(static character => !character.AccountKey.IsEmpty);
        var unassigned = catalog.Characters.Count - assigned;
        var preview = rosterAssignedFilter switch
        {
            "assigned" => $"Assigned ({assigned})",
            "unassigned" => $"Unassigned ({unassigned})",
            _ => $"Assigned state ({catalog.Characters.Count})",
        };

        ImGui.SetNextItemWidth(MathF.Min(220f, ImGui.GetContentRegionAvail().X));
        if (!UiGui.BeginCombo("Assigned", preview))
            return;

        if (UiGui.Selectable($"Any ({catalog.Characters.Count})", string.IsNullOrWhiteSpace(rosterAssignedFilter)))
            rosterAssignedFilter = string.Empty;
        if (UiGui.Selectable($"Assigned ({assigned})", string.Equals(rosterAssignedFilter, "assigned", StringComparison.OrdinalIgnoreCase)))
            rosterAssignedFilter = "assigned";
        if (UiGui.Selectable($"Unassigned ({unassigned})", string.Equals(rosterAssignedFilter, "unassigned", StringComparison.OrdinalIgnoreCase)))
            rosterAssignedFilter = "unassigned";
        UiGui.EndCombo();
    }

    private void DrawRosterVisibilitySelector(DadAccountRosterCatalog catalog)
    {
        var preview = string.IsNullOrWhiteSpace(rosterVisibilityFilter)
            ? $"Any visibility ({catalog.Characters.Count})"
            : rosterVisibilityFilter;
        ImGui.SetNextItemWidth(MathF.Min(220f, ImGui.GetContentRegionAvail().X));
        if (!UiGui.BeginCombo("Visibility", preview))
            return;

        if (UiGui.Selectable($"Any ({catalog.Characters.Count})", string.IsNullOrWhiteSpace(rosterVisibilityFilter)))
            rosterVisibilityFilter = string.Empty;
        foreach (var visibility in Enum.GetValues<DadRosterVisibility>())
        {
            var value = visibility.ToString();
            var count = visibility == DadRosterVisibility.NeedsUpdate
                ? catalog.Characters.Count(static character => character.NeedsRosterUpdate)
                : catalog.Characters.Count(character => character.Visibility == visibility);
            var selected = string.Equals(rosterVisibilityFilter, value, StringComparison.OrdinalIgnoreCase);
            if (UiGui.Selectable($"{value} ({count})", selected))
                rosterVisibilityFilter = value;
            if (selected)
                ImGui.SetItemDefaultFocus();
        }

        UiGui.EndCombo();
    }

    private void DrawRosterWorldDcSelector(DadAccountRosterCatalog catalog)
    {
        var options = catalog.Characters
            .SelectMany(static character => new[]
            {
                string.IsNullOrWhiteSpace(character.DataCenterName) ? string.Empty : $"dc:{character.DataCenterName}",
                string.IsNullOrWhiteSpace(character.WorldName) ? string.Empty : $"world:{character.WorldName}",
            })
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static value => value, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (!string.IsNullOrWhiteSpace(rosterWorldDcFilter) &&
            options.All(option => !string.Equals(option, rosterWorldDcFilter, StringComparison.OrdinalIgnoreCase)))
        {
            rosterWorldDcFilter = string.Empty;
        }

        var preview = string.IsNullOrWhiteSpace(rosterWorldDcFilter)
            ? "Any world/DC"
            : FormatRosterWorldDcFilter(rosterWorldDcFilter);
        ImGui.SetNextItemWidth(MathF.Min(220f, ImGui.GetContentRegionAvail().X));
        if (!UiGui.BeginCombo("World/DC", preview))
            return;

        if (UiGui.Selectable("Any world/DC", string.IsNullOrWhiteSpace(rosterWorldDcFilter)))
            rosterWorldDcFilter = string.Empty;
        foreach (var option in options)
        {
            var selected = string.Equals(option, rosterWorldDcFilter, StringComparison.OrdinalIgnoreCase);
            if (UiGui.Selectable(FormatRosterWorldDcFilter(option), selected))
                rosterWorldDcFilter = option;
            if (selected)
                ImGui.SetItemDefaultFocus();
        }

        UiGui.EndCombo();
    }

    private void DrawRosterSourceSelector(DadAccountRosterCatalog catalog)
    {
        var preview = string.IsNullOrWhiteSpace(rosterSourceFilter) ? "Any source" : rosterSourceFilter;
        ImGui.SetNextItemWidth(MathF.Min(200f, ImGui.GetContentRegionAvail().X));
        if (!UiGui.BeginCombo("Source", preview))
            return;

        if (UiGui.Selectable("Any source", string.IsNullOrWhiteSpace(rosterSourceFilter)))
            rosterSourceFilter = string.Empty;
        foreach (var source in Enum.GetValues<DadCharacterSource>())
        {
            var value = source.ToString();
            var count = catalog.Characters.Count(character => character.Source == source);
            var selected = string.Equals(rosterSourceFilter, value, StringComparison.OrdinalIgnoreCase);
            if (UiGui.Selectable($"{value} ({count})", selected))
                rosterSourceFilter = value;
            if (selected)
                ImGui.SetItemDefaultFocus();
        }

        UiGui.EndCombo();
    }

    private void DrawRosterClientSelector(DadAccountRosterCatalog catalog)
    {
        var options = catalog.Characters
            .Select(static character => character.SourceClientInstanceId)
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static value => value, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (!string.IsNullOrWhiteSpace(rosterClientFilter) &&
            options.All(option => !string.Equals(option, rosterClientFilter, StringComparison.OrdinalIgnoreCase)))
        {
            rosterClientFilter = string.Empty;
        }

        var preview = string.IsNullOrWhiteSpace(rosterClientFilter)
            ? "Any client"
            : FormatRosterClient(rosterClientFilter);
        ImGui.SetNextItemWidth(MathF.Min(200f, ImGui.GetContentRegionAvail().X));
        if (!UiGui.BeginCombo("Client", preview))
            return;

        if (UiGui.Selectable("Any client", string.IsNullOrWhiteSpace(rosterClientFilter)))
            rosterClientFilter = string.Empty;
        foreach (var option in options)
        {
            var selected = string.Equals(option, rosterClientFilter, StringComparison.OrdinalIgnoreCase);
            if (UiGui.Selectable(FormatRosterClient(option), selected))
                rosterClientFilter = option;
            if (selected)
                ImGui.SetItemDefaultFocus();
        }

        UiGui.EndCombo();
    }

    private IReadOnlyList<DadRosterCharacter> GetCachedFilteredRosterRows(DadRosterUiSnapshot snapshot)
    {
        var key = new RosterFilterCacheKey(
            snapshot.CatalogRevision,
            snapshot.TransportRevision,
            rosterSearch,
            rosterAccountFilter,
            rosterAssignedFilter,
            rosterVisibilityFilter,
            rosterWorldDcFilter,
            rosterSourceFilter,
            rosterClientFilter,
            rosterStaleOnly);
        if (Equals(key, rosterFilterCacheKey))
            return rosterFilteredRows;

        rosterFilterCacheKey = key;
        rosterFilteredRows = FilterRosterCharacters(snapshot.Catalog.Characters).ToList();
        return rosterFilteredRows;
    }

    private IEnumerable<DadRosterCharacter> FilterRosterCharacters(IEnumerable<DadRosterCharacter> characters)
    {
        var search = rosterSearch.Trim();
        var accountFilter = rosterAccountFilter.Trim();
        var assignedFilter = rosterAssignedFilter.Trim();
        var visibilityFilter = rosterVisibilityFilter.Trim();
        var worldDcFilter = rosterWorldDcFilter.Trim();
        var sourceFilter = rosterSourceFilter.Trim();
        var clientFilter = rosterClientFilter.Trim();
        return characters
            .Where(character => !rosterStaleOnly || character.IsStale)
            .Where(character => string.IsNullOrWhiteSpace(accountFilter) ||
                                string.Equals(accountFilter, RosterUnassignedAccountFilter, StringComparison.OrdinalIgnoreCase) && character.AccountKey.IsEmpty ||
                                MatchesRosterAccountFilter(character, accountFilter))
            .Where(character => string.IsNullOrWhiteSpace(assignedFilter) ||
                                string.Equals(assignedFilter, "assigned", StringComparison.OrdinalIgnoreCase) && !character.AccountKey.IsEmpty ||
                                string.Equals(assignedFilter, "unassigned", StringComparison.OrdinalIgnoreCase) && character.AccountKey.IsEmpty)
            .Where(character => string.IsNullOrWhiteSpace(visibilityFilter) ||
                                string.Equals(visibilityFilter, RosterNeedsUpdateFilter, StringComparison.OrdinalIgnoreCase) && character.NeedsRosterUpdate ||
                                string.Equals(character.Visibility.ToString(), visibilityFilter, StringComparison.OrdinalIgnoreCase))
            .Where(character => string.IsNullOrWhiteSpace(worldDcFilter) ||
                                MatchesRosterWorldDcFilter(character, worldDcFilter))
            .Where(character => string.IsNullOrWhiteSpace(sourceFilter) ||
                                string.Equals(character.Source.ToString(), sourceFilter, StringComparison.OrdinalIgnoreCase))
            .Where(character => string.IsNullOrWhiteSpace(clientFilter) ||
                                string.Equals(character.SourceClientInstanceId, clientFilter, StringComparison.OrdinalIgnoreCase))
            .Where(character => string.IsNullOrWhiteSpace(search) ||
                                character.CharacterKey.Value.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                character.CharacterName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                character.ContentId.ToString(UiText.Current.Culture).Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                character.AccountKey.Value.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                character.AccountAlias.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                character.WorldName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                character.DataCenterName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                FormatRosterBlockers(character).Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderBy(static character => character.Visibility)
            .ThenByDescending(static character => character.NeedsRosterUpdate)
            .ThenBy(static character => character.AccountKey.IsEmpty)
            .ThenBy(static character => character.AccountAlias, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static character => character.AccountKey.Value, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static character => character.CharacterKey.Value, StringComparer.OrdinalIgnoreCase);
    }

    private string BuildRosterPreflightStatus(DadAccountRosterCatalog catalog)
    {
        if (!catalog.IsFullRosterAvailable)
            return $"{DadXadbClient.RosterIpcMissingWarning} Rows {catalog.XadbPayloadRowCount}, roster v{catalog.Version}, contract v{FormatNullableInt(catalog.XadbContractVersion)}.";

        return $"Full XADB roster IPC available. Payload rows {catalog.XadbPayloadRowCount}, roster v{catalog.Version}, contract v{FormatNullableInt(catalog.XadbContractVersion)}.";
    }

    private string BuildRosterActiveFilterSummary(DadAccountRosterCatalog catalog)
    {
        var parts = new List<string>();
        var selectedAccount = GetRosterAccountOptions(catalog)
            .FirstOrDefault(option => MatchesRosterAccountOptionFilter(option, rosterAccountFilter));

        if (string.Equals(rosterAccountFilter, RosterUnassignedAccountFilter, StringComparison.OrdinalIgnoreCase))
            parts.Add("account Unassigned");
        else if (!string.IsNullOrWhiteSpace(rosterAccountFilter))
            parts.Add($"account {(selectedAccount == null ? rosterAccountFilter : FormatRosterAccountOption(selectedAccount))}");
        if (!string.IsNullOrWhiteSpace(rosterVisibilityFilter))
            parts.Add($"visibility {rosterVisibilityFilter}");
        if (!string.IsNullOrWhiteSpace(rosterAssignedFilter))
            parts.Add(UiText.F("assigned {0}",
                string.Equals(rosterAssignedFilter, "assigned", StringComparison.OrdinalIgnoreCase)
                    ? UiText.T("assigned")
                    : string.Equals(rosterAssignedFilter, "unassigned", StringComparison.OrdinalIgnoreCase)
                        ? UiText.T("unassigned")
                        : rosterAssignedFilter));
        if (!string.IsNullOrWhiteSpace(rosterWorldDcFilter))
            parts.Add(UiText.F("world/DC {0}", FormatRosterWorldDcFilter(rosterWorldDcFilter)));
        if (!string.IsNullOrWhiteSpace(rosterSourceFilter))
            parts.Add($"source {rosterSourceFilter}");
        if (!string.IsNullOrWhiteSpace(rosterClientFilter))
            parts.Add(UiText.F("client {0}", FormatRosterClient(rosterClientFilter)));
        if (rosterStaleOnly)
            parts.Add("stale only");
        if (!string.IsNullOrWhiteSpace(rosterSearch))
            parts.Add($"search \"{rosterSearch.Trim()}\"");

        return string.Join(", ", parts);
    }

    private static string FormatNullableInt(int? value)
        => value?.ToString(UiText.Current.Culture) ?? "?";

    private static string FormatRosterCountBreakdown(IReadOnlyDictionary<string, int> counts, int limit = 8)
    {
        if (counts.Count == 0)
            return "-";

        var ordered = counts
            .OrderByDescending(static pair => pair.Value)
            .ThenBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var visible = ordered.Take(Math.Max(1, limit))
            .Select(static pair => $"{pair.Key}: {pair.Value}");
        var suffix = ordered.Count > limit ? $", +{ordered.Count - limit}" : string.Empty;
        return string.Join(", ", visible) + suffix;
    }

    private static string BuildRosterAccountFilterKey(DadRosterAccountOption option)
        => option.AccountKey.Value ?? string.Empty;

    private static bool MatchesRosterAccountOptionFilter(DadRosterAccountOption option, string filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return false;

        var accountKey = NormalizeRosterAccountFilterKey(filter);
        return string.Equals(option.AccountKey.Value, accountKey, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesRosterAccountFilter(DadRosterCharacter character, string filter)
    {
        if (string.IsNullOrWhiteSpace(filter) || character.AccountKey.IsEmpty)
            return false;

        var accountKey = NormalizeRosterAccountFilterKey(filter);
        return string.Equals(character.AccountKey.Value, accountKey, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesRosterAccountFilterKey(string accountKey, string filter)
    {
        if (string.IsNullOrWhiteSpace(accountKey) || string.IsNullOrWhiteSpace(filter))
            return false;

        return string.Equals(accountKey.Trim(), NormalizeRosterAccountFilterKey(filter), StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeRosterAccountFilterKey(string filter)
    {
        var value = (filter ?? string.Empty).Trim();
        var separatorIndex = value.IndexOf('|', StringComparison.Ordinal);
        return separatorIndex < 0 ? value : value[(separatorIndex + 1)..].Trim();
    }

    private static bool ShouldUseRosterAccountDisplayName(DadRosterAccountOption existing, DadRosterAccountOption candidate)
    {
        var existingName = ResolveRosterAccountDisplayName(existing);
        var candidateName = ResolveRosterAccountDisplayName(candidate);
        if (string.IsNullOrWhiteSpace(candidateName))
            return false;

        var existingIsKey = string.IsNullOrWhiteSpace(existingName) ||
                            string.Equals(existingName, existing.AccountKey.Value, StringComparison.OrdinalIgnoreCase);
        var candidateIsKey = string.Equals(candidateName, candidate.AccountKey.Value, StringComparison.OrdinalIgnoreCase);
        return existingIsKey && !candidateIsKey || candidate.IsLocal && !existing.IsLocal && !candidateIsKey;
    }

    private static string ResolveRosterAccountDisplayName(DadRosterAccountOption option)
    {
        if (!string.IsNullOrWhiteSpace(option.AccountAlias))
            return option.AccountAlias.Trim();

        if (!string.IsNullOrWhiteSpace(option.DisplayName))
            return option.DisplayName.Trim();

        return option.AccountKey.Value ?? string.Empty;
    }

    private static string FormatRosterAccountOption(DadRosterAccountOption option)
    {
        var accountKey = option.AccountKey.Value?.Trim() ?? string.Empty;
        var displayName = ResolveRosterAccountDisplayName(option);
        var onlineSuffix = option.OwnerOnline ? string.Empty : " [offline]";
        if (string.IsNullOrWhiteSpace(displayName))
            return (string.IsNullOrWhiteSpace(accountKey) ? "(account)" : accountKey) + onlineSuffix;

        if (string.IsNullOrWhiteSpace(accountKey) ||
            string.Equals(displayName, accountKey, StringComparison.OrdinalIgnoreCase))
        {
            return displayName + onlineSuffix;
        }

        return $"{displayName} ({accountKey}){onlineSuffix}";
    }

    private static string FormatRosterTargets(IReadOnlyList<DadRosterCharacterRef> targets, string fallback = "-")
    {
        var labels = targets
            .Where(static target => target is { IsEmpty: false })
            .Select(static target =>
            {
                var character = target.CharacterKey.IsEmpty
                    ? target.ContentId == 0 ? "(any)" : $"cid:{target.ContentId}"
                    : target.CharacterKey.Value;
                return target.AccountKey.IsEmpty ? character : $"{target.AccountKey.Value}:{character}";
            })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return labels.Count == 0 ? fallback : string.Join(", ", labels);
    }

    private static string BuildRosterStatusCounts(DadAccountRosterCatalog catalog)
    {
        var active = catalog.Characters.Count(static character => character.Visibility == DadRosterVisibility.Active);
        var hidden = catalog.Characters.Count(static character => character.Visibility == DadRosterVisibility.Hidden);
        var ignored = catalog.Characters.Count(static character => character.Visibility == DadRosterVisibility.Ignored);
        var needsUpdate = catalog.Characters.Count(static character => character.NeedsRosterUpdate);
        var unassigned = catalog.Characters.Count(static character => character.AccountKey.IsEmpty);
        var stale = catalog.Characters.Count(static character => character.IsStale);
        return $"active {active}, hidden {hidden}, ignored {ignored}, needs-update {needsUpdate}, unassigned {unassigned}, stale {stale}";
    }

    private void SetRosterVisibility(IReadOnlyList<DadRosterCharacter> characters, DadRosterVisibility visibility)
    {
        if (characters.Count == 0)
            return;

        plugin.SetRosterVisibilityFromJson(DadIpcJson.Serialize(new DadRosterVisibilityChangeRequest
        {
            CharacterRefs = characters.Select(DadRosterIdentity.From).ToList(),
            Visibility = visibility,
            Reason = visibility == DadRosterVisibility.NeedsUpdate
                ? "Marked for update from Crew / Scheduler roster."
                : $"Bulk {visibility} from Crew / Scheduler roster.",
        }));
    }

    private void QueueRosterUpdate(IReadOnlyList<DadRosterCharacter> characters, bool dryRun)
    {
        if (characters.Count == 0)
            return;

        var resultJson = plugin.EnqueueRosterUpdateFromJson(DadIpcJson.Serialize(new DadRosterRefreshPlan
        {
            CharacterRefs = characters.Select(DadRosterIdentity.From).ToList(),
            DryRun = dryRun,
            IncludeHidden = true,
            IncludeIgnored = true,
        }));
        var queue = DadIpcJson.Deserialize<DadSchedulerQueueSnapshot>(resultJson);
        plugin.PrintStatus(queue?.Summary ?? "Roster update enqueued.");
    }

    private void DrawRosterRowActions(DadRosterCharacter character, string selectionKey)
    {
        if (UiGui.SmallButton($"Activate##dad-roster-active-{selectionKey}"))
            SetRosterVisibility([character], DadRosterVisibility.Active);
        ImGui.SameLine();
        if (UiGui.SmallButton($"More...##dad-roster-more-{selectionKey}"))
            ImGui.OpenPopup($"dad-roster-more-popup-{selectionKey}");

        bool morePopupVisible;
        using (MaterialSkin.BackdropStyle(popup: true))
            morePopupVisible = ImGui.BeginPopup($"dad-roster-more-popup-{selectionKey}");
        if (morePopupVisible)
        {
            plugin.DrawWindowBackdrop(this);
            if (UiGui.SmallButton($"Hide##dad-roster-hide-{selectionKey}"))
                SetRosterVisibility([character], DadRosterVisibility.Hidden);
            ImGui.SameLine();
            if (UiGui.SmallButton($"Ignore##dad-roster-ignore-{selectionKey}"))
                SetRosterVisibility([character], DadRosterVisibility.Ignored);
            ImGui.SameLine();
            if (UiGui.SmallButton($"Mark update##dad-roster-update-{selectionKey}"))
                SetRosterVisibility([character], DadRosterVisibility.NeedsUpdate);

            if (UiGui.SmallButton($"Queue update##dad-roster-queue-{selectionKey}"))
                QueueRosterUpdate([character], dryRun: false);
            ImGui.SameLine();
            if (UiGui.SmallButton($"Dry-run update##dad-roster-dry-update-{selectionKey}"))
                QueueRosterUpdate([character], dryRun: true);

            if (plugin.RosterCatalogService.HasLocalRosterCopy(character))
            {
                if (DrawCtrlShiftSmallButton(
                        "Forget copy",
                        $"dad-roster-forget-copy-{selectionKey}",
                        "Click to forget this local Dad roster copy. XADB snapshots and remote Dad data stay untouched.",
                        "Hold Ctrl+Shift to forget this local Dad roster copy. XADB snapshots and remote Dad data stay untouched."))
                {
                    ForgetRosterCopy(character);
                }
            }

            ImGui.EndPopup();
        }
    }

    private void ForgetRosterCopy(DadRosterCharacter character)
    {
        var selectionKey = BuildRosterSelectionKey(character);
        var changed = plugin.RosterCatalogService.ForgetLocalRosterCopy(character);
        plugin.RosterCatalogService.RefreshCatalog(plugin.CharacterIntelligenceService.CurrentPool, new DadRosterRefreshPlan
        {
            IncludeHidden = true,
            IncludeIgnored = true,
            StaleAfterHours = plugin.Configuration.RosterCatalog.StaleAfterHours,
        });
        rosterSelectedRows.Remove(selectionKey);

        var label = FormatRosterAccount(character);
        plugin.PrintStatus(changed
            ? $"Forgot local Dad roster copy for {FormatOperatorCharacterKey(character.CharacterKey.Value, "(unknown)")} on {label}. XADB snapshots and remote Dad data untouched."
            : $"No local Dad roster copy found for {FormatOperatorCharacterKey(character.CharacterKey.Value, "(unknown)")} on {label}.");
    }

    private void TrimRosterSelection(IEnumerable<DadRosterCharacter> characters)
    {
        var currentKeys = characters
            .Select(BuildRosterSelectionKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        rosterSelectedRows.RemoveWhere(key => !currentKeys.Contains(key));
    }

    private bool IsRemoteRosterRow(DadRosterCharacter character)
        => !string.IsNullOrWhiteSpace(character.SourceClientInstanceId) &&
           !string.Equals(character.SourceClientInstanceId, plugin.PresenceService.ClientInstanceId, StringComparison.OrdinalIgnoreCase);

    private static string BuildRosterSelectionKey(DadRosterCharacter character)
        => DadRosterIdentity.BuildKey(character);

    private static bool MatchesRosterWorldDcFilter(DadRosterCharacter character, string filter)
    {
        if (filter.StartsWith("dc:", StringComparison.OrdinalIgnoreCase))
            return string.Equals(character.DataCenterName, filter[3..], StringComparison.OrdinalIgnoreCase);

        if (filter.StartsWith("world:", StringComparison.OrdinalIgnoreCase))
            return string.Equals(character.WorldName, filter[6..], StringComparison.OrdinalIgnoreCase);

        return false;
    }

    private static string FormatRosterWorldDcFilter(string filter)
    {
        if (filter.StartsWith("dc:", StringComparison.OrdinalIgnoreCase))
            return UiText.F("DC: {0}", filter[3..]);

        if (filter.StartsWith("world:", StringComparison.OrdinalIgnoreCase))
            return UiText.F("World: {0}", filter[6..]);

        return filter;
    }

    private string FormatRosterClient(string clientInstanceId)
    {
        if (string.IsNullOrWhiteSpace(clientInstanceId))
            return UiText.T("(unknown)");

        if (string.Equals(clientInstanceId, plugin.PresenceService.ClientInstanceId, StringComparison.OrdinalIgnoreCase))
            return UiText.T("This Dad");

        return clientInstanceId.Length <= 8 ? clientInstanceId : clientInstanceId[..8];
    }

    private void EnqueueSelectedPreset(
        DadSchedulerJobType jobType,
        DadMapCrewJobMode mapMode)
    {
        var selectedGroup = plugin.GetSelectedPlannerGroup();
        if (selectedGroup == null)
            return;

        var request = new DadScheduledPresetRequest
        {
            GroupId = selectedGroup.GroupId,
            DryRun = false,
            RequestedBy = "crew-ui",
            Priority = selectedGroup.SchedulePriority,
            Enabled = true,
            CadenceHours = selectedGroup.ScheduleCadenceHours,
            NextEligibleTimeUtc = selectedGroup.NextEligibleTimeUtc,
            JobType = jobType,
            MapMode = mapMode,
            MapRunTemplate = selectedGroup.MapRunTemplate,
        };
        var queueJson = plugin.EnqueueScheduledPresetFromJson(DadIpcJson.Serialize(request));
        var queue = DadIpcJson.Deserialize<DadSchedulerQueueSnapshot>(queueJson);
        plugin.PrintStatus(queue?.Summary ?? $"Queued preset '{selectedGroup.DisplayName}'.");
    }

    private static string FormatRosterAccount(DadRosterCharacter character)
    {
        if (character.AccountKey.IsEmpty)
            return "Unassigned";

        if (string.IsNullOrWhiteSpace(character.AccountAlias) ||
            string.Equals(character.AccountAlias, character.AccountKey.Value, StringComparison.OrdinalIgnoreCase))
        {
            return character.AccountKey.Value;
        }

        return $"{character.AccountAlias} ({FormatText(character.AccountKey.Value, "?")})";
    }

    private static string FormatRosterFreshness(DadRosterCharacter character)
    {
        if (character.LastRuntimeSeenUtc.HasValue)
            return FormatRelativeAge(character.LastRuntimeSeenUtc);

        if (character.LastSnapshotUtc.HasValue)
            return character.IsStale ? $"stale {FormatRelativeAge(character.LastSnapshotUtc)}" : FormatRelativeAge(character.LastSnapshotUtc);

        return "unknown";
    }

    private static string FormatRosterWorldDc(DadRosterCharacter character)
    {
        var world = FormatText(character.WorldName, "-");
        return string.IsNullOrWhiteSpace(character.DataCenterName)
            ? world
            : $"{world} / {character.DataCenterName}";
    }

    private static string FormatRosterState(DadRosterCharacter character)
        => character.NeedsRosterUpdate
            ? $"{character.Visibility} | needs update"
            : character.Visibility.ToString();

    private string FormatRosterSource(DadRosterCharacter character)
    {
        var source = plugin.PresetProviderService.GetCharacterSourceLabel(character.Source);
        if (string.IsNullOrWhiteSpace(character.SourceClientInstanceId))
            return source;

        return $"{source} | {FormatRosterClient(character.SourceClientInstanceId)}";
    }

    private static string FormatRosterBlockers(DadRosterCharacter character)
    {
        var blockers = character.Blockers
            .Concat(character.Warnings)
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return blockers.Count == 0 ? string.Empty : string.Join(" | ", blockers);
    }

    private static string FormatRosterMap(DadRosterCharacter character)
    {
        if (!string.IsNullOrWhiteSpace(character.MapEligibilitySummary))
            return character.MapEligibilitySummary;

        return character.MapEligible switch
        {
            true => "eligible",
            false => "blocked",
            _ => "unknown",
        };
    }

    private void DrawPresetPlannerTab(DadCharacterPool characterPool, DadVisibleRunState runState)
    {
        DadUi.Heading("PLAN", "Choose a saved preset, configure the run, then run online participants now or ask the Coordinator to wake/relog the saved crew.");
        var plannerOptions = plugin.PlannerOptions;
        var plannerSnapshot = plugin.GetPlannerUiSnapshot(runState);
        var requestPreview = plannerSnapshot.RequestPreview;
        var plannerPreview = requestPreview.PlannerPreview;
        var crewTools = plugin.BuildCrewToolsSnapshot(plannerSnapshot);
        var plannerLocked = IsPlannerLocked(runState) ||
                            crewTools.Formation.IsActive ||
                            crewTools.StandaloneDisbandActive;
        var selectedGroup = plugin.GetSelectedPlannerGroup();
        var levelingEnabled = selectedGroup?.LevelingMode?.Enabled == true;

        if (DadUi.Button("Open Batch Preset Wizard", DadUiTone.Accent))
            plugin.TogglePresetBatchWizardUi();
        if (ImGui.IsItemHovered())
            UiGui.SetTooltip("Build a non-mutating rotating-account/anchor preview, then append generated Plans and Schedules atomically.");

        if (plannerLocked)
            DrawMutedNotice("Planner locked. Dad run active. Cancel or wait for final state before editing plan.");

        ImGui.BeginDisabled(plannerLocked);
        if (DadUi.BeginCard("dad-plan-identity-card", flat: true))
        {
            DrawPlannerGroupIdentityControls(plannerSnapshot, plannerPreview, plannerLocked, showMemberAssignments: false);
            DadUi.EndCard(flat: true);
        }
        var editorRoot = ImGui.GetID("");
        var rulesRoot = ImGui.GetID("dad-plan-rule-cards");
        var identityRoot = ImGui.GetID("dad-plan-identity-card");
        var renderedEditorPage = -1;
        using var editorCaptions = MaterialText.PushLineHeight(new[] { "Activity", "Characters", "Rules", "Finish" }.Select(UiText.T).ToArray());
        if (ImGui.BeginTabBar("dad-plan-editor-tabs", ImGuiTabBarFlags.FittingPolicyScroll))
        {
            if (UiGui.BeginTabItem("Activity", ImGuiTabItemFlags.NoPushId))
            {
                renderedEditorPage = 0;
                ImGuiP.PushOverrideID(editorRoot);
                DrawSectionHeader("Activity and content", "Choose the activity, submode, duty, and required modifiers.");
                var activityFieldsShareRow = ImGui.GetContentRegionAvail().X >= ImGui.GetFontSize() * 36f;
                ImGui.BeginDisabled(levelingEnabled);
                DrawPlannerRunFamilySelector(plannerOptions);
                if (activityFieldsShareRow)
                    ImGui.SameLine();
                DrawPlannerSubmodeSelector(plannerOptions, plannerPreview);
                ImGui.EndDisabled();
                if (levelingEnabled && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    UiGui.SetTooltip("Disable Leveling Mode before changing Run family or Submode.");
                ImGui.BeginDisabled(levelingEnabled);
                DrawPlannerLaneInputs(plannerOptions, plannerPreview.LaneDefinition, plannerSnapshot.SelectedDuty, debugUi: false);
                ImGui.EndDisabled();
                if (levelingEnabled && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    UiGui.SetTooltip("Leveling Mode selects duty from its ordered threshold table. The saved fixed duty and sync settings are preserved.");

                if (plannerOptions.ActivityMode == DadPlannerActivityMode.GatherParty)
                    DrawGatherPartyEditor(plannerOptions, plannerPreview, GetActiveRun(runState));

                ImGui.PopID();
                ImGui.EndTabItem();
            }
            if (UiGui.BeginTabItem("Characters", ImGuiTabItemFlags.NoPushId))
            {
                renderedEditorPage = 1;
                ImGuiP.PushOverrideID(editorRoot);
                DrawSectionHeader("Crew", "Every primary and substitute stays on one full-width row.");
                DrawPlannerGroupCrewControls(plannerSnapshot, plannerPreview, debugUi: false);


                ImGui.PopID();
                ImGui.EndTabItem();
            }
            if (UiGui.BeginTabItem("Rules", ImGuiTabItemFlags.NoPushId))
            {
                renderedEditorPage = 2;
                ImGuiP.PushOverrideID(rulesRoot);
                ImGuiP.PushOverrideID(editorRoot);
                if (plannerOptions.ActivityMode != DadPlannerActivityMode.GatherParty)
                    DrawLevelingModeControls(plannerSnapshot, selectedGroup);
                ImGui.PopID();
                if (DadUi.BeginCard("dad-plan-stop-card", flat: true))
                {
                    DadUi.Heading("STOP", "Bound the run with one explicit stopping rule.");
                    ImGui.BeginDisabled(levelingEnabled);
                    if (plannerOptions.ActivityMode == DadPlannerActivityMode.GatherParty)
                        UiGui.TextWrapped("Stops when all fixed gathering allocations and the combined carried-stock targets are complete.");
                    else
                        DrawPlannerStopPolicyControls(plannerOptions, plannerPreview, requestPreview);
                    ImGui.EndDisabled();
                    if (levelingEnabled && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        UiGui.SetTooltip("Leveling Mode owns the plan goal and runs one frozen child at a time. The saved ordinary stop policy is preserved.");
                    DadUi.EndCard(flat: true);
                }
                ImGui.PopID();
                ImGui.EndTabItem();
            }
            if (UiGui.BeginTabItem("Finish", ImGuiTabItemFlags.NoPushId))
            {
                renderedEditorPage = 3;
                ImGuiP.PushOverrideID(rulesRoot);
                if (DadUi.BeginCard("dad-plan-finish-card", flat: true))
                {
                    DadUi.Heading("FINISH", "Choose the safe actions taken after successful completion.");
                    DrawPlannerCompletionActionsControls(plannerOptions, requestPreview);
                    DadUi.EndCard(flat: true);
                }
                ImGui.PopID();
                if (plugin.GetSelectedPlannerGroup() is { } finishGroup)
                {
                    ImGuiP.PushOverrideID(identityRoot);
                    DrawPlannerMemberAssignments(finishGroup, plannerLocked, render: true);
                    ImGui.PopID();
                }
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
        PreparePlannerEditorState(plannerOptions, plannerPreview, plugin.GetSelectedPlannerGroup(), renderedEditorPage);
        if (selectedGroup != null && DadUi.Button("Save activity and rules to selected preset", DadUiTone.Accent))
        {
            var saved = plugin.SaveCurrentPlannerGroup(
                string.IsNullOrWhiteSpace(plannerGroupNameBuffer) ? selectedGroup.DisplayName : plannerGroupNameBuffer,
                out _,
                out var rejectionReason);
            plugin.PrintStatus(saved == null
                ? rejectionReason
                : $"Saved activity and rules to preset '{saved.DisplayName}'.");
        }
        if (selectedGroup != null && ImGui.IsItemHovered())
            UiGui.SetTooltip("Crew rows save through their inline controls. This saves the activity, duty, stop rule, and finish rule selected above.");
        ImGui.EndDisabled();
        if (DadUi.BeginCard("dad-plan-crew-tools-card"))
        {
            DadUi.Heading(
                "CREW TOOLS",
                "Prepare the selected preset through the normal scheduler gates, then form or deliberately disband without queueing.");
            DadUi.KeyValue("Selected preset",
                crewTools.Formation.IsActive || selectedGroup != null
                    ? crewTools.SelectedPresetName
                    : UiText.T("Select preset"),
                180f, translateValue: false);
            DrawStatusRow(
                "Resolved mode",
                $"{FormatCrewFormationMode(crewTools.ResolvedMode)} | effective {crewTools.ResolvedPresetName}");
            DrawStatusRow("Live state", crewTools.LiveState);
            DrawStatusRow(
                "First blocker",
                string.IsNullOrWhiteSpace(crewTools.FirstBlocker)
                    ? "(none)"
                    : crewTools.FirstBlocker);

            ImGui.BeginDisabled(!crewTools.CanCreateGroup);
            if (DadUi.Button("Create group", DadUiTone.Accent))
                plugin.StartCrewFormationFromPlanner();
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(!crewTools.CanDisband);
            if (DadUi.Button("Disband", DadUiTone.Danger))
                plugin.RequestCrewToolsDisband();
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) &&
                !crewTools.CanDisband)
            {
                UiGui.SetTooltip(crewTools.Formation.IsActive
                    ? "Disband becomes available only for the exact regular Crew Formation run held at GroupReady."
                    : crewTools.DisbandSummary);
            }
            DadUi.EndCard();
        }
        if (DadUi.BeginCard("dad-plan-review-card"))
        {
            DadUi.Heading("REVIEW & RUN", "Check the first blocker, validate, then deliberately start or cancel.");
            DrawPlannerActionStrip(requestPreview, plannerSnapshot.SchedulerPreview, runState, plannerLocked, plannerSnapshot.Generation);
            DadUi.EndCard();
        }
    }

    private void PreparePlannerEditorState(DadPresetPlannerOptions options, DadActivityPreset preview, DadPlannerGroup? group,
        int renderedEditorPage)
    {
        // Retain owner synchronization and native normalization while editor sections are hidden.
        if (renderedEditorPage != 1 && group != null)
            group.Slots = DadPlannerSlotRules.NormalizeGroupSlots(group.Slots);
        if (options.ActivityMode == DadPlannerActivityMode.GatherParty)
        {
            if (renderedEditorPage != 0 && !plugin.IsGatherPreviewFor(options.GatherParty, preview.SelectedCharacters))
                plugin.ClearGatherPreview();
        }
        else if (renderedEditorPage != 2)
            (options.StopPolicy ??= new DadRunStopPolicy()).Normalize();
        if (renderedEditorPage == 3) return;
        if (options.CompletionActions is not { } actions) return;
        if (actions.RunCommands)
        {
            var owner = BuildPlannerCompletionDraftOwner(options);
            if (!string.Equals(plannerCompletionDraftOwner, owner, StringComparison.Ordinal))
            {
                draftPlannerCompletionCommands = string.Join("\n", actions.Commands ?? []);
                plannerCompletionDraftOwner = owner;
            }
        }
        actions.Utilities ??= new DadPostRunUtilities();
    }

    private static string FormatCrewFormationMode(DadCrewFormationMode mode)
        => mode switch
        {
            DadCrewFormationMode.RegularParty => "Regular party",
            DadCrewFormationMode.AlliancePartyFinder => "Alliance PF Create → Grab",
            _ => "Unavailable",
        };

    private void DrawPlannerLanePanel(
        DadPlannerUiSnapshot plannerSnapshot,
        DadPresetPlannerOptions plannerOptions,
        DadVisibleRunState runState,
        bool debugUi)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(1f, 1f, 1f, 0.03f));
        if (!ImGui.BeginChild("dad-planner-lane-rail", new Vector2(0f, 0f), true))
        {
            ImGui.EndChild();
            ImGui.PopStyleColor();
            return;
        }

        UiGui.TextUnformatted("Run families");
        if (debugUi)
            UiGui.TextDisabled("Family cards; submode selected in plan.");
        ImGui.Separator();

        foreach (var family in plugin.PresetProviderService.GetPlannerRunFamilies())
        {
            var lane = ResolveFamilyPreviewLane(plannerOptions, family);
            var lanePreview = plannerSnapshot.GetLanePreview(lane.ActivityMode);
            if (lanePreview == null)
                continue;

            var laneCard = BuildPlannerLaneCard(lanePreview, runState);
            var accent = ParseHexColor(lane.AccentColorHex, laneCard.IsSelected ? 0.95f : 0.62f);
            var hovered = ParseHexColor(lane.AccentColorHex, 0.82f);
            var active = ParseHexColor(lane.AccentColorHex, 1f);
            var familyLabel = plugin.PresetProviderService.GetPlannerRunFamilyLabel(family);
            ImGui.PushStyleColor(ImGuiCol.Button, accent);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, hovered);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, active);
            if (UiGui.Button($"{familyLabel}##dad-family-{family}", new Vector2(-1f, debugUi ? 54f : 38f)))
                SelectPlannerFamily(plannerOptions, family);
            ImGui.PopStyleColor(3);

            if (debugUi)
            {
                DrawCompactStatusRow("Submode", lane.DisplayName);
                DrawCompactStatusRow("Maturity", laneCard.MaturityLabel);
                DrawCompactStatusRow("Startability", laneCard.StartabilityLabel);
                DrawCompactStatusRow("Party", laneCard.PartySizeLabel);
                DrawCompactStatusRow("Blockers", BuildShortBlockerSummary(laneCard.FirstBlockerLabel, laneCard.BlockerCount));
                DrawCompactStatusRow("Runtime", laneCard.RuntimeLabel);
            }
            else
            {
                UiGui.TextDisabled(lane.DisplayName);
                ImGui.SameLine();
                UiGui.TextDisabled(laneCard.MaturityLabel);
                ImGui.SameLine();
                UiGui.TextColored(GetStartabilityColor(laneCard.StartabilityLabel, laneCard.BlockerCount), laneCard.StartabilityLabel);
                DrawCompactStatusRow("Blockers", laneCard.BlockerCount.ToString(UiText.Current.Culture));
                DrawCompactStatusRow("Runtime", BuildRuntimeBadge(laneCard.RuntimeLabel));
            }

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
        }

        ImGui.EndChild();
        ImGui.PopStyleColor();
    }

    private void DrawPlannerConfigSection(
        DadPlannerUiSnapshot plannerSnapshot,
        DadPresetPlannerOptions plannerOptions,
        DadActivityPreset plannerPreview,
        DadPlannerRunRequestPreview requestPreview,
        bool plannerLocked,
        bool debugUi)
    {
        DrawSectionHeader("1. Select, create, and name the preset", "Choose the saved identity before configuring what it will do.");
        ImGui.BeginDisabled(plannerLocked);
        var selectedGroup = plugin.GetSelectedPlannerGroup();
        var levelingEnabled = selectedGroup?.LevelingMode?.Enabled == true;
        DrawPlannerGroupIdentityControls(plannerSnapshot, plannerPreview, plannerLocked);

        DrawSectionHeader("2. Choose activity, submode, and duty", "These inputs select the runtime contract and compatible content.");
        ImGui.Spacing();
        ImGui.BeginDisabled(levelingEnabled);
        DrawPlannerRunFamilySelector(plannerOptions);
        ImGui.SameLine();
        DrawPlannerSubmodeSelector(plannerOptions, plannerPreview);
        ImGui.EndDisabled();
        if (levelingEnabled && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            UiGui.SetTooltip("Disable Leveling Mode before changing Run family or Submode.");
        ImGui.Spacing();
        DrawPlannerQueueAuthoritySelector(plannerOptions);
        ImGui.Spacing();
        if (debugUi)
        {
            DrawPlannerOperatorModeSelector(plannerOptions);
            ImGui.SameLine();
            DrawPlannerAccountFilterSelector(plannerSnapshot.AccountOptions, plannerOptions, plannerPreview.AccountFilterSummary);

            DrawPlannerTransportOwnerSelector(plannerOptions);

            var connectedOnly = plannerOptions.ConnectedOnly;
            if (UiGui.Checkbox("Connected only", ref connectedOnly))
            {
                plannerOptions.ConnectedOnly = connectedOnly;
                plugin.SavePlannerOptions();
            }

            ImGui.SameLine();
            var sameDatacenterOnly = plannerOptions.SameDatacenterOnly;
            if (UiGui.Checkbox("Same datacenter", ref sameDatacenterOnly))
            {
                plannerOptions.SameDatacenterOnly = sameDatacenterOnly;
                plugin.SavePlannerOptions();
            }

            ImGui.SameLine();
            var allowStale = plannerOptions.AllowStaleForPlanning;
            if (UiGui.Checkbox("Allow stale for planning", ref allowStale))
            {
                plannerOptions.AllowStaleForPlanning = allowStale;
                plugin.SavePlannerOptions();
            }

            ImGui.Spacing();
        }

        ImGui.BeginDisabled(levelingEnabled);
        DrawPlannerLaneInputs(plannerOptions, plannerPreview.LaneDefinition, plannerSnapshot.SelectedDuty, debugUi);
        ImGui.EndDisabled();
        DrawLevelingModeControls(plannerSnapshot, selectedGroup);

        DrawSectionHeader("3. Assign the crew", "Every primary and substitute character stays on one inline row with all operational fields visible.");
        DrawPlannerGroupCrewControls(plannerSnapshot, plannerPreview, debugUi);

        DrawSectionHeader("4. Configure stop and finish rules", "Bound the run, then choose the safe actions taken after successful completion.");
        ImGui.Spacing();
        ImGui.BeginDisabled(levelingEnabled);
        DrawPlannerStopPolicyControls(plannerOptions, plannerPreview, requestPreview);
        ImGui.EndDisabled();
        ImGui.Spacing();
        DrawPlannerCompletionActionsControls(plannerOptions, requestPreview);
        if (selectedGroup != null)
        {
            ImGui.Spacing();
            if (DadUi.Button("Save activity and rules to selected preset", DadUiTone.Accent))
            {
                var saved = plugin.SaveCurrentPlannerGroup(
                    string.IsNullOrWhiteSpace(plannerGroupNameBuffer) ? selectedGroup.DisplayName : plannerGroupNameBuffer,
                    out _,
                    out var rejectionReason);
                plugin.PrintStatus(saved == null
                    ? rejectionReason
                    : $"Saved activity and rules to preset '{saved.DisplayName}'.");
            }
            if (ImGui.IsItemHovered())
                UiGui.SetTooltip("Crew rows save through their inline controls. This saves the activity, duty, stop rule, and finish rule selected above.");
        }
        ImGui.EndDisabled();
    }

    private void DrawPlannerLaneSummarySection(
        DadActivityPreset plannerPreview,
        DadPlannerRunRequestPreview requestPreview,
        DadVisibleRunState runState,
        bool debugUi)
    {
        DrawSectionHeader("Summary", "Selected lane summary, validation state, and current runtime phase.");
        var laneRun = ResolveLaneRuntime(runState, plannerPreview.LaneDefinition);
        var activeRun = GetActiveRun(runState);
        DrawStatusRow("Run family", $"{plannerPreview.RunFamilyId} | {plannerPreview.LaneDefinition.MaturityLabel}");
        DrawStatusRow("Submode", plannerPreview.LaneDefinition.DisplayName);
        if (debugUi)
            DrawStatusRow("Lane summary", plannerPreview.LaneDefinition.Summary);
        DrawStatusRow("Preset", plannerPreview.UsingPlannerGroup ? plannerPreview.SelectedPlannerGroupName : "Auto roster");
        DrawStatusRow("Stop condition", plannerPreview.StopPolicy.Describe());
        DrawStatusRow("Validation", $"{FormatReadiness(plannerPreview.ValidationState)} | {plannerPreview.ValidationSummary}");
        if (debugUi)
            DrawStatusRow("Summary", FormatOperatorText(plannerPreview.PlannerSummary, "(none)"));

        if (debugUi)
        {
            DrawStatusRow("Next action", plannerPreview.LaneDefinition.NextAction);
            DrawStatusRow("Operator mode", plannerPreview.OperatorModeLabel);
            DrawStatusRow("Transport", plugin.PresetProviderService.GetTransportOwnerLabel(plannerPreview.TransportOwner));
            DrawStatusRow("Queue authority", plugin.PresetProviderService.GetQueueAuthorityLabel(plannerPreview.QueueAuthority));
            DrawStatusRow("Inviter", plugin.PresetProviderService.GetInviteAuthorityLabel(plannerPreview.InviteAuthority));
            DrawStatusRow("Account filter", FormatOperatorText(plannerPreview.AccountFilterSummary, "(none)"));
            DrawStatusRow("Roster source", plugin.PresetProviderService.GetRosterSourceLabel(plannerPreview.RosterSource));
            DrawStatusRow("Leader", FormatOperatorText(plannerPreview.LeaderStatusText, "(none)"));
            DrawStatusRow("Preview scope", plannerPreview.PreviewScope);
            DrawStatusRow("Filters", plannerPreview.FilterSummary);
        }

        if (laneRun.Status != DadRunStatus.Idle)
        {
            DrawStatusRow("Runtime phase", FormatPhaseForDisplay(laneRun));
            DrawStatusRow("Runtime status", laneRun.Summary);
        }
        else if (activeRun.Status != DadRunStatus.Idle)
        {
            DrawStatusRow("Live lane", $"{activeRun.ModuleId} | {FormatPhaseForDisplay(activeRun)} | {activeRun.Summary}");
        }
        else
        {
            DrawStatusRow("Runtime phase", "No live runtime for selected lane.");
        }

        if (debugUi)
            DrawStatusRow("Local-only mode", plugin.Configuration.LocalOnlyModeEnabled ? "Enabled" : "Disabled");
        if (debugUi)
            DrawStatusRow("Planner request", requestPreview.StatusSummary);
    }

    private void DrawPlannerActionStrip(
        DadPlannerRunRequestPreview requestPreview,
        DadSchedulerPreview schedulerPreview,
        DadVisibleRunState runState,
        bool plannerLocked,
        long snapshotGeneration)
    {
        var blockers = BuildPlannerBlockerList(requestPreview);
        var dependencyBlocker = schedulerPreview.Slots
            .Where(static slot => !slot.DependenciesReady)
            .Select(static slot => slot.DependencySummary)
            .FirstOrDefault(static summary => !string.IsNullOrWhiteSpace(summary));
        var firstBlocker = dependencyBlocker ?? blockers.FirstOrDefault() ??
                           (schedulerPreview.CanStart ? string.Empty : schedulerPreview.BlockedReason);
        var selectedGroup = plugin.GetSelectedPlannerGroup();
        var queue = plugin.SchedulerService.GetQueueSnapshot();
        var cancellationCleanupJob = selectedGroup == null
            ? null
            : plugin.SchedulerService.GetPendingTakeoverCleanupJob(selectedGroup.GroupId);
        var selectedSchedulerJob = selectedGroup == null
            ? null
            : queue.ActiveJob is { } activeJob &&
              string.Equals(activeJob.GroupId, selectedGroup.GroupId, StringComparison.OrdinalIgnoreCase)
                ? activeJob
                : queue.PendingJobs.FirstOrDefault(job =>
                    string.Equals(job.GroupId, selectedGroup.GroupId, StringComparison.OrdinalIgnoreCase))
                  ?? cancellationCleanupJob;
        var selectedCleanupPending = cancellationCleanupJob != null &&
                                     selectedSchedulerJob != null &&
                                     string.Equals(
                                         cancellationCleanupJob.JobId,
                                         selectedSchedulerJob.JobId,
                                         StringComparison.OrdinalIgnoreCase);
        var activeRun = GetActiveRun(runState);
        var schedulerCleanupPending = plugin.SchedulerService.HasPendingCancellationCleanup;
        var visibleCoordinatorCleanupPending = activeRun.CancellationState is
            DadRunCancellationState.Requested or DadRunCancellationState.Cancelling;
        var coordinatorCleanupPending = plugin.RunCoordinatorService.HasPendingCancellationCleanup ||
                                        visibleCoordinatorCleanupPending;
        var cancellationCleanupPending = schedulerCleanupPending || coordinatorCleanupPending;
        var directRunEnabled = !plannerLocked &&
                               !cancellationCleanupPending &&
                               queue.ActiveJob == null &&
                               selectedSchedulerJob == null &&
                               requestPreview.CanStart;
        var wakeRunEnabled = !plannerLocked &&
                             !cancellationCleanupPending &&
                             plugin.SchedulerService.CanRunPresetHere(selectedGroup) &&
                             selectedGroup != null &&
                             selectedSchedulerJob == null &&
                             schedulerPreview.CanStart;
        var schedulerJobToCancel = queue.ActiveJob ??
                                   (selectedGroup == null
                                       ? null
                                       : queue.PendingJobs.FirstOrDefault(job =>
                                           string.Equals(job.GroupId, selectedGroup.GroupId, StringComparison.OrdinalIgnoreCase))) ??
                                   cancellationCleanupJob;
        var directPlannerRunActive = schedulerJobToCancel == null &&
                                     Plugin.IsBusy(activeRun) &&
                                     (string.Equals(activeRun.RequestedBy, "planner", StringComparison.OrdinalIgnoreCase) ||
                                      activeRun.RequestedBy.StartsWith("planner-group:", StringComparison.OrdinalIgnoreCase));
        var cancelEnabled = !cancellationCleanupPending &&
                            (schedulerJobToCancel != null || directPlannerRunActive);
        var runButtonWidth = -1f;

        DrawStatusRow("Run now readiness", requestPreview.CanStart
            ? "Ready for the currently online participants."
            : FormatText(requestPreview.BlockedReason, requestPreview.StatusSummary));
        DrawStatusRow("Wake/relog readiness", !plugin.SchedulerService.CanRunPresetHere(selectedGroup)
            ? DadLocalDutySupportRules.CoordinatorOnlyReason
            : !string.IsNullOrWhiteSpace(dependencyBlocker)
                ? "Waiting for required plugins."
                : schedulerPreview.CanStart
                    ? schedulerPreview.ReadyToStart ? "Ready now." : "Ready to wake and prepare the saved crew."
                    : FormatText(schedulerPreview.BlockedReason, "Blocked."));
        DrawStatusRow("First blocker", FormatText(firstBlocker, "None"));

        ImGui.BeginDisabled(selectedGroup == null);
        string? justValidated = null;
        if (UiGui.SmallButton("Recheck readiness (does not run)"))
            justValidated = plugin.ValidateSelectedPlannerPresetReadOnly();
        var validateHovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        ImGui.EndDisabled();
        if (validateHovered && selectedGroup == null)
            UiGui.SetTooltip("Select a saved preset before validating it.");
        var feedback = selectedGroup == null
            ? null
            : plugin.GetPlannerValidationFeedback(snapshotGeneration, selectedGroup.GroupId);
        var feedbackText = justValidated ?? feedback?.Summary;

        ImGui.BeginDisabled(!directRunEnabled);
        if (UiGui.Button("Run now — online participants", new Vector2(runButtonWidth, 0f)))
            RunOnlineParticipants();
        var directRunHovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        ImGui.EndDisabled();
        if (directRunHovered)
        {
            var directTooltip = cancellationCleanupPending
                ? "Cancellation cleanup is awaiting exact acknowledgement before another preset operation can start."
                : selectedSchedulerJob != null
                    ? $"This preset already has an active or pending scheduler job. Job ID {selectedSchedulerJob.JobId}."
                    : requestPreview.CanStart
                        ? "Starts the existing direct Planner request for online participants only. It does not enter the scheduler, wake, relog, or request VERMAXION takeover."
                        : FormatText(requestPreview.BlockedReason, requestPreview.StatusSummary);
            UiGui.SetTooltip(FormatText(directTooltip, "Direct Planner preview is blocked."));
        }

        ImGui.BeginDisabled(!wakeRunEnabled);
        if (UiGui.Button("Wake/relog and run", new Vector2(runButtonWidth, 0f)))
            EnqueueSelectedPreset(DadSchedulerJobType.ScheduledPreset, DadMapCrewJobMode.ManualMapReady);
        var wakeRunHovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        ImGui.EndDisabled();
        if (wakeRunHovered)
        {
            var wakeTooltip = !plugin.SchedulerService.CanRunPresetHere(selectedGroup)
                ? DadLocalDutySupportRules.CoordinatorOnlyReason
                : selectedGroup == null
                    ? "Select a saved preset before using Wake/relog and run."
                    : cancellationCleanupPending
                        ? "Cancellation cleanup is awaiting exact acknowledgement before another preset operation can start."
                        : selectedSchedulerJob != null
                            ? $"This preset already has an active or pending scheduler job. Phase {(selectedCleanupPending ? "Cancellation cleanup" : ResolveSchedulerJobPhase(selectedSchedulerJob, queue))}; Job ID {selectedSchedulerJob.JobId}."
                            : schedulerPreview.CanStart
                                ? schedulerPreview.StatusSummary
                                : schedulerPreview.BlockedReason;
            UiGui.SetTooltip(FormatText(wakeTooltip, "Scheduler preview is blocked."));
        }
        if (!string.IsNullOrWhiteSpace(feedbackText))
            UiGui.TextWrapped(feedbackText);
        if (selectedSchedulerJob != null)
        {
            var phase = selectedCleanupPending
                ? "Cancellation cleanup"
                : ResolveSchedulerJobPhase(selectedSchedulerJob, queue);
            DrawStatusRow("Existing scheduler job", $"{phase} | Job ID {selectedSchedulerJob.JobId}");
        }

        if (cancellationCleanupPending)
        {
            var cleanupSummary = schedulerCleanupPending
                ? queue.Summary
                : FormatText(
                    activeRun.ActiveTaskStatus,
                    "Direct Planner cancellation cleanup is awaiting exact acknowledgement.");
            DrawStatusRow("Cancellation cleanup", cleanupSummary);
        }

        ImGui.BeginDisabled(!cancelEnabled);
        if (DadUi.Button("Cancel preset operation", DadUiTone.Danger, new Vector2(runButtonWidth, 0f)))
            CancelPresetOperation();
        var cancelHovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        ImGui.EndDisabled();
        if (cancelHovered)
        {
            var cancelTooltip = cancellationCleanupPending
                ? "Cancellation was requested. Another start remains blocked until exact cleanup acknowledgement arrives."
                : schedulerJobToCancel != null
                    ? $"Cancels the scheduler owner by exact Job ID {schedulerJobToCancel.JobId}; takeover cleanup must acknowledge before another start."
                    : directPlannerRunActive
                        ? "Cancels the active direct Planner run through the run coordinator owner."
                        : "No active or pending preset operation is available to cancel.";
            UiGui.SetTooltip(cancelTooltip);
        }

        if (UiGui.SmallButton("Open Status"))
            NavigateToStatus(DadStatusWindowTab.Readiness);

        if (plugin.Configuration.AdvancedModeEnabled && UiGui.TreeNode("Advanced / specialized actions"))
        {
            ImGui.BeginDisabled(selectedGroup == null);
            if (UiGui.SmallButton("Prepare map crew"))
                EnqueueSelectedPreset(DadSchedulerJobType.MapCrew, selectedGroup?.MapMode ?? DadMapCrewJobMode.ManualMapReady);
            ImGui.EndDisabled();
            ImGui.TreePop();
        }

    }

    private (bool CanRun, bool CanCancel, DadScheduledCrewJob? Job, string RunTooltip, string CancelTooltip) CurrentPlannerActions(bool includeRunPreview = true)
    {
        var preview = includeRunPreview ? plugin.BuildPlannerRunRequestPreview() : null;
        var runState = plugin.GetVisibleRunState();
        var activeRun = GetActiveRun(runState);
        var selectedGroup = plugin.GetSelectedPlannerGroup();
        var queue = plugin.SchedulerService.GetQueueSnapshot();
        var cleanupJob = selectedGroup == null ? null : plugin.SchedulerService.GetPendingTakeoverCleanupJob(selectedGroup.GroupId);
        var selectedJob = selectedGroup == null ? null : queue.ActiveJob is { } activeJob
            && string.Equals(activeJob.GroupId, selectedGroup.GroupId, StringComparison.OrdinalIgnoreCase) ? activeJob
            : queue.PendingJobs.FirstOrDefault(job => string.Equals(job.GroupId, selectedGroup.GroupId, StringComparison.OrdinalIgnoreCase)) ?? cleanupJob;
        var cleanupPending = plugin.SchedulerService.HasPendingCancellationCleanup
            || plugin.RunCoordinatorService.HasPendingCancellationCleanup
            || activeRun.CancellationState is DadRunCancellationState.Requested or DadRunCancellationState.Cancelling;
        var jobToCancel = queue.ActiveJob ?? (selectedGroup == null ? null : queue.PendingJobs.FirstOrDefault(job =>
            string.Equals(job.GroupId, selectedGroup.GroupId, StringComparison.OrdinalIgnoreCase))) ?? cleanupJob;
        var directRunActive = jobToCancel == null && Plugin.IsBusy(activeRun)
            && (string.Equals(activeRun.RequestedBy, "planner", StringComparison.OrdinalIgnoreCase)
                || activeRun.RequestedBy.StartsWith("planner-group:", StringComparison.OrdinalIgnoreCase));
        var canRun = !IsPlannerLocked(runState) && !cleanupPending && queue.ActiveJob == null && selectedJob == null && preview?.CanStart == true;
        var canCancel = !cleanupPending && (jobToCancel != null || directRunActive);
        var runTooltip = preview == null ? string.Empty
            : cleanupPending ? "Cancellation cleanup is awaiting exact acknowledgement before another preset operation can start."
            : selectedJob != null ? $"This preset already has an active or pending scheduler job. Job ID {selectedJob.JobId}."
            : IsPlannerLocked(runState) ? FormatText(activeRun.Summary, preview.StatusSummary)
            : preview.CanStart ? "Starts the existing direct Planner request for online participants only. It does not enter the scheduler, wake, relog, or request VERMAXION takeover."
            : FormatText(preview.BlockedReason, preview.StatusSummary);
        var cancelTooltip = cleanupPending
            ? "Cancellation was requested. Another start remains blocked until exact cleanup acknowledgement arrives."
            : jobToCancel != null ? $"Cancels the scheduler owner by exact Job ID {jobToCancel.JobId}; takeover cleanup must acknowledge before another start."
            : directRunActive ? "Cancels the active direct Planner run through the run coordinator owner."
            : "No active or pending preset operation is available to cancel.";
        return (canRun, canCancel, jobToCancel, runTooltip, cancelTooltip);
    }

    internal void RunOnlineParticipants()
    {
        if (CurrentPlannerActions().CanRun) plugin.StartPlannerRunFromShell();
    }

    internal void CancelPresetOperation()
    {
        var actions = CurrentPlannerActions(includeRunPreview: false);
        if (actions.CanCancel) CancelOwnedOperation(actions.Job, "Planner");
    }

    private void CancelOwnedOperation(DadScheduledCrewJob? fallbackSchedulerJob = null, string source = "DAD UI")
    {
        var schedulerJob = plugin.SchedulerService.GetQueueSnapshot().ActiveJob ?? fallbackSchedulerJob;
        if (schedulerJob == null)
        {
            plugin.CancelActiveRunFromShell();
            return;
        }

        var responseJson = plugin.CancelScheduledJobFromJson(DadIpcJson.Serialize(new DadCancelScheduledJobRequest
        {
            JobId = schedulerJob.JobId,
            Reason = $"Operator cancelled scheduler Job ID {schedulerJob.JobId} from {source}.",
        }));
        var response = DadIpcJson.Deserialize<DadSchedulerQueueSnapshot>(responseJson);
        plugin.PrintStatus(response?.Summary ?? $"Cancelled scheduler Job ID {schedulerJob.JobId}.");
    }

    private static string ResolveSchedulerJobPhase(
        DadScheduledCrewJob job,
        DadSchedulerQueueSnapshot queue)
        => queue.ActiveJob != null &&
           string.Equals(queue.ActiveJob.JobId, job.JobId, StringComparison.OrdinalIgnoreCase)
            ? queue.ActiveState.Phase.ToString()
            : "Pending";

    private string FormatSchedulerSlotStage(DadSchedulerSlotState slot, DadSchedulerPresetState state)
    {
        var stage = slot.TakeoverStatus == DadWakeTakeoverStatus.Blocked || !string.IsNullOrWhiteSpace(slot.BlockedReason)
            ? "Blocked"
            : slot.Ready
                ? "Ready"
                : slot.TakeoverStage switch
                {
                    DadWakeTakeoverStage.WaitingForClient or DadWakeTakeoverStage.None => slot.ClientConnected
                        ? "Client connected — character offline/relogging"
                        : "Client missing",
                    DadWakeTakeoverStage.WaitingForPostArReady or DadWakeTakeoverStage.WaitingForAutoRetainer or DadWakeTakeoverStage.AwaitingArHook => "Waiting for AutoRetainer character postprocess",
                    DadWakeTakeoverStage.PostprocessOwned or DadWakeTakeoverStage.Prepared =>
                        slot.VermaxionReservationState == DadVermaxionReservationState.Unavailable &&
                        string.Equals(slot.ExternalAutomationActivity, "CompatibilityHandoff", StringComparison.OrdinalIgnoreCase)
                            ? "Compatibility handoff: VERMAXION idle / AR idle"
                            : "AR handoff acquired — waiting for crew",
                    DadWakeTakeoverStage.ResetCommitted => "Coordinated reset scheduled",
                    DadWakeTakeoverStage.ResetVerified => "Reset verified — waiting for crew",
                    DadWakeTakeoverStage.RelogCommitted => "Coordinated relog scheduled",
                    DadWakeTakeoverStage.WaitingForExternalAutomation => FormatVermaxionWaitLabel(slot),
                    DadWakeTakeoverStage.DisablingMultiMode or DadWakeTakeoverStage.ResetIssued or DadWakeTakeoverStage.VerifyingTakeover => "Resetting",
                    DadWakeTakeoverStage.RelogIssued or DadWakeTakeoverStage.WaitingForCharacter => "Relog issued",
                    DadWakeTakeoverStage.Blocked => "Blocked",
                    _ => slot.TakeoverStage.ToString(),
                };
        var remaining = DadWakeStageTimeoutPolicy.GetRemaining(
            slot,
            DateTime.UtcNow,
            plugin.Configuration.VermaxionHoldTimeoutSeconds,
            plugin.Configuration.AutoRetainerBusyTimeoutSeconds,
            plugin.Configuration.ParticipantReadyTimeoutSeconds);
        var timeout = stage is "Ready" or "Blocked"
            ? string.Empty
            : slot.WakePolicy == DadSchedulerWakePolicy.LaunchIfOffline
                ? $" | elapsed {FormatSchedulerElapsed(DateTime.UtcNow - state.StartedAtUtc)} | no timeout; cancel to stop"
                : $" | timeout {Math.Max(0, (int)Math.Ceiling(remaining.TotalSeconds))}s";
        var summary = FormatText(slot.BlockedReason, slot.Summary);
        return string.IsNullOrWhiteSpace(summary)
            ? $"{stage}{timeout}"
            : $"{stage}{timeout} | {summary}";
    }

    private static string FormatSchedulerElapsed(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;
        return $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
    }

    private static string FormatVermaxionWaitLabel(DadSchedulerSlotState slot)
    {
        var detail = string.Join(
            "/",
            new[] { slot.ExternalAutomationActivity, slot.ExternalAutomationState }
                .Where(static value => !string.IsNullOrWhiteSpace(value)));
        return string.IsNullOrWhiteSpace(detail)
            ? "Waiting for VERMAXION status"
            : $"Waiting for VERMAXION — {detail}";
    }

    private void DrawPlannerRequestContractSection(
        DadActivityPreset plannerPreview,
        DadPlannerRunRequestPreview requestPreview)
    {
        DrawSectionHeader("Request Contract", "Typed preview contract is primary operator truth. Raw start contract stays secondary/debug.");
        DrawStatusRow("Preview lane", FormatText(requestPreview.ContractPreview.Lane, plannerPreview.LaneDefinition.DisplayName));
        DrawStatusRow("Authority mode", DadStatusText.FormatAuthorityMode(requestPreview.ContractPreview.AuthorityMode));
        DrawStatusRow("Request id", FormatText(requestPreview.ContractPreview.RequestId, requestPreview.RequestId));
        DrawStatusRow("Request module", requestPreview.ContractPreview.ModuleId.ToString());
        DrawStatusRow("Task config", FormatOperatorText(FormatPlannerTaskConfig(requestPreview.ContractPreview.TaskConfig), "(none)"));
        DrawStatusRow("Stop policy", requestPreview.ContractPreview.StopPolicy.Describe());
        DrawStatusRow("Required characters", plugin.KrangleService.FormatCharacterKeys(requestPreview.ContractPreview.RequiredCharacterKeys));
        DrawStatusRow("Required accounts", FormatOperatorAccountKeys(requestPreview.ContractPreview.RequiredAccountKeys));
        DrawStatusRow("Request queue", plugin.PresetProviderService.GetQueueAuthorityLabel(requestPreview.ContractPreview.QueueAuthority));
        DrawStatusRow("Expected party size", requestPreview.ContractPreview.PartySize <= 0 ? "?" : requestPreview.ContractPreview.PartySize.ToString(UiText.Current.Culture));
        DrawStatusRow("Startability", FormatText(requestPreview.ContractPreview.Startability, requestPreview.CanStart ? "Startable" : "Blocked"));
        DrawStatusRow("Scheduler", requestPreview.ContractPreview.CanSchedule ? "Schedulable" : "Blocked");
        DrawStatusRow("Readiness", FormatText(requestPreview.ContractPreview.ReadinessSummary, "(none)"));

        var contractPreviewJson = string.IsNullOrWhiteSpace(requestPreview.ContractPreviewJson)
            ? requestPreview.StatusSummary
            : requestPreview.ContractPreviewJson;
        UiGui.InputTextMultiline("Preview JSON (typed contract)", ref contractPreviewJson, 16384, new Vector2(-1f, 220f), ImGuiInputTextFlags.ReadOnly);

        if (UiGui.TreeNode("Raw request JSON (secondary/debug)"))
        {
            var requestJson = string.IsNullOrWhiteSpace(requestPreview.RequestJson)
                ? requestPreview.StatusSummary
                : requestPreview.RequestJson;
            UiGui.InputTextMultiline("Request JSON (raw start contract)", ref requestJson, 8192, new Vector2(-1f, 160f), ImGuiInputTextFlags.ReadOnly);
            ImGui.TreePop();
        }
    }

    private void DrawPlannerValidationSection(DadActivityPreset plannerPreview, DadPlannerRunRequestPreview requestPreview)
    {
        DrawSectionHeader("Validation And Blockers", "Planner blockers first, module blockers second, filter exclusions after.");
        DrawStatusRow("Static blockers", requestPreview.StaticBlockers.Count == 0
            ? "(none)"
            : FormatOperatorText(string.Join(" | ", requestPreview.StaticBlockers), "(none)"));
        DrawStatusRow("Live readiness", requestPreview.ReadinessBlockers.Count == 0
            ? "(none)"
            : FormatOperatorText(string.Join(" | ", requestPreview.ReadinessBlockers), "(none)"));
        DrawStatusRow("Scheduler blockers", requestPreview.ScheduleBlockers.Count == 0
            ? "(none)"
            : FormatOperatorText(string.Join(" | ", requestPreview.ScheduleBlockers), "(none)"));
        DrawStatusRow("Preview blockers", requestPreview.ContractPreview.Blockers.Count == 0
            ? "(none)"
            : FormatOperatorText(string.Join(" | ", requestPreview.ContractPreview.Blockers), "(none)"));
        DrawPlannerValidation(plannerPreview, requestPreview);
        if (plugin.Configuration.DebugUiEnabled)
        {
            ImGui.Spacing();
            DrawPlannerFilterCounts(plannerPreview);
        }
    }

    private void DrawPlannerRosterSummarySection(DadActivityPreset plannerPreview, DadVisibleRunState runState, bool debugUi)
    {
        DrawSectionHeader("Planned Roster", "Compact selected-slot and candidate summary. Full tables are in details.");
        var totalSlots = plannerPreview.SelectedCharacters.Count;
        var assignedSlots = plannerPreview.SelectedCharacters.Count(static slot => !string.IsNullOrWhiteSpace(slot.CharacterKey));
        var blockedSlots = plannerPreview.SelectedCharacters.Count(static slot => !string.IsNullOrWhiteSpace(slot.BlockerSummary));
        var readySlots = plannerPreview.SelectedCharacters.Count(static slot => slot.SelectedReadiness == DadReadinessState.Ready);
        var laneRun = ResolveLaneRuntime(runState, plannerPreview.LaneDefinition);

        DrawStatusRow("Slots", $"{assignedSlots}/{Math.Max(1, totalSlots)} assigned | {readySlots} ready | {blockedSlots} with blockers");
        DrawStatusRow("Candidates", debugUi
            ? $"{plannerPreview.AvailableCharacters.Count} available | {plannerPreview.FilterSummary}"
            : $"{plannerPreview.AvailableCharacters.Count} available");
        DrawStatusRow("Leader", FormatOperatorText(plannerPreview.LeaderStatusText, "(none)"));
        DrawStatusRow("Runtime participants", laneRun.Status == DadRunStatus.Idle
            ? "No live participant snapshot for selected lane."
            : $"{laneRun.Participants.Count} participant(s) | {FormatPhaseForDisplay(laneRun)}");

        var firstBlockedSlot = plannerPreview.SelectedCharacters
            .FirstOrDefault(static slot => !string.IsNullOrWhiteSpace(slot.BlockerSummary));
        if (firstBlockedSlot != null)
            DrawStatusRow("First roster blocker", $"{firstBlockedSlot.SlotId}: {firstBlockedSlot.BlockerSummary}");
    }

    private void DrawPlannerDetailsSection(
        DadPlannerUiSnapshot plannerSnapshot,
        DadPresetPlannerOptions plannerOptions,
        DadActivityPreset plannerPreview,
        DadPlannerRunRequestPreview requestPreview,
        DadVisibleRunState runState,
        bool plannerLocked)
    {
        DrawSectionHeader("Details", "Collapsed validation, JSON, runtime, roster tables, and debug actions.");

        if (UiGui.TreeNode("Planner cache"))
        {
            var cacheStats = plugin.GetPlannerUiCacheStats();
            DrawStatusRow("Generation", cacheStats.Generation.ToString(UiText.Current.Culture));
            DrawStatusRow("Preview cache", $"{cacheStats.HitCount} hit / {cacheStats.MissCount} miss");
            DrawStatusRow("Scheduler cache", $"{cacheStats.SchedulerHitCount} hit / {cacheStats.SchedulerMissCount} miss");
            DrawStatusRow("Last rebuild", $"{cacheStats.LastRebuildMilliseconds:F2} ms | {cacheStats.LastRebuildReason}");
            DrawStatusRow("Max rebuild", $"{cacheStats.MaxRebuildMilliseconds:F2} ms");
            DrawStatusRow("Snapshot", $"{plannerSnapshot.RebuiltAtUtc:O} | generation {plannerSnapshot.Generation}");
            ImGui.TreePop();
        }

        if (UiGui.TreeNode("Validation, blockers, and filter counts"))
        {
            DrawPlannerValidationSection(plannerPreview, requestPreview);
            ImGui.TreePop();
        }

        if (UiGui.TreeNode("Request contract and JSON"))
        {
            DrawPlannerRequestContractSection(plannerPreview, requestPreview);
            ImGui.TreePop();
        }

        if (UiGui.TreeNode("Runtime timeline and executor detail"))
        {
            DrawPlannerExecutionTimelineSection(runState, plannerPreview, requestPreview);
            ImGui.TreePop();
        }

        if (UiGui.TreeNode("Full roster and available characters"))
        {
            DrawPlannerRosterSection(plannerPreview, runState);
            ImGui.TreePop();
        }

        if (UiGui.TreeNode("Export, test loaders, and raw duty fallback"))
        {
            DrawPlannerControlsSection(plannerOptions, requestPreview, plannerLocked);
            DrawPlannerDutyDebugFallback(plannerOptions, plannerPreview.LaneDefinition, plannerLocked);
            ImGui.TreePop();
        }
    }

    private void DrawPlannerRosterSection(DadActivityPreset plannerPreview, DadVisibleRunState runState)
    {
        DrawSectionHeader("Roster / Participants", "Planned slots first. Runtime participants appear only when this lane is live.");
        var laneRun = ResolveLaneRuntime(runState, plannerPreview.LaneDefinition);
        if (laneRun.Status == DadRunStatus.Idle || laneRun.Participants.Count == 0)
        {
            DrawMutedNotice("No runtime participant snapshot for selected lane.");
        }
        else if (ImGui.BeginTable("dad-planner-runtime-participants", 7, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Owner");
            ImGui.TableSetupColumn("Account");
            ImGui.TableSetupColumn("Character");
            ImGui.TableSetupColumn("Slot");
            ImGui.TableSetupColumn("State");
            ImGui.TableSetupColumn("Claim / lease");
            ImGui.TableSetupColumn("Status");
            UiGui.TableHeadersRow();

            foreach (var participant in laneRun.Participants.OrderBy(static participant => participant.AssignedSlotId, StringComparer.OrdinalIgnoreCase))
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(DadStatusText.FormatParticipantOwner(participant));
                ImGui.TableNextColumn();
                MaterialText.Text(FormatOperatorAccountLabel(participant.ManagedAccountAlias, participant.ManagedAccountKey.ToString()));
                ImGui.TableNextColumn();
                MaterialText.Text(FormatOperatorCharacterKey(participant.ActiveCharacterKey.ToString(), "(unknown)"));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(FormatText(participant.AssignedSlotId, "(unassigned)"));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(participant.State.ToString());
                ImGui.TableNextColumn();
                UiGui.TextUnformatted($"{participant.ClaimState} / {participant.LeaseState}");
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(FormatOperatorText(FormatParticipantStatus(participant), "(none)"));
            }

            ImGui.EndTable();
        }

        ImGui.Spacing();
        DrawPlannerRosterSlots(plannerPreview);
        ImGui.Spacing();
        DrawPlannerAvailableCharacters(plannerPreview);
    }

    private void DrawPlannerExecutionTimelineSection(
        DadVisibleRunState runState,
        DadActivityPreset plannerPreview,
        DadPlannerRunRequestPreview requestPreview)
    {
        DrawSectionHeader("Execution Timeline", "Real executor state first. Explicit placeholders mark deferred runtime surfaces.");
        var laneRun = ResolveLaneRuntime(runState, plannerPreview.LaneDefinition);
        var activeRun = GetActiveRun(runState);
        var capability = plugin.ModuleRegistry.GetCapability(requestPreview.ModuleId);

        if (laneRun.Status != DadRunStatus.Idle)
        {
            DrawStatusRow("Operator phase", FormatPhaseForDisplay(laneRun));
            DrawStatusRow("Run status", $"{laneRun.Status} / {laneRun.Phase} / {laneRun.ModuleId}");
            DrawStatusRow("Summary", laneRun.Summary);
            DrawStatusRow("Stop progress", FormatText(laneRun.StopProgress.Summary, laneRun.Request?.StopPolicy.Describe() ?? "(none)"));
            DrawStatusRow("Executor", FormatExecutorStatus(laneRun.CurrentExecutorStatus));
            DrawStatusRow("Active task", string.IsNullOrWhiteSpace(laneRun.ActiveTaskName) ? "(none)" : $"{laneRun.ActiveTaskIndex}/{Math.Max(1, laneRun.TotalTaskCount)} {laneRun.ActiveTaskName}");
            DrawStatusRow("Task detail", FormatText(laneRun.ActiveTaskStatus, laneRun.Summary));
            DrawLocalDutyRuntimeRows(laneRun);
            DrawDutySupportRuntimeRows(laneRun);

            if (laneRun.StepResults.Count == 0)
            {
                DrawMutedNotice("No step results recorded yet for this active lane.");
            }
            else if (ImGui.BeginTable("dad-planner-step-results", 5, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Time");
                ImGui.TableSetupColumn("Step");
                ImGui.TableSetupColumn("State");
                ImGui.TableSetupColumn("Participant");
                ImGui.TableSetupColumn("Summary");
                UiGui.TableHeadersRow();

                foreach (var step in laneRun.StepResults.OrderBy(static step => step.ReportedAtUtc))
                {
                    var stepState = step.Success
                        ? "Success"
                        : step.Deferred
                            ? "Deferred"
                            : step.TimedOut
                                ? "Timed out"
                                : "Failed";

                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    UiGui.TextUnformatted(FormatTime(step.ReportedAtUtc));
                    ImGui.TableNextColumn();
                    UiGui.TextUnformatted(FormatText(step.StepName, "(none)"));
                    ImGui.TableNextColumn();
                    UiGui.TextUnformatted(stepState);
                    ImGui.TableNextColumn();
                    UiGui.TextUnformatted(step.ParticipantState.ToString());
                    ImGui.TableNextColumn();
                    UiGui.TextUnformatted(FormatOperatorText(FormatText(step.Summary, step.BlockedReason), "(none)"));
                }

                ImGui.EndTable();
            }
        }
        else if (activeRun.Status != DadRunStatus.Idle)
        {
            DrawMutedNotice($"Selected lane has no live runtime state. Current active lane: {activeRun.ModuleId} | {FormatPhaseForDisplay(activeRun)}");
        }
        else
        {
            DrawMutedNotice("No live execution for selected lane yet.");
        }

        if (!capability.CanExecuteLiveQueue)
            DrawPlaceholderNotice($"Placeholder: live executor phase timeline is not implemented for {plannerPreview.LaneDefinition.DisplayName} yet.");
        if (requestPreview.ModuleId == DadModuleId.DutySupport)
        {
            DrawStatusRow("Retry loop", capability.CanRequeue
                ? "Enabled"
                : "Single-run only. Requeue/retry loop is not enabled.");
        }
        else if (!capability.CanStartQueue || !capability.CanRequeue)
        {
            DrawPlaceholderNotice("Placeholder: queue/retry detail is deferred until this lane emits runtime queue telemetry.");
        }
        if (!capability.CanTrackCompletion)
            DrawPlaceholderNotice("Placeholder: per-lane completion/result widget waits on backend completion projection.");
    }

    private void DrawPlannerControlsSection(
        DadPresetPlannerOptions plannerOptions,
        DadPlannerRunRequestPreview requestPreview,
        bool plannerLocked)
    {
        DrawSectionHeader("Export And Test Controls", "Developer/operator diagnostics only. Start stays in the action strip.");
        if (UiGui.SmallButton("Planner to chat"))
            plugin.PrintStatus(requestPreview.PlannerPreview.PlannerSummary);

        ImGui.SameLine();
        if (UiGui.SmallButton("Copy planner summary"))
        {
            ImGui.SetClipboardText(requestPreview.PlannerPreview.PlannerSummary);
            plugin.PrintStatus("Copied dad planner summary.");
        }

        ImGui.SameLine();
        ImGui.BeginDisabled(string.IsNullOrWhiteSpace(requestPreview.ContractPreviewJson));
        if (UiGui.SmallButton("Copy preview JSON"))
        {
            ImGui.SetClipboardText(requestPreview.ContractPreviewJson);
            plugin.PrintStatus("Copied dad planner preview contract JSON.");
        }
        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.BeginDisabled(requestPreview.Request == null);
        if (UiGui.SmallButton("Copy request JSON"))
        {
            ImGui.SetClipboardText(requestPreview.RequestJson);
            plugin.PrintStatus("Copied dad planner request JSON.");
        }
        ImGui.EndDisabled();

        ImGui.SameLine();
        if (UiGui.SmallButton("Write issue report"))
            plugin.GenerateIssueReport();

        DrawStatusRow("Issue report", plugin.LastIssueReportStatus);
        if (!string.IsNullOrWhiteSpace(plugin.LastIssueReportPath))
        {
            if (UiGui.SmallButton("Copy report path"))
            {
                ImGui.SetClipboardText(plugin.LastIssueReportPath);
                plugin.PrintStatus("Copied dad issue report path.");
            }
        }

        ImGui.BeginDisabled(plannerLocked);
        if (UiGui.SmallButton("Load Local Sastasha test"))
            LoadPlannerTestDuty(plannerOptions, DadPlannerActivityMode.LocalDuty);
        ImGui.SameLine();
        if (UiGui.SmallButton("Load Duty Support Sastasha test"))
            LoadPlannerDutySupportTest(plannerOptions);
        ImGui.EndDisabled();
    }

    private PlannerLaneCardView BuildPlannerLaneCard(
        DadPlannerLanePreviewSnapshot lanePreview,
        DadVisibleRunState runState)
    {
        var lane = lanePreview.Lane;
        var laneRequestPreview = lanePreview.RequestPreview;
        var blockers = laneRequestPreview.ContractPreview.Blockers;
        var laneRun = ResolveLaneRuntime(runState, lane);
        var startabilityLabel = FormatText(laneRequestPreview.ContractPreview.Startability, laneRequestPreview.CanStart ? "Startable" : "Blocked");
        var expectedPartySize = laneRequestPreview.ContractPreview.PartySize;
        var firstBlocker = blockers.FirstOrDefault(static blocker => !string.IsNullOrWhiteSpace(blocker)) ?? string.Empty;

        return new PlannerLaneCardView(
            lane,
            lanePreview.IsSelected,
            lane.MaturityLabel,
            expectedPartySize <= 0 ? "?" : expectedPartySize.ToString(UiText.Current.Culture),
            startabilityLabel,
            firstBlocker,
            blockers.Count,
            laneRun.Status == DadRunStatus.Idle
                ? "Idle"
                : $"{FormatPhaseForDisplay(laneRun)} | {laneRun.Status} / {laneRun.Phase}");
    }

    private static DadPresetPlannerOptions ClonePlannerOptionsForLane(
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
            InviteAuthority = source.InviteAuthority,
            DutyContentFinderConditionId = source.DutyContentFinderConditionId,
            DutyDisplayName = source.DutyDisplayName,
            DutyUnsynced = source.DutyUnsynced,
            DutyExpectedPartySize = source.DutyExpectedPartySize,
            RouletteTarget = source.RouletteTarget?.Clone() ?? new DadQueueTarget { Kind = DadQueueTargetKind.Roulette },
            MogtomePreset = source.MogtomePreset,
            MogtomeDutyPolicy = source.MogtomeDutyPolicy,
            GatherParty = source.GatherParty?.Clone() ?? new(),
            RefreshTrustNpcLevels = source.RefreshTrustNpcLevels,
            StopPolicy = source.StopPolicy.Clone(),
            CompletionActions = source.CompletionActions?.Clone(),
            IncludedAccountKeys = [..source.IncludedAccountKeys],
        };

    private static DadRunResult GetActiveRun(DadVisibleRunState runState)
        => runState.VisibleRun.Status != DadRunStatus.Idle
            ? runState.VisibleRun
            : runState.AuthorityRun.Status != DadRunStatus.Idle
                ? runState.AuthorityRun
                : runState.LocalRun;

    private DadRunResult ResolveLaneRuntime(DadVisibleRunState runState, DadPlannerLaneDefinition lane)
    {
        var candidates = new[] { runState.VisibleRun, runState.AuthorityRun, runState.LocalRun };
        return candidates.FirstOrDefault(candidate => IsRuntimeMatchForPlannerLane(candidate, lane))
               ?? DadRunResult.Idle();
    }

    private static bool IsRuntimeMatchForPlannerLane(DadRunResult run, DadPlannerLaneDefinition lane)
    {
        if (run.Status == DadRunStatus.Idle)
            return false;

        return lane.ActivityMode switch
        {
            DadPlannerActivityMode.Msq => run.ModuleId == DadModuleId.Msq,
            DadPlannerActivityMode.DailyRoulette => run.ModuleId == DadModuleId.DailyMsq,
            DadPlannerActivityMode.DutySupport => run.ModuleId == DadModuleId.DutySupport,
            DadPlannerActivityMode.Trust => run.ModuleId == DadModuleId.Trust,
            DadPlannerActivityMode.PremadeDuty => run.ModuleId == DadModuleId.PremadeDuty,
            DadPlannerActivityMode.Blunderville => run.ModuleId == DadModuleId.Blunderville,
            DadPlannerActivityMode.Mogtome => run.ModuleId == DadModuleId.Mogtome,
            DadPlannerActivityMode.LootGoblin => run.ModuleId == DadModuleId.LootGoblin,
            DadPlannerActivityMode.GatherParty => run.ModuleId == DadModuleId.GatherParty,
            DadPlannerActivityMode.Commendation => run.ModuleId == DadModuleId.Commendation,
            DadPlannerActivityMode.Astrope => run.ModuleId == DadModuleId.Astrope,
            DadPlannerActivityMode.LocalDuty => run.ModuleId == DadModuleId.Duty,
            DadPlannerActivityMode.CustomDuty => run.ModuleId == DadModuleId.CustomDuty,
            _ => run.ModuleId == lane.ModuleId,
        };
    }

    private string BuildOverviewNextAction(
        DadVisibleRunState runState,
        CharacterConfig profile,
        DadRunResult? displayRun = null)
    {
        var activeRun = displayRun ?? GetActiveRun(runState);
        if (!plugin.Configuration.PluginEnabled)
            return "Enable Dad plugin before using planner or runtime authority.";

        if (!profile.Enabled)
            return "Arm current profile before starting Dad work.";

        if (!profile.AllowIpcStarts)
            return "Enable Allow Dad starts before launching planner-driven runs.";

        if (activeRun.Status != DadRunStatus.Idle)
        {
            if (DadOperatorPhaseText.HasBlockingFailure(activeRun))
            {
                var blocker = !string.IsNullOrWhiteSpace(activeRun.BlockedReason)
                    ? activeRun.BlockedReason
                    : !string.IsNullOrWhiteSpace(activeRun.FailureReason)
                        ? activeRun.FailureReason
                        : activeRun.Summary;
                return $"Resolve blocker: {blocker}";
            }

            if (activeRun.Status is DadRunStatus.Completed or DadRunStatus.Cancelled)
                return "Review final summary, then return to Preset Planner for the next lane.";

            return activeRun.Phase switch
            {
                DadRunPhase.Planning or DadRunPhase.RoutingModules => "Keep planner locked while Dad validates and routes the selected request.",
                DadRunPhase.DiscoveringParticipants or DadRunPhase.WaitingForReadiness or DadRunPhase.ClaimingSlots or DadRunPhase.AssemblingParty
                    => "Wait for participants and slot claims to settle, or cancel stale workers.",
                DadRunPhase.QueuePreparing or DadRunPhase.QueueStarting or DadRunPhase.WaitingForQueuePop
                    => "Observe queue state and authority ownership; cancel only if queue truth diverges.",
                DadRunPhase.InDutyOrTask when activeRun.ModuleId == DadModuleId.Blunderville
                    => "Monitor task progress. Runtime authority owns the active Blunderville task.",
                DadRunPhase.InDutyOrTask
                    => "Monitor duty progress. Runtime authority owns in-duty execution now.",
                _ => "Wait for Dad to finish the current phase or cancel if operator intent changed.",
            };
        }

        if (plugin.Configuration.LocalOnlyModeEnabled)
            return "Switch off local-only mode before testing remote-party lanes.";

        if (runState.AuthorityView.Kind == DadAuthorityViewKind.NoRemoteAuthority)
            return "Discover or configure Dad Coordinator authority before starting remote lanes.";

        return "Pick a planner lane, verify typed roster coverage, then start from Preset Planner.";
    }

    private void DrawDutySupportRuntimeSection(DadRunResult run)
    {
        if (HasLocalDutyRuntime(run))
        {
            DrawSectionHeader("Local Duty Runtime", "Live regular Duty Finder queue, entry, in-duty, exit, and stabilization truth from current executor state.");
            DrawLocalDutyRuntimeRows(run);
        }

        if (!HasDutySupportRuntime(run))
            return;

        var label = ResolveNpcDutyLabel(run);
        DrawSectionHeader($"{label} Runtime", "Live NPC duty queue, entry, in-duty, leave, and stabilization truth from current executor state.");
        DrawDutySupportRuntimeRows(run);
    }

    private void DrawLocalDutyRuntimeRows(DadRunResult run)
    {
        if (!HasLocalDutyRuntime(run))
            return;

        var status = ResolveLocalDutyExecutorStatus(run);
        var summary = ResolveDutySupportSummary(run, status);
        DrawStatusRow("Local Duty", $"{FormatPhaseForDisplay(run)} | {status.Status} / {status.Phase}");
        DrawStatusRow("Path", FormatOperatorText(DetectDutySupportPath(summary), "(none)"));
        DrawStatusRow("Queue / entry", FormatOperatorText(BuildLocalDutyQueueEntryText(status, summary), "(none)"));
        DrawStatusRow("Duty observation", FormatOperatorText(BuildLocalDutyObservationText(status, summary), "(none)"));
        DrawStatusRow("Leave / exit", FormatOperatorText(BuildDutySupportLeaveText(run, status, summary), "(none)"));
        DrawStatusRow("Stabilize", FormatOperatorText(BuildDutySupportStabilizeText(run, status, summary), "(none)"));
        DrawStatusRow("Current summary", FormatOperatorText(summary, "(none)"));
    }

    private void DrawDutySupportRuntimeRows(DadRunResult run)
    {
        if (!HasDutySupportRuntime(run))
            return;

        var status = ResolveDutySupportExecutorStatus(run);
        var summary = ResolveDutySupportSummary(run, status);
        var label = ResolveNpcDutyLabel(run, status);
        DrawStatusRow(label, $"{FormatPhaseForDisplay(run)} | {status.Status} / {status.Phase}");
        DrawStatusRow("Path", FormatOperatorText(DetectDutySupportPath(summary), "(none)"));
        DrawStatusRow("Queue / entry", FormatOperatorText(BuildDutySupportQueueEntryText(status, summary), "(none)"));
        DrawStatusRow("Entry automation", FormatOperatorText(BuildDutySupportEntryAutomationText(status, summary), "(none)"));
        DrawStatusRow("Leave / exit", FormatOperatorText(BuildDutySupportLeaveText(run, status, summary), "(none)"));
        DrawStatusRow("Stabilize", FormatOperatorText(BuildDutySupportStabilizeText(run, status, summary), "(none)"));
        DrawStatusRow("Current summary", FormatOperatorText(summary, "(none)"));
    }

    private static bool HasDutySupportRuntime(DadRunResult run)
        => run.Status != DadRunStatus.Idle &&
           (run.ModuleId == DadModuleId.DutySupport ||
            run.ModuleId == DadModuleId.Trust ||
            run.CurrentExecutorStatus.ModuleId == DadModuleId.DutySupport ||
            run.CurrentExecutorStatus.ModuleId == DadModuleId.Trust ||
            run.StepResults.Any(static step => step.ModuleId is DadModuleId.DutySupport or DadModuleId.Trust));

    private static bool HasLocalDutyRuntime(DadRunResult run)
        => run.Status != DadRunStatus.Idle &&
           (run.ModuleId == DadModuleId.Duty ||
            run.CurrentExecutorStatus.ModuleId == DadModuleId.Duty ||
            run.StepResults.Any(static step => step.ModuleId == DadModuleId.Duty));

    private static DadModuleExecutionStatusDto ResolveLocalDutyExecutorStatus(DadRunResult run)
    {
        if (run.CurrentExecutorStatus.ModuleId == DadModuleId.Duty)
            return run.CurrentExecutorStatus;

        return run.StepResults
            .Where(static step => step.ModuleId == DadModuleId.Duty)
            .OrderByDescending(static step => step.ReportedAtUtc)
            .Select(static step => step.ExecutorStatus)
            .FirstOrDefault()
            ?? run.CurrentExecutorStatus;
    }

    private static DadModuleExecutionStatusDto ResolveDutySupportExecutorStatus(DadRunResult run)
    {
        if (run.CurrentExecutorStatus.ModuleId is DadModuleId.DutySupport or DadModuleId.Trust)
            return run.CurrentExecutorStatus;

        return run.StepResults
            .Where(static step => step.ModuleId is DadModuleId.DutySupport or DadModuleId.Trust)
            .OrderByDescending(static step => step.ReportedAtUtc)
            .Select(static step => step.ExecutorStatus)
            .FirstOrDefault()
            ?? run.CurrentExecutorStatus;
    }

    private static string ResolveDutySupportSummary(DadRunResult run, DadModuleExecutionStatusDto status)
        => string.IsNullOrWhiteSpace(status.Summary)
            ? FormatText(string.IsNullOrWhiteSpace(run.ActiveTaskStatus) ? run.Summary : run.ActiveTaskStatus, "(none)")
            : status.Summary;

    private static string DetectDutySupportPath(string summary)
    {
        if (ContainsAny(summary, "Force Commands mode", "ADS"))
            return "ADS force commands";

        if (ContainsAny(summary, "Use FrenRider mode", "FrenRider"))
            return "FrenRider (after-entry /fr on)";

        if (ContainsAny(summary, "Do Nothing mode", "user owns combat", "user-owned"))
            return "User-owned";

        return "Path pending.";
    }

    private static string ResolveNpcDutyLabel(DadRunResult run)
        => ResolveNpcDutyLabel(run, run.CurrentExecutorStatus);

    private static string ResolveNpcDutyLabel(DadRunResult run, DadModuleExecutionStatusDto status)
    {
        var moduleId = status.ModuleId != DadModuleId.None
            ? status.ModuleId
            : run.ModuleId;
        if (moduleId == DadModuleId.Trust ||
            run.StepResults.Any(static step => step.ModuleId == DadModuleId.Trust))
        {
            return "Trust";
        }

        return "Duty Support";
    }

    private static string BuildDutySupportQueueEntryText(DadModuleExecutionStatusDto status, string summary)
    {
        if (status.Status == DadRunStatus.Failed || !string.IsNullOrWhiteSpace(status.FailureReason))
            return $"Blocked: {FormatText(status.FailureReason, FormatText(status.BlockedReason, summary))}";

        return status.Phase switch
        {
            DadRunPhase.QueuePreparing or DadRunPhase.QueueStarting or DadRunPhase.WaitingForQueuePop => $"Queueing: {summary}",
            DadRunPhase.InDutyOrTask => "Queue complete. Duty entry confirmed.",
            DadRunPhase.PostRunStabilizing or DadRunPhase.Finalizing => "Queue complete. Duty entry and exit confirmed.",
            _ => "No live queue state.",
        };
    }

    private static string BuildLocalDutyQueueEntryText(DadModuleExecutionStatusDto status, string summary)
    {
        if (status.Status == DadRunStatus.Failed || !string.IsNullOrWhiteSpace(status.FailureReason))
            return $"Blocked: {FormatText(status.FailureReason, FormatText(status.BlockedReason, summary))}";

        return status.Phase switch
        {
            DadRunPhase.QueuePreparing or DadRunPhase.QueueStarting or DadRunPhase.WaitingForQueuePop => $"Queueing: {summary}",
            DadRunPhase.InDutyOrTask => "Regular Duty Finder queue complete. Duty entry confirmed.",
            DadRunPhase.PostRunStabilizing or DadRunPhase.Finalizing => "Regular Duty Finder entry and exit confirmed.",
            _ => "No live queue state.",
        };
    }

    private static string BuildLocalDutyObservationText(DadModuleExecutionStatusDto status, string summary)
        => status.Phase switch
        {
            DadRunPhase.InDutyOrTask => summary,
            DadRunPhase.PostRunStabilizing or DadRunPhase.Finalizing => "Duty observation complete.",
            DadRunPhase.QueuePreparing or DadRunPhase.QueueStarting or DadRunPhase.WaitingForQueuePop => "Pending duty entry.",
            _ => "Not started.",
        };

    private static string BuildDutySupportEntryAutomationText(DadModuleExecutionStatusDto status, string summary)
    {
        var entryAutomation = ExtractSentence(summary,
            "sent no Duty Support entry command",
            "sent no Trust entry command",
            "sent /bmrai on after Duty Support entry",
            "sent /gmai on after Duty Support entry",
            "sent /vbmai on after Duty Support entry",
            "sent /fr on after duty entry",
            "could not send /fr on after duty entry",
            "failed to send /fr on after duty entry",
            "sent no FrenRider, ADS, or rotation command after duty entry",
            "sent no FrenRider, ADS, or rotation command after Trust entry",
            "attempted rotation bootstrap");
        if (!string.IsNullOrWhiteSpace(entryAutomation))
            return entryAutomation;

        return status.Phase switch
        {
            DadRunPhase.QueuePreparing or DadRunPhase.QueueStarting or DadRunPhase.WaitingForQueuePop => "Pending duty entry.",
            DadRunPhase.InDutyOrTask or DadRunPhase.PostRunStabilizing or DadRunPhase.Finalizing => "Duty entered.",
            _ => "Not started.",
        };
    }

    private static string BuildDutySupportLeaveText(DadRunResult run, DadModuleExecutionStatusDto status, string summary)
    {
        if (ContainsAny(summary,
                "leave blocked",
                "leave requested",
                "waiting for FrenRider or user to leave",
                "waiting for user-owned duty exit",
                "waiting for duty exit"))
        {
            return summary;
        }

        return status.Phase switch
        {
            DadRunPhase.InDutyOrTask => "Waiting for DutyCompleted or duty exit.",
            DadRunPhase.PostRunStabilizing => "Duty exit confirmed.",
            DadRunPhase.Finalizing when run.Status == DadRunStatus.Completed => "Duty exit confirmed.",
            DadRunPhase.Finalizing when run.Status == DadRunStatus.Cancelled => "Cancelled before final duty exit confirmation.",
            _ => "Not started.",
        };
    }

    private static string BuildDutySupportStabilizeText(DadRunResult run, DadModuleExecutionStatusDto status, string summary)
        => status.Phase == DadRunPhase.PostRunStabilizing
            ? summary
            : run.Status switch
            {
                DadRunStatus.Completed => "Done. Duty exit and post-run stabilization completed.",
                DadRunStatus.Cancelled => "Cancelled.",
                DadRunStatus.Failed or DadRunStatus.PartialFailure or DadRunStatus.TimedOut => run.Summary,
                _ => "Not started.",
            };

    private static string ExtractSentence(string value, params string[] markers)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var sentences = value.Split('.', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return sentences.FirstOrDefault(sentence => markers.Any(marker => sentence.Contains(marker, StringComparison.OrdinalIgnoreCase)))
               ?? string.Empty;
    }

    private static bool ContainsAny(string value, params string[] markers)
        => markers.Any(marker => value.Contains(marker, StringComparison.OrdinalIgnoreCase));

    private DadAcquiredCharacter? ResolveParticipantCharacter(DadCharacterPool characterPool, DadParticipantSnapshot participant)
    {
        if (!string.IsNullOrWhiteSpace(participant.Character.CharacterKey) || participant.Character.ContentId != 0)
            return participant.Character;

        var activeCharacterKey = participant.ActiveCharacterKey.ToString();
        return characterPool.Characters.FirstOrDefault(character =>
            (!string.IsNullOrWhiteSpace(activeCharacterKey) &&
             string.Equals(character.CharacterKey, activeCharacterKey, StringComparison.OrdinalIgnoreCase))
            || (participant.Character.ContentId != 0 && character.ContentId == participant.Character.ContentId));
    }

    private static bool IsParticipantStale(DadParticipantSnapshot participant)
        => DateTime.UtcNow - participant.LastHeartbeatUtc > TimeSpan.FromSeconds(30);

    private string FormatParticipantFreshness(DadParticipantSnapshot participant, DadAcquiredCharacter? character)
    {
        if (character != null && (!string.IsNullOrWhiteSpace(character.CharacterKey) || character.ContentId != 0))
            return FormatFreshness(character);

        var age = DateTime.UtcNow - participant.LastHeartbeatUtc;
        if (age <= TimeSpan.FromSeconds(10))
            return "live";
        if (age <= TimeSpan.FromSeconds(30))
            return "recent";

        return "stale";
    }

    private string FormatParticipantStatus(DadParticipantSnapshot participant)
    {
        var parts = new List<string> { participant.State.ToString() };
        if (!string.IsNullOrWhiteSpace(participant.StatusText))
            parts.Add(participant.StatusText);
        if (participant.AvailableCharacterKeys.Count > 0)
            parts.Add($"avail {plugin.KrangleService.FormatCharacterKeys(participant.AvailableCharacterKeys)}");
        if (!participant.IsLocalClient && !participant.WorkerSessionId.IsEmpty)
            parts.Add("Dad Coordinator hub");
        return string.Join(" | ", parts);
    }

    private static bool HasHardBlocker(IReadOnlyList<DadModuleBlockerDto> blockers)
        => blockers.Any(blocker => blocker.Severity is DadModuleBlockerSeverity.Blocked or DadModuleBlockerSeverity.Failed);

    private void DrawSectionHeader(string title, string subtitle)
        => DadUi.Section(title, plugin.Configuration.DebugUiEnabled ? subtitle : null);

    private static void DrawPlaceholderNotice(string text)
    {
        var placeholderText = text.StartsWith("Placeholder:", StringComparison.OrdinalIgnoreCase)
            ? text
            : $"Placeholder: {text}";
        UiGui.TextDisabled(placeholderText);
    }

    private static void DrawMutedNotice(string text)
        => UiGui.TextDisabled(text);

    private void DrawPlannerRunFamilySelector(DadPresetPlannerOptions plannerOptions)
    {
        var currentLabel = plugin.PresetProviderService.GetPlannerRunFamilyLabel(plannerOptions.RunFamily);
        ImGui.SetNextItemWidth(MathF.Min(220f, ImGui.GetContentRegionAvail().X));
        if (!UiGui.BeginCombo("Run family", currentLabel))
            return;

        foreach (var family in plugin.PresetProviderService.GetPlannerRunFamilies())
        {
            var selected = plannerOptions.RunFamily == family;
            if (UiGui.Selectable(plugin.PresetProviderService.GetPlannerRunFamilyLabel(family), selected))
                SelectPlannerFamily(plannerOptions, family);
            if (selected)
                ImGui.SetItemDefaultFocus();
        }

        UiGui.EndCombo();
    }

    private void DrawPlannerSubmodeSelector(DadPresetPlannerOptions plannerOptions, DadActivityPreset plannerPreview)
    {
        var submodes = plugin.PresetProviderService.GetPlannerSubmodes(plannerOptions.RunFamily);
        var currentLabel = plannerPreview.LaneDefinition.DisplayName;
        ImGui.SetNextItemWidth(MathF.Min(260f, ImGui.GetContentRegionAvail().X));
        if (UiGui.BeginCombo("Submode", currentLabel))
        {
            foreach (var lane in submodes)
            {
                var selected = IsSelectedPlannerLane(plannerOptions.ActivityMode, lane.ActivityMode);
                if (UiGui.Selectable(lane.DisplayName, selected))
                    SelectPlannerLane(plannerOptions, lane);
                if (selected)
                    ImGui.SetItemDefaultFocus();
            }

            UiGui.EndCombo();
        }

        if (plannerOptions.ActivityMode == DadPlannerActivityMode.Msq)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.62f, 0.28f, 1f));
            UiGui.TextWrapped(DadLegacyActivityRules.MsqUnsupportedBlocker);
            ImGui.PopStyleColor();
        }
    }

    private void DrawPlannerStopPolicyControls(
        DadPresetPlannerOptions plannerOptions,
        DadActivityPreset plannerPreview,
        DadPlannerRunRequestPreview requestPreview)
    {
        var stopPolicy = plannerOptions.StopPolicy ??= new DadRunStopPolicy();
        stopPolicy.Normalize();

        var modeLabel = plugin.PresetProviderService.GetPlannerStopModeLabel(stopPolicy.Mode);
        ImGui.SetNextItemWidth(MathF.Min(260f, ImGui.GetContentRegionAvail().X));
        if (UiGui.BeginCombo("Stop condition", modeLabel))
        {
            foreach (var mode in new[] { DadPlannerStopMode.AfterRuns, DadPlannerStopMode.TargetLevel, DadPlannerStopMode.ItemTarget, DadPlannerStopMode.RestedXpDepleted })
            {
                var selected = stopPolicy.Mode == mode;
                if (UiGui.Selectable(plugin.PresetProviderService.GetPlannerStopModeLabel(mode), selected))
                {
                    stopPolicy.Mode = mode;
                    stopPolicy.Normalize();
                    plugin.SavePlannerOptions();
                }

                if (selected)
                    ImGui.SetItemDefaultFocus();
            }

            UiGui.EndCombo();
        }

        if (stopPolicy.Mode == DadPlannerStopMode.TargetLevel)
        {
            var targetLevel = stopPolicy.TargetLevel;
            if (UiGui.InputInt("Target level", ref targetLevel))
            {
                var committedSignature = BuildPlannerStopPolicySignature(stopPolicy);
                stopPolicy.TargetLevel = Math.Clamp(targetLevel, 1, 999);
                plugin.QueueDebouncedPlannerOptionsSave(
                    "stop-policy",
                    committedSignature,
                    () => BuildPlannerStopPolicySignature(stopPolicy));
            }
            if (ImGui.IsItemHovered())
            {
                UiGui.SetTooltip(
                    "The bottom target applies only to the first selected primary character when that row is blank. That row overrides it when set; other nonblank row targets are additive, and all must be proven. Any reads the loaded character's live current job/level; a specific job reads that job's ledger.");
            }

            var safetyCap = stopPolicy.SafetyCap;
            if (UiGui.InputInt("Safety cap", ref safetyCap))
            {
                var committedSignature = BuildPlannerStopPolicySignature(stopPolicy);
                stopPolicy.SafetyCap = Math.Clamp(safetyCap, 1, 200);
                plugin.QueueDebouncedPlannerOptionsSave(
                    "stop-policy",
                    committedSignature,
                    () => BuildPlannerStopPolicySignature(stopPolicy));
            }
        }
        else if (stopPolicy.Mode == DadPlannerStopMode.ItemTarget)
        {
            // Feature batch A: stop when an inventory item reaches a target count.
            var itemId = (int)stopPolicy.StopItemId;
            if (UiGui.InputInt("Target item id", ref itemId))
            {
                var committedSignature = BuildPlannerStopPolicySignature(stopPolicy);
                stopPolicy.StopItemId = (uint)Math.Max(0, itemId);
                plugin.QueueDebouncedPlannerOptionsSave(
                    "stop-policy",
                    committedSignature,
                    () => BuildPlannerStopPolicySignature(stopPolicy));
            }

            var targetCount = stopPolicy.StopItemTargetCount;
            if (UiGui.InputInt("Target count", ref targetCount))
            {
                var committedSignature = BuildPlannerStopPolicySignature(stopPolicy);
                stopPolicy.StopItemTargetCount = Math.Clamp(targetCount, 1, 99999);
                plugin.QueueDebouncedPlannerOptionsSave(
                    "stop-policy",
                    committedSignature,
                    () => BuildPlannerStopPolicySignature(stopPolicy));
            }

            var itemSafetyCap = stopPolicy.SafetyCap;
            if (UiGui.InputInt("Safety cap", ref itemSafetyCap))
            {
                var committedSignature = BuildPlannerStopPolicySignature(stopPolicy);
                stopPolicy.SafetyCap = Math.Clamp(itemSafetyCap, 1, 200);
                plugin.QueueDebouncedPlannerOptionsSave(
                    "stop-policy",
                    committedSignature,
                    () => BuildPlannerStopPolicySignature(stopPolicy));
            }

            UiGui.TextDisabled("Stops when your inventory count of the item id reaches the target (safety cap still bounds runs).");
        }
        else if (stopPolicy.Mode == DadPlannerStopMode.RestedXpDepleted)
        {
            var restedSafetyCap = stopPolicy.SafetyCap;
            if (UiGui.InputInt("Safety cap", ref restedSafetyCap))
            {
                var committedSignature = BuildPlannerStopPolicySignature(stopPolicy);
                stopPolicy.SafetyCap = Math.Clamp(restedSafetyCap, 1, 200);
                plugin.QueueDebouncedPlannerOptionsSave(
                    "stop-policy",
                    committedSignature,
                    () => BuildPlannerStopPolicySignature(stopPolicy));
            }

            UiGui.TextDisabled("Stops when the local HUD rested-XP value reads zero; safety cap still bounds runs.");
        }
        else
        {
            var afterRuns = stopPolicy.AfterRuns;
            if (UiGui.InputInt("Run count", ref afterRuns))
            {
                var committedSignature = BuildPlannerStopPolicySignature(stopPolicy);
                stopPolicy.AfterRuns = Math.Clamp(afterRuns, 1, 200);
                plugin.QueueDebouncedPlannerOptionsSave(
                    "stop-policy",
                    committedSignature,
                    () => BuildPlannerStopPolicySignature(stopPolicy));
            }
        }

    }

    private void DrawPlannerCompletionActionsControls(
        DadPresetPlannerOptions plannerOptions,
        DadPlannerRunRequestPreview requestPreview)
    {
        var hasOverride = plannerOptions.CompletionActions != null;
        if (UiGui.Checkbox("Override completion defaults for this preset", ref hasOverride))
        {
            plannerOptions.CompletionActions = hasOverride
                ? DadCompletionActionSnapshots.Resolve(null, plugin.Configuration.CompletionActions)
                : null;
            draftPlannerCompletionCommands = plannerOptions.CompletionActions == null
                ? string.Empty
                : string.Join("\n", plannerOptions.CompletionActions.Commands);
            plannerCompletionDraftOwner = BuildPlannerCompletionDraftOwner(plannerOptions);
            plugin.SavePlannerOptions();
        }

        var actions = plannerOptions.CompletionActions;
        if (actions == null)
        {
            UiGui.TextDisabled("This preset uses the global defaults from Settings > Completion & Safety.");
            return;
        }

        var playSound = actions.PlaySound;
        if (UiGui.Checkbox("Play sound on preset completion", ref playSound))
        {
            actions.PlaySound = playSound;
            plugin.SavePlannerOptions();
        }

        if (actions.PlaySound)
        {
            var soundId = actions.SoundEffectId;
            if (UiGui.InputInt("Preset sound effect (1-16)", ref soundId))
            {
                actions.SoundEffectId = Math.Clamp(soundId, 1, 16);
                plugin.SavePlannerOptions();
            }
        }

        var runCommands = actions.RunCommands;
        if (UiGui.Checkbox("Run preset commands on completion", ref runCommands))
        {
            actions.RunCommands = runCommands;
            plugin.SavePlannerOptions();
        }

        if (actions.RunCommands)
        {
            var draftOwner = BuildPlannerCompletionDraftOwner(plannerOptions);
            if (!string.Equals(plannerCompletionDraftOwner, draftOwner, StringComparison.Ordinal))
            {
                draftPlannerCompletionCommands = string.Join("\n", actions.Commands ?? []);
                plannerCompletionDraftOwner = draftOwner;
            }

            if (UiGui.InputTextMultiline("Preset commands (one per line)", ref draftPlannerCompletionCommands, 2048, new Vector2(-1f, 90f)))
            {
                if (DadCompletionCommandRules.TryNormalizeCustomCommands(
                        draftPlannerCompletionCommands.Split('\n'),
                        out var normalizedCommands,
                        out plannerCompletionCommandValidation))
                {
                    var committedSignature = BuildPlannerCompletionActionSignature(actions);
                    actions.Commands = normalizedCommands;
                    plugin.QueueDebouncedPlannerOptionsSave(
                        "planner-completion-commands",
                        committedSignature,
                        () => BuildPlannerCompletionActionSignature(plannerOptions.CompletionActions));
                }
            }
            if (!string.IsNullOrWhiteSpace(plannerCompletionCommandValidation))
                UiGui.TextColored(new Vector4(1f, .35f, .35f, 1f), plannerCompletionCommandValidation);
        }

        UiGui.TextUnformatted("Post-run utilities");
        var utilities = actions.Utilities ??= new DadPostRunUtilities();

        var openGearCoffers = utilities.OpenGearCoffers;
        if (UiGui.Checkbox("Open preset gear coffers", ref openGearCoffers))
        {
            utilities.OpenGearCoffers = openGearCoffers;
            plugin.SavePlannerOptions();
        }

        var registerTripleTriad = utilities.RegisterTripleTriadCards;
        if (UiGui.Checkbox("Register preset Triple Triad cards", ref registerTripleTriad))
        {
            utilities.RegisterTripleTriadCards = registerTripleTriad;
            plugin.SavePlannerOptions();
        }

        var sellTripleTriad = utilities.SellTripleTriadCards;
        if (UiGui.Checkbox("Sell preset Triple Triad cards", ref sellTripleTriad))
        {
            utilities.SellTripleTriadCards = sellTripleTriad;
            plugin.SavePlannerOptions();
        }

        var gcHandIn = utilities.GrandCompanyHandInViaAutoRetainer;
        if (UiGui.Checkbox("Preset Grand Company hand-in via AutoRetainer", ref gcHandIn))
        {
            utilities.GrandCompanyHandInViaAutoRetainer = gcHandIn;
            plugin.SavePlannerOptions();
        }

        if (utilities.GrandCompanyHandInViaAutoRetainer)
        {
            var gcCommand = utilities.GrandCompanyHandInCommand;
            if (UiGui.InputText("Preset AutoRetainer GC command", ref gcCommand, 128))
            {
                if (DadCompletionCommandRules.TryNormalizeGrandCompanyHandInCommand(
                        gcCommand,
                        out var normalizedCommand,
                        out plannerCompletionCommandValidation))
                {
                    utilities.GrandCompanyHandInCommand = normalizedCommand;
                    plugin.SavePlannerOptions();
                }
            }
            UiGui.TextDisabled("Only the exact /ays command root is accepted for this native command.");
            if (!string.IsNullOrWhiteSpace(plannerCompletionCommandValidation))
                UiGui.TextColored(new Vector4(1f, .35f, .35f, 1f), plannerCompletionCommandValidation);
        }

        if (actions.KillMode != DadCompletionKillMode.None)
        {
            DrawStatusRow("Legacy preset completion value", $"{actions.KillMode} was loaded for compatibility and is a permanent no-op.");
            if (UiGui.Button("Clear disabled preset completion value"))
            {
                actions.KillMode = DadCompletionKillMode.None;
                plugin.SavePlannerOptions();
            }
        }

    }

    private static string BuildPlannerCompletionDraftOwner(DadPresetPlannerOptions plannerOptions)
        => $"{plannerOptions.SelectedPlannerGroupId}|{plannerOptions.ActivityMode}|{plannerOptions.CompletionActions != null}";

    private static string BuildPlannerCompletionActionSignature(DadCompletionActions? actions)
    {
        if (actions == null)
            return "global-defaults";

        var utilities = actions.Utilities ?? new DadPostRunUtilities();
        return string.Join("|", new[]
        {
            actions.PlaySound.ToString(),
            actions.SoundEffectId.ToString(UiText.Current.Culture),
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

    private static string BuildCompletionActionsSummary(DadCompletionActions actions)
    {
        var enabled = new List<string>();
        if (actions.PlaySound)
            enabled.Add($"sound se.{Math.Clamp(actions.SoundEffectId, 1, 16)}");
        var commandCount = actions.Commands?.Count ?? 0;
        if (actions.RunCommands && commandCount > 0)
            enabled.Add($"{commandCount} command(s)");
        if (actions.Utilities?.OpenGearCoffers == true)
            enabled.Add("open coffers");
        if (actions.Utilities?.RegisterTripleTriadCards == true)
            enabled.Add("register cards");
        if (actions.Utilities?.SellTripleTriadCards == true)
            enabled.Add("sell cards");
        if (actions.Utilities?.GrandCompanyHandInViaAutoRetainer == true)
            enabled.Add("GC hand-in");
        if (actions.KillMode != DadCompletionKillMode.None)
            enabled.Add($"legacy {actions.KillMode} value disabled (no-op)");

        return enabled.Count == 0 ? "No completion actions enabled." : string.Join(", ", enabled);
    }

    private void DrawPlannerLaneInputs(
        DadPresetPlannerOptions plannerOptions,
        DadPlannerLaneDefinition lane,
        DadPlannerDutyOption? selectedDuty,
        bool debugUi)
    {
        if (lane.ActivityMode is DadPlannerActivityMode.DutySupportLeveling or DadPlannerActivityMode.TrustLeveling)
        {
            DrawStatusRow("Auto selector", selectedDuty == null
                ? "No eligible duty found for the current local job/level."
                : selectedDuty.SelectionLabel);
            if (debugUi)
                DrawStatusRow("Runner count", "1 local runner");
            if (lane.ActivityMode == DadPlannerActivityMode.TrustLeveling)
            {
                var refreshTrustLevels = plannerOptions.RefreshTrustNpcLevels;
                if (UiGui.Checkbox("Refresh Trust NPC levels before queue", ref refreshTrustLevels))
                {
                    plannerOptions.RefreshTrustNpcLevels = refreshTrustLevels;
                    plugin.SavePlannerOptions();
                }
            }

            if (debugUi)
                DrawStatusRow("Request shape", "Solo local auto-level lane. Dad selects the highest eligible NPC duty at preview/start time.");
        }

        if (lane.ActivityMode is DadPlannerActivityMode.Squadron or DadPlannerActivityMode.VariantVvd)
        {
            DrawStatusRow("Executor", "Guarded deferred until in-game callback validation is complete.");
            if (lane.ActivityMode == DadPlannerActivityMode.VariantVvd)
            {
                var partySize = Math.Clamp(plannerOptions.DutyExpectedPartySize <= 0
                    ? selectedDuty?.QueueSize ?? lane.ExpectedPartySize
                    : plannerOptions.DutyExpectedPartySize, 1, 4);
                if (UiGui.InputInt("Expected party size", ref partySize))
                {
                    var committedSignature = plannerOptions.DutyExpectedPartySize.ToString(CultureInfo.InvariantCulture);
                    plannerOptions.DutyExpectedPartySize = Math.Clamp(partySize, 1, 4);
                    plugin.QueueDebouncedPlannerOptionsSave(
                        "variant-party-size",
                        committedSignature,
                        () => plannerOptions.DutyExpectedPartySize.ToString(CultureInfo.InvariantCulture));
                }
            }
        }

        if (lane.RequiresRouletteSelector)
        {
            var resolution = plugin.PresetProviderService.GetPlannerSelectedRoulette(plannerOptions);
            var selectedRoulette = resolution.Option;
            var rouletteLabel = selectedRoulette == null
                ? "Select roulette..."
                : selectedRoulette.IsAvailable
                    ? $"{selectedRoulette.DisplayName} #{selectedRoulette.RouletteId}"
                    : $"Unavailable: {selectedRoulette.DisplayName} #{selectedRoulette.RouletteId}";

            UiGui.TextUnformatted("Daily Roulette selector");
            if (debugUi)
                DrawStatusRow("Selector source", "Lumina ContentRoulette rows: Duty Finder, non-PvP, exactly one four-member party.");

            ImGui.SetNextItemWidth(-1f);
            if (UiGui.BeginCombo("Roulette", rouletteLabel))
            {
                foreach (var option in plugin.PresetProviderService.GetPlannerRouletteOptions())
                {
                    var isSelected = selectedRoulette?.IsAvailable == true &&
                        selectedRoulette.RouletteId == option.RouletteId;
                    if (UiGui.Selectable($"{option.DisplayName} #{option.RouletteId}##dad-roulette-{option.RouletteId}", isSelected))
                        ApplyPlannerRouletteSelection(plannerOptions, lane, option);
                    if (isSelected)
                        ImGui.SetItemDefaultFocus();
                }

                UiGui.EndCombo();
            }

            if (selectedRoulette != null)
            {
                if (debugUi)
                {
                    DrawStatusRow("Selected roulette", $"{selectedRoulette.DisplayName} #{selectedRoulette.RouletteId}");
                    DrawStatusRow("Roulette selector state", selectedRoulette.IsAvailable
                        ? "Available | synced | fixed four-Dad party"
                        : selectedRoulette.UnavailableReason);
                }
            }

            if (debugUi)
            {
                DrawStatusRow("Expected party size", DadDailyRoulettePlannerRules.RequiredPartySize.ToString(UiText.Current.Culture));
                DrawStatusRow("Queue mode", "Synced only; unrestricted party is forced off for registration and restored afterward.");
            }
        }

        if (lane.RequiresDutySelector)
        {
            var dutyCompatible = selectedDuty == null || IsPlannerDutyCompatible(selectedDuty, lane);
            var dutyLabel = selectedDuty == null
                ? "Select typed duty..."
                : dutyCompatible
                    ? selectedDuty.SelectionLabel
                    : $"Incompatible: {selectedDuty.SelectionLabel}";

            UiGui.TextUnformatted("Typed duty selector");
            UiGui.TextWrapped("Use the Duty Finder family for guildhests, trials, raids and alliance raids. This selector supports regular Duty Finder content; content that requires Raid Finder or another entry route is unavailable here. Duty Support and Trust list only compatible NPC duties.");
            if (debugUi)
            {
                DrawStatusRow("Selector source", lane.ActivityMode switch
                {
                    DadPlannerActivityMode.DutySupport => "Lumina ContentFinderCondition duties with Duty Support data only.",
                    DadPlannerActivityMode.Trust => "Lumina ContentFinderCondition duties with native Trust data only.",
                    _ => "Lumina ContentFinderCondition duty list.",
                });
            }

            var dutyPopupWidth = ResolvePlannerDutyPopupWidth();
            var dutyPopupHeight = MathF.Max(260f, ImGui.GetMainViewport().WorkSize.Y * 0.70f);
            ImGui.SetNextItemWidth(-1f);
            ImGui.SetNextWindowSizeConstraints(
                new Vector2(dutyPopupWidth, 120f),
                new Vector2(dutyPopupWidth, dutyPopupHeight));
            if (UiGui.BeginCombo("Duty", dutyLabel))
            {
                var popupContentWidth = MathF.Max(1f, dutyPopupWidth - (ImGui.GetStyle().WindowPadding.X * 2f));
                var search = plannerDutySearch;
                ImGui.SetNextItemWidth(popupContentWidth);
                if (UiGui.InputText("Search", ref search, 128))
                    plannerDutySearch = search;

                ImGui.Separator();
                var dutyResultsVisible = ImGui.BeginChild(
                    $"dad-duty-results-{lane.ActivityMode}",
                    new Vector2(popupContentWidth, 220f),
                    true);
                if (dutyResultsVisible)
                {
                    var dutyOptions = GetCachedPlannerDutySearchResults(lane.ActivityMode);
                    if (dutyOptions.Count == 0)
                    {
                        UiGui.TextDisabled("No duties matched current search.");
                    }
                    else
                    {
                        var clipper = ImGui.ImGuiListClipper();
                        clipper.Begin(dutyOptions.Count);
                        if (ImGui.IsWindowAppearing())
                        {
                            var selectedIndex = dutyOptions.ToList().FindIndex(option => option.ContentFinderConditionId == selectedDuty?.ContentFinderConditionId);
                            if (selectedIndex >= 0) clipper.ForceDisplayRangeByIndices(selectedIndex, selectedIndex + 1);
                        }
                        while (clipper.Step())
                        for (var index = clipper.DisplayStart; index < clipper.DisplayEnd; index++)
                        {
                            var option = dutyOptions[index];
                            var isSelected = selectedDuty != null
                                && option.ContentFinderConditionId == selectedDuty.ContentFinderConditionId;
                            var selectableWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
                            if (UiGui.Selectable($"{option.SelectionLabel}##dad-duty-{option.ContentFinderConditionId}", isSelected, ImGuiSelectableFlags.None, new Vector2(selectableWidth, 0f)))
                                ApplyPlannerDutySelection(plannerOptions, lane, option);

                            if (ImGui.IsItemHovered())
                                UiGui.SetTooltip(BuildPlannerDutyOptionTooltip(option));

                            if (isSelected)
                                ImGui.SetItemDefaultFocus();
                        }
                        clipper.End();
                        clipper.Destroy();
                    }
                }
                ImGui.EndChild();

                UiGui.EndCombo();
            }

            if (selectedDuty != null)
            {
                if (debugUi || !dutyCompatible)
                {
                    DrawStatusRow("Selected duty", dutyCompatible
                        ? selectedDuty.SelectionLabel
                        : $"Incompatible with {lane.DisplayName}: {selectedDuty.SelectionLabel}");
                }
                if (debugUi)
                    DrawStatusRow("Duty metadata", selectedDuty.MetadataSummary);
                if (!dutyCompatible)
                {
                    DrawStatusRow("Duty selector state", BuildIncompatibleDutyText(selectedDuty, lane));
                    if (UiGui.SmallButton("Clear incompatible duty"))
                        ClearPlannerDutySelection(plannerOptions, lane);
                    ImGui.SameLine();
                    UiGui.TextDisabled("Reselect from the Duty combo above.");
                }
            }

            if (lane.ActivityMode is DadPlannerActivityMode.PremadeDuty or DadPlannerActivityMode.LocalDuty)
            {
                var dutyUnsynced = plannerOptions.DutyUnsynced;
                if (UiGui.Checkbox("Unsynced", ref dutyUnsynced))
                {
                    plannerOptions.DutyUnsynced = dutyUnsynced;
                    plugin.SavePlannerOptions();
                }
            }

            if (lane.ActivityMode == DadPlannerActivityMode.PremadeDuty)
            {
                var partySize = Math.Max(2, plannerOptions.DutyExpectedPartySize <= 0
                    ? selectedDuty?.QueueSize ?? lane.ExpectedPartySize
                    : plannerOptions.DutyExpectedPartySize);
                if (UiGui.InputInt("Expected party size", ref partySize))
                {
                    var committedSignature = plannerOptions.DutyExpectedPartySize.ToString(CultureInfo.InvariantCulture);
                    plannerOptions.DutyExpectedPartySize = Math.Clamp(partySize, 2, 48);
                    plugin.QueueDebouncedPlannerOptionsSave(
                        "duty-party-size",
                        committedSignature,
                        () => plannerOptions.DutyExpectedPartySize.ToString(CultureInfo.InvariantCulture));
                }

                if (debugUi)
                {
                    DrawStatusRow("Queue lane", plugin.PresetProviderService.GetQueueAuthorityLabel(plannerOptions.QueueAuthority));
                    DrawStatusRow("Authority owner", DadStatusText.FormatAuthorityMode(lane.DefaultAuthorityMode));
                    DrawStatusRow("Request shape", "Typed premade request. Queue authority stays explicit; typed party size can be overridden here.");
                }
            }
            else if (lane.ActivityMode is DadPlannerActivityMode.DutySupport or DadPlannerActivityMode.Trust)
            {
                if (debugUi)
                {
                    DrawStatusRow("Execution mode", lane.ActivityMode == DadPlannerActivityMode.DutySupport ? "DutySupportOnly" : "TrustOnly");
                    DrawStatusRow("Runner count", "1 local runner");
                    DrawStatusRow("Request shape", "Solo local lane. Preview forces one local runner and local queue authority.");
                }
            }
            else if (lane.ActivityMode == DadPlannerActivityMode.LocalDuty)
            {
                if (debugUi)
                {
                    DrawStatusRow("Execution mode", "Regular Duty Finder");
                    DrawStatusRow("Run count", "1");
                    DrawStatusRow("Frequency", DadRunRequestOptions.FrequencyPerArRun);
                    DrawStatusRow("Request shape", "Local duty contract. Preview stays one runner; synced/unsynced applies only to this local lane.");
                }
            }
            else if (lane.ActivityMode == DadPlannerActivityMode.CustomDuty)
            {
                if (debugUi)
                {
                    DrawStatusRow("Attempts", "1");
                    DrawStatusRow("Request shape", "Typed custom duty contract. Planner keeps this lane local-only for now.");
                }
            }

            if (UiGui.SmallButton("Clear duty selector"))
                ClearPlannerDutySelection(plannerOptions, lane);

            if (debugUi)
            {
                DrawStatusRow("Duty selector state", selectedDuty != null
                    ? dutyCompatible
                        ? BuildDutySelectorState(plannerOptions, lane, selectedDuty)
                        : BuildIncompatibleDutyText(selectedDuty, lane)
                    : $"{lane.DisplayName} blocks until a typed duty is selected.");
            }
        }

        if (lane.ActivityMode == DadPlannerActivityMode.Mogtome)
        {
            var preset = plannerOptions.MogtomePreset;
            if (UiGui.InputText("MOGTOME preset", ref preset, 128))
            {
                var committedSignature = plannerOptions.MogtomePreset;
                plannerOptions.MogtomePreset = preset;
                plugin.QueueDebouncedPlannerOptionsSave(
                    "mogtome-preset",
                    committedSignature,
                    () => plannerOptions.MogtomePreset);
            }

            var policies = plugin.PresetProviderService.GetMogtomeDutyPolicies().ToArray();
            var currentPolicyIndex = Array.IndexOf(policies, plannerOptions.MogtomeDutyPolicy);
            currentPolicyIndex = currentPolicyIndex < 0 ? 0 : currentPolicyIndex;
            var preview = plugin.PresetProviderService.GetMogtomeDutyPolicyLabel(policies[currentPolicyIndex]);
            if (UiGui.BeginCombo("MOGTOME duty policy", preview))
            {
                for (var index = 0; index < policies.Length; index++)
                {
                    var policy = policies[index];
                    var selected = index == currentPolicyIndex;
                    if (UiGui.Selectable(plugin.PresetProviderService.GetMogtomeDutyPolicyLabel(policy), selected))
                    {
                        plannerOptions.MogtomeDutyPolicy = policy;
                        plugin.SavePlannerOptions();
                    }

                    if (selected)
                        ImGui.SetItemDefaultFocus();
                }

                UiGui.EndCombo();
            }

            if (debugUi)
            {
                DrawStatusRow("Attempts", "1");
                DrawStatusRow("MOGTOME preview", "Dad owns request preview. Policy controls helper handoff shape only.");
            }
        }

        if (lane.ActivityMode == DadPlannerActivityMode.Blunderville)
        {
            if (debugUi)
            {
                DrawStatusRow("Attempts", "1");
                DrawStatusRow("Blunderville mode", "FixedEmoteRun");
                DrawStatusRow("Queue owner", plugin.PresetProviderService.GetQueueAuthorityLabel(lane.DefaultQueueAuthority));
                DrawStatusRow("Blunderville policy", "Dad enters, runs configured per-character emote, then fail/leaves per fixed contract.");
            }
        }

        if (lane.ActivityMode == DadPlannerActivityMode.Msq)
        {
            DrawStatusRow("MSQ Story", "Unsupported compatibility value; select another activity explicitly.");
        }

        if (lane.ActivityMode == DadPlannerActivityMode.Commendation)
        {
            if (debugUi)
            {
                DrawStatusRow("Attempts", "1");
                DrawStatusRow("Queue lane", plugin.PresetProviderService.GetQueueAuthorityLabel(lane.DefaultQueueAuthority));
                DrawStatusRow("Commendation policy", "Short duty loop contract. Preview keeps attempt count and queue lane explicit.");
            }
        }

        if (lane.ActivityMode == DadPlannerActivityMode.Astrope)
        {
            if (debugUi)
            {
                DrawStatusRow("Attempts", "1");
                DrawStatusRow("Valid local time window", new DadTimeWindow().Describe());
                DrawStatusRow("Queue lane", plugin.PresetProviderService.GetQueueAuthorityLabel(lane.DefaultQueueAuthority));
                DrawStatusRow("Astrope policy", "Timed farming window stays explicit in preview JSON even before live executor phase.");
            }
        }
    }

    private IReadOnlyList<DadPlannerDutyOption> GetCachedPlannerDutySearchResults(DadPlannerActivityMode activityMode)
    {
        if (cachedPlannerDutySearchMode == activityMode &&
            string.Equals(cachedPlannerDutySearchText, plannerDutySearch, StringComparison.Ordinal))
        {
            return cachedPlannerDutySearchResults;
        }

        cachedPlannerDutySearchMode = activityMode;
        cachedPlannerDutySearchText = plannerDutySearch;
        cachedPlannerDutySearchResults = plugin.PresetProviderService.SearchPlannerDutyOptions(activityMode, plannerDutySearch, int.MaxValue);
        return cachedPlannerDutySearchResults;
    }

    private static float ResolvePlannerDutyPopupWidth()
    {
        var availableWidth = ImGui.GetContentRegionAvail().X;
        var viewportWidth = ImGui.GetMainViewport().WorkSize.X;
        var maxWidth = MathF.Max(160f, viewportWidth - 64f);
        return Math.Clamp(availableWidth <= 0f ? 360f : availableWidth, 160f, maxWidth);
    }

    private static string BuildPlannerDutyOptionTooltip(DadPlannerDutyOption option)
        => string.IsNullOrWhiteSpace(option.MetadataSummary)
            ? option.SelectionLabel
            : $"{option.SelectionLabel}\n{option.MetadataSummary}";

    private void DrawPlannerValidation(DadActivityPreset plannerPreview, DadPlannerRunRequestPreview requestPreview)
    {
        UiGui.TextUnformatted("Validation");
        if (plannerPreview.Blockers.Count == 0)
        {
            UiGui.TextUnformatted("No planner roster blockers.");
        }
        else
        {
            foreach (var blocker in plannerPreview.Blockers)
                UiGui.BulletText(blocker);
        }

        if (requestPreview.ModuleBlockers.Count > 0)
        {
            ImGui.Separator();
            UiGui.TextUnformatted("Module blockers");
            foreach (var blocker in requestPreview.ModuleBlockers)
                UiGui.BulletText($"{blocker.ModuleId} / {blocker.Capability}: {blocker.Summary}");
        }

        if (plannerPreview.Notes.Count > 0)
        {
            ImGui.Separator();
            UiGui.TextUnformatted("Operator notes");
            foreach (var note in plannerPreview.Notes)
                UiGui.BulletText(note);
        }
    }

    private static void DrawPlannerFilterCounts(DadActivityPreset plannerPreview)
    {
        UiGui.TextUnformatted("Filter counts");
        DrawStatusRow("Candidates kept", $"{plannerPreview.FilterStats.CandidatesAfterFilters}/{Math.Max(1, plannerPreview.FilterStats.TotalCandidates)}");
        DrawStatusRow("Connected filter", plannerPreview.FilterStats.ExcludedByConnectedFilter.ToString(UiText.Current.Culture));
        DrawStatusRow("Stale filter", plannerPreview.FilterStats.ExcludedByStaleFilter.ToString(UiText.Current.Culture));
        DrawStatusRow("Datacenter filter", plannerPreview.FilterStats.ExcludedByDatacenterFilter.ToString(UiText.Current.Culture));
        DrawStatusRow("Account filter", plannerPreview.FilterStats.ExcludedByAccountFilter.ToString(UiText.Current.Culture));
        DrawStatusRow("Local-only isolation", plannerPreview.FilterStats.ExcludedByLocalOnlyIsolation.ToString(UiText.Current.Culture));
        DrawStatusRow("Peer readiness", plannerPreview.FilterStats.ExcludedByPeerEligibility.ToString(UiText.Current.Culture));
    }

    private void DrawPlannerRosterSlots(DadActivityPreset plannerPreview)
    {
        UiGui.TextUnformatted("Roster slots");
        using var tightRosterSlotRows = DadPresentation.Compact ? MaterialTable.PushTightRows() : default;
        if (!ImGui.BeginTable("dad-roster-slots", 8, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp))
            return;

        ImGui.TableSetupColumn("Slot");
        ImGui.TableSetupColumn("Requirement");
        ImGui.TableSetupColumn("Assignment");
        ImGui.TableSetupColumn("Assigned character");
        ImGui.TableSetupColumn("Source");
        ImGui.TableSetupColumn("Freshness");
        ImGui.TableSetupColumn("Ready");
        ImGui.TableSetupColumn("Blockers");
        UiGui.TableHeadersRow();

        foreach (var slot in plannerPreview.SelectedCharacters)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(slot.SlotId);
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(FormatRoleRequirement(slot.RequiredRole));
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(FormatText(slot.AssignmentSummary, "-"));
            ImGui.TableNextColumn();
            MaterialText.Text(FormatOperatorCharacterKey(slot.CharacterKey, "-"));
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(slot.SelectedSource.HasValue
                ? plugin.PresetProviderService.GetCharacterSourceLabel(slot.SelectedSource.Value)
                : "-");
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(FormatFreshness(slot.SelectedFreshness));
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(FormatReadiness(slot.SelectedReadiness));
            ImGui.TableNextColumn();
            UiGui.TextUnformatted(FormatOperatorText(FormatText(slot.BlockerSummary, slot.StatusText), "(none)"));
        }

        ImGui.EndTable();
    }

    private void DrawPlannerAvailableCharacters(DadActivityPreset plannerPreview)
    {
        UiGui.TextUnformatted("Available characters");
        if (plannerPreview.AvailableCharacters.Count == 0)
        {
            UiGui.TextUnformatted("No characters matched current planner filters.");
        }
        else if (ImGui.BeginTable("dad-available-characters", 7, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Character");
            ImGui.TableSetupColumn("Job/Lvl");
            ImGui.TableSetupColumn("Account");
            ImGui.TableSetupColumn("Source");
            ImGui.TableSetupColumn("Freshness");
            ImGui.TableSetupColumn("Ready");
            ImGui.TableSetupColumn("Blockers");
            UiGui.TableHeadersRow();

            foreach (var character in plannerPreview.AvailableCharacters)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                MaterialText.Text(FormatOperatorCharacterKey(character.CharacterKey, "-"));
                ImGui.TableNextColumn();
                DrawJobLevelCell(BuildJobLevelDisplay(
                    character.JobLevels,
                    character.CurrentJobId,
                    character.CurrentJobAbbrev,
                    character.CurrentLevel));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(FormatAccount(character));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(plugin.PresetProviderService.GetCharacterSourceLabel(character.Source));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(FormatFreshness(character));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(FormatReadiness(character.Readiness));
                ImGui.TableNextColumn();
                UiGui.TextUnformatted(FormatOperatorText(FormatBlockers(character.Blockers), "(none)"));
            }

            ImGui.EndTable();
        }
    }

    private void ApplyPlannerDutySelection(
        DadPresetPlannerOptions plannerOptions,
        DadPlannerLaneDefinition lane,
        DadPlannerDutyOption duty)
    {
        plannerOptions.RunFamily = lane.RunFamily;
        plannerOptions.ActivityMode = lane.ActivityMode;
        plannerOptions.TransportOwner = lane.DefaultTransportOwner;
        plannerOptions.QueueAuthority = lane.DefaultQueueAuthority;
        plannerOptions.DutyContentFinderConditionId = duty.ContentFinderConditionId;
        plannerOptions.DutyDisplayName = duty.DutyDisplayName;
        plannerOptions.DutyExpectedPartySize = Math.Max(1, duty.QueueSize);
        if (lane.ActivityMode is DadPlannerActivityMode.DutySupport or DadPlannerActivityMode.Trust)
            plannerOptions.DutyUnsynced = false;

        plugin.SavePlannerOptions();
        plugin.PrintStatus($"Selected Dad planner duty: {duty.DutyDisplayName} #{duty.ContentFinderConditionId} for {lane.DisplayName}.");
    }

    private void ApplyPlannerRouletteSelection(
        DadPresetPlannerOptions plannerOptions,
        DadPlannerLaneDefinition lane,
        DadPlannerRouletteOption roulette)
    {
        plannerOptions.RunFamily = lane.RunFamily;
        plannerOptions.ActivityMode = lane.ActivityMode;
        plannerOptions.TransportOwner = DadTransportOwner.LanParty;
        plannerOptions.QueueAuthority = DadQueueAuthority.Leader;
        plannerOptions.DutyUnsynced = false;
        plannerOptions.DutyExpectedPartySize = DadDailyRoulettePlannerRules.RequiredPartySize;
        plannerOptions.RouletteTarget = roulette.ToQueueTarget();
        plugin.SavePlannerOptions();
        plugin.PrintStatus($"Selected Daily Roulette: {roulette.DisplayName} #{roulette.RouletteId}.");
    }

    private void ClearPlannerDutySelection(DadPresetPlannerOptions plannerOptions, DadPlannerLaneDefinition lane)
    {
        plannerOptions.DutyContentFinderConditionId = 0;
        plannerOptions.DutyDisplayName = string.Empty;
        plannerOptions.DutyUnsynced = false;
        plannerOptions.DutyExpectedPartySize = lane.ExpectedPartySize;
        plannerDutySearch = string.Empty;
        plugin.SavePlannerOptions();
        plugin.PrintStatus("Cleared Dad planner duty selector.");
    }

    private void DrawPlannerDutyDebugFallback(
        DadPresetPlannerOptions plannerOptions,
        DadPlannerLaneDefinition lane,
        bool plannerLocked)
    {
        DrawSectionHeader("Raw Duty Fallback", "Developer fallback for malformed catalog/selector state. Prefer the typed duty combo.");
        if (!lane.RequiresDutySelector)
        {
            DrawMutedNotice("Selected lane does not use a duty selector.");
            return;
        }

        ImGui.BeginDisabled(plannerLocked);
        var dutyId = unchecked((int)Math.Min(plannerOptions.DutyContentFinderConditionId, int.MaxValue));
        if (UiGui.InputInt("Content finder condition id", ref dutyId))
        {
            var committedSignature = BuildPlannerRawDutyFallbackSignature(plannerOptions);
            plannerOptions.DutyContentFinderConditionId = (uint)Math.Clamp(dutyId, 0, int.MaxValue);
            plugin.QueueDebouncedPlannerOptionsSave(
                "raw-duty-fallback",
                committedSignature,
                () => BuildPlannerRawDutyFallbackSignature(plannerOptions));
        }

        var dutyName = plannerOptions.DutyDisplayName;
        if (UiGui.InputText("Duty display name", ref dutyName, 128))
        {
            var committedSignature = BuildPlannerRawDutyFallbackSignature(plannerOptions);
            plannerOptions.DutyDisplayName = dutyName;
            plugin.QueueDebouncedPlannerOptionsSave(
                "raw-duty-fallback",
                committedSignature,
                () => BuildPlannerRawDutyFallbackSignature(plannerOptions));
        }

        ImGui.EndDisabled();
    }

    private static string BuildDutySelectorState(
        DadPresetPlannerOptions plannerOptions,
        DadPlannerLaneDefinition lane,
        DadPlannerDutyOption duty)
    {
        if (lane.ActivityMode == DadPlannerActivityMode.PremadeDuty)
        {
            var expectedPartySize = Math.Max(2, plannerOptions.DutyExpectedPartySize <= 0
                ? duty.QueueSize
                : plannerOptions.DutyExpectedPartySize);
            return $"{duty.SelectionLabel} | {duty.MetadataSummary} | request party {expectedPartySize} | {(plannerOptions.DutyUnsynced ? "unsynced" : "synced")}";
        }

        if (lane.ActivityMode == DadPlannerActivityMode.LocalDuty)
            return $"{duty.SelectionLabel} | {duty.MetadataSummary} | local solo request | {(plannerOptions.DutyUnsynced ? "unsynced" : "synced")}";

        return $"{duty.SelectionLabel} | {duty.MetadataSummary} | local solo request";
    }

    private static bool IsPlannerDutyCompatible(DadPlannerDutyOption duty, DadPlannerLaneDefinition lane)
        => lane.ActivityMode switch
        {
            DadPlannerActivityMode.DutySupport => duty.SupportsDutySupport,
            DadPlannerActivityMode.Trust => duty.SupportsTrust,
            _ => duty.IsInDutyFinder,
        };

    private static string BuildIncompatibleDutyText(DadPlannerDutyOption duty, DadPlannerLaneDefinition lane)
        => lane.ActivityMode switch
        {
            DadPlannerActivityMode.DutySupport => $"{duty.DutyDisplayName} #{duty.ContentFinderConditionId} is not marked as Duty Support content. Clear it or reselect a Duty Support duty.",
            DadPlannerActivityMode.Trust => $"{duty.DutyDisplayName} #{duty.ContentFinderConditionId} is not marked as Trust content. Clear it or reselect a Trust duty.",
            _ => $"{duty.DutyDisplayName} #{duty.ContentFinderConditionId} is not valid for {lane.DisplayName}. Clear it or reselect a compatible duty.",
        };

    private DadPlannerLaneDefinition ResolveFamilyPreviewLane(DadPresetPlannerOptions plannerOptions, DadPlannerRunFamily family)
    {
        if (plannerOptions.RunFamily == family)
            return plugin.PresetProviderService.GetPlannerLaneDefinition(plannerOptions.ActivityMode);

        return plugin.PresetProviderService.GetPlannerLaneDefinition(plugin.PresetProviderService.GetDefaultPlannerSubmode(family));
    }

    private void SelectPlannerFamily(DadPresetPlannerOptions plannerOptions, DadPlannerRunFamily family)
    {
        plannerOptions.RunFamily = family;
        var submodes = plugin.PresetProviderService.GetPlannerSubmodes(family);
        var lane = submodes.Any(candidate => IsSelectedPlannerLane(plannerOptions.ActivityMode, candidate.ActivityMode))
            ? plugin.PresetProviderService.GetPlannerLaneDefinition(plannerOptions.ActivityMode)
            : submodes.FirstOrDefault() ?? plugin.PresetProviderService.GetPlannerLaneDefinition(DadPlannerActivityMode.DutySupport);
        SelectPlannerLane(plannerOptions, lane);
    }

    private void SelectPlannerLane(DadPresetPlannerOptions plannerOptions, DadPlannerLaneDefinition lane)
    {
        if (plannerOptions.ActivityMode != lane.ActivityMode)
            plannerDutySearch = string.Empty;
        plannerOptions.RunFamily = lane.RunFamily;
        plannerOptions.ActivityMode = lane.ActivityMode;
        plannerOptions.TransportOwner = lane.DefaultTransportOwner;
        plannerOptions.QueueAuthority = lane.DefaultQueueAuthority;
        if (plannerOptions.DutyContentFinderConditionId == 0 && plannerOptions.DutyExpectedPartySize <= 0)
            plannerOptions.DutyExpectedPartySize = Math.Clamp(lane.ExpectedPartySize, 1, 48);
        plugin.SavePlannerOptions();
    }

    private void LoadPlannerTestDuty(DadPresetPlannerOptions plannerOptions, DadPlannerActivityMode activityMode)
    {
        var lane = plugin.PresetProviderService.GetPlannerLaneDefinition(activityMode);
        plannerOptions.RunFamily = lane.RunFamily;
        plannerOptions.ActivityMode = lane.ActivityMode;
        plannerOptions.TransportOwner = lane.DefaultTransportOwner;
        plannerOptions.QueueAuthority = lane.DefaultQueueAuthority;

        var testDuty = plugin.PresetProviderService.GetPlannerDutyOption(4);
        if (testDuty != null)
        {
            ApplyPlannerDutySelection(plannerOptions, lane, testDuty);
        }
        else
        {
            plannerOptions.DutyContentFinderConditionId = 4;
            plannerOptions.DutyDisplayName = "Sastasha";
            plannerOptions.DutyExpectedPartySize = Math.Clamp(lane.ExpectedPartySize, 1, 48);
        }

        plannerOptions.DutyUnsynced = lane.ActivityMode == DadPlannerActivityMode.LocalDuty;
        plugin.SavePlannerOptions();
        plugin.PrintStatus($"Loaded Dad planner test duty: {plannerOptions.DutyDisplayName} #{plannerOptions.DutyContentFinderConditionId} for {lane.DisplayName}.");
    }

    private void LoadPlannerDutySupportTest(DadPresetPlannerOptions plannerOptions)
    {
        var lane = plugin.PresetProviderService.GetPlannerLaneDefinition(DadPlannerActivityMode.DutySupport);
        plannerOptions.RunFamily = lane.RunFamily;
        plannerOptions.ActivityMode = lane.ActivityMode;
        plannerOptions.OperatorMode = DadPlannerOperatorMode.RemotePartyPlan;
        plannerOptions.TransportOwner = lane.DefaultTransportOwner;
        plannerOptions.QueueAuthority = lane.DefaultQueueAuthority;

        var testDuty = plugin.PresetProviderService.GetPlannerDutyOption(4);
        if (testDuty != null)
            ApplyPlannerDutySelection(plannerOptions, lane, testDuty);
        else
        {
            plannerOptions.DutyContentFinderConditionId = 4;
            plannerOptions.DutyDisplayName = "Sastasha";
            plannerOptions.DutyExpectedPartySize = 1;
        }

        plannerOptions.DutyUnsynced = false;
        plugin.SavePlannerOptions();
        plugin.PrintStatus($"Loaded Dad Duty Support test: {plannerOptions.DutyDisplayName} #{plannerOptions.DutyContentFinderConditionId}.");
    }

    private static bool IsPlannerLocked(DadVisibleRunState runState)
        => Plugin.IsBusy(runState.LocalRun) || Plugin.IsBusy(runState.AuthorityRun) || Plugin.IsBusy(runState.VisibleRun);

    private static bool IsSelectedPlannerLane(DadPlannerActivityMode selectedMode, DadPlannerActivityMode laneMode)
        => NormalizePlannerLane(selectedMode) == NormalizePlannerLane(laneMode);

    private static DadPlannerActivityMode NormalizePlannerLane(DadPlannerActivityMode activityMode)
        => activityMode switch
        {
            DadPlannerActivityMode.DutyPremade => DadPlannerActivityMode.PremadeDuty,
            _ => activityMode,
        };

    private static Vector4 ParseHexColor(string hex, float alpha)
    {
        var value = hex.Trim().TrimStart('#');
        if (value.Length != 6 || !uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return new Vector4(0.5f, 0.5f, 0.5f, alpha);

        var r = ((rgb >> 16) & 0xFF) / 255f;
        var g = ((rgb >> 8) & 0xFF) / 255f;
        var b = (rgb & 0xFF) / 255f;
        return new Vector4(r, g, b, alpha);
    }

    private static void DrawStatusRow(string label, string value)
        => DrawStatusRow(label, value, 180f);

    private static void DrawCompactStatusRow(string label, string value)
        => DrawStatusRow(label, value, 92f);

    private static void DrawStatusRow(string label, string value, float preferredLabelWidth)
        => DadUi.KeyValue(label, value, preferredLabelWidth);

    private static void DrawStateBadge(string label, string value)
        => DadUi.Badge($"{label}: {value}", ResolveBadgeTone(value));

    private static DadUiTone ResolveBadgeTone(string value)
    {
        if (value.Contains("Blocked", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("Failed", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("Error", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("Rejected", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("TimedOut", StringComparison.OrdinalIgnoreCase))
        {
            return DadUiTone.Danger;
        }

        if (value.Contains("Ready", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("Enabled", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("Connected", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("Completed", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("Startable", StringComparison.OrdinalIgnoreCase))
        {
            return DadUiTone.Success;
        }

        if (value.Contains("Wait", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("Stale", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("Warning", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("Partial", StringComparison.OrdinalIgnoreCase))
        {
            return DadUiTone.Warning;
        }

        return value.Contains("Idle", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("None", StringComparison.OrdinalIgnoreCase)
            ? DadUiTone.Neutral
            : DadUiTone.Info;
    }

    private static Vector4 GetStartabilityColor(string startabilityLabel, int blockerCount)
    {
        if (blockerCount > 0 ||
            startabilityLabel.Contains("Blocked", StringComparison.OrdinalIgnoreCase) ||
            startabilityLabel.Contains("Failed", StringComparison.OrdinalIgnoreCase))
        {
            return new Vector4(1f, 0.45f, 0.35f, 1f);
        }

        if (startabilityLabel.Contains("Preview", StringComparison.OrdinalIgnoreCase))
            return new Vector4(0.45f, 0.75f, 1f, 1f);

        if (startabilityLabel.Contains("Start", StringComparison.OrdinalIgnoreCase) ||
            startabilityLabel.Contains("Ready", StringComparison.OrdinalIgnoreCase))
        {
            return new Vector4(0.35f, 0.95f, 0.45f, 1f);
        }

        return new Vector4(1f, 0.85f, 0.25f, 1f);
    }

    private static string BuildRuntimeBadge(string runtimeLabel)
        => runtimeLabel.StartsWith("Idle", StringComparison.OrdinalIgnoreCase)
            ? "Idle"
            : runtimeLabel;

    private static string BuildShortBlockerSummary(string firstBlocker, int blockerCount)
    {
        if (blockerCount <= 0)
            return "None";

        return blockerCount == 1
            ? firstBlocker
            : $"{blockerCount}: {firstBlocker}";
    }

    private static List<string> BuildPlannerBlockerList(DadPlannerRunRequestPreview requestPreview)
    {
        var blockers = new List<string>();
        if (!string.IsNullOrWhiteSpace(requestPreview.BlockedReason))
            blockers.Add(requestPreview.BlockedReason);

        blockers.AddRange(requestPreview.ContractPreview.Blockers
            .Where(static blocker => !string.IsNullOrWhiteSpace(blocker)));
        blockers.AddRange(requestPreview.PlannerPreview.Blockers
            .Where(static blocker => !string.IsNullOrWhiteSpace(blocker)));
        blockers.AddRange(requestPreview.ModuleBlockers
            .Select(static blocker => blocker.Summary)
            .Where(static blocker => !string.IsNullOrWhiteSpace(blocker)));

        return blockers
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string BuildActiveRunKeyStatus(DadRunResult run)
    {
        if (run.Status == DadRunStatus.Idle)
            return "No active Dad run. Planner can be edited.";

        if (!string.IsNullOrWhiteSpace(run.BlockedReason))
            return DadOperatorPhaseText.HasBlockingFailure(run)
                ? $"Blocked: {run.BlockedReason}"
                : $"Runtime note: {run.BlockedReason}";

        if (!string.IsNullOrWhiteSpace(run.FailureReason))
            return $"Failure: {run.FailureReason}";

        return FormatText(string.IsNullOrWhiteSpace(run.ActiveTaskStatus) ? run.Summary : run.ActiveTaskStatus, "(none)");
    }

    private static string FormatPlannerTaskConfig(object? taskConfig)
        => taskConfig == null
            ? string.Empty
            : DadIpcJson.Serialize(taskConfig);

    private bool CanStartLocalDemo(CharacterConfig profile, DadRunResult localRun)
        => plugin.Configuration.PluginEnabled &&
           profile.Enabled &&
           profile.AllowIpcStarts &&
           !Plugin.IsBusy(localRun);

    private static void DrawDemoButton(string label, bool enabled, Func<DadRunResult> startDemo)
    {
        ImGui.BeginDisabled(!enabled);
        if (UiGui.SmallButton(label))
            startDemo();
        ImGui.EndDisabled();
    }

    private static string FormatFreshness(DadAcquiredCharacter character)
    {
        if (character.Source == DadCharacterSource.XadbOnly)
            return FormatRelativeAge(character.XadbSnapshotUtc);

        return character.Freshness switch
        {
            DadSnapshotFreshness.Live => "live",
            DadSnapshotFreshness.Recent => "recent",
            DadSnapshotFreshness.Stale => "stale",
            _ => "unknown",
        };
    }

    private static string FormatReadiness(DadReadinessState readiness)
        => readiness switch
        {
            DadReadinessState.Ready => "yes",
            DadReadinessState.Deferred => "deferred",
            DadReadinessState.Blocked => "blocked",
            DadReadinessState.Unavailable => "no",
            DadReadinessState.Stale => "stale",
            _ => "unknown",
        };

    private static string FormatFreshness(DadSnapshotFreshness freshness)
        => freshness switch
        {
            DadSnapshotFreshness.Live => "live",
            DadSnapshotFreshness.Recent => "recent",
            DadSnapshotFreshness.Stale => "stale",
            _ => "-",
        };

    private void DrawJobLevelCell(JobLevelDisplay display)
    {
        UiGui.TextUnformatted(display.Summary);
        if (!string.IsNullOrWhiteSpace(display.Tooltip) &&
            !string.Equals(display.Tooltip, "-", StringComparison.Ordinal) &&
            ImGui.IsItemHovered())
        {
            UiGui.SetTooltip(display.Tooltip);
        }
    }

    private JobLevelDisplay BuildJobLevelDisplay(
        IReadOnlyDictionary<uint, int> jobLevels,
        uint? currentJobId,
        string currentJobAbbrev,
        int? currentLevel)
    {
        var entries = BuildJobLevelEntries(jobLevels, currentJobId, currentJobAbbrev, currentLevel);
        var labels = entries
            .Select(FormatJobLevelEntry)
            .Where(static label => !string.IsNullOrWhiteSpace(label))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (labels.Count == 0)
            return new JobLevelDisplay("-", string.Empty);

        var visibleCount = Math.Min(3, labels.Count);
        var summary = string.Join(", ", labels.Take(visibleCount));
        if (labels.Count > visibleCount)
            summary = $"{summary} +{labels.Count - visibleCount}";

        return new JobLevelDisplay(summary, string.Join(", ", labels));
    }

    private List<JobLevelEntry> BuildJobLevelEntries(
        IReadOnlyDictionary<uint, int> jobLevels,
        uint? currentJobId,
        string currentJobAbbrev,
        int? currentLevel)
    {
        var entries = new List<JobLevelEntry>();
        var hasCurrent = currentJobId.HasValue ||
                         !string.IsNullOrWhiteSpace(currentJobAbbrev) ||
                         currentLevel.HasValue;
        if (hasCurrent)
        {
            var resolvedLevel = currentLevel;
            if (currentJobId.HasValue && jobLevels.TryGetValue(currentJobId.Value, out var knownLevel))
                resolvedLevel = knownLevel;

            entries.Add(new JobLevelEntry(
                currentJobId,
                ResolveJobAbbrev(currentJobId, currentJobAbbrev),
                resolvedLevel));
        }

        entries.AddRange(jobLevels
            .Where(pair => pair.Key != 0 &&
                           pair.Value > 0 &&
                           (!currentJobId.HasValue || pair.Key != currentJobId.Value))
            .Select(pair => new JobLevelEntry(pair.Key, ResolveClassJobAbbrev(pair.Key), pair.Value))
            .OrderByDescending(static entry => entry.Level ?? 0)
            .ThenBy(static entry => entry.Abbreviation, StringComparer.OrdinalIgnoreCase));
        return entries;
    }

    private string ResolveJobAbbrev(uint? jobId, string fallback)
    {
        if (!string.IsNullOrWhiteSpace(fallback))
            return fallback.Trim();

        return jobId.HasValue ? ResolveClassJobAbbrev(jobId.Value) : string.Empty;
    }

    private string ResolveClassJobAbbrev(uint jobId)
    {
        if (jobId == 0)
            return string.Empty;

        if (classJobAbbrevCache.TryGetValue(jobId, out var cached))
            return cached;

        var resolved = $"Job {jobId.ToString(UiText.Current.Culture)}";
        try
        {
            var sheet = Plugin.DataManager.GetExcelSheet<ClassJob>();
            if (sheet != null && sheet.TryGetRow(jobId, out var classJob))
            {
                var abbreviation = classJob.Abbreviation.ToString().Trim();
                if (!string.IsNullOrWhiteSpace(abbreviation))
                    resolved = abbreviation;
            }
        }
        catch
        {
            // UI fallback is good enough when Lumina is not ready during startup.
        }

        classJobAbbrevCache[jobId] = resolved;
        return resolved;
    }

    private static string FormatJobLevelEntry(JobLevelEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Abbreviation))
            return entry.Level?.ToString(UiText.Current.Culture) ?? string.Empty;

        return entry.Level.HasValue
            ? $"{entry.Abbreviation} {entry.Level.Value.ToString(UiText.Current.Culture)}"
            : entry.Abbreviation;
    }

    private static string FormatParty(DadAcquiredCharacter character)
    {
        if (!character.PartyRosterCount.HasValue)
            return "?/?";

        var visible = character.VisiblePartyCount.HasValue
            ? character.VisiblePartyCount.Value.ToString(UiText.Current.Culture)
            : "?";

        return $"{character.PartyRosterCount.Value}/{visible}";
    }

    private static string FormatTime(DateTime? utc)
        => utc.HasValue
            ? utc.Value.ToLocalTime().ToString("HH:mm:ss", UiText.Current.Culture)
            : "(none)";

    private static string FormatRelativeAge(DateTime? utc)
    {
        if (!utc.HasValue)
            return "unknown";

        var age = DateTime.UtcNow - utc.Value;
        if (age <= TimeSpan.FromMinutes(1))
            return "live";
        if (age < TimeSpan.FromHours(1))
            return $"{Math.Max(1, (int)Math.Round(age.TotalMinutes))}m";
        if (age < TimeSpan.FromDays(1))
            return $"{Math.Max(1, (int)Math.Round(age.TotalHours))}h";

        return $"{Math.Max(1, (int)Math.Round(age.TotalDays))}d";
    }

    private static string FormatBlockers(IReadOnlyList<string> blockers)
        => blockers.Count == 0 ? "No blockers." : string.Join(" | ", blockers);

    private static string FormatRoleRequirement(DadPartyRole role)
        => role == DadPartyRole.Dps ? "DPS" : role.ToString();

    private static string FormatKeys<T>(IReadOnlyList<T> keys)
        => keys.Count == 0 ? "(none)" : string.Join(", ", keys.Select(static key => key?.ToString()));

    private static string FormatText(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value;

    private string FormatOperatorCharacterKey(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        return plugin.KrangleService.FormatCharacterKey(value);
    }

    private string FormatOperatorAccountLabel(string? alias, string? accountKey)
        => plugin.KrangleService.FormatAccountLabel(alias, accountKey);

    private string FormatOperatorAccountKeys(IReadOnlyList<DadAccountKey> keys)
    {
        if (keys.Count == 0)
            return "(none)";

        return string.Join(", ", keys.Select(key => plugin.KrangleService.Enabled
            ? plugin.KrangleService.FormatAccountLabel("Account", key.Value)
            : key.ToString()));
    }

    private static string FormatPhaseForDisplay(DadRunResult run)
        => $"DAD: {UiText.T(DadOperatorPhaseText.GetPhaseLabel(run))}";

    private string FormatOperatorText(string? value, string fallback)
        => plugin.KrangleService.FormatOperatorText(FormatText(value, fallback), plugin.CharacterIntelligenceService.CurrentPool);

    private string FormatRunSnapshot(DadRunResult run)
    {
        var requestId = string.IsNullOrWhiteSpace(run.RequestId) ? "(none)" : run.RequestId;
        var taskDetail = string.IsNullOrWhiteSpace(run.ActiveTaskStatus) ? run.Summary : run.ActiveTaskStatus;
        var blocker = string.IsNullOrWhiteSpace(run.BlockedReason)
            ? string.Empty
            : $" | {(DadOperatorPhaseText.HasBlockingFailure(run) ? "Blocked" : "Note")} {run.BlockedReason}";
        return FormatOperatorText($"{run.Status} / {run.Phase} / {run.ModuleId} | {taskDetail}{blocker} | Request {requestId}", "(none)");
    }

    private string FormatExecutorStatus(DadModuleExecutionStatusDto status)
    {
        if (status.ModuleId == DadModuleId.None && string.IsNullOrWhiteSpace(status.DisplayName))
            return "(none)";

        var blockerLabel = HasHardBlocker(status.Blockers) ? "Blocker" : "Note";
        var blocker = string.IsNullOrWhiteSpace(status.BlockedReason) ? string.Empty : $" | {blockerLabel} {status.BlockedReason}";
        var retry = status.MaxRetryAttempts <= 0 ? string.Empty : $" | Retry {status.RetryAttempt}/{status.MaxRetryAttempts}";
        return FormatOperatorText($"{status.DisplayName} / {status.Status} / {status.Phase}{retry} | {status.Summary}{blocker}", "(none)");
    }

    private void DrawPlannerGroupIdentityControls(
        DadPlannerUiSnapshot plannerSnapshot,
        DadActivityPreset plannerPreview,
        bool plannerLocked, bool showMemberAssignments = true)
    {
        ImGui.BeginDisabled(plannerLocked);
        if (UiGui.BeginCombo("Built-in leveling preset", "Create a Duty Support preset..."))
        {
            foreach (var entry in DadDutySupportLevelingPresets.Entries)
            {
                if (!UiGui.Selectable(entry.Name)) continue;
                var created = plugin.CreateBuiltInLevelingPreset(entry, out var blocker);
                if (created != null) plannerGroupNameBuffer = created.DisplayName;
                else plugin.PrintStatus(blocker);
            }
            UiGui.EndCombo();
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered())
            UiGui.SetTooltip("Creates an editable one-run preset for this character, using the equipped job. Questionable leveling selects automatically and needs no saved preset. Porta Decumana is a manual cutscene-route choice.");
        var identityWidth = ImGui.GetContentRegionAvail().X;
        var identityFieldsShareRow = identityWidth >= ImGui.GetFontSize() * 36f;
        var templateActionSharesRow = identityWidth >= ImGui.GetFontSize() * 42f;
        var selectedGroup = plugin.GetSelectedPlannerGroup();
        var duplicateNames = plannerSnapshot.PlannerGroups
            .GroupBy(static group => group.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Where(static group => group.Count() > 1)
            .Select(static group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var preview = selectedGroup == null
            ? "Auto roster"
            : FormatPlannerGroupChoice(selectedGroup.DisplayName, selectedGroup.GroupId, duplicateNames);
        ImGui.SetNextItemWidth(MathF.Min(220f, ImGui.GetContentRegionAvail().X));
        if (UiGui.BeginCombo("Preset", preview))
        {
            var autoSelected = selectedGroup == null;
            if (UiGui.Selectable("Auto roster", autoSelected))
                plugin.ClearPlannerGroupSelection();
            if (autoSelected)
                ImGui.SetItemDefaultFocus();

            foreach (var group in plannerSnapshot.PlannerGroups)
            {
                var selected = selectedGroup != null &&
                               string.Equals(group.GroupId, selectedGroup.GroupId, StringComparison.OrdinalIgnoreCase);
                var choiceLabel = FormatPlannerGroupChoice(group.DisplayName, group.GroupId, duplicateNames);
                if (UiGui.Selectable($"{choiceLabel}##planner-group-{group.GroupId}", selected))
                {
                    if (plugin.SelectPlannerGroup(group.GroupId) && !selected)
                        plannerDutySearch = string.Empty;
                    plannerGroupNameBuffer = group.DisplayName;
                }
                if (selected)
                    ImGui.SetItemDefaultFocus();
            }

            UiGui.EndCombo();
        }

        if (string.IsNullOrWhiteSpace(plannerGroupNameBuffer))
            plannerGroupNameBuffer = selectedGroup?.DisplayName ?? $"{plannerPreview.LaneDefinition.DisplayName} Preset";

        if (identityFieldsShareRow)
            ImGui.SameLine();
        ImGui.SetNextItemWidth(MathF.Min(240f, MathF.Max(120f, ImGui.GetContentRegionAvail().X)));
        UiGui.InputText("Preset name", ref plannerGroupNameBuffer, 96);

        ImGui.BeginDisabled(plannerLocked);
        var saveLabel = selectedGroup == null ? "Create preset" : "Update selected preset";
        if (UiGui.SmallButton(saveLabel))
        {
            var group = plugin.SaveCurrentPlannerGroup(
                plannerGroupNameBuffer,
                out var created,
                out var rejectionReason);
            if (group == null)
            {
                plugin.PrintStatus(rejectionReason);
            }
            else
            {
                plannerGroupNameBuffer = group.DisplayName;
                plugin.PrintStatus($"{(created ? "Created" : "Updated")} preset '{group.DisplayName}'.");
                if (addSavedPlanToSchedule)
                {
                    var attachment = plugin.AttachSavedPlanToSchedule(plannerAttachScheduleId, group);
                    plugin.PrintStatus(attachment.Summary);
                }
            }
        }
        ImGui.EndDisabled();

        var schedules = plugin.Configuration.Schedules ?? [];
        if (!schedules.Any(schedule => string.Equals(
                schedule.ScheduleId,
                plannerAttachScheduleId,
                StringComparison.OrdinalIgnoreCase)))
        {
            plannerAttachScheduleId = schedules.FirstOrDefault()?.ScheduleId ?? string.Empty;
        }
        var attachmentMutationBlocker = plugin.GetShareMutationBlocker();
        var attachmentLocked = schedules.Count == 0 || !string.IsNullOrWhiteSpace(attachmentMutationBlocker);
        ImGui.SameLine();
        ImGui.BeginDisabled(attachmentLocked);
        UiGui.Checkbox("Add saved Plan to Schedule", ref addSavedPlanToSchedule);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && attachmentLocked)
        {
            UiGui.SetTooltip(schedules.Count == 0
                ? "Create a Schedule before attaching saved Plans."
                : attachmentMutationBlocker);
        }
        if (addSavedPlanToSchedule)
        {
            ImGui.SameLine();
            var selectedAttachSchedule = schedules.FirstOrDefault(schedule => string.Equals(
                schedule.ScheduleId,
                plannerAttachScheduleId,
                StringComparison.OrdinalIgnoreCase));
            ImGui.BeginDisabled(attachmentLocked);
            ImGui.SetNextItemWidth(MathF.Min(220f, MathF.Max(120f, ImGui.GetContentRegionAvail().X)));
            if (UiGui.BeginCombo(
                    "##planner-save-attach-schedule",
                    selectedAttachSchedule?.DisplayName ?? "(select Schedule)"))
            {
                foreach (var candidate in schedules)
                {
                    var selected = string.Equals(
                        candidate.ScheduleId,
                        plannerAttachScheduleId,
                        StringComparison.OrdinalIgnoreCase);
                    if (UiGui.Selectable(candidate.DisplayName, selected))
                        plannerAttachScheduleId = candidate.ScheduleId;
                    if (selected)
                        ImGui.SetItemDefaultFocus();
                }
                UiGui.EndCombo();
            }
            ImGui.EndDisabled();
        }

        ImGui.SameLine();
        ImGui.BeginDisabled(selectedGroup == null || plannerLocked);
        if (UiGui.SmallButton("Rename"))
        {
            if (plugin.RenameSelectedPlannerGroup(plannerGroupNameBuffer))
                plugin.PrintStatus($"Renamed preset to '{plannerGroupNameBuffer}'.");
        }

        ImGui.SameLine();
        if (UiGui.SmallButton("Duplicate"))
        {
            var group = plugin.DuplicateSelectedPlannerGroup(plannerGroupNameBuffer);
            if (group != null)
            {
                plannerGroupNameBuffer = group.DisplayName;
                plugin.PrintStatus($"Duplicated preset '{group.DisplayName}'.");
            }
        }

        ImGui.SameLine();
        if (UiGui.SmallButton("Delete"))
        {
            pendingDeletePlannerGroupId = selectedGroup?.GroupId ?? string.Empty;
            ImGui.OpenPopup("Confirm delete preset##dad-delete-preset");
        }

        // Feature batch B: save the current preset as a reusable, character-agnostic template.
        if (templateActionSharesRow)
            ImGui.SameLine();
        if (UiGui.SmallButton("Save as template"))
        {
            var template = plugin.CreateTemplateFromSelectedPlannerGroup(plannerGroupNameBuffer);
            if (template != null)
            {
                plannerGroupNameBuffer = template.DisplayName;
                plugin.PrintStatus($"Saved template '{template.DisplayName}' (character bindings cleared).");
            }
        }
        ImGui.EndDisabled();

        DrawDeletePresetPopup(plannerPreview);
        DrawPlannerShareControls(selectedGroup);

        selectedGroup = plugin.GetSelectedPlannerGroup();
        if (selectedGroup == null)
            return;

        DrawPlannerMemberAssignments(selectedGroup, plannerLocked, showMemberAssignments);

        // Feature batch B: a template can be instantiated against the live roster (auto-assign by role).
        if (selectedGroup.IsTemplate)
        {
            DrawStatusRow("Preset kind", "Template — not bound to specific characters.");
            if (UiGui.SmallButton("Instantiate template (auto-assign roster by role)"))
            {
                var instance = plugin.InstantiateSelectedPlannerTemplate();
                if (instance != null)
                {
                    plannerGroupNameBuffer = instance.DisplayName;
                    var assigned = DadPresetTemplateService.CountAssignedSlots(instance);
                    plugin.PrintStatus($"Created instance '{instance.DisplayName}' with {assigned}/{instance.Slots.Count} slot(s) auto-assigned by role.");
                }
            }
        }
    }

    private void DrawPlannerMemberAssignments(DadPlannerGroup selectedGroup, bool plannerLocked, bool render)
    {
        var slots = DadPlannerSlotRules.NormalizeGroupSlots(selectedGroup.Slots)
                .Where(static slot =>
                    !slot.IsSubstitute &&
                    slot.SharedIdentity == null &&
                    !slot.RequiredAccountKey.IsEmpty &&
                    !slot.RequiredCharacterKey.IsEmpty)
                .Select(static slot => DadSchedulerGroupCloneRules.CloneSlot(slot))
                .ToList();
        if (render)
            DrawMemberAssignmentsEditor(DadShoppingAssociationOwnerKind.Plan, selectedGroup.GroupId,
                selectedGroup.DisplayName, selectedGroup.ShoppingAssociation, slots,
                ownerMutationLocked: plannerLocked || selectedGroup.IsTemplate);
        else
            PrepareMemberAssignmentsDraft(DadShoppingAssociationOwnerKind.Plan, selectedGroup.GroupId, slots);
    }

    private void DrawPlannerGroupCrewControls(
        DadPlannerUiSnapshot plannerSnapshot,
        DadActivityPreset plannerPreview,
        bool debugUi)
    {
        var selectedGroup = plugin.GetSelectedPlannerGroup();
        if (selectedGroup == null)
        {
            DrawMutedNotice("Create or select a saved preset in step 1 before assigning inline crew rows.");
            if (DadUi.Button("Guide: Create a Preset"))
                plugin.OpenSetupWizard(DadGuideFlow.FirstPreset);
            return;
        }

        if (debugUi && UiGui.SmallButton("Refresh group slots from current planner"))
        {
            plugin.ReplaceSelectedPlannerGroupSlotsFromCurrentPreview();
            plugin.PrintStatus($"Updated preset '{selectedGroup.DisplayName}' slots from current preview.");
        }

        DrawPlannerGroupSlotCapacityNotice(selectedGroup, plannerPreview);

        var nextSlotNumber = DadPlannerSlotRules.NextPrimarySlotNumber(selectedGroup.Slots);
        ImGui.BeginDisabled(nextSlotNumber == 0);
        if (UiGui.SmallButton("Add slot"))
        {
            selectedGroup.Slots.Add(new DadPlannerGroupSlot
            {
                SlotId = DadPlannerSlotRules.FormatSlotId(nextSlotNumber),
                RequiredRole = DadPartyRole.Any,
                AllowSubstitution = false,
            });
            plugin.TouchPlannerGroup(selectedGroup);
        }
        if (ImGui.IsItemHovered())
            UiGui.SetTooltip(nextSlotNumber == 0
                ? $"All Slot1-Slot{DadPlannerSlotRules.MaxSlotNumber.ToString(UiText.Current.Culture)} rows already exist."
                : "Adds the next generated SlotN row.");
        ImGui.EndDisabled();
        ImGui.SameLine();
        UiGui.Checkbox("Details##dad-planner-crew-details", ref plannerCrewDetails);
        if (ImGui.IsItemHovered())
            UiGui.SetTooltip("Show stable account IDs beside account aliases for this session.");

        DrawPlannerGroupSlotEditor(plannerSnapshot, selectedGroup);

        if (debugUi)
        {
            ImGui.Spacing();
            if (UiGui.TreeNode("Preset scheduling hints"))
            {
                DrawPlannerGroupScheduleControls(selectedGroup);
                ImGui.TreePop();
            }
        }
    }

    private void DrawLevelingModeControls(
        DadPlannerUiSnapshot plannerSnapshot,
        DadPlannerGroup? group)
    {
        if (group == null)
            return;

        var options = group.LevelingMode ?? new DadLevelingModeOptions();
        if (options.Trust != null)
        {
            DadUi.Section("NPC leveling");
            if (DadUi.Button("Open Trust##dad-plan-open-trust"))
            {
                if (plannerSnapshot.CuratedPool.Characters.Count > 0)
                    ResetTrustDraft(0, group, plannerSnapshot.CuratedPool.Characters);
                pendingMainTab = DadMainWindowTab.Trust;
            }
            return;
        }
        var plannerOptions = plugin.PlannerOptions;
        var supported = DadLevelingModeActivationRules.TryNormalizeSupportedDraft(
            plannerOptions.RunFamily,
            plannerOptions.ActivityMode,
            out _,
            out var childLane);

        ImGui.Spacing();
        ImGui.Separator();
        UiGui.TextUnformatted("Leveling Mode");
        var enabled = options.Enabled;
        ImGui.BeginDisabled(!supported && !enabled);
        if (UiGui.Checkbox("Enable Leveling Mode##dad-leveling-mode", ref enabled))
        {
            var result = plugin.SetPlannerGroupLevelingMode(group, enabled);
            if (!result.Accepted)
                plugin.PrintStatus(result.Summary);
            options = group.LevelingMode ?? options;
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            UiGui.SetTooltip(supported
                ? "Loops immutable one-run children, rotating eligible jobs and selecting duty from the ordered threshold table."
                : DadLevelingModeActivationRules.ValidLaneSummary);
        }

        var refreshGear = options.RefreshRecommendedGear;
        if (UiGui.Checkbox("Equip recommended gear and update current gearset", ref refreshGear))
        {
            options.RefreshRecommendedGear = refreshGear;
            plugin.TouchPlannerGroup(group);
        }
        if (ImGui.IsItemHovered())
            UiGui.SetTooltip("Each worker prepares gear once before repair and queueing. Errors or a five-second timeout continue the duty without retrying.");

        if (!options.Enabled)
        {
            UiGui.TextDisabled("Disabled. Fixed job, fixed duty, Level seek, and ordinary stop policy remain unchanged.");
            return;
        }

        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.72f, 0.25f, 1f));
        UiGui.TextWrapped("Leveling Mode overrides fixed jobs, fixed duty, Level seek, and ordinary stop policy while enabled; their saved values are not deleted.");
        ImGui.PopStyleColor();

        var goal = options.GoalLevel;
        ImGui.SetNextItemWidth(130f);
        if (UiGui.InputInt("Plan goal", ref goal))
        {
            options.GoalLevel = Math.Clamp(goal, 1, 999);
            plugin.TouchPlannerGroup(group);
        }
        if (ImGui.IsItemHovered())
            UiGui.SetTooltip("A slot is complete when every unlocked eligible job for its role reaches this level. Limited jobs require an explicit Limited slot in Premade Duty; Duty Support and Trust exclude them.");

        ImGui.SameLine();
        ImGui.SetNextItemWidth(190f);
        var orderLabel = options.JobOrder == DadLevelingJobOrder.HighestBelowGoal
            ? "Highest below goal"
            : "Lowest first";
        if (UiGui.BeginCombo("Job order", orderLabel))
        {
            foreach (var order in Enum.GetValues<DadLevelingJobOrder>())
            {
                var label = order == DadLevelingJobOrder.HighestBelowGoal
                    ? "Highest below goal"
                    : "Lowest first";
                var selected = options.JobOrder == order;
                if (UiGui.Selectable(label, selected))
                {
                    options.JobOrder = order;
                    plugin.TouchPlannerGroup(group);
                }
                if (selected)
                    ImGui.SetItemDefaultFocus();
            }
            UiGui.EndCombo();
        }

        var dutyOptions = supported
            ? plugin.PresetProviderService.SearchPlannerDutyOptions(childLane, string.Empty, 4096)
            : [];
        var removeIndex = -1;
        var moveFrom = -1;
        var moveTo = -1;
        using var thresholdControls = MaterialTable.PushControls();
        using var thresholdRows = MaterialTable.PushTightRows();
        if (ImGui.BeginTable(
                "dad-leveling-thresholds",
                4,
                ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings))
        {
            ImGui.TableSetupColumn("Minimum level", ImGuiTableColumnFlags.WidthFixed, 115f);
            ImGui.TableSetupColumn("Duty", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Requirement", ImGuiTableColumnFlags.WidthFixed, 100f);
            ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed, 150f);
            UiGui.TableHeadersRow();

            for (var index = 0; index < options.DutyThresholds.Count; index++)
            {
                var threshold = options.DutyThresholds[index];
                if (threshold == null)
                    continue;
                ImGui.PushID($"dad-leveling-threshold-{index}");
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var minimum = threshold.MinimumLevel;
                ImGui.SetNextItemWidth(-1f);
                if (UiGui.InputInt("##minimum", ref minimum))
                {
                    threshold.MinimumLevel = Math.Clamp(minimum, 1, 999);
                    plugin.TouchPlannerGroup(group);
                }

                ImGui.TableNextColumn();
                var selectedDuty = plugin.PresetProviderService.GetPlannerDutyOption(threshold.ContentFinderConditionId);
                var dutyLabel = selectedDuty?.SelectionLabel
                                ?? (threshold.ContentFinderConditionId == 0
                                    ? "Select duty"
                                    : $"Unavailable #{threshold.ContentFinderConditionId}");
                ImGui.SetNextItemWidth(-1f);
                if (UiGui.BeginCombo("##duty", dutyLabel))
                {
                    foreach (var duty in dutyOptions)
                    {
                        var selected = duty.ContentFinderConditionId == threshold.ContentFinderConditionId;
                        if (UiGui.Selectable(duty.SelectionLabel, selected))
                        {
                            threshold.ContentFinderConditionId = duty.ContentFinderConditionId;
                            threshold.DutyDisplayName = duty.DutyDisplayName;
                            plugin.TouchPlannerGroup(group);
                        }
                        if (selected)
                            ImGui.SetItemDefaultFocus();
                    }
                    UiGui.EndCombo();
                }
                if (ImGui.IsItemHovered() && selectedDuty != null)
                    UiGui.SetTooltip(selectedDuty.MetadataSummary);

                ImGui.TableNextColumn();
                UiGui.TextUnformatted(selectedDuty == null
                    ? "unknown"
                    : $"Lv. {selectedDuty.JobLevelRequired}");

                ImGui.TableNextColumn();
                ImGui.BeginDisabled(index == 0);
                if (UiGui.SmallButton("Up"))
                {
                    moveFrom = index;
                    moveTo = index - 1;
                }
                ImGui.EndDisabled();
                ImGui.SameLine();
                ImGui.BeginDisabled(index >= options.DutyThresholds.Count - 1);
                if (UiGui.SmallButton("Down"))
                {
                    moveFrom = index;
                    moveTo = index + 1;
                }
                ImGui.EndDisabled();
                ImGui.SameLine();
                if (UiGui.SmallButton("Remove"))
                    removeIndex = index;
                ImGui.PopID();
            }

            ImGui.EndTable();
        }

        if (moveFrom >= 0 && moveTo >= 0)
        {
            (options.DutyThresholds[moveFrom], options.DutyThresholds[moveTo]) =
                (options.DutyThresholds[moveTo], options.DutyThresholds[moveFrom]);
            plugin.TouchPlannerGroup(group);
        }
        if (removeIndex >= 0)
        {
            options.DutyThresholds.RemoveAt(removeIndex);
            plugin.TouchPlannerGroup(group);
        }

        if (UiGui.SmallButton("Add duty threshold"))
        {
            var defaultDuty = options.DutyThresholds.Count == 0
                ? dutyOptions
                    .OrderBy(static duty => duty.JobLevelRequired)
                    .ThenBy(static duty => duty.ContentFinderConditionId)
                    .FirstOrDefault()
                : null;
            var minimum = options.DutyThresholds.Count == 0
                ? Math.Max(1, defaultDuty?.JobLevelRequired ?? 1)
                : Math.Clamp(options.DutyThresholds[^1].MinimumLevel + 1, 1, 999);
            defaultDuty ??= dutyOptions
                .Where(duty => duty.JobLevelRequired <= minimum)
                .OrderByDescending(static duty => duty.JobLevelRequired)
                .ThenBy(static duty => duty.ContentFinderConditionId)
                .FirstOrDefault();
            options.DutyThresholds.Add(new DadLevelingDutyThreshold
            {
                MinimumLevel = minimum,
                ContentFinderConditionId = defaultDuty?.ContentFinderConditionId ?? 0,
                DutyDisplayName = defaultDuty?.DutyDisplayName ?? string.Empty,
            });
            plugin.TouchPlannerGroup(group);
        }
        ImGui.SameLine();
        UiGui.TextDisabled("Each row remains active until the next threshold; rows must be strictly increasing.");

        var compilation = plugin.BuildLevelingModeCompilation(group, plannerSnapshot.CuratedPool);
        var color = compilation.Status switch
        {
            DadLevelingCompilationStatus.Ready => new Vector4(0.42f, 0.88f, 0.5f, 1f),
            DadLevelingCompilationStatus.Complete => new Vector4(0.42f, 0.78f, 1f, 1f),
            _ => new Vector4(1f, 0.45f, 0.35f, 1f),
        };
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        MaterialText.TextWrapped(UiText.LevelingSummary(compilation));
        ImGui.PopStyleColor();
        if (compilation.SelectedDuty != null)
            UiGui.TextDisabled($"Selected threshold: party minimum {compilation.PartyMinimumLevel} -> {compilation.SelectedDuty.DutyDisplayName} #{compilation.SelectedDuty.ContentFinderConditionId} (synced).");
        foreach (var slot in compilation.Slots)
            UiGui.BulletText(slot.Summary);
    }

    private static void DrawPlannerGroupSlotCapacityNotice(
        DadPlannerGroup group,
        DadActivityPreset plannerPreview)
    {
        if (!string.Equals(
                plannerPreview.SelectedPlannerGroupId,
                group.GroupId,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var savedSlotCount = DadPlannerSlotRules.CountPrimarySlots(group.Slots);
        var effectiveSlotCount = plannerPreview.SelectedCharacters
            .Select(static slot => DadPlannerSlotRules.NormalizeStrictSlotId(slot.SlotId))
            .Where(static slotId => !string.IsNullOrWhiteSpace(slotId))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        if (savedSlotCount == effectiveSlotCount)
            return;

        var notice = group.ActivityMode == DadPlannerActivityMode.Msq
            ? $"MSQ Story is retained only for compatibility and is unsupported. Select another activity explicitly; Daily Roulette -> Main Scenario remains separate. {savedSlotCount} saved row(s) remain intact until then."
            : $"{plannerPreview.LaneDefinition.DisplayName} currently uses {effectiveSlotCount} of {savedSlotCount} saved slots. Saved rows remain available when this preset is used with a larger party lane.";
        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.78f, 0.3f, 1f));
        UiGui.TextWrapped(notice);
        ImGui.PopStyleColor();
    }

    private static string FormatPlannerGroupChoice(
        string displayName,
        string groupId,
        IReadOnlySet<string> duplicateNames)
    {
        if (!duplicateNames.Contains(displayName))
            return displayName;

        var normalizedId = groupId?.Trim() ?? string.Empty;
        var shortId = normalizedId[..Math.Min(8, normalizedId.Length)];
        return $"{displayName} [{shortId}]";
    }

    private string FormatShoppingShopper(DadPlannerGroupSlot slot)
        => $"{slot.SlotId} | {FormatOperatorAccountLabel("Account", slot.RequiredAccountKey.Value)} | " +
           FormatOperatorCharacterKey(slot.RequiredCharacterKey.Value, "(unknown)");

    private void DrawShoppingFailureHistory(
        DadShoppingAssociationOwnerKind ownerKind,
        string ownerId,
        bool mutationLocked,
        string mutationBlocker)
    {
        var failures = plugin.GetShoppingFailures(ownerKind, ownerId);
        if (!UiGui.TreeNode($"Shopping failures ({failures.Count})##{ownerKind}-{ownerId}"))
            return;
        if (failures.Count == 0)
        {
            UiGui.TextDisabled("No persisted shopping failures for this owner.");
            ImGui.TreePop();
            return;
        }

        foreach (var failure in failures)
        {
            ImGui.PushID(failure.FailureId);
            UiGui.TextDisabled($"{FormatTime(failure.ObservedAtUtc)} | {failure.FailureCode} | {(failure.Reviewed ? "reviewed" : "unreviewed")}");
            UiGui.TextWrapped(FormatOperatorText(failure.Summary, "Shopping failed."));
            if (!string.IsNullOrWhiteSpace(failure.Details) && UiGui.TreeNode("Details"))
            {
                UiGui.TextWrapped(FormatOperatorText(failure.Details, string.Empty));
                ImGui.TreePop();
            }
            if (!failure.Reviewed)
            {
                ImGui.BeginDisabled(mutationLocked);
                if (UiGui.SmallButton("Mark reviewed"))
                {
                    if (!plugin.MarkShoppingFailureReviewed(failure.FailureId, out var reviewError))
                        shoppingEditorStatus = reviewError;
                }
                ImGui.EndDisabled();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && mutationLocked)
                    UiGui.SetTooltip(string.IsNullOrWhiteSpace(mutationBlocker) ? "Shopping history is currently locked." : mutationBlocker);
            }
            ImGui.Separator();
            ImGui.PopID();
        }
        ImGui.TreePop();
    }

    private void DrawPlannerGroupScheduleControls(DadPlannerGroup group)
    {
        var enabled = group.ScheduleEnabled;
        if (UiGui.Checkbox("Schedule enabled", ref enabled))
        {
            group.ScheduleEnabled = enabled;
            plugin.TouchPlannerGroup(group);
        }

        ImGui.SameLine();
        var priority = group.SchedulePriority;
        ImGui.SetNextItemWidth(100f);
        if (UiGui.InputInt("Priority", ref priority))
        {
            var committedSignature = BuildPlannerGroupScheduleSignature(group);
            group.SchedulePriority = Math.Clamp(priority, -100, 100);
            plugin.QueueDebouncedPlannerGroupTouch(
                group,
                "schedule",
                committedSignature,
                BuildPlannerGroupScheduleSignature);
        }

        var cadence = group.ScheduleCadenceHours <= 0 ? 18 : group.ScheduleCadenceHours;
        ImGui.SetNextItemWidth(120f);
        if (UiGui.InputInt("Cadence (h)", ref cadence))
        {
            var committedSignature = BuildPlannerGroupScheduleSignature(group);
            group.ScheduleCadenceHours = Math.Clamp(cadence, 0, 24 * 30);
            plugin.QueueDebouncedPlannerGroupTouch(
                group,
                "schedule",
                committedSignature,
                BuildPlannerGroupScheduleSignature);
        }

        DrawPlannerGroupMapModeCombo(group);
    }

    private void DrawPlannerGroupMapModeCombo(DadPlannerGroup group)
    {
        ImGui.SetNextItemWidth(MathF.Min(180f, ImGui.GetContentRegionAvail().X));
        if (!UiGui.BeginCombo("Map mode", group.MapMode.ToString()))
            return;

        foreach (var mode in Enum.GetValues<DadMapCrewJobMode>())
        {
            var selected = mode == group.MapMode;
            if (UiGui.Selectable(mode.ToString(), selected))
            {
                group.MapMode = mode;
                plugin.TouchPlannerGroup(group);
            }
            if (selected)
                ImGui.SetItemDefaultFocus();
        }

        UiGui.EndCombo();
    }

    private void DrawDeletePresetPopup(DadActivityPreset plannerPreview)
    {
        bool popupVisible;
        using (MaterialSkin.BackdropStyle(popup: true))
            popupVisible = ImGui.BeginPopup("Confirm delete preset##dad-delete-preset");
        if (!popupVisible)
            return;
        plugin.DrawWindowBackdrop(this);

        var pending = plugin.ResolvePlannerGroup(pendingDeletePlannerGroupId);
        if (pending == null)
        {
            UiGui.TextUnformatted("No preset selected.");
            if (UiGui.SmallButton("Close"))
                ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        UiGui.TextWrapped($"Delete preset '{pending.DisplayName}' with {pending.Slots.Count} slot(s)?");
        UiGui.TextDisabled("Selection clears and Dad config saves immediately.");
        if (UiGui.SmallButton("Delete preset"))
        {
            if (plugin.SelectPlannerGroup(pending.GroupId) && plugin.DeleteSelectedPlannerGroup())
            {
                plannerGroupNameBuffer = $"{plannerPreview.LaneDefinition.DisplayName} Preset";
                plugin.PrintStatus($"Deleted preset '{pending.DisplayName}'.");
            }

            pendingDeletePlannerGroupId = string.Empty;
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (UiGui.SmallButton("Cancel"))
        {
            pendingDeletePlannerGroupId = string.Empty;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private void DrawPlannerShareControls(DadPlannerGroup? selectedGroup)
    {
        var mutationBlocker = plugin.GetShareMutationBlocker();
        var mutationLocked = !string.IsNullOrWhiteSpace(mutationBlocker);

        ImGui.Spacing();
        ImGui.BeginDisabled(selectedGroup == null);
        if (UiGui.SmallButton("Export##dad-share-plan-export"))
        {
            if (plugin.TryExportSelectedPlan(out var encoded, out var error))
            {
                ImGui.SetClipboardText(encoded);
                plannerShareStatus = $"Copied Plan '{selectedGroup!.DisplayName}' to the clipboard.";
            }
            else
            {
                plannerShareStatus = error;
            }
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            UiGui.SetTooltip("Copies this Plan with anonymous account tokens and forced character krangling. Base64 is transport encoding, not encryption; finish slash commands remain verbatim.");
        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.BeginDisabled(mutationLocked);
        if (UiGui.SmallButton("Import##dad-share-plan-import"))
        {
            var clipboard = ImGui.GetClipboardText() ?? string.Empty;
            if (plugin.TryDecodeShare(clipboard, DadShareConstants.PlanKind, out var envelope, out var error) && envelope != null)
            {
                pendingPlannerShareImport = envelope;
                pendingPlannerSharePreview = plugin.ShareService.BuildImportPreview(
                    envelope,
                    plugin.Configuration.PlannerGroups,
                    plugin.Configuration.Schedules);
                pendingPlannerShareCommandsConfirmed = false;
                plannerShareStatus = string.Empty;
            }
            else
            {
                plannerShareStatus = error;
            }
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            UiGui.SetTooltip(mutationLocked
                ? mutationBlocker
                : "Reads a Plan share from the clipboard. A matching ID is fully replaced after confirmation; imported crew must be remapped locally.");
        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.BeginDisabled(selectedGroup == null || mutationLocked);
        if (UiGui.SmallButton("ID##dad-share-plan-id") && selectedGroup != null)
        {
            plannerShareIdOwner = selectedGroup.GroupId;
            plannerShareIdEdit = selectedGroup.GroupId;
            ImGui.OpenPopup("Plan share details##dad-share-plan-details");
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            UiGui.SetTooltip(mutationLocked ? mutationBlocker : "View, copy, or safely change this Plan's sharing ID.");
        ImGui.EndDisabled();

        if (!string.IsNullOrWhiteSpace(plannerShareStatus))
            UiGui.TextDisabled(plannerShareStatus);

        DrawPlannerShareDetailsPopup(selectedGroup);
    }

    private void DrawPlannerShareDetailsPopup(DadPlannerGroup? selectedGroup)
    {
        bool popupVisible;
        using (MaterialSkin.BackdropStyle(popup: true))
            popupVisible = ImGui.BeginPopup("Plan share details##dad-share-plan-details", ImGuiWindowFlags.AlwaysAutoResize);
        if (!popupVisible)
            return;
        plugin.DrawWindowBackdrop(this);

        selectedGroup = plugin.ResolvePlannerGroup(plannerShareIdOwner) ?? selectedGroup;
        if (selectedGroup == null)
        {
            UiGui.TextDisabled("The Plan is no longer available.");
            ImGui.EndPopup();
            return;
        }

        UiGui.TextUnformatted("Share details");
        var currentId = selectedGroup.GroupId;
        ImGui.SetNextItemWidth(310f);
        UiGui.InputText("Current ID##dad-share-plan-current-id", ref currentId, 33, ImGuiInputTextFlags.ReadOnly);
        if (UiGui.SmallButton("Copy##dad-share-plan-copy-id"))
        {
            ImGui.SetClipboardText(selectedGroup.GroupId);
            plannerShareStatus = "Copied Plan ID.";
        }

        ImGui.SetNextItemWidth(310f);
        UiGui.InputText("New ID##dad-share-plan-new-id", ref plannerShareIdEdit, 33);
        var mutationBlocker = plugin.GetShareMutationBlocker();
        ImGui.BeginDisabled(!string.IsNullOrWhiteSpace(mutationBlocker));
        if (UiGui.SmallButton("Apply##dad-share-plan-apply-id"))
        {
            var result = plugin.RenamePlanId(selectedGroup.GroupId, plannerShareIdEdit);
            plannerShareStatus = result.Summary;
            if (result.Success)
            {
                plannerShareIdOwner = result.NewId;
                plannerShareIdEdit = result.NewId;
            }
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && !string.IsNullOrWhiteSpace(mutationBlocker))
            UiGui.SetTooltip(mutationBlocker);
        ImGui.EndDisabled();
        UiGui.TextDisabled("Use a unique canonical lowercase 32-hex GUID.");
        ImGui.EndPopup();
    }

    private void DrawPlannerImportConfirmation()
    {
        if (pendingPlannerShareImport == null)
            return;

        var open = true;
        ImGui.SetNextWindowSize(new Vector2(520 * MaterialTheme.Metrics.Scale, 0), ImGuiCond.Always);
        bool visible;
        using (MaterialSkin.BackdropStyle())
            visible = ImGui.Begin("Confirm Plan import##dad-share-plan-confirm", ref open,
                ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.HorizontalScrollbar | ImGuiWindowFlags.NoCollapse);
        if (!visible || !open)
        {
            ImGui.End();
            if (!open)
            {
                pendingPlannerShareImport = null;
                pendingPlannerSharePreview = null;
                pendingPlannerShareCommandsConfirmed = false;
            }
            return;
        }
        plugin.DrawWindowBackdrop(this);
        UiGui.Title("Confirm Plan import");

        var preview = pendingPlannerSharePreview;
        if (preview == null || pendingPlannerShareImport == null)
        {
            UiGui.TextDisabled("The decoded Plan share is no longer available.");
        }
        else
        {
            UiGui.TextWrapped($"Import Plan '{preview.Name}'?");
            UiGui.TextUnformatted($"ID: {preview.Id}");
            UiGui.TextUnformatted($"Bundled Plans: {preview.BundledPlanCount.ToString(UiText.Current.Culture)}");
            DrawShareReplacementSummary(preview);
            DrawShareCommandReview(preview, ref pendingPlannerShareCommandsConfirmed);
            UiGui.TextWrapped("Imported crew identities are anonymous placeholders. Remap every row in the Plan crew editor before validation or run.");
            UiGui.TextWrapped("Base64 is not encryption. Finish slash commands are preserved verbatim; review them before running the imported Plan.");
        }

        var mutationBlocker = plugin.GetShareMutationBlocker();
        ImGui.BeginDisabled(preview == null || pendingPlannerShareImport == null ||
                            preview.RequiresCommandConfirmation && !pendingPlannerShareCommandsConfirmed ||
                            !string.IsNullOrWhiteSpace(mutationBlocker));
        if (UiGui.SmallButton("Import##dad-share-plan-confirm-import"))
        {
            var result = plugin.ApplyShareImport(
                pendingPlannerShareImport!,
                pendingPlannerShareCommandsConfirmed);
            plannerShareStatus = result.Summary;
            if (result.Success)
            {
                var imported = plugin.ResolvePlannerGroup(result.ResultId);
                plannerGroupNameBuffer = imported?.DisplayName ?? plannerGroupNameBuffer;
            }
            pendingPlannerShareImport = null;
            pendingPlannerSharePreview = null;
            pendingPlannerShareCommandsConfirmed = false;
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (UiGui.SmallButton("Cancel##dad-share-plan-confirm-cancel"))
        {
            pendingPlannerShareImport = null;
            pendingPlannerSharePreview = null;
            pendingPlannerShareCommandsConfirmed = false;
        }
        if (!string.IsNullOrWhiteSpace(mutationBlocker))
            UiGui.TextDisabled(mutationBlocker);
        ImGui.End();
    }

    private static void DrawShareReplacementSummary(DadShareImportPreview preview)
    {
        if (preview.ReplacementIds.Count == 0)
        {
            UiGui.TextDisabled("No matching IDs will be replaced.");
            return;
        }

        UiGui.TextWrapped("Matching IDs will be fully replaced:");
        var useScroll = preview.ReplacementIds.Count > 8;
        if (useScroll)
            ImGui.BeginChild("dad-share-replacement-ids", new Vector2(410f, ImGui.GetTextLineHeightWithSpacing() * 8f), true);
        foreach (var replacementId in preview.ReplacementIds)
            UiGui.BulletText(replacementId);
        if (useScroll)
            ImGui.EndChild();
    }

    private static void DrawShareCommandReview(
        DadShareImportPreview preview,
        ref bool confirmed)
    {
        if (!preview.RequiresCommandConfirmation)
            return;

        ImGui.Separator();
        UiGui.TextWrapped("Imported completion commands (shown verbatim):");
        var useScroll = preview.Commands.Count > 6;
        if (useScroll)
            ImGui.BeginChild("dad-share-command-preview", new Vector2(560f, ImGui.GetTextLineHeightWithSpacing() * 9f), true);
        foreach (var command in preview.Commands)
        {
            UiGui.TextDisabled($"{command.PlanName} | {command.CommandKind}");
            UiGui.TextUnformatted(command.Command);
            ImGui.Spacing();
        }
        if (useScroll)
            ImGui.EndChild();
        UiGui.Checkbox("I reviewed every imported command shown above", ref confirmed);
    }

    private void DrawPlannerGroupSlotEditor(DadPlannerUiSnapshot plannerSnapshot, DadPlannerGroup group)
    {
        presetCrewEditor.Draw(
            plannerSnapshot,
            group,
            plugin.TouchPlannerGroup,
            "dad-planner-group",
            plannerCrewDetails);
    }

    private void DrawPlannerOperatorModeSelector(DadPresetPlannerOptions plannerOptions)
    {
        var operatorModes = plugin.PresetProviderService.GetPlannerOperatorModeOptions().ToArray();
        var currentIndex = Array.IndexOf(operatorModes, plannerOptions.OperatorMode);
        currentIndex = currentIndex < 0 ? 0 : currentIndex;
        var preview = plugin.PresetProviderService.GetPlannerOperatorModeLabel(operatorModes[currentIndex]);
        if (!UiGui.BeginCombo("Operator mode", preview))
            return;

        for (var index = 0; index < operatorModes.Length; index++)
        {
            var option = operatorModes[index];
            var selected = option == plannerOptions.OperatorMode;
            if (UiGui.Selectable(plugin.PresetProviderService.GetPlannerOperatorModeLabel(option), selected))
            {
                plannerOptions.OperatorMode = option;
                plugin.SavePlannerOptions();
            }
            if (selected)
                ImGui.SetItemDefaultFocus();
        }

        UiGui.EndCombo();
    }

    private void DrawPlannerTransportOwnerSelector(DadPresetPlannerOptions plannerOptions)
    {
        var owners = Enum.GetValues<DadTransportOwner>();
        var currentIndex = Array.IndexOf(owners, plannerOptions.TransportOwner);
        currentIndex = currentIndex < 0 ? 0 : currentIndex;
        var preview = plugin.PresetProviderService.GetTransportOwnerLabel(owners[currentIndex]);
        if (!UiGui.BeginCombo("Transport owner", preview))
            return;

        for (var index = 0; index < owners.Length; index++)
        {
            var option = owners[index];
            var selected = option == plannerOptions.TransportOwner;
            if (UiGui.Selectable(plugin.PresetProviderService.GetTransportOwnerLabel(option), selected))
            {
                plannerOptions.TransportOwner = option;
                plugin.SavePlannerOptions();
            }
            if (selected)
                ImGui.SetItemDefaultFocus();
        }

        UiGui.EndCombo();
    }

    private void DrawPlannerQueueAuthoritySelector(DadPresetPlannerOptions plannerOptions)
    {
        var authorities = Enum.GetValues<DadQueueAuthority>();
        var currentIndex = Array.IndexOf(authorities, plannerOptions.QueueAuthority);
        currentIndex = currentIndex < 0 ? 0 : currentIndex;
        var preview = plugin.PresetProviderService.GetQueueAuthorityLabel(authorities[currentIndex]);
        if (!UiGui.BeginCombo("Queue authority", preview))
            return;

        for (var index = 0; index < authorities.Length; index++)
        {
            var option = authorities[index];
            var selected = option == plannerOptions.QueueAuthority;
            if (UiGui.Selectable(plugin.PresetProviderService.GetQueueAuthorityLabel(option), selected))
            {
                plannerOptions.QueueAuthority = option;
                plugin.SavePlannerOptions();
            }
            if (selected)
                ImGui.SetItemDefaultFocus();
        }

        UiGui.EndCombo();
    }

    private void DrawPlannerAccountFilterSelector(
        IReadOnlyList<DadRosterAccountOption> accountOptions,
        DadPresetPlannerOptions plannerOptions,
        string preview)
    {
        if (!UiGui.BeginCombo("Account filter", preview))
            return;

        var anySelected = plannerOptions.IncludedAccountKeys.Count == 0;
        if (UiGui.Selectable("Any account", anySelected, ImGuiSelectableFlags.DontClosePopups))
        {
            plannerOptions.IncludedAccountKeys.Clear();
            plugin.SavePlannerOptions();
        }
        if (anySelected)
            ImGui.SetItemDefaultFocus();

        foreach (var option in accountOptions)
        {
            var selected = plannerOptions.IncludedAccountKeys.Any(key =>
                string.Equals(key.Value, option.AccountKey.Value, StringComparison.OrdinalIgnoreCase));
            var label = $"{FormatRosterAccountOption(option)} ({option.AssignedCharacterCount})";
            if (UiGui.Selectable(label, selected, ImGuiSelectableFlags.DontClosePopups))
            {
                TogglePlannerAccountFilter(plannerOptions, option.AccountKey);
                plugin.SavePlannerOptions();
            }
        }

        UiGui.EndCombo();
    }

    private static void TogglePlannerAccountFilter(DadPresetPlannerOptions plannerOptions, DadAccountKey accountKey)
    {
        var existingIndex = plannerOptions.IncludedAccountKeys.FindIndex(key =>
            string.Equals(key.Value, accountKey.Value, StringComparison.OrdinalIgnoreCase));
        if (existingIndex >= 0)
            plannerOptions.IncludedAccountKeys.RemoveAt(existingIndex);
        else
            plannerOptions.IncludedAccountKeys.Add(accountKey);
    }

    private static string BuildLaunchProfileEditableSignature(DadLaunchProfile profile)
        => $"{profile.DisplayName}\n{profile.AccountKey.Value}\n{profile.TimeoutSeconds.ToString(CultureInfo.InvariantCulture)}";

    private static string BuildPlannerStopPolicySignature(DadRunStopPolicy stopPolicy)
        => $"{stopPolicy.Mode}\n{stopPolicy.AfterRuns.ToString(CultureInfo.InvariantCulture)}\n{stopPolicy.TargetLevel.ToString(CultureInfo.InvariantCulture)}\n{stopPolicy.SafetyCap.ToString(CultureInfo.InvariantCulture)}\n{stopPolicy.StopItemId.ToString(CultureInfo.InvariantCulture)}\n{stopPolicy.StopItemTargetCount.ToString(CultureInfo.InvariantCulture)}";

    private static string BuildPlannerRawDutyFallbackSignature(DadPresetPlannerOptions plannerOptions)
        => $"{plannerOptions.DutyContentFinderConditionId.ToString(CultureInfo.InvariantCulture)}\n{plannerOptions.DutyDisplayName}";

    private static string BuildPlannerGroupScheduleSignature(DadPlannerGroup group)
        => $"{group.SchedulePriority.ToString(CultureInfo.InvariantCulture)}\n{group.ScheduleCadenceHours.ToString(CultureInfo.InvariantCulture)}\n{group.ScheduleRequester}\n{group.MapRunTemplate}";

    private static string FormatDutyIpcStatus(DadDutyIpcStatus dutyIpc)
    {
        var state = (dutyIpc.Registered ? "IPC registered" : dutyIpc.RegistrationState) + " | " + dutyIpc.SessionState;
        var territory = dutyIpc.LastTerritoryType == 0 ? "(none)" : dutyIpc.LastTerritoryType.ToString(UiText.Current.Culture);
        var runId = string.IsNullOrWhiteSpace(dutyIpc.LastRunId) ? "(none)" : dutyIpc.LastRunId;
        var failure = string.IsNullOrWhiteSpace(dutyIpc.LastFailure) ? "(none)" : dutyIpc.LastFailure;
        var cleanupUtc = dutyIpc.LastCleanupUtc?.ToString("O") ?? "(never)";
        var cleanupFailed = dutyIpc.LastCleanupFailedCommands.Count == 0
            ? "(none)"
            : string.Join(", ", dutyIpc.LastCleanupFailedCommands);
        return $"{state} | territory {territory} | mode {dutyIpc.LastMode} | bareMode {dutyIpc.LastBareMode} | run {runId} | failure {failure} | cleanup {dutyIpc.LastCleanupResult} @ {cleanupUtc} | cleanup failed {cleanupFailed}";
    }

    private string FormatAccount(DadAcquiredCharacter character)
    {
        if (!string.IsNullOrWhiteSpace(character.AccountAlias) && !string.IsNullOrWhiteSpace(character.AccountId))
            return FormatOperatorAccountLabel(character.AccountAlias, character.AccountId);

        if (!string.IsNullOrWhiteSpace(character.AccountAlias))
            return FormatOperatorAccountLabel(character.AccountAlias, string.Empty);

        return string.IsNullOrWhiteSpace(character.AccountId) ? "-" : FormatOperatorAccountLabel("Account", character.AccountId);
    }
}
