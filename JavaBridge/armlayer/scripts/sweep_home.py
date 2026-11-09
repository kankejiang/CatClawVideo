#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""全量首页覆盖统计：对订阅里的每个站点做 load + homeContent，输出覆盖率表。

与 probe_detail.py 的区别：只看首页（更快），用来回答“到底有多少站点能用”。
真实 ext 从 sites-cache.json 读取；没有 ext 的站点按空串处理。

用法：
    python sweep_home.py            # 全部站点
    python sweep_home.py --limit 20 # 只测前 20 个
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
DEPS = ["org-json.jar", "gson.jar", "okhttp3.jar", "okio.jar", "kotlin-stdlib.jar", "asm-9.5.jar"]
GATES = ("com.github.catvod.spider.merge.A.N1#C,"
         "com.github.catvod.spider.FishCrypto#businessReady,"
         "com.github.catvod.spider.FishCrypto#k,"
         "com.github.catvod.spider.FishCrypto#l,"
         "com.github.catvod.spider.FishCrypto#n,"
         "com.github.catvod.spider.merge.A.z1#c")

SKIP = {"Local", "Push", "Market", "Cloud", "AList", "FishDrive", "FishConfig", "XPath", "AppGet"}


def site_list():
    path = Path(os.environ.get("ARMLAYER_SITES_JSON", os.path.expandvars(r"%APPDATA%\CatClawVideo\sites-cache.json")))
    items = json.loads(path.read_text(encoding="utf-8"))
    out = []
    for it in items:
        api = str(it.get("Api") or "")
        cls = api[4:] if api.startswith("csp_") else api
        if not cls:
            continue
        out.append((cls, it.get("Name") or "", it.get("Ext") or ""))
    return out


def main() -> int:
    limit = None
    if "--limit" in sys.argv:
        limit = int(sys.argv[sys.argv.index("--limit") + 1])
    sites = [s for s in site_list() if s[0] not in SKIP]
    if limit:
        sites = sites[:limit]
    java = JAVA_BRIDGE / "jre" / "bin" / "java.exe"
    cp = ";".join([str(JAVA_BRIDGE / "vendor" / "deps" / d) for d in DEPS] + [str(JAVA_BRIDGE / "bridge.jar")])
    env = dict(os.environ, **{"bridge.keepStdio": "1"})
    proc = subprocess.Popen(
        [str(java),
         "-Dcatclaw.setfields=com.github.catvod.spider.merge.A.N1#q=1",
         f"-Dcatclaw.gates={GATES}",
         f"-Darmlayer.qemu={QEMU}", f"-Darmlayer.sysroot={SYSROOT}", f"-Darmlayer.host={HOST}",
         f"-Ddata.dir={WORK / 'sweep'}", "-cp", cp, "bridge.Server"],
        cwd=str(WORK), stdin=subprocess.PIPE, stdout=subprocess.PIPE,
        stderr=subprocess.DEVNULL, text=True, encoding="utf-8", errors="replace", env=env)

    def rpc(obj, wait):
        proc.stdin.write(json.dumps(obj) + "\n")
        proc.stdin.flush()
        time.sleep(wait)
        try:
            return json.loads((proc.stdout.readline() or "{}").strip())
        except Exception:
            return {}

    time.sleep(5)
    ok = empty = fail = 0
    rows = []
    try:
        for i, (cls, name, ext) in enumerate(sites):
            site = cls.lower()
            ld = rpc({"id": 1000 + i * 3, "op": "load", "site": site, "className": cls,
                      "ext": ext, "jars": [JAR]}, 9)
            if not ld.get("ok"):
                fail += 1
                rows.append((cls, name[:14], "LOAD_FAIL", 0, str(ld.get("error"))[:36]))
                print(f"[{i+1}/{len(sites)}] {cls:16s} LOAD_FAIL {str(ld.get('error'))[:40]}", flush=True)
                continue
            home = rpc({"id": 1001 + i * 3, "op": "call", "site": site,
                        "method": "homeContent", "args": [False]}, 14).get("result") or ""
            good = "hostAdmission" not in home and len(home) > 150
            if good:
                ok += 1
            else:
                empty += 1
            rows.append((cls, name[:14], "OK" if good else "EMPTY", len(home), ""))
            print(f"[{i+1}/{len(sites)}] {cls:16s} {'OK  ' if good else 'EMPTY'} {len(home):6d}B", flush=True)
    finally:
        proc.kill()

    print("\n==== 汇总 ====")
    print(f"站点数 {len(sites)}：首页可用 {ok}，空占位 {empty}，装载失败 {fail}")
    print(f"首页可用率 {ok * 100 // max(1, len(rows))}%")
    out = Path(os.environ.get("ARMLAYER_SWEEP_OUT", str(WORK / "sweep_home.json")))
    out.write_text(json.dumps(rows, ensure_ascii=False, indent=1), encoding="utf-8")
    print("明细已写入", out)
    return 0


if __name__ == "__main__":
    sys.exit(main())
