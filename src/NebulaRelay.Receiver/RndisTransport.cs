// Adapter matching follows Goggle 3 LiveView (MIT). See LICENSE.LiveView.txt.
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace NebulaRelay.Receiver;

public sealed record GogglesAdapter(string Name, IPAddress Address, int InterfaceIndex)
{
    // Runtime only. Never serialize device identity into receipts or user preferences.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? BindingKey { get; init; }
}

public static class DeviceDiscovery
{
    [SupportedOSPlatform("windows")]
    public static IReadOnlyList<GogglesAdapter> FindConfigured()
    {
        const string network = @"SYSTEM\CurrentControlSet\Control\Network\{4D36E972-E325-11CE-BFC1-08002BE10318}";
        const string device = @"USB\VID_2CA3&PID_0020";

        var found = new List<GogglesAdapter>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            using var entry = Registry.LocalMachine.OpenSubKey($@"{network}\{{{nic.Id.Trim('{', '}')}}}\Connection");
            if (entry?.GetValue("PnPInstanceId") is not string id ||
                !id.StartsWith(device, StringComparison.OrdinalIgnoreCase) ||
                id.Length <= device.Length || id[device.Length] is not ('&' or '\\'))
                continue;
            var properties = nic.GetIPProperties();
            int? index = properties.GetIPv4Properties()?.Index;
            if (index is null) continue;
            foreach (var address in properties.UnicastAddresses)
            {
                if (address.Address.Equals(IPAddress.Parse("192.168.60.1")) && address.PrefixLength == 24 &&
                    address.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred)
                    found.Add(new(nic.Name, address.Address, index.Value) { BindingKey = nic.Id + "|" + id });
            }
        }
        return found;
    }
}

public interface ILiveViewTransport : IDisposable
{
    ValueTask SendAsync(ReadOnlyMemory<byte> packet, CancellationToken token);
    ValueTask<byte[]> ReceiveAsync(CancellationToken token);
}

/// <summary>A finite replay can prove EOF independently of timeout and cancellation.</summary>
internal interface IRecordedLiveViewReplay
{
    ushort SessionId { get; }
    Func<bool> HasBuffered { get; }
}

public interface ILiveViewReplayBoundary
{
    bool EndOfCapture { get; }
}

public sealed class RndisUdpTransport : ILiveViewTransport
{
    private readonly UdpClient socket = new(AddressFamily.InterNetwork);

    public RndisUdpTransport(IPEndPoint local, IPEndPoint remote)
    {
        try
        {
            socket.Client.ExclusiveAddressUse = true;
            socket.Client.ReceiveBufferSize = 2 * 1024 * 1024;
            socket.Client.Bind(local);
            socket.Connect(remote);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public static RndisUdpTransport Open(GogglesAdapter adapter) =>
        new(new IPEndPoint(adapter.Address, 12346), new IPEndPoint(IPAddress.Parse("192.168.60.2"), 9003));

    public async ValueTask SendAsync(ReadOnlyMemory<byte> packet, CancellationToken token) =>
        _ = await socket.SendAsync(packet, token).ConfigureAwait(false);

    public async ValueTask<byte[]> ReceiveAsync(CancellationToken token) =>
        (await socket.ReceiveAsync(token).ConfigureAwait(false)).Buffer;

    internal bool HasPendingDatagram => socket.Available > 0;

    public void Dispose() => socket.Dispose();
}
