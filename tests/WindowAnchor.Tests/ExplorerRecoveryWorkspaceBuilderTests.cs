using WindowAnchor.Models;
using WindowAnchor.Services;

namespace WindowAnchor.Tests;

public class ExplorerRecoveryWorkspaceBuilderTests
{
    private const string DocumentsLibrary = @"shell:::{031E4825-7B94-4DC3-B131-E946B44C8DD5}\Documents.library-ms";
    private const string ExplorerExe = @"C:\Windows\explorer.exe";

    [Theory]
    [InlineData(ExplorerCaptureStatus.Empty)]
    [InlineData(ExplorerCaptureStatus.Partial)]
    [InlineData(ExplorerCaptureStatus.Unavailable)]
    [InlineData(ExplorerCaptureStatus.Initializing)]
    public void Rejects_empty_or_incomplete_recovery_snapshots(ExplorerCaptureStatus status)
    {
        var snapshot = new ExplorerRecoverySnapshot
        {
            SnapshotId = Guid.NewGuid().ToString("D"),
            CapturedAtUtc = DateTime.UtcNow,
            CaptureStatus = status,
            Windows = status == ExplorerCaptureStatus.Empty ? [] : [Window("d1", @"C:\One")]
        };

        Assert.False(ExplorerRecoveryWorkspaceBuilder.CanRecover(snapshot));
        Assert.Throws<InvalidOperationException>(() =>
            ExplorerRecoveryWorkspaceBuilder.BuildSnapshot(snapshot, explorerExecutablePath: ExplorerExe));
    }

    [Fact]
    public void Builds_explorer_only_resume_snapshot_for_four_windows_twelve_tabs_three_desktops()
    {
        string d1 = Guid.NewGuid().ToString("D");
        string d2 = Guid.NewGuid().ToString("D");
        string d3 = Guid.NewGuid().ToString("D");
        var recovery = new ExplorerRecoverySnapshot
        {
            SnapshotId = Guid.NewGuid().ToString("D"),
            CapturedAtUtc = new DateTime(2027, 1, 2, 10, 0, 0, DateTimeKind.Utc),
            CaptureStatus = ExplorerCaptureStatus.Complete,
            MonitorFingerprint = "mon-fp",
            Windows =
            [
                WindowWithActive(d1, 2, @"C:\Work", @"C:\Projects", @"C:\Work"),
                WindowWithActive(d2, 0, DocumentsLibrary, @"C:\Docs", @"C:\Archive"),
                WindowWithActive(d3, 1, @"C:\Build", @"C:\Logs", @"C:\Output"),
                WindowWithActive(d1, 0, @"C:\Media", @"C:\Photos", @"C:\Audio")
            ]
        };

        WorkspaceSnapshot workspace = ExplorerRecoveryWorkspaceBuilder.BuildSnapshot(
            recovery,
            [PrimaryMonitor()],
            ExplorerExe);

        Assert.Equal(RestoreModeKind.Resume, workspace.DefaultRestoreMode);
        Assert.True(workspace.SavedWithFiles);
        Assert.Empty(workspace.BrowserSessions);
        Assert.Equal(4, workspace.Entries.Count);
        Assert.Equal(12, workspace.Entries.Sum(entry => entry.ExplorerTabPaths.Count));
        Assert.Equal(3, workspace.VirtualDesktops.Count);
        Assert.Equal(4, workspace.Entries.Select(entry => entry.EntryId).Distinct().Count());
        Assert.All(workspace.Entries, entry =>
        {
            Assert.Equal("explorer", entry.ProcessName);
            Assert.Equal("EXPLORER_FOLDER", entry.FileSource);
        });

        // Duplicate occurrences and active tab preserved.
        WorkspaceEntry duplicate = workspace.Entries[0];
        Assert.Equal([@"C:\Work", @"C:\Projects", @"C:\Work"], duplicate.ExplorerTabPaths);
        Assert.Equal(2, duplicate.ExplorerActiveTabIndex);

        // Library first tab preserved at index 0.
        WorkspaceEntry library = workspace.Entries[1];
        Assert.Equal(DocumentsLibrary, library.ExplorerTabPaths[0]);
        Assert.Equal(0, library.ExplorerActiveTabIndex);
    }

