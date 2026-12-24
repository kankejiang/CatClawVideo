# 猫爪影视 Android 构建脚本（Kotlin / Gradle）
# Windows 端已迁移到 WinUI 3 + Rust；Android 端保持独立原生工程 CatClawVideo.Android。
# 用法:
#   .\build-release.ps1              # Debug APK
#   .\build-release.ps1 -Release     # Release APK（arm64-v8a / armeabi-v7a 各一个）
param(
    [switch]$Release
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$android = Join-Path $root "CatClawVideo.Android"
$gradle = Join-Path $android "gradlew.bat"
if (-not (Test-Path $gradle)) {
    throw "找不到 Android 工程或 gradlew.bat: $gradle"
}

$task = if ($Release) { ":app:assembleRelease" } else { ":app:assembleDebug" }
Push-Location $android
try {
    & $gradle $task
    if ($LASTEXITCODE -ne 0) {
        throw "Gradle 构建失败（退出码 $LASTEXITCODE）"
    }
} finally {
    Pop-Location
}

$apkDir = Join-Path $android "app\build\outputs\apk"
Get-ChildItem $apkDir -Recurse -Filter "*.apk" -ErrorAction SilentlyContinue |
    Select-Object FullName, @{ n = "MB"; e = { [math]::Round($_.Length / 1MB, 2) } }, LastWriteTime |
    Format-Table -AutoSize
