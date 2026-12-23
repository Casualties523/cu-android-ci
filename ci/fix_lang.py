#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_lang.py —— 把 1.0.2 的语言包塞进安卓包，并让 Locale 真的能读到。

上一版为什么失败（r11 实测仍报 "Failed to load selected language file."）：
  文件被复制成 Assets/Resources/Lang/zh-CN.json.txt，
  Unity 的资源名是「去掉最后一个扩展名」→ 实际叫 "Lang/zh-CN.json"；
  代码里却 Resources.Load("Lang/" + currentLangName) = "Lang/zh-CN" → 永远为 null，
  回退块整段被跳过，然后照旧走到 File.Exists（安卓上恒假）分支 → 报错红字。

这一版的做法：
  1. Resources：复制成 Assets/Resources/Lang/<name>.txt（资源名 = <name>），
     同时删掉上一版遗留的 *.json.txt，避免同名资源抢位。
  2. APK assets 兜底：再放一份 Assets/StreamingAssets/Lang/<name>.json，
     用 AndroidJavaObject 直接读 assets（同步、不依赖协程，IL2CPP 可用）。
  3. Locale.cs 回退块重写：Resources 试 4 个路径 → assets 直读 → 都失败才报错，
     并把命中来源写进 CiDiag.LangSource，诊断条上一眼能看见。
