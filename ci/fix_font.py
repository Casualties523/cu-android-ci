#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_font.py - 中文显示修复 v5 (r49).

r47/r48 全乱的真正根因（已用包内真实数据闭环）:
  TMP_MaterialManager.GetFallbackMaterial(源材质, 目标材质) 只搬运一张 _MainTex。
  中文全部经 fallback 从 unifont 取字形时，不管字形排在第几张图集，渲染都统一用
  m_AtlasTextures[0] 的那张纹理采样 —— 于是每个字都在 atlas0 里按错误坐标取到
  别的字。
  实证: "简" 在 atlas3 的 (1122,756)，从 atlas0 同坐标裁出来正是 "漸"，
        与 r48 上机截图里 "简体中文" 显示成 "漸固 爷" 完全对上。
  旁证: r46 文字内容正确但压扁，正是因为那一次全部落在单张图集里。

修法: 把 unifont 拆成 7 个单图集 FontAsset（每个只引用自己那张 2048 图集），
     平铺挂进所有字体的 fallback 列表。这样每一级的 fallback material 各自
     绑对自己的图集，完全不依赖 TMP 的多图集渲染路径。

产物:
  1) 7 张 2048 图集 (Alpha8)，共 2534 个字形 / 2369 个汉字；
  2) unifont.asset + unifont1..6.asset，各 1 张图集，Static；
  3) unifont.asset + unifont1..6.mat，各自 _MainTex 指向自己的图集；
  4) 8 个英文字体 + TMP Settings fallback = [uf0..uf6]；
  5) ScienceUnifont(只被 EndLab.prefab 用) 改 Static + 独立空图集 + 同样 fallback。

