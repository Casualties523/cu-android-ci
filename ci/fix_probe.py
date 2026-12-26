#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_probe.py —— 挖方块探针。

"方块显示伤害但挖不动"：DamageBlock 里断掉的条件只有一条 ——
blockDamage.damage >= BlockInfo.health 才 SetBlock(pos, 0)。
所以这一行必须把 block id / 这一击伤害 / 累计伤害 / 方块血量 一起打出来，
才能分清是"伤害太小永远到不了血量"、"BlockInfo 血量被打表打错"、
还是"根本没进这条分支"。

只插一行调用，不改任何逻辑；幂等，标记 [CI-Probe]。
"""
import io
import os
import sys

MARK = "[CI-Probe]"
ANCHOR = """		blockDamage.UpdateSprite();
		if (blockDamage.damage >= blockInfo.health)"""
INSERT = """		blockDamage.UpdateSprite();
		try
		{
			global::CiDiag.NoteDig(GetBlock(pos), dmg, blockDamage.damage, blockInfo.health, blockDamage.damage >= blockInfo.health); // %s
		}
		catch (System.Exception)
		{
		}
		if (blockDamage.damage >= blockInfo.health)""" % MARK



ENTER_MARK = "[CI-Probe-Entry]"
ENTER_ANCHOR = """	public void DamageBlock(Vector2Int pos, float dmg, bool hitSound = true, bool bonusMetal = false, bool ignoreLoot = false)
	{
"""
ENTER_INSERT = """	public void DamageBlock(Vector2Int pos, float dmg, bool hitSound = true, bool bonusMetal = false, bool ignoreLoot = false)
	{
		try
		{
			global::CiDiag.NoteDigEnter(GetBlock(pos), dmg); // %s
		}
		catch (System.Exception)
		{
		}
""" % ENTER_MARK

def main():
    root = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"
    p = os.path.join(root, "Assets", "Scripts", "Assembly-CSharp", "WorldGeneration.cs")
    if not os.path.exists(p):
        print("[fix_probe] MISS " + p)
        return 1
    s = io.open(p, "r", encoding="utf-8-sig", errors="surrogateescape").read()
    if MARK in s:
        print("[fix_probe] already patched")
        return 0
    if ANCHOR not in s:
        print("[fix_probe] ANCHOR-MISS DamageBlock")
        return 0
    s = s.replace(ANCHOR, INSERT, 1)
    # 入口探针：区分"挖掘没进 DamageBlock"和"进了但没判定到阈值"
    if ENTER_MARK not in s:
        if ENTER_ANCHOR in s:
            s = s.replace(ENTER_ANCHOR, ENTER_INSERT, 1)
            print("[fix_probe] patched DamageBlock entry")
        else:
            print("[fix_probe] ANCHOR-MISS DamageBlock entry")
    io.open(p, "w", encoding="utf-8", newline="\n", errors="surrogateescape").write(s)
    print("[fix_probe] patched DamageBlock")
    return 0


if __name__ == "__main__":
    sys.exit(main())
