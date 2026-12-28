using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace AxePower.App.Helpers;

public sealed record DisplayMonitorInfo(
    int Index,
    string Name,
    int Left,
    int Top,
    int Width,
    int Height)
{
    public string Label => $"Display {Index + 1} ({Width}x{Height})";
}

/// <summary>
/// Captures live desktop frames from a chosen monitor using Win32 GDI BitBlt into a frozen
/// WPF <see cref="BitmapSource"/> with zero external dependencies.
/// </summary>
public static class ScreenCaptureHelper
{
    private const int SRCCOPY = 0x00CC0020;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hDC, int nWidth, int nHeight);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight, IntPtr hdcSrc, int nXSrc, int nYSrc, int dwRop);

    public static IReadOnlyList<DisplayMonitorInfo> GetMonitors()
    {
        var monitors = new List<DisplayMonitorInfo>();
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr _, ref RECT _, IntPtr _) =>
            {
                var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfo(hMonitor, ref info))
                {
                    monitors.Add(new DisplayMonitorInfo(
                        monitors.Count,
                        info.szDevice,
                        info.rcMonitor.Left,
                        info.rcMonitor.Top,
                        info.rcMonitor.Right - info.rcMonitor.Left,
                        info.rcMonitor.Bottom - info.rcMonitor.Top));
                }
                return true;
            }, IntPtr.Zero);
        }
        catch (Exception)
        {
            // Fallback to primary screen dimensions if monitor enumeration fails.
        }

        if (monitors.Count == 0)
        {
            monitors.Add(new DisplayMonitorInfo(
                0,
                "Primary",
                0,
                0,
                Math.Max(800, (int)SystemParameters.PrimaryScreenWidth),
                Math.Max(600, (int)SystemParameters.PrimaryScreenHeight)));
        }

        return monitors;
    }

    public static BitmapSource? CaptureMonitorFrame(DisplayMonitorInfo monitor)
    {
        IntPtr desktopHwnd = GetDesktopWindow();
        IntPtr srcDc = IntPtr.Zero;
        IntPtr destDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldObj = IntPtr.Zero;

        try
        {
            srcDc = GetWindowDC(desktopHwnd);
            if (srcDc == IntPtr.Zero) return null;

            destDc = CreateCompatibleDC(srcDc);
            if (destDc == IntPtr.Zero) return null;

            hBitmap = CreateCompatibleBitmap(srcDc, monitor.Width, monitor.Height);
            if (hBitmap == IntPtr.Zero) return null;

            oldObj = SelectObject(destDc, hBitmap);
            if (!BitBlt(destDc, 0, 0, monitor.Width, monitor.Height, srcDc, monitor.Left, monitor.Top, SRCCOPY))
                return null;

            var source = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch (Exception)
        {
            // Capture can fail transiently during UAC/secure desktop transitions.
            return null;
        }
        finally
        {
            if (oldObj != IntPtr.Zero && destDc != IntPtr.Zero) SelectObject(destDc, oldObj);
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (destDc != IntPtr.Zero) DeleteDC(destDc);
            if (srcDc != IntPtr.Zero) ReleaseDC(desktopHwnd, srcDc);
        }
    }
}
