#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""恢复 QemuGuest x86_64 initrd 的 ART verifier 修复（幂等，流式重写 cpio）。

背景
----
（2026-12-18 起 `vm-assets-v2` 的 slim2 initrd 已带下列修复，无需再跑；下面记录的是 `vm-assets-v1` 原版的问题。）

`vm-assets-v1` 的 `qemu-guest-win64.zip` 里，initrd 虽然带着 x86_64 boot 组件，但：
  1) `init` 的 `CATCLAW_JVM_EXTRA` 没有 `-Ximage` / `-Xnorelocate`；
  2) `apex/com.android.art/lib64/libart.so` 的 `ClassVerifier::VerifyClass`
     仍是原版函数入口，未打「恒返验证成功」补丁。
结果：玩偶/风云等 Guard 站点的 `playerContent → ProxyOrigin.getan()` 在 ART 13 被
`VerifyError` 硬拒（同名 Drawable 寄存器冲突），所有线路都拿不到播放地址。
（`-Xverify:none` / `-Xverify:softfail` 在 ART 13 已无效，`-Xverify:none` 是当前模板里的旧写法。）

本脚本做的两件事
----------------
1. `libart.so`：
   - 确认 nterp 开关 `IsNterpSupported` / `CanRuntimeUseNterp`（vaddr 0x925c40 / 0x925c50）
     恒返 false；缺了则补上（OLLVM 字节码在 ART13 nterp 下会 SIGSEGV，需走 mterp）。
   - 把 `ClassVerifier::VerifyClass`（vaddr 0x871f40）入口改为 `mov eax,0; ret`
     （`kNoFailure`），让类按「已验证」走正常装载/JIT 路径。
     ⚠ 不能返 `kSoftFailure(1)`：软失败路径要求验证器先填好的副作用（dex cache/状态机），
     直接跳过会缺副作用且强制解释执行——实测 TCG 下玩偶 homeContent 从 17s 恶化到 >10 分钟。
2. `init`：`CATCLAW_JVM_EXTRA` 改为 `-Xnorelocate -Xcheck:jni -Ximage:<15 组件全列>`。
   `-Ximage` 必须写**无 ISA 中缀**的 `/system/framework/<name>.art`：ART 自己拼
   `x86_64/`；写成 `/system/framework/x86_64/boot.art` 会去找
   `/system/framework/x86_64/x86_64/boot.art` 而加载失败。
   镜像内已具备 15 个 `.art` 组件与 `system/framework/boot.art` 软链，脚本只改 init/libart。

配套修复（宿主侧，见提交/工作区 `CatClawVideo.Win/Services/TvBoxRuntime.cs`）
------------------------------------------------------------------------
即使 verifier 修好，夸父/玩偶壳返回的播放地址形如
`http://127.0.0.1:66xx/_catvod_owner/<owner>/proxy/play/<盘>/<文件>`；Art.java 只透传
`/proxy/play/` 前缀，带 owner 前缀会落到探活分支返回 `200 text/plain "ok"`（2 字节），
mpv 无流可播、20 秒自动换线、停在 00:00。宿主在 RewriteArtEndpoints 里剥掉
`_catvod_owner/<owner>` 前缀后，壳流服务接受 `/proxy/play/...` 并返回正常 206。
本脚本只负责 guest initrd 的 verifier/boot image 部分。

用法
----
  python Tools/initrd/restore_x86_verifier_patch.py            # 检查并修补默认 QemuGuest initrd
  python Tools/initrd/restore_x86_verifier_patch.py --check    # 只检查，不改文件
  python Tools/initrd/restore_x86_verifier_patch.py --initrd <path>
回滚：把脚本生成的 `art_initrd_x64.gz.pre-verifier.bak` 覆盖回 `art_initrd_x64.gz`
（或重新跑 `tools/fetch-assets.ps1` 取 `vm-assets-v2` 的 zip）。

