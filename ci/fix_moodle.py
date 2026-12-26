#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_moodle.py —— 左下角状态图标（moodle）链路容错。

背景：
  玩家实机反馈"正面 buff / 负面 buff 都不在左下角出现"。
  Moodles 是运行时用 new GameObject(..., typeof(Image)) 逐个拼出来的 uGUI 元素：
    MoodleManager.Awake()  → Resources.LoadAll<Sprite>("Moodles") 建 icons 字典
    MoodleManager.Update() → 每 0.5s ClearMoodles() 全清 + AddAllMoodles() 重建
    AddMoodle()            → backgroundIcons[intensity] + icons[icon] 两张图
  这条链上任何一处抛异常，AddAllMoodles 会在半路中断：已经清掉的不再回来，
  后面的条目一个都不生成 —— 表现就是"什么 buff 都不显示"，而且不细看发现不了。

  这里只做兼容层加固，不改游戏逻辑：
    1) icons 字典为空时用小写路径再 Load 一次（反导出后 Resources 目录名是 moodles），
       并把两条字典的真实数量报给诊断条；
    2) intensity 越界钳到 backgroundIcons 范围内（多处是算出来的，越界必抛）；
    3) icons[icon] 换成 TryGetValue，缺图只隐藏内层图标，不让整批 moodle 挂掉；
    4) body / WorldGeneration.world 未就绪时安全跳过并记录，而不是每帧 NRE；
    5) PlayerCamera.GetUnconsciousBlack() 与 Moodle.Update() 的判空，
       避免 moodle 的 alpha 计算被 NRE 打断（alpha 算不出来就永远是 0）。
  所有插入点带 [CI-Moodle] 标记，可重复执行。
"""
import io
import os
import re
import sys

MARK = "[CI-Moodle]"
NAMES = '\t\tstring[] ciMoodleNames = new string[] {\n"amputation",\n"arrythmia",\n"asleep",\n"autopump",\n"badsleep",\n"barotrauma",\n"bentprosthesis",\n"bleeding",\n"bradycardia",\n"braindamage",\n"brokenbone",\n"brokenneck",\n"brokenribs",\n"cantbreathe",\n"cardiacarrest",\n"cargo",\n"caveticks",\n"clawdamage",\n"cold",\n"concussion",\n"confused",\n"death",\n"depression",\n"dirty",\n"dislocatedjaw",\n"dislocatedspine",\n"dislocation",\n"drugoverdose",\n"encumbered",\n"energized",\n"exertion",\n"fightorflight",\n"focused",\n"gloomy",\n"happy",\n"hearingloss",\n"heavybleeding",\n"hemothorax",\n"highimmunity",\n"hollow",\n"horrified",\n"hot",\n"hunger",\n"hypertension",\n"hypotension",\n"hypoventilation",\n"impairedspeech",\n"impendingdoom",\n"infected",\n"internalBleed",\n"irradiated",\n"keratinbooster",\n"lastleg",\n"loosescrews",\n"lowimmunity",\n"maxbleeding",\n"miserable",\n"overdose",\n"overhydrated",\n"overweight",\n"oxygen",\n"pain",\n"palpitations",\n"prosthetic",\n"pulmonaryembolism",\n"rippedeye",\n"rippedjaw",\n"rnrs",\n"sad",\n"sepsis",\n"severematerialloss",\n"shock",\n"sick",\n"smallbleeding",\n"stimulants",\n"stroke",\n"tachycardia",\n"thirst",\n"thoraxdestroyed",\n"tired",\n"trauma",\n"unconscious",\n"underweight",\n"venom",\n"wet",\n"withdrawal"\n\t\t};'



def read(p):
    with io.open(p, "r", encoding="utf-8-sig", errors="surrogateescape") as f:
        return f.read()


def write(p, s):
    with io.open(p, "w", encoding="utf-8", newline="\n", errors="surrogateescape") as f:
        f.write(s)


def patch(path, pairs, report):
    if not os.path.exists(path):
        report.append("MISS " + os.path.basename(path))
        return 0
    s = read(path)
    orig = s
    n = 0
    for anchor, insert, where in pairs:
        if MARK in s and insert.strip()[:40] in s:
            continue
        idx = s.find(anchor)
        if idx < 0:
            report.append("ANCHOR-MISS %s :: %s" % (os.path.basename(path), anchor.splitlines()[0][:50]))
            continue
        if where == "after":
            pos = idx + len(anchor)
            s = s[:pos] + insert + s[pos:]
        else:
            s = s[:idx] + insert + s[idx:]
        n += 1
    if s != orig:
        write(path, s)
    return n


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"
    scripts = os.path.join(root, "Assets", "Scripts", "Assembly-CSharp")
    rep = []
    total = 0

    # ---- MoodleManager.cs ----
    mm = os.path.join(scripts, "MoodleManager.cs")
    awake_anchor = """		foreach (Sprite sprite in array)
		{
			icons.Add(sprite.name, sprite);
		}
