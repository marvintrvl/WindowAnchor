using System.Windows;
using System.Windows.Controls;
using WindowAnchor.Models;

namespace WindowAnchor.UI;

public partial class SettingsWindow
{
    private void InitialiseRestoreWorkflowUI()
    {
        _suppressToggle = true;
        RestorePreviewToggle.IsChecked = _settingsService.Settings.ShowRestorePreview;
        RestoreCheckpointToggle.IsChecked = _settingsService.Settings.CreateRestoreCheckpoints;
        TemporaryDisplayRecoveryModeCombo.SelectedValue =
            _settingsService.Settings.TemporaryDisplayRecoveryMode.ToString();
        BrowserTabRestorePolicyCombo.SelectedIndex = (int)_settingsService.Settings.BrowserTabRestorePolicy;
        double threshold = _settingsService.Settings.MinimumVisibleWindowAreaRatio;
        RescueVisibilityThresholdCombo.SelectedIndex = threshold <= 0.10 ? 0 : threshold >= 0.50 ? 2 : 1;
        ExplorerSessionProtectionToggle.IsChecked =
            _settingsService.Settings.ExplorerSessionProtectionEnabled;
        UpdateExplorerSessionProtectionStatus();
        _suppressToggle = false;
    }

    private void OnExplorerSessionProtectionToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressToggle) return;

        bool enabled = ExplorerSessionProtectionToggle.IsChecked.GetValueOrDefault();
        _settingsService.Settings.ExplorerSessionProtectionEnabled = enabled;
        _settingsService.Save();
        (Application.Current as App)?.ApplyExplorerProtectionSettings();
        UpdateExplorerSessionProtectionStatus();
    }

    private void OnExplorerProtectionPauseClick(object sender, RoutedEventArgs e)
    {
        var app = Application.Current as App;
        bool currentlyPaused = app?.GetExplorerProtectionStatus()?.IsPaused == true;
        app?.SetExplorerProtectionPaused(!currentlyPaused);
        UpdateExplorerSessionProtectionStatus();
    }

    private void OnExplorerProtectionClearClick(object sender, RoutedEventArgs e)
    {
        Services.ExplorerRecoveryHistoryStats stats = _storageService.ExplorerRecovery.GetStats();
        if (stats.HealthyCount == 0 && stats.CorruptFileCount == 0)
        {
            UpdateExplorerSessionProtectionStatus();
            return;
        }

        MessageBoxResult confirm = MessageBox.Show(
            this,
            "Clear all saved File Explorer recovery snapshots?\n\nNamed workspaces and Undo checkpoints will not be affected.",
            "Clear Explorer Recovery History",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
            return;

        if (Application.Current is App app)
            app.ClearExplorerRecoveryHistory();
        else
            _storageService.ExplorerRecovery.Clear();

        UpdateExplorerSessionProtectionStatus();
    }

    private void OnExplorerProtectionHistoryClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ExplorerRecoveryHistoryDialog(
            _storageService.ExplorerRecovery,
            _coordinator,
            _monitorService)
        {
            Owner = this
        };
        dialog.ShowDialog();
        UpdateExplorerSessionProtectionStatus();
    }

    private void UpdateExplorerSessionProtectionStatus()
    {
        Services.ExplorerRecoveryHistoryStats stats = _storageService.ExplorerRecovery.GetStats();
        string sizeText = stats.TotalBytes >= 1024 * 1024
            ? $"{stats.TotalBytes / (1024.0 * 1024.0):F1} MB"
            : stats.TotalBytes >= 1024
                ? $"{stats.TotalBytes / 1024.0:F0} KB"
                : $"{stats.TotalBytes} B";
        string historySummary = stats.HealthyCount > 0
            ? $"{stats.HealthyCount} snapshot{(stats.HealthyCount == 1 ? "" : "s")} ({sizeText})"
            : "No snapshots yet";
        if (stats.CorruptFileCount > 0)
            historySummary += $" · {stats.CorruptFileCount} unreadable skipped";

        ExplorerProtectionClearButton.IsEnabled = stats.HealthyCount > 0 || stats.CorruptFileCount > 0;

        if (!_settingsService.Settings.ExplorerSessionProtectionEnabled)
        {
            ExplorerProtectionPauseButton.Visibility = Visibility.Collapsed;
            ExplorerSessionProtectionStatusText.Text = $"Off — no background monitoring runs · {historySummary}.";
            return;
        }

        Services.ExplorerAutosaveStatusSnapshot? status =
            (Application.Current as App)?.GetExplorerProtectionStatus();
        ExplorerProtectionPauseButton.Visibility = status is null ? Visibility.Collapsed : Visibility.Visible;
        if (status is null)
        {
            ExplorerSessionProtectionStatusText.Text = $"Enabled — starts when WindowAnchor runs · {historySummary}.";
            return;
        }

        ExplorerProtectionPauseButton.Content = status.IsPaused ? "Resume" : "Pause";
        ExplorerSessionProtectionStatusText.Text = status.IsPaused
            ? $"Paused by user · {historySummary}."
            : status.IsSessionLocked
                ? $"Paused while Windows is locked · {historySummary}."
                : stats.LatestNonEmptyAtUtc is { } lastGood
                    ? $"Active · {historySummary} · last good {lastGood.ToLocalTime():HH:mm:ss}"
                    : status.LastCaptureStatus is { } captureStatus &&
                      captureStatus is not (Services.ExplorerCaptureStatus.Complete or Services.ExplorerCaptureStatus.Empty)
                        ? $"Waiting for complete capture ({captureStatus}) · {historySummary}."
                        : $"Active · {historySummary}.";
    }

    private void OnRestoreWorkflowToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressToggle) return;

        _settingsService.Settings.ShowRestorePreview =
            RestorePreviewToggle.IsChecked.GetValueOrDefault();
        _settingsService.Settings.CreateRestoreCheckpoints =
            RestoreCheckpointToggle.IsChecked.GetValueOrDefault();
        _settingsService.Save();
    }

    private void OnBrowserTabRestorePolicyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressToggle || BrowserTabRestorePolicyCombo.SelectedItem is not ComboBoxItem item ||
            item.Tag is not string value || !Enum.TryParse(value, out BrowserTabRestorePolicy policy))
            return;

        _settingsService.Settings.BrowserTabRestorePolicy = policy;
        _settingsService.Save();
    }

    private void OnTemporaryDisplayRecoveryModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressToggle || TemporaryDisplayRecoveryModeCombo.SelectedItem is not ComboBoxItem item ||
            item.Tag is not string value || !Enum.TryParse(value, out TemporaryDisplayRecoveryMode mode))
        {
            return;
        }

        _settingsService.Settings.TemporaryDisplayRecoveryMode = mode;
        _settingsService.Save();
    }

    private void OnRescueVisibilityThresholdChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressToggle || RescueVisibilityThresholdCombo.SelectedItem is not ComboBoxItem item ||
            item.Tag is not string value || !double.TryParse(
                value,
                System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture,
                out double threshold))
            return;

        _settingsService.Settings.MinimumVisibleWindowAreaRatio = threshold;
        _settingsService.Save();
    }
}
