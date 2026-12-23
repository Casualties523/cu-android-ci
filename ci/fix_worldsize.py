#!/usr/bin/env python3
"""反导出工程丢了 WorldGeneration.chunkWidth/chunkHeight 的序列化值（字段在脚本里是
public uint，但场景/prefab 的 YAML 里没有这两项，运行时就是 0）。
0 会让 width/height = 0，chunks 数组是 [0,0]，世界生成协程在创建 chunk 阶段直接崩掉，
表现就是永远停在 "Instantiating chunks"、怎么等都进不去。

这里在启动世界生成之前补上兜底尺寸（幂等，标记 [CI-WorldSize]）。
	尺寸取自 XiaoQ 1.0.2 原包 WorldGeneration 组件的序列化值：16 x 16 chunk（=1024x1024 格）。
"""
import re
import sys

MARK = "[CI-WorldSize]"
CALL = 'StartCoroutine("InstantiateWorld", true);'

STUB = (
    "        // " + MARK + "\n"
    "        if (chunkWidth == 0)\n"
    "        {\n"
    "            chunkWidth = 16;\n"
    "        }\n"
    "        if (chunkHeight == 0)\n"
    "        {\n"
    "            chunkHeight = 16;\n"
    "        }\n"
    "        Debug.Log(\"" + MARK + " world \" + chunkWidth + \"x\" + chunkHeight);\n"
)


def patch(path):
    with open(path, encoding="utf-8") as f:
        s = f.read()
    if MARK in s:
        return "already"
    idx = s.find(CALL)
    if idx < 0:
        return "call-not-found"
    s = s[:idx] + STUB + s[idx:]
    with open(path, "w", encoding="utf-8") as f:
        f.write(s)
    return "patched"


def main():
    root = sys.argv[1].rstrip("/") if len(sys.argv) > 1 else "."
    cands = [
        root + "/Assets/Scripts/Assembly-CSharp/WorldGeneration.cs",
        root + "/gamesrc/WorldGeneration.cs",
        root + "/WorldGeneration.cs",
    ]
    for p in cands:
        try:
            print(p, patch(p))
            return
        except FileNotFoundError:
            continue
    print("WorldGeneration.cs not found under", root)


if __name__ == "__main__":
    main()
