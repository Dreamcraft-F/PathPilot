using PathPilot.Core.Commands;
using PathPilot.Core.Models;
using SkiaSharp;

namespace PathPilot.Overlay;

public sealed record WaveConfirmResult(
    string? Path,
    WaveShellCommand? ShellCommand,
    WaveBuiltInAction BuiltInAction = WaveBuiltInAction.None);

public enum DockEdge
{
    Right,
    Left,
    Bottom
}

public enum WavePaletteKind
{
    MoonSilver,
    CyanMist,
    WarmSand
}

public enum BranchStyleKind
{
    SilkFilament,
    MinimalClean
}

public enum ThemePreference
{
    AutoAdaptive,
    FollowSystem,
    Dark,
    Light
}

public interface IOverlayRenderer : IDisposable
{
    DockEdge Dock { get; set; }
    bool IsDarkTheme { get; set; }
    WavePaletteKind Palette { get; set; }
    BranchStyleKind BranchStyle { get; set; }

    string SearchQuery { get; }
    bool IsExpanded { get; }
    bool IsCursorInWaveArea { get; }
    bool WantsPointerCursor { get; }
    bool IsHoveringMissingNode { get; }
    bool IsSelectAllActive { get; }
    bool NeedsFullCanvas { get; }
    bool HasActiveAnimation { get; }

    void SetNodes(IReadOnlyList<WaveNode> nodes);
    void SetAdaptiveBackdrop(SKColor[]? segLine0, SKColor[]? segLine1, SKColor[]? segGlow);
    void SetDragDropVerb(string verb);
    void UpdatePointer(float x, float y, bool insideWindow, bool draggingFile, bool mouseButtonDown);
    void HandleWheel(int delta);
    string? HandleLeftClick(bool suppressWhisper = false);
    WaveNode? HandleRightClick();
    string? ResolveCopyTarget();
    Core.Deletion.DeleteResolution ResolveDeleteTarget();
    string? HandleFileDrop(string[] filePaths);
    void TriggerRipple(float originRatio = 0.5f, float strength = 1.0f);
    void ShowWhisper(string message);
    void AppendSearchChar(char ch);
    void BackspaceSearch();
    void ClearSearch();
    void ToggleSelectAllForClear();
    void CancelSelectAll();
    string? ConfirmSearchSelection();
    WaveConfirmResult? ConfirmSelectionWithCommand();

    /// <summary>
    /// 选择性鼠标穿透判定：返回 true 时由 Overlay 接管鼠标，false 时返回 HTTRANSPARENT 穿透给底层软件。
    /// </summary>
    bool IsPointInteractive(float x, float y, float width, float height);

    void Step(float dt, float width, float height);
    void Render(SKCanvas canvas, float width, float height);
}
