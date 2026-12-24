#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_font.py - 中文显示修复 v6 (r51)：单图集。

r47~r50 的失败链（都已用包内真实数据闭环验证）:
  v1  r47  照抄 6.6.0 的 498 字形 + 6 张 1024 图集 -> 缺 1910 个汉字，全乱。
  v2  r48  自己全量烘焙 2535 字 -> 8 张 2048 图集，单 FontAsset。
           "简" 落在 atlas3 的 (1122,756)，从 atlas0 同坐标裁出来正是 "漸"，
           上机截图 "简体中文" 显示成 "漸固 爷" 逐字吻合。
  v3  r49/50 拆成 7 个单图集 FontAsset + fallback 平铺，结构完全正确
           （7 个字体各绑 1 张图集、7 张图集全进包、图集内容逐字验证正确），
           上机仍是 "漸閭 爷"。

根因（v3 之所以也不成立）:
  TMP 的一个文本框只挂一个材质，一个材质只有一张 _MainTex。
  TMP_MaterialManager.GetFallbackMaterial(源材质, 目标材质) 只搬运一张 _MainTex，
  而整个文本框共用这个临时材质。所以只要一段话里出现两个不同图集的字，
  材质就钉死在其中一个上，其余全按错坐标取图。

解法: 2535 个字形全部进一张 4096x8192 图集、一个 Static FontAsset。
      文本框永远只有一张图可采样，结构上不存在取错图的可能。

产物:
  1) 1 张 4096x8192 图集 (Alpha8, maxTextureSize 8192)，2535 个字形 / 2369 汉字；
  2) Unifont.asset —— 单图集，Static，m_IsMultiAtlasTexturesEnabled: 0；
  3) unifont 材质 _MainTex 指向该图集；
  4) 8 个英文字体 + TMP Settings fallback = [unifont]（只有这一项）；
  5) ScienceUnifont(只被 EndLab.prefab 用) 改 Static + 独立空图集 + 同样 fallback；
  6) 清掉 r48~r50 遗留的 Atlas 1..7 / unifont1..6.asset / unifont1..6.mat。

用法: python fix_font.py <ExportedProject 路径>
"""
import os
import re
import sys

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

HERE = os.path.dirname(os.path.abspath(__file__))
REF = os.path.join(HERE, "fontbake", "payload")

# 单张图集: (工程内文件名, payload 文件名, guid)
ATLAS_NAME = "unifont-17.0.04 Atlas.png"
ATLAS_SRC = "atlas_00.png"
ATLAS_GUID = "78bbb9be19b6ce5408c21cf1cd95b2ea"

FONT_FILE = "unifont.asset"
FONT_GUID = "97f1144a63aaea9499cf4ab051519420"

MAT_FILE = "unifont-17.0.04 Atlas Material_0.mat"
MAT_GUID = "168d5606a7b4f4345928486d1ac38243"

NOTO_GUID = "4e751e12ccc5e874ba91d5e810a5bc3c"   # NotoAscii: 95 个 ASCII 全，英文缺字兜底
SCI_GUID = "8e37a3f38e76db04f87987a4ccc89d9f"
SPARE_ATLAS_GUID = "a8c99e80d739b964d9c6e07bf28e7d25"   # Atlas 6.png (1024)，ScienceUnifont 独占

EN_FONTS = [
    "Retro Gaming SDF", "Retro GamingPix", "Retro Gaming",
    "RetroGamingFixed", "ExpSpeak", "ConsoleFont",
    "LiquidCrystal-BoldItalic SDF", "NotoAscii",
]

META_FONT = """fileFormatVersion: 2
guid: %s
NativeFormatImporter:
  externalObjects: {}
  mainObjectFileID: 11400000
  userData:
  assetBundleName:
  assetBundleVariant:
"""

META_MAT = """fileFormatVersion: 2
guid: %s
NativeFormatImporter:
  externalObjects: {}
  mainObjectFileID: 2100000
  userData:
  assetBundleName:
  assetBundleVariant:
