#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_font.py - 中文显示修复 v4 (r48).

r46/r47 两次都失败的根因（已用数据核实）:
  - 1.0.2 的 zh-CN 语言包需要 2369 个不同汉字;
  - 6.6.0 的 unifont 只烘焙了 498 条字形(459 汉字), 6 张 1024 图集已 100% 塞满;
  - 缺的 1910 个汉字只能靠 TMP 运行时 Dynamic 生成, 无处可放 -> 覆盖已有字形;
  - 结果就是「有的字对、有的字变成别的字」, 数字也会错位.

本脚本把离线全量烘焙的产物装进工程:
  1) 7 张 2048 图集 (Alpha8) 覆盖/新增, 图集里含 2535 个字形(2369 汉字);
  2) unifont.asset 换成烘焙版, m_AtlasPopulationMode=0 (Static),
     运行时绝不再动态生成, 也就不可能覆盖;
  3) 材质 _MainTex 的悬空引用(guid 8f8d5313 工程里根本不存在)改指第 1 张图集;
  4) 8 个英文字体 + TMP Settings 的 fallback 全部指向 unifont;
  5) ScienceUnifont(只被 EndLab.prefab 用)改为 Static + 独立空图集 + fallback,
     防止它动态写入把 unifont 的图集污染.

用法: python fix_font.py <ExportedProject 路径>
"""
import os
import re
import sys

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

HERE = os.path.dirname(os.path.abspath(__file__))
REF = os.path.join(HERE, "fontbake", "payload")

UNIFONT_GUID = "97f1144a63aaea9499cf4ab051519420"
SCI_GUID = "8e37a3f38e76db04f87987a4ccc89d9f"
ATLAS0_GUID = "78bbb9be19b6ce5408c21cf1cd95b2ea"
SPARE_ATLAS_GUID = "a8c99e80d739b964d9c6e07bf28e7d25"   # Atlas 6.png，独立空图集

EN_FONTS = [
    "Retro Gaming SDF", "Retro GamingPix", "Retro Gaming",
    "RetroGamingFixed", "ExpSpeak", "ConsoleFont",
    "LiquidCrystal-BoldItalic SDF", "NotoAscii",
]

# (工程内文件名, payload 文件名, 可选 meta)
ATLAS_FILES = [
    ("unifont-17.0.04 Atlas.png",   "atlas_0.png", None),
    ("unifont-17.0.04 Atlas 1.png", "atlas_1.png", None),
    ("unifont-17.0.04 Atlas 2.png", "atlas_2.png", None),
    ("unifont-17.0.04 Atlas 3.png", "atlas_3.png", None),
    ("unifont-17.0.04 Atlas 4.png", "atlas_4.png", None),
    ("unifont-17.0.04 Atlas 5.png", "atlas_5.png", None),
    ("unifont-17.0.04 Atlas 7.png", "atlas_6.png", "atlas_6.png.meta"),
]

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
    tex = P("Assets", "Texture2D")
    ok = 0
    for name, src_name, meta_name in ATLAS_FILES:
        src = os.path.join(REF, src_name)
        if not os.path.exists(src):
            print("atlas skip (no payload)", src_name)
            continue
        dst = os.path.join(tex, name)
        n = copy_bin(src, dst)
        if meta_name:
            msrc = os.path.join(REF, meta_name)
            if os.path.exists(msrc):
                copy_bin(msrc, dst + ".meta")
        ok += 1
        print("atlas %s -> %s (%d bytes)" % (src_name, name, n))
    print("atlas total %d" % ok)


def do_unifont_asset():
    dst = P("Assets", "MonoBehaviour", "unifont.asset")
    src = os.path.join(REF, "unifont.asset")
    if not os.path.exists(src):
        print("unifont.asset payload MISSING")
        return
    n = copy_bin(src, dst)
    s = open(dst, encoding="utf-8-sig", errors="replace").read()
    pop = re.search(r"m_AtlasPopulationMode:\s*(\d+)", s)
    print("unifont.asset <- %d bytes, glyphs=%d, atlasRefs=%d, popMode=%s"
          % (n, s.count("  - m_Index:"), s.count("{fileID: 2800000,"),
             pop.group(1) if pop else "?"))


def do_material():
    p = P("Assets", "Material", "unifont-17.0.04 Atlas Material_0.mat")
    if not os.path.exists(p):
        print("material MISSING")
        return
    s = open(p, encoding="utf-8-sig", errors="replace").read()
    m = re.search(r"(      _MainTex:\n        m_Texture: \{fileID: 2800000, guid: )([0-9a-f]{32})", s)
    if not m:
        print("material _MainTex pattern not found")
        return
    if m.group(2) == ATLAS0_GUID:
        print("material _MainTex already atlas0")
        return
    old = m.group(2)
    s = s[:m.start(2)] + ATLAS0_GUID + s[m.end(2):]
    open(p, "w", encoding="utf-8", newline="\n").write(s)
    print("material _MainTex %s -> atlas0" % old[:8])


def set_fallback_list(path, key, guid):
    """把 key 对应的 YAML 列表整体替换成单条 guid；兼容 `key: []` 与多行两种形态。"""
    raw = open(path, encoding="utf-8-sig", errors="replace").read()
    lines = raw.split("\n")
    entry = "  - {fileID: 11400000, guid: %s, type: 2}" % guid
    for i, line in enumerate(lines):
        st = line.strip()
        if st == key + ":" or st == key + ": []":
            j = i + 1
            while j < len(lines) and lines[j].lstrip().startswith("- "):
                j += 1
            new = ["  " + key + ":", entry]
            if lines[i:j] == new:
                return False
            lines[i:j] = new
            open(path, "w", encoding="utf-8", newline="\n").write("\n".join(lines))
            return True
    return None   # 没这个字段


def do_fallbacks():
    mb = P("Assets", "MonoBehaviour")
    hit = 0
    miss = []
    for f in sorted(os.listdir(mb)):
        if not f.endswith(".asset"):
            continue
        stem = f[:-6]
        if stem not in EN_FONTS:
            continue
        r = set_fallback_list(os.path.join(mb, f), "m_FallbackFontAssetTable", UNIFONT_GUID)
        if r is None:
            miss.append(stem)
        elif r:
            print("fallback hooked", stem)
            hit += 1
        else:
            print("fallback already ok", stem)
    print("fallback changed=%d missing_field=%d %s" % (hit, len(miss), ",".join(miss)))


def do_science_unifont():
    p = P("Assets", "MonoBehaviour", "ScienceUnifont.asset")
    if not os.path.exists(p):
        print("ScienceUnifont MISSING")
        return
    s = open(p, encoding="utf-8-sig", errors="replace").read()
    n0 = len(s)
    s = re.sub(r"(m_AtlasPopulationMode:\s*)\d+", r"\g<1>0", s)
    s = re.sub(r"(m_AtlasTextures:\n  - \{fileID: 2800000, guid: )[0-9a-f]{32}", r"\g<1>" + SPARE_ATLAS_GUID, s)
    open(p, "w", encoding="utf-8", newline="\n").write(s)
    changed = set_fallback_list(p, "m_FallbackFontAssetTable", UNIFONT_GUID)
    print("ScienceUnifont static+spare atlas, fallback=%s (len %d->%d)"
          % (changed, n0, os.path.getsize(p)))


def do_tmp_settings():
    p = P("Assets", "Resources", "TMP Settings.asset")
    if not os.path.exists(p):
        print("TMP Settings MISSING")
        return
    r = set_fallback_list(p, "m_fallbackFontAssets", UNIFONT_GUID)
    print("TMP Settings fallback -> %s" % ("unifont" if r else "already unifont"))


if __name__ == "__main__":
    do_atlases()
    do_unifont_asset()
    do_material()
    do_fallbacks()
    do_science_unifont()
    do_tmp_settings()
    print("done")
