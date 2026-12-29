// SPDX-FileCopyrightText: 2026 Geovanni Lima
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace NebulaRelay.Studio;

// Use desktop pixels for native positioning, including negative monitor origins.
internal readonly record struct PixelBox(int X, int Y, int W, int H)
{
    internal PixelBox Fit(PixelBox area, bool center)
    {
        var w = Math.Clamp(W, 1, area.W);
        var h = Math.Clamp(H, 1, area.H);
        return new(center ? area.X + (area.W - w) / 2 : Math.Clamp(X, area.X, area.X + area.W - w),
                   center ? area.Y + (area.H - h) / 2 : Math.Clamp(Y, area.Y, area.Y + area.H - h), w, h);
    }
    internal (int Width, int Height) Tracking(int dpi) =>
        (Math.Min(W, 640 * dpi / 96), Math.Min(H, 320 * dpi / 96));

    internal PixelBox MaxInfo(PixelBox monitor) => this with { X = X - monitor.X, Y = Y - monitor.Y };
}

// Preserve the title bar at natural DPI. Only the workspace may scroll.
internal sealed class WorkspaceViewport : ScrollViewer
{
    private readonly FrameworkElement body;
    private bool clean;
    internal WorkspaceViewport(FrameworkElement content)
    {
        body = content;
        Content = content;
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        CanContentScroll = false;
        HorizontalScrollBarVisibility = VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        SizeChanged += (_, _) => Adapt();
    }
    internal void SetClean(bool value)
    {
        clean = value;
        Adapt();
    }
    private void Adapt()
    {
        // If one bar consumes the last available space, allow the other axis too.
        var x = !clean && ActualWidth < 960;
        var y = !clean && ActualHeight < 614;
        if (y && ActualWidth < 960 + SystemParameters.VerticalScrollBarWidth) x = true;
        if (x && ActualHeight < 614 + SystemParameters.HorizontalScrollBarHeight) y = true;
        body.Width = x ? 960 : double.NaN;
        body.Height = y ? 614 : double.NaN;
        HorizontalScrollBarVisibility = x ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        VerticalScrollBarVisibility = y ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        if (!x) ScrollToLeftEnd();
        if (!y) ScrollToTop();
    }
}

internal partial class StudioWindow
{
    private readonly WorkspaceViewport fitViewport;
    private bool fitPending;
    [DllImport("user32.dll", EntryPoint = "GetWindowRect")]
    private static extern bool ReadOuter(nint window, out NativeRect rect);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);
    private static PixelBox Box(NativeRect r) => new(r.Left, r.Top, r.Right-r.Left, r.Bottom-r.Top);

    private static bool Area(nint hwnd, out PixelBox monitor, out PixelBox work)
    {
        var h = MonitorFromWindow(hwnd, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var ok = h != 0 && GetMonitorInfo(h, ref info);
        monitor = Box(info.Monitor);
        work = Box(info.Work);
        return ok && work.W > 0 && work.H > 0;
    }
    private void AttachFit(nint hwnd)
    {
        HwndSource.FromHwnd(hwnd)?.AddHook(FitMessage);
        Loaded += (_, _) => FitNormal(false);
        StateChanged += (_, _) => QueueFit();
        DpiChanged += (_, _) => QueueFit();
        FitNormal(true);
    }
    private void QueueFit()
    {
        if (fitPending) return;
        fitPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            fitPending = false;
            if (IsVisible) FitNormal(false);
        }));
    }
    private void FitNormal(bool center)
    {
        if (fullscreenMonitor != null || WindowState != WindowState.Normal) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0 || !Area(hwnd, out _, out var work) || !ReadOuter(hwnd, out var bounds)) return;
        var before = Box(bounds);
        var fit = before.Fit(work, center);
        if (fit != before) _ = SetWindowPos(hwnd, 0, fit.X, fit.Y, fit.W, fit.H, 0x14);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct TrackInfo
    {
        public int A, B, MaxW, MaxH, X, Y, MinW, MinH, TrackW, TrackH;
    }
    private nint FitMessage(nint hwnd, int msg, nint w, nint l, ref bool handled)
    {
        if (fullscreenMonitor != null) return 0;
        // WPF applies WM_DPICHANGED first. Clamp the resulting rectangle on the dispatcher.
        if (msg is 0x02E0 or 0x007E or 0x0232 || (msg == 0x001A && w == 0x002F)) QueueFit();
        if (msg != 0x0024 || l == 0 || !Area(hwnd, out var monitor, out var work)) return 0;
        var m = Marshal.PtrToStructure<TrackInfo>(l);
        var max = work.MaxInfo(monitor);
        (m.X, m.Y, m.MaxW, m.MaxH) = (max.X, max.Y, max.W, max.H);
        (m.MinW, m.MinH) = work.Tracking(Math.Max(96, (int)GetDpiForWindow(hwnd)));
        Marshal.StructureToPtr(m, l, false);
        handled = true;
        return 0;
    }
}
