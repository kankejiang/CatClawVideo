#!/usr/bin/env python3
# -*- coding: utf-8 -*-
r"""轻量 ARM 层冒烟测试：验证「首页可用」这条已打通的能力没有回归。

用法（路径可用环境变量覆盖）：

    set ARMLAYER_QEMU=/mnt/d/.../qemu-aarch64-static
    set ARMLAYER_SYSROOT=/mnt/d/.../sysroot
    set ARMLAYER_HOST=/mnt/d/.../jnihost_arm64
    set ARMLAYER_JAR=D:\...\converted-shim.jar
    python smoke_test.py

判定标准：homeContent 不含 hostAdmission 占位，且长度 > 150 字节。

背景见 ../README.md 第 27 节（最小开关集）与第 41 节（真机对照）。
"""
import json
import os
import subprocess
import sys
import time
from pathlib import Path

JAVA_BRIDGE = Path(os.environ.get("ARMLAYER_JAVABRIDGE", r"D:\Code\CatClawVideo\JavaBridge"))
WORK = Path(os.environ.get("ARMLAYER_WORK", r"D:\Code\.jretest"))
JAR = os.environ.get("ARMLAYER_JAR", str(WORK / "converted-shim.jar"))
QEMU = os.environ.get("ARMLAYER_QEMU", "/mnt/d/Code/CatClawVideo/JavaBridge/qemu-src/art/qemu-aarch64-static")
SYSROOT = os.environ.get("ARMLAYER_SYSROOT", "/mnt/d/Code/.armlayer/sysroot")
HOST = os.environ.get("ARMLAYER_HOST", "/mnt/d/Code/.armlayer/jnihost_arm64")
SITES = os.environ.get("ARMLAYER_SITES", "PianDan,Bili,Kan360,Tiu6").split(",")

DEPS = ["org-json.jar", "gson.jar", "okhttp3.jar", "okio.jar", "kotlin-stdlib.jar", "asm-9.5.jar"]

# 这四个开关是实测出来的最小集，缺一个首页就回占位（见 README 第 27 节）
GATES = (
    "com.github.catvod.spider.merge.A.N1#C,"
    "com.github.catvod.spider.FishCrypto#businessReady,"
    "com.github.catvod.spider.FishCrypto#k,"
    "com.github.catvod.spider.FishCrypto#l,"
    "com.github.catvod.spider.FishCrypto#n,"
    "com.github.catvod.spider.merge.A.z1#c"
)


def main() -> int:
    java = JAVA_BRIDGE / "jre" / "bin" / "java.exe"
    cp = ";".join([str(JAVA_BRIDGE / "vendor" / "deps" / d) for d in DEPS] + [str(JAVA_BRIDGE / "bridge.jar")])
    env = dict(os.environ, **{"bridge.keepStdio": "1"})
    proc = subprocess.Popen(
        [str(java),
         "-Dcatclaw.setfields=com.github.catvod.spider.merge.A.N1#q=1",
         f"-Dcatclaw.gates={GATES}",
         f"-Darmlayer.qemu={QEMU}",
         f"-Darmlayer.sysroot={SYSROOT}",
         f"-Darmlayer.host={HOST}",
         f"-Ddata.dir={WORK / 'smoke'}",
         "-cp", cp, "bridge.Server"],
        cwd=str(WORK), stdin=subprocess.PIPE, stdout=subprocess.PIPE,
        stderr=subprocess.DEVNULL, text=True, encoding="utf-8", errors="replace", env=env)

    def rpc(obj, wait=20):
        proc.stdin.write(json.dumps(obj) + "\n")
        proc.stdin.flush()
        time.sleep(wait)
        line = proc.stdout.readline() or "{}"
        try:
            return json.loads(line.strip())
        except Exception:
            return {}

    time.sleep(5)
    ok = 0
    try:
        for i, cls in enumerate(SITES):
            loaded = rpc({"id": 10 + i, "op": "load", "site": cls.lower(), "className": cls,
                          "ext": "", "jars": [JAR]}, 9)
            if not loaded.get("ok"):
                print(f"{cls:10s} load 失败: {str(loaded.get('error'))[:60]}")
                continue
            home = rpc({"id": 20 + i, "op": "call", "site": cls.lower(),
                        "method": "homeContent", "args": [False]}, 18).get("result") or ""
            good = "hostAdmission" not in home and len(home) > 150
            ok += 1 if good else 0
            print(f"{cls:10s} home={len(home):6d}B {'OK' if good else 'FAIL'}")
    finally:
        proc.kill()

    print(f"\n{ok}/{len(SITES)} 站点首页正常")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
