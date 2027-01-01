using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WindowAnchor.Services;

/// <summary>Runs the approved browser, existing-window, launch, and final minimize mutations.</summary>
internal sealed class RestoreBrowserAndLaunchPhase
{
    private readonly IWindowMutation _windowMutation;
    private readonly IRestoreProcessLauncher _processLauncher;
    private readonly IRestoreResourceBoundary _resources;
    private readonly IBrowserSessionConnector? _browserConnector;
    private readonly IExplorerTabSessionRestorer _explorerTabs;
    private readonly RestoreWindowRevalidator _revalidator;
    private readonly IVirtualDesktopAssociation _virtualDesktops;

    internal RestoreBrowserAndLaunchPhase(
        IWindowMutation windowMutation,
        IRestoreProcessLauncher processLauncher,
        IRestoreResourceBoundary resources,
        IBrowserSessionConnector? browserConnector,
        IExplorerTabSessionRestorer explorerTabs,
        RestoreWindowRevalidator revalidator,
        IVirtualDesktopAssociation virtualDesktops)
    {
        _windowMutation = windowMutation;
        _processLauncher = processLauncher;
        _resources = resources;
        _browserConnector = browserConnector;
        _explorerTabs = explorerTabs;
        _revalidator = revalidator;
        _virtualDesktops = virtualDesktops;
    }

