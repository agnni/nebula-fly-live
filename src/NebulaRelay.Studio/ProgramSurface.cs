using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NebulaRelay.Output;
using NebulaRelay.Receiver;
using NebulaRelay.StrategicAv;
using NebulaRelay.VideoFraming;

namespace NebulaRelay.Studio;

// Approved Program is the sole input to optional consumers.
internal partial class StudioWindow
{
    private WriteableBitmap? preview17;
    private PersistentReceiver? previewOwner17;
    private FullProgram? queue18;
    private int profile18=-1;
    private long commits18, lastResource18;
    private bool failed18;
    private readonly List<object> measurements18=[];
    private readonly List<object> resources18=[];
    private readonly List<object> drains18=[];
    private long clean17, processed17, confirmed17, resumed17, resets17, displayed17, maxCost18;
    private readonly long[] looks17 = new long[16];
    private long lastUi17, lastCount17;
    private double? fps17;
    private int Profile17 => preferences.Framing.Mode==FramingMode.Native ? 0 : 8;
    private bool Internal18 => CoreAvailable;
    private bool ClosedSinks17 => outputHost is null && spout is null && strategicRecorder is null &&
        !StrategicAvActive && bitmap is null;
    private long compared17;
    private bool automatic17;

    // Called only for a picture already admitted by CopyIfCurrent. Never
    // infer compatibility from bitrate, a bitmap or a decoder counter.
    private bool EligibleComparison(PersistentReceiver active,PersistentReceiver.State v) =>
        v is { ComparisonSerial:>0, IndependentSource:false, Adaptive:true, Confirmed:true,
               Published:true, VideoRecent:true, Closed:false, Corrupt:0, Errors:0 } &&
        liveLink!=null && strategicAdapter.Available && strategicAdapter.InterfaceIdentity==boundIndex &&
        !string.IsNullOrWhiteSpace(active.TransportKey) && active.TransportKey==strategicAdapter.BindingKey;

    private bool Current17(PersistentReceiver active)
    {
        if (failed18 || !Internal18 || !ClosedSinks17 || closing || stopping || !strategicIntent.Connect ||
            !ReferenceEquals(active,receiver) || !ReferenceEquals(active,previewOwner17) ||
            signal.Last is not { } last || !signal.VideoReady(active.Elapsed)) return false;
        var v=active.Read();
        return v is { Closed:false, Published:true, Confirmed:true, VideoRecent:true }
            && (compared17==0 ? v.IndependentSource :
                v.ComparisonSerial==compared17 && EligibleComparison(active,v))
            && last.Session == v.Epoch && last.Decoder == v.PresentationGeneration;
    }

    private Guid? continuityGrant;
    private bool suspended17, pattern17;
    private int sourceWidth17,sourceHeight17;
    // Only the existing explicit Connect + Resume may authorize a replacement transport.
    // Attempt and decoder fences are checked separately before consuming each new frame.
    private string? grantedLink;
    private int grantedStart;
    private bool LinkGranted => liveLink!=null && continuityGrant.HasValue && grantedLink!=null &&
        grantedStart==coreStarts && !closing && !failed18 && !fatal07 && strategicIntent.Connect &&
        (strategicAdapter.CompatibleCount==0 || (strategicAdapter.Available &&
            strategicAdapter.BindingKey==grantedLink));
    private bool OwnsGrant => LinkGranted || grantedLink==null && receiver is PersistentReceiver current && !closing && !stopping &&
        !failed18 && strategicIntent.Connect && current.Read() is {Closed:false} view &&
        continuityGrant==view.Attempt;

    private void Interrupt17(string reason)
    {
        if(!OwnsGrant)
        {
            if(pattern17 && !closing && !stopping && !failed18)
            {
                ResetSurface17(reason,signal.ManualProgramMode??OutputMode.Black);
                return;
            }
            if(!closing && !stopping && !failed18 && strategicIntent.Connect && !Active20)
                ResetSurface17(reason,LossMode);
            else Black17(reason);
            return;
        }
        suspended17=true;
        ResetSurface17(reason,LossMode);
        Plate20(LossMode);
    }

    private void Black17(string reason)
    {
        grantedLink=null;
        continuityGrant=null;
        automatic17=suspended17=pattern17=false;
        bool standby=view20!=null && !closing && !failed18 && reason!="invalid_frame";
        End20(reason,standby);
        ResetSurface17(reason,standby ? SelectedProgramProtection : OutputMode.Black);
    }

