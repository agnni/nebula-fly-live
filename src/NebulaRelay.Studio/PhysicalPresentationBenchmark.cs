using System.IO;
using System.Text.Json;

namespace NebulaRelay.Studio;

internal sealed record PhysicalPresentationBenchmark(string DirectoryPath, TimeSpan Duration)
{
    public static bool Enabled =>
#if PHYSICAL_PRESENTATION_BENCH
        true;
#else
        false;
#endif

    public string ResultPath => Path.Combine(DirectoryPath, "benchmark.json");
    public string TracePath => Path.Combine(DirectoryPath, "trace");
    public string PreferencesPath => Path.Combine(DirectoryPath, "settings.json");

    public static bool Allows(PresentationCopy copy, PresentationSchedule schedule) =>
        (copy, schedule) is (PresentationCopy.Original, PresentationSchedule.Rendering) or
            (PresentationCopy.Try1, PresentationSchedule.Coalesced);

    public void Reserve(string[] arguments)
    {
        Directory.CreateDirectory(DirectoryPath);
        if (Directory.EnumerateFileSystemEntries(DirectoryPath).Any())
            throw new IOException($"The physical presentation benchmark requires an empty run directory. {DirectoryPath}");
        using var marker = new FileStream(Path.Combine(DirectoryPath, "launch.json"), FileMode.CreateNew);
        JsonSerializer.Serialize(marker, new
        {
            kind = "physicalPresentationBenchmark",
            utc = DateTimeOffset.UtcNow,
            processId = Environment.ProcessId,
            requestedSeconds = Duration.TotalSeconds,
            arguments
        }, new JsonSerializerOptions { WriteIndented = true });
    }
}
