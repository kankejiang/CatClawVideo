@echo off
rem Enter the VS developer environment (link.exe + Windows SDK) before cargo.
rem Do NOT hardcode the MSVC version: when VS upgrades the toolset folder
rem (14.51 -> 14.52) LIB points at a missing dir and link fails with LNK1104 msvcrt.lib.
rem Use VCToolsInstallDir from VsDevCmd instead.
rem NOTE: keep this file ASCII-only - cmd.exe parses .bat in the OEM codepage and
rem GBK trail bytes can contain '&' / '|', which silently breaks the script.
call "C:\Program Files\Microsoft Visual Studio\18\Community\Common7\Tools\VsDevCmd.bat" -arch=x64 -host_arch=x64
set "PATH=%USERPROFILE%\.cargo\bin;%PATH%"
if defined VCToolsInstallDir (
  set "LIB=%VCToolsInstallDir%lib\x64;%VCToolsInstallDir%lib\onecore\x64;%LIB%"
)
cd /d "%~dp0..\backend"
echo [build-rust] cargo build --release
cargo.exe build --release
set "RUST_EXIT=%ERRORLEVEL%"
echo [build-rust] exit=%RUST_EXIT%
exit /B %RUST_EXIT%
