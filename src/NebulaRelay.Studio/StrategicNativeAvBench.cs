using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NebulaRelay.StrategicAv;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    internal static int RunStrategicNativeAvBench(string path, string destination)
    {
        string root = Path.GetFullPath("artifacts/phase-strategic-native/bench-03") + Path.DirectorySeparatorChar;
        string output = Path.GetFullPath(destination);
        if (!output.StartsWith(root, StringComparison.OrdinalIgnoreCase) || Directory.Exists(output)) return 2;
        string canonical = Path.GetFullPath("artifacts/phase-strategic-native/bench-03/dynamic-inputs") + Path.DirectorySeparatorChar;
        var clips = JsonSerializer.Deserialize<NativeAvClip[]>(File.ReadAllText(path)) ?? [];
        if (clips.Length != 2 || !clips.Select(clip => (clip.Width, clip.Height)).ToHashSet().SetEquals([(1440, 1080), (1920, 1080)]) ||
            clips.Any(clip => !Path.GetFullPath(clip.File).StartsWith(canonical, StringComparison.OrdinalIgnoreCase)))
            return 2;
        Directory.CreateDirectory(output);
        var rows = new List<object>();
        foreach (var clip in clips)
        {
            int size = checked(clip.Width * clip.Height * 4);
            byte[] input = new byte[size], result = new byte[size];
            string tag = $"{clip.Width}x{clip.Height}";
            string raw = Path.Combine(output, tag + ".bgra");
            EncodeRaw(clip, raw);
            using var stream = File.OpenRead(raw);
            var sourceBitmap = new WriteableBitmap(clip.Width, clip.Height, 96, 96, PixelFormats.Bgra32, null);
            var programBitmap = new WriteableBitmap(clip.Width, clip.Height, 96, 96, PixelFormats.Bgra32, null);
            var rect = new Int32Rect(0, 0, clip.Width, clip.Height);
            var lut = CubeLut.Read("artifacts/phase-strategic-native/bench-01/av-02/control/red-blue-test.cube");
            foreach (string mode in new[] { "Bypass", "CPU", "D3D11-scalar", "D3D11-vector" })
            {
                var pipeline = new AvPipeline(new(0.03f, 1.05f, 1.1f, .2f, 1.1f, 90, .1f, true), lut);
                bool bypass = mode == "Bypass", useGpu = mode.StartsWith("D3D11", StringComparison.Ordinal);
                using var gpu = useGpu ? new StrategicProgramGpu(clip.Width, clip.Height, lut, scalarReadback: mode == "D3D11-scalar") : null;
                var profile = new Look(0.03f, 1.05f, 1.1f, .2f, 1.1f, 90, .1f, true);
                using var pixels = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
                var elapsed = Stopwatch.StartNew();
                var work = new List<double>();
                var perFrame = new List<double>();
                var copies = new List<double>();
                long maxWorking = 0;
                stream.Position = 0;
                using var proc = Process.GetCurrentProcess();
                var initialCpu = proc.TotalProcessorTime;
                while (stream.Position < stream.Length)
                {
                    long total = Stopwatch.GetTimestamp();
                    stream.ReadExactly(input);
                    long beforeFx = Stopwatch.GetTimestamp();
                    if (gpu is null) pipeline.Process(input, result, clip.Width, clip.Height, 1, bypass);
                    else gpu.Process(input, result, profile, work.Count < 90 ? 1 : 2);
                    work.Add(Stopwatch.GetElapsedTime(beforeFx).TotalMilliseconds);
                    long beforeCopy = Stopwatch.GetTimestamp();
                    sourceBitmap.WritePixels(rect, input, clip.Width * 4, 0);
                    programBitmap.WritePixels(rect, result, clip.Width * 4, 0);
                    copies.Add(Stopwatch.GetElapsedTime(beforeCopy).TotalMilliseconds);
                    proc.Refresh();
                    maxWorking = Math.Max(maxWorking, proc.WorkingSet64);
                    perFrame.Add(Stopwatch.GetElapsedTime(total).TotalMilliseconds);
                    if (useGpu) pixels.AppendData(result);
                }
                if (work.Count != 180) throw new InvalidDataException("Expected 180 distinct timeline samples.");
                rows.Add(new { Raster = tag, Mode = mode, Frames = work.Count, FxP50 = Percentile(work, .50),
                    FxMax = work.Max(), PipelineP50 = Percentile(perFrame, .50), PipelineP95 = Percentile(perFrame, .95),
                    PipelineMax = perFrame.Max(), FramesPerSecond = work.Count / elapsed.Elapsed.TotalSeconds,
                    ReadbackBytes = useGpu ? size : 0, UploadBytes = useGpu ? size : 0,
                    PixelSha256 = useGpu ? Convert.ToHexString(pixels.GetHashAndReset()) : null,
                    FxP95 = Percentile(work, .95), WritePixelsPairP95 = Percentile(copies, .95),
                    CpuSeconds = (proc.TotalProcessorTime - initialCpu).TotalSeconds, MaxSampledWorkingBytes = maxWorking,
                    ProcessedCopyBytes = size, WpfWritePixelsBytesPerFrame = checked(2 * size),
                    Staging = "One decoder-to-CPU replay file; rendering/compositor was not started",
                    GpuCountersAvailable = false, ComputePath = useGpu ? "D3D11" : "CPU", WpfTier = RenderCapability.Tier >> 16 });
            }
        }
        File.WriteAllText(Path.Combine(output, "RESULTS.json"), JsonSerializer.Serialize(rows,
            new JsonSerializerOptions { WriteIndented = true }));
        return 0;

        static double Percentile(List<double> values, double at) =>
            values.Order().ElementAt((int)Math.Ceiling(at * values.Count) - 1);

        static void EncodeRaw(NativeAvClip clip, string outputPath)
        {
            var ff = new ProcessStartInfo(Path.GetFullPath("artifacts/phase-02c/runtime/ffmpeg/ffmpeg.exe"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (string arg in new[] { "-hide_banner", "-v", "info", "-nostdin", "-threads", "1",
                "-f", "h264", "-i", clip.File, "-frames:v", "180", "-c:v", "rawvideo",
                "-pix_fmt", "bgra", "-f", "rawvideo", outputPath })
                ff.ArgumentList.Add(arg);
            using var process = Process.Start(ff) ?? throw new IOException("FFmpeg unavailable.");
            var logTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(35000)) { process.Kill(); process.WaitForExit(); throw new TimeoutException("Raster benchmark."); }
            string log = logTask.GetAwaiter().GetResult();
            File.WriteAllText(outputPath + ".log", log);
            if (process.ExitCode != 0 || !log.Contains($"{clip.Width}x{clip.Height}", StringComparison.Ordinal) ||
                new FileInfo(outputPath).Length != 180L * clip.Width * clip.Height * 4)
                throw new InvalidDataException("Native source raster or frame count disagrees with plan.");
        }
    }

    private sealed record NativeAvClip(string File, int Width, int Height);
}
