#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""在设置「游戏」分页里，「弱化疼痛表现」上面加一行开关：关闭疼痛大片红（默认关）。

两处改动，都是幂等的：

1. Settings.cs —— 在 name = "censorpain" 那一条前面插一条 SettingBool("nopainred")。
   行顺序就是 DefaultSettings() 里的顺序，所以插在前面正好显示在「弱化疼痛表现」之上。
   apply 里把值塞进 CuPainRed.Off；Settings.LoadSettings() 的 ApplyAll() 开机就调一次，
   存档 / 重置默认都走游戏自己那套 settings.json，不用我们另存。

2. PlayerCamera.cs —— HandleScreenShaders 每帧写 mainScreenPass 的 _Pain。
   开关打开时喂 0，SH_SCREEN 里那块疼痛血色贴图（painimage + paingrain + 心跳调制）
   整段不画。疼痛值、心跳音效、呻吟、bonusPass 的色散扭曲都不动。

语言键在 ci/lang/zh-CN.json 与 EN.json 里：gamesetnopainred / gamesetnopainreddsc。
"""
import sys
from pathlib import Path

# Windows runner 的 stdout 默认 cp1252，打印中文会直接把构建搞挂
if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

MARK_SET = 'name = "nopainred"'
MARK_CAM = "CuPainRed.Off ?"

SET_OLD = '\t\tlist.Add(new SettingBool\n\t\t{\n\t\t\tname = "censorpain",'

SET_NEW = (
    "\t\t// CiFix: 关闭疼痛大片红（默认关 = 红晕照常显示）\n"
    "\t\tlist.Add(new SettingBool\n"
    "\t\t{\n"
    "\t\t\tname = \"nopainred\",\n"
    "\t\t\tvalue = false,\n"
    "\t\t\tapply = () =>\n"
    "\t\t\t{\n"
    "\t\t\t\tCuPainRed.Off = GetSetting<SettingBool>(\"nopainred\").value;\n"
    "\t\t\t},\n"
    "\t\t\tcategory = Setting.SettingCategory.Game\n"
    "\t\t});\n"
    + SET_OLD
)

CAM_OLD = 'mainScreenPass.SetFloat("_Pain", num * 0.01f);'
CAM_NEW = 'mainScreenPass.SetFloat("_Pain", CuPainRed.Off ? 0f : num * 0.01f);'


def read(p):
    return p.read_text(encoding="utf-8", errors="surrogateescape")


def write(p, s):
    p.write_text(s, encoding="utf-8", errors="surrogateescape")


def patch_settings(sc_dir):
    p = sc_dir / "Settings.cs"
    src = read(p)
    if MARK_SET in src:
        print("[fix_painred] Settings.cs already patched")
        return 0
    if SET_OLD not in src:
        print("[fix_painred] Settings.cs ANCHOR NOT FOUND")
        return 1
    src = src.replace(SET_OLD, SET_NEW, 1)
    write(p, src)
    print("[fix_painred] Settings.cs patched, nopainred=%d" % src.count(MARK_SET))
    return 0


def patch_camera(sc_dir):
    p = sc_dir / "PlayerCamera.cs"
    src = read(p)
    if MARK_CAM in src:
        print("[fix_painred] PlayerCamera.cs already patched")
        return 0
    n = src.count(CAM_OLD)
    if n != 1:
        print("[fix_painred] PlayerCamera.cs anchor count=%d (want 1)" % n)
        return 1
    src = src.replace(CAM_OLD, CAM_NEW, 1)
    write(p, src)
    print("[fix_painred] PlayerCamera.cs patched")
    return 0


def main(root):
    sc_dir = Path(root) / "Assets" / "Scripts" / "Assembly-CSharp"
    if not (sc_dir / "Settings.cs").is_file():
        print("[fix_painred] MISS %s" % (sc_dir / "Settings.cs"))
        return 1
    rc = patch_settings(sc_dir)
    if rc:
        return rc
    return patch_camera(sc_dir)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "."))
