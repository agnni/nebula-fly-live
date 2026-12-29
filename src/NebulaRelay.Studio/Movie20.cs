using System.Diagnostics;
using System.IO;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

// Local, silent, one segment per grant and raster. Never hold a receiver frame.
internal sealed class Movie20
{
    internal sealed record Result(string Name,long Frames,long Dropped,int Exit,string? Error,long First,long Last,long Cut,uint Duration);
    private readonly object gate=new();
    private readonly int width;
    private BgraBufferLease? pending;
    private long dropped,queued,cut,grant;
    private bool stop;
    private long firstWritten,lastWritten;
    internal TimeSpan? WrittenDuration
    {
        get
        {
            lock(gate)
            {
                if(stop || lastWritten==0 || Stopwatch.GetElapsedTime(lastWritten)>SignalFreshness.WarnAfter)
                    return null;
                return Stopwatch.GetElapsedTime(firstWritten,lastWritten);
            }
        }
    }
    internal string PathName {get;}
    internal Task<Result> Completion {get;}
    internal Movie20(string folder,int raster)
    {
        if(raster!=1440 && raster!=1920)throw new ArgumentOutOfRangeException(nameof(raster));
        width=raster;
        Directory.CreateDirectory(folder);
        PathName=Path.Combine(folder,$"Program-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.mp4");
        Space();
        Completion=Task.Run(Encode);
    }
    private void Space()
    {
        var drive=new DriveInfo(Path.GetPathRoot(PathName)!);
        if(drive.DriveType!=DriveType.Fixed || drive.AvailableFreeSpace<512L*1024*1024)
            throw new IOException("MP4 · 512 MiB");
    }
    internal void Offer(BgraBufferLease source,bool plate=false)
    {
        lock(gate)
        {
            if(stop)return;
            if(pending!=null){pending.Dispose();dropped++;}
            if(plate)grant++;
            pending=source.Retain();
            queued=Stopwatch.GetTimestamp();
            Monitor.Pulse(gate);
        }
    }
    internal void Stop(long cutoff=0)
    {
        lock(gate)
        {
            if(stop)return;
            cut=cutoff==0 ? Stopwatch.GetTimestamp() : cutoff;
            stop=true;
            if(pending!=null){pending.Dispose();dropped++;pending=null;}
            Monitor.Pulse(gate);
        }
    }
    private Result Encode()
    {
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"runtime","ffmpeg.exe"))
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardError=true
        };
        var temp=PathName+".partial";
        foreach(string token in new[]{"-nostdin","-hide_banner","-loglevel","error","-n",
            "-f","rawvideo","-video_size",$"{width}x1080","-framerate","30","-pixel_format","bgra",
            "-i","pipe:0","-an","-c:v","mpeg4","-q:v","3","-pix_fmt","yuv420p","-threads","4",
            "-bf","0","-use_editlist","0","-movie_timescale","30000","-video_track_timescale","30000",
            "-f","mp4",temp})info.ArgumentList.Add(token);
        long frames=0;
        List<long> stamps = [];
        uint duration = 0;
        int exit=-1;
        string? failure=null;
        using var child=new Process {StartInfo=info};
        bool running=false;
        try
        {
            running=child.Start();
            if(!running)throw new IOException("FFmpeg");
            var stderr=child.StandardError.ReadToEndAsync();
            var pipe=child.StandardInput.BaseStream;
            var scratch=new byte[width*1080*4];
            while(true)
            {
                if(frames%60==0)Space();
                BgraBufferLease lease;
                long offered,permission;
                lock(gate)
                {
                    while(pending==null && !stop)Monitor.Wait(gate);
                    if(stop)break;
                    permission=grant;
                    offered=queued;
                    lease=pending!;
                    pending=null;
                    if(Stopwatch.GetElapsedTime(queued)>SignalFreshness.WarnAfter)
                    {lease.Dispose();dropped++;continue;}
                    // Only one already committed write may complete beyond this fence.
                }
                using(lease)
                {
                    lease.Buffer.AsSpan(0,scratch.Length).CopyTo(scratch);
                }
                lock(gate)
                {
                    if(stop || permission!=grant || Stopwatch.GetElapsedTime(offered)>SignalFreshness.WarnAfter){dropped++;continue;}
                }
                if(stamps.Count>=Mp4Timing.MaxFrames) throw new IOException("MP4: segment limit");
                pipe.WriteAsync(scratch,0,scratch.Length).WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
                lock(gate)
                {
                    if(!stop)
                    {
                        if(firstWritten==0) firstWritten=offered;
                        lastWritten=offered;
                    }
                }
                stamps.Add(offered);
                frames++;
            }
            child.StandardInput.Close();
            if(!child.WaitForExit(4000))throw new TimeoutException("FFmpeg");
            exit=child.ExitCode;
            string message=stderr.GetAwaiter().GetResult().Trim();
            if(exit!=0 || frames==0 || new FileInfo(temp).Length<100)
                throw new IOException("MP4 "+exit+" "+message[..Math.Min(220,message.Length)]);
            duration=Mp4Timing.FinalizeFile(temp,stamps,cut);
            File.Move(temp,PathName);
        }
        catch(Exception e){failure=e.Message;}
        finally
        {
            Stop();
            if(running && !child.HasExited)
            {
                child.Kill();
                if(!child.WaitForExit(1500))failure="FFmpeg timeout";
            }
        }
        return new(Path.GetFileName(PathName),frames,dropped,exit,failure,stamps.FirstOrDefault(),stamps.LastOrDefault(),cut,duration);
    }
}
