using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Wpf.Ui.Controls;
using WindowAnchor.Models;
using WindowAnchor.Services;

namespace WindowAnchor.UI;

internal sealed record ExplorerRecoveryHistoryItem(
    ExplorerRecoverySnapshot Snapshot,
    string TimestampText,
    string SummaryText,
    string MetaText,
    string PinBadge);

internal sealed record ExplorerRecoveryTreeNode(
    string Label,
    IReadOnlyList<ExplorerRecoveryTreeNode> Children);

internal static class ExplorerRecoveryHistoryPresenter
{
    internal static IReadOnlyList<ExplorerRecoveryHistoryItem> BuildItems(
        IReadOnlyList<ExplorerRecoverySnapshot> snapshots)
    {
        return snapshots.Select(snapshot =>
        {
            int windowCount = snapshot.Windows.Count;
            int tabCount = snapshot.Windows.Sum(window => window.TabPaths.Count);
            string summary = windowCount == 0
                ? "Empty session (0 windows)"
                : $"{windowCount} window{(windowCount == 1 ? "" : "s")} · {tabCount} tab{(tabCount == 1 ? "" : "s")}";
            string reason = string.IsNullOrWhiteSpace(snapshot.Reason) ? "auto" : snapshot.Reason;
            return new ExplorerRecoveryHistoryItem(
                snapshot,
                snapshot.CapturedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                summary,
                $"File Explorer · {snapshot.CaptureStatus} · {reason}",
                snapshot.IsPinned ? "Pinned" : "");
        }).ToArray();
    }

    internal static IReadOnlyList<ExplorerRecoveryTreeNode> BuildTree(ExplorerRecoverySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Windows.Count == 0)
            return [new ExplorerRecoveryTreeNode("No open File Explorer windows in this snapshot.", [])];

        var desktopGroups = snapshot.Windows
            .GroupBy(window => string.IsNullOrWhiteSpace(window.VirtualDesktopId)
                ? "default"
                : window.VirtualDesktopId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var desktopNodes = new List<ExplorerRecoveryTreeNode>(desktopGroups.Length);
        for (int desktopIndex = 0; desktopIndex < desktopGroups.Length; desktopIndex++)
        {
            ExplorerRecoveryWindow[] windows = desktopGroups[desktopIndex].ToArray();
            var windowNodes = new List<ExplorerRecoveryTreeNode>(windows.Length);
            for (int windowIndex = 0; windowIndex < windows.Length; windowIndex++)
            {
                ExplorerRecoveryWindow window = windows[windowIndex];
                var tabNodes = new List<ExplorerRecoveryTreeNode>(window.TabPaths.Count);
                for (int tabIndex = 0; tabIndex < window.TabPaths.Count; tabIndex++)
                {
                    string marker = tabIndex == window.ActiveTabIndex ? " [Active]" : "";
                    tabNodes.Add(new ExplorerRecoveryTreeNode($"{window.TabPaths[tabIndex]}{marker}", []));
                }

                string winLabel = $"Window {windowIndex + 1} · {window.TabPaths.Count} tab{(window.TabPaths.Count == 1 ? "" : "s")}";
                windowNodes.Add(new ExplorerRecoveryTreeNode(winLabel, tabNodes));
            }

            string desktopLabel = desktopGroups[desktopIndex].Key == "default"
                ? "Default desktop"
                : $"Virtual desktop {desktopIndex + 1}";
            desktopNodes.Add(new ExplorerRecoveryTreeNode(
                $"{desktopLabel} ({windows.Length} window{(windows.Length == 1 ? "" : "s")})",
                windowNodes));
        }

        return desktopNodes;
    }

    internal static string FormatRetentionStatus(ExplorerRecoveryHistoryStats stats)
    {
        string sizeText = stats.TotalBytes >= 1024 * 1024
            ? $"{stats.TotalBytes / (1024.0 * 1024.0):F1} MB"
            : stats.TotalBytes >= 1024
                ? $"{stats.TotalBytes / 1024.0:F0} KB"
                : $"{stats.TotalBytes} B";
        string baseText = stats.HealthyCount > 0
            ? $"{stats.HealthyCount} healthy snapshot{(stats.HealthyCount == 1 ? "" : "s")} ({stats.PinnedCount} pinned) · {sizeText}"
            : "No healthy snapshots saved yet";
        if (stats.CorruptFileCount > 0)
            baseText += $" · {stats.CorruptFileCount} unreadable file{(stats.CorruptFileCount == 1 ? "" : "s")} skipped";
        return $"{baseText} · Retention: up to 20 snapshots, 7 days, 50 MB (pinned and last-good protected).";
    }
}

