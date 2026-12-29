using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using NebulaRelay.Receiver;
using NebulaRelay.StrategicLab;

namespace NebulaRelay.Studio;

// Only PersistentReceiver owns and disposes the returned transport. In particular,
// never wrap RndisUdpTransport: the receiver checks pending datagrams on that type.
internal sealed class StandardLink
{
    private readonly Func<IReadOnlyList<GogglesAdapter>> discover;
    private readonly Func<GogglesAdapter, ILiveViewTransport> open;
    internal bool Simulated { get; }
    internal StandardLink(Func<IReadOnlyList<GogglesAdapter>>? inventory,
        Func<GogglesAdapter, ILiveViewTransport>? factory)
    {
        if ((inventory == null) != (factory == null)) throw new ArgumentException("Incomplete transport binding");
        Simulated = inventory != null;
        discover = inventory ?? DeviceDiscovery.FindConfigured;
        open = factory ?? RndisUdpTransport.Open;
    }

    private IReadOnlyList<GogglesAdapter> Read()
    {
        try { return discover(); }
        catch (Exception e) when (e is Win32Exception or UnauthorizedAccessException or
                                    NetworkInformationException or System.Security.SecurityException)
        { throw new IOException("RNDIS inventory failed", e); }
    }

    internal AdapterObservation Observe()
    {
        var devices = Read();
        return devices.Count == 1 && devices[0].InterfaceIndex > 0
            ? new(1, devices[0].InterfaceIndex) { BindingKey=devices[0].BindingKey } : new(devices.Count == 0 ? 0 : 2, 0);
    }

    internal ILiveViewTransport Open(AdapterObservation expected, CancellationToken cancelled)
    {
        cancelled.ThrowIfCancellationRequested();
        var devices = Read();
        cancelled.ThrowIfCancellationRequested();
        if (!expected.Available || expected.InterfaceIdentity <= 0 || devices.Count != 1 ||
            devices[0].InterfaceIndex != expected.InterfaceIdentity ||
            devices[0].BindingKey != expected.BindingKey)
            throw new IOException("RNDIS identity changed before opening");
        return open(devices[0]);
    }
}

internal partial class StudioWindow
{
    private StandardLink? liveLink;
    private CancellationTokenSource? binding;
    private bool transportOpened;
    private int boundIndex, inventoryCount;
    private long inventoryRevision;
    private string Scope => liveLink is null ? "offline" : liveLink.Simulated ? "simulated" : "standard-link";

    private void InvalidateBinding()
    {
        ++inventoryRevision;
        binding?.Cancel();
        strategicLastInventory = 0;
    }

    private async Task RefreshStandardLink(StandardLink link)
    {
        long ticket = inventoryRevision;
        strategicInventoryBusy = true;
        strategicLastInventory = Stopwatch.GetTimestamp();
        inventoryCount++;
        AdapterObservation result = default;
        string? error = null;
        try { result = await Task.Run(link.Observe); }
        catch (IOException e) { error = e.GetBaseException().GetType().Name; }
        finally { strategicInventoryBusy = false; }
        if (closing || strategicFinished || ticket != inventoryRevision || !strategicIntent.Connect) return;
        SetStrategicAdapter(result);
        if (error != null) SetStrategicStatus("StrategicLink", error);
    }

    private Func<ILiveViewTransport> BindTransport(NativeAttemptJournal journal)
    {
        if (binding != null) throw new InvalidOperationException("Previous attempt still bound");
        transportOpened = false;
        var expected = strategicAdapter;
        boundIndex = expected.InterfaceIdentity;
        if (suspended17 && LinkGranted)
        {
            if (expected.Available && expected.BindingKey == grantedLink)
            {
                continuityGrant=journal.AttemptId;
                journal.Write("continuity_bound","same_link_wait_for_strict",a:coreStarts);
            }
            else Black17("different_link");
        }
        var link = liveLink;
        binding = new();
        var token = binding.Token;
        journal.Write("core_transport_bound", Scope, a: boundIndex, b: coreStarts);
        return () =>
        {
            token.ThrowIfCancellationRequested();
            var wire = link is null ? OpenCoreTape() : link.Open(expected, token);
            transportOpened = true;
            return wire;
        };
    }
}
