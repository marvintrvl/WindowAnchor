using System.Text.Json;
using WindowAnchor.Models;
using WindowAnchor.Services;

namespace WindowAnchor.Tests;

public class ExplorerSessionAutosaveTests
{
    [Fact]
    public void Disabled_mode_has_zero_monitoring_overhead()
    {
        using var directory = new TestDirectory();
        var storage = new StorageService(directory.Path);
        var source = new FakeAutosaveSource(Observation(ExplorerCaptureStatus.Complete, [Window(@"C:\A")]));
        var hints = new FakeHintSource();

        using var service = new ExplorerSessionAutosaveService(
            storage.ExplorerRecovery,
            source,
            isRestoreActive: () => false,
            hintSource: hints);

        service.NotifyChangeHint();
        service.RunCapturePass("fallback");

        ExplorerAutosaveStatusSnapshot status = service.GetStatus();
        Assert.False(status.IsEnabled);
        Assert.False(status.IsRunning);
        Assert.Equal(0, hints.StartCount);
        Assert.Equal(0, source.CaptureCount);
        Assert.Equal(0, status.WriteCount);
        Assert.Empty(storage.ExplorerRecovery.LoadAll());
        Assert.Empty(storage.LoadAllWorkspaces());
    }

    [Fact]
    public void Enable_seeds_once_and_identical_captures_cause_zero_extra_writes()
    {
        using var directory = new TestDirectory();
        var storage = new StorageService(directory.Path);
        var now = new DateTime(2027, 1, 2, 10, 0, 0, DateTimeKind.Utc);
        var source = new FakeAutosaveSource(
            Observation(ExplorerCaptureStatus.Complete, [Window(@"C:\Work", @"C:\Docs"), Window(@"C:\Media")]));
        var hints = new FakeHintSource();

        using var service = new ExplorerSessionAutosaveService(
            storage.ExplorerRecovery,
            source,
            isRestoreActive: () => false,
            hintSource: hints,
            utcNow: () => now,
            options: new ExplorerSessionAutosaveOptions(
                CoalesceDelay: TimeSpan.FromMilliseconds(50),
                FallbackInterval: TimeSpan.FromMinutes(10)));

        service.SetEnabled(true);
        Assert.Equal(1, hints.StartCount);
        Assert.Equal(1, source.CaptureCount);
        Assert.Equal(1, service.GetStatus().WriteCount);
        Assert.Empty(storage.LoadAllWorkspaces()); // No named workspace created.

        // Reordered window list with different HWND/PID/timestamp is identical user state -> zero writes.
        now = now.AddMinutes(1);
        source.Current = Observation(
            ExplorerCaptureStatus.Complete,
            [
                Window(@"C:\Media").WithHwnd(999, 8888, 99999),
                Window(@"C:\Work", @"C:\Docs").WithHwnd(777, 7777, 88888)
            ]);
        service.RunCapturePass("fallback");

        ExplorerAutosaveStatusSnapshot status = service.GetStatus();
        Assert.Equal(2, status.ComCaptureCount);
        Assert.Equal(1, status.WriteCount);
        Assert.Equal(1, status.SkippedUnchangedCount);
        Assert.Single(storage.ExplorerRecovery.LoadAll());

        service.SetEnabled(false);
        Assert.Equal(1, hints.StopCount);
        Assert.False(service.GetStatus().IsRunning);
    }

    [Fact]
    public void Reordering_tabs_and_duplicates_update_session_without_deduplicating()
    {
        using var directory = new TestDirectory();
        var storage = new StorageService(directory.Path);
        var now = new DateTime(2027, 1, 2, 10, 0, 0, DateTimeKind.Utc);
        var source = new FakeAutosaveSource(
            Observation(ExplorerCaptureStatus.Complete, [WindowWithActive(0, @"C:\Work", @"C:\Docs", @"C:\Work")]));

        using var service = new ExplorerSessionAutosaveService(
            storage.ExplorerRecovery,
            source,
            isRestoreActive: () => false,
            utcNow: () => now,
            options: new ExplorerSessionAutosaveOptions(FallbackInterval: TimeSpan.FromMinutes(10)));

        service.SetEnabled(true);
        Assert.Equal(1, service.GetStatus().WriteCount);

        now = now.AddSeconds(5);
        source.Current = Observation(
            ExplorerCaptureStatus.Complete,
            [WindowWithActive(2, @"C:\Work", @"C:\Work", @"C:\Docs")]);
        service.RunCapturePass("change");

        Assert.Equal(2, service.GetStatus().WriteCount);
        ExplorerRecoverySnapshot latest = Assert.IsType<ExplorerRecoverySnapshot>(
            storage.ExplorerRecovery.GetLatestHealthy());
        ExplorerRecoveryWindow window = Assert.Single(latest.Windows);
        Assert.Equal([@"C:\Work", @"C:\Work", @"C:\Docs"], window.TabPaths);
        Assert.Equal(2, window.ActiveTabIndex);
    }

