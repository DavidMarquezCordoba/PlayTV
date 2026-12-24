# Crea ..\PlayTV-Instalador.exe con todo dentro (no necesita Inno Setup ni similares).
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$setup = Join-Path (Split-Path $root) 'PlayTV-Instalador.exe'

& "$root\compilar.ps1"
foreach ($file in 'bin\mpv.exe', 'bin\ffmpeg.exe') {
    if (-not (Test-Path (Join-Path $root $file))) { throw "Falta $file. Ejecuta antes obtener-motor.ps1" }
}

$work = Join-Path ([IO.Path]::GetTempPath()) ('playtv-setup-' + [Guid]::NewGuid().ToString('N'))
$stage = Join-Path $work 'archivos'
New-Item -ItemType Directory -Force (Join-Path $stage 'bin') | Out-Null
try {
    $common = @('/nologo', '/target:winexe', '/optimize+', '/codepage:65001',
        "/win32manifest:$root\src\app.manifest", "/win32icon:$root\src\PlayTV.ico", '/r:System.dll', '/r:System.Core.dll',
        '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:Microsoft.CSharp.dll',
        '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll')

    Copy-Item "$root\PlayTV.exe", "$root\LEEME.md" $stage
    Copy-Item "$root\bin\*" (Join-Path $stage 'bin')
    # Librerías de Visual C++ junto a mpv.exe, para PCs que no las tengan instaladas.
    $runtime = 'msvcp140.dll', 'vcruntime140.dll', 'vcruntime140_1.dll'
    foreach ($dll in $runtime) { Copy-Item (Join-Path $env:WINDIR "System32\$dll") (Join-Path $stage 'bin') }
    Copy-Item "$root\LICENCIAS.txt" $stage

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = Join-Path $work 'payload.zip'
    # El antivirus puede retener unos segundos los .exe recien creados mientras los analiza.
    for ($try = 1; ; $try++) {
        try { [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, 'Optimal', $false); break }
        catch {
            if ($try -ge 6) { throw }
            Remove-Item $zip -ErrorAction SilentlyContinue
            Start-Sleep -Seconds 5
        }
    }

    # Comprueba que no falte nada antes de empaquetar.
    $check = [IO.Compression.ZipFile]::OpenRead($zip)
    $names = $check.Entries | ForEach-Object { $_.FullName.Replace('\', '/') }
    $check.Dispose()
    foreach ($need in @('PlayTV.exe', 'bin/mpv.exe', 'bin/ffmpeg.exe', 'LICENCIAS.txt') + ($runtime | ForEach-Object { "bin/$_" })) {
        if ($names -notcontains $need) { throw "Falta $need en el paquete (revisa el antivirus)." }
    }

    & $csc @common "/out:$setup" "/resource:$zip,payload.zip" "$root\instalador\Setup.cs"
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo compilar el instalador.' }
}
finally { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }

"Instalador: $setup ({0:N0} MB)" -f ((Get-Item $setup).Length / 1MB)
