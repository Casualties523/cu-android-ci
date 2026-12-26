using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// CI 诊断层：把运行时错误直接画到屏幕上，方便只有手机、没有 logcat 的时候截图定位。
// 三指同时点按屏幕可切换显示/隐藏。
public class CiDiag : MonoBehaviour
{
    private class Entry
    {
        public string msg;
        public string stack;
        public LogType type;
    }

    private static CiDiag inst;
    private static readonly List<Entry> entries = new List<Entry>();
    private static int errCount;
    private static int warnCount;
    // 诊断面板的呼出方式：4 指（含 5 指）按住 0.12 秒即弹出，松手后 10 秒自动关闭，
    // 想再看就再按一次 —— 没有"开/关"状态，所以不会卡在开着的状态。
    // 另外进图和几个关键事件（moodle 要加图标、打开指令栏、第一次挖方块）会自动弹一次，
    // 同时把这些行落盘到 persistentDataPath/cu-probe.log，拿不到截图就把文件发回来。
    // 翻页仍是点状态行，单点不受影响。
    private bool show = false;
    private float tapTime = -1f;
    private float showUntil = -1f;
    private float fourHold;
    private static int probeTicks;
    private static float probeNext;

    /// <summary>让诊断面板自动亮一段时间（零操作呼出）。</summary>
    public static void NoteAuto(string why)
    {
        try
        {
            if (inst == null) return;
            inst.showUntil = Time.unscaledTime + 8f;
            inst.show = true;
            CiDiag.RefreshUiSnapshot();
            Dump("auto:" + why);
        }
        catch { }
    }

    /// <summary>语言包实际命中来源（Resources / APK assets / miss），由 Locale 的 CI 回退块写入。</summary>
    public static string LangSource = "?";

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Boot()
    {
        if (inst != null) return;
        // 兜底：强制横屏 + 全屏，避免被反导出工程里的默认朝向带成竖屏。
        Screen.fullScreen = true;
        ForceLandscape();

        GameObject go = new GameObject("CiDiag");
        Object.DontDestroyOnLoad(go);
        inst = go.AddComponent<CiDiag>();
    }

    // 运行时强制横屏。必须先打开 landscape 旋转位，否则 Unity 会以"没有可用旋转位"为由
    // 拒绝 Screen.orientation 切换，窗口停在竖屏缓冲（1080x2340），UI 被放大 2 倍多。
    private static void ForceLandscape()
    {
        try
        {
            Screen.autorotateToPortrait = false;
            Screen.autorotateToPortraitUpsideDown = false;
            Screen.autorotateToLandscapeLeft = true;
            Screen.autorotateToLandscapeRight = true;
            if (Screen.orientation != ScreenOrientation.LandscapeLeft &&
                Screen.orientation != ScreenOrientation.LandscapeRight)
            {
                Screen.orientation = ScreenOrientation.LandscapeLeft;
            }
        }
        catch (System.Exception)
        {
            // 某些机型/时机下 setter 会抛，忽略，留给下一轮重试
        }
        ForceLandscapeResolution();
    }

    private int landscapeRetry;

    // Activity attach 之前设朝向可能不生效，前几秒反复补几次。
    private void RetryLandscape()
    {
        if (++landscapeRetry > 20)
        {
            CancelInvoke(nameof(RetryLandscape));
            return;
        }
        if (Screen.width > Screen.height && Screen.orientation == ScreenOrientation.LandscapeLeft) return;
        ForceLandscape();
    }

    // 引擎若仍给出竖屏缓冲（宽 < 高），把当前尺寸横过来，
    // 否则 UI 按 Screen.height/1080 计算会被整体放大。
    private static void ForceLandscapeResolution()
    {
        if (Screen.width < Screen.height)
        {
            Screen.SetResolution(Screen.height, Screen.width, FullScreenMode.FullScreenWindow);
        }
    }

