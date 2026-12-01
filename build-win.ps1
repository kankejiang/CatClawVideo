# 猫爪影视 Windows 构建脚本（WinUI 3 前端 + Rust 后端）
# 用法:
#   .\build-win.ps1              # Debug 构建
#   .\build-win.ps1 -Release     # Release 构建
#   .\build-win.ps1 -Run         # 构建后直接启动
#
# Rust 侧必须通过 tools\build-rust.bat 进入 VS 开发者环境（link.exe + Windows SDK），
# 直接 cargo build 会因为找不到 msvcrt.lib / vcruntime.h 而失败。
param(
    [switch]$Release,
    [switch]$Run
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$config = if ($Release) { "Release" } else { "Debug" }
$rustScript = Join-Path $root "tools\build-rust.bat"

if (-not (Test-Path $rustScript)) {
    throw "找不到 Rust 构建脚本: $rustScript"
}

Write-Host "[1/2] 编译 Rust 后端 (catclaw-core, release)…" -ForegroundColor Cyan
& cmd.exe /c "`"$rustScript`""
if ($LASTEXITCODE -ne 0) {
    throw "Rust 后端编译失败（退出码 $LASTEXITCODE）"
}

Write-Host "[2/2] 编译 WinUI 前端 ($config)…" -ForegroundColor Cyan
Push-Location (Join-Path $root "CatClawVideo.Win")
try {
    & dotnet build -c $config
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build 失败（退出码 $LASTEXITCODE）"
    }
} finally {
    Pop-Location
}

$out = Join-Path $root "CatClawVideo.Win\bin\$config\net11.0-windows10.0.26100.0\win-x64"
$exe = Join-Path $out "CatClawVideo.exe"
Write-Host "构建完成: $exe" -ForegroundColor Green

if ($Run) {
    if (-not (Test-Path $exe)) {
        throw "找不到可执行文件: $exe"
    }
    Start-Process -FilePath $exe -WorkingDirectory $out
}
