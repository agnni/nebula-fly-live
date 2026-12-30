# Nebula Fly LIVE V1 · Clean 7

**Clean 7 · Notice 1**
ES · Notice 1 actualiza los créditos de FFmpeg en Acerca de. Verifica cada descarga con el SHA256SUMS de esta versión.
EN · Notice 1 updates the FFmpeg credits in About. Check each download against this release’s SHA256SUMS.

Windows x64 · Studio 1.0.0-rc.v1.clean.7 · Setup LLVM 1.0.309 · 30/12/2026

## Español

El lanzador **Setup LLVM 1.0.309** instala Studio Clean 7 / Notice 1 sin cambios. Windows muestra **1.0.308** en Aplicaciones porque se conserva el mismo MSI. Extrae el ZIP Installer completo y conserva los avisos junto al EXE. Setup y Studio carecen de firma digital del editor.

El 30 de diciembre de 2026 se comprobó en un equipo con requisitos presentes la detección, la interfaz Midnight, la instalación, el acceso de escritorio, el registro en Windows, la apertura de Studio y la desinstalación. Quedan pendientes la descarga real de requisitos ausentes y las pruebas en otro equipo.

**Portable** permite usar Studio sin ejecutar Setup. El ZIP `-win-x64.zip` incluye Studio y su runtime multimedia. Extrae todos los archivos. Requiere .NET Desktop Runtime 10 x64 y VC++ v14 x64 compatible. El ejecutable **no está firmado digitalmente por el editor**. Verifica el origen y SHA256SUMS. El ZIP `-source.zip` de la misma versión contiene las fuentes correspondientes y las instrucciones de compilación.

El ZIP Source de Setup incluye código, licencias, fuentes de dependencias, las instrucciones BUILD.md y el ZIP de fuentes de Studio. Para reconstruir el lanzador exacto, usa el EXE del Installer como entrada de datos para extraer su MSI sin ejecutarlo.

- Fuente y Programa independientes, autorización de cámara, protección con negro o barras y standby HDMI antes de conectar la cámara.
- Encuadre nativo, horizontal y vertical. Video Link para OBS mediante Spout en 1920 × 1080 y grabación MP4 local sin audio.
- La continuidad compatible requiere comprobar la imagen, confirmar la cámara y reanudar manualmente. Reiniciar Share LiveView con todo conectado puede impedir recuperar el vídeo.

La identificación válida del candidato es la indicada arriba y en sus huellas. Acerca de conserva una etiqueta Alpha anterior. FFmpeg incluido usa **LGPL v3 o posterior**. Véase DEPENDENCIES.md. Pendiente y sin ejecutar la validación independiente de Portable, instalación y desinstalación de esta versión.

**Patentes multimedia.** Al 30/12/2026, la consulta a Via LA sigue sin respuesta. No se ha confirmado cobertura ni exención para H.264 y MPEG-4 Parte 2 por territorio. La distribución gratuita no acredita una exención.

## English

**Setup LLVM 1.0.309** installs the unchanged Studio Clean 7 / Notice 1. Windows Apps shows **1.0.308** because the MSI is unchanged. Extract the full Installer ZIP and keep the notices with the EXE. Both Setup and Studio are unsigned.

On 30 December 2026, local testing with prerequisites present confirmed detection, Midnight UI, installation, desktop shortcut, Windows registration, Studio startup and removal. Downloading missing prerequisites and testing on a second PC remain unverified.

**Portable** runs without Setup. Extract the complete `-win-x64.zip`, including Studio and its multimedia runtime. It requires .NET Desktop Runtime 10 x64 and a compatible VC++ v14 x64 runtime. The executable **has no digital publisher signature**. Verify its origin and SHA256SUMS. The matching `-source.zip` contains corresponding source and build instructions.

Setup Source includes code, licenses, upstream sources, BUILD.md and the Studio source ZIP. For an exact rebuild, supply the Installer EXE as data to extract its MSI without running it.

- Separate Source and Program, camera authorization, black or color bar protection, and HDMI standby before connecting a camera.
- Native, landscape and portrait framing. Video Link to OBS using Spout at 1920 × 1080 and local silent MP4 recording.
- Compatible recovery requires checking the image, confirming the camera and resuming manually. Manually restarting Share LiveView with everything connected can prevent recovery.

Use the version and hashes listed for this candidate. About retains an earlier Alpha label. Bundled FFmpeg uses **LGPL v3 or later**. See DEPENDENCIES.md. Independent portability, installation and removal testing of this edition remains pending and unperformed.

**Multimedia patents.** As of 30 December 2026, our inquiry to Via LA remains unanswered. Territorial patent coverage or exemptions for H.264 and MPEG-4 Part 2 have not been confirmed. Free distribution does not establish an exemption.

## FFmpeg · Copyright (c) 2000-2026 the FFmpeg developers

ES · Nebula Fly LIVE utiliza FFmpeg bajo GNU LGPL v3 o posterior. En la raíz de Portable y de Source se encuentran GNU GPL v3 (LICENSE) y GNU LGPL v3 (notices/FFmpeg-COPYING.LGPLv3). Consulta DEPENDENCIES.md y la receta de reenlace en BUILD.md de Source.

EN · Nebula Fly LIVE uses FFmpeg under GNU LGPL v3 or later. Both Portable and Source include GNU GPL v3 (LICENSE) and GNU LGPL v3 (notices/FFmpeg-COPYING.LGPLv3). See DEPENDENCIES.md and the relinking instructions in BUILD.md in Source.
