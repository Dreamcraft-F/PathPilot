using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using PathPilot.Overlay;

namespace PathPilot.Storage;

public enum FileDropAction
{
    Move,
    Copy
}

public sealed class AppSettings
{
    public DockEdge Dock { get; set; } = DockEdge.Right;
    public ThemePreference Theme { get; set; } = ThemePreference.AutoAdaptive;
    public WavePaletteKind Palette { get; set; } = WavePaletteKind.MoonSilver;
    public BranchStyleKind BranchStyle { get; set; } = BranchStyleKind.SilkFilament;
    public FileDropAction FileDropAction { get; set; } = FileDropAction.Move;
    public int MinDwellMs { get; set; } = 1500;
    public bool PrivacyMode { get; set; }
}

/// <summary>
/// 轻量 JSON 用户设置持久化（位于 %LOCALAPPDATA%\PathPilot\settings.json）。
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string FilePath { get; }

    public SettingsStore(string? filePath = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PathPilot");
            Directory.CreateDirectory(dir);
            FilePath = Path.Combine(dir, "settings.json");
        }
        else
        {
            FilePath = filePath;
        }
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts);
                if (loaded != null) return loaded;
            }
        }
        catch
        {
            // 损坏时静默回退默认配置
        }
        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(settings, JsonOpts);
            var tmpPath = FilePath + ".tmp";
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, FilePath, overwrite: true);
        }
        catch
        {
            // ignore
        }
    }
}
