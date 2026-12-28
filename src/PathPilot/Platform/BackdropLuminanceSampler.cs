using System.Runtime.InteropServices;
using SkiaSharp;

namespace PathPilot.Platform;

public sealed record BackdropSampleResult(
    SKColor[] SegmentLine0,
    SKColor[] SegmentLine1,
    SKColor[] SegmentGlow,
    float AverageLuminance);

public sealed record BackdropPointSample(
    SKColor Tint,
    SKColor Beam,
    float Luminance);

/// <summary>
/// 7 段实时屏幕背景折射采样器（高性能单次 1px 窄条 BitBlt 版）：
/// 仅需 1 次极小 1px 宽/高条带 BitBlt 即可取出整条边缘 7 段真实背景像素，
/// 彻底消除旧版 7×GetPixel 导致的 DWM 同步 GPU→CPU 管线回读阻塞；
/// 应用「保留色相 + 低饱和度上限 (<=30%) + 对立明度」折射定律生成液态水晶渐变。
/// </summary>
public sealed class BackdropLuminanceSampler : IDisposable
{
    public const int SegmentCount = 7;

    private IntPtr _memDc;
    private IntPtr _hBitmap;
    private IntPtr _oldBitmap;
    private IntPtr _bits;
    private int _bufW;
    private int _bufH;
    private bool _disposed;

    public BackdropSampleResult SampleEdgeSegments(
        Overlay.DockEdge dock,
        int screenLeft,
        int screenTop,
        int screenWidth,
        int screenHeight)
    {
        if (_disposed || screenWidth <= 1 || screenHeight <= 1)
        {
            return CreateFallback();
        }

        var line0 = new SKColor[SegmentCount];
        var line1 = new SKColor[SegmentCount];
        var glow = new SKColor[SegmentCount];

        var screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            return CreateFallback();
        }

