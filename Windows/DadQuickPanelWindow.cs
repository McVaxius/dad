using AethertekUI.Dalamud;
using AethertekUI;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
using dad.Models;

namespace dad.Windows;

public sealed class DadQuickPanelWindow : Window, IDisposable
{
    private readonly MaterialWindowMotion motion = new();
    private readonly MaterialWindowLock movementLock = new();
    private static readonly Vector2 MinimumWindowSize = new(430f, 250f);
    private readonly Plugin plugin;
    private Vector2? pendingPosition;
    private bool resetPositionConditionNextDraw;
    private string command = string.Empty;
    private string lastStatus = "Enter one registered slash command.";
    private int queuedCount;
    private int acceptedCount;
    private int rejectedCount;

    public DadQuickPanelWindow(Plugin plugin)
        : base("DAD Quick Commands###DadQuickCommands")
    {
        this.plugin = plugin;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = MinimumWindowSize,
            MaximumSize = new Vector2(900f, 900f),
        };
        Size = new Vector2(460f, 330f);
        SizeCondition = ImGuiCond.FirstUseEver;
        TitleBarButtons.Add(new()
        {
            Icon = FontAwesomeIcon.WindowMaximize, Priority = 0, IconOffset = new(2, 1),
            Click = button => { if (button == ImGuiMouseButton.Left) plugin.OpenMainUi(); },
            ShowTooltip = () => UiGui.SetTooltip("Open full DAD"),
        });
        TitleBarButtons.Add(new()
        {
            Icon = FontAwesomeIcon.Cog, Priority = -10, IconOffset = new(2, 1),
            Click = button => { if (button == ImGuiMouseButton.Left) plugin.OpenConfigUi(); },
            ShowTooltip = () => UiGui.SetTooltip("Settings"),
        });
    }

    public void Dispose()
    {
    }

    public void ResetToOrigin() => QueuePosition(new Vector2(1f, 1f));

    public void QueueRandomVisibleJump()
    {
        var viewport = ImGui.GetMainViewport();
        var minX = viewport.WorkPos.X + 1f;
        var minY = viewport.WorkPos.Y + 1f;
        var maxX = MathF.Max(minX, viewport.WorkPos.X + viewport.WorkSize.X - MinimumWindowSize.X - 24f);
        var maxY = MathF.Max(minY, viewport.WorkPos.Y + viewport.WorkSize.Y - MinimumWindowSize.Y - 24f);
        QueuePosition(new Vector2(
            minX + (float)Random.Shared.NextDouble() * MathF.Max(1f, maxX - minX),
            minY + (float)Random.Shared.NextDouble() * MathF.Max(1f, maxY - minY)));
    }

    public override void PreDraw()
    {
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
        motion.DrawChrome();
        plugin.DrawWindowBackdrop(this);
        using var structuralBackgrounds = MaterialSkin.StructuralBackgroundStyle();
        if (MaterialTheme.Current.IsLcars) MaterialLcars.Header(UiText.T(WindowName.Split("##", 2)[0]));
        UiGui.TitleWithButtons(WindowName.Split("##",2)[0],null,this);
        ApplyPendingPositionChange();
        var windowRootId = ImGui.GetID("");
        if (!plugin.Configuration.RunAsServerDad)
        {
            DrawClientReceiverGate(windowRootId);
            return;
        }

        var targets = GetConnectedClientTargets();
        var scale = MaterialTheme.Metrics.Scale;
        using var controls = MaterialControls.Push(MaterialControlContext.Toolbar);
        var spacing = ImGui.GetStyle().ItemSpacing;
        var sendId = $"Send to all ({targets.Count})";
        var sendLabel = UiText.F("Send to all ({0})", targets.Count);
        var sendWidth = MathF.Ceiling(Math.Max(148 * scale, UiGui.IconButtonWidth(sendId, sendLabel)));
        var inputWidth = ImGui.GetContentRegionAvail().X - sendWidth - spacing.X;
        var inline = ImGui.GetWindowWidth() > MinimumWindowSize.X * scale && inputWidth >= 210 * scale;
        DadUi.Caption("Registered slash command");
        if (ImGui.IsItemHovered())
            UiGui.SetTooltip("Send one registered slash command through DAD's authenticated coordinator route.");
        ImGui.SetNextItemWidth(inline ? inputWidth : -1);
        UiGui.InputText("##dad-quick-command", ref command, 256);
        var validation = ValidateCommand(command, out var submittedCommand);
        var invalid = !string.IsNullOrWhiteSpace(validation);
        if (ImGui.IsItemHovered() && invalid) UiGui.SetTooltip(validation);
        if (inline) ImGui.SameLine();
        ImGui.BeginDisabled(targets.Count == 0 || invalid);
        // Preserve the original dynamic English ID while measuring the translated button.
        if (DadUi.Button(sendId, DadUiTone.Accent, new Vector2(inline ? sendWidth : -1, 0)))
            SendToTargets(targets, submittedCommand);
        ImGui.EndDisabled();
        if (invalid && command.Length > 0) UiGui.TextDisabled(validation);

        var width = ImGui.GetContentRegionAvail().X;
        var height = ImGui.GetContentRegionAvail().Y;
        var dispatch = UiText.F("{0} queued | {1} accepted | {2} rejected", queuedCount, acceptedCount, rejectedCount)
            .Replace(" | ", " · ", StringComparison.Ordinal);
        var status = UiText.T(lastStatus);
        var padding = DadUi.CardPadding;
        var innerWidth = Math.Max(1, width - 2 * padding.X);
        var dispatchHeight = MaterialText.Measure(dispatch, wrapWidth: innerWidth).Y;
        using (UiText.Font(UiFontRole.Caption))
            dispatchHeight += MaterialText.Measure(status, wrapWidth: innerWidth).Y;
        var reservedFooter = MathF.Ceiling(dispatchHeight) + 4 * padding.Y + 3 * spacing.Y;

        if (DadUi.BeginCard("dad-quick-targets"))
        {
            var headingY = ImGui.GetCursorScreenPos().Y;
            DadUi.Heading("Connected Client DADs", string.Empty);
            if (targets.Count == 0)
                UiGui.TextDisabled("No connected Client DADs.");
            else
            {
                var headingHeight = ImGui.GetCursorScreenPos().Y - headingY;
                DrawTargets(targets, submittedCommand, invalid, windowRootId, height - reservedFooter - headingHeight);
            }
            DadUi.EndCard();
        }
        if (DadUi.BeginCard("dad-quick-dispatch"))
        {
            var tone = rejectedCount > 0 ? DadUi.Warning : acceptedCount > 0 ? DadUi.Success : DadUi.Muted;
            ImGui.PushStyleColor(ImGuiCol.Text, tone);
            UiGui.TextWrappedRaw(dispatch);
            ImGui.PopStyleColor();
            using (UiText.Font(UiFontRole.Caption))
                UiGui.TextWrappedRaw(status);
            DadUi.EndCard();
        }
    }

    private void DrawTargets(IReadOnlyList<DadParticipantSnapshot> targets, string submittedCommand, bool invalid,
        uint windowRootId, float availableHeight)
    {
        using var controls = MaterialControls.Push(MaterialControlContext.Dense);
        using var targetRows = MaterialTable.PushTightRows();
        var scale = MaterialTheme.Metrics.Scale;
        var sendWidth = MathF.Ceiling(Math.Max(75 * scale, DadUi.ButtonWidth("Send") * scale));
        var rowHeight = MathF.Ceiling(Math.Max((DadPresentation.Compact ? 23 : 26) * scale, ImGui.GetFrameHeight()));
        var listHeight = Math.Min(targets.Count * rowHeight + 1, Math.Max(1, availableHeight));
        if (!ImGui.BeginTable("dad-quick-target-list", 2,
                ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.NoSavedSettings,
                new Vector2(0, listHeight))) return;

        ImGui.TableSetupColumn("Character", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Send", ImGuiTableColumnFlags.WidthFixed, sendWidth);
        foreach (var target in targets)
        {
            ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight);
            ImGui.TableNextColumn();
            MaterialText.SingleLine(FormatTarget(target));
            ImGui.TableNextColumn();
            ImGui.BeginDisabled(invalid);
            ImGuiP.PushOverrideID(windowRootId);
            if (UiGui.Button($"Send##dad-quick-send-{target.WorkerSessionId.Value}", new Vector2(sendWidth, 0)))
                SendToTargets([target], submittedCommand);
            ImGui.PopID();
            ImGui.EndDisabled();
        }
        ImGui.EndTable();
    }

    private void DrawClientReceiverGate(uint windowRootId)
    {
        if (!DadUi.BeginCard("dad-quick-receiver")) return;
        var allow = plugin.Configuration.AllowRemoteCommandExecution;
        var status = allow ? "Receiver opted in" : "Receiver off";
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        DadUi.Heading("This Client DAD", string.Empty);
        var badgeWidth = DadUi.BadgeWidth(status) * MaterialTheme.Metrics.Scale;
        if (ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X + badgeWidth <= right)
        {
            ImGui.SameLine();
            ImGui.SetCursorScreenPos(new Vector2(right - badgeWidth, ImGui.GetCursorScreenPos().Y));
        }
        DadUi.Badge(status, allow ? DadUiTone.Success : DadUiTone.Neutral, stayInline: true);
        ImGuiP.PushOverrideID(windowRootId);
        using (UiText.Font(UiFontRole.Caption))
        {
            if (UiGui.Checkbox("Allow authenticated Coordinator registered commands", ref allow, wrap: true))
            {
                plugin.Configuration.AllowRemoteCommandExecution = allow;
                plugin.Configuration.Save();
            }
        }
        ImGui.PopID();
        ImGui.Separator();
        using (UiText.Font(UiFontRole.Caption))
            UiGui.TextWrapped("Coordinator commands require this opt-in. It covers quick-panel and configured character-load commands. Only one-line registered slash commands are accepted. Disabled DAD or Local-only mode still rejects remote mutation.");
        DadUi.EndCard();
    }

    private List<DadParticipantSnapshot> GetConnectedClientTargets()
        => plugin.TransportService.CurrentTransport.KnownParticipants
            .Where(participant =>
                !participant.IsLocalClient &&
                participant.WorkerRole == DadWorkerRole.ClientDad &&
                !participant.WorkerSessionId.IsEmpty &&
                plugin.TransportService.IsWorkerOnline(participant.WorkerSessionId))
            .DistinctBy(static participant => participant.WorkerSessionId.Value, StringComparer.OrdinalIgnoreCase)
            .OrderBy(static participant => participant.ActiveCharacterKey.Value, StringComparer.OrdinalIgnoreCase)
            .Select(static participant => participant.Clone())
            .ToList();

    private void SendToTargets(IReadOnlyList<DadParticipantSnapshot> targets, string submittedCommand)
    {
        var queuedNow = 0;
        foreach (var target in targets)
        {
            var request = new DadCharacterLoadCommandDto
            {
                AccountKey = target.ManagedAccountKey,
                CharacterKey = target.ActiveCharacterKey,
                Command = submittedCommand,
                DryRun = false,
            };
            var queued = plugin.TransportService.SendCharacterLoadCommand(
                target,
                request,
                result =>
                {
                    if (result.Accepted)
                        acceptedCount++;
                    else
                        rejectedCount++;
                    lastStatus = result.Accepted
                        ? "Latest Client DAD response: command accepted."
                        : $"Latest Client DAD response: {result.Summary}";
                },
                failure =>
                {
                    rejectedCount++;
                    lastStatus = $"Latest Client DAD response: {failure}";
                });
            if (queued)
            {
                queuedCount++;
                queuedNow++;
            }
            else
            {
                rejectedCount++;
                lastStatus = "A command was not queued because its Client DAD route is no longer available.";
            }
        }

        if (queuedNow > 0)
            lastStatus = $"Queued a command for {queuedNow} Client DAD(s); awaiting one acknowledgement from each.";
    }

    private string FormatTarget(DadParticipantSnapshot participant)
    {
        var character = participant.ActiveCharacterKey.IsEmpty
            ? UiText.T("(no loaded character)")
            : plugin.KrangleService.FormatCharacterKey(participant.ActiveCharacterKey.Value);
        var account = plugin.KrangleService.FormatAccountLabel(
            participant.ManagedAccountAlias,
            participant.ManagedAccountKey.Value);
        return $"{character} | {account}";
    }

    private static string ValidateCommand(string value, out string submittedCommand)
    {
        submittedCommand = value?.Trim() ?? string.Empty;
        if (submittedCommand.Length == 0)
            return "Enter a slash command.";
        if (submittedCommand.Length > 256)
            return "Command must be at most 256 characters.";
        if (submittedCommand[0] != '/')
            return "Command must start with /.";
        if (submittedCommand.Contains('\r') || submittedCommand.Contains('\n'))
            return "Command must be one line.";
        return string.Empty;
    }

    private void QueuePosition(Vector2 position)
    {
        pendingPosition = position;
        IsOpen = true;
    }

    private void ApplyPendingPositionChange()
    {
        if (pendingPosition.HasValue)
        {
            Position = pendingPosition.Value;
            PositionCondition = ImGuiCond.Always;
            pendingPosition = null;
            resetPositionConditionNextDraw = true;
        }
        else if (resetPositionConditionNextDraw)
        {
            PositionCondition = ImGuiCond.FirstUseEver;
            resetPositionConditionNextDraw = false;
        }
    }
}
