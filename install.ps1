# установка vpn-cborchik в C:\Program Files + ярлык в меню Пуск
# запуск от имени администратора: powershell -ExecutionPolicy Bypass -File install.ps1
$ErrorActionPreference = "Stop"

$root   = Split-Path -Parent $MyInvocation.MyCommand.Path
$dist   = Join-Path $root "dist"
$prog   = "$env:ProgramFiles\vpn-cborchik"
$startMenu = "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\vpn-cborchik"

Write-Host "установка в $prog ..."

# 1. копируем файлы
New-Item -ItemType Directory -Force -Path $prog | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $prog "engine") | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $prog "flags") | Out-Null
Copy-Item (Join-Path $dist "vpn-cborchik.exe") -Destination (Join-Path $prog "vpn-cborchik.exe") -Force
Copy-Item (Join-Path $dist "engine\*") -Destination (Join-Path $prog "engine") -Force -ErrorAction SilentlyContinue
Copy-Item (Join-Path $dist "flags\*") -Destination (Join-Path $prog "flags") -Force -ErrorAction SilentlyContinue

# 2. ярлык в меню Пуск
New-Item -ItemType Directory -Force -Path $startMenu | Out-Null
$wsh = New-Object -ComObject WScript.Shell
$shortcut = $wsh.CreateShortcut(Join-Path $startMenu "vpn-cborchik.lnk")
$shortcut.TargetPath = Join-Path $prog "vpn-cborchik.exe"
$shortcut.WorkingDirectory = $prog
$shortcut.Description = "vpn-cborchik — WARP/WireGuard VPN клиент"
$shortcut.IconLocation = Join-Path $prog "vpn-cborchik.exe"
$shortcut.Save()

# 3. ярлык на рабочем столе
$desktop = [Environment]::GetFolderPath("Desktop")
$sc2 = $wsh.CreateShortcut(Join-Path $desktop "vpn-cborchik.lnk")
$sc2.TargetPath = Join-Path $prog "vpn-cborchik.exe"
$sc2.WorkingDirectory = $prog
$sc2.Description = "vpn-cborchik — WARP/WireGuard VPN клиент"
$sc2.IconLocation = Join-Path $prog "vpn-cborchik.exe"
$sc2.Save()

Write-Host "установка завершена: $prog\vpn-cborchik.exe"
Write-Host "ярлык: $startMenu\vpn-cborchik.lnk"