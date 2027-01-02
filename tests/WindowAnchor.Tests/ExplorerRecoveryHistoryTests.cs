using Wpf.Ui.Appearance;
using WindowAnchor.Services;
using WindowAnchor.UI;

namespace WindowAnchor.Tests;

public class ExplorerRecoveryHistoryTests
{
    [Fact]
    public void Presenter_builds_items_and_desktop_window_tab_tree_with_active_markers()
    {
        string d1 = Guid.NewGuid().ToString("D");
        string d2 = Guid.NewGuid().ToString("D");
        var nonEmpty = new ExplorerRecoverySnapshot
        {
            SnapshotId = Guid.NewGuid().ToString("D"),
            CapturedAtUtc = new DateTime(2027, 1, 2, 10, 0, 0, DateTimeKind.Utc),
            Reason = "seed",
            CaptureStatus = ExplorerCaptureStatus.Complete,
            IsPinned = true,
            Windows =
            [
                new ExplorerRecoveryWindow
                {
                    VirtualDesktopId = d1,
                    TabPaths = [@"C:\Work", @"C:\Docs", @"C:\Work"],
                    ActiveTabIndex = 2
                },
                new ExplorerRecoveryWindow
                {
                    VirtualDesktopId = d2,
                    TabPaths = [@"C:\Media"],
                    ActiveTabIndex = 0
                }
            ]
        };
        var empty = new ExplorerRecoverySnapshot
        {
            SnapshotId = Guid.NewGuid().ToString("D"),
            CapturedAtUtc = new DateTime(2027, 1, 2, 10, 5, 0, DateTimeKind.Utc),
            Reason = "change",
            CaptureStatus = ExplorerCaptureStatus.Empty,
            Windows = []
        };

        IReadOnlyList<ExplorerRecoveryHistoryItem> items =
            ExplorerRecoveryHistoryPresenter.BuildItems([empty, nonEmpty]);
        Assert.Equal(2, items.Count);
        Assert.Equal("Empty session (0 windows)", items[0].SummaryText);
        Assert.Equal("2 windows · 4 tabs", items[1].SummaryText);
        Assert.Equal("Pinned", items[1].PinBadge);

        IReadOnlyList<ExplorerRecoveryTreeNode> tree =
            ExplorerRecoveryHistoryPresenter.BuildTree(nonEmpty);
        Assert.Equal(2, tree.Count);
        ExplorerRecoveryTreeNode desktop1Window = Assert.Single(tree[0].Children);
        Assert.Equal(3, desktop1Window.Children.Count);
        Assert.Equal(@"C:\Work", desktop1Window.Children[0].Label);
        Assert.Equal(@"C:\Work [Active]", desktop1Window.Children[2].Label);

        IReadOnlyList<ExplorerRecoveryTreeNode> emptyTree =
            ExplorerRecoveryHistoryPresenter.BuildTree(empty);
        Assert.Single(emptyTree);

        string retentionText = ExplorerRecoveryHistoryPresenter.FormatRetentionStatus(
            new ExplorerRecoveryHistoryStats(2, 1, 1, 1, 2048, empty.CapturedAtUtc, nonEmpty.CapturedAtUtc));
        Assert.Contains("2 healthy snapshots (1 pinned)", retentionText);
        Assert.Contains("1 unreadable file skipped", retentionText);
        Assert.Contains("50 MB", retentionText);
    }

    [Fact]
    public void Dialog_renders_in_light_and_dark_themes_and_survives_corrupt_files()
    {
        using var directory = new TestDirectory();
        string recoveryDir = Path.Combine(directory.Path, "explorer-recovery");
        var repository = new ExplorerRecoveryRepository(recoveryDir);
        repository.Save(new ExplorerRecoverySnapshot
        {
            SnapshotId = Guid.NewGuid().ToString("D"),
            CapturedAtUtc = DateTime.UtcNow,
            Reason = "seed",
            CaptureStatus = ExplorerCaptureStatus.Complete,
            Windows =
            [
                new ExplorerRecoveryWindow
                {
                    VirtualDesktopId = Guid.NewGuid().ToString("D"),
                    TabPaths = [@"C:\One", @"C:\Two"],
                    ActiveTabIndex = 1
                }
            ]
        });
        File.WriteAllText(
            Path.Combine(recoveryDir, "20270102T120000000Z-corrupt.explorer-session.json"),
            "{corrupt");

        StaTestHost.Run(() =>
        {
            foreach (ApplicationTheme theme in new[] { ApplicationTheme.Dark, ApplicationTheme.Light })
            {
                ApplicationThemeManager.Apply(theme);
                var dialog = new ExplorerRecoveryHistoryDialog(repository);
                Assert.Single(dialog.SnapshotList.Items);
                Assert.Single(dialog.DetailTree.Items);
                Assert.Contains("1 unreadable file skipped", dialog.RetentionStatusText.Text);
                dialog.Close();
            }
        });
    }
}
