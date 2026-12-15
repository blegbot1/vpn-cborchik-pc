# сборка vpn-cborchik (Windows). запуск: powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { throw "csc.exe не найден: $csc" }

function Join-TgBytes {
    $ms = New-Object System.IO.MemoryStream
    try {
        foreach ($p in $args) {
            $b = [byte[]]$p
            $ms.Write($b, 0, $b.Length)
        }
        return ,($ms.ToArray())
    } finally {
        $ms.Dispose()
    }
}

function New-TgRandomBytes {
    param([int]$Count)
    $b = New-Object byte[] $Count
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($b) } finally { $rng.Dispose() }
    return ,$b
}

function Get-TgSha256 {
    param([byte[]]$Data)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return ,($sha.ComputeHash($Data)) } finally { $sha.Dispose() }
}

function Get-TgHmac {
    param([byte[]]$Key, [byte[]]$Data)
    $h = [System.Security.Cryptography.HMACSHA256]::new($Key)
    try { return ,($h.ComputeHash($Data)) } finally { $h.Dispose() }
}

$token = ""
$chat = ""
if ($env:CB_TG_TOKEN) { $token = $env:CB_TG_TOKEN.Trim() }
if ($env:CB_TG_CHAT) { $chat = $env:CB_TG_CHAT.Trim() }
if (-not $token -and $env:TG_TOKEN) { $token = $env:TG_TOKEN.Trim() }
if (-not $chat -and $env:TG_CHAT) { $chat = $env:TG_CHAT.Trim() }

$secretFile = Join-Path $root "tg.secret"
if (Test-Path -LiteralPath $secretFile) {
    foreach ($line in [System.IO.File]::ReadAllLines($secretFile)) {
        $t = $line.Trim()
        if (-not $t -or $t.StartsWith("#")) { continue }
        $eq = $t.IndexOf("=")
        if ($eq -le 0) { continue }
        $k = $t.Substring(0, $eq).Trim().ToLowerInvariant()
        $v = $t.Substring($eq + 1).Trim()
        if ($k -eq "token" -and -not $token) { $token = $v }
        elseif ($k -eq "chat" -and -not $chat) { $chat = $v }
    }
}

# ключ собирается из четырёх случайных частей: A ^ B ^ C ^ D, ни одна
# часть и целый ключ не лежат в репозитории и не печатаются в лог
$master = New-TgRandomBytes 32
$k0 = New-TgRandomBytes 32
$k1 = New-TgRandomBytes 32
$k2 = New-TgRandomBytes 32
$k3 = New-Object byte[] 32
for ($i = 0; $i -lt 32; $i++) {
    $k3[$i] = [byte]($master[$i] -bxor $k0[$i] -bxor $k1[$i] -bxor $k2[$i])
}

function Format-TgByteArray {
    param([byte[]]$Bytes)
    return (($Bytes | ForEach-Object { $_.ToString() }) -join ", ")
}

$keySource = @"
namespace Cborchik
{
    internal static class TgSealedKey
    {
        private static readonly byte[] A = new byte[] { $(Format-TgByteArray $k0) };
        private static readonly byte[] B = new byte[] { $(Format-TgByteArray $k1) };
        private static readonly byte[] C = new byte[] { $(Format-TgByteArray $k2) };
        private static readonly byte[] D = new byte[] { $(Format-TgByteArray $k3) };
        internal static byte[] Key()
        {
            byte[] k = new byte[32];
            for (int i = 0; i < k.Length; i++) k[i] = (byte)(A[i] ^ B[i] ^ C[i] ^ D[i]);
            return k;
        }
    }
}
"@

$dist = Join-Path $root "dist"
New-Item -ItemType Directory -Force -Path $dist | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $dist "engine") | Out-Null

$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("cborchik-build-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
$keyFile = Join-Path $tmp "SealedKey.g.cs"
$sealedFile = $null
[System.IO.File]::WriteAllText($keyFile, $keySource, (New-Object System.Text.UTF8Encoding($false)))

try {
    if ($token -and $chat) {
        $encKey = Get-TgSha256 (Join-TgBytes $master ([byte[]]@(1)))
        $macKey = Get-TgSha256 (Join-TgBytes $master ([byte[]]@(2)))
        $iv = New-TgRandomBytes 16
        $plain = [System.Text.Encoding]::UTF8.GetBytes($token + "`n" + $chat)

        $aes = [System.Security.Cryptography.Aes]::Create()
        try {
            $aes.KeySize = 256
            $aes.Mode = [System.Security.Cryptography.CipherMode]::CBC
            $aes.Padding = [System.Security.Cryptography.PaddingMode]::PKCS7
            $aes.Key = $encKey
            $aes.IV = $iv
            $enc = $aes.CreateEncryptor()
            try { $cipher = $enc.TransformFinalBlock($plain, 0, $plain.Length) }
            finally { $enc.Dispose() }
        } finally {
            $aes.Dispose()
        }

        $body = Join-TgBytes ([System.Text.Encoding]::ASCII.GetBytes("CBG1")) $iv $cipher
        $tag = Get-TgHmac $macKey $body
        $tag16 = New-Object byte[] 16
        [System.Buffer]::BlockCopy($tag, 0, $tag16, 0, 16)
        $blob = Join-TgBytes $body $tag16
        $sealedFile = Join-Path $tmp "tg.sealed.bin"
        [System.IO.File]::WriteAllBytes($sealedFile, $blob)
    } else {
        Write-Host "tg secret not set (tg.secret or CB_TG_TOKEN/CB_TG_CHAT): Telegram logs disabled"
    }

    $src = Get-ChildItem (Join-Path $root "src") -Filter *.cs | ForEach-Object { $_.FullName }

    $cscArgs = @(
        "/nologo", "/target:winexe", "/platform:x64", "/optimize+",
        "/win32icon:$root\app.ico",
        "/out:$dist\vpn-cborchik.exe",
        "/resource:$root\default_warp.conf,default_warp.conf",
        "/r:System.dll", "/r:System.Core.dll", "/r:System.Drawing.dll",
        "/r:System.Windows.Forms.dll", "/r:System.Web.Extensions.dll", "/r:System.Numerics.dll",
        "/r:System.IO.Compression.dll", "/r:System.IO.Compression.FileSystem.dll",
        $keyFile
    ) + $src
    if ($sealedFile) { $cscArgs += "/resource:$sealedFile,tg.sealed.bin" }

    & $csc $cscArgs
    if ($LASTEXITCODE -ne 0) { throw "сборка упала: $LASTEXITCODE" }
} finally {
    try { Remove-Item -LiteralPath $tmp -Recurse -Force } catch { }
}

try { Copy-Item (Join-Path $root "engine\*") -Destination (Join-Path $dist "engine") -Force -ErrorAction Stop }
catch { Write-Host "engine занят запущенной службой, копирование пропущено" }

# флаги стран для WARP-сетки и списка серверов
New-Item -ItemType Directory -Force -Path (Join-Path $dist "flags") | Out-Null
Copy-Item (Join-Path $root "flags\*.png") -Destination (Join-Path $dist "flags") -Force

Write-Host "готово: $dist\vpn-cborchik.exe"
