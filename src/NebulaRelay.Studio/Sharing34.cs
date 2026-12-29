// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private Process? obs34;
    private const int VideoLinkWidth = 1920;
    private const string SenderName34="Nebula Fly LIVE";
    private string fault34="LinkFault";
    private void PluginPage(object sender,RoutedEventArgs e)
    {
        const string url="https://github.com/Off-World-Live/obs-spout2-plugin/releases";
        try { Process.Start(new ProcessStartInfo(url){UseShellExecute=true}); }
        catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        { PluginUrl.Text=url; }
    }
    private readonly List<object> shares34=[];
    private readonly List<SpoutOutput.State> closed34=[];
    private void Install34()
    {
        try
        {
            foreach(var gpu in Adapter34.Hardware())
                AdapterPicker34.Items.Add(new ComboBoxItem{Content=gpu.Label,Tag=gpu,ToolTip=gpu.Label});
        }
        catch(Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException
             or DllNotFoundException or EntryPointNotFoundException)
        {AdapterPicker34.Items.Clear();}
        if(AdapterPicker34.Items.Count<2)
        {
            AdapterPicker34.IsEnabled=false;
            Status34.Text=text["Unknown34"];
        }
    }
    private Adapter34? Selected34 => (AdapterPicker34.SelectedItem as ComboBoxItem)?.Tag as Adapter34;
    private void EnableShare34()
    {
        var gpu=Selected34;
        if(gpu==null || !Adapter34.Hardware().Contains(gpu))throw new InvalidOperationException("Unknown34");
        Process? obs=LocalTest20?null:Adapter34.FindObs();
        try
        {
            var receipt=new {requested=gpu.Id.ToString("X16"),gpu.Label,simulation=LocalTest20,
                obsPid=obs?.Id,obsCreated=obs?.StartTime.ToUniversalTime().ToFileTimeUtc(),
                receiverConfirmed=false, tick=Stopwatch.GetTimestamp()};
            if((!Permitted20 && !pattern17) || draining20.Count!=0 || obs?.HasExited==true)
                throw new InvalidOperationException("Stopped34");
            sender20=new SpoutOutput(SenderName34,LocalTest20,gpu.Id,VideoLinkWidth);
            obs34=obs;
            obs=null;
            shares34.Add(receipt);
        }
        finally{obs?.Dispose();}
    }
    private void Watch34()
    {
        if(sender20 is null || LocalTest20)return;
        try
        {
            if(obs34==null)Failure20("ObsInspect",Share20);
            else if(obs34.HasExited)Failure20("ObsExit",Share20);
        }
        catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception)
        { Failure20("ObsInspect",Share20); }
    }
    private void Controls34(bool allow)
    {
        var senderLabel=text["SenderLabel"]+" · "+(sender20?.Snapshot.Name??SenderName34)+
            (sender20?.Snapshot is {Width:>0,Height:>0} sent ? $" · {sent.Width} × {sent.Height}" : "");
        if(SenderLabel34.Text!=senderLabel)SenderLabel34.Text=senderLabel;
        if(AdapterPicker34.Items.Count<2){Status34.Text=text["Unknown34"];Share20.IsEnabled=false;return;}
        AdapterPicker34.IsEnabled=sender20==null && !draining20.Any(t=>t is Task<SpoutOutput.State>) && !closing && !stopping;
        Share20.IsEnabled=sender20!=null || (allow && Selected34!=null);
        var key=routeFaults.Contains(Share20)?fault34:sender20==null?(Selected34==null?"Choose34":"Local34"):
            LocalTest20?"Test20":sender20.Snapshot.Frames>0?"Publishing34":"Starting34";
        if(Status34.Text!=text[key])Status34.Text=text[key];
    }
}
