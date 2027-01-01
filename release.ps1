# Собирает dist\GOAT-Clips-<версия>-win-x64.zip для раздела Releases. Установленную программу не трогает.
# powershell -ExecutionPolicy Bypass -File release.ps1
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\get-ffmpeg.ps1"
$v = ([xml](Get-Content "$PSScriptRoot\src\Otkat.csproj" -Encoding UTF8)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$dist = "$PSScriptRoot\dist"; $out = "$dist\GOAT Clips"; $zip = "$dist\GOAT-Clips-$v-win-x64.zip"
if (Test-Path $out) { Remove-Item -LiteralPath $out -Recurse -Force }
if (Test-Path $zip) { Remove-Item -LiteralPath $zip -Force }
& "$env:ProgramFiles\dotnet\dotnet.exe" publish "$PSScriptRoot\src\Otkat.csproj" -c Release -r win-x64 --self-contained true -o $out -p:DebugType=none -v q -nologo
if ($LASTEXITCODE) { throw 'Программа не собралась' }
Copy-Item "$PSScriptRoot\README.md", "$PSScriptRoot\THIRD-PARTY.md" $out
Copy-Item "$PSScriptRoot\licenses","$PSScriptRoot\docs" $out -Recurse
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($out, $zip, 'Optimal', $true)
"$((Get-FileHash $zip -Algorithm SHA256).Hash.ToLower())  $(Split-Path $zip -Leaf)" | Set-Content "$dist\SHA256.txt" -Encoding ASCII
"Готово: $zip, $([math]::Round((Get-Item $zip).Length / 1MB)) МБ"
