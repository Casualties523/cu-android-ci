#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""fix_tiles.py —— 把地形块（Tile）的 sprite / 颜色补回去。

现象：进游戏后世界一片白，13 层地下、回地球、训练场全白。

原因：AssetRipper 读不了 UnityEngine.Tilemaps.Tile 的序列化字段，
Assets/Resources/<Block>.asset 全剩 14 行空壳 —— m_Sprite 和 m_Color 整块丢了。
WorldGeneration 里 SetTile(pos, tiles[block]) 填进去的就是这些空块，
Tilemap 采样 _MainTex 拿到 white，于是整片白。

数据来源：PC 原包 resources.assets 里逐个 Tile 按二进制布局解出
（m_Name → m_Sprite pathID → m_Color），贴图导出成 ci/tiles/<name>.png，
清单在 ci/tiles/manifest.json。

这里做的三件事：
  1. 贴图复制到 Assets/Resources/Tiles/<name>.png，按固定规则生成 .meta guid
  2. 给 <name>.asset 补上 m_Sprite / m_Color / m_Transform / m_Locked / m_ColliderType
  3. 幂等：已有 m_Sprite 的块直接跳过
"""
import glob
import hashlib
import json
import os
import re
import shutil
import sys

GUID_NS = "cutiles"


def g32(name):
    return hashlib.md5((GUID_NS + name).encode("utf-8")).hexdigest()


def read(p):
    with open(p, "r", encoding="utf-8-sig", errors="replace") as f:
        return f.read()


def write(p, s):
    d = os.path.dirname(p)
    if d:
        os.makedirs(d, exist_ok=True)
    with open(p, "w", encoding="utf-8", newline="\n") as f:
        f.write(s)


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"
    here = os.path.dirname(os.path.abspath(__file__))
    src = os.path.join(here, "tiles")
    mp = os.path.join(src, "manifest.json")
    if not os.path.exists(mp):
        print("[fix_tiles] WARN manifest missing")
        return
    with open(mp, "r", encoding="utf-8") as f:
        mani = json.load(f)

    # 借工程里现成的一张 png.meta 当模板，只换 guid
    tmpl = None
    for c in sorted(glob.glob(os.path.join(root, "Assets", "Resources", "*.png.meta"))):
        tmpl = read(c)
        break
    if tmpl is None:
        print("[fix_tiles] WARN no png.meta template found")
        return

    outdir = os.path.join(root, "Assets", "Resources", "Tiles")
    os.makedirs(outdir, exist_ok=True)

    ok = skip = 0
    for t in mani:
        name = t.get("name", "")
        png = os.path.join(src, name + ".png")
        asp = os.path.join(root, "Assets", "Resources", name + ".asset")
        if not name or not os.path.exists(png) or not os.path.exists(asp):
            skip += 1
            continue

        guid = g32(name)
        shutil.copyfile(png, os.path.join(outdir, name + ".png"))
        meta = re.sub(r"^guid: .*$", "guid: " + guid, tmpl, count=1, flags=re.M)
        write(os.path.join(outdir, name + ".png.meta"), meta)

        a = read(asp)
        if "m_Sprite:" in a:
            # 已有 sprite 的块：只把碰撞类型纠正成 2（Grid=整格方形），见 r129 说明
            b = re.sub(r"(m_ColliderType:\s*)\d+", r"\g<1>2", a)
            if b != a:
                write(asp, b)
            ok += 1
            continue

        c = t.get("color") or [1, 1, 1, 1]
        add = (
            "  m_Sprite: {fileID: 21300000, guid: %s, type: 3}\n"
            "  m_Color: {r: %s, g: %s, b: %s, a: %s}\n"
            "  m_Transform:\n"
            "    e00: 1\n    e01: 0\n    e02: 0\n    e03: 0\n"
            "    e10: 0\n    e11: 1\n    e12: 0\n    e13: 0\n"
            "    e20: 0\n    e21: 0\n    e22: 1\n    e23: 0\n"
            "    e30: 0\n    e31: 0\n    e32: 0\n    e33: 1\n"
            "  m_Locked: 0\n"
            "  m_ColliderType: 2\n"
        ) % (guid, c[0], c[1], c[2], c[3])

        anchor = "  m_EditorClassIdentifier:"
        i = a.find(anchor)
        if i < 0:
            skip += 1
            continue
        e = a.find("\n", i)
        if e < 0:
            a = a + "\n" + add
        else:
            a = a[: e + 1] + add + a[e + 1:]
        write(asp, a)
        ok += 1

    print("[fix_tiles] patched %d tiles, skipped %d" % (ok, skip))


if __name__ == "__main__":
    main()
