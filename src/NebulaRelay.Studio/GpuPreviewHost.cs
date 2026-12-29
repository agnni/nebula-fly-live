using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace NebulaRelay.Studio;

// The native child renders pixels only. Studio retains framing, chrome and safety plates.
internal sealed class GpuPreviewHost : HwndHost
{
    internal nint Window { get; private set; }

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        const uint VisibleChildClipped = 0x56000000;
        Window = CreateWindowExW(0, "STATIC", "", VisibleChildClipped, 0, 0, 1, 1, parent.Handle, 0, 0, 0);
        if (Window == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        return new(this, Window);
    }

    protected override void DestroyWindowCore(HandleRef handle)
    {
        DestroyWindow(handle.Handle);
        Window = 0;
    }

    [DllImport("user32", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string kind, string title, uint style, int x, int y,
        int width, int height, nint parent, nint menu, nint module, nint param);
    [DllImport("user32", ExactSpelling = true)]
    private static extern bool DestroyWindow(nint hwnd);
}
