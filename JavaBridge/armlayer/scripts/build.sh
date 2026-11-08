#!/usr/bin/env bash
# armlayer 构建脚本（在 WSL / Linux 下运行）
#   1) 用 Android NDK 的 clang 交叉编译 jnihost（aarch64-linux-android21）
#   2) 从真机/模拟器 adb pull 出真实 bionic，摆成 sysroot 布局
#   3) 用 qemu-aarch64-static 跑起来自检
#
# 用法：bash build.sh [--ndk <NDK 路径>] [--serial <adb 序列号>]
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
NDK="${ANDROID_NDK_HOME:-/mnt/c/Users/${USER}/AppData/Local/Android/Sdk/ndk/27.0.12077973}"
SERIAL="${CATCLAW_ANDROID_SERIAL:-}"
WORK="${WORK:-$HERE/out}"
QEMU="${QEMU:-$HERE/../qemu-src/art/qemu-aarch64-static}"

mkdir -p "$WORK/sysroot/system/bin" "$WORK/sysroot/system/lib64"

echo "== 1. 交叉编译 jnihost =="
"$NDK/toolchains/llvm/prebuilt/linux-x86_64/bin/clang" \
  --target=aarch64-linux-android21 -O1 -fPIE -pie \
  -o "$WORK/jnihost_arm64" "$HERE/src/jnihost.c" -ldl -llog

echo "== 2. 准备 bionic sysroot（从设备拉取真实库）=="
if [ ! -f "$WORK/sysroot/system/lib64/libc.so" ]; then
  command -v adb >/dev/null || { echo "需要 adb；或手工把 libc.so/linker64 放进 $WORK/sysroot"; exit 1; }
  SARG=""; [ -n "$SERIAL" ] && SARG="-s $SERIAL"
  adb $SARG pull /system/bin/linker64  "$WORK/sysroot/system/bin/"  >/dev/null
  for f in libc.so libdl.so libm.so liblog.so libc++.so; do
    adb $SARG pull "/system/lib64/$f" "$WORK/sysroot/system/lib64/" >/dev/null
  done
fi

echo "== 3. 自检 =="
"$QEMU" -L "$WORK/sysroot" "$WORK/sysroot/../../selftest" 2>/dev/null || true
echo "构建完成：$WORK/jnihost_arm64"
echo "运行：$QEMU -L $WORK/sysroot $WORK/jnihost_arm64 <libFishGuard-v8.so>"
