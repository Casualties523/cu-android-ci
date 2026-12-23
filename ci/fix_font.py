#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""fix_font.py —— 让 unifont（中文 fallback）回到「单张空白图集 + 动态生成」的正确状态。

现象（r34 上机）：中文能显示，但形近字错位、同一段里字大小不一、部分直接乱码；
英文（走 RetroGamingFIXED 主字体）完全正常。

根因（已用 XiaoQ 参考包证死）：
  - 正确配置（XiaoQ 原包）：unifont.asset 的 m_AtlasTextures 只有 1 个槽位，
    指向的 unifont-17.0.04 Atlas.png 是基本空白的起始图集（非零 alpha 仅 0.15%），
    glyph/char 表为空，TMP 运行时从 (0,0) 动态铺字，满了自己再建新图集。
  - 我们的反导出包：m_AtlasTextures 指向悬空 guid 8f8d5313…；fix_render 的
    tmp_font_fix 又按名字前缀把 7 张图集（Atlas / Atlas 1~6，都是原版烘焙过的、
    非零 alpha 60%+ 的旧图集）全部塞回 m_AtlasTextures。
    TMP 于是认为这些图集里已有字形，把新字符分配到 atlas[1..6] 上，
    采样到的是旧图集里「别的字」的像素 → 形近字错位、大小不一、乱码。

修法：
  1) m_AtlasTextures 收敛成 1 条，指向 unifont-17.0.04 Atlas.png；
  2) m_AtlasPopulationMode=1(Dynamic)、m_AtlasTextureIndex=0；
  3) 把这张 Atlas.png 物理重写成 1024x1024 全透明，保证起始图集干净。

用法: python fix_font.py <ExportedProject 路径>
"""
import os
import re
import sys
import struct
import zlib

REAL = "78bbb9be19b6ce5408c21cf1cd95b2ea"  # Texture2D/unifont-17.0.04 Atlas.png
ATLAS_REL = os.path.join("Assets", "Texture2D", "unifont-17.0.04 Atlas.png")
FONTS = ["unifont.asset", "ScienceUnifont.asset"]
SIZE = 1024


def blank_png(w=SIZE, h=SIZE):
    """生成 w*h 的全透明 RGBA PNG（纯标准库，不依赖 PIL）。"""
    row = b"\x00" + b"\x00\x00\x00\x00" * w
    raw = row * h

    def chunk(tag, data):
        return (struct.pack(">I", len(data)) + tag + data
                + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF))

    out = b"\x89PNG\r\n\x1a\n"
    out += chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0))
    out += chunk(b"IDAT", zlib.compress(raw, 9))
    out += chunk(b"IEND", b"")
    return out


def fix_asset(p):
    with open(p, "r", encoding="utf-8-sig", errors="replace") as f:
        t = f.read()
    orig = t

    # 1) m_AtlasTextures 收敛成单条
    m = re.search(r"(  m_AtlasTextures:\n)((?:  - [^\n]*\n)+)", t)
    if m:
        n = t[m.start(2):m.end(2)].count("- {fileID")
        if n != 1:
            t = (t[:m.start(2)]
                 + "  - {fileID: 2800000, guid: %s, type: 3}\n" % REAL
                 + t[m.end(2):])
            print("  atlas slots %d -> 1" % n)

    # 2) 所有纹理槽 guid 统一指向真实图集
    t = re.sub(r"(- \{fileID: 2800000, guid: )[0-9a-f]{32}",
               lambda mm: mm.group(1) + REAL, t)

    # 3) 保持动态生成 + 起始槽 0
    t = re.sub(r"(m_AtlasPopulationMode: )\d+", r"\g<1>1", t)
    t = re.sub(r"(m_AtlasTextureIndex: )\d+", r"\g<1>0", t)

    # 4) 允许运行时扩容（中文几千字必然超过一张 1024 图集）
    t = re.sub(r"(m_IsMultiAtlasTexturesEnabled: )\d+", r"\g<1>1", t)

    if t != orig:
        with open(p, "w", encoding="utf-8", newline="\n") as f:
            f.write(t)
        return True
    return False


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"
    mb = os.path.join(root, "Assets", "MonoBehaviour")
    if not os.path.isdir(mb):
        print("[fix_font] WARN no MonoBehaviour dir:", mb)
        return 1

    for name in FONTS:
        p = os.path.join(mb, name)
        if not os.path.exists(p):
            print("[fix_font] skip %s (absent)" % name)
            continue
        ch = fix_asset(p)
        print("[fix_font] %s %s" % (name, "rewritten" if ch else "unchanged"))

    png = os.path.join(root, ATLAS_REL)
    if os.path.exists(png) or os.path.isdir(os.path.dirname(png)):
        with open(png, "wb") as f:
            f.write(blank_png())
        print("[fix_font] atlas blanked: %s (%dx%d transparent)"
              % (ATLAS_REL, SIZE, SIZE))
    else:
        print("[fix_font] WARN atlas png not found:", png)
    return 0


if __name__ == "__main__":
    sys.exit(main())
