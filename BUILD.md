# Nebula Fly LIVE · V1 Clean 7 · Windows x64

ES · Extraer este ZIP en source, dentro de una raíz neutra nueva. Los efectos no se compilan en Programa. Conservar el HLSL histórico como referencia. Para el ensamblado completo, colocar las herramientas indicadas en tools junto a source. Requiere Python x64 3.15, .NET SDK 10.0.405, MSVC 14.52, SDK Windows 10.0.26100.0 y Git Bash.

EN · Extract this kit to source under a fresh neutral parent. Image effects are excluded from Program. The historical HLSL is retained for reference. Place the two pinned tools below in a sibling tools folder. Use the versions listed above.

- [make 4.4.1-3](https://repo.msys2.org/msys/x86_64/make-4.4.1-3-x86_64.pkg.tar.zst) → make.tar.zst · af0bdba17f06fe037f0194069adaa31a8fe45f1a11381501896aea1fae37bd5d
- [nasm 3.02-1](https://repo.msys2.org/msys/x86_64/nasm-3.02-1-x86_64.pkg.tar.zst) → nasm.tar.zst · 1ab3d9d7f86f57a66cc506799648527b9215c3eb1b7bd404d886d59b503a05b7

~~~powershell
$env:DisableSourceControlManagerQueries='true'
$env:SourceRevisionId='f33fb1ad1b24743b3421c5648c3c2c7d15e1a38f'
$env:ImportDirectoryBuildProps='false'
$env:ImportDirectoryBuildTargets='false'
python -B source/build.py output --tools tools
if ($LASTEXITCODE) { throw 'build' }
Get-Content output/SHA256SUMS
~~~

El árbol de salida debe ser nuevo. build.py recompila FFmpeg, el emisor y Studio. El inventario de referencia fija los bytes de los 46 archivos. Se permiten diferencias documentales explícitas. Nunca se extraen binarios de la referencia. La fecha del ZIP es fija. Los dos campos temporales COFF y directorio de depuración del enlace FFmpeg se normalizan en copias, según pe-times.json, sólo si el SHA-256 final reproduce la referencia. Las salidas crudas y sus tiempos reales se conservan en media y media-comparison.json. Una discrepancia diferente detiene el empaquetado de referencia. Se puede reutilizar la compilación recién terminada mediante --media RUTA/media/build con el mismo control de huellas.

Use a new output tree. The normal path builds FFmpeg, sender and Studio from source. The reference inventory locks the payload with explicit documentation exceptions. The ZIP date is fixed. Two linker timestamps in each unsigned FFmpeg PE copy are normalized to reference metadata only on an exact full hash match. The original outputs and times remain in media and media-comparison.json. Other binary drift stops reference packaging.

## Modificaciones y reenlace / Modifications and relinking

En una copia nueva puede usar libremente otras bibliotecas compatibles. El control de reproducción exacta sólo aplica a la referencia. Ajuste fuentes y recetas según corresponda. Para conservar las comprobaciones de carga, rebuild.py calcula cuatro huellas en un árbol temporal. No exige clave de firma. / Modify a separate copy. The reference lock applies only to exact reproduction. For ABI-compatible replacement libraries, rebuild.py recalculates four pins in a fresh tree without a signing key.

~~~powershell
python -B source/scripts/release/reduced/multimedia.py custom --tools tools --output ff
if ($LASTEXITCODE) { throw 'media' }
$tree='ff/custom/src'
New-Item -ItemType Directory -Path my-runtime -ErrorAction Stop
foreach ($file in 'avcodec-62.dll','avformat-62.dll','avutil-60.dll','avfilter-11.dll','swresample-6.dll','swscale-9.dll','ffmpeg.exe') {
  $one=@(Get-ChildItem $tree -Recurse -File -Filter $file)
  if ($one.Count -ne 1) { throw $file }
  Copy-Item -LiteralPath $one[0].FullName -Destination my-runtime
}
Copy-Item "$tree/COPYING.LGPLv3" my-runtime/LICENSE.txt
python -B source/rebuild.py relinked my-runtime
if ($LASTEXITCODE) { throw 'relink' }
~~~

Utilice el conjunto completo my-runtime y los binarios de relinked/publish en su propia copia. Rebuild actualiza cuatro huellas en un árbol nuevo. Mantenga las ABI de AVPacket y AVFrame. / Replace the whole runtime directory and the NebulaRelay files with the relinked outputs in your local copy. The build updates four pins in a separate tree. Ensure ABI compatibility. No signing key or private test fixtures required.

La fuente de FFmpeg se incluye en third-party/ffmpeg. El script aplica la corrección CBS y seis directivas de diagnóstico. No reaplique el parche informativo. Para reconstruir el emisor modificado, regenere native/inputs.sha256 en su copia y ejecute python -B source/native/compile_sender.py new-native. Conserve avisos y fuentes correspondientes. / The bundled FFmpeg source is under third-party/ffmpeg. The recipe applies the CBS and diagnostic changes. Do not reapply the informational patch. Refresh native/inputs.sha256 for sender changes, rebuild with compile_sender.py and retain the notices. Retain notices and corresponding sources.

## Pruebas sintéticas / Synthetic tests

Con el SDK indicado, en PowerShell, sin dispositivos ni red. El directorio de paquetes vacío impide depender de servicios de paquetes para estas dos bibliotecas. / With the specified SDK, use PowerShell without devices. An empty local source is sufficient for the two libraries.

~~~powershell
$local = New-Item -ItemType Directory -Force ../empty-packages
& (Join-Path $env:ProgramFiles "dotnet/dotnet.exe") build tests/PublicOffline/Offline.csproj -c Release -p:Platform=x64 --artifacts-path ../checks -p:NuGetAudit=false --source $local.FullName
if ($LASTEXITCODE) { throw 'build tests' }
& (Join-Path $env:ProgramFiles "dotnet/dotnet.exe") ../checks/bin/Offline/release/Offline.dll
if ($LASTEXITCODE) { throw 'offline' }
~~~

Se usan tres vectores de geometría y objetos de memoria para verificar selección, protección y retirada. No se abre Studio, OBS o DJI. / Geometry vectors and in-memory frames test selection, protection and withdrawal without opening Studio, OBS or DJI.


ES · Ejecuta las pruebas desde la raíz de la fuente. FILES.txt limita el empaquetado a los archivos declarados. No incluyas el directorio de salida dentro del árbol fuente. Para verificar un ZIP compara primero su huella con la lista de la descarga y las entradas extraídas con SHA256SUMS. Los metadatos de compresión pueden variar.

EN · Run synthetic tests from the source root. FILES.txt restricts packaging to declared files. Keep output outside the source tree. Verify the downloaded archive hash, then check extracted entries against SHA256SUMS. Archive compression metadata can vary.
