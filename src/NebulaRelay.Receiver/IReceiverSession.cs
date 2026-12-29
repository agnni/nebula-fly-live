using System.Threading.Channels;

namespace NebulaRelay.Receiver;

public enum ReceiverEngineKind { Advanced, Compatibility }

/// <summary>One receiver session with a single logical frame consumer and cooperative shutdown.</summary>
public interface IReceiverSession
{
    FrameDispatcher Dispatcher { get; }
    ChannelReader<ReceiverEvent> Diagnostics { get; }
    TimeSpan Elapsed { get; }
    ReceiverStopReason? EndReason { get; }
    Task RunAsync(CancellationToken token);
}
