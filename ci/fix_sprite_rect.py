#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
把 AssetRipper 导出错的 sprite 数据归一化回"整图"。

背景：rip 出来的每个 sprite 都被写成了 tight 包围盒
      （m_Rect / textureRect 只覆盖不透明像素区域、m_Pivot 甚至 >1、settingsRaw=64），
      而它们其实各自独占一张完整纹理（1 sprite : 1 texture）。
      Image 按这个 rect 取 UV，就会把原图中间一小块拉伸铺满整个 RectTransform，
      表现为主菜单整幅像素画"放大 2~3 倍只见局部"。

修法：独占纹理的 sprite 一律还原成
      m_Rect = textureRect = (0, 0, texW, texH)、m_Offset = (0,0)、
      m_Pivot = (0.5, 0.5)、settingsRaw = 0（FullRect）。
      多 sprite 共用的图集纹理不动（那里的 tight 是对的）。
"""
import os, re, sys, glob, collections

ROOT = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"
SPR = os.path.join(ROOT, "Assets", "Sprite")
TEX = os.path.join(ROOT, "Assets", "Texture2D")

def tex_sizes():
    out = {}
    for meta in glob.glob(os.path.join(TEX, "*.png.meta")):
        try:
            g = re.search(r"^guid:\s*([0-9a-f]{32})", open(meta, encoding="utf-8", errors="replace").read(), re.M)
            if not g:
                continue
            png = meta[:-5]
            if not os.path.exists(png):
                continue
            with open(png, "rb") as fh:
                head = fh.read(33)
            if head[:8] != b"\x89PNG\r\n\x1a\n":
                continue
            w = int.from_bytes(head[16:20], "big")
            h = int.from_bytes(head[20:24], "big")
            out[g.group(1)] = (w, h)
        except Exception:
            pass
    return out

def main():
    sizes = tex_sizes()
    files = sorted(glob.glob(os.path.join(SPR, "*.asset")))
    info = {}
    shared = collections.Counter()
    for f in files:
        t = open(f, encoding="utf-8", errors="replace").read()
        m = re.search(r"texture:\s*\{fileID:\s*\d+,\s*guid:\s*([0-9a-f]{32})", t)
        g = m.group(1) if m else None
        info[f] = (t, g)
        if g:
            shared[g] += 1

    fixed = keep = skip = 0
    for f, (t, g) in info.items():
        if not g or g not in sizes:
            skip += 1
            continue
        if shared[g] != 1:
            keep += 1
            continue
        w, h = sizes[g]
        if w <= 0 or h <= 0:
            skip += 1
            continue
        s = t
        # m_Rect（sprite 顶层那个，后面紧跟 m_Offset）
        s, n1 = re.subn(
            r"(  m_Rect:\n    serializedVersion: 2\n)(?:    x: [^\n]*\n    y: [^\n]*\n    width: [^\n]*\n    height: [^\n]*\n)",
            r"\g<1>    x: 0\n    y: 0\n    width: %d\n    height: %d\n" % (w, h), s, count=1)
        s, n2 = re.subn(r"  m_Offset: \{[^}]*\}", "  m_Offset: {x: 0, y: 0}", s, count=1)
        s, n3 = re.subn(r"  m_Pivot: \{[^}]*\}", "  m_Pivot: {x: 0.5, y: 0.5}", s, count=1)
        # m_RD 段里第一个 textureRect（m_AtlasRD 的不动）
        s, n4 = re.subn(
            r"(    textureRect:\n      serializedVersion: 2\n)(?:      x: [^\n]*\n      y: [^\n]*\n      width: [^\n]*\n      height: [^\n]*\n)",
            r"\g<1>      x: 0\n      y: 0\n      width: %d\n      height: %d\n" % (w, h), s, count=1)
        # settingsRaw: 64 -> 0（只改 m_RD 里第一个，即紧跟在 textureRectOffset/atlasRectOffset 之后那个）
        s, n5 = re.subn(r"(    atlasRectOffset: \{[^}]*\}\n    settingsRaw: )64\b", r"\g<1>0", s, count=1)
        if s != t and n1 and n4:
            open(f, "w", encoding="utf-8").write(s)
            fixed += 1
        else:
            skip += 1
    print("sprite total=%d fixed=%d atlas-kept=%d skipped=%d" % (len(files), fixed, keep, skip))

if __name__ == "__main__":
    main()
