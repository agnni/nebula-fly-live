<div align="center">

<img src="assets/branding/generated/NebulaFly-Green.png" alt="Nebula Fly" width="96">

# Nebula Fly LIVE

**Your flight. Your signal. Your freedom.**

Producción audiovisual FPV · FPV video production

![V1 RC](https://img.shields.io/badge/V1-Release%20candidate-179B47?style=flat-square)
![Windows](https://img.shields.io/badge/Windows%2011-x64-142638?style=flat-square)
![GPL](https://img.shields.io/badge/License-GPL--3.0--or--later-179B47?style=flat-square)
![Status](https://img.shields.io/badge/Release-Pending-596773?style=flat-square)

**V1 · Clean 7 · Notice 1**

**Lanzamiento público pendiente · Public release pending**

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

> **La distribución pública todavía no está habilitada.** Los paquetes correspondientes a Clean 7 · Notice 1 están preparados para una futura publicación.

| Paquete | Formato | Estado |
|---|---|---|
| **Portable para Windows x64** | ZIP | Pendiente de publicación |
| **Código fuente correspondiente** | ZIP | Pendiente de publicación |
| **Huellas SHA-256** | SHA256SUMS | Pendiente de publicación |
| Instalador Setup | EXE | Excluido de esta entrega |

[Ver versiones](https://github.com/agnni/nebula-fly-live/releases) · [Notas de versión](RELEASE-NOTES.md)

La entrega Portable será gratuita, sin suscripciones obligatorias, con acceso equivalente al código fuente correspondiente. El ejecutable no tiene firma digital de editor. No desactives las protecciones de Windows; verifica la procedencia y las huellas antes de abrirlo.

### Requisitos y compatibilidad

- Windows 11 x64 con soporte vigente y GPU compatible con D3D11.
- .NET Desktop Runtime 10 x64 y Visual C++ v14 x64 compatible.
- Standard Link: antecedentes de pruebas con DJI Goggles 3 y O4 Pro mediante USB/RNDIS. O4 Lite tiene antecedentes de recepción inicial en una edición anterior.
- La validación independiente de portabilidad, instalación y desinstalación de Clean 7 sigue pendiente y sin ejecutar; no se certifican todas las combinaciones de firmware, GPU o adaptador.
- Reiniciar manualmente Share LiveView con todo conectado puede impedir recuperar vídeo.

[Requisitos detallados](DEPENDENCIES.md) · [Límites de compatibilidad](PORTABILITY.md)

### Primeros pasos

Una vez publicada la entrega:

1. Descarga **Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-win-x64.zip** y **SHA256SUMS** de la misma versión. Verifica su origen e integridad.
2. Extrae todo en una carpeta nueva y abre `NebulaRelay.Studio.exe`. Mantén los archivos del runtime juntos.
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

> **Public distribution is not enabled yet.** The matching Clean 7 · Notice 1 packages are prepared for a future release.

| Package | Format | Status |
|---|---|---|
| **Windows x64 Portable** | ZIP | Publication pending |
| **Corresponding source code** | ZIP | Publication pending |
| **SHA-256 checksums** | SHA256SUMS | Publication pending |
| Setup installer | EXE | Excluded from this delivery |

[View releases](https://github.com/agnni/nebula-fly-live/releases) · [Release notes](RELEASE-NOTES.md)

Portable will be free, with no mandatory subscriptions and equivalent access to the corresponding source code. The executable has no digital publisher signature. Keep Windows protections enabled and verify the download origin and checksums before running it.

### Requirements and compatibility

- A supported Windows 11 x64 release and D3D11-compatible graphics.
- .NET Desktop Runtime 10 x64 and a compatible Visual C++ v14 x64 runtime.
- Standard Link: earlier testing with DJI Goggles 3 and O4 Pro via USB/RNDIS. O4 Lite had initial reception on an earlier build.
- Independent Clean 7 portability, installation and removal testing remains pending and unperformed; not all firmware, GPU or adapter combinations are qualified.
- Manually restarting Share LiveView while everything remains connected can prevent video recovery.

[Detailed requirements](DEPENDENCIES.md) · [Compatibility limits](PORTABILITY.md)

### Getting started

Once the delivery is published:

1. Download **Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-win-x64.zip** and **SHA256SUMS** from the same release. Verify the origin and integrity of both.
2. Extract the complete archive to a fresh folder and run `NebulaRelay.Studio.exe`. Keep the runtime files together.
3. In FLY → Standard Link, start with Program protected. For standby, use the HDMI output; for camera video, check Source and confirm before resuming.
4. Read the [quick guide](QUICKSTART.md) before enabling an output. Use a supervised, disarmed bench with propellers removed.

### Future development

V1 prioritizes Standard Link stability and Program control. Future research includes Direct Link, video engine performance, broadcast diagnostics and new visual tools. These are not available V1 features or promised release dates.

---

## Verificación y documentación / Verification & documentation

**Clean 7 · Notice 1**

ES · Esta revisión sólo corrige los créditos de FFmpeg en Acerca de. Conserva el número de versión. Verifica ambos ZIP con el mismo SHA256SUMS y extrae Portable en una carpeta nueva.

EN · This revision only corrects the FFmpeg credits in About. The version number is unchanged. Verify both ZIPs against the same SHA256SUMS and extract Portable to a new folder.

El candidato de distribución se conserva en su [commit de referencia](https://github.com/agnni/nebula-fly-live/tree/8a8382f3c88c0fafffd7ef7e1619df748c9e5660). Esta presentación se versiona por separado del paquete.

The distribution candidate is preserved at its [reference commit](https://github.com/agnni/nebula-fly-live/tree/8a8382f3c88c0fafffd7ef7e1619df748c9e5660). This presentation is versioned separately from the package.

### SHA-256 · PowerShell

Desde la carpeta de descargas, comprueba los dos ZIP que hayas descargado. Si falta una entrada o no coincide, detente. / In the download folder verify the archives you downloaded. Stop on a missing entry or mismatch.

```powershell
$files = Get-Content -LiteralPath .\SHA256SUMS
foreach ($name in 'Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-win-x64.zip','Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-source.zip') {
    if (Test-Path -LiteralPath $name -PathType Leaf) {
        $digest = (Get-FileHash -LiteralPath $name -Algorithm SHA256).Hash
        if ($files -notcontains "$digest  $name") { throw "SHA-256 mismatch: $name" }
        Write-Output "SHA-256 OK  $name"
    }
}
```

La huella verifica integridad respecto de la lista. Comprueba también el origen de la lista. / Checksums verify integrity relative to the list. Verify the origin of the list too.

### Código fuente / Source

El ZIP `Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-source.zip` acompaña al Portable de la misma versión sin coste adicional. Incluye las fuentes correspondientes, FFmpeg, avisos, cambios y [recetas de reconstrucción y reenlace](BUILD.md). La distribución oficial es gratuita, sin suscripciones obligatorias. Se permiten usos personales, educativos y profesionales.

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
