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
$tfm = "net10.0-windows10.0.26100.0"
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
& cmd.exe /c "`"$root\tools\build-rust.bat`""
if ($LASTEXITCODE -ne 0) {
    Pause-And-Exit $LASTEXITCODE
}

Write-Host ""
Write-Host "[2/3] 发布 WinUI 绿色目录（self-contained）…" -ForegroundColor Yellow
if (Test-Path $publishDir) {
    Remove-Item $publishDir -Recurse -Force -ErrorAction SilentlyContinue
}
& dotnet publish $project -c Release -f $tfm -r $rid --self-contained true -o $publishDir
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
Write-Host "[3/3] 编译安装程序（Inno Setup）…" -ForegroundColor Yellow
& $iscc "/DMyAppVersion=$ver" "/DMyPublishDir=$publishDir" $issFile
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
