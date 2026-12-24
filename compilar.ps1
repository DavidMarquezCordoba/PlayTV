# Compila PlayTV.exe con el compilador de C# que ya trae Windows (no instala nada).
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = Get-ChildItem (Join-Path $root 'src\*.cs') | ForEach-Object FullName

& $csc /nologo /target:winexe /optimize+ /codepage:65001 `
    /out:"$root\PlayTV.exe" /win32manifest:"$root\src\app.manifest" /win32icon:"$root\src\PlayTV.ico" `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    /r:System.Xml.dll /r:System.Web.Extensions.dll $sources

if ($LASTEXITCODE -ne 0) { throw 'La compilacion fallo.' }
"Creado: $root\PlayTV.exe ({0:N0} KB)" -f ((Get-Item "$root\PlayTV.exe").Length / 1KB)
