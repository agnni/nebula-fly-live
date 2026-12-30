<div align="center">

<img src="assets/branding/generated/NebulaFly-Green.png" alt="Nebula Fly" width="96">

# Nebula Fly LIVE

**Your flight. Your signal. Your freedom.**

Producción audiovisual FPV · FPV video production

![V1 RC](https://img.shields.io/badge/V1-Release%20candidate-179B47?style=flat-square)
![Windows](https://img.shields.io/badge/Windows%2011-x64-142638?style=flat-square)
![GPL](https://img.shields.io/badge/License-GPL--3.0--or--later-179B47?style=flat-square)
![Status](https://img.shields.io/badge/Release-Pre--release-179B47?style=flat-square)

**V1 · Clean 7 · Notice 1**

**[Versión preliminar pública · Public pre-release](https://github.com/agnni/nebula-fly-live/releases/tag/v1.0.0-rc.v1.clean.7-notice.1)**

[Versiones / Releases](https://github.com/agnni/nebula-fly-live/releases) · [Español](#español) · [English](#english) · [Manual / Quick start](QUICKSTART.md)

</div>

---

<p align="center">
  <img src="docs/media/standby-hdmi.webp" alt="Nebula Fly LIVE durante una prueba de standby: Fuente sin recepción, Programa y monitor HDMI con barras de color" width="100%">
</p>

*Captura real del banco de pruebas: standby HDMI con barras de color sin cámara conectada.*

*Actual reference-rig screenshot: HDMI standby with color bars while no camera feed is available.*

## Español

Nebula Fly LIVE es una aplicación independiente y de código abierto para integrar el vídeo de drones FPV en flujos de producción audiovisual en directo. Está diseñada para separar la imagen que supervisa el operador de la señal que recibe producción, dando al operador control sobre cuándo enviar la cámara al aire.

### Funciones de la V1

| Función | Qué permite |
|---|---|
| **Fuente y Programa** | Supervisar la cámara y autorizar el vídeo de producción por separado. |
| **Standby HDMI** | Preparar negro o barras de color antes de conectar la cámara y mantener una salida de respaldo. |
| **Protección de Programa** | Confirmar la cámara y reanudar manualmente; seleccionar condiciones de continuidad. |
| **Standard Link** | Recibir Share LiveView mediante USB/RNDIS en equipos DJI compatibles. |
| **Encuadre adaptable** | Usar formato nativo, 4:3, 16:9 o 9:16 con Fit o Crop según el modo. |
| **Video Link** | Enviar Programa a OBS mediante Spout2 en un lienzo de 1920 × 1080. |
| **Grabación local** | Guardar Programa en MP4 sin audio. |

### Flujo de producción

```mermaid
flowchart LR
    A["Goggles / USB"] --> B["Fuente"]
    B --> C{"Autorizar cámara"}
    C -->|Video| D["Programa"]
    E["Negro o barras"] --> D
    D --> F["HDMI"]
    D --> G["Video Link / OBS"]
    D --> H["REC MP4"]
```

La protección de Programa permite supervisar Fuente sin enviar inmediatamente una cámara recuperada a producción. La pérdida de señal activa el respaldo elegido. Para recuperación compatible sin acceso independiente verificado, comprueba la imagen, confirma la cámara y reanuda manualmente. Consulta el [manual](QUICKSTART.md) para conocer las condiciones de continuidad.

### Descargas

> Descargas de la versión preliminar. Extrae el ZIP completo antes de ejecutar el instalador.

[![Installer](https://img.shields.io/badge/Installer-LLVM%201.0.309-179B47?style=flat-square)](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-Setup-notice1-LLVM-1.0.309.zip) [![Portable](https://img.shields.io/badge/Portable-Windows%20x64-142638?style=flat-square)](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-win-x64.zip) [![Studio](https://img.shields.io/badge/Studio-Source-142638?style=flat-square)](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-source.zip) [![Setup](https://img.shields.io/badge/Setup-Source-142638?style=flat-square)](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/Nebula-Fly-LIVE-Setup-1.0.309-LLVM-Source.zip) [![SHA256SUMS](https://img.shields.io/badge/SHA256SUMS-Verificar-142638?style=flat-square)](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/SHA256SUMS)

| Paquete | Formato | Bytes |
|---|---|---:|
| [Installer LLVM 1.0.309 · Windows x64](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-Setup-notice1-LLVM-1.0.309.zip) | ZIP | 4 040 174 |
| [Portable · Windows x64](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-win-x64.zip) | ZIP | 3 190 771 |
| [Código fuente de Studio](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-source.zip) | ZIP | 17 873 878 |
| [Fuentes completas de Setup](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/Nebula-Fly-LIVE-Setup-1.0.309-LLVM-Source.zip) | ZIP | 213 135 046 |
| [SHA256SUMS](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/SHA256SUMS) | TXT | 716 |

[Ver versiones](https://github.com/agnni/nebula-fly-live/releases) · [Notas de versión](RELEASE-NOTES.md)

El lanzador **Setup LLVM 1.0.309** instala Studio Clean 7 / Notice 1 sin cambios. Windows muestra **1.0.308** en Aplicaciones porque se conserva el mismo MSI.

El 30 de diciembre de 2026 se comprobó en un equipo con requisitos presentes la detección, la interfaz Midnight, la instalación, el acceso de escritorio, el registro en Windows, la apertura de Studio y la desinstalación. Quedan pendientes la descarga real de requisitos ausentes y las pruebas en otro equipo.

**Patentes multimedia.** Al 30/12/2026, la consulta a Via LA sigue sin respuesta. No se ha confirmado cobertura ni exención para H.264 y MPEG-4 Parte 2 por territorio. La distribución gratuita no acredita una exención.

### Requisitos y compatibilidad

- Windows 11 x64 con soporte vigente y GPU compatible con D3D11.
- Studio requiere .NET Desktop Runtime 10 x64 y VC++ v14 x64 desde 14.52.37025. Setup se inicia sin ellos y pide permiso antes de descargarlos o instalarlos.
- Standard Link: antecedentes de pruebas con DJI Goggles 3 y O4 Pro mediante USB/RNDIS. O4 Lite tiene antecedentes de recepción inicial en una edición anterior.
- La validación independiente de portabilidad, instalación y desinstalación de Clean 7 sigue pendiente y sin ejecutar; no se certifican todas las combinaciones de firmware, GPU o adaptador.
- Reiniciar manualmente Share LiveView con todo conectado puede impedir recuperar vídeo.

[Requisitos detallados](DEPENDENCIES.md) · [Límites de compatibilidad](PORTABILITY.md)

### Primeros pasos

Setup y Studio carecen de firma digital del editor. Mantén activas las protecciones de Windows.

1. Elige Installer o Portable. Descarga también SHA256SUMS y comprueba la procedencia y la huella del ZIP.
2. Extrae el ZIP completo. Para instalar, abre el EXE de Setup y conserva sus licencias. Para usar Portable, abre `NebulaRelay.Studio.exe` sin mover los archivos. [Guía rápida](QUICKSTART.md).
3. En FLY → Standard Link, comienza con Programa protegido. Para standby utiliza la salida HDMI; para vídeo de cámara comprueba Fuente y confirma antes de reanudar.
4. Consulta el [manual breve](QUICKSTART.md) antes de habilitar una salida. En las pruebas de banco utiliza el equipo desarmado, sin hélices y bajo supervisión.

### Desarrollo futuro

La V1 prioriza la estabilidad de Standard Link y el control de Programa. Líneas futuras de investigación: Direct Link, rendimiento del motor de vídeo, diagnósticos para producción y nuevas herramientas visuales. No son funciones disponibles en esta V1 ni compromisos de fecha.

---

## English

Nebula Fly LIVE is an independent, open-source application for integrating FPV drone video into live audiovisual production workflows. It separates the operator's camera preview from the feed delivered to production, allowing the operator to control when the camera goes on air.

### V1 features

| Feature | What it does |
|---|---|
| **Source and Program** | Monitor the camera and authorize the production feed separately. |
| **HDMI standby** | Prepare black or color bars before connecting a camera and retain a fallback output. |
| **Program protection** | Confirm the camera and resume manually; choose continuity conditions. |
| **Standard Link** | Receive Share LiveView over USB/RNDIS on compatible DJI equipment. |
| **Adaptive framing** | Use native, 4:3, 16:9 or 9:16 framing with Fit or Crop as appropriate. |
| **Video Link** | Send Program to OBS via Spout2 at a fixed 1920 × 1080 canvas size. |
| **Local recording** | Record Program to MP4 without audio. |

Program protection lets you check Source without immediately sending a recovered camera to production. Signal loss activates the selected fallback. For compatible recovery without verified independent access, check the picture, confirm the camera and resume manually. See the [quick guide](QUICKSTART.md) for continuity conditions.

### Downloads

> Pre-release downloads. Extract the entire ZIP before running the installer.

[![Installer](https://img.shields.io/badge/Installer-LLVM%201.0.309-179B47?style=flat-square)](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-Setup-notice1-LLVM-1.0.309.zip) [![Portable](https://img.shields.io/badge/Portable-Windows%20x64-142638?style=flat-square)](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-win-x64.zip) [![Studio](https://img.shields.io/badge/Studio-Source-142638?style=flat-square)](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-source.zip) [![Setup](https://img.shields.io/badge/Setup-Source-142638?style=flat-square)](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/Nebula-Fly-LIVE-Setup-1.0.309-LLVM-Source.zip) [![SHA256SUMS](https://img.shields.io/badge/SHA256SUMS-Verify-142638?style=flat-square)](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/SHA256SUMS)

| Package | Format | Bytes |
|---|---|---:|
| [Installer LLVM 1.0.309 · Windows x64](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-Setup-notice1-LLVM-1.0.309.zip) | ZIP | 4 040 174 |
| [Portable · Windows x64](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-win-x64.zip) | ZIP | 3 190 771 |
| [Studio source](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-source.zip) | ZIP | 17 873 878 |
| [Full Setup source](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/Nebula-Fly-LIVE-Setup-1.0.309-LLVM-Source.zip) | ZIP | 213 135 046 |
| [SHA256SUMS](https://github.com/agnni/nebula-fly-live/releases/download/v1.0.0-rc.v1.clean.7-notice.1/SHA256SUMS) | TXT | 716 |

[View releases](https://github.com/agnni/nebula-fly-live/releases) · [Release notes](RELEASE-NOTES.md)

**Setup LLVM 1.0.309** installs the unchanged Studio Clean 7 / Notice 1. Windows Apps shows **1.0.308** because the MSI is unchanged.

On 30 December 2026, local testing with prerequisites present confirmed detection, Midnight UI, installation, desktop shortcut, Windows registration, Studio startup and removal. Downloading missing prerequisites and testing on a second PC remain unverified.

**Multimedia patents.** As of 30 December 2026, our inquiry to Via LA remains unanswered. Territorial patent coverage or exemptions for H.264 and MPEG-4 Part 2 have not been confirmed. Free distribution does not establish an exemption.

### Requirements and compatibility

- A supported Windows 11 x64 release and D3D11-compatible graphics.
- Studio requires .NET Desktop Runtime 10 x64 and VC++ v14 x64 14.52.37025 or newer. Setup starts independently and asks permission before downloading or installing them.
- Standard Link: earlier testing with DJI Goggles 3 and O4 Pro via USB/RNDIS. O4 Lite had initial reception on an earlier build.
- Independent Clean 7 portability, installation and removal testing remains pending and unperformed; not all firmware, GPU or adapter combinations are qualified.
- Manually restarting Share LiveView while everything remains connected can prevent video recovery.

[Detailed requirements](DEPENDENCIES.md) · [Compatibility limits](PORTABILITY.md)

### Getting started

Setup and Studio have no publisher signature. Keep Windows protections enabled.

1. Choose Installer or Portable. Download SHA256SUMS too and check the ZIP origin and hash.
2. Extract the whole ZIP. To install, open the Setup EXE and retain its licenses. For Portable, run `NebulaRelay.Studio.exe` with its files in place. [Quick start](QUICKSTART.md).
3. In FLY → Standard Link, start with Program protected. For standby, use the HDMI output; for camera video, check Source and confirm before resuming.
4. Read the [quick guide](QUICKSTART.md) before enabling an output. Use a supervised, disarmed bench with propellers removed.

### Future development

V1 prioritizes Standard Link stability and Program control. Future research includes Direct Link, video engine performance, broadcast diagnostics and new visual tools. These are not available V1 features or promised release dates.

---

## Verificación y documentación / Verification & documentation

**Clean 7 · Notice 1**

ES · Notice 1 actualiza los créditos de FFmpeg en Acerca de. Verifica cada descarga con el SHA256SUMS de esta versión.

EN · Notice 1 updates the FFmpeg credits in About. Check each download against this release’s SHA256SUMS.

El candidato de distribución se conserva en su [commit de referencia](https://github.com/agnni/nebula-fly-live/tree/8a8382f3c88c0fafffd7ef7e1619df748c9e5660). Esta presentación se versiona por separado del paquete.

The distribution candidate is preserved at its [reference commit](https://github.com/agnni/nebula-fly-live/tree/8a8382f3c88c0fafffd7ef7e1619df748c9e5660). This presentation is versioned separately from the package.

### SHA-256 · PowerShell

Verifica los archivos descargados desde su carpeta. Detente si falta la huella o no coincide. / Verify downloaded files in their folder. Stop if a hash is missing or does not match.

```powershell
$files = Get-Content -LiteralPath .\SHA256SUMS
foreach ($name in 'Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-Setup-notice1-LLVM-1.0.309.zip','Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-source.zip','Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-win-x64.zip','Nebula-Fly-LIVE-Setup-1.0.309-LLVM-Source.zip','PORTABILITY.md','QUICKSTART.md','RELEASE-NOTES.md') {
    if (Test-Path -LiteralPath $name -PathType Leaf) {
        $digest = (Get-FileHash -LiteralPath $name -Algorithm SHA256).Hash
        if ($files -notcontains "$digest  $name") { throw "SHA-256 mismatch: $name" }
        Write-Output "SHA-256 OK  $name"
    }
}
```

La huella verifica integridad respecto de la lista. Comprueba también el origen de la lista. / Checksums verify integrity relative to the list. Verify the origin of the list too.

### Código fuente / Source

El ZIP Source de Setup incluye código, licencias, fuentes de dependencias, las instrucciones BUILD.md y el ZIP de fuentes de Studio. Para reconstruir el lanzador exacto, usa el EXE del Installer como entrada de datos para extraer su MSI sin ejecutarlo.

El ZIP `Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-source.zip` acompaña al Portable de la misma versión sin coste adicional. Incluye las fuentes correspondientes, FFmpeg, avisos, cambios y [recetas de reconstrucción y reenlace](BUILD.md). La distribución oficial es gratuita, sin suscripciones obligatorias. Se permiten usos personales, educativos y profesionales.

Setup Source includes code, licenses, upstream sources, BUILD.md and the Studio source ZIP. For an exact rebuild, supply the Installer EXE as data to extract its MSI without running it.

The matching Source ZIP accompanies Portable at no extra charge. It includes the corresponding code, FFmpeg, notices, changes and [rebuild and relinking instructions](BUILD.md). Official builds are free with no mandatory subscription. Personal, educational and professional use is welcome.

| Documentación / Documentation | |
|---|---|
| Inicio rápido / Quick start | [QUICKSTART.md](QUICKSTART.md) |
| Notas de versión / Release notes | [RELEASE-NOTES.md](RELEASE-NOTES.md) |
| Compilación / Build | [BUILD.md](BUILD.md) |
| Dependencias / Dependencies | [DEPENDENCIES.md](DEPENDENCIES.md) |
| Compatibilidad / Compatibility | [PORTABILITY.md](PORTABILITY.md) |
| Contribuir / Contributing | [CONTRIBUTING.md](CONTRIBUTING.md) |
| Seguridad / Security | [SECURITY.md](SECURITY.md) |
| Avisos de terceros / Third-party notices | [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) |

---

## Licencia y créditos / License & credits

© 2026 Geovanni Lima · [GPL-3.0-or-later](LICENSE) · [Autores / Authors](AUTHORS.md) · [Marca / Trademarks](TRADEMARKS.md)

Nebula Fly LIVE es un proyecto independiente; no está afiliado ni respaldado por DJI. / Nebula Fly LIVE is an independent project; it is not affiliated with or endorsed by DJI.

## FFmpeg · Copyright (c) 2000-2026 the FFmpeg developers

ES · Nebula Fly LIVE utiliza FFmpeg bajo GNU LGPL v3 o posterior. En la raíz de Portable y de Source se encuentran GNU GPL v3 (LICENSE) y GNU LGPL v3 (notices/FFmpeg-COPYING.LGPLv3). Consulta DEPENDENCIES.md y la receta de reenlace en BUILD.md de Source.

EN · Nebula Fly LIVE uses FFmpeg under GNU LGPL v3 or later. Both Portable and Source include GNU GPL v3 (LICENSE) and GNU LGPL v3 (notices/FFmpeg-COPYING.LGPLv3). See DEPENDENCIES.md and the relinking instructions in BUILD.md in Source.

<div align="center">

**Nebula Fly · LIVE**

[Geovanni Lima](https://geovannilima.com/) · [Repositorio / Repository](https://github.com/agnni/nebula-fly-live)

</div>
