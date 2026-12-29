# Nebula Fly LIVE · V1 Clean 7 · Dependencies and notices

Windows x64 · 1.0.0-rc.v1.clean.7 · Portable sin firma de editor / Portable without publisher signature.

**FFmpeg · Copyright (c) 2000-2026 the FFmpeg developers.** GNU LGPL v3 o posterior / GNU LGPL v3 or later. [GNU GPL v3](LICENSE) · [GNU LGPL v3](notices/FFmpeg-COPYING.LGPLv3).

| Grupo / Group | Contenido y procedencia / Contents and origin | Estado / Status |
|---|---|---|
| Nebula Fly LIVE | © 2026 Geovanni Lima. Iniciativa y dirección propias con asistencia de ChatGPT y Codex. GPL-3.0-or-later para código propio y recursos gráficos expresamente incluidos en REUSE.toml. / Original code and listed project artwork only. | LICENSE, AUTHORS.md, TRADEMARKS.md. Sin extensión al resto de la marca Nebula Fly. / Trademark policy is separate. |
| LiveView | MIT · Goggle 3 LiveView contributors, 3edac3b5a3c1099a8cbe2e0dea180dcac33381a8 | notices/LiveView.txt and Compatibility/Upstream notices. No later AGPL version imported. |
| IM-LINK | MIT · IMFPV / Ivan Molè, 27b8f7bd7541de02ba64ec4f3fcdbed3d23ea6cb | notices/IM-LINK-MIT.txt. Adapted portions retain MIT. |
| Space Grotesk | © 2020 The Space Grotesk Project Authors. OTF Regular, Medium, Bold, OFL 1.1 | Fonts/OFL.txt. Unmodified fonts. |
| Programa / Program | Nativo, 16:9 y 9:16. Fit, Crop y ajustes manuales. / Native, landscape and portrait with Fit, Crop and custom framing. | HLSL histórico sólo en Source. / Historical HLSL in Source only. |

## FFmpeg

Los avisos históricos de Compatibility/Upstream describen el paquete original de LiveView. Las versiones de FFmpeg y las rutas de esa aplicación no corresponden a esta edición. El inventario aplicable a este ZIP se encuentra en SHA256SUMS. En el ZIP de fuentes, REUSE.toml identifica los gráficos cubiertos y managed-inputs.json distingue los 174 insumos del proyecto. / Compatibility/Upstream notices document the original LiveView package. For this build use SHA256SUMS and the FFmpeg details below. The source kit lists the covered artwork in REUSE.toml and project inputs in managed-inputs.json.

Nebula Fly LIVE utiliza FFmpeg, © los desarrolladores de FFmpeg. / Nebula Fly LIVE uses FFmpeg, copyright the FFmpeg developers. [fc652537fd46691a7f29c9dcd2de4aaca45cec6f](https://github.com/FFmpeg/FFmpeg/tree/fc652537fd46691a7f29c9dcd2de4aaca45cec6f), versión n8.1.4-43-gfc652537fd-nebula-min2, LGPLv3 o posterior según la configuración y los términos de cada archivo. / LGPLv3 or later subject to per-file terms. FFmpeg LICENSE and COPYING texts are included under notices/. See also LICENSE and runtime/LICENSE.txt.

- DLL compartidas / shared libraries: avcodec-62, avutil-60, swscale-9, swresample-6, avformat-62, avfilter-11. CLI ffmpeg.exe. H.264 nativo de entrada y MPEG-4 Part 2 en MP4 sin audio. / Native H.264 input and silent MPEG-4 Part 2 MP4 recording.
- Sin avdevice, red FFmpeg, OpenH264, LCEVCdec ni encoder H.264. / Exclusions apply to this variant only. FFmpeg networking is separate from Standard Link.
- Modificación CBS del 27/12/2026 para MSVC, versión fijada y receta en el archivo fuente. Se permite modificar, recombinar y reenlazar, incluida ingeniería inversa para depurar los cambios de las bibliotecas. Se facilitan fuentes y una ruta de reconstrucción que recalcula las huellas de cuatro DLL en una copia local. / The source kit includes the dated CBS patch, version, recipe and a rebuild path for compatible replacements. Library modification, relinking and reverse engineering for debugging those modifications are permitted.
- La fuente correspondiente se ofrece junto al Portable en el ZIP de fuentes de la misma versión, sin coste adicional. BUILD.md incluye la receta de sustitución y reenlace. / Matching source accompanies Portable at no extra charge. See BUILD.md in the source archive for replacement and relinking. [GPL §6](https://opensource.org/license/gpl-3-0) · [LGPL §4](https://opensource.org/license/lgpl-3-0) · [FFmpeg](https://ffmpeg.org/legal.html). No se concede autorización de patentes de terceros. / No third-party patent clearance is claimed.

**Externos / External.** OBS Studio y el receptor win-spout son opcionales, se instalan por separado y no se incluyen. Se requiere un sistema Windows x64 con D3D11 y el controlador USB/RNDIS adecuado para la entrada física. / Optional OBS and win-spout are not bundled. Standard Link requires a suitable USB/RNDIS setup. No DJI firmware, recordings, personal profiles, capture files, SDK tools or consent receipts are part of the package.

## Dependencias de Clean 7 / Clean 7 prerequisites

El ZIP es dependiente del sistema. Use Windows x64 con [Microsoft .NET Desktop Runtime 10 x64](https://dotnet.microsoft.com/download/dotnet/10.0) y [Microsoft Visual C++ v14 Redistributable x64](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist) compatibles y actualizados. Referencia Desktop 10.0.16 y VC++ 14.52.37029. Instalar por separado desde Microsoft si procede, con consentimiento. / This build depends on installed Windows runtimes. Use a compatible serviced .NET Desktop 10 x64 and a v14 x64 redistributable at least as recent as the compiler. Microsoft supplies these separately.

- El lanzador apphost usa la instalación del sistema. No se incluyen los redistribuibles ni las bibliotecas de private-dotnet. Se conserva el aviso MIT de [.NET](https://github.com/dotnet/runtime/blob/v10.0.16/LICENSE.TXT) y los créditos. / The launcher uses installed .NET. No Desktop runtime bundle or VC++ installer is supplied.
- Puente y auxiliares propios GPL-3.0-or-later. [Spout 2.007.018](https://github.com/leadedge/Spout2/tree/6b68a5b4fdeca6130b851e5f9366467a844860e5) de Lynn Jarvis, con créditos a Malcolm Bechard y licencia BSD-2-Clause. El 27/12/2026 se eliminaron las conversiones CPU de recepción y el selector de receptor. Se excluyen SpoutCopy.h y los tres archivos SpoutCopy.cpp, SpoutUtils.cpp y SpoutSharedMemory.cpp. Los nuevos auxiliares locales conservan el protocolo estándar de emisión. Algunos avisos históricos cubren también archivos excluidos. / Modified sender subset. The source kit includes the retained BSD headers, sender and new GPL support implementations. Historical notices may also cover omitted components.
- FFmpeg y el puente se generan con CRT dinámico. Se conserva el cambio CBS. El 27/12/2026 se añadieron seis directivas de ruta relativa para diagnósticos de compilación, sin desactivar aserciones. Véanse ffmpeg-config y scripts/release/reduced/multimedia.py en el ZIP fuente. / Both native components use dynamic CRT. FFmpeg has a CBS patch and six relative diagnostic filename directives. The script reapplies all changes to the exact upstream archive.
- Dependencias opcionales de OBS separadas. La selección de GPU y la recepción efectiva requieren comprobación independiente. / Select the same GPU and verify actual OBS reception independently. Other local software can see shared textures.
