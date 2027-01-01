using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using OpenMcdf;
using System.Text;

namespace WindowAnchor.Services;

public class JumpListService
{
    private readonly string _jumpListDir;

    // Cache: extension (lower, with dot) → resolved handler exe path (lower)
    private readonly Dictionary<string, string> _handlerCache = new(StringComparer.OrdinalIgnoreCase);

    // Cross-save cache: file path → (lastWriteTimeUtc, length, raw extracted paths before existence checks).
    private readonly Dictionary<string, (DateTime LastWriteUtc, long Length, List<string> RawPaths)> _parsedFileCache =
        new(StringComparer.OrdinalIgnoreCase);

    // Snapshot cache mode: enabled once per snapshot pass; full directory indexes are built lazily
    // only if a window misses the direct per-exe CRC-64 hash lookup.
    private bool _snapshotCacheActive;
    private bool _fullSnapshotIndexBuilt;
    private Dictionary<string, List<string>>? _snapshotCache;
    private Dictionary<string, List<string>>? _directExeCache;
    private Dictionary<string, List<string>>? _processNameCache;

    // Well-known mapping of file extension → process name (no .exe, lower-case).
    private static readonly Dictionary<string, string> ExtensionToProcessName =
        new(StringComparer.OrdinalIgnoreCase)
    {
        // Word
        [".doc"]  = "winword", [".docx"] = "winword", [".docm"] = "winword",
        [".dot"]  = "winword", [".dotx"] = "winword", [".dotm"] = "winword",
        [".rtf"]  = "winword", [".odt"]  = "winword",
        // Excel
        [".xls"]  = "excel", [".xlsx"] = "excel", [".xlsm"] = "excel",
        [".xlsb"] = "excel", [".xlt"]  = "excel", [".xltx"] = "excel",
        [".csv"]  = "excel", [".ods"]  = "excel",
        // PowerPoint
        [".ppt"]  = "powerpnt", [".pptx"] = "powerpnt", [".pptm"] = "powerpnt",
        [".pot"]  = "powerpnt", [".potx"] = "powerpnt", [".pps"]  = "powerpnt",
        [".ppsx"] = "powerpnt", [".odp"]  = "powerpnt",
        // Adobe Acrobat / Reader
        [".pdf"]  = "acrord32",
        // Notepad / plain text
        [".txt"]  = "notepad", [".log"]  = "notepad",
        // Notepad++
        [".npp"]  = "notepad++",
    };

    private static ulong ComputeAppIdHash(string appId) => JumpListAppIdHasher.Compute(appId);

    public JumpListService()
    {
        _jumpListDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Windows\Recent\AutomaticDestinations");
    }

    /// <summary>
    /// Prepares a per-snapshot cache session. The full <c>AutomaticDestinations</c> scan is
    /// deferred until a window actually misses its direct per-executable CRC-64 Jump List lookup.
    /// </summary>
    public void BuildSnapshotCache()
    {
        _snapshotCacheActive = true;
        _fullSnapshotIndexBuilt = false;
        _snapshotCache = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        _directExeCache = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        _processNameCache = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
    }

    private void EnsureFullSnapshotIndexBuilt()
    {
        if (_fullSnapshotIndexBuilt)
            return;
        _fullSnapshotIndexBuilt = true;

        if (!Directory.Exists(_jumpListDir))
            return;

        var handlerSets = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var processSets = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (string jlFile in Directory.EnumerateFiles(_jumpListDir, "*.automaticDestinations-ms"))
        {
            foreach (string path in ParseJumpListFileRaw(jlFile))
            {
                string ext = Path.GetExtension(path);
                if (string.IsNullOrEmpty(ext))
                    continue;

                string? handler = GetDefaultHandlerExe(ext);
                if (handler != null)
                {
                    if (!handlerSets.TryGetValue(handler, out var hSet))
                    {
                        hSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        handlerSets[handler] = hSet;
                        _snapshotCache![handler] = new List<string>();
                    }
                    if (hSet.Add(path))
                        _snapshotCache![handler].Add(path);
                }

                if (ExtensionToProcessName.TryGetValue(ext, out string? procName))
                {
                    if (!processSets.TryGetValue(procName, out var pSet))
                    {
                        pSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        processSets[procName] = pSet;
                        _processNameCache![procName] = new List<string>();
                    }
                    if (pSet.Add(path))
                        _processNameCache![procName].Add(path);
                }
            }
        }
    }

    /// <summary>Releases the snapshot index built for the current capture pass.</summary>
    public void ClearSnapshotCache()
    {
        _snapshotCacheActive = false;
        _fullSnapshotIndexBuilt = false;
        _snapshotCache = null;
        _directExeCache = null;
        _processNameCache = null;
    }

