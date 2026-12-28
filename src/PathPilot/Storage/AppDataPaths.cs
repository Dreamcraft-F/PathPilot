using System.IO;

namespace PathPilot.Storage;

/// <summary>
/// 绿色便携目录解析器：
/// - 优先将所有持久化数据（pathpilot.db / settings.json / crash.log）存放在程序同级 &lt;exe目录&gt;\data\ 下，
///   实现 100% 绿色便携（零写入 AppData，删掉文件夹即干净无残留；升级覆盖 exe 保留 data\ 即可无缝继承）；
/// - 仅当程序所在目录只读（例如被放进 Program Files）时，安全回退至 %LOCALAPPDATA%\PathPilot\。
/// </summary>
public static class AppDataPaths
{
    private static readonly Lazy<(string Dir, bool IsPortable)> Resolved = new(() =>
    {
        var exeDir = GetExecutableDirectory();
        var fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PathPilot");
        return ResolveDataDirectory(exeDir, fallback);
    });

    public static string DataDirectory => Resolved.Value.Dir;
    public static bool IsPortableMode => Resolved.Value.IsPortable;
    public static string DatabasePath => Path.Combine(DataDirectory, "pathpilot.db");
    public static string SettingsPath => Path.Combine(DataDirectory, "settings.json");
    public static string SessionPath => Path.Combine(DataDirectory, "session.json");
    public static string CrashLogPath => Path.Combine(DataDirectory, "crash.log");

    public static string GetExecutablePath()
    {
        return Environment.ProcessPath
               ?? Path.Combine(AppContext.BaseDirectory, "PathPilot.exe");
    }

    public static string GetExecutableDirectory()
    {
        var procPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(procPath))
        {
            var dir = Path.GetDirectoryName(procPath);
            if (!string.IsNullOrEmpty(dir)) return dir;
        }
        return AppContext.BaseDirectory.TrimEnd('\\', '/');
    }

    public static string GetPortableDataDirectoryWithoutProbe()
    {
        return Path.Combine(GetExecutableDirectory(), "data");
    }

    public static (string DataDir, bool IsPortable) ResolveDataDirectory(string appBaseDir, string fallbackDir)
    {
        if (!string.IsNullOrWhiteSpace(appBaseDir))
        {
            var portableDir = Path.Combine(appBaseDir, "data");
            if (TryEnsureWritableDirectory(portableDir))
            {
                return (portableDir, true);
            }
        }

        try { Directory.CreateDirectory(fallbackDir); } catch { }
        return (fallbackDir, false);
    }

    private static bool TryEnsureWritableDirectory(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $".probe_{Guid.NewGuid():N}");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }
            return true;
        }
        catch
        {
            return false;
        }
    }
}
