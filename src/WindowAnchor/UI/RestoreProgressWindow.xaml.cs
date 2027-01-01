using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using WindowAnchor.Services;

namespace WindowAnchor.UI;

/// <summary>
/// Non-modal, delayed-show progress window for restore and switch transactions.
/// Transitions in place to a compact summary when attention is required so failures do not
/// pop up a separate chromeless diagnostics dialog.
/// </summary>
internal sealed partial class RestoreProgressWindow : FluentWindow
{
    private static readonly TimeSpan ShowDelay = TimeSpan.FromMilliseconds(280);

    private readonly DispatcherTimer _elapsedTimer;
    private readonly DispatcherTimer _showDelayTimer;
    private readonly Stopwatch _operationTimer = Stopwatch.StartNew();
    private readonly Stopwatch _sinceLastReport = Stopwatch.StartNew();
    private TimeSpan? _reportedElapsed;
    private TimeSpan? _reportedTimeout;
    private bool _operationActive = true;
    private bool _showingSummary;
    private bool _cancelRequested;
    private bool _contentRendered;
    private bool _closeWhenRendered;
    private bool _showScheduled;
    private RestoreDiagnosticsReport? _diagnosticsReport;
    private bool _retryAvailable;
    private TaskCompletionSource<bool>? _summaryDismissed;

    internal sealed record AppRowItem(string DisplayName, string StatusLabel);

    internal sealed record SummaryEntryItem(string DisplayName, string StatusLabel, string Reason);

