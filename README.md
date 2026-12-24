# PlayTV

**Reproductor de vídeo ligero para Windows que envía lo que ves a la tele por tu red local.**

![Ventana de PlayTV](docs/captura.png)

Abre un vídeo, pulsa **Enviar a TV** y se reproduce en el televisor. Sin cables, sin
cuentas y sin aplicaciones que instalar en la tele.

## Qué hace

- **Reproduce casi cualquier formato** gracias al motor mpv.
- **Envía el vídeo a la tele** por DLNA. Si la tele no admite el formato (audio DTS o
  TrueHD, por ejemplo), lo convierte sobre la marcha.
- **Duplica la pantalla del PC** en el televisor, con o sin sonido.
- **Avanza fotograma a fotograma** para revisar un montaje o ver algo a cámara lenta.
- **Se integra en Windows** con la opción «Reproducir con PlayTV» del clic derecho.

## Descargar

Descarga `PlayTV-Instalador.exe` desde la sección [Releases](../../releases/latest) y pulsa
**Instalar**. Se instala solo para tu usuario, sin permisos de administrador.

El instalador no está firmado: Windows puede mostrar «Windows protegió su PC».

## Requisitos

- Windows 10 u 11 de 64 bits.
- Un televisor compatible con DLNA en la misma red que el PC. Probado con una Samsung
  QLED Q60 de 49" (2019) conectada por cable.

## Atajos

| Tecla | Acción |
|---|---|
| Espacio o clic en el vídeo | Reproducir / pausa |
| Flechas izquierda / derecha | Fotograma anterior / siguiente |
| Ctrl + flechas | Saltar 5 segundos |
| Flechas arriba / abajo | Volumen |
| F o doble clic | Pantalla completa |
| J / A | Cambiar subtítulos / audio |
| Re Pág / Av Pág | Archivo anterior / siguiente de la carpeta |

## Limitaciones

- Al duplicar la pantalla hay unos segundos de retraso: no sirve para juegos.
- Las plataformas con protección (Netflix y similares) suelen verse en negro.
- **Duplicar CON sonido** dejó en un equipo el audio de Windows sin funcionar hasta
  reiniciar. Guarda tu trabajo antes de usarlo.
- Los MP4 de más de 15 Mbps se envían como flujo continuo, sin recodificar, para evitar
  cortes: para saltar, usa la barra del PC.

## Compilar

No hace falta instalar ningún entorno: usa el compilador de .NET Framework 4.8 que trae
Windows.

```powershell
.\obtener-motor.ps1     # descarga mpv y FFmpeg y comprueba su huella SHA-256
.\compilar.ps1          # crea PlayTV.exe
.\crear-instalador.ps1  # crea ..\PlayTV-Instalador.exe
```

| Archivo | Contenido |
|---|---|
| `src\PlayerForm.cs` | Interfaz |
| `src\Mpv.cs` | Control del motor de reproducción |
| `src\Dlna.cs` | Búsqueda y control del televisor |
| `src\Cast.cs` | Servidor local y conversión |
| `src\Audio.cs` | Captura del sonido del PC |
| `instalador\Setup.cs` | Instalador |

## Componentes de terceros

[mpv](https://mpv.io) y [FFmpeg](https://ffmpeg.org) son software libre con licencia GPL.
Detalles en [LICENCIAS.txt](LICENCIAS.txt).

## Autor

Desarrollado por [@davidcormavideo](https://www.instagram.com/davidcormavideo/).
