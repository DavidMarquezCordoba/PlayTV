# Descarga el motor de video (mpv, oficial) y el conversor (FFmpeg, de gyan.dev)
# desde sus publicaciones en GitHub, comprueba su huella SHA-256 y los deja en .\bin
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$bin = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null

$packages = @(
    @{ Repo = 'mpv-player/mpv'; Tag = 'v0.42.0'; File = 'mpv-v0.42.0-x86_64-pc-windows-msvc.zip'; Keep = @('mpv.exe', '*.dll') },
    @{ Repo = 'GyanD/codexffmpeg'; Tag = '9.1'; File = 'ffmpeg-9.1-essentials_build.7z'; Keep = @('ffmpeg.exe') }
)

foreach ($p in $packages) {
    $work = Join-Path ([IO.Path]::GetTempPath()) ('playtv-' + [Guid]::NewGuid().ToString('N'))
    $out = Join-Path $work 'contenido'
    New-Item -ItemType Directory -Force $out | Out-Null
    try {
        $release = Invoke-RestMethod "https://api.github.com/repos/$($p.Repo)/releases/tags/$($p.Tag)" -Headers @{ 'User-Agent' = 'generic-client' }
        $asset = $release.assets | Where-Object name -eq $p.File
        if (-not $asset) { throw "No existe $($p.File) en $($p.Repo)" }

        $archive = Join-Path $work $p.File
        "Descargando $($p.File) ({0:N0} MB)..." -f ($asset.size / 1MB)
        Invoke-WebRequest $asset.browser_download_url -OutFile $archive -UseBasicParsing

        if ($asset.digest -notmatch '^sha256:') { throw "GitHub no publica la huella de $($p.File)" }
        $hash = (Get-FileHash $archive -Algorithm SHA256).Hash
        if ($hash -ne $asset.digest.Substring(7)) { throw "La huella de $($p.File) no coincide" }
        "  huella SHA-256 correcta"

        & "$env:WINDIR\System32\tar.exe" -xf $archive -C $out
        if ($LASTEXITCODE -ne 0) { throw "No se pudo descomprimir $($p.File)" }
        Get-ChildItem $out -Recurse -File -Include $p.Keep | Copy-Item -Destination $bin -Force
    }
    finally { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }
}

"Listo:"
Get-ChildItem $bin | ForEach-Object { "  {0}  ({1:N0} MB)" -f $_.Name, ($_.Length / 1MB) }
