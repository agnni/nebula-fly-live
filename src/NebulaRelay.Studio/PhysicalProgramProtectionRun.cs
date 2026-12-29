using System.IO;
using System.Text.Json;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal sealed record PhysicalProgramProtectionRun(string DirectoryPath, bool BatteryAccessUnits = false, bool IntegratedR1 = false, bool AdaptiveRecovery = false, string? OrchestratorPolicy = null, bool InternalProgram = false)
{
    internal static bool Enabled =>
#if PHYSICAL_PROGRAM_PROTECTION
        true;
#else
        false;
#endif

    internal const int EvidenceSeconds = 60;
    internal string TracePath => Path.Combine(DirectoryPath, "trace");
    internal string ProtocolPath => Path.Combine(DirectoryPath, "protocol");
    internal string PreferencesPath => Path.Combine(DirectoryPath, "studio.settings.json");

    internal void Reserve()
    {
        Directory.CreateDirectory(DirectoryPath);
        if (Directory.EnumerateFileSystemEntries(DirectoryPath).Any())
            throw new IOException($"The physical Program protection candidate requires an empty run directory. {DirectoryPath}");

        using var marker = new FileStream(Path.Combine(DirectoryPath, "launch.json"), FileMode.CreateNew);
        JsonSerializer.Serialize(marker, new
        {
            kind = BatteryAccessUnits ? "physicalBatteryAccessUnits" : "physicalProgramProtection",
            utc = DateTimeOffset.UtcNow,
            processId = Environment.ProcessId,
            engine = "native",
            evidenceSeconds = BatteryAccessUnits ? BatteryBenchLimits.EvidenceSeconds : EvidenceSeconds,
            sessionSeconds = BatteryAccessUnits ? BatteryBenchLimits.SessionSeconds : EvidenceSeconds,
            accessUnitAssembler = BatteryAccessUnits,
            integratedR1 = IntegratedR1,
            adaptiveRecovery = AdaptiveRecovery,
            orchestratorPolicy = OrchestratorPolicy,
            signalDiagnostics = AdaptiveRecovery && IntegratedR1,
            resumeLiveEnabled = InternalProgram,
            externalOutputEnabled = false,
            recordingEnabled = false,
            streamingEnabled = false,
            autoConnect = false,
            hdmiEnabled = false
        }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(DirectoryPath, "marcas-operador.tsv"),
            "accion\tsegundo_cronometro\thora_local_con_zona\torigen\testado\tobservacion" + Environment.NewLine);
    }
}
