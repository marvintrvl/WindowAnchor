using System.Text.Json;
using System.Diagnostics;
using System.Runtime.InteropServices;
using WindowAnchor.Models;
using WindowAnchor.Services;
using WindowAnchor.UI;

namespace WindowAnchor.Tests;

public class ExplorerTabSessionTests
{
    private const string DocumentsLibrary = @"shell:::{031E4825-7B94-4DC3-B131-E946B44C8DD5}\Documents.library-ms";

    [Fact]
    public void Capture_and_restore_preserve_the_library_namespace()
    {
        string parsingName = DocumentsLibrary["shell:".Length..];
        const string physicalDocuments = "file:///C:/Users/Test/Documents";

        Assert.Equal(DocumentsLibrary, ExplorerTabSessionService.ResolveCapturedLocation(parsingName, ""));
        Assert.Equal(DocumentsLibrary, ExplorerTabSessionService.ResolveCapturedLocation(physicalDocuments, parsingName));
        Assert.True(ExplorerTabSessionService.LocationsEqual(parsingName, DocumentsLibrary));
        Assert.False(ExplorerTabSessionService.LocationsEqual(physicalDocuments, DocumentsLibrary));
    }

    [Fact]
    public void Capture_uses_visible_tab_order_after_the_library_tab_is_moved()
    {
        IntPtr window = new(10);
        ExplorerTabObservation[] registered =
        [
            new(window, new IntPtr(101), @"C:\Work", true, "Work"),
            new(window, new IntPtr(102), DocumentsLibrary, false, "Documents")
        ];
        IReadOnlyList<ExplorerTabObservation> ordered = ExplorerTabSessionSnapshotBuilder.OrderByTabStrip(
            registered, ["Documents", "Work"]);
        ExplorerWindowSession session = ExplorerTabSessionSnapshotBuilder.Build(ordered)[window];

        Assert.Equal([DocumentsLibrary, @"C:\Work"], session.TabPaths);
        Assert.Equal(1, session.ActiveTabIndex);
        Assert.Same(registered, ExplorerTabSessionSnapshotBuilder.OrderByTabStrip(registered, ["Work", "Work"]));
    }

    [Fact]
    public void Capture_groups_shell_tabs_by_top_level_window_and_preserves_active_tab()
    {
        IReadOnlyDictionary<IntPtr, ExplorerWindowSession> sessions =
            ExplorerTabSessionSnapshotBuilder.Build(
            [
                new ExplorerTabObservation(new IntPtr(10), new IntPtr(101), @"C:\One", false),
                new ExplorerTabObservation(new IntPtr(20), new IntPtr(201), @"C:\Other", true),
                new ExplorerTabObservation(new IntPtr(10), new IntPtr(102), @"C:\Two", true),
                new ExplorerTabObservation(new IntPtr(10), new IntPtr(103), @"C:\Three", false)
            ]);

        ExplorerWindowSession session = sessions[new IntPtr(10)];
        Assert.Equal([@"C:\One", @"C:\Two", @"C:\Three"], session.TabPaths);
        Assert.Equal(1, session.ActiveTabIndex);
        Assert.Equal(@"C:\Other", Assert.Single(sessions[new IntPtr(20)].TabPaths));
    }

    [Fact]
    public void Explorer_adapter_persists_tabs_only_when_folder_capture_is_enabled()
    {
        var window = ExplorerRecord();
        var adapter = new ExplorerFolderAdapter();

        WorkspaceEntry captured = Assert.IsType<WorkspaceEntry>(adapter.TryCapture(Context(window, true)));
        WorkspaceEntry privateCapture = Assert.IsType<WorkspaceEntry>(adapter.TryCapture(Context(window, false)));

        Assert.Equal(window.ExplorerTabPaths, captured.ExplorerTabPaths);
        Assert.Equal(1, captured.ExplorerActiveTabIndex);
        Assert.Equal(@"C:\Two", captured.LaunchArg);
        Assert.Empty(privateCapture.ExplorerTabPaths);
        Assert.Equal(0, privateCapture.ExplorerActiveTabIndex);
        Assert.Null(privateCapture.LaunchArg);
    }

    [Fact]
    public void V8_migration_seeds_the_legacy_active_folder_as_one_explorer_tab()
    {
        WorkspaceSnapshot legacy = Snapshot(ExplorerEntry());
        legacy.SchemaVersion = 8;
        legacy.EnsureLayoutVariants();
        string json = JsonSerializer.Serialize(legacy, JsonOptions);

        MigratedDocument<WorkspaceSnapshot> migrated = WorkspaceSchemaMigrator.Migrate(
            json,
            "legacy-v8.workspace.json",
            JsonOptions);

        WorkspaceEntry entry = Assert.Single(migrated.Value.Entries);
        Assert.Equal(WorkspaceSnapshot.CurrentSchemaVersion, migrated.Value.SchemaVersion);
        Assert.Equal([@"C:\Two"], entry.ExplorerTabPaths);
        Assert.Equal(0, entry.ExplorerActiveTabIndex);
    }

