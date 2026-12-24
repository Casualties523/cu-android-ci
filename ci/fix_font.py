#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_font.py —— 中文显示修复（r46 重写）。

历史教训（r34→r45 反复踩的坑）：
  1) 最初 m_AtlasTextures 有 7 张悬空/旧图集，TMP 把新字分配到 atlas[1..6]，
     采样到旧图集里别的字的像素 → 形近字错位、大小不一。
  2) 上一版把图集收敛成 1 张，并把那张 PNG 物理清空成全透明，
     想让 unifont 从空白开始动态铺字。
     但 ScienceUnifont 和 unifont **共用同一张图集**（guid 78bbb9be…），
     ScienceUnifont 里 589 个已烘焙字形的 UV 全部指向这张图，
     图一清空 → 所有中文采样空白/错位 → 界面出现大量「溧」和空白块。

现在的做法（单一中文 fallback，避免两个 FontAsset 抢一张图）：
  1) 选 ScienceUnifont 作为唯一中文 fallback（它的源字体 unifont-17.0.04.otf 有效，
     动态模式能覆盖全部 CJK）。
  2) 清空它的 m_GlyphTable / m_CharacterTable / m_UsedGlyphRects，
     让 TMP 运行时从干净图集重新生成（旧表指向已清空的图，留着只会错位）。
  3) 图集 1024 → 2048，并开启多图集，中文几千字才不会反复建图。
  4) 给所有英文字体（Retro Gaming SDF / Retro GamingPix / RetroGamingFixed /
     ExpSpeak / ConsoleFont / LiquidCrystal / NotoAscii / Retro Gaming）
     把 m_FallbackFontAssetTable 指向 ScienceUnifont。
  5) TMP Settings 的全局 fallback 也换成 ScienceUnifont（原来指向 unifont）。
  6) unifont.asset 保留但不再被引用，避免它继续往共享图集里写。

