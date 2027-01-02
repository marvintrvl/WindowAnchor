using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace WindowAnchor.Services;

/// <summary>One independently grouped File Explorer window captured for session recovery.</summary>
public sealed class ExplorerRecoveryWindow
{
    /// <summary>Observed HWND at capture time (informational only; never trusted across restarts).</summary>
    public long WindowHandle { get; set; }

    /// <summary>Hosting explorer.exe process ID at capture time.</summary>
    public uint ProcessId { get; set; }

    /// <summary>
    /// Hosting explorer.exe start time in UTC ticks, used to distinguish a restarted process even
    /// when Windows reuses the same PID.
    /// </summary>
    public long ProcessStartTimeUtcTicks { get; set; }

    /// <summary>Ordered tab paths preserving intentional duplicate occurrences.</summary>
    public List<string> TabPaths { get; set; } = [];

    /// <summary>Zero-based index of the active tab inside <see cref="TabPaths"/>.</summary>
    public int ActiveTabIndex { get; set; }

    /// <summary>Active tab location (filesystem path or Shell namespace).</summary>
    public string FolderPath { get; set; } = "";

    public string MonitorId { get; set; } = "";
    public int ShowCmd { get; set; } = 1;
    public int NormalLeft { get; set; }
    public int NormalTop { get; set; }
    public int NormalRight { get; set; }
    public int NormalBottom { get; set; }
    public uint SavedDpi { get; set; } = 96;
    public string VirtualDesktopId { get; set; } = "";
    public bool? IsOnCurrentVirtualDesktop { get; set; }
}

/// <summary>
/// Immutable, versioned Explorer recovery snapshot stored under <c>explorer-recovery/</c>.
/// Completely separate from named workspaces, pre-restore Undo checkpoints, and temporary captures.
/// </summary>
public sealed class ExplorerRecoverySnapshot
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string SnapshotId { get; set; } = "";
    public DateTime CapturedAtUtc { get; set; }
    public string Reason { get; set; } = "";
    public string ContentFingerprint { get; set; } = "";
    public ExplorerCaptureStatus CaptureStatus { get; set; } = ExplorerCaptureStatus.Empty;
    public string MonitorFingerprint { get; set; } = "";
    public int ProcessGenerationCount { get; set; }
    public bool IsPinned { get; set; }
    public List<ExplorerRecoveryWindow> Windows { get; set; } = [];

    public bool IsComplete => CaptureStatus is ExplorerCaptureStatus.Complete or ExplorerCaptureStatus.Empty;
}

/// <summary>Summary statistics for Explorer recovery history storage.</summary>
public sealed record ExplorerRecoveryHistoryStats(
    int HealthyCount,
    int NonEmptyCount,
    int PinnedCount,
    int CorruptFileCount,
    long TotalBytes,
    DateTime? LatestHealthyAtUtc,
    DateTime? LatestNonEmptyAtUtc);

/// <summary>
/// Computes canonical content hashes for Explorer recovery sessions so identical captures produce
/// zero disk writes while preserving window grouping, tab order, duplicate occurrences, active tab,
/// monitor, geometry, state, and virtual desktop membership.
/// </summary>
internal static class ExplorerRecoveryFingerprint
{
    internal static string Compute(
        IReadOnlyList<ExplorerRecoveryWindow> windows,
        string monitorFingerprint)
    {
        ArgumentNullException.ThrowIfNull(windows);

        string[] windowSignatures = windows
            .Select(BuildWindowSignature)
            .OrderBy(signature => signature, StringComparer.Ordinal)
            .ToArray();

        var builder = new StringBuilder();
        builder.Append("v1|");
        builder.Append(monitorFingerprint ?? "");
        builder.Append('|');
        builder.Append(windowSignatures.Length);
        foreach (string signature in windowSignatures)
        {
            builder.Append('\n');
            builder.Append(signature);
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash);
    }

    private static string BuildWindowSignature(ExplorerRecoveryWindow window)
    {
        // Intentionally excludes WindowHandle, ProcessId, and ProcessStartTimeUtcTicks so a
        // process restart or re-enumeration with identical user state does not create noise.
        var builder = new StringBuilder();
        builder.Append(window.VirtualDesktopId ?? "").Append('|');
        builder.Append(window.MonitorId ?? "").Append('|');
        builder.Append(window.ShowCmd).Append('|');
        builder.Append(window.NormalLeft).Append(',');
        builder.Append(window.NormalTop).Append(',');
        builder.Append(window.NormalRight).Append(',');
        builder.Append(window.NormalBottom).Append('|');
        builder.Append(window.SavedDpi).Append('|');
        builder.Append(window.ActiveTabIndex).Append('|');
        builder.Append(NormalizeLocation(window.FolderPath)).Append('|');
        builder.Append(window.TabPaths.Count);
        foreach (string tab in window.TabPaths)
        {
            builder.Append('\u001F');
            builder.Append(NormalizeLocation(tab));
        }
        return builder.ToString();
    }

    private static string NormalizeLocation(string? location)
    {
        if (string.IsNullOrWhiteSpace(location))
            return "";
        string trimmed = location.Trim().Replace('/', '\\');
        return trimmed.ToUpperInvariant();
    }
}