    [Fact]
    public void Planner_reconciles_tabs_without_reopening_an_exact_folder_match()
    {
        WorkspaceEntry entry = ExplorerEntry();
        RestorePlan plan = BuildPlan(entry, exactTopology: false, RestoreMode.Standard);

        RestorePlanEntry planned = Assert.Single(plan.Entries);
        Assert.Equal(entry.ExplorerTabPaths, planned.ExplorerSession?.TabPaths);
        Assert.Equal(1, planned.ExplorerSession?.ActiveTabIndex);
        Assert.Contains(planned.Actions, action => action.Kind == RestoreActionKind.RestoreExistingWindow);
        RestoreAction tabs = Assert.Single(
            planned.Actions,
            action => action.Kind == RestoreActionKind.RestoreExplorerTabs);
        Assert.Equal(42, tabs.WindowHandle);
        Assert.DoesNotContain(planned.Actions, action => action.Kind == RestoreActionKind.OpenResource);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Missing_active_folder_does_not_block_the_other_saved_tabs(bool explorerIsOpen)
    {
        WorkspaceEntry entry = ExplorerEntry();
        WindowRecord other = ExplorerRecord();
        other.FolderPath = @"C:\Other";
        other.TitleSnippet = "Other - File Explorer";
        RestorePlan plan = RestorePlanner.Build(Snapshot(entry), new RestoreLiveInventory
        {
            Windows = explorerIsOpen ? [WindowIdentityExtractor.FromLive(new IntPtr(42), 4242, other)] : [],
            Resources =
            [
                new(0, RestoreResourceKind.Executable, RestoreResourceAvailability.Available, entry.ExecutablePath),
                new(0, RestoreResourceKind.LaunchTarget, RestoreResourceAvailability.Missing)
            ]
        }, new RestoreMonitorTopology(), RestoreMode.Resume);

        RestorePlanEntry planned = Assert.Single(plan.Entries);
        Assert.Empty(planned.BlockingErrors);
        Assert.Contains(planned.Actions, action => action.Kind == RestoreActionKind.RestoreExplorerTabs);
        Assert.Equal(!explorerIsOpen, planned.Actions.Any(action =>
            action.Kind == RestoreActionKind.LaunchApplication && action.Target == entry.ExecutablePath));
        Assert.DoesNotContain(planned.Actions, action => action.Kind == RestoreActionKind.OpenResource);
    }

    [Fact]
    public void Move_existing_policy_does_not_create_explorer_tabs()
    {
        RestorePlan plan = BuildPlan(ExplorerEntry(), exactTopology: false, RestoreMode.MoveExisting);

        Assert.DoesNotContain(plan.Actions, action =>
            action.Kind == RestoreActionKind.RestoreExplorerTabs);
        Assert.Contains(plan.Actions, action =>
            action.Kind == RestoreActionKind.RestoreExistingWindow);
    }

    [Fact]
    public async Task Executor_restores_tabs_on_the_revalidated_existing_explorer_window()
    {
        WorkspaceEntry entry = ExplorerEntry();
        RestorePlan plan = BuildPlan(entry, exactTopology: true, RestoreMode.Resume);
        var inventory = new FakeWindowInventory
        {
            Live =
            {
                [new IntPtr(42)] = (4242, ExplorerRecord())
            }
        };
        var tabs = new FakeExplorerTabSessionRestorer
        {
            Result = new ExplorerTabRestoreResult(3, 1, 2, 0, true)
        };
        var progress = new RecordingProgress<RestoreProgressReport>();
        var executor = new RestoreExecutor(
            inventory,
            new RecordingWindowMutation(),
            new RecordingRestoreProcessLauncher(),
            new FakeRestoreClock(),
            new FakeRestoreResourceBoundary(),
            readinessProbe: new FakeAppReadinessProbe(inventory),
            explorerTabRestorer: tabs);

        RestoreExecutionResult result = await executor.ExecuteAsync(plan, progress: progress);

        (IntPtr handle, RestoreExplorerSession session) = Assert.Single(tabs.Calls);
        Assert.Equal(new IntPtr(42), handle);
        Assert.Equal(entry.ExplorerTabPaths, session.TabPaths);
        Assert.Equal(RestoreExecutionStatus.Completed, result.Status);
        Assert.Equal(RestoreExecutionActionStatus.Succeeded, Assert.Single(result.Actions).Status);
        Assert.Contains(progress.Reports, report =>
            report.Stage == RestoreProgressStage.RestoringExplorerTabs);
    }

    [Fact]
    public async Task Executor_reports_a_partial_explorer_tab_restore_without_losing_the_assignment()
    {
        WorkspaceEntry entry = ExplorerEntry();
        RestorePlan plan = BuildPlan(entry, exactTopology: true, RestoreMode.Resume);
        var inventory = new FakeWindowInventory
        {
            Live =
            {
                [new IntPtr(42)] = (4242, ExplorerRecord())
            }
        };
        var tabs = new FakeExplorerTabSessionRestorer
        {
            Result = new ExplorerTabRestoreResult(3, 1, 1, 1, true)
        };
        var executor = new RestoreExecutor(
            inventory,
            new RecordingWindowMutation(),
            new RecordingRestoreProcessLauncher(),
            new FakeRestoreClock(),
            new FakeRestoreResourceBoundary(),
            readinessProbe: new FakeAppReadinessProbe(inventory),
            explorerTabRestorer: tabs);

        RestoreExecutionResult result = await executor.ExecuteAsync(plan);

        Assert.Equal(RestoreExecutionStatus.CompletedWithFailures, result.Status);
        Assert.Equal([42L], result.AssignedWindowHandles);
        Assert.Equal(RestoreExecutionEntryStatus.Failed, Assert.Single(result.Entries).Status);
        Assert.Equal(RestoreExecutionActionStatus.Failed, Assert.Single(result.Actions).Status);
    }

    [Fact]
    public async Task Live_windows_11_explorer_tab_restore_smoke_when_enabled()
    {
        if (!string.Equals(
                Environment.GetEnvironmentVariable("WINDOWANCHOR_LIVE_EXPLORER_SMOKE"),
                "1",
                StringComparison.Ordinal))
        {
            return;
        }

        using var directory = new TestDirectory();
        string first = Path.Combine(directory.Path, "First");
        string second = Path.Combine(directory.Path, "Second");
        string third = Path.Combine(directory.Path, "Third");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        Directory.CreateDirectory(third);
        var service = new ExplorerTabSessionService();
        HashSet<IntPtr> baseline = service.CaptureOpenWindows().Keys.ToHashSet();
        IntPtr windowHandle = IntPtr.Zero;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/new,\"{first}\"",
                UseShellExecute = true
            });
            windowHandle = await WaitForExplorerWindowAsync(
                service,
                first,
                baseline,
                TimeSpan.FromSeconds(10));
            Assert.NotEqual(IntPtr.Zero, windowHandle);