    [Fact]
    public async Task Burst_of_change_hints_is_coalesced_into_one_capture()
    {
        using var directory = new TestDirectory();
        var storage = new StorageService(directory.Path);
        var source = new FakeAutosaveSource(Observation(ExplorerCaptureStatus.Complete, [Window(@"C:\One")]));
        using var captured = new ManualResetEventSlim(false);
        source.OnCapture = () =>
        {
            if (source.CaptureCount >= 2)
                captured.Set();
        };

        using var service = new ExplorerSessionAutosaveService(
            storage.ExplorerRecovery,
            source,
            isRestoreActive: () => false,
            options: new ExplorerSessionAutosaveOptions(
                CoalesceDelay: TimeSpan.FromMilliseconds(80),
                FallbackInterval: TimeSpan.FromMinutes(10)));

        service.SetEnabled(true);
        Assert.Equal(1, source.CaptureCount);

        source.Current = Observation(ExplorerCaptureStatus.Complete, [Window(@"C:\One", @"C:\Two")]);
        for (int i = 0; i < 10; i++)
            service.NotifyChangeHint();

        Assert.True(captured.Wait(TimeSpan.FromSeconds(5)));
        await Task.Delay(120);

        Assert.Equal(2, source.CaptureCount); // 1 seed + 1 coalesced burst.
        Assert.Equal(10, service.GetStatus().CoalescedHintCount);
        Assert.Equal(2, service.GetStatus().WriteCount);
    }

    [Theory]
    [InlineData(ExplorerCaptureStatus.Partial)]
    [InlineData(ExplorerCaptureStatus.Unavailable)]
    [InlineData(ExplorerCaptureStatus.Initializing)]
    public void Incomplete_capture_cannot_replace_prior_valid_snapshot(ExplorerCaptureStatus badStatus)
    {
        using var directory = new TestDirectory();
        var storage = new StorageService(directory.Path);
        var now = new DateTime(2027, 1, 2, 10, 0, 0, DateTimeKind.Utc);
        var source = new FakeAutosaveSource(Observation(ExplorerCaptureStatus.Complete, [Window(@"C:\Good")]));

        using var service = new ExplorerSessionAutosaveService(
            storage.ExplorerRecovery,
            source,
            isRestoreActive: () => false,
            utcNow: () => now,
            options: new ExplorerSessionAutosaveOptions(FallbackInterval: TimeSpan.FromMinutes(10)));

        service.SetEnabled(true);
        string? initialId = storage.ExplorerRecovery.GetLatestHealthy()?.SnapshotId;

        now = now.AddSeconds(10);
        source.Current = Observation(badStatus, [Window(@"C:\Partial")]);
        service.RunCapturePass("change");

        ExplorerAutosaveStatusSnapshot status = service.GetStatus();
        Assert.Equal(1, status.WriteCount);
        Assert.Equal(1, status.SkippedIncompleteCount);
        Assert.Equal(badStatus, status.LastCaptureStatus);
        Assert.Equal(initialId, storage.ExplorerRecovery.GetLatestHealthy()?.SnapshotId);
    }

    [Fact]
    public void Pauses_while_restoring_or_session_locked()
    {
        using var directory = new TestDirectory();
        var storage = new StorageService(directory.Path);
        bool restoring = true;
        var source = new FakeAutosaveSource(Observation(ExplorerCaptureStatus.Complete, [Window(@"C:\Work")]));

        using var service = new ExplorerSessionAutosaveService(
            storage.ExplorerRecovery,
            source,
            isRestoreActive: () => restoring,
            options: new ExplorerSessionAutosaveOptions(FallbackInterval: TimeSpan.FromMinutes(10)));

        service.SetEnabled(true);
        Assert.Equal(0, source.CaptureCount);
        Assert.Equal(1, service.GetStatus().SkippedPausedCount);

        restoring = false;
        service.SetSessionLocked(true);
        service.RunCapturePass("fallback");
        Assert.Equal(0, source.CaptureCount);
        Assert.Equal(2, service.GetStatus().SkippedPausedCount);

        service.SetSessionLocked(false);
        service.RunCapturePass("fallback");
        Assert.Equal(1, source.CaptureCount);
        Assert.Equal(1, service.GetStatus().WriteCount);
    }

