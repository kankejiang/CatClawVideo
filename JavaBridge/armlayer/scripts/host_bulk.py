#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""宿主侧：把 arm64 .so 经**第二块串口**投进 guest，量吞吐/完整性，再量常驻后的每次调用延迟。

补的是 win_rpc_probe.py 没覆盖的两件事：
  1) 生产上 .so 是按每个 jar 运行时解出来的，initrd 不可能预先烤进去 ⇒ 必须有一条投递路径；
  2) 之前所有耗时数都含「起一次 jnihost」（Windows 上 ~2s），而生产是常驻进程 ⇒
     真正决定架构的是**常驻之后每次调用**的边际延迟，这个数还没人量过。
"""
import binascii
import hashlib
import os
import re
import select
import socket
import sys
import time

try:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
except Exception:
    pass

PORT = int(sys.argv[1]) if len(sys.argv) > 1 else 27411   # 与对方探针的口错开，可同时跑
READY = sys.argv[2] if len(sys.argv) > 2 else "BULK_GUEST_READY"  # 换传输时只换握手前缀，驱动其余部分完全复用
SO = r"D:\Code\CatClawVideo\.zwork\armmini\FishGuard-v8.so"
NCALL = 20            # 常驻后连打多少次，用来取边际延迟


class Reader:
    def __init__(self, s, on_cb=None):
        self.s = s
        self.on_cb = on_cb
        self.buf = b""
        self.lines = []

    def pump(self, sec):
        """读**一次**就返回；截止时间由调用方（wait）掌握。

        ⚠ 第一版在这里循环 select 直到 sec 窗口耗尽才返回 —— 于是哪怕数据 1ms 就到了，
        每次调用也被自己垫满 200ms。实测两种传输（pl011 / virtio-net TCP）都报 204ms/次、
        burst 20 次总共也恰好 204ms，正是这个假象的指纹（停顿次数 = 往返次数，与传输无关）。
        差点据此判「轻量 ARM 层每次调用 200ms 不可用」。
        """
        try:
            rr, _, _ = select.select([self.s], [], [], sec)
        except OSError:
            return False
        if not rr:
            return True                      # 只是超时，连接还在
        try:
            d = self.s.recv(65536)
        except OSError:
            return False
        if not d:
            return False
        self.buf += d
        while b"\n" in self.buf:
            ln, self.buf = self.buf.split(b"\n", 1)
            t = ln.decode("utf-8", "replace").strip()
            if t:
                self.lines.append(t)
                # ★ CB 必须**随时**应答，不能只在等 READY 那一段答：
                #   壳在后续调用里也会反向回调（实测某轮 7 条 CB，落在 READY 之后的没人答
                #   ⇒ jnihost 阻塞 ⇒ extEn 看起来「没回密文」，其实是驱动自己漏答）。
                if t.startswith("CB ") and self.on_cb:
                    self.on_cb("R O 1")
        return True

    def wait(self, pred, sec, start=0):
        end = time.time() + sec
        while time.time() < end:
            for x in self.lines[start:]:
                if pred(x):
                    return x
            if not self.pump(0.2):
                return None
        return None


def main():
    raw = open(SO, "rb").read()
    sha = hashlib.sha256(raw).hexdigest()
    print("[host] 待投递 %s：%d B，sha256=%s"
          % (os.path.basename(SO), len(raw), sha[:16]), flush=True)

    t0 = time.time()
    s = None
    if len(sys.argv) > 3 and sys.argv[3] == "listen":
        # TCP 版：guest 主动回连（slirp 把 10.0.2.2 映射到宿主 loopback），所以宿主**监听**
        srv = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        srv.bind(("127.0.0.1", PORT))
        srv.listen(1)
        srv.settimeout(120)
        print("[host] 监听 127.0.0.1:%d，等 guest 回连…" % PORT, flush=True)
        s, addr = srv.accept()
        s.settimeout(None)
        s.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        print("[host] guest 已回连（%s:%d）" % addr, flush=True)
    else:
        while time.time() - t0 < 90:
            try:
                s = socket.create_connection(("127.0.0.1", PORT), timeout=2)
                s.settimeout(None)      # 连接限时 2s，连上之后**阻塞**：读靠 select 限时
                s.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
                break
            except OSError:
                time.sleep(0.2)
    if s is None:
        print("[host] ❌ 连不上串口 socket", flush=True)
        return 1
    send = lambda x: s.sendall((x + "\n").encode())
    r = Reader(s, on_cb=send)

    if not r.wait(lambda x: x.startswith(READY), 90):
        print("[host] ❌ 没收到 guest 握手（已收 %r）" % r.lines[-5:], flush=True)
        return 2
    print("[host] ✅ %.2fs guest 就绪：%s" % (time.time() - t0, r.lines[-1]), flush=True)

    send("PING")
    if not r.wait(lambda x: x == "PONG", 10):
        print("[host] ❌ PING 无 PONG", flush=True)
        return 3

    # ── 投递：长度前缀 + 裸二进制（不走 base64，省 33% 膨胀，也避开 shell 逐字节 read）──
    mark = len(r.lines)
    ts = time.time()
    send("PUTSO FishGuard-v8.so %d" % len(raw))
    for i in range(0, len(raw), 65536):
        s.sendall(raw[i:i + 65536])
    # 发完就停手等回执：guest 的 head -c 可能多读进自己缓冲，只有在飞字节为 0 才安全
    ok = r.wait(lambda x: x.startswith("PUTSO_OK"), 180, mark)
    dt = time.time() - ts
    if not ok:
        print("[host] ❌ 没收到 PUTSO_OK（已收 %r）" % r.lines[-5:], flush=True)
        return 4
    print("[host] 投递回执：%s" % ok, flush=True)
    m = dict(kv.split("=", 1) for kv in ok.split() if "=" in kv)
    good_sha = m.get("sha") == sha
    good_sz = m.get("bytes") == str(len(raw))
    print("[host] %s 完整性：字节 %s/%s，sha256 %s"
          % ("✅" if (good_sha and good_sz) else "❌", m.get("bytes"), len(raw),
             "一致" if good_sha else "不一致(%s)" % m.get("sha", "")[:16]), flush=True)
    print("[host] ⏱ 投递 %d B（裸二进制）：宿主墙钟 %.2fs ⇒ **%.2f MB/s**"
          % (len(raw), dt, len(raw) / dt / 1e6), flush=True)
    print("[host]    guest 自报解码+落盘 dt=%s s（含 base64 -d 与 sha256sum）" % m.get("dt"), flush=True)
    if not (good_sha and good_sz):
        return 5

    # ── 起 jnihost（常驻），之后宿主直接说 jnihost 行协议 ──
    mark = len(r.lines)
    tj = time.time()
    send("RUNJH FishGuard-v8.so")
    cbs = 0
    ready = None
    end = time.time() + 120
    while time.time() < end:
        r.pump(0.3)
        for x in r.lines[mark:]:
            if x.startswith("CB "):
                cbs += 1
                send("R O 1")
        ready = next((x for x in r.lines[mark:] if x.startswith("READY methods=")), None)
        if ready:
            break
    if not ready:
        print("[host] ❌ 投递后 jnihost 没 READY（CB=%d，已收 %r）" % (cbs, r.lines[-6:]), flush=True)
        return 6
    print("[host] ✅ 用**投递进来的** .so 起 jnihost：%s（%.2fs，期间 %d 条 CB）"
          % (ready, time.time() - tj, cbs), flush=True)

    # ── 常驻后的边际延迟：连打 NCALL 次 spVer ──
    lat = []
    for i in range(NCALL):
        mark = len(r.lines)
        t = time.perf_counter()
        send("CALL spVer")
        got = r.wait(lambda x: x == "END", 20, mark)
        lat.append((time.perf_counter() - t) * 1000)
        if got is None:
            print("[host] ❌ 第 %d 次 CALL 无 END" % i, flush=True)
            return 7
    lat_sorted = sorted(lat)
    vals = [x for x in r.lines if x == "I 20261109"]
    print("[host] ⏱ 常驻后 %d 次 CALL spVer：中位 **%.1f ms**，最小 %.1f，最大 %.1f，p90 %.1f"
          % (NCALL, lat_sorted[len(lat) // 2], lat_sorted[0], lat_sorted[-1],
             lat_sorted[int(len(lat) * 0.9)]), flush=True)
    print("[host]    返回值核对：I 20261109 出现 %d 次（应 ≥%d）" % (len(vals), NCALL), flush=True)

    # ── 判别实验：连发 NCALL 次**不等回执**，量总耗时 ──
    # 若 burst 总耗时 ≈ 单次×N，则 204ms 是真实的每次调用成本；
    # 若 burst 总耗时远小于 N×204ms，则那 204ms 是「一问一答」的节拍造成的
    # （典型嫌疑：Windows 200ms 延迟 ACK /  Nagle，或 guest 空闲唤醒），不是计算成本。
    mark = len(r.lines)
    tb = time.perf_counter()
    for i in range(NCALL):
        send("CALL spVer")
    ends = 0
    endt = time.time() + 30
    while ends < NCALL and time.time() < endt:
        r.pump(0.2)
        ends = sum(1 for x in r.lines[mark:] if x == "END")
    burst = (time.perf_counter() - tb) * 1000
    print("[host] ⏱ burst %d 次连发：总 %.1f ms ⇒ 摊到每次 **%.1f ms**（收到 %d 个 END）"
          % (NCALL, burst, burst / NCALL, ends), flush=True)
    print("[host]    判读：一问一答中位 %.1f ms vs burst 摊薄 %.1f ms ⇒ %s"
          % (lat_sorted[len(lat) // 2], burst / NCALL,
             "两者同量级，延迟是真实每次成本" if burst / NCALL > lat_sorted[len(lat) // 2] * 0.5
             else "一问一答明显更慢，差额来自往返节拍而非计算"), flush=True)

    # ── 正确性：defCfg → extEn → extDe 往返（extEn 随机 IV，只能比往返）──
    send("CALL defCfg")
    r.wait(lambda x: x.startswith("S {"), 20, len(r.lines))
    mark = len(r.lines)
    send("CALL extEn " + binascii.hexlify(b"abcdef").decode())
    r.wait(lambda x: x == "END", 20, mark)
    cipher = next((x[2:] for x in r.lines[mark:] if re.fullmatch(r"B [0-9a-f]{8,}", x)), None)
    if not cipher:
        print("[host] ❌ extEn 没回密文（已收 %r）" % r.lines[mark:][:8], flush=True)
        return 8
    txt = bytes.fromhex(cipher).decode("utf-8", "replace")
    mark = len(r.lines)
    send("CALL extDe " + binascii.hexlify(txt.encode()).decode())
    r.wait(lambda x: x == "END", 20, mark)
    plain = next((x[2:] for x in r.lines[mark:] if re.fullmatch(r"B [0-9a-f]+", x)), None)
    print("[host] %s 往返：extEn→extDe 得 %s（期望 616263646566=abcdef）"
          % ("✅" if plain == "616263646566" else "❌", plain), flush=True)
    send("QUIT")
    time.sleep(0.5)
    print("[host] 全程 %.1fs" % (time.time() - t0), flush=True)
    return 0 if plain == "616263646566" else 9


sys.exit(main())
