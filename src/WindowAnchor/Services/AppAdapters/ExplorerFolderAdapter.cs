using System;
using System.IO;
using System.Linq;
using WindowAnchor.Models;

namespace WindowAnchor.Services;

internal sealed class ExplorerFolderAdapter : IAppAdapter
{
    private const string NewWindowArgumentPrefix = "/new,\"";

    public string Name => "explorer";
    public IAppReadinessStrategy? ReadinessStrategy => null;
    public IWindowPlacementVerificationStrategy? PlacementVerificationStrategy => null;

    public bool CanHandle(WindowRecord window) =>
        window.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrEmpty(window.FolderPath);

    public bool CanHandle(WorkspaceEntry entry) =>
        entry.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase) &&
        (!string.IsNullOrEmpty(entry.Position.FolderPath) || GetNamespaceSessionStart(entry) is not null);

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

    internal static string? GetNamespaceSessionStart(WorkspaceEntry entry)
    {
        if (!entry.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
            return null;

        if (entry.ExplorerTabPaths.Any(ExplorerTabSessionService.IsShellLocation))
            return entry.ExplorerTabPaths[0];

        return entry.LaunchArg is { } location && ExplorerTabSessionService.IsShellLocation(location)
            ? location
            : null;
    }

    public bool TryPlanLaunch(AppAdapterLaunchContext context, out RestoreLaunchDecision decision)
    {
        decision = null!;
        bool namespaceSession = GetNamespaceSessionStart(context.Entry) is not null;
        RestoreResourceObservation? location = RestoreLaunchPlanner.GetResource(
            context.Resources, context.EntryIndex, namespaceSession
                ? RestoreResourceKind.ExplorerSessionStart
                : RestoreResourceKind.LaunchTarget);
        RestoreResourceObservation? executable = RestoreLaunchPlanner.GetResource(
            context.Resources, context.EntryIndex, RestoreResourceKind.Executable);

        // Start at the first saved tab so reconciliation can append tabs in saved order.
        if (namespaceSession && !context.HasSelectedMatch &&
            executable?.Availability == RestoreResourceAvailability.Available &&
            location?.Availability == RestoreResourceAvailability.Available &&
            TryGetNewWindowArguments(executable.ResolvedTarget,
                ExplorerTabSessionService.ToNavigationPath(location.ResolvedTarget)) is { } arguments)
        {
            decision = RestoreLaunchPlanner.Launch(context.EntryIndex, RestoreLaunchKind.Resource,
                RestoreActionKind.OpenResource, executable.ResolvedTarget, arguments, false, location.Availability,
                "Open a new File Explorer window at the first saved tab.",
                LogSensitivity.Path, LogSensitivity.CommandLine, [], []);
            return true;
        }

        // Tab reconciliation can recover the other tabs if the launch folder has moved.
        if (context.Entry.ExplorerTabPaths.Count < 2 ||
            (location?.Availability != RestoreResourceAvailability.Missing &&
             !(context.HasSelectedMatch && namespaceSession)))
            return false;

        if (context.HasSelectedMatch)
        {
            decision = new RestoreLaunchDecision(
                RestoreLaunchRequirement.None("Restore the saved tabs in the matched Explorer window."),
                [], false, false, false, [], []);
            return true;
        }

        if (executable?.Availability != RestoreResourceAvailability.Available)
            return false;

        decision = RestoreLaunchPlanner.Launch(context.EntryIndex, RestoreLaunchKind.Application,
            RestoreActionKind.LaunchApplication, executable.ResolvedTarget, "", false, executable.Availability,
            "Open File Explorer and restore the saved tabs individually.",
            LogSensitivity.Path, LogSensitivity.CommandLine, [], []);
        return true;
    }

    internal static string? GetNewWindowLocation(RestoreAction action)
    {
        if (action.Kind != RestoreActionKind.OpenResource || action.UseShellExecute ||
            action.Arguments.Length <= NewWindowArgumentPrefix.Length + 1 ||
            !action.Arguments.StartsWith(NewWindowArgumentPrefix, StringComparison.Ordinal) ||
            !action.Arguments.EndsWith('"'))
            return null;

        string location = action.Arguments[NewWindowArgumentPrefix.Length..^1];
        return TryGetNewWindowArguments(action.Target, location) is not null ? location : null;
    }

    private static string? TryGetNewWindowArguments(string executable, string location) =>
        string.Equals(Path.GetFileName(executable), "explorer.exe", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(location) && !location.Contains('"')
            ? $"{NewWindowArgumentPrefix}{location}\""
            : null;
}
