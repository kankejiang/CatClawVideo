#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""宿主侧常驻 RPC 客户端原型：起 QEMU（第二块串口当通道）+ 走 jnihost 行协议。

这一步**不是**最终实现（最终在 Java 的 ArmLayer/FishNative 里），
目的是先把「Windows 上、无 WSL、只靠 qemu-system-aarch64 + 第二块串口」
这条路的三个判据量出来：

  1) 起得来：qemu 进程活着，串口在 2.5s 内连上
  2) 通道通：收到 guest 的 RPC_GUEST_READY，并能下发 CALL 拿到 READY methods=44
  3) 结果一致：CALL extEn 回的密文与 Linux qemu-user 基线逐字节相同

窗口串口注意：本脚本**不用 -nographic**（它会把显式 -serial 挤成第一块），
而是显式 standio + 两块 chardev。
"""
import os
import re
import socket
import subprocess
import sys
import threading
import time

try:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
except Exception:
    pass

WORK = r"D:\Code\CatClawVideo\.zwork\armmini"
QG = r"D:\Code\CatClawVideo\CatClawVideo.Maui\QemuGuest"
QEMU = os.path.join(WORK, "wq", "qemu-system-aarch64.exe")
KERNEL = os.path.join(WORK, "vmlinuz-virt")
INITRD = os.path.join(WORK, "arm_rpc.cpio.gz")
PORT = 27411


def main():
    env = dict(os.environ)
    env["PATH"] = QG + os.pathsep + env.get("PATH", "")
    if not os.path.isfile(INITRD):
        print("缺 initrd:", INITRD)
        return 2
    log = open(os.path.join(WORK, "host_rpc_qemu.log"), "wb")
    args = [
        QEMU,
        "-machine", "virt", "-cpu", "max", "-m", "512", "-smp", "2",
        "-no-reboot", "-display", "none",
        "-kernel", KERNEL, "-initrd", INITRD,
        "-append", "console=ttyAMA0 rdinit=/init panic=-1",
        "-chardev", "file,id=cons,path=" + os.path.join(WORK, "host_rpc_console.log"),
        "-serial", "chardev:cons",
        "-chardev", "socket,id=rpc,host=127.0.0.1,port=%d,server=on,wait=off" % PORT,
        "-serial", "chardev:rpc",
    ]
    t0 = time.time()
    p = subprocess.Popen(args, stdout=log, stderr=log, env=env)
    print("[host] qemu pid=%d 已启动" % p.pid, flush=True)

    s = None
    while time.time() - t0 < 60:
        try:
            s = socket.create_connection(("127.0.0.1", PORT), timeout=2)
            break
        except OSError:
            time.sleep(0.15)
    if s is None:
        print("[host] ❌ 连不上串口 socket")
        p.kill()
        return 3
    t_conn = time.time() - t0
    print("[host] %.2fs 串口已连上" % t_conn, flush=True)

    buf = b""
    lines = []

    def pump(seconds):
        nonlocal buf
        end = time.time() + seconds
        while time.time() < end:
            try:
                d = s.recv(65536)
            except socket.timeout:
                continue
            except OSError:
                return False
            if not d:
                return False
            buf += d
            while b"\n" in buf:
                ln, buf = buf.split(b"\n", 1)
                t = ln.decode("utf-8", "replace").rstrip("\r")
                if t.strip():
                    lines.append(t)
        return True

    def send(x):
        s.sendall((x + "\n").encode())

    # 1) 判据不是 RPC_GUEST_READY（那行打在 ttyAMA0 控制台，不在 RPC 通道上）；
    #    真正的信号是 **jnihost 开始要回调**（CB ...）：说明内核起完、init 跑完、jnihost 已 dlopen so。
    ok = False
    end = time.time() + 90
    cbs = 0
    while time.time() < end:
        pump(0.5)
        for x in lines:
            if x.startswith("CB "):
                cbs += 1
                # getFilesDir 要一个"对象"句柄：回 R O <javaId> 才算数（R N 会让壳拿 null）
                send("R O 1")
        if any(x.startswith("READY methods=") for x in lines):
            ok = True
            break
        if cbs > 200:
            break
    t_ready = time.time() - t0
    if not ok:
        print("[host] ❌ 没等到 READY（收到 %d 条 CB），已收 %r" % (cbs, lines[-6:]))
        p.kill()
        return 4
    print("[host] ✅ %.2fs guest 起好且 jnihost 已就绪（期间 %d 条 CB）" % (t_ready, cbs), flush=True)

    t_jh = t_ready
    got_ready = True

    # 3) 调几个有代表性的方法，看结果是否与 qemu-user 基线一致
    results = {}
    # 判据说明（2026-11-13）：extEn 用 AES 且每次随机 IV，**密文每次都不一样** ——
    # 所以"与基线逐字节相同"对 extEn 不成立（旧报告据此下结论是错的判据）。
    # 真正可比的等价性是 **往返**：extEn(明文) → 拿回密文 → extDe(密文) 必须还原出原文。
    for cmd in ("CALL spVer", "CALL defCfg",
                "CALL extEn 616263646566", "CALL extEn 616263646566",
                "CALL extDe 616263646566"):
        before = len(lines)
        send(cmd)
        end = time.time() + 25
        while time.time() < end:
            pump(0.4)
            if len(lines) > before and "END" in "\n".join(lines[before:]):
                break
        chunk = lines[before:]
        results[cmd] = chunk
        print("[host]   %-28s → %r" % (cmd, [x[:70] for x in chunk[:6]]), flush=True)

    # === 往返等价性：extEn 两次看是否随机，再把密文喂 extDe ===
    ens = []
    for chunk in results.values():
        for x in chunk:
            if re.fullmatch(r"B [0-9a-f]{16,}", x):
                ens.append(x[2:])
    if len(ens) >= 2:
        print("[host] extEn 两次相同=%s（False 说明带随机 IV，逐字节比对不适用）" % (ens[0] == ens[1]))
    if ens:
        cipher_hex = ens[0]
        # jnihost 的 CALL 参数是 hex(UTF-8)，所以要把密文的 **base64 文本** 再 hex 一次
        try:
            import binascii
            cipher_txt = binascii.unhexlify(cipher_hex).decode("utf-8", "replace")
        except Exception:
            cipher_txt = ""
        print("[host] extEn 返回文本 = %r" % cipher_txt)
        if cipher_txt:
            before = len(lines)
            send("CALL extDe " + binascii.hexlify(cipher_txt.encode()).decode())
            end = time.time() + 25
            while time.time() < end:
                pump(0.4)
                if len(lines) > before and "END" in "\n".join(lines[before:]):
                    break
            chunk = lines[before:]
            print("[host] 往返 extDe(密文) → %r" % [x[:80] for x in chunk[:4]], flush=True)
            back = [x for x in chunk if x.startswith("S ") or x.startswith("B ")]
            print("[host] 往返还原出abc def=%s" % (any("616263646566" in (b or "") for b in back) or
                                                 any("abcdef" in (b or "") for b in back)))

    send("QUIT")
    time.sleep(0.6)
    p.kill()
    try:
        p.wait(5)
    except Exception:
        pass
    print("[host] == 汇总 ==")
    print("  连上 %.2fs | guest 起好 %.2fs | jnihost 就绪 %.2fs" % (t_conn, t_ready, t_jh))
    spver = [x for c in results.values() for x in c if x.startswith("I ")]
    ext_en = [x for c in results.values() for x in c if re.fullmatch(r"B [0-9a-f]{8,}", x)]
    print("  有 I 值=%s | 有 B 值=%s" % (bool(spver), bool(ext_en)))
    return 0


sys.exit(main())
