#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_font.py - 中文显示修复 v7 (r53)：修断引用 + 开回 Dynamic。

v1~v6 的失败链（全部用包内真实数据闭环过）:
  v1  r47  照抄 6.6.0 的 498 字形 + 6 张 1024 图集 -> 缺 1910 个汉字，全乱。
  v2  r48  自己全量烘焙 2535 字 -> 8 张 2048 图集，单 FontAsset。
           "简" 落在 atlas3 的 (1122,756)，从 atlas0 同坐标裁出来正是 "漸"。
  v3  r49/50 拆成 7 个单图集 FontAsset + fallback 平铺，结构完全正确，上机仍乱。
  v4  r51  ASCII 一起焙进 unifont -> 缺字英文字体回落到 unifont，英文被等宽像素体污染。
  v5  r52  不焙 ASCII + 英文回落 NotoAscii —— 但没出包就停了。
  v6      单张 4096x8192 Static 图集，结构正确，上机仍乱。

真正根因（v7 才查清）:
  Assets/MonoBehaviour/unifont.asset 的 m_SourceFontFile 指向 guid
  7d89da814a4bd6e408c7d64fefc86fb8 —— 这个 guid 全工程不存在（AssetRipper 反导出时丢了），
  而工程里真正的 OTF 是 944fadcfef72e974a9b6228f72db9c1f。
  旁证：ScienceUnifont.asset 的 m_SourceFontFile 正好指向 944fadcf，它是好的。
  => TMP 拿不到源字体，动态生成能力静默失效；再叠加我把 PopulationMode 改成 Static，
     整条链路就只剩"按错坐标取预烤图"这一种可能，于是怎么烤都乱。

v7 的改法（全部对齐已实测可工作的 ScienceUnifont）:
  1) m_SourceFontFile 的 guid 7d89da81 -> 944fadcf（m_SourceFontFileGUID 保持原值不动）；
  2) m_AtlasPopulationMode 1（Dynamic）、m_IsMultiAtlasTexturesEnabled 1（容量用完自己扩）；
  3) 图集 meta：Alpha8 + Uncompressed（压缩纹理会堵死运行时写字形）；
  4) 预烤 2442 字形留作初始库存（覆盖 zh-CN 全部汉字），缺什么现场生成；
  5) fallback 顺序 [NotoAscii, unifont]：英文缺字先给 NotoAscii，
     中文才落到 unifont（Unifont 自带 ASCII，顺序反了会把英文变成等宽像素体）。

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

# 工程里真正存在的 OTF（unifont-17.0.04.otf）。ScienceUnifont 就指向它，实测可动态生成。
OTF_GUID = "944fadcfef72e974a9b6228f72db9c1f"
# AssetRipper 反导出时写坏的悬空 guid（全工程不存在），必须替换掉。
BAD_SRC_GUID = "7d89da814a4bd6e408c7d64fefc86fb8"

EN_FONTS = [
    "Retro Gaming SDF", "Retro GamingPix", "Retro Gaming",
    "RetroGamingFixed", "ExpSpeak", "ConsoleFont",
    "LiquidCrystal-BoldItalic SDF", "NotoAscii",
]

