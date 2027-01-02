using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindowAnchor.Services;

/// <summary>Bounded retention rules for automatic Explorer session recovery history.</summary>
public sealed record ExplorerRecoveryRetentionPolicy(
    int MaximumCount = 20,
    TimeSpan? MaximumAge = null,
    long MaximumBytes = 50L * 1024 * 1024)
{
    public TimeSpan EffectiveMaximumAge => MaximumAge ?? TimeSpan.FromDays(7);
}

/// <summary>
/// Isolated, atomic repository for automatic File Explorer session recovery snapshots stored under
/// <c>explorer-recovery/</c>. Only complete observations may be committed, and pruning preserves the
/// newest healthy non-empty snapshot so an intentional empty close cannot wipe recoverable state.
/// </summary>
public sealed class ExplorerRecoveryRepository
{
    private const string FileSuffix = ".explorer-session.json";
    private readonly string _directory;
    private readonly IAtomicFileWriter _writer;
    private readonly ExplorerRecoveryRetentionPolicy _retention;
    private readonly Func<DateTime> _utcNow;
    private readonly object _sync = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    internal ExplorerRecoveryRepository(
        string directory,
        IAtomicFileWriter? writer = null,
        ExplorerRecoveryRetentionPolicy? retention = null,
        Func<DateTime>? utcNow = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = directory;
        _writer = writer ?? new AtomicFileWriter();
        _retention = retention ?? new ExplorerRecoveryRetentionPolicy();
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        if (_retention.MaximumCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(retention), "MaximumCount must be positive.");
        if (_retention.EffectiveMaximumAge <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(retention), "MaximumAge must be positive.");
        if (_retention.MaximumBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(retention), "MaximumBytes must be positive.");
    }

    /// <summary>
    /// Atomically commits a complete recovery snapshot and applies bounded retention. Throws if
    /// the snapshot is incomplete or invalid so corrupt/partial state cannot overwrite history.
    /// </summary>
    public void Save(ExplorerRecoverySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!snapshot.IsComplete)
        {
            throw new InvalidOperationException(
                $"Cannot commit an incomplete Explorer recovery snapshot (status={snapshot.CaptureStatus}).");
        }
        if (string.IsNullOrWhiteSpace(snapshot.SnapshotId) || !Guid.TryParse(snapshot.SnapshotId, out _))
            snapshot.SnapshotId = Guid.NewGuid().ToString("D");
        if (snapshot.CapturedAtUtc == default)
            snapshot.CapturedAtUtc = _utcNow();
        if (string.IsNullOrWhiteSpace(snapshot.ContentFingerprint))
        {
            snapshot.ContentFingerprint = ExplorerRecoveryFingerprint.Compute(
                snapshot.Windows,
                snapshot.MonitorFingerprint);
        }

