#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_guards.py —— 给「没有玩家/没有世界」的场景补运行时判空。

现象：
  标题场景（SampleScene）诊断条 err 1659，全是 NullReferenceException：
    PlayerCamera.LateUpdate -> HandleScreenShaders -> body.isRight
    FluidManager.Update      -> PlayerCamera.main.body.transform
    FluidManager.SimulationStep -> WorldGeneration.world.WorldToBlockPos
  反导出时 PlayerCamera / FluidManager 被放进了常驻层，于是标题场景也在跑
  世界逻辑，而这时 body / world 都还不存在，每帧刷几十条异常。

  这些对象在标题场景本来就没有意义，直接判空返回；进入游戏后 body/world 有值，
  行为与原来完全一致。幂等：带 [CI-Guard] 标记，重复跑不会重复插。
"""
import os
import sys

TAG = "[CI-Guard]"


def read(p):
    with open(p, "r", encoding="utf-8-sig", errors="replace") as f:
        return f.read()


def write(p, s):
    with open(p, "w", encoding="utf-8", newline="\n") as f:
        f.write(s)


def insert_after(path, anchor, body, label, key):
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
    print("[fix_guards] %s guarded" % label)
    return True


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"
    scripts = os.path.join(root, "Assets", "Scripts", "Assembly-CSharp")

    # 1) PlayerCamera：没有 body 就不是世界场景，整帧 UI/相机逻辑都跳过
    insert_after(
        os.path.join(scripts, "PlayerCamera.cs"),
        "private void LateUpdate()\n\t{",
        "\n\t\t// %s 标题场景没有 body，继续跑只会每帧抛 NRE\n"
        "\t\tif (body == null) { return; }\n" % TAG,
        "PlayerCamera.LateUpdate",
        "if (body == null) { return; }",
    )

    # 2) FluidManager.Update：没有玩家或没有水材质就跳过
    insert_after(
        os.path.join(scripts, "FluidManager.cs"),
        "private void Update()\n\t{",
        "\n\t\t// %s 标题场景没有玩家/水材质，跳过反射高度更新\n"
        "\t\tif (PlayerCamera.main == null || PlayerCamera.main.body == null"
        " || waterMat == null || WorldGeneration.world == null) { return; }\n" % TAG,
        "FluidManager.Update",
        "waterMat == null || WorldGeneration.world == null) { return; }",
    )

    # 3) FluidManager.SimulationStep：没有世界就不模拟
    insert_after(
        os.path.join(scripts, "FluidManager.cs"),
        "public void SimulationStep()\n\t{",
        "\n\t\t// %s 没有世界时流体模拟无意义\n"
        "\t\tif (WorldGeneration.world == null || PlayerCamera.main == null) { return; }\n" % TAG,
        "FluidManager.SimulationStep",
        "if (WorldGeneration.world == null || PlayerCamera.main == null) { return; }",
    )


if __name__ == "__main__":
    main()
