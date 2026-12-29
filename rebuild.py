# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright 2026 Geovanni Lima
"""Rebuild the managed application, optionally rebinding compatible FFmpeg DLLs in a NEW tree."""
import hashlib,json,os,shutil,subprocess,sys
from pathlib import Path

def digest(path):
    with path.open('rb') as f:
        return hashlib.file_digest(f,'sha256').hexdigest()

def check(ok, reason):
    if not ok:
        raise ValueError(reason)

PINS={'NebulaRelay.Receiver/PersistentH264.cs':('avcodec-62.dll','avutil-60.dll','swscale-9.dll'),
      'NebulaRelay.Studio/ConventionalStartup.cs':('swresample-6.dll',)}

def build(source, output, runtime):
    source,output,runtime=map(Path.resolve,(source,output,runtime))
    check(not output.exists() and not output.is_relative_to(source) and not output.is_relative_to(runtime),'choose a new sibling directory')
    original=json.loads((source/'pins.json').read_bytes())
    work=output/'work'
    work.mkdir(parents=True)
    for name in ('assets','src'):
        shutil.copytree(source/name,work/name)
    shutil.copyfile(source/'global.json',work/'global.json')
    for file,libs in PINS.items():
        path=work/'src'/file
        data=path.read_bytes()
        for name in libs:
            old=original[name].encode()
            check(data.count(old)==1, 'unexpected pin '+name)
            data=data.replace(old,digest(runtime/name).encode())
        path.write_bytes(data)
    dotnet=Path(os.environ.get('NEBULA_BUILD_DOTNET',Path(os.environ['ProgramFiles'])/'dotnet/dotnet.exe'))
    env=dict(os.environ,DOTNET_CLI_HOME=str(output/'cli'),TEMP=str(output),TMP=str(output),
             NUGET_PACKAGES=str(output/'packages'),DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_NOLOGO='1')
    (output/'packages').mkdir()
    check(subprocess.check_output([dotnet,'--version'],cwd=work,env=env,text=True).strip()=='10.0.405','SDK')
    cmd=[dotnet,'publish','src/NebulaRelay.Studio/NebulaRelay.Studio.csproj','-c','Release','-p:Platform=x64',
         '-p:UseSharedCompilation=false','-nodeReuse:false','-p:NuGetAudit=false','-p:RestoreSources='+env['NUGET_PACKAGES'],
         '-p:UseAppHost=true','-p:SelfContained=false',
         '-p:Deterministic=true','-p:PathMap='+str(work)+'=/_/','-o',output/'publish']
    with (output/'build.log').open('xb') as log:
        subprocess.run(cmd,cwd=work,env=env,stdout=log,stderr=subprocess.STDOUT,check=True)
    print('Release x64',output/'publish')

if __name__=='__main__':
    if len(sys.argv)!=3:raise SystemExit('python -B rebuild.py NEW_DIRECTORY RUNTIME_DIRECTORY')
    build(Path(__file__).resolve().parent,Path(sys.argv[1]),Path(sys.argv[2]))
