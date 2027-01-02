using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using WindowAnchor.Models;
using WindowAnchor.Native;

namespace WindowAnchor.Services;

/// <summary>Result of one Explorer autosave observation pass.</summary>
internal sealed record ExplorerAutosaveObservation(
    ExplorerCaptureSummary Summary,
    string MonitorFingerprint,
    IReadOnlyList<ExplorerRecoveryWindow> Windows,
    IReadOnlyList<ExplorerProcessGeneration>? ProcessGenerations = null);

/// <summary>Boundary supplying live Explorer observations for session autosave.</summary>
internal interface IExplorerAutosaveSource
{
    ExplorerAutosaveObservation Capture();
}

/// <summary>Optional native event-hint source (out-of-context WinEvents; never injected into Explorer).</summary>
internal interface IExplorerChangeHintSource : IDisposable
{
    void Start(Action onHint);
    void Stop();
}

/// <summary>Tuning bounds for automatic Explorer session autosave.</summary>
public sealed record ExplorerSessionAutosaveOptions(
    TimeSpan? CoalesceDelay = null,
    TimeSpan? FallbackInterval = null)
{
    public TimeSpan EffectiveCoalesceDelay => CoalesceDelay ?? TimeSpan.FromSeconds(2);
    public TimeSpan EffectiveFallbackInterval => FallbackInterval ?? TimeSpan.FromSeconds(30);
}

/// <summary>Immutable counters and status reported for Explorer session autosave.</summary>
public sealed record ExplorerAutosaveStatusSnapshot(
    bool IsEnabled,
    bool IsPaused,
    bool IsSessionLocked,
    bool IsRunning,
    int CaptureAttemptCount,
    int ComCaptureCount,
    int WriteCount,
    int SkippedUnchangedCount,
    int SkippedIncompleteCount,
    int SkippedPausedCount,
    int CoalescedHintCount,
    DateTime? LastCaptureAtUtc,
    DateTime? LastSavedAtUtc,
    ExplorerCaptureStatus? LastCaptureStatus);

/// <summary>
/// Opt-in automatic File Explorer session autosave service.
/// When disabled, no timers run, no WinEvent hooks are registered, and zero COM calls are issued.
/// Incomplete, unavailable, or initializing captures can never overwrite prior valid snapshots,
/// and no named workspaces are created or modified.
/// </summary>
public sealed class ExplorerSessionAutosaveService : IDisposable
{
    private readonly ExplorerRecoveryRepository _repository;
    private readonly IExplorerAutosaveSource _source;
    private readonly IExplorerChangeHintSource? _hintSource;
    private readonly ExplorerRestartRecoveryOfferService? _restartOfferService;
    private readonly Func<bool> _isRestoreActive;
    private readonly Func<DateTime> _utcNow;
    private readonly ExplorerSessionAutosaveOptions _options;
    private readonly object _sync = new();

    private Timer? _debounceTimer;
    private Timer? _fallbackTimer;
    private bool _enabled;
    private bool _paused;
    private bool _running;
    private bool _sessionLocked;
    private bool _seeded;
    private bool _disposed;
    private bool _captureInFlight;
    private bool _pendingRescan;
    private string? _lastCommittedFingerprint;

    private int _captureAttemptCount;
    private int _comCaptureCount;
    private int _writeCount;
    private int _skippedUnchangedCount;
    private int _skippedIncompleteCount;
    private int _skippedPausedCount;
    private int _coalescedHintCount;
    private DateTime? _lastCaptureAtUtc;
    private DateTime? _lastSavedAtUtc;
    private ExplorerCaptureStatus? _lastCaptureStatus;

    /// <summary>Raised whenever status or last-saved timestamp changes.</summary>
    public event EventHandler? StatusChanged;

    public ExplorerSessionAutosaveService(
        ExplorerRecoveryRepository repository,
        WindowService windowService,
        MonitorService monitorService,
        Func<bool> isRestoreActive,
        ExplorerRestartRecoveryOfferService? restartOfferService = null,
        ExplorerSessionAutosaveOptions? options = null)
        : this(
            repository,
            new WindowServiceExplorerAutosaveSource(windowService, monitorService),
            isRestoreActive,
            new OutOfContextExplorerWinEventHintSource(),
            restartOfferService,
            utcNow: null,
            options)
    {
    }

