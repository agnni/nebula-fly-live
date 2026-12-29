using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NebulaRelay.Output;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

// Only the dispatcher may change a route. No access to the receiver's pixels.
internal partial class StudioWindow
{
    private bool LocalTest20 => liveLink is not { Simulated:false };
    private Window? monitor20;
    private Image? view20;
    private Image? curtain20;
    private WriteableBitmap? copy20;
    private void BlackScreen20()
    {
        if(view20!=null)view20.Source=null;
        view20=null;
        copy20=null;
    }
    private OutputDisplay? target20;
    private WindowsDisplayTopology? screens20;
    private SpoutOutput? sender20;
    private Movie20? movie20;
    private readonly List<Task> draining20 = [];
    private readonly List<object> events20 = [];
    private long monitorCopies20, spoutOffers20, movieOffers20, revoked20, errors20, lastScreen20;
    private int width20;
    private bool Active20 => view20!=null || sender20!=null || movie20!=null;
    // The display selection authorizes only a plate. Camera pixels still require Commit20.
    private bool CanOpenHdmi20 => Internal18 && !closing && !stopping && !failed18 &&
        hdmiPicker.SelectedItem is ComboBoxItem { Tag:string id } && id==selectedHdmi &&
        (signal.ProgramHeld || Permitted20);
    private bool Permitted20 => !signal.ProgramHeld && receiver is PersistentReceiver r &&
        Current17(r) && signal.CameraReady(r.Elapsed) && preview17!=null;
    private void Event20(string operation,string detail="",long? at=null,Movie20.Result? recording=null)
    {
        if(events20.Count<512) events20.Add(new { tick=at??Stopwatch.GetTimestamp(),operation,detail,recording,
            held=signal.ProgramHeld,frame=signal.Last,displayed17,monitorCopies20,spoutOffers20,movieOffers20 });
    }