两步都幂等；旧块会被整体替换（不会被 "already patched" 挡住）。
"""
import os
import shutil
import sys

BEGIN = "// [CI-Lang-Begin]"
END = "// [CI-Lang-End]"
OLD_MARK = "[CI] lang from Resources"
ANCHOR = 'if (File.Exists(Application.dataPath + "/Lang/" + currentLangName + ".json"))'


def read(p):
    with open(p, "r", encoding="utf-8-sig", errors="replace") as f:
        return f.read()


def write(p, s):
    with open(p, "w", encoding="utf-8", newline="\n") as f:
        f.write(s)


def copy_lang(root, here):
    src = os.path.join(here, "lang")
    res = os.path.join(root, "Assets", "Resources", "Lang")
    sa = os.path.join(root, "Assets", "StreamingAssets", "Lang")
    os.makedirs(res, exist_ok=True)
    os.makedirs(sa, exist_ok=True)

    # 清掉上一版遗留的 <name>.json.txt（资源名会变成 <name>.json，和代码对不上）
    for old in os.listdir(res):
        if old.lower().endswith(".json.txt"):
            os.remove(os.path.join(res, old))
            print("[fix_lang] removed stale resource:", old)

    n = 0
    for name in sorted(os.listdir(src)):
        if not name.lower().endswith(".json"):
            continue
        stem = name[:-5]  # 去掉 .json
        shutil.copyfile(os.path.join(src, name), os.path.join(res, stem + ".txt"))
        shutil.copyfile(os.path.join(src, name), os.path.join(sa, name))
        n += 1
        print("[fix_lang] staged:", stem + ".txt", "-> Resources;", name, "-> StreamingAssets")
    return n


BLOCK = r'''		// [CI-Lang-Begin] 安卓上 Application.dataPath 指向 APK 内部，File.Exists 恒假。
		// 先用 Resources（Lang/<name>），再用 APK 内 assets/Lang/<name>.json 直读兜底。
		{
			string[] ciTry = new string[]
			{
				"Lang/" + currentLangName,
				"Lang/" + currentLangName + ".json",
				"Lang/EN",
				"Lang/EN.json"
			};
			UnityEngine.TextAsset ciLang = null;
			string ciHit = "";
			for (int ci = 0; ci < ciTry.Length; ci++)
			{
				ciLang = UnityEngine.Resources.Load<UnityEngine.TextAsset>(ciTry[ci]);
				if (ciLang != null)
				{
					ciHit = "res:" + ciTry[ci];
					break;
				}
			}
			string ciText = (ciLang != null) ? ciLang.text : null;
			if (ciText == null)
			{
				try
				{
					using (AndroidJavaClass ciU = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
					using (AndroidJavaObject ciAct = ciU.GetStatic<AndroidJavaObject>("currentActivity"))
					using (AndroidJavaObject ciAssets = ciAct.Call<AndroidJavaObject>("getAssets"))
					using (AndroidJavaObject ciStream = ciAssets.Call<AndroidJavaObject>("open", "Lang/" + currentLangName + ".json"))
					using (AndroidJavaObject ciReader = new AndroidJavaObject("java.io.BufferedReader", new AndroidJavaObject("java.io.InputStreamReader", ciStream)))
					{
						System.Text.StringBuilder ciSb = new System.Text.StringBuilder();
						string ciLine;
						while ((ciLine = ciReader.Call<string>("readLine")) != null)
						{
							ciSb.Append(ciLine).Append("\n");
						}
						ciText = ciSb.ToString();
						ciHit = "assets:Lang/" + currentLangName + ".json";
					}
				}
				catch (System.Exception ciEx)
				{
					CiDiag.LangSource = "assets-ex:" + ciEx.Message;
					Debug.LogWarning("[CI] lang assets read failed: " + ciEx.Message);
				}
			}
			if (ciText != null)
			{
				try
				{
					currentLang = JsonConvert.DeserializeObject<Language>(ciText);
					CiDiag.LangSource = ciHit + " name=" + currentLang.name + " ver=" + currentLang.version;
					Debug.Log("[CI] lang ok via " + ciHit);
					if (currentLang.version != Application.version)
					{
						LanguageSelect.LoadLanguageOutdated();
					}
					return;
				}
				catch (System.Exception ciJx)
				{
					currentLang = new Language();
					CiDiag.LangSource = ciHit + " json-broken:" + ciJx.Message;
					Debug.LogError("[CI] language json broken (" + ciHit + "): " + ciJx.Message);
					LanguageSelect.LoadLanguageError();
					return;
				}
			}
			CiDiag.LangSource = "miss:" + currentLangName;
			Debug.LogError("[CI] lang not found: " + currentLangName);
		}
		// [CI-Lang-End]
'''


def strip_old(t):
    """删掉所有历史插入块（r11 的旧块没有 End 标记，所以按「标记行 → anchor」整段切）。"""
    guard = 0
    while guard < 10:
        guard += 1
        if BEGIN in t and END in t:
            i = t.index(BEGIN)
            j = t.index(END) + len(END)
            # 连带行尾换行一起删
            while j < len(t) and t[j] in "\r\n\t ":
                j += 1
            t = t[:i] + t[j:]
            continue
        if OLD_MARK in t and ANCHOR in t:
            i = t.index(OLD_MARK)
            # 标记行可能在注释里，回退到行首
            ls = t.rfind("\n", 0, i) + 1
            j = t.index(ANCHOR)
            t = t[:ls] + t[j:]
            continue
        break
    return t


def patch_locale(root):
    p = os.path.join(root, "Assets", "Scripts", "Assembly-CSharp", "Locale.cs")
    if not os.path.exists(p):
        print("[fix_lang] WARN Locale.cs not found")
        return False
    t = read(p)
    t = strip_old(t)
    if ANCHOR not in t:
        print("[fix_lang] WARN anchor not found, skip")
        return False
    t = t.replace(ANCHOR, BLOCK + "\t\t" + ANCHOR, 1)
    write(p, t)
    print("[fix_lang] Locale.cs patched (Resources 4-path + APK assets fallback)")
    return True


GETALL_NEW = r'''public static List<MiniLang> GetAllLanguages()
	{
		string version = Application.version;
		List<MiniLang> list = new List<MiniLang>();
		// [CI-Lang2] 安卓上 Application.dataPath 在 APK 内，Directory.EnumerateFiles 必然抛异常，
		// 原来这里一炸，设置页的「语言」页就整页空白。改从打包进 Resources 的 TextAsset 读。
		UnityEngine.TextAsset[] ciAll = UnityEngine.Resources.LoadAll<UnityEngine.TextAsset>("Lang");
		if (ciAll != null)
		{
			System.Array.Sort(ciAll, delegate(UnityEngine.TextAsset a, UnityEngine.TextAsset b) { return string.Compare(a.name, b.name); });
			for (int ci = 0; ci < ciAll.Length; ci++)
			{
				UnityEngine.TextAsset ciTa = ciAll[ci];
				if (ciTa == null) continue;
				string ciName = ciTa.name;
				if (ciName.EndsWith(".json")) ciName = ciName.Substring(0, ciName.Length - 5);
				try
				{
					Language language = JsonConvert.DeserializeObject<Language>(ciTa.text);
					list.Add(new MiniLang
					{
						name = language.name + " (" + ciName + ")" + ((language.version == version) ? "" : ("<color=\"red\"> (Outdated! " + language.version + "->" + version + ")")),
						description = language.description,
						reference = ciName
					});
				}
				catch (Exception ex)
				{
					list.Add(new MiniLang
					{
						name = "<color=\"red\">Invalid!",
						description = ex.Message,
						reference = "error"
					});
				}
			}
		}
		if (list.Count == 0)
		{
			list.Add(new MiniLang { name = "EN", description = "", reference = "EN" });
		}
		return list;
	}

	'''


def patch_getall(root, locale_path=None):
    """把 GetAllLanguages 的「遍历 dataPath 目录」换成 Resources.LoadAll。

    安卓上 Directory.EnumerateFiles(Application.dataPath + "/Lang/") 会抛
    DirectoryNotFoundException，异常直接把 SelectTab 打断 → 语言页空白。
    """
    p = locale_path or os.path.join(root, "Assets", "Scripts", "Assembly-CSharp", "Locale.cs")
    if not os.path.exists(p):
        print("[fix_lang] WARN Locale.cs not found for GetAllLanguages")
        return False
    t = read(p)
    if "[CI-Lang2]" in t:
        print("[fix_lang] GetAllLanguages already patched")
        return True
    a = t.find("public static List<MiniLang> GetAllLanguages()")
    b = t.find("public static void LoadLanguage()")
    if a < 0 or b < 0 or b <= a:
        print("[fix_lang] WARN GetAllLanguages anchor missing")
        return False
    t = t[:a] + GETALL_NEW + t[b:]
    write(p, t)
    print("[fix_lang] GetAllLanguages patched -> Resources.LoadAll(\"Lang\")")
    return True


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"
    here = os.path.dirname(os.path.abspath(__file__))
    copy_lang(root, here)
    patch_locale(root)
    patch_getall(root)


if __name__ == "__main__":
    main()
