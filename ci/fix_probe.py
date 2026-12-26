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

ATK_MARK = "[CI-Probe-Atk]"
ATK_ANCHOR = """			atk.damage *= WorldGeneration.GetRunSettingFloat("attackdamage");
			atk.structuralDamage *= WorldGeneration.GetRunSettingFloat("attackdamage");
"""
ATK_INSERT = """			atk.damage *= WorldGeneration.GetRunSettingFloat("attackdamage");
			atk.structuralDamage *= WorldGeneration.GetRunSettingFloat("attackdamage");
			// %s 一次挥击的两个伤害字段：打生物走 damage，挖方块走 structuralDamage；
			// 若 struct=0 那就是"手上这件东西本来就不挖方块"，跟渲染/输入无关。
			try
			{
				global::CiDiag.NoteAtk("dmg=" + atk.damage.ToString("0.##") + " struct=" + atk.structuralDamage.ToString("0.##")
					+ " dist=" + atk.distance.ToString("0.##") + " swing=" + (atk.physicalSwing ? 1 : 0) + " slot=" + slot);
			}
			catch (System.Exception)
			{
			}
""" % ATK_MARK

HIT_MARK = "[CI-Probe-AtkHit]"
HIT_ANCHOR = """					if (raycastHit2D3.transform.CompareTag("BlockGround"))
					{
"""
HIT_INSERT = """					// %s 命中体标签：分辨"根本没打到 BlockGround"和"打到了但伤害不够"
					try
					{
						global::CiDiag.NoteAtkHit(raycastHit2D3.transform.tag, raycastHit2D3.transform.name);
					}
					catch (System.Exception)
					{
					}
					if (raycastHit2D3.transform.CompareTag("BlockGround"))
					{
""" % HIT_MARK


def patch_body(root):
    p = os.path.join(root, "Assets", "Scripts", "Assembly-CSharp", "Body.cs")
    if not os.path.exists(p):
        print("[fix_probe] MISS " + p)
        return
    s = io.open(p, "r", encoding="utf-8-sig", errors="surrogateescape").read()
    orig = s
    n = 0
    if ATK_MARK not in s:
        if ATK_ANCHOR in s:
            s = s.replace(ATK_ANCHOR, ATK_INSERT, 1)
            n += 1
        else:
            print("[fix_probe] ANCHOR-MISS Attack() atk fields")
    if HIT_MARK not in s:
        if HIT_ANCHOR in s:
            s = s.replace(HIT_ANCHOR, HIT_INSERT, 1)
            n += 1
        else:
            print("[fix_probe] ANCHOR-MISS BlockGround branch")
    if s != orig:
        io.open(p, "w", encoding="utf-8", newline="\n", errors="surrogateescape").write(s)
    print("[fix_probe] body patches=%d" % n)


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"
    patch_body(root)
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
