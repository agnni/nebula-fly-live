using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using NebulaRelay.StrategicAv;

namespace NebulaRelay.Studio;

// One D3D11 compute device and immediate context. A single AV worker is the
// only caller of Process; Studio waits for that worker before disposal.
internal sealed unsafe class StrategicProgramGpu : IDisposable
{
    private readonly List<nint> owned = [];
    private readonly InstantMotion motion = new();
    private readonly int width, height;
    private readonly CubeLut? lut;
    private readonly bool scalarReadback;
    private nint device, context, source, destination, staging, constants, destinationView, sourceView, lutView, sampler, shader;

    [StructLayout(LayoutKind.Sequential)]
    private struct Desc2
    {
        internal uint Width, Height, Levels, Arrays, Format, Samples, Quality, Usage, Bind, Cpu, Flags;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Desc3
    {
        internal uint Width, Height, Depth, Levels, Format, Usage, Bind, Cpu, Flags;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BufferDesc
    {
        internal uint Length, Usage, Bind, Cpu, Flags, Stride;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Initial
    {
        internal nint Data;
        internal uint Row, Slice;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Mapped
    {
        internal nint Data;
        internal uint Row, Depth;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Sampler
    {
        internal uint Filter, U, V, W;
        internal float Bias;
        internal uint MaxAniso, Compare;
        internal Vector4 Border;
        internal float Minimum, Maximum;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Profile
    {
        internal uint Width, Height;
        internal float Zoom, Lens, Tan, Brightness, Contrast, Saturation;
        internal Vector2 Motion;
        internal float Strength, Side;
        internal Vector3 Minimum;
        internal float Active;
        internal Vector3 InverseDomain;
        internal float Padding;
        internal Vector4 ColorGain;
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(nint adapter, uint driver, nint software, uint flags,
        uint* levels, uint count, uint sdk, nint* device, uint* actualLevel, nint* context);

    public StrategicProgramGpu(int width, int height, CubeLut? lut, bool scalarReadback = false)
    {
        CleanEdition.RequireImageLabs();
        this.width = width;
        this.height = height;
        this.lut = lut;
        this.scalarReadback = scalarReadback;
        try
        {
            nint d, ctx;
            uint required = 0xb000, actual;
            Check(D3D11CreateDevice(0, 1, 0, 0, &required, 1, 7, &d, &actual, &ctx), "D3D11 device");
            device = Own(d);
            context = Own(ctx);
            source = MakeImage(87, 0, 8, 0);
            destination = MakeImage(28, 0, 128, 0);
            staging = MakeImage(28, 3, 0, 0x20000);
            sourceView = MakeView(source, 7);
            destinationView = MakeView(destination, 8);

            uint side = (uint)(lut?.Side ?? 2);
            Vector4[] values = new Vector4[checked((int)(side * side * side))];
            if (lut is not null)
            {
                var rows = lut.Entries;
                for (int i = 0; i < values.Length; i++) values[i] = new(rows[i], 1);
            }
            Desc3 volume = new() { Width = side, Height = side, Depth = side, Levels = 1, Format = 2, Bind = 8 };
            fixed (Vector4* pixels = values)
            {
                Initial initializer = new() { Data = (nint)pixels, Row = side * 16, Slice = side * side * 16 };
                nint texture;
                Check(((delegate* unmanaged[Stdcall]<nint, Desc3*, Initial*, nint*, int>)Method(device, 6))
                    (device, &volume, &initializer, &texture), "LUT texture");
                lutView = MakeView(Own(texture), 7);
            }
            BufferDesc buffer = new() { Length = (uint)sizeof(Profile), Bind = 4 };
            nint constant;
            Check(((delegate* unmanaged[Stdcall]<nint, BufferDesc*, nint, nint*, int>)Method(device, 3))
                (device, &buffer, 0, &constant), "program constants");
            constants = Own(constant);

            var configuration = new Sampler { Filter = 0x15, U = 3, V = 3, W = 3, MaxAniso = 1, Compare = 1, Maximum = 64 };
            nint state;
            Check(((delegate* unmanaged[Stdcall]<nint, Sampler*, nint*, int>)Method(device, 23))
                (device, &configuration, &state), "program sampler");
            sampler = Own(state);

            byte[] code = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "ProgramFx.cso"));
            fixed (byte* bytes = code)
            {
                nint program;
                Check(((delegate* unmanaged[Stdcall]<nint, byte*, nuint, nint, nint*, int>)Method(device, 18))
                    (device, bytes, (nuint)code.Length, 0, &program), "program compute shader");
                shader = Own(program);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public bool Matches(int w, int h, CubeLut? cube) => width == w && height == h && ReferenceEquals(cube, lut);

    internal (double Submit, double Map, double PixelCopy) Timings { get; private set; }

    public void Process(ReadOnlySpan<byte> pixels, Span<byte> output, Look look, long epoch, bool readback = true)
    {
        ObjectDisposedException.ThrowIf(context == 0, this);
        if (pixels.Length != width * height * 4 || (readback && pixels.Length != output.Length))
            throw new ArgumentException("D3D11 frame dimensions differ.");
        Vector2 motionOffset = look.Instant && look.MotionIntensity > 0 ? motion.Track(pixels, width, height, epoch) * look.MotionIntensity : Vector2.Zero;
        var profile = new Profile
        {
            Width = (uint)width, Height = (uint)height, Zoom = look.Zoom, Lens = look.LensStrength,
            Tan = MathF.Tan(look.FovDegrees * MathF.PI / 360), Brightness = look.Brightness, Contrast = look.Contrast,
            Saturation = look.Saturation, Motion = motionOffset, Strength = lut is null ? 0 : look.LutStrength,
            Side = lut?.Side ?? 0, Minimum = lut?.DomainMinimum ?? Vector3.Zero,
            InverseDomain = lut is null ? Vector3.One : Vector3.One / lut.DomainRange, Active = 1, ColorGain = new(look.ChromaticGain, 1)
        };
        long submit = System.Diagnostics.Stopwatch.GetTimestamp();
        fixed (byte* data = pixels)
            Update(source, (nint)data, (uint)(width * 4));
        Update(constants, (nint)(&profile), 0);
        nint* resources = stackalloc nint[2] { sourceView, lutView };
        nint samplerPointer = sampler, bufferPointer = constants, outputPointer = destinationView;
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Method(context, 67))(context, 0, 2, resources);
        var assignUav = (delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, nint, void>)Method(context, 68);
        assignUav(context, 0, 1, &outputPointer, 0);
        ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)Method(context, 69))(context, shader, 0, 0);
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Method(context, 70))(context, 0, 1, &samplerPointer);
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Method(context, 71))(context, 0, 1, &bufferPointer);
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, void>)Method(context, 41))
            (context, (uint)(width + 15) / 16, (uint)(height + 15) / 16, 1);
        outputPointer = 0;
        assignUav(context, 0, 1, &outputPointer, 0);
        if (!readback)
        {
            Timings = (System.Diagnostics.Stopwatch.GetElapsedTime(submit).TotalMilliseconds, 0, 0);
            return;
        }
        ((delegate* unmanaged[Stdcall]<nint, nint, nint, void>)Method(context, 47))(context, staging, destination);
        long map = System.Diagnostics.Stopwatch.GetTimestamp();
        Mapped read;
        Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, Mapped*, int>)Method(context, 14))
            (context, staging, 0, 1, 0, &read), "program readback");
        long copied = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var target = MemoryMarshal.Cast<byte, uint>(output);
            for (int y = 0; y < height; y++)
            {
                var row = new ReadOnlySpan<uint>((void*)(read.Data + (nint)(y * read.Row)), width);
                var destination = target.Slice(y * width, width);
                int x = 0;
                if (!scalarReadback && Vector.IsHardwareAccelerated)
                {
                    var unchanged = new Vector<uint>(0xff00ff00u);
                    var low = new Vector<uint>(0xffu);
                    for (; x <= width - Vector<uint>.Count; x += Vector<uint>.Count)
                    {
                        var packed = new Vector<uint>(row.Slice(x));
                        ((packed & unchanged) | Vector.ShiftLeft(packed & low, 16) |
                            (Vector.ShiftRightLogical(packed, 16) & low)).CopyTo(destination.Slice(x));
                    }
                }
                for (; x < width; x++)
                {
                    uint rgba = row[x];
                    destination[x] = (rgba & 0xff00ff00u) | ((rgba & 0xffu) << 16) | ((rgba >> 16) & 0xffu);
                }
            }
        }
        finally
        {
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)Method(context, 15))(context, staging, 0);
            Timings = (System.Diagnostics.Stopwatch.GetElapsedTime(submit, map).TotalMilliseconds,
                System.Diagnostics.Stopwatch.GetElapsedTime(map, copied).TotalMilliseconds,
                System.Diagnostics.Stopwatch.GetElapsedTime(copied).TotalMilliseconds);
        }
    }

    private nint MakeImage(uint format, uint usage, uint bind, uint access)
    {
        Desc2 desc = new() { Width = (uint)width, Height = (uint)height, Levels = 1, Arrays = 1,
            Format = format, Samples = 1, Usage = usage, Bind = bind, Cpu = access };
        nint output;
        Check(((delegate* unmanaged[Stdcall]<nint, Desc2*, nint, nint*, int>)Method(device, 5))
            (device, &desc, 0, &output), "program texture");
        return Own(output);
    }

    private nint MakeView(nint resource, int slot)
    {
        nint view;
        Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)Method(device, slot))
            (device, resource, 0, &view), "shader view");
        return Own(view);
    }

    private void Update(nint item, nint data, uint pitch) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, uint, nint, nint, uint, uint, void>)Method(context, 48))
            (context, item, 0, 0, data, pitch, 0);

    private nint Own(nint item) { owned.Add(item); return item; }
    private static nint Method(nint item, int slot) => (*((nint**)item))[slot];

    private static void Check(int status, string operation)
    {
        if (status < 0) throw new IOException($"{operation} HRESULT 0x{status:X8}");
    }

    private nint previewChain, previewWindow;

    internal int Present06(nint window)
    {
        if (previewWindow != window)
        {
            ReleasePreview06();
            int status = CreatePreview06(device, window, (uint)width, (uint)height, out previewChain);
            if (status < 0) return status;
            previewWindow = window;
        }
        return PresentPreview06(previewChain, context, destination);
    }

    private void ReleasePreview06()
    {
        if (previewChain != 0) ClosePreview06(previewChain);
        previewChain = previewWindow = 0;
    }

    [DllImport("GpuPreview", EntryPoint = "NebulaCreatePreview", ExactSpelling = true)]
    private static extern int CreatePreview06(nint device, nint window, uint width, uint height, out nint preview);
    [DllImport("GpuPreview", EntryPoint = "NebulaPresent", ExactSpelling = true)]
    private static extern int PresentPreview06(nint preview, nint context, nint texture);
    [DllImport("GpuPreview", EntryPoint = "NebulaClosePreview", ExactSpelling = true)]
    private static extern void ClosePreview06(nint preview);

    public void Dispose()
    {
        ReleasePreview06();
        for (int i = owned.Count - 1; i >= 0; i--)
        {
            var item = owned[i];
            ((delegate* unmanaged[Stdcall]<nint, uint>)Method(item, 2))(item);
        }
        owned.Clear();
        context = 0;
    }
}
