using System.Diagnostics;
using System.Runtime.InteropServices;
using NebulaRelay.Output;
using NebulaRelay.VideoFraming;

namespace NebulaRelay.Studio;

// Latest-only local consumer. Offer, Revoke, Take and Dispose are serialized by Studio.
// Never retain a receiver frame. Only the worker owns D3D11. No hardware output surface.
internal sealed class FullProgram : IDisposable
{

    internal sealed class Slot
    {
        internal FramingSettings Framing=new();
        internal byte[] Input=[], Output=[], Adapted=[];
        internal int SourceWidth,SourceHeight,Height,SinkWidth;
        internal ReadOnlySpan<byte> Sink => SinkWidth==Width && Height==1080 ? Output : Adapted;
        internal OutputFrameId Id;
        internal TimeSpan At;
        internal int Mode, Width;
        internal long Grant, Start;
        internal double Cost, Map;
    }
    private readonly object gate=new();
    private readonly Stack<Slot> free=new([new(),new(),new()]);
    private readonly Thread worker;
    private Slot? pending, ready;
    private bool stop;
    private long grant;
    private string? fault;
    private long offered,replaced,superseded,revoked,consumed,rejected;
    private int high;
    internal string? Fault { get { lock(gate) return fault; } }
    internal bool HasReady { get { lock(gate) return ready!=null; } }
    internal FullProgram()
    {
        worker=new Thread(Work){IsBackground=true,Name="Nebula internal Program"};
        worker.Start();
    }
    private void Drop(ref Slot? s,ref long count)
    {
        if(s==null)return;
        count++;
        free.Push(s);
        s=null;
    }
    internal void Revoke()
    {
        lock(gate)
        {
            grant++;
            Drop(ref pending,ref revoked);
            Drop(ref ready,ref revoked);
        }
    }
    internal void Offer(ReadOnlySpan<byte> pixels,OutputFrameId id,TimeSpan at,int mode,int width,int height,int stride,int sinkWidth,FramingSettings framing)
    {
        if(!CleanRaster.Valid(width,height,stride,pixels.Length) || !Allowed(mode) || sinkWidth is not (0 or 1440 or 1920))throw new ArgumentException("Invalid Program frame");
        Slot slot;
        lock(gate)
        {
            if(stop || fault!=null)return;
            Drop(ref pending,ref replaced);
            slot=free.Pop();
            slot.Grant=grant;
            slot.Start=Stopwatch.GetTimestamp();
            high=Math.Max(high,3-free.Count);
            offered++;
        }
        slot.Framing=framing;
        slot.SourceWidth=width;
        slot.SourceHeight=height;
        slot.SinkWidth=sinkWidth;
        int count=width*height*4;
        if(slot.Input.Length<count)slot.Input=new byte[count];
        if(stride==width*4)pixels[..count].CopyTo(slot.Input);
        else for(int y=0;y<height;y++)pixels.Slice(y*stride,width*4).CopyTo(slot.Input.AsSpan(y*width*4));
        slot.Id=id;slot.At=at;slot.Mode=mode;
        lock(gate)
        {
            if(fault!=null || stop || grant!=slot.Grant){free.Push(slot);revoked++;return;}
            pending=slot;
            Monitor.Pulse(gate);
        }
    }
    internal bool Take(OutputFrameId current,int mode,TimeSpan now,Func<Slot,bool> commit)
    {
        if(!Allowed(mode))return false;
        Slot s;
        lock(gate)
        {
            if(ready==null)return false;
            s=ready;ready=null;
        }
        bool valid=false;
        try
        {
            valid=s.Grant==grant && s.Mode==mode && s.Id.Session==current.Session &&
                s.Id.Decoder==current.Decoder && s.Id.Sequence<=current.Sequence &&
                SignalFreshness.Recent(s.At,now,SignalFreshness.WarnAfter) && commit(s);
            return valid;
        }
        finally { lock(gate){free.Push(s);if(valid)consumed++;else rejected++;} }
    }
    private static bool Allowed(int mode) => mode is 0 or 8;
    private void Work()
    {
        Slot? current=null;
        try
        {
            while(true)
            {
                lock(gate)
                {
                    while(pending==null && !stop)Monitor.Wait(gate);
                    if(stop)return;
                    current=pending!;
                    pending=null;
                }
                var s=current;
                var start=Stopwatch.GetTimestamp();
                if(!Allowed(s.Mode))throw new InvalidOperationException("Invalid clean Program mode");
                var layout=FramingLayout.Calculate(new(s.SourceWidth,s.SourceHeight),s.Framing);
                s.Width=layout.Output.Width;
                s.Height=layout.Output.Height;
                int bytes=s.Width*s.Height*4;
                if(s.Output.Length<bytes)s.Output=new byte[bytes];
                if(s.Framing.Mode is FramingMode.Native or FramingMode.Fit)
                    CleanRaster.Fit(s.Input,s.SourceWidth,s.SourceHeight,s.Output,s.Width,s.Height);
                else CleanRaster.Render(s.Input,s.SourceWidth,s.SourceHeight,s.Output,layout);
                if(s.SinkWidth>0 && (s.Width!=s.SinkWidth || s.Height!=1080))
                {
                    int n=s.SinkWidth*1080*4;
                    if(s.Adapted.Length<n)s.Adapted=new byte[n];
                    CleanRaster.Fit(s.Output,s.Width,s.Height,s.Adapted,s.SinkWidth,1080);
                }
                s.Map=0;
                s.Cost=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                lock(gate)
                {
                    if(stop || s.Grant!=grant){free.Push(s);revoked++;}
                    else {Drop(ref ready,ref superseded);ready=s;}
                    current=null;
                }
            }
        }
        catch(Exception ex)
        {
            lock(gate)
            {
                fault=ex.GetType().Name+": "+ex.Message;
                if(current!=null){free.Push(current);revoked++;}
                Revoke();
            }
        }
    }
    internal object Stats()
    {
        lock(gate)return new {offered,replaced,superseded,revoked,consumed,rejected,high,
            inUse=stop && !worker.IsAlive ? 0 : 3-free.Count,alive=worker.IsAlive,fault,
            balanced=offered==replaced+superseded+revoked+consumed+rejected};
    }
    public void Dispose()
    {
        lock(gate){stop=true;Revoke();Monitor.Pulse(gate);}
        if(!worker.Join(5000))throw new TimeoutException("Program did not stop");
        lock(gate)
        {
            if(free.Count!=3 || offered!=replaced+superseded+revoked+consumed+rejected)
                throw new InvalidOperationException("Program ownership imbalance");
            free.Clear();
        }
    }
}