    private void Awake()
    {
        Application.logMessageReceived += OnLog;
        ForceLandscapeResolution();
        InvokeRepeating(nameof(RetryLandscape), 0.2f, 0.5f);
        try { CuUiFit.Apply(); } catch { }
        try { CuWindow.Install(); } catch { }
        try { CuMainMenu.Install(); } catch { }
    }

    private void OnDestroy()
    {
        Application.logMessageReceived -= OnLog;
    }

    private void OnLog(string msg, string stack, LogType type)
    {
        if (type == LogType.Log) return;
        if (type == LogType.Warning) warnCount++;
        else errCount++;
        if (entries.Count >= 40) entries.RemoveAt(0);
        entries.Add(new Entry { msg = msg, stack = stack, type = type });
    }

    private void Update()
    {
        // 到点自动收起；任何一次触发（手势 / NoteAuto）都只是把 10 秒倒计时续上，
        // 不是开关式切换，所以不会再出现"打开了关不掉"。
        if (show && Time.unscaledTime >= showUntil) show = false;

        // 4 指及以上按住即弹（5 指同理），松手后 10 秒自动关；按住不放就一直续期。
        try
        {
            if (Input.touchCount >= 4)
            {
                fourHold += Time.unscaledDeltaTime;
                if (fourHold > 0.12f)
                {
                    showUntil = Time.unscaledTime + 10f;
                    if (!show)
                    {
                        show = true;
                        CiDiag.RefreshUiSnapshot();
                        Dump("gesture" + Input.touchCount);
                    }
                }
            }
            else
            {
                fourHold = 0f;
            }
        }
        catch { }

        // 进图后自动亮一次，让人不用做任何动作也能看到基础状态。
        if (!booted && Time.unscaledTime > 6f)
        {
            booted = true;
            if (PlayerCamera.main != null && PlayerCamera.main.body != null) NoteAuto("boot");
        }

        if (Time.unscaledTime >= uiNext)
        {
            uiNext = Time.unscaledTime + 3f;
            try { CuUiFit.Apply(); } catch { }
            try { CuMainMenu.Install(); } catch { }
            if (show) { RefreshUiSnapshot(); Dump("-"); }
        }
    }

    private static bool booted;

    /// <summary>把当前这一屏诊断行追加到 persistentDataPath/cu-probe.log（时间戳 + 行）。</summary>
    private static void Dump(string why)
    {
        try
        {
            if (Time.unscaledTime < probeNext) return;
            probeNext = Time.unscaledTime + 2f;
            probeTicks++;
            if (probeTicks > 600) return;
            string path = System.IO.Path.Combine(Application.persistentDataPath, "cu-probe.log");
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append('[').Append(System.DateTime.Now.ToString("HH:mm:ss")).Append("] ").Append(why).Append('\n');
            sb.Append(BuildLines());
            sb.Append("----\n");
            System.IO.File.AppendAllText(path, sb.ToString());
        }
        catch { }
    }


    private static string PlayerLine()
    {
        try
        {
            PlayerCamera pc = PlayerCamera.main;
            if (pc == null) return "play -";
            string b = pc.body != null ? "body ok" : "body NULL";
            string f = FluidManager.main != null ? "fluid ok" : "fluid NULL";
            Vector3 pos = pc.transform.position;
            return "play " + b + " " + f + " " + pos.x.ToString("0") + "," + pos.y.ToString("0");
        }
        catch (System.Exception e) { return "play err " + e.GetType().Name; }
    }


    /// <summary>世界生成阶段：loadingText 停在哪个 key、遮罩是否还在，用来判断"进不去"卡在哪一步。</summary>
    private static string GenLine()
    {
        try
        {
            WorldGeneration w = WorldGeneration.world;
            if (w == null) return "gen -";
            string t = w.loadingText != null ? w.loadingText.text : "?";
            if (t != null && t.Length > 46) t = t.Substring(0, 46);
            string lo = w.loadingObject != null ? (w.loadingObject.activeSelf ? "on" : "off") : "?";
            return "gen load=" + lo + " gen=" + (w.generatingWorld ? 1 : 0) + " " + w.chunkWidth + "x" + w.chunkHeight + " text=" + t;
        }
        catch (System.Exception e) { return "gen err " + e.GetType().Name; }
    }

