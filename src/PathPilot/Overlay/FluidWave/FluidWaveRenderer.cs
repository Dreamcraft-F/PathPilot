using System.IO;
using PathPilot.Core.Models;
using PathPilot.Platform;
using SkiaSharp;

namespace PathPilot.Overlay.FluidWave;

/// <summary>
/// 方向 A「活体光波 · Fluid Wave」原生 60fps SkiaSharp 渲染与交互引擎。
/// - 支持 右 / 左 / 底 三边停靠；
/// - 7 段实时屏幕背景折射渐变（同色系 + 低饱和 <=28% + 对立明度，如液态水晶随任意场景流转）；
/// - 休眠态 100% 鼠标穿透（零滚动条冲突）+ 贴边 <=5px 轻驻 100ms 丝滑唤醒；
/// - 78% 舒展高度 + 8.5px 有机呼吸波幅 + 局部 LCA 多星聚合 + C1 并流光丝流光。
/// </summary>
public sealed class FluidWaveRenderer : IOverlayRenderer
{
    private const int VisibleSlots = 6;
    private const float SideTopSafeZone = 86f;
    private const float SideBottomSafeZone = 54f;
    private const float EdgeWakeBandPx = 5f;
    private const float EdgeWakeDwellSec = 0.025f; // 极速 25ms 轻触唤醒，兼顾防误触与丝滑跟手

    private sealed class Spring
    {
        public float Val;
        public float Vel;
        public float Target;

        public void Step(float stiffness, float damping, float dt)
        {
            var force = (Target - Val) * stiffness;
            Vel = (Vel + force * dt) * MathF.Exp(-damping * dt);
            Val += Vel * dt;
        }
    }

    private sealed class Ripple
    {
        public float Origin;
        public float Radius;
        public float Speed = 0.95f;
        public float Strength;
        public float Alpha = 1f;
    }

    private sealed class NodeVisual
    {
        public float X;
        public float Y;
        public float Alpha;
    }

    private sealed record LayoutEntry(WaveNode Node, int Index, float X, float Y, float EdgeFade);

    private sealed record HitRect(
        float X,
        float Y,
        float W,
        float H,
        string TargetPath,
        string Label,
        string Kind,
        int BranchIndex);

    private static readonly float[] PrimePeriods = { 3.1f, 4.4f, 5.7f, 3.8f, 4.9f };
    private static readonly float[] PrimeOffsets = { 0.12f, 0.56f, 0.84f, 0.35f, 0.72f };
    private static readonly float[] SegGradientStops = { 0f, 0.10f, 0.23f, 0.36f, 0.50f, 0.64f, 0.77f, 0.90f, 1f };

    private readonly SKTypeface _tfRegular;
    private readonly SKTypeface _tfMedium;
    private readonly SKFont _fontMainRegular;
    private readonly SKFont _fontMainActive;
    private readonly SKFont _fontBranch;
    private readonly SKFont _fontCrumb;
    private readonly SKFont _fontSearch;

    private readonly SKPath _wavePath = new();
    private readonly SKPaint _reusePaint = new() { IsAntialias = true };
    private readonly SKPaint _reuseStrokePaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
    private readonly SKPaint _reuseTextPaint = new() { IsAntialias = true };
    private readonly SKPaint _waveGlowPaint;
    private readonly SKMaskFilter _waveGlowFilter;

    private IReadOnlyList<WaveNode> _nodes = Array.Empty<WaveNode>();
    private readonly Dictionary<string, NodeVisual> _visuals = new(StringComparer.Ordinal);
    private readonly List<Ripple> _ripples = new();
    private readonly List<HitRect> _activeHitRects = new();
    private List<LayoutEntry> _lastLayout = new();

    private readonly Spring _expandSpring = new();
    private readonly Spring _crestSpring = new() { Val = 300f, Target = 300f };
    private readonly Spring _crestAmpSpring = new();
    private readonly Spring _scrollSpring = new();
    private readonly Spring _auraReachSpring = new() { Val = 230f, Target = 230f }; // 随当前展开路径/支脉真实长度平滑自适应伸展的光晕范围

    // 7 段实时背景折射颜色（当前值与目标值平滑液态插值）
    private bool _useAdaptiveGradient;
    private readonly SKColor[] _curSeg0 = new SKColor[BackdropLuminanceSampler.SegmentCount];
    private readonly SKColor[] _tgtSeg0 = new SKColor[BackdropLuminanceSampler.SegmentCount];
    private readonly SKColor[] _curSeg1 = new SKColor[BackdropLuminanceSampler.SegmentCount];
    private readonly SKColor[] _tgtSeg1 = new SKColor[BackdropLuminanceSampler.SegmentCount];
    private readonly SKColor[] _curGlow = new SKColor[BackdropLuminanceSampler.SegmentCount];
    private readonly SKColor[] _tgtGlow = new SKColor[BackdropLuminanceSampler.SegmentCount];
    private bool _adaptiveInitialized;

    private float _mouseX = -999f;
    private float _mouseY = -999f;
    private bool _mouseInside;
    private bool _draggingFile;
    private bool _mouseButtonDown;
    private float _edgeDwellSeconds;

    private string? _activeKey;
    private float _branchOpenAnim;
    private HitRect? _hoveredHit;
    private string _whisperText = string.Empty;
    private float _whisperAlpha;

    private float _time;
    private float _lastW = 500f;
    private float _lastH = 900f;
    private float _darkFactor = 1f;

    public DockEdge Dock { get; set; } = DockEdge.Right;
    public bool IsDarkTheme { get; set; } = true;
    public WavePaletteKind Palette { get; set; } = WavePaletteKind.MoonSilver;
    public BranchStyleKind BranchStyle { get; set; } = BranchStyleKind.SilkFilament;

    public string SearchQuery { get; private set; } = string.Empty;
    public bool IsExpanded => _expandSpring.Val > 0.25f;
    public bool IsCursorInWaveArea { get; private set; }
    public bool WantsPointerCursor => _hoveredHit != null || _activeKey != null;
    public bool HasActiveAnimation =>
        _ripples.Count > 0 ||
        _whisperAlpha > 0.01f ||
        _edgeDwellSeconds > 0f ||
        MathF.Abs(_expandSpring.Target - _expandSpring.Val) > 0.008f ||
        MathF.Abs(_expandSpring.Vel) > 0.03f ||
        MathF.Abs(_scrollSpring.Target - _scrollSpring.Val) > 0.008f ||
        MathF.Abs(_auraReachSpring.Target - _auraReachSpring.Val) > 1.5f ||
        MathF.Abs((IsDarkTheme ? 1f : 0f) - _darkFactor) > 0.01f;