public partial class ExplorerRecoveryHistoryDialog : FluentWindow
{
    private readonly ExplorerRecoveryRepository _repository;
    private readonly LayoutCoordinator? _coordinator;
    private readonly MonitorService? _monitorService;
    private IReadOnlyList<ExplorerRecoveryHistoryItem> _items = [];

    public ExplorerRecoveryHistoryDialog(
        ExplorerRecoveryRepository repository,
        LayoutCoordinator? coordinator = null,
        MonitorService? monitorService = null)
    {
        InitializeComponent();
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _coordinator = coordinator;
        _monitorService = monitorService;
        Reload();
    }

    private ExplorerRecoverySnapshot? SelectedSnapshot =>
        (SnapshotList.SelectedItem as ExplorerRecoveryHistoryItem)?.Snapshot;

    private void Reload(string? selectSnapshotId = null)
    {
        ExplorerRecoveryHistoryStats stats = _repository.GetStats();
        RetentionStatusText.Text = ExplorerRecoveryHistoryPresenter.FormatRetentionStatus(stats);

        _items = ExplorerRecoveryHistoryPresenter.BuildItems(_repository.LoadAll());
        SnapshotList.ItemsSource = _items;

        if (_items.Count == 0)
        {
            SnapshotList.SelectedIndex = -1;
            DetailTree.ItemsSource = null;
            EmptyStateText.Visibility = Visibility.Visible;
            ClearAllButton.IsEnabled = stats.CorruptFileCount > 0;
            UpdateSelectionActions();
            return;
        }

        EmptyStateText.Visibility = Visibility.Collapsed;
        ClearAllButton.IsEnabled = true;
        int index = selectSnapshotId is null
            ? 0
            : _items.ToList().FindIndex(item =>
                string.Equals(item.Snapshot.SnapshotId, selectSnapshotId, StringComparison.OrdinalIgnoreCase));
        SnapshotList.SelectedIndex = index >= 0 ? index : 0;
        UpdateSelectionActions();
    }

    private void UpdateSelectionActions()
    {
        ExplorerRecoverySnapshot? selected = SelectedSnapshot;
        bool hasSelection = selected is not null;
        PinButton.IsEnabled = hasSelection;
        PinButton.Content = selected?.IsPinned == true ? "Unpin" : "Pin";
        DeleteButton.IsEnabled = hasSelection;
        RecoverButton.IsEnabled = _coordinator is not null &&
                                  ExplorerRecoveryWorkspaceBuilder.CanRecover(selected);
    }

    private void OnSnapshotSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ExplorerRecoverySnapshot? selected = SelectedSnapshot;
        DetailTree.ItemsSource = selected is null
            ? null
            : ExplorerRecoveryHistoryPresenter.BuildTree(selected);
        UpdateSelectionActions();
    }

    private void OnPinToggleClick(object sender, RoutedEventArgs e)
    {
        if (SelectedSnapshot is not { } selected)
            return;

        _repository.SetPinned(selected.SnapshotId, !selected.IsPinned);
        Reload(selected.SnapshotId);
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (SelectedSnapshot is not { } selected)
            return;

        System.Windows.MessageBoxResult confirm = System.Windows.MessageBox.Show(
            this,
            "Delete this Explorer recovery snapshot?\n\nNamed workspaces and Undo checkpoints will not be affected.",
            "Delete Snapshot",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);
        if (confirm != System.Windows.MessageBoxResult.Yes)
            return;

        _repository.Delete(selected.SnapshotId);
        Reload();
    }

    private void OnClearAllClick(object sender, RoutedEventArgs e)
    {
        System.Windows.MessageBoxResult confirm = System.Windows.MessageBox.Show(
            this,
            "Clear all Explorer recovery snapshots?\n\nNamed workspaces and Undo checkpoints will not be affected.",
            "Clear Explorer Recovery History",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);
        if (confirm != System.Windows.MessageBoxResult.Yes)
            return;

        if (System.Windows.Application.Current is App app)
            app.ClearExplorerRecoveryHistory();
        else
            _repository.Clear();

        Reload();
    }

    private async void OnRecoverSelectedClick(object sender, RoutedEventArgs e)
    {
        if (_coordinator is null || SelectedSnapshot is not { } selected ||
            !ExplorerRecoveryWorkspaceBuilder.CanRecover(selected))
        {
            return;
        }

        WorkspaceSnapshot recoverySnapshot = ExplorerRecoveryWorkspaceBuilder.BuildSnapshot(
            selected,
            _monitorService?.GetCurrentMonitors());
        Close();
        await RestorePlanPreviewWorkflow.RunAsync(
            _coordinator,
            recoverySnapshot,
            RestoreMode.Resume);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            Close();
    }
}
