#!/usr/bin/env python3
"""把指定的 init 脚本替换进 gzip-newc 格式的 ART initrd（其余条目原样保留）。

用法：
  python tools/initrd/repack_art_init.py \
      --input QemuGuest/x86guest/art_initrd_x64.gz \
      --init tools/initrd/art_init_20261214.sh \
      --output .zwork/slim/art_initrd_slim2.gz

背景：ART guest 的 init 在外部 CatClaw.Qemu 仓库里打包；本仓库要验证/启用一版
init 改动时，不必重跑完整 initrd 构建，只需替换根条目 `init`（gzip newc cpio）。

之后用 `python tools/slim_initrd.py apply --candidate <output>` 部署到运行时
（自动备份到 .bak，`--restore` 回滚）。
"""
import argparse
import gzip
import io
import os
import sys
import time

HDR = 110


def parse_header(hdr):
    if hdr[:6] not in (b"070701", b"070702"):
        raise SystemExit(f"不是 newc cpio：magic={hdr[:6]!r}")
    return [int(hdr[6 + i * 8:6 + (i + 1) * 8], 16) for i in range(13)]


def make_header(vals, namesize):
    vals = list(vals)
    vals[11] = namesize
    fields = "".join(f"{v:08x}" for v in vals)
    return b"070701" + fields.encode("ascii")


def norm_name(raw):
    return raw[:-1].decode("utf-8", "replace")


def main():
    ap = argparse.ArgumentParser(description="替换 ART initrd 的 init 条目")
    ap.add_argument("--input", required=True, help="源 initrd（.gz，newc cpio）")
    ap.add_argument("--init", required=True, help="新的 init 脚本（UTF-8 文本）")
    ap.add_argument("--output", required=True, help="输出 initrd（.gz）")
    ap.add_argument("--level", type=int, default=6, help="gzip 压缩级别（默认 6）")
    args = ap.parse_args()

    new_init = open(args.init, "rb").read()
    if not new_init:
        raise SystemExit("init 文件为空")
    t0 = time.time()
    entries = 0
    replaced = 0
    with gzip.open(args.input, "rb") as fi, gzip.open(args.output, "wb", compresslevel=args.level) as fo:
        while True:
            hdr = fi.read(HDR)
            if len(hdr) < HDR:
                break
            vals = parse_header(hdr)
            namesize = vals[11]
            filesize = vals[6]
            raw = fi.read(namesize)
            name = norm_name(raw)
            pad = (-HDR - namesize) % 4
            if pad:
                fi.read(pad)
            body = fi.read(filesize)
            pad = (-filesize) % 4
            if pad:
                fi.read(pad)

            entries += 1
            if name == "init":
                old = filesize
                body = new_init
                vals[6] = len(body)
                replaced += 1
                print(f"替换 init: {old} -> {len(body)} 字节")
            fo.write(make_header(vals, len(raw)))
            fo.write(raw)
            pad = (-HDR - namesize) % 4
            if pad:
                fo.write(b"\0" * pad)
            fo.write(body)
            pad = (-len(body)) % 4
            if pad:
                fo.write(b"\0" * pad)
            if name == "TRAILER!!!":
                break

    if not replaced:
        raise SystemExit("输入 initrd 里没有根条目 init")
    print(f"条目 {entries}，输出 {args.output}（{os.path.getsize(args.output) / 1048576:.1f} MB，{time.time() - t0:.1f}s）")


if __name__ == "__main__":
    main()
