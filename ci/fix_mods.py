#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""把 ci/mods/ 下的模组装进 Unity 工程，并在 Item.SetupItems() 末尾打上 CuMods 钩子。

用法: python ci/fix_mods.py ExportedProject

做的事：
  1. ci/mods/<id>/{mod.json,mod.sig} → ExportedProject/Assets/Resources/Mods/<id>/
     - mod.json.bytes / mod.sig.bytes：加 .bytes 后缀，Unity 才会把未知内容当
       TextAsset 打进 Resources（游戏里读 .bytes 拿原始字节，验签不受行尾转换影响）
  2. 写 Assets/Resources/Mods/index.txt：一行一个模组目录名（加载器的清单入口）
  3. Item.cs 里 ItemLootPool.InitializePool(); 之后插入 CuMods.OnItemsReady();
     （幂等，重复执行不会插两次）
"""
import os
import re
import shutil
import sys

MARK = "CuMods.OnItemsReady();"


def stage_mods(proj, ci_dir):
    src_root = os.path.join(ci_dir, "mods")
    dst_root = os.path.join(proj, "Assets", "Resources", "Mods")
    ids = []
    if os.path.isdir(src_root):
        for name in sorted(os.listdir(src_root)):
            d = os.path.join(src_root, name)
            if not os.path.isdir(d):
                continue
            jp = os.path.join(d, "mod.json")
            sp = os.path.join(d, "mod.sig")
            if not (os.path.isfile(jp) and os.path.isfile(sp)):
                print("[mods] SKIP %s (缺 mod.json / mod.sig)" % name)
                continue
            out = os.path.join(dst_root, name)
            os.makedirs(out, exist_ok=True)
            shutil.copyfile(jp, os.path.join(out, "mod.json.bytes"))
            shutil.copyfile(sp, os.path.join(out, "mod.sig.bytes"))
            # 资源文件（png 等）原样放进 Resources/Mods/<id>/，Unity 会导入成 Texture2D
            extra = 0
            for fn in sorted(os.listdir(d)):
                if fn in ("mod.json", "mod.sig"):
                    continue
                sp2 = os.path.join(d, fn)
                if not os.path.isfile(sp2):
                    continue
                if not fn.lower().endswith((".png", ".jpg", ".jpeg")):
                    print("[mods] SKIP asset %s/%s (只支持图片)" % (name, fn))
                    continue
                shutil.copyfile(sp2, os.path.join(out, fn))
                extra += 1
            ids.append(name)
            print("[mods] staged %s (%d + %d bytes, assets=%d)" % (
                name, os.path.getsize(jp), os.path.getsize(sp), extra))
    if ids:
        os.makedirs(dst_root, exist_ok=True)
        with open(os.path.join(dst_root, "index.txt"), "w", encoding="utf-8", newline="\n") as f:
            f.write("# 由 ci/fix_mods.py 生成，一行一个模组目录\n")
            f.write("\n".join(ids) + "\n")
    print("[mods] total=%d index=%s" % (len(ids), ",".join(ids)))


def hook_items(proj):
    p = os.path.join(proj, "Assets", "Scripts", "Assembly-CSharp", "Item.cs")
    if not os.path.isfile(p):
        print("[mods] WARN 找不到 Item.cs: %s" % p)
        return
    s = open(p, encoding="utf-8", errors="ignore").read()
    if MARK in s:
        print("[mods] hook already present")
        return
    # 定位 SetupItems 方法体内的 ItemLootPool.InitializePool();
    i = s.find("public static void SetupItems()")
    if i < 0:
        print("[mods] WARN 找不到 SetupItems()")
        return
    j = s.find("ItemLootPool.InitializePool();", i)
    if j < 0:
        print("[mods] WARN SetupItems 里找不到 ItemLootPool.InitializePool()")
        return
    k = j + len("ItemLootPool.InitializePool();")
    s = s[:k] + "\n\t\t" + MARK + s[k:]
    open(p, "w", encoding="utf-8", newline="\n").write(s)
    print("[mods] hooked Item.SetupItems() at char %d" % k)


def main():
    if len(sys.argv) < 2:
        sys.exit(__doc__)
    proj = sys.argv[1]
    ci_dir = os.path.dirname(os.path.abspath(__file__))
    stage_mods(proj, ci_dir)
    hook_items(proj)


if __name__ == "__main__":
    main()
