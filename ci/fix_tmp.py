#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_tmp.py —— 用真 TMP SDF shader 替换 AssetRipper 的 DummyShaderTextExporter 空壳。

背景（r43 后定位）：
  Assets/Shader/TextMeshPro_Distance Field.shader 里写着 //DummyShaderTextExporter，
  整个 pass 只有一句 return _MainTex.Sample(...)，没有 _ClipRect、没有 _Stencil、没有 SDF。
  后果一：TMP 文字不受 RectMask2D / Mask 裁剪，设置页一滑动文字就穿出面板边框。
  后果二：没有 SDF 抗锯齿，中文边缘发糊、大小不一致。
  URP 那批 shader 由 fix_urp.py 覆盖，TMP 不在 URP 包里，所以之前漏了。

做法：
  把 ci/tmp/TMP_SDF_Clip.shader 按目标 Shader 名写进 Assets/Shader/ 同名文件，
  只替换 Shader "..." 那一行，其余内容完全一致。
  .meta 文件不动，guid 保持不变，材质引用不断。
"""
import os
import sys

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

SRC_NAME = "TMP_SDF_Clip.shader"

# 目标：工程内文件名 -> Shader "名字"
TARGETS = {
    "TextMeshPro_Distance Field.shader": "TextMeshPro/Distance Field",
    "TextMeshPro_Mobile_Distance Field.shader": "TextMeshPro/Mobile/Distance Field",
}


def main(root):
    ci_dir = os.path.dirname(os.path.abspath(__file__))
    src_path = os.path.join(ci_dir, "tmp", SRC_NAME)
    if not os.path.isfile(src_path):
        print("[fix_tmp] MISS source " + src_path)
        return 1
    with open(src_path, "r", encoding="utf-8") as f:
        body = f.read()

    shader_dir = os.path.join(root, "Assets", "Shader")
    if not os.path.isdir(shader_dir):
        print("[fix_tmp] MISS dir " + shader_dir)
        return 1

    done = 0
    for fname, shader_name in TARGETS.items():
        dst = os.path.join(shader_dir, fname)
        content = body.replace('Shader "TextMeshPro/Distance Field"',
                               'Shader "%s"' % shader_name, 1)
        with open(dst, "w", encoding="utf-8", newline="\n") as f:
            f.write(content)
        print("[fix_tmp] wrote %s  (%d bytes)" % (fname, len(content)))
        done += 1

    print("[fix_tmp] replaced %d / %d" % (done, len(TARGETS)))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"))
