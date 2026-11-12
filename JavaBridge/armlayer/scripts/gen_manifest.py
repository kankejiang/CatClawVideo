#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""从暂存树生成 pack_initrd.py 的清单（只为验证「两种模式逐字节相同」，不是交付物）。"""
import os
import stat
import sys

# 解码公式必须与打包器**同一个**：各写一份会「一致地错」（第一版就是这样，
# 树模式和清单模式 sha 相同，但 /dev/console 的主号是 0）。
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from pack_initrd import major_minor

tree = sys.argv[1]
lines = []
for root, dirs, files in os.walk(tree):
    dirs.sort()
    rel_root = os.path.relpath(root, tree).replace(os.sep, "/")
    rel_root = "" if rel_root == "." else rel_root
    for nm in sorted(dirs + files):
        p = os.path.join(root, nm)
        rel = (rel_root + "/" + nm) if rel_root else nm
        st = os.lstat(p)
        if os.path.islink(p):
            lines.append("link %s %s" % (rel, os.readlink(p)))
        elif stat.S_ISDIR(st.st_mode):
            lines.append("dir %s %o" % (rel, st.st_mode & 0o7777))
        elif stat.S_ISCHR(st.st_mode):
            ma, mi = major_minor(st.st_rdev)
            lines.append("dev %s %d %d %o" % (rel, ma, mi, st.st_mode & 0o7777))
        elif stat.S_ISBLK(st.st_mode):
            ma, mi = major_minor(st.st_rdev)
            lines.append("blk %s %d %d %o" % (rel, ma, mi, st.st_mode & 0o7777))
        else:
            lines.append("file %s %s %o" % (rel, p, st.st_mode & 0o7777))
print("\n".join(sorted(lines)))
