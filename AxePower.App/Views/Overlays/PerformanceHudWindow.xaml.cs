using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using AxePower.Core.Models;

namespace AxePower.App.Views.Overlays;

public partial class PerformanceHudWindow : Window
{
    private const double CornerMargin = 16.0;
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExTopMost = 0x00000008;
    private const int WsExNoActivate = 0x08000000;

    private const uint MonitorDefaultToPrimary = 0x00000001;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const int WmSettingChange = 0x001A;
    private const int WmDisplayChange = 0x007E;

    private static readonly IntPtr HwndTopMost = new(-1);

    private PerformanceHudCorner _corner = PerformanceHudCorner.TopLeft;
    private HwndSource? _hwndSource;
    private bool _closed;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    public PerformanceHudWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int exStyle = GetWindowLong(hwnd, GwlExStyle);
                SetWindowLong(hwnd, GwlExStyle, exStyle | WsExTransparent | WsExToolWindow | WsExNoActivate);
                _hwndSource = HwndSource.FromHwnd(hwnd);
                _hwndSource?.AddHook(WndProc);
            }
            RefreshPositionAndTopmost();
        };
        Loaded += (_, _) => RefreshPositionAndTopmost();
        SizeChanged += (_, _) => RefreshPositionAndTopmost();
        Deactivated += (_, _) => EnsureTopmost();
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        Closed += (_, _) =>
        {
            _closed = true;
            SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
            _hwndSource?.RemoveHook(WndProc);
            _hwndSource = null;
        };
    }

    public PerformanceHudCorner Corner => _corner;

    public void SetCorner(PerformanceHudCorner corner)
    {
        _corner = corner;
        RefreshPositionAndTopmost();
    }

    public void SetMode(PerformanceHudMode mode)
    {
        SimplePanel.Visibility = mode == PerformanceHudMode.Simple ? Visibility.Visible : Visibility.Collapsed;
        FullPanel.Visibility = mode == PerformanceHudMode.Full ? Visibility.Visible : Visibility.Collapsed;
        RefreshPositionAndTopmost();
    }

    public void RefreshPositionAndTopmost()
    {
        if (_closed) return;

        // Ensure measured dimensions are up to date before placing Right/Bottom corners.
        if (ActualWidth <= 0 || ActualHeight <= 0)
        {
            Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        }
        double w = ActualWidth > 0 ? ActualWidth : DesiredSize.Width;
        double h = ActualHeight > 0 ? ActualHeight : DesiredSize.Height;

        Rect workArea = GetMonitorWorkAreaInDips();
        var (left, top) = ComputeCornerPosition(workArea, w, h, _corner, CornerMargin);
        if (Math.Abs(Left - left) > 0.5) Left = left;
        if (Math.Abs(Top - top) > 0.5) Top = top;

        EnsureTopmost();
    }

    public void EnsureTopmost()
    {
        if (_closed) return;
        if (!Topmost) Topmost = true;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !IsVisible) return;

        int exStyle = GetWindowLong(hwnd, GwlExStyle);
        if ((exStyle & WsExTopMost) == 0)
            SetWindowLong(hwnd, GwlExStyle, exStyle | WsExTransparent | WsExToolWindow | WsExNoActivate | WsExTopMost);

        SetWindowPos(hwnd, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    internal Rect GetMonitorWorkAreaInDips()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            IntPtr hMon = MonitorFromWindow(hwnd, MonitorDefaultToPrimary);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (hMon != IntPtr.Zero && GetMonitorInfo(hMon, ref info))
            {
                var source = PresentationSource.FromVisual(this);
                if (source?.CompositionTarget != null)
                {
                    var transform = source.CompositionTarget.TransformFromDevice;
                    Point topLeft = transform.Transform(new Point(info.rcWork.Left, info.rcWork.Top));
                    Point bottomRight = transform.Transform(new Point(info.rcWork.Right, info.rcWork.Bottom));
                    return new Rect(topLeft, bottomRight);
                }
            }
        }

        return SystemParameters.WorkArea;
    }

    internal static (double Left, double Top) ComputeCornerPosition(
        Rect workArea,
        double width,
        double height,
        PerformanceHudCorner corner,
        double margin = CornerMargin)
    {
        double w = Math.Max(0, width);
        double h = Math.Max(0, height);

        double left = corner is PerformanceHudCorner.TopLeft or PerformanceHudCorner.BottomLeft
            ? workArea.Left + margin
            : workArea.Right - w - margin;

        double top = corner is PerformanceHudCorner.TopLeft or PerformanceHudCorner.TopRight
            ? workArea.Top + margin
            : workArea.Bottom - h - margin;

        double maxLeft = Math.Max(workArea.Left, workArea.Right - w);
        double maxTop = Math.Max(workArea.Top, workArea.Bottom - h);

        return (
            Math.Clamp(left, workArea.Left, maxLeft),
            Math.Clamp(top, workArea.Top, maxTop));
    }

    private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SystemParameters.WorkArea) or null)
            Dispatcher.BeginInvoke(RefreshPositionAndTopmost);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg is WmSettingChange or WmDisplayChange)
        {
            Dispatcher.BeginInvoke(RefreshPositionAndTopmost);
        }
        return IntPtr.Zero;
    }

    public void UpdateMetrics(
        double? fps,
        double? frametimeMs,
        double gpuPercent,
        double gpuTempC,
        double cpuPercent,
        double cpuTempC,
        double ramPercent,
        IReadOnlyList<double> graphSamples)
    {
        string fpsText = fps.HasValue && fps.Value > 0 ? $"{Math.Round(fps.Value):0}" : "—";
        string ftText = frametimeMs.HasValue && frametimeMs.Value > 0 ? $"{frametimeMs.Value:0.0} ms" : "— ms";
        string gpuTemp = gpuTempC > 0 ? $" · {gpuTempC:0}°C" : string.Empty;
        string cpuTemp = cpuTempC > 0 ? $" · {cpuTempC:0}°C" : string.Empty;

        SimpleFpsText.Text = fpsText;
        SimpleFrametimeText.Text = ftText;
        SimpleGpuText.Text = $"GPU {gpuPercent:0}%{gpuTemp}";
        SimpleCpuText.Text = $"CPU {cpuPercent:0}%{cpuTemp}";

        FullFpsText.Text = fps.HasValue && fps.Value > 0 ? $"{fpsText} FPS" : "FPS —";
        FullFrametimeText.Text = $"  ·  {ftText}";
        FullGpuText.Text = $"GPU {gpuPercent:0}%";
        FullGpuTempText.Text = gpuTempC > 0 ? $"{gpuTempC:0}°C" : "—°C";
        FullCpuText.Text = $"CPU {cpuPercent:0}%";
        FullCpuTempText.Text = cpuTempC > 0 ? $"{cpuTempC:0}°C" : "—°C";
        FullRamText.Text = $"{ramPercent:0}%";

        UpdateGraph(graphSamples);
        RefreshPositionAndTopmost();
    }

    private void UpdateGraph(IReadOnlyList<double> samples)
    {
        if (FullPanel.Visibility != Visibility.Visible || samples.Count < 2)
        {
            GraphLine.Points.Clear();
            return;
        }

        double width = Math.Max(180, GraphCanvas.ActualWidth);
        double height = Math.Max(26, GraphCanvas.ActualHeight);
        double max = 100.0;
        for (int i = 0; i < samples.Count; i++)
        {
            if (samples[i] > max) max = samples[i];
        }

        var points = new PointCollection(samples.Count);
        double stepX = width / Math.Max(1, samples.Count - 1);
        for (int i = 0; i < samples.Count; i++)
        {
            double x = i * stepX;
            double normalized = Math.Clamp(samples[i] / max, 0.0, 1.0);
            double y = height - (normalized * (height - 4)) - 2;
            points.Add(new Point(x, y));
        }
        GraphLine.Points = points;
    }
}
