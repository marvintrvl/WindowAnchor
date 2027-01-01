using System.Windows;
using Wpf.Ui.Appearance;
using WindowAnchor.Models;
using WindowAnchor.Services;
using WindowAnchor.UI;

namespace WindowAnchor.Tests;

public class RestoreProgressWindowTests
{
    [Fact]
    public void Delayed_show_cancels_cleanly_without_showing_window()
    {
        StaTestHost.Run(() =>
        {
            var window = new RestoreProgressWindow("Quick Restore", isSwitch: false);
            window.ScheduleShow();
            Assert.False(window.IsVisible);

            window.CompleteAndClose();
            StaTestHost.PumpIdle();

            Assert.False(window.IsVisible);
        });
    }

    [Fact]
    public void Closes_safely_before_first_render_on_sta_thread()
    {
        StaTestHost.Run(() =>
        {
            var window = new RestoreProgressWindow("Fast Restore", isSwitch: false);
            window.Show();
            window.CompleteAndClose();
            StaTestHost.PumpIdle();
        });
    }

    [Fact]
    public void Failure_summary_transitions_in_place_with_friendly_name_and_retry()
    {
        StaTestHost.Run(() =>
        {
            var entry = new RestorePlanEntry(
                0,
                "entry-editor",
                RestorePlanEntryOutcome.LaunchRequired,
                "Launch editor.",
                new SavedWindowIdentity { EntryId = "entry-editor", ProcessName = "code", Title = "WindowAnchor — VS Code" },
                [],
                null,
                new RestoreTargetPlacement("primary", 0, RestoreMonitorMappingKind.ExactStableId, 0, 0, 800, 600, 1, 96, 96, false),
                RestoreLaunchRequirement.None("No launch."),
                [],
                [],
                []);
            var plan = new RestorePlan
            {
                WorkspaceId = "ws-1",
                WorkspaceName = "Dev",
                Entries = [entry]
            };
            var result = new RestoreExecutionResult(
                "ws-1",
                RestoreExecutionStatus.CompletedWithFailures,
                false,
                [new RestoreExecutionEntryResult(0, "entry-editor", RestoreExecutionEntryStatus.Failed, null, "The application did not start in time.")],
                [],
                new HashSet<long>());
            RestoreDiagnosticsReport report = RestoreDiagnosticsReportBuilder.Build(plan, result);

            var window = new RestoreProgressWindow("Dev", isSwitch: false, plan: plan);
            Task<bool> dismissed = window.ShowFailureSummaryAsync(report, plan, "Restore Needs Attention", canRetry: true);
            StaTestHost.PumpIdle();

            Assert.Equal(Visibility.Collapsed, window.ProgressView.Visibility);
            Assert.Equal(Visibility.Visible, window.SummaryView.Visibility);
            Assert.Equal(Visibility.Visible, window.RetryFailedButton.Visibility);
            Assert.False(dismissed.IsCompleted);

            var items = Assert.IsAssignableFrom<IReadOnlyList<RestoreProgressWindow.SummaryEntryItem>>(window.SummaryEntriesList.ItemsSource);
            Assert.Single(items);
            Assert.Equal("WindowAnchor — VS Code", items[0].DisplayName);
            Assert.Equal("Failed", items[0].StatusLabel);
            Assert.Contains("did not start in time", items[0].Reason);

            window.Close();
            StaTestHost.PumpIdle();
            Assert.True(dismissed.IsCompleted);
            Assert.False(dismissed.Result);
        });
    }

    [Fact]
    public void Preview_save_and_help_dialogs_construct_in_dark_and_light_themes()
    {
        StaTestHost.Run(() =>
        {
            var plan = new RestorePlan
            {
                WorkspaceId = "ws-theme",
                WorkspaceName = "Theme Test",
                Mode = RestoreModeKind.Resume,
                Entries = []
            };

            foreach (ApplicationTheme theme in new[] { ApplicationTheme.Dark, ApplicationTheme.Light })
            {
                ApplicationThemeManager.Apply(theme);

                var preview = new RestorePlanPreviewDialog(plan, isWorkspaceSwitch: false, monitors:
                [
                    new MonitorInfo { MonitorId = "GSM5B55:0001:0", Index = 0, FriendlyName = "LG UltraWide" }
                ]);
                Assert.Equal(Visibility.Collapsed, preview.CautionNotice.Visibility);
                preview.Close();

                var save = new SaveWorkspaceDialog(
                    [(new MonitorInfo { MonitorId = "m1", Index = 0, FriendlyName = "Primary", IsPrimary = true }, [])],
                    settingsService: null,
                    desktops: null,
                    explorerTabCaptureWarning: true,
                    refreshCallback: () => Task.FromResult(new SaveWorkspaceRefreshSnapshot([], [], false)));
                Assert.Equal(Visibility.Visible, save.ExplorerTabWarningBanner.Visibility);
                Assert.Equal(Visibility.Visible, save.RefreshWindowsButton.Visibility);
                save.Close();

                var help = new HelpReferenceWindow(firstRun: true);
                help.Close();
            }
        });
    }
}