        try
        {
            int srcX, srcY, capW, capH;
            if (dock == Overlay.DockEdge.Bottom)
            {
                var xStart = screenLeft + (int)(screenWidth * 0.12);
                var xEnd = screenLeft + (int)(screenWidth * 0.88);
                srcX = xStart;
                srcY = screenTop + screenHeight - 38;
                capW = Math.Max(1, xEnd - xStart + 1);
                capH = 1;
            }
            else
            {
                var yStart = screenTop + (int)(screenHeight * 0.12);
                var yEnd = screenTop + (int)(screenHeight * 0.88);
                srcX = dock == Overlay.DockEdge.Right
                    ? screenLeft + screenWidth - 38
                    : screenLeft + 38;
                srcY = yStart;
                capW = 1;
                capH = Math.Max(1, yEnd - yStart + 1);
            }

            if (!EnsureStripBuffer(screenDc, capW, capH))
            {
                return CreateFallback();
            }

            if (!NativeMethods.BitBlt(_memDc, 0, 0, capW, capH, screenDc, srcX, srcY, NativeMethods.SRCCOPY))
            {
                return CreateFallback();
            }

            var span = Math.Max(capW, capH);
            double lumSum = 0;

            for (var i = 0; i < SegmentCount; i++)
            {
                var idx = span <= 1
                    ? 0
                    : (int)Math.Round((span - 1) * (double)i / (SegmentCount - 1));
                var px = Marshal.ReadInt32(_bits, idx * 4);
                // 32bpp BI_RGB top-down DIB 内存序为 B, G, R, X
                var b = (byte)(px & 0xFF);
                var g = (byte)((px >> 8) & 0xFF);
                var r = (byte)((px >> 16) & 0xFF);

                var lum = (float)((0.299 * r + 0.587 * g + 0.114 * b) / 255.0);
                lumSum += lum;

                ComputeRefractedColors(r, g, b, lum, out line0[i], out line1[i], out glow[i]);
            }

            // 邻域轻度空间平滑，避免网页边缘突然出现孤立图标/红点造成局部突兀色斑
            SmoothColors(line0);
            SmoothColors(line1);
            SmoothColors(glow);

            var avgLum = (float)(lumSum / SegmentCount);
            return new BackdropSampleResult(line0, line1, glow, avgLum);
        }
        catch
        {
            return CreateFallback();
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>
    /// 单点高速背景折射采样（1×1 BitBlt），供模块 B「在场星环」自适应明暗底与彩色壁纸。
    /// </summary>
    public BackdropPointSample SamplePoint(int screenX, int screenY)
    {
        if (_disposed)
        {
            return new BackdropPointSample(new SKColor(204, 222, 248, 255), new SKColor(192, 216, 248, 255), 0.15f);
        }

        var screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            return new BackdropPointSample(new SKColor(204, 222, 248, 255), new SKColor(192, 216, 248, 255), 0.15f);
        }

        try
        {
            if (!EnsureStripBuffer(screenDc, 1, 1))
            {
                return new BackdropPointSample(new SKColor(204, 222, 248, 255), new SKColor(192, 216, 248, 255), 0.15f);
            }

            if (!NativeMethods.BitBlt(_memDc, 0, 0, 1, 1, screenDc, screenX, screenY, NativeMethods.SRCCOPY))
            {
                return new BackdropPointSample(new SKColor(204, 222, 248, 255), new SKColor(192, 216, 248, 255), 0.15f);
            }

            var px = Marshal.ReadInt32(_bits, 0);
            var b = (byte)(px & 0xFF);
            var g = (byte)((px >> 8) & 0xFF);
            var r = (byte)((px >> 16) & 0xFF);
            var lum = (float)((0.299 * r + 0.587 * g + 0.114 * b) / 255.0);

            ComputeRefractedColors(r, g, b, lum, out var c0, out _, out var cg);
            return new BackdropPointSample(c0.WithAlpha(255), cg.WithAlpha(255), lum);
        }
        catch
        {
            return new BackdropPointSample(new SKColor(204, 222, 248, 255), new SKColor(192, 216, 248, 255), 0.15f);
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private bool EnsureStripBuffer(IntPtr screenDc, int w, int h)
    {
        if (_memDc != IntPtr.Zero && _hBitmap != IntPtr.Zero && _bufW == w && _bufH == h)
        {
            return true;
        }

        ReleaseBuffer();

        _memDc = NativeMethods.CreateCompatibleDC(screenDc);
        if (_memDc == IntPtr.Zero) return false;

        var bmi = new NativeMethods.BITMAPINFO
        {
            bmiHeader = new NativeMethods.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h, // top-down
                biPlanes = 1,
                biBitCount = 32,
                biCompression = NativeMethods.BI_RGB
            }
        };

        _hBitmap = NativeMethods.CreateDIBSection(_memDc, ref bmi, NativeMethods.DIB_RGB_COLORS, out _bits, IntPtr.Zero, 0);
        if (_hBitmap == IntPtr.Zero || _bits == IntPtr.Zero)
        {
            ReleaseBuffer();
            return false;
        }

        _oldBitmap = NativeMethods.SelectObject(_memDc, _hBitmap);
        _bufW = w;
        _bufH = h;
        return true;
    }

    private void ReleaseBuffer()
    {
        if (_memDc != IntPtr.Zero && _oldBitmap != IntPtr.Zero)
        {
            NativeMethods.SelectObject(_memDc, _oldBitmap);
            _oldBitmap = IntPtr.Zero;
        }
        if (_hBitmap != IntPtr.Zero)
        {
            NativeMethods.DeleteObject(_hBitmap);
            _hBitmap = IntPtr.Zero;
        }
        if (_memDc != IntPtr.Zero)
        {
            NativeMethods.DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }
        _bits = IntPtr.Zero;
        _bufW = 0;
        _bufH = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseBuffer();
    }

    private static void ComputeRefractedColors(byte r, byte g, byte b, float lum, out SKColor c0, out SKColor c1, out SKColor cg)
    {
        RgbToHsl(r / 255f, g / 255f, b / 255f, out var h, out var s, out _);

        // 铁律 1：彩色/暗色保留同色系折射；纯白/极浅中性背景注入通透的冷钛冰蓝微色偏 (210°, S=26%) 告别灰暗感
        float refractedS;
        if (lum > 0.78f && s < 0.10f)
        {
            h = 210f / 360f;
            refractedS = 0.26f;
        }
        else if (lum < 0.25f && s < 0.10f)
        {
            // 纯暗/深灰 IDE 背景同样带极微弱冷月银蓝，比死灰更通透高级
            h = 212f / 360f;
            refractedS = 0.16f;
        }
        else
        {
            refractedS = MathF.Min(s * 0.62f, 0.30f);
        }

        // 铁律 2：显著提亮清澈度——暗/彩底呈清亮珍珠月光 (90%..97%)，纯白亮底呈通透轻盈冰蓝银 (58%..64%)
        var darkWeight = 1f - SmoothStep(0.48f, 0.70f, lum);
        var darkL = 0.90f + (1f - Math.Clamp(lum, 0f, 1f)) * 0.07f;
        var lightL = 0.64f - Math.Clamp(lum - 0.68f, 0f, 0.32f) * 0.12f;
        var refractedL = lightL + (darkL - lightL) * darkWeight;

        var alpha0 = (byte)(180 + 56 * darkWeight);
        var alpha1 = (byte)(86 + 38 * darkWeight);
        var alphaG = (byte)(52 + 64 * darkWeight);

        HslToRgb(h, refractedS, refractedL, out var rr, out var gg, out var bb);
        c0 = new SKColor(rr, gg, bb, alpha0);
        c1 = new SKColor(rr, gg, bb, alpha1);
        cg = new SKColor(rr, gg, bb, alphaG);
    }

    private static void SmoothColors(SKColor[] arr)
    {
        var copy = (SKColor[])arr.Clone();
        for (var i = 0; i < arr.Length; i++)
        {
            var prev = copy[Math.Max(0, i - 1)];
            var curr = copy[i];
            var next = copy[Math.Min(arr.Length - 1, i + 1)];
            arr[i] = new SKColor(
                (byte)((prev.Red + curr.Red * 2 + next.Red) / 4),
                (byte)((prev.Green + curr.Green * 2 + next.Green) / 4),
                (byte)((prev.Blue + curr.Blue * 2 + next.Blue) / 4),
                (byte)((prev.Alpha + curr.Alpha * 2 + next.Alpha) / 4));
        }
    }

    private static BackdropSampleResult CreateFallback()
    {
        var l0 = Enumerable.Repeat(new SKColor(241, 245, 249, 200), SegmentCount).ToArray();
        var l1 = Enumerable.Repeat(new SKColor(203, 213, 225, 92), SegmentCount).ToArray();
        var gl = Enumerable.Repeat(new SKColor(226, 232, 240, 80), SegmentCount).ToArray();
        return new BackdropSampleResult(l0, l1, gl, 0.2f);
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static void RgbToHsl(float r, float g, float b, out float h, out float s, out float l)
    {
        var max = MathF.Max(r, MathF.Max(g, b));
        var min = MathF.Min(r, MathF.Min(g, b));
        l = (max + min) * 0.5f;
        var d = max - min;
        if (d < 0.0001f)
        {
            h = 0f;
            s = 0f;
            return;
        }
        s = l > 0.5f ? d / (2f - max - min) : d / (max + min);
        if (max == r) h = ((g - b) / d + (g < b ? 6f : 0f)) / 6f;
        else if (max == g) h = ((b - r) / d + 2f) / 6f;
        else h = ((r - g) / d + 4f) / 6f;
    }

    private static void HslToRgb(float h, float s, float l, out byte r, out byte g, out byte b)
    {
        if (s < 0.0001f)
        {
            var v = (byte)Math.Clamp((int)(l * 255f), 0, 255);
            r = g = b = v;
            return;
        }
        var q = l < 0.5f ? l * (1f + s) : l + s - l * s;
        var p = 2f * l - q;
        r = (byte)Math.Clamp((int)(HueToRgb(p, q, h + 1f / 3f) * 255f), 0, 255);
        g = (byte)Math.Clamp((int)(HueToRgb(p, q, h) * 255f), 0, 255);
        b = (byte)Math.Clamp((int)(HueToRgb(p, q, h - 1f / 3f) * 255f), 0, 255);
    }

    private static float HueToRgb(float p, float q, float t)
    {
        if (t < 0f) t += 1f;
        if (t > 1f) t -= 1f;
        if (t < 1f / 6f) return p + (q - p) * 6f * t;
        if (t < 0.5f) return q;
        if (t < 2f / 3f) return p + (q - p) * (2f / 3f - t) * 6f;
        return p;
    }
}
