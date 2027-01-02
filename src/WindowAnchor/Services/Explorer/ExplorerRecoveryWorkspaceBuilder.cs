using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WindowAnchor.Models;

namespace WindowAnchor.Services;

/// <summary>
/// Converts a healthy <see cref="ExplorerRecoverySnapshot"/> into a transient, Explorer-only
/// <see cref="WorkspaceSnapshot"/> so recovery reuses the existing Resume planner, preview,
/// cancellation, and progress executor without a second restore pipeline.
/// </summary>
internal static class ExplorerRecoveryWorkspaceBuilder
{
    internal static bool CanRecover(ExplorerRecoverySnapshot? snapshot) =>
        snapshot is { IsComplete: true } && snapshot.Windows.Count > 0;

    internal static WorkspaceSnapshot BuildSnapshot(
        ExplorerRecoverySnapshot recovery,
        IReadOnlyList<MonitorInfo>? currentMonitors = null,
        string? explorerExecutablePath = null)
    {
        ArgumentNullException.ThrowIfNull(recovery);
        if (!CanRecover(recovery))
        {
            throw new InvalidOperationException(
                "Only a healthy, non-empty Explorer recovery snapshot can be restored.");
        }

        string explorerExe = string.IsNullOrWhiteSpace(explorerExecutablePath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")
            : explorerExecutablePath;
        string workspaceId = Guid.TryParse(recovery.SnapshotId, out Guid parsedId)
            ? parsedId.ToString("D")
            : Guid.NewGuid().ToString("D");

        var snapshot = new WorkspaceSnapshot
        {
            WorkspaceId = workspaceId,
            Name = $"Recovered Explorer session ({recovery.CapturedAtUtc.ToLocalTime():HH:mm})",
            MonitorFingerprint = recovery.MonitorFingerprint,
            SavedAt = recovery.CapturedAtUtc,
            SavedWithFiles = true,
            DefaultRestoreMode = RestoreModeKind.Resume,
            Monitors = currentMonitors?.ToList() ?? [],
            Entries = [],
            VirtualDesktops = [],
            BrowserSessions = []
        };

        // Preserve distinct virtual desktop IDs so the existing topology mapper reconstructs them.
        string[] desktopIds = recovery.Windows
            .Select(window => window.VirtualDesktopId)
            .Where(id => Guid.TryParse(id, out _))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        for (int index = 0; index < desktopIds.Length; index++)
        {
            snapshot.VirtualDesktops.Add(new SavedVirtualDesktop
            {
                DesktopId = desktopIds[index],
                Name = $"Desktop {index + 1}",
                Index = index
            });
        }

        for (int index = 0; index < recovery.Windows.Count; index++)
        {
            ExplorerRecoveryWindow window = recovery.Windows[index];
            List<string> tabs = window.TabPaths
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .ToList();
            if (tabs.Count == 0 && !string.IsNullOrWhiteSpace(window.FolderPath))
                tabs.Add(window.FolderPath);
            if (tabs.Count == 0)
                continue;

            int activeIndex = Math.Clamp(window.ActiveTabIndex, 0, tabs.Count - 1);
            string activePath = !string.IsNullOrWhiteSpace(window.FolderPath)
                ? window.FolderPath
                : tabs[activeIndex];
            string leaf = GetDisplayLeaf(activePath);
            string title = tabs.Count > 1
                ? $"{leaf} and {tabs.Count - 1} more tab{(tabs.Count - 1 == 1 ? "" : "s")} - File Explorer"
                : $"{leaf} - File Explorer";

            var record = new WindowRecord
            {
                ExecutablePath = explorerExe,
                ProcessName = "explorer",
                ClassName = "CabinetWClass",
                DisplayName = "File Explorer",
                TitleSnippet = title,
                ShowCmd = window.ShowCmd == 0 ? 1 : window.ShowCmd,
                NormalLeft = window.NormalLeft,
                NormalTop = window.NormalTop,
                NormalRight = window.NormalRight,
                NormalBottom = window.NormalBottom,
                SavedDpi = window.SavedDpi > 0 ? window.SavedDpi : 96,
                FolderPath = activePath,
                ExplorerTabPaths = tabs,
                ExplorerActiveTabIndex = activeIndex,
                MonitorId = window.MonitorId,
                VirtualDesktopId = window.VirtualDesktopId,
                IsOnCurrentVirtualDesktop = window.IsOnCurrentVirtualDesktop
            };

            string entryId = StableDocumentId.Create(
                "explorer-recovery-entry-v1",
                workspaceId,
                index.ToString(System.Globalization.CultureInfo.InvariantCulture));
            snapshot.Entries.Add(new WorkspaceEntry
            {
                EntryId = entryId,
                ExecutablePath = explorerExe,
                ProcessName = "explorer",
                WindowClassName = "CabinetWClass",
                FilePath = activePath,
                FileConfidence = 95,
                FileSource = "EXPLORER_FOLDER",
                LaunchArg = activePath,
                ExplorerTabPaths = tabs.ToList(),
                ExplorerActiveTabIndex = activeIndex,
                MonitorId = window.MonitorId,
                Position = record
            });
        }

        if (snapshot.Entries.Count == 0)
        {
            throw new InvalidOperationException(
                "The Explorer recovery snapshot contains no restorable windows or tabs.");
        }

        snapshot.EnsureLayoutVariants();
        return snapshot;
    }

    private static string GetDisplayLeaf(string location)
    {
        if (ExplorerTabSessionService.IsShellLocation(location))
        {
            int slash = location.LastIndexOf('\\');
            string leaf = slash >= 0 && slash < location.Length - 1
                ? location[(slash + 1)..]
                : location;
            return leaf.EndsWith(".library-ms", StringComparison.OrdinalIgnoreCase)
                ? leaf[..^".library-ms".Length]
                : leaf;
        }

        string trimmed = location.TrimEnd('\\', '/');
        string name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? location : name;
    }
}
