#!/usr/bin/env python3
"""AssetRipper 反导出脚本的编译修正（幂等）。

当前只需两类修正：
1. CollisionDetectionMode2D.None 在 2022.3 已废弃为编译错误 → 换成 Discrete。
2. Item.cs 中 foreach 变量与参数同名（CS0136）→ 内部变量改名 child。
"""
import glob
import os
import sys

root = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject/Assets/Scripts/Assembly-CSharp"
changed = []

for path in sorted(glob.glob(os.path.join(root, "*.cs"))):
    with open(path, "r", encoding="utf-8-sig") as fh:
        src = fh.read()
    out = src.replace("CollisionDetectionMode2D.None", "CollisionDetectionMode2D.Discrete")
    out = out.replace(
        "\t\t\t\t\tforeach (Transform item in item.transform)\n\t\t\t\t\t{\n\t\t\t\t\t\tif (item.TryGetComponent<Item>(out var component))",
        "\t\t\t\t\tforeach (Transform child in item.transform)\n\t\t\t\t\t{\n\t\t\t\t\t\tif (child.TryGetComponent<Item>(out var component))",
    )
    # 3. 抬腿上台阶：净空探测原本从撞点上方 1 格起、探整身高（Dune 5.2 格），
    #    等于要求头顶再多两格空腔，矮洞里谁都上不去（表现为"卡脚"）。
    #    只把探测长度按台阶高度让出 1 格，碰撞盒尺寸一点不动。
    out = out.replace(
        "raycastHit2D.point + new Vector2(vector.x * 0.5f, 1f), Vector2.up, col.size.y,",
        "raycastHit2D.point + new Vector2(vector.x * 0.5f, 1f), Vector2.up, col.size.y - 1f,",
    )
    out = out.replace(
        "raycastHit2D.point + new Vector2(vector.x * -0.5f, 1f), Vector2.up, col.size.y,",
        "raycastHit2D.point + new Vector2(vector.x * -0.5f, 1f), Vector2.up, col.size.y - 1f,",
    )
    if out != src:
        with open(path, "w", encoding="utf-8") as fh:
            fh.write(out)
        changed.append(os.path.basename(path))

print("patched:", changed if changed else "none")
