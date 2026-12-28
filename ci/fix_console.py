#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_console.py —— 指令栏（Console.prefab）可见性补丁。

实机反馈先后三条：
  a) "指令栏不显示日志"
  b) "指令的显示也没显示出来文字"
  c) "滑动时它一下又出现一下又被那个给覆盖了"  <- 文字画得出来，是几何不对

(c) 把问题钉死了：Console.prefab 里日志区是
LogView(ScrollRect) > Viewport(RectMask2D) > Content > Log(TMP)，实测字段：
  Content  sizeDelta.y = 3377.3   anchoredPos.y = 3377.3   pivot (0,1)
  Log      anchorMin.y = anchorMax.y = 0（贴 Content 底边）  sizeDelta (-3.43, 268)
即：Content 比视口高 3377 且被整体抬到视口上方，Log 又只贴在它底边、高 268。
静止时整块文本落在遮罩带之外，只有拖动把 Content 扫下来时才露出一截 —— 就是
"一滑就闪一下、再滑又被盖住"。跟字体、跟日志内容都没关系。

补三处，都不改命令逻辑：
  1) 开屏横幅：Start 末尾往日志写一行 "console ready + 平台 + 分辨率 + echo/errlog"。
  2) 每次重写日志后按文本实际高度重排整条链（Log 顶对齐、Content = 文本高），
     再钉到最新一行；不是开关式改动，重复执行安全。
  3) 现场探针：texts/len/logs/font/atlas/glyphs/act/echo，分辨"没内容"和"画不出来"。
三处都带 [CI-Console] 标记。
"""
import io
import os
import re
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
		// @MARK@ 日志区几何：预制体 Content 高 3377 且被抬到视口上方，Log 贴底只高 268，
		// 静止时文本全在遮罩带外面（滑动才闪一截）。按文本实际高度从顶部重排整条链。
		try
		{
			if (logText != null && logText.rectTransform != null)
			{
				logText.ForceMeshUpdate();
				RectTransform ciLogRt = logText.rectTransform;
				RectTransform ciContent = ciLogRt.parent as RectTransform;
				RectTransform ciViewport = ((ciContent != null) ? ciContent.parent : null) as RectTransform;
				// 不用 preferredHeight：TMP 在这一帧里可能还没重建完，取到 0 就会把文本高排成 16，
				// 结果还是看不见。直接按字号 × 行数估，确定性足够。
				int ciLines = (logs != null && logs.Count > 0) ? logs.Count : 1;
				float ciLineH = logText.fontSize * 1.25f;
				float ciTextH = Mathf.Max(ciLineH * ciLines + 6f, 16f);
				float ciViewH = (ciViewport != null) ? ciViewport.rect.height : 0f;
				ciLogRt.anchorMin = new Vector2(0f, 1f);
				ciLogRt.anchorMax = new Vector2(1f, 1f);
				ciLogRt.pivot = new Vector2(0.5f, 1f);
				ciLogRt.sizeDelta = new Vector2(0f, ciTextH);
				ciLogRt.anchoredPosition = Vector2.zero;
				if (ciContent != null)
				{
					ciContent.anchorMin = new Vector2(0f, 1f);
					ciContent.anchorMax = new Vector2(1f, 1f);
					ciContent.pivot = new Vector2(0.5f, 1f);
					ciContent.sizeDelta = new Vector2(0f, Mathf.Max(ciTextH, ciViewH));
					ciContent.anchoredPosition = Vector2.zero;
				}
			}
			ScrollRect ciSr = logRect != null ? logRect.GetComponent<ScrollRect>() : null;
			if (ciSr != null)
			{
				ciSr.StopMovement();
				Canvas.ForceUpdateCanvases();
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
			RectTransform ciLrt = (logText != null) ? logText.rectTransform : null;
			RectTransform ciCrt = (ciLrt != null) ? ciLrt.parent as RectTransform : null;
			string ciGeo = (ciLrt != null)
				? (" log=f" + ciLrt.rect.width.ToString("0") + "x" + ciLrt.rect.height.ToString("0")
					+ " con=" + ((ciCrt != null) ? (ciCrt.rect.width.ToString("0") + "x" + ciCrt.rect.height.ToString("0")) : "-")
					+ " pos=" + ciLrt.anchoredPosition.ToString("0"))
				: " log=-";
			global::CiDiag.NoteConsole("texts=" + ciTexts.Length + " len=" + ciLen
				+ " logs=" + (logs != null ? logs.Count : -1)
				+ " font=" + ciFont + " atlas=" + ciAtlas + " glyphs=" + ciGlyphs
				+ " act=" + (active ? 1 : 0) + " echo=" + (echo ? 1 : 0) + ciGeo);
		}
		catch (System.Exception)
		{
		}
	}
""".replace("@MARK@", MARK)

OLD_BLOCK = re.compile(
    r"\tprivate void UpdateLogScreen\(\)\n\t\{.*?\n\t\}\n(?=\n|\tprivate|\tpublic|\tinternal|\Z)", re.S)


