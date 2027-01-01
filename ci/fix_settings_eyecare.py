#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""设置「游戏」分页再加一行：护眼模式（默认关）。

三处改动，都幂等：

1. Settings.cs —— 在 "nopainred" 那条前面插一条 SettingBool("eyecare")，
   于是行位置在「关闭疼痛大片红」正上方。apply 里把值塞进 CuEyeCare.On。

2. PlayerCamera.cs
   a) HandleScreenShaders：把开关当材质属性喂给 DmgMat（_CuEyeCare），
      DamageScreen 里据此把「乘亮 = 白闪」换成「乘暗 = 黑屏」。
   b) CommenceBlinding：那张全屏图在白/黑之间选一个（护眼模式 = 黑），
      1.5 秒硬顶 + 5 秒淡出的时序照旧；淡完在护眼模式下把图关掉，
      免得留一层 alpha=0 的全屏 Image 常驻画布、把触摸/点击的 raycast 吃掉。

3. 色差（AberPass 的 _Intensity）、扭曲、暗角、眼伤遮罩、疼痛红晕，一个都不碰。
"""
import sys
from pathlib import Path

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

MARK_SET = 'name = "eyecare"'
MARK_CAM_FLAG = "_CuEyeCare"
MARK_CAM_FLASH = "cuFlash"

# Settings.cs：插在 r172 那条 nopainred 之前（r172 的注释就是锚点）
SET_OLD = "\t\t// CiFix: 关闭疼痛大片红（默认关 = 红晕照常显示）"

SET_NEW = (
    "\t\t// CiFix: 护眼模式（默认关）—— 脑部受损那一下白闪换黑屏，第 9 层拿货的爆闪换黑的淡出\n"
    "\t\tlist.Add(new SettingBool\n"
    "\t\t{\n"
    "\t\t\tname = \"eyecare\",\n"
    "\t\t\tvalue = false,\n"
    "\t\t\tapply = () =>\n"
    "\t\t\t{\n"
    "\t\t\t\tCuEyeCare.On = GetSetting<SettingBool>(\"eyecare\").value;\n"
    "\t\t\t},\n"
    "\t\t\tcategory = Setting.SettingCategory.Game\n"
    "\t\t});\n"
    + SET_OLD
)

# PlayerCamera：把开关喂给 DmgMat
CAM_FLAG_OLD = "\t\tdamagePass.SetFloat(\"_BrainDamage\", num6 * num6);"
CAM_FLAG_NEW = (
    CAM_FLAG_OLD
    + "\n\t\tdamagePass.SetFloat(\"_CuEyeCare\", CuEyeCare.On ? 1f : 0f);"
)

# PlayerCamera.CommenceBlinding：白 -> 黑
FLASH_OLD = (
    "\t\tblindingImage.gameObject.SetActive(value: true);\n"
    "\t\tblindingImage.color = Color.white;\n"
)
FLASH_NEW = (
    "\t\tblindingImage.gameObject.SetActive(value: true);\n"
    "\t\tColor cuFlash = CuEyeCare.On ? Color.black : Color.white;\n"
    "\t\tblindingImage.color = cuFlash;\n"
)

FADE_OLD = "\t\t\tblindingImage.color = Color.white.WithAlpha(timer * 0.2f);"
FADE_NEW = "\t\t\tblindingImage.color = cuFlash.WithAlpha(timer * 0.2f);"

TAIL_OLD = (
    "\t\twhile (timer > 0f)\n"
    "\t\t{\n"
    "\t\t\ttimer -= Time.deltaTime;\n"
    "\t\t\tblindingImage.color = cuFlash.WithAlpha(timer * 0.2f);\n"
    "\t\t\tyield return null;\n"
    "\t\t}\n"
)
TAIL_NEW = (
    TAIL_OLD
    + "\t\tif (CuEyeCare.On)\n"
    "\t\t{\n"
    "\t\t\t// 淡完了就把这层全屏图收起来：留着 alpha=0 的 Image 会继续吃 raycast\n"
    "\t\t\tblindingImage.gameObject.SetActive(value: false);\n"
    "\t\t}\n"
)


def read(p):
    return p.read_text(encoding="utf-8", errors="surrogateescape")


def write(p, s):
    p.write_text(s, encoding="utf-8", errors="surrogateescape")


def patch_settings(sc_dir):
    p = sc_dir / "Settings.cs"
    src = read(p)
    if MARK_SET in src:
        print("[fix_eyecare] Settings.cs already patched")
        return 0
    if SET_OLD not in src:
        print("[fix_eyecare] Settings.cs ANCHOR NOT FOUND (run fix_settings_painred.py first)")
        return 1
    src = src.replace(SET_OLD, SET_NEW, 1)
    write(p, src)
    print("[fix_eyecare] Settings.cs patched, eyecare=%d" % src.count(MARK_SET))
    return 0


def patch_camera(sc_dir):
    p = sc_dir / "PlayerCamera.cs"
    src = read(p)

    if MARK_CAM_FLAG in src:
        print("[fix_eyecare] PlayerCamera flag already patched")
    else:
        if src.count(CAM_FLAG_OLD) != 1:
            print("[fix_eyecare] PlayerCamera flag anchor count=%d" % src.count(CAM_FLAG_OLD))
            return 1
        src = src.replace(CAM_FLAG_OLD, CAM_FLAG_NEW, 1)
        print("[fix_eyecare] PlayerCamera flag patched")

    if MARK_CAM_FLASH in src:
        print("[fix_eyecare] PlayerCamera flash already patched")
    else:
        for old, new, tag in ((FLASH_OLD, FLASH_NEW, "flash-color"),
                              (FADE_OLD, FADE_NEW, "flash-fade")):
            if src.count(old) != 1:
                print("[fix_eyecare] PlayerCamera %s anchor count=%d" % (tag, src.count(old)))
                return 1
            src = src.replace(old, new, 1)
        if src.count(TAIL_OLD) != 1:
            print("[fix_eyecare] PlayerCamera tail anchor count=%d" % src.count(TAIL_OLD))
            return 1
        src = src.replace(TAIL_OLD, TAIL_NEW, 1)
        print("[fix_eyecare] PlayerCamera flash patched")

    write(p, src)
    return 0


def main(root):
    sc_dir = Path(root) / "Assets" / "Scripts" / "Assembly-CSharp"
    if not (sc_dir / "Settings.cs").is_file():
        print("[fix_eyecare] MISS %s" % (sc_dir / "Settings.cs"))
        return 1
    rc = patch_settings(sc_dir)
    if rc:
        return rc
    return patch_camera(sc_dir)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "."))
