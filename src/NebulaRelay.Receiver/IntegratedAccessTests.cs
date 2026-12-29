using System.Text.Json;

namespace NebulaRelay.Receiver;

public static class IntegratedAccessTests
{
    public static async Task RunAsync(string evidenceFolder, string ffmpeg)
    {
        using var results = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(evidenceFolder, "results.json")));
        var root = results.RootElement;
        await Check("positive", root.GetProperty("positive"), expected: 24);
        foreach (var take in root.GetProperty("physical").EnumerateObject())
            await Check(take.Name, take.Value, expected: 0);

        async Task Check(string label, JsonElement proof, int expected)
        {
            var session = new IntegratedSession(new(Guid.NewGuid()), new(Guid.NewGuid()), 1);
            session.OpenTransport();
            session.ConfirmTransport();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            int frames = 0, starts = 0, exits = 0, diagnostics = 0;
            bool verified = false;
            string path = Path.Combine(evidenceFolder, proof.GetProperty("fixture").GetString()!);
            var decoder = new NativeCompatibilityDecoder(ffmpeg, new ReceiverPerformance());
            await decoder.RunAsync(async (admit, stop) =>
            {
                using var stream = File.OpenRead(path);
                foreach (var unit in proof.GetProperty("units").EnumerateArray())
                {
                    var bytes = new byte[unit.GetProperty("bytes").GetInt32()];
                    stream.ReadExactly(bytes);
                    await admit(bytes, stop);
                    if (expected > 0) await Task.Delay(TimeSpan.FromMilliseconds(45), stop);
                }
                if (stream.Position != stream.Length) throw new InvalidDataException("Unindexed fixture tail.");
            },
            (_, generation, _, lease) =>
            {
                try
                {
                    var stamp = session.Stamp(generation, ++frames);
                    verified |= stamp is not null && session.Read().Reference == ReferenceConfidence.IndependentVerified;
                    if (!session.Accepts(stamp)) throw new InvalidOperationException("Publication without current access.");
                }
                finally { lease?.Dispose(); }
            }, (_, _) => { }, _ => { }, _ => diagnostics++, sample =>
            {
                if (sample.Code == "decoder_process_started") starts++;
                if (sample.Code == "decoder_process_exited") exits++;
            }, deadline.Token, drainAssemblerAtReplayEof: true, integrated: session);
            session.CloseTransport(InvalidationCause.End);
            if (frames != expected || starts != exits || starts != (expected > 0 ? 1 : 0) ||
                verified != (expected > 0) || diagnostics != 0)
                throw new InvalidOperationException($"{label}: frames {frames}, starts {starts}, exits {exits}, verified {verified}, stderr {diagnostics}");
            Console.WriteLine(JsonSerializer.Serialize(new { label, frames, starts, exits, verified, diagnostics }));
        }
    }
}
