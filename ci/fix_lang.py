#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_lang.py —— 把 1.0.2 的语言包塞进安卓包，并让 Locale 从 Resources 读。

背景：
  Locale.LoadLanguage() 读的是 Application.dataPath + "/Lang/<name>.json"。
  PC 上那是真实目录；安卓上 dataPath 指向 APK 内部（.../base.apk/assets），
  File.Exists 永远为假 —— 于是每次启动都 "Language missing!"，
  屏幕上刷一片红字 "Failed to load selected language file."。

做法：
  1. 把 ci/lang/{EN,zh-CN}.json 复制成 Assets/Resources/Lang/<name>.json.txt
     （Unity 只把 .txt/.bytes 当 TextAsset，.json 会被忽略），
  2. 在 Locale.LoadLanguage() 的 File.Exists 分支之前插入 Resources 回退块。
  两步都是幂等的。
"""
import os
import shutil
import sys

MARK = "[CI] lang from Resources"


def read(p):
    with open(p, "r", encoding="utf-8-sig", errors="replace") as f:
        return f.read()


def write(p, s):
    with open(p, "w", encoding="utf-8", newline="\n") as f:
        f.write(s)


def copy_lang(root, here):
    src = os.path.join(here, "lang")
    dst = os.path.join(root, "Assets", "Resources", "Lang")
    os.makedirs(dst, exist_ok=True)
    n = 0
    for name in sorted(os.listdir(src)):
        if not name.lower().endswith(".json"):
            continue
        shutil.copyfile(os.path.join(src, name), os.path.join(dst, name + ".txt"))
        n += 1
    print("[fix_lang] language packs staged: %d -> Assets/Resources/Lang" % n)
    return n


def patch_locale(root):
    p = os.path.join(root, "Assets", "Scripts", "Assembly-CSharp", "Locale.cs")
    if not os.path.exists(p):
        print("[fix_lang] WARN Locale.cs not found")
        return False
    t = read(p)
    if MARK in t:
        print("[fix_lang] Locale.cs already patched")
        return True

    anchor = 'if (File.Exists(Application.dataPath + "/Lang/" + currentLangName + ".json"))'
    if anchor not in t:
        print("[fix_lang] WARN anchor not found, skip")
        return False

    block = (
        "\t\t// " + MARK + "\n"
        "\t\t// 安卓上 Application.dataPath 在 APK 内部，File.Exists 恒假，改从 Resources 读\n"
        "\t\t{\n"
        "\t\t\tUnityEngine.TextAsset ciLang = UnityEngine.Resources.Load<UnityEngine.TextAsset>(\"Lang/\" + currentLangName);\n"
        "\t\t\tif (ciLang == null) ciLang = UnityEngine.Resources.Load<UnityEngine.TextAsset>(\"Lang/EN\");\n"
        "\t\t\tif (ciLang != null)\n"
        "\t\t\t{\n"
        "\t\t\t\ttry\n"
        "\t\t\t\t{\n"
        "\t\t\t\t\tcurrentLang = JsonConvert.DeserializeObject<Language>(ciLang.text);\n"
        "\t\t\t\t\tif (currentLang.version != Application.version)\n"
        "\t\t\t\t\t{\n"
        "\t\t\t\t\t\tLanguageSelect.LoadLanguageOutdated();\n"
        "\t\t\t\t\t}\n"
        "\t\t\t\t\treturn;\n"
        "\t\t\t\t}\n"
        "\t\t\t\tcatch\n"
        "\t\t\t\t{\n"
        "\t\t\t\t\tcurrentLang = new Language();\n"
        "\t\t\t\t\tDebug.LogError(\"[CI] language json broken: \" + currentLangName);\n"
        "\t\t\t\t\tLanguageSelect.LoadLanguageError();\n"
        "\t\t\t\t\treturn;\n"
        "\t\t\t\t}\n"
        "\t\t\t}\n"
        "\t\t}\n"
    )
    t = t.replace(anchor, block + "\t\t" + anchor, 1)
    write(p, t)
    print("[fix_lang] Locale.cs patched (Resources fallback)")
    return True


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"
    here = os.path.dirname(os.path.abspath(__file__))
    copy_lang(root, here)
    patch_locale(root)


if __name__ == "__main__":
    main()