    public FluidWaveRenderer()
    {
        _tfRegular = SKTypeface.FromFamilyName("Microsoft YaHei UI", SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)
                     ?? SKTypeface.Default;
        _tfMedium = SKTypeface.FromFamilyName("Microsoft YaHei UI", SKFontStyleWeight.Medium, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)
                    ?? _tfRegular;

        _fontMainRegular = CreateFont(_tfRegular, 13f);
        _fontMainActive = CreateFont(_tfMedium, 13f);
        _fontBranch = CreateFont(_tfRegular, 12f);
        _fontCrumb = CreateFont(_tfRegular, 12f);
        _fontSearch = CreateFont(_tfMedium, 14f);

        _waveGlowFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 5.5f);
        _waveGlowPaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
            StrokeCap = SKStrokeCap.Round,
            StrokeWidth = 4.2f,
            MaskFilter = _waveGlowFilter
        };
    }

    private static SKFont CreateFont(SKTypeface tf, float size) => new(tf, size)
    {
        Subpixel = true,
        Edging = SKFontEdging.SubpixelAntialias,
        Hinting = SKFontHinting.Normal
    };

    public void SetNodes(IReadOnlyList<WaveNode> nodes)
    {
        _nodes = nodes;
        var maxScroll = Math.Max(0, _nodes.Count - VisibleSlots);
        _scrollSpring.Target = Math.Clamp(_scrollSpring.Target, 0f, maxScroll);
        if (_activeKey != null && !_nodes.Any(n => n.Key == _activeKey))
        {
            _activeKey = null;
            _branchOpenAnim = 0f;
        }
    }

    public void SetAdaptiveBackdrop(SKColor[]? segLine0, SKColor[]? segLine1, SKColor[]? segGlow)
    {
        if (segLine0 == null || segLine1 == null || segGlow == null ||
            segLine0.Length != BackdropLuminanceSampler.SegmentCount)
        {
            _useAdaptiveGradient = false;
            return;
        }

        _useAdaptiveGradient = true;
        for (var i = 0; i < BackdropLuminanceSampler.SegmentCount; i++)
        {
            _tgtSeg0[i] = segLine0[i];
            _tgtSeg1[i] = segLine1[i];
            _tgtGlow[i] = segGlow[i];
            if (!_adaptiveInitialized)
            {
                _curSeg0[i] = segLine0[i];
                _curSeg1[i] = segLine1[i];
                _curGlow[i] = segGlow[i];
            }
        }
        _adaptiveInitialized = true;
    }

    public void UpdatePointer(float x, float y, bool insideWindow, bool draggingFile, bool mouseButtonDown)
    {
        _mouseX = x;
        _mouseY = y;
        _mouseInside = insideWindow;
        _draggingFile = draggingFile;
        _mouseButtonDown = mouseButtonDown;
    }

    public void HandleWheel(int delta)
    {
        if (_expandSpring.Val < 0.2f || _nodes.Count <= VisibleSlots) return;
        var step = delta < 0 ? 1f : -1f;
        var maxScroll = Math.Max(0, _nodes.Count - VisibleSlots);
        _scrollSpring.Target = Math.Clamp(_scrollSpring.Target + step, 0f, maxScroll);
        _activeKey = null;
        _branchOpenAnim = 0f;
    }

    public string? HandleLeftClick()
    {
        var ratio = Dock == DockEdge.Bottom
            ? _mouseX / Math.Max(1f, _lastW)
            : _mouseY / Math.Max(1f, _lastH);

        if (_hoveredHit != null)
        {
            var path = _hoveredHit.TargetPath;
            TriggerRipple(ratio, 1.35f);
            ShowWhisper($"→ {path}");
            ClearInteractionAfterJump();
            return path;
        }

        if (_activeKey != null)
        {
            var node = _nodes.FirstOrDefault(n => n.Key == _activeKey);
            if (node != null)
            {
                var path = node.IsCluster && node.Branches.Count > 0 ? node.Branches[0].FullPath : node.RootPath;
                TriggerRipple(ratio, 1.35f);
                ShowWhisper($"→ {path}");
                ClearInteractionAfterJump();
                return path;
            }
        }

        return null;
    }

    public WaveNode? HandleRightClick()
    {
        if (_activeKey == null) return null;
        var node = _nodes.FirstOrDefault(n => n.Key == _activeKey);
        if (node == null) return null;
        var ratio = Dock == DockEdge.Bottom
            ? _mouseX / Math.Max(1f, _lastW)
            : _mouseY / Math.Max(1f, _lastH);
        TriggerRipple(ratio, 0.85f);
        return node;
    }

    public string? HandleFileDrop(string[] filePaths)
    {
        if (filePaths.Length == 0) return null;
        var ratio = Dock == DockEdge.Bottom
            ? _mouseX / Math.Max(1f, _lastW)
            : _mouseY / Math.Max(1f, _lastH);
        var dest = _hoveredHit?.TargetPath
                   ?? _nodes.FirstOrDefault(n => n.Key == _activeKey)?.Branches.FirstOrDefault()?.FullPath
                   ?? _nodes.FirstOrDefault()?.RootPath;
        if (!string.IsNullOrEmpty(dest))
        {
            TriggerRipple(ratio, 1.6f);
            var name = Path.GetFileName(filePaths[0]);
            ShowWhisper($"已归档 {name} → {dest}");
        }
        return dest;
    }

    public void TriggerRipple(float originRatio = 0.5f, float strength = 1.0f)
    {
        _ripples.Add(new Ripple
        {
            Origin = Math.Clamp(originRatio, 0.05f, 0.95f),
            Strength = strength
        });
    }

    public void ShowWhisper(string message)
    {
        _whisperText = message;
        _whisperAlpha = 1.9f;
    }

    public void AppendSearchChar(char ch)
    {
        SearchQuery += ch;
        _activeKey = null;
        _branchOpenAnim = 0f;
        _scrollSpring.Target = 0f;
    }

    public void BackspaceSearch()
    {
        if (SearchQuery.Length > 0) SearchQuery = SearchQuery[..^1];
    }

    public void ClearSearch()
    {
        SearchQuery = string.Empty;
        _activeKey = null;
        _branchOpenAnim = 0f;
        _expandSpring.Target = 0f;
        _edgeDwellSeconds = 0f;
    }

    public string? ConfirmSearchSelection()
    {
        var node = _nodes.FirstOrDefault(n => n.Key == _activeKey) ?? _nodes.FirstOrDefault();
        if (node == null) return null;
        var path = node.Branches.FirstOrDefault()?.FullPath ?? node.RootPath;
        TriggerRipple(0.5f, 1.3f);
        ShowWhisper($"→ {path}");
        ClearInteractionAfterJump();
        return path;
    }

    private void ClearInteractionAfterJump()
    {
        SearchQuery = string.Empty;
        _activeKey = null;
        _branchOpenAnim = 0f;
        _expandSpring.Target = 0f;
        _edgeDwellSeconds = 0f;
    }

    /// <summary>
    /// 选择性鼠标穿透核心：
    /// - 休眠态：100% 全穿透（零滚动条冲突）；
    /// - 展开态：整个「光波主轴 + 当前支脉/面包屑的完整包围盒（含行间空隙与光丝区）」全部关闭穿透，
    ///   防止鼠标在支脉范围内移动时穿透误触或点亮底层窗口背景！
    /// </summary>
    public bool IsPointInteractive(float x, float y, float width, float height)
    {
        if (x < 0 || y < 0 || x > width || y > height) return false;

        // 休眠态：全穿透（仅在拖文件经过边缘时允许接管拖放）
        if (_expandSpring.Val < 0.08f && string.IsNullOrEmpty(SearchQuery))
        {
            if (!_draggingFile) return false;
            return Dock switch
            {
                DockEdge.Right => x >= width - 16f && y >= SideTopSafeZone && y <= height - SideBottomSafeZone,
                DockEdge.Left => x <= 16f && y >= SideTopSafeZone && y <= height - SideBottomSafeZone,
                _ => y >= height - 16f
            };
        }

        // 展开态 1：若当前有展开支脉/面包屑，用整体连续包围盒彻底罩住（包括行间空隙与光丝桥接区），绝不漏穿透到底层！
        if (_activeKey != null && _activeHitRects.Count > 0)
        {
            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            foreach (var hr in _activeHitRects)
            {
                minX = Math.Min(minX, hr.X - 32f);
                maxX = Math.Max(maxX, hr.X + hr.W + 32f);
                minY = Math.Min(minY, hr.Y - 24f);
                maxY = Math.Max(maxY, hr.Y + hr.H + 24f);
            }

            // 将包围盒一路延展衔接到停靠边缘，把光丝过渡区与主节点完全连成一整块实心防穿透区
            if (Dock == DockEdge.Right) maxX = width;
            else if (Dock == DockEdge.Left) minX = 0f;
            else maxY = height;

            if (x >= minX && x <= maxX && y >= minY && y <= maxY)
            {
                return true;
            }
        }

        // 展开态 2：主光波与节点轴线区
        return Dock switch
        {
            DockEdge.Right => x >= width - 195f,
            DockEdge.Left => x <= 195f,
            _ => y >= height - 145f
        };
    }

    public void Step(float dt, float width, float height)
    {
        dt = Math.Clamp(dt, 0.001f, 0.05f);
        _time += dt;
        _lastW = width;
        _lastH = height;

        var targetDark = IsDarkTheme ? 1f : 0f;
        _darkFactor += (targetDark - _darkFactor) * (1f - MathF.Exp(-6.0f * dt));

        // 7 段背景折射颜色液态平滑过渡（滚动网页或切软件时如水彩般柔缓晕染）
        if (_useAdaptiveGradient && _adaptiveInitialized)
        {
            var cLerp = 1f - MathF.Exp(-4.8f * dt);
            for (var i = 0; i < BackdropLuminanceSampler.SegmentCount; i++)
            {
                _curSeg0[i] = LerpColor(_curSeg0[i], _tgtSeg0[i], cLerp);
                _curSeg1[i] = LerpColor(_curSeg1[i], _tgtSeg1[i], cLerp);
                _curGlow[i] = LerpColor(_curGlow[i], _tgtGlow[i], cLerp);
            }
        }

        _expandSpring.Step(120f, 14f, dt);
        _crestSpring.Step(155f, 16f, dt);
        _crestAmpSpring.Step(110f, 13f, dt);
        _scrollSpring.Step(150f, 17f, dt);

        // 根据当前展开支脉/面包屑的实际文字边界动态计算光晕伸展目标，平滑跟随路径长度
        _auraReachSpring.Target = ComputeDesiredAuraReach(width, height);
        _auraReachSpring.Step(110f, 16f, dt);

        _lastLayout = ComputeNodeLayout(width, height);
        UpdateInteraction(_lastLayout, width, height, dt);

        for (var i = _ripples.Count - 1; i >= 0; i--)
        {
            var r = _ripples[i];
            r.Radius += r.Speed * dt;
            r.Alpha -= 0.72f * dt;
            if (r.Alpha <= 0f) _ripples.RemoveAt(i);
        }

        if (_whisperAlpha > 0f) _whisperAlpha = Math.Max(0f, _whisperAlpha - dt * 0.72f);
    }

    private float ComputeDesiredAuraReach(float width, float height)
    {
        if (Dock == DockEdge.Bottom)
        {
            if (_activeKey != null && _activeHitRects.Count > 0)
            {
                var topMost = _activeHitRects.Min(h => h.Y);
                return Math.Clamp(height - topMost + 64f, 175f, height);
            }
            return 165f;
        }

        // 左/右侧停靠：无支脉展开时轻巧 230px；有支脉/面包屑时自动延展包住最远端文字 + 72px 柔和羽化边距
        if (_activeKey != null && _activeHitRects.Count > 0)
        {
            if (Dock == DockEdge.Right)
            {
                var leftMost = _activeHitRects.Min(h => h.X);
                return Math.Clamp(width - leftMost + 78f, 240f, width);
            }
            else
            {
                var rightMost = _activeHitRects.Max(h => h.X + h.W);
                return Math.Clamp(rightMost + 78f, 240f, width);
            }
        }
        return 230f;
    }

    public void Render(SKCanvas canvas, float width, float height)
    {
        canvas.Clear(SKColors.Transparent);
        if (width < 20f || height < 20f) return;

        var pal = WavePalettes.Lerp(
            WavePalettes.Get(Palette, dark: false),
            WavePalettes.Get(Palette, dark: true),
            _darkFactor);
        var exp = Math.Clamp(_expandSpring.Val, 0f, 1.15f);

        if (exp > 0.01f) DrawAmbientAura(canvas, pal, exp, width, height);
        DrawFluidWaves(canvas, pal, exp, width, height);

        _activeHitRects.Clear();
        if (exp > 0.04f)
        {
            DrawMainNodes(canvas, _lastLayout, pal, exp, width, height);
            DrawScrollHint(canvas, pal, exp, width, height);

            if (_activeKey != null && _branchOpenAnim > 0.05f)
            {
                var activeEntry = _lastLayout.FirstOrDefault(l => l.Node.Key == _activeKey);
                if (activeEntry != null && activeEntry.EdgeFade > 0.2f)
                {
                    DrawSubBranchesOrBreadcrumbs(canvas, activeEntry, pal, exp * EaseOutCubic(_branchOpenAnim), width, height);
                }
            }
        }

        if (!string.IsNullOrEmpty(SearchQuery) && exp > 0.1f) DrawFloatingSearch(canvas, pal, exp, width, height);
        if (_whisperAlpha > 0.01f) DrawWhisper(canvas, pal, width, height);
    }

    private List<LayoutEntry> ComputeNodeLayout(float width, float height)
    {
        var count = _nodes.Count;
        var list = new List<LayoutEntry>(count);
        if (count == 0) return list;

        var shown = Math.Min(count, VisibleSlots);

        if (Dock == DockEdge.Bottom)
        {
            var slotGap = Math.Min(156f, (width - 180f) / Math.Max(1, shown - 1));
            var totalSpan = (shown - 1) * slotGap;
            var leftAnchor = shown == 1 ? width * 0.5f : (width - totalSpan) * 0.5f;
            var baseY = height - 62f;

            for (var i = 0; i < count; i++)
            {
                var relSlot = i - _scrollSpring.Val;
                var x = shown == 1 ? width * 0.5f : leftAnchor + relSlot * slotGap;
                list.Add(new LayoutEntry(_nodes[i], i, x, baseY, ComputeEdgeFade(relSlot)));
            }
        }
        else
        {
            var slotGap = Math.Min(72f, (height - 170f) / Math.Max(1, shown - 1));
            var totalSpan = (shown - 1) * slotGap;
            var topAnchor = shown == 1 ? height * 0.52f : (height - totalSpan) * 0.52f;
            var baseX = Dock == DockEdge.Right ? width - 64f : 64f;

            for (var i = 0; i < count; i++)
            {
                var relSlot = i - _scrollSpring.Val;
                var y = shown == 1 ? height * 0.52f : topAnchor + relSlot * slotGap;
                list.Add(new LayoutEntry(_nodes[i], i, baseX, y, ComputeEdgeFade(relSlot)));
            }
        }

        return list;
    }

    private static float ComputeEdgeFade(float relSlot)
    {
        if (relSlot < 0f) return Math.Max(0f, 1f + relSlot * 1.35f);
        if (relSlot > VisibleSlots - 1) return Math.Max(0f, 1f - (relSlot - (VisibleSlots - 1)) * 1.35f);
        return 1f;
    }

    private void UpdateInteraction(List<LayoutEntry> layout, float width, float height, float dt)
    {
        var hasOpenBranch = _activeKey != null && _expandSpring.Val > 0.2f;
        var isExpanded = _expandSpring.Val > 0.12f;
        var shouldStayOpen = false;

        if (!string.IsNullOrEmpty(SearchQuery))
        {
            shouldStayOpen = true;
        }
        else if (isExpanded)
        {
            // 已展开状态：在光波主轴或已展开支脉完整包围盒内顺滑保持展开（不再受固定 480px 限制）
            if (_mouseInside || _draggingFile)
            {
                shouldStayOpen = IsPointInteractive(_mouseX, _mouseY, width, height);
            }
            if (!shouldStayOpen) _edgeDwellSeconds = 0f;
        }
        else
        {
            // 休眠态唤醒判定：必须「贴死物理边缘 <=5px + 左键未按下（绝不干扰拖动滚动条）+ 避开右上角安全区 + 轻驻 100ms」
            var atPhysicalEdge = false;
            if (_mouseInside && (!_mouseButtonDown || _draggingFile))
            {
                atPhysicalEdge = Dock switch
                {
                    DockEdge.Right => _mouseX >= width - EdgeWakeBandPx && _mouseX <= width + 2f &&
                                      _mouseY >= SideTopSafeZone && _mouseY <= height - SideBottomSafeZone,
                    DockEdge.Left => _mouseX <= EdgeWakeBandPx && _mouseX >= -2f &&
                                     _mouseY >= SideTopSafeZone && _mouseY <= height - SideBottomSafeZone,
                    _ => _mouseY >= height - EdgeWakeBandPx && _mouseY <= height + 2f &&
                         _mouseX >= width * 0.10f && _mouseX <= width * 0.90f
                };
            }

            if (atPhysicalEdge)
            {
                _edgeDwellSeconds += dt;
                if (_draggingFile || _edgeDwellSeconds >= EdgeWakeDwellSec)
                {
                    shouldStayOpen = true;
                }
            }
            else
            {
                _edgeDwellSeconds = 0f;
            }
        }

        IsCursorInWaveArea = shouldStayOpen;
        _expandSpring.Target = shouldStayOpen ? 1f : 0f;

        _hoveredHit = null;
        var insideBranchCorridor = false;
        var activeEntry = layout.FirstOrDefault(l => l.Node.Key == _activeKey && l.EdgeFade > 0.25f);

        if (hasOpenBranch && shouldStayOpen && activeEntry != null)
        {
            foreach (var hr in _activeHitRects)
            {
                if (_mouseX >= hr.X && _mouseX <= hr.X + hr.W &&
                    _mouseY >= hr.Y && _mouseY <= hr.Y + hr.H)
                {
                    _hoveredHit = hr;
                    insideBranchCorridor = true;
                    break;
                }
            }

            if (!insideBranchCorridor && _activeHitRects.Count > 0)
            {
                var vis = GetVisual(activeEntry.Node.Key, activeEntry.X, activeEntry.Y);
                var labelW = MeasureText(_fontMainActive, activeEntry.Node.Label);
                var onBranchSide = Dock switch
                {
                    DockEdge.Right => _mouseX < vis.X - labelW - 6f,
                    DockEdge.Left => _mouseX > vis.X + labelW + 6f,
                    _ => _mouseY < vis.Y - 16f
                };

                if (onBranchSide)
                {
                    float minX = float.MaxValue, maxX = float.MinValue;
                    float minY = float.MaxValue, maxY = float.MinValue;
                    foreach (var hr in _activeHitRects)
                    {
                        minX = Math.Min(minX, hr.X - 24f);
                        maxX = Math.Max(maxX, hr.X + hr.W + 24f);
                        minY = Math.Min(minY, hr.Y - 18f);
                        maxY = Math.Max(maxY, hr.Y + hr.H + 18f);
                    }
                    if (Dock == DockEdge.Bottom) maxY = Math.Max(maxY, vis.Y - 12f);
                    else if (Dock == DockEdge.Right) maxX = Math.Max(maxX, vis.X - labelW - 4f);
                    else minX = Math.Min(minX, vis.X + labelW + 4f);

                    if (_mouseX >= minX && _mouseX <= maxX && _mouseY >= minY && _mouseY <= maxY)
                    {
                        insideBranchCorridor = true;
                    }
                }
            }
        }

        if (!insideBranchCorridor)
        {
            string? bestKey = null;
            var bestDist = Dock == DockEdge.Bottom ? 76f : 36f;

            if (_expandSpring.Val > 0.15f && shouldStayOpen)
            {
                foreach (var entry in layout)
                {
                    if (entry.EdgeFade < 0.35f) continue;
                    var lw = MeasureText(_fontMainActive, entry.Node.Label);
                    if (Dock == DockEdge.Bottom)
                    {
                        var dx = _mouseX - entry.X;
                        var dy = _mouseY - entry.Y;
                        var d = MathF.Sqrt(dx * dx + dy * dy);
                        if (d < bestDist && _mouseY > height - 140f)
                        {
                            bestDist = d;
                            bestKey = entry.Node.Key;
                        }
                    }
                    else
                    {
                        var inMainCol = Dock == DockEdge.Right
                            ? (_mouseX >= entry.X - lw - 22f && _mouseX <= width)
                            : (_mouseX >= 0 && _mouseX <= entry.X + lw + 22f);
                        var dy = MathF.Abs(_mouseY - entry.Y);
                        if (inMainCol && dy < bestDist)
                        {
                            bestDist = dy;
                            bestKey = entry.Node.Key;
                        }
                    }
                }
            }

            if (bestKey != _activeKey)
            {
                _activeKey = bestKey;
                _branchOpenAnim = 0f;
            }
        }

        if (!shouldStayOpen)
        {
            _activeKey = null;
            _branchOpenAnim = 0f;
        }

        if (_activeKey != null)
        {
            _branchOpenAnim = Math.Min(1f, _branchOpenAnim + dt * 6.5f);
            var ae = layout.FirstOrDefault(l => l.Node.Key == _activeKey);
            if (ae != null)
            {
                _crestSpring.Target = Dock == DockEdge.Bottom ? ae.X : ae.Y;
                _crestAmpSpring.Target = 1.0f;
            }
        }
        else if (shouldStayOpen)
        {
            _crestSpring.Target = Dock == DockEdge.Bottom
                ? Math.Clamp(_mouseX, 40f, Math.Max(40f, width - 40f))
                : Math.Clamp(_mouseY, 40f, Math.Max(40f, height - 40f));
            _crestAmpSpring.Target = 0.5f;
        }
        else
        {
            _crestAmpSpring.Target = 0f;
        }
    }

    private void DrawAmbientAura(SKCanvas canvas, WavePalette pal, float exp, float width, float height)
    {
        // 光晕范围随当前路径/支脉实际长度经弹簧平滑自适应伸展，显式重置 Color = White 杜绝跨帧 Alpha 污染
        var f = Math.Min(1f, exp);
        _reusePaint.Style = SKPaintStyle.Fill;
        _reusePaint.Color = SKColors.White;

        if (Dock == DockEdge.Bottom)
        {
            var band = Math.Clamp(_auraReachSpring.Val, 155f, height);
            using var shader = SKShader.CreateLinearGradient(
                new SKPoint(0, height - band), new SKPoint(0, height),
                new[] { pal.AuraBase.WithAlpha(0), pal.AuraBase.WithAlpha((byte)(108 * f)), pal.AuraBase.WithAlpha((byte)(186 * f)) },
                new[] { 0f, 0.48f, 1f }, SKShaderTileMode.Clamp);
            _reusePaint.Shader = shader;
            canvas.DrawRect(0, height - band, width, band, _reusePaint);
        }
        else
        {
            var cx = Dock == DockEdge.Right ? width + 24f : -24f;
            var cy = height * 0.54f;
            var rx = Math.Clamp(_auraReachSpring.Val + 24f, 230f, width + 24f);
            var ry = Math.Max(220f, height * 0.46f);

            canvas.Save();
            canvas.Translate(cx, cy);
            canvas.Scale(1f, ry / rx);
            using var shader = SKShader.CreateRadialGradient(
                new SKPoint(0, 0),
                rx,
                new[]
                {
                    pal.AuraBase.WithAlpha((byte)(185 * f)),
                    pal.AuraBase.WithAlpha((byte)(132 * f)),
                    pal.AuraBase.WithAlpha((byte)(48 * f)),
                    pal.AuraBase.WithAlpha(0)
                },
                new[] { 0f, 0.44f, 0.76f, 1f },
                SKShaderTileMode.Clamp);
            _reusePaint.Shader = shader;
            canvas.DrawCircle(0, 0, rx, _reusePaint);
            canvas.Restore();
        }
        _reusePaint.Shader = null;
    }

    private float WaveDisplacement(float localU, float globalPosPx, int layerIdx, float exp)
    {
        // 休眠态：8.5px 舒展流动波幅（绕过/浮于 12px 滚动条内缘，一眼看出活体波浪而非直线）
        var speed = 0.90f + layerIdx * 0.25f;
        var freq1 = 2.6f + layerIdx * 0.72f;
        var freq2 = 5.0f - layerIdx * 0.35f;
        var breathAmp = (8.5f - layerIdx * 1.9f) * (1f - 0.35f * exp);

        var y = MathF.Sin(localU * MathF.PI * freq1 + _time * speed + layerIdx * 1.4f) * breathAmp
              + MathF.Sin(localU * MathF.PI * freq2 - _time * speed * 0.72f + layerIdx) * (breathAmp * 0.45f);

        var edgeEnv = MathF.Pow(Math.Max(0f, MathF.Sin(localU * MathF.PI)), 0.75f);
        y *= edgeEnv;

        var dist = (globalPosPx - _crestSpring.Val) / (92f + layerIdx * 24f);
        y += MathF.Exp(-dist * dist) * _crestAmpSpring.Val * (18f - layerIdx * 4.2f) * (0.4f + 0.6f * exp) * MathF.Pow(Math.Max(0f, MathF.Sin(localU * MathF.PI)), 0.4f);

        foreach (var r in _ripples)
        {
            var d = MathF.Abs(localU - r.Origin) - r.Radius;
            y += MathF.Exp(-(d * d) / 0.0024f) * MathF.Sin(d * 50f) * r.Strength * r.Alpha * (14f - layerIdx * 3f) * edgeEnv;
        }

        return y;
    }

    private SKShader CreateWaveSegmentShader(SKPoint start, SKPoint end, int layer, WavePalette pal)
    {
        if (_useAdaptiveGradient && _adaptiveInitialized)
        {
            var src = layer switch
            {
                0 => _curSeg0,
                1 => _curSeg1,
                _ => _curSeg1
            };
            var alphaScale = layer == 2 ? 0.50f : 1.0f;
            var colors = new SKColor[9];
            colors[0] = src[0].WithAlpha(0);
            for (var i = 0; i < 7; i++)
            {
                colors[i + 1] = alphaScale < 0.99f ? WithAlphaFactor(src[i], alphaScale) : src[i];
            }
            colors[8] = src[6].WithAlpha(0);
            return SKShader.CreateLinearGradient(start, end, colors, SegGradientStops, SKShaderTileMode.Clamp);
        }

        var c = layer switch { 0 => pal.Line0, 1 => pal.Line1, _ => pal.Line2 };
        return SKShader.CreateLinearGradient(
            start, end,
            new[] { c.WithAlpha(0), c, c, c.WithAlpha(0) },
            new[] { 0f, 0.14f, 0.86f, 1f },
            SKShaderTileMode.Clamp);
    }

    private SKShader CreateWaveGlowShader(SKPoint start, SKPoint end, WavePalette pal)
    {
        if (_useAdaptiveGradient && _adaptiveInitialized)
        {
            var colors = new SKColor[9];
            colors[0] = _curGlow[0].WithAlpha(0);
            for (var i = 0; i < 7; i++) colors[i + 1] = _curGlow[i];
            colors[8] = _curGlow[6].WithAlpha(0);
            return SKShader.CreateLinearGradient(start, end, colors, SegGradientStops, SKShaderTileMode.Clamp);
        }
        return SKShader.CreateLinearGradient(
            start, end,
            new[] { pal.Glow.WithAlpha(0), pal.Glow, pal.Glow, pal.Glow.WithAlpha(0) },
            new[] { 0f, 0.14f, 0.86f, 1f },
            SKShaderTileMode.Clamp);
    }

    private void DrawFluidWaves(SKCanvas canvas, WavePalette pal, float exp, float width, float height)
    {
        const int steps = 116;
        var axisLen = Dock == DockEdge.Bottom ? width : height;

        // 休眠态 78% 舒展高度（避开右上角 86px 与右下角 54px），展开时延展至 90%
        var spanFraction = 0.78f + 0.12f * Math.Clamp(exp, 0f, 1f);
        var spanPx = axisLen * spanFraction;
        float startPx, endPx;

        if (Dock == DockEdge.Bottom)
        {
            startPx = (axisLen - spanPx) * 0.5f;
            endPx = startPx + spanPx;
        }
        else
        {
            var topGuard = SideTopSafeZone * (1f - 0.55f * Math.Clamp(exp, 0f, 1f));
            var botGuard = SideBottomSafeZone * (1f - 0.55f * Math.Clamp(exp, 0f, 1f));
            startPx = Math.Max(topGuard, (height - spanPx) * 0.5f + 12f);
            endPx = Math.Min(height - botGuard, startPx + spanPx);
            if (endPx - startPx < 120f)
            {
                startPx = 0f;
                endPx = height;
            }
        }

        var actualSpan = Math.Max(1f, endPx - startPx);
        var gradStart = Dock == DockEdge.Bottom ? new SKPoint(startPx, 0) : new SKPoint(0, startPx);
        var gradEnd = Dock == DockEdge.Bottom ? new SKPoint(endPx, 0) : new SKPoint(0, endPx);

        for (var layer = 2; layer >= 0; layer--)
        {
            _wavePath.Reset();
            // 适当内收 13px（不再贴死在滚动条下），配合 8.5px 呼吸幅度，优雅浮于滚动条内缘
            var inward = 13f + exp * 16f + layer * 2.8f;

            for (var i = 0; i <= steps; i++)
            {
                var localU = (float)i / steps;
                var posPx = startPx + localU * actualSpan;
                var disp = WaveDisplacement(localU, posPx, layer, exp);
                float px, py;
                if (Dock == DockEdge.Bottom)
                {
                    px = posPx;
                    py = height - inward - disp;
                }
                else if (Dock == DockEdge.Right)
                {
                    py = posPx;
                    px = width - inward - disp;
                }
                else
                {
                    py = posPx;
                    px = inward + disp;
                }
                if (i == 0) _wavePath.MoveTo(px, py);
                else _wavePath.LineTo(px, py);
            }

            if (layer == 0)
            {
                using var glowShader = CreateWaveGlowShader(gradStart, gradEnd, pal);
                _waveGlowPaint.Color = SKColors.White;
                _waveGlowPaint.Shader = glowShader;
                canvas.DrawPath(_wavePath, _waveGlowPaint);
                _waveGlowPaint.Shader = null;
            }

            using var strokeGrad = CreateWaveSegmentShader(gradStart, gradEnd, layer, pal);
            _reuseStrokePaint.Color = SKColors.White; // 必须重置 Alpha=255，防止被上一帧脉冲/下划线污染导致光波突然变淡或闪烁
            _reuseStrokePaint.Shader = strokeGrad;
            _reuseStrokePaint.StrokeWidth = layer == 0 ? (1.75f + exp * 0.35f) : (1.15f - layer * 0.15f);
            canvas.DrawPath(_wavePath, _reuseStrokePaint);
            _reuseStrokePaint.Shader = null;

            // 主光波外缘极淡丝绸雾气
            if (layer == 0)
            {
                var fogCol = _useAdaptiveGradient && _adaptiveInitialized
                    ? WithAlphaFactor(_curSeg1[3], 0.50f)
                    : pal.Line2;

                _reusePaint.Style = SKPaintStyle.Fill;
                _reusePaint.Color = SKColors.White;
                if (Dock == DockEdge.Bottom)
                {
                    _wavePath.LineTo(endPx, height);
                    _wavePath.LineTo(startPx, height);
                    _wavePath.Close();
                    using var fillShader = SKShader.CreateLinearGradient(
                        new SKPoint(0, height - inward - 22f), new SKPoint(0, height),
                        new[] { fogCol, fogCol.WithAlpha(0) }, null, SKShaderTileMode.Clamp);
                    _reusePaint.Shader = fillShader;
                    canvas.DrawPath(_wavePath, _reusePaint);
                    _reusePaint.Shader = null;
                }
                else if (Dock == DockEdge.Right)
                {
                    _wavePath.LineTo(width, endPx);
                    _wavePath.LineTo(width, startPx);
                    _wavePath.Close();
                    using var fillShader = SKShader.CreateLinearGradient(
                        new SKPoint(width - inward - 22f, 0), new SKPoint(width, 0),
                        new[] { fogCol, fogCol.WithAlpha(0) }, null, SKShaderTileMode.Clamp);
                    _reusePaint.Shader = fillShader;
                    canvas.DrawPath(_wavePath, _reusePaint);
                    _reusePaint.Shader = null;
                }
                else
                {
                    _wavePath.LineTo(0, endPx);
                    _wavePath.LineTo(0, startPx);
                    _wavePath.Close();
                    using var fillShader = SKShader.CreateLinearGradient(
                        new SKPoint(inward + 22f, 0), new SKPoint(0, 0),
                        new[] { fogCol, fogCol.WithAlpha(0) }, null, SKShaderTileMode.Clamp);
                    _reusePaint.Shader = fillShader;
                    canvas.DrawPath(_wavePath, _reusePaint);
                    _reusePaint.Shader = null;
                }
            }
        }
    }

    private void DrawMainNodes(SKCanvas canvas, List<LayoutEntry> layout, WavePalette pal, float exp, float width, float height)
    {
        if (layout.Count == 0)
        {
            var c = WithAlphaFactor(pal.Muted, Math.Min(1f, exp));
            if (Dock == DockEdge.Bottom)
                DrawTextAligned(canvas, "没有匹配的路径 — 按 Esc 清空", width * 0.5f, height - 62f, _fontMainRegular, c, SKTextAlign.Center);
            else if (Dock == DockEdge.Right)
                DrawTextAligned(canvas, "无匹配路径", width - 64f, height * 0.5f, _fontMainRegular, c, SKTextAlign.Right);
            else
                DrawTextAligned(canvas, "无匹配路径", 64f, height * 0.5f, _fontMainRegular, c, SKTextAlign.Left);
            return;
        }

        const float lerp = 0.24f;
        foreach (var entry in layout)
        {
            if (entry.EdgeFade <= 0.02f) continue;

            var isActive = entry.Node.Key == _activeKey;
            var targetX = Dock switch
            {
                DockEdge.Right => entry.X - (isActive ? 10f : 0f),
                DockEdge.Left => entry.X + (isActive ? 10f : 0f),
                _ => entry.X
            };
            var targetY = Dock == DockEdge.Bottom ? entry.Y - (isActive ? 10f : 0f) : entry.Y;

            var vis = GetVisual(entry.Node.Key, targetX, targetY + (Dock == DockEdge.Bottom ? 14f : 0f));
            vis.X += (targetX - vis.X) * lerp;
            vis.Y += (targetY - vis.Y) * lerp;

            var dimOthers = _activeKey != null && !isActive ? 0.36f : 1.0f;
            var targetAlpha = Math.Min(1f, exp) * entry.EdgeFade * dimOthers;
            vis.Alpha += (targetAlpha - vis.Alpha) * lerp;
            var alpha = Math.Clamp(vis.Alpha, 0f, 1f);

            var dotBaseX = Dock switch
            {
                DockEdge.Right => vis.X + 16f,
                DockEdge.Left => vis.X - 16f,
                _ => vis.X
            };
            var dotBaseY = Dock == DockEdge.Bottom ? vis.Y + 18f : vis.Y;
            var dotCount = entry.Node.IsCluster ? Math.Min(3, entry.Node.Branches.Count) : 1;
            var dotColor = WithAlphaFactor(entry.Node.IsFavorite ? pal.Favorite : pal.Accent, alpha);

            _reusePaint.Style = SKPaintStyle.Fill;
            _reusePaint.Shader = null;
            _reusePaint.Color = dotColor;
            for (var d = 0; d < dotCount; d++)
            {
                var spread = (d - (dotCount - 1) * 0.5f) * 7.2f;
                var dx = Dock == DockEdge.Bottom ? dotBaseX + spread : dotBaseX;
                var dy = Dock == DockEdge.Bottom ? dotBaseY : dotBaseY + spread;
                canvas.DrawCircle(dx, dy, isActive ? 2.8f : 1.95f, _reusePaint);
            }

            var font = isActive ? _fontMainActive : _fontMainRegular;
            var textColor = WithAlphaFactor(isActive ? pal.Accent : pal.Muted, alpha);
            var align = Dock switch
            {
                DockEdge.Right => SKTextAlign.Right,
                DockEdge.Left => SKTextAlign.Left,
                _ => SKTextAlign.Center
            };
            DrawTextAligned(canvas, entry.Node.Label, vis.X, vis.Y, font, textColor, align);

            if (entry.Node.IsCluster && Dock == DockEdge.Bottom)
            {
                var w = MeasureText(font, entry.Node.Label);
                DrawTextAligned(canvas, $"·{entry.Node.Branches.Count}", vis.X + w * 0.5f + 4f, vis.Y - 2f, _fontCrumb, WithAlphaFactor(pal.Muted, alpha), SKTextAlign.Left);
            }
        }
    }

    private void DrawSubBranchesOrBreadcrumbs(SKCanvas canvas, LayoutEntry entry, WavePalette pal, float alpha, float width, float height)
    {
        var node = entry.Node;
        var vis = GetVisual(node.Key, entry.X, entry.Y);
        var a = Math.Clamp(alpha, 0f, 1f);

        if (Dock == DockEdge.Bottom)
        {
            var anchorX = Math.Clamp(vis.X, 120f, Math.Max(120f, width - 120f));
            var alignLeftSide = anchorX > width * 0.62f;
            var baseY = vis.Y - 14f;

            if (node.IsCluster)
            {
                var count = node.Branches.Count;
                var rootY = baseY - 26f;
                var dir = alignLeftSide ? -1f : 1f;

                DrawClickableSegments(canvas, node.RootParts, anchorX, rootY - count * 26f - 10f, pal, a, SKTextAlign.Center, true, width);

                var tips = new List<SKPoint>(count);
                var hoveredBi = _hoveredHit?.Kind == "branch" ? _hoveredHit.BranchIndex : -1;

                for (var bi = 0; bi < count; bi++)
                {
                    var by = rootY - bi * 26f;
                    var slideY = by + (1f - a) * 8f;
                    var tipX = anchorX + dir * (22f + (bi % 2) * 8f);
                    tips.Add(new SKPoint(tipX, slideY));
                    DrawBranchRow(canvas, node.RootParts, node.Branches[bi], BranchStyle == BranchStyleKind.SilkFilament ? tipX : anchorX, slideY, pal, a, bi, alignLeftSide, showTime: true);
                }

                if (BranchStyle == BranchStyleKind.SilkFilament)
                    DrawSilkFilaments(canvas, new SKPoint(anchorX, baseY + 2f), tips, hoveredBi, a, pal, DockEdge.Bottom);
            }
            else
            {
                DrawClickableSegments(canvas, node.RootParts, anchorX, baseY - 14f + (1f - a) * 8f, pal, a, SKTextAlign.Center, false, width);
            }
        }
        else if (Dock == DockEdge.Right)
        {
            var labelW = MeasureText(_fontMainActive, node.Label);
            var stemStartX = vis.X - labelW - 12f;
            var tendrilGap = BranchStyle == BranchStyleKind.SilkFilament ? 76f : 22f;
            var rightEdgeX = stemStartX - tendrilGap;
            var anchorY = Math.Clamp(vis.Y, 96f, Math.Max(96f, height - 68f));

            if (node.IsCluster)
            {
                var count = node.Branches.Count;
                var rowGap = BranchStyle == BranchStyleKind.SilkFilament ? 30f : 26f;
                var startY = anchorY - ((count - 1) * rowGap) * 0.5f;

                DrawClickableSegments(canvas, node.RootParts, rightEdgeX + (1f - a) * 8f, startY - 26f, pal, a, SKTextAlign.Right, true, width);

                var tips = new List<SKPoint>(count);
                var hoveredBi = _hoveredHit?.Kind == "branch" ? _hoveredHit.BranchIndex : -1;

                for (var bi = 0; bi < count; bi++)
                {
                    var by = startY + bi * rowGap;
                    var normOffset = count > 1 ? ((float)bi / (count - 1)) * 2f - 1f : 0f;
                    var arcOffset = BranchStyle == BranchStyleKind.SilkFilament ? (1f - normOffset * normOffset) * 14f : 0f;
                    var bx = rightEdgeX - arcOffset + (1f - a) * 10f;
                    tips.Add(new SKPoint(bx + 10f, by));
                    DrawBranchRow(canvas, node.RootParts, node.Branches[bi], bx + 10f, by, pal, a, bi, alignRight: true, showTime: false);
                }

                if (BranchStyle == BranchStyleKind.SilkFilament)
                    DrawSilkFilaments(canvas, new SKPoint(stemStartX, vis.Y), tips, hoveredBi, a, pal, DockEdge.Right);
            }
            else
            {
                var parentParts = node.RootParts.Length > 1 ? node.RootParts[..^1] : Array.Empty<string>();
                if (parentParts.Length > 0)
                    DrawClickableSegments(canvas, parentParts, stemStartX - 10f + (1f - a) * 8f, vis.Y, pal, a, SKTextAlign.Right, false, width, trailingSep: true);
            }
        }
        else // DockEdge.Left
        {
            var labelW = MeasureText(_fontMainActive, node.Label);
            var stemStartX = vis.X + labelW + 12f;
            var tendrilGap = BranchStyle == BranchStyleKind.SilkFilament ? 76f : 22f;
            var leftEdgeX = stemStartX + tendrilGap;
            var anchorY = Math.Clamp(vis.Y, 96f, Math.Max(96f, height - 68f));

            if (node.IsCluster)
            {
                var count = node.Branches.Count;
                var rowGap = BranchStyle == BranchStyleKind.SilkFilament ? 30f : 26f;
                var startY = anchorY - ((count - 1) * rowGap) * 0.5f;

                DrawClickableSegments(canvas, node.RootParts, leftEdgeX - (1f - a) * 8f, startY - 26f, pal, a, SKTextAlign.Left, true, width);

                var tips = new List<SKPoint>(count);
                var hoveredBi = _hoveredHit?.Kind == "branch" ? _hoveredHit.BranchIndex : -1;

                for (var bi = 0; bi < count; bi++)
                {
                    var by = startY + bi * rowGap;
                    var normOffset = count > 1 ? ((float)bi / (count - 1)) * 2f - 1f : 0f;
                    var arcOffset = BranchStyle == BranchStyleKind.SilkFilament ? (1f - normOffset * normOffset) * 14f : 0f;
                    var bx = leftEdgeX + arcOffset - (1f - a) * 10f;
                    tips.Add(new SKPoint(bx - 10f, by));
                    DrawBranchRow(canvas, node.RootParts, node.Branches[bi], bx - 10f, by, pal, a, bi, alignRight: false, showTime: false);
                }

                if (BranchStyle == BranchStyleKind.SilkFilament)
                    DrawSilkFilaments(canvas, new SKPoint(stemStartX, vis.Y), tips, hoveredBi, a, pal, DockEdge.Left);
            }
            else
            {
                var parentParts = node.RootParts.Length > 1 ? node.RootParts[..^1] : Array.Empty<string>();
                if (parentParts.Length > 0)
                    DrawClickableSegments(canvas, parentParts, stemStartX + 10f - (1f - a) * 8f, vis.Y, pal, a, SKTextAlign.Left, false, width, leadingSep: true);
            }
        }
    }

    private void DrawSilkFilaments(SKCanvas canvas, SKPoint rootPt, List<SKPoint> tips, int hoveredBi, float grow, WavePalette pal, DockEdge axis)
    {
        if (tips.Count == 0) return;
        var sharedBreeze = MathF.Sin(_time * 0.9f) * 2.2f;

        for (var bi = 0; bi < tips.Count; bi++)
        {
            var tip = tips[bi];
            var isHov = bi == hoveredBi;
            var dx = tip.X - rootPt.X;
            var dy = tip.Y - rootPt.Y;
            var localSway = MathF.Sin(_time * (1.15f + bi * 0.22f) + bi * 1.9f) * 2.0f;
            var mergeRatio = 0.38f + (bi % 3) * 0.065f;

            SKPoint p1, p2;
            if (axis is DockEdge.Right or DockEdge.Left)
            {
                p1 = new SKPoint(rootPt.X + dx * mergeRatio, rootPt.Y + sharedBreeze * 0.45f);
                var hoverPull = isHov ? Math.Clamp((_mouseY - tip.Y) * 0.1f, -3f, 3f) : 0f;
                p2 = new SKPoint(tip.X - dx * 0.32f, tip.Y + localSway + hoverPull);
            }
            else
            {
                p1 = new SKPoint(rootPt.X + sharedBreeze * 0.45f, rootPt.Y + dy * mergeRatio);
                p2 = new SKPoint(tip.X - dx * 0.35f + localSway, tip.Y);
            }

            const int steps = 28;
            var pts = new SKPoint[steps + 1];
            for (var i = 0; i <= steps; i++) pts[i] = CubicPoint(rootPt, p1, p2, tip, (float)i / steps);

            var branchGrow = Math.Clamp(grow * 1.22f - bi * 0.08f, 0f, 1f);
            if (branchGrow <= 0.02f) continue;

            var maxIdx = Math.Max(1, (int)(branchGrow * steps));
            _wavePath.Reset();
            _wavePath.MoveTo(pts[0]);
            for (var i = 1; i <= maxIdx; i++) _wavePath.LineTo(pts[i]);

            SKColor[] gradColors;
            float[] gradPos;
            if (isHov)
            {
                gradColors = new[] { WithAlphaFactor(pal.Stem, grow), WithAlphaFactor(pal.Sub, grow), WithAlphaFactor(pal.Accent, grow) };
                gradPos = new[] { 0f, 0.45f, 1f };
            }
            else
            {
                gradColors = new[] { pal.Stem.WithAlpha(0), WithAlphaFactor(pal.Stem, grow), WithAlphaFactor(pal.Stem, grow), WithAlphaFactor(pal.Sub, grow * 0.85f) };
                gradPos = new[] { 0f, 0.18f, 0.85f, 1f };
            }

            using var shader = SKShader.CreateLinearGradient(rootPt, tip, gradColors, gradPos, SKShaderTileMode.Clamp);
            _reuseStrokePaint.Color = SKColors.White;
            _reuseStrokePaint.Shader = shader;
            _reuseStrokePaint.StrokeWidth = isHov ? 1.05f : 0.8f;
            canvas.DrawPath(_wavePath, _reuseStrokePaint);
            _reuseStrokePaint.Shader = null;

            _reusePaint.Style = SKPaintStyle.Fill;
            _reusePaint.Shader = null;
            _reusePaint.Color = WithAlphaFactor(isHov ? pal.Accent : pal.Stem, grow);
            canvas.DrawCircle(pts[maxIdx], isHov ? 1.9f : 1.2f, _reusePaint);

            if (branchGrow > 0.85f)
            {
                var period = isHov ? 1.5f : PrimePeriods[bi % PrimePeriods.Length];
                var offset = PrimeOffsets[bi % PrimeOffsets.Length];
                var cycle = (_time / period + offset) % 1f;
                var activeRatio = isHov ? 0.90f : 0.52f;
                if (cycle < activeRatio)
                {
                    DrawFlowPulse(canvas, pts, cycle / activeRatio, isHov ? 0.25f : 0.16f, isHov ? pal.Accent : pal.Sub, isHov ? 1.3f : 0.9f, (isHov ? 0.95f : 0.62f) * grow);
                }
            }
        }
    }

    private void DrawFlowPulse(SKCanvas canvas, SKPoint[] pts, float headU, float tailLen, SKColor color, float width, float alphaBoost)
    {
        const int segs = 12;
        var startU = Math.Max(0f, headU - tailLen);
        if (headU <= 0.01f || startU >= 0.99f) return;

        var edgeEnv = MathF.Sin(Math.Clamp(headU, 0f, 1f) * MathF.PI);
        _reuseStrokePaint.Shader = null;

        for (var i = 0; i < segs; i++)
        {
            var u0 = startU + (headU - startU) * ((float)i / segs);
            var u1 = startU + (headU - startU) * ((float)(i + 1) / segs);
            var a = SamplePolyline(pts, u0);
            var b = SamplePolyline(pts, u1);
            var progress = (float)(i + 1) / segs;
            _reuseStrokePaint.Color = WithAlphaFactor(color, MathF.Pow(progress, 1.8f) * 0.85f * edgeEnv * alphaBoost);
            _reuseStrokePaint.StrokeWidth = width * (0.55f + progress * 0.75f);
            canvas.DrawLine(a, b, _reuseStrokePaint);
        }

        if (headU > 0.03f && headU < 0.98f)
        {
            _reusePaint.Style = SKPaintStyle.Fill;
            _reusePaint.Shader = null;
            _reusePaint.Color = WithAlphaFactor(color, 0.9f * edgeEnv * alphaBoost);
            canvas.DrawCircle(SamplePolyline(pts, headU), width * 1.05f, _reusePaint);
        }
    }

    private void DrawBranchRow(SKCanvas canvas, string[] rootParts, PathBranch br, float anchorX, float y, WavePalette pal, float alpha, int bi, bool alignRight, bool showTime)
    {
        const string sep = " / ";
        var sepW = MeasureText(_fontBranch, sep);
        var segWidths = br.RelativeParts.Select(s => MeasureText(_fontBranch, s)).ToArray();
        var totalSegW = segWidths.Sum() + Math.Max(0, br.RelativeParts.Length - 1) * sepW;

        var cursorX = alignRight
            ? Math.Max(18f, anchorX - 10f - totalSegW)
            : anchorX + 10f;

        if (showTime && alignRight)
            DrawTextAligned(canvas, br.TimeLabel, cursorX - 10f, y, _fontCrumb, WithAlphaFactor(pal.Muted, alpha * 0.55f), SKTextAlign.Right);

        for (var si = 0; si < br.RelativeParts.Length; si++)
        {
            if (si > 0)
            {
                DrawTextAligned(canvas, sep, cursorX, y, _fontBranch, WithAlphaFactor(pal.Muted, alpha), SKTextAlign.Left);
                cursorX += sepW;
            }

            var seg = br.RelativeParts[si];
            var targetPath = br.IsRootSelf
                ? br.FullPath
                : PathRecord.JoinSegments(rootParts.Concat(br.RelativeParts.Take(si + 1)).ToArray());
            var textW = segWidths[si];
            _activeHitRects.Add(new HitRect(cursorX - 3f, y - 11f, textW + 6f, 22f, targetPath, seg, "branch", bi));

            var isSegHov = _hoveredHit != null && _hoveredHit.Kind == "branch" && _hoveredHit.BranchIndex == bi && _hoveredHit.TargetPath == targetPath;
            var color = WithAlphaFactor(isSegHov ? pal.Accent : pal.Sub, alpha);
            DrawTextAligned(canvas, seg, cursorX, y, _fontBranch, color, SKTextAlign.Left);

            if (isSegHov)
            {
                _reuseStrokePaint.Shader = null;
                _reuseStrokePaint.Color = color;
                _reuseStrokePaint.StrokeWidth = 1f;
                canvas.DrawLine(cursorX, y + 8.5f, cursorX + textW, y + 8.5f, _reuseStrokePaint);
            }
            cursorX += textW;
        }

        if (showTime && !alignRight)
            DrawTextAligned(canvas, br.TimeLabel, cursorX + 10f, y, _fontCrumb, WithAlphaFactor(pal.Muted, alpha * 0.55f), SKTextAlign.Left);
    }

    private void DrawClickableSegments(
        SKCanvas canvas,
        string[] parts,
        float anchorX,
        float y,
        WavePalette pal,
        float alpha,
        SKTextAlign align,
        bool isSubtleHeader,
        float width,
        bool trailingSep = false,
        bool leadingSep = false)
    {
        const string sep = " › ";
        var sepW = MeasureText(_fontCrumb, sep);
        var widths = parts.Select(p => MeasureText(_fontCrumb, p)).ToArray();
        var totalW = widths.Sum() + sepW * Math.Max(0, parts.Length - 1) + (trailingSep ? sepW : 0f) + (leadingSep ? sepW : 0f);

        var cursorX = align switch
        {
            SKTextAlign.Center => anchorX - totalW * 0.5f,
            SKTextAlign.Right => anchorX - totalW,
            _ => anchorX
        };
        cursorX = Math.Clamp(cursorX, 16f, Math.Max(16f, width - totalW - 16f));

        if (leadingSep)
        {
            DrawTextAligned(canvas, sep, cursorX, y, _fontCrumb, WithAlphaFactor(pal.Muted, alpha), SKTextAlign.Left);
            cursorX += sepW;
        }

        for (var idx = 0; idx < parts.Length; idx++)
        {
            if (idx > 0)
            {
                DrawTextAligned(canvas, sep, cursorX, y, _fontCrumb, WithAlphaFactor(pal.Muted, alpha), SKTextAlign.Left);
                cursorX += sepW;
            }

            var targetPath = PathRecord.JoinSegments(parts, idx + 1);
            var w = widths[idx];
            _activeHitRects.Add(new HitRect(cursorX - 2f, y - 11f, w + 4f, 22f, targetPath, parts[idx], "crumb", -1));

            var isHov = _hoveredHit != null && _hoveredHit.Kind == "crumb" && _hoveredHit.TargetPath == targetPath;
            var baseCol = isHov ? pal.Accent : (idx == parts.Length - 1 && !isSubtleHeader && !trailingSep && !leadingSep ? pal.Sub : pal.Muted);
            var color = WithAlphaFactor(baseCol, alpha);
            DrawTextAligned(canvas, parts[idx], cursorX, y, _fontCrumb, color, SKTextAlign.Left);

            if (isHov)
            {
                _reuseStrokePaint.Shader = null;
                _reuseStrokePaint.Color = color;
                _reuseStrokePaint.StrokeWidth = 1f;
                canvas.DrawLine(cursorX, y + 8f, cursorX + w, y + 8f, _reuseStrokePaint);
            }
            cursorX += w;
        }

        if (trailingSep)
            DrawTextAligned(canvas, sep, cursorX, y, _fontCrumb, WithAlphaFactor(pal.Muted, alpha), SKTextAlign.Left);
    }

    private void DrawScrollHint(SKCanvas canvas, WavePalette pal, float exp, float width, float height)
    {
        if (_nodes.Count <= VisibleSlots) return;
        var maxScroll = _nodes.Count - VisibleSlots;
        var canPrev = _scrollSpring.Val > 0.08f;
        var canNext = _scrollSpring.Val < maxScroll - 0.08f;
        var col = WithAlphaFactor(pal.Muted, Math.Min(1f, exp) * 0.55f);

        if (Dock == DockEdge.Bottom)
        {
            var y = height - 62f;
            if (canPrev) DrawTextAligned(canvas, "‹", 24f, y, _fontCrumb, col, SKTextAlign.Left);
            if (canNext) DrawTextAligned(canvas, "›", width - 24f, y, _fontCrumb, col, SKTextAlign.Right);
        }
        else
        {
            var x = Dock == DockEdge.Right ? width - 64f : 64f;
            var align = Dock == DockEdge.Right ? SKTextAlign.Right : SKTextAlign.Left;
            if (canPrev) DrawTextAligned(canvas, "˄", x, 28f, _fontCrumb, col, align);
            if (canNext) DrawTextAligned(canvas, "˅", x, height - 28f, _fontCrumb, col, align);
        }
    }

    private void DrawFloatingSearch(SKCanvas canvas, WavePalette pal, float exp, float width, float height)
    {
        var blink = ((int)(_time * 2.4f) % 2 == 0) ? "▏" : string.Empty;
        var x = Dock switch
        {
            DockEdge.Right => width - 150f,
            DockEdge.Left => 150f,
            _ => width * 0.5f
        };
        var y = Dock == DockEdge.Bottom ? height - 132f : 36f;
        DrawTextAligned(canvas, $"/{SearchQuery}{blink}", x, y, _fontSearch, WithAlphaFactor(pal.Accent, Math.Min(1f, exp)), SKTextAlign.Center);
    }

    private void DrawWhisper(SKCanvas canvas, WavePalette pal, float width, float height)
    {
        var a = Math.Min(1f, _whisperAlpha);
        var x = Dock switch
        {
            DockEdge.Right => width - 220f,
            DockEdge.Left => 220f,
            _ => width * 0.5f
        };
        var y = Dock == DockEdge.Bottom ? 22f : height - 28f;
        DrawTextAligned(canvas, _whisperText, x, y, _fontCrumb, WithAlphaFactor(pal.Accent, a), SKTextAlign.Center);
    }

    private NodeVisual GetVisual(string key, float initX, float initY)
    {
        if (!_visuals.TryGetValue(key, out var vis))
        {
            vis = new NodeVisual { X = initX, Y = initY, Alpha = 0f };
            _visuals[key] = vis;
        }
        return vis;
    }

    private float MeasureText(SKFont font, string text)
    {
        _reuseTextPaint.Typeface = font.Typeface;
        _reuseTextPaint.TextSize = font.Size;
        return _reuseTextPaint.MeasureText(text);
    }

    private void DrawTextAligned(SKCanvas canvas, string text, float x, float y, SKFont font, SKColor color, SKTextAlign align)
    {
        var metrics = font.Metrics;
        var baselineY = y - (metrics.Ascent + metrics.Descent) * 0.5f;
        var drawX = align switch
        {
            SKTextAlign.Center => x - MeasureText(font, text) * 0.5f,
            SKTextAlign.Right => x - MeasureText(font, text),
            _ => x
        };
        _reuseTextPaint.Typeface = font.Typeface;
        _reuseTextPaint.TextSize = font.Size;
        _reuseTextPaint.SubpixelText = true;
        _reuseTextPaint.Color = color;
        canvas.DrawText(text, drawX, baselineY, _reuseTextPaint);
    }

    private static SKColor LerpColor(SKColor a, SKColor b, float t) => new(
        (byte)(a.Red + (b.Red - a.Red) * t),
        (byte)(a.Green + (b.Green - a.Green) * t),
        (byte)(a.Blue + (b.Blue - a.Blue) * t),
        (byte)(a.Alpha + (b.Alpha - a.Alpha) * t));

    private static SKColor WithAlphaFactor(SKColor c, float factor) =>
        c.WithAlpha((byte)Math.Clamp((int)(c.Alpha * factor), 0, 255));

    private static float EaseOutCubic(float x) => 1f - MathF.Pow(1f - Math.Clamp(x, 0f, 1f), 3f);

    private static SKPoint CubicPoint(SKPoint p0, SKPoint p1, SKPoint p2, SKPoint p3, float u)
    {
        var m = 1f - u;
        return new SKPoint(
            m * m * m * p0.X + 3f * m * m * u * p1.X + 3f * m * u * u * p2.X + u * u * u * p3.X,
            m * m * m * p0.Y + 3f * m * m * u * p1.Y + 3f * m * u * u * p2.Y + u * u * u * p3.Y);
    }

    private static SKPoint SamplePolyline(SKPoint[] pts, float u)
    {
        var idxF = Math.Clamp(u, 0f, 1f) * (pts.Length - 1);
        var i0 = (int)idxF;
        var i1 = Math.Min(pts.Length - 1, i0 + 1);
        var f = idxF - i0;
        return new SKPoint(
            pts[i0].X + (pts[i1].X - pts[i0].X) * f,
            pts[i0].Y + (pts[i1].Y - pts[i0].Y) * f);
    }

    public void Dispose()
    {
        _wavePath.Dispose();
        _reusePaint.Dispose();
        _reuseStrokePaint.Dispose();
        _reuseTextPaint.Dispose();
        _waveGlowPaint.Dispose();
        _waveGlowFilter.Dispose();
        _fontMainRegular.Dispose();
        _fontMainActive.Dispose();
        _fontBranch.Dispose();
        _fontCrumb.Dispose();
        _fontSearch.Dispose();
        _tfRegular.Dispose();
        _tfMedium.Dispose();
    }
}
