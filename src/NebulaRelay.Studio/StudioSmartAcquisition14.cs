using System.Windows.Media.Imaging;
using NebulaRelay.Output;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private static bool SmartReplayAllowed14(string scenario) => scenario is
        "persistent-smart-bankb" or "persistent-smart-bankb-strict" or "persistent-smart-transition" or
        "persistent-smart-gap" or "persistent-smart-parameters" or "persistent-review-end" or
        "persistent-short-spontaneous" or "persistent-field-short" or "persistent-cold-return" or
        "persistent-cold-dependent" or "persistent-cold-usb" or "persistent-cold-goggles";

    private static string SmartFixture14(string scenario) => scenario switch
    {
        "persistent-smart-bankb" or "persistent-smart-bankb-strict" =>
            "artifacts/phase-strategic-native/bench-13/physical/i13-2d3034e8a2f64c00a11fb62cc3182378/" +
            "studio/protocol/protocol-0b06b516108343d19efa28a514a33e3e/records.bin",
        "persistent-smart-transition" => "artifacts/phase-strategic-native/bench-14/fixtures-r1/intra-then-idr.bin",
        "persistent-smart-gap" => "artifacts/phase-strategic-native/bench-14/fixtures-r1/gap-then-idr.bin",
        "persistent-smart-parameters" => "artifacts/phase-strategic-native/bench-14/fixtures-r1/parameters-only.bin",
        _ => throw new ArgumentException("Unknown Smart Acquisition replay.", nameof(scenario))
    };

    private Task CheckSmartAcquisition14(string scenario, PersistentReceiver active, Func<Func<bool>, string, Task> until)
        => throw new NotSupportedException("I14 checks require the archived laboratory.");

}
