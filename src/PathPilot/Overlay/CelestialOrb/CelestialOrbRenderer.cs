using PathPilot.Core.LiveExplorer;
using PathPilot.Platform;
using SkiaSharp;

namespace PathPilot.Overlay.CelestialOrb;

public enum OrbActionKind
{
    None,
    ClearAll,
    OpenThisPc
}

/// <summary>
/// 模块 B「在场星环 · Celestial Orb」原生 80fps SkiaSharp 渲染与交互引擎（1:1 复刻定稿沙盒）：
/// - 休眠态：右下角倾斜微土星环，环绕 1..6 颗琥珀微卫星（数量 = 在场资源管理器数）；0 窗且无现场时 0 像素完全休眠；
/// - 展开态：屏幕中央 0° 水平大倾角 3D 土星环 + 中央同心基座 + 丁达尔柔光柱 + 常驻浮空 3 列目录透视；
/// - 交互：~17° 细腻飞轮阻尼滚轮（贴轨滑行、同步前方范围星点）、悬停直显不转环、左键切窗、中键/Delete 秒关回流光珠、拖拽双星左右 50/50 并排。
/// </summary>
public sealed class CelestialOrbRenderer : IDisposable
{
    public const float OrbRightInsetDip = 22f;
    public const float OrbBottomInsetDip = 34f;
    public const float OrbWakeRadiusDip = 24f;
    public const float OrbPrewarmRadiusDip = 44f;
    public const float OrbLinkDropRadiusDip = 48f;

    private const float BaseOrbitOffset = MathF.PI * 0.5f - 0.12f;
    private const float HoverWakeDwellSec = 0.085f;
    private const float DragThresholdPx = 10f;

    private sealed class Spring
    {
        public float Val;
        public float Vel;
        public float Target;

        public Spring(float initial = 0f)
        {
            Val = initial;
            Target = initial;
        }

        public void Step(float stiffness, float damping, float dt)
        {
            var force = (Target - Val) * stiffness;
            Vel = (Vel + force * dt) * MathF.Exp(-damping * dt);
            Val += Vel * dt;
        }
    }

    private sealed class NodeVisual
    {
        public float X;
        public float Y;
        public float Z;
        public float Depth = 0.5f;
        public float SlotAngle;
        public float Angle;
        public float Hover;
    }

    private sealed class ReturnPearl
    {
        public float T;
        public float Sx, Sy, Cx, Cy, Tx, Ty;
    }

    private sealed record NodeHit(
        string Key,
        IntPtr Hwnd,
        float X,
        float Y,
        float W,
        float H,
        float Cx,
        float Cy,
        float Z);

    private sealed record ActionHit(
        OrbActionKind Kind,
        float X,
        float Y,
        float W,
        float H);

    private readonly record struct Cam3D(float Cx, float Cy, float Radius, float Pitch);
    private readonly record struct ProjPoint(float X, float Y, float Z, float Scale, float Depth);

    private readonly record struct OrbTheme(
        bool Dark,
        SKColor Primary,
        SKColor Secondary,
        SKColor Muted,
        SKColor Accent,
        SKColor Danger,
        SKColor Veil,
        SKColor Tint,
        SKColor Beam);

    private static readonly OrbTheme DarkThemeBase = new(
        Dark: true,
        Primary: new SKColor(242, 246, 252),
        Secondary: new SKColor(164, 178, 198),
        Muted: new SKColor(112, 126, 146),
        Accent: new SKColor(244, 185, 66),
        Danger: new SKColor(238, 122, 114),
        Veil: new SKColor(8, 10, 15),
        Tint: new SKColor(204, 222, 248),
        Beam: new SKColor(192, 216, 248));

    private static readonly OrbTheme LightThemeBase = new(
        Dark: false,
        Primary: new SKColor(22, 26, 35),
        Secondary: new SKColor(92, 102, 118),
        Muted: new SKColor(132, 142, 156),
        Accent: new SKColor(196, 114, 0),
        Danger: new SKColor(196, 72, 66),
        Veil: new SKColor(246, 246, 243),
        Tint: new SKColor(76, 104, 138),
        Beam: new SKColor(88, 118, 154));

    private readonly SKTypeface _tfRegular;
    private readonly SKTypeface _tfMedium;
    private readonly SKFont _fontPathParent;
    private readonly SKFont _fontPathCurrent;
    private readonly SKFont _fontGrid;
    private readonly SKFont _fontAction;
    private readonly SKFont _fontNodeNormal;
    private readonly SKFont _fontNodeFocused;

    private readonly SKPaint _fillPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _strokePaint = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    private readonly SKPaint _textPaint = new() { IsAntialias = true };
    private readonly SKPaint _imagePaint = new() { IsAntialias = false, FilterQuality = SKFilterQuality.Low };
    private readonly SKPaint _backdropSrcPaint = new() { IsAntialias = false, BlendMode = SKBlendMode.Src };
    private readonly SKPath _reusablePath = new();

    private SKImage? _frostedBackdrop;
    private bool _stageIsDark = true;
    private SKImage? _cachedConeImage;
    private SKColor _cachedConeTint;
    private bool _cachedConeDark = true;

    private IReadOnlyList<LiveExplorerWindow> _windows = Array.Empty<LiveExplorerWindow>();
    private readonly Dictionary<string, NodeVisual> _nodeVis = new(StringComparer.Ordinal);
    private readonly List<ReturnPearl> _returnPearls = new();
    private readonly List<NodeHit> _nodeHits = new();
    private readonly List<ActionHit> _actionHits = new();
    private SKRect? _stageHitRect;

    private readonly Spring _expandSpring = new(0f);
    private readonly Spring _orbitRotation = new(0f);
    private readonly Spring _stageFade = new(1f);
    private readonly Spring _gazeX = new(0f);
    private readonly Spring _gazeY = new(0f);

    private bool _isDarkTheme = true;
    private float _themeMix = 1f; // 1 = dark, 0 = light
    private SKColor _adaptiveTint = DarkThemeBase.Tint;
    private SKColor _adaptiveBeam = DarkThemeBase.Beam;
    private bool _hasAdaptiveTint;

    private bool _isOpen;
    private float _time;
    private float _orbPulse;
    private float _hoverWakeDwell;
    private bool _suppressHoverWakeUntilLeave;
    private bool _hasEnteredMainArena;
    private bool _hasSeenPointerInside;
    private float _openElapsedSec;
    private float _outsideLeaveSec;

    private float _mouseX = -999f;
    private float _mouseY = -999f;
    private float _lastMoveX = -999f;
    private float _lastMoveY = -999f;
    private bool _mouseIn;
    private bool _mouseButtonDown;
    private bool _systemDragActive;
    private bool _wakeSuppressed;
    private bool _mouseMovedSinceWheel;

    private bool _selectionIsHover;
    private string? _selectedWinKey;
    private string? _lastDisplayedWinKey;

    private string? _hoveredWinKey;
    private bool _hoveredStage;
    private OrbActionKind _hoveredAction;

    private string? _draggingWinKey;
    private float _dragStartX;
    private float _dragStartY;
    private bool _dragActive;
    private string? _dragTargetWinKey;

    private string _whisperText = string.Empty;
    private float _whisperAlpha;
    private string? _linkDropLabel;
    private float _lastW = 1440f;
    private float _lastH = 900f;

    public bool IsDarkTheme
    {
        get => _isDarkTheme;
        set => _isDarkTheme = value;
    }

    public bool IsOpen => _isOpen;
    public bool HasOpenWindows => _windows.Count > 0;
    public bool HasAnyPresence => true; // 0 窗口时保留静默空星核（0 卫星、点击开此电脑）
    public bool IsDragging => _dragActive;
    public bool HasPendingDrag => _draggingWinKey != null;
    public bool HasLinkDropPreview => !string.IsNullOrEmpty(_linkDropLabel);
    public bool WantsPointerCursor =>
        _hoveredWinKey != null ||
        _hoveredStage ||
        _hoveredAction != OrbActionKind.None ||
        (_expandSpring.Val < 0.1f && IsNearDormantOrb(_mouseX, _mouseY, _lastW, _lastH, OrbWakeRadiusDip));

    public bool NeedsFullCanvas =>
        _isOpen ||
        _expandSpring.Val > 0.015f ||
        _returnPearls.Count > 0 ||
        _whisperAlpha > 0.01f ||
        HasLinkDropPreview;

    public bool HasActiveAnimation =>
        _isOpen ||
        _expandSpring.Val > 0.015f ||
        _returnPearls.Count > 0 ||
        _orbPulse > 0.01f ||
        HasLinkDropPreview ||
        MathF.Abs(_expandSpring.Vel) > 0.005f ||
        MathF.Abs(_orbitRotation.Vel) > 0.005f;

    /// <summary>
    /// 0 个在场窗口且无展开/回流/脉冲动画时返回 true：仅保持静默空星核静态帧，无需 30fps 重绘（~0% CPU）。
    /// </summary>
    public bool IsQuietEmptyState => !HasOpenWindows && !NeedsFullCanvas && _orbPulse <= 0.005f;

