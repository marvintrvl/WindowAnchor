using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using WindowAnchor.Models;
using WindowAnchor.Services;

namespace WindowAnchor.UI;

/// <summary>Shared manual preview/approval workflow used by tray and settings commands.</summary>
internal static class RestorePlanPreviewWorkflow
{
    private static int _activeInteractiveRestore;
    private static RestoreProgressWindow? _activeProgressWindow;

    private static bool TryBeginInteractiveRestore()
    {
        if (Interlocked.CompareExchange(ref _activeInteractiveRestore, 1, 0) == 0)
            return true;

        _activeProgressWindow?.Dispatcher.BeginInvoke(() =>
        {
            if (_activeProgressWindow is { IsVisible: true } window)
                window.Activate();
        });
        return false;
    }

    private static void EndInteractiveRestore() =>
        Interlocked.Exchange(ref _activeInteractiveRestore, 0);

    internal static Task<RestoreExecutionResult?> RunWorkspaceDefaultAsync(
        LayoutCoordinator coordinator,
        WorkspaceSnapshot snapshot,
        Window? owner = null,
        CancellationToken cancellationToken = default)
    {
        RestoreMode mode = RestoreMode.FromWorkspace(snapshot);
        return mode.Kind == RestoreModeKind.ExactSwitch
            ? RunSwitchAsync(coordinator, snapshot, owner, cancellationToken)
            : RunAsync(coordinator, snapshot, mode, owner, cancellationToken);
    }

    internal static async Task<RestoreExecutionResult?> RunUndoAsync(
        LayoutCoordinator coordinator,
        Window? owner = null,
        CancellationToken cancellationToken = default)
    {
        RestoreProgressWindow progressWindow = CreateProgressWindow("previous desktop", isSwitch: false, owner, plan: null);
        RestoreExecutionResult? result = await RunWithProgressAsync(
            progressWindow,
            cancellationToken,
            (token, progress) => coordinator.UndoLastRestoreAsync(token, progress));
        if (RestoreDiagnosticsPresentationPolicy.ShouldShowFailureSummary(result) &&
            RestoreDiagnosticsReportStore.TryGetLatest(out RestoreDiagnosticsReport? report) &&
            report is not null)
        {
            await progressWindow.ShowFailureSummaryAsync(report, plan: null, "Undo Needs Attention");
        }
        else
        {
            progressWindow.CompleteAndClose();
        }
        return result;
    }

