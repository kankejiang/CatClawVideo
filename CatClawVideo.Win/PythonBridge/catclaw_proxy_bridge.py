# -*- coding: utf-8 -*-
"""Loopback proxy used by TVBox python spiders on Windows.

Android provides com.github.catvod.Proxy through the Pyramid/Chaquopy host.
On Windows we run CPython ourselves, so base/spider.getProxyUrl() needs a real
local HTTP endpoint for localProxy() results (usually ad-filtered M3U8).
"""
import json
import threading
import urllib.parse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

_spider = None
_port = 0
_server = None
_cache = {}


def set_spider(spider):
    global _spider
    _spider = spider


def get_url(local=True):
    return "http://127.0.0.1:%d/proxy" % _port


def get_port():
    return _port


def start():
    global _server, _port
    if _server is not None:
        return _port
    server = ThreadingHTTPServer(("127.0.0.1", 0), _Handler)
    server.daemon_threads = True
    _server = server
    _port = server.server_address[1]
    thread = threading.Thread(target=server.serve_forever, name="python-proxy", daemon=True)
    thread.start()
    return _port


class _Handler(BaseHTTPRequestHandler):
    def log_message(self, fmt, *args):
        return

    def _send(self, status, content_type, body):
        if isinstance(body, str):
            body = body.encode("utf-8")
        if body is None:
            body = b""
        self.send_response(int(status))
        if content_type:
            self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        try:
            self.wfile.write(body)
        except Exception:
            pass

    def do_GET(self):
        parsed = urllib.parse.urlparse(self.path)
        query = urllib.parse.parse_qs(parsed.query)
        if parsed.path == "/proxy":
            params = {key: values[-1] for key, values in query.items() if values}
            if _spider is None or not hasattr(_spider, "localProxy"):
                self._send(500, "text/plain; charset=utf-8", "Python spider not loaded")
                return
            try:
                result = _spider.localProxy(params)
            except Exception as exc:
                self._send(502, "text/plain; charset=utf-8", "localProxy failed: %s" % exc)
                return
            if isinstance(result, (list, tuple)) and len(result) >= 3:
                self._send(result[0], result[1], result[2])
            else:
                self._send(200, "text/plain; charset=utf-8", result or "")
            return
        if parsed.path == "/cache":
            action = (query.get("do") or [""])[0]
            key = (query.get("key") or [""])[0]
            if action == "get":
                value = _cache.get(key, "")
                self._send(200, "text/plain; charset=utf-8", value)
            elif action == "del":
                _cache.pop(key, None)
                self._send(200, "text/plain; charset=utf-8", "succeed")
            else:
                self._send(200, "text/plain; charset=utf-8", "succeed")
            return
        self._send(404, "text/plain; charset=utf-8", "not found")

    def do_POST(self):
        parsed = urllib.parse.urlparse(self.path)
        query = urllib.parse.parse_qs(parsed.query)
        length = int(self.headers.get("Content-Length") or 0)
        body = self.rfile.read(length).decode("utf-8", "ignore") if length else ""
        if parsed.path == "/cache" and (query.get("do") or [""])[0] == "set":
            key = (query.get("key") or [""])[0]
            form = urllib.parse.parse_qs(body)
            value = (form.get("value") or [""])[0]
            _cache[key] = value
            self._send(200, "text/plain; charset=utf-8", "succeed")
            return
        self._send(404, "text/plain; charset=utf-8", "not found")
