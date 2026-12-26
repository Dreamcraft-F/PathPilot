using System.IO;
using PathPilot.Core.Models;
using SkiaSharp;

namespace PathPilot.Overlay.FluidWave;

/// <summary>
/// 方向 A「活体光波 · Fluid Wave」原生 60fps SkiaSharp 渲染与交互引擎。
/// 完整实现：3层谐波光波、弹簧物理、局部LCA多星点聚合、C1并流散锋光丝、非同步拖尾流光、
/// 恒定6焦点滚轮水流、逐段可点空气面包屑与无框盲打。
/// </summary>
public sealed class FluidWaveRenderer : IOverlayRenderer
{
    private const int VisibleSlots = 6;
    // 右侧停靠休眠态安全避让区：彻底让开最大化窗口右上角关闭/最大化/最小化按钮，以及右下角滚动条箭头
    private const float RightTopSafeZone = 88f;
    private const float RightBottomSafeZone = 58f;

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

    // 统一字体家族（支持清晰中文 + 现代拉丁字母，消除混排割裂）
    private readonly SKTypeface _tfRegular;
    private readonly SKTypeface _tfMedium;
    private readonly SKFont _fontMainRegular;
    private readonly SKFont _fontMainActive;
    private readonly SKFont _fontBranch;
    private readonly SKFont _fontCrumb;
    private readonly SKFont _fontSearch;

    // 复用绘制资源，避免 60fps 每帧频繁创建临时 SKPaint/SKPath/SKMaskFilter 引发 GC 卡顿与内存飙升
    private readonly SKPath _wavePath = new();
    private readonly SKPath _filamentPath = new();
    private readonly SKPaint _reusePaint = new() { IsAntialias = true };
    private readonly SKPaint _reuseStrokePaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
    private readonly SKPaint _reuseTextPaint = new() { IsAntialias = true };
    private readonly SKPaint _waveGlowPaint;
    private readonly SKMaskFilter _waveGlowFilter;
    private readonly SKMaskFilter _dotGlowFilter;

    private IReadOnlyList<WaveNode> _nodes = Array.Empty<WaveNode>();
    private readonly Dictionary<string, NodeVisual> _visuals = new(StringComparer.Ordinal);
    private readonly List<Ripple> _ripples = new();
    private readonly List<HitRect> _activeHitRects = new();
    private List<LayoutEntry> _lastLayout = new();

    private readonly Spring _expandSpring = new();
    private readonly Spring _crestSpring = new() { Val = 300f, Target = 300f };
    private readonly Spring _crestAmpSpring = new();
    private readonly Spring _scrollSpring = new();

    private float _mouseX = -999f;
    private float _mouseY = -999f;
    private bool _mouseInside;
    private bool _draggingFile;

    private string? _activeKey;
    private float _branchOpenAnim;
    private HitRect? _hoveredHit;
    private string _whisperText = string.Empty;
    private float _whisperAlpha;

    private float _time;
    private float _lastW = 480f;
    private float _lastH = 900f;
    private float _darkFactor = 1f; // 平滑暗/亮底过渡因子 (0=浅底, 1=暗底)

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
        MathF.Abs(_expandSpring.Target - _expandSpring.Val) > 0.008f ||
        MathF.Abs(_expandSpring.Vel) > 0.03f ||
        MathF.Abs(_scrollSpring.Target - _scrollSpring.Val) > 0.008f ||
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

