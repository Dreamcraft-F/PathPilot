using System.IO;
using PathPilot.Storage;

namespace PathPilot.Platform;

public sealed record ArchiveResult(int SucceededCount, int FailedCount, string Summary);

/// <summary>
/// 真实文件拖放归档服务：支持将拖放到光波/支脉上的文件或目录安全移动或复制至目标路径。
/// 遇到重名文件时自动递增后缀（如 notes (1).md），绝不静默覆盖用户数据。
/// </summary>
public sealed class FileArchiveService
{
    public Task<ArchiveResult> ArchiveAsync(string[] sourcePaths, string destinationDir, FileDropAction action)
    {
        return Task.Run(() =>
        {
            if (sourcePaths.Length == 0 || string.IsNullOrWhiteSpace(destinationDir) || !Directory.Exists(destinationDir))
            {
                return new ArchiveResult(0, sourcePaths.Length, "目标目录不存在");
            }

            var ok = 0;
            var fail = 0;
            var verb = action == FileDropAction.Move ? "移动" : "复制";

            foreach (var src in sourcePaths)
            {
                try
                {
                    if (File.Exists(src))
                    {
                        var destFile = GetUniqueFilePath(destinationDir, Path.GetFileName(src));
                        if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(destFile), StringComparison.OrdinalIgnoreCase))
                        {
                            ok++;
                            continue;
                        }

                        if (action == FileDropAction.Move) File.Move(src, destFile);
                        else File.Copy(src, destFile);
                        ok++;
                    }
                    else if (Directory.Exists(src))
                    {
                        var name = Path.GetFileName(src.TrimEnd('\\'));
                        var destSub = GetUniqueDirPath(destinationDir, name);
                        // 禁止将目录移动/复制到自身子目录
                        var fullSrc = Path.GetFullPath(src).TrimEnd('\\') + "\\";
                        var fullDest = Path.GetFullPath(destSub).TrimEnd('\\') + "\\";
                        if (fullDest.StartsWith(fullSrc, StringComparison.OrdinalIgnoreCase))
                        {
                            fail++;
                            continue;
                        }

                        if (action == FileDropAction.Move &&
                            string.Equals(Path.GetPathRoot(src), Path.GetPathRoot(destSub), StringComparison.OrdinalIgnoreCase))
                        {
                            Directory.Move(src, destSub);
                        }
                        else
                        {
                            CopyDirectoryRecursive(src, destSub);
                            if (action == FileDropAction.Move) Directory.Delete(src, recursive: true);
                        }
                        ok++;
                    }
                    else
                    {
                        fail++;
                    }
                }
                catch
                {
                    fail++;
                }
            }

            var targetName = Path.GetFileName(destinationDir.TrimEnd('\\'));
            if (string.IsNullOrEmpty(targetName)) targetName = destinationDir;
            var msg = fail == 0
                ? $"已{verb} {ok} 项 → {targetName}"
                : $"已{verb} {ok} 项，失败 {fail} 项 → {targetName}";
            return new ArchiveResult(ok, fail, msg);
        });
    }

    private static string GetUniqueFilePath(string dir, string fileName)
    {
        var candidate = Path.Combine(dir, fileName);
        if (!File.Exists(candidate)) return candidate;

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (var i = 1; i < 1000; i++)
        {
            candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{stem}_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}{ext}");
    }

    private static string GetUniqueDirPath(string dir, string folderName)
    {
        var candidate = Path.Combine(dir, folderName);
        if (!Directory.Exists(candidate)) return candidate;
        for (var i = 1; i < 1000; i++)
        {
            candidate = Path.Combine(dir, $"{folderName} ({i})");
            if (!Directory.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{folderName}_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)));
        }
        foreach (var sub in Directory.GetDirectories(sourceDir))
        {
            CopyDirectoryRecursive(sub, Path.Combine(destDir, Path.GetFileName(sub)));
        }
    }
}
