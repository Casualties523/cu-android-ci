#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""离线全量烘焙 TMP 字体资产 —— 单图集版 (r51，r157 起位图编码)。

为什么必须是"一张图集 + 一个 FontAsset"：
  TMP 的一个文本框只挂一个材质，一个材质只有一张 _MainTex。中文经 fallback 取字形
  时，TMP_MaterialManager.GetFallbackMaterial(源材质, 目标材质) 只搬运一张 _MainTex，
  而整个文本框共用这个临时材质。于是只要一段话里出现两个不同图集的字，材质就钉死
  在其中一个上，其余全部按错坐标取图 —— 屏幕上显示成邻居的错字。
  r47/r48（单个 FontAsset 带 8 张图集，IsMultiAtlas=0）栽在这条上；
  r49/r50（7 个单图集 FontAsset + fallback 平铺，结构全对）同样栽在这条上，
  因为文本框级别的材质只有一张。

做法：
  1. 从 zh-CN.json 收集全部字符 + ASCII + 常用符号（2534 个）
  2. fontTools 读 OTF 精确 metrics（已用 6.6.0 的 459 个原版字校准，0 误差）
  3. PIL 渲染字形 -> scipy EDT 生成真 SDF
  4. shelf packing 全部打进一张 4096x8192 图集（Alpha 存 SDF）
  5. 以 6.6.0 的 asset 为模板，生成一个 Static FontAsset