    // ---- 控制台（指令栏）诊断 ----
    // 指令栏"一个字都不显示"必须分清三种情况：没实例化 / 实例化了但日志是空的 /
    // 日志有内容但字体画不出来（字体名、图集大小、字形数量一眼能看出）。
    public static string ConsoleReport = "-";

    public static void NoteConsole(string s)
    {
        ConsoleReport = s;
        NoteAuto("console");
    }

    // ---- 挖方块诊断 ----
    // "方块显示伤害但挖不动" 只能靠这一行看：方块 id、这一击的伤害、累计伤害、方块血量。
    // 只在头几次记，避免一直挖的时候面板反复弹。
    public static string DigReport = "-";
    private static int digNotes;

    public static void NoteDig(int block, float dmg, float total, float hp, bool broke)
    {
        if (digNotes > 6) return;
        digNotes++;
        DigReport = "block=" + block + " hit=" + dmg.ToString("0.#")
            + " total=" + total.ToString("0.#") + "/hp=" + hp.ToString("0.#")
            + (broke ? " BROKE" : " hold");
        NoteAuto("dig");
    }

    // ---- 挖方块"进门"探针 ----
    // 上面那行打在 DamageBlock 的判定处。如果面板上连一次都没出现（dig -），
    // 就说明挖掘根本没走到 DamageBlock —— 在方法入口再记一次，区分"没进函数"和"进了没判定"。
    public static string DigEnter = "-";
    private static int digEnters;

    public static void NoteDigEnter(int block, float dmg)
    {
        if (digEnters > 4) return;
        digEnters++;
        DigEnter = "block=" + block + " dmg=" + dmg.ToString("0.#");
    }

    // ---- 设置页勾选框诊断 ----
    public static string UiReport = "-";

    public static void NoteUi(string why)
    {
        try
        {
            UiReport = why;
            warnCount++;
            if (entries.Count >= 40) entries.RemoveAt(0);
            entries.Add(new Entry { msg = "[ui] " + why, type = LogType.Warning });
        }
        catch { }
    }

    // ---- moodle（左下角状态图标）诊断 ----
    // 图标链任何一处抛异常都会让"这一批"状态一个都不生成，所以这里只记最后一次原因，
    // 面板上看 moodle 一行就能判断到底是没建、建了透明，还是根本没跑到。
    public static string MoodleReport = "-";
    /// <summary>每次 AddAllMoodles 进门的现场（alive/cutscene/图标数），只看最后一条，不算告警。</summary>
    public static string MoodleEnter = "-";

    public static void NoteMoodleEnter(string s)
    {
        MoodleEnter = s;
    }
    private static int moodleTicks;

    public static void NoteMoodleTick()
    {
        moodleTicks++;
    }

    private static int moodleIcons = -1;
    private static int moodleBgs = -1;

    public static void NoteMoodle(string why)
    {
        try
        {
            MoodleReport = why;
            warnCount++;
            NoteAuto("moodle:" + why);
            if (entries.Count >= 40) entries.RemoveAt(0);
            entries.Add(new Entry { msg = "[moodle] " + why, type = LogType.Warning });
        }
        catch { }
    }

    public static void NoteMoodleIcons(int icons, int bgs)
    {
        moodleIcons = icons;
        moodleBgs = bgs;
    }

