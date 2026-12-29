using NebulaRelay.Receiver;
namespace NebulaRelay.StrategicLab;

internal readonly record struct AdapterObservation(int CompatibleCount, int InterfaceIdentity)
{
    internal string? BindingKey { get; init; }
    public bool Available => CompatibleCount == 1;

    public static AdapterObservation FromConfigured(IEnumerable<GogglesAdapter> configured)
    {
        var indices = configured.Select(candidate => candidate.InterfaceIndex).Distinct().Take(2).ToArray();
        return new(indices.Length, indices.Length == 1 ? indices[0] : 0);
    }
}