    internal RestoreProgressWindow(
        string workspaceName,
        bool isSwitch,
        Window? owner = null,
        RestorePlan? plan = null)
    {
        InitializeComponent();

        Owner = owner;
        WindowStartupLocation = owner is null
            ? WindowStartupLocation.CenterScreen
            : WindowStartupLocation.CenterOwner;

        string title = isSwitch ? "Switching Workspace" : "Restoring Workspace";
        Title = $"{title}…";
        WindowTitleBar.Title = title;
        HeaderText.Text = $"{(isSwitch ? "Switching to" : "Restoring")} “{workspaceName}”…";

        if (plan is not null && plan.Entries.Count > 0)
        {
            AppRowItem[] items = plan.Entries
                .Where(entry => entry.Outcome is not (RestorePlanEntryOutcome.Excluded or RestorePlanEntryOutcome.Cancelled))
                .Select(entry => new AppRowItem(
                    FriendlyEntryName(entry),
                    entry.Outcome == RestorePlanEntryOutcome.Blocked ? "Blocked" : "Queued"))
                .ToArray();
            if (items.Length > 0)
            {
                ProgressAppsList.ItemsSource = items;
                AppsListBorder.Visibility = Visibility.Visible;
            }
        }

        ContentRendered += OnContentRendered;
        Closing += OnClosing;
        Closed += OnClosed;

        _elapsedTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _elapsedTimer.Tick += (_, _) => RefreshElapsedText();

        _showDelayTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = ShowDelay
        };
        _showDelayTimer.Tick += (_, _) =>
        {
            _showDelayTimer.Stop();
            if ((_operationActive || _showingSummary) && !IsVisible && !_closeWhenRendered)
            {
                _elapsedTimer.Start();
                Show();
            }
        };
    }

    internal event EventHandler? CancelRequested;

    /// <summary>
    /// Defers displaying the progress window slightly so sub-300 ms restores never flash.
    /// </summary>
    internal void ScheduleShow()
    {
        if (_showScheduled || IsVisible || !_operationActive)
            return;
        _showScheduled = true;
        _showDelayTimer.Start();
    }

    internal void ApplyReport(RestoreProgressReport report)
    {
        if (!_operationActive || _showingSummary)
            return;

        if (report.Total > 0)
        {
            OverallProgressBar.IsIndeterminate = false;
            OverallProgressBar.Value = Math.Clamp((double)report.Current / report.Total * 100.0, 0, 100);
            CounterText.Text = $"{report.Current} / {report.Total}";
        }
        else
        {
            OverallProgressBar.IsIndeterminate = true;
            CounterText.Text = "";
        }

        MessageText.Text = report.Message;
        DetailText.Text = report.Detail;
        _reportedElapsed = report.Elapsed;
        _reportedTimeout = report.Timeout;
        _sinceLastReport.Restart();
        RefreshElapsedText();
    }

    /// <summary>
    /// Transitions this window in place to a compact failure/partial-restore summary and returns
    /// true if the user clicked Retry failed, or false when the summary was dismissed.
    /// </summary>
    internal Task<bool> ShowFailureSummaryAsync(
        RestoreDiagnosticsReport report,
        RestorePlan? plan,
        string title,
        bool canRetry = false)
    {
        ArgumentNullException.ThrowIfNull(report);
        _showDelayTimer.Stop();
        _elapsedTimer.Stop();
        _operationActive = false;
        _showingSummary = true;
        _closeWhenRendered = false;
        _diagnosticsReport = report;
        _retryAvailable = canRetry;

        Title = title;
        WindowTitleBar.Title = title;
        SummaryTitleText.Text = "Restore needs attention";
        SummarySubtitleText.Text = report.Summary.Message;
        SummaryEntriesList.ItemsSource = BuildSummaryEntries(report, plan);
        TechnicalDetailsTextBox.Text = report.ToRedactedJson();
        CopyStatusText.Visibility = Visibility.Collapsed;
        CopyStatusText.Text = "";
        RetryFailedButton.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
        ResizeMode = ResizeMode.CanResize;

        ProgressView.Visibility = Visibility.Collapsed;
        SummaryView.Visibility = Visibility.Visible;

        _summaryDismissed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!IsVisible)
            Show();
        Activate();
        return _summaryDismissed.Task;
    }

    /// <summary>
    /// Closes the window safely even if it completed before rendering or before WPF-UI's TitleBar
    /// finished its ContentRendered initialization.
    /// </summary>
    internal void CompleteAndClose()
    {
        _showDelayTimer.Stop();
        _elapsedTimer.Stop();
        _operationActive = false;
        _showingSummary = false;

        if (!IsVisible && !_showScheduled)
            return;

        if (!IsVisible)
        {
            // Never shown because the delayed-show timer was cancelled in time.
            _closeWhenRendered = true;
            return;
        }

        if (_contentRendered)
        {
            Close();
            return;
        }

        _closeWhenRendered = true;
        Hide();
    }

    internal static string FriendlyEntryName(RestorePlanEntry entry)
    {
        string? candidate = new[]
        {
            entry.SavedIdentity.Title,
            Path.GetFileName(entry.SavedIdentity.DocumentPath),
            Path.GetFileName(entry.SavedIdentity.LaunchTargetPath),
            entry.SavedIdentity.ProcessName
        }.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

        return candidate ?? $"Workspace entry {entry.EntryIndex + 1}";
    }

    private static IReadOnlyList<SummaryEntryItem> BuildSummaryEntries(
        RestoreDiagnosticsReport report,
        RestorePlan? plan)
    {
        Dictionary<int, RestorePlanEntry> planEntries = plan?.Entries
            .ToDictionary(entry => entry.EntryIndex) ?? new Dictionary<int, RestorePlanEntry>();

        SummaryEntryItem[] items = report.Entries
            .Where(entry => entry.FinalStatus is
                RestoreExecutionEntryStatus.Blocked or
                RestoreExecutionEntryStatus.Cancelled or
                RestoreExecutionEntryStatus.Stale or
                RestoreExecutionEntryStatus.Failed)
            .Select(entry =>
            {
                string displayName = planEntries.TryGetValue(entry.EntryIndex, out RestorePlanEntry? planEntry)
                    ? FriendlyEntryName(planEntry)
                    : !string.IsNullOrWhiteSpace(entry.SelectedIdentity.ProcessName)
                        ? entry.SelectedIdentity.ProcessName
                        : $"Entry {entry.EntryIndex + 1}";
                string statusLabel = entry.FinalStatus switch
                {
                    RestoreExecutionEntryStatus.Blocked => "Blocked",
                    RestoreExecutionEntryStatus.Cancelled => "Stopped",
                    RestoreExecutionEntryStatus.Stale => "Changed",
                    RestoreExecutionEntryStatus.Failed => "Failed",
                    _ => entry.FinalStatus.ToString()
                };
                string reason = string.IsNullOrWhiteSpace(entry.Message)
                    ? "This item could not be restored automatically."
                    : entry.Message;
                return new SummaryEntryItem(displayName, statusLabel, reason);
            })
            .ToArray();

        if (items.Length > 0)
            return items;

        return
        [
            new SummaryEntryItem(
                "Workspace restore",
                "Incomplete",
                "The restore reported an incomplete result. Copy diagnostics for technical details.")
        ];
    }

    private void OnContentRendered(object? sender, EventArgs e)
    {
        _contentRendered = true;
        if (_closeWhenRendered)
        {
            Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(Close));
        }
    }

    private void RefreshElapsedText()
    {
        TimeSpan elapsed = _reportedElapsed is { } reported
            ? reported + _sinceLastReport.Elapsed
            : _operationTimer.Elapsed;
        ElapsedText.Text = FormatTiming(elapsed, _reportedTimeout);
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => RequestCancellation();

    private void RequestCancellation()
    {
        if (_cancelRequested || _showingSummary)
            return;
        _cancelRequested = true;
        CancelButton.IsEnabled = false;
        MessageText.Text = "Stopping…";
        DetailText.Text = "Already completed windows will stay as restored.";
        CancelRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnCopyDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        if (_diagnosticsReport is null)
            return;
        try
        {
            Clipboard.SetText(_diagnosticsReport.ToRedactedJson());
            CopyStatusText.Text = "Redacted diagnostics copied to clipboard.";
        }
        catch
        {
            CopyStatusText.Text = "WindowAnchor could not copy diagnostics.";
        }
        CopyStatusText.Visibility = Visibility.Visible;
    }

    private void OnRetryFailedClick(object sender, RoutedEventArgs e)
    {
        if (!_retryAvailable)
            return;
        _retryAvailable = false;
        _showingSummary = false;
        _summaryDismissed?.TrySetResult(true);
        CompleteAndClose();
    }

    private void OnCloseSummaryClick(object sender, RoutedEventArgs e)
    {
        _showingSummary = false;
        _summaryDismissed?.TrySetResult(false);
        Close();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_operationActive && !_showingSummary)
        {
            e.Cancel = true;
            RequestCancellation();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _showDelayTimer.Stop();
        _elapsedTimer.Stop();
        _summaryDismissed?.TrySetResult(false);
    }

    private static string FormatTiming(TimeSpan? elapsed, TimeSpan? timeout)
    {
        if (elapsed is null)
            return "";
        string value = $"Elapsed {FormatDuration(elapsed.Value)}";
        return timeout is null ? value : $"{value} · limit {FormatDuration(timeout.Value)}";
    }

    private static string FormatDuration(TimeSpan value) =>
        value.TotalHours >= 1
            ? value.ToString(@"h\:mm\:ss")
            : value.ToString(@"m\:ss");
}
