using System.IO;
using System.Text.Json;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private static string PrivateLab => Path.Combine(AppContext.BaseDirectory, "laboratory");
    private static bool Portable05 => Directory.Exists(Path.Combine(PrivateLab, "fixtures"));
    private static string Replay05(string filename, string fallback) =>
        Portable05 ? Path.Combine(PrivateLab, "fixtures", filename) : fallback;

    internal static int StartPortable05(bool automated)
    {
        if (!Portable05) return 2;
        string run = Path.Combine(PrivateLab, Guid.NewGuid().ToString("N"));
        string plan = run + ".json";
        File.WriteAllText(plan, JsonSerializer.Serialize(new
        {
            Output = run, Case = automated ? "persistent-review-end" : "persistent-long-review", Language = "es", Inventory = false,
            PreferencesRoot = Path.Combine(PrivateLab, "settings")
        }));
        return RunStrategic(plan);
    }
}
