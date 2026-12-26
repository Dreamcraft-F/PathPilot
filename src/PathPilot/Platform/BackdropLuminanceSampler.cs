using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PathPilot.Platform;

/// <summary>
/// 极轻量屏幕边缘背景亮度采样器：
/// 每隔 350ms 仅抓取停靠边内侧 8 个真实像素点（避开光波自身），
/// 自动判断当前底层软件/壁纸是亮底还是暗底，让光波丝滑融入任意场景。
/// </summary>
public sealed class BackdropLuminanceSampler
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr hdc, int nXPos, int nYPos);

    /// <summary>
    /// 采样屏幕边缘内侧若干点的平均感知亮度（0.0 = 纯黑, 1.0 = 纯白）。
    /// </summary>
    public float SampleEdgeLuminance(bool rightDock, int screenLeft, int screenTop, int screenWidth, int screenHeight)
    {
        var hdc = GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero) return 0.2f;

        try
        {
            const int sampleCount = 7;
            double sum = 0;
            int valid = 0;

            for (var i = 0; i < sampleCount; i++)
            {
                var ratio = 0.22 + (0.56 * i / (sampleCount - 1));
                int px, py;
                if (rightDock)
                {
                    // 避开光波本身（距最右边向内偏移 32px 采样真实软件/壁纸背景）
                    px = screenLeft + screenWidth - 32;
                    py = screenTop + (int)(screenHeight * ratio);
                }
                else
                {
                    px = screenLeft + (int)(screenWidth * ratio);
                    py = screenTop + screenHeight - 32;
                }

                var colorRef = GetPixel(hdc, px, py);
                if (colorRef == 0xFFFFFFFF) continue;

                var r = colorRef & 0xFF;
                var g = (colorRef >> 8) & 0xFF;
                var b = (colorRef >> 16) & 0xFF;

                // ITU-R BT.601 感知亮度
                var lum = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0;
                sum += lum;
                valid++;
            }

            return valid > 0 ? (float)(sum / valid) : 0.2f;
        }
        catch
        {
            return 0.2f;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, hdc);
        }
    }
}
