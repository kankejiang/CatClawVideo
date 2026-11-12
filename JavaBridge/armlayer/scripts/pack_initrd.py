#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""把「guest 根文件系统」打成 gzip cpio(newc) initramfs。

为什么自己写：**构建机是 Windows**，上面既没有 GNU cpio，也**造不出符号链接和设备节点**。
所以两种输入模式，产出的未压缩归档**逐字节相同**（同排序、同 inode 序列、mtime 恒 0）：
  --tree DIR        铺一棵暂存树（Linux 构建位；已在 108 上与 GNU cpio 逐条对照过：
                    同一棵 286 条目的 Alpine 树，两边解出来每个文件的 sha1、每个软链目标都一致）
  --manifest FILE   用清单声明每条条目（**Windows 唯一可行的一条路**）
                      `file <包内名> <本地路径> [八进制mode]`   默认 644
                      `link <包内名> <目标>`
                      `dir  <包内名> [八进制mode]`              默认 755
                      `dev  <包内名> <major> <minor> [八进制mode]` 字符设备，默认 600
                      `blk  <包内名> <major> <minor> [八进制mode]` 块设备
                    `#` 起头是注释，空行忽略；包内名带不带前导 / 都行。

四条自检是这道工序的全部价值，每条对应一次实测烧掉的轮次：
  1) **重名条目直接拒绝**。内核解 initramfs 是「后写覆盖先写」，GNU cpio 是「先写的赢」，
     同一个归档两种结论。实测：树里残留的旧 /init 排在后面，把我那份悄悄吃掉，串口打出来的是
     **上一条**的标记，我据此把「构造器坏了」当成结论查了半小时。
  2) **必需条目齐备**（/init、bin/busybox、bin/sh 软链、ld-musl、libc.musl 软链、dev/console）。
     缺 shebang 解释器或缺 libc.musl 的表现是 `Failed to execute /init (error -2)` + kernel panic，
     而现场在 guest 里，宿主只看得见一次 panic。
  3) **/system/bin 下一律要执行位**。bionic 的 PT_INTERP 是 /system/bin/linker64：
     qemu-user 用 `-L` 直接 open 解释器**不看执行位**，真内核 execve **要看**。仓库里 sysroot 是
     Windows 拷出来的 644，照搬进 guest 就是每次 exec 全报 `Permission denied`，user 侧却一切正常。
  4) **绝不 open 设备节点**。打包器读 /dev/console 会挂在 `n_tty_read` 等终端输入：不报错、
     不退出，看着像「打包很慢」，实际永远不结束。设备条目只取号（st_rdev 或清单里的 major:minor）。

用法：
    python pack_initrd.py --tree eq -o arm_initrd.cpio.gz
    python pack_initrd.py --manifest arm.manifest -o arm_initrd.cpio.gz --require usr/guest/jnihost_arm64
    python pack_initrd.py --tree eq --print-sha      # 只报未压缩归档 sha256（比对两种模式用）
