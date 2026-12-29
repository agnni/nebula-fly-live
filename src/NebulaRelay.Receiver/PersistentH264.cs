using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace NebulaRelay.Receiver;

// Pinned Windows x64 libavcodec/libavutil public API. The leading layouts below
// are from include/libavcodec/packet.h and include/libavutil/frame.h in that SDK.
internal sealed unsafe class PersistentH264 : IDisposable
{
    internal const string Runtime = "artifacts/phase-strategic-native/bench-03/" +
        "ffmpeg-n8.1.4-43-gfc652537fd-win64-lgpl-shared-8.1/bin";
    private const int Again = -11, End = -541478725;
    private const int PendingLimit = 2 * 1024 * 1024;
    private static readonly Lazy<bool> RuntimeReady = new(VerifyRuntime);
    private nint context, parser, packet, frame, scale;
    private int parserPending, width, height;
    private BgraBufferPool? buffers;
    internal int Errors { get; private set; }
    internal int Corrupt { get; private set; }
    internal int Stale { get; private set; }
    internal int Decoded { get; private set; }
    private readonly bool permissive, guardedRecovery;
    private readonly DecoderBoundary07 boundary07;
    private bool requireAccess;
    private bool strictWasLinked;
    private DecodeSyncState? reportedAccess;
    internal bool Linked07 => boundary07.Linked;
    internal bool IndependentSource => requireAccess && strictWasLinked && boundary07.Linked;
    // A new, unseeded reconstruction is a negative control only. Its AVFrames
    // never reach ConvertFrame. SHOW_ALL exposes preroll for comparison, not display.
    private PersistentH264? contrast;
    private bool divergent, matching, parameterPair;
    private long sample;
    internal bool CompatiblePreview { get; private set; }
    private void DropContrast()
    {
        contrast?.Dispose();
        contrast = null;
        divergent = matching = parameterPair = CompatiblePreview = false;
        sample = 0;
    }

    private bool CompareReturn(FrameHead* primary, ReadOnlyMemory<byte> au)
    {
        bool sps=false, pps=false;
        foreach (var n in H264AnnexB.Enumerate(au))
        {
            sps |= n.Type == 7;
            pps |= n.Type == 8;
        }
        if (contrast == null)
        {
            if (!sps || !pps) return false;
            contrast = new PersistentH264(false, false, true);
        }
        if (primary->Picture != 2 || primary->Format is not (0 or 12) ||
            primary->Width is not (1440 or 1920) || primary->Height != 1080 ||
            !contrast.CompareOnly(au.Span, ++sample, primary, out bool same))
        {
            DropContrast();
            return false;
        }
        if (!same)
        {
            divergent = true;
            matching = parameterPair = CompatiblePreview = false;
            return false;
        }
        // Never count two identical starting states as independent evidence.
        // Require uninterrupted agreement across a complete SPS/PPS repetition.
        if (!divergent) return false;
        if (sps && pps)
        {
            parameterPair |= matching;
            matching = true;
        }
        return CompatiblePreview = parameterPair;
    }

    private bool CompareOnly(ReadOnlySpan<byte> au, long ordinal, FrameHead* main, out bool same)
    {
        same=false;
        if (av_new_packet(packet, au.Length) < 0) throw new OutOfMemoryException();
        try
        {
            var head=(PacketHead*)packet;
            head->Pts=head->Dts=ordinal;
            au.CopyTo(new Span<byte>((void*)head->Data,au.Length));
            if (avcodec_send_packet(context,packet)<0 || avcodec_receive_frame(context,frame)<0) return false;
            var check=(FrameHead*)frame;
            // FFmpeg marks pre-IDR preroll unrecovered even without decode errors.
            // Use it only to veto differences. The actual decoder must be clean.
            if (check->Pts!=ordinal || check->DecodeErrorFlags!=0 || check->Picture!=2 ||
                check->Format!=main->Format || check->Width!=main->Width || check->Height!=main->Height) return false;
            for (int p=0;p<3;p++)
            {
                int w=main->Width>>(p==0?0:1), h=main->Height>>(p==0?0:1);
                if (main->Data[p]==0 || check->Data[p]==0 || main->Stride[p]<w || check->Stride[p]<w) return false;
                for(int y=0;y<h;y++)
                    if (!new ReadOnlySpan<byte>((byte*)main->Data[p]+y*main->Stride[p],w)
                        .SequenceEqual(new ReadOnlySpan<byte>((byte*)check->Data[p]+y*check->Stride[p],w)))
                        return true;
            }
            same=true;
            return true;
        }
        finally { av_frame_unref(frame); av_packet_unref(packet); }
    }

