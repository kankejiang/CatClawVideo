# 猫爪影视 Windows Release 一键打包（WinUI 3 + Rust）
# 用法:
#   .\build-win-release.ps1                 # 打包并在结束前等待按键
#   .\build-win-release.ps1 -NoPause        # 适合命令行 / CI
# 流程:
#   1. tools\build-rust.bat 编译 catclaw_core.dll（含 VS 开发者环境）
#   2. dotnet publish CatClawVideo.Win（self-contained，含 WinAppSDK 与 mpv-2.dll）
#   3. Inno Setup 编译安装包 -> release\windows\catclaw.video-<版本>-Setup.exe
param(
    [switch]$NoPause
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
Set-Location $root

# Windows PowerShell 5.1 会把原生命令写到 stderr 的进度行当成终止错误（NativeCommandError），
# cargo / dotnet publish / ISCC 的正常输出恰好有 stderr。统一降级为普通输出，
# 成败仍然只认 $LASTEXITCODE。
function Invoke-Native {
    param([Parameter(Mandatory)][scriptblock]$Action)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        & $Action 2>&1 | ForEach-Object { Write-Host $_ }
    } finally {
        $ErrorActionPreference = $previous
    }
}

function Pause-And-Exit {
    param([int]$Code = 0)
    Write-Host ""
    if ($Code -eq 0) {
        Write-Host "打包流程结束。" -ForegroundColor Green
    } else {
        Write-Host "打包流程异常终止（退出码 $Code）。" -ForegroundColor Red
    }
    if (-not $NoPause) {
        Write-Host "按 Enter 键关闭窗口..." -ForegroundColor Gray
        Read-Host | Out-Null
    }
    exit $Code
}

$project = "CatClawVideo.Win\CatClawVideo.Win.csproj"
$tfm = "net11.0-windows10.0.26100.0"
$rid = "win-x64"
$publishDir = "CatClawVideo.Win\bin\win-release\publish"
$issFile = "build-win-setup.iss"

# 版本号统一从 WinUI csproj 的 <Version> 读取
$csprojText = Get-Content $project -Raw -Encoding UTF8
$ver = [regex]::Match($csprojText, '<Version>([^<]+)</Version>').Groups[1].Value
if (-not $ver) {
    Write-Host "无法从 $project 读取 <Version>" -ForegroundColor Red
    Pause-And-Exit 1
}

# 探测 ISCC
$iscc = ""
$candidates = @(
    "$env:USERPROFILE\InnoSetup\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 7\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 7\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
)
foreach ($c in $candidates) {
    if (Test-Path $c) { $iscc = $c; break }
}
if (-not $iscc) {
    Write-Host "未找到 Inno Setup 的 ISCC.exe，请先安装 Inno Setup 7。" -ForegroundColor Yellow
    Pause-And-Exit 1
}

Write-Host "=== 猫爪影视 Windows Release 打包 ===" -ForegroundColor Cyan
Write-Host "版本: $ver   目标: $tfm ($rid)"