    [Fact]
    public void Planner_never_closes_unrelated_apps_and_reuses_matching_explorer_windows()
    {
        string d1 = Guid.NewGuid().ToString("D");
        var recovery = new ExplorerRecoverySnapshot
        {
            SnapshotId = Guid.NewGuid().ToString("D"),
            CapturedAtUtc = DateTime.UtcNow,
            CaptureStatus = ExplorerCaptureStatus.Complete,
            Windows =
            [
                WindowWithActive(d1, 0, @"C:\Work", @"C:\Docs"),
                WindowWithActive(d1, 0, DocumentsLibrary, @"C:\Archive")
            ]
        };

        WorkspaceSnapshot workspace = ExplorerRecoveryWorkspaceBuilder.BuildSnapshot(
            recovery,
            [PrimaryMonitor()],
            ExplorerExe);

        // Live state: unrelated Notepad window + already-recovered C:\Work Explorer window.
        var notepad = new WindowRecord
        {
            ExecutablePath = @"C:\Windows\notepad.exe",
            ProcessName = "notepad",
            ClassName = "Notepad",
            TitleSnippet = "notes.txt - Notepad",
            MonitorId = "primary",
            NormalRight = 800,
            NormalBottom = 600
        };
        var openWork = new WindowRecord
        {
            ExecutablePath = ExplorerExe,
            ProcessName = "explorer",
            ClassName = "CabinetWClass",
            TitleSnippet = "Work and 1 more tab - File Explorer",
            FolderPath = @"C:\Work",
            ExplorerTabPaths = [@"C:\Work", @"C:\Docs"],
            ExplorerActiveTabIndex = 0,
            MonitorId = "primary",
            NormalRight = 1000,
            NormalBottom = 700,
            VirtualDesktopId = d1
        };

        var inventory = new RestoreLiveInventory
        {
            Windows =
            [
                WindowIdentityExtractor.FromLive(new IntPtr(10), 100, notepad),
                WindowIdentityExtractor.FromLive(new IntPtr(20), 200, openWork)
            ],
            Resources =
            [
                new(0, RestoreResourceKind.Executable, RestoreResourceAvailability.Available, ExplorerExe),
                new(0, RestoreResourceKind.LaunchTarget, RestoreResourceAvailability.Available, @"C:\Work"),
                new(1, RestoreResourceKind.Executable, RestoreResourceAvailability.Available, ExplorerExe),
                new(1, RestoreResourceKind.ExplorerSessionStart, RestoreResourceAvailability.Available, DocumentsLibrary)
            ]
        };
        var topology = new RestoreMonitorTopology
        {
            Monitors = [new RestoreMonitor("primary", 0, 0, 0, 1920, 1080, 96, true)],
            IsExactMatch = true
        };

        RestorePlan plan = RestorePlanner.Build(workspace, inventory, topology, RestoreMode.Resume);

        // Never closes or minimizes unrelated apps or tabs.
        Assert.DoesNotContain(plan.Actions, action => action.Kind == RestoreActionKind.MinimizeOtherWindows);

        // Already-open C:\Work window (HWND 20) is reused via tab reconciliation, not relaunched.
        RestorePlanEntry workEntry = plan.Entries[0];
        Assert.Contains(workEntry.Actions, action =>
            action.Kind == RestoreActionKind.RestoreExplorerTabs && action.WindowHandle == 20);
        Assert.DoesNotContain(workEntry.Actions, action => action.Kind == RestoreActionKind.OpenResource);
        Assert.DoesNotContain(workEntry.Actions, action => action.Kind == RestoreActionKind.LaunchApplication);

        // Missing library window launches starting at the library first tab.
        RestorePlanEntry libraryEntry = plan.Entries[1];
        RestoreAction launch = Assert.Single(libraryEntry.Actions, action => action.Kind == RestoreActionKind.OpenResource);
        Assert.Equal(DocumentsLibrary, ExplorerFolderAdapter.GetNewWindowLocation(launch));
    }

    private static ExplorerRecoveryWindow Window(string desktopId, params string[] tabs) =>
        WindowWithActive(desktopId, 0, tabs);

    private static ExplorerRecoveryWindow WindowWithActive(string desktopId, int activeIndex, params string[] tabs) =>
        new()
        {
            TabPaths = tabs.ToList(),
            ActiveTabIndex = activeIndex,
            FolderPath = tabs[activeIndex],
            MonitorId = "primary",
            NormalRight = 1000,
            NormalBottom = 700,
            SavedDpi = 96,
            VirtualDesktopId = desktopId
        };

    private static MonitorInfo PrimaryMonitor() => new()
    {
        MonitorId = "primary",
        FriendlyName = "Primary",
        Index = 0,
        WidthPixels = 1920,
        HeightPixels = 1080,
        BoundsRight = 1920,
        BoundsBottom = 1080,
        WorkAreaRight = 1920,
        WorkAreaBottom = 1040,
        Dpi = 96,
        IsPrimary = true
    };
}
