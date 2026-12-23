#!/usr/bin/env python3
"""把 PC 的键盘输入点接到 CuTouch 触屏层上。

1. PlayerCamera 的两行移动写入后面叠加摇杆向量（clamp 到 -1..1）
2. 全局把 Input.GetKey(KeyBinds.GetBind("x")) 改成 (原式 || CuTouch.Held("x"))
   Input.GetKeyDown(...) 同理接 CuTouch.Down("x")
"""
import re
import sys
from pathlib import Path

MARK = "CuTouch"

MOVE_OLD = (
    'body.moveDir.x = (Input.GetKey(KeyBinds.GetBind("right")) ? 1f : 0f) - (Input.GetKey(KeyBinds.GetBind("left")) ? 1f : 0f);\n'
    '\t\tbody.moveDir.y = (Input.GetKey(KeyBinds.GetBind("up")) ? 1f : 0f) - (Input.GetKey(KeyBinds.GetBind("down")) ? 1f : 0f);'
)

GETKEY = re.compile(r'Input\.GetKey\(KeyBinds\.GetBind\("(\w+)"\)\)')
GETKEYDOWN = re.compile(r'Input\.GetKeyDown\(KeyBinds\.GetBind\("(\w+)"\)\)')


def patch_file(path: Path) -> int:
    if not path.exists():
        return 0
    src = path.read_text(encoding="utf-8", errors="surrogateescape")
    if MARK in src:
        return 0
    n = 0

    if MOVE_OLD in src:
        new = (
            'body.moveDir.x = (Input.GetKey(KeyBinds.GetBind("right")) ? 1f : 0f) - (Input.GetKey(KeyBinds.GetBind("left")) ? 1f : 0f);\n'
            '\t\tbody.moveDir.y = (Input.GetKey(KeyBinds.GetBind("up")) ? 1f : 0f) - (Input.GetKey(KeyBinds.GetBind("down")) ? 1f : 0f);\n'
            '\t\tbody.moveDir.x = Mathf.Clamp(body.moveDir.x + CuTouch.Stick.x, -1f, 1f);\n'
            '\t\tbody.moveDir.y = Mathf.Clamp(body.moveDir.y + CuTouch.Stick.y, -1f, 1f);'
        )
        src = src.replace(MOVE_OLD, new, 1)
        n += 1

    def _gk(m):
        return '(Input.GetKey(KeyBinds.GetBind("%s")) || CuTouch.Held("%s"))' % (m.group(1), m.group(1))

    def _gkd(m):
        return '(Input.GetKeyDown(KeyBinds.GetBind("%s")) || CuTouch.Down("%s"))' % (m.group(1), m.group(1))

    src, c1 = GETKEYDOWN.subn(_gkd, src)
    src, c2 = GETKEY.subn(_gk, src)
    n += c1 + c2

    path.write_text(src, encoding="utf-8", errors="surrogateescape")
    return n


def main(root: str) -> int:
    base = Path(root) / "Assets" / "Scripts" / "Assembly-CSharp"
    targets = ["PlayerCamera.cs", "Body.cs"]
    total = 0
    for t in targets:
        c = patch_file(base / t)
        print("[fix_touch] %s: %d" % (t, c))
        total += c
    print("[fix_touch] done, %d edits" % total)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "."))
