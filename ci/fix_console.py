#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_console.py —— 指令栏（Console.prefab）日志区可见性补丁。

背景：
  实机反馈"指令栏不显示日志和那些"。控制台是 Resources/special/Console.prefab，
  日志区结构是 LogView(ScrollRect) > Viewport(RectMask2D) > Content > Log(TMP)。
  logText.text 只在 UpdateLogScreen() 里整体重写一次 string.Join(logs)。

这里只加两处不改变命令逻辑的补丁：
  1) 开屏横幅：控制台 Start 完往日志里写一行 "console ready + 平台 + 分辨率 + echo/errlog 状态"。
     作用有两个 —— 让人知道控制台确实起来了（原来没跑过命令时日志区永远是空的），
     同时这行能不能显示本身就是"日志区到底画不画得出字"的判据。
  2) 自动钉到最新一行：Content 在预制体里存着 3377 的旧 anchoredPosition，
     日志变短/变长后 ScrollRect 不会自己回到可读位置，这里在每次重写日志后
     把 verticalNormalizedPosition 拉到底（0 = 最新一行）。
两处都带 [CI-Console] 标记，可重复执行。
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
BANNER_INSERT = """
		// %s 开屏横幅：没有它，没跑过命令的日志区永远是空的，分不清"没日志"还是"画不出来"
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
		// %s 预制体里 Content 存着 3377 的旧位置，重写日志后要自己钉回最新一行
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
	}
""" % MARK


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
            k += len(BANNER_ANCHOR) - 2  # 停在 "}" 前，把插入内容放进方法体
            # 保持方法结构：把 banner 插在 SceneManager 那几行之后、闭合括号之前
            body_end = s.find(BANNER_ANCHOR) + BANNER_ANCHOR.rfind("}")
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