    internal static async Task<RestoreExecutionResult?> RunSwitchAsync(
        LayoutCoordinator coordinator,
        WorkspaceSnapshot snapshot,
        Window? owner = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(snapshot);

        if (!TryBeginInteractiveRestore())
            return null;
        try
        {
            return await RunCoreAsync(
                coordinator,
                snapshot,
                RestoreMode.ExactSwitch,
                isSwitch: true,
                owner,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            AppLogger.Error(
                "switch.preview_failed",
                "The workspace switch preview workflow failed",
                ex,
                LogField.Identifier("workspaceId", snapshot.WorkspaceId),
                LogField.Public("errorCategory", "switch_preview"));
            ShowMessage(
                owner,
                "WindowAnchor could not prepare or execute the workspace switch.",
                "Switch Workspace",
                MessageBoxImage.Warning);
            return null;
        }
        finally
        {
            EndInteractiveRestore();
        }
    }

    internal static async Task<RestoreExecutionResult?> RunAsync(
        LayoutCoordinator coordinator,
        WorkspaceSnapshot snapshot,
        RestoreMode mode,
        Window? owner = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(mode);

        if (!TryBeginInteractiveRestore())
            return null;
        try
        {
            return await RunCoreAsync(
                coordinator,
                snapshot,
                mode,
                isSwitch: false,
                owner,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            AppLogger.Error(
                "restore.preview_failed",
                "The restore preview workflow failed",
                ex,
                LogField.Identifier("workspaceId", snapshot.WorkspaceId),
                LogField.Public("errorCategory", "restore_preview"));
            ShowMessage(
                owner,
                "WindowAnchor could not prepare or execute the restore preview.",
                "Restore Preview",
                MessageBoxImage.Warning);
            return null;
        }
        finally
        {
            EndInteractiveRestore();
        }
    }

    private static async Task<RestoreExecutionResult?> RunCoreAsync(
        LayoutCoordinator coordinator,
        WorkspaceSnapshot snapshot,
        RestoreMode mode,
        bool isSwitch,
        Window? owner,
        CancellationToken cancellationToken)
    {
        RestorePlan preview = await Task.Run(
            () => coordinator.CreateRestorePlan(snapshot, mode),
            cancellationToken);
        RestorePlan approvedPlan = preview;
        IReadOnlyList<WindowMatchHint> approvedHints = Array.Empty<WindowMatchHint>();
        bool previewOnly = !isSwitch && mode.Kind == RestoreModeKind.PreviewOnly;
        if (previewOnly || RestorePreviewPolicy.ShouldShow(preview, coordinator.RestorePreviewEnabled))
        {
            Stopwatch preparationTimer = Stopwatch.StartNew();
            var dialog = new RestorePlanPreviewDialog(preview, isWorkspaceSwitch: isSwitch, snapshot.Monitors);
            preparationTimer.Stop();
            if (owner is not null)
                dialog.Owner = owner;
            bool approved = dialog.ShowDialog() == true && dialog.ApprovedPlan is not null;
            if (previewOnly || !approved)
                return null;
            approvedPlan = dialog.ApprovedPlan! with
            {
                PreviewPreparationDuration = preview.PreviewPreparationDuration +
                    preparationTimer.Elapsed
            };
            approvedHints = dialog.ApprovedMatchHints;
        }

        string failureTitle = isSwitch ? "Switch Needs Attention" : "Restore Needs Attention";
        RestorePlan currentPlan = approvedPlan;
        bool isFirstAttempt = true;

        while (true)
        {
            RestoreProgressWindow progressWindow = CreateProgressWindow(snapshot.Name, isSwitch, owner, currentPlan);
            RestoreExecutionResult? result = await RunWithProgressAsync<RestoreExecutionResult?>(
                progressWindow,
                cancellationToken,
                async (token, progress) => isSwitch
                    ? await coordinator.SwitchWorkspaceAsync(snapshot, currentPlan, token, progress)
                    : await coordinator.RestoreApprovedPlanAsync(snapshot, currentPlan, token, progress));

            if (isFirstAttempt && result?.Status == RestoreExecutionStatus.Completed)
                RememberApprovedMatches(coordinator, approvedHints);
            isFirstAttempt = false;

            if (result is null || !RestoreDiagnosticsPresentationPolicy.ShouldShowFailureSummary(result))
            {
                progressWindow.CompleteAndClose();
                return result;
            }

            RestoreDiagnosticsReport report = RestoreDiagnosticsReportBuilder.Build(currentPlan, result);
            RestoreDiagnosticsReportStore.Record(report);

            RestorePlan? retryPlan = BuildRetryPlan(currentPlan, result);
            bool canRetry = result.Status == RestoreExecutionStatus.StalePlan || retryPlan is not null;
            bool retryRequested = await progressWindow.ShowFailureSummaryAsync(
                report,
                currentPlan,
                failureTitle,
                canRetry);
            if (!retryRequested)
                return result;

            if (result.Status == RestoreExecutionStatus.StalePlan || isSwitch)
            {
                currentPlan = await Task.Run(
                    () => coordinator.CreateRestorePlan(snapshot, mode),
                    cancellationToken);
                if (!currentPlan.CanExecute || currentPlan.Actions.Count == 0)
                    return result;
            }
            else if (retryPlan is not null)
            {
                currentPlan = retryPlan;
            }
            else
            {
                return result;
            }
        }
    }

    private static RestoreProgressWindow CreateProgressWindow(
        string workspaceName,
        bool isSwitch,
        Window? owner,
        RestorePlan? plan) => new(workspaceName, isSwitch, owner, plan);

    private static RestorePlan? BuildRetryPlan(RestorePlan plan, RestoreExecutionResult result)
    {
        if (result.Status != RestoreExecutionStatus.CompletedWithFailures)
            return null;

        int[] failedIndexes = result.Entries
            .Where(entry => entry.Status is RestoreExecutionEntryStatus.Failed or RestoreExecutionEntryStatus.Stale)
            .Select(entry => entry.EntryIndex)
            .ToArray();
        if (failedIndexes.Length == 0)
            return null;

        int[] disabled = plan.Entries
            .Where(entry => !failedIndexes.Contains(entry.EntryIndex))
            .Select(entry => entry.EntryIndex)
            .ToArray();
        RestorePlan retryPlan = RestorePlanner.DeriveApprovedPlan(plan, disabled);
        return retryPlan.CanExecute && retryPlan.Actions.Count > 0 ? retryPlan : null;
    }

    private static void RememberApprovedMatches(
        LayoutCoordinator coordinator,
        IReadOnlyList<WindowMatchHint> hints)
    {
        foreach (WindowMatchHint hint in hints)
        {
            coordinator.RememberWindowMatch(
                hint.WorkspaceId,
                hint.EntryId,
                hint.Identity);
        }
    }

    private static async Task<T> RunWithProgressAsync<T>(
        RestoreProgressWindow progressWindow,
        CancellationToken cancellationToken,
        Func<CancellationToken, IProgress<RestoreProgressReport>, Task<T>> operation)
    {
        using var linkedCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _activeProgressWindow = progressWindow;
        progressWindow.CancelRequested += (_, _) => linkedCancellation.Cancel();
        var progress = new Progress<RestoreProgressReport>(progressWindow.ApplyReport);
        progressWindow.ScheduleShow();
        try
        {
            return await operation(linkedCancellation.Token, progress);
        }
        finally
        {
            if (ReferenceEquals(_activeProgressWindow, progressWindow))
                _activeProgressWindow = null;
        }
    }

    private static void ShowMessage(
        Window? owner,
        string message,
        string title,
        MessageBoxImage image)
    {
        if (owner is null)
            MessageBox.Show(message, title, MessageBoxButton.OK, image);
        else
            MessageBox.Show(owner, message, title, MessageBoxButton.OK, image);
    }
}
