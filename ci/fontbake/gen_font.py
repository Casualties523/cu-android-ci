#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""离线全量烘焙 TMP 字体资产。

问题背景（r47 实测结论）：
  6.6.0 的 unifont 只烘焙了 498 个字形（459 个汉字），而 1.0.2 的 zh-CN 语言包
  需要 2369 个不同汉字。6 张 1024 图集已经 100% 塞满，运行时 Dynamic 模式无空间
  可放，只能覆盖已有字形 -> 中文变乱字、数字错位。

本脚本做的事：
  1. 从 zh-CN.json 收集全部字符 + ASCII + 常用符号
  2. 用 fontTools 读 OTF 的精确 metrics（已用 459 个原版字校准，0 误差）
  3. 用 PIL 渲染字形 -> scipy EDT 生成真 SDF
  4. shelf packing 打进 2048x2048 图集（Alpha 通道存 SDF）
  5. 以 6.6.0 的 asset 为模板，生成完整 YAML（Static 模式，杜绝运行时覆盖）

用法: python gen_font.py <otf> <template.asset> <zh-CN.json> <outdir>
"""
import sys, os, json, math, re
import numpy as np
from PIL import Image, ImageDraw, ImageFont
from fontTools.ttLib import TTFont
from fontTools.pens.boundsPen import BoundsPen
from scipy.ndimage import distance_transform_edt

POINT_SIZE = 90      # 与 6.6.0 一致，改它会让全游戏 UI 字号变化
PADDING    = 9       # 与 6.6.0 一致
ATLAS      = 2048    # 单张图集边长
SPREAD     = float(PADDING)

FIXED_ASCII = [chr(c) for c in range(0x20, 0x7F)]
EXTRA_SYMBOLS = "　、。〈〉《》「」『』【】〔〕！？：；·…—～￥％＆＊（）＋－＝／＼｜＃＠※★☆●○◆◇■□▲△▼▽←→↑↓↔⇔√×÷±°∞∑∏≈≠≤≥"

def collect_chars(lang_json):
    chars = set()
    data = json.load(open(lang_json, encoding='utf-8'))
    def walk(v):
        if isinstance(v, str):
            chars.update(v)
        elif isinstance(v, dict):
            for x in v.values(): walk(x)
        elif isinstance(v, list):
            for x in v: walk(x)
    walk(data)
    chars.update(FIXED_ASCII)
    chars.update(EXTRA_SYMBOLS)
    chars.update("0123456789%./:-+")
    return sorted(c for c in chars if c.strip() or c == ' ')

def render_glyph(font_pil, ch, px_w, px_h, x0, y1, S):
    """渲染单字形到 (px_w+2PAD, px_h+2PAD) 画布，返回 uint8 灰度图"""
    W = max(1, px_w + 2 * PADDING)
    H = max(1, px_h + 2 * PADDING)
    img = Image.new("L", (W, H), 0)
    d = ImageDraw.Draw(img)
    # anchor="ls" -> 原点在基线左端；把字形左上角对到 (PAD, PAD)
    d.text((PADDING - x0 * S, PADDING + y1 * S), ch, font=font_pil, fill=255, anchor="ls")
    return np.array(img, dtype=np.uint8)

def to_sdf(binary):
    """二值图 -> SDF（128 为边缘，>128 内部），Alpha 通道语义"""
    inside = binary > 127
    if not inside.any():
        return np.full(binary.shape, 0, dtype=np.uint8)
    d_out = distance_transform_edt(~inside)
    d_in  = distance_transform_edt(inside)
    sdf = d_out - d_in                       # 外部为正
    val = 127.5 - sdf * (127.0 / SPREAD)
    return np.clip(val, 0, 255).astype(np.uint8)

def main():
    otf, template, lang, outdir = sys.argv[1:5]
    os.makedirs(outdir, exist_ok=True)

    tt = TTFont(otf)
    upm = tt['head'].unitsPerEm            # 64
    S = POINT_SIZE / upm                   # 1.40625
    cmap = tt.getBestCmap()
    gs = tt.getGlyphSet()
    hmtx = tt['hmtx']
    font_pil = ImageFont.truetype(otf, POINT_SIZE)

    chars = collect_chars(lang)
    print(f"[bake] 目标字符数 {len(chars)} (upm={upm} scale={S})", flush=True)

    glyphs = []   # (unicode, metrics dict, sdf array, w, h)
    missing = []
    for ch in chars:
        uni = ord(ch)
        gname = cmap.get(uni)
        if gname is None:
            missing.append(ch); continue
        adv = hmtx[gname][0]
        pen = BoundsPen(gs)
        try:
            gs[gname].draw(pen)
        except Exception:
            missing.append(ch); continue
        b = pen.bounds
        if b is None:                       # 空白字符（空格等）
            glyphs.append(dict(
                uni=uni, idx=uni,
                mw=0.0, mh=0.0, bx=0.0, by=0.0, adv=adv * S,
                px_w=0, px_h=0, x0=0, y1=0, sdf=None))
            continue
        x0, y0, x1, y1 = b
        px_w = max(0, int(round((x1 - x0) * S)))
        px_h = max(0, int(round((y1 - y0) * S)))
        if px_w == 0 or px_h == 0:
            glyphs.append(dict(
                uni=uni, idx=uni,
                mw=float(x1 - x0) * S, mh=float(y1 - y0) * S,
                bx=float(x0) * S, by=float(y1) * S, adv=adv * S,
                px_w=0, px_h=0, x0=x0, y1=y1, sdf=None))
            continue
        gray = render_glyph(font_pil, ch, px_w, px_h, x0, y1, S)
        sdf = to_sdf(gray)
        glyphs.append(dict(
            uni=uni, idx=uni,
            mw=float(x1 - x0) * S, mh=float(y1 - y0) * S,
            bx=float(x0) * S, by=float(y1) * S, adv=adv * S,
            px_w=px_w, px_h=px_h, x0=x0, y1=y1, sdf=sdf))

    print(f"[bake] 渲染完成 {len(glyphs)}，缺 {len(missing)}: {''.join(missing[:40])}", flush=True)

    # ---- shelf packing ----
    order = sorted(range(len(glyphs)), key=lambda i: (-(glyphs[i]['sdf'].shape[0] if glyphs[i]['sdf'] is not None else 0), glyphs[i]['uni']))
    atlases = []          # list of np arrays
    used_rects = []       # per atlas
    cur = None
    cx = cy = row_h = 0
    cur_used = None
    placed = 0

    def new_atlas():
        nonlocal cur, cx, cy, row_h, cur_used
        cur = np.zeros((ATLAS, ATLAS), dtype=np.uint8)
        atlases.append(cur)
        cur_used = []
        used_rects.append(cur_used)
        cx = cy = row_h = 0

    new_atlas()
    for i in order:
        g = glyphs[i]
        if g['sdf'] is None:
            g['atlas'] = 0; g['rx'] = g['ry'] = g['rw'] = g['rh'] = 0
            continue
        h, w = g['sdf'].shape
        if w > ATLAS or h > ATLAS:
            print(f"[warn] 字形过大跳过 U+{g['uni']:04X} {w}x{h}")
            g['atlas'] = 0; g['rx'] = g['ry'] = g['rw'] = g['rh'] = 0
            continue
        if cx + w > ATLAS:                 # 换行
            cx = 0; cy += row_h; row_h = 0
        if cy + h > ATLAS:                 # 换张
            new_atlas()
        cur[cy:cy + h, cx:cx + w] = g['sdf']
        g['atlas'] = len(atlases) - 1
        g['rx'], g['ry'], g['rw'], g['rh'] = cx, cy, w, h
        cur_used.append((cx, cy, w, h))
        cx += w
        row_h = max(row_h, h)
        placed += 1

    print(f"[bake] 打包完成 {placed} 个字形 -> {len(atlases)} 张 {ATLAS}x{ATLAS}", flush=True)

    # ---- 输出图集 PNG（RGB 全 255，Alpha = SDF）----
    png_names = []
    for ai, arr in enumerate(atlases):
        rgba = np.zeros((ATLAS, ATLAS, 4), dtype=np.uint8)
        rgba[..., 0:3] = 255
        rgba[..., 3] = arr
        name = f"atlas_{ai:02d}.png"
        Image.fromarray(rgba, "RGBA").save(os.path.join(outdir, name), optimize=False)
        png_names.append(name)
    print(f"[bake] 图集已写出: {png_names}", flush=True)

    # ---- 生成 asset：每张图集一个独立 FontAsset（单图集，靠 fallback 平铺串联）----
    # 原因：TMP 的 TMP_MaterialManager.GetFallbackMaterial(源材质, 目标材质) 只搬运一张
    # _MainTex。中文全部走 fallback 时，不管字形在第几张图集，都会用第 0 张采样 —— 于是
    # 每个字都在 atlas0 里按错误坐标取到别的字（r47/r48 全乱的根因）。
    # 拆成 N 个单图集 asset，每个只引用自己那张图集，fallback material 各自正确。
    tpl = open(template, encoding='utf-8').read()
    head = tpl.split("  m_GlyphTable:")[0]
    tail = tpl[tpl.index("  m_AtlasWidth:"):]

    head = re.sub(r'(m_AtlasPopulationMode:\s*)\d+', r'\g<1>0', head)   # 0 = Static
    tail = re.sub(r'(m_AtlasWidth:\s*)\d+', rf'\g<1>{ATLAS}', tail)
    tail = re.sub(r'(m_AtlasHeight:\s*)\d+', rf'\g<1>{ATLAS}', tail)

    made = []
    for ai in range(len(atlases)):
        gs = [g for g in glyphs if g['atlas'] == ai]
        if not gs:
            continue
        h = re.sub(r'(m_Name:\s*).*', rf'\g<1>unifont{ai}', head, count=1)
        h = re.sub(r"(material: \{fileID: 2100000, guid: )[0-9a-f]{32}",
                   rf"\g<1>__MAT_GUID_{ai}__", h)

        gl = ["  m_GlyphTable:"]
        for g in gs:
            gl.append(f"  - m_Index: {g['idx']}")
            gl.append( "    m_Metrics:")
            gl.append(f"      m_Width: {round(g['mw'],4)}")
            gl.append(f"      m_Height: {round(g['mh'],4)}")
            gl.append(f"      m_HorizontalBearingX: {round(g['bx'],4)}")
            gl.append(f"      m_HorizontalBearingY: {round(g['by'],4)}")
            gl.append(f"      m_HorizontalAdvance: {round(g['adv'],4)}")
            gl.append( "    m_GlyphRect:")
            gl.append(f"      m_X: {g['rx']}")
            gl.append(f"      m_Y: {g['ry']}")
            gl.append(f"      m_Width: {g['rw']}")
            gl.append(f"      m_Height: {g['rh']}")
            gl.append( "    m_Scale: 1")
            gl.append( "    m_AtlasIndex: 0")
            gl.append( "    m_ClassDefinitionType: 0")

        cl = ["  m_CharacterTable:"]
        for g in gs:
            cl.append( "  - m_ElementType: 1")
            cl.append(f"    m_Unicode: {g['uni']}")
            cl.append(f"    m_GlyphIndex: {g['idx']}")
            cl.append( "    m_Scale: 1")

        al = ["  m_AtlasTextures:",
              f"  - {{fileID: 2800000, guid: __ATLAS_GUID_{ai}__, type: 3}}",
              "  m_AtlasTextureIndex: 0",
              "  m_IsMultiAtlasTexturesEnabled: 0",
              "  m_ClearDynamicDataOnBuild: 0"]

        ur = ["  m_UsedGlyphRects:"]
        for (x, y, w, hh) in used_rects[ai]:
            ur.append(f"  - m_X: {x}")
            ur.append(f"    m_Y: {y}")
            ur.append(f"    m_Width: {w}")
            ur.append(f"    m_Height: {hh}")
        fr = ["  m_FreeGlyphRects:"]

        out = h + "\n".join(gl) + "\n" + "\n".join(cl) + "\n" + \
              "\n".join(al) + "\n" + "\n".join(ur) + "\n" + "\n".join(fr) + "\n" + tail

        path = os.path.join(outdir, f"uf_{ai}.asset")
        open(path, "w", encoding='utf-8', newline='\n').write(out)
        made.append((ai, len(gs), os.path.getsize(path)))
        print(f"[bake] uf_{ai}.asset glyphs={len(gs)} bytes={os.path.getsize(path)}", flush=True)

    # 统计
    cjk = len([g for g in glyphs if 0x4E00 <= g['uni'] <= 0x9FFF])
    print(f"[bake] asset 写出 {path}  bytes={os.path.getsize(path)}", flush=True)
    print(f"[bake] glyphs={len(glyphs)} CJK={cjk} atlases={len(atlases)} static=1", flush=True)
    print(f"[bake] 图集总字节 {sum(os.path.getsize(os.path.join(outdir,n)) for n in png_names)}", flush=True)

if __name__ == "__main__":
    main()
