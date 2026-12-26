#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_ui_bool.py —— 设置页「画面」标签下的勾选框（全屏/垂直同步/像素化/加深背景/取消镜头缓冲/泛光）按不动。

实机反馈：同一页里滑块都能拖，勾选框全都没反应、勾也不出现。
从工程里读到的结构（Resources/special/GameSettingBool.prefab）：
  GameSettingBool  1058×52 行
    Label          TMP，949 宽，raycastTarget=1（把左侧大片区域吃掉）
    Toggle         RectTransform 只有 32.8×32.5，贴在行右端（x=-26.5）
      Background   Image，raycastTarget=1（这才是真正的点击命中图）
      Checkmark    Image，Toggle 靠 canvasRenderer.SetAlpha 控制显隐
  Toggle.m_TargetGraphic / m_IsOn 都在，引用也没断。

所以问题不在"点不到 EventSystem"（同一页滑块在用），而是三件事叠加：
  1) 命中区只有 32×32，手指基本点不中；
  2) 勾的显隐只走 Toggle 内部那段 canvasRenderer alpha，反导出包里这层可能不刷；
  3) setting.Apply()（比如切全屏）抛异常会在 onValueChanged 里中断，
     值改了、勾不出现，看着就是"按不动"。

做法（只改我们这层，不动游戏逻辑）：
  A. 整行可点：行根加透明 Image + Button，点一下翻转 Toggle；Label 关掉 raycast，
     勾选框本体仍然自己响应（子物体优先命中，不会双触发）。
  B. 每次值变化后自己同步 Checkmark 的显隐，不依赖 Toggle 内部。
  C. setting.Apply() 包 try/catch，异常记到诊断面板的 ui 行。
标记 [CI-Ui]，幂等。
"""
import io
import os
import sys

MARK = "[CI-Ui]"

OLD = """				else if (setting is SettingBool)
				{
					g = Utils.Create("Special/GameSettingBool", content);
					g.transform.GetChild(1).GetComponent<Toggle>().SetIsOnWithoutNotify((bool)setting.GetValue());
					g.transform.GetChild(1).GetComponent<Toggle>().onValueChanged.AddListener((bool x) =>
					{
						setting.SetValue(x);
						setting.Apply();
					});
				}"""

NEW = """				else if (setting is SettingBool)
				{
					g = Utils.Create("Special/GameSettingBool", content);
					Toggle ciBool = g.transform.GetChild(1).GetComponent<Toggle>();
					ciBool.SetIsOnWithoutNotify((bool)setting.GetValue());
					CiSyncBool(ciBool, (bool)setting.GetValue()); // %s
					ciBool.onValueChanged.AddListener((bool x) =>
					{
						setting.SetValue(x);
						try
						{
							setting.Apply();
						}
						catch (System.Exception ciEx)
						{
							global::CiDiag.NoteUi("bool:" + setting.name + " apply " + ciEx.GetType().Name);
						}
						CiSyncBool(ciBool, x);
					});
					CiWireBoolRow(g, ciBool);
				}""" % MARK

HELPER_ANCHOR = """	private IEnumerator WaitForKeyPress(SettingKeybind keybind, TextMeshProUGUI txt)"""

HELPER = """	// %s 勾选框：命中区放大到整行 + 自己同步勾的显隐 + Apply 异常不打断
	private static void CiSyncBool(Toggle t, bool on)
	{
		if (t == null || t.graphic == null)
		{
			return;
		}
		t.graphic.enabled = true;
		CanvasRenderer cr = t.graphic.canvasRenderer;
		if (cr != null)
		{
			cr.SetAlpha(on ? 1f : 0f);
		}
	}

	private static void CiWireBoolRow(GameObject row, Toggle t)
	{
		if (row == null || t == null)
		{
			return;
		}
		TextMeshProUGUI lab = row.transform.GetChild(0).GetComponent<TextMeshProUGUI>();
		if (lab != null)
		{
			lab.raycastTarget = false;
		}
		Image img = row.GetComponent<Image>();
		if (img == null)
		{
			img = row.AddComponent<Image>();
			img.color = new Color(0f, 0f, 0f, 0f);
		}
		img.raycastTarget = true;
		Button btn = row.GetComponent<Button>();
		if (btn == null)
		{
			btn = row.AddComponent<Button>();
			btn.transition = Selectable.Transition.None;
			btn.onClick.AddListener(delegate
			{
				t.isOn = !t.isOn;
			});
		}
	}

""" % MARK


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"
    p = os.path.join(root, "Assets", "Scripts", "Assembly-CSharp", "SettingsMenu.cs")
    if not os.path.exists(p):
        print("[fix_ui_bool] MISS " + p)
        return 1
    s = io.open(p, "r", encoding="utf-8-sig", errors="surrogateescape").read()
    orig = s
    n = 0
    if MARK + " 勾选框" not in s:
        k = s.find(HELPER_ANCHOR)
        if k >= 0:
            s = s[:k] + HELPER + s[k:]
            n += 1
        else:
            print("[fix_ui_bool] ANCHOR-MISS WaitForKeyPress")
    if "CiWireBoolRow(g, ciBool)" not in s:
        if OLD in s:
            s = s.replace(OLD, NEW, 1)
            n += 1
        else:
            print("[fix_ui_bool] ANCHOR-MISS SettingBool branch")
    if s != orig:
        io.open(p, "w", encoding="utf-8", newline="\n", errors="surrogateescape").write(s)
    print("[fix_ui_bool] patches=%d" % n)
    if n == 0:
        print("[fix_ui_bool] WARN nothing patched (already patched or anchors changed)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
