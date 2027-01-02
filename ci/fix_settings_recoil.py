#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""设置「游戏」分页再加一行：后坐力补偿（默认关）。

【需求口径】
挖矿、砍击、开枪时角色会被往后顶；打开这个开关后不是「无后坐力」，而是：
  照原样吃这一下反冲，再按体力把**水平分量**补回来，竖直分量完全不管。
  体力不够时按剩余体力比例少补一点（消耗体力 = 水平速度增量 × 0.08）。

【全局只有两个后坐力落点，都改了】
1. GunScript.Fire()：
       body.rb.velocity -= (Vector2)base.transform.right * num * knockBack;
2. Body.cs 近战 / 工具 / 徒手命中建筑那一记反冲（if (flag) 块）：
       rb.AddForce(-vector * atk.knockBack * num2, ForceMode2D.Impulse)
       （蹲着时挂在 limbs[1].rb 上，所以两边都补同一个刚体）
两条都是「把玩家往后推」的唯一入口，工具与徒手挖地走的是同一条近战路径。

开关本体放在 Settings.DefaultSettings() 里，位置：紧贴「弱化疼痛表现」(censorpain) 上方。
关掉时两处 if 都不进，原版数值一字不改。
"""
import sys
from pathlib import Path

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

MARK_SET = 'name = "recoilcomp"'
MARK_GUN = "CuRecoil.Compensate(body,"
MARK_BODY = "CiFix 后坐力补偿：挖/砍到东西"

SET_ANCHOR = ('\t\tlist.Add(new SettingBool\n'
              '\t\t{\n'
              '\t\t\tname = "censorpain",')
SET_NEW = (
    "\t\t// CiFix: 后坐力补偿（默认关）—— 挖矿/砍击/开枪反冲的水平分量按体力补回来，竖直不动\n"
    "\t\tlist.Add(new SettingBool\n"
    "\t\t{\n"
    "\t\t\tname = \"recoilcomp\",\n"
    "\t\t\tvalue = false,\n"
    "\t\t\tapply = () =>\n"
    "\t\t\t{\n"
    "\t\t\t\tCuRecoil.On = GetSetting<SettingBool>(\"recoilcomp\").value;\n"
    "\t\t\t},\n"
    "\t\t\tcategory = Setting.SettingCategory.Game\n"
    "\t\t});\n"
    + SET_ANCHOR
)

GUN_OLD = ("\t\tbody.rb.velocity -= (Vector2)base.transform.right * num * knockBack;")
GUN_NEW = (
    "\t\t// CiFix 后坐力补偿：先照原样吃这一下后坐力，再把水平分量按体力补回去（竖直不碰）\n"
    "\t\tVector2 cuKick = (Vector2)base.transform.right * num * knockBack;\n"
    "\t\tbody.rb.velocity -= cuKick;\n"
    "\t\tif (CuRecoil.On)\n"
    "\t\t{\n"
    "\t\t\tbody.rb.velocity += Vector2.right * CuRecoil.Compensate(body, 0f - cuKick.x);\n"
    "\t\t}"
)

BODY_OLD = (
    "\t\t\tif (flag)\n"
    "\t\t\t{\n"
    "\t\t\t\tif (standing)\n"
    "\t\t\t\t{\n"
    "\t\t\t\t\trb.AddForce(-vector * atk.knockBack * num2, ForceMode2D.Impulse);\n"
    "\t\t\t\t}\n"
    "\t\t\t\telse\n"
    "\t\t\t\t{\n"
    "\t\t\t\t\tlimbs[1].rb.AddForce(-vector * atk.knockBack * num2, ForceMode2D.Impulse);\n"
    "\t\t\t\t}\n"
)
BODY_NEW = (
    "\t\t\tif (flag)\n"
    "\t\t\t{\n"
    "\t\t\t\t// CiFix 后坐力补偿：挖/砍到东西那一记反冲，只补水平分量，竖直照原样\n"
    "\t\t\t\tVector2 cuImp = -vector * atk.knockBack * num2;\n"
    "\t\t\t\tif (standing)\n"
    "\t\t\t\t{\n"
    "\t\t\t\t\trb.AddForce(cuImp, ForceMode2D.Impulse);\n"
    "\t\t\t\t\tif (CuRecoil.On)\n"
    "\t\t\t\t\t{\n"
    "\t\t\t\t\t\trb.velocity += Vector2.right * CuRecoil.Compensate(this, "
    "cuImp.x / Mathf.Max(0.01f, rb.mass));\n"
    "\t\t\t\t\t}\n"
    "\t\t\t\t}\n"
    "\t\t\t\telse\n"
    "\t\t\t\t{\n"
    "\t\t\t\t\tlimbs[1].rb.AddForce(cuImp, ForceMode2D.Impulse);\n"
    "\t\t\t\t\tif (CuRecoil.On)\n"
    "\t\t\t\t\t{\n"
    "\t\t\t\t\t\tlimbs[1].rb.velocity += Vector2.right * CuRecoil.Compensate(this, "
    "cuImp.x / Mathf.Max(0.01f, limbs[1].rb.mass));\n"
    "\t\t\t\t\t}\n"
    "\t\t\t\t}\n"
)


def read(p):
    return p.read_text(encoding="utf-8", errors="surrogateescape")


def write(p, s):
    p.write_text(s, encoding="utf-8", errors="surrogateescape")


def patch_settings(sc_dir):
    p = sc_dir / "Settings.cs"
    src = read(p)
    if MARK_SET in src:
        print("[fix_recoil] Settings.cs already patched")
        return 0
    if src.count(SET_ANCHOR) != 1:
        print("[fix_recoil] Settings.cs anchor count=%d (want 1)" % src.count(SET_ANCHOR))
        return 1
    write(p, src.replace(SET_ANCHOR, SET_NEW, 1))
    print("[fix_recoil] Settings.cs patched (row above 弱化疼痛表现)")
    return 0


def patch_gun(sc_dir):
    p = sc_dir / "GunScript.cs"
    src = read(p)
    if MARK_GUN in src:
        print("[fix_recoil] GunScript already patched")
        return 0
    if src.count(GUN_OLD) != 1:
        print("[fix_recoil] GunScript anchor count=%d (want 1)" % src.count(GUN_OLD))
        return 1
    write(p, src.replace(GUN_OLD, GUN_NEW, 1))
    print("[fix_recoil] GunScript.Fire patched")
    return 0


def patch_body(sc_dir):
    p = sc_dir / "Body.cs"
    src = read(p)
    if MARK_BODY in src:
        print("[fix_recoil] Body already patched")
        return 0
    if src.count(BODY_OLD) != 1:
        print("[fix_recoil] Body anchor count=%d (want 1)" % src.count(BODY_OLD))
        return 1
    write(p, src.replace(BODY_OLD, BODY_NEW, 1))
    print("[fix_recoil] Body melee/tool recoil patched")
    return 0


def main(root):
    sc_dir = Path(root) / "Assets" / "Scripts" / "Assembly-CSharp"
    for f in ("Settings.cs", "GunScript.cs", "Body.cs"):
        if not (sc_dir / f).is_file():
            print("[fix_recoil] MISS %s" % (sc_dir / f))
            return 1
    for fn in (patch_settings, patch_gun, patch_body):
        rc = fn(sc_dir)
        if rc:
            return rc
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "."))
