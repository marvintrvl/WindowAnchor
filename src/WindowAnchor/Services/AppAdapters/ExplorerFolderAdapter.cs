using System;
using System.Linq;
using WindowAnchor.Models;

namespace WindowAnchor.Services;

internal sealed class ExplorerFolderAdapter : IAppAdapter
{
    public string Name => "explorer";
    public IAppReadinessStrategy? ReadinessStrategy => null;
    public IWindowPlacementVerificationStrategy? PlacementVerificationStrategy => null;

    public bool CanHandle(WindowRecord window) =>
        window.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrEmpty(window.FolderPath);

    public bool CanHandle(WorkspaceEntry entry) =>
        entry.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrEmpty(entry.Position.FolderPath);

    public WorkspaceEntry? TryCapture(AppAdapterCaptureContext context)
    {
        WorkspaceEntry entry = AppAdapterEntryFactory.CreateBaseEntry(context.Window);
        entry.FilePath = context.SaveFiles ? context.Window.FolderPath : null;
        entry.FileConfidence = context.SaveFiles ? 95 : 0;
        entry.FileSource = context.SaveFiles ? "EXPLORER_FOLDER" : "NONE";
        entry.LaunchArg = context.SaveFiles ? context.Window.FolderPath : null;
        if (context.SaveFiles)
        {
            entry.ExplorerTabPaths = context.Window.ExplorerTabPaths
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .ToList();
            if (entry.ExplorerTabPaths.Count == 0 &&
                !string.IsNullOrWhiteSpace(context.Window.FolderPath))
            {
                entry.ExplorerTabPaths.Add(context.Window.FolderPath);
            }
            entry.ExplorerActiveTabIndex = entry.ExplorerTabPaths.Count == 0
                ? 0
                : Math.Clamp(
                    context.Window.ExplorerActiveTabIndex,
                    0,
                    entry.ExplorerTabPaths.Count - 1);
        }
        return entry;
    }

    public SavedWindowIdentity EnrichIdentity(WorkspaceEntry entry, SavedWindowIdentity identity) =>
        identity with { AppAdapterIdentity = Name };

    public bool TryPlanLaunch(AppAdapterLaunchContext context, out RestoreLaunchDecision decision)
    {
        decision = null!;
        // Tab reconciliation can recover the other tabs even if the active folder has moved
        // or is a virtual Shell location that cannot be checked with Directory.Exists.
        if (context.Entry.ExplorerTabPaths.Count < 2 ||
            RestoreLaunchPlanner.GetResource(context.Resources, context.EntryIndex,
                RestoreResourceKind.LaunchTarget)?.Availability != RestoreResourceAvailability.Missing)
            return false;

        if (context.HasSelectedMatch)
        {
            decision = new RestoreLaunchDecision(
                RestoreLaunchRequirement.None("Restore the saved tabs in the matched Explorer window."),
                [], false, false, false, [], []);
            return true;
        }

        var executable = RestoreLaunchPlanner.GetResource(context.Resources, context.EntryIndex,
            RestoreResourceKind.Executable);
        if (executable?.Availability != RestoreResourceAvailability.Available)
            return false;

        decision = RestoreLaunchPlanner.Launch(context.EntryIndex, RestoreLaunchKind.Application,
            RestoreActionKind.LaunchApplication, executable.ResolvedTarget, "", false, executable.Availability,
            "Open File Explorer and restore the saved tabs individually.",
            LogSensitivity.Path, LogSensitivity.CommandLine, [], []);
        return true;
    }
}
