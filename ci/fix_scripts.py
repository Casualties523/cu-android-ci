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
    # 3) 卡腿：站宽 1.6 + 圆角 0.1 => 实际外廓 1.8，两格洞只剩 0.1/边的余量，
    #    人挖开脚下两格后吊在洞里下不去，要再挖一格。这里圆角抹平、站宽收到 1.5。
    old_col = "\t\torigColSize = col.size;"
    new_col = (
        "\t\t// CiFix: 宽 1.5、圆角 0.1（原版值）。圆角必须保留：强制下蹲探测框用的是\n"
        "\t\t// origColSize（不含圆角），真实外廓比它宽 2*edgeRadius，圆角清零后两者等宽，\n"
        "\t\t// 人一贴墙探测框就碰到墙 -> 永久强制蹲；同时圆角还决定落地/贴墙/台阶三条探测距离\n"
        "\t\t// 身高按角色：Dune(charType 2)=5.0、Experiment(0)=4.8、Milky(1)=4.25（单位：格）\n"
        "\t\tcol.edgeRadius = 0.1f;\n"
        "\t\tfloat ciH = 5f;\n"
        "\t\tif (charType == 0) ciH = 4.8f;\n"
        "\t\telse if (charType == 1) ciH = 4.25f;\n"
        "\t\tcol.size = new Vector2(1.5f, ciH);\n"
        "\t\torigColSize = col.size;"
    )
    if old_col in out:
        out = out.replace(old_col, new_col, 1)
    old_crouch = (
        "\t\tcol.size = Vector2.Lerp(origColSize, origColSize * new Vector2(1f, 0.5f), crouchAmount);\n"
        "\t\tcol.offset = Vector2.Lerp(Vector2.zero, new Vector2(0f, (0f - origColSize.y) * 0.25f), crouchAmount);"
    )
    new_crouch = (
        "\t\t// CiFix: 蹲下从头顶削两格。3 格通道高 3.0，而 edgeRadius 0.1 会把外廓上下各撑 0.1，\n"
        "\t\t// 所以 size 得钳到 2.6（外廓 2.8）才真能钻过去：Dune 5.0->2.6、Experiment 4.8->2.6、Milky 4.25->2.25\n"
        "\t\tcol.size = Vector2.Lerp(origColSize, new Vector2(origColSize.x, Mathf.Max(1.42f, Mathf.Min(2.6f, origColSize.y - 2f))), crouchAmount);\n"
        "\t\tcol.offset = Vector2.Lerp(Vector2.zero, new Vector2(0f, -1f), crouchAmount);"
    )
    if old_crouch in out:
        out = out.replace(old_crouch, new_crouch, 1)
    # 4) 屏幕水珠颜色：原来读场景里另存的一份 liquidColors 数组，和液体表可能对不上，
    #    结果水/荧光藻/石油/岩浆沾上来都是同一副灰白样子。改成按液体 id 去
    #    Liquids.Registry 里取每种液体自己的 color，天然带正确色相。
    old_lq = (
        "\tpublic Color LiquidColor(Vector2Int pos)\n"
        "\t{\n"
        "\t\treturn liquidColors[GetLiquid(pos.x, pos.y)];\n"
        "\t}"
    )
    new_lq = (
        "\tpublic Color LiquidColor(Vector2Int pos)\n"
        "\t{\n"
        "\t\t// CiFix: 水珠颜色按液体类型取（水=偏蓝白、荧光藻=绿、石油=近黑、岩浆/红泥=暗红）\n"
        "\t\tstring ciName;\n"
        "\t\tLiquidType ciType;\n"
        "\t\tif (WorldFluidToLiquidID.TryGetValue(GetLiquid(pos.x, pos.y), out ciName)\n"
        "\t\t\t&& !string.IsNullOrEmpty(ciName) && Liquids.Registry.TryGetValue(ciName, out ciType))\n"
        "\t\t{\n"
        "\t\t\tColor ciCol = ciType.color;\n"
        "\t\t\tciCol.a = 1f;\n"
        "\t\t\treturn ciCol;\n"
        "\t\t}\n"
        "\t\treturn Color.white;\n"
        "\t}"
    )
    if old_lq in out:
        out = out.replace(old_lq, new_lq, 1)

    # 5) 骨折/脱臼图标在征血面板上显示成白方块：AssetRipper 导出的 Sprite 资产
    #    网格/UV 数据是坏的，Image 拿到手就画白块（图本身在，原版正常）。
    #    改成用同一张贴图现场重建一个等效 Sprite（尺寸/轴心沿用资产值）。
    old_fr = "\t\t\tlimbFractureImage.sprite = limbFracturedSprite;"
    new_fr = "\t\t\tlimbFractureImage.sprite = CuRes.FixSprite(limbFracturedSprite, 33.33333f, \"fracture\");"
    old_dis = "\t\t\tlimbFractureImage.sprite = limbDislocatedSprite;"
    new_dis = "\t\t\tlimbFractureImage.sprite = CuRes.FixSprite(limbDislocatedSprite, 33.33333f, \"dislocation\");"
    if old_fr in out:
        out = out.replace(old_fr, new_fr, 1)
    if old_dis in out:
        out = out.replace(old_dis, new_dis, 1)

    if out != src:
        with open(path, "w", encoding="utf-8") as fh:
            fh.write(out)
        changed.append(os.path.basename(path))

print("patched:", changed if changed else "none")