    public CelestialOrbRenderer()
    {
        _tfRegular = CreateUiTypeface(SKFontStyleWeight.Normal);
        _tfMedium = CreateUiTypeface(SKFontStyleWeight.Medium);

        _fontPathParent = new SKFont(_tfRegular, 13.5f) { Subpixel = true, Hinting = SKFontHinting.Slight, Edging = SKFontEdging.SubpixelAntialias };
        _fontPathCurrent = new SKFont(_tfMedium, 13.5f) { Subpixel = true, Hinting = SKFontHinting.Slight, Edging = SKFontEdging.SubpixelAntialias };
        _fontGrid = new SKFont(_tfRegular, 12.0f) { Subpixel = true, Hinting = SKFontHinting.Slight, Edging = SKFontEdging.SubpixelAntialias };
        _fontAction = new SKFont(_tfRegular, 12.0f) { Subpixel = true, Hinting = SKFontHinting.Slight, Edging = SKFontEdging.SubpixelAntialias };
        _fontNodeNormal = new SKFont(_tfMedium, 13.0f) { Subpixel = true, LinearMetrics = true, Hinting = SKFontHinting.None, Edging = SKFontEdging.SubpixelAntialias };
        _fontNodeFocused = new SKFont(_tfMedium, 14.5f) { Subpixel = true, LinearMetrics = true, Hinting = SKFontHinting.None, Edging = SKFontEdging.SubpixelAntialias };
    }

    /// <summary>
    /// 设置展开瞬时截取并自适应明暗亚克力光学虚化后的背景图（单次预烘焙，展开态零每帧模糊开销、彻底消除穿透重影与色带）。
    /// </summary>
    public void SetFrostedBackdrop(SKImage? backdrop, bool stageIsDark = true)
    {
        var old = _frostedBackdrop;
        _frostedBackdrop = backdrop;
        _stageIsDark = stageIsDark;
        old?.Dispose();
    }

    public void ClearFrostedBackdrop()
    {
        var old = _frostedBackdrop;
        _frostedBackdrop = null;
        old?.Dispose();
    }