        _waveGlowFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 5.0f);
        _dotGlowFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3.2f);
        _waveGlowPaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
            StrokeCap = SKStrokeCap.Round,
            StrokeWidth = 3.8f,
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

    public void UpdatePointer(float x, float y, bool insideWindow, bool draggingFile)
    {
        _mouseX = x;
        _mouseY = y;
        _mouseInside = insideWindow;
        _draggingFile = draggingFile;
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
                ShowWhisper(node.IsCluster ? $"→ {path}" : $"→ {node.RootPath}");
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
        if (SearchQuery.Length > 0)
        {
            SearchQuery = SearchQuery[..^1];
        }
    }

    public void ClearSearch()
    {
        SearchQuery = string.Empty;
        _activeKey = null;
        _branchOpenAnim = 0f;
        _expandSpring.Target = 0f;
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
    }

    /// <summary>
    /// 选择性鼠标穿透核心：
    /// 休眠态严格避让右上角关闭按钮区域 (RightTopSafeZone) 与右下角，仅中段边缘 12px 可唤醒；
    /// 一旦已经进入展开态，不再限制右上角，全展开区顺滑响应。
    /// </summary>
    public bool IsPointInteractive(float x, float y, float width, float height)
    {
        if (x < 0 || y < 0 || x > width || y > height) return false;

        // 休眠态：避开右上角关闭/最大化/最小化按钮 & 右下角，仅中段极细屏幕边缘热区可触发
        if (_expandSpring.Val < 0.08f && string.IsNullOrEmpty(SearchQuery))
        {
            if (Dock == DockEdge.Right)
            {
                return x >= width - 14f &&
                       y >= Math.Max(RightTopSafeZone, height * 0.16f) &&
                       y <= Math.Min(height - RightBottomSafeZone, height * 0.84f);
            }
            return y >= height - 14f && x >= width * 0.14f && x <= width * 0.86f;
        }

        // 展开态：先检查是否命中支脉/面包屑精确热区
        foreach (var hr in _activeHitRects)
        {
            if (x >= hr.X - 18f && x <= hr.X + hr.W + 18f &&
                y >= hr.Y - 12f && y <= hr.Y + hr.H + 12f)
            {
                return true;
            }
        }

        var hasBranch = _activeKey != null;
        if (Dock == DockEdge.Right)
        {
            var bandW = hasBranch ? Math.Min(width, 460f) : 185f;
            return x >= width - bandW;
        }
        else
        {
            var bandH = hasBranch ? Math.Min(height, 275f) : 135f;
            return y >= height - bandH;
        }
    }

    public void Step(float dt, float width, float height)
    {
        dt = Math.Clamp(dt, 0.001f, 0.05f);
        _time += dt;
        _lastW = width;
        _lastH = height;

        // 随背景采样平滑过渡深/浅配色（丝滑变色，绝不生硬闪烁）
        var targetDark = IsDarkTheme ? 1f : 0f;
        _darkFactor += (targetDark - _darkFactor) * (1f - MathF.Exp(-6.5f * dt));

        _expandSpring.Step(120f, 14f, dt);
        _crestSpring.Step(155f, 16f, dt);
        _crestAmpSpring.Step(110f, 13f, dt);
        _scrollSpring.Step(150f, 17f, dt);

        _lastLayout = ComputeNodeLayout(width, height);
        UpdateInteraction(_lastLayout, width, height, dt);

        for (var i = _ripples.Count - 1; i >= 0; i--)
        {
            var r = _ripples[i];
            r.Radius += r.Speed * dt;
            r.Alpha -= 0.72f * dt;
            if (r.Alpha <= 0f) _ripples.RemoveAt(i);
        }

        if (_whisperAlpha > 0f)
        {
            _whisperAlpha = Math.Max(0f, _whisperAlpha - dt * 0.72f);
        }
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

        // 1. 极柔和的环境渐隐暗/亮晕（展开时托出无框文字，绝不出现硬边缘或矩形框）
        if (exp > 0.01f)
        {
            DrawAmbientAura(canvas, pal, exp, width, height);
        }

        // 2. 三层丝绸感活体光波
        DrawFluidWaves(canvas, pal, exp, width, height);

        // 3. 一级焦点节点 + 滚轮水流微指示 + 悬停并流光丝/面包屑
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

        // 4. 盲打无框浮字
        if (!string.IsNullOrEmpty(SearchQuery) && exp > 0.1f)
        {
            DrawFloatingSearch(canvas, pal, exp, width, height);
        }

        // 5. 静默反馈浮字
        if (_whisperAlpha > 0.01f)
        {
            DrawWhisper(canvas, pal, width, height);
        }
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
            var baseY = height - 60f;

            for (var i = 0; i < count; i++)
            {
                var relSlot = i - _scrollSpring.Val;
                var x = shown == 1 ? width * 0.5f : leftAnchor + relSlot * slotGap;
                var fade = ComputeEdgeFade(relSlot);
                list.Add(new LayoutEntry(_nodes[i], i, x, baseY, fade));
            }
        }
        else
        {
            var slotGap = Math.Min(70f, (height - 160f) / Math.Max(1, shown - 1));
            var totalSpan = (shown - 1) * slotGap;
            var topAnchor = shown == 1 ? height * 0.5f : (height - totalSpan) * 0.5f;
            var baseX = width - 58f;

            for (var i = 0; i < count; i++)
            {
                var relSlot = i - _scrollSpring.Val;
                var y = shown == 1 ? height * 0.5f : topAnchor + relSlot * slotGap;
                var fade = ComputeEdgeFade(relSlot);
                list.Add(new LayoutEntry(_nodes[i], i, baseX, y, fade));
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
        var isNear = false;

        if (_mouseInside || _draggingFile)
        {
            if (Dock == DockEdge.Bottom)
            {
                var triggerH = hasOpenBranch ? Math.Min(height, 280f) : (_expandSpring.Val > 0.2f ? 145f : 22f);
                var inSpanX = _expandSpring.Val > 0.12f || (_mouseX >= width * 0.14f && _mouseX <= width * 0.86f);
                isNear = _mouseY >= height - triggerH && _mouseY <= height + 4f && _mouseX >= 0 && _mouseX <= width && inSpanX;
            }
            else
            {
                var triggerW = hasOpenBranch ? Math.Min(width, 470f) : (_expandSpring.Val > 0.2f ? 195f : 22f);
                // 休眠态严格避让右上角关闭按钮区域 (RightTopSafeZone) 与右下角；已进入光波后不再限制
                var inSafeY = _expandSpring.Val > 0.12f ||
                              (_mouseY >= Math.Max(RightTopSafeZone, height * 0.16f) &&
                               _mouseY <= Math.Min(height - RightBottomSafeZone, height * 0.84f));
                isNear = _mouseX >= width - triggerW && _mouseX <= width + 4f && _mouseY >= 0 && _mouseY <= height && inSafeY;
            }
        }

        if (!string.IsNullOrEmpty(SearchQuery)) isNear = true;

        IsCursorInWaveArea = isNear;
        _expandSpring.Target = isNear ? 1f : 0f;

        _hoveredHit = null;
        var insideBranchCorridor = false;
        var activeEntry = layout.FirstOrDefault(l => l.Node.Key == _activeKey && l.EdgeFade > 0.25f);

        if (hasOpenBranch && isNear && activeEntry != null)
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
                var onBranchSide = Dock == DockEdge.Bottom
                    ? (_mouseY < vis.Y - 16f)
                    : (_mouseX < vis.X - labelW - 6f);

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
                    else maxX = Math.Max(maxX, vis.X - labelW - 4f);

                    if (_mouseX >= minX && _mouseX <= maxX && _mouseY >= minY && _mouseY <= maxY)
                    {
                        insideBranchCorridor = true;
                    }
                }
            }
        }

        // 在主节点轴线上 100% 即时切换，绝不卡滞
        if (!insideBranchCorridor)
        {
            string? bestKey = null;
            var bestDist = Dock == DockEdge.Bottom ? 76f : 36f;

            if (_expandSpring.Val > 0.15f && isNear)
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
                        if (d < bestDist && _mouseY > height - 135f)
                        {
                            bestDist = d;
                            bestKey = entry.Node.Key;
                        }
                    }
                    else
                    {
                        var inMainCol = _mouseX >= entry.X - lw - 22f && _mouseX <= width;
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

        if (!isNear)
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
        else if (isNear)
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
        var extra = _activeKey != null ? 105f * _branchOpenAnim : 0f;
        using var paint = new SKPaint { IsAntialias = true };

        if (Dock == DockEdge.Bottom)
        {
            var band = Math.Min(height, 185f + extra);
            paint.Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, height - band),
                new SKPoint(0, height),
                new[]
                {
                    pal.AuraBase.WithAlpha(0),
                    pal.AuraBase.WithAlpha((byte)(115 * Math.Min(1f, exp))),
                    pal.AuraBase.WithAlpha((byte)(228 * Math.Min(1f, exp)))
                },
                new[] { 0f, 0.52f, 1f },
                SKShaderTileMode.Clamp);
            canvas.DrawRect(0, height - band, width, band, paint);
        }
        else
        {
            var band = Math.Min(width, 250f + extra * 1.9f);
            paint.Shader = SKShader.CreateLinearGradient(
                new SKPoint(width - band, 0),
                new SKPoint(width, 0),
                new[]
                {
                    pal.AuraBase.WithAlpha(0),
                    pal.AuraBase.WithAlpha((byte)(135 * Math.Min(1f, exp))),
                    pal.AuraBase.WithAlpha((byte)(232 * Math.Min(1f, exp)))
                },
                new[] { 0f, 0.45f, 1f },
                SKShaderTileMode.Clamp);
            canvas.DrawRect(width - band, 0, band, height, paint);
        }
    }

    private float WaveDisplacement(float localU, float globalPosPx, int layerIdx, float exp)
    {
        // 休眠态：更高优雅起伏幅度 (5.8px) + 与 HTML 原型同黄金纵横比，彻底告别“长直黑线”感
        var speed = 0.92f + layerIdx * 0.24f;
        var freq1 = 2.4f + layerIdx * 0.65f;
        var freq2 = 4.6f - layerIdx * 0.35f;
        var breathAmp = (5.8f - layerIdx * 1.25f) * (1f - 0.38f * exp);

        var y = MathF.Sin(localU * MathF.PI * freq1 + _time * speed + layerIdx * 1.4f) * breathAmp
              + MathF.Sin(localU * MathF.PI * freq2 - _time * speed * 0.72f + layerIdx) * (breathAmp * 0.44f);

        // 两端如水墨丝带般丝滑收零融入边缘
        var edgeEnv = MathF.Pow(Math.Max(0f, MathF.Sin(localU * MathF.PI)), 0.85f);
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

    private void DrawFluidWaves(SKCanvas canvas, WavePalette pal, float exp, float width, float height)
    {
        const int steps = 110;
        var colors = new[] { pal.Line0, pal.Line1, pal.Line2 };
        var axisLen = Dock == DockEdge.Bottom ? width : height;

        // 休眠态优雅收敛在中段 ~50% 高度（彻底避开右上角关闭按钮，且与 HTML 黄金长宽比一致）；
        // 展开时像水波一样顺滑向两端延展至 ~88% 容纳 6 个焦点节点
        var spanFraction = 0.50f + 0.38f * Math.Clamp(exp, 0f, 1f);
        var spanPx = axisLen * spanFraction;
        var minCenter = RightTopSafeZone + spanPx * 0.5f;
        var maxCenter = height - RightBottomSafeZone - spanPx * 0.5f;
        var centerPx = Dock == DockEdge.Right && minCenter < maxCenter
            ? Math.Clamp(height * 0.52f, minCenter, maxCenter)
            : axisLen * 0.5f;
        var startPx = Math.Max(Dock == DockEdge.Right ? RightTopSafeZone * (1f - Math.Clamp(exp, 0f, 1f)) : 0f, centerPx - spanPx * 0.5f);
        var endPx = Math.Min(axisLen, startPx + spanPx);
        var actualSpan = Math.Max(1f, endPx - startPx);

        for (var layer = 2; layer >= 0; layer--)
        {
            _wavePath.Reset();
            var baseOffset = Dock == DockEdge.Bottom
                ? height - 7f - exp * 16f - layer * 2.6f
                : width - 7f - exp * 16f - layer * 2.6f;

            for (var i = 0; i <= steps; i++)
            {
                var localU = (float)i / steps;
                var posPx = startPx + localU * actualSpan;
                var disp = WaveDisplacement(localU, posPx, layer, exp);
                float px, py;
                if (Dock == DockEdge.Bottom)
                {
                    px = posPx;
                    py = baseOffset - disp;
                }
                else
                {
                    py = posPx;
                    px = baseOffset - disp;
                }
                if (i == 0) _wavePath.MoveTo(px, py);
                else _wavePath.LineTo(px, py);
            }

            var lineColor = colors[layer];
            using var strokeGrad = Dock == DockEdge.Bottom
                ? SKShader.CreateLinearGradient(
                    new SKPoint(startPx, 0), new SKPoint(endPx, 0),
                    new[] { lineColor.WithAlpha(0), lineColor, lineColor, lineColor.WithAlpha(0) },
                    new[] { 0f, 0.16f, 0.84f, 1f }, SKShaderTileMode.Clamp)
                : SKShader.CreateLinearGradient(
                    new SKPoint(0, startPx), new SKPoint(0, endPx),
                    new[] { lineColor.WithAlpha(0), lineColor, lineColor, lineColor.WithAlpha(0) },
                    new[] { 0f, 0.16f, 0.84f, 1f }, SKShaderTileMode.Clamp);

            if (layer == 0)
            {
                _waveGlowPaint.Color = pal.Glow;
                canvas.DrawPath(_wavePath, _waveGlowPaint);
            }

            _reuseStrokePaint.Shader = strokeGrad;
            _reuseStrokePaint.Color = lineColor;
            _reuseStrokePaint.StrokeWidth = layer == 0 ? (1.65f + exp * 0.35f) : (1.05f - layer * 0.15f);
            canvas.DrawPath(_wavePath, _reuseStrokePaint);
            _reuseStrokePaint.Shader = null;

            // 主光波外缘极淡丝绸雾气
            if (layer == 0)
            {
                if (Dock == DockEdge.Bottom)
                {
                    _wavePath.LineTo(endPx, height);
                    _wavePath.LineTo(startPx, height);
                    _wavePath.Close();
                    using var fillShader = SKShader.CreateLinearGradient(
                        new SKPoint(0, baseOffset - 24f), new SKPoint(0, height),
                        new[] { pal.Line2, pal.Line2.WithAlpha(0) }, null, SKShaderTileMode.Clamp);
                    _reusePaint.Style = SKPaintStyle.Fill;
                    _reusePaint.Shader = fillShader;
                    canvas.DrawPath(_wavePath, _reusePaint);
                    _reusePaint.Shader = null;
                }
                else
                {
                    _wavePath.LineTo(width, endPx);
                    _wavePath.LineTo(width, startPx);
                    _wavePath.Close();
                    using var fillShader = SKShader.CreateLinearGradient(
                        new SKPoint(baseOffset - 24f, 0), new SKPoint(width, 0),
                        new[] { pal.Line2, pal.Line2.WithAlpha(0) }, null, SKShaderTileMode.Clamp);
                    _reusePaint.Style = SKPaintStyle.Fill;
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
            else
                DrawTextAligned(canvas, "无匹配路径", width - 54f, height * 0.5f, _fontMainRegular, c, SKTextAlign.Right);
            return;
        }

        const float lerp = 0.24f;
        foreach (var entry in layout)
        {
            if (entry.EdgeFade <= 0.02f) continue;

            var isActive = entry.Node.Key == _activeKey;
            var targetX = Dock == DockEdge.Bottom ? entry.X : entry.X - (isActive ? 10f : 0f);
            var targetY = Dock == DockEdge.Bottom ? entry.Y - (isActive ? 10f : 0f) : entry.Y;

            var vis = GetVisual(entry.Node.Key, targetX, targetY + (Dock == DockEdge.Bottom ? 14f : 0f));
            vis.X += (targetX - vis.X) * lerp;
            vis.Y += (targetY - vis.Y) * lerp;

            var dimOthers = _activeKey != null && !isActive ? 0.36f : 1.0f;
            var targetAlpha = Math.Min(1f, exp) * entry.EdgeFade * dimOthers;
            vis.Alpha += (targetAlpha - vis.Alpha) * lerp;
            var alpha = Math.Clamp(vis.Alpha, 0f, 1f);

            // 单星点 vs 多星点聚合标识
            var dotBaseX = Dock == DockEdge.Bottom ? vis.X : vis.X + 16f;
            var dotBaseY = Dock == DockEdge.Bottom ? vis.Y + 18f : vis.Y;
            var dotCount = entry.Node.IsCluster ? Math.Min(3, entry.Node.Branches.Count) : 1;
            var dotColor = WithAlphaFactor(entry.Node.IsFavorite ? pal.Favorite : pal.Accent, alpha);

            using var dotPaint = new SKPaint { IsAntialias = true, Color = dotColor };
            for (var d = 0; d < dotCount; d++)
            {
                var spread = (d - (dotCount - 1) * 0.5f) * 7.2f;
                var dx = Dock == DockEdge.Bottom ? dotBaseX + spread : dotBaseX;
                var dy = Dock == DockEdge.Bottom ? dotBaseY : dotBaseY + spread;
                if (isActive)
                {
                    using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3.5f);
                    using var glowP = new SKPaint { IsAntialias = true, Color = dotColor.WithAlpha((byte)(dotColor.Alpha * 0.7f)), MaskFilter = blur };
                    canvas.DrawCircle(dx, dy, 3.6f, glowP);
                }
                canvas.DrawCircle(dx, dy, isActive ? 2.8f : 1.95f, dotPaint);
            }

            // 主标题文字（13px, 400 -> 500）
            var font = isActive ? _fontMainActive : _fontMainRegular;
            var textColor = WithAlphaFactor(isActive ? pal.Accent : pal.Muted, alpha);
            var align = Dock == DockEdge.Bottom ? SKTextAlign.Center : SKTextAlign.Right;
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

                    DrawBranchRowHorizontal(canvas, node.RootParts, node.Branches[bi], BranchStyle == BranchStyleKind.SilkFilament ? tipX : anchorX, slideY, pal, a, bi, alignLeftSide);
                }

                if (BranchStyle == BranchStyleKind.SilkFilament)
                {
                    DrawSilkFilaments(canvas, new SKPoint(anchorX, baseY + 2f), tips, hoveredBi, a, pal, DockEdge.Bottom);
                }
            }
            else
            {
                DrawClickableSegments(canvas, node.RootParts, anchorX, baseY - 14f + (1f - a) * 8f, pal, a, SKTextAlign.Center, false, width);
            }
        }
        else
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

                    DrawBranchRowRightDocked(canvas, node.RootParts, node.Branches[bi], bx, by, pal, a, bi);
                }

                if (BranchStyle == BranchStyleKind.SilkFilament)
                {
                    DrawSilkFilaments(canvas, new SKPoint(stemStartX, vis.Y), tips, hoveredBi, a, pal, DockEdge.Right);
                }
            }
            else
            {
                var parentParts = node.RootParts.Length > 1 ? node.RootParts[..^1] : Array.Empty<string>();
                if (parentParts.Length > 0)
                {
                    var crumbRightX = stemStartX - 10f + (1f - a) * 8f;
                    DrawClickableSegments(canvas, parentParts, crumbRightX, vis.Y, pal, a, SKTextAlign.Right, false, width, trailingSep: true);
                }
            }
        }
    }

    /// <summary>
    /// 严格 C1 切线连续的「并流散锋光丝」+ 非同步拖尾液态流光脉冲。
    /// </summary>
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
            if (axis == DockEdge.Right)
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

            const int steps = 30;
            var pts = new SKPoint[steps + 1];
            for (var i = 0; i <= steps; i++)
            {
                pts[i] = CubicPoint(rootPt, p1, p2, tip, (float)i / steps);
            }

            var branchGrow = Math.Clamp(grow * 1.22f - bi * 0.08f, 0f, 1f);
            if (branchGrow <= 0.02f) continue;

            var maxIdx = Math.Max(1, (int)(branchGrow * steps));
            using var path = new SKPath();
            path.MoveTo(pts[0]);
            for (var i = 1; i <= maxIdx; i++) path.LineTo(pts[i]);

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
            using var strokePaint = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                IsAntialias = true,
                StrokeCap = SKStrokeCap.Round,
                StrokeWidth = isHov ? 1.05f : 0.8f,
                Shader = shader
            };
            canvas.DrawPath(path, strokePaint);

            // 末梢极细微露珠
            var curTip = pts[maxIdx];
            using var tipPaint = new SKPaint
            {
                IsAntialias = true,
                Color = WithAlphaFactor(isHov ? pal.Accent : pal.Stem, grow)
            };
            canvas.DrawCircle(curTip, isHov ? 1.9f : 1.2f, tipPaint);

            // 非同步拖尾流光脉冲
            if (branchGrow > 0.85f)
            {
                var period = isHov ? 1.5f : PrimePeriods[bi % PrimePeriods.Length];
                var offset = PrimeOffsets[bi % PrimeOffsets.Length];
                var cycle = (_time / period + offset) % 1f;
                var activeRatio = isHov ? 0.90f : 0.52f;
                if (cycle < activeRatio)
                {
                    var headU = cycle / activeRatio;
                    DrawFlowPulse(canvas, pts, headU, isHov ? 0.25f : 0.16f, isHov ? pal.Accent : pal.Sub, isHov ? 1.3f : 0.9f, (isHov ? 0.95f : 0.62f) * grow);
                }
            }
        }
    }

    private static void DrawFlowPulse(SKCanvas canvas, SKPoint[] pts, float headU, float tailLen, SKColor color, float width, float alphaBoost)
    {
        const int segs = 14;
        var startU = Math.Max(0f, headU - tailLen);
        if (headU <= 0.01f || startU >= 0.99f) return;

        var edgeEnv = MathF.Sin(Math.Clamp(headU, 0f, 1f) * MathF.PI);
        using var paint = new SKPaint { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeCap = SKStrokeCap.Round };

        for (var i = 0; i < segs; i++)
        {
            var u0 = startU + (headU - startU) * ((float)i / segs);
            var u1 = startU + (headU - startU) * ((float)(i + 1) / segs);
            var a = SamplePolyline(pts, u0);
            var b = SamplePolyline(pts, u1);
            var progress = (float)(i + 1) / segs;
            paint.Color = WithAlphaFactor(color, MathF.Pow(progress, 1.8f) * 0.85f * edgeEnv * alphaBoost);
            paint.StrokeWidth = width * (0.55f + progress * 0.75f);
            canvas.DrawLine(a, b, paint);
        }

        if (headU > 0.03f && headU < 0.98f)
        {
            var hp = SamplePolyline(pts, headU);
            using var headPaint = new SKPaint { IsAntialias = true, Color = WithAlphaFactor(color, 0.9f * edgeEnv * alphaBoost) };
            canvas.DrawCircle(hp, width * 1.05f, headPaint);
        }
    }

    private void DrawBranchRowHorizontal(SKCanvas canvas, string[] rootParts, PathBranch br, float anchorX, float y, WavePalette pal, float alpha, int bi, bool alignLeftSide)
    {
        const string sep = " / ";
        var sepW = MeasureText(_fontBranch, sep);
        var segWidths = br.RelativeParts.Select(s => MeasureText(_fontBranch, s)).ToArray();
        var totalSegW = segWidths.Sum() + Math.Max(0, br.RelativeParts.Length - 1) * sepW;

        var cursorX = alignLeftSide ? Math.Max(18f, anchorX - 10f - totalSegW) : anchorX + 10f;

        if (alignLeftSide)
        {
            DrawTextAligned(canvas, br.TimeLabel, cursorX - 10f, y, _fontCrumb, WithAlphaFactor(pal.Muted, alpha * 0.55f), SKTextAlign.Right);
        }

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
            var rect = new HitRect(cursorX - 3f, y - 11f, textW + 6f, 22f, targetPath, seg, "branch", bi);
            _activeHitRects.Add(rect);

            var isSegHov = _hoveredHit != null && _hoveredHit.Kind == "branch" && _hoveredHit.BranchIndex == bi && _hoveredHit.TargetPath == targetPath;
            var color = WithAlphaFactor(isSegHov ? pal.Accent : pal.Sub, alpha);
            DrawTextAligned(canvas, seg, cursorX, y, _fontBranch, color, SKTextAlign.Left);

            if (isSegHov)
            {
                using var ulPaint = new SKPaint { IsAntialias = true, Color = color, StrokeWidth = 1f };
                canvas.DrawLine(cursorX, y + 8.5f, cursorX + textW, y + 8.5f, ulPaint);
            }
            cursorX += textW;
        }

        if (!alignLeftSide)
        {
            DrawTextAligned(canvas, br.TimeLabel, cursorX + 10f, y, _fontCrumb, WithAlphaFactor(pal.Muted, alpha * 0.55f), SKTextAlign.Left);
        }
    }

    private void DrawBranchRowRightDocked(SKCanvas canvas, string[] rootParts, PathBranch br, float rightX, float y, WavePalette pal, float alpha, int bi)
    {
        const string sep = " / ";
        var sepW = MeasureText(_fontBranch, sep);
        var segWidths = br.RelativeParts.Select(s => MeasureText(_fontBranch, s)).ToArray();
        var totalW = segWidths.Sum() + Math.Max(0, br.RelativeParts.Length - 1) * sepW;

        var cursorX = Math.Max(18f, rightX - totalW);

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
            var rect = new HitRect(cursorX - 3f, y - 11f, textW + 6f, 22f, targetPath, seg, "branch", bi);
            _activeHitRects.Add(rect);

            var isSegHov = _hoveredHit != null && _hoveredHit.Kind == "branch" && _hoveredHit.BranchIndex == bi && _hoveredHit.TargetPath == targetPath;
            var color = WithAlphaFactor(isSegHov ? pal.Accent : pal.Sub, alpha);
            DrawTextAligned(canvas, seg, cursorX, y, _fontBranch, color, SKTextAlign.Left);

            if (isSegHov)
            {
                using var ulPaint = new SKPaint { IsAntialias = true, Color = color, StrokeWidth = 1f };
                canvas.DrawLine(cursorX, y + 8.5f, cursorX + textW, y + 8.5f, ulPaint);
            }
            cursorX += textW;
        }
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
        bool trailingSep = false)
    {
        const string sep = " › ";
        var sepW = MeasureText(_fontCrumb, sep);
        var widths = parts.Select(p => MeasureText(_fontCrumb, p)).ToArray();
        var totalW = widths.Sum() + sepW * Math.Max(0, parts.Length - 1) + (trailingSep ? sepW : 0f);

        var cursorX = align == SKTextAlign.Center ? anchorX - totalW * 0.5f : anchorX - totalW;
        cursorX = Math.Clamp(cursorX, 16f, Math.Max(16f, width - totalW - 16f));

        for (var idx = 0; idx < parts.Length; idx++)
        {
            if (idx > 0)
            {
                DrawTextAligned(canvas, sep, cursorX, y, _fontCrumb, WithAlphaFactor(pal.Muted, alpha), SKTextAlign.Left);
                cursorX += sepW;
            }

            var targetPath = PathRecord.JoinSegments(parts, idx + 1);
            var w = widths[idx];
            var rect = new HitRect(cursorX - 2f, y - 11f, w + 4f, 22f, targetPath, parts[idx], "crumb", -1);
            _activeHitRects.Add(rect);

            var isHov = _hoveredHit != null && _hoveredHit.Kind == "crumb" && _hoveredHit.TargetPath == targetPath;
            var baseCol = isHov ? pal.Accent : (idx == parts.Length - 1 && !isSubtleHeader && !trailingSep ? pal.Sub : pal.Muted);
            var color = WithAlphaFactor(baseCol, alpha);
            DrawTextAligned(canvas, parts[idx], cursorX, y, _fontCrumb, color, SKTextAlign.Left);

            if (isHov)
            {
                using var ulPaint = new SKPaint { IsAntialias = true, Color = color, StrokeWidth = 1f };
                canvas.DrawLine(cursorX, y + 8f, cursorX + w, y + 8f, ulPaint);
            }
            cursorX += w;
        }

        if (trailingSep)
        {
            DrawTextAligned(canvas, sep, cursorX, y, _fontCrumb, WithAlphaFactor(pal.Muted, alpha), SKTextAlign.Left);
        }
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
            var y = height - 60f;
            if (canPrev) DrawTextAligned(canvas, "‹", 24f, y, _fontCrumb, col, SKTextAlign.Left);
            if (canNext) DrawTextAligned(canvas, "›", width - 24f, y, _fontCrumb, col, SKTextAlign.Right);

            var barW = 48f;
            var barX = width * 0.5f - barW * 0.5f;
            var barY = height - 6f;
            using var bgP = new SKPaint { Color = WithAlphaFactor(pal.Line2, Math.Min(1f, exp)) };
            using var fgP = new SKPaint { Color = WithAlphaFactor(pal.Line0, Math.Min(1f, exp)) };
            canvas.DrawRect(barX, barY, barW, 1.5f, bgP);
            var thumbW = Math.Max(12f, barW * ((float)VisibleSlots / _nodes.Count));
            var ratio = maxScroll > 0 ? _scrollSpring.Val / maxScroll : 0f;
            canvas.DrawRect(barX + (barW - thumbW) * ratio, barY, thumbW, 1.5f, fgP);
        }
        else
        {
            var x = width - 58f;
            if (canPrev) DrawTextAligned(canvas, "˄", x, 26f, _fontCrumb, col, SKTextAlign.Right);
            if (canNext) DrawTextAligned(canvas, "˅", x, height - 26f, _fontCrumb, col, SKTextAlign.Right);
        }
    }

    private void DrawFloatingSearch(SKCanvas canvas, WavePalette pal, float exp, float width, float height)
    {
        var blink = ((int)(_time * 2.4f) % 2 == 0) ? "▏" : string.Empty;
        var x = Dock == DockEdge.Bottom ? width * 0.5f : width - 140f;
        var y = Dock == DockEdge.Bottom ? height - 132f : 36f;
        DrawTextAligned(canvas, $"/{SearchQuery}{blink}", x, y, _fontSearch, WithAlphaFactor(pal.Accent, Math.Min(1f, exp)), SKTextAlign.Center);
    }

    private void DrawWhisper(SKCanvas canvas, WavePalette pal, float width, float height)
    {
        var a = Math.Min(1f, _whisperAlpha);
        var x = Dock == DockEdge.Bottom ? width * 0.5f : width - 210f;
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

    private static SKColor WithAlphaFactor(SKColor c, float factor)
    {
        var a = (byte)Math.Clamp((int)(c.Alpha * factor), 0, 255);
        return c.WithAlpha(a);
    }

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
        _filamentPath.Dispose();
        _reusePaint.Dispose();
        _reuseStrokePaint.Dispose();
        _reuseTextPaint.Dispose();
        _waveGlowPaint.Dispose();
        _waveGlowFilter.Dispose();
        _dotGlowFilter.Dispose();
        _fontMainRegular.Dispose();
        _fontMainActive.Dispose();
        _fontBranch.Dispose();
        _fontCrumb.Dispose();
        _fontSearch.Dispose();
        _tfRegular.Dispose();
        _tfMedium.Dispose();
    }
}
