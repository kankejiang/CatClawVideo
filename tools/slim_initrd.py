#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""initrd（cpio newc + gzip）查看 / 裁剪 / 重打包。

只做两件事：
  list  列出条目数、未压缩体积、最大文件、按目录聚合（用来决定裁什么）；
  slim  按前缀/正则丢弃条目，流式重打包成新的 cpio.gz（不载入内存整包）。

用法：
  python tools/slim_initrd.py list QemuGuest/x86guest/art_initrd_x64.gz [--top 40]
  python tools/slim_initrd.py slim <in.gz> <out.gz> --drop-prefix system/framework/oat \
         [--drop-prefix system/lib] [--drop-regex '.*\\.vdex$'] [--level 6]

约定：
  - 条目名匹配前先规整（去掉开头的 ./ 和 /），但保留原始名字原样写回；
  - 保留 cpio 原始顺序；丢弃的条目连数据一起跳过；
  - 输出末尾重写 TRAILER!!!。
"""
import argparse
import gzip
import os
import re
import shutil
import sys

HDR = 110
CHUNK = 1 << 20


def read_exact(f, n):
    buf = f.read(n)
    if len(buf) != n:
        raise EOFError(f"期望 {n} 字节，实到 {len(buf)}")
    return buf


def norm_name(raw):
    name = raw.split(b"\0", 1)[0].decode("utf-8", "replace")
    while name.startswith("./"):
        name = name[2:]
    return name.lstrip("/")


def parse_header(hdr):
    if hdr[:6] != b"070701":
        raise ValueError(f"不是 cpio newc 头：{hdr[:8]!r}")
    vals = [int(hdr[6 + i * 8:6 + (i + 1) * 8], 16) for i in range(13)]
    return vals


def make_header(vals, namesize):
    vals = list(vals)
    vals[11] = namesize
    return b"070701" + b"".join(b"%08X" % v for v in vals)


def iter_entries(f):
    """逐条产出 (vals, raw_name, name_norm, data_size, data_reader_or_None)。

    data 由调用方消费（读 filesize + 补齐 4 字节）；迭代器本身不动数据指针。
    """
    while True:
        hdr = read_exact(f, HDR)
        vals = parse_header(hdr)
        filesize = vals[6]
        namesize = vals[11]
        raw = read_exact(f, namesize)
        pad = (-HDR - namesize) % 4
        if pad:
            read_exact(f, pad)
        name = norm_name(raw)
        if name == "TRAILER!!!":
            return
        yield vals, raw, name, filesize


def drain(f, n):
    left = n
    while left > 0:
        chunk = f.read(min(CHUNK, left))
        if not chunk:
            raise EOFError("数据被截断")
        left -= len(chunk)


def skip_data(f, n):
    drain(f, n)
    pad = (-n) % 4
    if pad:
        read_exact(f, pad)


def copy_data(f_in, f_out, n):
    left = n
    while left > 0:
        chunk = f_in.read(min(CHUNK, left))
        if not chunk:
            raise EOFError("数据被截断")
        f_out.write(chunk)
        left -= len(chunk)
    pad = (-n) % 4
    if pad:
        f_out.write(b"\0" * pad)
        read_exact(f_in, pad)  # 消耗输入侧的 4 字节对齐 padding


def top_dirs(name, depth):
    parts = [p for p in name.split("/") if p]
    return "/".join(parts[:depth])


def cmd_list(args):
    gz_size = 0
    try:
        gz_size = __import__("os").path.getsize(args.initrd)
    except OSError:
        pass
    entries = 0
    total = 0
    top_files = []
    by_dir = {}
    with gzip.open(args.initrd, "rb") as f:
        for vals, _raw, name, size in iter_entries(f):
            entries += 1
            total += size
            if size:
                top_files.append((size, name))
            for depth in (1, 2):
                key = top_dirs(name, depth)
                bucket = by_dir.setdefault(depth, {})
                bucket[key] = bucket.get(key, 0) + size
            skip_data(f, size)
    print(f"initrd            : {args.initrd}")
    print(f"压缩体积           : {gz_size / 1048576:.1f} MB")
    print(f"条目数             : {entries}")
    print(f"未压缩数据合计      : {total / 1048576:.1f} MB")
    print()
    print(f"== 最大文件 Top {args.top} ==")
    for size, name in sorted(top_files, reverse=True)[: args.top]:
        print(f"{size / 1048576:10.2f} MB  {name}")
    print()
    for depth, title in ((1, "一级目录"), (2, "二级目录")):
        print(f"== {title}体积 Top 20 ==")
        for key, size in sorted(by_dir[depth].items(), key=lambda kv: kv[1], reverse=True)[:20]:
            print(f"{size / 1048576:10.2f} MB  {key}")
        print()


def match_drop(name, prefixes, regexes):
    for p in prefixes:
        p = p.strip("/")
        if name == p or name.startswith(p + "/"):
            return True
    for rx in regexes:
        if rx.search(name):
            return True
    return False


def cmd_slim(args):
    prefixes = args.drop_prefix or []
    regexes = [re.compile(r) for r in (args.drop_regex or [])]
    kept = dropped = kept_bytes = dropped_bytes = 0
    kept_list = []
    with gzip.open(args.input, "rb") as fi, gzip.open(args.output, "wb", compresslevel=args.level) as fo:
        for vals, raw, name, size in iter_entries(fi):
            if match_drop(name, prefixes, regexes):
                skip_data(fi, size)
                dropped += 1
                dropped_bytes += size
                continue
            kept += 1
            kept_bytes += size
            kept_list.append(name)
            fo.write(make_header(vals, len(raw)))
            fo.write(raw)
            pad = (-HDR - len(raw)) % 4
            if pad:
                fo.write(b"\0" * pad)
            copy_data(fi, fo, size)
        # TRAILER!!!
        trailer = b"TRAILER!!!\0"
        tvals = [0] * 13
        tvals[11] = len(trailer)
        fo.write(make_header(tvals, len(trailer)))
        fo.write(trailer)
        pad = (-HDR - len(trailer)) % 4
        if pad:
            fo.write(b"\0" * pad)
    import os
    in_mb = os.path.getsize(args.input) / 1048576
    out_mb = os.path.getsize(args.output) / 1048576
    print(f"输入 : {args.input}  {in_mb:.1f} MB")
    print(f"输出 : {args.output}  {out_mb:.1f} MB  ({out_mb - in_mb:+.1f} MB)")
    print(f"保留 : {kept} 条 / {kept_bytes / 1048576:.1f} MB")
    print(f"丢弃 : {dropped} 条 / {dropped_bytes / 1048576:.1f} MB")
    if not any(n == "init" for n in kept_list):
        print("!! 警告：输出里没有根条目 init，这个 initrd 起不来", file=sys.stderr)
        return 2
    return 0


def cmd_apply(args):
    """把已构建好的 slim 候选部署到运行时目录（带自动备份，可 --restore 回滚）。

    为什么需要这一步：`slim` 只产出候选文件（如 `.zwork/slim/art_initrd_slim1.gz`），
    而实际被 QEMU 读取的是 `QemuGuest/x86guest/art_initrd_x64.gz`。
    `QemuGuest/` 来自外部 CatClaw.Qemu 资产且被 gitignore；2026-12-18 起 `vm-assets-v2` 已是
    slim2（fetch 回来就是 slim 版），本工具仍用于后续候选的 apply / 回滚。
    """
    target = args.target
    backup = target + ".bak"

    if args.restore:
        if not os.path.isfile(backup):
            print("没有备份可恢复：{}".format(backup), file=sys.stderr)
            return 1
        shutil.copyfile(backup, target)
        print("已从备份恢复：{}（{:.1f} MB）".format(target, os.path.getsize(target) / 1048576))
        return 0

    src = args.candidate
    if not os.path.isfile(src):
        print("候选不存在：{}（先跑 slim 生成）".format(src), file=sys.stderr)
        return 1
    if not os.path.isdir(os.path.dirname(target) or "."):
        print("目标目录不存在：{}".format(target), file=sys.stderr)
        return 1

    # 只在目标确实是「原始未裁剪」时才备份，避免把已启用版当原件
    if os.path.isfile(target) and not os.path.isfile(backup):
        try:
            shutil.copyfile(target, backup)
            print("已备份当前 initrd → {}（{:.1f} MB）".format(backup, os.path.getsize(backup) / 1048576))
        except OSError as e:
            print("备份失败（{}）：先关掉 CatClawVideo / qemu 再试".format(e), file=sys.stderr)
            return 1

    try:
        shutil.copyfile(src, target)
    except OSError as e:
        # Windows 上 QEMU 用 map 方式打开 initrd，运行中会报 Errno 22 / 被占用
        print("启用失败（{}）：先关掉 CatClawVideo / qemu 再试".format(e), file=sys.stderr)
        return 1
    print("已启用：{} → {}（{:.1f} MB）".format(
        src, target, os.path.getsize(target) / 1048576))
    return 0


def main():
    ap = argparse.ArgumentParser(description="initrd 查看/裁剪工具")
    sub = ap.add_subparsers(dest="cmd", required=True)

    p_list = sub.add_parser("list", help="列出条目/体积/目录聚合")
    p_list.add_argument("initrd")
    p_list.add_argument("--top", type=int, default=40)
    p_list.set_defaults(func=cmd_list)

    p_slim = sub.add_parser("slim", help="按规则裁剪并重打包")
    p_slim.add_argument("input")
    p_slim.add_argument("output")
    p_slim.add_argument("--drop-prefix", action="append", default=[], metavar="PREFIX")
    p_slim.add_argument("--drop-regex", action="append", default=[], metavar="REGEX")
    p_slim.add_argument("--level", type=int, default=6, help="gzip 压缩级别（默认 6）")
    p_slim.set_defaults(func=cmd_slim)

    p_apply = sub.add_parser("apply", help="把 slim 候选部署到运行时（自动备份 / --restore 回滚）")
    p_apply.add_argument("--candidate", default=".zwork/slim/art_initrd_slim1.gz",
                         help="slim 候选（默认 .zwork/slim/art_initrd_slim1.gz）")
    p_apply.add_argument("--target", default="QemuGuest/x86guest/art_initrd_x64.gz",
                         help="运行时 initrd（默认 QemuGuest/x86guest/art_initrd_x64.gz）")
    p_apply.add_argument("--restore", action="store_true", help="从 .bak 恢复原始 initrd")
    p_apply.set_defaults(func=cmd_apply)

    args = ap.parse_args()
    sys.exit(args.func(args) or 0)


if __name__ == "__main__":
    main()
