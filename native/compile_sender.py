# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright 2026 Geovanni Lima
"""Build the self-contained sender source kit using the Community 2026 x64 toolchain."""
from pathlib import Path
import json, os, subprocess, sys, hashlib, shutil, re
def check(ok,why):
    if not ok:raise RuntimeError(why)
def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest()
def build(source,out):
    expected={n:h for h,n in (l.split('  ') for l in (source/'inputs.sha256').read_text().splitlines())}
    check({p.relative_to(source).as_posix():sha(p) for p in source.rglob('*') if p.is_file() and p.name!='inputs.sha256'}==expected,'source inventory')
    out.mkdir()
    shutil.copytree(source,out/'native')
    files=['native/Bridge.cpp','native/SenderSupport.cpp','native/SenderMemory.cpp',
           'native/sdk/SpoutDirectX/SpoutDX/SpoutDX.cpp',*sorted(p.relative_to(out).as_posix() for p in (out/'native/sdk/SpoutGL').glob('*.cpp'))]
    check(len(files)==7,'native list')
    vc=Path(os.environ['ProgramFiles'])/'Microsoft Visual Studio/18/Community/VC/Auxiliary/Build/vcvars64.bat'
    cmd=['cl.exe','/nologo','/std:c++17','/O2','/EHsc','/utf-8','/MD','/LD','/W3',
         '/Inative/sdk/SpoutGL','/Inative/sdk/SpoutDirectX/SpoutDX',*files,'/FeSpoutStudio.dll',
         'd3d11.lib','dxgi.lib','opengl32.lib','winmm.lib','user32.lib','gdi32.lib','ole32.lib',
         '/link','/MANIFEST','/Brepro']
    (out/'compile.cmd').write_text('@echo off\ncall "'+str(vc)+'"\nif errorlevel 1 exit /b 1\nwhere cl\n'+
        ' '.join(cmd)+'\nif errorlevel 1 exit /b 1\ndumpbin /imports /exports SpoutStudio.dll > imports.txt\n')
    env=dict(os.environ,TMP=str(out),TEMP=str(out),VSLANG='1033')
    for k in ('CL','_CL_','LINK','_LINK_'):env.pop(k,None)
    with (out/'build.log').open('xb') as log:
        subprocess.run(['cmd.exe','/d','/c','compile.cmd'],cwd=out,env=env,stdout=log,stderr=subprocess.STDOUT,check=True,creationflags=subprocess.CREATE_NO_WINDOW)
    dll=out/'SpoutStudio.dll'
    data=dll.read_bytes()
    info=(out/'imports.txt').read_text(errors='replace')
    check(all(x.encode()+b'\0' in data for x in ('ActiveSenderName','SpoutSenderNames','Open33','NebulaSpoutSend','NebulaSpoutClose')),'ABI or discovery')
    check(all(k.lower().encode(enc) not in data.lower() for k in ('Nebula04Test',str(out.parent),'\\users\\',os.environ.get('NEBULA_PRIVATE_DIR','private-workspace')) for enc in ('ascii','utf-16-le')),'non-neutral path or private key name')
    check(not re.search(r'Reg(?:Set|Delete|Create|Replace|Rename|Restore)',info),'registry mutation imported')
    check('VCRUNTIME140' in info.upper() and 'MSVCP140' in info.upper(),'dynamic CRT')
    results={n:sha(out/n) for n in ['SpoutStudio.dll','SpoutStudio.dll.manifest','imports.txt','build.log']}
    (out/'build.json').write_text(json.dumps(results,indent=2))
    print(results)
if __name__=='__main__':build(Path(__file__).resolve().parent,Path(sys.argv[1]).resolve())
