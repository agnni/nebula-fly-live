// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2026 Geovanni Lima
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using NebulaRelay.Output;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private enum RouteState { Off, Selected, Active, Simulated, Closing, Fault }
    private readonly HashSet<Button> routeFaults = [];
    private string? savedMovie;

    private void MarkRoute(Button button, string label, RouteState state, string? elapsed = null)
    {
        if (routeFaults.Contains(button)) state = RouteState.Fault;
        var (glyph, ink, description) = state switch
        {
            RouteState.Fault => ("!", "Warning", "RouteFault"),
            RouteState.Closing => ("…", "ConnectingBlue", "Drain20"),
            RouteState.Selected => ("◇", "ConnectingBlue", "RouteSelected"),
            RouteState.Simulated => ("◈", "ConnectingBlue", "Test20"),
            RouteState.Active => ("●", button==Record20 ? "LiveRed" : "Electric", "RouteActive"),
            _ => ("○", "Soft", "OutputOff")
        };
        var suffix = state switch {
            RouteState.Active when elapsed!=null => " "+elapsed,
            RouteState.Fault or RouteState.Simulated => " · "+text[description],
            _ => ""
        };
        var caption = glyph+" "+label+suffix;
        if(!Equals(button.Content,caption)) button.Content=caption;
        var brush = SystemParameters.HighContrast ? SystemColors.ControlTextBrush : (Brush)FindResource(ink);
        if(button.Foreground!=brush) button.Foreground=brush;
        var name=label+" · "+text[description]+(state==RouteState.Active?suffix:"");
        if(AutomationProperties.GetName(button)!=name) AutomationProperties.SetName(button,name);
        if(button.Tag is not RouteState prior || prior!=state)
        {
            button.Tag=state;
            Event20("indicator",button.Name+"/"+state);
        }
    }

    private void RenderRoutes()
    {
        var monitor=view20==null ? RouteState.Off : view20.Source==null ? RouteState.Selected :
            LocalTest20 ? RouteState.Simulated : RouteState.Active;
        var sample=sender20?.Snapshot;
        var share=draining20.Any(t=>t is Task<SpoutOutput.State>) ? RouteState.Closing :
            sample==null ? RouteState.Off :
            sample.Failure!=null || sample.Closed ? RouteState.Fault :
            sample.Frames==0 || sample.Mode!=OutputMode.Live ? RouteState.Selected :
            LocalTest20 ? RouteState.Simulated : RouteState.Active;
        var record=draining20.Any(t=>t is Task<Movie20.Result>) ? RouteState.Closing :
            movie20==null ? RouteState.Off : RouteState.Selected;
        string? elapsed=null;
        if(movie20 is {} movie && movie.WrittenDuration is TimeSpan span)
        {
            record=RouteState.Active;
            elapsed=$"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";
        }
        MarkRoute(Monitor20,"HDMI",monitor);
        MarkRoute(Share20,text["VideoLink"],share);
        MarkRoute(Record20,text["RecLabel"],record,elapsed);
        if(savedMovie!=null)
        {
            var saved=text["RecSaved"]+" · "+text["RecFolder"];
            if(!Equals(SavedMovieLink.Content,saved)) SavedMovieLink.Content=saved;
        }
        var labels=new List<string>(3);
        foreach(var button in new[]{Monitor20,Share20,Record20})
            if(button.Tag is RouteState state && state!=RouteState.Off)
                labels.Add(button.Content.ToString()!);
        var status=draining20.Count>0 ? text["Drain20"] : labels.Count>0 ? string.Join("  ",labels) :
            monitor20!=null ? "HDMI · "+text["OutputBlack"] : text["OutputOff"];
        if(OutputFooter.Text!=status) OutputFooter.Text=status;
    }

    private string MovieFolder => Path.Combine(Path.GetDirectoryName(options.PreferencesPath)!,"Recordings");
    private void MovieSaved(Movie20.Result receipt)
    {
        var file=Path.Combine(MovieFolder,receipt.Name);
        if(receipt.Exit!=0 || receipt.Frames<=0 || receipt.Duration==0 || !File.Exists(file))
        {
            Failure20(text["RecMissing"],Record20);
            return;
        }
        savedMovie=file;
        SavedMovieLink.ToolTip=file;
        SavedMovieLink.Visibility=Visibility.Visible;
    }

    private void OpenSavedFolder(object sender, RoutedEventArgs e)
    {
        if(savedMovie==null)return;
        try
        {
            if(!File.Exists(savedMovie)) {Issue20.Text=text["RecMissing"];return;}
            using var folder=Process.Start(new ProcessStartInfo(MovieFolder){UseShellExecute=true});
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Issue20.Text=text["RecOpenFailed"];
        }
    }
}