        lock (_sync)
        {
            Directory.CreateDirectory(_directory);
            string fileName = $"{snapshot.CapturedAtUtc:yyyyMMddTHHmmssfffZ}-{snapshot.SnapshotId}{FileSuffix}";
            string path = Path.Combine(_directory, fileName);
            string json = JsonSerializer.Serialize(snapshot, JsonOptions);
            _writer.WriteAllText(path, json);
            PruneCore();
        }
    }

    /// <summary>Returns the newest healthy recovery snapshot (which may be intentional Empty).</summary>
    public ExplorerRecoverySnapshot? GetLatestHealthy()
    {
        lock (_sync)
        {
            return LoadAllCore().FirstOrDefault();
        }
    }

    /// <summary>Returns the newest healthy snapshot containing at least one Explorer window.</summary>
    public ExplorerRecoverySnapshot? GetLatestNonEmpty()
    {
        lock (_sync)
        {
            return LoadAllCore().FirstOrDefault(snapshot => snapshot.Windows.Count > 0);
        }
    }

    /// <summary>
    /// Returns the newest recoverable non-empty snapshot (explicitly distinct from an intentional
    /// empty close or suspect/corrupt file).
    /// </summary>
    public ExplorerRecoverySnapshot? GetLastKnownGoodCandidate() => GetLatestNonEmpty();

    /// <summary>Returns storage and health statistics for the recovery repository.</summary>
    public ExplorerRecoveryHistoryStats GetStats()
    {
        lock (_sync)
        {
            if (!Directory.Exists(_directory))
                return new ExplorerRecoveryHistoryStats(0, 0, 0, 0, 0, null, null);

            (List<(string Path, ExplorerRecoverySnapshot Snapshot, long Bytes)> healthy, int corruptCount) =
                ScanDirectoryCore();
            List<ExplorerRecoverySnapshot> ordered = healthy
                .Select(item => item.Snapshot)
                .OrderByDescending(snapshot => snapshot.CapturedAtUtc)
                .ThenByDescending(snapshot => snapshot.SnapshotId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new ExplorerRecoveryHistoryStats(
                HealthyCount: ordered.Count,
                NonEmptyCount: ordered.Count(snapshot => snapshot.Windows.Count > 0),
                PinnedCount: ordered.Count(snapshot => snapshot.IsPinned),
                CorruptFileCount: corruptCount,
                TotalBytes: healthy.Sum(item => item.Bytes),
                LatestHealthyAtUtc: ordered.FirstOrDefault()?.CapturedAtUtc,
                LatestNonEmptyAtUtc: ordered.FirstOrDefault(snapshot => snapshot.Windows.Count > 0)?.CapturedAtUtc);
        }
    }

    /// <summary>Pins or unpins a healthy recovery snapshot so retention never prunes it.</summary>
    public bool SetPinned(string snapshotId, bool pinned)
    {
        if (string.IsNullOrWhiteSpace(snapshotId))
            return false;

        lock (_sync)
        {
            (List<(string Path, ExplorerRecoverySnapshot Snapshot, long Bytes)> healthy, _) =
                ScanDirectoryCore();
            (string path, ExplorerRecoverySnapshot snapshot, _) = healthy.FirstOrDefault(item =>
                string.Equals(item.Snapshot.SnapshotId, snapshotId, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(path) || snapshot is null)
                return false;

            snapshot.IsPinned = pinned;
            string json = JsonSerializer.Serialize(snapshot, JsonOptions);
            _writer.WriteAllText(path, json);
            PruneCore();
            return true;
        }
    }

    /// <summary>Deletes a single recovery snapshot by ID without touching named workspaces or checkpoints.</summary>
    public bool Delete(string snapshotId)
    {
        if (string.IsNullOrWhiteSpace(snapshotId))
            return false;

        lock (_sync)
        {
            (List<(string Path, ExplorerRecoverySnapshot Snapshot, long Bytes)> healthy, _) =
                ScanDirectoryCore();
            (string path, ExplorerRecoverySnapshot snapshot, _) = healthy.FirstOrDefault(item =>
                string.Equals(item.Snapshot.SnapshotId, snapshotId, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(path) || snapshot is null)
                return false;

            try
            {
                File.Delete(path);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }

    /// <summary>Returns all readable healthy recovery snapshots ordered newest first.</summary>
    public IReadOnlyList<ExplorerRecoverySnapshot> LoadAll()
    {
        lock (_sync)
        {
            return LoadAllCore();
        }
    }

    /// <summary>Removes all Explorer recovery snapshots without touching named workspaces or checkpoints.</summary>
    public void Clear()
    {
        lock (_sync)
        {
            if (!Directory.Exists(_directory))
                return;
            foreach (string file in Directory.GetFiles(_directory, $"*{FileSuffix}"))
            {
                try { File.Delete(file); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private List<ExplorerRecoverySnapshot> LoadAllCore()
    {
        if (!Directory.Exists(_directory))
            return [];

        (List<(string Path, ExplorerRecoverySnapshot Snapshot, long Bytes)> healthy, _) =
            ScanDirectoryCore();
        return healthy
            .Select(item => item.Snapshot)
            .OrderByDescending(snapshot => snapshot.CapturedAtUtc)
            .ThenByDescending(snapshot => snapshot.SnapshotId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private (List<(string Path, ExplorerRecoverySnapshot Snapshot, long Bytes)> Healthy, int CorruptCount)
        ScanDirectoryCore()
    {
        if (!Directory.Exists(_directory))
            return ([], 0);

        var healthy = new List<(string Path, ExplorerRecoverySnapshot Snapshot, long Bytes)>();
        int corruptCount = 0;
        foreach (string file in Directory.GetFiles(_directory, $"*{FileSuffix}"))
        {
            try
            {
                string json = File.ReadAllText(file);
                ExplorerRecoverySnapshot? snapshot =
                    JsonSerializer.Deserialize<ExplorerRecoverySnapshot>(json, JsonOptions);
                if (snapshot is null ||
                    snapshot.SchemaVersion != ExplorerRecoverySnapshot.CurrentSchemaVersion ||
                    !snapshot.IsComplete)
                {
                    corruptCount++;
                    continue;
                }
                long bytes = new FileInfo(file).Length;
                healthy.Add((file, snapshot, bytes));
            }
            catch
            {
                // Corrupt or partially written files are skipped safely so older healthy revisions remain usable.
                corruptCount++;
            }
        }

        return (healthy, corruptCount);
    }

    private void PruneCore()
    {
        if (!Directory.Exists(_directory))
            return;

        DateTime cutoff = _utcNow().Subtract(_retention.EffectiveMaximumAge);
        (List<(string Path, ExplorerRecoverySnapshot Snapshot, long Bytes)> entries, _) =
            ScanDirectoryCore();

        entries.Sort((left, right) =>
        {
            int byTime = right.Snapshot.CapturedAtUtc.CompareTo(left.Snapshot.CapturedAtUtc);
            return byTime != 0
                ? byTime
                : string.Compare(right.Snapshot.SnapshotId, left.Snapshot.SnapshotId, StringComparison.OrdinalIgnoreCase);
        });

        // Protect: newest healthy snapshot, newest non-empty last-known-good candidate,
        // prior distinct non-empty session candidate, and every explicitly pinned snapshot.
        string? protectedLatestId = entries.FirstOrDefault().Snapshot?.SnapshotId;
        string[] nonEmptyIds = entries
            .Where(item => item.Snapshot.Windows.Count > 0)
            .Select(item => item.Snapshot.SnapshotId)
            .Take(2)
            .ToArray();
        var protectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (protectedLatestId is not null)
            protectedIds.Add(protectedLatestId);
        foreach (string id in nonEmptyIds)
            protectedIds.Add(id);

        long totalBytes = entries.Sum(item => item.Bytes);
        var deletedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Pass 1: prune by count and age (newest-first index).
        for (int index = 0; index < entries.Count; index++)
        {
            (string path, ExplorerRecoverySnapshot snapshot, long bytes) = entries[index];
            if (snapshot.IsPinned || protectedIds.Contains(snapshot.SnapshotId))
                continue;

            bool exceedsCount = index >= _retention.MaximumCount;
            bool exceedsAge = snapshot.CapturedAtUtc < cutoff;
            if ((exceedsCount || exceedsAge) && TryDeleteFile(path))
            {
                deletedPaths.Add(path);
                totalBytes -= bytes;
            }
        }

        // Pass 2: if still over the byte budget, prune oldest unprotected snapshots.
        for (int index = entries.Count - 1; index >= 0 && totalBytes > _retention.MaximumBytes; index--)
        {
            (string path, ExplorerRecoverySnapshot snapshot, long bytes) = entries[index];
            if (deletedPaths.Contains(path) || snapshot.IsPinned || protectedIds.Contains(snapshot.SnapshotId))
                continue;

            if (TryDeleteFile(path))
            {
                deletedPaths.Add(path);
                totalBytes -= bytes;
            }
        }
    }

    private static bool TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
