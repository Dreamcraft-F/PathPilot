using System.IO;
using System.Text.Json;
using PathPilot.Core.Models;

namespace PathPilot.Storage;

public sealed class ExplorerSessionSnapshot
{
    public long SavedAtUtcMs { get; set; }
    public List<string> Paths { get; set; } = new();
}

/// <summary>
/// 固定单槽位覆盖写入的「上次现场」快照存储（&lt;exe目录&gt;\data\session.json，恒定 &lt; 2 KB，永不膨胀）：
/// - 仅在用户点击「全部关闭」或 Windows 关机/注销时覆盖写入一次；
/// - 恢复现场后自动清空，不记录历史堆栈、不消耗后台资源。
/// </summary>
public sealed class SessionSnapshotStore
{
    private const int MaxPaths = 24;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true
    };

    public string FilePath { get; }

    public SessionSnapshotStore(string? filePath = null)
    {
        FilePath = string.IsNullOrWhiteSpace(filePath)
            ? AppDataPaths.SessionPath
            : filePath;
    }

    public ExplorerSessionSnapshot? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var json = File.ReadAllText(FilePath);
            var loaded = JsonSerializer.Deserialize<ExplorerSessionSnapshot>(json, JsonOpts);
            if (loaded?.Paths == null || loaded.Paths.Count == 0) return null;

            loaded.Paths = DeduplicateAndSanitize(loaded.Paths);
            return loaded.Paths.Count > 0 ? loaded : null;
        }
        catch
        {
            return null;
        }
    }

    public bool HasSnapshot() => Load() != null;

    public void Save(IEnumerable<string> paths, DateTimeOffset? savedAtUtc = null)
    {
        var cleaned = DeduplicateAndSanitize(paths);
        if (cleaned.Count == 0)
        {
            Clear();
            return;
        }

        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var payload = new ExplorerSessionSnapshot
            {
                SavedAtUtcMs = (savedAtUtc ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds(),
                Paths = cleaned
            };

            var json = JsonSerializer.Serialize(payload, JsonOpts);
            var tmpPath = FilePath + ".tmp";
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, FilePath, overwrite: true);
        }
        catch
        {
            // ignore I/O error on shutdown/read-only edge
        }
    }

    public void Clear()
    {
        try
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
        }
        catch
        {
            // ignore
        }
    }

    private static List<string> DeduplicateAndSanitize(IEnumerable<string> rawPaths)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in rawPaths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var display = PathRecord.CleanDisplay(raw);
            var norm = PathRecord.Normalize(display);
            if (string.IsNullOrEmpty(norm) || !seen.Add(norm)) continue;
            result.Add(display);
            if (result.Count >= MaxPaths) break;
        }
        return result;
    }
}