    private void ResetSurface17(string reason,OutputMode mode)
    {
        bool changed=!signal.ProgramHeld || preview17!=null || previewOwner17!=null;
        signal.ProtectProgram(mode);
        signal.Begin();
        compared17=0;
        previewOwner17=null;
        queue18?.Revoke();
        preview17=null;
        lastUi17=0;
        fps17=null;
        ProgramScreen.Show(null,default);
        ProgramFps.Show(MetricAvailability.Unknown);
        if (changed)
        {
            resets17++;
            TrackProgram(reason,mode,SafeProgramRaster);
        }
        ResumeProgramButton.IsEnabled=false;
        UpdateContinuousProtection();
    }

    private void Controls17()
    {
        if (!failed18 && queue18?.Fault is { } error)
        {
            failed18=true;
            coreFaults++;
            nativeJournal?.Write("program_worker_error",error);
            Black17("worker_failed");
        }
        bool ready=receiver is PersistentReceiver r && Current17(r);
        if (!ready && previewOwner17!=null) Interrupt17("stale_or_retired");
        if (suspended17 && !OwnsGrant) Black17("grant_closed");
        var now=receiver?.Elapsed ?? TimeSpan.Zero;
        bool compatible=ready && compared17!=0;
        bool stable=!compatible || signal.StableForConsent(now);
        bool canAsk=ready && signal.ProgramHeld && (!suspended17 || OwnsGrant);
        ContinuityChoice.IsEnabled=signal.ProgramHeld && !suspended17 && !closing && !stopping;
        ConfirmCameraButton.IsEnabled=canAsk && stable && !signal.CameraReady(now);
        ResumeProgramButton.IsEnabled=canAsk && stable && signal.CanResume(now,true);
        ProtectProgramButton.IsEnabled=suspended17 || pattern17 || !signal.ProgramHeld || signal.CameraReady(now);
        SignalReadinessText.Text=text[failed18 ? "WorkerFailed18" :
            compatible ? !signal.ProgramHeld ? "ComparedLive" :
                !stable ? "ComparedWait" : signal.CameraReady(now) ? "ComparedResume" : "ComparedConfirm" :
            !signal.ProgramHeld ? "Local17" :
            signal.CameraReady(now) ? "ResumeProgramHelp" :
            ready ? "CoreProtection" : suspended17 ? "P0Waiting" : pattern17 ? "P0Test" : "CoreProtection"];
        if (signal.ProgramHeld) return;
        ProgramWait.Visibility=Visibility.Collapsed;
        if(fps17.HasValue) ProgramFps.Show(MetricAvailability.Current,fps17.Value.ToString("F1",text.Culture));
    }

    private void Intent17(bool resume)
    {
        if (receiver is not PersistentReceiver active || !Current17(active) || !signal.ProgramHeld ||
            (suspended17 && !OwnsGrant) || (compared17!=0 && !signal.StableForConsent(active.Elapsed))) return;
        if (resume)
        {
            if (!signal.Resume(active.Elapsed,true)) return;
            // Keep the already running sinks on their plate independently of
            // whether the owner elected automatic *independent* resumption.
            continuityGrant=active.Read().Attempt;
            automatic17=ContinuityChoice.IsChecked==true;
            suspended17=false;
            grantedLink=continuityGrant.HasValue && strategicAdapter.Available &&
                strategicAdapter.InterfaceIdentity==boundIndex ? strategicAdapter.BindingKey : null;
            grantedStart=coreStarts;
            pattern17=false;
            resumed17++;
        }
        else
        {
            if (signal.CameraReady(active.Elapsed) || !signal.ConfirmCamera(active.Elapsed)) return;
            confirmed17++;
        }
        nativeJournal?.Write(resume?"local_resume":"local_camera",compared17!=0?"explicit_compatible":"explicit_internal",a:signal.Last?.Session,
            b:signal.Last?.Decoder,c:signal.Last?.Sequence);
        Refresh();
    }

    private void Drain18()
    {
        if(queue18 is not {} q)return;
        q.Dispose();
        if(drains18.Count<64)drains18.Add(q.Stats());
        queue18=null;
        profile18=-1;
    }

    private void Sample18(PersistentReceiver active)
    {
        if(options.ProtocolEvidenceDirectory==null || resources18.Count>=1800 ||
            (lastResource18!=0 && Stopwatch.GetElapsedTime(lastResource18).TotalSeconds<1))return;
        lastResource18=Stopwatch.GetTimestamp();
        using var proc=Process.GetCurrentProcess();
        resources18.Add(new {tick=lastResource18,cpu=proc.TotalProcessorTime.TotalSeconds,
            rss=proc.WorkingSet64,privateBytes=proc.PrivateMemorySize64,threads=proc.Threads.Count,
            handles=proc.HandleCount,cores=Environment.ProcessorCount,source=persistentSourceCopies,
            presented=programPresented,mode=Profile17,held=signal.ProgramHeld,
            inputDrops=active.Dispatcher.Dropped});
    }

