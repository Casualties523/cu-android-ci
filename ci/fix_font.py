#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_font.py - 中文显示修复 v3 (r47).

r46 的做法(清空图集 + 全靠运行时动态生成)解决了「溧」乱字,
但中文变成横行压扁 + 笔画粘连模糊: TMP 在 IL2CPP 下从 OTF 现场
生成字形时, 度量/采样和编辑器里不一致.

原版 6.6.0 的 unifont 并不是全动态的:
  - m_AtlasTextures 挂 6 张 1024 图集
  - m_GlyphTable / m_CharacterTable 各 498 条已烘焙字形
  - m_AtlasPopulationMode: 1 (Dynamic, 缺字才补)
正因为常用字全都烘焙好了, 运行时几乎不触发动态生成, 所以显示正常.

本脚本直接复刻 6.6.0 的字体资产:
  1) 用 ci/font660/atlas_N.png 覆盖工程里 6 张 unifont 图集;
  2) 用 ci/font660/unifont_fixed.asset 覆盖 Assets/MonoBehaviour/unifont.asset
     (该文件是把 6.6.0 的 unifont.asset 里 material / 源字体 / 6 张图集的
      guid 全部重映射成本工程 guid 的产物);
  3) 8 个英文字体的 m_FallbackFontAssetTable 全部指向 unifont;
  4) TMP Settings 的全局 fallback 指向 unifont.
不再触碰 ScienceUnifont, 不再清空任何图集.

用法: python fix_font.py <ExportedProject 路径>
"""
import os
import re
import sys

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

HERE = os.path.dirname(os.path.abspath(__file__))
REF = os.path.join(HERE, "font660")

UNIFONT_GUID = "97f1144a63aaea9499cf4ab051519420"
EN_FONTS = [
    "Retro Gaming SDF", "Retro GamingPix", "Retro Gaming",
    "RetroGamingFixed", "ExpSpeak", "ConsoleFont",
    "LiquidCrystal-BoldItalic SDF", "NotoAscii",
]

ATLAS_MAP = {
    "unifont-17.0.04 Atlas.png":   "atlas_0.png",
    "unifont-17.0.04 Atlas 1.png": "atlas_1.png",
    "unifont-17.0.04 Atlas 2.png": "atlas_2.png",
    "unifont-17.0.04 Atlas 3.png": "atlas_3.png",
    "unifont-17.0.04 Atlas 4.png": "atlas_4.png",
    "unifont-17.0.04 Atlas 5.png": "atlas_5.png",
}

PROJ = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"


def P(*p):
    return os.path.join(PROJ, *p)


def copy_bin(src, dst):
    with open(src, "rb") as f:
        data = f.read()
    with open(dst, "wb") as f:
        f.write(data)
    return len(data)


def do_atlases():
    tex_dir = P("Assets", "Texture2D")
    for name, src_name in ATLAS_MAP.items():
        dst = os.path.join(tex_dir, name)
        src = os.path.join(REF, src_name)
        if not (os.path.exists(dst) and os.path.exists(src)):
            print("atlas skip", src_name)
            continue
        n = copy_bin(src, dst)
        print("atlas %s -> %d bytes" % (src_name, n))


def do_unifont_asset():
    dst = P("Assets", "MonoBehaviour", "unifont.asset")
    src = os.path.join(REF, "unifont_fixed.asset")
    if not (os.path.exists(dst) and os.path.exists(src)):
        print("unifont.asset MISSING")
        return
    n = copy_bin(src, dst)
    s = open(dst, encoding="utf-8-sig", errors="replace").read()
    print("unifont.asset <- %d bytes, glyphs=%d, atlasRefs=%d"
          % (n, s.count("  - m_Index:"), s.count("{fileID: 2800000,")))


def set_fallback(path, target_guid):
    s = open(path, encoding="utf-8-sig", errors="replace").read()
    m = re.search(r"(  m_FallbackFontAssetTable:\n)((?:  - \{[^\n]*\}\n)*)", s)
    if not m:
        return False
    want = "  - {fileID: 11400000, guid: %s, type: 2}\n" % target_guid
    if m.group(2) == want:
        return False
    s = s[:m.start()] + m.group(1) + want + s[m.end():]
    open(path, "w", encoding="utf-8").write(s)
    return True


def do_fallbacks():
    mb = P("Assets", "MonoBehaviour")
    hit = 0
    for f in sorted(os.listdir(mb)):
        if not f.endswith(".asset"):
            continue
        stem = f[:-6]
        if stem not in EN_FONTS:
            continue
        if set_fallback(os.path.join(mb, f), UNIFONT_GUID):
            print("fallback hooked", stem)
            hit += 1
    print("fallback hooked total %d" % hit)


def do_tmp_settings():
    p = P("Assets", "Resources", "TMP Settings.asset")
    if not os.path.exists(p):
        print("TMP Settings MISSING")
        return
    s = open(p, encoding="utf-8-sig", errors="replace").read()
    m = re.search(r"(  m_fallbackFontAssets:\n)((?:  - \{[^\n]*\}\n)*)", s)
    if not m:
        print("TMP Settings fallback block not found")
        return
    want = "  - {fileID: 11400000, guid: %s, type: 2}\n" % UNIFONT_GUID
    if m.group(2) == want:
        print("TMP Settings fallback already unifont")
        return
    s = s[:m.start()] + m.group(1) + want + s[m.end():]
    open(p, "w", encoding="utf-8").write(s)
    print("TMP Settings fallback -> unifont")


if __name__ == "__main__":
    do_atlases()
    do_unifont_asset()
    do_fallbacks()
    do_tmp_settings()
    print("done")