注意：运行前先关闭 CatClawVideo / QEMU；Windows 上 initrd 被 QEMU 映射时无法覆盖。
"""

import argparse
import gzip
import os
import shutil
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DEFAULT_INITRD = ROOT / "QemuGuest" / "x86guest" / "art_initrd_x64.gz"

VERIFY_CLASS_VADDR = 0x871F40
NOFAIL = bytes.fromhex("b800000000c3")       # mov eax,0 (=kNoFailure); ret
OLD_SOFTFAIL = bytes.fromhex("b801000000c3") # previous local experiment: kSoftFailure(1)
RETURN_FALSE = bytes.fromhex("b800000000c3") # mov eax,0; ret
NTERP_OFF_VADDRS = (0x925C40, 0x925C50)      # IsNterpSupported / CanRuntimeUseNterp

FW = "/system/framework/"
# -Ximage 写无 ISA 中缀的 /system/framework/<name>.art（ART 自己拼 x86_64/）；
# 但 initrd 里的实际文件位于 system/framework/x86_64/<name>.art。
FW_CPIO = "system/framework/x86_64/"
IMAGES = [
    "boot.art", "boot-core-libart.art", "boot-core-icu4j.art", "boot-okhttp.art",
    "boot-bouncycastle.art", "boot-apache-xml.art", "boot-conscrypt.art",
    "boot-framework.art", "boot-ext.art", "boot-telephony-common.art",
    "boot-voip-common.art", "boot-ims-common.art",
    "boot-android.hidl.base-V1.0-java.art",
    "boot-android.hidl.manager-V1.0-java.art", "boot-android.test.base.art",
]
XIMAGE = ":".join(FW + n for n in IMAGES)
NEW_JVM_LINE = 'export CATCLAW_JVM_EXTRA="-Xnorelocate -Xcheck:jni -Ximage:' + XIMAGE + '"'
OLD_JVM_PREFIX = 'export CATCLAW_JVM_EXTRA="'
INIT = "init"
LIBART = "apex/com.android.art/lib64/libart.so"


def parse_header(hdr: bytes):
    if hdr[:6] not in (b"070701", b"070702"):
        raise ValueError("not a newc cpio header: %r" % hdr[:16])
    return [int(hdr[6 + i * 8:6 + (i + 1) * 8], 16) for i in range(13)]


def vaddr_to_off(data: bytes, vaddr: int):
    if data[:4] != b"\x7fELF" or data[4] != 2:
        raise ValueError("libart is not a 64-bit ELF")
    e_phoff = int.from_bytes(data[0x20:0x28], "little")
    e_phentsize = int.from_bytes(data[0x36:0x38], "little")
    e_phnum = int.from_bytes(data[0x38:0x3A], "little")
    for i in range(e_phnum):
        p = e_phoff + i * e_phentsize
        if int.from_bytes(data[p:p + 4], "little") == 1:  # PT_LOAD
            po = int.from_bytes(data[p + 8:p + 16], "little")
            pv = int.from_bytes(data[p + 16:p + 24], "little")
            pf = int.from_bytes(data[p + 32:p + 40], "little")
            if pv <= vaddr < pv + pf:
                return po + (vaddr - pv)
    return None


def scan(initrd: Path, read_data: bool):
    """扫描 cpio：校验必需条目，可选读出 init / libart 内容。"""
    required = {FW_CPIO + n for n in IMAGES} | {LIBART, INIT, "system/framework/boot.art"}
    found = {}
    data = {}
    count = 0
    with gzip.open(initrd, "rb") as f:
        while True:
            hdr = f.read(110)
            if not hdr:
                break
            if len(hdr) < 110:
                raise ValueError("truncated cpio header")
            vals = parse_header(hdr)
            size, namesize = vals[6], vals[11]
            name_raw = f.read(namesize)
            name = name_raw.rstrip(b"\0").decode("utf-8", "replace")
            f.read((-(110 + namesize)) % 4)
            if name == "TRAILER!!!":
                break
            count += 1
            if name in required:
                found[name] = size
                if read_data and name in (INIT, LIBART):
                    data[name] = f.read(size)
                    f.read((-size) % 4)
                    continue
            f.seek(size, 1)
            f.read((-size) % 4)
    missing = sorted(required - set(found))
    if missing:
        raise SystemExit("initrd 缺必需条目: " + ", ".join(missing))
    zero = [n for n in (FW_CPIO + x for x in IMAGES) if found[n] == 0]
    if zero:
        raise SystemExit("initrd 的 boot 组件是空文件: " + ", ".join(zero))
    return count, found, data


def patch_libart(data: bytes, apply: bool):
    buf = bytearray(data)
    report = {"nterp": [], "verify_before": None, "verify_after": None, "verify_off": None}
    for va in NTERP_OFF_VADDRS:
        off = vaddr_to_off(buf, va)
        if off is None:
            raise ValueError("nterp 开关 %#x 未落在任何 PT_LOAD" % va)
        before = bytes(buf[off:off + 6])
        if before != RETURN_FALSE:
            report["nterp"].append((va, off, before.hex()))
            if apply:
                buf[off:off + 6] = RETURN_FALSE
    off = vaddr_to_off(buf, VERIFY_CLASS_VADDR)
    if off is None:
        raise ValueError("VerifyClass vaddr %#x 未落在任何 PT_LOAD" % VERIFY_CLASS_VADDR)
    before = bytes(buf[off:off + 6])
    report["verify_before"] = before.hex()
    report["verify_off"] = off
    if before == NOFAIL:
        report["verify_after"] = before.hex()
        return (bytes(buf) if apply else data), report
    if before == OLD_SOFTFAIL or before[:3] == b"\x55\x41\x57":
        if apply:
            buf[off:off + 6] = NOFAIL
        report["verify_after"] = NOFAIL.hex()
        return (bytes(buf) if apply else data), report
    raise ValueError("VerifyClass 入口字节不认识: %s @ %#x" % (before.hex(), off))


def patch_init(data: bytes, apply: bool):
    text = data.decode("utf-8")
    lines = text.splitlines(keepends=True)
    hit = [i for i, line in enumerate(lines) if line.startswith(OLD_JVM_PREFIX)]
    if len(hit) != 1:
        raise ValueError("期望恰有 1 行 CATCLAW_JVM_EXTRA，实际 %d" % len(hit))
    i = hit[0]
    old = lines[i].rstrip("\r\n")
    changed = old != NEW_JVM_LINE
    if changed and apply:
        eol = "\r\n" if lines[i].endswith("\r\n") else "\n"
        lines[i] = NEW_JVM_LINE + eol
        data = "".join(lines).encode("utf-8")
    return data, {"changed": changed, "old": old}


def rewrite(src: Path, dst: Path, modify: bool):
    t0 = time.time()
    count = 0
    libart_rep = None
    init_rep = None
    with gzip.open(src, "rb") as fi, gzip.open(dst, "wb", compresslevel=1) as fo:
        while True:
            hdr = fi.read(110)
            if not hdr:
                break
            if len(hdr) < 110:
                raise ValueError("truncated header")
            vals = parse_header(hdr)
            size, namesize = vals[6], vals[11]
            name_raw = fi.read(namesize)
            name = name_raw.rstrip(b"\0").decode("utf-8", "replace")
            hpad_bytes = fi.read((-(110 + namesize)) % 4)
            if name == "TRAILER!!!":
                fo.write(hdr + name_raw + hpad_bytes + fi.read())
                break
            count += 1
            if name in (INIT, LIBART):
                data = fi.read(size)
                dpad = fi.read((-size) % 4)
                if name == INIT:
                    data, init_rep = patch_init(data, modify)
                else:
                    data, libart_rep = patch_libart(data, modify)
                new_size = len(data)
                new_hdr = hdr[:54] + ("%08x" % new_size).encode("ascii") + hdr[62:]
                fo.write(new_hdr + name_raw + hpad_bytes + data + b"\0" * ((-new_size) % 4))
                if dpad != b"\0" * len(dpad):
                    pass  # original padding ignored; zero padding is canonical
            else:
                fo.write(hdr + name_raw + hpad_bytes)
                remaining = size
                while remaining > 0:
                    chunk = fi.read(min(remaining, 4 * 1024 * 1024))
                    if not chunk:
                        raise ValueError("unexpected EOF in %s" % name)
                    fo.write(chunk)
                    remaining -= len(chunk)
                fo.write(fi.read((-size) % 4))
    return count, time.time() - t0, init_rep, libart_rep


def main():
    ap = argparse.ArgumentParser(description="恢复 QemuGuest initrd 的 ART verifier/boot image 修复")
    ap.add_argument("--initrd", default=str(DEFAULT_INITRD), help="art_initrd_x64.gz 路径")
    ap.add_argument("--check", action="store_true", help="只检查，不写入")
    ap.add_argument("--no-backup", action="store_true", help="不生成 .pre-verifier.bak 备份")
    args = ap.parse_args()
    src = Path(args.initrd)
    if not src.is_file():
        raise SystemExit("找不到 initrd: %s" % src)

    count, found, data = scan(src, read_data=True)
    print("initrd: %s (%d bytes, %d entries)" % (src, src.stat().st_size, count))
    print("  boot 组件: %d/%d；x86_64 boot.art=%d B" % (
        sum(1 for n in IMAGES if found[FW_CPIO + n] > 0), len(IMAGES), found[FW_CPIO + "boot.art"]))
    _, libart_rep = patch_libart(data[LIBART], apply=False)
    _, init_rep = patch_init(data[INIT], apply=False)
    print("  libart: nterp=%s VerifyClass @ %#x: %s -> %s" % (
        ("未禁用 %s" % libart_rep["nterp"]) if libart_rep["nterp"] else "已禁用",
        libart_rep["verify_off"], libart_rep["verify_before"], libart_rep["verify_after"]))
    print("  init: JVM_EXTRA %s" % (
        "已是 -Xnorelocate/-Xcheck:jni/-Ximage" if not init_rep["changed"]
        else "缺少修复（当前: %s）" % init_rep["old"][:110]))
    ok = (not libart_rep["nterp"]) and libart_rep["verify_before"] == NOFAIL.hex() and not init_rep["changed"]
    if args.check:
        print("CHECK:", "OK" if ok else "NEEDS-PATCH")
        sys.exit(0 if ok else 1)
    if ok:
        print("已经修补，无需改动。")
        return

    bak = src.with_name(src.name + ".pre-verifier.bak")
    if not args.no_backup and not bak.exists():
        shutil.copy2(src, bak)
        print("backup:", bak)
    tmp = src.with_name(src.name + ".new")
    if tmp.exists():
        tmp.unlink()
    n, secs, init_rep2, libart_rep2 = rewrite(src, tmp, modify=True)
    # 写入前重新扫描产物，确认两类条目都已到位
    _, _, data2 = scan(tmp, read_data=True)
    _, libart_ok = patch_libart(data2[LIBART], apply=False)
    _, init_ok = patch_init(data2[INIT], apply=False)
    if libart_ok["verify_before"] != NOFAIL.hex() or libart_ok["nterp"] or init_ok["changed"]:
        tmp.unlink(missing_ok=True)
        raise SystemExit("自检失败，未替换原 initrd")
    os.replace(tmp, src)
    print("rewrote %d entries in %.1fs; installed: %d bytes" % (n, secs, src.stat().st_size))
    print("  libart VerifyClass: %s -> %s" % (libart_rep2["verify_before"], libart_rep2["verify_after"]))
    print("  init JVM_EXTRA updated: %s" % init_rep2["changed"])
    print("DONE")


if __name__ == "__main__":
    main()
