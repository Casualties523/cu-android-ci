#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""设置「游戏」分页再加一行：护眼模式（默认关）。

【r174 修了什么】
r173 我把它挂在 DamageScreen 的脑伤乘亮上（`c * nz`），那是**持续**的视野噪声，
表现成脑伤期间画面一直在压暗，触发点根本不对。真正的「突然猛地一闪」是
`Body` 每 30 秒掷骰子掷中的那一下：

    if (Random.value > brainHealth*0.01 && Random.value < 0.75 && conscious)
        PlayerCamera.StartCoroutine("FlashBrain");

`FlashBrain()` 的构成正好是「静态 + 闪 + 彩色」三段：
  截屏 -> 拿这张截图当全屏 RawImage(brainFlash) 的贴图（静态）
       -> 染一个随机亮色（每通道 Random.Range(0.5,1)）（彩色）
       -> 硬顶 Random.Range(0.75,2.5) 秒后，alpha 以 0.14/s 淡出（闪一下，然后慢慢退）

所以护眼模式只需要换掉那个染色：范围内染成纯黑，时长与淡出速率一字不改，
就是「黑屏 -> 慢慢变清晰 -> 关掉图、销毁截图，等下一次掷骰子」。

【改动，都幂等】
1. Settings.cs —— 在 "nopainred" 前面插 SettingBool("eyecare")，默认 false。
2. PlayerCamera.FlashBrain —— 染色在护眼模式下取纯黑。
3. PlayerCamera.CommenceBlinding —— 第 9 层拿货那张全屏图同样白改黑，时序照旧；
   淡完在护眼模式下把图关掉（不留 alpha=0 的全屏 Image 长期吃 raycast）。

色差、扭曲、暗角、眼伤遮罩、疼痛红晕、DamageScreen 的脑伤噪声，一个都不碰。
"""
import sys
from pathlib import Path

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

MARK_SET = 'name = "eyecare"'
MARK_FLASHBRAIN = "CuEyeCare.On ? Color.black : new Color(UnityEngine.Random.Range(0.5f"
MARK_BLIND = "cuFlash"

SET_OLD = "\t\t// CiFix: 关闭疼痛大片红（默认关 = 红晕照常显示）"
SET_NEW = (
    "\t\t// CiFix: 护眼模式（默认关）—— 脑伤幻视那一闪、第 9 层拿货的爆闪，都换成黑屏然后慢慢淡回清晰\n"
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

# FlashBrain 的染色行
FB_OLD = ("\t\tColor clr = new Color(UnityEngine.Random.Range(0.5f, 1f), "
          "UnityEngine.Random.Range(0.5f, 1f), UnityEngine.Random.Range(0.5f, 1f));")
FB_NEW = (
    "\t\t// CiFix 护眼模式：这一步本来是「截屏 + 随机亮色染色」，也就是脑伤幻视那一闪。\n"
    "\t\t// 打开后染成纯黑：硬顶时长、淡出速率、销毁截图全都不改，只把「亮」换成「黑」。\n"
    "\t\tColor clr = CuEyeCare.On ? Color.black : "
    "new Color(UnityEngine.Random.Range(0.5f, 1f), UnityEngine.Random.Range(0.5f, 1f), "
    "UnityEngine.Random.Range(0.5f, 1f));"
)

# CommenceBlinding：白 -> 黑
BLIND_OLD = (
    "\t\tblindingImage.gameObject.SetActive(value: true);\n"
    "\t\tblindingImage.color = Color.white;\n"
)
BLIND_NEW = (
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
    changed = False

    # 1) 幻视那一闪：染色换黑
    if MARK_FLASHBRAIN in src:
        print("[fix_eyecare] FlashBrain already patched")
    else:
        n = src.count(FB_OLD)
        if n != 1:
            print("[fix_eyecare] FlashBrain anchor count=%d (want 1)" % n)
            return 1
        src = src.replace(FB_OLD, FB_NEW, 1)
        changed = True
        print("[fix_eyecare] FlashBrain patched")

    # 2) 第 9 层拿货：白 -> 黑
    if MARK_BLIND in src:
        print("[fix_eyecare] CommenceBlinding already patched")
    else:
        for old, new, tag in ((BLIND_OLD, BLIND_NEW, "blind-color"),
                              (FADE_OLD, FADE_NEW, "blind-fade")):
            if src.count(old) != 1:
                print("[fix_eyecare] %s anchor count=%d" % (tag, src.count(old)))
                return 1
            src = src.replace(old, new, 1)
        if src.count(TAIL_OLD) != 1:
            print("[fix_eyecare] blind-tail anchor count=%d" % src.count(TAIL_OLD))
            return 1
        src = src.replace(TAIL_OLD, TAIL_NEW, 1)
        changed = True
        print("[fix_eyecare] CommenceBlinding patched")

    if changed:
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
