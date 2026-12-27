using System.IO;
using PathPilot.Core.Models;

namespace PathPilot.Core.Validation;

public sealed record ExistenceCheckResult(
    List<PathRecord> ValidRecords,
    List<PathRecord> MissingFavorites,
    List<PathRecord> MissingNonFavorites);

/// <summary>
/// 后台路径存在性校验器（严格在 Local LCA 聚类之前执行）：
/// - 仅对本地固定磁盘 (DriveType.Fixed) 校验，跳过网络盘/U盘防卡顿与拔出误删；
/// - 普通死路径：直接剔除并由上层静默软删，绝不污染或牵制 Local LCA 合并；
/// - 收藏死路径：保留展示但剥离出正常聚类，防止死收藏把新有效目录拉进破损聚合块。
/// </summary>
public sealed class PathExistenceChecker
{
    private readonly Func<string, bool> _existsCheck;
    private readonly Func<string, bool> _isFixedLocalDrive;

    public PathExistenceChecker(
        Func<string, bool>? existsCheck = null,
        Func<string, bool>? isFixedLocalDrive = null)
    {
        _existsCheck = existsCheck ?? Directory.Exists;
        _isFixedLocalDrive = isFixedLocalDrive ?? DefaultIsFixedLocalDrive;
    }

    public ExistenceCheckResult Evaluate(IEnumerable<PathRecord> records)
    {
        var valid = new List<PathRecord>();
        var missingFavs = new List<PathRecord>();
        var missingNonFavs = new List<PathRecord>();

        foreach (var rec in records)
        {
            if (rec.IsDeleted || string.IsNullOrWhiteSpace(rec.DisplayPath))
                continue;

            // 网络路径 / 可移动U盘不做自动失效剔除，防 SMB 卡顿或临时拔出丢记录
            if (!_isFixedLocalDrive(rec.DisplayPath))
            {
                valid.Add(rec);
                continue;
            }

            if (_existsCheck(rec.DisplayPath))
            {
                valid.Add(rec);
            }
            else if (rec.IsFavorite)
            {
                missingFavs.Add(rec);
            }
            else
            {
                missingNonFavs.Add(rec);
            }
        }

        return new ExistenceCheckResult(valid, missingFavs, missingNonFavs);
    }

    private static bool DefaultIsFixedLocalDrive(string path)
    {
        try
        {
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || root.Length < 2 || root[1] != ':') return false;
            var drive = new DriveInfo(root);
            return drive.DriveType == DriveType.Fixed;
        }
        catch
        {
            return false;
        }
    }
}
