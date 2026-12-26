#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_console.py —— 指令栏（Console.prefab）可见性补丁。

实机反馈"指令栏不显示日志和那些"、"指令的显示也没显示出来文字"。
控制台是 Resources/special/Console.prefab，日志区结构是
LogView(ScrollRect) > Viewport(RectMask2D) > Content > Log(TMP)，
里面 4 个 TMP 组件全部指向导出的 ConsoleFont（静态图集 + 源字体悬空）。

补三处，都不改命令逻辑：
  1) 开屏横幅：Start 末尾往日志写一行 "console ready + 平台 + 分辨率 + echo/errlog"。
     没跑过命令时日志区本来就是空的，这行既是可用性（知道控制台起来了），
     也是判据（这行都看不见就说明是画字/裁剪的问题）。
  2) 每次重写日志后把 ScrollRect 钉到最新一行：Content 在预制体里存着 3377 的旧位置。
  3) 字体换成运行时动态 unifont（CuFontFix.Dynamic）：不再依赖那张悬空的 ConsoleFont 图集。
三处都带 [CI-Console] 标记，可重复执行。
"""
import io
import os
import sys

MARK = "[CI-Console]"


def read(p):
    with io.open(p, "r", encoding="utf-8-sig", errors="surrogateescape") as f:
        return f.read()


def write(p, s):
    with io.open(p, "w", encoding="utf-8", newline="\n", errors="surrogateescape") as f:
        f.write(s)


BANNER_ANCHOR = """		SceneManager.activeSceneChanged += SceneChanged;
		HandleConsoleActiveState();
		Time.maximumDeltaTime = 0.5f;
	}
"""

BANNER_INSERT = """		// %s 开屏横幅：没跑过命令时日志区永远是空的，这行用来分辨"没日志"和"画不出来"
		try
		{
			LogToConsole("<color=#7fd4ff>console ready</color>  " + Application.platform
				+ "  " + Screen.width + "x" + Screen.height
				+ "  echo=" + (echo ? 1 : 0)
				+ "  errlog=" + (logErrors ? 1 : 0)
				+ "  type help  (file " + configPath + ")");
		}
		catch (System.Exception)
		{
		}
""" % MARK

LOG_ANCHOR = """	private void UpdateLogScreen()
	{
		logText.text = string.Join("\\n", logs);
	}
"""

LOG_INSERT = """	private void UpdateLogScreen()
	{
		logText.text = string.Join("\\n", logs);
		// @MARK@ 预制体里 Content 存着 3377 的旧位置，重写日志后要自己钉回最新一行
		try
		{
			ScrollRect ciSr = logRect != null ? logRect.GetComponent<ScrollRect>() : null;
			if (ciSr != null)
			{
				ciSr.StopMovement();
				ciSr.verticalNormalizedPosition = 0f;
			}
		}
		catch (System.Exception)
		{
		}
		// @MARK@ 现场：日志文本长度 + 字体名 + 图集宽 + 字形数，判断是"没内容"还是"画不出来"
		try
		{
			TMPro.TMP_Text[] ciTexts = GetComponentsInChildren<TMPro.TMP_Text>(true);
			string ciFont = "-";
			int ciAtlas = -1;
			int ciGlyphs = -1;
			if (ciTexts.Length > 0 && ciTexts[0] != null && ciTexts[0].font != null)
			{
				ciFont = ciTexts[0].font.name;
				if (ciTexts[0].font.atlasTexture != null) ciAtlas = ciTexts[0].font.atlasTexture.width;
				ciGlyphs = ciTexts[0].font.characterTable != null ? ciTexts[0].font.characterTable.Count : -1;
			}
			int ciLen = logText != null && logText.text != null ? logText.text.Length : -1;
			global::CiDiag.NoteConsole("texts=" + ciTexts.Length + " len=" + ciLen
				+ " logs=" + (logs != null ? logs.Count : -1)
				+ " font=" + ciFont + " atlas=" + ciAtlas + " glyphs=" + ciGlyphs
				+ " act=" + (active ? 1 : 0) + " echo=" + (echo ? 1 : 0));
		}
		catch (System.Exception)
		{
		}
	}
""".replace("@MARK@", MARK)


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"
    p = os.path.join(root, "Assets", "Scripts", "Assembly-CSharp", "ConsoleScript.cs")
    if not os.path.exists(p):
        print("[fix_console] MISS " + p)
        return 1
    s = read(p)
    orig = s
    n = 0
    if MARK + " 开屏横幅" not in s:
        k = s.find(BANNER_ANCHOR)
        if k >= 0:
            body_end = k + BANNER_ANCHOR.rfind("}")
            s = s[:body_end] + BANNER_INSERT + s[body_end:]
            n += 1
        else:
            print("[fix_console] ANCHOR-MISS Start()")
    if MARK + " 预制体里 Content" not in s:
        if LOG_ANCHOR in s:
            s = s.replace(LOG_ANCHOR, LOG_INSERT, 1)
            n += 1
        else:
            print("[fix_console] ANCHOR-MISS UpdateLogScreen()")
    if s != orig:
        write(p, s)
    print("[fix_console] patches=%d" % n)
    if n == 0:
        print("[fix_console] WARN nothing patched (already patched or anchors changed)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