            var desired = new RestoreExplorerSession([first, second, third], 2);
            ExplorerTabRestoreResult restored = await service.RestoreAsync(
                windowHandle,
                desired,
                CancellationToken.None);
            Assert.True(restored.Succeeded, JsonSerializer.Serialize(restored));
            ExplorerWindowSession observed = await WaitForExplorerSessionAsync(
                service,
                windowHandle,
                desired,
                TimeSpan.FromSeconds(10));

            Assert.Equal(2, restored.OpenedTabCount);
            Assert.Equal(0, restored.FailedTabCount);
            Assert.Equal(NormalizeCounts(desired.TabPaths), NormalizeCounts(observed.TabPaths));
            Assert.Equal(third, observed.TabPaths[observed.ActiveTabIndex], ignoreCase: true);

            ExplorerTabRestoreResult idempotent = await service.RestoreAsync(
                windowHandle,
                desired,
                CancellationToken.None);
            Assert.True(idempotent.Succeeded);
            Assert.Equal(0, idempotent.OpenedTabCount);
        }
        finally
        {
            if (windowHandle != IntPtr.Zero && !baseline.Contains(windowHandle))
                CloseTestExplorerWindow(windowHandle);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Live_explorer_preserves_documents_library_position_when_enabled(bool libraryFirst)
    {
        if (Environment.GetEnvironmentVariable("WINDOWANCHOR_LIVE_EXPLORER_SMOKE") != "1")
            return;

        using var directory = new TestDirectory();
        string[] paths = libraryFirst ? [DocumentsLibrary, directory.Path] : [directory.Path, DocumentsLibrary];
        var tabs = new ExplorerTabSessionService();
        var inventory = new WindowInventory();
        HashSet<IntPtr> baseline = inventory.EnumerateWindows().Select(window => window.Hwnd).ToHashSet();
        IntPtr windowHandle = IntPtr.Zero;
        try
        {
            WorkspaceEntry saved = ExplorerEntry();
            saved.ExecutablePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            saved.Position.ExecutablePath = saved.ExecutablePath;
            saved.Position.FolderPath = DocumentsLibrary;
            saved.LaunchArg = DocumentsLibrary;
            saved.ExplorerTabPaths = paths.ToList();
            saved.ExplorerActiveTabIndex = Array.IndexOf(paths, DocumentsLibrary);
            WorkspaceSnapshot snapshot = Snapshot(saved);
            var resources = new FileSystemRestoreResourceBoundary();
            var windows = new WindowService(inventory);
            RestoreObservation observation = new RestoreObservationBuilder(
                windows, new MonitorService(), resources, new PackagedAppResolver(), new WebAppService(),
                settingsService: null, browserSessionConnector: null)
                .Build(snapshot, new Dictionary<IntPtr, (uint, WindowRecord)>());
            RestorePlan plan = RestorePlanner.Build(snapshot, observation.Inventory, observation.Topology,
                RestoreMode.Resume);
            RestoreAction launch = Assert.Single(plan.Actions, action => action.Kind == RestoreActionKind.OpenResource);
            Assert.Equal(paths[0], ExplorerFolderAdapter.GetNewWindowLocation(launch), ignoreCase: true);
            Assert.True(resources.Revalidate(launch).IsAvailable);
            new SystemRestoreProcessLauncher().Launch(launch);
            windowHandle = await WaitForExplorerWindowAsync(tabs, paths[0], baseline, TimeSpan.FromSeconds(10));
            Assert.NotEqual(IntPtr.Zero, windowHandle);

            RestoreExplorerSession desired = Assert.IsType<RestoreExplorerSession>(Assert.Single(plan.Entries).ExplorerSession);
            ExplorerTabRestoreResult result = await tabs.RestoreAsync(windowHandle, desired, CancellationToken.None);
            Assert.True(result.Succeeded, JsonSerializer.Serialize(result));
            Assert.Equal(1, result.OpenedTabCount);
            ExplorerWindowSession observed = await WaitForExplorerSessionAsync(
                tabs, windowHandle, desired, TimeSpan.FromSeconds(10));
            Assert.Equal(paths, observed.TabPaths, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(desired.ActiveTabIndex, observed.ActiveTabIndex);

            WindowRecord savedWindow = Assert.Single(windows.SnapshotWindows(WindowCandidatePolicy.CaptureCandidate),
                window => window.ExplorerTabPaths.Contains(directory.Path, StringComparer.OrdinalIgnoreCase));
            WorkspaceEntry entry = Assert.IsType<WorkspaceEntry>(
                new ExplorerFolderAdapter().TryCapture(Context(savedWindow, true)));
            Assert.Equal(paths, entry.ExplorerTabPaths, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            if (windowHandle != IntPtr.Zero && !baseline.Contains(windowHandle))
                CloseTestExplorerWindow(windowHandle);
        }
    }

    [Fact]
    public async Task Live_four_window_twelve_tab_three_desktop_capture_when_enabled()
    {
        if (Environment.GetEnvironmentVariable("WINDOWANCHOR_LIVE_EXPLORER_SMOKE") != "1")
            return;

        using var directory = new TestDirectory();
        string[] dirs = Enumerable.Range(1, 10)
            .Select(index => Path.Combine(directory.Path, $"Folder{index:00}"))
            .ToArray();
        foreach (string dir in dirs)
            Directory.CreateDirectory(dir);

        var desktopService = new VirtualDesktopAssociationService();
        List<Guid> baselineDesktops = VirtualDesktopCatalog.Read().Select(d => d.Id).ToList();
        var createdDesktops = new List<Guid>();
        var openedWindows = new List<IntPtr>();
        var tabs = new ExplorerTabSessionService();
        var inventory = new WindowInventory();
        HashSet<IntPtr> baselineWindows = inventory.EnumerateWindows().Select(w => w.Hwnd).ToHashSet();

        try
        {
            // Ensure 3 virtual desktops exist for the issue #25 fixture.
            var targetIds = new List<Guid>(baselineDesktops);
            if (targetIds.Count < 3)
            {
                var saved = Enumerable.Range(0, 3)
                    .Select(index => new SavedVirtualDesktop
                    {
                        DesktopId = index < targetIds.Count ? targetIds[index].ToString("D") : Guid.NewGuid().ToString("D"),
                        Index = index,
                        Name = $"Desktop {index + 1}"
                    })
                    .ToArray();
                VirtualDesktopTopologyResult ensured = desktopService.EnsureTopology(saved);
                Assert.Equal(VirtualDesktopAssociationStatus.Available, ensured.Status);
                foreach (Guid id in ensured.DesktopMap.Values.Distinct())
                {
                    if (!baselineDesktops.Contains(id))
                        createdDesktops.Add(id);
                }
                targetIds = VirtualDesktopCatalog.Read().Select(d => d.Id).Take(3).ToList();
            }
            Assert.True(targetIds.Count >= 3);

            // 4 windows, 12 total tabs across 3 desktops, including an intentional duplicate and library first tab.
            (string[] Paths, int ActiveIndex, Guid DesktopId)[] fixture =
            [
                ([dirs[0], dirs[1], dirs[0]], 2, targetIds[0]),           // intentional duplicate (dirs[0] twice)
                ([DocumentsLibrary, dirs[2], dirs[3]], 0, targetIds[1]),  // library first tab on inactive desktop 2
                ([dirs[4], dirs[5], dirs[6]], 1, targetIds[2]),           // ordinary tabs on inactive desktop 3
                ([dirs[7], dirs[8], dirs[9]], 0, targetIds[0]),           // ordinary tabs on desktop 1
            ];

            var exclude = new HashSet<IntPtr>(baselineWindows);
            foreach ((string[] paths, int activeIndex, Guid desktopId) in fixture)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/new,\"{paths[0]}\"",
                    UseShellExecute = true
                });
                IntPtr handle = await WaitForExplorerWindowAsync(
                    tabs, paths[0], exclude, TimeSpan.FromSeconds(10));
                Assert.NotEqual(IntPtr.Zero, handle);
                exclude.Add(handle);
                openedWindows.Add(handle);

                var desired = new RestoreExplorerSession(paths, activeIndex);
                ExplorerTabRestoreResult restored = await tabs.RestoreAsync(handle, desired, CancellationToken.None);
                Assert.True(restored.Succeeded, JsonSerializer.Serialize(restored));
                _ = await WaitForExplorerSessionAsync(tabs, handle, desired, TimeSpan.FromSeconds(10));

                if (desktopService.TryGetWindowDesktopId(handle).DesktopId != desktopId)
                {
                    VirtualDesktopMoveResult moved = desktopService.TryMoveWindowToDesktop(handle, desktopId);
                    Assert.Equal(VirtualDesktopAssociationStatus.Available, moved.Status);
                }
            }

            var windows = new WindowService(inventory);
            List<WindowRecord> captured = windows.SnapshotWindows(WindowCandidatePolicy.CaptureCandidate);
            ExplorerCaptureSummary summary = windows.LastExplorerCaptureSummary;

            Assert.True(summary.IsComplete, JsonSerializer.Serialize(summary));
            Assert.Equal(ExplorerCaptureStatus.Complete, summary.Status);

            var fixtureRecords = captured
                .Where(record => record.ExplorerTabPaths.Any(path =>
                    path.StartsWith(directory.Path, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            Assert.Equal(4, fixtureRecords.Count);
            Assert.Equal(12, fixtureRecords.Sum(record => record.ExplorerTabPaths.Count));
            Assert.Equal(3, fixtureRecords.Select(record => record.VirtualDesktopId).Distinct().Count());

            WindowRecord duplicateWindow = Assert.Single(fixtureRecords, record =>
                record.ExplorerTabPaths.Count(path => string.Equals(path, dirs[0], StringComparison.OrdinalIgnoreCase)) == 2);
            Assert.Equal(3, duplicateWindow.ExplorerTabPaths.Count);

            WindowRecord libraryWindow = Assert.Single(fixtureRecords, record =>
                record.ExplorerTabPaths.Any(path => string.Equals(path, DocumentsLibrary, StringComparison.OrdinalIgnoreCase)));
            Assert.Equal(DocumentsLibrary, libraryWindow.ExplorerTabPaths[0], ignoreCase: true);
        }
        finally
        {
            foreach (IntPtr handle in openedWindows)
            {
                if (!baselineWindows.Contains(handle))
                    CloseTestExplorerWindow(handle);
            }
            foreach (Guid desktopId in createdDesktops)
                desktopService.TryRemoveDesktopForSmokeTest(desktopId);
        }
    }

    [Fact]
    public void Evaluate_distinguishes_complete_empty_partial_unavailable_and_initializing()
    {
        IntPtr w1 = new(100);
        IntPtr w2 = new(200);
        var s1 = new ExplorerWindowSession([@"C:\One", @"C:\Two"], 0);
        var s2 = new ExplorerWindowSession([@"C:\Three"], 0);

        ExplorerCaptureSummary empty = ExplorerTabSessionSnapshotBuilder.Evaluate(
            new Dictionary<IntPtr, ExplorerWindowSession>(), [], []);
        Assert.Equal(ExplorerCaptureStatus.Empty, empty.Status);
        Assert.True(empty.IsComplete);
        Assert.False(empty.HasWarning);

        ExplorerCaptureSummary complete = ExplorerTabSessionSnapshotBuilder.Evaluate(
            new Dictionary<IntPtr, ExplorerWindowSession> { [w1] = s1, [w2] = s2 },
            [w1, w2],
            [],
            isWindowInitializing: _ => false,
            countNativeTabs: handle => handle == w1 ? 2 : 1);
        Assert.Equal(ExplorerCaptureStatus.Complete, complete.Status);
        Assert.True(complete.IsComplete);
        Assert.Equal(2, complete.ExpectedWindowCount);
        Assert.Equal(2, complete.CapturedWindowCount);
        Assert.Equal(3, complete.CapturedTabCount);

        ExplorerCaptureSummary unavailable = ExplorerTabSessionSnapshotBuilder.Evaluate(
            new Dictionary<IntPtr, ExplorerWindowSession>(),
            [w1],
            [new ExplorerCaptureIssue(ExplorerCaptureIssueKind.EnumerationFailed, Detail: "COMException")]);
        Assert.Equal(ExplorerCaptureStatus.Unavailable, unavailable.Status);
        Assert.False(unavailable.IsComplete);
        Assert.True(unavailable.HasWarning);

        ExplorerCaptureSummary shellMissing = ExplorerTabSessionSnapshotBuilder.Evaluate(
            new Dictionary<IntPtr, ExplorerWindowSession>(),
            [w1],
            [new ExplorerCaptureIssue(ExplorerCaptureIssueKind.ShellUnavailable)]);
        Assert.Equal(ExplorerCaptureStatus.Unavailable, shellMissing.Status);
        Assert.False(shellMissing.IsComplete);

        ExplorerCaptureSummary initializing = ExplorerTabSessionSnapshotBuilder.Evaluate(
            new Dictionary<IntPtr, ExplorerWindowSession> { [w1] = s1 },
            [w1, w2],
            [],
            isWindowInitializing: handle => handle == w2,
            countNativeTabs: handle => handle == w1 ? 2 : 0);
        Assert.Equal(ExplorerCaptureStatus.Initializing, initializing.Status);
        Assert.False(initializing.IsComplete);
        Assert.Contains(initializing.Issues, issue =>
            issue.Kind == ExplorerCaptureIssueKind.WindowInitializing && issue.WindowHandle == 200);

        ExplorerCaptureSummary missingWindow = ExplorerTabSessionSnapshotBuilder.Evaluate(
            new Dictionary<IntPtr, ExplorerWindowSession> { [w1] = s1 },
            [w1, w2],
            [],
            isWindowInitializing: _ => false,
            countNativeTabs: handle => handle == w1 ? 2 : 1);
        Assert.Equal(ExplorerCaptureStatus.Partial, missingWindow.Status);
        Assert.Contains(missingWindow.Issues, issue =>
            issue.Kind == ExplorerCaptureIssueKind.WindowMissingFromShell && issue.WindowHandle == 200);

        ExplorerCaptureSummary tabMismatch = ExplorerTabSessionSnapshotBuilder.Evaluate(
            new Dictionary<IntPtr, ExplorerWindowSession> { [w1] = s1 },
            [w1],
            [],
            countNativeTabs: _ => 3);
        Assert.Equal(ExplorerCaptureStatus.Partial, tabMismatch.Status);
        ExplorerCaptureIssue mismatchIssue = Assert.Single(tabMismatch.Issues, issue =>
            issue.Kind == ExplorerCaptureIssueKind.TabCountMismatch && issue.WindowHandle == 100);
        Assert.Contains("2 of 3 native tab(s); 1 unmatched", mismatchIssue.Detail);

        // Degraded ShellWindows session: 2 native windows missing from ShellWindows with 5 native tabs each.
        ExplorerCaptureSummary degraded = ExplorerTabSessionSnapshotBuilder.Evaluate(
            new Dictionary<IntPtr, ExplorerWindowSession> { [w1] = s1 },
            [w1, w2],
            [],
            isWindowInitializing: _ => false,
            countNativeTabs: handle => handle == w1 ? 2 : 5);
        Assert.Equal(ExplorerCaptureStatus.Partial, degraded.Status);
        Assert.False(degraded.IsComplete);
        ExplorerCaptureIssue missingIssue = Assert.Single(degraded.Issues, issue =>
            issue.Kind == ExplorerCaptureIssueKind.WindowMissingFromShell && issue.WindowHandle == 200);
        Assert.Contains("5 native tab(s) unmatched", missingIssue.Detail);

        ExplorerCaptureSummary unreadable = ExplorerTabSessionSnapshotBuilder.Evaluate(
            new Dictionary<IntPtr, ExplorerWindowSession> { [w1] = s1 },
            [w1],
            [new ExplorerCaptureIssue(ExplorerCaptureIssueKind.EmptyLocation, 100)]);
        Assert.Equal(ExplorerCaptureStatus.Partial, unreadable.Status);

        ExplorerCaptureSummary missingTabHandle = ExplorerTabSessionSnapshotBuilder.Evaluate(
            new Dictionary<IntPtr, ExplorerWindowSession> { [w1] = s1 },
            [w1],
            [new ExplorerCaptureIssue(ExplorerCaptureIssueKind.MissingTabHandle, 100)]);
        Assert.Equal(ExplorerCaptureStatus.Partial, missingTabHandle.Status);

        ExplorerCaptureSummary failedPartial = ExplorerTabSessionSnapshotBuilder.Evaluate(
            new Dictionary<IntPtr, ExplorerWindowSession> { [w1] = s1 },
            [w1, w2],
            [],
            shellFailed: true);
        Assert.Equal(ExplorerCaptureStatus.Partial, failedPartial.Status);
        Assert.False(failedPartial.IsComplete);
    }

    [Fact]
    public void Order_by_tab_strip_handles_intentional_duplicates_and_flags_ambiguity()
    {
        IntPtr window = new(10);
        ExplorerTabObservation[] duplicateInactive =
        [
            new(window, new IntPtr(101), @"C:\Work", false, "Work"),
            new(window, new IntPtr(102), DocumentsLibrary, true, "Documents"),
            new(window, new IntPtr(103), @"C:\Work", false, "Work")
        ];
        (IReadOnlyList<ExplorerTabObservation> ordered, bool uncertain) =
            ExplorerTabSessionSnapshotBuilder.OrderByTabStripDetailed(
                duplicateInactive, ["Documents", "Work", "Work"]);
        Assert.False(uncertain);
        Assert.Equal([DocumentsLibrary, @"C:\Work", @"C:\Work"], ordered.Select(tab => tab.Location));
        Assert.True(ordered[0].IsActive);

        ExplorerTabObservation[] duplicateActive =
        [
            new(window, new IntPtr(101), @"C:\Work", false, "Work"),
            new(window, new IntPtr(102), DocumentsLibrary, false, "Documents"),
            new(window, new IntPtr(103), @"C:\Work", true, "Work")
        ];
        (_, bool activeUncertain) = ExplorerTabSessionSnapshotBuilder.OrderByTabStripDetailed(
            duplicateActive, ["Work", "Documents", "Work"]);
        Assert.True(activeUncertain);

        ExplorerTabObservation[] distinctSameName =
        [
            new(window, new IntPtr(101), @"C:\A\Notes", false, "Notes"),
            new(window, new IntPtr(102), @"C:\B\Notes", true, "Notes")
        ];
        (_, bool collisionUncertain) = ExplorerTabSessionSnapshotBuilder.OrderByTabStripDetailed(
            distinctSameName, ["Notes", "Notes"]);
        Assert.True(collisionUncertain);

        (_, bool countMismatch) = ExplorerTabSessionSnapshotBuilder.OrderByTabStripDetailed(
            distinctSameName, ["Notes"]);
        Assert.True(countMismatch);

        (_, bool emptyLabel) = ExplorerTabSessionSnapshotBuilder.OrderByTabStripDetailed(
            distinctSameName, ["Notes", ""]);
        Assert.True(emptyLabel);
    }

    [Fact]
    public void Warning_messages_distinguish_unavailable_initializing_and_partial()
    {
        string unavailable = SaveWorkspaceDialog.FormatExplorerTabWarning(
            ExplorerCaptureSummary.Unavailable(2));
        string initializing = SaveWorkspaceDialog.FormatExplorerTabWarning(
            new ExplorerCaptureSummary(ExplorerCaptureStatus.Initializing, 2, 1, 2, []));
        string partial = SaveWorkspaceDialog.FormatExplorerTabWarning(
            new ExplorerCaptureSummary(ExplorerCaptureStatus.Partial, 4, 3, 9, []));

        Assert.Contains("could not be read", unavailable, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("still loading", initializing, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("3/4 windows", partial, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Four_window_twelve_tab_three_desktop_fixture_captures_without_omissions_or_false_warnings()
    {
        Guid desktop1 = Guid.NewGuid();
        Guid desktop2 = Guid.NewGuid();
        Guid desktop3 = Guid.NewGuid();

        IntPtr h1 = new(1001);
        IntPtr h2 = new(1002);
        IntPtr h3 = new(1003);
        IntPtr h4 = new(1004);
        IntPtr hiddenHelper = new(1099);

        var rawInventory = new FakeRawWindowInventory
        {
            Windows =
            [
                FakeExplorerObserved(h1, "Alpha - File Explorer", isCloaked: false, cloakState: 0),
                FakeExplorerObserved(h2, "Documents - File Explorer", isCloaked: true, cloakState: WindowPolicyEvaluator.DwmCloakedByShell),
                FakeExplorerObserved(h3, "Build - File Explorer", isCloaked: true, cloakState: WindowPolicyEvaluator.DwmCloakedByShell),
                FakeExplorerObserved(h4, "Media - File Explorer", isCloaked: false, cloakState: 0),
                // Hidden cached CabinetWClass helper window observed on Windows 11 26300 must not count as missing.
                FakeExplorerObserved(hiddenHelper, "This PC - File Explorer", isVisible: false)
            ]
        };
        var desktops = new FakeVirtualDesktopAssociation(new Dictionary<IntPtr, (Guid Id, bool Current)>
        {
            [h1] = (desktop1, true),
            [h2] = (desktop2, false),
            [h3] = (desktop3, false),
            [h4] = (desktop1, true)
        });
        var sessions = new Dictionary<IntPtr, ExplorerWindowSession>
        {
            // 3 tabs incl. intentional duplicate C:\Work
            [h1] = new([@"C:\Work", @"C:\Projects", @"C:\Work"], 1),
            // 3 tabs incl. library first tab
            [h2] = new([DocumentsLibrary, @"C:\Docs", @"C:\Archive"], 0),
            // 3 tabs on desktop 3
            [h3] = new([@"C:\Build", @"C:\Logs", @"C:\Output"], 2),
            // 3 tabs on desktop 1
            [h4] = new([@"C:\Media", @"C:\Photos", @"C:\Audio"], 0)
        };
        var explorerCapture = new FakeExplorerSessionCapture(
            new ExplorerSessionObservation(
                new ExplorerCaptureSummary(ExplorerCaptureStatus.Complete, 4, 4, 12, []),
                sessions));

        var service = new WindowService(rawInventory, explorerTabs: explorerCapture, virtualDesktops: desktops);
        _ = service.SnapshotWindows(WindowCandidatePolicy.CaptureCandidate);

        Assert.Equal([h1, h2, h3, h4], explorerCapture.LastExpectedHandles);
        Assert.DoesNotContain(hiddenHelper, explorerCapture.LastExpectedHandles);
        Assert.Equal(ExplorerCaptureStatus.Complete, service.LastExplorerCaptureSummary.Status);
        Assert.Equal(4, service.LastExplorerCaptureSummary.ExpectedWindowCount);
        Assert.Equal(4, service.LastExplorerCaptureSummary.CapturedWindowCount);
        Assert.Equal(12, service.LastExplorerCaptureSummary.CapturedTabCount);
        Assert.True(service.LastExplorerCaptureSummary.IsComplete);
        Assert.False(service.LastExplorerTabCaptureFailed);

        // Intentional duplicate preserved with exact multiplicity.
        Assert.Equal([@"C:\Work", @"C:\Projects", @"C:\Work"], sessions[h1].TabPaths);
        Assert.Equal(1, sessions[h1].ActiveTabIndex);

        // Library first tab preserved at index 0.
        Assert.Equal(DocumentsLibrary, sessions[h2].TabPaths[0]);
        Assert.Equal(0, sessions[h2].ActiveTabIndex);

        // All 3 distinct virtual desktops are represented.
        Assert.Equal(3, new[] { desktop1, desktop2, desktop3 }.Distinct().Count());
    }

    [Fact]
    public void Window_service_surfaces_unavailable_and_partial_explorer_observations()
    {
        IntPtr h1 = new(2001);
        var raw = new FakeRawWindowInventory { Windows = [FakeExplorerObserved(h1, "Work - File Explorer")] };
        var desktops = new FakeVirtualDesktopAssociation(new Dictionary<IntPtr, (Guid Id, bool Current)>
        {
            [h1] = (Guid.NewGuid(), true)
        });
        var unavailable = new FakeExplorerSessionCapture(
            new ExplorerSessionObservation(
                ExplorerCaptureSummary.Unavailable(1, ExplorerCaptureIssueKind.EnumerationFailed, "COMException"),
                new Dictionary<IntPtr, ExplorerWindowSession>()));

        var service = new WindowService(raw, explorerTabs: unavailable, virtualDesktops: desktops);
        _ = service.SnapshotWindows(WindowCandidatePolicy.CaptureCandidate);

        Assert.Equal([h1], unavailable.LastExpectedHandles);
        Assert.Equal(ExplorerCaptureStatus.Unavailable, service.LastExplorerCaptureSummary.Status);
        Assert.False(service.LastExplorerCaptureSummary.IsComplete);
        Assert.True(service.LastExplorerTabCaptureFailed);

        // When no Explorer windows are open, capture returns Empty without querying COM.
        var emptyRaw = new FakeRawWindowInventory { Windows = [] };
        var emptyService = new WindowService(emptyRaw, explorerTabs: unavailable, virtualDesktops: desktops);
        Assert.Empty(emptyService.SnapshotWindows(WindowCandidatePolicy.CaptureCandidate));
        Assert.Equal(ExplorerCaptureStatus.Empty, emptyService.LastExplorerCaptureSummary.Status);
        Assert.True(emptyService.LastExplorerCaptureSummary.IsComplete);
        Assert.False(emptyService.LastExplorerTabCaptureFailed);
        Assert.Equal(1, unavailable.CallCount);
    }

    [Fact]
    public void Window_service_marks_initializing_explorer_window_without_calling_it_complete()
    {
        IntPtr h1 = new(3001);
        var raw = new FakeRawWindowInventory { Windows = [FakeExplorerObserved(h1, "")] };
        var desktops = new FakeVirtualDesktopAssociation(new Dictionary<IntPtr, (Guid Id, bool Current)>
        {
            [h1] = (Guid.NewGuid(), true)
        });
        var initializing = new FakeExplorerSessionCapture(
            new ExplorerSessionObservation(
                new ExplorerCaptureSummary(
                    ExplorerCaptureStatus.Initializing,
                    ExpectedWindowCount: 1,
                    CapturedWindowCount: 0,
                    CapturedTabCount: 0,
                    Issues: [new ExplorerCaptureIssue(ExplorerCaptureIssueKind.WindowInitializing, h1.ToInt64())]),
                new Dictionary<IntPtr, ExplorerWindowSession>()));

        var service = new WindowService(raw, explorerTabs: initializing, virtualDesktops: desktops);
        _ = service.SnapshotWindows(WindowCandidatePolicy.CaptureCandidate);

        Assert.Equal([h1], initializing.LastExpectedHandles);
        Assert.Equal(ExplorerCaptureStatus.Initializing, service.LastExplorerCaptureSummary.Status);
        Assert.False(service.LastExplorerCaptureSummary.IsComplete);
        Assert.True(service.LastExplorerTabCaptureFailed);
    }

    private static RestorePlan BuildPlan(
        WorkspaceEntry entry,
        bool exactTopology,
        RestoreMode mode) => RestorePlanner.Build(
        Snapshot(entry),
        new RestoreLiveInventory
        {
            Windows =
            [
                WindowIdentityExtractor.FromLive(new IntPtr(42), 4242, ExplorerRecord())
            ]
        },
        new RestoreMonitorTopology
        {
            Monitors = [new RestoreMonitor("primary", 0, 0, 0, 1920, 1080, 96, true)],
            IsExactMatch = exactTopology
        },
        mode);

    private static WorkspaceSnapshot Snapshot(WorkspaceEntry entry) => new()
    {
        WorkspaceId = Guid.NewGuid().ToString("D"),
        Name = "Explorer tabs",
        SavedAt = new DateTime(2026, 9, 26, 12, 0, 0, DateTimeKind.Utc),
        Entries = [entry]
    };

    private static WorkspaceEntry ExplorerEntry() => new()
    {
        ExecutablePath = @"C:\Windows\explorer.exe",
        ProcessName = "explorer",
        WindowClassName = "CabinetWClass",
        FilePath = @"C:\Two",
        FileConfidence = 95,
        FileSource = "EXPLORER_FOLDER",
        LaunchArg = @"C:\Two",
        ExplorerTabPaths = [@"C:\One", @"C:\Two", @"C:\Three"],
        ExplorerActiveTabIndex = 1,
        MonitorId = "primary",
        Position = ExplorerRecord()
    };

    private static WindowRecord ExplorerRecord() => new()
    {
        ExecutablePath = @"C:\Windows\explorer.exe",
        ProcessName = "explorer",
        ClassName = "CabinetWClass",
        TitleSnippet = "Two",
        FolderPath = @"C:\Two",
        ExplorerTabPaths = [@"C:\One", @"C:\Two", @"C:\Three"],
        ExplorerActiveTabIndex = 1,
        MonitorId = "primary",
        SavedDpi = 96,
        NormalRight = 800,
        NormalBottom = 600
    };

    private static AppAdapterCaptureContext Context(WindowRecord window, bool saveFiles) => new(
        window,
        saveFiles,
        new CaptureResourceSearchBudget(false, TimeSpan.Zero, default),
        Progress: null,
        ResourceProgressCurrent: 0,
        ResourceProgressTotal: 0,
        BuildFullJumpListCache: false);

    private static async Task<IntPtr> WaitForExplorerWindowAsync(
        ExplorerTabSessionService service,
        string path,
        IReadOnlySet<IntPtr> excludedHandles,
        TimeSpan timeout)
    {
        Stopwatch timer = Stopwatch.StartNew();
        while (timer.Elapsed < timeout)
        {
            KeyValuePair<IntPtr, ExplorerWindowSession> match = service.CaptureOpenWindows()
                .FirstOrDefault(item =>
                    !excludedHandles.Contains(item.Key) &&
                    item.Value.TabPaths.Any(tab =>
                        string.Equals(tab, path, StringComparison.OrdinalIgnoreCase)));
            if (match.Key != IntPtr.Zero)
                return match.Key;
            await Task.Delay(100);
        }
        return IntPtr.Zero;
    }

    private static async Task<ExplorerWindowSession> WaitForExplorerSessionAsync(
        ExplorerTabSessionService service,
        IntPtr windowHandle,
        RestoreExplorerSession desired,
        TimeSpan timeout)
    {
        Stopwatch timer = Stopwatch.StartNew();
        ExplorerWindowSession? lastObserved = null;
        IReadOnlyList<ExplorerTabObservation> lastObservations = [];
        while (timer.Elapsed < timeout)
        {
            lastObservations = service.CaptureOpenTabs();
            IReadOnlyDictionary<IntPtr, ExplorerWindowSession> sessions =
                ExplorerTabSessionSnapshotBuilder.Build(lastObservations);
            if (sessions.TryGetValue(windowHandle, out ExplorerWindowSession? observed) &&
                NormalizeCounts(observed.TabPaths).SequenceEqual(NormalizeCounts(desired.TabPaths)) &&
                observed.ActiveTabIndex >= 0 &&
                observed.ActiveTabIndex < observed.TabPaths.Count &&
                string.Equals(
                    observed.TabPaths[observed.ActiveTabIndex],
                    desired.TabPaths[desired.ActiveTabIndex],
                    StringComparison.OrdinalIgnoreCase))
            {
                return observed;
            }
            lastObserved = observed;
            await Task.Delay(100);
        }
        throw new TimeoutException(
            "The live File Explorer session did not reach the saved tab state. " +
            $"Desired={JsonSerializer.Serialize(desired)}; " +
            $"Observed={JsonSerializer.Serialize(lastObserved)}; " +
            "Handles=" + string.Join(",", lastObservations
                .Where(item => item.WindowHandle == windowHandle)
                .Select(item => $"{item.Location}|{item.TabHandle}|{item.IsActive}")));
    }

    private static IEnumerable<string> NormalizeCounts(IEnumerable<string> paths) => paths
        .GroupBy(path => path.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase)
        .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
        .Select(group => $"{group.Key}|{group.Count()}");

    private static void CloseTestExplorerWindow(IntPtr windowHandle)
    {
        // On Windows 11 26H2, WM_CLOSE on a multi-tab Explorer window can close only the active tab.
        for (int attempt = 0; attempt < 16 && IsWindow(windowHandle); attempt++)
        {
            PostMessage(windowHandle, 0x0010, IntPtr.Zero, IntPtr.Zero);
            Stopwatch wait = Stopwatch.StartNew();
            while (IsWindow(windowHandle) && wait.Elapsed < TimeSpan.FromMilliseconds(400))
                Thread.Sleep(25);
        }
    }

    private static ObservedWindow FakeExplorerObserved(
        IntPtr hwnd,
        string title,
        bool isVisible = true,
        bool isCloaked = false,
        uint cloakState = 0) => new(
            hwnd,
            ProcessId: 1234,
            OwnerHwnd: IntPtr.Zero,
            IsVisible: isVisible,
            ClassName: "CabinetWClass",
            Title: title,
            Bounds: new WindowBounds(0, 0, 1000, 700),
            ExecutablePath: @"C:\Windows\explorer.exe",
            ProcessName: "explorer",
            AppUserModelId: "",
            ExtendedStyle: 0,
            IsCloaked: isCloaked,
            RootOwnerHwnd: hwnd,
            TaskSwitcherRepresentativeHwnd: hwnd,
            VisibleBounds: new WindowBounds(0, 0, 1000, 700),
            CloakState: cloakState);

    private sealed class FakeRawWindowInventory : IRawWindowInventory
    {
        public IReadOnlyList<ObservedWindow> Windows { get; init; } = [];
        public IReadOnlyList<ObservedWindow> EnumerateWindows() => Windows;
        public bool IsWindowAlive(IntPtr hWnd) => Windows.Any(w => w.Hwnd == hWnd);
    }

    private sealed class FakeVirtualDesktopAssociation(
        IReadOnlyDictionary<IntPtr, (Guid Id, bool Current)> map) : IVirtualDesktopAssociation
    {
        public VirtualDesktopCaptureResult TryGetWindowDesktopId(IntPtr hWnd) =>
            map.TryGetValue(hWnd, out var entry)
                ? new VirtualDesktopCaptureResult(VirtualDesktopAssociationStatus.Available, entry.Id, entry.Current)
                : new VirtualDesktopCaptureResult(VirtualDesktopAssociationStatus.Unavailable);

        public VirtualDesktopMoveResult TryMoveWindowToDesktop(IntPtr hWnd, Guid desktopId) =>
            new(VirtualDesktopAssociationStatus.Unsupported);

        public VirtualDesktopTopologyResult EnsureTopology(IReadOnlyList<SavedVirtualDesktop> savedDesktops) =>
            new(VirtualDesktopAssociationStatus.Unsupported, new Dictionary<Guid, Guid>());
    }

    private sealed class FakeExplorerSessionCapture(ExplorerSessionObservation observation)
        : IExplorerTabSessionCapture
    {
        public int CallCount { get; private set; }
        public IntPtr[] LastExpectedHandles { get; private set; } = [];
        public bool LastCaptureFailed => observation.Summary.HasWarning;

        public IReadOnlyDictionary<IntPtr, ExplorerWindowSession> CaptureOpenWindows(bool useTabStripOrder = true)
        {
            CallCount++;
            return observation.Sessions;
        }

        public ExplorerSessionObservation ObserveOpenWindows(
            IReadOnlyCollection<IntPtr>? expectedWindowHandles = null,
            bool useTabStripOrder = true)
        {
            CallCount++;
            LastExpectedHandles = expectedWindowHandles?.ToArray() ?? [];
            return observation;
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(
        IntPtr windowHandle,
        uint message,
        IntPtr wParam,
        IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };
}
