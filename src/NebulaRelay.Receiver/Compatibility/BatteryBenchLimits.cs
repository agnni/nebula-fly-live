namespace NebulaRelay.Receiver;

/// <summary>File budgets and wall-clock bounds for the explicit 05D-B.3 battery bench.</summary>
public static class BatteryBenchLimits
{
    public const int SessionSeconds = 180;
    public const int FieldEvidenceSeconds = 360;
    public const long FieldWireBytes = 768L << 20;
    public const long FieldAnnexBytes = 1536L << 20;
    public const int EvidenceSeconds = 190;
    public const long WireBytes = 640L << 20;
    public const long AnnexBytes = 1280L << 20;
    public const int JournalEvents = 1_200_000;
}
