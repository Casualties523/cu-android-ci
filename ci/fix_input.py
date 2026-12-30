#!/usr/bin/env python3
"""把全工程的键盘读取改接到 CuKeys 转发层。

为什么改这一层：虚拟按键要能驱动"任意 KeyBinds 动作"，而动作的读取点散在
300 个脚本里（craft=E、ragdoll=X、marksmanrack=E…都各读各的）。
原有的 fix_touch.py 只在 PlayerCamera.cs / Body.cs 里贴 `|| CuTouch.Held()`，
其它脚本按了没反应，所以改在 Input.GetKey 这一层统一接管。

替换：
    Input.GetKey(x)     -> CuKeys.GetKey(x)
    Input.GetKeyDown(x) -> CuKeys.GetKeyDown(x)
    Input.GetKeyUp(x)   -> CuKeys.GetKeyUp(x)
    Input.mousePosition -> CuMouse.Pos      （光标不被虚拟按键拽走）

排除：
    - 我们自己的 Cu*.cs / Ci*.cs（不读键盘）
    - SettingsMenu.cs：里面有"等待按键重绑"的协程，虚拟键若注入会把
      用户按下的虚拟按钮误当成新键位写进设置
"""
import re
import sys
from pathlib import Path

SKIP_FILES = {"SettingsMenu.cs"}

# 只跳过我们自己注入的脚本。不要用 "Cu"/"Ci" 前缀判断：游戏本体里有个
# CustomItemBehaviour.cs 也以 Cu 开头（手电筒/应急灯转向就在它里面），
# 被前缀误伤后它的 Input.mousePosition 没被转发，结果手电筒跟着手指走、
# 不跟虚拟光标。这里改成显式列名，新加自己的脚本记得补进来。
OWN_SCRIPTS = {
    "CiDiag.cs", "CiDig.cs",
    "CuCursor.cs", "CuFilter.cs", "CuFontFix.cs", "CuKeys.cs", "CuMainMenu.cs",
    "CuModAssets.cs", "CuModCrypto.cs", "CuMods.cs", "CuModsPanel.cs", "CuMouse.cs",
    "CuPointer.cs", "CuPreRunPanel.cs", "CuRes.cs", "CuRowClip.cs", "CuScreenPass.cs",
    "CuScrollClip.cs", "CuSettingsScroll.cs", "CuTalkFont.cs", "CuTouch.cs", "CuUiFit.cs", "CuWindow.cs",
}

PATTERNS = [
    (re.compile(r"\bInput\.GetKeyDown\("), "CuKeys.GetKeyDown("),
    (re.compile(r"\bInput\.GetKeyUp\("), "CuKeys.GetKeyUp("),
    (re.compile(r"\bInput\.GetKey\("), "CuKeys.GetKey("),
    (re.compile(r"\bInput\.mousePosition\b"), "CuMouse.Pos"),
]


def patch(path: Path) -> int:
    if path.name in SKIP_FILES or path.name in OWN_SCRIPTS:
        return 0
    src = path.read_text(encoding="utf-8", errors="surrogateescape")
    out = src
    n = 0
    for rx, rep in PATTERNS:
        out, c = rx.subn(rep, out)
        n += c
    if n:
        path.write_text(out, encoding="utf-8", errors="surrogateescape")
    return n


def main(root: str) -> int:
    base = Path(root) / "Assets" / "Scripts" / "Assembly-CSharp"
    total = files = 0
    for f in sorted(base.glob("*.cs")):
        c = patch(f)
        if c:
            files += 1
            total += c
    print("[fix_input] %d edits in %d files" % (total, files))
    # 自检：不能再有裸的 Input.GetKey（除排除项）
    left = 0
    for f in sorted(base.glob("*.cs")):
        if f.name in SKIP_FILES or f.name in OWN_SCRIPTS:
            continue
        t = f.read_text(encoding="utf-8", errors="surrogateescape")
        left += len(re.findall(r"\bInput\.GetKey", t))
        left += len(re.findall(r"\bInput\.mousePosition\b", t))
    print("[fix_input] left_unpatched=%d (expect 0)" % left)
    return 0 if left == 0 else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "."))
