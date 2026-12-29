using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using NebulaRelay.Output;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

/// <summary>Independent local sink. The Studio dispatcher only replaces one pending sample.</summary>
internal sealed class SpoutOutput
{
    internal sealed record State(string Name, string Adapter, int Width, int Height, OutputMode Mode,
        long Frames, long Replaced, long Rejected, bool Closed, string? Failure, double MaxNativeSendMs = 0, double MaxProtectionMs = 0);
    private sealed record Sample(BgraBufferLease? Lease, int Width, int Height, OutputMode Mode, long Offered = 0, long Grant = 0);
    private readonly object gate = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private Sample? pending;
    private State state;
    private bool done, protectedMode = true, inFlightLive;
    private long replaced, rejected, grant;

    private readonly bool dry;
    private bool lastPlate;
    internal void FinishBlack(int width,int height)
    {
        lock(gate)
        {
            if(done)return;
            grant++;
            lastPlate=true;
            protectedMode=true;
            Replace(new(null,width,height,OutputMode.Black,Stopwatch.GetTimestamp()));
        }
    }
    private readonly ulong gpu;
    private readonly int raster;
    internal SpoutOutput(string name,bool simulate=false,ulong peer=0,int width=0)
    {
        dry=simulate; gpu=peer; raster=width;
        state = new(name, "", 0, 0, OutputMode.Black, 0, 0, 0, false, null);
        Completion = Task.Run(RunAsync);
    }

    internal Task<State> Completion { get; }
    internal State Snapshot => Volatile.Read(ref state);

    internal void Protect(OutputMode mode, int width, int height)
    {
        lock (gate)
        {
            if (done || lastPlate) return;
            grant++;
            protectedMode = true;
            if (pending is { Lease: null } same && same.Width == width && same.Height == height && same.Mode == mode) return;
            if (!inFlightLive && pending is null && Snapshot is { } current &&
                current.Width == width && current.Height == height && current.Mode == mode) return;
            Replace(new(null, width, height, mode, Stopwatch.GetTimestamp()));
        }
    }

    internal void Offer(BgraBufferLease lease, int width, int height)
    {
        lock (gate)
        {
            if (done) return;
            if(lastPlate)return;
            protectedMode = false;
            Replace(new(lease.Retain(), width, height, OutputMode.Live,Stopwatch.GetTimestamp(),grant));
        }
    }

    private void Replace(Sample next)
    {
        if (pending?.Lease is { } old) { old.Dispose(); Interlocked.Increment(ref replaced); }
        pending = next;
        if (wake.CurrentCount == 0) wake.Release();
    }

    internal void Stop()
    {
        lock (gate)
        {
            if (done) return;
            done = true;
            pending?.Lease?.Dispose();
            pending = null;
            if (wake.CurrentCount == 0) wake.Release();
        }
    }

    // Run the fit on the sender worker, before the final age and grant fence.
    internal static BgraBufferLease Canvas(BgraBufferLease input,int width,int height,int target)
    {
        if(target==0 || (width==target && height==1080))return input.Retain();
        var result=BgraBufferLease.RentShared(checked(target*1080*4));
        try
        {
            CleanRaster.Fit(input.Buffer,width,height,result.Buffer,target,1080);
            return result;
        }
        catch {result.Dispose();throw;}
    }

    private async Task<State> RunAsync()
    {
        nint sender = 0;
        try
        {
            ulong adapter=0;
            if(!dry)sender=OpenWithActivationContext(Snapshot.Name,gpu,raster,out adapter);
            if(!dry && sender==0) throw new InvalidOperationException("Spout DX11 device or sender unavailable.");
            string node = adapter.ToString("X16");
            while (true)
            {
                await wake.WaitAsync().ConfigureAwait(false);
                Sample? item;
                lock (gate)
                {
                    if (done) break;
                    item = pending;
                    pending = null;
                }
                if (item is null) continue;
                using var source = item.Lease ?? MakePlate(item);
                using var lease = Canvas(source,item.Width,item.Height,raster);
                if(raster!=0)item=item with {Width=raster,Height=1080};
                lock (gate)
                {
                    if (done) break;
                    if (item.Mode == OutputMode.Live && (item.Grant!=grant || protectedMode || Stopwatch.GetElapsedTime(item.Offered)>=SignalFreshness.WarnAfter)) { Interlocked.Increment(ref rejected); continue; }
                    inFlightLive = item.Mode == OutputMode.Live;
                    // Native send can be slow. It never runs on Studio's dispatcher.
                    // A frame already committed here may finish before the new plate.
                }
                long started = Stopwatch.GetTimestamp();
                if(dry && (lease.Buffer.Length<item.Width*item.Height*4 ||
                    item.Mode==OutputMode.Black && BitConverter.ToUInt32(lease.Buffer)!=0xff000000))
                    throw new InvalidOperationException("Invalid test surface");
                if (!dry && !Send(sender, lease, item.Width, item.Height)) throw new InvalidOperationException("Spout send failed.");
                Volatile.Write(ref state, new(Snapshot.Name, node, item.Width, item.Height, item.Mode,
                    Snapshot.Frames + 1, Interlocked.Read(ref replaced), Interlocked.Read(ref rejected), false, null,
                    Math.Max(Snapshot.MaxNativeSendMs, Stopwatch.GetElapsedTime(started).TotalMilliseconds),
                    item.Mode!=OutputMode.Live && item.Offered > 0 ? Math.Max(Snapshot.MaxProtectionMs, Stopwatch.GetElapsedTime(item.Offered).TotalMilliseconds) : Snapshot.MaxProtectionMs));
                lock (gate) {inFlightLive=false; if(lastPlate && item.Mode==OutputMode.Black)break;}
            }
        }
        catch (Exception error) when (error is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or Win32Exception)
        {
            Volatile.Write(ref state, Snapshot with { Failure = error.Message });
        }
        finally
        {
            Stop();
            if (sender != 0) Close(sender);
            Volatile.Write(ref state, Snapshot with { Closed = true, Replaced = replaced, Rejected = rejected });
            wake.Dispose();
        }
        return Snapshot;
    }

