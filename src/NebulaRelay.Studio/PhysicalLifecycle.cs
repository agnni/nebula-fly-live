using System.IO;
using System.Text.Json;
using NebulaLab;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private bool physicalLifecycle;
    private bool PhysicalProgramAuthorization => physicalLifecycle && continuousProgramLab &&
        options is { RecoveryLab: true, PhysicalBatteryBench: true, Capture: null, PhysicalProgramProtection.InternalProgram: true } &&
        r1ValidationTransport is null && outputHost is null;
    private bool PhysicalStartExhausted => options.PhysicalBatteryBench && physicalBatteryStarted && !physicalLifecycle;

    internal void OpenPhysicalLifecycle()
    {
        if (!PhysicalProgramProtectionRun.Enabled || options is not
            { PhysicalBatteryBench: true, RecoveryLab: true, Capture: null, PhysicalProgramProtection.InternalProgram: true } ||
            receiver is not null || r1ValidationTransport is not null || outputHost is not null)
            throw new InvalidOperationException("The physical lifecycle requires the isolated USB/RNDIS bench.");
        physicalLifecycle = continuousProgramLab = true;
        SetPhysicalLabPolicy(Policy.Assisted);
        productionSession = Guid.NewGuid();
        signal.ProtectProgram(SelectedProgramProtection);
        OpenProductionControls("physical_lab_opened");
        OpenContinuousProgramControls();
        Refresh();
    }

    internal void VerifyPhysicalOutputBoundary()
    {
        if (!PhysicalProgramAuthorization || !PassiveProgramBlack || ResumeProgramButton.IsEnabled)
            throw new InvalidOperationException("The physical bench did not start with effective Black protection.");
        try { _ = Output(); }
        catch (InvalidOperationException) when (outputHost is null && !OutputTab.IsEnabled) { return; }
        throw new InvalidOperationException("The physical bench allowed an external destination.");
    }

    internal void SavePhysicalLifecycle(string directory)
    {
        SavePhysicalRecovery(directory);
        File.WriteAllText(Path.Combine(directory, "production-lifecycle.json"),
            JsonSerializer.Serialize(new
            {
                Production = productionSession, Phase = productionPhase.ToString(), Transitions = productionTransitions,
                Program = programTimeline, RetiredCallbacks = retiredCallbacks,
                ExternalOutput = outputHost is not null, EndOfReceptionSettled = sessionSettled is null
            }));
    }
}
