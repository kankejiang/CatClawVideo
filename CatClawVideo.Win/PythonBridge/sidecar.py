# -*- coding: utf-8 -*-
"""Windows Python spider sidecar.

TVBox python sources are ordinary modules using base.spider.Spider. The host
starts one process per site and talks JSON-lines on stdin/stdout. This avoids
needing the Android Chaquopy bridge and also works when the selected runtime is
the Android VM (Python does not need ART).
"""
import argparse
import hashlib
import json
import os
import sys
import traceback
from urllib.request import Request, urlopen
import catclaw_proxy_bridge

PROTO = sys.stdout
sys.stdout = sys.stderr
sys.dont_write_bytecode = True

BRIDGE_DIR = os.path.dirname(os.path.abspath(__file__))


def emit(payload):
    PROTO.write(json.dumps(payload, ensure_ascii=False) + "\n")
    PROTO.flush()


def log(message):
    try:
        print("[python-bridge] " + str(message), file=sys.stderr, flush=True)
    except Exception:
        pass


def download_source(url, cache_dir):
    if not url:
        raise ValueError("Python 源地址为空")
    if os.path.isfile(url):
        return url
    if not (url.startswith("http://") or url.startswith("https://")):
        raise ValueError("Python 源不是绝对地址：" + url)
    os.makedirs(cache_dir, exist_ok=True)
    digest = hashlib.sha256(url.encode("utf-8")).hexdigest()[:16]
    suffix = ".py"
    name = os.path.basename(url.split("?", 1)[0])
    if name.lower().endswith((".py", ".pyd", ".pyw")):
        suffix = os.path.splitext(name)[1] or ".py"
    target = os.path.join(cache_dir, digest + suffix)
    request = Request(url, headers={"User-Agent": "okhttp/4.x", "Accept": "*/*"})
    with urlopen(request, timeout=30) as response:
        body = response.read()
    if body.lstrip().startswith(b"<"):
        raise ValueError("Python 源返回了网页而不是脚本")
    with open(target, "wb") as handle:
        handle.write(body)
    return target


def json_text(value):
    if isinstance(value, str):
        return value
    return json.dumps(value, ensure_ascii=False)


class SpiderBridge:
    def __init__(self, bridge_dir, cache_dir):
        self.bridge_dir = bridge_dir
        self.cache_dir = cache_dir
        vendor = os.path.join(bridge_dir, "vendor")
        for path in (vendor, bridge_dir):
            if path not in sys.path:
                sys.path.insert(0, path)
        import app  # noqa: E402
        self.app = app
        self.spider = None
        self.source = ""

    def load(self, source, ext):
        path = download_source(source, self.cache_dir)
        # one process serves one source; reset the module-level caches so a
        # re-init after a source refresh does not keep the old Spider object.
        try:
            self.app.gParam["SpiderList"].clear()
            self.app.gParam["SpiderPath"].clear()
            self.app.gParam["SpiderParam"].clear()
        except Exception:
            pass
        self.spider = self.app.loadFromDisk(path)
        catclaw_proxy_bridge.set_spider(self.spider)
        self.app.init(self.spider, ext or "")
        self.source = source
        log("loaded " + path)
        return True

    def invoke(self, method, args):
        if self.spider is None:
            raise RuntimeError("Python spider 尚未初始化")
        if method == "homeContent":
            return self.app.homeContent(self.spider, bool(args[0]) if args else True)
        if method == "homeVideoContent":
            return self.app.homeVideoContent(self.spider)
        if method == "categoryContent":
            extend = json_text(args[3]) if len(args) > 3 else "{}"
            return self.app.categoryContent(self.spider, args[0], args[1], args[2], extend)
        if method == "detailContent":
            ids = args[0] if args else []
            return self.app.detailContent(self.spider, json_text(ids))
        if method == "playerContent":
            vip = args[2] if len(args) > 2 else []
            return self.app.playerContent(self.spider, args[0], args[1], json_text(vip))
        if method == "searchContent":
            return self.app.searchContent(self.spider, args[0], args[1])
        if method == "liveContent":
            return self.app.liveContent(self.spider, args[0])
        if method == "action":
            result = self.spider.action(args[0] if args else "")
            return result if isinstance(result, str) else json.dumps(result, ensure_ascii=False)
        if method == "destroy":
            self.app.destroy(self.spider)
            self.spider = None
            return ""
        raise ValueError("不支持的 Python 方法：" + method)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--bridge-dir", default=BRIDGE_DIR)
    parser.add_argument("--cache-dir", default=os.path.join(BRIDGE_DIR, "cache"))
    args = parser.parse_args()
    catclaw_proxy_bridge.start()
    try:
        bridge = SpiderBridge(os.path.abspath(args.bridge_dir), os.path.abspath(args.cache_dir))
    except Exception as exc:
        emit({"ok": False, "error": "Python 运行时初始化失败：" + str(exc)})
        log(traceback.format_exc())
        return 2
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        request_id = None
        try:
            request = json.loads(line)
            request_id = request.get("id")
            method = request.get("method") or ""
            params = request.get("args") or []
            if method == "init":
                result = bridge.load(params[0] if params else "", params[1] if len(params) > 1 else "")
            elif method == "ping":
                result = True
            else:
                result = bridge.invoke(method, params)
            emit({"id": request_id, "ok": True, "result": result})
        except Exception as exc:
            log(traceback.format_exc())
            emit({"id": request_id, "ok": False, "error": str(exc)})
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
