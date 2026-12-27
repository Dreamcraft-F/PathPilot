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

            var normDestDir = NormalizeDirPath(destinationDir);

            foreach (var rawSrc in sourcePaths)
            {
                try
                {
                    var src = TrimTrailingSeparators(rawSrc);
                    if (string.IsNullOrEmpty(src))
                    {
                        fail++;
                        continue;
                    }

                    if (File.Exists(src))
                    {
                        var fullSrc = Path.GetFullPath(src);
                        var srcParent = NormalizeDirPath(Path.GetDirectoryName(fullSrc) ?? string.Empty);

                        // Move 模式下把文件拖回原所在目录 -> 原地不动，严禁改名为 "xxx (1)"
                        if (action == FileDropAction.Move &&
                            string.Equals(srcParent, normDestDir, StringComparison.OrdinalIgnoreCase))
                        {
                            ok++;
                            continue;
                        }

                        var destFile = GetUniqueFilePath(destinationDir, Path.GetFileName(fullSrc));
                        if (action == FileDropAction.Move) File.Move(fullSrc, destFile);
                        else File.Copy(fullSrc, destFile);
                        ok++;
                    }
                    else if (Directory.Exists(src))
                    {
                        var fullSrcDir = NormalizeDirPath(src);
                        var name = Path.GetFileName(fullSrcDir);
                        if (string.IsNullOrEmpty(name))
                        {
                            fail++;
                            continue;
                        }

                        // 禁止将目录移动/复制到自身或其任意子目录（防无限递归与数据损坏）
                        var srcPrefix = fullSrcDir.EndsWith('\\') ? fullSrcDir : fullSrcDir + "\\";
                        var dstPrefix = normDestDir.EndsWith('\\') ? normDestDir : normDestDir + "\\";
                        if (dstPrefix.StartsWith(srcPrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            fail++;
                            continue;
                        }

                        // Move 模式下把子目录拖回原父目录 -> 原地不动，严禁改名为 "SubFolder (1)"
                        var srcParent = NormalizeDirPath(Path.GetDirectoryName(fullSrcDir) ?? string.Empty);
                        if (action == FileDropAction.Move &&
                            string.Equals(srcParent, normDestDir, StringComparison.OrdinalIgnoreCase))
                        {
                            ok++;
                            continue;
                        }

                        var destSub = GetUniqueDirPath(destinationDir, name);
                        if (action == FileDropAction.Move &&
                            string.Equals(Path.GetPathRoot(fullSrcDir), Path.GetPathRoot(destSub), StringComparison.OrdinalIgnoreCase))
                        {
                            Directory.Move(fullSrcDir, destSub);
                        }
                        else
                        {
                            CopyDirectoryRecursive(fullSrcDir, destSub);
                            if (action == FileDropAction.Move) Directory.Delete(fullSrcDir, recursive: true);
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

            var targetName = Path.GetFileName(normDestDir);
            if (string.IsNullOrEmpty(targetName)) targetName = destinationDir;
            var msg = fail == 0
                ? $"已{verb} {ok} 项 → {targetName}"
                : $"已{verb} {ok} 项，失败 {fail} 项 → {targetName}";
            return new ArchiveResult(ok, fail, msg);
        });
    }

    private static string TrimTrailingSeparators(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var s = raw.Trim().Replace('/', '\\');
        if (s.Length <= 3 && s.Length >= 2 && s[1] == ':')
            return s.Length == 2 ? s + "\\" : s;
        return s.TrimEnd('\\');
    }

    private static string NormalizeDirPath(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return string.Empty;
        var full = Path.GetFullPath(dir).Replace('/', '\\');
        if (full.Length == 3 && full[1] == ':' && full[2] == '\\') return full;
        return full.TrimEnd('\\');
    }

    private static string GetUniqueFilePath(string dir, string fileName)
    {
        var candidate = Path.Combine(dir, fileName);
        if (!Path.Exists(candidate)) return candidate;

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (var i = 1; i < 1000; i++)
        {
            candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!Path.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{stem}_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}{ext}");
    }

    private static string GetUniqueDirPath(string dir, string folderName)
    {
        var candidate = Path.Combine(dir, folderName);
        if (!Path.Exists(candidate)) return candidate;
        for (var i = 1; i < 1000; i++)
        {
            candidate = Path.Combine(dir, $"{folderName} ({i})");
            if (!Path.Exists(candidate)) return candidate;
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
            // 跳过 Junction / 符号链接防递归死循环
            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0)
                continue;
            CopyDirectoryRecursive(sub, Path.Combine(destDir, Path.GetFileName(sub)));
        }
    }
}
