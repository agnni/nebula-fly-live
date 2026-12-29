# Nebula Fly LIVE

**Clean 7 · Notice 1**  
ES · Esta revisión sólo corrige los créditos de FFmpeg en Acerca de. Conserva el número de versión. Verifica ambos ZIP con el mismo SHA256SUMS y extrae Portable en una carpeta nueva.  
EN · This revision only corrects the FFmpeg credits in About. The version number is unchanged. Verify both ZIPs against the same SHA256SUMS and extract Portable to a new folder.

**V1 · Clean 7 · Windows x64**  
Your flight. Your signal. Your freedom.

[Español](#español) · [English](#english) · [Manual / Quick start](QUICKSTART.md) · [Build](BUILD.md) · [Licencias / Licenses](THIRD_PARTY_NOTICES.md)

## Español

Nebula Fly LIVE recibe vídeo FPV por Standard Link y separa la vista de cámara (Fuente) de la imagen que autorizas para emisión (Programa). Puedes preparar una pantalla HDMI con negro o barras antes de conectar la cámara, encuadrar la imagen, enviarla a OBS con Video Link o grabar MP4 localmente.

### Empezar con Portable

1. En Releases elige **Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-win-x64.zip** y **SHA256SUMS** de la misma versión. El ejecutable no tiene firma digital de editor. Comprueba la procedencia y la huella antes de abrirlo. No desactives las protecciones de Windows.
2. Usa Windows 11 x64 con soporte vigente, D3D11, .NET Desktop Runtime 10 x64 y Visual C++ v14 x64 compatible. Consulta [requisitos](DEPENDENCIES.md). Extrae la carpeta completa y abre `NebulaRelay.Studio.exe`. Portable necesita los prerrequisitos del sistema.
3. En FLY → Standard Link, empieza con Programa protegido. Consulta [la guía](QUICKSTART.md) antes de habilitar una salida.

El titular aceptó el alcance funcional en el banco de referencia. La instalación y la portabilidad de Clean 7 en un segundo equipo siguen pendientes, sin ejecutar. Setup queda fuera de esta descarga. Consulta los [límites de compatibilidad](PORTABILITY.md) y las [notas de versión](RELEASE-NOTES.md).

## English

Nebula Fly LIVE receives FPV video through Standard Link and keeps the camera preview (Source) separate from the output you authorize (Program). Prepare a black or color bar HDMI feed before connecting a camera, frame the picture, send it to OBS through Video Link or record a local MP4.

### Start with Portable

1. Choose **Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-win-x64.zip** and **SHA256SUMS** from the same release. The executable has no publisher signature. Check the download origin and checksum before launch. Keep Windows protections enabled.
2. Use a supported Windows 11 x64 release, D3D11, .NET Desktop Runtime 10 x64 and a compatible Visual C++ v14 x64 runtime. See [requirements](DEPENDENCIES.md). Extract the entire folder and open `NebulaRelay.Studio.exe`. Portable uses installed system prerequisites.
3. Choose FLY → Standard Link and start with Program protected. Read the [quick guide](QUICKSTART.md) before enabling an output.

The owner accepted the functional scope on the reference rig. Independent Clean 7 installation and portability testing remain pending and unperformed. Setup is excluded from this download. Read the [compatibility limits](PORTABILITY.md) and [release notes](RELEASE-NOTES.md).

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

© 2026 Geovanni Lima · [GPL-3.0-or-later](LICENSE) · [Autores / Authors](AUTHORS.md) · [Marca / Trademarks](TRADEMARKS.md) · [Contribuir / Contribute](CONTRIBUTING.md) · [Seguridad / Security](SECURITY.md)

## FFmpeg · Copyright (c) 2000-2026 the FFmpeg developers

ES · Nebula Fly LIVE utiliza FFmpeg bajo GNU LGPL v3 o posterior. En la raíz de Portable y de Source se encuentran GNU GPL v3 (LICENSE) y GNU LGPL v3 (notices/FFmpeg-COPYING.LGPLv3). Consulta DEPENDENCIES.md y la receta de reenlace en BUILD.md de Source.

EN · Nebula Fly LIVE uses FFmpeg under GNU LGPL v3 or later. Both Portable and Source include GNU GPL v3 (LICENSE) and GNU LGPL v3 (notices/FFmpeg-COPYING.LGPLv3). See DEPENDENCIES.md and the relinking instructions in BUILD.md in Source.
