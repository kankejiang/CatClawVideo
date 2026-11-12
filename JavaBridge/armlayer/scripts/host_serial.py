#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""宿主侧：连上 QEMU 的第二块串口（TCP 服务端），走完「握手 → 反向 ping → 把 jnihost 当 RPC 用」。

QEMU 参数 `-serial tcp:127.0.0.1:27400,server=on,wait=off` 里 **server=on** 表示 QEMU 监听、
我们连过去；`wait=off` 表示没客户端也照常开机（早于连接写出的字节会丢，所以本脚本先连再开机）。
"""
import re
import socket
import sys
import time

# 本仓老坑：Windows 控制台默认 cp936，print 一个 ❌ 就 UnicodeEncodeError 把判据本身弄丢。
try:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
except Exception:
    pass

PORT = 27400
HOST = "127.0.0.1"
t0 = time.time()


def connect():
    last = None
    while time.time() - t0 < 90:
        try:
            s = socket.create_connection((HOST, PORT), timeout=2)
            s.settimeout(1.0)
            return s
        except OSError as e:
            last = e
            time.sleep(0.2)
    raise SystemExit("连不上 QEMU 的串口 socket：%s" % last)


class Reader:
    def __init__(self, sock):
        self.s = sock
        self.buf = b""
        self.lines = []

    def pump(self, seconds):
        end = time.time() + seconds
        while time.time() < end:
            try:
                d = self.s.recv(4096)
            except socket.timeout:
                continue
            except OSError:
                return False
            if not d:
                return False
            self.buf += d
            while b"\n" in self.buf:
                ln, self.buf = self.buf.split(b"\n", 1)
                txt = ln.decode("utf-8", "replace").strip()
                if txt:
                    self.lines.append(txt)
        return True

    def wait(self, needle, seconds):
        end = time.time() + seconds
        while time.time() < end:
            if any(needle in x for x in self.lines):
                return True
            if not self.pump(0.5):
                return False
        return False


def main():
    mode = sys.argv[1] if len(sys.argv) > 1 else "full"
    s = connect()
    print("[host] %.2fs 已连上串口 socket" % (time.time() - t0), flush=True)
    r = Reader(s)
    if not r.wait("S_HELLO", 90):
        print("[host] ❌ 没收到 S_HELLO（guest 没写到 ttyAMA1？）已收=%r" % r.lines[-6:], flush=True)
        return 1
    print("[host] ✅ 单向通：收到 %s" % [x for x in r.lines if "S_HELLO" in x][0], flush=True)
    s.sendall(b"S_FROM_HOST_PING\n")
    if not r.wait("S_GOT=[S_FROM_HOST_PING]", 30):
        print("[host] ❌ 反向不通：head -1 没回读（已收=%r）" % r.lines[-6:], flush=True)
        return 2
    print("[host] ✅ 双向通：guest 读到我发的行并回显 %s"
          % [x for x in r.lines if "S_GOT" in x][0], flush=True)
    if not r.wait("S_BRIDGE", 30):
        print("[host] ❌ 桥没起来", flush=True)
        return 3
    # 次序照生产客户端 FishNative.java：它是在**等 READY 的循环里就地应答 CB**的
    # （`// 壳在 RegisterNatives 阶段就会回调 Java（实测 getFilesDir）`）。
    # 若改成「先等 READY 再应答」就是双方互等 —— jnihost.c 里那条 ★ 注释写的就是这个死锁，
    # 我上一版误踩了一次，表现为「guest 收到的原始输入 0 字节」，差点被我当成通道坏。
    if mode != "ping":
        for _ in range(30):
            s.sendall(b"R O 1\n")
            time.sleep(0.01)
    if not r.wait("READY", 40):
        print("[host] ❌ 桥里没等到 READY（已收=%r）" % r.lines[-8:], flush=True)
        return 5
    print("[host] ✅ 桥内 jnihost 已 READY：%s" % [x for x in r.lines if x.startswith("READY")][0], flush=True)
    if mode == "ping":
        return 0
    # 桥就位：按 FishNative 的行协议喂它（应答已在上面发过，这里只发调用）
    for cmd in (b"CALL spVer\n", b"CALL ssKey\n", b"CALL defCfg\n",
                b"CALL extEn 616263646566\n", b"LIST\n", b"QUIT\n"):
        s.sendall(cmd)
        time.sleep(0.15)
    r.wait("S_BRIDGE_RC", 60)
    print("[host] === 从 guest 收回 %d 行；只列应答行 ===" % len(r.lines), flush=True)
    for x in r.lines:
        if x[:2] in ("I ", "S ", "B ", "Z ", "V ") or x in ("BEGIN", "END") or x.startswith(("READY", "CB ", "ERR")):
            print("   " + x[:120], flush=True)
    got_ready = any(x.startswith("READY") for x in r.lines)
    got_ver = any(x == "I 20261109" for x in r.lines)
    # ⚠ 判据别写 `x.startswith("B ")` 就算数：**BEGIN 也是 B 开头**，
    #   上一版因此把「extEn 回了空」报成「有返回」。必须匹配 B + 十六进制串。
    got_ext = any(re.fullmatch(r"B [0-9a-f]{8,}", x) for x in r.lines)
    print("[host] READY=%s spVer=20261109=%s extEn 有返回=%s 总耗时 %.1fs"
          % (got_ready, got_ver, got_ext, time.time() - t0), flush=True)
    return 0 if (got_ready and got_ver) else 4


sys.exit(main())