    internal void BeginRetainedEpoch07()
    {
        DropContrast();
        requireAccess = false;
        strictWasLinked = false;
        reportedAccess = null;
        boundary07.BeginRetainedEpoch();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PacketHead { public nint Buffer; public long Pts, Dts; public nint Data; public int Size; }

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameHead
    {
        public fixed long Data[8];
        public fixed int Stride[8];
        public nint Extended;
        public int Width, Height, Samples, Format, Picture, SarNum, SarDen;
        public long Pts, Dts;
        public int TimeNum, TimeDen, Quality;
        public nint Opaque;
        public int Repeat, SampleRate;
        public fixed long Buffer[8];
        public nint ExtendedBuffers;
        public int ExtendedBufferCount;
        public nint SideData;
        public int SideDataCount, Flags, Range, Primaries, Transfer, ColorSpace, ChromaLocation;
        public long BestEffort;
        public nint Metadata;
        public int DecodeErrorFlags;
    }

    static PersistentH264()
    {
        NativeLibrary.SetDllImportResolver(typeof(PersistentH264).Assembly, (name, _, _) =>
        {
            if (name is not ("avcodec-62" or "avutil-60" or "swscale-9")) return 0;
            string path = Path.GetFullPath(Path.Combine(Runtime05(), name + ".dll"));
            nint dll = LoadLibraryEx(path, 0, 0x1100);
            if (dll == 0) throw new DllNotFoundException(path);
            return dll;
        });
    }

    private readonly bool compareOnly;
    internal PersistentH264(bool permissive, bool requireAccess = false) : this(permissive, requireAccess, false) { }
    private PersistentH264(bool permissive, bool requireAccess, bool compareOnly)
    {
        this.permissive = permissive;
        this.compareOnly = compareOnly;
        this.requireAccess = guardedRecovery = requireAccess;
        boundary07 = new(requireAccess);
        _ = RuntimeReady.Value;
        Open();
    }

    private static string Runtime05()
    {
        string local = Path.Combine(AppContext.BaseDirectory, "runtime");
        return Directory.Exists(local) ? local : Runtime;
    }

    internal static void VerifyPinnedRuntime() => _ = RuntimeReady.Value;

    private static bool VerifyRuntime()
    {
        if (!Environment.Is64BitProcess || !OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        foreach (var (name, digest) in new[]
        {
            ("avcodec-62.dll", "ca39f7910c409bd0946167d409e2af986ed4f865e042fdc5e92b09f3d5c72c57"),
            ("avutil-60.dll", "259e1b4198576f77aa091bdea381801b69b7bd981b7950f4b16a1053b22801de"),
            ("swscale-9.dll", "e62fadcf17f0a28ff58d21185e364511a25dfbf3f5072405a46ee398549c6112")
        })
        {
            using var file = File.OpenRead(Path.Combine(Runtime05(), name));
            if (!Convert.ToHexString(SHA256.HashData(file)).Equals(digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Pinned FFmpeg runtime integrity mismatch.");
        }
        if (avcodec_version() != (62 << 16 | 28 << 8 | 104) || avutil_version() != (60 << 16 | 26 << 8 | 104))
            throw new InvalidDataException("Unexpected FFmpeg ABI.");
        return true;
    }

    private void Open()
    {
        try
        {
            nint codec = avcodec_find_decoder_by_name("h264");
            if (codec == 0) throw new InvalidDataException("H.264 decoder absent.");
            context = avcodec_alloc_context3(codec);
            packet = av_packet_alloc();
            frame = av_frame_alloc();
            if (context == 0 || packet == 0 || frame == 0) throw new OutOfMemoryException();
            foreach (var (key, value) in new[] { ("threads", 1), ("thread_type", 2),
                ("flags", permissive ? 8 : 0), ("flags2", permissive || compareOnly ? 1 << 22 : 0) })
                if (av_opt_set_int(context, key, value, 0) < 0) throw new InvalidDataException($"Codec option {key}");
            if (avcodec_open2(context, codec, 0) < 0) throw new InvalidDataException("Cannot open H.264 decoder.");
            ResetParser();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void ResetParser()
    {
        if (parser != 0) av_parser_close(parser);
        parser = av_parser_init(27);
        parserPending = 0;
        if (parser == 0) throw new OutOfMemoryException("Cannot allocate H.264 parser.");
    }

    internal void Feed(ReadOnlySpan<byte> input, long epoch, Action<ReadOnlyMemory<byte>> observe,
        Func<long, int, int, BgraBufferLease, bool> publish, CancellationToken token, Action<DecodeSyncState>? access = null, Action? independentBoundary = null)
    {
        byte[] padded = ArrayPool<byte>.Shared.Rent(input.Length + 64);
        try
        {
            input.CopyTo(padded);
            padded.AsSpan(input.Length, 64).Clear();
            fixed (byte* ptr = padded)
            {
                int offset = 0;
                for (int calls = 0; offset < input.Length; calls++)
                {
                    token.ThrowIfCancellationRequested();
                    if (calls > input.Length + 2) throw new InvalidDataException("H.264 parser did not make progress.");
                    int used = av_parser_parse2(parser, context, out nint data, out int size,
                        (nint)(ptr + offset), input.Length - offset, epoch, epoch, -1);
                    if (used < 0 || used > input.Length - offset) throw new InvalidDataException("Invalid parser consumption.");
                    offset += used;
                    parserPending = size > 0 ? 0 : checked(parserPending + used);
                    if (parserPending > PendingLimit || size > PendingLimit)
                        throw new InvalidDataException("H.264 parser budget exhausted.");
                    if (size > 0) Decode(data, size, epoch, observe, publish, access, independentBoundary);
                    else if (used == 0) throw new InvalidDataException("H.264 parser made no progress.");
                }
            }
        }
        finally { ArrayPool<byte>.Shared.Return(padded); }
    }

    private void Decode(nint data, int size, long epoch, Action<ReadOnlyMemory<byte>> observe,
        Func<long, int, int, BgraBufferLease, bool> publish, Action<DecodeSyncState>? access, Action? independentBoundary)
    {
        var unit = new ReadOnlySpan<byte>((void*)data, size);
        byte[] observed = unit.ToArray();
        observe(observed);
        bool changedParameters=false;
        var assessment = boundary07.Assess(observed, () =>
        {
            changedParameters=true;
            avcodec_flush_buffers(context);
        });
        if (changedParameters || assessment.IsIdr) DropContrast();
        // A valid configuration change retires publication, not the transport.
        // Never decode a dependent picture under new SPS/PPS before a linked IDR.
        if(requireAccess && strictWasLinked &&
           (changedParameters || assessment.Kind==H264UnitKind.AwaitingRandomAccess))
        {
            if(!changedParameters)avcodec_flush_buffers(context);
            strictWasLinked=false;
            independentBoundary?.Invoke();
        }
        if (guardedRecovery && !requireAccess && changedParameters &&
            assessment.Kind == H264UnitKind.AwaitingRandomAccess)
        {
            requireAccess = true;
            strictWasLinked = false;
            independentBoundary?.Invoke();
        }
        byte[]? prefix = null;
        if (guardedRecovery && !requireAccess)
        {
            if (assessment.Kind is H264UnitKind.Invalid or H264UnitKind.MissingParameters)
                throw new InvalidDataException("Retained decoder lost linked access.");
            if (assessment is { Kind: H264UnitKind.Ready, IsIdr: true })
            {
                prefix = boundary07.EstablishIndependent(observed, assessment.Initialization);
                independentBoundary?.Invoke();
                avcodec_flush_buffers(context);
                requireAccess = strictWasLinked = true;
            }
        }
        if (requireAccess)
        {
            if (assessment.Kind == H264UnitKind.ParametersOrMetadata) return;
            if (assessment.Kind != H264UnitKind.Ready)
            {
                if (strictWasLinked) throw new InvalidDataException("Independent access was lost.");
                ReportAccess(assessment.Kind == H264UnitKind.AwaitingRandomAccess
                    ? DecodeSyncState.WaitingForRandomAccess : DecodeSyncState.WaitingForParameterSets);
                return;
            }
            if (!strictWasLinked && (!assessment.IsIdr || assessment.Initialization is null))
                throw new InvalidDataException("The fresh decoder requires linked SPS/PPS and IDR.");
            prefix ??= assessment.Initialization;
            if (strictWasLinked && prefix is not null) avcodec_flush_buffers(context);
            strictWasLinked = true;
            ReportAccess(DecodeSyncState.Synchronized);
        }
        int prefixSize = prefix?.Length ?? 0;
        if (av_new_packet(packet, checked(size + prefixSize)) < 0) throw new OutOfMemoryException();

        void ReportAccess(DecodeSyncState state)
        {
            if (reportedAccess == state) return;
            reportedAccess = state;
            access?.Invoke(state);
        }
        try
        {
            var header = (PacketHead*)packet;
            if (prefix is not null) prefix.CopyTo(new Span<byte>((void*)header->Data, prefixSize));
            unit.CopyTo(new Span<byte>((void*)(header->Data + prefixSize), size));
            header->Pts = header->Dts = epoch;
            int result = avcodec_send_packet(context, packet);
            if (result < 0)
            {
                if (result == Again) throw new InvalidDataException("Decoder packet was not drained.");
                Errors++;
                if (guardedRecovery) throw new InvalidDataException("Guarded decoder rejected an admitted packet.");
                return;
            }
            while ((result = avcodec_receive_frame(context, frame)) >= 0)
            {
                try
                {
                    var decoded=(FrameHead*)frame;
                    if (guardedRecovery && !requireAccess && decoded->Pts!=epoch) DropContrast();
                    if (guardedRecovery && !requireAccess && (decoded->Flags & 1)==0 &&
                        decoded->DecodeErrorFlags==0 && decoded->Pts==epoch)
                    {
                        if (!Linked07 || !CompareReturn(decoded,observed)) { Decoded++; continue; }
                    }
                    ConvertFrame(decoded, epoch, publish);
                }
                finally { av_frame_unref(frame); }
            }
            if (result is not (Again or End))
            {
                Errors++;
                if (guardedRecovery) throw new InvalidDataException("Guarded decoder output failed.");
            }
        }
        finally { av_packet_unref(packet); }
    }

    private void ConvertFrame(FrameHead* source, long epoch, Func<long, int, int, BgraBufferLease, bool> publish)
    {
        Decoded++;
        if ((source->Flags & 1) != 0 || source->DecodeErrorFlags != 0)
        {
            Corrupt++;
            if (guardedRecovery) throw new InvalidDataException("Guarded decoder flagged corrupt output.");
            return;
        }
        if (source->Pts != epoch) { Stale++; return; }
        if (source->Width is < 16 or > 4096 || source->Height is < 16 or > 2160 || source->Data[0] == 0)
            throw new InvalidDataException("Unsupported decoded raster.");
        if (width != source->Width || height != source->Height)
        {
            width = source->Width;
            height = source->Height;
            buffers = new BgraBufferPool(checked(width * height * 4 + 64));
        }
        scale = sws_getCachedContext(scale, width, height, source->Format, width, height,
            av_get_pix_fmt("bgra"), 2, 0, 0, 0);
        if (scale == 0) throw new InvalidDataException("Cannot configure FFmpeg color conversion.");
        var lease = buffers!.Rent();
        bool transferred = false;
        try
        {
            fixed (byte* pixels = lease.Buffer)
            {
                nint* planes = stackalloc nint[4] { (nint)pixels, 0, 0, 0 };
                int* stride = stackalloc int[4] { width * 4, 0, 0, 0 };
                if (sws_scale(scale, (nint*)source->Data, source->Stride, 0, height, planes, stride) != height)
                    throw new InvalidDataException("Incomplete FFmpeg color conversion.");
            }
            transferred = publish(epoch, width, height, lease);
        }
        finally { if (!transferred) lease.Dispose(); }
    }

    public void Dispose()
    {
        DropContrast();
        if (parser != 0) { av_parser_close(parser); parser = 0; }
        if (scale != 0) { sws_freeContext(scale); scale = 0; }
        if (packet != 0) av_packet_free(ref packet);
        if (frame != 0) av_frame_free(ref frame);
        if (context != 0) avcodec_free_context(ref context);
    }

    [DllImport("kernel32.dll", EntryPoint = "LoadLibraryExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint LoadLibraryEx(string path, nint file, uint flags);
    [DllImport("avcodec-62")] private static extern uint avcodec_version();
    [DllImport("avutil-60")] private static extern uint avutil_version();
    [DllImport("avcodec-62")] private static extern nint avcodec_find_decoder_by_name([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport("avcodec-62")] private static extern nint avcodec_alloc_context3(nint codec);
    [DllImport("avcodec-62")] private static extern int avcodec_open2(nint context, nint codec, nint options);
    [DllImport("avcodec-62", CallingConvention = CallingConvention.Cdecl)]
    private static extern void avcodec_flush_buffers(nint decoder);
    [DllImport("avcodec-62")] private static extern void avcodec_free_context(ref nint context);
    [DllImport("avutil-60")] private static extern int av_opt_set_int(nint o, [MarshalAs(UnmanagedType.LPUTF8Str)] string option, long value, int flags);
    [DllImport("avutil-60")] private static extern int av_get_pix_fmt([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport("avcodec-62")] private static extern nint av_parser_init(int id);
    [DllImport("avcodec-62")] private static extern void av_parser_close(nint parser);
    [DllImport("avcodec-62")] private static extern int av_parser_parse2(nint parser, nint context, out nint data, out int size, nint input, int count, long pts, long dts, long pos);
    [DllImport("avcodec-62")] private static extern nint av_packet_alloc();
    [DllImport("avcodec-62")] private static extern int av_new_packet(nint packet, int count);
    [DllImport("avcodec-62")] private static extern void av_packet_unref(nint packet);
    [DllImport("avcodec-62")] private static extern void av_packet_free(ref nint packet);
    [DllImport("avcodec-62")] private static extern int avcodec_send_packet(nint context, nint packet);
    [DllImport("avcodec-62")] private static extern int avcodec_receive_frame(nint context, nint frame);
    [DllImport("avutil-60")] private static extern nint av_frame_alloc();
    [DllImport("avutil-60")] private static extern void av_frame_unref(nint frame);
    [DllImport("avutil-60")] private static extern void av_frame_free(ref nint frame);
    [DllImport("swscale-9")] private static extern nint sws_getCachedContext(nint scale, int sw, int sh, int sf, int dw, int dh, int df, int flags, nint src, nint dst, nint param);
    [DllImport("swscale-9")] private static extern int sws_scale(nint scale, nint* source, int* stride, int y, int height, nint* dest, int* outStride);
    [DllImport("swscale-9")] private static extern void sws_freeContext(nint scale);
}