用法: python fix_font.py <ExportedProject 路径>
"""
import os
import re
import sys
import struct
import zlib

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

CHINESE_GUID = "8e37a3f38e76db04f87987a4ccc89d9f"   # ScienceUnifont
ATLAS_REL = os.path.join("Assets", "Texture2D", "unifont-17.0.04 Atlas.png")
SIZE = 2048

# 需要挂中文 fallback 的英文字体（文件名，不含 .asset）
EN_FONTS = [
    "Retro Gaming SDF",
    "Retro GamingPix",
    "Retro Gaming",
    "RetroGamingFixed",
    "ExpSpeak",
    "ConsoleFont",
    "LiquidCrystal-BoldItalic SDF",
    "NotoAscii",
]


def blank_png(w=SIZE, h=SIZE):
    """生成 w*h 全透明 RGBA PNG（纯标准库，不依赖 PIL）。"""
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


def replace_block(lines, key, new_lines):
    """把 '  key:' 整个块（含其多行列表值）替换成 new_lines。返回 (lines, hits)。"""
    out = []
    i = 0
    n = len(lines)
    hit = 0
    head = "  " + key + ":"
    while i < n:
        line = lines[i]
        if line.startswith(head):
            out.extend(new_lines)
            hit += 1
            i += 1
            # 吃掉该键的续行：缩进更深，或 '  - ' 列表项（但遇到同级的 '  xxx:' 就停）
            while i < n:
                nxt = lines[i]
                if nxt.strip() == "":
                    i += 1
                    continue
                if nxt.startswith("    ") or nxt.startswith("  - "):
                    i += 1
                    continue
                break
            continue
        out.append(line)
        i += 1
    return out, hit


def fix_chinese_font(p):
    """ScienceUnifont：清空烘焙表 -> 干净图集 -> 动态重新生成。"""
    with open(p, "r", encoding="utf-8-sig", errors="replace") as f:
        lines = f.read().split("\n")

    lines, h1 = replace_block(lines, "m_GlyphTable", ["  m_GlyphTable: []"])
    lines, h2 = replace_block(lines, "m_CharacterTable", ["  m_CharacterTable: []"])
    lines, h3 = replace_block(lines, "m_UsedGlyphRects", ["  m_UsedGlyphRects: []"])
    lines, h4 = replace_block(lines, "m_FreeGlyphRects", [
        "  m_FreeGlyphRects:",
        "  - m_X: 0",
        "    m_Y: 0",
        "    m_Width: %d" % (SIZE - 1),
        "    m_Height: %d" % (SIZE - 1),
    ])

    text = "\n".join(lines)
    text = re.sub(r"(m_AtlasWidth: )\d+", r"\g<1>%d" % SIZE, text)
    text = re.sub(r"(m_AtlasHeight: )\d+", r"\g<1>%d" % SIZE, text)
    text = re.sub(r"(m_AtlasPopulationMode: )\d+", r"\g<1>1", text)
    text = re.sub(r"(m_AtlasTextureIndex: )\d+", r"\g<1>0", text)
    text = re.sub(r"(m_IsMultiAtlasTexturesEnabled: )\d+", r"\g<1>1", text)
    text = re.sub(r"(m_ClearDynamicDataOnBuild: )\d+", r"\g<1>0", text)

    with open(p, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)
    print("  ScienceUnifont cleared(glyph=%d char=%d used=%d free=%d) atlas=%dx%d"
          % (h1, h2, h3, h4, SIZE, SIZE))
    return h1 + h2 + h3 + h4


def set_fallback(p, guid, label):
    with open(p, "r", encoding="utf-8-sig", errors="replace") as f:
        lines = f.read().split("\n")
    new_block = [
        "  m_FallbackFontAssetTable:",
        "  - {fileID: 11400000, guid: %s, type: 2}" % guid,
    ]
    lines, hit = replace_block(lines, "m_FallbackFontAssetTable", new_block)
    if not hit:
        print("  WARN %s has no m_FallbackFontAssetTable" % label)
        return 0
    with open(p, "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(lines))
    return 1


def fix_tmp_settings(p):
    with open(p, "r", encoding="utf-8-sig", errors="replace") as f:
        lines = f.read().split("\n")
    new_block = [
        "  m_fallbackFontAssets:",
        "  - {fileID: 11400000, guid: %s, type: 2}" % CHINESE_GUID,
    ]
    lines, hit = replace_block(lines, "m_fallbackFontAssets", new_block)
    with open(p, "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(lines))
    return hit


def main(root):
    mb = os.path.join(root, "Assets", "MonoBehaviour")
    if not os.path.isdir(mb):
        print("[fix_font] WARN no MonoBehaviour dir: " + mb)
        return 1

    # 1) 中文主字体：清表 + 扩图 + 动态
    su = os.path.join(mb, "ScienceUnifont.asset")
    if os.path.exists(su):
        fix_chinese_font(su)
    else:
        print("[fix_font] MISS ScienceUnifont.asset")

    # 2) 英文字体挂中文 fallback
    hooked = 0
    for name in EN_FONTS:
        p = os.path.join(mb, name + ".asset")
        if not os.path.exists(p):
            print("  skip %s (absent)" % name)
            continue
        hooked += set_fallback(p, CHINESE_GUID, name)
        print("  fallback -> ScienceUnifont : %s" % name)
    print("[fix_font] fallback hooked %d font(s)" % hooked)

    # 3) 全局 fallback 换成 ScienceUnifont
    ts = os.path.join(root, "Assets", "Resources", "TMP Settings.asset")
    if os.path.exists(ts):
        h = fix_tmp_settings(ts)
        print("[fix_font] TMP Settings fallback -> ScienceUnifont (%d)" % h)

    # 4) 重置成 2048 空白图集
    png = os.path.join(root, ATLAS_REL)
    if os.path.isdir(os.path.dirname(png)):
        with open(png, "wb") as f:
            f.write(blank_png())
        print("[fix_font] atlas reset: %s (%dx%d transparent)" % (ATLAS_REL, SIZE, SIZE))
    else:
        print("[fix_font] WARN atlas dir missing: " + os.path.dirname(png))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"))
