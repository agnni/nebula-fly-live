# Nebula Fly LIVE · V1 Clean 7 · 1.0.0-rc.v1.clean.7

**Clean 7 · Notice 1**
ES · Notice 1 actualiza los créditos de FFmpeg en Acerca de. Verifica cada descarga con el SHA256SUMS de esta versión.
EN · Notice 1 updates the FFmpeg credits in About. Check each download against this release’s SHA256SUMS.

## Manual breve · Español

**Preparación.** Windows 11 x64 con soporte vigente, GPU D3D11, .NET Desktop Runtime 10 x64 y Visual C++ v14 x64 desde 14.52.37025. Ver DEPENDENCIES.md y PORTABILITY.md. Comprueba el archivo con el SHA-256 facilitado por el titular. El ejecutable carece de firma digital de editor. Verifica también el origen de SHA256SUMS.

**Installer · Windows x64**

El lanzador **Setup LLVM 1.0.309** instala Studio Clean 7 / Notice 1 sin cambios. Windows muestra **1.0.308** en Aplicaciones porque se conserva el mismo MSI.

1. Verifica el ZIP con SHA256SUMS. Extrae todo en una carpeta nueva. Conserva los avisos y las licencias junto al EXE.
2. Si ya usabas Studio, respalda tus preferencias y grabaciones. Si Windows ya muestra **Nebula Fly LIVE V1 Clean 7 Notice 1**, no instales una segunda copia.
3. Abre `Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-Setup-notice1-LLVM-1.0.309.exe`. Comprueba los requisitos y revisa cada permiso de descarga o instalación. Setup y Studio no tienen firma digital del editor. Mantén las protecciones de Windows activas.
4. Selecciona una carpeta nueva y los accesos que necesites. Para desinstalar usa **Configuración → Aplicaciones → Aplicaciones instaladas**. Conserva los runtimes compartidos.

El 30 de diciembre de 2026 se comprobó en un equipo con requisitos presentes la detección, la interfaz Midnight, la instalación, el acceso de escritorio, el registro en Windows, la apertura de Studio y la desinstalación. Quedan pendientes la descarga real de requisitos ausentes y las pruebas en otro equipo.

**Portable**. Extrae todo en una carpeta nueva. Inicia NebulaRelay.Studio.exe sin argumentos. Conserva la carpeta runtime y los demás archivos. No mezcles versiones.

**Sin cámara.** Abre FLY → Standard Link. En Ajustes elige ES o EN. Programa comienza protegido. En Salida selecciona una pantalla secundaria privada extendida, activa HDMI y usa Probar barras o Probar negro. Cubre la pantalla al abrir y cerrar la salida para evitar mostrar el escritorio. Windows define su modo de vídeo. Detener Fuente mantiene el respaldo HDMI hasta desactivar la salida.

**Con cámara.** En banco usa equipos desarmados, sin hélices, ventilados y vigilados. Con imagen en Goggles y Share LiveView activo conecta el USB de datos con RNDIS disponible. Pulsa Conectar una vez. Comprueba la identidad de la cámara y la estabilidad de Fuente. Para el arranque usa acceso independiente verificado. En Salida pulsa Confirmar cámara y después Reanudar Programa. Si dudas de la imagen, mantén la protección.

**Continuidad.** La recuperación compatible usa referencias previas y no verifica un acceso independiente. Revisa el origen y la imagen tras cada retorno compatible y vuelve a confirmar y reanudar. Reanudar transmisión automáticamente sólo admite acceso independiente con permiso vigente y puede mostrar otra cámara dentro del enlace autorizado. Proteger Programa (Ctrl + Mayús + F12 en Studio) cancela esa continuidad y detiene REC. Selecciona negro o barras como respaldo. La pérdida de señal activa el respaldo. Reiniciar manualmente Share LiveView con todo conectado puede impedir la recuperación de vídeo.

**Producción.** Encuadre controla Programa y sus salidas. Elige nativo, horizontal o vertical y ajusta Fit, Crop, zoom y posición según el modo. Las guías sólo aparecen en Fuente. En Streaming elige la misma GPU que OBS y activa Video Link si lo necesitas. En OBS añade una captura Spout con el receptor compatible y selecciona el emisor indicado en Studio. Comprueba movimiento en OBS. La publicación local de la textura de 1920 × 1080 puede ser visible para otras aplicaciones. No requiere una segunda pantalla. En Grabación pulsa REC, comprueba el punto rojo y el contador, detén y abre la carpeta para comprobar el MP4 sin audio. El lienzo de REC se fija al iniciar.

