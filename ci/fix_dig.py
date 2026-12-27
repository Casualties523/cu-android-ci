#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_dig.py —— 把"砍墙"那唯一一条物理射线换成带数据网格兜底的版本。

原版只有一条路：Physics2D.RaycastAll(手, 朝向, atk.distance) 命中带 BlockGround 标签的
碰撞体才进 DamageBlock。角色贴/嵌在方块里时，Box2D 从碰撞体内部发出的射线打不中任何东西，
于是"一点血都不掉"；而站软方块被顶掉走的是另一条纯网格的路，所以表现成"有些能挖有些不能"。

替换只动一行，幂等，标记 [CI-Dig]。
"""
import io
import os
import sys

MARK = "[CI-Dig]"
MARK2 = "[CI-Dig-Cell]"
OLD2 = "WorldGeneration.world.DamageBlock(raycastHit2D3.point + vector * 0.05f, atk.structuralDamage * num2, hitSound: true, atk.metalMoreDamage);"
NEW2 = ("global::CiDig.DamageBlockSmart(raycastHit2D3.point, vector, atk.structuralDamage * num2, "
        "atk.metalMoreDamage); // " + MARK2)
OLD = "RaycastHit2D[] array2 = Physics2D.RaycastAll(limbs[1].transform.position, vector, atk.distance);"
NEW = ("RaycastHit2D[] array2 = global::CiDig.RaycastAllOrGrid(limbs[1].transform.position, vector, "
       "atk.distance, atk.structuralDamage * num2, atk.metalMoreDamage); // " + MARK)


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"
    p = os.path.join(root, "Assets", "Scripts", "Assembly-CSharp", "Body.cs")
    if not os.path.exists(p):
        print("[fix_dig] MISS " + p)
        return 1
    s = io.open(p, "r", encoding="utf-8-sig", errors="surrogateescape").read()
    n = 0
    if MARK not in s:
        if OLD in s:
            s = s.replace(OLD, NEW, 1)
            n += 1
            print("[fix_dig] patched attack raycast")
        else:
            print("[fix_dig] ANCHOR-MISS raycast")
    if MARK2 not in s:
        if OLD2 in s:
            s = s.replace(OLD2, NEW2, 1)
            n += 1
            print("[fix_dig] patched block cell resolve")
        else:
            print("[fix_dig] ANCHOR-MISS block cell")
    if n:
        io.open(p, "w", encoding="utf-8", newline="\n", errors="surrogateescape").write(s)
    else:
        print("[fix_dig] already patched")
    return 0


if __name__ == "__main__":
    sys.exit(main())
