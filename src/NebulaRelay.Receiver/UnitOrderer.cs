namespace NebulaRelay.Receiver;

internal enum UnitOrderFailure { MissingUnit, UnitLimit, ByteLimit, ConflictingIndex, LateUnit }

internal sealed class UnitOrderException(UnitOrderFailure failure, string message) : IOException(message)
{
    public UnitOrderFailure Failure { get; } = failure;
}

internal sealed class UnitOrderer
{
    private const int MaximumUnits = 4;
    private const int MaximumBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan HoldTime = TimeSpan.FromMilliseconds(200);
    private readonly Dictionary<ushort, (ReassemblyResult Unit, TimeSpan Arrival)> pending = [];
    private ushort? expected;
    private int bytes;

    public void CheckDeadline(TimeSpan now)
    {
        if (pending.Values.Any(entry => now - entry.Arrival >= HoldTime))
            throw Failure(UnitOrderFailure.MissingUnit, $"An entire LiveView unit is missing from the sequence after {HoldTime.TotalMilliseconds:0} ms");
    }

    public void Offer(ReassemblyResult unit, TimeSpan now, Action<byte[]> deliver)
    {
        ushort start = unit.StartSequence!.Value;
        expected ??= start;
        int difference = unchecked((short)(start - expected.Value));
        if (difference < 0)
            throw Failure(UnitOrderFailure.LateUnit, $"LiveView unit 0x{start:X4} arrived behind the delivery point");
        if (difference == 0)
        {
            Deliver(unit, deliver);
            while (pending.Remove(expected.Value, out var entry))
            {
                bytes -= entry.Unit.Unit!.Length;
                Deliver(entry.Unit, deliver);
            }
            return;
        }
        if (pending.ContainsKey(start))
            throw Failure(UnitOrderFailure.ConflictingIndex, $"LiveView unit 0x{start:X4} has a conflicting pending start index");
        if (pending.Count >= MaximumUnits)
            throw Failure(UnitOrderFailure.UnitLimit, $"LiveView unit 0x{start:X4} exceeds the {MaximumUnits}-unit reorder limit");
        if (unit.Unit!.Length > MaximumBytes - bytes)
            throw Failure(UnitOrderFailure.ByteLimit, $"LiveView unit 0x{start:X4} exceeds the {MaximumBytes}-byte reorder limit");
        pending.Add(start, (unit, now));
        bytes += unit.Unit.Length;
    }

    private UnitOrderException Failure(UnitOrderFailure failure, string cause) => new(failure,
        $"{cause}. Expected 0x{expected:X4}, pending [{string.Join(", ", pending.Keys.Select(key => $"0x{key:X4}"))}], {bytes} bytes.");

    private void Deliver(ReassemblyResult unit, Action<byte[]> deliver)
    {
        deliver(unit.Unit!);
        expected = unit.NextSequence!.Value;
    }
}