    // Inside the source owner's existing CopyIfCurrent transaction. No processing wait.
    private void Present18(PersistentReceiver active, DecodedFrame frame)
    {
        if(previewOwner17!=null && !Current17(active))Interrupt17("retired");
        var id=new OutputFrameId(frame.Generation,frame.DecoderGeneration,frame.Sequence);
        var state=active.Read();
        if(!frame.SynchronizationVerified && !EligibleComparison(active,state))
        {
            Interrupt17("comparison_unavailable");
            return;
        }
        if(failed18 || !Internal18 || !ClosedSinks17 ||
           !CleanRaster.Valid(frame.Width,frame.Height,frame.Stride,frame.Pixels.Length))
        {
            Black17("invalid_frame");
            return;
        }
        if(!signal.AcceptsTimestamp(id,frame.DecodedAtHost,active.Elapsed) ||
           !SignalFreshness.Recent(frame.DecodedAtHost,active.Elapsed,SignalFreshness.WarnAfter))
        {
            Interrupt17("stale_frame");
            return;
        }
        if(sourceWidth17!=frame.Width || sourceHeight17!=frame.Height || profile18!=Profile17)
        {
            queue18?.Revoke();
            sourceWidth17=frame.Width; sourceHeight17=frame.Height;
            profile18=Profile17;
        }
        compared17=frame.SynchronizationVerified ? 0 : state.ComparisonSerial;
        previewOwner17=active;
        signal.Presented(id,frame.DecodedAtHost);
        if(suspended17 && automatic17 && frame.SynchronizationVerified && OwnsGrant && Current17(active) &&
           signal.Continue(active.Read().Attempt,continuityGrant,active.Elapsed))
        {
            suspended17=false;
            UpdateContinuousProtection();
            Event20("continuity_restored");
        }
        if(signal.ProgramHeld)return;
        if(!Current17(active) || !signal.CameraReady(active.Elapsed))
        {
            Interrupt17("commit_fence");
            return;
        }
        int mode=Profile17;
        var queue=queue18??=new FullProgram();

        queue.Take(id,mode,active.Elapsed,s=>
        {
            if(signal.ProgramHeld || !Current17(active) || !signal.CameraReady(active.Elapsed))return false;
            var layout=FramingLayout.Calculate(new(s.Width,s.Height),new());
            if(preview17==null || preview17.PixelWidth!=s.Width || preview17.PixelHeight!=s.Height)
                preview17=new(s.Width,s.Height,96,96,PixelFormats.Bgra32,null);
            if(lastAuthorizedProgramRaster!=layout.Output)
            {
                lastAuthorizedProgramRaster=layout.Output;
                UpdateContinuousProtection();
            }
            if(!SignalFreshness.Recent(s.At,active.Elapsed,SignalFreshness.WarnAfter) ||
               signal.ProgramHeld || !Current17(active) || !signal.CameraReady(active.Elapsed))return false;
            preview17.WritePixels(new Int32Rect(0,0,s.Width,s.Height),s.Output,s.Width*4,0);
            ProgramScreen.Show(preview17,layout);
            Commit20(s);
            ProgramWait.Visibility=Visibility.Collapsed;
            if((mode&7)==0)clean17++;else processed17++;
            if(++looks17[mode]==1) nativeJournal?.Write("local_profile","internal",a:mode,b:s.Id.Session,c:s.Id.Decoder,d:s.Id.Sequence);
            displayed17++;programPresented++;
            long stamp=Stopwatch.GetTimestamp();
            maxCost18=Math.Max(maxCost18,TimeSpan.FromMilliseconds(s.Cost).Ticks);
            if(options.ProtocolEvidenceDirectory!=null && commits18++<36000)
                measurements18.Add(new{stamp,mode,s.Width,s.Id,s.Cost,s.Map,
                    age=(active.Elapsed-s.At).TotalMilliseconds,queueToCopy=Stopwatch.GetElapsedTime(s.Start,stamp).TotalMilliseconds});
            if(lastUi17==0){lastUi17=stamp;lastCount17=displayed17;}
            else if(Stopwatch.GetElapsedTime(lastUi17,stamp).TotalSeconds is >=1 and var span)
            {
                fps17=(displayed17-lastCount17)/span;lastUi17=stamp;lastCount17=displayed17;
            }
            return true;
        });
        queue.Offer(frame.Pixels.Span,id,frame.DecodedAtHost,mode,frame.Width,frame.Height,frame.Stride,
            movie20!=null || sender20!=null ? width20 : 0,preferences.Framing);
    }
}
