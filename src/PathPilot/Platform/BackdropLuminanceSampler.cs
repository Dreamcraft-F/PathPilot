using System.Runtime.InteropServices;
using SkiaSharp;

namespace PathPilot.Platform;

public sealed record BackdropSampleResult(
    SKColor[] SegmentLine0,
    SKColor[] SegmentLine1,
    SKColor[] SegmentGlow,
    float AverageLuminance);

/// <summary>
/// 7 段实时屏幕背景折射采样器：
/// 沿光波轴线均匀采样 7 个内侧真实背景像素，应用「保留色相 + 低饱和度上限 (<=28%) + 对立明度」
/// 色彩折射定律，生成宛如液态水晶丝般随任意壁纸/软件自然流转的高级渐变光波。
/// </summary>
public sealed class BackdropLuminanceSampler
{
    public const int SegmentCount = 7;

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr hdc, int nXPos, int nYPos);

    public BackdropSampleResult SampleEdgeSegments(
        Overlay.DockEdge dock,
        int screenLeft,
        int screenTop,
        int screenWidth,
        int screenHeight)
    {
        var line0 = new SKColor[SegmentCount];
        var line1 = new SKColor[SegmentCount];
        var glow = new SKColor[SegmentCount];

        var hdc = GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero)
        {
            return CreateFallback();
        }

        try
        {
            double lumSum = 0;
            int valid = 0;

            for (var i = 0; i < SegmentCount; i++)
            {
                var ratio = 0.12 + (0.76 * i / (SegmentCount - 1));
                int px, py;

                switch (dock)
                {
                    case Overlay.DockEdge.Right:
                        // 距最右边缘向内 38px 采样，避开滚动条与光波本身
                        px = screenLeft + screenWidth - 38;
                        py = screenTop + (int)(screenHeight * ratio);
                        break;
                    case Overlay.DockEdge.Left:
                        px = screenLeft + 38;
                        py = screenTop + (int)(screenHeight * ratio);
                        break;
                    default:
                        px = screenLeft + (int)(screenWidth * ratio);
                        py = screenTop + screenHeight - 38;
                        break;
                }

                var colorRef = GetPixel(hdc, px, py);
                byte r = 24, g = 28, b = 36;
                if (colorRef != 0xFFFFFFFF)
                {
                    r = (byte)(colorRef & 0xFF);
                    g = (byte)((colorRef >> 8) & 0xFF);
                    b = (byte)((colorRef >> 16) & 0xFF);
                }

                var lum = (float)((0.299 * r + 0.587 * g + 0.114 * b) / 255.0);
                lumSum += lum;
                valid++;

                ComputeRefractedColors(r, g, b, lum, out line0[i], out line1[i], out glow[i]);
            }

            // 邻域轻度空间平滑，避免网页边缘突然出现孤立图标/红点造成局部突兀色斑
            SmoothColors(line0);
            SmoothColors(line1);
            SmoothColors(glow);

            var avgLum = valid > 0 ? (float)(lumSum / valid) : 0.25f;
            return new BackdropSampleResult(line0, line1, glow, avgLum);
        }
        catch
        {
            return CreateFallback();
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, hdc);
        }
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
