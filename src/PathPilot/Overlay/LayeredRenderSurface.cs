using System.Runtime.InteropServices;
using PathPilot.Platform;
using SkiaSharp;

namespace PathPilot.Overlay;

/// <summary>
/// 原生 Win32 32bpp 预乘 Alpha DIB 表面 + SkiaSharp 零拷贝直出封装。
/// 直接将 Skia 渲染结果通过单次原子 UpdateLayeredWindow 提交给 DWM，
/// 彻底绕过 WPF AllowsTransparency 软件合成器的双重全屏拷贝，并支持零闪烁原子切换窗口位置与尺寸。
/// </summary>
internal sealed class LayeredRenderSurface : IDisposable
{
    private IntPtr _memDc;
    private IntPtr _hBitmap;
    private IntPtr _oldBitmap;
    private IntPtr _bits;
    private SKSurface? _surface;
    private bool _disposed;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public bool IsAllocated => _surface != null && _memDc != IntPtr.Zero;

    public SKCanvas? BeginFrame(int pixelWidth, int pixelHeight)
    {
        if (_disposed || pixelWidth <= 0 || pixelHeight <= 0) return null;
        if (!EnsureAllocated(pixelWidth, pixelHeight)) return null;
        return _surface!.Canvas;
    }

    public bool Present(IntPtr hwnd, int screenLeft, int screenTop)
    {
        if (_disposed || hwnd == IntPtr.Zero || _surface == null || _memDc == IntPtr.Zero) return false;

        _surface.Canvas.Flush();

        var screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return false;

        try
        {
            var dstPt = new NativeMethods.POINT { X = screenLeft, Y = screenTop };
            var size = new NativeMethods.SIZE { Width = Width, Height = Height };
            var srcPt = new NativeMethods.POINT { X = 0, Y = 0 };
            var blend = new NativeMethods.BLENDFUNCTION
            {
                BlendOp = NativeMethods.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = NativeMethods.AC_SRC_ALPHA
            };

            return NativeMethods.UpdateLayeredWindow(
                hwnd,
                screenDc,
                ref dstPt,
                ref size,
                _memDc,
                ref srcPt,
                0,
                ref blend,
                NativeMethods.ULW_ALPHA);
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private bool EnsureAllocated(int pixelWidth, int pixelHeight)
    {
        if (_surface != null && _memDc != IntPtr.Zero && Width == pixelWidth && Height == pixelHeight)
        {
            return true;
        }

        Release();

        var screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return false;

        try
        {
            _memDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (_memDc == IntPtr.Zero) return false;

            var bmi = new NativeMethods.BITMAPINFO
            {
                bmiHeader = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                    biWidth = pixelWidth,
                    biHeight = -pixelHeight, // top-down 与 SkiaSharp BGRA8888 扫描行顺序一致
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = NativeMethods.BI_RGB
                }
            };

            _hBitmap = NativeMethods.CreateDIBSection(
                _memDc,
                ref bmi,
                NativeMethods.DIB_RGB_COLORS,
                out _bits,
                IntPtr.Zero,
                0);

            if (_hBitmap == IntPtr.Zero || _bits == IntPtr.Zero)
            {
                Release();
                return false;
            }

            _oldBitmap = NativeMethods.SelectObject(_memDc, _hBitmap);
            var info = new SKImageInfo(pixelWidth, pixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
            _surface = SKSurface.Create(info, _bits, pixelWidth * 4);
            if (_surface == null)
            {
                Release();
                return false;
            }

            Width = pixelWidth;
            Height = pixelHeight;
            return true;
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public void Release()
    {
        _surface?.Dispose();
        _surface = null;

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
        Width = 0;
        Height = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Release();
    }
}
