# A/B：Rust serve host vs .NET ArtBridgeHost —— 同 guest/同 guard 站点
# 指标：启动→PORT 握手、启动→TUNNELS 行、attach 后 load/call 时延、退出码、QEMU 残留
# ⚠ 测试专用：每轮开始会强制结束所有 qemu-system-x86_64；CatClawVideo 开着时不要运行。
param(
    [int]$Rounds = 2,
    [string]$Jar = "$env:LOCALAPPDATA\CatClawVideo\jars-http\633e21981a60-b8dd1a2814d9e09181f679d3ef09eb6e.jpg.jar",
    [string]$RuntimeDir = 'D:\Code\CatClawVideo\QemuGuest'
)
$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
$rust = (Resolve-Path (Join-Path $root 'backend\target\release\catclaw-art-host.exe')).Path
$dotnet = (Resolve-Path (Join-Path $root 'tools\ArtBridgeHost\bin\Release\net11.0\ArtBridgeHost.exe')).Path
$cli = $rust

function Invoke-GuestGuard([int]$port, [string]$site) {
    $out = & $cli --attach "127.0.0.1:$port" --timeout 30 guard `
        --jar $Jar --class AiDjGuard --site $site `
        --ext '{"type":"video","name":"短剧","danMu":false}' `
        --method categoryContent --args '["genre|comic_series","1",true,{}]' 2>$null
    $text = ($out | Out-String)
    $ok = $text -match 'SUMMARY failures=0'
    $write = if ($text -match 'writefile ok=true elapsed=([\d.]+)ms') { [double]$Matches[1] } else { -1 }
    $load = if ($text -match 'load ok=true elapsed=([\d.]+)ms') { [double]$Matches[1] } else { -1 }
    $call = if ($text -match 'call ok=true elapsed=([\d.]+)ms') { [double]$Matches[1] } else { -1 }
    $items = if ($text -match '\\"list\\":\[(.{0,40})') { 'ok' } else { 'empty/unknown' }
    [pscustomobject]@{ Ok = $ok; WriteMs = $write; LoadMs = $load; CallMs = $call; Items = $items }
}

function Measure-Host([string]$kind, [string]$site) {
    $isRust = $kind -eq 'rust'
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = if ($isRust) { $rust } else { $dotnet }
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    if ($isRust) {
        $psi.Arguments = 'serve --runtime-dir "' + $RuntimeDir + '" --mem 6144 --smp 4 --timeout 300'
    } else {
        $psi.EnvironmentVariables['ART_RUNTIME_DIR'] = $RuntimeDir
        $psi.EnvironmentVariables['ART_MEM_MB'] = '6144'
        $psi.EnvironmentVariables['CATCLAW_BRIDGES'] = '1'
    }
    $null = Get-Process catclaw-art-host,ArtBridgeHost,qemu-system-x86_64 -ErrorAction SilentlyContinue | Stop-Process -Force
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $p = [System.Diagnostics.Process]::Start($psi)
    $null = Register-ObjectEvent -InputObject $p -EventName ErrorDataReceived -Action {}
    $p.BeginErrorReadLine()
    $line1 = $p.StandardOutput.ReadLine()
    $t1 = $sw.ElapsedMilliseconds
    $line2 = $p.StandardOutput.ReadLine()
    $t2 = $sw.ElapsedMilliseconds
    $sw.Stop()
    $port = [int](($line1 -replace 'PORT=', '').Trim())
    $tunnels = $line2 -like 'TUNNELS=*'
    $guard = Invoke-GuestGuard -port $port -site $site
    $p.StandardInput.Close()
    $exited = $p.WaitForExit(60000)
    $code = if ($exited) { $p.ExitCode } else { -999 }
    Start-Sleep -Milliseconds 800
    $left = (Get-Process qemu-system-x86_64 -ErrorAction SilentlyContinue | Measure-Object).Count
    [pscustomobject]@{
        Kind = $kind; HandshakeMs = $t1; TunnelsMs = $t2; Tunnels = $tunnels
        GuardOk = $guard.Ok; WriteMs = $guard.WriteMs; LoadMs = $guard.LoadMs; CallMs = $guard.CallMs
        ExitCode = $code; QemuLeft = $left
    }
}

$results = @()
for ($i = 1; $i -le $Rounds; $i++) {
    Write-Host "--- round $i ---"
    foreach ($kind in @('rust', 'dotnet')) {
        $site = "ab${kind}$i"
        $r = Measure-Host -kind $kind -site $site
        Write-Host ("{0}: handshake={1}ms tunnels={2} guardOk={3} write={4} load={5} call={6} exit={7} qemuLeft={8}" -f `
            $r.Kind, $r.HandshakeMs, $r.Tunnels, $r.GuardOk, $r.WriteMs, $r.LoadMs, $r.CallMs, $r.ExitCode, $r.QemuLeft)
        $results += $r
    }
}
Write-Host ''
Write-Host '=== summary (median of rounds) ==='
foreach ($kind in @('rust', 'dotnet')) {
    $rs = $results | Where-Object Kind -eq $kind
    $med = {
        param($prop)
        $vals = $rs | ForEach-Object { $_.$prop } | Sort-Object
        if ($vals.Count -eq 0) { 'n/a' } elseif ($vals.Count % 2 -eq 1) { $vals[($vals.Count - 1) / 2] } else { [math]::Round((($vals[$vals.Count / 2 - 1] + $vals[$vals.Count / 2]) / 2), 1) }
    }
    Write-Host ("{0}: handshake={1}ms tunnels={2}ms write={3}ms load={4}ms call={5}ms guardOk={6} qemuLeft={7}" -f `
        $kind, (& $med 'HandshakeMs'), (& $med 'TunnelsMs'), (& $med 'WriteMs'), (& $med 'LoadMs'), (& $med 'CallMs'),
        (($rs | Where-Object GuardOk).Count), (($rs | Measure-Object -Property QemuLeft -Sum).Sum))
}
