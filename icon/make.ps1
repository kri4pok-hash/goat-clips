# Собирает src\icon.ico из двух SVG. В small козёл крупнее и светлее, он идёт в размеры до 32.
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$svg = @{}; foreach ($n in 'big','small') { $svg[$n] = [Convert]::ToBase64String([IO.File]::ReadAllBytes("$here\$n.svg")) }
$sizes = @(16,'small'),@(20,'small'),@(24,'small'),@(32,'small'),@(40,'big'),@(48,'big'),@(64,'big'),@(96,'big'),@(128,'big'),@(256,'big')
$jobs = ($sizes | ForEach-Object { "[$($_[0]),'$($svg[$_[1]])']" }) -join ','
$tmp = Join-Path $env:TEMP ('goat-icon-' + [guid]::NewGuid()); New-Item -ItemType Directory $tmp | Out-Null
[IO.File]::WriteAllText("$tmp\i.html", "<body><script>Promise.all([$jobs].map(([s,b])=>new Promise(r=>{const i=new Image;i.onload=()=>{const c=document.createElement('canvas');c.width=c.height=s;const g=c.getContext('2d');g.imageSmoothingQuality='high';g.drawImage(i,0,0,s,s);r(s+':'+c.toDataURL().split(',')[1])};i.src='data:image/svg+xml;base64,'+b}))).then(a=>document.body.innerHTML='<pre>'+a.join('|')+'</pre>')</script>")
$edge = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
Start-Process $edge "--headless=new --disable-gpu --no-first-run --user-data-dir=`"$tmp\p`" --virtual-time-budget=5000 --dump-dom `"file:///$($tmp -replace '\\','/')/i.html`"" -RedirectStandardOutput "$tmp\o.txt" -Wait -WindowStyle Hidden
$m = [regex]::Match([IO.File]::ReadAllText("$tmp\o.txt"), '<pre>(.+?)</pre>'); if (!$m.Success) { throw 'Браузер не нарисовал иконку' }
$png = $m.Groups[1].Value.Split('|') | ForEach-Object { $p = $_.Split(':'); ,@([int]$p[0], [Convert]::FromBase64String($p[1])) }
$ms = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $ms
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$png.Count); $at = 6 + 16 * $png.Count
foreach ($p in $png) { $b = [byte]($p[0] % 256); $w.Write($b); $w.Write($b); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$p[1].Length); $w.Write([uint32]$at); $at += $p[1].Length }
foreach ($p in $png) { $w.Write([byte[]]$p[1]) }
[IO.File]::WriteAllBytes((Join-Path (Split-Path $here) 'src\icon.ico'), $ms.ToArray())
Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
"icon.ico: $($png.Count) размеров, $($ms.Length) байт"