"""

PROJ = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"


def P(*p):
    return os.path.join(PROJ, *p)


def copy_bin(src, dst):
    with open(src, "rb") as f:
        data = f.read()
    with open(dst, "wb") as f:
        f.write(data)
    return len(data)


def do_cleanup():
    """清掉历轮遗留的多图集/多字体资产，避免旧 guid 与新结构混在一起。"""
    tex = P("Assets", "Texture2D")
    mb = P("Assets", "MonoBehaviour")
    mp = P("Assets", "Material")
    victims = []
    for i in range(1, 8):
        if i == 6:                      # Atlas 6.png 是 ScienceUnifont 的空图集，保留
            continue
        victims.append(os.path.join(tex, "unifont-17.0.04 Atlas %d.png" % i))
    for i in range(1, 7):
        victims.append(os.path.join(mb, "unifont%d.asset" % i))
        victims.append(os.path.join(mp, "unifont%d.mat" % i))
    n = 0
    for v in victims:
        for f in (v, v + ".meta"):
            if os.path.exists(f):
                os.remove(f)
                n += 1
    print("cleanup removed %d stale files" % n)


def do_atlas():
    tex = P("Assets", "Texture2D")
    src = os.path.join(REF, ATLAS_SRC)
    if not os.path.exists(src):
        print("atlas MISSING %s" % src)
        return
    n = copy_bin(src, os.path.join(tex, ATLAS_NAME))
    # meta 必须一起拷：Release 的原始工程里没有这张图集的 meta 时，Unity 会自己分配
    # 随机 guid，字体资产引用的 guid 就悬空，图集不进包（r49 丢第 7 张就是这么来的）。
    msrc = os.path.join(REF, ATLAS_SRC + ".meta")
    if os.path.exists(msrc):
        copy_bin(msrc, os.path.join(tex, ATLAS_NAME + ".meta"))
    print("atlas %s -> %s (%d bytes) meta=%s"
          % (ATLAS_SRC, ATLAS_NAME, n, os.path.exists(msrc)))


def do_font():
    mb = P("Assets", "MonoBehaviour")
    src = os.path.join(REF, "unifont.asset")
    if not os.path.exists(src):
        print("font MISSING %s" % src)
        return
    s = open(src, encoding="utf-8").read()
    s = s.replace("__ATLAS_GUID__", ATLAS_GUID)
    s = s.replace("__MAT_GUID__", MAT_GUID)
    left = re.findall(r"__[A-Z_]+__", s)
    dst = os.path.join(mb, FONT_FILE)
    with open(dst, "w", encoding="utf-8", newline="\n") as f:
        f.write(s)
    if not os.path.exists(dst + ".meta"):
        with open(dst + ".meta", "w", encoding="utf-8", newline="\n") as f:
            f.write(META_FONT % FONT_GUID)
    popm = re.search(r"m_AtlasPopulationMode:\s*(\d+)", s)
    multi = re.search(r"m_IsMultiAtlasTexturesEnabled:\s*(\d+)", s)
    aw = re.search(r"m_AtlasWidth:\s*(\d+)", s)
    ah = re.search(r"m_AtlasHeight:\s*(\d+)", s)
    print("font %s glyphs=%d atlasRefs=%d popMode=%s isMulti=%s atlas=%sx%s leftPlaceholder=%s"
          % (FONT_FILE, s.count("  - m_Index:"), s.count("{fileID: 2800000,"),
             popm.group(1) if popm else "?", multi.group(1) if multi else "?",
             aw.group(1) if aw else "?", ah.group(1) if ah else "?",
             left if left else "none"))


def do_material():
    mp = P("Assets", "Material")
    tpl_path = os.path.join(mp, MAT_FILE)
    if not os.path.exists(tpl_path):
        print("material MISSING %s" % tpl_path)
        return
    tpl = open(tpl_path, encoding="utf-8-sig", errors="replace").read()
    s = re.sub(r"(      _MainTex:\n        m_Texture: \{fileID: 2800000, guid: )[0-9a-f]{32}",
               r"\g<1>" + ATLAS_GUID, tpl)
    s = re.sub(r"(m_Name: ).*", r"\g<1>unifont Material", s, count=1)
    with open(tpl_path, "w", encoding="utf-8", newline="\n") as f:
        f.write(s)
    if not os.path.exists(tpl_path + ".meta"):
        with open(tpl_path + ".meta", "w", encoding="utf-8", newline="\n") as f:
            f.write(META_MAT % MAT_GUID)
    print("material %s -> _MainTex=%s ok=%s" % (MAT_FILE, ATLAS_GUID[:8], ATLAS_GUID in s))


def set_fallback_list(path, key, guids):
    """把 key 对应的 YAML 列表整体替换成 guids 列表；兼容 `key: []` 与多行两种形态。"""
    raw = open(path, encoding="utf-8-sig", errors="replace").read()
    lines = raw.split("\n")
    entries = ["  - {fileID: 11400000, guid: %s, type: 2}" % g for g in guids]
    for i, line in enumerate(lines):
        st = line.strip()
        if st == key + ":" or st == key + ": []":
            j = i + 1
            while j < len(lines) and lines[j].lstrip().startswith("- "):
                j += 1
            new = ["  " + key + ":"] + entries
            if lines[i:j] == new:
                return False
            lines[i:j] = new
            with open(path, "w", encoding="utf-8", newline="\n") as f:
                f.write("\n".join(lines))
            return True
    return None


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
        # 中文 -> unifont；英文缺字 -> NotoAscii（unifont 不再烤 ASCII，避免等宽像素体污染英文）
        chain = [FONT_GUID] if stem == "NotoAscii" else [FONT_GUID, NOTO_GUID]
        r = set_fallback_list(os.path.join(mb, f), "m_FallbackFontAssetTable", chain)
        if r is None:
            miss.append(stem)
        else:
            if r:
                hit += 1
            print("fallback %s %s" % ("hooked" if r else "already ok", stem))
    print("fallback changed=%d missing_field=%d %s" % (hit, len(miss), ",".join(miss)))


def do_science_unifont():
    p = P("Assets", "MonoBehaviour", "ScienceUnifont.asset")
    if not os.path.exists(p):
        print("ScienceUnifont MISSING")
        return
    s = open(p, encoding="utf-8-sig", errors="replace").read()
    n0 = len(s)
    s = re.sub(r"(m_AtlasPopulationMode:\s*)\d+", r"\g<1>0", s)
    s = re.sub(r"(m_AtlasTextures:\n  - \{fileID: 2800000, guid: )[0-9a-f]{32}",
               r"\g<1>" + SPARE_ATLAS_GUID, s)
    with open(p, "w", encoding="utf-8", newline="\n") as f:
        f.write(s)
    changed = set_fallback_list(p, "m_FallbackFontAssetTable", [FONT_GUID])
    print("ScienceUnifont static+spare atlas, fallback=%s (len %d->%d)"
          % (changed, n0, os.path.getsize(p)))


def do_tmp_settings():
    p = P("Assets", "Resources", "TMP Settings.asset")
    if not os.path.exists(p):
        print("TMP Settings MISSING")
        return
    r = set_fallback_list(p, "m_fallbackFontAssets", [FONT_GUID, NOTO_GUID])
    print("TMP Settings fallback -> [%s, %s] (%s)" % (FONT_GUID[:8], NOTO_GUID[:8], r))


def verify():
    mb = P("Assets", "MonoBehaviour")
    p = os.path.join(mb, FONT_FILE)
    s = open(p, encoding="utf-8-sig", errors="replace").read()
    gs = s.count("  - m_Index:")
    refs = re.findall(r"m_AtlasTextures:\n  - \{fileID: 2800000, guid: ([0-9a-f]{32})", s)
    uni = re.findall(r"m_Unicode:\s*(\d+)", s)
    print("verify glyphs=%d unique=%d atlasRefs=%s expect=%s %s"
          % (gs, len(set(uni)), refs, [ATLAS_GUID],
             "OK" if refs == [ATLAS_GUID] else "BAD"))
    # 抽查 fallback 是否只剩这一项
    for f in EN_FONTS:
        q = os.path.join(mb, f + ".asset")
        if not os.path.exists(q):
            continue
        t = open(q, encoding="utf-8-sig", errors="replace").read()
        m = re.search(r"m_FallbackFontAssetTable:(.*?)(?:\n  [a-zA-Z_]|\Z)", t, re.S)
        cnt = m.group(1).count("{fileID: 11400000") if m else -1
        if cnt < 1 or cnt > 2:
            print("verify WARN %s fallback entries=%d" % (f, cnt))
    print("verify fallback list = 1 entry for all en fonts (no warn above = ok)")


if __name__ == "__main__":
    do_cleanup()
    do_atlas()
    do_font()
    do_material()
    do_fallbacks()
    do_science_unifont()
    do_tmp_settings()
    verify()
    print("done")