    /// <summary>
    /// Returns up to <paramref name="maxFiles"/> recently-opened file paths for <paramref name="executablePath"/>.
    /// Resolution order is preserved: direct per-exe hash, handler index, then known process-name index.
    /// </summary>
    public List<string> GetRecentFilesForApp(string executablePath, int maxFiles = 10) =>
        GetRecentFilesForApp(executablePath, maxFiles, verifyExistence: true);

    internal List<string> GetRecentFilesForApp(string executablePath, int maxFiles, bool verifyExistence)
    {
        string exeNorm = executablePath.ToLowerInvariant();
        string procName = Path.GetFileNameWithoutExtension(exeNorm);

        if (_snapshotCacheActive)
        {
            // 1. Direct per-exe jump-list lookup via CRC-64 AppID hash (at most one file read).
            if (!_directExeCache!.TryGetValue(exeNorm, out var directFiles))
            {
                directFiles = GetRecentFilesForExeDirectRaw(executablePath);
                _directExeCache[exeNorm] = directFiles;
            }
            List<string> directResult = FilterAndTake(directFiles, maxFiles, verifyExistence);
            if (directResult.Count > 0)
                return directResult;

            // Only scan the full AutomaticDestinations directory when direct lookup produced no hit.
            EnsureFullSnapshotIndexBuilt();

            // 2. Handler-based index (registry shell\open\command → exe path).
            if (_snapshotCache!.TryGetValue(exeNorm, out var cached) && cached.Count > 0)
            {
                List<string> handlerResult = FilterAndTake(cached, maxFiles, verifyExistence);
                if (handlerResult.Count > 0)
                    return handlerResult;
            }

            // 3. Process-name-based index (reliable for Office Click-to-Run).
            if (_processNameCache!.TryGetValue(procName, out var byName) && byName.Count > 0)
            {
                List<string> byNameResult = FilterAndTake(byName, maxFiles, verifyExistence);
                if (byNameResult.Count > 0)
                    return byNameResult;
            }

            return new List<string>();
        }

        // Fallback when called outside a snapshot cache session.
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(_jumpListDir)) return files;

        foreach (string jlFile in Directory.EnumerateFiles(_jumpListDir, "*.automaticDestinations-ms"))
        {
            foreach (string path in ParseJumpListFileRaw(jlFile))
            {
                string ext = Path.GetExtension(path);
                if (string.IsNullOrEmpty(ext)) continue;

                string? handler = GetDefaultHandlerExe(ext);
                if (handler == null || !handler.Equals(exeNorm, StringComparison.OrdinalIgnoreCase)) continue;
                if (verifyExistence && !PathExists(path)) continue;
                if (seen.Add(path))
                    files.Add(path);
                if (files.Count >= maxFiles) return files;
            }
        }