    internal async Task<bool> RestoreBrowserSessionsAsync(
        RestoreExecutionContext context,
        CancellationToken cancellationToken,
        IProgress<RestoreProgressReport>? progress)
    {
        foreach (IndexedRestoreAction item in context.IndexedActions.Where(item =>
                     item.Action.Kind == RestoreActionKind.RestoreBrowserSession))
        {
            if (cancellationToken.IsCancellationRequested)
            {
                context.Results[item.Index] = RestoreExecutionSupport.Result(
                    item,
                    RestoreExecutionActionStatus.Cancelled,
                    staleReason: null,
                    "Browser-session restoration was cancelled.");
                return false;
            }
            progress?.Report(new RestoreProgressReport(
                RestoreProgressStage.CapturingBrowserSession,
                "Restoring browser session",
                "Waiting for the browser connector."));
            context.BrowserSessionSucceeded = await ExecuteBrowserActionAsync(
                context,
                item,
                cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
                return false;
        }
        return true;
    }

    /// <summary>
    /// When a browser was closed initially, the first browser-session call marks the action Stale
    /// before the fallback launches the browser. Once that newly launched browser becomes ready,
    /// wait briefly for its connector pipe to come online and retry the browser-session restore.
    /// </summary>
    internal async Task<bool> RetryUnavailableBrowserSessionsAsync(
        RestoreExecutionContext context,
        CancellationToken cancellationToken,
        IProgress<RestoreProgressReport>? progress)
    {
        if (_browserConnector is null || context.BrowserSessionSucceeded == true || context.Plan.BrowserSessions.Count == 0)
            return true;

        IndexedRestoreAction[] staleBrowserActions = context.IndexedActions
            .Where(item => item.Action.Kind == RestoreActionKind.RestoreBrowserSession &&
                           context.Results.TryGetValue(item.Index, out RestoreExecutionActionResult? r) &&
                           r.Status == RestoreExecutionActionStatus.Stale &&
                           r.StaleReason == RestorePlanStaleReason.BrowserSessionUnavailable)
            .ToArray();
        if (staleBrowserActions.Length == 0)
            return true;

        // Only wait/retry when a fallback launch actually started a browser process.
        bool launchedBrowserFallback = context.IndexedActions.Any(item =>
            item.Action.Condition == RestoreActionCondition.BrowserSessionUnavailable &&
            RestoreExecutionSupport.IsLaunch(item.Action.Kind) &&
            context.Results.TryGetValue(item.Index, out RestoreExecutionActionResult? r) &&
            r.Status == RestoreExecutionActionStatus.Succeeded);
        if (!launchedBrowserFallback)
            return true;

        string[] browsers = context.Plan.BrowserSessions
            .Select(session => session.Browser)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        // Fast-exit when the connector doesn't report live availability (e.g., unit-test fakes)
        // or when no native host is registered for the browser.
        bool anyAvailable = browsers.Any(browser => _browserConnector.IsConnectorAvailable(browser));
        if (!anyAvailable && !browsers.Any(browser => _browserConnector.CanWaitForConnector(browser)))
            return true;

        TimeSpan waitBudget = TimeSpan.FromSeconds(10);
        TimeSpan pollInterval = TimeSpan.FromMilliseconds(250);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        if (!anyAvailable)
        {
            progress?.Report(new RestoreProgressReport(
                RestoreProgressStage.RestoringBrowserSession,
                "Waiting for browser connector",
                "Waiting for the browser extension to connect after launch."));
            while (elapsed.Elapsed < waitBudget)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    await Task.Delay(pollInterval, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return false;
                }
                if (browsers.Any(browser => _browserConnector.IsConnectorAvailable(browser)))
                {
                    anyAvailable = true;
                    break;
                }
            }
        }

        if (!anyAvailable)
            return true;

        foreach (IndexedRestoreAction item in staleBrowserActions)
        {
            if (cancellationToken.IsCancellationRequested)
                return false;
            progress?.Report(new RestoreProgressReport(
                RestoreProgressStage.RestoringBrowserSession,
                "Restoring saved browser tabs",
                "Sending saved tabs to the browser connector."));
            context.BrowserSessionSucceeded = await ExecuteBrowserActionAsync(
                context,
                item,
                cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
                return false;
        }
        return true;
    }

    internal void RestoreExistingWindows(RestoreExecutionContext context)
    {
        foreach (IndexedRestoreAction item in context.IndexedActions.Where(item =>
                     item.Action.Kind == RestoreActionKind.RestoreExistingWindow))
        {
            ExecuteWindowAction(context, item);
        }
    }

    internal void EnsureVirtualDesktopTopology(
        RestoreExecutionContext context,
        IProgress<RestoreProgressReport>? progress)
    {
        if (!context.Plan.VirtualDesktopAssociationEnabled || context.Plan.VirtualDesktops.Count == 0)
            return;
        progress?.Report(new RestoreProgressReport(
            RestoreProgressStage.MovingVirtualDesktops,
            "Preparing virtual desktops",
            "Creating any missing desktops before applications launch."));
        VirtualDesktopTopologyResult result = _virtualDesktops.EnsureTopology(context.Plan.VirtualDesktops);
        if (result.Status == VirtualDesktopAssociationStatus.Available)
        {
            foreach ((Guid saved, Guid actual) in result.DesktopMap)
                context.VirtualDesktopMap[saved] = actual;
            AppLogger.Info("restore.virtual_desktop_topology_ready", result.Message,
                LogField.Public("savedDesktopCount", context.Plan.VirtualDesktops.Count),
                LogField.Public("createdDesktopCount", result.CreatedDesktopCount));
        }
        else
        {
            AppLogger.Warn("restore.virtual_desktop_topology_unavailable",
                "Could not recreate the saved virtual desktop topology",
                fields: [LogField.Public("status", result.Status),
                    LogField.Public("detail", result.Message)]);
        }
    }

    internal void LaunchApplications(
        RestoreExecutionContext context,
        IProgress<RestoreProgressReport>? progress)
    {
        IndexedRestoreAction[] launchActions = context.IndexedActions
            .Where(item => RestoreExecutionSupport.IsLaunch(item.Action.Kind))
            .ToArray();
        int launchIndex = 0;
        foreach (IndexedRestoreAction item in launchActions)
        {
            launchIndex++;
            RestorePlanEntry? launchEntry = item.Action.EntryIndex is int entryIndex
                ? context.Plan.Entries.FirstOrDefault(entry => entry.EntryIndex == entryIndex)
                : null;
            progress?.Report(new RestoreProgressReport(
                RestoreProgressStage.LaunchingApplications,
                launchEntry is null
                    ? "Launching applications"
                    : $"Launching {RestoreExecutionSupport.EntryDisplayName(launchEntry)}",
                launchEntry?.SavedIdentity.Title ?? "",
                launchIndex,
                launchActions.Length));
            if (item.Action.Condition == RestoreActionCondition.BrowserSessionUnavailable &&
                context.BrowserSessionSucceeded == true)
            {
                context.Results[item.Index] = RestoreExecutionSupport.Result(
                    item,
                    RestoreExecutionActionStatus.Skipped,
                    staleReason: null,
                    "The browser-session action succeeded, so its approved fallback was not needed.");
                continue;
            }

            ExecuteLaunchAction(context, item);
        }
    }

    internal void MinimizeOtherWindows(RestoreExecutionContext context)
    {
        foreach (IndexedRestoreAction item in context.IndexedActions.Where(item =>
                     item.Action.Kind == RestoreActionKind.MinimizeOtherWindows))
        {
            var keep = new HashSet<IntPtr>(context.AssignedHwnds);
            keep.UnionWith(context.Plan.ProtectedWindowHandles.Select(handle => new IntPtr(handle)));
            _windowMutation.MinimizeUserWindowsExcept(
                WindowCandidatePolicy.MinimizeCandidate,
                keep);
            context.Results[item.Index] = RestoreExecutionSupport.Result(
                item,
                RestoreExecutionActionStatus.Succeeded,
                staleReason: null,
                "Minimized windows outside the final approved assignment set.");
        }
    }

    internal bool MoveWindowsToVirtualDesktops(
        RestoreExecutionContext context,
        CancellationToken cancellationToken,
        IProgress<RestoreProgressReport>? progress)
    {
        IndexedRestoreAction[] actions = context.IndexedActions.Where(item =>
            item.Action.Kind == RestoreActionKind.MoveWindowToVirtualDesktop).ToArray();
        for (int index = 0; index < actions.Length; index++)
        {
            if (cancellationToken.IsCancellationRequested)
                return false;
            IndexedRestoreAction item = actions[index];
            progress?.Report(new RestoreProgressReport(
                RestoreProgressStage.MovingVirtualDesktops,
                $"Associating virtual desktop ({index + 1}/{actions.Length})"));
            if (item.Action.EntryIndex is not int entryIndex ||
                !context.Entries.TryGetValue(entryIndex, out RestoreEntryExecutionState? state) ||
                !Guid.TryParse(item.Action.Target, out Guid desktopId))
            {
                context.Results[item.Index] = RestoreExecutionSupport.Result(
                    item, RestoreExecutionActionStatus.Skipped, null,
                    "Virtual-desktop association was unavailable because the approved action was incomplete.");
                continue;
            }

            long? assignedHandle = state.AssignedWindowHandle ?? item.Action.WindowHandle;
            if (assignedHandle is not long handle)
            {
                context.Results[item.Index] = RestoreExecutionSupport.Result(
                    item, RestoreExecutionActionStatus.Skipped, null,
                    "No existing or newly launched window was assigned for virtual-desktop placement.");
                continue;
            }
            if (context.VirtualDesktopMap.TryGetValue(desktopId, out Guid mappedDesktopId))
                desktopId = mappedDesktopId;

            uint expectedPid = state.PlanEntry.SelectedMatch?.ProcessId ?? 0;
            if (_revalidator.Revalidate(state.PlanEntry, new IntPtr(handle), expectedPid) is not null)
            {
                context.Results[item.Index] = RestoreExecutionSupport.Result(
                    item, RestoreExecutionActionStatus.Skipped, null,
                    "The matched window changed before its optional virtual-desktop association; it was left accessible.");
                continue;
            }

            VirtualDesktopMoveResult result = _virtualDesktops.TryMoveWindowToDesktop(
                new IntPtr(handle), desktopId);
            context.AssignedHwnds.Add(new IntPtr(handle));
            state.AssignedWindowHandle = handle;
            if (state.Status == RestoreExecutionEntryStatus.Pending)
                state.Status = RestoreExecutionEntryStatus.Restored;
            context.Results[item.Index] = RestoreExecutionSupport.Result(
                item,
                result.Status == VirtualDesktopAssociationStatus.Available
                    ? RestoreExecutionActionStatus.Succeeded
                    : RestoreExecutionActionStatus.Skipped,
                null,
                result.Status == VirtualDesktopAssociationStatus.Available
                    ? "Moved the matched window to its saved virtual desktop."
                    : $"The saved virtual desktop move was unavailable; the window was left accessible. {result.Message}".Trim());
        }
        return true;
    }

    internal async Task<bool> RestoreExplorerTabsAsync(
        RestoreExecutionContext context,
        CancellationToken cancellationToken,
        IProgress<RestoreProgressReport>? progress)
    {
        IndexedRestoreAction[] actions = context.IndexedActions
            .Where(item => item.Action.Kind == RestoreActionKind.RestoreExplorerTabs &&
                !context.Results.ContainsKey(item.Index))
            .ToArray();
        for (int actionIndex = 0; actionIndex < actions.Length; actionIndex++)
        {
            IndexedRestoreAction item = actions[actionIndex];
            if (item.Action.EntryIndex is not int entryIndex ||
                !context.Entries.TryGetValue(entryIndex, out RestoreEntryExecutionState? state) ||
                state.PlanEntry.ExplorerSession is not { } session)
            {
                context.Results[item.Index] = RestoreExecutionSupport.Result(
                    item,
                    RestoreExecutionActionStatus.Failed,
                    staleReason: null,
                    "The approved File Explorer tab action is incomplete.");
                continue;
            }

            long? handle = state.AssignedWindowHandle ?? item.Action.WindowHandle;
            if (handle is null)
            {
                state.Status = RestoreExecutionEntryStatus.Failed;
                state.Explanation = "The target File Explorer window did not become ready.";
                context.Results[item.Index] = RestoreExecutionSupport.Result(
                    item,
                    RestoreExecutionActionStatus.Failed,
                    staleReason: null,
                    state.Explanation);
                continue;
            }

            uint expectedPid = state.PlanEntry.SelectedMatch?.WindowHandle == handle
                ? state.PlanEntry.SelectedMatch.ProcessId
                : 0;
            RestorePlanStaleReason? stale = _revalidator.Revalidate(
                state.PlanEntry,
                new IntPtr(handle.Value),
                expectedPid);
            if (stale is not null)
            {
                RestoreExecutionSupport.MarkStale(item, state, context.Results, stale.Value);
                continue;
            }

            progress?.Report(new RestoreProgressReport(
                RestoreProgressStage.RestoringExplorerTabs,
                $"Restoring File Explorer tabs ({actionIndex + 1}/{actions.Length})",
                $"{session.TabPaths.Count} saved tabs",
                actionIndex + 1,
                actions.Length));
            try
            {
                ExplorerTabRestoreResult result = await _explorerTabs.RestoreAsync(
                    new IntPtr(handle.Value),
                    session,
                    cancellationToken).ConfigureAwait(false);
                bool succeeded = result.Succeeded;
                state.Status = succeeded
                    ? RestoreExecutionEntryStatus.Restored
                    : RestoreExecutionEntryStatus.Failed;
                state.AssignedWindowHandle = handle;
                context.AssignedHwnds.Add(new IntPtr(handle.Value));
                state.Explanation = succeeded
                    ? $"Restored {session.TabPaths.Count} saved File Explorer tabs."
                    : $"Restored {result.OpenedTabCount} File Explorer tabs; " +
                      $"{result.FailedTabCount} could not be restored.";
                context.Results[item.Index] = RestoreExecutionSupport.Result(
                    item,
                    succeeded
                        ? RestoreExecutionActionStatus.Succeeded
                        : RestoreExecutionActionStatus.Failed,
                    staleReason: null,
                    state.Explanation,
                    handle);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                state.Status = RestoreExecutionEntryStatus.Cancelled;
                state.Explanation = "File Explorer tab restoration was cancelled.";
                context.Results[item.Index] = RestoreExecutionSupport.Result(
                    item,
                    RestoreExecutionActionStatus.Cancelled,
                    staleReason: null,
                    state.Explanation,
                    handle);
                return false;
            }
            catch (Exception ex)
            {
                state.Status = RestoreExecutionEntryStatus.Failed;
                state.Explanation = $"File Explorer tab restoration failed ({ex.GetType().Name}).";
                context.Results[item.Index] = RestoreExecutionSupport.Result(
                    item,
                    RestoreExecutionActionStatus.Failed,
                    staleReason: null,
                    state.Explanation,
                    handle);
            }
        }
        return true;
    }

    private async Task<bool> ExecuteBrowserActionAsync(
        RestoreExecutionContext context,
        IndexedRestoreAction item,
        CancellationToken cancellationToken)
    {
        if (_browserConnector is null)
        {
            context.Results[item.Index] = RestoreExecutionSupport.Result(
                item,
                RestoreExecutionActionStatus.Stale,
                RestorePlanStaleReason.BrowserSessionUnavailable,
                "The approved browser-session connector is no longer available.");
            return false;
        }

        try
        {
            bool restored = await _browserConnector.RestoreAsync(
                context.Plan.WorkspaceName,
                context.Plan.BrowserSessions.Select(RestoreExecutionSupport.ToBrowserSession).ToList(),
                cancellationToken).ConfigureAwait(false);
            context.Results[item.Index] = RestoreExecutionSupport.Result(
                item,
                restored ? RestoreExecutionActionStatus.Succeeded : RestoreExecutionActionStatus.Stale,
                restored ? null : RestorePlanStaleReason.BrowserSessionUnavailable,
                restored
                    ? "Requested restoration through the approved browser-session action."
                    : "Browser-session restoration became unavailable; approved fallbacks remain eligible.");
            return restored;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            context.Results[item.Index] = RestoreExecutionSupport.Result(
                item,
                RestoreExecutionActionStatus.Cancelled,
                staleReason: null,
                "Browser-session restoration was cancelled.");
            return false;
        }
        catch (Exception ex)
        {
            context.Results[item.Index] = RestoreExecutionSupport.Result(
                item,
                RestoreExecutionActionStatus.Failed,
                staleReason: null,
                $"Browser-session restoration failed ({ex.GetType().Name}); approved fallbacks remain eligible.");
            return false;
        }
    }

    private void ExecuteWindowAction(
        RestoreExecutionContext context,
        IndexedRestoreAction item)
    {
        if (item.Action.EntryIndex is not int entryIndex ||
            !context.Entries.TryGetValue(entryIndex, out RestoreEntryExecutionState? state) ||
            item.Action.WindowHandle is not long handle ||
            item.Action.TargetPlacement is null)
        {
            context.Results[item.Index] = RestoreExecutionSupport.Result(
                item,
                RestoreExecutionActionStatus.Failed,
                staleReason: null,
                "The approved window action is incomplete.");
            return;
        }

        uint expectedPid = state.PlanEntry.SelectedMatch?.ProcessId ?? 0;
        RestorePlanStaleReason? stale = _revalidator.Revalidate(
            state.PlanEntry,
            new IntPtr(handle),
            expectedPid);
        if (stale is not null)
        {
            RestoreExecutionSupport.MarkStale(item, state, context.Results, stale.Value);
            return;
        }

        _windowMutation.TryRestoreSingleWindow(
            new IntPtr(handle),
            RestoreExecutionSupport.ToWindowRecord(item.Action.TargetPlacement),
            out bool accessDenied);
        state.PlacementAccessDenied |= accessDenied;
        context.AssignedHwnds.Add(new IntPtr(handle));
        state.Status = RestoreExecutionEntryStatus.Restored;
        state.AssignedWindowHandle = handle;
        state.PlacementActionIndex = item.Index;
        state.Explanation = "Applied the approved placement to the revalidated live window.";
        context.Results[item.Index] = RestoreExecutionSupport.Result(
            item,
            RestoreExecutionActionStatus.Succeeded,
            staleReason: null,
            state.Explanation);
    }

    private bool ExecuteLaunchAction(
        RestoreExecutionContext context,
        IndexedRestoreAction item)
    {
        RestoreResourceValidation validation = _resources.Revalidate(item.Action);
        if (!validation.IsAvailable)
        {
            RestorePlanStaleReason reason = validation.Availability == RestoreResourceAvailability.Missing
                ? RestorePlanStaleReason.ResourceMissing
                : RestorePlanStaleReason.ResourceChanged;
            context.Results[item.Index] = RestoreExecutionSupport.Result(
                item,
                RestoreExecutionActionStatus.Stale,
                reason,
                validation.Explanation);
            if (item.Action.EntryIndex is int staleIndex &&
                context.Entries.TryGetValue(staleIndex, out RestoreEntryExecutionState? staleEntry))
            {
                staleEntry.Status = RestoreExecutionEntryStatus.Stale;
                staleEntry.Explanation = validation.Explanation;
            }
            return false;
        }

        try
        {
            _processLauncher.Launch(item.Action);
            context.Results[item.Index] = RestoreExecutionSupport.Result(
                item,
                RestoreExecutionActionStatus.Succeeded,
                staleReason: null,
                "Executed the approved launch action after resource revalidation.");
            if (item.Action.EntryIndex is int entryIndex &&
                context.Entries.TryGetValue(entryIndex, out RestoreEntryExecutionState? state) &&
                state.Status != RestoreExecutionEntryStatus.Restored)
            {
                state.Status = RestoreExecutionEntryStatus.LaunchRequested;
                state.Explanation = "The approved launch action was requested successfully.";
            }
            return true;
        }
        catch (Exception ex)
        {
            context.Results[item.Index] = RestoreExecutionSupport.Result(
                item,
                RestoreExecutionActionStatus.Failed,
                staleReason: null,
                $"The approved launch action failed ({ex.GetType().Name}).");
            if (item.Action.EntryIndex is int entryIndex &&
                context.Entries.TryGetValue(entryIndex, out RestoreEntryExecutionState? state) &&
                state.Status != RestoreExecutionEntryStatus.Restored)
            {
                state.Status = RestoreExecutionEntryStatus.Failed;
                state.Explanation = "The approved launch action failed.";
            }
            return false;
        }
    }
}
