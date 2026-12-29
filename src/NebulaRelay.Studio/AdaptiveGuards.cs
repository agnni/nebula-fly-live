using System.Diagnostics;
using System.IO;
using System.Text.Json;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal static class AdaptiveGuards
{
    private sealed record Input(string[] Base, string[] Foreign, string WideP, string WideIdr);

    internal static int Run(string path)
    {
        var files = JsonSerializer.Deserialize<Input>(File.ReadAllText(path)) ?? throw new InvalidDataException("Missing controls.");
        var stream = files.Base.Select(File.ReadAllBytes).ToArray();
        var other = files.Foreign.Select(File.ReadAllBytes).ToArray();
        var clean = Warm(stream);
        Require(clean.Inspect(stream[64]) is null, "Uninterrupted positive");
        Require(Warm(stream).Inspect(stream[65]) == "reference_discontinuity", "Lost single VCL detected");
        Require(Warm(stream).Inspect(stream[96]) is null, "A full wrap can evade syntax");
        Require(Warm(other).Inspect(stream[64]) is null, "Foreign reference chain can evade syntax");
        var linked = Warm(stream).Linked!.Value;
        long start = Stopwatch.GetTimestamp();
        AdaptiveRetention Hold()
        {
            var retention = new AdaptiveRetention();
            Require(retention.Begin(start, start, linked), "Start retention");
            return retention;
        }
        var incompatible = Hold();
        Require(incompatible.Add(File.ReadAllBytes(files.WideP), 64, true, start).Error is not null,
            "Changed SPS/PPS denied by quarantine");
        var expiry = Hold();
        Require(expiry.Add(stream[64], 64, true, start + 35 * Stopwatch.Frequency).Error == "retention_expired",
            "Expiry at absolute 35 s");
        var bounded = Hold();
        var vcl = H264AnnexB.Enumerate(stream[64]).Single(n => n.Type == 1);
        byte[] p = [0, 0, 0, 1, .. stream[64].AsSpan(vcl.Offset, vcl.Length)];
        for (int i = 0; i < 16; i++)
            Require(bounded.Add(p, i, true, start).Error is null, "Accumulate bounded AU");
        Require(bounded.Add(p, 17, true, start).Error == "quarantine_limit" && bounded.PeakUnits == 16,
            "17th AU denied");
        Require(Hold().Add(new byte[(256 << 10)+1], 1, true, start).Error == "quarantine_limit", "AU byte limit");
        var aggregate = Hold();
        byte[] large = new byte[256 << 10];
        Array.Fill(large, (byte)0x55);
        p.CopyTo(large, 0);
        for (int i=0; i<8; i++) Require(aggregate.Add(large, i, true, start).Error is null, "Aggregate allowance");
        Require(aggregate.Add(large, 9, true, start).Error == "quarantine_limit" && aggregate.PeakBytes == 2 << 20,
            "Aggregate byte limit");
        expiry.Retire();
        Require(!expiry.Held && !expiry.Experimental && !expiry.Begin(start, start, linked), "Single hold and retirement");

        var authority = new IntegratedSession(new(Guid.NewGuid()), new(Guid.NewGuid()), 1);
        authority.OpenTransport();
        authority.ConfirmTransport();
        var first = new H264Synchronizer().Inspect(stream[0]);
        var wide = new H264Synchronizer().Inspect(File.ReadAllBytes(files.WideIdr));
        Require(first is { Kind: H264UnitKind.Ready, IsIdr: true } && wide is { Kind: H264UnitKind.Ready, IsIdr: true },
            "Both strict access controls are independently usable");
        authority.OpenDecoder(1, 1, first.Initialization!, stream[0], first.Format!.Value);
        var stale = authority.Stamp(1, 1);
        authority.HoldDecoder(1);
        Require(authority.CanRenewSubscription && !authority.Accepts(stale), "Hold invalidates strict delivery");
        authority.CommitRenewal();
        authority.OpenExperimental(1);
        var experimental = authority.ExperimentalStamp(authority.Read().Generation, 2);
        Require(experimental.HasValue && !authority.Accepts(experimental) &&
            authority.Read().Reference == ReferenceConfidence.CompatibleUnverified, "Experimental has no strict authorization");
        using (var access = authority.EnterExperimental(experimental))
            Require(access is not null, "Current experimental lease");
        authority.Invalidate(InvalidationCause.Configuration);
        authority.DecoderClosed(1);
        Require(authority.EnterExperimental(experimental) is null && authority.EnterPublication(stale) is null,
            "Late delivery is rejected from both modes");
        authority.OpenDecoder(2, 2, wide.Initialization!, File.ReadAllBytes(files.WideIdr), wide.Format!.Value);
        Require(authority.Accepts(authority.Stamp(2, 3)), "Fresh linked IDR authorizes strict delivery on decoder 2");
        authority.CloseTransport(InvalidationCause.Cancellation);
        authority.DecoderClosed(2);
        Require(authority.EnterExperimental(experimental) is null, "Cancellation retains the fence");
        Console.WriteLine("PASS detectable lost VCL, incompatible SPS/PPS, expiry, quarantine limits, cancellation, late frames, new IDR authorization.");
        Console.WriteLine("INDETERMINATE from syntax: the archived full modular wrap and foreign-reference cases passed the syntax guard.");
        return 0;

        static AssembledReferenceGuard Warm(byte[][] data)
        {
            var guard = new AssembledReferenceGuard();
            foreach (var unit in data.Take(64)) Require(guard.Inspect(unit) is null, "Warm guard");
            return guard;
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidDataException(message);
        }
    }
}
