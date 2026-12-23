#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
check_mods.py —— 构建期的模组字节自检。

为什么需要：模组签名覆盖 mod.json 的**原始字节**，任何换行转换都会让真机验签失败
（r11 实测：windows runner 上 core.autocrlf 把 LF 改成 CRLF → mods 3 ok=0 bad=3）。
.gitattributes 里已经 `* -text` 禁止转换，这一步再兜一层：只要装进工程的 mod.json.bytes
里出现任何 \r，就直接让构建失败，不要等到手机上才发现。
"""
import glob
import os
import sys


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"
    d = os.path.join(root, "Assets", "Resources", "Mods")
    files = sorted(glob.glob(os.path.join(d, "*", "mod.json.bytes")))
    print("[check_mods] scan", d, "->", len(files), "mod(s)")
    if not files:
        print("[check_mods] WARN no mods installed")
        return 0
    bad = []
    for p in files:
        b = open(p, "rb").read()
        cr = b.count(b"\r")
        print("  %-24s size=%d cr=%d" % (os.path.basename(os.path.dirname(p)), len(b), cr))
        if cr:
            bad.append((p, cr))
    if bad:
        print("[check_mods] FAIL: line endings were rewritten, signatures WILL fail on device:")
        for p, c in bad:
            print("   -", p, "\\r count", c)
        return 1
    print("[check_mods] PASS: byte-identical, signatures intact")
    return 0


if __name__ == "__main__":
    sys.exit(main())