    private static SKTypeface CreateUiTypeface(SKFontStyleWeight weight)
    {
        using var style = new SKFontStyle((int)weight, (int)SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        string[] candidates = { "Microsoft YaHei UI", "Segoe UI Variable", "Segoe UI", "Microsoft YaHei" };
        foreach (var name in candidates)
        {
            var tf = SKTypeface.FromFamilyName(name, style);
            if (tf != null) return tf;
        }
        return SKTypeface.Default;
    }

    public static SKPoint GetOrbCenter(float width, float height)
    {
        return new SKPoint(width - OrbRightInsetDip, height - OrbBottomInsetDip);
    }

    public bool IsNearDormantOrb(float x, float y, float width, float height, float radius)
    {
        var c = GetOrbCenter(width, height);
        var dx = x - c.X;
        var dy = y - c.Y;
        return dx * dx + dy * dy <= radius * radius;
    }

    public void SetAdaptiveBackdrop(BackdropPointSample sample)
    {
        _adaptiveTint = sample.Tint;
        _adaptiveBeam = sample.Beam;
        _hasAdaptiveTint = true;

        if (sample.Luminance < 0.52f && !_isDarkTheme) _isDarkTheme = true;
        else if (sample.Luminance > 0.62f && _isDarkTheme) _isDarkTheme = false;
    }

    public void SetLiveState(IReadOnlyList<LiveExplorerWindow> windows, bool pulseOnChange = false)
    {
        var prevCount = _windows.Count;
        _windows = windows ?? Array.Empty<LiveExplorerWindow>();

        var liveKeys = new HashSet<string>(_windows.Select(w => w.Key), StringComparer.Ordinal);
        var staleKeys = _nodeVis.Keys.Where(k => !liveKeys.Contains(k)).ToList();
        foreach (var sk in staleKeys) _nodeVis.Remove(sk);

        if (_selectedWinKey != null && !liveKeys.Contains(_selectedWinKey))
        {
            _selectedWinKey = null;
            _selectionIsHover = false;
        }
        if (_hoveredWinKey != null && !liveKeys.Contains(_hoveredWinKey))
        {
            _hoveredWinKey = null;
        }
        if (_draggingWinKey != null && !liveKeys.Contains(_draggingWinKey))
        {
            _draggingWinKey = null;
            _dragActive = false;
            _dragTargetWinKey = null;
        }

        if (prevCount > 0 && _windows.Count == 0)
        {
            _isOpen = false;
        }

        if (pulseOnChange && _windows.Count != prevCount)
        {
            _orbPulse = MathF.Max(_orbPulse, 0.85f);
        }
    }

    public void Open()
    {
        _isOpen = true;
        _selectionIsHover = false;
        _selectedWinKey = null;
        _mouseMovedSinceWheel = false;
        _hasEnteredMainArena = false;
        _openElapsedSec = 0f;
        _outsideLeaveSec = 0f;
    }

    public void Close()
    {
        _isOpen = false;
        _draggingWinKey = null;
        _dragActive = false;
        _dragTargetWinKey = null;
        _hasEnteredMainArena = false;
        _openElapsedSec = 0f;
        _outsideLeaveSec = 0f;
    }

    public void CancelDrag()
    {
        _draggingWinKey = null;
        _dragActive = false;
        _dragTargetWinKey = null;
    }

    public LiveExplorerWindow? ActivateCurrentByKey()
    {
        if (!_isOpen || _windows.Count == 0) return null;
        var active = GetActiveWindow();
        if (active == null) return null;
        _orbPulse = 0.85f;
        Close();
        return active;
    }

    public void TriggerOrbPulse(float strength = 1.1f)
    {
        _orbPulse = MathF.Max(_orbPulse, strength);
    }

    public void ShowWhisper(string text)
    {
        _whisperText = text;
        _whisperAlpha = 1.45f;
    }

    public void SetLinkDropPreview(string displayName, bool isDirectory, bool openExternal)
    {
        var verb = openExternal && !isDirectory ? "外部打开" : (isDirectory ? "打开" : "定位");
        var shortName = displayName.Length > 28 ? displayName[..27] + "…" : displayName;
        _linkDropLabel = $"{verb} · {shortName}";
    }

    public void ClearLinkDropPreview()
    {
        _linkDropLabel = null;
    }

    public void SuppressHoverWakeUntilPointerLeaves()
    {
        _suppressHoverWakeUntilLeave = true;
        _hoverWakeDwell = 0f;
    }

    public void UpdatePointer(float x, float y, bool inside, bool mouseButtonDown = false, bool systemDragActive = false, bool wakeSuppressed = false)
    {
        _mouseX = x;
        _mouseY = y;
        _mouseIn = inside;
        _mouseButtonDown = mouseButtonDown;
        _systemDragActive = systemDragActive;
        _wakeSuppressed = wakeSuppressed;

        if (inside)
        {
            _hasSeenPointerInside = true;
            var moveDist = Hypot(x - _lastMoveX, y - _lastMoveY);
            if (moveDist > 2f)
            {
                _mouseMovedSinceWheel = true;
                _lastMoveX = x;
                _lastMoveY = y;
            }

            if (_draggingWinKey != null && !_dragActive &&
                Hypot(x - _dragStartX, y - _dragStartY) > DragThresholdPx)
            {
                _dragActive = true;
            }
        }
    }

    public void HandleWheel(int delta)
    {
        if (_expandSpring.Val <= 0.25f || _windows.Count == 0) return;
        // ~17° (0.30 rad) 细腻连续滑行（即便仅剩 1 个窗口也可自然把玩转环）
        var notches = Math.Clamp(-delta / 120f, -1.5f, 1.5f);
        _selectionIsHover = false;
        _selectedWinKey = null;
        _hoveredWinKey = null;
        _mouseMovedSinceWheel = false;
        _orbitRotation.Target += notches * 0.30f;
    }

    public void StepOrbitByKey(int dir)
    {
        if (!_isOpen || _windows.Count == 0) return;
        var stepAng = _windows.Count == 1 ? 0.65f : (MathF.PI * 2f) / _windows.Count;
        _selectionIsHover = false;
        _selectedWinKey = null;
        _hoveredWinKey = null;
        _mouseMovedSinceWheel = false;
        _orbitRotation.Target += dir * stepAng;
    }

    public bool IsPointInteractive(float x, float y, float width, float height)
    {
        if (_isOpen || _expandSpring.Val > 0.12f) return true;
        if (HasLinkDropPreview || _systemDragActive || _mouseButtonDown)
        {
            return IsNearDormantOrb(x, y, width, height, _systemDragActive || HasLinkDropPreview ? OrbLinkDropRadiusDip : 36f);
        }
        return HasAnyPresence && IsNearDormantOrb(x, y, width, height, OrbWakeRadiusDip);
    }

    public void BeginLeftButtonDown(
        float x,
        float y,
        out OrbActionKind actionKind,
        out LiveExplorerWindow? directActivateWindow,
        out bool shouldCloseOverlay)
    {
        actionKind = OrbActionKind.None;
        directActivateWindow = null;
        shouldCloseOverlay = false;

        if (!_isOpen && IsNearDormantOrb(x, y, _lastW, _lastH, OrbWakeRadiusDip))
        {
            if (HasOpenWindows)
            {
                Open();
            }
            else
            {
                // 0 个窗口时左键点击静默空星核 -> 直接打开「此电脑」
                actionKind = OrbActionKind.OpenThisPc;
                _orbPulse = 1.0f;
            }
            return;
        }

        if (!_isOpen) return;

        // 实时刷新命中检测，杜绝 16ms 帧内快速移动点击误用上一帧过期命中态
        UpdateHitTest();

        if (_hoveredAction != OrbActionKind.None)
        {
            actionKind = _hoveredAction;
            if (actionKind == OrbActionKind.OpenThisPc)
            {
                _orbPulse = 1.0f;
                Close();
            }
            return;
        }

        // 左键直接点击中央浮空目录预览区 -> 立刻切换并前置当前预览的资源管理器窗口
        if (_hoveredStage)
        {
            var active = GetActiveWindow();
            if (active != null)
            {
                directActivateWindow = active;
                _orbPulse = 0.85f;
                Close();
                return;
            }
        }

        if (_hoveredWinKey != null)
        {
            _draggingWinKey = _hoveredWinKey;
            _dragStartX = x;
            _dragStartY = y;
            _dragActive = false;
            return;
        }

        shouldCloseOverlay = true;
        Close();
    }

    public void EndLeftButtonUp(out LiveExplorerWindow? activateWindow, out (LiveExplorerWindow Left, LiveExplorerWindow Right)? splitPair)
    {
        activateWindow = null;
        splitPair = null;

        if (_draggingWinKey == null) return;

        // 松手瞬间立刻重算一次命中（扩大拖拽吸附半径），彻底杜绝快速松手漏吸附
        UpdateHitTest();

        var dragged = _windows.FirstOrDefault(w => w.Key == _draggingWinKey);
        if (_dragActive)
        {
            if (_dragTargetWinKey != null && _dragTargetWinKey != _draggingWinKey)
            {
                var target = _windows.FirstOrDefault(w => w.Key == _dragTargetWinKey);
                if (dragged != null && target != null)
                {
                    splitPair = (dragged, target);
                    _orbPulse = 1.1f;
                    Close();
                }
            }
        }
        else if (dragged != null)
        {
            activateWindow = dragged;
            _orbPulse = 0.85f;
            Close();
        }

        _draggingWinKey = null;
        _dragActive = false;
        _dragTargetWinKey = null;
    }

    public LiveExplorerWindow? ResolveCloseTarget(out float originX, out float originY, bool preferHover = true)
    {
        originX = _lastW * 0.5f;
        originY = _lastH * 0.5f;
        if (!_isOpen || _windows.Count == 0) return null;

        LiveExplorerWindow? target = null;
        if (preferHover)
        {
            UpdateHitTest();
            if (_hoveredWinKey != null)
            {
                target = _windows.FirstOrDefault(w => w.Key == _hoveredWinKey);
            }
        }
        target ??= GetActiveWindow();

        if (target != null && _nodeVis.TryGetValue(target.Key, out var vis))
        {
            originX = vis.X;
            originY = vis.Y;
        }
        return target;
    }

    public void SpawnReturnPearlToCenter(float sx, float sy)
    {
        var cam = Get3DCamera(_lastW, _lastH);
        SpawnReturnPearl(sx, sy, cam.Cx, cam.Cy);
    }

    public void SpawnClearAllPearls()
    {
        var orb = GetOrbCenter(_lastW, _lastH);
        foreach (var w in _windows)
        {
            if (_nodeVis.TryGetValue(w.Key, out var vis))
            {
                SpawnReturnPearl(vis.X, vis.Y, orb.X, orb.Y);
            }
            else
            {
                SpawnReturnPearl(_lastW * 0.5f, _lastH * 0.5f, orb.X, orb.Y);
            }
        }
    }

    private void SpawnReturnPearl(float sx, float sy, float tx, float ty)
    {
        _returnPearls.Add(new ReturnPearl
        {
            T = 0f,
            Sx = sx,
            Sy = sy,
            Cx = Lerp(sx, tx, 0.5f) + (sy > _lastH * 0.5f ? -32f : 32f),
            Cy = Lerp(sy, ty, 0.5f) - 22f,
            Tx = tx,
            Ty = ty
        });
    }

    public void Step(float dt, float width, float height, out bool justOpenedByHover)
    {
        justOpenedByHover = false;
        _lastW = MathF.Max(1f, width);
        _lastH = MathF.Max(1f, height);
        _time += dt;

        var targetMix = _isDarkTheme ? 1f : 0f;
        _themeMix = Lerp(_themeMix, targetMix, 1f - MathF.Exp(-7f * dt));

        var orb = GetOrbCenter(_lastW, _lastH);
        var dx = _mouseX - orb.X;
        var dy = _mouseY - orb.Y;
        var distOrb = Hypot(dx, dy);

        var gazeMag = _mouseIn ? MathF.Min(1f, distOrb / 240f) * 3.5f : 0f;
        var ang = MathF.Atan2(dy, dx);
        _gazeX.Target = _mouseIn ? MathF.Cos(ang) * gazeMag : 0f;
        _gazeY.Target = _mouseIn ? MathF.Sin(ang) * gazeMag : 0f;
        _gazeX.Step(90f, 12f, dt);
        _gazeY.Step(90f, 12f, dt);

        if (_suppressHoverWakeUntilLeave && (!_mouseIn || distOrb > OrbWakeRadiusDip + 8f))
        {
            _suppressHoverWakeUntilLeave = false;
        }

        // 无论 0 窗还是多窗，鼠标轻驻星核均顺滑展开 3D 星环（0 窗时展现纯净空星环 + 中央「打开此电脑」；刚完成链接拖放后需离开再回才重新悬停展开）
        if (!_isOpen && !_suppressHoverWakeUntilLeave && _mouseIn && !_mouseButtonDown && !_systemDragActive && !_wakeSuppressed && distOrb < OrbWakeRadiusDip)
        {
            _hoverWakeDwell += dt;
            if (_hoverWakeDwell >= HoverWakeDwellSec)
            {
                _hoverWakeDwell = 0f;
                Open();
                justOpenedByHover = true;
            }
        }
        else
        {
            _hoverWakeDwell = 0f;
        }

        // 鼠标脱离自动关闭（带右下角入口→中央星环的防误关过渡走廊，拖拽双星并排期间绝不误关）
        if (_isOpen)
        {
            _openElapsedSec += dt;
            if (_dragActive || _draggingWinKey != null || _expandSpring.Val < 0.35f)
            {
                _outsideLeaveSec = 0f;
            }
            else if (_hasSeenPointerInside)
            {
                var arenaCam = Get3DCamera(_lastW, _lastH);
                var arenaTop = arenaCam.Cy - MathF.Min(205f, _lastH * 0.245f) - 100f;
                var inMainArena = _mouseIn &&
                    _mouseX >= arenaCam.Cx - arenaCam.Radius - 115f &&
                    _mouseX <= arenaCam.Cx + arenaCam.Radius + 115f &&
                    _mouseY >= arenaTop &&
                    _mouseY <= _lastH - 6f;

                if (inMainArena)
                {
                    _hasEnteredMainArena = true;
                    _outsideLeaveSec = 0f;
                }
                else if (!_hasEnteredMainArena)
                {
                    // 刚从右下角入口展开：允许光标停留在星核附近或沿右下方过渡走廊滑向中央星环
                    var inEntryCorridor = _mouseIn && (
                        distOrb <= 64f ||
                        (_openElapsedSec <= 1.15f && _mouseX >= arenaCam.Cx && _mouseY >= arenaCam.Cy - 140f));
                    if (inEntryCorridor)
                    {
                        _outsideLeaveSec = 0f;
                    }
                    else
                    {
                        _outsideLeaveSec += dt;
                        if (_outsideLeaveSec >= 0.18f)
                        {
                            Close();
                        }
                    }
                }
                else
                {
                    // 已进入主舞台后再次滑出核心场域（或滑至副屏）轻驻 150ms 即丝滑自动收起
                    _outsideLeaveSec += dt;
                    if (_outsideLeaveSec >= 0.15f)
                    {
                        Close();
                    }
                }
            }
        }

        _expandSpring.Target = _isOpen ? 1f : 0f;
        _expandSpring.Step(125f, 15.5f, dt);
        // 细腻飞轮阻尼（近临界阻尼零回弹抖动，末端极小死区干脆收停避免超慢爬行拖尾）
        _orbitRotation.Step(42f, 12.6f, dt);
        if (MathF.Abs(_orbitRotation.Target - _orbitRotation.Val) < 0.0006f &&
            MathF.Abs(_orbitRotation.Vel) < 0.0035f)
        {
            _orbitRotation.Val = _orbitRotation.Target;
            _orbitRotation.Vel = 0f;
        }
        _stageFade.Step(95f, 14f, dt);
        _orbPulse = MathF.Max(0f, _orbPulse - dt * 1.9f);

        var cam = Get3DCamera(_lastW, _lastH);
        var eased = EaseOutCubic(Math.Clamp(_expandSpring.Val, 0f, 1f));
        var curRadius = cam.Radius * (0.28f + 0.72f * eased);
        var n = _windows.Count;
        var stepAng = (MathF.PI * 2f) / Math.Max(1, n);
        var ka = 1f - MathF.Exp(-10f * dt);
        var kh = 1f - MathF.Exp(-14f * dt);

        for (var i = 0; i < n; i++)
        {
            var w = _windows[i];
            var targetSlot = BaseOrbitOffset + i * stepAng;

            if (!_nodeVis.TryGetValue(w.Key, out var vis))
            {
                vis = new NodeVisual
                {
                    X = orb.X,
                    Y = orb.Y,
                    SlotAngle = targetSlot,
                    Angle = targetSlot + _orbitRotation.Val
                };
                _nodeVis[w.Key] = vis;
            }

            // 纯角度空间平滑：滚轮滑行时星点 100% 紧贴 3D 椭圆轨道，零切弦脱轨
            vis.SlotAngle = Lerp(vis.SlotAngle, targetSlot, ka);
            var curAngle = vis.SlotAngle + _orbitRotation.Val;
            var proj = Project3DOrbit(curAngle, curRadius, cam.Pitch, cam.Cx, cam.Cy);

            vis.X = Lerp(orb.X, proj.X, eased);
            vis.Y = Lerp(orb.Y, proj.Y, eased);
            vis.Z = proj.Z;
            vis.Depth = proj.Depth;
            vis.Angle = curAngle;

            var isH = (_mouseMovedSinceWheel && _hoveredWinKey == w.Key) || _dragTargetWinKey == w.Key;
            vis.Hover = Lerp(vis.Hover, isH ? 1f : 0f, kh);
        }

        UpdateHitTest();

        var curActive = GetActiveWindow();
        var curActiveKey = curActive?.Key;
        if (curActiveKey != _lastDisplayedWinKey)
        {
            if (_lastDisplayedWinKey != null && curActiveKey != null)
            {
                _stageFade.Val = 0.35f;
                _stageFade.Target = 1f;
            }
            _lastDisplayedWinKey = curActiveKey;
        }

        for (var i = _returnPearls.Count - 1; i >= 0; i--)
        {
            var p = _returnPearls[i];
            p.T += dt * 2.6f;
            if (p.T >= 1f)
            {
                _orbPulse = MathF.Max(_orbPulse, 1.15f);
                _returnPearls.RemoveAt(i);
            }
        }

        if (_whisperAlpha > 0f)
        {
            _whisperAlpha = MathF.Max(0f, _whisperAlpha - dt * 0.72f);
        }
    }

    private void UpdateHitTest()
    {
        _hoveredWinKey = null;
        _hoveredStage = false;
        _hoveredAction = OrbActionKind.None;
        _dragTargetWinKey = null;

        if (_expandSpring.Val <= 0.3f || !_mouseIn) return;

        foreach (var ah in _actionHits)
        {
            if (_mouseX >= ah.X && _mouseX <= ah.X + ah.W && _mouseY >= ah.Y && _mouseY <= ah.Y + ah.H)
            {
                _hoveredAction = ah.Kind;
                return;
            }
        }

        if (!_dragActive && _stageHitRect.HasValue)
        {
            var sr = _stageHitRect.Value;
            if (_mouseX >= sr.Left && _mouseX <= sr.Right && _mouseY >= sr.Top && _mouseY <= sr.Bottom)
            {
                _hoveredStage = true;
                return;
            }
        }

        if (_nodeHits.Count == 0) return;

        NodeHit? bestHit = null;
        var bestZ = float.NegativeInfinity;
        var bestDragDist = 56f; // 拖拽并排时 56px 宽容吸附半径，一拖即吸
        foreach (var nh in _nodeHits)
        {
            if (_dragActive)
            {
                if (nh.Key == _draggingWinKey) continue;
                var inBox = _mouseX >= nh.X - 10f && _mouseX <= nh.X + nh.W + 10f &&
                            _mouseY >= nh.Y - 10f && _mouseY <= nh.Y + nh.H + 10f;
                var dist = Hypot(_mouseX - nh.Cx, _mouseY - nh.Cy);
                var effectiveDist = inBox ? MathF.Min(dist, bestDragDist - 0.1f) : dist;
                if ((inBox || dist <= 56f) && effectiveDist < bestDragDist)
                {
                    bestDragDist = effectiveDist;
                    bestHit = nh;
                }
            }
            else if (_mouseX >= nh.X && _mouseX <= nh.X + nh.W && _mouseY >= nh.Y && _mouseY <= nh.Y + nh.H && nh.Z >= bestZ)
            {
                bestZ = nh.Z;
                bestHit = nh;
            }
        }

        if (bestHit != null)
        {
            if (_dragActive && bestHit.Key != _draggingWinKey)
            {
                _dragTargetWinKey = bestHit.Key;
            }
            else if (!_dragActive)
            {
                _hoveredWinKey = bestHit.Key;
                if (_mouseMovedSinceWheel)
                {
                    _selectionIsHover = true;
                    _selectedWinKey = bestHit.Key;
                }
            }
        }
    }

    public void Render(SKCanvas canvas, float width, float height)
    {
        var dormantTheme = ResolveDormantTheme();
        var stageTheme = ResolveStageTheme();
        var exp = Math.Clamp(_expandSpring.Val, 0f, 1.15f);

        // 当展开完毕且具备 1:1 预烘焙磨砂背景时，SKBlendMode.Src 直接覆写全幅，省去 14MB Clear 开销
        var skipClear = exp >= 0.995f && _frostedBackdrop != null;
        if (!skipClear)
        {
            canvas.Clear(SKColors.Transparent);
        }

        if (exp > 0.03f)
        {
            RenderGrand3DOrbit(canvas, stageTheme, exp, width, height);
        }
        else
        {
            _nodeHits.Clear();
            _actionHits.Clear();
        }

        RenderReturnPearls(canvas, stageTheme);
        RenderDormantOrb(canvas, dormantTheme, exp, width, height);

        if (_whisperAlpha > 0.01f && !string.IsNullOrEmpty(_whisperText))
        {
            var whisperTheme = exp > 0.15f ? stageTheme : dormantTheme;
            _textPaint.Color = WithAlpha(whisperTheme.Accent, MathF.Min(1f, _whisperAlpha) * 0.92f);
            DrawTextAligned(canvas, _whisperText, width * 0.5f, height - 74f, _fontAction, _textPaint, SKTextAlign.Center);
        }
    }

    private LiveExplorerWindow? GetFrontRangeWindow()
    {
        if (_windows.Count == 0) return null;
        var n = _windows.Count;
        var stepAng = (MathF.PI * 2f) / n;
        LiveExplorerWindow best = _windows[0];
        var bestScore = float.NegativeInfinity;

        for (var i = 0; i < n; i++)
        {
            var w = _windows[i];
            var ang = _nodeVis.TryGetValue(w.Key, out var vis)
                ? vis.Angle
                : (BaseOrbitOffset + i * stepAng + _orbitRotation.Val);
            var score = MathF.Sin(ang);
            if (score > bestScore)
            {
                bestScore = score;
                best = w;
            }
        }
        return best;
    }

    private LiveExplorerWindow? GetActiveWindow()
    {
        if (_windows.Count == 0) return null;
        if (_selectionIsHover && _selectedWinKey != null)
        {
            var sw = _windows.FirstOrDefault(w => w.Key == _selectedWinKey);
            if (sw != null) return sw;
        }
        return GetFrontRangeWindow();
    }

    private static Cam3D Get3DCamera(float width, float height)
    {
        var cx = width * 0.5f;
        var cy = height * 0.615f;
        var radius = MathF.Min(width * 0.37f, 485f);
        // 锁定恒定 0° 水平 + 77° 立体俯视倾角（零周期微抖，彻底消除星点文字跳动）
        const float pitch = 0.22f;
        return new Cam3D(cx, cy, radius, pitch);
    }

    private static ProjPoint Project3DOrbit(float angle, float radius, float pitchRad, float cx, float cy)
    {
        var x0 = MathF.Cos(angle) * radius;
        var z0 = MathF.Sin(angle) * radius;
        var y1 = z0 * MathF.Sin(pitchRad);
        var z1 = z0 * MathF.Cos(pitchRad);

        const float fov = 1320f;
        var persp = fov / (fov - z1);
        var depth = Math.Clamp((z1 / MathF.Max(1f, radius) + 1f) * 0.5f, 0f, 1f);
        return new ProjPoint(cx + x0 * persp, cy + y1 * persp, z1, persp, depth);
    }

    private void RenderDormantOrb(SKCanvas canvas, OrbTheme theme, float exp, float width, float height)
    {
        var fade = Math.Clamp(1f - exp * 1.25f, 0f, 1f);
        if (fade <= 0.01f) return;

        var hasOpen = _windows.Count > 0;
        var hasLinkDrop = HasLinkDropPreview;
        var orb = GetOrbCenter(width, height);
        var hoverEmpty = !hasOpen && _mouseIn && IsNearDormantOrb(_mouseX, _mouseY, width, height, OrbWakeRadiusDip);

        // 0 窗口态：保留沉静空星核（0 卫星、42% 柔和存在感，悬停微亮）；拖入本地链接时点亮琥珀磁吸态
        var cx = orb.X + (hasOpen || hoverEmpty || hasLinkDrop ? _gazeX.Val : 0f);
        var cy = orb.Y + (hasOpen || hoverEmpty || hasLinkDrop ? _gazeY.Val : 0f);
        var breath = (hasOpen || hasLinkDrop) ? MathF.Sin(_time * (hasLinkDrop ? 3.2f : 1.5f)) * 0.8f : 0f;
        var pulse = _orbPulse + (hasLinkDrop ? 0.55f : 0f);
        const float tiltDeg = -25.2f;
        var rx = (hasOpen ? 14.5f : 13.0f) + breath + pulse * 6f;
        var ry = (hasOpen ? 7.2f : 6.4f) + breath * 0.35f + pulse * 3f;
        var presenceScale = (hasOpen || hasLinkDrop) ? 1.0f : (hoverEmpty ? 0.78f : 0.48f);

        // 铺设肉眼不可见的 alpha=1 圆形承接区（确保点击与 Chromium/Explorer OLE 拖拽 100% 精准命中）
        _fillPaint.Color = new SKColor(0, 0, 0, 1);
        var catchR = (_systemDragActive || hasLinkDrop) ? OrbLinkDropRadiusDip : (_mouseButtonDown ? 36f : OrbWakeRadiusDip);
        canvas.DrawCircle(cx, cy, catchR, _fillPaint);

        var haloCol = hasLinkDrop ? theme.Accent : theme.Tint;
        var haloR = (hasOpen || hasLinkDrop ? 18f : 15f) + pulse * 12f;
        using (var haloShader = SKShader.CreateRadialGradient(
            new SKPoint(cx, cy),
            haloR,
            new[]
            {
                WithAlpha(haloCol, ((theme.Dark ? 0.24f : 0.16f) * presenceScale + pulse * 0.24f) * fade),
                WithAlpha(haloCol, 0f)
            },
            new[] { 0f, 1f },
            SKShaderTileMode.Clamp))
        {
            _fillPaint.Shader = haloShader;
            canvas.DrawCircle(cx, cy, haloR, _fillPaint);
            _fillPaint.Shader = null;
        }

        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.RotateDegrees(tiltDeg);

        var ovalRect = new SKRect(-rx, -ry, rx, ry);
        var ringCol = hasLinkDrop ? theme.Accent : theme.Tint;

        // 后半环
        _strokePaint.Color = WithAlpha(ringCol, (theme.Dark ? 0.24f : 0.32f) * presenceScale * fade);
        _strokePaint.StrokeWidth = hasLinkDrop ? 1.15f : 0.85f;
        _strokePaint.StrokeCap = SKStrokeCap.Butt;
        canvas.DrawArc(ovalRect, 180f, 180f, false, _strokePaint);

        // 中心光核
        _fillPaint.Color = WithAlpha(hasLinkDrop ? theme.Accent : theme.Primary, (hasOpen || hasLinkDrop ? 0.92f : (hoverEmpty ? 0.78f : 0.56f)) * fade);
        canvas.DrawCircle(0f, 0f, (hasOpen || hasLinkDrop ? 2.5f : 2.0f) + (hasOpen ? MathF.Sin(_time * 2.0f) * 0.28f : 0f) + pulse * 1.1f, _fillPaint);

        // 前半环
        _strokePaint.Color = WithAlpha(ringCol, (theme.Dark ? 0.62f : 0.74f) * presenceScale * fade);
        _strokePaint.StrokeWidth = hasLinkDrop ? 1.35f : 1.0f;
        canvas.DrawArc(ovalRect, 0f, 180f, false, _strokePaint);

        // 环绕微卫星（0 窗口时为 0 颗；1..6 窗口时等量显示琥珀微卫星）
        var satCount = Math.Min(6, _windows.Count);
        for (var i = 0; i < satCount; i++)
        {
            var a = _time * 0.72f + (i * MathF.PI * 2f) / satCount;
            var sx = MathF.Cos(a) * rx;
            var sy = MathF.Sin(a) * ry;
            var frontDepth = 0.55f + 0.45f * MathF.Sin(a);
            var degEnd = a * 180f / MathF.PI;

            _strokePaint.Color = WithAlpha(theme.Accent, 0.30f * frontDepth * fade);
            _strokePaint.StrokeWidth = 0.9f;
            canvas.DrawArc(ovalRect, degEnd - 18f, 18f, false, _strokePaint);

            _fillPaint.Color = WithAlpha(theme.Accent, (0.58f + 0.40f * frontDepth) * fade);
            canvas.DrawCircle(sx, sy, 1.15f + 0.40f * frontDepth, _fillPaint);
        }

        canvas.Restore();

        // 拖入本地蓝色链接时，在星核左侧浮出单行极简提示（无重框，柔和羽化衬底保证深浅底均清晰可读）
        if (hasLinkDrop && !string.IsNullOrEmpty(_linkDropLabel))
        {
            var labelText = _linkDropLabel!;
            var tw = MeasureText(_fontAction, labelText);
            var lx = cx - 26f;
            var ly = cy;
            var padX = 14f;
            var bgRect = new SKRect(lx - tw - padX, ly - 14f, lx + 8f, ly + 14f);
            using (var pillShader = SKShader.CreateLinearGradient(
                new SKPoint(bgRect.Left, ly),
                new SKPoint(bgRect.Right, ly),
                new[]
                {
                    WithAlpha(theme.Veil, 0f),
                    WithAlpha(theme.Veil, theme.Dark ? 0.78f : 0.84f),
                    WithAlpha(theme.Veil, theme.Dark ? 0.78f : 0.84f),
                    WithAlpha(theme.Veil, 0f)
                },
                new[] { 0f, 0.14f, 0.88f, 1f },
                SKShaderTileMode.Clamp))
            {
                _fillPaint.Shader = pillShader;
                canvas.DrawRect(bgRect, _fillPaint);
                _fillPaint.Shader = null;
            }

            _textPaint.Color = WithAlpha(theme.Accent, 0.96f * fade);
            DrawTextAligned(canvas, labelText, lx, ly, _fontAction, _textPaint, SKTextAlign.Right);
        }
    }

    private void RenderGrand3DOrbit(SKCanvas canvas, OrbTheme theme, float exp, float width, float height)
    {
        _nodeHits.Clear();
        _actionHits.Clear();

        var a = MathF.Min(1f, exp);
        var eased = EaseOutCubic(a);
        var cam = Get3DCamera(width, height);
        var curR = cam.Radius * (0.28f + 0.72f * eased);
        var activeWin = GetActiveWindow();

        // 1. 光学磨砂熏黑曜石玻璃背景（1:1 设备像素 SIMD Src 快路径，展开稳态 < 1ms/帧！）
        if (_frostedBackdrop != null)
        {
            if (a >= 0.995f && _frostedBackdrop.Width == canvas.DeviceClipBounds.Width && _frostedBackdrop.Height == canvas.DeviceClipBounds.Height)
            {
                canvas.Save();
                canvas.ResetMatrix();
                canvas.DrawImage(_frostedBackdrop, 0f, 0f, _backdropSrcPaint);
                canvas.Restore();
            }
            else
            {
                _imagePaint.Color = SKColors.White.WithAlpha((byte)Math.Clamp((int)(a * 255f), 0, 255));
                canvas.DrawImage(_frostedBackdrop, new SKRect(0f, 0f, width, height), _imagePaint);
                _imagePaint.Color = SKColors.White;
            }
        }
        else
        {
            // 无桌面截图时的轻量暗幕回退
            _fillPaint.Color = WithAlpha(theme.Veil, 0.86f * a);
            canvas.DrawRect(0f, 0f, width, height, _fillPaint);
        }

        var auxPitch = cam.Pitch + 0.08f;
        var auxR = curR * 0.88f;
        var specAng = (_time * 0.40f) % (MathF.PI * 2f);

        // === PASS 1: 后半轨道与后景星点 ===
        Draw3DRingHalf(canvas, cam, auxR, auxPitch, false, (theme.Dark ? 0.10f : 0.13f) * a, 0.9f, 0.45f, theme.Tint, 0f);
        Draw3DRingHalf(canvas, cam, curR * 0.94f, cam.Pitch, false, (theme.Dark ? 0.10f : 0.13f) * a, 0.8f, 0.45f, theme.Tint, 0f);
        Draw3DRingHalf(canvas, cam, curR, cam.Pitch, false, (theme.Dark ? 0.34f : 0.42f) * a, 1.5f, 0.65f, theme.Tint, 0.18f);
        Draw3DOrbitSpecular(canvas, theme, cam, curR, cam.Pitch, specAng, 0.65f, 0.45f * a, isFrontPass: false);

        var backNodes = _windows
            .Select(w => (Win: w, Vis: _nodeVis.TryGetValue(w.Key, out var v) ? v : null))
            .Where(x => x.Vis != null && x.Vis.Z < 0f && !(_dragActive && _draggingWinKey == x.Win.Key))
            .OrderBy(x => x.Vis!.Z);

        foreach (var item in backNodes)
        {
            RenderNode(canvas, theme, item.Win, item.Vis!, cam, a, activeWin?.Key == item.Win.Key, _dragTargetWinKey == item.Win.Key, isDragged: false);
        }

        // === PASS 2: 中央同心基座 + 丁达尔柔光柱 + 常驻浮空目录 ===
        RenderCentralLevitationStage(canvas, theme, cam, a, activeWin, height);

        // === PASS 3: 前半轨道与前景星点 ===
        Draw3DRingHalf(canvas, cam, auxR, auxPitch, true, (theme.Dark ? 0.13f : 0.16f) * a, 1.0f, 0.5f, theme.Tint, 0f);
        Draw3DRingHalf(canvas, cam, curR * 0.94f, cam.Pitch, true, (theme.Dark ? 0.13f : 0.16f) * a, 0.85f, 0.5f, theme.Tint, 0f);
        Draw3DRingHalf(canvas, cam, curR, cam.Pitch, true, (theme.Dark ? 0.48f : 0.56f) * a, 1.65f, 0.75f, theme.Tint, 0.32f);
        Draw3DOrbitSpecular(canvas, theme, cam, curR, cam.Pitch, specAng, 0.65f, 0.62f * a, isFrontPass: true);

        var frontNodes = _windows
            .Select(w => (Win: w, Vis: _nodeVis.TryGetValue(w.Key, out var v) ? v : null))
            .Where(x => x.Vis != null && x.Vis.Z >= 0f && !(_dragActive && _draggingWinKey == x.Win.Key))
            .OrderBy(x => x.Vis!.Z);

        foreach (var item in frontNodes)
        {
            RenderNode(canvas, theme, item.Win, item.Vis!, cam, a, activeWin?.Key == item.Win.Key, _dragTargetWinKey == item.Win.Key, isDragged: false);
        }

        // 拖拽并排连线与随手星点
        if (_dragActive && _draggingWinKey != null)
        {
            if (_dragTargetWinKey != null)
            {
                var tgt = _nodeHits.FirstOrDefault(h => h.Key == _dragTargetWinKey);
                if (tgt != null)
                {
                    using var dash = SKPathEffect.CreateDash(new[] { 4f, 5f }, 0f);
                    _strokePaint.Color = WithAlpha(theme.Accent, 0.78f * a);
                    _strokePaint.StrokeWidth = 1.4f;
                    _strokePaint.PathEffect = dash;
                    canvas.DrawLine(_mouseX, _mouseY, tgt.Cx, tgt.Cy, _strokePaint);
                    _strokePaint.PathEffect = null;
                }
            }

            var dw = _windows.FirstOrDefault(w => w.Key == _draggingWinKey);
            if (dw != null && _nodeVis.TryGetValue(dw.Key, out var dv))
            {
                RenderNode(canvas, theme, dw, dv, cam, a, isFocused: true, isDropTarget: false, isDragged: true);
            }
        }
    }

    private void Draw3DRingHalf(
        SKCanvas canvas,
        Cam3D cam,
        float radius,
        float pitch,
        bool isFrontHalf,
        float baseAlpha,
        float widthNear,
        float widthFar,
        SKColor color,
        float glowStrength)
    {
        const int segs = 64;
        var aStart = isFrontHalf ? 0f : MathF.PI;
        var aEnd = isFrontHalf ? MathF.PI : MathF.PI * 2f;
        var stepA = (aEnd - aStart) / segs;

        _strokePaint.StrokeCap = SKStrokeCap.Butt;
        for (var i = 0; i < segs; i++)
        {
            var a0 = aStart + i * stepA;
            var a1 = a0 + stepA;
            var p0 = Project3DOrbit(a0, radius, pitch, cam.Cx, cam.Cy);
            var p1 = Project3DOrbit(a1, radius, pitch, cam.Cx, cam.Cy);
            var d = (p0.Depth + p1.Depth) * 0.5f;
            var depthAlpha = baseAlpha * (0.20f + 0.80f * MathF.Pow(d, 1.45f));
            var lw = Lerp(widthFar, widthNear, MathF.Pow(d, 1.3f));

            if (glowStrength > 0f && d > 0.50f)
            {
                _strokePaint.Color = WithAlpha(color, depthAlpha * glowStrength * (d - 0.50f) * 1.4f);
                _strokePaint.StrokeWidth = lw + 4.5f;
                canvas.DrawLine(p0.X, p0.Y, p1.X, p1.Y, _strokePaint);
            }

            _strokePaint.Color = WithAlpha(color, depthAlpha);
            _strokePaint.StrokeWidth = lw;
            canvas.DrawLine(p0.X, p0.Y, p1.X, p1.Y, _strokePaint);
        }
    }

    private void Draw3DOrbitSpecular(
        SKCanvas canvas,
        OrbTheme theme,
        Cam3D cam,
        float radius,
        float pitch,
        float headAngle,
        float arcLen,
        float alpha,
        bool isFrontPass)
    {
        const int steps = 28;
        _strokePaint.StrokeCap = SKStrokeCap.Butt;
        for (var i = 0; i < steps; i++)
        {
            var frac1 = (float)(i + 1) / steps;
            var a0 = headAngle - arcLen * (1f - (float)i / steps);
            var a1 = headAngle - arcLen * (1f - frac1);
            var p0 = Project3DOrbit(a0, radius, pitch, cam.Cx, cam.Cy);
            var p1 = Project3DOrbit(a1, radius, pitch, cam.Cx, cam.Cy);
            if (((p0.Z + p1.Z) >= 0f) != isFrontPass) continue;

            var d = (p0.Depth + p1.Depth) * 0.5f;
            var tailFade = MathF.Pow(frac1, 1.9f);
            _strokePaint.Color = WithAlpha(theme.Primary, alpha * tailFade * (0.35f + 0.65f * d));
            _strokePaint.StrokeWidth = Lerp(0.9f, 2.0f, d);
            canvas.DrawLine(p0.X, p0.Y, p1.X, p1.Y, _strokePaint);
        }
    }

    private void RenderCentralLevitationStage(
        SKCanvas canvas,
        OrbTheme theme,
        Cam3D cam,
        float a,
        LiveExplorerWindow? activeWin,
        float height)
    {
        var cx = cam.Cx;
        var cy = cam.Cy;
        var stageY = cy - MathF.Min(205f, height * 0.245f);
        var sf = Math.Clamp(_stageFade.Val, 0f, 1f);
        var breath = 0.5f + 0.5f * MathF.Sin(_time * 1.45f);

        // 1. 中央平面柔和反光池
        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.Scale(1f, MathF.Sin(cam.Pitch) * 1.35f);
        var poolR = 128f + breath * 14f;
        using (var poolShader = SKShader.CreateRadialGradient(
            SKPoint.Empty,
            poolR,
            new[]
            {
                WithAlpha(theme.Beam, (theme.Dark ? 0.22f : 0.14f) * a),
                WithAlpha(theme.Beam, (theme.Dark ? 0.08f : 0.05f) * a),
                WithAlpha(theme.Beam, 0f)
            },
            new[] { 0f, 0.45f, 1f },
            SKShaderTileMode.Clamp))
        {
            _fillPaint.Shader = poolShader;
            canvas.DrawCircle(0f, 0f, poolR, _fillPaint);
            _fillPaint.Shader = null;
        }
        canvas.Restore();

        // 中央同心 3D 托盘细环
        const float pedRx = 52f;
        var pedRy = pedRx * MathF.Sin(cam.Pitch);
        _strokePaint.Color = WithAlpha(theme.Tint, (theme.Dark ? 0.24f : 0.28f) * a);
        _strokePaint.StrokeWidth = 0.85f;
        canvas.DrawOval(cx, cy, pedRx, pedRy, _strokePaint);

        _strokePaint.Color = WithAlpha(theme.Tint, (theme.Dark ? 0.10f : 0.13f) * a);
        _strokePaint.StrokeWidth = 0.7f;
        canvas.DrawOval(cx, cy, pedRx * 1.65f, pedRy * 1.65f, _strokePaint);

        // 2. 预烘焙羽化丁达尔体积光锥（零每帧 CPU 高斯模糊开销，平滑承托上方浮空目录或空态「打开此电脑」）
        {
            var coneImg = GetOrBakeConeImage(theme.Beam, theme.Dark);
            if (coneImg != null)
            {
                var coneTopY = stageY - 56f;
                var coneBotY = cy + 12f;
                var dstRect = new SKRect(cx - 280f, coneTopY, cx + 280f, coneBotY);
                var coneStrength = activeWin != null ? sf : 0.65f;
                _imagePaint.Color = SKColors.White.WithAlpha((byte)Math.Clamp((int)(a * coneStrength * 255f), 0, 255));
                canvas.DrawImage(coneImg, dstRect, _imagePaint);
                _imagePaint.Color = SKColors.White;
            }
        }

        // 3. 中央珍珠光核
        _fillPaint.Color = WithAlpha(theme.Primary, (0.82f + breath * 0.14f) * a);
        canvas.DrawCircle(cx, cy, 3.0f + breath * 0.5f, _fillPaint);

        // 4. 常驻浮空目录透视（0 窗时展现纯净空星环，中央仅留极轻可点击的「打开此电脑」）
        _stageHitRect = null;
        if (activeWin == null && _windows.Count == 0)
        {
            const string openPcLabel = "打开此电脑";
            var openPcW = MeasureText(_fontPathCurrent, openPcLabel);
            var openPcY = MathF.Round(stageY - 4f);
            var openPcX = cx - openPcW * 0.5f;
            var isHoverOpenPc = _hoveredAction == OrbActionKind.OpenThisPc;
            _textPaint.Color = WithAlpha(
                isHoverOpenPc ? theme.Accent : theme.Primary,
                (isHoverOpenPc ? 0.96f : 0.72f) * a);
            DrawTextAligned(canvas, openPcLabel, openPcX, openPcY, _fontPathCurrent, _textPaint, SKTextAlign.Left);

            if (isHoverOpenPc)
            {
                _strokePaint.Color = WithAlpha(theme.Accent, 0.80f * a);
                _strokePaint.StrokeWidth = 1.0f;
                canvas.DrawLine(openPcX, openPcY + 11f, openPcX + openPcW, openPcY + 11f, _strokePaint);
            }

            _actionHits.Add(new ActionHit(OrbActionKind.OpenThisPc, openPcX - 18f, openPcY - 16f, openPcW + 36f, 34f));
        }
        else if (activeWin != null)
        {
            var pa = a * sf;
            var baseY = MathF.Round(stageY);
            var maxW = MathF.Min(520f, cam.Radius * 1.20f);

            var pathY = activeWin.IsVirtualShell ? baseY - 10f : baseY - 46f;
            var parentStr = activeWin.ParentSegments.Count > 0
                ? string.Join(" › ", activeWin.ParentSegments) + " › "
                : string.Empty;
            var parentW = string.IsNullOrEmpty(parentStr) ? 0f : MeasureText(_fontPathParent, parentStr);
            var curW = MeasureText(_fontPathCurrent, activeWin.CurrentFolder);
            var totalPathW = parentW + curW;
            var px = cx - totalPathW * 0.5f;

            if (!string.IsNullOrEmpty(parentStr))
            {
                _textPaint.Color = WithAlpha(theme.Secondary, (_hoveredStage ? 0.78f : 0.60f) * pa);
                DrawTextAligned(canvas, parentStr, px, pathY, _fontPathParent, _textPaint, SKTextAlign.Left);
                px += parentW;
            }

            _textPaint.Color = WithAlpha(_hoveredStage ? theme.Accent : theme.Primary, 0.96f * pa);
            DrawTextAligned(canvas, activeWin.CurrentFolder, px, pathY, _fontPathCurrent, _textPaint, SKTextAlign.Left);

            if (_hoveredStage)
            {
                _strokePaint.Color = WithAlpha(theme.Accent, 0.78f * pa);
                _strokePaint.StrokeWidth = 1.0f;
                canvas.DrawLine(cx - totalPathW * 0.5f, pathY + 11f, cx + totalPathW * 0.5f, pathY + 11f, _strokePaint);
            }

            if (activeWin.IsVirtualShell)
            {
                var hitW = MathF.Max(140f, totalPathW + 40f);
                _stageHitRect = new SKRect(cx - hitW * 0.5f, pathY - 18f, cx + hitW * 0.5f, pathY + 18f);
            }
            else
            {
                var entries = activeWin.Entries;
                const int cols = 3;
                var colW = MathF.Min(164f, maxW / cols);
                const float rowH = 26f;
                var shownCount = Math.Min(9, entries.Count);
                var remaining = activeWin.MoreCount + Math.Max(0, entries.Count - shownCount);
                var totalSlots = shownCount + (remaining > 0 ? 1 : 0);
                var rows = Math.Max(1, (totalSlots + cols - 1) / cols);
                var actualCols = Math.Min(cols, Math.Max(1, totalSlots));
                var gridTopY = baseY - 8f;

                if (totalSlots > 0)
                {
                    var startX = cx - (actualCols * colW) * 0.5f + 8f;

                    for (var i = 0; i < shownCount; i++)
                    {
                        var item = entries[i];
                        var c = i % cols;
                        var r = i / cols;
                        var ix = startX + c * colW;
                        var iy = gridTopY + r * rowH;

                        if (item.IsDirectory)
                        {
                            DrawFolderIcon(canvas, ix, iy - 5.5f, WithAlpha(theme.Primary, 0.72f * pa));
                            _textPaint.Color = WithAlpha(theme.Primary, 0.88f * pa);
                        }
                        else
                        {
                            DrawFileIcon(canvas, ix, iy - 5.5f, WithAlpha(theme.Secondary, 0.58f * pa));
                            _textPaint.Color = WithAlpha(theme.Secondary, 0.74f * pa);
                        }

                        var label = TruncateText(item.Name, _fontGrid, colW - 26f);
                        DrawTextAligned(canvas, label, ix + 16f, iy, _fontGrid, _textPaint, SKTextAlign.Left);
                    }

                    if (remaining > 0)
                    {
                        var c = shownCount % cols;
                        var r = shownCount / cols;
                        _textPaint.Color = WithAlpha(theme.Muted, 0.62f * pa);
                        DrawTextAligned(canvas, $"+{remaining}", startX + c * colW + 4f, gridTopY + r * rowH, _fontGrid, _textPaint, SKTextAlign.Left);
                    }
                }
                else if (activeWin.IsSnapshotLoaded && !activeWin.IsSkippedNonLocal)
                {
                    _textPaint.Color = WithAlpha(theme.Muted, 0.52f * pa);
                    DrawTextAligned(canvas, "空文件夹", cx, baseY + 6f, _fontGrid, _textPaint, SKTextAlign.Center);
                }

                var hitW = MathF.Max(totalPathW + 32f, actualCols * colW + 12f);
                var hitBottom = totalSlots > 0 ? (gridTopY + rows * rowH + 6f) : (baseY + 22f);
                _stageHitRect = new SKRect(cx - hitW * 0.5f, pathY - 16f, cx + hitW * 0.5f, hitBottom);
            }
        }

        // 5. 底部克制文字操作（纯粹全部关闭，不保留恢复现场）
        var actY = height - 42f;
        if (_windows.Count > 0)
        {
            const string label = "全部关闭";
            var w = MeasureText(_fontAction, label);
            var ax = cx - w * 0.5f;
            var isH = _hoveredAction == OrbActionKind.ClearAll;
            _textPaint.Color = WithAlpha(isH ? theme.Danger : theme.Secondary, (isH ? 0.96f : 0.54f) * a);
            DrawTextAligned(canvas, label, ax, actY, _fontAction, _textPaint, SKTextAlign.Left);

            if (isH)
            {
                _strokePaint.Color = WithAlpha(theme.Danger, 0.82f * a);
                _strokePaint.StrokeWidth = 1.0f;
                canvas.DrawLine(ax, actY + 9f, ax + w, actY + 9f, _strokePaint);
            }

            _actionHits.Add(new ActionHit(OrbActionKind.ClearAll, ax - 8f, actY - 12f, w + 16f, 24f));
        }
    }

    private void RenderNode(
        SKCanvas canvas,
        OrbTheme theme,
        LiveExplorerWindow w,
        NodeVisual vis,
        Cam3D cam,
        float a,
        bool isFocused,
        bool isDropTarget,
        bool isDragged)
    {
        var nx = isDragged ? _mouseX : vis.X;
        var ny = isDragged ? _mouseY : vis.Y;
        var d = isDragged ? 1f : vis.Depth;
        var h = MathF.Max(vis.Hover, isFocused ? 0.92f : 0f);
        var depthAlpha = (0.46f + 0.54f * MathF.Pow(d, 0.9f)) * a;
        var starR = (2.4f + 1.5f * d) + h * 1.1f;

        // 星点光晕
        var haloR = (14f + 10f * d) + h * 10f + (isDropTarget ? 8f : 0f);
        var haloCol = isFocused || isDropTarget ? theme.Accent : theme.Tint;
        using (var haloShader = SKShader.CreateRadialGradient(
            new SKPoint(nx, ny),
            haloR,
            new[]
            {
                WithAlpha(haloCol, (0.18f + h * 0.28f) * depthAlpha),
                WithAlpha(theme.Tint, 0f)
            },
            new[] { 0f, 1f },
            SKShaderTileMode.Clamp))
        {
            _fillPaint.Shader = haloShader;
            canvas.DrawCircle(nx, ny, haloR, _fillPaint);
            _fillPaint.Shader = null;
        }

        if (isFocused || isDropTarget)
        {
            _strokePaint.Color = WithAlpha(theme.Accent, 0.62f * a);
            _strokePaint.StrokeWidth = 1.0f;
            canvas.DrawCircle(nx, ny, starR + 4.8f, _strokePaint);
        }

        _fillPaint.Color = WithAlpha(isFocused || isDropTarget ? theme.Accent : theme.Primary, (0.76f + h * 0.24f) * depthAlpha);
        canvas.DrawCircle(nx, ny, starR, _fillPaint);

        // 单行极简目录名（绝不冗余展示上一级副标题）
        var relX = nx - cam.Cx;
        var relY = ny - cam.Cy;
        SKTextAlign align;
        float lx, ly;
        if (MathF.Abs(relX) > cam.Radius * 0.44f)
        {
            if (relX > 0f) { align = SKTextAlign.Left; lx = nx + 16f; ly = ny; }
            else { align = SKTextAlign.Right; lx = nx - 16f; ly = ny; }
        }
        else
        {
            align = SKTextAlign.Center;
            lx = nx;
            ly = relY < 0f ? ny - 20f : ny + 22f;
        }

        var font = isFocused ? _fontNodeFocused : _fontNodeNormal;
        // 运动星点采用无 Hinting + LinearMetrics 连续字号与亚像素定位，减速收停全程丝滑零步进跳动
        font.Size = 12.5f + 1.8f * d + h * 0.6f;

        var labelText = isDropTarget ? "松手左右 50/50 并排" : TruncateText(w.CurrentFolder, font, 168f);
        var fw = MeasureText(font, labelText);
        _textPaint.Color = WithAlpha(
            isDropTarget ? theme.Accent : theme.Primary,
            (isFocused || isDropTarget ? 0.98f : (0.60f + 0.34f * d)) * a);
        DrawTextAligned(canvas, labelText, lx, ly, font, _textPaint, align, snapToPixel: false);

        if (!isDragged)
        {
            var hitW = MathF.Max(92f, fw + 34f);
            var hitX = align == SKTextAlign.Left ? nx - 12f : (align == SKTextAlign.Right ? nx - hitW + 12f : nx - hitW * 0.5f);
            var hitY = MathF.Min(ny, ly) - 16f;
            var hitH = MathF.Abs(ly - ny) + 36f;
            _nodeHits.Add(new NodeHit(w.Key, w.Hwnd, hitX, hitY, hitW, hitH, nx, ny, vis.Z));
        }
    }

    private void RenderReturnPearls(SKCanvas canvas, OrbTheme theme)
    {
        foreach (var p in _returnPearls)
        {
            var t = EaseOutCubic(p.T);
            var u = 1f - t;
            var x = u * u * p.Sx + 2f * u * t * p.Cx + t * t * p.Tx;
            var y = u * u * p.Sy + 2f * u * t * p.Cy + t * t * p.Ty;
            var tPrev = MathF.Max(0f, t - 0.14f);
            var up = 1f - tPrev;
            var px = up * up * p.Sx + 2f * up * tPrev * p.Cx + tPrev * tPrev * p.Tx;
            var py = up * up * p.Sy + 2f * up * tPrev * p.Cy + tPrev * tPrev * p.Ty;

            _strokePaint.Color = WithAlpha(theme.Accent, 0.48f * (1f - t * 0.45f));
            _strokePaint.StrokeWidth = 1.4f;
            _strokePaint.StrokeCap = SKStrokeCap.Round;
            canvas.DrawLine(px, py, x, y, _strokePaint);

            _fillPaint.Color = WithAlpha(theme.Accent, 0.96f);
            canvas.DrawCircle(x, y, 2.8f * (1f - t * 0.35f), _fillPaint);
        }
    }

    private void DrawFolderIcon(SKCanvas canvas, float x, float y, SKColor color)
    {
        _reusablePath.Reset();
        _reusablePath.MoveTo(x, y + 1.5f);
        _reusablePath.LineTo(x + 4.0f, y + 1.5f);
        _reusablePath.LineTo(x + 5.2f, y + 3.1f);
        _reusablePath.LineTo(x + 11.2f, y + 3.1f);
        _reusablePath.LineTo(x + 11.2f, y + 10.2f);
        _reusablePath.LineTo(x, y + 10.2f);
        _reusablePath.Close();

        _strokePaint.Color = color;
        _strokePaint.StrokeWidth = 1.15f;
        _strokePaint.StrokeJoin = SKStrokeJoin.Round;
        canvas.DrawPath(_reusablePath, _strokePaint);
    }

    private void DrawFileIcon(SKCanvas canvas, float x, float y, SKColor color)
    {
        _reusablePath.Reset();
        _reusablePath.MoveTo(x + 1.2f, y + 1.0f);
        _reusablePath.LineTo(x + 6.4f, y + 1.0f);
        _reusablePath.LineTo(x + 9.2f, y + 3.8f);
        _reusablePath.LineTo(x + 9.2f, y + 10.6f);
        _reusablePath.LineTo(x + 1.2f, y + 10.6f);
        _reusablePath.Close();

        _strokePaint.Color = color;
        _strokePaint.StrokeWidth = 1.05f;
        _strokePaint.StrokeJoin = SKStrokeJoin.Round;
        canvas.DrawPath(_reusablePath, _strokePaint);

        _reusablePath.Reset();
        _reusablePath.MoveTo(x + 6.2f, y + 1.0f);
        _reusablePath.LineTo(x + 6.2f, y + 3.9f);
        _reusablePath.LineTo(x + 9.2f, y + 3.9f);
        canvas.DrawPath(_reusablePath, _strokePaint);
    }

    private float MeasureText(SKFont font, string text)
    {
        _textPaint.Typeface = font.Typeface;
        _textPaint.TextSize = font.Size;
        _textPaint.SubpixelText = font.Subpixel;
        _textPaint.IsLinearText = font.LinearMetrics;
        _textPaint.HintingLevel = font.Hinting == SKFontHinting.None ? SKPaintHinting.NoHinting : SKPaintHinting.Slight;
        return _textPaint.MeasureText(text);
    }

    private void DrawTextAligned(
        SKCanvas canvas,
        string text,
        float x,
        float centerY,
        SKFont font,
        SKPaint paint,
        SKTextAlign align,
        bool snapToPixel = true)
    {
        var metrics = font.Metrics;
        var baseline = centerY - (metrics.Ascent + metrics.Descent) * 0.5f;
        var rawX = align switch
        {
            SKTextAlign.Center => x - MeasureText(font, text) * 0.5f,
            SKTextAlign.Right => x - MeasureText(font, text),
            _ => x
        };
        var drawX = snapToPixel ? MathF.Round(rawX) : rawX;
        var drawY = snapToPixel ? MathF.Round(baseline) : baseline;
        canvas.DrawText(text, drawX, drawY, font, paint);
    }

    private string TruncateText(string text, SKFont font, float maxW)
    {
        if (string.IsNullOrEmpty(text) || MeasureText(font, text) <= maxW) return text;
        var len = text.Length;
        while (len > 3 && MeasureText(font, text[..len] + "…") > maxW)
        {
            len--;
        }
        return text[..len] + "…";
    }

    private static float Hypot(float dx, float dy) => MathF.Sqrt(dx * dx + dy * dy);

    private SKImage? GetOrBakeConeImage(SKColor beamColor, bool dark)
    {
        if (_cachedConeImage != null && _cachedConeTint == beamColor && _cachedConeDark == dark)
        {
            return _cachedConeImage;
        }

        _cachedConeImage?.Dispose();
        _cachedConeImage = null;

        const int w = 560;
        const int h = 280;
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface == null) return null;

        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);