# --- 控制台指令 `cu`：用户要求把四指/五指手势去掉，改由指令栏召唤 ---
CMD_MARK = "[CI-Cmd]"
CMD_ANCHOR = """\t\tstatic void SpawnBodyItem(string cat)
\t\t{
"""

CMD_INSERT = """\t\t// %s 召唤指令：多指手势全部弃用，诊断/模组面板一律走指令栏
\t\t//   cu          打印诊断（和以前弹窗里的那几行同一份内容）
\t\t//   cu mods     开关模组面板（cu mods on / cu mods off 也可）
\t\t//   cu dump     立刻写一份 cu-probe.log 并回显路径
\t\tCommands.Add(new Command("cu", "CI diagnostics: cu | cu mods [on/off] | cu panel [on/off] | cu dump | cu sh | cu rad [0..1/off] | cu liq on/off | cu rain on/off | cu cargo 0/1/2/3 | 5 环顶到钻机(默认) | 6 环留蓝心原点(原版对照) | 7 只跟看得见的那只 | cu ring off/on | cu ring dx dy | cu light off/on", (string[] args) =>
\t\t{
\t\t\tstring ciSub = args.Length >= 2 ? args[1].ToLower() : "diag";
\t\t\tstring ciVal = args.Length >= 3 ? args[2].ToLower() : "";
\t\t\tbool ciWant = !(ciVal == "off" || ciVal == "false" || ciVal == "0");
\t\t\tif (ciSub == "panel")
\t\t\t{
\t\t\t\tif (args.Length >= 3) global::CiDiag.SetPanel(ciWant); else global::CiDiag.TogglePanel();
\t\t\t\tLogToConsole("diag panel " + (global::CiDiag.PanelOn ? "on" : "off"));
\t\t\t\treturn;
\t\t\t}
\t\t\tif (ciSub == "sh")
\t\t\t{
\t\t\t\tLogToConsole(global::CiDiag.ShaderLine());
\t\t\t\treturn;
\t\t\t}
\t\t\tif (ciSub == "rad")
\t\t\t{
\t\t\t\t// cu rad 0.8 / cu rad off —— 直接把 _RadAmount 顶住，验证辐射白点这条链通不通
\t\t\t\tfloat ciR = -1f;
\t\t\t\tif (args.Length >= 3 && float.TryParse(args[2], out float ciParsed)) ciR = Mathf.Clamp01(ciParsed);
\t\t\t\telse if (ciVal == "off" || ciVal == "0") ciR = -1f;
\t\t\t\telse ciR = (global::CiDiag.RadForce < 0f) ? 0.8f : -1f;
\t\t\t\tglobal::CiDiag.RadForce = ciR;
\t\t\t\tLogToConsole("rad force " + (ciR < 0f ? "off" : ciR.ToString("0.00")));
\t\t\t\treturn;
\t\t\t}
\t\t\tif (ciSub == "cargo")\n\t\t\t{\n\t\t\t\t// cu cargo 0|1|2|3|5 —— 货物本体不显示的现场 A/B：1=本体排序顶到最前，2=关掉 WallHole 背景板，3=本体材质换 Sprites/Default，5=环心顶到钻机可见中心，0=复原\n\t\t\t\tint ciM = 0;\n\t\t\t\tif (args.Length >= 3) int.TryParse(args[2], out ciM);\n\t\t\t\tLogToConsole("cargo " + global::CiDiag.SetCargoMode(ciM));\n\t\t\t\treturn;\n\t\t\t}\n\t\t\tif (ciSub == "ring")\n\t\t\t{\n\t\t\t\t// cu ring dx dy —— 环心现场微调（推 Square 的 localPosition）\n\t\t\t\t// cu ring off/on  —— 单独关掉 Square 这一支，验证"屏幕上的环到底是不是它画的"\n\t\t\t\tif (ciVal == "off" || ciVal == "on")\n\t\t\t\t{\n\t\t\t\t\tglobal::CiDiag.RingDraw = (ciVal == "on");\n\t\t\t\t\tLogToConsole("ring draw " + (global::CiDiag.RingDraw ? "on" : "off"));\n\t\t\t\t\treturn;\n\t\t\t\t}\n\t\t\t\tfloat ciX = 0f, ciY = 0f;\n\t\t\t\tif (args.Length >= 4)\n\t\t\t\t{\n\t\t\t\t\tfloat.TryParse(args[2], out ciX);\n\t\t\t\t\tfloat.TryParse(args[3], out ciY);\n\t\t\t\t}\n\t\t\t\tLogToConsole("ring " + global::CiDiag.NudgeRing(ciX, ciY));\n\t\t\t\treturn;\n\t\t\t}\n\t\t\tif (ciSub == "col")
\t\t\t{
\t\t\t\t// cu col —— 打印当前角色碰撞体与视觉主体的实际对齐（身高/盒子/脚底/格数）
\t\t\t\tLogToConsole(global::CiDiag.PlyColLine());
\t\t\t\treturn;
\t\t\t}
\t\t\tif (ciSub == "light")\n\t\t\t{\n\t\t\t\tglobal::CiDiag.LightOff = !ciWant;\n\t\t\t\tLogToConsole("cargo light " + (global::CiDiag.LightOff ? "off" : "on"));\n\t\t\t\treturn;\n\t\t\t}\n\t\t\tif (ciSub == "liq")
\t\t\t{
\t\t\t\tint ciN = global::CiDiag.SetLiquidVisible(ciWant);
\t\t\t\tLogToConsole("liquid particles " + (ciWant ? "on" : "off") + " n=" + ciN);
\t\t\t\treturn;
\t\t\t}
\t\t\tif (ciSub == "rain" || ciSub == "weather")
\t\t\t{
\t\t\t\tint ciN = global::CiDiag.SetWeatherVisible(ciWant);
\t\t\t\tLogToConsole("weather particles " + (ciWant ? "on" : "off") + " n=" + ciN);
\t\t\t\treturn;
\t\t\t}
\t\t\tif (ciSub == "mods")
\t\t\t{
\t\t\t\tif (args.Length >= 3)
\t\t\t\t{
\t\t\t\t\tglobal::CuModsPanel.SetShow(args[2].ToLower() != "off" && args[2].ToLower() != "false" && args[2] != "0");
\t\t\t\t}
\t\t\t\telse
\t\t\t\t{
\t\t\t\t\tglobal::CuModsPanel.ToggleShow();
\t\t\t\t}
\t\t\t\tLogToConsole("mods panel " + (global::CuModsPanel.IsShown ? "on" : "off"));
\t\t\t\treturn;
\t\t\t}
\t\t\tif (ciSub == "dump")
\t\t\t{
\t\t\t\tLogToConsole("dumped -> " + global::CiDiag.DumpNow("cmd"));
\t\t\t\treturn;
\t\t\t}
\t\t\tLogToConsole(string.Join("\\n", global::CiDiag.Lines()));
\t\t}, null, ("sub", "diag (default) / mods / panel / dump / sh / liq / rain")));
""" % CMD_MARK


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
    # 若上一版（只钉位置）的补丁已在，整段退回原版 UpdateLogScreen，再落新版
    if MARK + " 预制体里 Content" in s:
        m = OLD_BLOCK.search(s)
        if m and MARK in m.group(0):
            s = s[:m.start()] + LOG_ANCHOR + s[m.end():]
            print("[fix_console] rolled back previous UpdateLogScreen patch")
    if MARK + " 日志区几何" not in s:
        if LOG_ANCHOR in s:
            s = s.replace(LOG_ANCHOR, LOG_INSERT, 1)
            n += 1
        else:
            print("[fix_console] ANCHOR-MISS UpdateLogScreen()")
    TOG_ANCHOR = "\tpublic void ToggleActiveState()\n\t{\n\t\tactive = !active;"
    TOG_INSERT = ("\tpublic void ToggleActiveState()\n\t{\n"
                  "\t\t// " + MARK + " 谁在关指令栏：每次切换都记一笔，面板 console 行会带 tog=N last=open/close@秒\n"
                  "\t\ttry { global::CiDiag.NoteConsoleToggle(active ? 0 : 1, Time.unscaledTime); } catch { }\n"
                  "\t\tactive = !active;")
    if MARK + " 谁在关指令栏" not in s:
        if TOG_ANCHOR in s:
            s = s.replace(TOG_ANCHOR, TOG_INSERT, 1)
            n += 1
        else:
            print("[fix_console] ANCHOR-MISS ToggleActiveState()")

    # [CI-Rad] PlayerCamera 每帧写 _RadAmount，这里给一个可被 cu rad 顶住的口子
    cam_p = os.path.join(root, "Assets", "Scripts", "Assembly-CSharp", "PlayerCamera.cs")
    if os.path.exists(cam_p):
        cs = read(cam_p)
        old_l = 'damagePass.SetFloat("_RadAmount", WorldGeneration.unchipped ? 0f : Mathf.Clamp01(irradiateIntensity));'
        new_l = 'damagePass.SetFloat("_RadAmount", Mathf.Max(WorldGeneration.unchipped ? 0f : Mathf.Clamp01(irradiateIntensity), global::CiDiag.RadForce));  // [CI-Rad]'
        if "[CI-Rad]" in cs:
            print("[fix_console] PlayerCamera already patched")
        elif old_l in cs:
            write(cam_p, cs.replace(old_l, new_l, 1))
            n += 1
            print("[fix_console] PlayerCamera _RadAmount override patched")
        else:
            print("[fix_console] ANCHOR-MISS PlayerCamera _RadAmount")

    if CMD_MARK not in s:
        if CMD_ANCHOR in s:
            s = s.replace(CMD_ANCHOR, CMD_INSERT + CMD_ANCHOR, 1)
            n += 1
        else:
            print("[fix_console] ANCHOR-MISS SpawnBodyItem()")
    if s != orig:
        write(p, s)
    print("[fix_console] patches=%d" % n)
    if n == 0:
        print("[fix_console] WARN nothing patched (already patched or anchors changed)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