    internal ExplorerSessionAutosaveService(
        ExplorerRecoveryRepository repository,
        IExplorerAutosaveSource source,
        Func<bool> isRestoreActive,
        IExplorerChangeHintSource? hintSource = null,
        ExplorerRestartRecoveryOfferService? restartOfferService = null,
        Func<DateTime>? utcNow = null,
        ExplorerSessionAutosaveOptions? options = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _isRestoreActive = isRestoreActive ?? throw new ArgumentNullException(nameof(isRestoreActive));
        _hintSource = hintSource;
        _restartOfferService = restartOfferService;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _options = options ?? new ExplorerSessionAutosaveOptions();
        if (_options.EffectiveCoalesceDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "CoalesceDelay cannot be negative.");
        if (_options.EffectiveFallbackInterval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "FallbackInterval must be positive.");

        _lastCommittedFingerprint = _repository.GetLatestHealthy()?.ContentFingerprint;
    }

    /// <summary>Returns a point-in-time status and metrics snapshot.</summary>
    public ExplorerAutosaveStatusSnapshot GetStatus()
    {
        lock (_sync)
        {
            return new ExplorerAutosaveStatusSnapshot(
                _enabled,
                _paused,
                _sessionLocked,
                _running,
                _captureAttemptCount,
                _comCaptureCount,
                _writeCount,
                _skippedUnchangedCount,
                _skippedIncompleteCount,
                _skippedPausedCount,
                _coalescedHintCount,
                _lastCaptureAtUtc,
                _lastSavedAtUtc,
                _lastCaptureStatus);
        }
    }

