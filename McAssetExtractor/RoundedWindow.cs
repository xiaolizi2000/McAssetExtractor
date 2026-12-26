using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace McAssetExtractor;

/// <summary>
/// 给无边框窗口加上圆角，不依赖 AllowsTransparency（因此仍是硬件渲染）。
/// Windows 11：直接让 DWM 画原生圆角；Windows 10 及更早：用圆角窗口区域裁掉四个角。
/// </summary>
internal static class RoundedWindow
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left, Top, Right, Bottom;
    }

    /// <summary>窗口已经由 DWM 画好圆角，不再自己裁区域。</summary>
    private static bool _nativeCorners;

    public static void Apply(Window window, double radiusDip = 10)
    {
        window.SourceInitialized += (_, _) =>
        {
            if (TryEnableNativeCorners(window))
            {
                _nativeCorners = true;
                return;
            }

            Update(window, radiusDip);
        };

        window.Loaded += (_, _) => Update(window, radiusDip);
        window.SizeChanged += (_, _) => Update(window, radiusDip);

        // 最大化时窗口应该直角铺满，还原后再切回圆角
        window.StateChanged += (_, _) => Update(window, radiusDip);
    }

    private static bool TryEnableNativeCorners(Window window)
    {
        if (Environment.OSVersion.Version.Build < 22000)
            return false;

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return false;

        var preference = DwmwcpRound;
        return DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref preference, sizeof(int)) == 0;
    }

    private static void Update(Window window, double radiusDip)
    {
        if (_nativeCorners)
            return;

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        if (window.WindowState == WindowState.Maximized)
        {
            // 传 IntPtr.Zero = 撤销区域，整块矩形都可见
            SetWindowRgn(hwnd, IntPtr.Zero, true);
            return;
        }

        if (!GetWindowRect(hwnd, out var rect))
            return;

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0)
            return;

        // 区域用的是物理像素，所以要按 DPI 放大；椭圆宽高 = 2 × 半径
        var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        var diameter = Math.Max(2, (int)Math.Round(radiusDip * scale * 2));

        // +1 让右/下边缘不被裁掉一行像素
        var region = CreateRoundRectRgn(0, 0, width + 1, height + 1, diameter, diameter);
        if (region == IntPtr.Zero)
            return;

        // SetWindowRgn 之后区域归系统所有，不能再 DeleteObject
        SetWindowRgn(hwnd, region, true);
    }
}
