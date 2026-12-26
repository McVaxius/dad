using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using dad.Models;

namespace dad.Services;

public enum DadFrenRiderPluginState
{
    NotInstalled,
    InstalledNotLoaded,
    Loaded,
}

public sealed class DadCombatRotationService(
    Configuration configuration,
    IDalamudPluginInterface pluginInterface,
    IPluginLog log,
    Func<uint, uint>? dungeonScopeResolver)
{
    public DadCombatRotationService(Configuration configuration,
        IDalamudPluginInterface pluginInterface, IPluginLog log)
        : this(configuration, pluginInterface, log, null) { }

    private const string FrenRiderInternalName = "FrenRider";
    private const string FrenRiderDisplayName = "Fren Rider";

    public const string FrenRiderEnableCommand = "/fr on";
    public const string FrenRiderConfigureAndEnableChannel = "FrenRider.Dad.ConfigureAndEnable";
    internal const string AcquireDungeonRsrAggroChannel = "FrenRider.Dad.AcquireDungeonRsrAggro";
    internal const string ReleaseDungeonRsrAggroChannel = "FrenRider.Dad.ReleaseDungeonRsrAggro";
    public const string BossModRotationCommand = "/bmrai on";
    public const string GodModRotationCommand = "/gmai on";
    public const string AutoRotationCommand = "/rotation auto";

    private readonly DadFrenRiderEntryEnableGate frenRiderEntryEnableGate = new();
    private readonly ICallGateSubscriber<string, bool> frenRiderConfigureAndEnable =
        pluginInterface.GetIpcSubscriber<string, bool>(FrenRiderConfigureAndEnableChannel);
    private readonly ICallGateSubscriber<string, uint, bool> acquireDungeonRsrAggro =
        pluginInterface.GetIpcSubscriber<string, uint, bool>(AcquireDungeonRsrAggroChannel);
    private readonly ICallGateSubscriber<string, bool> releaseDungeonRsrAggro =
        pluginInterface.GetIpcSubscriber<string, bool>(ReleaseDungeonRsrAggroChannel);
    private readonly Func<uint, uint> resolveDungeonScope =
        dungeonScopeResolver ?? DadGameStateReader.GetFourPlayerDungeonContentFinderConditionId;
    private string dungeonRsrAggroAttemptRunId = string.Empty;
    private uint dungeonRsrAggroAttemptContentId;
    private string dungeonRsrAggroOwnedRunId = string.Empty;

    public DadCombatRotationMode CombatRotationMode => configuration.CombatRotationMode;

    public string MissingFrenRiderBlocker => "FrenRider is not loaded; Dad cannot enable FrenRider after duty entry.";

    public bool IsFrenRiderLoaded()
        => GetFrenRiderPluginState() == DadFrenRiderPluginState.Loaded;

    public DadFrenRiderPluginState GetFrenRiderPluginState()
    {
        try
        {
            var installed = false;
            foreach (var plugin in Plugin.PluginInterface.InstalledPlugins)
            {
                if (!string.Equals(plugin.InternalName, FrenRiderInternalName, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(plugin.Name, FrenRiderDisplayName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (plugin.IsLoaded)
                    return DadFrenRiderPluginState.Loaded;

                installed = true;
            }

            return installed
                ? DadFrenRiderPluginState.InstalledNotLoaded
                : DadFrenRiderPluginState.NotInstalled;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[dad][CombatRotation] Failed to inspect FrenRider plugin availability.");
            return DadFrenRiderPluginState.NotInstalled;
        }
    }

    internal DadFrenRiderEntryEnableStatus TryEnableFrenRiderAfterDutyEntry(
        string runId,
        DadModuleId moduleId,
        DateTime now,
        out string summary,
        uint expectedContentFinderConditionId = 0,
        bool enforceDungeonTargeting = true)
    {
        if (enforceDungeonTargeting)
            TryAcquireDungeonRsrAggro(runId, expectedContentFinderConditionId);
        var result = frenRiderEntryEnableGate.Apply(
            runId,
            FormatDutyOperation(moduleId),
            FrenRiderEnableCommand,
            now,
            () => SendCommand(FrenRiderEnableCommand),
            out summary);

        switch (result)
        {
            case DadFrenRiderEntryEnableStatus.Sent:
                log.Information("[dad][CombatRotation] {Summary}", summary);
                break;
            case DadFrenRiderEntryEnableStatus.PendingRetry:
                log.Debug("[dad][CombatRotation] {Summary}", summary);
                break;
            case DadFrenRiderEntryEnableStatus.Failed:
                log.Warning("[dad][CombatRotation] {Summary}", summary);
                break;
        }

        return result;
    }

    internal DadFrenRiderEntryEnableStatus TryEnableFrenRiderAfterGroupReady(
        string runId,
        DadModuleId moduleId,
        DateTime now,
        out string summary)
    {
        var result = frenRiderEntryEnableGate.ApplyAtBoundary(
            runId,
            FormatDutyOperation(moduleId),
            FrenRiderEnableCommand,
            "after exact group formation",
            now,
            () => SendCommand(FrenRiderEnableCommand),
            out summary);

        switch (result)
        {
            case DadFrenRiderEntryEnableStatus.Sent:
                log.Information("[dad][CombatRotation] {Summary}", summary);
                break;
            case DadFrenRiderEntryEnableStatus.PendingRetry:
                log.Debug("[dad][CombatRotation] {Summary}", summary);
                break;
            case DadFrenRiderEntryEnableStatus.Failed:
                log.Warning("[dad][CombatRotation] {Summary}", summary);
                break;
        }

        return result;
    }

    internal DadFrenRiderCommandResult TryConfigureAndEnableParticipant(string nameAtWorld)
    {
        try
        {
            if (frenRiderConfigureAndEnable.InvokeFunc(nameAtWorld))
                return DadFrenRiderCommandResult.Success();

            var failure = $"FrenRider rejected {FrenRiderConfigureAndEnableChannel} for '{nameAtWorld}'";
            log.Warning("[dad][CombatRotation] {Failure}.", failure);
            return DadFrenRiderCommandResult.Failure(failure);
        }
        catch (Exception ex)
        {
            var failure = $"{FrenRiderConfigureAndEnableChannel} failed for '{nameAtWorld}' ({ex.GetType().Name}: {ex.Message})";
            log.Warning(ex, "[dad][CombatRotation] {Failure}.", failure);
            return DadFrenRiderCommandResult.Failure(failure);
        }
    }

    internal DadFrenRiderCommandResult TryConfigureAndEnableDungeonParticipant(
        string nameAtWorld, string runId, uint expectedContentFinderConditionId)
    {
        TryAcquireDungeonRsrAggro(runId, expectedContentFinderConditionId);
        return TryConfigureAndEnableParticipant(nameAtWorld);
    }

    private void TryAcquireDungeonRsrAggro(string runId, uint expectedContentFinderConditionId)
    {
        if (string.IsNullOrWhiteSpace(runId))
            return;
        var contentId = resolveDungeonScope(expectedContentFinderConditionId);
        if (contentId == 0 || dungeonRsrAggroAttemptRunId == runId && dungeonRsrAggroAttemptContentId == contentId)
            return;
        dungeonRsrAggroAttemptRunId = runId;
        dungeonRsrAggroAttemptContentId = contentId;
        if (!string.IsNullOrEmpty(dungeonRsrAggroOwnedRunId) && dungeonRsrAggroOwnedRunId != runId)
        {
            log.Warning("[dad][CombatRotation] A different run still owns dungeon RSR targeting; its ownership is preserved.");
            return;
        }
        var priorOwner = dungeonRsrAggroOwnedRunId;
        // A thrown acknowledgement can follow acceptance. Keep the exact run for safe cleanup.
        dungeonRsrAggroOwnedRunId = runId;
        try
        {
            if (acquireDungeonRsrAggro.InvokeFunc(runId, contentId))
            {
                dungeonRsrAggroOwnedRunId = runId;
                log.Information("[dad][CombatRotation] FrenRider accepted run-owned dungeon RSR targeting; application retains its existing safety holds.");
            }
            else
            {
                dungeonRsrAggroOwnedRunId = priorOwner;
                log.Warning("[dad][CombatRotation] FrenRider did not accept dungeon RSR targeting ownership; its current engine and operating mode remain effective.");
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[dad][CombatRotation] Dungeon RSR targeting acquisition acknowledgement is unavailable; matching-run cleanup remains required and the existing FrenRider handoff is preserved.");
        }
    }

    internal bool ReleaseDungeonRsrAggro(string runId)
    {
        if (dungeonRsrAggroAttemptRunId == runId)
        {
            dungeonRsrAggroAttemptRunId = string.Empty;
            dungeonRsrAggroAttemptContentId = 0;
        }
        if (string.IsNullOrEmpty(dungeonRsrAggroOwnedRunId) || dungeonRsrAggroOwnedRunId != runId)
            return true;
        try
        {
            if (releaseDungeonRsrAggro.InvokeFunc(runId))
            {
                dungeonRsrAggroOwnedRunId = string.Empty;
                return true;
            }
            log.Warning("[dad][CombatRotation] FrenRider rejected matching-run dungeon RSR targeting release; restoration is unverified.");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[dad][CombatRotation] Matching-run dungeon RSR targeting release is unavailable; restoration is unverified.");
        }
        return false;
    }

    internal bool ReleaseOwnedDungeonRsrAggro()
        => ReleaseDungeonRsrAggro(dungeonRsrAggroOwnedRunId);

    public bool TryApplyDutySupportEntryMode(
        DadCombatRotationMode mode,
        string runId,
        out string summary,
        out bool shouldFailRun)
    {
        shouldFailRun = false;

        switch (mode)
        {
            case DadCombatRotationMode.UseFrenRider:
                var result = TryEnableFrenRiderAfterDutyEntry(
                    runId,
                    DadModuleId.DutySupport,
                    DateTime.UtcNow,
                    out summary);
                shouldFailRun = result == DadFrenRiderEntryEnableStatus.Failed;
                return result is DadFrenRiderEntryEnableStatus.Sent or DadFrenRiderEntryEnableStatus.AlreadySent;
            case DadCombatRotationMode.ForceCommands:
                return TryBootstrapForceCommands(out summary);
            case DadCombatRotationMode.DoNothing:
                summary = "Do Nothing mode selected; Dad sent no FrenRider, ADS, or rotation command after duty entry.";
                log.Information("[dad][CombatRotation] {Summary}", summary);
                return true;
            default:
                summary = $"Unknown combat rotation mode {mode}; Dad sent no entry command.";
                log.Warning("[dad][CombatRotation] {Summary}", summary);
                return true;
        }
    }

    private bool TryBootstrapForceCommands(out string summary)
    {
        if (!TryResolveBossModAiCommand(enabled: true, out var command, out summary))
        {
            log.Warning("[dad][CombatRotation] {Summary}", summary);
            return false;
        }

        if (TrySendCommand(command))
        {
            summary = $"Force Commands mode sent {command} after Duty Support entry.";
            log.Information(
                "[dad][CombatRotation] Sent Duty Support rotation bootstrap commands: {Commands}.",
                command);
            return true;
        }

        summary = $"Force Commands mode attempted rotation bootstrap; failed command: {command}.";
        log.Warning("[dad][CombatRotation] {Summary}", summary);
        return false;
    }

    internal bool TryResolveBossModAiCommand(bool enabled, out string command, out string failure)
    {
        command = string.Empty;
        try
        {
            var hosts = pluginInterface.InstalledPlugins.Where(plugin => plugin.IsLoaded &&
                (string.Equals(plugin.InternalName, "GodMod", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(plugin.InternalName, "BossModReborn", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(plugin.InternalName, "GmcBossMod", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(plugin.InternalName, "BossMod", StringComparison.OrdinalIgnoreCase)))
                .Select(plugin => plugin.InternalName).ToList();
            if (hosts.Count == 0)
            {
                var bundled = pluginInterface.GetIpcSubscriber<object?>("BMRVariantLoader.Suite.GetBundledBackend.v1");
                if (bundled?.HasFunction == true && bundled.InvokeFunc() != null)
                    hosts.Add("GmcBossMod");
            }
            if (hosts.Count != 1)
            {
                failure = hosts.Count == 0
                    ? "No compatible BossMod host is loaded; DAD sent no AI command."
                    : "Multiple BossMod hosts are loaded; DAD sent no AI command. Load only one native host.";
                return false;
            }
            var prefix = string.Equals(hosts[0], "GodMod", StringComparison.OrdinalIgnoreCase) ? "/gmai"
                : string.Equals(hosts[0], "BossMod", StringComparison.OrdinalIgnoreCase) ? "/vbmai" : "/bmrai";
            command = $"{prefix} {(enabled ? "on" : "off")}";
            failure = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            failure = "BossMod host availability could not be inspected; DAD sent no AI command.";
            log.Warning(ex, "[dad][CombatRotation] {Failure}", failure);
            return false;
        }
    }

    private bool TrySendCommand(string command)
        => SendCommand(command).Succeeded;

    private DadFrenRiderCommandResult SendCommand(string command)
    {
        try
        {
            if (Plugin.CommandManager.ProcessCommand(command))
                return DadFrenRiderCommandResult.Success();

            var failure = $"Command manager rejected {command}";
            log.Warning("[dad][CombatRotation] {Failure}.", failure);
            return DadFrenRiderCommandResult.Failure(failure);
        }
        catch (Exception ex)
        {
            var failure = $"Command threw while processing {command}: {ex.Message}";
            log.Warning(ex, "[dad][CombatRotation] {Failure}.", failure);
            return DadFrenRiderCommandResult.Failure(failure);
        }
    }

    private static string FormatDutyOperation(DadModuleId moduleId)
        => moduleId switch
        {
            DadModuleId.Duty => "a duty operation",
            DadModuleId.Msq => "an MSQ duty operation",
            DadModuleId.DutySupport => "a Duty Support operation",
            DadModuleId.Trust => "a Trust operation",
            DadModuleId.PremadeDuty => "a premade duty operation",
            DadModuleId.DailyMsq => "a Daily Roulette operation",
            DadModuleId.Blunderville => "a Blunderville operation",
            DadModuleId.Mogtome => "a MOGTOME duty operation",
            DadModuleId.Commendation => "a commendation duty operation",
            DadModuleId.Astrope => "an Astrope duty operation",
            DadModuleId.CustomDuty => "a custom duty operation",
            _ => "a Dad duty operation",
        };
}