**Cierre.** Protege Programa, comprueba el respaldo, termina la conexión y apaga las salidas activas antes de cerrar. Para retirar Portable, cierra Studio, conserva tus datos y retira sólo la carpeta extraída. Para comunicar fallos comparte sólo versión, entorno, pasos y mensaje revisado. Omite vídeos, identificadores y datos privados.

## Quick guide · English

**Requirements.** Use a supported Windows 11 x64 release, D3D11 graphics, .NET Desktop Runtime 10 x64 and Visual C++ v14 x64 version 14.52.37025 or newer. Read DEPENDENCIES.md and PORTABILITY.md. Compare the package SHA-256 with the publisher's checksum. The executable has no publisher signature. Also verify the origin of SHA256SUMS.

**Installer · Windows x64**

**Setup LLVM 1.0.309** installs the unchanged Studio Clean 7 / Notice 1. Windows Apps shows **1.0.308** because the MSI is unchanged.

1. Verify the ZIP against SHA256SUMS. Extract all files to a new folder. Keep the notices and licenses with the EXE.
2. Back up existing preferences and recordings. If Windows already lists **Nebula Fly LIVE V1 Clean 7 Notice 1**, do not install a second copy.
3. Open `Nebula-Fly-LIVE-1.0.0-rc.v1.clean.7-Setup-notice1-LLVM-1.0.309.exe`. Review prerequisites and each request to download or install software. Setup and Studio have no digital publisher signature. Keep Windows protections enabled.
4. Choose a fresh directory and optional shortcuts. To uninstall use **Settings → Apps → Installed apps**. Keep shared runtimes installed.

On 30 December 2026, local testing with prerequisites present confirmed detection, Midnight UI, installation, desktop shortcut, Windows registration, Studio startup and removal. Downloading missing prerequisites and testing on a second PC remain unverified.

**Portable**. Extract all files to a fresh folder. Run NebulaRelay.Studio.exe without arguments. Keep the runtime folder and all accompanying files together. Never mix builds.

**Without a camera.** Open FLY → Standard Link. Choose ES or EN in Settings. Program starts protected. In Output select a private extended secondary display, enable HDMI and try bars and black. Cover the display when opening and closing the output to avoid exposing the desktop. Windows controls the display mode. Stopping Source keeps the HDMI fallback until you disable the output.

**Camera.** Use a supervised, cooled, disarmed bench with propellers removed. With an image on the Goggles and Share LiveView enabled, connect the USB data cable with RNDIS available. Click Connect once. Check camera identity and a stable Source. Wait for verified independent access on initial startup. In Output confirm the camera, then resume Program. Keep protection on if unsure.

**Continuity.** Compatible recovery uses previous references and does not verify independent access. Check the camera and image after each compatible return, confirm and resume again. Automatically resume broadcast requires verified independent access and a valid grant. This can show another camera within the authorized link. Protect Program (Ctrl + Shift + F12 in Studio) cancels continuity and stops REC. Select black or bars for protection and signal loss. Restarting Share LiveView manually while all devices stay connected can prevent video recovery.

**Production.** Framing affects Program and its outputs. Choose native, landscape or portrait and adjust Fit, Crop, zoom and position as available. Guides appear only on Source. In Streaming choose the same GPU as OBS and enable Video Link if needed. Add a Spout capture in OBS with a compatible receiver and select the sender shown by Studio. Check for movement in OBS. Other local applications can see the shared 1920 × 1080 texture. No second display is needed. In Recording start REC, check the red indicator and timer, stop and open the folder to verify the silent MP4. The recording canvas is fixed at start.

**Exit.** Protect Program, check the fallback, stop the connection and turn off active outputs before exiting. Retain user data when removing the app. When reporting issues include only the version, environment, steps and reviewed message. Omit private images, device IDs and personal details.

## FFmpeg · Copyright (c) 2000-2026 the FFmpeg developers

ES · Nebula Fly LIVE utiliza FFmpeg bajo GNU LGPL v3 o posterior. En la raíz de Portable y de Source se encuentran GNU GPL v3 (LICENSE) y GNU LGPL v3 (notices/FFmpeg-COPYING.LGPLv3). Consulta DEPENDENCIES.md y la receta de reenlace en BUILD.md de Source.

EN · Nebula Fly LIVE uses FFmpeg under GNU LGPL v3 or later. Both Portable and Source include GNU GPL v3 (LICENSE) and GNU LGPL v3 (notices/FFmpeg-COPYING.LGPLv3). See DEPENDENCIES.md and the relinking instructions in BUILD.md in Source.
