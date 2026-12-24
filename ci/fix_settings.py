#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_settings.py —— 把设置面板预制体里的硬编码英文换成中文。

背景：
  SettingsMenu.cs 里所有「设置项」的名字和描述都走 Locale.GetOther("gameset"+name)，
  zh-CN.json 里 92 个 gameset* 键全都有中文，所以设置项本身是好的。
  但面板骨架 —— 标题、返回、恢复默认、五个分类 tab —— 是预制体里写死的 m_text，
  代码从不覆盖它们，于是永远是英文：Settings / Back / Reset to default /
  video / audio / game / input / language。

做法：
  直接改 Assets/Resources/special/SettingsMenu.prefab 的 m_text 值。
  每个替换都幂等：已经替换过的不会重复替换。
"""
import os
import sys

# 原文 -> 中文
PAIRS = [
    ("m_text: Settings", "m_text: 设置"),
    ("m_text: Back", "m_text: 返回"),
    ("m_text: Reset to default", "m_text: 恢复默认"),
    ("m_text: video", "m_text: 画面"),
    ("m_text: audio", "m_text: 声音"),
    ("m_text: game", "m_text: 游戏"),
    ("m_text: input", "m_text: 按键"),
    ("m_text: language", "m_text: 语言"),
]

REL = os.path.join("Assets", "Resources", "special", "SettingsMenu.prefab")


def main(root):
    p = os.path.join(root, REL)
    if not os.path.isfile(p):
        print("[fix_settings] MISS " + p)
        return 1

    with open(p, "r", encoding="utf-8") as f:
        s = f.read()

    changed = 0
    for a, b in PAIRS:
        n = s.count(a)
        if n:
            s = s.replace(a, b)
            changed += n
            print("[fix_settings] %s -> %s x%d" % (a, b, n))

    if changed:
        with open(p, "w", encoding="utf-8", newline="\n") as f:
            f.write(s)
    print("[fix_settings] total %d replacement(s)" % changed)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"))
