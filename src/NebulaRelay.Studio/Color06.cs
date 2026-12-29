using System.Windows;
using System.Windows.Controls;
using NebulaRelay.StrategicAv;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private void AddColorPresets06(Panel panel)
    {
        var label = new TextBlock();
        label.SetResourceReference(TextBlock.TextProperty, "I06Preset");
        panel.Children.Add(label);
        var row = new WrapPanel();
        panel.Children.Add(row);
        Add("I06Neutral", 0, 0);
        Add("I06Warm", .28, .05);
        Add("I06Cool", -.28, -.03);

        void Add(string key, double temperature, double tint)
        {
            var button = new Button { Margin = new Thickness(0, 2, 4, 2) };
            button.SetResourceReference(ContentControl.ContentProperty, key);
            row.Children.Add(button);
            button.Click += (_, _) =>
            {
                resettingStudio04 = true;
                try
                {
                    strategicSliders["I06Temperature"].Value = temperature;
                    strategicSliders["I06Tint"].Value = tint;
                }
                finally { resettingStudio04 = false; }
                UpdateStrategicLook();
            };
        }
    }

    private static bool CheckColor06()
    {
        byte[] source = new byte[64 * 64 * 4], cpu = new byte[source.Length], hardware = new byte[source.Length];
        Array.Fill(source, (byte)128);
        var profile = new Look(Temperature: .4f, Tint: .2f);
        var filter = new AvPipeline(profile);
        filter.Process(source, cpu, 64, 64, 1, bypass: false);
        using var graphics = new StrategicProgramGpu(64, 64, null);
        graphics.Process(source, hardware, profile, 1);
        int first = (32 * 64 + 32) * 4;
        if (!(cpu[first] < 128 && cpu[first + 1] < 128 && cpu[first + 2] > 128)) return false;
        for (int i = 0; i < 4; i++)
            if (Math.Abs(cpu[first + i] - hardware[first + i]) > 1) return false;
        filter.Process(source, cpu, 64, 64, 1, bypass: true);
        return source.AsSpan().SequenceEqual(cpu);
    }
}