用法: python fix_font.py <ExportedProject 路径>
"""
import os
import re
import sys

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

HERE = os.path.dirname(os.path.abspath(__file__))
REF = os.path.join(HERE, "fontbake", "payload")

# (工程内图集文件名, payload 文件名, 图集 guid)  —— 顺序即 atlasIndex
ATLAS = [
    ("unifont-17.0.04 Atlas.png",   "atlas_00.png", "78bbb9be19b6ce5408c21cf1cd95b2ea"),
    ("unifont-17.0.04 Atlas 1.png", "atlas_01.png", "d75c03ba5ab74424ea3606298dcdf5dc"),
    ("unifont-17.0.04 Atlas 2.png", "atlas_02.png", "b5b38c4b7095ecf458b261a136e70b55"),
    ("unifont-17.0.04 Atlas 3.png", "atlas_03.png", "f2dda94ed0f06824e9cfb41f50cc6b00"),
    ("unifont-17.0.04 Atlas 4.png", "atlas_04.png", "5b67f83e751db8648b8964c0191b24bc"),
    ("unifont-17.0.04 Atlas 5.png", "atlas_05.png", "882c22f0dc5371c4f80d9db7cd3ec254"),
    ("unifont-17.0.04 Atlas 7.png", "atlas_06.png", "7f3c1e5a9d2b4c8e8a1f6d0b3c9e2a54"),
]

# 7 个单图集 FontAsset：uf0 沿用现有 unifont.asset 的 guid
FONT_GUIDS = [
    "97f1144a63aaea9499cf4ab051519420",
    "a1c73e5b2d8f4e6ab9c04d1f7e2b3a51",
    "a2c73e5b2d8f4e6ab9c04d1f7e2b3a52",
    "a3c73e5b2d8f4e6ab9c04d1f7e2b3a53",
    "a4c73e5b2d8f4e6ab9c04d1f7e2b3a54",
    "a5c73e5b2d8f4e6ab9c04d1f7e2b3a55",
    "a6c73e5b2d8f4e6ab9c04d1f7e2b3a56",
]
FONT_FILES = ["unifont.asset", "unifont1.asset", "unifont2.asset", "unifont3.asset",
              "unifont4.asset", "unifont5.asset", "unifont6.asset"]

# 7 个材质：mat0 沿用现有材质
MAT_GUIDS = [
    "168d5606a7b4f4345928486d1ac38243",
    "b1d84f6c3e9a5b7c0d2e4f6a8b0c1d62",
    "b2d84f6c3e9a5b7c0d2e4f6a8b0c1d63",
    "b3d84f6c3e9a5b7c0d2e4f6a8b0c1d64",
    "b4d84f6c3e9a5b7c0d2e4f6a8b0c1d65",
    "b5d84f6c3e9a5b7c0d2e4f6a8b0c1d66",
    "b6d84f6c3e9a5b7c0d2e4f6a8b0c1d67",
]
MAT_FILES = ["unifont-17.0.04 Atlas Material_0.mat", "unifont1.mat", "unifont2.mat",
             "unifont3.mat", "unifont4.mat", "unifont5.mat", "unifont6.mat"]

SCI_GUID = "8e37a3f38e76db04f87987a4ccc89d9f"
SPARE_ATLAS_GUID = "a8c99e80d739b964d9c6e07bf28e7d25"   # Atlas 6.png，独立空图集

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


def do_atlases():
    tex = P("Assets", "Texture2D")
    ok = 0
    for name, src_name, _g in ATLAS:
        src = os.path.join(REF, src_name)
        if not os.path.exists(src):
            print("atlas skip (no payload) %s" % src_name)
            continue
        n = copy_bin(src, os.path.join(tex, name))
        # meta 必须一起拷：Release 的原始工程里没有 Atlas 7.png.meta（它是构建时生成的），
        # 不拷的话 Unity 会自己分配一个随机 guid，字体资产引用的 guid 就悬空，
        # 该图集不会被任何资源引用，直接打不进包（r49 就是这么丢了第 7 张）。
        msrc = os.path.join(REF, src_name + ".meta")
        if os.path.exists(msrc):
            copy_bin(msrc, os.path.join(tex, name + ".meta"))
        ok += 1
        print("atlas %s -> %s (%d bytes) meta=%s" % (src_name, name, n, os.path.exists(msrc)))
    print("atlas total %d" % ok)


def do_fonts():
    mb = P("Assets", "MonoBehaviour")
    for i, (fn, fg) in enumerate(zip(FONT_FILES, FONT_GUIDS)):
        src = os.path.join(REF, "uf_%d.asset" % i)
        if not os.path.exists(src):
            print("font skip (no payload) uf_%d" % i)
            continue
        s = open(src, encoding="utf-8").read()
        s = s.replace("__ATLAS_GUID_%d__" % i, ATLAS[i][2])
        s = s.replace("__MAT_GUID_%d__" % i, MAT_GUIDS[i])
        left = re.findall(r"__[A-Z_]+_\d+__", s)
        dst = os.path.join(mb, fn)
        with open(dst, "w", encoding="utf-8", newline="\n") as f:
            f.write(s)
        if not os.path.exists(dst + ".meta"):
            with open(dst + ".meta", "w", encoding="utf-8", newline="\n") as f:
                f.write(META_FONT % fg)
        print("font %s <- uf_%d glyphs=%d atlasRefs=%d popMode=%s leftPlaceholder=%s"
              % (fn, i, s.count("  - m_Index:"), s.count("{fileID: 2800000,"),
                 (re.search(r"m_AtlasPopulationMode:\s*(\d+)", s) or ["", "?"])[1]
                 if re.search(r"m_AtlasPopulationMode:\s*(\d+)", s) else "?",
                 left if left else "none"))


def do_materials():
    mp = P("Assets", "Material")
    tpl_path = os.path.join(mp, MAT_FILES[0])
    if not os.path.exists(tpl_path):
        print("material template MISSING")
        return
    tpl = open(tpl_path, encoding="utf-8-sig", errors="replace").read()
    for i, (fn, mg) in enumerate(zip(MAT_FILES, MAT_GUIDS)):
        dst = os.path.join(mp, fn)
        s = re.sub(r"(      _MainTex:\n        m_Texture: \{fileID: 2800000, guid: )[0-9a-f]{32}",
                   r"\g<1>" + ATLAS[i][2], tpl)
        s = re.sub(r"(m_Name: ).*", r"\g<1>unifont%d Material" % i, s, count=1)
        with open(dst, "w", encoding="utf-8", newline="\n") as f:
            f.write(s)
        if not os.path.exists(dst + ".meta"):
            with open(dst + ".meta", "w", encoding="utf-8", newline="\n") as f:
                f.write(META_MAT % mg)
        hit = ATLAS[i][2] in s
        print("material %s -> atlas%d ok=%s" % (fn, i, hit))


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
        r = set_fallback_list(os.path.join(mb, f), "m_FallbackFontAssetTable", FONT_GUIDS)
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
    changed = set_fallback_list(p, "m_FallbackFontAssetTable", FONT_GUIDS)
    print("ScienceUnifont static+spare atlas, fallback=%s (len %d->%d)"
          % (changed, n0, os.path.getsize(p)))


def do_tmp_settings():
    p = P("Assets", "Resources", "TMP Settings.asset")
    if not os.path.exists(p):
        print("TMP Settings MISSING")
        return
    r = set_fallback_list(p, "m_fallbackFontAssets", FONT_GUIDS)
    print("TMP Settings fallback -> 7 unifont shards (%s)" % r)


def verify():
    mb = P("Assets", "MonoBehaviour")
    total_g = 0
    dup = {}
    for i, fn in enumerate(FONT_FILES):
        p = os.path.join(mb, fn)
        if not os.path.exists(p):
            continue
        s = open(p, encoding="utf-8-sig", errors="replace").read()
        gs = s.count("  - m_Index:")
        total_g += gs
        refs = re.findall(r"m_AtlasTextures:\n  - \{fileID: 2800000, guid: ([0-9a-f]{32})", s)
        okref = len(refs) == 1 and refs[0] == ATLAS[i][2]
        for u in re.findall(r"m_Unicode:\s*(\d+)", s):
            dup[u] = dup.get(u, 0) + 1
        print("verify %-16s glyphs=%-5d atlasRef=%s %s" % (fn, gs, refs, "OK" if okref else "BAD"))
    cross = {u: c for u, c in dup.items() if c > 1}
    print("verify total glyphs=%d  unique=%d  cross-asset-dup=%d %s"
          % (total_g, len(dup), len(cross), list(cross.items())[:5]))


if __name__ == "__main__":
    do_atlases()
    do_fonts()
    do_materials()
    do_fallbacks()
    do_science_unifont()
    do_tmp_settings()
    verify()
    print("done")
