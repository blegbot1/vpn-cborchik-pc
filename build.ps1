# сборка vpn-cborchik (Windows). запуск: powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { throw "csc.exe не найден: $csc" }

$dist = Join-Path $root "dist"
New-Item -ItemType Directory -Force -Path $dist | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $dist "engine") | Out-Null

$src = Get-ChildItem (Join-Path $root "src") -Filter *.cs | ForEach-Object { $_.FullName }

$cscArgs = @(
    "/nologo", "/target:winexe", "/platform:x64", "/optimize+",
    "/win32icon:$root\app.ico",
    "/out:$dist\vpn-cborchik.exe",
    "/resource:$root\default_warp.conf,default_warp.conf",
    "/r:System.dll", "/r:System.Core.dll", "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll", "/r:System.Web.Extensions.dll", "/r:System.Numerics.dll",
    "/r:System.IO.Compression.dll", "/r:System.IO.Compression.FileSystem.dll"
) + $src

& $csc $cscArgs
if ($LASTEXITCODE -ne 0) { throw "сборка упала: $LASTEXITCODE" }

try { Copy-Item (Join-Path $root "engine\*") -Destination (Join-Path $dist "engine") -Force -ErrorAction Stop }
catch { Write-Host "engine занят запущенной службой, копирование пропущено" }

# флаги стран для WARP-сетки и списка серверов
New-Item -ItemType Directory -Force -Path (Join-Path $dist "flags") | Out-Null
Copy-Item (Join-Path $root "flags\*.png") -Destination (Join-Path $dist "flags") -Force

Write-Host "готово: $dist\vpn-cborchik.exe"
