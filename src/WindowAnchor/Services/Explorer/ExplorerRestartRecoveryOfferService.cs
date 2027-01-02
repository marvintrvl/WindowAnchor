using System;
using System.Collections.Generic;
using System.Linq;
using WindowAnchor.Services;

namespace WindowAnchor.Services;

/// <summary>Identifies one running explorer.exe process generation.</summary>
public readonly record struct ExplorerProcessGeneration(uint ProcessId, long StartTimeUtcTicks);

/// <summary>Pending, non-mutating offer to recover a prior Explorer session after restart.</summary>
public sealed record ExplorerRecoveryOffer(
    ExplorerRecoverySnapshot Candidate,
    DateTime DetectedAtUtc,
    string GenerationKey);

/// <summary>
/// Detects Explorer process-generation restarts while opted into session protection, waits
/// boundedly for shell/native restoration to settle, skips offers when native restore already
/// returned all windows, and offers recovery at most once per candidate generation.
/// Never triggers automatic mutations or restores.
/// </summary>
public sealed class ExplorerRestartRecoveryOfferService
{
    private readonly Func<ExplorerRecoverySnapshot?> _getLastKnownGood;
    private readonly Func<DateTime> _utcNow;
    private readonly TimeSpan _settleTimeout;
    private readonly object _sync = new();

    private HashSet<ExplorerProcessGeneration>? _previousGenerations;
    private readonly HashSet<string> _offeredSnapshotIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dismissedSnapshotIds = new(StringComparer.OrdinalIgnoreCase);

    private bool _awaitingSettle;
    private DateTime _restartDetectedAtUtc;
    private string _pendingGenerationKey = "";
    private ExplorerRecoverySnapshot? _pendingCandidate;
    private ExplorerRecoveryOffer? _activeOffer;

    /// <summary>Raised once when a restart recovery offer is ready to show to the user.</summary>
    public event EventHandler<ExplorerRecoveryOffer>? OfferReady;

    public ExplorerRestartRecoveryOfferService(
        ExplorerRecoveryRepository repository,
        TimeSpan? settleTimeout = null,
        Func<DateTime>? utcNow = null)
        : this(
            () => repository.GetLastKnownGoodCandidate(),
            settleTimeout,
            utcNow)
    {
    }

    internal ExplorerRestartRecoveryOfferService(
        Func<ExplorerRecoverySnapshot?> getLastKnownGood,
        TimeSpan? settleTimeout = null,
        Func<DateTime>? utcNow = null)
    {
        _getLastKnownGood = getLastKnownGood ?? throw new ArgumentNullException(nameof(getLastKnownGood));
        _settleTimeout = settleTimeout ?? TimeSpan.FromSeconds(4);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        if (_settleTimeout < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(settleTimeout), "Settle timeout cannot be negative.");
    }

    /// <summary>Currently active un-dismissed recovery offer, if any.</summary>
    public ExplorerRecoveryOffer? PendingOffer
    {
        get
        {
            lock (_sync)
                return _activeOffer;
        }
    }

    /// <summary>Dismisses the current offer and suppresses future offers for that snapshot ID.</summary>
    public void DismissPendingOffer()
    {
        lock (_sync)
        {
            if (_activeOffer is not null)
                _dismissedSnapshotIds.Add(_activeOffer.Candidate.SnapshotId);
            _activeOffer = null;
            _awaitingSettle = false;
            _pendingCandidate = null;
        }
    }

    /// <summary>Clears the active offer after the user launches recovery (does not delete history).</summary>
    public void MarkPendingOfferAccepted()
    {
        lock (_sync)
        {
            if (_activeOffer is not null)
                _offeredSnapshotIds.Add(_activeOffer.Candidate.SnapshotId);
            _activeOffer = null;
            _awaitingSettle = false;
            _pendingCandidate = null;
        }
    }

    /// <summary>Resets baseline tracking when protection is disabled.</summary>
    public void Reset()
    {
        lock (_sync)
        {
            _previousGenerations = null;
            _awaitingSettle = false;
            _pendingCandidate = null;
            _activeOffer = null;
        }
    }