"""
import argparse
import gzip
import hashlib
import os
import stat
import sys

CHUNK = 4
DEFAULT_REQUIRE = ["init", "bin/busybox", "bin/sh", "lib/ld-musl-aarch64.so.1",
                   "lib/libc.musl-aarch64.so.1", "dev/console"]


def _hex(v):
    """newc 的数值字段是 8 位**十六进制 ASCII**（不是八进制）。"""
    return ("%08X" % v).encode()


def major_minor(rdev):
    """把 `os.stat().st_rdev` 解成 (major, minor)。

    ⚠ st_rdev 是 **glibc 的 makedev 编码**，不是内核内部的 kdev_t：
      major = (rdev>>8)&0xfff | (rdev>>32)&~0xfff      minor = (rdev&0xff) | ((rdev>>12)&~0xff)
      实测 `/dev/console` 的 st_rdev = 1281 = (5<<8)|1，不是 (5<<20)|1。
      我一开始按内核那套 `rdev>>20` 解，得到 major=0 / minor=1281，
      写进 cpio 就是一个主设备号为 0 的假节点 —— 两种模式还能「逐字节相同」，
      因为生成清单的脚本抄了同一个错公式（**一致 ≠ 正确**，这条要记住）。
    ⚠ 不用 os.major/os.minor：那两个**只在 Unix 上有**，而构建机是 Windows，
      import 期就要能过。这里是 glibc 公式的原样照搬，与 os.major/os.minor 等价。
    """
    return ((rdev >> 8) & 0xFFF) | ((rdev >> 32) & ~0xFFF), (rdev & 0xFF) | ((rdev >> 12) & ~0xFF)


def newc(name, data, mode, ino, rdev_major=0, rdev_minor=0):
    """一条 newc 记录：头 110 字节 + 名字(含 NUL，4 对齐) + 数据(4 对齐)。

    ⚠ namesize **含结尾 NUL**；头是 6 + 13×8 = 110，rdev 占 c_rdevmaj/c_rdevmin **两个**字段
      —— 当成一个只写 102 字节，解包器会把 namesize 当成 rdevmin，整包名字全废。
    """
    n = name.encode()
    hdr = bytearray()
    hdr += b"070701"
    hdr += _hex(ino)                       # c_ino
    hdr += _hex(mode)                      # c_mode
    hdr += _hex(1)                         # c_nlink
    hdr += _hex(0)                         # c_uid
    hdr += _hex(0)                         # c_gid
    hdr += _hex(0)                         # c_mtime 固定 0：同输入必须同字节
    hdr += _hex(len(data))                 # c_filesize
    hdr += _hex(0)                         # c_devmajor
    hdr += _hex(0)                         # c_devminor
    hdr += _hex(rdev_major)                # c_rdevmaj
    hdr += _hex(rdev_minor)                # c_rdevmin
    hdr += _hex(len(n) + 1)                # c_namesize（含 NUL）
    hdr += _hex(0)                         # c_check
    assert len(hdr) == 110, len(hdr)
    buf = bytearray(hdr) + n + b"\0"
    while len(buf) % CHUNK:
        buf += b"\0"
    buf += data
    while len(buf) % CHUNK:
        buf += b"\0"
    return bytes(buf)


def norm(name):
    return name.lstrip("/").rstrip("/")


def from_tree(tree):
    """暂存树 → 条目表 [(包内名, kind, mode, arg)]；设备节点只取号不 open。"""
    out = []
    for root, dirs, files in os.walk(tree):
        dirs.sort()
        rel_root = norm(os.path.relpath(root, tree).replace(os.sep, "/"))
        rel_root = "" if rel_root == "." else rel_root
        if rel_root:
            out.append((rel_root, "dir", 0o040755, None))
        for nm in sorted(dirs + files):
            p = os.path.join(root, nm)
            rel = (rel_root + "/" + nm) if rel_root else nm
            st = os.lstat(p)
            if os.path.islink(p):
                out.append((rel, "link", 0o120777, os.readlink(p)))
            elif stat.S_ISDIR(st.st_mode):
                pass  # 目录在 os.walk 走到它时登记
            elif stat.S_ISCHR(st.st_mode) or stat.S_ISBLK(st.st_mode):
                base = 0o020000 if stat.S_ISCHR(st.st_mode) else 0o060000
                out.append((rel, "dev", base | (st.st_mode & 0o7777), major_minor(st.st_rdev)))
            else:
                out.append((rel, "file", 0o100755 if (st.st_mode & 0o111) else 0o100644, p))
    return out


def from_manifest(path):
    """清单 → 条目表（Windows 侧唯一可行的输入方式）。"""
    out = []
    with open(path, "r", encoding="utf-8") as f:
        for ln, line in enumerate(f, 1):
            s = line.strip()
            if not s or s.startswith("#"):
                continue
            parts = s.split()
            k = parts[0]
            try:
                if k == "file":
                    mode = int(parts[3], 8) if len(parts) > 3 else 0o644
                    out.append((norm(parts[1]), "file", 0o100000 | mode, parts[2]))
                elif k == "link":
                    out.append((norm(parts[1]), "link", 0o120777, parts[2]))
                elif k == "dir":
                    mode = int(parts[2], 8) if len(parts) > 2 else 0o755
                    out.append((norm(parts[1]), "dir", 0o040000 | mode, None))
                elif k in ("dev", "blk"):
                    mode = int(parts[4], 8) if len(parts) > 4 else 0o600
                    base = 0o020000 if k == "dev" else 0o060000
                    out.append((norm(parts[1]), "dev", base | mode, (int(parts[2]), int(parts[3]))))
                else:
                    raise ValueError
            except (ValueError, IndexError):
                raise SystemExit("%s:%d 清单行看不懂：%s" % (path, ln, line.rstrip()))
    return out


def read_entry(name, src):
    lp = src.replace("/", os.sep) if os.sep != "/" else src
    if not os.path.exists(lp):
        raise SystemExit("拒绝打包：条目 %s 的本地文件不存在：%s" % (name, src))
    with open(lp, "rb") as f:
        return f.read()


def check(entries):
    names = [e[0] for e in entries]
    dup = sorted({n for n in names if names.count(n) > 1})
    if dup:
        raise SystemExit("拒绝打包：重名条目 %s\n"
                         "内核解包「后者覆盖前者」，GNU cpio「前者赢」，同一个归档会得到两种 rootfs。" % dup)
    kind = dict((e[0], e[1]) for e in entries)
    src = dict((e[0], e[3]) for e in entries)
    missing = [r for r in REQUIRE if r not in kind]
    if missing:
        raise SystemExit("拒绝打包：缺必需条目 %s" % missing)
    head = read_entry("init", src["init"]) if kind["init"] == "file" else b""
    if not (head[:4] == b"\x7fELF" or (head[:2] == b"#!" and b"/bin/sh" in head)):
        raise SystemExit("拒绝打包：/init 既不是 ELF 也不是 `#!/bin/sh` 脚本"
                         "（实测 `#!/bin/busybox sh` 在 PID1 的 execve 里稳定 ENOENT）")
    # CRLF 检查：本仓 core.autocrlf 默认开，脚本一旦在 checkout 时被换成 CRLF，
    # 打进 initramfs 后内核的表现是 `Failed to execute /init (error -2)` —— 现场在 guest 里，
    # 宿主只看到一次 panic，跟「公式错了」一样查不动。所以在**打包这一步**就拒。
    for name, k, _, arg in entries:
        if k == "file" and (name == "init" or name.endswith(".sh")):
            body = head if name == "init" else read_entry(name, arg)
            if body[:4] == b"\x7fELF":
                continue  # ELF 里的 0x0D 只是数据，不是换行（拿二进制当脚本查会一片假红）
            if b"\r" in body:
                raise SystemExit("拒绝打包：条目 %s 里有 CR（CRLF 换行）。"
                                 "busybox sh 会把 `#!/bin/sh\\r` 的解释器名当成 \"/bin/sh\\r\"，"
                                 "内核 execve 得到 ENOENT。请确认 .gitattributes 的 eol=lf 生效。" % name)
    if kind["bin/sh"] != "link":
        raise SystemExit("拒绝打包：/bin/sh 必须是符号链接（指向 /bin/busybox）—— shebang 走的是它")
    bad = [e[0] for e in entries
           if e[1] == "file" and e[0].startswith("system/bin/") and not (e[2] & 0o111)]
    if bad:
        raise SystemExit("拒绝打包：/system/bin 下这些条目没有执行位 %s\n"
                         "内核 execve 需要（PT_INTERP 同一条款），qemu-user 用 -L 直接 open 才不需要"
                         " —— 别拿 user 侧能跑推断 guest 能跑。" % bad)
    if kind["dev/console"] != "dev":
        raise SystemExit("拒绝打包：/dev/console 必须是字符设备条目（现在是 %s）。"
                         "它是内核给 PID1 开的那块屏，做成普通文件 = guest 里一行都不出。"
                         % kind["dev/console"])
    ma, mi = src["dev/console"]
    if (ma, mi) != (5, 1):
        # 这条闸门专门抓 st_rdev 解码公式写错（写成内核 kdev_t 的 >>20 就会得到 0:1281）。
        # 没有它，两种模式会「一致地错」，串口却一个字都不出，现场照样在 guest 里。
        raise SystemExit("拒绝打包：/dev/console 解出来是 %d:%d，必须是 5:1。"
                         "主号为 0 基本等于 st_rdev 用错了解码公式（见 major_minor 的注释）。" % (ma, mi))


def pack(entries):
    entries = sorted(entries, key=lambda e: e[0])
    buf = bytearray()
    buf += newc(".", b"", 0o040755, 1)
    ino = 100
    for name, k, m, arg in entries:
        if k == "dir":
            buf += newc(name, b"", m, ino)
        elif k == "link":
            buf += newc(name, str(arg).encode(), 0o120777, ino)
        elif k == "dev":
            buf += newc(name, b"", m, ino, rdev_major=arg[0], rdev_minor=arg[1])
        else:
            buf += newc(name, read_entry(name, arg), m, ino)
        ino += 1
    buf += newc("TRAILER!!!", b"", 0o040755, 1)
    return entries, bytes(buf)


REQUIRE = list(DEFAULT_REQUIRE)


def main():
    global REQUIRE
    ap = argparse.ArgumentParser()
    g = ap.add_mutually_exclusive_group(required=True)
    g.add_argument("--tree", help="暂存目录树（Linux 构建位）")
    g.add_argument("--manifest", help="条目清单（Windows 构建位）")
    ap.add_argument("-o", "--out", default="arm_initrd.cpio.gz")
    ap.add_argument("--require", action="append", default=[], help="追加必需条目（可重复）")
    ap.add_argument("--print-sha", action="store_true",
                    help="不落盘，只打未压缩归档的 sha256（用来证明两种模式逐字节相同）")
    a = ap.parse_args()
    REQUIRE = list(DEFAULT_REQUIRE) + a.require
    entries, raw = pack(from_tree(a.tree) if a.tree else from_manifest(a.manifest))
    check(entries)
    if a.print_sha:
        print(hashlib.sha256(raw).hexdigest())
        return
    with gzip.GzipFile(a.out, "wb", mtime=0) as f:
        f.write(raw)
    print("条目=%d cpio=%dB → gzip=%dB  sha256(未压缩)=%s"
          % (len(entries) + 2, len(raw), os.path.getsize(a.out),
             hashlib.sha256(raw).hexdigest()[:16]))
    for name, k, m, arg in entries:
        sz = len(read_entry(name, arg)) if k == "file" else 0
        tail = (" -> %s" % arg) if k == "link" else (" %d:%d" % arg if k == "dev" else "")
        print("  %-4s %07o %9d  /%s%s" % (k, m, sz, name, tail))


if __name__ == "__main__":
    main()