    [Fact]
    public void Failed_write_and_corrupt_revision_leave_prior_valid_state_readable()
    {
        using var directory = new TestDirectory();
        var writer = new FailingAtomicFileWriter();
        var now = new DateTime(2027, 1, 2, 10, 0, 0, DateTimeKind.Utc);
        var repository = new ExplorerRecoveryRepository(
            Path.Combine(directory.Path, "explorer-recovery"),
            writer,
            utcNow: () => now);

        var first = new ExplorerRecoverySnapshot
        {
            SnapshotId = Guid.NewGuid().ToString("D"),
            CapturedAtUtc = now,
            CaptureStatus = ExplorerCaptureStatus.Complete,
            Windows = [Window(@"C:\Safe")]
        };
        repository.Save(first);

        writer.FailNext = true;
        Assert.Throws<IOException>(() => repository.Save(new ExplorerRecoverySnapshot
        {
            SnapshotId = Guid.NewGuid().ToString("D"),
            CapturedAtUtc = now.AddSeconds(5),
            CaptureStatus = ExplorerCaptureStatus.Complete,
            Windows = [Window(@"C:\Crashed")]
        }));

        // Also plant a corrupt newest file on disk.
        File.WriteAllText(
            Path.Combine(directory.Path, "explorer-recovery", "20270102T100020000Z-corrupt.explorer-session.json"),
            "{not valid json");

        Assert.Equal(first.SnapshotId, repository.GetLatestHealthy()?.SnapshotId);
        Assert.Equal([@"C:\Safe"], Assert.Single(repository.GetLatestNonEmpty()!.Windows).TabPaths);
    }

    [Fact]
    public void Empty_snapshots_and_retention_preserve_latest_non_empty_candidate()
    {
        using var directory = new TestDirectory();
        var now = new DateTime(2027, 1, 2, 10, 0, 0, DateTimeKind.Utc);
        var repository = new ExplorerRecoveryRepository(
            Path.Combine(directory.Path, "explorer-recovery"),
            retention: new ExplorerRecoveryRetentionPolicy(MaximumCount: 2, MaximumAge: TimeSpan.FromHours(1)),
            utcNow: () => now);

        var nonEmpty = new ExplorerRecoverySnapshot
        {
            SnapshotId = Guid.NewGuid().ToString("D"),
            CapturedAtUtc = now,
            CaptureStatus = ExplorerCaptureStatus.Complete,
            Windows = [Window(@"C:\Important")]
        };
        repository.Save(nonEmpty);

        // Save 3 later intentional empty snapshots that exceed both count and age limits.
        for (int i = 1; i <= 3; i++)
        {
            now = now.AddHours(2);
            repository.Save(new ExplorerRecoverySnapshot
            {
                SnapshotId = Guid.NewGuid().ToString("D"),
                CapturedAtUtc = now,
                CaptureStatus = ExplorerCaptureStatus.Empty,
                Windows = []
            });
        }

        Assert.Equal(ExplorerCaptureStatus.Empty, repository.GetLatestHealthy()?.CaptureStatus);
        Assert.Equal(nonEmpty.SnapshotId, repository.GetLatestNonEmpty()?.SnapshotId);
    }

    [Fact]
    public void Settings_v11_migrates_to_v12_with_explorer_protection_disabled()
    {
        const string v11Json = """
            {
              "schemaVersion": 11,
              "startupBehavior": 0,
              "notificationsEnabled": true,
              "diagnosticLogLevel": 1,
              "browserTabRestorePolicy": 0,
              "temporaryDisplayRecoveryMode": 1,
              "minimumVisibleWindowAreaRatio": 0.25,
              "enableVirtualDesktopAssociation": false
            }
            """;
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };

        MigratedDocument<AppSettings> migrated = SettingsSchemaMigrator.Migrate(v11Json, [], options);