    internal static BgraBufferLease SafetyFrame(OutputMode mode,int width,int height) =>
        MakePlate(new(null,width,height,mode));

    private static BgraBufferLease MakePlate(Sample plate)
    {
        var lease = BgraBufferLease.RentShared(checked(plate.Width * plate.Height * 4));
        var colors = MemoryMarshal.Cast<byte, uint>(lease.Buffer.AsSpan(0, plate.Width * plate.Height * 4));
        colors.Fill(0xff000000);
        if (plate.Mode == OutputMode.Bars)
        {
            ReadOnlySpan<uint> palette = [0xffffffff, 0xffffff00, 0xff00ffff, 0xff00ff00, 0xffff00ff, 0xffff0000, 0xff0000ff];
            for (int y = 0; y * 5 < plate.Height * 4; y++)
                for (int x = 0; x < plate.Width; x++) colors[y * plate.Width + x] = palette[x * 7 / plate.Width];
        }
        return lease;
    }

    private static unsafe bool Send(nint sender, BgraBufferLease lease, int width, int height)
    {
        fixed (byte* pixels = lease.Buffer) return SendImage(sender, (nint)pixels, width, height, width * 4) == 1;
    }

    // When hosted by dotnet.exe, activate the SDK's Windows Common Controls v6
    // dependency on the loading thread before resolving native imports.
    private static nint OpenWithActivationContext(string name, ulong expected,int width,out ulong adapter)
    {
        var settings = new ActivationContext
        {
            Size = Marshal.SizeOf<ActivationContext>(),
            Source = Path.Combine(AppContext.BaseDirectory, "SpoutStudio.dll.manifest")
        };
        nint context = CreateActCtxW(in settings);
        if (context == new nint(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            if (!ActivateActCtx(context, out nuint cookie)) throw new Win32Exception(Marshal.GetLastWin32Error());
            try { var ptr=Open(name,expected,width,1080,out adapter,out int code);
                if(ptr==0) throw new InvalidOperationException(code switch
                {1=>"Missing34",2=>"Unknown34",3=>"GPU34",4=>"Conflict34",_=>"Native34"});
                return ptr; }
            finally { DeactivateActCtx(0, cookie); }
        }
        finally { ReleaseActCtx(context); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ActivationContext
    {
        public int Size;
        public uint Flags;
        public string Source;
        public ushort ProcessorArchitecture;
        public ushort Language;
        public nint AssemblyDirectory, ResourceName, ApplicationName, Module;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint CreateActCtxW(in ActivationContext context);
    [DllImport("kernel32", ExactSpelling = true, SetLastError = true)]
    private static extern bool ActivateActCtx(nint context, out nuint cookie);
    [DllImport("kernel32", ExactSpelling = true)]
    private static extern bool DeactivateActCtx(uint flags, nuint cookie);
    [DllImport("kernel32", ExactSpelling = true)]
    private static extern void ReleaseActCtx(nint context);

    [DllImport("SpoutStudio", EntryPoint = "Open33", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern nint Open(string name, ulong expected,int width,int height,out ulong adapter,out int code);
    [DllImport("SpoutStudio", EntryPoint = "NebulaSpoutSend", ExactSpelling = true)]
    private static extern int SendImage(nint sender, nint pixels, int width, int height, int pitch);
    [DllImport("SpoutStudio", EntryPoint = "NebulaSpoutClose", ExactSpelling = true)]
    private static extern void Close(nint sender);
}
