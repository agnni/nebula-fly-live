using System.Runtime.InteropServices;
using NebulaRelay.Output;

namespace NebulaRelay.Studio;

internal sealed class WindowsDisplayTopology(Func<nint> operatorWindow) : IDisplayTopology
{
    private const uint ActivePaths = 2;
    private const int InsufficientBuffer = 122;
    private const uint HdmiConnector = 5;
    private sealed record Route(string DevicePath, string Name, bool Available, int Width, int Height, double? Hz, uint Connector);
    private readonly HashSet<string> hdmi = new(StringComparer.Ordinal);

    public bool IsHdmi(string id) => hdmi.Contains(id);

    public IReadOnlyList<OutputDisplay> Read()
    {
        var routes = ReadRoutes();
        hdmi.Clear();
        var catalog = new List<OutputDisplay>();
        nint previous = SetThreadDpiAwarenessContext(-4);
        try
        {
            nint currentOperator = MonitorFromWindow(operatorWindow(), 0);
            if (!EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
            {
                var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                if (!GetMonitorInfo(monitor, ref info)) return true;
                routes.TryGetValue(info.Device, out var candidates);
                Route? route = candidates is [var single] ? single : null;
                var rect = info.Monitor;
                // Use the monitor's desktop scale rather than DPI virtualized to the caller's process.
                uint? dpi = GetScaleFactorForMonitor(monitor, out int percent) == 0 && percent > 0
                    ? (uint)Math.Round(96.0 * percent / 100) : null;
                bool available = route is { Available: true } && !string.IsNullOrWhiteSpace(route.DevicePath);
                string id = available ? $"{route!.DevicePath}|{info.Device}" : info.Device;
                if (available && route!.Connector == HdmiConnector) hdmi.Add(id);
                catalog.Add(new(id, string.IsNullOrWhiteSpace(route?.Name) ? info.Device : route.Name,
                    (info.Flags & 1) != 0, available,
                    new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top),
                    route?.Width ?? 0, route?.Height ?? 0, route?.Hz, dpi, dpi)
                { OperatorDisplay = monitor == currentOperator });
                return true;
            }, 0)) return [];
        }
        finally { if (previous != 0) _ = SetThreadDpiAwarenessContext(previous); }
        return catalog.OrderByDescending(d => d.Primary).ThenBy(d => d.Bounds.X).ThenBy(d => d.Bounds.Y).ToArray();
    }

    private static Dictionary<string, List<Route>> ReadRoutes()
    {
        var routes = new Dictionary<string, List<Route>>(StringComparer.OrdinalIgnoreCase);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (GetDisplayConfigBufferSizes(ActivePaths, out uint pathCount, out uint modeCount) != 0 ||
                pathCount is 0 or > 256 || modeCount is 0 or > 1024) return routes;
            var paths = new PathInfo[pathCount];
            var modes = new ModeInfo[modeCount];
            int status = QueryDisplayConfig(ActivePaths, ref pathCount, paths, ref modeCount, modes, 0);
            if (status == InsufficientBuffer) continue;
            if (status != 0) return routes;
            for (int i = 0; i < pathCount; i++)
            {
                var path = paths[i];
                var source = new SourceName { Header = new(1, Marshal.SizeOf<SourceName>(), path.Source.Adapter, path.Source.Id) };
                if (GetSourceName(ref source) != 0) continue;
                var target = new TargetName { Header = new(2, Marshal.SizeOf<TargetName>(), path.Target.Adapter, path.Target.Id) };
                bool known = GetTargetName(ref target) == 0;
                uint mode = path.Target.ModeIndex;
                var timing = mode < modeCount && modes[mode].Kind == 2 ? modes[mode] : default;
                var rate = path.Target.Refresh;
                double? hz = rate.Numerator > 0 && rate.Denominator > 0 ? (double)rate.Numerator / rate.Denominator : null;
                if (!routes.TryGetValue(source.Name, out var list)) routes[source.Name] = list = [];
                list.Add(new(target.DevicePath ?? "", target.FriendlyName ?? "", known && path.Target.Available != 0,
                    timing.Width, timing.Height, hz, path.Target.Technology));
            }
            break;
        }
        return routes;
    }

    internal static bool Place(nint window, PixelBounds bounds)
    {
        nint previous = SetThreadDpiAwarenessContext(-4);
        try
        {
            return SetWindowPos(window, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x14) &&
                GetWindowRect(window, out var rect) && rect.Left == bounds.X && rect.Top == bounds.Y &&
                rect.Right - rect.Left == bounds.Width && rect.Bottom - rect.Top == bounds.Height;
        }
        finally { if (previous != 0) _ = SetThreadDpiAwarenessContext(previous); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Luid { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] private struct Rational { public uint Numerator, Denominator; }
    [StructLayout(LayoutKind.Sequential)] private struct SourceInfo { public Luid Adapter; public uint Id, ModeIndex, Status; }
    [StructLayout(LayoutKind.Sequential)] private struct TargetInfo
    {
        public Luid Adapter;
        public uint Id, ModeIndex, Technology, Rotation, Scaling;
        public Rational Refresh;
        public uint ScanLineOrdering;
        public int Available;
        public uint Status;
    }
    [StructLayout(LayoutKind.Sequential)] private struct PathInfo { public SourceInfo Source; public TargetInfo Target; public uint Flags; }
    // DISPLAYCONFIG_MODE_INFO with the fields used from its target video signal union.
    [StructLayout(LayoutKind.Explicit, Size = 64)] private struct ModeInfo
    {
        [FieldOffset(0)] public uint Kind;
        [FieldOffset(40)] public int Width;
        [FieldOffset(44)] public int Height;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Header(uint kind, int size, Luid adapter, uint id)
    {
        public uint Kind = kind;
        public int Size = size;
        public Luid Adapter = adapter;
        public uint Id = id;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct SourceName
    {
        public Header Header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct TargetName
    {
        public Header Header;
        public uint Flags, Technology;
        public ushort EdidManufacturer, EdidProduct;
        public uint Connector;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string FriendlyName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DevicePath;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    private delegate bool MonitorCallback(nint monitor, nint dc, nint rect, nint context);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint rect, MonitorCallback callback, nint context);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("shcore.dll")] private static extern int GetScaleFactorForMonitor(nint monitor, out int percent);
    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint paths,
        [Out] PathInfo[] pathInfo, ref uint modes, [Out] ModeInfo[] modeInfo, nint topology);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int GetSourceName(ref SourceName name);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int GetTargetName(ref TargetName name);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
}