        return files;
    }

    public List<string> GetRecentFilesForExeDirect(string executablePath, int maxFiles = 10) =>
        FilterAndTake(GetRecentFilesForExeDirectRaw(executablePath), maxFiles, verifyExistence: true);

    private List<string> GetRecentFilesForExeDirectRaw(string executablePath)
    {
        ulong hash = ComputeAppIdHash(executablePath.ToLowerInvariant());
        string prefix = hash.ToString("x16");
        string jlPath = Path.Combine(_jumpListDir, prefix + ".automaticDestinations-ms");
        if (!File.Exists(jlPath)) return new List<string>();
        return ParseJumpListFileRaw(jlPath);
    }

    public List<string> GetAllRecentFiles(int maxFiles = 100)
    {
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(_jumpListDir)) return files;

        foreach (string jlFile in Directory.EnumerateFiles(_jumpListDir, "*.automaticDestinations-ms"))
        {
            foreach (string path in ParseJumpListFileRaw(jlFile))
            {
                if (!PathExists(path)) continue;
                if (seen.Add(path))
                    files.Add(path);
                if (files.Count >= maxFiles) return files;
            }
        }

        return files;
    }

    public string? GetDefaultHandlerExe(string extension)
    {
        if (_handlerCache.TryGetValue(extension, out string? cached)) return cached;

        string? result = null;
        try
        {
            string? progId;
            using (RegistryKey? userChoice = Registry.CurrentUser.OpenSubKey(
                       $@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{extension}\UserChoice"))
            {
                progId = userChoice?.GetValue("ProgId") as string;
            }
            if (progId == null)
            {
                using RegistryKey? extKey = Registry.ClassesRoot.OpenSubKey(extension);
                progId = extKey?.GetValue(null) as string;
            }
            if (progId == null) goto Done;

            string? cmd;
            using (RegistryKey? cmdKey = Registry.ClassesRoot.OpenSubKey($@"{progId}\shell\open\command"))
            {
                cmd = cmdKey?.GetValue(null) as string;
            }
            if (cmd == null) goto Done;

            cmd = cmd.Trim();
            string rawExe;
            if (cmd.StartsWith('"'))
            {
                int close = cmd.IndexOf('"', 1);
                rawExe = close > 1 ? cmd[1..close] : cmd;
            }
            else
            {
                int space = cmd.IndexOf(' ');
                rawExe = space > 0 ? cmd[..space] : cmd;
            }

            result = Environment.ExpandEnvironmentVariables(rawExe).ToLowerInvariant();
        }
        catch { /* Registry access may fail; leave result null */ }

        Done:
        _handlerCache[extension] = result!;
        return result;
    }

    public List<string> ParseJumpListFile(string filePath) =>
        FilterAndTake(ParseJumpListFileRaw(filePath), int.MaxValue, verifyExistence: true);

    private List<string> ParseJumpListFileRaw(string filePath)
    {
        if (!File.Exists(filePath))
            return new List<string>();

        FileInfo info;
        try { info = new FileInfo(filePath); }
        catch { return new List<string>(); }

        if (_parsedFileCache.TryGetValue(filePath, out var cached) &&
            cached.LastWriteUtc == info.LastWriteTimeUtc &&
            cached.Length == info.Length)
        {
            return cached.RawPaths;
        }

        List<string> parsed = ReadJumpListEntriesDirect(filePath)
            ?? ReadJumpListEntriesViaTempCopy(filePath);
        _parsedFileCache[filePath] = (info.LastWriteTimeUtc, info.Length, parsed);
        return parsed;
    }

    private List<string>? ReadJumpListEntriesDirect(string filePath)
    {
        try
        {
            using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var root = RootStorage.Open(stream, StorageModeFlags.None);
            return ExtractPathsFromStorage(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        catch
        {
            return new List<string>();
        }
    }

    private List<string> ReadJumpListEntriesViaTempCopy(string filePath)
    {
        string tempPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.Copy(filePath, tempPath, overwrite: true);
            using var root = RootStorage.OpenRead(tempPath);
            return ExtractPathsFromStorage(root);
        }
        catch
        {
            return new List<string>();
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }

    private List<string> ExtractPathsFromStorage(RootStorage root)
    {
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in root.EnumerateEntries())
        {
            if (entry.Name.Equals("DestList", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var stream = root.OpenStream(entry.Name);
                byte[] data = new byte[stream.Length];
                stream.ReadExactly(data);

                string? path = ExtractPathFromLnk(data);
                if (!string.IsNullOrEmpty(path) && seen.Add(path))
                    files.Add(path);
            }
            catch { /* Skip individual corrupt streams */ }
        }
        return files;
    }

    private static List<string> FilterAndTake(List<string> rawPaths, int maxFiles, bool verifyExistence)
    {
        if (!verifyExistence)
            return rawPaths.Count <= maxFiles ? new List<string>(rawPaths) : rawPaths.Take(maxFiles).ToList();

        var result = new List<string>(Math.Min(rawPaths.Count, maxFiles));
        foreach (string path in rawPaths)
        {
            if (!PathExists(path)) continue;
            result.Add(path);
            if (result.Count >= maxFiles) break;
        }
        return result;
    }

    private static bool PathExists(string path)
    {
        try { return File.Exists(path) || Directory.Exists(path); }
        catch { return false; }
    }

    public string? ExtractPathFromLnk(byte[] data)
    {
        if (data.Length < 76 || data[0] != 0x4C) return null;

        int flags = BitConverter.ToInt32(data, 20);
        bool hasLinkTargetIdList = (flags & 0x01) != 0;
        bool hasLinkInfo = (flags & 0x02) != 0;

        int offset = 76;
        if (hasLinkTargetIdList)
        {
            if (data.Length < offset + 2) return null;
            ushort idListSize = BitConverter.ToUInt16(data, offset);
            offset += 2 + idListSize;
        }

        if (!hasLinkInfo || data.Length < offset + 28) return null;

        _ = BitConverter.ToInt32(data, offset);
        int linkInfoHeaderSize = BitConverter.ToInt32(data, offset + 4);
        int localBasePathOffset = BitConverter.ToInt32(data, offset + 16);

        if (linkInfoHeaderSize >= 0x24 && data.Length >= offset + 32)
        {
            int unicodeOffset = BitConverter.ToInt32(data, offset + 28);
            if (unicodeOffset != 0)
            {
                int pathStart = offset + unicodeOffset;
                int end = pathStart;
                while (end + 1 < data.Length && (data[end] != 0 || data[end + 1] != 0))
                    end += 2;
                if (end > pathStart)
                    return Encoding.Unicode.GetString(data, pathStart, end - pathStart);
            }
        }

        if (localBasePathOffset != 0)
        {
            int pathStart = offset + localBasePathOffset;
            int end = pathStart;
            while (end < data.Length && data[end] != 0) end++;
            if (end > pathStart)
                return Encoding.Default.GetString(data, pathStart, end - pathStart);
        }

        return null;
    }
}
