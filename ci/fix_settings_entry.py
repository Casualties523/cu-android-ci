#!/usr/bin/env python3
"""在「设置 → 控制」分页末尾追加一行「触屏按键布局」入口。

行为按用户要求：
- 行固定在控制分页最下面（语言那套整行按钮预制体 Special/GameSettingLanguage 复用）
- 没进存档时置灰且不可点（Button.interactable = false）
- 进了存档才变白可按，点了进触屏编辑态（CuTouch.OpenFromSettings）
"""
import sys
from pathlib import Path

MARK = "CuTouch.OpenFromSettings"

ANCHOR = "\t\tcontent.sizeDelta = new Vector2(content.sizeDelta.x, num);"

BLOCK = """\t\t// CiFix: 控制分页末尾追加「触屏按键布局」入口（进存档后才可按）
\t\tif (category == Setting.SettingCategory.Input)
\t\t{
\t\t\tGameObject cuRow = Utils.Create("Special/GameSettingLanguage", content);
\t\t\tcuRow.transform.GetChild(0).GetComponent<TextMeshProUGUI>().text = "触屏按键布局  ▸";
\t\t\tcuRow.GetComponent<Button>().onClick.AddListener(() => CuTouch.OpenFromSettings());
\t\t\tcuRow.GetComponent<RectTransform>().anchoredPosition = new Vector2(0f, 0f - num - cuRow.GetComponent<RectTransform>().sizeDelta.y * 0.5f);
\t\t\tnum += cuRow.GetComponent<RectTransform>().sizeDelta.y;
\t\t\tbool cuReady = CuTouch.WorldReady;
\t\t\tcuRow.GetComponent<Button>().interactable = cuReady;
\t\t\tif (!cuReady)
\t\t\t{
\t\t\t\tcuRow.transform.GetChild(0).GetComponent<TextMeshProUGUI>().color = new Color(1f, 1f, 1f, 0.35f);
\t\t\t}
\t\t\tspawnedSettings.Add(cuRow);
\t\t}
"""


def main(root: str) -> int:
    p = Path(root) / "Assets" / "Scripts" / "Assembly-CSharp" / "SettingsMenu.cs"
    src = p.read_text(encoding="utf-8", errors="surrogateescape")
    if MARK in src:
        print("[fix_settings_entry] already patched")
        return 0
    if ANCHOR not in src:
        print("[fix_settings_entry] ANCHOR NOT FOUND")
        return 1
    src = src.replace(ANCHOR, BLOCK + ANCHOR, 1)
    p.write_text(src, encoding="utf-8", errors="surrogateescape")
    print("[fix_settings_entry] patched, rows=%d" % src.count(MARK))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "."))
