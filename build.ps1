# Собирает и ставит GOAT Clips: программа, ярлыки, автозапуск. Иконка собирается отдельно: icon\make.ps1
# powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = 'Stop'
$app = "$env:LOCALAPPDATA\Programs\GOAT Clips"; $exe = "$app\GOAT Clips.exe"
if (Get-Process 'GOAT Clips','Otkat' -ErrorAction SilentlyContinue) { throw 'Сначала закрой программу: значок у часов, «Выйти»' }
& "$PSScriptRoot\get-ffmpeg.ps1"
& "$env:ProgramFiles\dotnet\dotnet.exe" publish "$PSScriptRoot\src\Otkat.csproj" -c Release -r win-x64 --self-contained true -o $app -v q -nologo
if ($LASTEXITCODE) { throw 'Программа не собралась' }
$w = New-Object -ComObject WScript.Shell
foreach ($d in [Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('Programs')) { $l = $w.CreateShortcut("$d\GOAT Clips.lnk"); $l.TargetPath = $exe; $l.WorkingDirectory = $app; $l.IconLocation = "$exe,0"; $l.Save() }
# Переезд со старого имени «Откат»: настройки остаются в %LOCALAPPDATA%\Otkat
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if ((Get-ItemProperty $run).Otkat) { Set-ItemProperty $run 'GOAT Clips' "`"$exe`" --tray"; Remove-ItemProperty $run Otkat }
$old = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Откат.lnk'; if (Test-Path $old) { Remove-Item $old }
"Готово: $exe"