Write-Host ""
Write-Host "[1/3] 编译 Rust 后端…" -ForegroundColor Yellow
Invoke-Native { & cmd.exe /c "`"$root\tools\build-rust.bat`"" }
if ($LASTEXITCODE -ne 0) {
    Pause-And-Exit $LASTEXITCODE
}

Write-Host ""
Write-Host "[2/3] 发布 WinUI 绿色目录（self-contained）…" -ForegroundColor Yellow
if (Test-Path $publishDir) {
    Remove-Item $publishDir -Recurse -Force -ErrorAction SilentlyContinue
}
Invoke-Native { & dotnet publish $project -c Release -f $tfm -r $rid --self-contained true -o $publishDir }
if ($LASTEXITCODE -ne 0) {
    Pause-And-Exit $LASTEXITCODE
}

$exe = Join-Path $publishDir "CatClawVideo.exe"
$mpv = Join-Path $publishDir "mpv-2.dll"
$core = Join-Path $publishDir "catclaw_core.dll"
$pri = Join-Path $publishDir "CatClawVideo.pri"
if (-not (Test-Path $exe)) {
    Write-Host "发布产物缺少 CatClawVideo.exe" -ForegroundColor Red
    Pause-And-Exit 1
}
if (-not (Test-Path $mpv) -or -not (Test-Path $core)) {
    Write-Host "发布产物缺少 mpv-2.dll 或 catclaw_core.dll" -ForegroundColor Red
    Pause-And-Exit 1
}
if (-not (Test-Path $pri)) {
    Write-Host "发布产物缺少 CatClawVideo.pri（缺失会导致启动 0xC000027B）" -ForegroundColor Red
    Pause-And-Exit 1
}

Write-Host ""
Write-Host "[2.5/3] 拷贝安卓运行时（QemuGuest）与 JavaBridge…" -ForegroundColor Yellow
$guestSrc = Join-Path $root "QemuGuest"
$javaSrc = Join-Path $root "JavaBridge"
$guestRequired = @(
    "qemu-system-x86_64.exe",
    "x86guest\art_initrd_x64.gz",
    "x86guest\vmlinuz-6.1.0-50-amd64"
)
foreach ($rel in $guestRequired) {
    if (-not (Test-Path (Join-Path $guestSrc $rel))) {
        Write-Host "缺少安卓运行时文件：QemuGuest\$rel" -ForegroundColor Red
        Pause-And-Exit 1
    }
}
$javaRequired = @(
    "jre\bin\java.exe",
    "bridge.jar",
    "vendor\deps\org-json.jar",
    "vendor\dex2jar"
)
foreach ($rel in $javaRequired) {
    if (-not (Test-Path (Join-Path $javaSrc $rel))) {
        Write-Host "缺少 JavaBridge 文件：JavaBridge\$rel" -ForegroundColor Red
        Pause-And-Exit 1
    }
}
if (-not (Test-Path (Join-Path $publishDir "catclaw-art-host.exe"))) {
    Write-Host "发布产物缺少 catclaw-art-host.exe（先跑 tools\build-art-host.bat）" -ForegroundColor Red
    Pause-And-Exit 1
}

$guestDst = Join-Path $publishDir "QemuGuest"
if (Test-Path $guestDst) {
    Remove-Item $guestDst -Recurse -Force -ErrorAction SilentlyContinue
}
# 只带运行时，不带开发期的日志/缓存/initrd 备份；QemuGuest 里现在只有 qemu + share + x86guest。
# 2026-12-18：历史上遗留的 art_initrd_x64.gz.pre-verifier.bak（389.6MB）曾被一起打进安装包，
# 被排除后 QemuGuest 为 155 个文件 / 524.1MB，与 PROVENANCE.md 一致。
Invoke-Native { & robocopy $guestSrc $guestDst /MIR /NFL /NDL /NJH /NJS /NP /XF "*.bak" "*.pre-*" } | Out-Null
if ($LASTEXITCODE -ge 8) {
    Write-Host "拷贝 QemuGuest 失败（robocopy exit=$LASTEXITCODE）" -ForegroundColor Red
    Pause-And-Exit 1
}

$javaDst = Join-Path $publishDir "JavaBridge"
if (Test-Path $javaDst) {
    Remove-Item $javaDst -Recurse -Force -ErrorAction SilentlyContinue
}
New-Item -ItemType Directory -Force -Path $javaDst | Out-Null
Copy-Item (Join-Path $javaSrc "bridge.jar") (Join-Path $javaDst "bridge.jar") -Force
Invoke-Native { & robocopy (Join-Path $javaSrc "jre") (Join-Path $javaDst "jre") /MIR /NFL /NDL /NJH /NJS /NP } | Out-Null
if ($LASTEXITCODE -ge 8) { Write-Host "拷贝 JavaBridge\jre 失败" -ForegroundColor Red; Pause-And-Exit 1 }
Invoke-Native { & robocopy (Join-Path $javaSrc "vendor") (Join-Path $javaDst "vendor") /MIR /NFL /NDL /NJH /NJS /NP } | Out-Null
if ($LASTEXITCODE -ge 8) { Write-Host "拷贝 JavaBridge\vendor 失败" -ForegroundColor Red; Pause-And-Exit 1 }

$pubSize = (Get-ChildItem $publishDir -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("  发布目录: {0} MB（含 QemuGuest + JavaBridge）" -f [math]::Round($pubSize / 1MB, 1))

Write-Host ""
Write-Host "[3/3] 编译安装程序（Inno Setup）…" -ForegroundColor Yellow
Invoke-Native { & $iscc "/DMyAppVersion=$ver" "/DMyPublishDir=$publishDir" $issFile }
if ($LASTEXITCODE -ne 0) {
    Pause-And-Exit $LASTEXITCODE
}

$setup = "release\windows\catclaw.video-$ver-Setup.exe"
if (Test-Path $setup) {
    $f = Get-Item $setup
    Write-Host ""
    Write-Host "=== 打包完成 ===" -ForegroundColor Green
    Write-Host "  安装包: $($f.FullName)"
    Write-Host "  大小: $([math]::Round($f.Length / 1MB, 2)) MB"
} else {
    Write-Host "未找到 $setup，请检查 release\windows 目录。" -ForegroundColor Yellow
}

Pause-And-Exit 0
