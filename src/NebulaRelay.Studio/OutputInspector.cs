// SPDX-FileCopyrightText: 2026 Geovanni Lima
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using NebulaRelay.Output;
using NebulaRelay.VideoFraming;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private readonly ComboBox hdmiPicker=new(), lossPicker=new();
    private readonly TextBlock routeSummary=new(){TextWrapping=TextWrapping.Wrap};
    private readonly Button listDisplays=new();
    private string? selectedHdmi;
    private long lastPlate20;
    private OutputMode LossMode => lossPicker.SelectedIndex==1?OutputMode.Bars:OutputMode.Black;

    private void InstallRoutes()
    {
        ContinuityChoice.Visibility=Visibility.Visible;
        LoadFraming();
        UpdateOutputView();
        foreach(var tab in new[]{OutputTab,StreamingTab,RecorderTab})
        {
            tab.ClearValue(ToolTipProperty);
            tab.ClearValue(AutomationProperties.HelpTextProperty);
            tab.IsEnabled=true;
        }
        var panel=ManualProgramControls;
        panel.Children.Remove(Monitor20);
        AutomationProperties.SetAcceleratorKey(ProtectProgramButton,"Ctrl+Shift+F12");
        void Add(FrameworkElement item)
        {
            item.Margin=new Thickness(0,3,0,6);
            panel.Children.Add(item);
        }
        void Label(string key)
        {
            var label=new TextBlock{TextWrapping=TextWrapping.Wrap};
            label.SetResourceReference(TextBlock.TextProperty,key);
            label.SetResourceReference(StyleProperty,"Muted");
            Add(label);
        }
        void Action(Button button,string key,RoutedEventHandler handler)
        {
            button.SetResourceReference(ContentControl.ContentProperty,key);
            button.Click+=handler;
            Add(button);
        }
        Label("P0Manual");
        Action(new Button(),"P0Black",(_,_)=>ManualPlate(OutputMode.Black));
        Action(new Button(),"P0Bars",(_,_)=>ManualPlate(OutputMode.Bars));
        Label("P0Display");
        hdmiPicker.SetResourceReference(AutomationProperties.NameProperty,"P0Display");
        hdmiPicker.SelectionChanged+=(_,_)=>{
            if(hdmiPicker.SelectedItem is ComboBoxItem { Tag: string id })selectedHdmi=id;
            Monitor20.IsEnabled=CanOpenHdmi20 || view20!=null;
        };
        Add(hdmiPicker);
        Action(listDisplays,"P0Refresh",(_,_)=>RefreshDisplays());
        Add(Monitor20);
        Label("P0Loss");
        lossPicker.SetResourceReference(AutomationProperties.NameProperty,"P0Loss");
        foreach(var key in new[]{"OutputBlack","OutputBars"})
        {
            var item=new ComboBoxItem();
            item.SetResourceReference(ContentControl.ContentProperty,key);
            lossPicker.Items.Add(item);
        }
        lossPicker.SelectedIndex=0;
        lossPicker.SelectionChanged+=(_,_)=>{
            if(!suspended17 && !pattern17 && !(signal.ProgramHeld && view20!=null))return;
            signal.ProtectProgram(LossMode);
            UpdateContinuousProtection();
            Plate20(LossMode);
        };
        Add(lossPicker);
        routeSummary.SetResourceReference(StyleProperty,"Muted");
        AutomationProperties.SetLiveSetting(routeSummary,AutomationLiveSetting.Polite);
        Add(routeSummary);
        Label("P0Canvas");

        RefreshRoutes();
    }

    private OutputDisplay[] EligibleDisplays()
    {
        if(LocalTest20)return [SimulatedDisplays.Secondary];
        var api=screens20??=new WindowsDisplayTopology(()=>new WindowInteropHelper(this).Handle);
        return api.Read().Where(d=>d.Eligible && api.IsHdmi(d.Id)).ToArray();
    }

    internal static OutputDisplay? ChooseDisplay(OutputDisplay[] list,string? id)
    {
        var matches=list.Where(d=>d.Eligible && (id==null || d.Id==id)).ToArray();
        return matches is [var only] ? only : null;
    }

    private void RefreshDisplays()
    {
        if(monitor20!=null && hdmiPicker.Items.Count!=0)return;
        hdmiPicker.Items.Clear();
        try
        {
            var displays=EligibleDisplays();
            var current=ChooseDisplay(displays,target20?.Id??selectedHdmi);
            var prompt=new ComboBoxItem{IsEnabled=false};
            prompt.SetResourceReference(ContentControl.ContentProperty,displays.Length==0?"P0None":"P0Select");
            hdmiPicker.Items.Add(prompt);
            hdmiPicker.SelectedIndex=0;
            foreach(var d in displays)
            {
                var option=new ComboBoxItem{Content=$"{d.Name} · ({d.Bounds.X}, {d.Bounds.Y})",Tag=d.Id};
                hdmiPicker.Items.Add(option);
                if(current==d)hdmiPicker.SelectedItem=option;
            }
        }
        catch(Exception e){Issue20.Text=text["OneDisplay20"];Event20("display_list",e.GetType().Name);}
    }

    private void RefreshRoutes()
    {
        hdmiPicker.IsEnabled=listDisplays.IsEnabled=view20==null && monitor20==null && !closing;
        if(Internal18)
        {
            var source=AdaptiveSourceImage.Source as System.Windows.Media.Imaging.BitmapSource;
            string ratio=source==null?"":source.PixelWidth*3==source.PixelHeight*4?" · 4:3":
                source.PixelWidth*9==source.PixelHeight*16?" · 16:9":"";
            string input=source==null?"—":$"{source.PixelWidth} × {source.PixelHeight}{ratio}";
            var settings=preferences.Framing;
            string mode=settings.Mode switch { FramingMode.Fit=>"Fit", FramingMode.Crop=>"Crop",
                FramingMode.Custom=>text["CustomMode"], _=>text["P0Native"] };
            string info=text["P0Source"]+" · "+input;
            if(source!=null)
            {
                var layout=FramingLayout.Calculate(new(source.PixelWidth,source.PixelHeight),settings);
                mode+=$" · {layout.Output.Width} × {layout.Output.Height}";
            }
            info+="\n"+text["Program"]+" · "+mode;
            if(sender20!=null)info+="\nVideo Link · 1920 × 1080";
            if(movie20!=null)info+=$"\nREC · {width20} × 1080";
            if(SourceFormatInfo.Text!=info)SourceFormatInfo.Text=info;
            CropStatus.Show(MetricAvailability.Current,mode);
            if(ProgramConfigured.Visibility==Visibility.Visible)ProgramConfigured.Text=mode;
        }
        if(inspectorPage!=OperatorTab.Output)return;
        string Status(Button button,bool active,bool sent)
        {
            if(routeFaults.Contains(button))return text["RouteFault"];
            if(!active)return text["OutputOff"];
            if(button==Monitor20 && monitor20!=null && view20==null)return text["OutputBlack"];
            if(signal.ProgramHeld)return text[EffectiveProgramProtection==OutputMode.Bars?"OutputBars":"OutputBlack"];
            if(!sent)return text["RouteSelected"];
            if(LocalTest20)return text["Test20"];
            return text[button==Share20?"Publishing34":"RouteActive"];
        }
        var line=$"HDMI · {Status(Monitor20,monitor20!=null || view20!=null,view20?.Source!=null)}\n"+
            $"Video Link · {Status(Share20,sender20!=null,sender20?.Snapshot is {Frames:>0,Mode:OutputMode.Live})}";
        if(sender20!=null)line+=" · 1920 × 1080";
        if(movie20!=null)line+=$"\nREC · {width20} × 1080";
        if(suspended17)line+="\n"+text["P0Hold"];
        else if(signal.ProgramHeld)line+="\n"+text[pattern17?"P0Test":"P0Locked"];
        if(routeSummary.Text!=line)routeSummary.Text=line;
    }

    private void ManualPlate(OutputMode mode)
    {
        if(!Internal18 || closing || stopping)return;
        automatic17=false;
        grantedLink=null;
        continuityGrant=null;
        suspended17=false;
        pattern17=true;
        StopMovie20();
        ResetSurface17("operator_plate",mode);
        Plate20(mode);
        Refresh();
    }

    private void Plate20(OutputMode mode)
    {
        sender20?.Protect(mode,VideoLinkWidth,1080);
        RecordPlate20(mode);
    }

    private void RecordPlate20(OutputMode mode)
    {
        if(movie20==null)return;
        using var plate=SpoutOutput.SafetyFrame(mode,width20,1080);
        movie20.Offer(plate,true);
        lastPlate20=Stopwatch.GetTimestamp();
    }
}
