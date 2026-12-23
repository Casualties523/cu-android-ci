#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_guards.py —— 给「没有玩家/没有世界」的场景补运行时保护。

背景（r12 实测仍 err 1244）：
  光在方法开头判空不够 —— NRE 来自方法体内部更深的位置：
    PlayerCamera.HandleScreenShaders   （被 LateUpdate 内外多处调用）
    PlayerCamera.LateUpdate
    FluidManager.Update
    FluidManager.SimulationStep
  标题场景里这些常驻组件照样每帧跑，body/world 未就绪就抛，
  既刷屏又拖帧（异常构造 + 栈展开）。

做法（两级）：
  1) 方法开头仍插判空（省掉大部分每帧开销，行为与进游戏后一致）；
  2) 再给整个方法体套 try/catch，兜住内部任何 NRE，只记一次到诊断条
     （CiDiag.NoteGuard），不再每帧刷。
两个标记各自幂等：[CI-Guard] / [CI-Guard-Try]。
"""
import os
import sys

TAG = "[CI-Guard]"
TAG_TRY = "[CI-Guard-Try]"

PLAYER = "PlayerCamera"
FLUID = "FluidManager"


def read(p):
    with open(p, "r", encoding="utf-8-sig", errors="replace") as f:
        return f.read()


def write(p, s):
    with open(p, "w", encoding="utf-8", newline="\n") as f:
        f.write(s)


def find_body_span(t, sig):
    """从签名找到方法体的 { ... }（跳过字符串与注释）。返回 (open_idx, close_idx)。"""
    i = t.find(sig)
    if i < 0:
        return None
    b = t.find("{", i)
    if b < 0:
        return None
    depth = 0
    j = b
    n = len(t)
    mode = None  # None / 'sq' / 'dq' / 'line' / 'block'
    while j < n:
        ch = t[j]
        nxt = t[j + 1] if j + 1 < n else ""
        if mode is None:
            if ch == "/" and nxt == "/":
                mode = "line"
                j += 2
                continue
            if ch == "/" and nxt == "*":
                mode = "block"
                j += 2
                continue
            if ch == '"':
                mode = "dq"
            elif ch == "'":
                mode = "sq"
            elif ch == "{":
                depth += 1
            elif ch == "}":
                depth -= 1
                if depth == 0:
                    return b, j
        elif mode == "line":
            if ch == "\n":
                mode = None
        elif mode == "block":
            if ch == "*" and nxt == "/":
                mode = None
                j += 2
                continue
        elif mode == "dq":
            if ch == "\\":
                j += 2
                continue
            if ch == '"':
                mode = None
        elif mode == "sq":
            if ch == "\\":
                j += 2
                continue
            if ch == "'":
                mode = None
        j += 1
    return None


def guard_null(path, anchor, body, key, label):
    if not os.path.exists(path):
        print("[fix_guards] WARN missing " + path)
        return False
    t = read(path)
    if key in t:
        print("[fix_guards] %s already guarded" % label)
        return True
    idx = t.find(anchor)
    if idx < 0:
        print("[fix_guards] WARN anchor not found for " + label)
        return False
    idx += len(anchor)
    t = t[:idx] + body + t[idx:]
    write(path, t)
    print("[fix_guards] %s guarded (null-check)" % label)
    return True


def wrap_try(path, sig, label):
    if not os.path.exists(path):
        print("[fix_guards] WARN missing " + path)
        return False
    t = read(path)
    if TAG_TRY + " " + label in t:
        print("[fix_guards] %s already try-wrapped" % label)
        return True
    span = find_body_span(t, sig)
    if not span:
        print("[fix_guards] WARN body span not found for " + label)
        return False
    b, e = span
    head = (
        "\n\t\t// " + TAG_TRY + " " + label +
        " 兜住方法体内部仍可能出现的 NRE（只记一次，不刷屏）\n"
        "\t\ttry\n\t\t{"
    )
    tail = (
        "\n\t\t}\n"
        "\t\tcatch (System.Exception ciEx)\n"
        "\t\t{\n"
        "\t\t\tCiDiag.NoteGuard(\"" + label + ": \" + ciEx.GetType().Name);\n"
        "\t\t}"
    )
    t = t[:b + 1] + head + t[b + 1:e] + tail + t[e:]
    write(path, t)
    print("[fix_guards] %s try-wrapped" % label)
    return True


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"
    scripts = os.path.join(root, "Assets", "Scripts", "Assembly-CSharp")
    pc = os.path.join(scripts, PLAYER + ".cs")
    fm = os.path.join(scripts, FLUID + ".cs")

    # ---- 1) 判空（省开销）----
    guard_null(
        pc, "private void LateUpdate()\n\t{",
        "\n\t\t// %s 标题场景没有 body，继续跑只会每帧抛 NRE\n"
        "\t\tif (body == null) { return; }\n" % TAG,
        "if (body == null) { return; }", "PlayerCamera.LateUpdate")
    guard_null(
        fm, "private void Update()\n\t{",
        "\n\t\t// %s 标题场景没有玩家/水材质，跳过反射高度更新\n"
        "\t\tif (PlayerCamera.main == null || PlayerCamera.main.body == null"
        " || waterMat == null || WorldGeneration.world == null) { return; }\n" % TAG,
        "waterMat == null || WorldGeneration.world == null) { return; }", "FluidManager.Update")
    guard_null(
        fm, "public void SimulationStep()\n\t{",
        "\n\t\t// %s 没有世界时流体模拟无意义\n"
        "\t\tif (WorldGeneration.world == null || PlayerCamera.main == null) { return; }\n" % TAG,
        "if (WorldGeneration.world == null || PlayerCamera.main == null) { return; }",
        "FluidManager.SimulationStep")

    # ---- 2) try/catch 兜底（吞内部 NRE，只记一次）----
    wrap_try(pc, "private void LateUpdate()", "PlayerCamera.LateUpdate")
    wrap_try(pc, "private void HandleScreenShaders()", "PlayerCamera.HandleScreenShaders")
    wrap_try(fm, "private void Update()", "FluidManager.Update")
    wrap_try(fm, "public void SimulationStep()", "FluidManager.SimulationStep")


if __name__ == "__main__":
    main()