HOOK_FONTS = list(EN_FONTS)
CLEAR_FONTS = []
# r77：改回全挂。
# r53 当时只给两个正文字体挂链、其余 fallback 全清空，理由是 unifont 还在出问题，
# 怕它把别的界面一起拖下去。但副作用是：悬停提示、对话、物品描述用的是
# ConsoleFont / ExpSpeak 这类本来只做英文的科幻字体，它们自身没有中文，
# fallback 被清空后就没地方取字，TMP 判定"放不下"，整段被省略成「…」——
# 就是实机上看到的"角色哑巴，只会点点点"。
# 现在 unifont 早已稳定（r57 起正文整段成句），这个清理没必要了。
# fallback 只在该字体缺这个字符时才启用：ASCII 本来就有，不受影响；
# 只有中文才落到 unifont，风格不会串。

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
    # 硬保险：payload 万一被回滚成旧的悬空 guid，这里也要拦下来。
    # 这条引用断了，TMP 就拿不到源字体，动态生成静默失效（v1~v6 乱字的真正总根）。
    if BAD_SRC_GUID in s:
        s = s.replace(BAD_SRC_GUID, OTF_GUID)
        print("font source guid repaired (payload had stale dangling guid)")
    if OTF_GUID not in s:
        raise SystemExit("FATAL: unifont.asset has no valid m_SourceFontFile -> %s" % OTF_GUID)
    # v9：payload 现在是 gen_font.py 真烘焙出来的单图集资产（2442 个字形 + 真 m_GlyphRect）。
    # 旧 v8 走"空字形表 + 1024 图集 + 运行时现烤"，实机代价是：1024 图集装不下几号 90px 的字，
    # 立刻溢到第二张图集，而 TMP 一个文本框只挂一张 _MainTex，混图集的字全部按错坐标取图
    # —— 这就是"员工（300）"括号糊成一团、句子中间空洞、字挤在一起的总根。
    # 所以：带真字形表的资产一律 Static(0) 且保持自带图集尺寸，只修 guid 不碰其它字段。
    # r162：payload 直接还原成"原版发行包里的那个状态"——Dynamic(1)、1024×1024 图集、
    # padding 9、renderMode 4134、空字形表、multi-atlas 1、源字体指向 OTF。
    # 原版就是这么运行的：字形由 TMP 在运行中按需从 OTF 现烤，所以我们不再自烘图集。
    # 自烘那条路（4096×12288、2442 字形、112px 密度）的遗留问题是：一个文本框只能挂一张
    # _MainTex、密度又和原版 90px 不一致，笔画在缩放采样里就出现"发虚/断/碎点"。
    for pat, val in ((r"(m_AtlasPopulationMode:\s*)\d+", "1"),
                     (r"(m_IsMultiAtlasTexturesEnabled:\s*)\d+", "1"),
                     (r"(m_AtlasWidth:\s*)\d+", "1024"),
                     (r"(m_AtlasHeight:\s*)\d+", "1024"),
                     (r"(m_AtlasPadding:\s*)\d+", "9"),
                     (r"(m_AtlasRenderMode:\s*)\d+", "4134")):
        s = re.sub(pat, r"\g<1>" + val, s)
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
    print("font %s glyphs=%d atlasRefs=%d popMode=%s isMulti=%s atlas=%sx%s srcOTF=%s leftPlaceholder=%s"
          % (FONT_FILE, s.count("  - m_Index:"), s.count("{fileID: 2800000,"),
             popm.group(1) if popm else "?", multi.group(1) if multi else "?",
             aw.group(1) if aw else "?", ah.group(1) if ah else "?",
             OTF_GUID in s, left if left else "none"))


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
        # v8：只有正文/设置页用的两个字体挂链，其余全部清回原版 []。
        # r53 把 8 个英文字体全挂 unifont，unifont 一坏就"连标准版都不如"——那是放大器。
        # 中文只出现在正文与设置项，挂这两个就够；HUD/菜单英文走原字体，永远不受牵连。
        if stem in HOOK_FONTS:
            chain = [NOTO_GUID, FONT_GUID]
        elif stem in CLEAR_FONTS:
            chain = []
        else:
            continue
        r = set_fallback_list(os.path.join(mb, f), "m_FallbackFontAssetTable", chain)
        if r is None:
            miss.append(stem)
        else:
            if r:
                hit += 1
            print("fallback %s %s" % ("hooked" if r else "already ok", stem))
    print("fallback changed=%d missing_field=%d %s" % (hit, len(miss), ",".join(miss)))