        using var path = new SKPath();
        path.MoveTo(w * 0.5f - 36f, h - 18f);
        path.LineTo(w * 0.5f - 246f, 18f);
        path.LineTo(w * 0.5f + 246f, 18f);
        path.LineTo(w * 0.5f + 36f, h - 18f);
        path.Close();

        var peak = dark ? 0.14f : 0.068f;
        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(w * 0.5f, h - 18f),
            new SKPoint(w * 0.5f, 18f),
            new[]
            {
                WithAlpha(beamColor, peak),
                WithAlpha(beamColor, peak * 0.50f),
                WithAlpha(beamColor, peak * 0.15f),
                WithAlpha(beamColor, 0f)
            },
            new[] { 0f, 0.38f, 0.78f, 1f },
            SKShaderTileMode.Clamp);
        using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 14f);
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Shader = shader,
            MaskFilter = blur
        };
        c.DrawPath(path, paint);

        _cachedConeTint = beamColor;
        _cachedConeDark = dark;
        _cachedConeImage = surface.Snapshot();
        return _cachedConeImage;
    }

    private OrbTheme ResolveDormantTheme()
    {
        var baseT = LerpTheme(LightThemeBase, DarkThemeBase, _themeMix);
        if (!_hasAdaptiveTint) return baseT;

        return baseT with
        {
            Tint = LerpColor(baseT.Tint, _adaptiveTint, 0.55f),
            Beam = LerpColor(baseT.Beam, _adaptiveBeam, 0.50f)
        };
    }

    /// <summary>
    /// 方案 C 自适应明暗亚克力舞台配色：
    /// - 底层为亮白窗口时，瓷白亚克力配深墨 3D 星环（与光波 A 浅底冷墨语言 100% 统一）；
    /// - 底层为暗色/壁纸时，深曜石亚克力配月白发光 3D 星环。
    /// </summary>
    private OrbTheme ResolveStageTheme()
    {
        var baseT = _stageIsDark ? DarkThemeBase : LightThemeBase;
        if (!_hasAdaptiveTint) return baseT;
        return baseT with
        {
            Tint = LerpColor(baseT.Tint, _adaptiveTint, _stageIsDark ? 0.22f : 0.18f),
            Beam = LerpColor(baseT.Beam, _adaptiveBeam, _stageIsDark ? 0.20f : 0.15f)
        };
    }

    private static OrbTheme LerpTheme(OrbTheme a, OrbTheme b, float t) => new(
        Dark: t >= 0.5f,
        Primary: LerpColor(a.Primary, b.Primary, t),
        Secondary: LerpColor(a.Secondary, b.Secondary, t),
        Muted: LerpColor(a.Muted, b.Muted, t),
        Accent: LerpColor(a.Accent, b.Accent, t),
        Danger: LerpColor(a.Danger, b.Danger, t),
        Veil: LerpColor(a.Veil, b.Veil, t),
        Tint: LerpColor(a.Tint, b.Tint, t),
        Beam: LerpColor(a.Beam, b.Beam, t));

    private static SKColor LerpColor(SKColor a, SKColor b, float t) => new(
        (byte)(a.Red + (b.Red - a.Red) * t),
        (byte)(a.Green + (b.Green - a.Green) * t),
        (byte)(a.Blue + (b.Blue - a.Blue) * t),
        (byte)(a.Alpha + (b.Alpha - a.Alpha) * t));

    private static SKColor WithAlpha(SKColor c, float alpha01)
    {
        var a = (byte)Math.Clamp((int)(alpha01 * 255f), 0, 255);
        return c.WithAlpha(a);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
    private static float EaseOutCubic(float t) => 1f - MathF.Pow(1f - Math.Clamp(t, 0f, 1f), 3f);

    public void Dispose()
    {
        _frostedBackdrop?.Dispose();
        _frostedBackdrop = null;
        _cachedConeImage?.Dispose();
        _cachedConeImage = null;
        _backdropSrcPaint.Dispose();
        _imagePaint.Dispose();
        _reusablePath.Dispose();
        _fillPaint.Dispose();
        _strokePaint.Dispose();
        _textPaint.Dispose();
        _fontPathParent.Dispose();
        _fontPathCurrent.Dispose();
        _fontGrid.Dispose();
        _fontAction.Dispose();
        _fontNodeNormal.Dispose();
        _fontNodeFocused.Dispose();
        if (!ReferenceEquals(_tfRegular, SKTypeface.Default)) _tfRegular.Dispose();
        if (!ReferenceEquals(_tfMedium, SKTypeface.Default)) _tfMedium.Dispose();
    }
}
