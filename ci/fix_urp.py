#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""fix_urp.py —— 把 Assets/Shader 里的 URP 空壳内容换回 Unity 自带 URP 包的真 shader。

背景：AssetRipper 读不了 URP 的 HLSL，导出的 68 个 shader 里 62 个是
DummyShaderTextExporter 的空壳（Universal Render Pipeline/*、Hidden/Universal/*、
Hidden/Light2D*、Hidden/Core/*）。这些本该由引擎包提供，但工程 Packages/manifest.json
里根本没有 URP 依赖，所以一直是空壳在顶 —— Sprite-Lit 不处理顶点色/alpha，
后处理 pass 空转，画面于是直出又平又亮。

解法：工程里放一份裁剪过的 URP 包（只留 ShaderLibrary + Shaders），
这里按 shader 名把真身覆盖进 Assets/Shader/ 同名文件（.meta 不动，材质引用不断）。
覆盖失败的保持 fix_render.py 生成的手写模板兜底。
"""
import glob
import os
import re
import shutil
import sys

URP_NS = (
    "universal render pipeline/",
    "hidden/universal",
    "hidden/light2d",
    "hidden/core",
    "hidden/composter",
    "hidden/compositor",
    # r77：2D 阴影四个 shader 不在这几个前缀下，一直漏着没恢复，
    # 后果是投影/阴影全按空壳算（不透明白）。包里本来就有同名真身。
    "hidden/shadow",
)


# 这些 keyword 运行期绝不会用到，但每一个都让变体翻倍。
# UberPost 有 11 个 multi_compile（2*2*5*4*2*2*3*2*2*2*3 = 34560 个变体），
# 单它一次编译要 54 分钟、产物 496MB。砍掉这三个 -> 降到 1/8。
STRIP_KEYWORDS = ("DEBUG_DISPLAY", "SCREEN_COORD_OVERRIDE", "USE_FAST_SRGB_LINEAR_CONVERSION")


def strip_variants(path):
    with open(path, "r", encoding="utf-8-sig", errors="replace") as f:
        txt = f.read()
    out = []
    hit = 0
    for line in txt.splitlines(keepends=True):
        s = line.strip()
        if s.startswith("#pragma") and any(k in s for k in STRIP_KEYWORDS):
            out.append("        // [cu-strip] " + s + "\n")
            hit += 1
        else:
            out.append(line)
    if hit:
        with open(path, "w", encoding="utf-8") as f:
            f.write("".join(out))
    return hit


def shader_name(path):
    try:
        with open(path, "r", encoding="utf-8-sig", errors="replace") as f:
            head = f.read(6000)
    except OSError:
        return None
    m = re.search(r'Shader\s+"([^"]+)"', head)
    return m.group(1) if m else None


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"
    pkg = os.path.join(root, "Packages")
    table = {}
    for p in glob.glob(os.path.join(pkg, "com.unity.render-pipelines.*", "Shaders", "**", "*.shader"),
                       recursive=True):
        n = shader_name(p)
        if n:
            table[n] = p
    print("[fix_urp] package shaders %d" % len(table))

    ok = miss = 0
    misses = []
    for p in sorted(glob.glob(os.path.join(root, "Assets", "Shader", "*.shader"))):
        n = shader_name(p)
        if not n or not n.lower().startswith(URP_NS):
            continue
        src = table.get(n)
        if not src:
            miss += 1
            misses.append(n)
            continue
        shutil.copyfile(src, p)
        strip_variants(p)
        ok += 1

    print("[fix_urp] replaced %d  missing %d" % (ok, miss))
    for n in misses[:20]:
        print("[fix_urp] MISS %s" % n)


if __name__ == "__main__":
    main()