"""
    awake_insert = """
		// %s 资源索引兜底：反导出后目录名是小写 moodles，真机索引可能对不上
		if (icons.Count < 2)
		{
			Sprite[] array2 = Resources.LoadAll<Sprite>("moodles");
			for (int i = 0; i < array2.Length; i++)
			{
				if (array2[i] != null && !icons.ContainsKey(array2[i].name))
				{
					icons[array2[i].name] = array2[i];
				}
			}
		}
		// 实机读到 icons=1：LoadAll 在这套包里只返回了一个图标，整本状态图都是空的。
		// 不再依赖 LoadAll 的行为，按名字逐个从 Resources 取（86 个名字来自工程里的 moodles/*.asset）。
		if (icons.Count < 2)
		{
NAMES
			for (int i = 0; i < ciMoodleNames.Length; i++)
			{
				Sprite ciSp = Resources.Load<Sprite>("moodles/" + ciMoodleNames[i]);
				if (ciSp != null && !icons.ContainsKey(ciSp.name))
				{
					icons[ciSp.name] = ciSp;
				}
			}
		}
		if (backgroundIcons == null)
		{
			backgroundIcons = new Sprite[0];
		}
		CiDiag.NoteMoodleIcons(icons.Count, backgroundIcons.Length);
""" % MARK
    awake_insert = awake_insert.replace("NAMES", NAMES)

    add_top_anchor = """	public void AddMoodle(int intensity, string icon, string name, string desc, bool critical = false, bool chippedOnly = false)
	{
"""
    add_top_insert = """		// %s 强度/图标容错：越界或空图都不许把整批 moodle 打断
		if (backgroundIcons == null || backgroundIcons.Length == 0)
		{
			CiDiag.NoteMoodle("no-backgroundIcons");
			return;
		}
		if (icons == null)
		{
			icons = new Dictionary<string, Sprite>();
		}
		if (intensity < 0)
		{
			intensity = 0;
		}
		if (intensity > backgroundIcons.Length - 1)
		{
			intensity = backgroundIcons.Length - 1;
		}
""" % MARK

    inner_old = "\t\t\tgameObject2.GetComponent<Image>().sprite = icons[icon];"
    inner_new = """			// %s 缺图标只隐藏内层，不让字典抛 KeyNotFound
			Sprite ciMoodleIcon = null;
			icons.TryGetValue(icon, out ciMoodleIcon);
			gameObject2.GetComponent<Image>().sprite = ciMoodleIcon;
			if (ciMoodleIcon == null)
			{
				gameObject2.GetComponent<Image>().enabled = false;
				CiDiag.NoteMoodle("icon-missing:" + icon);
			}""" % MARK

    allmoodle_anchor = """	private void AddAllMoodles()
	{
"""
    allmoodle_insert = """		// %s body / world 未就绪时安全跳过
		if (body == null && PlayerCamera.main != null)
		{
			body = PlayerCamera.main.body;
		}
		if (body == null || WorldGeneration.world == null)
		{
			CiDiag.NoteMoodle("body-or-world-null");
			return;
		}
		// 进门的现场：alive / cutscene / 图标字典数量，配合面板 kids= 判断"为什么一个都没加"
		CiDiag.NoteMoodleEnter("alive=" + (body.alive ? 1 : 0)
			+ " cut=" + ((WorldGeneration.world != null && WorldGeneration.world.cutsceneActive) ? 1 : 0)
			+ " icons=" + icons.Count + " bg=" + backgroundIcons.Length);
""" % MARK

    upd_anchor = """	public void UpdateMoodles()
	{
"""
    upd_insert = """		// %s 入口判空
		if (body == null && PlayerCamera.main != null)
		{
			body = PlayerCamera.main.body;
		}
		if (body == null)
		{
			CiDiag.NoteMoodle("update-body-null");
			return;
		}
""" % MARK

    upd_tick_anchor = """	private void Update()
	{
"""
    upd_tick_insert = """		CiDiag.NoteMoodleTick(); // %s 每帧计数，配合面板 tick= 判断 Update 到底有没有跑
""" % MARK

    s = read(mm) if os.path.exists(mm) else ""
    if s:
        # Awake 里的 icons.Add 遇重名会抛 ArgumentException，整段 Awake 中断 → 图标表残缺。
        # 换成索引器：行为一致但不抛。
        s2 = s
        for a, i, w in ((awake_anchor, awake_insert, "after"),
                        (add_top_anchor, add_top_insert, "after"),
                        (allmoodle_anchor, allmoodle_insert, "after"),
                        (upd_anchor, upd_insert, "after"),
                        (upd_tick_anchor, upd_tick_insert, "after")):
            if i.strip()[:40] in s2:
                continue
            k = s2.find(a)
            if k < 0:
                rep.append("ANCHOR-MISS MoodleManager :: " + a.strip().splitlines()[0][:60])
                continue
            if w == "after":
                p = k + len(a)
                s2 = s2[:p] + i + s2[p:]
            else:
                s2 = s2[:k] + i + s2[k:]
            total += 1
        if inner_old in s2 or "ciMoodleIcon" not in s2:
            if inner_old in s2:
                s2 = s2.replace(inner_old, inner_new, 1)
                total += 1
            elif "ciMoodleIcon" not in s2:
                rep.append("ANCHOR-MISS MoodleManager :: icons[icon]")
        # 放在插入之后再改 icons.Add：先改会让上面 awake_anchor 匹配不到
        if "icons[sprite.name] = sprite" not in s2:
            if "			icons.Add(sprite.name, sprite);" in s2:
                s2 = s2.replace("			icons.Add(sprite.name, sprite);",
                                "			icons[sprite.name] = sprite; // %s 重名不抛异常" % MARK, 1)
                total += 1
        if s2 != s:
            write(mm, s2)
        rep.append("MoodleManager patched")

    # ---- PlayerCamera.cs：GetUnconsciousBlack 判空 ----
    pc = os.path.join(scripts, "PlayerCamera.cs")
    if os.path.exists(pc):
        s = read(pc)
        anchor = """	public static float GetUnconsciousBlack()
	{
"""
        insert = """		// %s world 未就绪时给默认阈值，避免 moodle 的 alpha 计算被打断
		if (WorldGeneration.world == null)
		{
			return 0.965f;
		}
""" % MARK
        if "WorldGeneration.world == null" in s and "0.965f" in s and MARK in s:
            rep.append("PlayerCamera already patched")
        elif s.find(anchor) >= 0:
            k = s.find(anchor) + len(anchor)
            s = s[:k] + insert + s[k:]
            write(pc, s)
            total += 1
            rep.append("PlayerCamera patched")
        else:
            rep.append("ANCHOR-MISS PlayerCamera.GetUnconsciousBlack")

    # ---- Moodle.cs：Start / Update 判空 ----
    mo = os.path.join(scripts, "Moodle.cs")
    if os.path.exists(mo):
        s = read(mo)
        st_anchor = """	private void Start()
	{
"""
        st_insert = """		// %s 相机/身体未就绪时不要算 alpha，否则 color 停在默认值上再也刷不回来
		if (PlayerCamera.main == null || PlayerCamera.main.body == null)
		{
			return;
		}
""" % MARK
        up_anchor = """	private void Update()
	{
"""
        up_insert = """		// %s 同上：alpha 每帧都要重算，任何一处 NRE 都会让图标定格在全透明
		if (PlayerCamera.main == null || WorldGeneration.world == null)
		{
			return;
		}
		if (img == null || img2 == null)
		{
			img = GetComponent<Image>();
			img2 = base.transform.childCount > 0 ? base.transform.GetChild(0).GetComponent<Image>() : null;
			if (img == null || img2 == null)
			{
				return;
			}
		}
""" % MARK
        s2 = s
        for a, i in ((st_anchor, st_insert), (up_anchor, up_insert)):
            if i.strip()[:40] in s2:
                continue
            k = s2.find(a)
            if k < 0:
                rep.append("ANCHOR-MISS Moodle :: " + a.strip().splitlines()[0][:40])
                continue
            p = k + len(a)
            s2 = s2[:p] + i + s2[p:]
            total += 1
        if s2 != s:
            write(mo, s2)
            rep.append("Moodle patched")

    for line in rep:
        print(line)
    print("fix_moodle patches=" + str(total))
    if total == 0:
        print("WARN no patch applied (already patched or anchors changed)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
