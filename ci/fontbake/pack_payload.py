#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""把 gen_font.py 的产物整理成可直接拷进 Unity 工程的 payload。

输出 payload/:
  atlas_0.png ... atlas_6.png   （对应工程里的 unifont-17.0.04 Atlas[ N].png）
  unifont.asset                 （guid 已重映射到本工程，Static 模式）
  atlas_6.png.meta              （新增图集的 meta）
"""
import sys, os, re, shutil

# 工程内 6 张已有图集 guid（顺序 = m_AtlasTextures 顺序）
ATLAS_GUIDS = [
    "78bbb9be19b6ce5408c21cf1cd95b2ea",  # Atlas.png
    "d75c03ba5ab74424ea3606298dcdf5dc",  # Atlas 1.png
    "b5b38c4b7095ecf458b261a136e70b55",  # Atlas 2.png
    "f2dda94ed0f06824e9cfb41f50cc6b00",  # Atlas 3.png
    "5b67f83e751db8648b8964c0191b24bc",  # Atlas 4.png
    "882c22f0dc5371c4f80d9db7cd3ec254",  # Atlas 5.png
]
NEW_ATLAS_GUID = "7f3c1e5a9d2b4c8e8a1f6d0b3c9e2a54"   # 第 7 张（新增）

REMAP = {
    "1ffc84ed49a58704f98faddfb0f44234": "168d5606a7b4f4345928486d1ac38243",  # material
    "7d89da814a4bd6e408c7d64fefc86fb8": "944fadcfef72e974a9b6228f72db9c1f",  # source OTF
    "3be7dbe4cc9170b47b068aaf01a1dc60": "944fadcfef72e974a9b6228f72db9c1f",  # sourceFontFileGUID
}

def main():
    src, out, meta_tpl = sys.argv[1:4]
    os.makedirs(out, exist_ok=True)

    pngs = sorted(f for f in os.listdir(src) if f.startswith("atlas_") and f.endswith(".png"))
    print(f"[pack] 图集 {len(pngs)} 张")

    for i, f in enumerate(pngs):
        shutil.copyfile(os.path.join(src, f), os.path.join(out, f"atlas_{i}.png"))

    asset = open(os.path.join(src, "unifont_baked.asset"), encoding='utf-8').read()
    for k, v in REMAP.items():
        asset = asset.replace(k, v)
    guids = ATLAS_GUIDS + [NEW_ATLAS_GUID]
    for i in range(len(pngs)):
        g = guids[i] if i < len(guids) else NEW_ATLAS_GUID
        asset = asset.replace(f"__ATLAS_GUID_{i}__", g)
    left = re.findall(r"__ATLAS_GUID_\d+__", asset)
    if left:
        raise SystemExit(f"[pack] 未替换的图集占位: {left}")
    asset = asset.replace("m_AtlasTextureIndex: 5", f"m_AtlasTextureIndex: {len(pngs)-1}")

    open(os.path.join(out, "unifont.asset"), "w", encoding='utf-8', newline='\n').write(asset)

    # 新增图集 meta
    if len(pngs) > len(ATLAS_GUIDS):
        m = open(meta_tpl, encoding='utf-8').read()
        m = re.sub(r"^guid: [0-9a-f]{32}", f"guid: {NEW_ATLAS_GUID}", m, flags=re.M)
        open(os.path.join(out, "atlas_6.png.meta"), "w", encoding='utf-8', newline='\n').write(m)

    gcnt = asset.count("  - m_Index:")
    ccnt = asset.count("  - m_ElementType:")
    pop = re.search(r"m_AtlasPopulationMode:\s*(\d+)", asset).group(1)
    print(f"[pack] glyphs={gcnt} chars={ccnt} populationMode={pop} atlases={len(pngs)}")
    print(f"[pack] asset bytes={os.path.getsize(os.path.join(out,'unifont.asset'))}")

if __name__ == "__main__":
    main()
