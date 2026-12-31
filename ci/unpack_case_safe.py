#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
大小写安全地解包 project.tar。

Windows 的 NTFS 不区分大小写：工程里同时存在 dislocatedBone.asset 与
dislocatedbone.asset（还有各自的 .meta、贴图），`tar -xf` 解到同一个路径，
后写的把先写的覆盖掉，最后只剩一份（两个 guid 丢一个）。
场景里 limbDislocatedSprite 引用的那个 guid 一旦丢的就是它，就变成 null，
uGUI 的 Image 用 null sprite 画一块纯白矩形 —— 实机上那块"白方块"。

本脚本按 tar 顺序解包，遇到"仅差大小写"的同路径冲突就把后来的那个改名：
  dislocatedbone.asset       -> dislocatedbone__ci2.asset
  dislocatedbone.asset.meta  -> dislocatedbone__ci2.asset.meta
文件名改了，.meta 里的 guid 不变，工程内所有引用照旧解析。
"""
import os
import sys
import tarfile

try:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    sys.stderr.reconfigure(encoding="utf-8", errors="replace")
except Exception:
    pass


def rename_later(name):
    # foo.asset.meta -> foo__ci2.asset.meta（.meta 必须紧跟在改名后的资产名后）
    tail = ""
    base = name
    if base.endswith(".meta"):
        base, tail = base[:-5], ".meta"
    stem, ext = os.path.splitext(base)
    return stem + "__ci2" + ext + tail


def main():
    tar_path = sys.argv[1] if len(sys.argv) > 1 else "project.tar"
    out_dir = sys.argv[2] if len(sys.argv) > 2 else "."
    seen = {}
    total = 0
    renamed = 0
    with tarfile.open(tar_path) as tf:
        for m in tf:
            name = m.name
            if name.endswith("/"):
                continue
            key = name.lower()
            if key in seen and seen[key] != name:
                name2 = rename_later(name)
                if name2.lower() in seen:
                    n = 3
                    while True:
                        cand = name2.replace("__ci2", "__ci%d" % n)
                        if cand.lower() not in seen:
                            name2 = cand
                            break
                        n += 1
                print("case-collision: %s -> %s" % (seen[key], name2))
                name = name2
                renamed += 1
            seen[name.lower()] = name
            dst = os.path.join(out_dir, name)
            src = tf.extractfile(m)
            if src is None:
                continue
            d = os.path.dirname(dst)
            if d and not os.path.isdir(d):
                os.makedirs(d, exist_ok=True)
            with open(dst, "wb") as fh:
                while True:
                    buf = src.read(1 << 20)
                    if not buf:
                        break
                    fh.write(buf)
            total += 1
    print("unpacked=%d renamed_by_case=%d" % (total, renamed))


if __name__ == "__main__":
    main()
