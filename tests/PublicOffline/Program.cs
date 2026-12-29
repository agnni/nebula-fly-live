// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using NebulaRelay.Output;
using NebulaRelay.VideoFraming;

int checks = 0;
void Require(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
    Console.WriteLine($"ok {++checks} - {name}");
}

var rows = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "geometry.csv"));
Require(rows.Length == 4, "synthetic vectors");
foreach (var row in rows.Skip(1))
{
    var v = row.Split(',');
    var settings = new FramingSettings(Enum.Parse<FramingMode>(v[0]), Enum.Parse<ProductionFormat>(v[1]));
    var plan = FramingLayout.Calculate(new(int.Parse(v[2]), int.Parse(v[3])), settings);
    var rect = plan.Image;
    var actual = new[] { rect.X, rect.Y, rect.Width, rect.Height };
    var expected = v.Skip(6).Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
    Require(expected.Length == 4 && actual.Zip(expected).All(pair => Math.Abs(pair.First - pair.Second) < 1e-9)
        && plan.Output == new VideoGeometry(int.Parse(v[4]), int.Parse(v[5])) && !plan.Distorted, row);
}

using var controller = new OutputController<Frame>();
var target = new OutputDisplay("virtual", "synthetic", false, true, new(0,0,1920,1080), 1920,1080,60,96,96);
controller.UpdateDisplays([target with { Primary = true }]);
Require(!controller.Select(target.Id), "reject primary");
controller.UpdateDisplays([target, target]);
Require(!controller.Select(target.Id), "reject ambiguous display");
controller.UpdateDisplays([target]);
Require(controller.Select(target.Id) && controller.Start(), "in-memory target");
var now = TimeSpan.FromSeconds(5);
var a = new Frame();
controller.Publish(a, new(1,1,1), now, now);
Require(controller.Depth == 1 && a.Releases == 0, "pending frame");
controller.SetProgramProtection(true, OutputMode.Black);
Require(controller.Depth == 0 && a.Releases == 1 && controller.BlocksFeed, "revoke and release");
var b = new Frame();
controller.Publish(b, new(1,1,2), now, now);
Require(controller.Take(now) == null && b.Releases == 1, "reject while protected");
controller.UpdateDisplays([]);
Require(controller.Active == null && controller.LastStop == OutputStop.DestinationLost, "drop lost target");
Console.WriteLine($"PASS {checks} offline checks");

sealed class Frame : IDisposable
{
    public int Releases { get; private set; }
    public void Dispose() => Releases++;
}
