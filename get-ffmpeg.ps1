# Скачивает в src\ffmpeg пять библиотек FFmpeg 9.1 (сборка BtbN под LGPL 3) и сверяет контрольную сумму.
# powershell -ExecutionPolicy Bypass -File get-ffmpeg.ps1
$ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue'
$name = 'ffmpeg-n9.1-70-g8012bd6348-win64-lgpl-shared-9.1'
$url = "https://github.com/BtbN/FFmpeg-Builds/releases/download/autobuild-2026-12-31-12-43/$name.zip"
$sha = 'C673EE8C24B61FCBBD7DBA23E7F18A30DD4087F995C728B647AD2E4F2FAAB6BB'
$dir = Join-Path $PSScriptRoot 'src\ffmpeg'; $mark = Join-Path $dir 'VERSION.txt'
if ((Test-Path $mark) -and ((Get-Content $mark -TotalCount 1) -eq $name)) { "FFmpeg на месте: $name"; return }
$zip = Join-Path ([IO.Path]::GetTempPath()) "goat-clips-$name.zip"
[Net.ServicePointManager]::SecurityProtocol = 'Tls12'
if (!(Test-Path $zip) -or (Get-FileHash $zip -Algorithm SHA256).Hash -ne $sha) { (New-Object Net.WebClient).DownloadFile($url, $zip) }
if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $sha) { Remove-Item $zip; throw 'Контрольная сумма FFmpeg не совпала' }
New-Item -ItemType Directory -Force $dir | Out-Null; Get-ChildItem $dir -File | Remove-Item
Add-Type -AssemblyName System.IO.Compression.FileSystem
$z = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    foreach ($e in $z.Entries) {
        $to = if ($e.Name -match '^(avcodec|avformat|avutil|swresample|swscale)-\d+\.dll$') { $e.Name } elseif ($e.Name -eq 'LICENSE.txt') { 'FFMPEG-LICENSE.txt' } else { continue }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($e, (Join-Path $dir $to), $true)
    }
} finally { $z.Dispose() }
if ((Get-ChildItem $dir -Filter *.dll).Count -ne 5) { throw 'В архиве FFmpeg не хватает библиотек' }
Set-Content $mark @($name, $url) -Encoding ASCII
Remove-Item $zip
"FFmpeg скачан: $name"
