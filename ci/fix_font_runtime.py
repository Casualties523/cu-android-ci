#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_font_runtime.py - 为 CuFontFix.cs 铺运行时字体所需的两样东西。

1) 把 OTF 复制到 Assets/Resources/CuFont/unifont.otf
   （Resources 下的资源才能被 Resources.Load<Font>("CuFont/unifont") 在设备上取到；
    Assets/Font/ 里的那份被 TMP FontAsset 引用着，不能动，所以是复制不是移动。）
2) 写 Assets/link.xml，保住 Unity.TextMeshPro 不被 IL2CPP 裁剪
   （CreateFontAsset / FontEngine 这条链一旦被剪，运行时字体就静默造不出来。）

幂等，可重复跑。
"""
import os
import sys

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

PROJ = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"


def P(*p):
    return os.path.join(PROJ, *p)


def copy_otf():
    src = P("Assets", "Font", "unifont-17.0.04.otf")
    if not os.path.exists(src):
        # 兜底：任何 otf 都行，Unifont 一定在
        cand = [f for f in os.listdir(P("Assets", "Font")) if f.lower().endswith(".otf")]
        if not cand:
            print("FATAL: no otf under Assets/Font")
            return False
        src = P("Assets", "Font", sorted(cand)[0])
    dst_dir = P("Assets", "Resources", "CuFont")
    os.makedirs(dst_dir, exist_ok=True)
    dst = os.path.join(dst_dir, "unifont.otf")
    if not os.path.exists(dst) or os.path.getsize(dst) != os.path.getsize(src):
        with open(src, "rb") as f:
            data = f.read()
        with open(dst, "wb") as f:
            f.write(data)
    print("otf %s -> Resources/CuFont/unifont.otf (%d bytes)" % (os.path.basename(src), os.path.getsize(dst)))
    return True


LINK_XML = """<?xml version="1.0" encoding="utf-8"?>
<linker>
  <!-- CuFontFix 用 TMP_FontAsset.CreateFontAsset + FontEngine 在运行时造动态字体，
       这些类型没有静态调用点，IL2CPP 裁剪会把它们剪掉，必须整包保留。 -->
  <assembly fullname="Unity.TextMeshPro" preserve="all"/>
</linker>
"""


def write_link():
    """只把 Unity.TextMeshPro 那一行并进现有 link.xml。

    注意：不能整份覆盖。workflow 的注入步已经写好一份 link.xml，里面逐个 preserve 了
    CuTouch / CuKeys / CiDiag 这些"只靠反射活着"的类；覆盖掉它们，IL2CPP 裁剪会把整类删掉，
    实机表现就是"改了代码但毫无反应"（触屏层整个消失）。所以这里只做插入。
    """
    p = P("Assets", "link.xml")
    line = '  <assembly fullname="Unity.TextMeshPro" preserve="all" />'
    old = ""
    if os.path.exists(p):
        with open(p, encoding="utf-8", errors="replace") as f:
            old = f.read()
    if "Unity.TextMeshPro" in old:
        print("link.xml already has TextMeshPro")
        return
    if "</linker>" in old:
        old = old.replace("</linker>", line + "\n</linker>", 1)
    else:
        old = LINK_XML
    with open(p, "w", encoding="utf-8", newline="\n") as f:
        f.write(old)
    print("link.xml merged (preserve Unity.TextMeshPro)")


if __name__ == "__main__":
    ok = copy_otf()
    write_link()
    if not ok:
        sys.exit(1)
