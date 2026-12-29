using System.Diagnostics;
using System.Text.Json;

namespace NebulaRelay.Receiver;

public static class AccessUnitLabTests
{
    private sealed record Group(AccessGroup Info, byte[] Bytes, long Tick);

    public static void Run(string controls)
    {
        var negatives = new Dictionary<string, string>
        {
            ["dangling-start-code"] = "truncated_annex_b_nal",
            ["duplicate"] = "group_sequence_discontinuity",
            ["expiration"] = "assembly_timeout",
            ["group-limit"] = "assembly_resource_limit",
            ["incomplete-eof"] = "uncertain_eof",
            ["missing-middle"] = "group_sequence_discontinuity",
            ["opaque-first"] = "unanchored_continuation",
            ["reordered"] = "group_sequence_discontinuity",
            ["size-limit"] = "assembly_resource_limit",
            ["unconfirmed-full-before-new"] = "ambiguous_boundary_at_full_group"
        };
        foreach (string path in Directory.EnumerateFiles(controls, "*.json").Order())
        {
            string name = Path.GetFileNameWithoutExtension(path);
            Group[] groups = Read(path);
            var model = new AccessUnitAssembler();
            var guard = new AssembledReferenceGuard();
            var sync = new H264Synchronizer();
            var emitted = new List<byte[]>();
            var reasons = new List<string>();
            int? active = null;
            int admitted = 0, starts = 0;
            foreach (Group group in groups)
            {
                AssemblyBatch batch = model.Feed(group.Info, group.Bytes, group.Tick);
                if (batch.Error is { } failure)
                {
                    reasons.Add(failure);
                    guard.Reset();
                    sync.Reset();
                    active = null;
                }
                Visit(batch.First);
                Visit(batch.Second);
            }
            if (model.Finish()) reasons.Add("uncertain_eof");
            if (negatives.TryGetValue(name, out string? expected))
                Require(reasons.Contains(expected), name, expected, reasons);
            else switch (name)
            {
                case "split-2": case "split-3": case "split-start-code":
                    Require(emitted.Count == 1 && emitted[0].SequenceEqual(groups.SelectMany(g => g.Bytes)), name, "one exact AU", reasons);
                    break;
                case "conventional": case "sequence-wrap": case "frame-num-wrap":
                    Require(reasons.Count == 0, name, "valid continuity", reasons);
                    break;
                case "loss-idr-with-stale-parameters": case "silent-vcl-loss":
                    Require(starts == 1 && reasons.Contains("reference_discontinuity"), name, "retire and withhold", reasons);
                    break;
                case "loss-fresh-parameters-and-idr":
                    Require(starts == 2 && reasons.Contains("reference_discontinuity"), name, "rearm after fresh access", reasons);
                    break;
                case "raster-change-without-idr": case "raster-change-with-idr":
                    Require(reasons.Contains("reference_discontinuity") && admitted == 1, name, "retire until a fresh parameter pair and IDR", reasons);
                    break;
                case "B-no-idr":
                    Require(starts == 0 && admitted == 0, name, "no manufactured IDR", reasons);
                    break;
                case "without-AUD":
                    Require(emitted.Count == 2, name, "boundary from next anchored picture", reasons);
                    break;
                default: throw new InvalidDataException($"Unclassified control {name}.");
            }
            Console.WriteLine(JsonSerializer.Serialize(new { name, emitted = emitted.Count, admitted, starts, reasons }));
            void Visit(AssembledUnit? possible)
            {
                if (possible is not { } unit) return;
                emitted.Add(unit.Bytes);
                if (guard.Inspect(unit.Bytes) is { } failure)
                {
                    reasons.Add(failure);
                    guard.Reset();
                    sync.Reset();
                    active = null;
                    return;
                }
                var evaluated = sync.Inspect(unit.Bytes);
                if (sync.State != DecodeSyncState.Synchronized) active = null;
                if (evaluated.Kind == H264UnitKind.Ready)
                {
                    if (active is null && evaluated.IsIdr) { starts++; active = starts; }
                    if (active.HasValue) admitted++;
                }
            }
        }

        Group[] split = Read(Path.Combine(controls,"split-3.json"));
        var expiry = new AccessUnitAssembler();
        expiry.Feed(split[0].Info, split[0].Bytes, 0);
        Require(!expiry.Expire(AccessUnitAssembler.WaitLimitTicks-1) &&
            expiry.Expire(AccessUnitAssembler.WaitLimitTicks) && expiry.PendingBytes == 0,
            "silent expiration", "empty at deadline", []);
        Console.WriteLine("{\"name\":\"clock-expiry-silent\",\"passed\":true}");

        expiry.Feed(split[0].Info, split[0].Bytes, 0);
        Require(expiry.Finish() && expiry.PendingGroups == 0 && expiry.PendingBytes == 0,
            "cancellation", "release pending ownership", []);
        AssemblyBatch rejected = expiry.Feed(split[1].Info, split[1].Bytes, 0);
        Require(rejected.Error == "unanchored_continuation", "new generation", "no stale buffer", []);
        Console.WriteLine("{\"name\":\"cancel-generation-isolation\",\"passed\":true}");

        var multi = new AccessUnitAssembler();
        Group[] normal = Read(Path.Combine(controls, "conventional.json"));
        byte[] doublePicture = normal[2].Bytes.Concat(normal[2].Bytes).ToArray();
        Require(multi.Feed(new(0,1), doublePicture, 0).Error == "unsupported_access_unit_profile",
            "multiple VCL", "fail closed", []);
        Console.WriteLine("{\"name\":\"multiple-vcl-unsupported\",\"passed\":true}");
    }

    private static Group[] Read(string file)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(file));
        return document.RootElement.EnumerateArray().Select(row => new Group(
            new(row.GetProperty("sequence").GetUInt16(),row.GetProperty("fragments").GetInt32()),
            Convert.FromHexString(row.GetProperty("payloadHex").GetString()!),
            row.GetProperty("tick").GetInt64() * Stopwatch.Frequency / 10_000_000)).ToArray();
    }

    private static void Require(bool ok, string name, string expected, IEnumerable<string> reasons)
    {
        if (!ok) throw new InvalidDataException($"{name}: expected {expected}; actual {string.Join(", ", reasons)}.");
    }
}

