using NebulaRelay.Receiver;
using System.Threading.Channels;

namespace NebulaRelay.Studio;

internal static class IntegratedSessionTests
{
    public static async Task RunAsync()
    {
        var owner = new StudioSession();
        var first = new HeldReceiver();
        Require(owner.TryStart(first, out Task run), "First owner starts");
        await first.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Require(!owner.TryStart(new HeldReceiver(), out var duplicate) && duplicate == run, "Double intent");
        Task stop = owner.StopAsync();
        await first.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Require(!owner.TryStart(new HeldReceiver(), out _), "Replacement rejected while draining");
        first.Release.TrySetResult();
        await stop.WaitAsync(TimeSpan.FromSeconds(2));
        var second = new HeldReceiver();
        Require(owner.TryStart(second, out _), "Replacement allowed after drain");
        await second.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        stop = owner.StopAsync();
        second.Release.TrySetResult();
        await stop.WaitAsync(TimeSpan.FromSeconds(2));
        Require(first.Closes == 1 && second.Closes == 1, "Balanced transport closes");
        NebulaRelay.Receiver.IntegratedReceiverTests.Run();
        Console.WriteLine("PASS A: exclusive Studio owner, duplicate intent, cancellation and replacement after drain");
    }

    private static void Require(bool value, string detail)
    {
        if (!value) throw new InvalidOperationException(detail);
    }

    private sealed class HeldReceiver : IReceiverSession
    {
        public FrameDispatcher Dispatcher { get; } = new();
        public ChannelReader<ReceiverEvent> Diagnostics { get; } = Channel.CreateUnbounded<ReceiverEvent>().Reader;
        public TimeSpan Elapsed => TimeSpan.Zero;
        public ReceiverStopReason? EndReason => null;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Closes { get; private set; }
        public async Task RunAsync(CancellationToken token)
        {
            using var registration = token.Register(() => Cancelled.TrySetResult());
            Entered.TrySetResult();
            await Release.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Closes++;
        }
    }
}
