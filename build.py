# SPDX-License-Identifier: GPL-3.0-or-later
"""Build from this source kit alone. Work and tool packages stay outside the kit."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import struct
import subprocess
import sys
import xml.etree.ElementTree as ET
import zipfile
from rebuild import check, digest, build as managed_build

SOURCE = Path(__file__).resolve().parent
REF = {n:h for h,n in (row.split('  ', 1) for row in (SOURCE/'reference.sha256').read_text().splitlines())}
PREFIX = 'Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-'


def run(*args):
    subprocess.run(args, check=True)


def payload(folder):
    return {p.relative_to(folder).as_posix(): digest(p) for p in sorted(folder.rglob('*')) if p.is_file()}


def manifest(table, path):
    with path.open('x', encoding='utf8', newline='\n') as out:
        for name, h in sorted(table.items()):
            out.write(f'{h}  {name}\n')


def archive(folder, path):
    entries = payload(folder)
    manifest(entries, folder/'SHA256SUMS')
    with zipfile.ZipFile(path, 'x') as z:
        for name in sorted([*entries, 'SHA256SUMS']):
            p = folder/name
            raw = p.read_bytes()
            # Filenames in the source tar are upstream data, not build products.
            if not name.endswith('.tar.gz'):
                lowered = raw.lower()
                # Build the sentinels from components so this script also passes
                # the same path checks as every other source file in the kit.
                # Only a real user directory is a match, not the escaped
                # directory-name check embedded in compile_sender.py.
                check(not re.search(rb'[\\/]users[\\/][^\\/\x00\r\n]', lowered) and
                      not re.search(rb'[\\/]\0u\0s\0e\0r\0s\0[\\/]\0[^\\/\x00\r\n]', lowered),
                      'user path: '+name)
                for token in (str(folder.parent).lower(),
                              *(sep+part+sep for sep in ('/', '\\')
                                for part in (os.environ.get('NEBULA_PRIVATE_DIR','private-workspace'), sep.join(('appdata','local','temp'))))):
                    check(all(token.encode(enc) not in lowered for enc in ('utf8', 'utf-16le')),
                          'non-neutral path: '+name)
                if p.suffix in ('.dll','.exe','.cso'):
                    check(all('nebula04test'.encode(enc) not in lowered for enc in ('ascii','utf-16le')),
                          'private discovery name')
            info = zipfile.ZipInfo(name, (2026, 12, 27, 0, 0, 0))
            info.create_system = 3
            info.external_attr = 0o100644 << 16
            z.writestr(info, raw, compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)
    with zipfile.ZipFile(path) as z:
        check(z.testzip() is None and len(z.namelist()) == len(entries)+1, 'ZIP integrity')
        for name,h in entries.items():
            check(hashlib.sha256(z.read(name)).hexdigest()==h, name)
    return digest(path)


def pe_times(data):
    """Locate the COFF and IMAGE_DEBUG_DIRECTORY times of an unsigned x64 image."""
    def read(fmt, at):
        return struct.unpack_from('<'+fmt, data, at)
    pe, = read('I',60)
    check(data[pe:pe+4] == b'PE\0\0' and read('H',pe+4)==(0x8664,), 'PE64')
    opt = pe+24
    check(read('H',opt)==(0x20b,) and read('II',opt+112+32)==(0,0), 'unsigned only')
    rva, size = read('II',opt+112+48)
    check(size == 28, 'expected a single debug directory')
    first = opt + read('H',pe+20)[0]
    for i in range(read('H',pe+6)[0]):
        va, length, pos = read('III', first+i*40+12)
        if va <= rva and rva+size <= va+length:
            return pe+8, pos+(rva-va)+4
    raise ValueError('missing debug directory')


def locked_media(tree, runtime, log):
    # Preserve actual linker output under media/build. Only use the recorded
    # r1 metadata if the resulting full SHA-256 is exactly the approved one.
    times = json.loads((SOURCE/'pe-times.json').read_bytes())
    runtime.mkdir()
    records = {}
    for name, stamp in times.items():
        original, = tree.rglob(name)
        data = bytearray(original.read_bytes())
        offsets = pe_times(data)
        actual = [struct.unpack_from('<I',data,k)[0] for k in offsets]
        check(actual[0]==actual[1], 'PE timestamp mismatch')
        for k in offsets:
            struct.pack_into('<I', data, k, stamp)
        h = hashlib.sha256(data).hexdigest()
        records[name] = dict(raw=digest(original), fields=offsets, linkerTime=actual[0],
                             referenceTime=stamp, normalized=h, identical=h==REF['runtime/'+name])
        if records[name]['identical']:
            (runtime/name).write_bytes(data)
    log.write_text(json.dumps(records,indent=2))
    check(all(r['identical'] for r in records.values()), 'media drift, see media-comparison.json')
    shutil.copyfile(tree/'COPYING.LGPLv3', runtime/'LICENSE.txt')


def verify_sources():
    items = json.loads((SOURCE/'managed-inputs.json').read_bytes())
    for n,meta in items.items():
        check(digest(SOURCE/n)==meta['sha256'], 'source drift: '+n)
    langs=[]
    for lang in ('es','en'):
        resources = ET.parse(SOURCE/f'src/NebulaRelay.Studio/Localization/Strings.{lang}.xaml')
        keys=[next(iter(el.attrib.values())) for el in resources.getroot()]
        check(len(set(keys))==len(keys), 'duplicate translation')
        langs.append(set(keys))
    check(langs[0]==langs[1], 'translation parity')
    print(len(items), 'managed inputs,', len(langs[0]), 'keys per language')


def build(out, tools, media):
    check(not out.is_relative_to(SOURCE), 'choose a sibling output directory')
    verify_sources()
    out.mkdir(parents=True,exist_ok=False)
    app = out/'windows'
    app.mkdir()
    if media is None:
        media = out/'media/build'
        run(sys.executable,'-B',SOURCE/'scripts/release/reduced/multimedia.py','build',
            '--tools', tools, '--output', media.parent)
    check(json.loads((media/'result.json').read_bytes())['exit']==0, 'media build')
    locked_media(media/'src',app/'runtime',out/'media-comparison.json')
    native = out/'native'
    run(sys.executable,'-B',SOURCE/'native/compile_sender.py',native)
    for n in ('SpoutStudio.dll','SpoutStudio.dll.manifest'):
        shutil.copyfile(native/n,app/n)
    managed_build(SOURCE,out/'managed',app/'runtime')
    for p in (out/'managed/publish').glob('NebulaRelay.*'):
        if p.suffix != '.pdb':
            shutil.copyfile(p,app/p.name)
    docs = {'SPOUT-LICENSE.txt':'native/sdk/LICENSE',
            'LICENSE.LiveView.txt':'src/NebulaRelay.Receiver/LICENSE.LiveView.txt'}
    for n in REF:
        if n.startswith(('Compatibility/', 'Fonts/', 'LICENSES/', 'notices/')) or n in docs or n in (
                'LICENSE','AUTHORS.md','TRADEMARKS.md','QUICKSTART.md','PORTABILITY.md','DEPENDENCIES.md'):
            (app/n).parent.mkdir(exist_ok=True,parents=True)
            shutil.copyfile(SOURCE/docs.get(n,n),app/n)
    built=payload(app)
    changes={n:dict(reference=REF.get(n),built=built.get(n)) for n in sorted(set(REF)|set(built))
             if REF.get(n)!=built.get(n)}
    (out/'comparison.json').write_text(json.dumps(changes,indent=2))
    check(set(built)==set(REF), 'unexpected inventory')
    check(all(n in ('PORTABILITY.md','QUICKSTART.md','DEPENDENCIES.md','AUTHORS.md') for n in changes),
          'non-document drift, inspect comparison.json before packaging')
    kit=out/'source'
    kit.mkdir()
    for name in (SOURCE/'FILES.txt').read_text(encoding='utf8').splitlines():
        src = SOURCE/name
        dst = kit/name
        check(src.resolve().is_relative_to(SOURCE) and dst.resolve().is_relative_to(kit)
              and not dst.exists() and '.git' not in src.parts, 'bad source entry')
        dst.parent.mkdir(parents=True,exist_ok=True)
        shutil.copyfile(src,dst)
    for n in ('src/config.h','src/config_components.h','src/ffbuild/config.mak','steps.sh'):
        p=kit/'ffmpeg-config'/n
        p.parent.mkdir(parents=True,exist_ok=True)
        shutil.copyfile(media/n,p)
    config=json.loads((media/'result.json').read_bytes())
    config.pop('seconds',None)
    (kit/'ffmpeg-config/result.json').write_text(json.dumps(config,indent=2))
    packages={}
    for folder,label in [(kit,'source'),(app,'win-x64')]:
        name=PREFIX+label+'.zip'
        packages[name]=archive(folder,out/name)
    manifest(packages,out/'SHA256SUMS')
    print('Local only',packages)


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('output',type=Path)
    parser.add_argument('--tools',required=True,type=Path)
    parser.add_argument('--media',type=Path,help='Use an existing fresh build with identical locked payload')
    args=parser.parse_args()
    build(args.output.resolve(), args.tools.resolve(), args.media.resolve() if args.media else None)
