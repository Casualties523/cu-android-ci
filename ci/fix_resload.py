#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""把「按 id 取预制体」的 Resources.Load 站点换成 CuRes.Load，让模组新物品能被生成。

只改参数不是字符串字面量的调用（Resources.Load(xxx)），字面量调用（Resources.Load("rifle")）
保持原样 —— 那些是固定资源，跟模组无关。

CuRes.Load 的行为是「先查模组表，miss 回落 Resources.Load」，所以对原版完全等价。

用法:
  python ci/fix_resload.py ExportedProject            # 应用
  python ci/fix_resload.py ExportedProject --dry-run  # 只看会改哪些
"""
import os
import re
import sys

# Resources.Load( 后面紧跟的不是引号也不是 '<' 才替换
PAT = re.compile(r'Resources\.Load\((?!\s*["<])')

TARGETS = [
    "AmmoScript.cs",
    "BatteryItem.cs",
    "BuildingEntity.cs",
    "CorpseScript.cs",
    "Heater.cs",
    "Item.cs",
    "PlayerCamera.cs",
    "SaveSystem.cs",
    "SplintLimb.cs",
    "Utils.cs",
]

# 控制台 spawn 的补全列表：在 Resources 枚举之后追加模组模板
SPAWN_ANCHOR = 'list.AddRange(Resources.LoadAll<GameObject>(""));'


def patch_spawn_autofill(scripts, dry):
    p = os.path.join(scripts, "ConsoleScript.cs")
    if not os.path.exists(p):
        return 0
    s = open(p, encoding="utf-8-sig", errors="surrogateescape").read()
    if "CuRes.AllTemplates()" in s:
        return 0
    n = 0
    out = []
    for line in s.split("\n"):
        out.append(line)
        if SPAWN_ANCHOR in line:
            indent = line[:len(line) - len(line.lstrip())]
            out.append(indent + "list.AddRange(CuRes.AllTemplates());")
            n += 1
    if n and not dry:
        open(p, "w", encoding="utf-8", errors="surrogateescape").write("\n".join(out))
    return n


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"
    dry = "--dry-run" in sys.argv
    scripts = os.path.join(root, "Assets", "Scripts", "Assembly-CSharp")
    total = 0
    for name in TARGETS:
        p = os.path.join(scripts, name)
        if not os.path.exists(p):
            print("MISS", name)
            continue
        s = open(p, encoding="utf-8-sig", errors="surrogateescape").read()
        hits = PAT.findall(s)
        if not hits:
            continue
        new, n = PAT.subn("CuRes.Load(", s)
        print(("WOULD " if dry else "OK    ") + name + " sites=" + str(n))
        total += n
        if not dry:
            open(p, "w", encoding="utf-8", errors="surrogateescape").write(new)
    spawn = patch_spawn_autofill(scripts, dry)
    print("spawn_autofill_patched=" + str(spawn))
    total += spawn
    print("total_sites=" + str(total))
    if total == 0:
        print("WARN 没有替换任何站点，检查脚本路径")
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
