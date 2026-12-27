using System.IO;
using Microsoft.Data.Sqlite;
using PathPilot.Core.Models;
using PathPilot.Core.Validation;

namespace PathPilot.Storage;

/// <summary>
/// SQLite WAL 持久化仓库（默认位于 %LOCALAPPDATA%\PathPilot\pathpilot.db）。
/// 彻底规避 v1 的三大数据坑：
/// 1. UPSERT 自动重置 is_deleted = 0（软删除记录再次访问可正常复活）；
/// 2. 前缀删除显式拼接反斜杠并转义 LIKE 通配符（绝不误杀兄弟目录）；
/// 3. 严格分离 display_path（原样大小写）与 norm_path（小写唯一键，保留盘符根 '\'）。
/// </summary>
public sealed class PathRepository : IDisposable
{
    private readonly string _connectionString;
    private readonly object _sync = new();
    private SqliteConnection? _conn;

    public string DatabasePath { get; }

    public PathRepository(string? databasePath = null)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PathPilot");
            Directory.CreateDirectory(dir);
            DatabasePath = Path.Combine(dir, "pathpilot.db");
        }
        else
        {
            DatabasePath = databasePath;
            if (!databasePath.Equals(":memory:", StringComparison.OrdinalIgnoreCase))
            {
                var dir = Path.GetDirectoryName(databasePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            }
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();
    }

    public void Initialize()
    {
        lock (_sync)
        {
            _conn = new SqliteConnection(_connectionString);
            _conn.Open();

            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;

                CREATE TABLE IF NOT EXISTS path_records (
                    id              TEXT    PRIMARY KEY,
                    norm_path       TEXT    NOT NULL UNIQUE,
                    display_path    TEXT    NOT NULL,
                    first_visit_utc INTEGER NOT NULL,
                    last_visit_utc  INTEGER NOT NULL,
                    visit_count     INTEGER NOT NULL DEFAULT 1,
                    total_dwell_ms  INTEGER NOT NULL DEFAULT 0,
                    is_favorite     INTEGER NOT NULL DEFAULT 0,
                    is_deleted      INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS visit_events (
                    id              INTEGER PRIMARY KEY AUTOINCREMENT,
                    norm_path       TEXT    NOT NULL,
                    display_path    TEXT    NOT NULL,
                    timestamp_utc   INTEGER NOT NULL,
                    dwell_ms        INTEGER NOT NULL DEFAULT 0,
                    window_hwnd     INTEGER NOT NULL DEFAULT 0
                );

                CREATE INDEX IF NOT EXISTS idx_records_active_last
                    ON path_records(is_deleted, is_favorite DESC, last_visit_utc DESC);
                CREATE INDEX IF NOT EXISTS idx_events_time
                    ON visit_events(timestamp_utc DESC);
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public PathRecord UpsertVisit(string rawPath, long initialDwellMs = 0, long windowHwnd = 0, DateTimeOffset? visitTime = null)
    {
        var display = PathRecord.CleanDisplay(rawPath);
        var norm = PathRecord.Normalize(rawPath);
        var nowUnix = (visitTime ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();
        var newId = Guid.NewGuid().ToString("N");

        lock (_sync)
        {
            EnsureOpen();
            using var tx = _conn!.BeginTransaction();

            using (var upsert = _conn.CreateCommand())
            {
                upsert.Transaction = tx;
                upsert.CommandText = """
                    INSERT INTO path_records (
                        id, norm_path, display_path, first_visit_utc, last_visit_utc,
                        visit_count, total_dwell_ms, is_favorite, is_deleted
                    )
                    VALUES ($id, $norm, $display, $now, $now, 1, $dwell, 0, 0)
                    ON CONFLICT(norm_path) DO UPDATE SET
                        display_path   = excluded.display_path,
                        last_visit_utc = excluded.last_visit_utc,
                        visit_count    = path_records.visit_count + 1,
                        total_dwell_ms = path_records.total_dwell_ms + excluded.total_dwell_ms,
                        is_deleted     = 0;
                    """;
                upsert.Parameters.AddWithValue("$id", newId);
                upsert.Parameters.AddWithValue("$norm", norm);
                upsert.Parameters.AddWithValue("$display", display);
                upsert.Parameters.AddWithValue("$now", nowUnix);
                upsert.Parameters.AddWithValue("$dwell", Math.Max(0L, initialDwellMs));
                upsert.ExecuteNonQuery();
            }

            using (var ev = _conn.CreateCommand())
            {
                ev.Transaction = tx;
                ev.CommandText = """
                    INSERT INTO visit_events (norm_path, display_path, timestamp_utc, dwell_ms, window_hwnd)
                    VALUES ($norm, $display, $now, $dwell, $hwnd);
                    """;
                ev.Parameters.AddWithValue("$norm", norm);
                ev.Parameters.AddWithValue("$display", display);
                ev.Parameters.AddWithValue("$now", nowUnix);
                ev.Parameters.AddWithValue("$dwell", Math.Max(0L, initialDwellMs));
                ev.Parameters.AddWithValue("$hwnd", windowHwnd);
                ev.ExecuteNonQuery();
            }

            tx.Commit();

            return GetByNormPathLocked(norm)!;
        }
    }

    public void AddDwellDuration(string rawPath, long extraDwellMs)
    {
        if (extraDwellMs <= 0) return;
        var norm = PathRecord.Normalize(rawPath);
        if (string.IsNullOrEmpty(norm)) return;

        lock (_sync)
        {
            EnsureOpen();
            using var cmd = _conn!.CreateCommand();
            cmd.CommandText = """
                UPDATE path_records
                SET total_dwell_ms = total_dwell_ms + $delta
                WHERE norm_path = $norm AND is_deleted = 0;
                """;
            cmd.Parameters.AddWithValue("$delta", extraDwellMs);
            cmd.Parameters.AddWithValue("$norm", norm);
            cmd.ExecuteNonQuery();
        }
    }

    public List<PathRecord> GetActiveRecords(int limit = 300)
    {
        lock (_sync)
        {
            EnsureOpen();
            using var cmd = _conn!.CreateCommand();
            cmd.CommandText = """
                SELECT id, norm_path, display_path, first_visit_utc, last_visit_utc,
                       visit_count, total_dwell_ms, is_favorite, is_deleted
                FROM path_records
                WHERE is_deleted = 0
                ORDER BY is_favorite DESC, last_visit_utc DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", limit);

            var list = new List<PathRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadRecord(reader));
            }
            return list;
        }
    }

    public void SetFavoriteByIds(IEnumerable<string> ids, bool isFavorite)
    {
        var idList = ids.Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
        if (idList.Count == 0) return;

        lock (_sync)
        {
            EnsureOpen();
            using var tx = _conn!.BeginTransaction();
            using var cmd = _conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE path_records SET is_favorite = $fav WHERE id = $id;";
            var pFav = cmd.Parameters.Add("$fav", SqliteType.Integer);
            var pId = cmd.Parameters.Add("$id", SqliteType.Text);
            pFav.Value = isFavorite ? 1 : 0;

            foreach (var id in idList)
            {
                pId.Value = id;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    /// <summary>
    /// 按精确路径设置收藏状态（用于收藏聚合根节点本身，而不污染其下临时子目录的收藏状态）。
    /// 若该聚合根尚未单独入库且 isFavorite 为 true，则静默创建一条 0 访问计数的收藏记录。
    /// </summary>
    public void SetFavoriteByPath(string rawPath, bool isFavorite)
    {
        var display = PathRecord.CleanDisplay(rawPath);
        var norm = PathRecord.Normalize(rawPath);
        if (string.IsNullOrEmpty(norm)) return;

        lock (_sync)
        {
            EnsureOpen();
            if (isFavorite)
            {
                var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                using var cmd = _conn!.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO path_records (
                        id, norm_path, display_path, first_visit_utc, last_visit_utc,
                        visit_count, total_dwell_ms, is_favorite, is_deleted
                    )
                    VALUES ($id, $norm, $display, $now, $now, 0, 0, 1, 0)
                    ON CONFLICT(norm_path) DO UPDATE SET
                        display_path = excluded.display_path,
                        is_favorite  = 1,
                        is_deleted   = 0;
                    """;
                cmd.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
                cmd.Parameters.AddWithValue("$norm", norm);
                cmd.Parameters.AddWithValue("$display", display);
                cmd.Parameters.AddWithValue("$now", nowUnix);
                cmd.ExecuteNonQuery();
            }
            else
            {
                using var cmd = _conn!.CreateCommand();
                cmd.CommandText = "UPDATE path_records SET is_favorite = 0 WHERE norm_path = $norm;";
                cmd.Parameters.AddWithValue("$norm", norm);
                cmd.ExecuteNonQuery();
            }
        }
    }

    /// <summary>
    /// 精确按单条记录路径软删除（用于 Delete 键删除单终点节点，绝不级联误杀子目录或整盘历史）。
    /// </summary>
    public int SoftDeleteExact(string rawPath)
    {
        var norm = PathRecord.Normalize(rawPath);
        if (string.IsNullOrEmpty(norm)) return 0;

        lock (_sync)
        {
            EnsureOpen();
            using var cmd = _conn!.CreateCommand();
            cmd.CommandText = """
                UPDATE path_records
                SET is_deleted = 1, is_favorite = 0
                WHERE is_deleted = 0 AND norm_path = $exact;
                """;
            cmd.Parameters.AddWithValue("$exact", norm);
            return cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// 按记录 ID 批量精准软删除（用于后台清理已不存在的普通路径，绝不波及子目录下的收藏记录）。
    /// </summary>
    public int SoftDeleteByIds(IEnumerable<string> ids, bool clearFavorite = false)
    {
        var idList = ids.Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
        if (idList.Count == 0) return 0;

        lock (_sync)
        {
            EnsureOpen();
            using var tx = _conn!.BeginTransaction();
            using var cmd = _conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = clearFavorite
                ? "UPDATE path_records SET is_deleted = 1, is_favorite = 0 WHERE is_deleted = 0 AND id = $id;"
                : "UPDATE path_records SET is_deleted = 1 WHERE is_deleted = 0 AND id = $id;";
            var pId = cmd.Parameters.Add("$id", SqliteType.Text);
            var affected = 0;
            foreach (var id in idList)
            {
                pId.Value = id;
                affected += cmd.ExecuteNonQuery();
            }
            tx.Commit();
            return affected;
        }
    }

    /// <summary>
    /// 安全级联软删除：显式拼接反斜杠并转义 LIKE 通配符，绝不会因 d:\proj 误删 d:\proj2。
    /// </summary>
    public int SoftDeleteByPrefix(string rawPrefix)
    {
        var norm = PathRecord.Normalize(rawPrefix);
        if (string.IsNullOrEmpty(norm)) return 0;

        // 对 norm 中的 '\', '%', '_' 做 ESCAPE '!' 转义，再拼上子目录分隔符 '\'
        var prefixWithSlash = norm.EndsWith('\\') ? norm : norm + "\\";
        var escapedLike = prefixWithSlash
            .Replace("!", "!!")
            .Replace("%", "!%")
            .Replace("_", "!_") + "%";

        lock (_sync)
        {
            EnsureOpen();
            using var cmd = _conn!.CreateCommand();
            cmd.CommandText = """
                UPDATE path_records
                SET is_deleted = 1, is_favorite = 0
                WHERE is_deleted = 0
                  AND (norm_path = $exact OR norm_path LIKE $like ESCAPE '!');
                """;
            cmd.Parameters.AddWithValue("$exact", norm);
            cmd.Parameters.AddWithValue("$like", escapedLike);
            return cmd.ExecuteNonQuery();
        }
    }

    public int ClearHistory(bool keepFavorites = true)
    {
        lock (_sync)
        {
            EnsureOpen();
            using var cmd = _conn!.CreateCommand();
            cmd.CommandText = keepFavorites
                ? "UPDATE path_records SET is_deleted = 1 WHERE is_deleted = 0 AND is_favorite = 0;"
                : "UPDATE path_records SET is_deleted = 1, is_favorite = 0 WHERE is_deleted = 0;";
            return cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// 仅清理本地固定磁盘上已不存在的非收藏路径（严格经由 PathExistenceChecker 跳过 UNC 网络盘与可移动 U 盘）。
    /// </summary>
    public int PruneMissingDirectories()
    {
        var active = GetActiveRecords(1000);
        var checker = new PathExistenceChecker();
        var eval = checker.Evaluate(active);
        return SoftDeleteByIds(eval.MissingNonFavorites.Select(r => r.Id));
    }

    private PathRecord? GetByNormPathLocked(string norm)
    {
        using var cmd = _conn!.CreateCommand();
        cmd.CommandText = """
            SELECT id, norm_path, display_path, first_visit_utc, last_visit_utc,
                   visit_count, total_dwell_ms, is_favorite, is_deleted
            FROM path_records
            WHERE norm_path = $norm;
            """;
        cmd.Parameters.AddWithValue("$norm", norm);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadRecord(reader) : null;
    }

    private static PathRecord ReadRecord(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        NormPath = r.GetString(1),
        DisplayPath = r.GetString(2),
        FirstVisitUtc = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(3)),
        LastVisitUtc = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4)),
        VisitCount = r.GetInt32(5),
        TotalDwellMs = r.GetInt64(6),
        IsFavorite = r.GetInt32(7) != 0,
        IsDeleted = r.GetInt32(8) != 0
    };

    private void EnsureOpen()
    {
        if (_conn == null) throw new InvalidOperationException("PathRepository has not been initialized.");
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_conn != null)
            {
                SqliteConnection.ClearPool(_conn);
                _conn.Dispose();
                _conn = null;
            }
        }
    }
}
