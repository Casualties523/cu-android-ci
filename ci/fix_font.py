#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""fix_font.py —— 把 unifont 的悬空图集引用接回真实存在的 atlas。

现象：设置页/故事正文里的中文发暗、有错别字、甚至整段乱码。

原因：反导出后 Assets/MonoBehaviour/unifont.asset 的 m_AtlasTextures 指向
guid 8f8d53131ed9a8045bf2c9d821b0a8c3，而这个 guid 在工程里根本不存在
（XiaoQ 原包里接的是真实图集）。unifont 又是 TMP Settings 的全局 fallback，
所有中文都走它 —— TMP 拿不到初始图集，动态生成字形时坐标全部错位。

这里把它改回工程里真实存在的 Assets/Texture2D/unifont-17.0.04 Atlas.png
（guid 78bbb9be19b6ce5408c21cf1cd95b2ea，isReadable=1，1024x1024）。
glyph 表本为空，TMP 会从 (0,0) 重新铺，不会和旧内容打架。
"""
import os
import sys


DANGLING = "8f8d53131ed9a8045bf2c9d821b0a8c3"
REAL = "78bbb9be19b6ce5408c21cf1cd95b2ea"  # Texture2D/unifont-17.0.04 Atlas.png


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"
    p = os.path.join(root, "Assets", "MonoBehaviour", "unifont.asset")
    if not os.path.exists(p):
        print("[fix_font] WARN unifont.asset not found:", p)
        return
    with open(p, "r", encoding="utf-8-sig", errors="replace") as f:
        t = f.read()
    if DANGLING not in t:
        print("[fix_font] nothing to do (no dangling atlas ref)")
        return
    t = t.replace(DANGLING, REAL)
    with open(p, "w", encoding="utf-8", newline="\n") as f:
        f.write(t)
    print("[fix_font] unifont atlas %s... -> %s..." % (DANGLING[:8], REAL[:8]))


if __name__ == "__main__":
    main()
