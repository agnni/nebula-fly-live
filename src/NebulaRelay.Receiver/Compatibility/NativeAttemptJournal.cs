using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace NebulaRelay.Receiver;

/// <summary>Bounded metadata journal. The data path only attempts a non-blocking write.</summary>
public sealed class NativeAttemptJournal : IAsyncDisposable
{
    private readonly int eventLimit;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly record struct Entry(long Ticks, string Code, string? Detail, long? A, long? B, long? C, long? D,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        long? EvidenceId);
    private readonly Channel<Entry> entries;
    private readonly long origin = Stopwatch.GetTimestamp();
    private readonly Task writer;
    private long offered, dropped, written, presentedGeneration;
    private string? failure;
    private int evidenceClosed;

    public NativeAttemptJournal(string directory) : this(directory, 2048) { }
    public NativeAttemptJournal(string directory, Guid windowId) : this(directory, 2048, windowId) { }
    public NativeAttemptJournal(string directory, Guid windowId, string evidenceDirectory, TimeSpan duration,
        bool extendedOfflineCapture = false, bool physicalBatteryCapture = false, bool fieldReadinessCapture = false)
        : this(directory, 2048, windowId, physicalBatteryCapture ? BatteryBenchLimits.JournalEvents : 160_000)
    {
        IsPhysicalBatteryCapture = physicalBatteryCapture;
        Evidence = new ProtocolEvidence(Path.GetFullPath(evidenceDirectory), AttemptId, origin, duration,
            wireLimit: fieldReadinessCapture ? BatteryBenchLimits.FieldWireBytes : physicalBatteryCapture ? BatteryBenchLimits.WireBytes : 128L << 20,
            annexLimit: fieldReadinessCapture ? BatteryBenchLimits.FieldAnnexBytes : physicalBatteryCapture ? BatteryBenchLimits.AnnexBytes : (extendedOfflineCapture ? 128L : 96L) << 20,
            extendedOfflineCapture: extendedOfflineCapture, physicalBatteryCapture: physicalBatteryCapture, fieldReadinessCapture: fieldReadinessCapture);
    }

    internal NativeAttemptJournal(string directory, int capacity, Guid? windowId = null, int eventLimit = 160_000)
    {
        this.eventLimit = eventLimit;
        AttemptId = Guid.NewGuid();
        WindowId = windowId;
        FilePath = Path.Combine(Path.GetFullPath(directory), $"native-attempt-{AttemptId:N}.jsonl");
        entries = Channel.CreateBounded<Entry>(new BoundedChannelOptions(capacity)
        { FullMode = BoundedChannelFullMode.Wait, SingleReader = true, AllowSynchronousContinuations = false });
        writer = Task.Run(WriteAsync);
    }

    internal bool IsPhysicalBatteryCapture { get; }
    public Guid AttemptId { get; }
    public Guid? WindowId { get; }
    public string FilePath { get; }
    public long Lost => Interlocked.Read(ref dropped);
    public string? Failure => Volatile.Read(ref failure);
    internal ProtocolEvidence? Evidence { get; }
    public string? EvidenceDirectory => Evidence?.DirectoryPath;

    public void Write(string code, string? detail = null, long? a = null, long? b = null, long? c = null, long? d = null,
        long? evidenceId = null)
    {
        if (Interlocked.Increment(ref offered) > eventLimit || Failure is not null ||
            !entries.Writer.TryWrite(new(Stopwatch.GetTimestamp() - origin, code,
                detail?.Length > 512 ? detail[..512] : detail, a, b, c, d, evidenceId)))
            Interlocked.Increment(ref dropped);
    }

    public void Presented(long sequence, long transportGeneration, long decoderGeneration)
    {
        // Studio calls this from its dispatcher in generation order.
        if (presentedGeneration >= decoderGeneration) return;
        presentedGeneration = decoderGeneration;
        Write("first_presented", a: sequence, b: transportGeneration, c: decoderGeneration);
    }

    public async ValueTask DisposeAsync()
    {
        if (Evidence is { } capture && Interlocked.Exchange(ref evidenceClosed, 1) == 0)
        {
            await capture.DisposeAsync().ConfigureAwait(false);
            Write("protocol_evidence_closed", capture.Failure ?? "summary.json");
        }
        entries.Writer.TryComplete();
        await writer.ConfigureAwait(false);
    }

    private async Task WriteAsync()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            await using var output = new StreamWriter(new FileStream(FilePath, FileMode.CreateNew,
                FileAccess.Write, FileShare.Read, 64 * 1024, FileOptions.Asynchronous), new UTF8Encoding(false));
            await output.WriteLineAsync(JsonSerializer.Serialize(new
            {
                AttemptId, WindowId, hostPid = Environment.ProcessId,
                utc = DateTimeOffset.UtcNow, tickFrequency = Stopwatch.Frequency, originTick = origin, eventLimit
            }, Json)).ConfigureAwait(false);
            await foreach (Entry entry in entries.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                await output.WriteLineAsync(JsonSerializer.Serialize(entry, Json)).ConfigureAwait(false);
                Interlocked.Increment(ref written);
            }
            await output.WriteLineAsync(JsonSerializer.Serialize(new
            {
                code = "journal_closed", ticks = Stopwatch.GetTimestamp() - origin, offered, written, dropped = Lost
            }, Json)).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Volatile.Write(ref failure, error.Message);
            entries.Writer.TryComplete();
            // Count each queued record that never reached the writer following failure.
            while (entries.Reader.TryRead(out _)) Interlocked.Increment(ref dropped);
        }
    }
}