        Assert.Equal(AppSettings.CurrentSchemaVersion, migrated.Value.SchemaVersion);
        Assert.False(migrated.Value.ExplorerSessionProtectionEnabled);
        Assert.True(migrated.WasMigrated);
    }

    [Fact]
    public void Retention_protects_pinned_latest_non_empty_and_prior_session_under_byte_cap()
    {
        using var directory = new TestDirectory();
        var now = new DateTime(2027, 1, 2, 10, 0, 0, DateTimeKind.Utc);
        var repository = new ExplorerRecoveryRepository(
            Path.Combine(directory.Path, "explorer-recovery"),
            retention: new ExplorerRecoveryRetentionPolicy(
                MaximumCount: 2,
                MaximumAge: TimeSpan.FromDays(1),
                MaximumBytes: 1200),
            utcNow: () => now);

        var pinned = new ExplorerRecoverySnapshot
        {
            SnapshotId = Guid.NewGuid().ToString("D"),
            CapturedAtUtc = now,
            CaptureStatus = ExplorerCaptureStatus.Complete,
            Windows = [Window(@"C:\Pinned")]
        };
        repository.Save(pinned);
        Assert.True(repository.SetPinned(pinned.SnapshotId, true));

        var disposable = new ExplorerRecoverySnapshot
        {
            SnapshotId = Guid.NewGuid().ToString("D"),
            CapturedAtUtc = now.AddMinutes(5),
            CaptureStatus = ExplorerCaptureStatus.Complete,
            Windows = [Window(@"C:\Disposable")]
        };
        repository.Save(disposable);

        var priorNonEmpty = new ExplorerRecoverySnapshot
        {
            SnapshotId = Guid.NewGuid().ToString("D"),
            CapturedAtUtc = now.AddMinutes(10),
            CaptureStatus = ExplorerCaptureStatus.Complete,
            Windows = [Window(@"C:\PriorSession")]
        };
        repository.Save(priorNonEmpty);

        var latestNonEmpty = new ExplorerRecoverySnapshot
        {
            SnapshotId = Guid.NewGuid().ToString("D"),
            CapturedAtUtc = now.AddMinutes(15),
            CaptureStatus = ExplorerCaptureStatus.Complete,
            Windows = [Window(@"C:\LatestSession")]
        };
        repository.Save(latestNonEmpty);

        IReadOnlyList<ExplorerRecoverySnapshot> remaining = repository.LoadAll();
        string[] ids = remaining.Select(s => s.SnapshotId).ToArray();
        Assert.Contains(pinned.SnapshotId, ids);
        Assert.Contains(priorNonEmpty.SnapshotId, ids);
        Assert.Contains(latestNonEmpty.SnapshotId, ids);
        Assert.DoesNotContain(disposable.SnapshotId, ids);

        // Unpinning allows retention to prune it on the next maintenance pass.
        Assert.True(repository.SetPinned(pinned.SnapshotId, false));
        Assert.DoesNotContain(pinned.SnapshotId, repository.LoadAll().Select(s => s.SnapshotId));
    }

    [Fact]
    public void User_pause_and_clear_history_keep_named_workspaces_and_checkpoints_isolated()
    {
        using var directory = new TestDirectory();
        var storage = new StorageService(directory.Path);
        var named = new WorkspaceSnapshot
        {
            WorkspaceId = Guid.NewGuid().ToString("D"),
            Name = "Keep me",
            SavedAt = DateTime.UtcNow
        };
        storage.NamedWorkspaces.Save(named);

        var source = new FakeAutosaveSource(Observation(ExplorerCaptureStatus.Complete, [Window(@"C:\Alpha")]));
        using var service = new ExplorerSessionAutosaveService(
            storage.ExplorerRecovery,
            source,
            isRestoreActive: () => false,
            options: new ExplorerSessionAutosaveOptions(FallbackInterval: TimeSpan.FromMinutes(10)));

        service.SetEnabled(true);
        Assert.Equal(1, service.GetStatus().WriteCount);

        service.SetPaused(true);
        Assert.True(service.GetStatus().IsPaused);
        source.Current = Observation(ExplorerCaptureStatus.Complete, [Window(@"C:\Beta")]);
        service.RunCapturePass("change");
        Assert.Equal(1, service.GetStatus().WriteCount);
        Assert.Equal(1, service.GetStatus().SkippedPausedCount);

        service.ClearHistory();
        Assert.Empty(storage.ExplorerRecovery.LoadAll());
        Assert.Single(storage.LoadAllWorkspaces()); // Named workspace untouched.

        service.SetPaused(false);
        service.RunCapturePass("change");
        Assert.Equal(2, service.GetStatus().WriteCount);
        Assert.Single(storage.ExplorerRecovery.LoadAll());
    }

    [Fact]
    public void Stats_report_corrupt_files_and_last_good_survives_restart()
    {
        using var directory = new TestDirectory();
        string recoveryDir = Path.Combine(directory.Path, "explorer-recovery");
        var now = new DateTime(2027, 1, 2, 10, 0, 0, DateTimeKind.Utc);
        var firstInstance = new ExplorerRecoveryRepository(recoveryDir, utcNow: () => now);
        var good = new ExplorerRecoverySnapshot
        {
            SnapshotId = Guid.NewGuid().ToString("D"),
            CapturedAtUtc = now,
            CaptureStatus = ExplorerCaptureStatus.Complete,
            Windows = [Window(@"C:\RecoverMe")]
        };
        firstInstance.Save(good);
        File.WriteAllText(Path.Combine(recoveryDir, "20270102T100500000Z-bad.explorer-session.json"), "{broken");

        // Fresh repository instance simulates process restart after crash.
        var restarted = new ExplorerRecoveryRepository(recoveryDir, utcNow: () => now.AddMinutes(5));
        ExplorerRecoveryHistoryStats stats = restarted.GetStats();
        Assert.Equal(1, stats.HealthyCount);
        Assert.Equal(1, stats.NonEmptyCount);
        Assert.Equal(1, stats.CorruptFileCount);
        Assert.True(stats.TotalBytes > 0);
        Assert.Equal(good.SnapshotId, restarted.GetLastKnownGoodCandidate()?.SnapshotId);
    }

    private static ExplorerAutosaveObservation Observation(
        ExplorerCaptureStatus status,
        IReadOnlyList<ExplorerRecoveryWindow> windows) =>
        new(
            new ExplorerCaptureSummary(
                status,
                windows.Count,
                status is ExplorerCaptureStatus.Complete or ExplorerCaptureStatus.Empty ? windows.Count : 0,
                status is ExplorerCaptureStatus.Complete ? windows.Sum(w => w.TabPaths.Count) : 0,
                status is ExplorerCaptureStatus.Complete or ExplorerCaptureStatus.Empty
                    ? (IReadOnlyList<ExplorerCaptureIssue>)[]
                    : [new ExplorerCaptureIssue(ExplorerCaptureIssueKind.EnumerationFailed)]),
            "mon-fp",
            windows);

    private static ExplorerRecoveryWindow Window(params string[] tabs) => WindowWithActive(0, tabs);

    private static ExplorerRecoveryWindow WindowWithActive(int activeIndex, params string[] tabs) => new()
    {
        WindowHandle = 100,
        ProcessId = 1234,
        ProcessStartTimeUtcTicks = 1000,
        TabPaths = tabs.ToList(),
        ActiveTabIndex = activeIndex,
        FolderPath = tabs.Length > 0 ? tabs[activeIndex] : "",
        MonitorId = "mon-1",
        NormalRight = 1000,
        NormalBottom = 700,
        SavedDpi = 96,
        VirtualDesktopId = "desktop-1"
    };

    private sealed class FakeAutosaveSource(ExplorerAutosaveObservation initial) : IExplorerAutosaveSource
    {
        public ExplorerAutosaveObservation Current { get; set; } = initial;
        public int CaptureCount { get; private set; }
        public Action? OnCapture { get; set; }

        public ExplorerAutosaveObservation Capture()
        {
            CaptureCount++;
            OnCapture?.Invoke();
            return Current;
        }
    }

    private sealed class FakeHintSource : IExplorerChangeHintSource
    {
        public int StartCount { get; private set; }
        public int StopCount { get; private set; }
        public void Start(Action onHint) => StartCount++;
        public void Stop() => StopCount++;
        public void Dispose() => Stop();
    }

    private sealed class FailingAtomicFileWriter : IAtomicFileWriter
    {
        private readonly AtomicFileWriter _inner = new();
        public bool FailNext { get; set; }

        public void WriteAllText(string path, string content)
        {
            if (FailNext)
            {
                FailNext = false;
                throw new IOException("Simulated write crash.");
            }
            _inner.WriteAllText(path, content);
        }
    }
}

internal static class ExplorerRecoveryWindowTestExtensions
{
    internal static ExplorerRecoveryWindow WithHwnd(
        this ExplorerRecoveryWindow window,
        long hwnd,
        uint pid,
        long startTicks)
    {
        window.WindowHandle = hwnd;
        window.ProcessId = pid;
        window.ProcessStartTimeUtcTicks = startTicks;
        return window;
    }
}
