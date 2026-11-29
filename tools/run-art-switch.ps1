$ErrorActionPreference = 'Continue'
$uia = 'D:\Code\CatClawVideo\tools\uia2.ps1'
function Tap($n, $i = 0) { & pwsh -NoProfile -File $uia -Action tap -Name $n -Index $i 2>&1 | Select-Object -First 1 }
function Shot($p) { & pwsh -NoProfile -File $uia -Action printshot -Out $p }

Get-Process CatClawVideo, ArtBridgeHost, qemu-system-x86_64 -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 3
Start-Process 'D:\Code\CatClawVideo\CatClawVideo.Win\bin\Debug\net10.0-windows10.0.26100.0\win-x64\CatClawVideo.exe' | Out-Null
Start-Sleep -Seconds 14
Tap '片源'
Start-Sleep -Seconds 2
Tap '切换站点 ›' 2
Start-Sleep -Seconds 3
& pwsh -NoProfile -File $uia -Action type -Name '搜索站点名或 Key，例如 Libvio' -Text '玩偶' | Out-Null
Start-Sleep -Seconds 2
Shot 'D:\Code\CatClawVideo\artifacts\run2-sites.png'
Tap '切换并载入'
Start-Sleep -Seconds 90
Shot 'D:\Code\CatClawVideo\artifacts\run2-home.png'
Get-Content "$env:LOCALAPPDATA\CatClawVideo\tvbox\load-errors.log" -Tail 2
