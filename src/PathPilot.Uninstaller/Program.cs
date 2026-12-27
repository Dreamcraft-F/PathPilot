using System.Diagnostics;
using System.IO;

// 极简零黑框 WinExe 图形卸载引导器：双击直接唤起同目录 PathPilot.exe 的现代 WPF 卸载界面
var baseDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
var mainExe = Path.Combine(baseDir, "PathPilot.exe");

if (!File.Exists(mainExe)) return;

try
{
    using var _ = Process.Start(new ProcessStartInfo
    {
        FileName = mainExe,
        Arguments = "--uninstall-ui",
        WorkingDirectory = baseDir,
        UseShellExecute = false
    });
}
catch
{
    // ignore
}
