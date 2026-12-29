# SPDX-License-Identifier: GPL-3.0-or-later
# SPDX-FileCopyrightText: 2026 Geovanni Lima
"""Build the pinned multimedia runtime without network, devices or installations."""
from pathlib import Path
import argparse, hashlib, json, os, subprocess, tarfile, time
ROOT=Path(__file__).resolve().parents[3]
INPUT=ROOT/'artifacts/build-tools'
OUT=ROOT/'artifacts/media'
FF=ROOT/'third-party/ffmpeg/ffmpeg-fc652537fd.tar.gz'
GIT=(Path(os.environ['ProgramFiles'])/'Git/usr/bin')
VC=(Path(os.environ['ProgramFiles'])/'Microsoft Visual Studio/18/Community/VC/Auxiliary/Build/vcvars64.bat')
INPUTS={
 FF:'b16bb2c2a0affb8d50051d928d151b2879312e13a81f8fa3943b48fffdfcc56c',
 INPUT/'make.tar.zst':'af0bdba17f06fe037f0194069adaa31a8fe45f1a11381501896aea1fae37bd5d',
 INPUT/'nasm.tar.zst':'1ab3d9d7f86f57a66cc506799648527b9215c3eb1b7bd404d886d59b503a05b7'}
def sha(f):
    with f.open("rb") as s:return hashlib.file_digest(s,'sha256').hexdigest()
def require(b,text):
    if not b:raise RuntimeError(str(text))
def tools():
    for f,h in INPUTS.items():require(sha(f)==h,f.name)
    dst=OUT/'tools'
    dst.mkdir(exist_ok=True)
    for name in ('make','nasm'):
        f=INPUT/(name+'.tar.zst')
        with tarfile.open(f,'r:*') as t:
            data=t.extractfile('usr/bin/'+name+'.exe').read()
            p=dst/(name+'.exe')
            if not p.exists():p.write_bytes(data)
            require(p.read_bytes()==data,name)
    return dst
FLAGS="""--toolchain=msvc --extra-cflags=-MD --arch=x86_64 --target-os=win64 --enable-shared --disable-static --enable-version3 --disable-debug --disable-doc --disable-autodetect --disable-network --disable-avdevice --disable-devices --disable-hwaccels --disable-d3d11va --disable-d3d12va --disable-dxva2 --disable-mediafoundation --disable-everything --disable-programs --enable-ffmpeg --enable-avfilter --enable-swscale --enable-swresample --enable-decoder=h264,rawvideo,mpeg4 --enable-parser=h264,mpeg4video --enable-encoder=mpeg4,rawvideo --enable-protocol=file,pipe --enable-muxer=mp4,rawvideo,framemd5 --enable-demuxer=h264,rawvideo,mov --enable-filter=scale,format --extra-version=nebula-min2""".split()
def patch(src):
    p=src/'libavcodec/cbs.c'
    require(sha(p)=='e16b00191256d9c1ed5f4e2f06301aefee049cfdea2865dc9285c71edd4056b1','CBS source hash')
    s=p.read_bytes()
    close=b'    &CBS_FUNC(type_vp9),\n#endif\n'
    test=b'i < FF_ARRAY_ELEMS(cbs_type_table)'
    require(s.count(close)==1 and s.count(test)==1,'CBS patch drift')
    s=s.replace(close,close+b'    NULL, /* Nebula Fly LIVE 2026-12-27: permit an empty CBS list on MSVC. */\n')
    p.write_bytes(s.replace(test,b'cbs_type_table[i] != NULL'))
    return sha(p)
def build(tag):
    require(tag.isascii() and tag.isalnum(),'new alphanumeric tag')
    OUT.mkdir(parents=True,exist_ok=True)
    dst=tools()
    work=OUT/tag
    work.mkdir()
    src=work/'src'
    for d in ('temp','home','src'):(work/d).mkdir()
    src=work/'src'
    with tarfile.open(FF) as t:
        require(t.pax_headers['comment']=='fc652537fd46691a7f29c9dcd2de4aaca45cec6f','FFmpeg identity')
        for m in t:
            if not m.isfile():continue
            p=src/Path(m.name).relative_to('FFmpeg-fc652537fd46691a7f29c9dcd2de4aaca45cec6f')
            require(p.resolve().is_relative_to(src),m.name)
            p.parent.mkdir(parents=True,exist_ok=True)
            with p.open('xb') as f:f.write(t.extractfile(m).read())
    changed=patch(src)
    # Keep assertions and line numbers, replace the diagnostic filename only.
    mapped={}
    for rel in ("libavcodec/put_bits.h","libavcodec/bytestream.h",
                "libavcodec/cbs_apv_syntax_template.c","libavcodec/cbs_av1_syntax_template.c",
                "libavutil/iamf.h","libswscale/swscale_internal.h"):
        path=src/rel
        marker=f'// Nebula Fly LIVE 2026-12-27: reproducible diagnostic filename.\n#line 1 "{rel}"\n'
        path.write_bytes(marker.encode("ascii")+path.read_bytes())
        mapped[rel]=sha(path)
    version='n8.1.4-43-gfc652537fd'
    with (src/'VERSION').open('xb') as out:out.write((version+'\n').encode('ascii'))
    env=dict(os.environ,HOME=str(work/'home'),TMP=str(work/'temp'),TEMP=str(work/'temp'),
             PATH=str(dst)+';'+str(GIT)+';'+os.environ['PATH'],VSLANG='1033',LC_ALL='C',CHERE_INVOKING='1')
    for n in ['BASH_ENV','ENV','MAKEFLAGS','CL','_CL_','LINK','_LINK_','FFREPORT']:env.pop(n,None)
    script='set -ex\nwhich cl link make nasm\nmake --version\nnasm -v\nsh ./configure '+' '.join(FLAGS)+'\nmake -j6 V=1 REVISION=n8.1.4-43-gfc652537fd\n'
    name='steps'
    (work/(name+'.sh')).write_bytes(script.encode())
    (work/(name+'.cmd')).write_text('@echo off\ncall "'+str(VC)+'"\nif errorlevel 1 exit /b 1\n"'+str(GIT/'bash.exe')+'" --noprofile --norc ../'+name+'.sh\n',encoding='ascii')
    now=time.monotonic()
    with (work/'build.log').open('xb') as log:
        r=subprocess.run(['cmd.exe','/d','/c','..\\'+name+'.cmd'],cwd=src,env=env,stdout=log,stderr=subprocess.STDOUT,timeout=1800,creationflags=subprocess.CREATE_NO_WINDOW)
    record=dict(input={n.name:v for n,v in INPUTS.items()},flags=FLAGS,version=version,patches={"libavcodec/cbs.c":changed,**mapped},seconds=time.monotonic()-now,exit=r.returncode)
    (work/'result.json').write_text(json.dumps(record,indent=2))
    r.check_returncode()
if __name__=='__main__':
    a=argparse.ArgumentParser()
    a.add_argument('tag')
    a.add_argument('--tools',type=Path,default=INPUT)
    a.add_argument('--output',type=Path,default=OUT)
    args=a.parse_args()
    INPUT=args.tools.resolve()
    OUT=args.output.resolve()
    INPUTS={f if f==FF else INPUT/f.name:h for f,h in INPUTS.items()}
    build(args.tag)
