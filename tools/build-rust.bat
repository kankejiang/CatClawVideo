@echo off
call "C:\Program Files\Microsoft Visual Studio\18\Community\Common7\Tools\VsDevCmd.bat" -arch=x64 -host_arch=x64
set "PATH=%USERPROFILE%\.cargo\bin;%PATH%"
set "LIB=%LIB%;C:\Program Files\Microsoft Visual Studio\18\Community\VC\Tools\MSVC\14.51.36231\lib\onecore\x64"
cd /d "%~dp0..\backend"
echo [build-rust] cargo build --release
cargo.exe build --release
echo [build-rust] exit=%ERRORLEVEL%
