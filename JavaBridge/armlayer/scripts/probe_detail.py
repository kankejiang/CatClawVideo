#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""站点级诊断：区分「环境问题」和「站点问题」。

对每个站点：加载（带真实 ext）→ homeContent 取一个 vod_id → detailContent，
然后按返回内容归类：

    OK          有 vod_play_url（详情真的出来了）
    COOKIE      站点要求 Cookie/登录（环境没问题，缺登录态）
    NOTFOUND    站点返回 404 / 内容不存在
    EMPTY       detail 返回空串或空壳（可能是环境，也可能是站点改版）
    LOAD_FAIL   连站点都装不起来（ext 格式不对等）

用法：
    python probe_detail.py                 # 默认读 %APPDATA%/CatClawVideo/sites-cache.json
    python probe_detail.py PianDan Libvio  # 只测指定站点（Key 或类名）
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

DEFAULT_SITES = ["PianDan", "Libvio", "SeedHub", "Wogg", "KZN", "Xb6v", "Gying", "Kan360"]


def load_site_configs():
    path = Path(os.environ.get("ARMLAYER_SITES_JSON", os.path.expandvars(r"%APPDATA%\CatClawVideo\sites-cache.json")))
    if not path.exists():
        return {}
    out = {}
    for item in json.loads(path.read_text(encoding="utf-8")):
        api = str(item.get("Api") or "")
        cls = api[4:] if api.startswith("csp_") else api
        if cls:
            out[cls] = item.get("Ext") or ""
    return out


def classify(detail, home, vid=""):
    # 站点会把「需要登录态」直接写进条目 id 里（libvio_cookie / gying_set_cookie）
    if vid and "cookie" in vid.lower():
        return "COOKIE"
    if not detail:
        return "EMPTY"

    low = detail.lower()
    if any(k in detail for k in ("_cookie", "Cookie配置", "浏览器验证", "请先", "登录")):
        return "COOKIE"
    if "404" in detail or "不存在" in detail or "已失效" in detail:
        return "NOTFOUND"
    if "维护" in detail:
        return "MAINTENANCE"
    try:
        obj = json.loads(detail)
        lst = obj.get("list") or []
        if lst and (lst[0].get("vod_play_url") or ""):
            return "OK"
        if obj.get("msg"):
            return "SITE_MSG"
    except Exception:
        pass
    return "EMPTY"


def main() -> int:
    wanted = sys.argv[1:] or DEFAULT_SITES
    configs = load_site_configs()
    java = JAVA_BRIDGE / "jre" / "bin" / "java.exe"
    cp = ";".join([str(JAVA_BRIDGE / "vendor" / "deps" / d) for d in DEPS] + [str(JAVA_BRIDGE / "bridge.jar")])
    env = dict(os.environ, **{"bridge.keepStdio": "1"})
    proc = subprocess.Popen(
        [str(java),
         "-Dcatclaw.setfields=com.github.catvod.spider.merge.A.N1#q=1",
         f"-Dcatclaw.gates={GATES}",
         f"-Darmlayer.qemu={QEMU}", f"-Darmlayer.sysroot={SYSROOT}", f"-Darmlayer.host={HOST}",
         f"-Ddata.dir={WORK / 'probe'}", "-cp", cp, "bridge.Server"],
        cwd=str(WORK), stdin=subprocess.PIPE, stdout=subprocess.PIPE,
        stderr=subprocess.DEVNULL, text=True, encoding="utf-8", errors="replace", env=env)

    def rpc(obj, wait=20):
        proc.stdin.write(json.dumps(obj) + "\n")
        proc.stdin.flush()
        time.sleep(wait)
        try:
            return json.loads((proc.stdout.readline() or "{}").strip())
        except Exception:
            return {}

    time.sleep(5)
    rows = []
    try:
        for i, cls in enumerate(wanted):
            ext = configs.get(cls, "")
            site = cls.lower()
            ld = rpc({"id": 10 + i, "op": "load", "site": site, "className": cls, "ext": ext, "jars": [JAR]}, 12)
            if not ld.get("ok"):
                rows.append((cls, "-", "-", "LOAD_FAIL", str(ld.get("error"))[:40]))
                continue
            home = rpc({"id": 20 + i, "op": "call", "site": site, "method": "homeContent", "args": [False]}, 18).get("result") or ""
            vid = None
            try:
                lst = json.loads(home).get("list") or []
                if lst:
                    vid = lst[0].get("vod_id")
            except Exception:
                pass
            if not vid:
                rows.append((cls, f"{len(home)}B", "-", "NO_LIST", ""))
                continue
            det = rpc({"id": 30 + i, "op": "call", "site": site, "method": "detailContent", "args": [[vid]]}, 26).get("result") or ""
            rows.append((cls, f"{len(home)}B", vid[:22], classify(det, home, vid), det[:52]))
    finally:
        proc.kill()

    print(f"{'站点':12s} {'home':>8s} {'vod_id':24s} {'判定':12s} 摘要")
    for cls, h, v, k, extra in rows:
        print(f"{cls:12s} {h:>8s} {v:24s} {k:12s} {extra}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
