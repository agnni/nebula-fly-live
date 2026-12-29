using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using NebulaRelay.Output;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal static partial class Program
{
    private static string Pinned(string name) => name switch
    {
        "cond-prefix.bin" => "e24867d05579c4040a9406a153e899cbca0ea19d2b4d1937b833c48c5d66557b",
        "rehearsal.bin" => "29718a603c39b02b7ce7477eeb23815d769bd072687dad39b9b42ca3d93b2c98",
        "cond.bin" => "4e28f03b1c869b400ed1601b177253b4a6b41e64e4f870c942f3f9c7ef3d57e9",
        "foreign.bin" => "86923766ab50ed31c81c989af37ab38281b0e2031d2437bc400a0e1a1fda1ed0",
        "gap.bin" => "fbc35e74865fa7ed57c14096e8691e608804b72420ef3fec61f094849517e6ee",
        "no-config.bin" => "489bd448f249da7feff2eea849532d4e36870ec64aecde591df587cff6be8cbe",
        "share-b.bin" => "c77bcd6a8d037720ba45a01af53de8f81a736faeb98fc53c0b0aac128c59ef46",
        "warm-a-1.bin" => "c4545192cbb06d3e4266179f8a731331ce9bc9cdf20327c1630df4535e83abeb",
        "warm-a-2.bin" => "da416a8f365792ed1cd66af1ec695df9e560130a9d23cb4f6a3cf4e033bb2c4f",
        "I08-original-timing.bin" => "ad1cb4e65259a9e60070090d1b0f2748bb42bf854890913c711fcb039635ccf6",
        "j17-late.bin" => "9a710c39953b7dcd0700c953706cca49d26f334229a67db199f468a2490e6172",
        "j17-params.bin" => "6f1ef5091f7dec1dd6c8378d1d73f11b737cc1c64bc86231f3e6989a6008908b",
        "j17-foreign.bin" => "a62ed0571a21e596ea87cd9cb222819841da4f197fe381380d52f5d0a05ebc0e",
        _ => throw new InvalidDataException("Unknown replay")
    };

    internal static void CheckTape(Stream stream, string path)
    {
        if (stream.Length > 81L << 20 || !Convert.ToHexString(SHA256.HashData(stream))
            .Equals(Pinned(Path.GetFileName(path)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Replay integrity");
        stream.Position = 0;
    }

    static string Local(string path)
    {
        if (path.Length < 3 || !Path.IsPathFullyQualified(path) || path[1] != ':' ||
            new DriveInfo(path[..3]).DriveType != DriveType.Fixed) throw new InvalidDataException("Local path required");
        return Path.GetFullPath(path);
    }

    private static int RunCore(string[] args,
        Func<IReadOnlyList<GogglesAdapter>>? inventory = null,
        Func<GogglesAdapter, ILiveViewTransport>? open = null)
    {
        string? root = null;
        StudioText? text = null;
        try
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            var home = Local(Environment.GetEnvironmentVariable("NEBULA_RC_HOME") ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nebula Fly LIVE", "BetaLocalMin3"));
            root = Path.Combine(home,"runs",Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var options = new StudioOptions(args.Length == 0 ? null : "offline", "", Path.Combine(home,"studio.json"), null, null, null, false)
            {
                Engine = StudioEngine.Native, Layout = MonitorLayout.Dual,
                IntegratedNative = true, ManualProgramProtection = true,
                NativeTraceDirectory = Path.Combine(root,"trace"),
                ProtocolEvidenceDirectory = Environment.GetEnvironmentVariable("NEBULA_RC_AUDIT") == "1"
                     ? Path.Combine(root,"protocol") : null
            };
            var prefs = StudioPreferences.Load(options.PreferencesPath, CultureInfo.CurrentUICulture) with
            {
                Engine = StudioEngine.Native, Layout = MonitorLayout.Dual, SafeProgramPattern = OutputMode.Black
            };
            if (prefs.StartupMode == StartupExperience.Studio) prefs = prefs with { Workspace = Workspace.Studio };
            text = new StudioText(app);
            text.SetLanguage(prefs.Language);
            if (args.Length != 0 && (args.Length is < 2 or > 3 || args[0] != "--replay"))
                throw new ArgumentException("Invalid startup arguments");
            string[] files = args.Skip(1).Select(Local).ToArray();
            if (files.Length == 2 && (Path.GetFileName(files[0]) != "warm-a-1.bin" || Path.GetFileName(files[1]) != "warm-a-2.bin") ||
                files.Length == 1 && Path.GetFileName(files[0]).StartsWith("warm-", StringComparison.Ordinal))
                throw new ArgumentException("Incomplete attempt");
            foreach (string path in files)
            {
                using var input = File.OpenRead(path);
                CheckTape(input,path);
            }
            // Fail closed even if the developer's working directory contains a laboratory runtime.
            foreach (var dll in new[] {"avcodec-62","avutil-60","swscale-9","swresample-6"})
                if (!File.Exists(Path.Combine(AppContext.BaseDirectory,"runtime",dll+".dll")))
                    throw new FileNotFoundException(dll);
            using (var audio = File.OpenRead(Path.Combine(AppContext.BaseDirectory,"runtime","swresample-6.dll")))
                if (!Convert.ToHexString(SHA256.HashData(audio)).Equals(
                    "5c8500a11d4697cabf16af6a23bc628173ea20a152710949fabe02029b7c67d9",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Multimedia dependency mismatch");
            PersistentH264.VerifyPinnedRuntime();
            var window = new StudioWindow(options,prefs,text,
                showWelcome: prefs.StartupMode == StartupExperience.Welcome, conventionalStartup:true);
            if (files.Length != 0 && (inventory != null || open != null))
                throw new InvalidDataException("Conflicting transport sources");
            window.InstallCore(files, files.Length == 0 ? new StandardLink(inventory, open) : null);
            app.Run(window);
            return window.WriteCoreReceipt(root);
        }
        catch (Exception error)
        {
            if (root != null && Directory.Exists(root))
            {
                try { File.WriteAllText(Path.Combine(root,"rejected.json"),JsonSerializer.Serialize(new
                    { Result="REJECTED", Error=error.GetType().Name, Detail=error.GetBaseException().Message })); }
                catch (Exception logFailure) when (logFailure is IOException or UnauthorizedAccessException)
                { Console.Error.WriteLine(logFailure.GetType().Name); }
            }
            if (text != null && Environment.GetEnvironmentVariable("NEBULA_RC_AUDIT") != "1")
                MessageBox.Show(text["CoreRuntimeError"], "Nebula Fly LIVE",MessageBoxButton.OK,MessageBoxImage.Error);
            return 2;
        }
    }
}