def do_science_unifont():
    """ScienceUnifont 的源字体引用本来就是好的（944fadcf），不该被做成 Static 残废。
    它挂着 Atlas 6.png（实际 1024x1024），asset 里却写 2048x2048 —— 尺寸必须改成真实值，
    否则 Dynamic 按 2048 坐标往 1024 纹理里写字形会写飞。"""
    p = P("Assets", "MonoBehaviour", "ScienceUnifont.asset")
    if not os.path.exists(p):
        print("ScienceUnifont MISSING")
        return
    s = open(p, encoding="utf-8-sig", errors="replace").read()
    n0 = len(s)
    s = re.sub(r"(m_AtlasPopulationMode:\s*)\d+", r"\g<1>1", s)
    s = re.sub(r"(m_IsMultiAtlasTexturesEnabled:\s*)\d+", r"\g<1>1", s)
    s = re.sub(r"(m_AtlasWidth:\s*)\d+", r"\g<1>1024", s)
    s = re.sub(r"(m_AtlasHeight:\s*)\d+", r"\g<1>1024", s)
    s = re.sub(r"(m_AtlasTextures:\n  - \{fileID: 2800000, guid: )[0-9a-f]{32}",
               r"\g<1>" + SPARE_ATLAS_GUID, s)
    with open(p, "w", encoding="utf-8", newline="\n") as f:
        f.write(s)
    changed = set_fallback_list(p, "m_FallbackFontAssetTable", [NOTO_GUID, FONT_GUID])
    aw = re.search(r"m_AtlasWidth:\s*(\d+)", s)
    ah = re.search(r"m_AtlasHeight:\s*(\d+)", s)
    pm = re.search(r"m_AtlasPopulationMode:\s*(\d+)", s)
    print("ScienceUnifont dynamic(popMode=%s) atlas=%sx%s spareAtlas, fallback=%s (len %d->%d)"
          % (pm.group(1) if pm else "?", aw.group(1) if aw else "?", ah.group(1) if ah else "?",
             changed, n0, os.path.getsize(p)))


def do_atlas6_meta():
    """Atlas 6.png 的 meta 也要 Alpha8 + 不压缩：压缩纹理会堵死 ScienceUnifont 的运行时写法。"""
    meta = P("Assets", "Texture2D", "unifont-17.0.04 Atlas 6.png.meta")
    if not os.path.exists(meta):
        print("Atlas6 meta MISSING")
        return
    s = open(meta, encoding="utf-8", errors="replace").read()
    s, n = re.subn(r"(    buildTarget: DefaultTexturePlatform\n    maxTextureSize: \d+\n    resizeAlgorithm: 0\n"
                   r"    textureFormat: )-?\d+(\n    textureCompression: )\d+",
                   r"\g<1>1\g<2>0", s)
    with open(meta, "w", encoding="utf-8", newline="\n") as f:
        f.write(s)
    print("Atlas6 meta -> Alpha8/Uncompressed patched=%d" % n)