    private OutputDisplay? Target20()
    {
        return ChooseDisplay(EligibleDisplays(),selectedHdmi);
    }
    private void OpenMonitor20()
    {
        if(LocalTest20) {view20=new Image { Stretch=Stretch.Uniform };return;}
        if(monitor20!=null)
        {
            if(target20==null || Target20()!=target20 || !monitor20.IsVisible || curtain20==null)
                throw new InvalidOperationException(text["OneDisplay20"]);
            view20=curtain20;
            return;
        }
        target20=Target20() ?? throw new InvalidOperationException(text["OneDisplay20"]);
        var image=new Image { Stretch=Stretch.Uniform };
        var window=new Window { Title="Nebula Fly LIVE · Program", Content=image, Background=Brushes.Black,
            WindowStyle=WindowStyle.None, ResizeMode=ResizeMode.NoResize, ShowActivated=false,
            ShowInTaskbar=false, Topmost=true, WindowStartupLocation=WindowStartupLocation.Manual };
        monitor20=window;
        curtain20=image;
        window.Closed+=(_,_)=>{image.Source=null;if(monitor20==window){BlackScreen20();monitor20=null;curtain20=null;target20=null;Event20("window_closed");}};
        window.SourceInitialized+=(_,_)=>HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)?.AddHook(ScreenHook20);
        var handle=new WindowInteropHelper(window).EnsureHandle();
        if(!WindowsDisplayTopology.Place(handle,target20.Bounds))throw new InvalidOperationException(text["OneDisplay20"]);
        window.Show();
        if(target20==null || Target20()!=target20 || !WindowsDisplayTopology.Place(handle,target20.Bounds))
            throw new InvalidOperationException(text["OneDisplay20"]);
        view20=image;
        lastScreen20=Stopwatch.GetTimestamp();
    }
    private nint ScreenHook20(nint hwnd,int message,nint w,nint l,ref bool handled)
    {
        if((message==0x007e || message==0x02E0) && monitor20!=null && view20!=null) // display or DPI change
        {
            if(view20!=null)view20.Source=null;
            target20=null;
            Dispatcher.InvokeAsync(()=>{routeFaults.Add(Monitor20); End20("topology"); CloseMonitor20();});
        }
        return 0;
    }
    private void CloseMonitor20()
    {
        BlackScreen20();
        curtain20=null;target20=null;
        var w=monitor20; monitor20=null;
        w?.Close();
    }
    private void Route20(object sender,RoutedEventArgs e)
    {
        try
        {
            if(sender==Monitor20 && view20!=null){CloseMonitor20(); Event20("monitor_stop");return;}
            if(sender==Share20 && sender20!=null){StopSender20();return;}
            if(sender==Record20 && movie20!=null){StopMovie20();return;}
            if(sender==Monitor20)
            {
                if(!CanOpenHdmi20)return;
            }
            else if((!Permitted20 && !(pattern17 && sender!=Record20)) || draining20.Count>0)return;
            if(sender20==null && movie20==null)
                width20=preview17 is {PixelWidth:1440,PixelHeight:1080} ? 1440 : 1920;
            routeFaults.Remove((Button)sender);
            if(routeFaults.Count==0) Issue20.Text="";
            if(sender==Monitor20)
            {
                try{OpenMonitor20();}
                catch{CloseMonitor20();throw;}
            }
            else if(sender==Share20)EnableShare34();
            else if(sender==Record20)
            {
                savedMovie=null;
                SavedMovieLink.Visibility=Visibility.Collapsed;
                movie20=new Movie20(MovieFolder,width20);
                Record20.ToolTip=movie20.PathName;
            }
            else return;
            Event20(((Button)sender).Name,LocalTest20?"internal test":"explicit");
            if(sender==Monitor20 && signal.ProgramHeld)UpdateContinuousProtection();
            else if(pattern17)Plate20(signal.ManualProgramMode??OutputMode.Black);
            else if(!Permitted20)Interrupt17("start_fence");
        }
        catch(Exception ex){Failure20(ex.Message,(Button)sender);}
        finally{Update20();}
    }
    private void Failure20(string reason, Button? route=null)
    {
        if(route!=null) routeFaults.Add(route);
        else
        {
            if(view20!=null)routeFaults.Add(Monitor20);
            if(sender20!=null)routeFaults.Add(Share20);
            if(movie20!=null)routeFaults.Add(Record20);
        }
        errors20++;
        if(route==Share20)
        {
            fault34=reason is "Missing34" or "Unknown34" or "GPU34" or "Conflict34" or "Native34"
                or "Plugin34" or "Stopped34" or "Ambiguous34" or "ObsExit" or "ObsInspect" ? reason : "LinkFault";
            Event20("link_error",reason);
            StopSender20();
            return;
        }
        Issue20.Text=text["Failure20"]+" "+(reason is "Missing34" or "Unknown34" or "GPU34" or "Conflict34" or "Native34" or "Plugin34" or "Stopped34" or "Ambiguous34"?text[reason]:reason);
        Event20("error",reason);
        End20("error");
    }
    private void StopMovie20(long cutoff=0)
    {
        if(movie20 is not {} rec)return;
        movie20=null;
        rec.Stop(cutoff);
        draining20.Add(rec.Completion);
        Event20("movie_stop",Path.GetFileName(rec.PathName));
    }
    private void StopSender20()
    {
        if(sender20 is not {} send)return;
        sender20=null;
        obs34?.Dispose();obs34=null;
        send.FinishBlack(VideoLinkWidth,1080);
        draining20.Add(send.Completion);
        Event20("spout_stop");
    }
    private void End20(string reason,bool retainDisplay=false)
    {
        if(!Active20)return;
        revoked20++;
        long cutoff=Stopwatch.GetTimestamp();
        Event20("revoke",reason,cutoff);
        StopMovie20(cutoff);
        StopSender20();
        // Source teardown can retain only an already open, operator-selected window.
        if(!retainDisplay)BlackScreen20();
    }
    private void Update20()
    {
        foreach(var done in draining20.Where(t=>t.IsCompleted).ToArray())
        {
            draining20.Remove(done);
            if(!done.IsCompletedSuccessfully){Failure20(done.Exception?.GetBaseException().Message??"cancel",done is Task<Movie20.Result>?Record20:Share20);continue;}
            if(done is Task<SpoutOutput.State> sp)
            {
                var item=sp.Result; closed34.Add(item);
                Event20("spout_closed",$"{item.Mode}/{item.Frames}/{item.Replaced}/{item.Rejected}");
                if(!item.Closed || item.Failure!=null || item.Mode!=OutputMode.Black || item.Frames==0)
                    Failure20(item.Failure??"Spout2",Share20);
            }
            if(done is Task<Movie20.Result> mp)
            {
                var r=mp.Result;
                Event20("movie_closed",$"{r.Name}/{r.Frames}/{r.Dropped}/{r.Exit}",recording:r);
                if(r.Error!=null)Failure20(r.Error,Record20);
                else MovieSaved(r);
            }
        }
        Watch34();
        bool displayOnly=signal.ProgramHeld && view20?.Source is DrawingImage && movie20==null && sender20==null;
        if(Active20 && !displayOnly && !pattern17 && !suspended17 &&
            (signal.ProgramHeld || receiver is not PersistentReceiver owner ||
            !Current17(owner) || !signal.CameraReady(owner.Elapsed)))Interrupt17("authority");
        if(suspended17 && movie20!=null && Stopwatch.GetElapsedTime(lastPlate20).TotalMilliseconds>=100)
            RecordPlate20(LossMode);
        if(sender20?.Completion.IsCompleted==true)StopSender20();
        if(movie20?.Completion.IsCompleted==true)
            End20("consumer_exit");
        if(monitor20!=null && Stopwatch.GetElapsedTime(lastScreen20).TotalMilliseconds>=250)
        {
            lastScreen20=Stopwatch.GetTimestamp();
            try
            {
                if(target20==null || Target20()!=target20 ||
                   !WindowsDisplayTopology.Place(new WindowInteropHelper(monitor20).Handle,target20.Bounds))
                {CloseMonitor20();Failure20(text["OneDisplay20"],Monitor20);}
            }
            catch(Exception error){CloseMonitor20();Failure20(error.Message,Monitor20);}
        }
        bool allow=draining20.Count==0 && Permitted20;
        bool plate=pattern17 && draining20.Count==0 && !closing && !stopping;
        Monitor20.IsEnabled=CanOpenHdmi20 || view20!=null;
        Controls34(allow || plate);
        Record20.IsEnabled=allow || movie20!=null;
        RenderRoutes();
        RefreshRoutes();
    }
    private void Commit20(FullProgram.Slot frame)
    {
        if(!Active20)return;
        try
        {
            if(!Permitted20 || signal.Last is not {} stamp ||
                frame.Id.Session!=stamp.Session || frame.Id.Decoder!=stamp.Decoder ||
                frame.Id.Sequence>stamp.Sequence || receiver is not PersistentReceiver r ||
                !SignalFreshness.Recent(frame.At,r.Elapsed,SignalFreshness.WarnAfter))
            {Interrupt17("raster_or_identity");return;}
            if(view20!=null)
            {
                if(!LocalTest20 && (target20==null || monitor20?.IsVisible!=true)){routeFaults.Add(Monitor20);End20("display_lost");return;}
                if(copy20==null || copy20.PixelWidth!=frame.Width || copy20.PixelHeight!=frame.Height)
                    copy20=new WriteableBitmap(frame.Width,frame.Height,96,96,PixelFormats.Bgra32,null);
                copy20.WritePixels(new Int32Rect(0,0,frame.Width,frame.Height),frame.Output,frame.Width*4,0);
                view20.Source=copy20;
                monitorCopies20++;
            }
            if(movie20==null && sender20==null)return;
            // An already queued frame may predate destination activation.
            if(frame.SinkWidth!=width20)return;
            // Send the operator's composition directly. Never fit the REC canvas a second time.
            bool separateLink=sender20!=null && frame.SinkWidth!=VideoLinkWidth &&
                (frame.Width!=frame.SinkWidth || frame.Height!=1080);
            if(separateLink)
            {
                int bytes=checked(frame.Width*frame.Height*4);
                using var video=BgraBufferLease.RentShared(bytes);
                frame.Output.AsSpan(0,bytes).CopyTo(video.Buffer);
                if(!Permitted20 || !SignalFreshness.Recent(frame.At,r.Elapsed,SignalFreshness.WarnAfter))
                {Interrupt17("age");return;}
                sender20!.Offer(video,frame.Width,frame.Height);
                spoutOffers20++;
            }
            if(movie20==null && separateLink)return;
            int count=checked(width20*1080*4);
            using var owned=BgraBufferLease.RentShared(count);
            frame.Sink[..count].CopyTo(owned.Buffer);
            if(!Permitted20 || !SignalFreshness.Recent(frame.At,r.Elapsed,SignalFreshness.WarnAfter))
            {Interrupt17("age");return;}
            if(!separateLink && sender20!=null){sender20.Offer(owned,width20,1080);spoutOffers20++;}
            if(movie20!=null){movie20.Offer(owned);movieOffers20++;}
        }
        catch(Exception error){Failure20(error.Message);}
    }
    private bool FinishDestinations20()
    {
        End20("exit");
        CloseMonitor20();
        try{Task.WaitAll(draining20.ToArray(),10000);}
        catch(AggregateException){ /* individual failures reported below */ }
        Update20();
        return draining20.Count==0 && !Active20 && errors20==0;
    }
}