    /// <summary>
    /// Enables or disables automatic Explorer monitoring. Disabling immediately stops timers and
    /// unhooks WinEvents so disabled mode incurs zero background overhead.
    /// </summary>
    public void SetEnabled(bool enabled)
    {
        bool shouldSeed = false;
        lock (_sync)
        {
            if (_disposed || _enabled == enabled)
                return;

            _enabled = enabled;
            if (enabled)
            {
                _seeded = false;
                _running = true;
                _debounceTimer = new Timer(OnDebounceElapsed, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _fallbackTimer = new Timer(
                    OnFallbackElapsed,
                    null,
                    _options.EffectiveFallbackInterval,
                    _options.EffectiveFallbackInterval);
                _hintSource?.Start(NotifyChangeHint);
                shouldSeed = true;
            }
            else
            {
                StopMonitoringLocked();
            }
        }

        if (shouldSeed)
            RunCapturePass("seed");

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Pauses or resumes automatic captures without discarding existing history.</summary>
    public void SetPaused(bool paused)
    {
        bool runAfterResume = false;
        lock (_sync)
        {
            if (_disposed || _paused == paused)
                return;
            _paused = paused;
            runAfterResume = !paused && _enabled && _running && !_sessionLocked;
        }

        if (runAfterResume)
            NotifyChangeHint();

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Clears Explorer recovery history only (never named workspaces or Undo checkpoints) and
    /// resets deduplication so the next healthy capture re-seeds history.
    /// </summary>
    public void ClearHistory()
    {
        _repository.Clear();
        lock (_sync)
        {
            _lastCommittedFingerprint = null;
            _seeded = false;
            _lastSavedAtUtc = null;
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Updates session-lock pause state (Windows lock/unlock notification).</summary>
    public void SetSessionLocked(bool locked)
    {
        bool runAfterUnlock = false;
        lock (_sync)
        {
            if (_disposed || _sessionLocked == locked)
                return;
            _sessionLocked = locked;
            runAfterUnlock = !locked && _enabled && _running;
        }

        if (runAfterUnlock)
            NotifyChangeHint();

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Signals a possible Explorer change. Rapid hints are coalesced behind
    /// <see cref="ExplorerSessionAutosaveOptions.EffectiveCoalesceDelay"/>.
    /// </summary>
    public void NotifyChangeHint()
    {
        lock (_sync)
        {
            if (_disposed || !_enabled || !_running)
                return;

            _coalescedHintCount++;
            _debounceTimer?.Change(_options.EffectiveCoalesceDelay, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Executes one synchronous capture/evaluate/persist cycle (used by seed, timers, and tests).</summary>
    internal void RunCapturePass(string reason)
    {
        lock (_sync)
        {
            if (_disposed || !_enabled)
                return;

            if (_captureInFlight)
            {
                _pendingRescan = true;
                return;
            }

            if (_paused || _sessionLocked || _isRestoreActive())
            {
                _skippedPausedCount++;
                return;
            }

            _captureInFlight = true;
            _captureAttemptCount++;
        }

        bool raiseChanged = false;
        bool rescanAfter = false;
        try
        {
            ExplorerAutosaveObservation observation = _source.Capture();
            DateTime now = _utcNow();
            bool shouldSave = false;
            string effectiveReason = reason;
            string? fingerprint = null;

            lock (_sync)
            {
                _comCaptureCount++;
                _lastCaptureAtUtc = now;
                _lastCaptureStatus = observation.Summary.Status;
                raiseChanged = true;

                if (!observation.Summary.IsComplete)
                {
                    _skippedIncompleteCount++;
                }
                else
                {
                    fingerprint = ExplorerRecoveryFingerprint.Compute(
                        observation.Windows,
                        observation.MonitorFingerprint);
                    if (!_seeded)
                    {
                        _seeded = true;
                        effectiveReason = "seed";
                    }

                    if (string.Equals(fingerprint, _lastCommittedFingerprint, StringComparison.Ordinal))
                    {
                        _skippedUnchangedCount++;
                    }
                    else
                    {
                        shouldSave = true;
                    }
                }
            }

            if (observation.Summary.IsComplete && _restartOfferService is not null)
            {
                IReadOnlyList<ExplorerProcessGeneration> generations = observation.ProcessGenerations
                    ?? observation.Windows
                        .Where(window => window.ProcessId != 0)
                        .Select(window => new ExplorerProcessGeneration(window.ProcessId, window.ProcessStartTimeUtcTicks))
                        .Distinct()
                        .ToArray();
                _restartOfferService.Observe(generations, observation.Windows);
            }

            if (shouldSave && fingerprint is not null)
            {
                int processGenerations = observation.Windows
                    .Where(window => window.ProcessId != 0)
                    .Select(window => (window.ProcessId, window.ProcessStartTimeUtcTicks))
                    .Distinct()
                    .Count();

                var snapshot = new ExplorerRecoverySnapshot
                {
                    SchemaVersion = ExplorerRecoverySnapshot.CurrentSchemaVersion,
                    SnapshotId = Guid.NewGuid().ToString("D"),
                    CapturedAtUtc = now,
                    Reason = effectiveReason,
                    ContentFingerprint = fingerprint,
                    CaptureStatus = observation.Summary.Status,
                    MonitorFingerprint = observation.MonitorFingerprint,
                    ProcessGenerationCount = processGenerations,
                    Windows = observation.Windows.ToList()
                };

                _repository.Save(snapshot);

                lock (_sync)
                {
                    _lastCommittedFingerprint = fingerprint;
                    _lastSavedAtUtc = now;
                    _writeCount++;
                }

                AppLogger.Debug(
                    "explorer.recovery_snapshot_saved",
                    "Saved an automatic Explorer recovery snapshot",
                    LogField.Public("reason", effectiveReason),
                    LogField.Public("windowCount", snapshot.Windows.Count),
                    LogField.Public("tabCount", snapshot.Windows.Sum(window => window.TabPaths.Count)),
                    LogField.Public("captureStatus", snapshot.CaptureStatus));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn(
                "explorer.recovery_autosave_failed",
                "Automatic Explorer session capture failed; prior snapshot retained",
                ex,
                LogField.Public("errorCategory", "explorer_autosave"));
        }
        finally
        {
            lock (_sync)
            {
                _captureInFlight = false;
                if (_pendingRescan && !_disposed && _enabled && _running)
                {
                    _pendingRescan = false;
                    rescanAfter = true;
                }
            }
        }

        if (raiseChanged)
            StatusChanged?.Invoke(this, EventArgs.Empty);
        if (rescanAfter)
            NotifyChangeHint();
    }

    private void OnDebounceElapsed(object? state) => RunCapturePass("change");

    private void OnFallbackElapsed(object? state) => RunCapturePass("fallback");

    private void StopMonitoringLocked()
    {
        _running = false;
        _pendingRescan = false;
        _restartOfferService?.Reset();
        _hintSource?.Stop();
        _debounceTimer?.Dispose();
        _debounceTimer = null;
        _fallbackTimer?.Dispose();
        _fallbackTimer = null;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
            _enabled = false;
            StopMonitoringLocked();
            _hintSource?.Dispose();
        }
    }
}

internal sealed class WindowServiceExplorerAutosaveSource(
    WindowService windowService,
    MonitorService monitorService) : IExplorerAutosaveSource
{
    public ExplorerAutosaveObservation Capture()
    {
        List<MonitorInfo> monitors = monitorService.GetCurrentMonitors();
        string monitorFingerprint = monitorService.GetCurrentMonitorFingerprint();
        List<WindowRecord> records = windowService.SnapshotWindows(
            WindowCandidatePolicy.CaptureCandidate,
            monitors);
        ExplorerCaptureSummary summary = windowService.LastExplorerCaptureSummary;

        // Record distinct explorer.exe process generations without touching Process.MainModule.
        var processGenerations = new List<(uint Pid, long StartTicks)>();
        foreach (System.Diagnostics.Process process in System.Diagnostics.Process.GetProcessesByName("explorer"))
        {
            using (process)
            {
                try
                {
                    processGenerations.Add(((uint)process.Id, process.StartTime.ToUniversalTime().Ticks));
                }
                catch
                {
                    processGenerations.Add(((uint)process.Id, 0));
                }
            }
        }
        uint primaryPid = processGenerations.Count > 0 ? processGenerations[0].Pid : 0;
        long primaryStart = processGenerations.Count > 0 ? processGenerations[0].StartTicks : 0;

        List<ExplorerRecoveryWindow> explorerWindows = [];
        foreach (WindowRecord record in records.Where(IsExplorerRecord))
        {
            List<string> tabPaths = record.ExplorerTabPaths.Count > 0
                ? record.ExplorerTabPaths.ToList()
                : !string.IsNullOrWhiteSpace(record.FolderPath)
                    ? [record.FolderPath]
                    : [];
            int activeIndex = tabPaths.Count == 0
                ? 0
                : Math.Clamp(record.ExplorerActiveTabIndex, 0, tabPaths.Count - 1);

            explorerWindows.Add(new ExplorerRecoveryWindow
            {
                ProcessId = primaryPid,
                ProcessStartTimeUtcTicks = primaryStart,
                TabPaths = tabPaths,
                ActiveTabIndex = activeIndex,
                FolderPath = record.FolderPath,
                MonitorId = record.MonitorId,
                ShowCmd = record.ShowCmd,
                NormalLeft = record.NormalLeft,
                NormalTop = record.NormalTop,
                NormalRight = record.NormalRight,
                NormalBottom = record.NormalBottom,
                SavedDpi = record.SavedDpi,
                VirtualDesktopId = record.VirtualDesktopId,
                IsOnCurrentVirtualDesktop = record.IsOnCurrentVirtualDesktop
            });
        }

        ExplorerProcessGeneration[] distinctGenerations = processGenerations
            .Select(item => new ExplorerProcessGeneration(item.Pid, item.StartTicks))
            .Distinct()
            .ToArray();
        return new ExplorerAutosaveObservation(summary, monitorFingerprint, explorerWindows, distinctGenerations);
    }

    private static bool IsExplorerRecord(WindowRecord record) =>
        record.ClassName == NativeMethodsExplorer.ExplorerWindowClass &&
        ProcessIdentityNormalizer.Normalize(record.ProcessName) == "explorer";
}

/// <summary>
/// Lightweight out-of-context WinEvent listener that observes Explorer window/tab creation,
/// destruction, rename, and move-size completion without injecting any DLL into Explorer.
/// Must be started/stopped from a thread with a Windows message pump (WPF dispatcher thread).
/// </summary>
internal sealed class OutOfContextExplorerWinEventHintSource : IExplorerChangeHintSource
{
    private const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
    private const uint EVENT_OBJECT_CREATE = 0x8000;
    private const uint EVENT_OBJECT_DESTROY = 0x8001;
    private const uint EVENT_OBJECT_NAMECHANGE = 0x800C;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    private const int OBJID_WINDOW = 0;

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hWnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    private WinEventDelegate? _callback;
    private IntPtr _moveSizeHook;
    private IntPtr _objectHook;
    private Action? _onHint;

    public void Start(Action onHint)
    {
        Stop();
        _onHint = onHint;
        _callback = OnWinEvent;
        _moveSizeHook = SetWinEventHook(
            EVENT_SYSTEM_MOVESIZEEND,
            EVENT_SYSTEM_MOVESIZEEND,
            IntPtr.Zero,
            _callback,
            0,
            0,
            WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        _objectHook = SetWinEventHook(
            EVENT_OBJECT_CREATE,
            EVENT_OBJECT_NAMECHANGE,
            IntPtr.Zero,
            _callback,
            0,
            0,
            WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
    }

    public void Stop()
    {
        if (_moveSizeHook != IntPtr.Zero)
        {
            UnhookWinEvent(_moveSizeHook);
            _moveSizeHook = IntPtr.Zero;
        }
        if (_objectHook != IntPtr.Zero)
        {
            UnhookWinEvent(_objectHook);
            _objectHook = IntPtr.Zero;
        }
        _callback = null;
        _onHint = null;
    }

    public void Dispose() => Stop();

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hWnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (hWnd == IntPtr.Zero || idObject != OBJID_WINDOW)
            return;
        if (eventType is not (EVENT_SYSTEM_MOVESIZEEND or EVENT_OBJECT_CREATE or
            EVENT_OBJECT_DESTROY or EVENT_OBJECT_NAMECHANGE))
            return;

        var className = new StringBuilder(64);
        int length = NativeMethodsWindow.GetClassName(hWnd, className, className.Capacity);
        if (length <= 0)
            return;

        string cls = className.ToString();
        if (cls.Equals(NativeMethodsExplorer.ExplorerWindowClass, StringComparison.Ordinal) ||
            cls.Equals(NativeMethodsExplorer.ExplorerTabWindowClass, StringComparison.Ordinal))
        {
            _onHint?.Invoke();
        }
    }
}