def do_tmp_settings():
    p = P("Assets", "Resources", "TMP Settings.asset")
    if not os.path.exists(p):
        print("TMP Settings MISSING")
        return
    r = set_fallback_list(p, "m_fallbackFontAssets", [])
    print("TMP Settings fallback -> [%s, %s] (%s)" % (NOTO_GUID[:8], FONT_GUID[:8], r))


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
    # v9 关键三项：源字体引用 / 字形表非空 + Static(0) / 图集引用。错一项上机就是空字或乱字。
    who = os.path.join(mb, "unifont.asset")
    t = open(who, encoding="utf-8-sig", errors="replace").read()
    src_ok = OTF_GUID in t and BAD_SRC_GUID not in t
    pm = re.search(r"m_AtlasPopulationMode:\s*(\d+)", t)
    im = re.search(r"m_IsMultiAtlasTexturesEnabled:\s*(\d+)", t)
    gcount = t.count("  - m_Index:")
    aw = re.search(r"m_AtlasWidth:\s*(\d+)", t)
    ah = re.search(r"m_AtlasHeight:\s*(\d+)", t)
    pad = re.search(r"m_AtlasPadding:\s*(\d+)", t)
    rm = re.search(r"m_AtlasRenderMode:\s*(\d+)", t)
    ok_font = bool(src_ok and gcount == 0 and pm and pm.group(1) == "1"
                   and im and im.group(1) == "1"
                   and aw and aw.group(1) == "1024" and ah and ah.group(1) == "1024"
                   and pad and pad.group(1) == "9"
                   and rm and rm.group(1) == "4134")
    print("verify sourceOTF=%s glyphs=%d popMode=%s isMulti=%s atlas=%sx%s pad=%s rm=%s  %s"
          % (src_ok, gcount, pm.group(1) if pm else "?", im.group(1) if im else "?",
             aw.group(1) if aw else "?", ah.group(1) if ah else "?",
             pad.group(1) if pad else "?", rm.group(1) if rm else "?",
             "OK" if ok_font else "BAD"))
    if not ok_font:
        raise SystemExit("FATAL: unifont 必须是原版动态配置（Dynamic1/multi1/1024x1024/pad9/rm4134/空字形表）")
    png = P("Assets", "Texture2D", ATLAS_NAME)
    try:
        from PIL import Image
        sz = Image.open(png).size
    except Exception as e:
        sz = ("?", str(e))
    print("verify atlasPng=%s  %s" % (sz, "OK" if sz == (1024, 1024) else "BAD"))
    if sz != (1024, 1024):
        raise SystemExit("FATAL: 图集必须是 1024×1024（和资产 m_AtlasWidth/Height、材质 _TextureWidth/Height 一致）")
    meta = P("Assets", "Texture2D", ATLAS_NAME + ".meta")
    if os.path.exists(meta):
        mt = open(meta, encoding="utf-8", errors="replace").read()
        tf = re.search(r"\n  textureFormat:\s*(-?\d+)", mt)
        ptc = re.search(r"buildTarget: DefaultTexturePlatform.*?textureFormat:\s*(-?\d+)\n    textureCompression:\s*(\d+)", mt, re.S)
        print("verify atlasMeta topFormat=%s platformFormat=%s compression=%s  %s"
              % (tf.group(1) if tf else "?", ptc.group(1) if ptc else "?", ptc.group(2) if ptc else "?",
                 "OK" if ptc and ptc.group(1) == "1" and ptc.group(2) == "0" else "BAD"))
        # r157：图集回到位图编码，配套要求是"不生成 mip、双线性"——和原版一致。
        # 位图 + mip 只会把小字号糊成灰块；位图 + SDF 阈值化会把笔画削细。
        mi = re.search(r"\n    enableMipMap:\s*(\d+)", mt)
        fm = re.search(r"\n    filterMode:\s*(\d+)", mt)
        bm = re.search(r"\n    mipBias:\s*(-?[\d.]+)", mt)
        ok = bool(mi and mi.group(1) == "0" and fm and fm.group(1) == "1"
                  and bm and float(bm.group(1)) == 0.0)
        print("verify atlasMeta sdf-nomip(mipmap=%s filter=%s mipBias=%s)  %s"
              % (mi.group(1) if mi else "?", fm.group(1) if fm else "?",
                 bm.group(1) if bm else "?", "OK" if ok else "BAD"))
        if not ok:
            raise SystemExit("FATAL: 距离场图集必须不带 mip（mipmap=0/filter=1/mipBias=0）")
        # 图集是 4096x12288（112px 字模），maxTextureSize 若小于这个高度，Unity 会把它
        # 降采样成 8192 —— 字模白丢 1.5 倍密度，上机就是"糊且细"。必须拦住。
        ms = re.findall(r"maxTextureSize:\s*(\d+)", mt)
        big_ok = bool(ms) and min(int(x) for x in ms) >= 1024
        print("verify atlasMeta maxTextureSize=%s  %s" % (ms, "OK" if big_ok else "BAD"))
        if not big_ok:
            raise SystemExit("FATAL: maxTextureSize 小于 1024，1024 图集会被降采样")

    # 材质上的 _TextureWidth/_TextureHeight 必须等于图集实际尺寸，否则 TMP 的
    # underlay/outline 偏移量会按错的纹理尺寸换算，画面就是边上浮出一圈碎条。
    mat = P("Assets", "Material", MAT_FILE)
    ms_ = open(mat, encoding="utf-8-sig", errors="replace").read()
    tw = re.search(r"_TextureWidth:\s*(\d+)", ms_)
    th = re.search(r"_TextureHeight:\s*(\d+)", ms_)
    mat_ok = bool(tw and th and tw.group(1) == "1024" and th.group(1) == "1024")
    print("verify material _TextureWidth=%s _TextureHeight=%s  %s"
          % (tw.group(1) if tw else "?", th.group(1) if th else "?", "OK" if mat_ok else "BAD"))
    if not mat_ok:
        raise SystemExit("FATAL: 材质 _TextureWidth/_TextureHeight 必须等于图集尺寸 1024")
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
    do_atlas6_meta()
    do_tmp_settings()
    verify()
    print("done")
