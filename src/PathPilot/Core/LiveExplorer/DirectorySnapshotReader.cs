using System.Collections.Concurrent;
using System.IO;
using PathPilot.Core.Models;

namespace PathPilot.Core.LiveExplorer;

public sealed record DirectorySnapshot(
    IReadOnlyList<LiveExplorerEntry> Entries,
    int MoreCount,
    bool SkippedNonLocal);

/// <summary>
/// 高速、纯只读顶层目录内容快照器（仅用于模块 B 悬浮透视识别窗口，绝不修改任何文件）：
/// - 目录优先、文件在后，默认最多取 9 项，额外扫描上限 100 项（万级目录耗时 &lt; 1ms）；
/// - 自动跳过桌面噪声文件（desktop.ini / Thumbs.db / $RECYCLE.BIN 等隐藏系统项）；
/// - 默认跳过慢速网络盘 / 移动盘以杜绝卡顿，并按 (NormPath, LastWriteTimeUtc) 轻量缓存。
/// </summary>
public sealed class DirectorySnapshotReader
{
    private const int DefaultMaxDisplay = 9;
    private const int MaxScanItems = 100;

    private static readonly HashSet<string> NoiseNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "desktop.ini",
        "thumbs.db",
        "$recycle.bin",
        "system volume information",
        "pagefile.sys",
        "hiberfil.sys",
        "swapfile.sys",
        "dumpstack.log.tmp"
    };

    private sealed record CachedEntry(DateTime LastWriteUtc, DirectorySnapshot Snapshot);

    private readonly ConcurrentDictionary<string, CachedEntry> _cache = new(StringComparer.Ordinal);
    private readonly Func<string, bool> _isFastLocalDrive;

    public DirectorySnapshotReader(Func<string, bool>? isFastLocalDrive = null)
    {
        _isFastLocalDrive = isFastLocalDrive ?? DefaultIsFastLocalDrive;
    }

    public DirectorySnapshot ReadSnapshot(string directoryPath, int maxDisplay = DefaultMaxDisplay)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return new DirectorySnapshot(Array.Empty<LiveExplorerEntry>(), 0, false);
        }

        if (!_isFastLocalDrive(directoryPath))
        {
            return new DirectorySnapshot(Array.Empty<LiveExplorerEntry>(), 0, SkippedNonLocal: true);
        }

        var norm = PathRecord.Normalize(directoryPath);
        DateTime lastWriteUtc;
        try
        {
            var dirInfo = new DirectoryInfo(directoryPath);
            if (!dirInfo.Exists)
            {
                _cache.TryRemove(norm, out _);
                return new DirectorySnapshot(Array.Empty<LiveExplorerEntry>(), 0, false);
            }
            lastWriteUtc = dirInfo.LastWriteTimeUtc;
        }
        catch
        {
            return new DirectorySnapshot(Array.Empty<LiveExplorerEntry>(), 0, false);
        }

        if (_cache.TryGetValue(norm, out var cached) && cached.LastWriteUtc == lastWriteUtc)
        {
            return cached.Snapshot;
        }

        var snapshot = ScanDirectory(directoryPath, Math.Max(1, maxDisplay));

        // 防止长期运行缓存膨胀，保持极简上限
        if (_cache.Count > 64)
        {
            _cache.Clear();
        }
        _cache[norm] = new CachedEntry(lastWriteUtc, snapshot);
        return snapshot;
    }

    public void ClearCache() => _cache.Clear();

    private static DirectorySnapshot ScanDirectory(string directoryPath, int maxDisplay)
    {
        var dirs = new List<string>(16);
        var files = new List<string>(16);
        var scanned = 0;
        var extraBeyondCap = 0;

        try
        {
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = false,
                ReturnSpecialDirectories = false,
                AttributesToSkip = FileAttributes.System
            };

            var dirInfo = new DirectoryInfo(directoryPath);
            foreach (var info in dirInfo.EnumerateFileSystemInfos("*", options))
            {
                var name = info.Name;
                if (string.IsNullOrEmpty(name) || NoiseNames.Contains(name))
                    continue;

                // 跳过隐形系统文件（如 .DS_Store 外的隐藏+系统属性）
                if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == (FileAttributes.Hidden | FileAttributes.System))
                    continue;

                scanned++;
                if (scanned > MaxScanItems)
                {
                    extraBeyondCap++;
                    if (extraBeyondCap >= 99) break;
                    continue;
                }

                if ((info.Attributes & FileAttributes.Directory) != 0)
                    dirs.Add(name);
                else
                    files.Add(name);
            }
        }
        catch
        {
            return new DirectorySnapshot(Array.Empty<LiveExplorerEntry>(), 0, false);
        }

        dirs.Sort(StringComparer.OrdinalIgnoreCase);
        files.Sort(StringComparer.OrdinalIgnoreCase);

        var result = new List<LiveExplorerEntry>(maxDisplay);
        foreach (var d in dirs)
        {
            if (result.Count >= maxDisplay) break;
            result.Add(new LiveExplorerEntry(d, IsDirectory: true));
        }
        foreach (var f in files)
        {
            if (result.Count >= maxDisplay) break;
            result.Add(new LiveExplorerEntry(f, IsDirectory: false));
        }

        var totalFound = dirs.Count + files.Count + extraBeyondCap;
        var more = Math.Max(0, totalFound - result.Count);
        return new DirectorySnapshot(result, more, false);
    }

    private static bool DefaultIsFastLocalDrive(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        try
        {
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrWhiteSpace(root)) return false;
            var drive = new DriveInfo(root);
            return drive.DriveType == DriveType.Fixed && drive.IsReady;
        }
        catch
        {
            return false;
        }
    }
}