    /// <summary>一行看完 moodle 全链路：控制器在不在、容器有几个子物体、alpha 门槛、图标字典数量。</summary>
    private static string MoodleLine()
    {
        try
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder("moodle ");
            MoodleManager mm = MoodleManager.main;
            if (mm == null)
            {
                sb.Append("MGR NULL  ");
            }
            else
            {
                int kids = mm.moodles != null ? mm.moodles.childCount : -1;
                sb.Append("kids=").Append(kids)
                  .Append(" side=").Append(mm.sideMoodles ? 1 : 0)
                  .Append(" icons=").Append(moodleIcons)
                  .Append(" bg=").Append(moodleBgs)
                  .Append(" act=").Append(mm.isActiveAndEnabled ? 1 : 0)
                  .Append(" tick=").Append(moodleTicks).Append(' ');
            }
            sb.Append("ent=").Append(MoodleEnter).Append(' ');
            sb.Append("last=").Append(MoodleReport).Append(' ');
            PlayerCamera pc = PlayerCamera.main;
            if (pc != null)
            {
                sb.Append("black=").Append(pc.blackAmount.ToString("0.###"))
                  .Append(" gate=").Append(PlayerCamera.GetUnconsciousBlack().ToString("0.###"))
                  .Append(" unchip=").Append(WorldGeneration.unchipped ? 1 : 0);
            }
            return sb.ToString();
        }
        catch (System.Exception e) { return "moodle err " + e.GetType().Name; }
    }

    /// <summary>guard 只记一次，避免每帧刷屏。</summary>
    private static readonly HashSet<string> guardSeen = new HashSet<string>();

    public static void NoteGuard(string key)
    {
        try
        {
            if (!guardSeen.Add(key)) return;
            warnCount++;
            if (entries.Count >= 40) entries.RemoveAt(0);
            entries.Add(new Entry { msg = "[guard] " + key, type = LogType.Warning });
        }
        catch { }
    }

    private static int page;
    private static readonly List<string> badMats = new List<string>();
    private static string uiLine = "(ui snapshot pending)";
    private static float uiNext;

    /// <summary>量一遍 Canvas 缩放与越界元素，用来定位"UI 尺寸失衡"到底是谁超了屏。</summary>
    private static void RefreshUiSnapshot()
    {
        try
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            Canvas[] cs = Object.FindObjectsOfType<Canvas>();
            for (int i = 0; i < cs.Length && i < 4; i++)
            {
                if (cs[i] == null) continue;
                sb.Append("\n  cv ").Append(cs[i].name)
                  .Append(" sf=").Append(cs[i].scaleFactor.ToString("0.###"))
                  .Append(" ").Append(cs[i].pixelRect.width.ToString("0")).Append("x").Append(cs[i].pixelRect.height.ToString("0"))
                  .Append(" mode=").Append((int)cs[i].renderMode);
                CanvasScaler sc = cs[i].GetComponent<CanvasScaler>();
                if (sc != null)
                {
                    sb.Append(" ref=").Append(sc.referenceResolution.x.ToString("0")).Append("x").Append(sc.referenceResolution.y.ToString("0"))
                      .Append(" m=").Append(sc.matchWidthOrHeight.ToString("0.##"));
                }
            }
            RectTransform[] rts = Object.FindObjectsOfType<RectTransform>();
            int shown = 0;
            for (int i = 0; i < rts.Length && shown < 5; i++)
            {
                RectTransform r = rts[i];
                if (r == null || !r.gameObject.activeInHierarchy) continue;
                Vector3[] c = new Vector3[4];
                r.GetWorldCorners(c);
                float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
                for (int k = 0; k < 4; k++)
                {
                    if (c[k].x < minX) minX = c[k].x;
                    if (c[k].x > maxX) maxX = c[k].x;
                    if (c[k].y < minY) minY = c[k].y;
                    if (c[k].y > maxY) maxY = c[k].y;
                }
                if (maxX - minX < 2f) continue;
                if (maxX > Screen.width + 1f || minX < -1f || maxY > Screen.height + 1f || minY < -1f)
                {
                    sb.Append("\n  OOB ").Append(r.name)
                      .Append(" x").Append(minX.ToString("0")).Append("..").Append(maxX.ToString("0"))
                      .Append(" y").Append(minY.ToString("0")).Append("..").Append(maxY.ToString("0"));
                    shown++;
                }
            }
            uiLine = sb.ToString();
        }
        catch (System.Exception e)
        {
            uiLine = " ui snapshot failed: " + e.Message;
        }
    }

    private static string CamLine()
    {
        Camera c = Camera.main;
        if (c == null) return "cam: NULL";
        Color b = c.backgroundColor;
        return "cam: clear=" + c.clearFlags + " bg=(" + b.r.ToString("0.00") + "," + b.g.ToString("0.00") + "," + b.b.ToString("0.00") + "," + b.a.ToString("0.00") + ")"
            + " orth=" + c.orthographic + " size=" + c.orthographicSize.ToString("0.0")
            + " pos=(" + c.transform.position.x.ToString("0.0") + "," + c.transform.position.y.ToString("0.0") + ")"
            + " mask=" + c.cullingMask + " aspect=" + c.aspect.ToString("0.00") + " enabled=" + c.enabled;
    }

    private static string StatsLine()
    {
        Renderer[] rs = Object.FindObjectsOfType<Renderer>();
        int bad = 0;
        string badName = "";
        for (int i = 0; i < rs.Length; i++)
        {
            Material[] ms = rs[i].sharedMaterials;
            for (int j = 0; j < ms.Length; j++)
            {
                Material m = ms[j];
                if (m == null) { bad++; continue; }
                Shader s = m.shader;
                if (s == null || s.name.Contains("InternalError") || s.name.Contains("FallbackError"))
                {
                    bad++;
                    if (badName.Length == 0) badName = m.name + "|" + (s == null ? "<null>" : s.name);
                    if (badMats.Count < 24)
                    {
                        string tag = m.name + ":" + (s == null ? "null" : s.name);
                        if (!badMats.Contains(tag)) badMats.Add(tag);
                    }
                }
            }
        }
        Canvas[] cs = Object.FindObjectsOfType<Canvas>();
        return "objs=" + rs.Length + " canvases=" + cs.Length + " badMat=" + bad + (badName.Length > 0 ? " (" + badName + ")" : "");
    }

    private static List<string> BuildLines()
    {
        List<string> lines = new List<string>();
        lines.Add("p0 " + Screen.width + "x" + Screen.height + " orient=" + Screen.orientation
            + " fps " + Mathf.RoundToInt(1f / Mathf.Max(Time.unscaledDeltaTime, 0.0001f)));
        lines.Add("scene " + SceneManager.GetActiveScene().name + "  err " + errCount + "  warn " + warnCount);
        try { lines.Add(CuUiFit.ScalerReport + "   " + CuUiFit.BackdropReport); } catch { }
        try { lines.Add(CamLine()); } catch { }
        try { lines.Add(StatsLine()); } catch { }
        try { lines.Add(CuMods.Summary); } catch { lines.Add("mods: n/a"); }
        lines.Add("lang " + LangSource);
        try { lines.Add(PlayerLine()); } catch { }
        try { lines.Add(MoodleLine()); } catch { }
        try { lines.Add("dig " + DigReport + "   ent " + DigEnter); } catch { }
        try { lines.Add("console " + ConsoleReport); } catch { }
        try { lines.Add("ui " + UiReport); } catch { }
        try { lines.Add(GenLine()); } catch { }
        try { lines.Add("menu " + CuMainMenu.Report); } catch { }
        int s0 = System.Math.Max(0, entries.Count - 3);
        for (int i2 = s0; i2 < entries.Count; i2++)
        {
            Entry e = entries[i2];
            string m = e.msg ?? "";
            if (m.Length > 70) m = m.Substring(0, 70);
            lines.Add("[" + e.type + "] " + m);
        }
        return lines;
    }

    private static Font uiFont;

    private void OnGUI()
    {
        if (!show) return;
        int fs = Mathf.Max(10, Mathf.RoundToInt(Screen.height / 92f));
        // IMGUI 默认字体在 IL2CPP 包里字形表是坏的（面板上会出 "wam !§lub4" 这种乱码），
        // 显式取引擎自带的老版 UI 字体，取不到再退回默认，至少不影响读数。
        try
        {
            if (uiFont == null)
            {
                uiFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                if (uiFont == null) uiFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
            }
            if (uiFont != null && GUI.skin.font != uiFont) GUI.skin.font = uiFont;
        }
        catch { }
        GUI.skin.label.fontSize = fs;
        GUI.skin.label.wordWrap = true;

        List<string> lines = new List<string>();
        if (page == 0)
        {
            lines = BuildLines();
        }
        else if (page == 1)
        {
            lines.Add("p1 ui  scale " + CuUiFit.Scale.ToString("0.00") + "  " + CuUiFit.ClipReport + "  " + CuWindow.Report + "  " + CuMainMenu.Report);
            try { lines.Add(CuUiFit.BackdropReport); } catch { }
            if (badMats.Count > 0)
            {
                lines.Add("badMat " + badMats.Count);
                for (int i2 = 0; i2 < badMats.Count && i2 < 8; i2++)
                {
                    string bm = badMats[i2];
                    if (bm.Length > 52) bm = bm.Substring(0, 52);
                    lines.Add("  " + bm);
                }
            }
            string u = uiLine ?? "";
            string[] parts = u.Split('\n');
            for (int i2 = 0; i2 < parts.Length && i2 < 14; i2++)
            {
                if (parts[i2].Trim().Length > 0) lines.Add(parts[i2].Trim());
            }
        }
        else
        {
            lines.Add("p2 errors  err " + errCount + "  warn " + warnCount);
            int s0 = System.Math.Max(0, entries.Count - 14);
            for (int i2 = s0; i2 < entries.Count; i2++)
            {
                Entry e = entries[i2];
                string m = e.msg ?? "";
                if (m.Length > 64) m = m.Substring(0, 64);
                lines.Add("[" + e.type + "] " + m);
                string st = (e.stack ?? "").Trim().Replace('\n', ' ');
                if (st.Length > 64) st = st.Substring(0, 64);
                if (st.Length > 0) lines.Add("   " + st);
            }
        }

        int lineH = fs + 3;
        int w = Mathf.RoundToInt(Screen.width * 0.62f);
        int h = Mathf.RoundToInt(lineH * lines.Count * 1.6f) + 14;
        int hardMax = Mathf.RoundToInt(Screen.height * 0.56f);
        if (h > hardMax) h = hardMax;

        GUI.color = new Color(0f, 0f, 0f, 0.66f);
        GUI.DrawTexture(new Rect(8, 8, w, h), Texture2D.whiteTexture);
        GUI.color = Color.white;

        // BeginGroup 会把超出的行裁掉，避免长行画到框外"穿"出去
        GUI.BeginGroup(new Rect(8, 8, w, h));
        GUILayout.BeginArea(new Rect(6, 4, w - 12, h - 8));
        for (int i = 0; i < lines.Count; i++)
        {
            GUILayout.Label(lines[i]);
        }
        GUILayout.EndArea();
        GUI.EndGroup();

        // 不再挂 UI±/BG± 那排调节按钮：游戏里用不上，还挡画面。
        // 只留一条窄状态行，点一下循环翻页（p0/p1/p2）。
        int bh = fs + 10;
        int by = 8 + h + 6;
        if (by + bh > Screen.height - 4) by = Screen.height - bh - 4;
        string tab = "p" + page + "/2   ui " + CuUiFit.Scale.ToString("0.00") + "   bg " + CuUiFit.BgScale.ToString("0.00");
        if (GUI.Button(new Rect(8, by, Screen.width * 0.30f, bh), tab))
        {
            page = (page + 1) % 3;
        }
    }
}
