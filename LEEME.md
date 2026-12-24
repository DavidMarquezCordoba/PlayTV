# PlayTV

Reproductor ligero para Windows con envío a la tele por la red local (DLNA).

## Usar

Abre `PlayTV.exe`. Arrastra un vídeo a la ventana o pulsa **O**.

**Enviar a TV** ofrece dos cosas:

- **Enviar este vídeo**: la tele reproduce el archivo. Mejor calidad. Si la tele no
  admite el formato (por ejemplo, audio DTS o TrueHD), se convierte sobre la marcha.
  Los MP4 de mucho caudal (más de 15 Mbps) se envían como flujo continuo, sin
  recodificar, para evitar cortes: para saltar usa la barra del PC.
- **Duplicar CON sonido**: opción aparte. En un equipo dejó el audio de Windows sin
  funcionar hasta reiniciar; guarda tu trabajo antes de usarla.
- **Duplicar mi pantalla**: la tele muestra lo que se ve en el PC (sin sonido), con unos
  segundos de retraso. No sirve para juegos, y las plataformas con protección
  (Netflix y similares) suelen verse en negro.

La primera vez, acepta lo que pregunten la tele, el cortafuegos de Windows o el
antivirus: permitir PlayTV en la red privada y la captura de sonido.

## Instalar y desinstalar

`PlayTV-Instalador.exe` lo instala solo para tu usuario, sin permisos de administrador.

**Actualizar:** cierra PlayTV y ejecuta el instalador nuevo encima. No hace falta
desinstalar antes.

**Clic derecho:** en Windows 11, "Reproducir con PlayTV" está en "Mostrar más
opciones" (o con Mayús + clic derecho). En el primer menú, usa "Abrir con".

**Desinstalar:**
1. Abre `quitar-menu.reg` (en la carpeta de instalación) para quitar las entradas del clic derecho.
2. Borra la carpeta `%LOCALAPPDATA%\Programs\PlayTV`.
3. Borra los accesos directos "PlayTV" del escritorio y del menú Inicio.

## Atajos

| Tecla | Acción |
|---|---|
| Espacio o clic en el vídeo | Reproducir / pausa |
| Flechas izquierda / derecha | Fotograma anterior / siguiente (mantener pulsada: cámara lenta) |
| Ctrl + flechas | Saltar 5 s |
| Flechas arriba / abajo | Volumen |
| F o doble clic | Pantalla completa |
| J / A | Cambiar subtítulos / audio |
| Re Pág / Av Pág | Archivo anterior / siguiente de la carpeta |

## Si algo falla

- **No encuentra la tele**: comprueba que está encendida y en la misma red que el PC,
  o usa "Escribir la IP de la tele".
- **La tele dice que no puede reproducir**: revisa que el cortafuegos o el antivirus
  no bloqueen las conexiones entrantes a `PlayTV.exe`.

## Archivos

- `PlayTV.exe`: la aplicación.
- `bin\mpv.exe`: motor de reproducción. `bin\ffmpeg.exe`: conversión y pantalla.
  Si mueves la aplicación, mueve la carpeta entera.
- `obtener-motor.ps1`: vuelve a descargar lo de `bin`.
- `compilar.ps1`: vuelve a crear `PlayTV.exe` desde `src` (no hay que instalar nada).
