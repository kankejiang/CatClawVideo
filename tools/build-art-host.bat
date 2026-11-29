@echo off
rem 编译 Rust ART host 原型（backend/art-host）。
rem 与 tools/build-rust.bat 同一套 VS 环境：本机 VS18 只有 onecore\x64 的 LIB。
call "C:\Program Files\Microsoft Visual Studio\18\Community\Common7\Tools\VsDevCmd.bat" -arch=x64 -host_arch=x64
set "PATH=%USERPROFILE%\.cargo\bin;%PATH%"
if defined VCToolsInstallDir set "LIB=%LIB%;%VCToolsInstallDir%lib\onecore\x64"
cd /d "%~dp0..\backend"
echo [build-art-host] cargo build -p catclaw-art-host --release
cargo.exe build -p catclaw-art-host --release
echo [build-art-host] exit=%ERRORLEVEL%
