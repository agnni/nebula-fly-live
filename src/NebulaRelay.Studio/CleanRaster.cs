// SPDX-FileCopyrightText: 2026 Geovanni Lima
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using NebulaRelay.VideoFraming;
namespace NebulaRelay.Studio;

// BGRA, top-down. Fit never crops. The encoder and sharing SDK keep a fixed canvas per activation.
internal static class CleanRaster
{
    internal static bool Valid(int width,int height,int stride,int bytes) =>
        width is >=16 and <=4096 && height is >=16 and <=2160 &&
        stride>=width*4 && (long)(height-1)*stride+width*4<=bytes;

    // Inverse of the same normalized image rectangle used by the operator overlay.
    internal static void Render(ReadOnlySpan<byte> input,int width,int height,Span<byte> output,FramingPlan plan)
    {
        int w=plan.Output.Width,h=plan.Output.Height;
        var src=MemoryMarshal.Cast<byte,uint>(input[..checked(width*height*4)]);
        var dst=MemoryMarshal.Cast<byte,uint>(output[..checked(w*h*4)]);
        var image=plan.Image;
        Span<int> columns=stackalloc int[w];
        for(int x=0;x<w;x++)
            columns[x]=(int)Math.Floor(((x+.5)/w-image.X)*width/image.Width);
        for(int y=0;y<h;y++)
        {
            var row=dst.Slice(y*w,w);
            int sy=(int)Math.Floor(((y+.5)/h-image.Y)*height/image.Height);
            if((uint)sy>=(uint)height){row.Fill(0xff000000);continue;}
            var from=src.Slice(sy*width,width);
            for(int x=0;x<w;x++)
                row[x]=(uint)columns[x]<(uint)width ? from[columns[x]] : 0xff000000;
        }
    }

    internal static void Fit(ReadOnlySpan<byte> input,int width,int height,Span<byte> output,int target,int lines)
    {
        var src=MemoryMarshal.Cast<byte,uint>(input[..checked(width*height*4)]);
        var dst=MemoryMarshal.Cast<byte,uint>(output[..checked(target*lines*4)]);
        if(width==target && lines==height){src.CopyTo(dst);return;}
        int w=Math.Clamp((int)Math.Round((double)width*lines/height),1,target);
        int h=Math.Clamp((int)Math.Round((double)height*target/width),1,lines);
        int left=(target-w)/2, top=(lines-h)/2;
        dst.Fill(0xff000000);
        Span<int> columns=stackalloc int[w];
        if(w!=width)for(int x=0;x<w;x++)columns[x]=(2*x+1)*width/(2*w);
        for(int y=0;y<h;y++)
        {
            var from=src.Slice(((2*y+1)*height/(2*h))*width,width);
            var row=dst.Slice((y+top)*target+left,w);
            if(w==width)from.CopyTo(row);
            else for(int x=0;x<w;x++)row[x]=from[columns[x]];
        }
    }
}
