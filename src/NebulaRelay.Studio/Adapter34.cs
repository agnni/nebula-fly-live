// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace NebulaRelay.Studio;

// DXGI 1.1. Resolve the transient LUID for this process, never store a DXGI index.
internal sealed record Adapter34(ulong Id,string Label)
{
    public override string ToString()=>Label;
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private unsafe struct Description
    {
        public fixed char Text[128];
        public uint Vendor,Device,Subsystem,Revision;
        public nuint Video,SystemMemory,Shared;
        public uint Low,High,Flags;
    }
    [DllImport("dxgi.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CreateDXGIFactory1(in Guid iid,out nint factory);

    internal static unsafe Adapter34[] Hardware()
    {
        if(!Environment.Is64BitProcess || sizeof(Description)!=312)throw new InvalidOperationException("Unknown34");
        Guid iid=new("770aae78-f26f-4dba-a829-253c83d1b387");
        Marshal.ThrowExceptionForHR(CreateDXGIFactory1(in iid,out nint factory));
        List<Adapter34> found=[];
        try
        {
            var next=(delegate* unmanaged[Stdcall]<nint,uint,nint*,int>)(*(nint**)factory)[12];
            for(uint i=0;;i++)
            {
                nint adapter=0;
                int result=next(factory,i,&adapter);
                if(result==unchecked((int)0x887A0002))break; // DXGI_ERROR_NOT_FOUND
                Marshal.ThrowExceptionForHR(result);
                try
                {
                    Description d=default;
                    var describe=(delegate* unmanaged[Stdcall]<nint,Description*,int>)(*(nint**)adapter)[10];
                    Marshal.ThrowExceptionForHR(describe(adapter,&d));
                    if((d.Flags&3)!=0)continue; // software or remote
                    var label=new string(d.Text,0,128).TrimEnd('\0',' ');
                    ulong id=((ulong)d.High<<32)|d.Low;
                    if(id==0 || label.Length==0 || found.Any(x=>x.Id==id))
                        throw new InvalidOperationException("Unknown34");
                    found.Add(new(id,label));
                }
                finally{Marshal.Release(adapter);}
            }
        }
        finally{Marshal.Release(factory);}
        // A model name alone cannot disambiguate two identical boards.
        return found.Where(a=>found.Count(b=>StringComparer.OrdinalIgnoreCase.Equals(b.Label,a.Label))==1).ToArray();
    }

    internal static Process FindObs()
    {
        using var here=Process.GetCurrentProcess();
        var instances=Process.GetProcessesByName("obs64");
        Process? selected=null;
        try
        {
            var local=instances.Where(p=>p.SessionId==here.SessionId).ToArray();
            if(local.Length==0)throw new InvalidOperationException("Missing34");
            if(local.Length!=1)throw new InvalidOperationException("Ambiguous34");
            var obs=local[0];
            if(!obs.Modules.Cast<ProcessModule>().Any(m=>string.Equals(m.ModuleName,"win-spout.dll",StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Plugin34");
            if(obs.HasExited)throw new InvalidOperationException("Missing34");
            selected=obs;
            return obs;
        }
        finally{foreach(var p in instances)if(p!=selected)p.Dispose();}
    }
}
