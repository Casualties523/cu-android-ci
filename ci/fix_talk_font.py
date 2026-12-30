#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_talk_font.py —— 把第 11 层（EndLab）员工的对话字换成正文那套烘好的 unifont。

为什么不能靠 ScienceUnifont：
  1) ScienceUnifont.asset 的 m_GlyphTable / m_CharacterTable 都是空的，
     图集只有一张 1024 的空图（Atlas 6.png）。实机上它一个字形都画不出来，
     全靠 fallback 去 unifont 借字；而 TMP 的 fallback 材质只搬一张 _MainTex，
     一句里只要跨了图集/图页，就会按错坐标取图 —— 屏幕上就是"括号糊成一团、
     字挤在一起、句子中间空洞"。
  2) 它还是 Dynamic 模式，1024 图集 + 90px 字号装不下几个字，立刻溢到第二页图集，
     又把 1) 的问题放大一遍。

改成直接用 unifont（gen_font.py 单图集烘焙、2442 字形全部带真 m_GlyphRect，
Static 模式）：一个文本框 = 一张图集 = 一个材质，不再有跨图集取错图的问题。

只动 prefab 里那个 TalkText（TextMeshPro，m_fontSize 13）：字体 guid + 共享材质 guid，
以及它 MeshRenderer 的 m_Materials（TMP 直接拿它渲染，不改就会继续用旧图集）。
"""
import os
import re
import sys

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

SCI_FONT = "8e37a3f38e76db04f87987a4ccc89d9f"
SCI_MAT = "0b5b8e6a8ca93144d93af3e71a077b28"
UNI_FONT = "97f1144a63aaea9499cf4ab051519420"
UNI_MAT = "168d5606a7b4f4345928486d1ac38243"

PROJ = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"
TARGETS = [os.path.join("Assets", "Resources", "special", "EndLab.prefab")]


def patch(path):
    p = os.path.join(PROJ, path)
    if not os.path.exists(p):
        print("talk font MISSING %s" % p)
        return 0
    s = open(p, encoding="utf-8-sig", errors="replace").read()
    n0 = s.count(SCI_FONT) + s.count(SCI_MAT)
    s = s.replace("guid: " + SCI_FONT, "guid: " + UNI_FONT)
    s = s.replace("guid: " + SCI_MAT, "guid: " + UNI_MAT)
    n1 = s.count(SCI_FONT) + s.count(SCI_MAT)
    if n1 != 0:
        raise SystemExit("FATAL: %s 仍有 %d 处 ScienceUnifont 引用" % (path, n1))
    with open(p, "w", encoding="utf-8", newline="\n") as f:
        f.write(s)
    print("talk font %s sci_refs %d -> %d, unifont=%d uniMat=%d"
          % (path, n0, n1, s.count(UNI_FONT), s.count(UNI_MAT)))
    return n0


if __name__ == "__main__":
    total = 0
    for t in TARGETS:
        total += patch(t)
    if total == 0:
        raise SystemExit("FATAL: 没找到任何 ScienceUnifont 引用，prefab 结构可能变了")
    print("done")