    /// <summary>
    /// Evaluates one observation of live Explorer process generations and currently open windows.
    /// Safe to call on every autosave observation; performs no I/O or UI work when no restart occurred.
    /// </summary>
    public ExplorerRecoveryOffer? Observe(
        IReadOnlyCollection<ExplorerProcessGeneration> currentGenerations,
        IReadOnlyList<ExplorerRecoveryWindow> currentWindows)
    {
        ArgumentNullException.ThrowIfNull(currentGenerations);
        ArgumentNullException.ThrowIfNull(currentWindows);

        var currentSet = new HashSet<ExplorerProcessGeneration>(
            currentGenerations.Where(generation => generation.ProcessId != 0));
        DateTime now = _utcNow();
        ExplorerRecoveryOffer? offerToRaise = null;

        lock (_sync)
        {
            // First observation after startup/enable establishes the baseline without offering.
            if (_previousGenerations is null)
            {
                _previousGenerations = currentSet;
                return null;
            }

            // Detect genuine restart: previously seen generation(s) all disappeared (or primary shell restarted).
            bool allPreviousExited = _previousGenerations.Count > 0 &&
                !_previousGenerations.Overlaps(currentSet);
            if (allPreviousExited)
            {
                ExplorerRecoverySnapshot? candidate = _getLastKnownGood();
                if (candidate is { IsComplete: true, Windows.Count: > 0 } &&
                    !_dismissedSnapshotIds.Contains(candidate.SnapshotId) &&
                    !_offeredSnapshotIds.Contains(candidate.SnapshotId))
                {
                    _awaitingSettle = true;
                    _restartDetectedAtUtc = now;
                    _pendingCandidate = candidate;
                    _pendingGenerationKey = BuildGenerationKey(currentSet);
                }
            }

            _previousGenerations = currentSet;

            if (!_awaitingSettle || _pendingCandidate is null)
                return null;

            // Wait until the shell is back and the bounded settle window has elapsed.
            if (currentSet.Count == 0 || now - _restartDetectedAtUtc < _settleTimeout)
                return null;

            ExplorerRecoverySnapshot settledCandidate = _pendingCandidate;
            _awaitingSettle = false;
            _pendingCandidate = null;

            // If native restart already returned all saved windows and tab multiplicities -> no offer.
            if (AreAllSavedWindowsPresent(settledCandidate.Windows, currentWindows))
                return null;

            // Re-check suppression in case user dismissed or accepted while settling.
            if (_dismissedSnapshotIds.Contains(settledCandidate.SnapshotId) ||
                _offeredSnapshotIds.Contains(settledCandidate.SnapshotId))
            {
                return null;
            }

            _offeredSnapshotIds.Add(settledCandidate.SnapshotId);
            offerToRaise = new ExplorerRecoveryOffer(
                settledCandidate,
                _restartDetectedAtUtc,
                _pendingGenerationKey);
            _activeOffer = offerToRaise;
        }

        if (offerToRaise is not null)
            OfferReady?.Invoke(this, offerToRaise);

        return offerToRaise;
    }

    /// <summary>
    /// Returns true when every saved Explorer window's ordered tab occurrences (including duplicates)
    /// are already matched one-to-one by currently open Explorer windows.
    /// </summary>
    internal static bool AreAllSavedWindowsPresent(
        IReadOnlyList<ExplorerRecoveryWindow> savedWindows,
        IReadOnlyList<ExplorerRecoveryWindow> openWindows)
    {
        if (savedWindows.Count == 0)
            return true;
        if (openWindows.Count < savedWindows.Count)
            return false;

        var available = openWindows.Select(BuildNormalizedTabMultiset).ToList();
        foreach (ExplorerRecoveryWindow saved in savedWindows)
        {
            string expected = BuildNormalizedTabMultiset(saved);
            int matchIndex = available.FindIndex(candidate =>
                string.Equals(candidate, expected, StringComparison.Ordinal));
            if (matchIndex < 0)
                return false;
            available.RemoveAt(matchIndex);
        }

        return true;
    }

    private static string BuildNormalizedTabMultiset(ExplorerRecoveryWindow window) =>
        string.Join(
            '\u001F',
            window.TabPaths
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => path.Trim().Replace('/', '\\').TrimEnd('\\').ToUpperInvariant())
                .OrderBy(path => path, StringComparer.Ordinal));

    private static string BuildGenerationKey(IEnumerable<ExplorerProcessGeneration> generations) =>
        string.Join(
            ',',
            generations
                .OrderBy(g => g.StartTimeUtcTicks)
                .ThenBy(g => g.ProcessId)
                .Select(g => $"{g.ProcessId}:{g.StartTimeUtcTicks}"));
}
