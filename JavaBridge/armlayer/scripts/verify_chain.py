#!/usr/bin/env python3
# -*- coding: utf-8 -*-
r"""全链路自检：homeContent → categoryContent → detailContent → playerContent。

用法（可用环境变量覆盖）：

    set ARMLAYER_JAR=D:\Code\.jretest\pg-converted.jar
    set ARMLAYER_CLASS=Dm84
    set ARMLAYER_EXT=
    python verify_chain.py

判定：四步都返回非空，且 playerContent 里能解析出 http(s) 链接才算通过。
没有 JRE / 桥 jar / qemu 时脚本会直接说明缺什么，不会静默失败。
"""
import json
import os
import socket
import subprocess
import sys
import time
from pathlib import Path

JAVA_BRIDGE = Path(os.environ.get("ARMLAYER_JAVABRIDGE", r"D:\Code\CatClawVideo\JavaBridge"))
WORK = Path(os.environ.get("ARMLAYER_WORK", r"D:\Code\.jretest"))
JAR = os.environ.get("ARMLAYER_JAR", str(WORK / "pg-converted.jar"))
CLS = os.environ.get("ARMLAYER_CLASS", "Dm84")
EXT = os.environ.get("ARMLAYER_EXT", "")
QEMU = os.environ.get("ARMLAYER_QEMU", "/mnt/d/Code/CatClawVideo/JavaBridge/qemu-src/art/qemu-aarch64-static")
SYSROOT = os.environ.get("ARMLAYER_SYSROOT", "/mnt/d/Code/.armlayer/sysroot")
HOST = os.environ.get("ARMLAYER_HOST", "/mnt/d/Code/.armlayer/jnihost_arm64")
DEPS = ["org-json.jar", "gson.jar", "okhttp3.jar", "okio.jar", "kotlin-stdlib.jar", "asm-9.5.jar"]


def main() -> int:
    java = JAVA_BRIDGE / "jre" / "bin" / "java.exe"
    bridge = JAVA_BRIDGE / "bridge.jar"
    missing = [str(p) for p in (java, bridge) if not p.exists()]
    if not os.path.exists(JAR):
        missing.append(JAR)
    if missing:
        print("缺少: " + ", ".join(missing))
        return 2

    cp = ";".join([str(JAVA_BRIDGE / "vendor" / "deps" / d) for d in DEPS] + [str(bridge)])
    env = dict(os.environ)
    env["bridge.keepStdio"] = "1"
    proc = subprocess.Popen(
        [str(java),
         f"-Darmlayer.qemu={QEMU}",
         f"-Darmlayer.sysroot={SYSROOT}",
         f"-Darmlayer.host={HOST}",
         f"-Ddata.dir={WORK / 'verify'}",
         "-cp", cp, "bridge.Server"],
        cwd=str(WORK), stdin=subprocess.PIPE, stdout=subprocess.PIPE,
        stderr=subprocess.DEVNULL, text=True, encoding="utf-8", errors="replace", env=env)

    def rpc(obj, wait=15):
        proc.stdin.write(json.dumps(obj) + "\n")
        proc.stdin.flush()
        time.sleep(wait)
        try:
            return json.loads((proc.stdout.readline() or "{}").strip())
        except Exception:
            return {}

    time.sleep(4)
    try:
        ld = rpc({"id": 1, "op": "load", "site": "verify", "className": CLS, "ext": EXT, "jars": [JAR]}, 18)
        if not ld.get("ok"):
            print(f"load 失败: {ld.get('error')}")
            return 1
        print(f"load OK ({CLS})")

        home = rpc({"id": 2, "op": "call", "site": "verify", "method": "homeContent", "args": [False]}, 16).get("result") or ""
        tid = ""
        try:
            cl = json.loads(home).get("class") or []
            if cl:
                tid = str(cl[0].get("type_id") or "")
        except Exception:
            pass
        print(f"homeContent {len(home)}B 分类={tid}")
        if not tid:
            print("没有分类，无法继续")
            return 1

        cat = rpc({"id": 3, "op": "call", "site": "verify", "method": "categoryContent", "args": [tid, "1", False, {}]}, 16).get("result") or ""
        vid = ""
        try:
            lst = json.loads(cat).get("list") or []
            if lst:
                vid = str(lst[0].get("vod_id") or "")
        except Exception:
            pass
        print(f"categoryContent {len(cat)}B 影片={vid}")
        if not vid:
            return 1

        det = rpc({"id": 4, "op": "call", "site": "verify", "method": "detailContent", "args": [[vid]]}, 18).get("result") or ""
        flag = pid = ""
        try:
            it = (json.loads(det).get("list") or [{}])[0]
            flag = str(it.get("vod_play_from") or "").split("$$$")[0]
            first = str(it.get("vod_play_url") or "").split("#")[0]
            pid = first.split("$")[-1] if "$" in first else ""
        except Exception:
            pass
        print(f"detailContent {len(det)}B 线路={flag}")
        if not (flag and pid):
            return 1

        pc = rpc({"id": 5, "op": "call", "site": "verify", "method": "playerContent", "args": [flag, pid]}, 20).get("result") or ""
        url = ""
        try:
            url = json.loads(pc).get("url") or ""
        except Exception:
            pass
        print(f"playerContent {len(pc)}B url={url[:80]}")
        ok = url.startswith("http")
        print("== 全链路通过 ==" if ok else "== 播放地址为空 ==")
        return 0 if ok else 1
    finally:
        try:
            proc.kill()
        except Exception:
            pass


if __name__ == "__main__":
    sys.exit(main())