用法: python gen_font.py <otf> <template.asset> <zh-CN.json> <outdir>
"""
import sys, os, json, re
import numpy as np
from PIL import Image, ImageDraw, ImageFont
from fontTools.ttLib import TTFont
from fontTools.pens.boundsPen import BoundsPen
from scipy.ndimage import distance_transform_edt

POINT_SIZE = 90      # 资产里声明的 m_PointSize（决定 TMP 的 fontScale，别改）
PADDING    = 9       # 与 6.6.0 一致
# 原版字形的实际像素密度是"声明 90pt、实烘 112.5px"，也就是 1.25 倍。
# 证据：同一张设置页截图，旧包标签字高 25~26px，我们 r156 只有 20~21px，比值 1.25。
# 只改声明值会让字变大但更糊，所以直接把字模按 112.5px 烘，metrics 与图集同步放大。
GLYPH_SCALE = 1.25
ATLAS_W    = 4096    # 单张图集宽
ATLAS_H    = 12288   # 单张图集高（2442 字形 × 130px 格 ≈ 41 Mpx，50.3 Mpx 够用）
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
    chars.update(EXTRA_SYMBOLS)
    # 只保留空白 + 非 ASCII（中文、全角标点、符号）。
    # ASCII 字母数字交给游戏自带的英文字体；unifont 一旦也烤 ASCII，缺字的英文字体
    # 退回时就会撞上 unifont 的等宽像素体，整句英文变成"另一种语言"。
    return sorted(c for c in chars if c == ' ' or ord(c) > 0x7F)


def render_glyph(font_pil, ch, px_w, px_h, x0, y1, S):
    """渲染单字形到 (px_w+2PAD, px_h+2PAD) 画布，返回 uint8 灰度图"""
    W = max(1, px_w + 2 * PADDING)
    H = max(1, px_h + 2 * PADDING)
    img = Image.new("L", (W, H), 0)
    d = ImageDraw.Draw(img)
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
    PX = int(round(POINT_SIZE * GLYPH_SCALE))   # 112
    S = PX / upm                           # 1.7578≈112/64
    cmap = tt.getBestCmap()
    gs = tt.getGlyphSet()
    hmtx = tt['hmtx']
    font_pil = ImageFont.truetype(otf, PX)

    chars = collect_chars(lang)
    print("[bake] target chars %d (upm=%d scale=%s)" % (len(chars), upm, S), flush=True)

    glyphs = []
    missing = []
    for ch in chars:
        uni = ord(ch)
        gname = cmap.get(uni)
        if gname is None:
            missing.append(uni); continue
        adv = hmtx[gname][0]
        pen = BoundsPen(gs)
        try:
            gs[gname].draw(pen)
        except Exception:
            missing.append(uni); continue
        b = pen.bounds
        if b is None:                       # 空白字符
            glyphs.append(dict(
                uni=uni, idx=uni,
                mw=0.0, mh=0.0, bx=0.0, by=0.0, adv=adv * S,
                sdf=None, rx=0, ry=0, rw=0, rh=0))
            continue
        x0, y0, x1, y1 = b
        px_w = max(0, int(round((x1 - x0) * S)))
        px_h = max(0, int(round((y1 - y0) * S)))
        if px_w == 0 or px_h == 0:
            glyphs.append(dict(
                uni=uni, idx=uni,
                mw=float(x1 - x0) * S, mh=float(y1 - y0) * S,
                bx=float(x0) * S, by=float(y1) * S, adv=adv * S,
                sdf=None, rx=0, ry=0, rw=0, rh=0))
            continue
        gray = render_glyph(font_pil, ch, px_w, px_h, x0, y1, S)
        # r157：回到原版编码 —— 位图 alpha（不做距离场）。
        # 原资产 m_AtlasRenderMode 是"位图/光栅"那一路，图集里存的就是字形本身的
        # 抗锯齿灰度。之前改存 SDF 后，渲染器不管按哪种读法都会把边缘摊开/削细，
        # 小字号就发糊、笔画发细（实机："模糊""小的可怜"）。位图 + 原样取 alpha
        # 才是原版观感。
        sdf = gray
        glyphs.append(dict(
            uni=uni, idx=uni,
            mw=float(x1 - x0) * S, mh=float(y1 - y0) * S,
            bx=float(x0) * S, by=float(y1) * S, adv=adv * S,
            sdf=sdf, rx=0, ry=0, rw=0, rh=0))

    print("[bake] rendered %d, missing(%d)=%s"
          % (len(glyphs), len(missing), [hex(u) for u in missing[:20]]), flush=True)

    # ---- shelf packing：全部进一张 (ATLAS_H, ATLAS_W) ----
    canvas = np.zeros((ATLAS_H, ATLAS_W), dtype=np.uint8)
    order = sorted(range(len(glyphs)),
                   key=lambda i: (-(glyphs[i]['sdf'].shape[0] if glyphs[i]['sdf'] is not None else 0),
                                  glyphs[i]['uni']))
    cx = cy = row_h = 0
    placed = 0
    for i in order:
        g = glyphs[i]
        if g['sdf'] is None:
            continue
        h, w = g['sdf'].shape
        if w > ATLAS_W or h > ATLAS_H:
            print("[warn] glyph too large U+%04X %dx%d skipped" % (g['uni'], w, h))
            continue
        if cx + w > ATLAS_W:
            cx = 0; cy += row_h; row_h = 0
        if cy + h > ATLAS_H:
            print("[FATAL] atlas overflow at U+%04X (%dx%d) cx=%d cy=%d"
                  % (g['uni'], w, h, cx, cy))
            sys.exit(2)
        canvas[cy:cy + h, cx:cx + w] = g['sdf']
        # canvas 是"第 0 行 = 图集顶部"（PIL/numpy 习惯），但 TMP 的 m_GlyphRect.m_Y
        # 是从图集底部往上量的（采样 uv = y / atlasHeight，Unity 纹理 v 轴朝上）。
        # 这里必须换成 bottom-up，否则整张图集的字全部按垂直镜像的错坐标取图，
        # 屏幕上就是"每个字都糊成一团别的字"（r153 事故）。
        g['rx'], g['ry'], g['rw'], g['rh'] = cx, ATLAS_H - cy - h, w, h
        cx += w
        row_h = max(row_h, h)
        placed += 1

    # ---- 自检：按 TMP 读法（bottom-up）回读每个字形，必须与烘焙时那块 SDF 完全一致 ----
    # 这条检查就是给 r153 那种"整张图集垂直镜像、屏幕上每个字都糊成别的字"的事故上锁：
    # 一旦坐标换算写反，这里立刻报错退出，不会再出一个坏包。
    checked = 0
    for g in glyphs:
        if g['sdf'] is None or checked >= 300:
            continue
        y0 = ATLAS_H - g['ry'] - g['rh']
        back = canvas[y0:y0 + g['rh'], g['rx']:g['rx'] + g['rw']]
        if back.shape != g['sdf'].shape or not np.array_equal(back, g['sdf']):
            print("[FATAL] glyph rect round-trip failed U+%04X (x=%d y=%d %dx%d)"
                  % (g['uni'], g['rx'], g['ry'], g['rw'], g['rh']))
            sys.exit(3)
        checked += 1
    print("[bake] rect round-trip OK on %d glyphs (TMP bottom-up)" % checked, flush=True)

    used = float(sum(g['rw'] * g['rh'] for g in glyphs if g['sdf'] is not None))
    print("[bake] packed %d into %dx%d, fill=%.1f%%, cursor=(%d,%d)"
          % (placed, ATLAS_W, ATLAS_H, used / (ATLAS_W * ATLAS_H) * 100.0, cx, cy), flush=True)

    # ---- 输出图集 PNG（RGB 全 255，Alpha = SDF）----
    rgba = np.zeros((ATLAS_H, ATLAS_W, 4), dtype=np.uint8)
    rgba[..., 0:3] = 255
    rgba[..., 3] = canvas
    png = os.path.join(outdir, "atlas_00.png")
    Image.fromarray(rgba, "RGBA").save(png, optimize=False)
    print("[bake] atlas written %s (%d bytes)" % (png, os.path.getsize(png)), flush=True)

    # ---- 生成单个 FontAsset ----
    tpl = open(template, encoding='utf-8').read()
    head = tpl.split("  m_GlyphTable:")[0]
    tail = tpl[tpl.index("  m_AtlasWidth:"):]

    head = re.sub(r'(m_AtlasPopulationMode:\s*)\d+', r'\g<1>0', head)    # 0 = Static
    head = re.sub(r'(m_Name:\s*).*', r'\g<1>unifont', head, count=1)
    head = re.sub(r"(material: \{fileID: 2100000, guid: )[0-9a-f]{32}",
                  r"\g<1>__MAT_GUID__", head)
    tail = re.sub(r'(m_AtlasWidth:\s*)\d+', rf'\g<1>{ATLAS_W}', tail)
    tail = re.sub(r'(m_AtlasHeight:\s*)\d+', rf'\g<1>{ATLAS_H}', tail)

    gl = ["  m_GlyphTable:"]
    for g in glyphs:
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
    for g in glyphs:
        cl.append( "  - m_ElementType: 1")
        cl.append(f"    m_Unicode: {g['uni']}")
        cl.append(f"    m_GlyphIndex: {g['idx']}")
        cl.append( "    m_Scale: 1")

    al = ["  m_AtlasTextures:",
          "  - {fileID: 2800000, guid: __ATLAS_GUID__, type: 3}",
          "  m_AtlasTextureIndex: 0",
          "  m_IsMultiAtlasTexturesEnabled: 0",
          "  m_ClearDynamicDataOnBuild: 0"]

    ur = ["  m_UsedGlyphRects:"]
    for g in glyphs:
        if g['rw'] > 0 and g['rh'] > 0:
            ur.append(f"  - m_X: {g['rx']}")
            ur.append(f"    m_Y: {g['ry']}")
            ur.append(f"    m_Width: {g['rw']}")
            ur.append(f"    m_Height: {g['rh']}")
    fr = ["  m_FreeGlyphRects:"]
    # 剩余空白在图集"下半部"（canvas 顶行起算的 cy+row_h 到 ATLAS_H），
    # 换到 bottom-up 后就是从 y=0 起、高 ATLAS_H-cy-row_h。
    if cy + row_h < ATLAS_H:
        fr += ["  - m_X: 0", "    m_Y: 0",
               f"    m_Width: {ATLAS_W}", f"    m_Height: {ATLAS_H - cy - row_h}"]

    out = head + "\n".join(gl) + "\n" + "\n".join(cl) + "\n" + \
          "\n".join(al) + "\n" + "\n".join(ur) + "\n" + "\n".join(fr) + "\n" + tail

    path = os.path.join(outdir, "unifont.asset")
    open(path, "w", encoding='utf-8', newline='\n').write(out)

    cjk = len([g for g in glyphs if 0x4E00 <= g['uni'] <= 0x9FFF])
    print("[bake] asset %s bytes=%d glyphs=%d cjk=%d atlases=1 static=1"
          % (path, os.path.getsize(path), len(glyphs), cjk), flush=True)


if __name__ == "__main__":
    main()
