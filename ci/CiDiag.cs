using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// CI 诊断层：只做落盘探针（persistentDataPath/cu-probe.log），不在画面上画任何东西。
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
    // 面板已移除：进图与关键事件（moodle、指令栏、第一次挖方块）只追加到 cu-probe.log，
    // 屏幕上不再有任何诊断浮层，也不会再有多指手势。
    private static int probeTicks;
    private static float probeNext;

    /// <summary>记录一次关键事件（只落盘，不弹面板）。</summary>
    public static void NoteAuto(string why)
    {
        try
        {
            if (inst == null) return;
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
        HandlePanelGesture();
        HandlePanelButton();

        // 进图落一次盘，方便事后查启动状态（屏幕上不显示）。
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
            try
            {
                // 2D 渲染器没提供 _CameraSortingLayerTexture 时，让液体别去采它（未绑定纹理=洋红噪点）
                UnityEngine.Texture cst = Shader.GetGlobalTexture("_CameraSortingLayerTexture");
                Shader.SetGlobalFloat("_CuBgOk", (cst != null) ? 1f : 0f);
            }
            catch { }
            RefreshUiSnapshot();
            Dump("-");
        }
    }

    private static bool booted;

    // ---- 五指按住 1 秒：常开诊断浮层（再按住 1 秒关闭；指令栏 `cu panel` 也能开关）----
    private static bool panelOn;
    private static float holdSince = -1f;
    private static bool holdUsed;
    private static float panelNext;
    private static float panelUntil;   // >0 表示到点自动关；<=0 表示常开（cu panel on）
    private static GUIStyle panelStyle;

    public static bool PanelOn { get { return panelOn; } }

    /// <summary>指令栏用：on 常开（不自动关），off 立即关。</summary>
    public static void SetPanel(bool v)
    {
        panelOn = v;
        panelUntil = 0f;
        panelNext = 0f;
    }

    /// <summary>五指手势用：开的时候自动 10 秒后关，省得再按住一次。</summary>
    public static void TogglePanel()
    {
        panelOn = !panelOn;
        panelUntil = panelOn ? (Time.unscaledTime + 10f) : 0f;
        panelNext = 0f;
    }

    public static float PanelAutoCloseIn
    {
        get { return (panelOn && panelUntil > 0f) ? Mathf.Max(0f, panelUntil - Time.unscaledTime) : -1f; }
    }

    private static void HandlePanelGesture()
    {
        try
        {
            if (Input.touchCount >= 5)
            {
                if (holdSince < 0f) holdSince = Time.unscaledTime;
                else if (!holdUsed && Time.unscaledTime - holdSince >= 1f)
                {
                    holdUsed = true;
                    TogglePanel();
                }
            }
            else
            {
                holdSince = -1f;
                holdUsed = false;
            }

            if (panelOn && panelUntil > 0f && Time.unscaledTime >= panelUntil)
            {
                panelOn = false;
                panelUntil = 0f;
            }
        }
        catch { }
    }

    private static string[] panelLines = new string[0];
    private static Vector2 btnPos = new Vector2(-1f, -1f);
    private static Vector2 btnSize = new Vector2(0f, 0f);

    private void OnGUI()
    {
        try
        {
            if (panelStyle == null)
            {
                panelStyle = new GUIStyle(GUI.skin.label);
                panelStyle.fontSize = Mathf.Max(11, Mathf.RoundToInt(Screen.height * 0.0138f));
                panelStyle.wordWrap = false;
                panelStyle.clipping = TextClipping.Clip;
            }
            float fs = panelStyle.fontSize;
            float lh = fs + 4f;

            // 常驻 DIAG 开关：点一下开、再点一下关
            float bw = Mathf.Max(96f, Screen.height * 0.085f);
            float bh = Mathf.Max(40f, Screen.height * 0.042f);
            btnPos = new Vector2(Screen.width - bw - 8f, 8f);
            btnSize = new Vector2(bw, bh);
            GUI.color = panelOn ? new Color(0.10f, 0.55f, 0.36f, 0.92f) : new Color(0f, 0f, 0f, 0.55f);
            GUI.DrawTexture(new Rect(btnPos.x, btnPos.y, bw, bh), Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUIStyle bs = new GUIStyle(panelStyle);
            bs.alignment = TextAnchor.MiddleCenter;
            bs.fontSize = Mathf.RoundToInt(bh * 0.52f);
            GUI.Label(new Rect(btnPos.x, btnPos.y, bw, bh), "DIAG", bs);

            if (!panelOn) return;

            if (Time.unscaledTime >= panelNext)
            {
                panelNext = Time.unscaledTime + 1f;
                panelLines = PanelLines();
            }
            int n = (panelLines == null) ? 0 : panelLines.Length;
            if (n == 0) return;

            // 老版面：贴左上角、小字号逐行。宽度按"最长那行真正量出来"，最多占 64% 屏宽，
            // 超宽的行按实测宽度截断加省略号 —— 之前定死 52% 宽又不量字，长行（异常、shader 名）
            // 直接被切掉半截，看着就散。
            float padX = 8f, padY = 5f;
            float maxW = Screen.width * 0.64f;
            float needW = 0f;
            for (int i = 0; i < n; i++)
            {
                float mw = panelStyle.CalcSize(new GUIContent(panelLines[i])).x;
                if (mw > needW) needW = mw;
            }
            float w = Mathf.Clamp(needW + padX * 2f + 4f, Screen.width * 0.30f, maxW);
            float innerW = w - padX * 2f;

            float top = 6f;
            float h = lh * n + padY * 2f;
            if (top + h > Screen.height - 6f) h = Screen.height - 6f - top;

            GUI.color = new Color(0f, 0f, 0f, 0.72f);
            GUI.DrawTexture(new Rect(4f, top, w, h), Texture2D.whiteTexture);
            GUI.color = Color.white;

            float y = top + padY;
            for (int i = 0; i < n; i++)
            {
                if (y + lh > top + h + 1f) break;
                GUI.Label(new Rect(4f + padX, y, innerW, lh), FitLine(panelLines[i], innerW), panelStyle);
                y += lh;
            }
        }
        catch { }
    }

    /// <summary>把一行按实测像素宽度截断（超宽加省略号），保证不出现半个字被切掉。</summary>
    private string FitLine(string s, float maxW)
    {
        try
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (panelStyle.CalcSize(new GUIContent(s)).x <= maxW) return s;
            int lo = 0, hi = s.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                string cut = s.Substring(0, mid) + "\u2026";
                if (panelStyle.CalcSize(new GUIContent(cut)).x <= maxW) lo = mid; else hi = mid - 1;
            }
            if (lo <= 0) return "\u2026";
            return s.Substring(0, lo) + "\u2026";
        }
        catch { return s; }
    }

    /// <summary>左上角 DIAG 按钮的点击判定（不依赖 EventSystem，直接读触点）。</summary>
    private static void HandlePanelButton()
    {
        try
        {
            if (btnSize.x <= 0f) return;
            int c = Input.touchCount;
            float pad = Mathf.Max(6f, Screen.height * 0.012f);
            for (int i = 0; i < c; i++)
            {
                Touch t = Input.GetTouch(i);
                if (t.phase != TouchPhase.Began) continue;
                float gx = t.position.x;
                float gy = Screen.height - t.position.y;
                if (gx + pad < btnPos.x || gx - pad > btnPos.x + btnSize.x) continue;
                if (gy + pad < btnPos.y || gy - pad > btnPos.y + btnSize.y) continue;
                SetPanel(!panelOn);   // 按钮开的常开，不自动关
                return;
            }
        }
        catch { }
    }

    private static string[] PanelLines()
    {
        List<string> outLines = new List<string>();
        string tag = "";
        float left = PanelAutoCloseIn;
        if (left >= 0f) tag = "  [ac " + Mathf.CeilToInt(left) + "s]";
        else tag = "  [pinned]";
        try
        {
            string[] ls = Lines();
            for (int i = 0; i < ls.Length; i++)
                outLines.Add(i == 0 ? (ls[i] + tag) : ls[i]);
        }
        catch { }
        if (outLines.Count == 0) outLines.Add(tag.Trim());
        try { outLines.Add(ShaderLine()); } catch { }
        try { outLines.Add(FluidLine()); } catch { }
        return outLines.ToArray();
    }

    /// <summary>画面里实际在用的 shader 清单 + 失败判定，用来定位整屏洋红是哪个 shader 画的。</summary>
    public static string ShaderLine()
    {
        try
        {
            Renderer[] rs = Object.FindObjectsOfType<Renderer>();
            Dictionary<string, int> counts = new Dictionary<string, int>();
            List<string> bad = new List<string>();
            for (int i = 0; i < rs.Length; i++)
            {
                Material[] ms = rs[i].sharedMaterials;
                if (ms == null) continue;
                for (int j = 0; j < ms.Length; j++)
                {
                    Material m = ms[j];
                    if (m == null) continue;
                    Shader sh = m.shader;
                    string nm = (sh == null) ? "<null>" : sh.name;
                    int c;
                    counts.TryGetValue(nm, out c);
                    counts[nm] = c + 1;
                    bool ok = (sh != null) && sh.isSupported
                        && nm.IndexOf("Error", System.StringComparison.Ordinal) < 0;
                    if (!ok && bad.Count < 5 && !bad.Contains(nm)) bad.Add(nm);
                }
            }
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("rnd=").Append(rs.Length).Append(" shaders=").Append(counts.Count);
            if (bad.Count > 0) sb.Append(" BAD=").Append(string.Join(",", bad.ToArray()));
            int shown = 0;
            foreach (KeyValuePair<string, int> kv in counts)
            {
                if (shown >= 3) break;
                string nm2 = kv.Key;
                const string pfx = "Shader Graphs/";
                if (nm2.StartsWith(pfx, System.StringComparison.Ordinal)) nm2 = nm2.Substring(pfx.Length);
                sb.Append(" [").Append(nm2).Append('x').Append(kv.Value).Append(']');
                shown++;
            }
            return sb.ToString();
        }
        catch (System.Exception e) { return "sh err " + e.GetType().Name; }
    }

    /// <summary>液体/天气粒子在位与显隐计数。</summary>
    public static string FluidLine()
    {
        try
        {
            int liq = 0, liqOn = 0, wx = 0, wxOn = 0;
            FluidManager fm = FluidManager.main;
            if (fm != null)
            {
                ParticleSystem[] ps = fm.GetComponentsInChildren<ParticleSystem>(true);
                for (int i = 0; i < ps.Length; i++)
                {
                    liq++;
                    ParticleSystemRenderer r = ps[i].GetComponent<ParticleSystemRenderer>();
                    if (r != null && r.enabled) liqOn++;
                }
            }
            ParticleSystem[] all = Object.FindObjectsOfType<ParticleSystem>();
            for (int i = 0; i < all.Length; i++)
            {
                string nm = all[i].gameObject.name;
                if (nm.IndexOf("ain", System.StringComparison.OrdinalIgnoreCase) < 0 &&
                    nm.IndexOf("now", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                wx++;
                ParticleSystemRenderer r = all[i].GetComponent<ParticleSystemRenderer>();
                if (r != null && r.enabled) wxOn++;
            }
            string gl = "";
            try
            {
                UnityEngine.Texture cst = Shader.GetGlobalTexture("_CameraSortingLayerTexture");
                UnityEngine.Texture sl0 = Shader.GetGlobalTexture("_ShapeLightTexture0");
                UnityEngine.Texture sl1 = Shader.GetGlobalTexture("_ShapeLightTexture1");
                gl = " bgOk=" + ((cst != null) ? 1 : 0)
                   + " lit0=" + ((sl0 != null) ? 1 : 0)
                   + " lit1=" + ((sl1 != null) ? 1 : 0);
            }
            catch { }
            return "liq=" + liqOn + "/" + liq + " weather=" + wxOn + "/" + wx + gl;
        }
        catch (System.Exception e) { return "wx err " + e.GetType().Name; }
    }

    /// <summary>液体粒子显隐：判断整屏洋红是不是液体层画的。</summary>
    public static int SetLiquidVisible(bool on)
    {
        int n = 0;
        FluidManager fm = FluidManager.main;
        if (fm == null) return -1;
        ParticleSystem[] ps = fm.GetComponentsInChildren<ParticleSystem>(true);
        for (int i = 0; i < ps.Length; i++)
        {
            ParticleSystemRenderer r = ps[i].GetComponent<ParticleSystemRenderer>();
            if (r == null) continue;
            r.enabled = on;
            n++;
        }
        return n;
    }

    /// <summary>雨/雪粒子显隐（名字含 ain / now）。</summary>
    public static int SetWeatherVisible(bool on)
    {
        int n = 0;
        ParticleSystem[] all = Object.FindObjectsOfType<ParticleSystem>();
        for (int i = 0; i < all.Length; i++)
        {
            string nm = all[i].gameObject.name;
            if (nm.IndexOf("ain", System.StringComparison.OrdinalIgnoreCase) < 0 &&
                nm.IndexOf("now", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
            ParticleSystemRenderer r = all[i].GetComponent<ParticleSystemRenderer>();
            if (r == null) continue;
            r.enabled = on;
            n++;
        }
        return n;
    }


    /// <summary>把当前这一屏诊断行追加到 persistentDataPath/cu-probe.log（时间戳 + 行）。</summary>
    /// <summary>攻击参数（挖方块 vs 打生物是两套字段：structuralDamage / damage）。</summary>
    public static string AtkReport = "(none)";

    /// <summary>一次攻击里打到的东西（标签+名字，留最近 4 条），用来看有没有走到 BlockGround 分支。</summary>
    public static string AtkHitReport = "(none)";

    public static void NoteAtk(string s)
    {
        try { AtkReport = s; } catch { }
    }

    private static readonly List<string> atkHits = new List<string>();

    public static void NoteAtkHit(string tag, string name)
    {
        try
        {
            string one = (string.IsNullOrEmpty(tag) ? "?" : tag) + "/" + (name ?? "?");
            if (atkHits.Count == 0 || atkHits[atkHits.Count - 1] != one) atkHits.Add(one);
            while (atkHits.Count > 4) atkHits.RemoveAt(0);
            AtkHitReport = string.Join(" | ", atkHits.ToArray());
        }
        catch { }
    }

    /// <summary>给控制台 `cu` 指令用：返回当前诊断各行（和落盘内容同一份）。</summary>
    public static string[] Lines()
    {
        try { return BuildLines().ToArray(); }
        catch (System.Exception e) { return new string[] { "diag err " + e.GetType().Name }; }
    }

    /// <summary>给控制台 `cu dump` 用：忽略节流，立刻写一份 cu-probe.log。</summary>
    public static string DumpNow(string why)
    {
        try
        {
            probeNext = 0f;
            probeTicks = System.Math.Min(probeTicks, 599);
            Dump("cmd:" + why);
            return System.IO.Path.Combine(Application.persistentDataPath, "cu-probe.log");
        }
        catch (System.Exception e) { return "dump err " + e.GetType().Name; }
    }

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


    /// <summary>层号 / 世界尺寸 / 天空材质用的是哪个 shader —— 第 10 层那种整屏异常靠这行定性。</summary>
    private static string BiomeLine()
    {
        try
        {
            WorldGeneration w = WorldGeneration.world;
            if (w == null) return "biome -";
            string sky = "sky ?";
            try
            {
                if (w.skyMaterial != null && w.skyMaterial.shader != null)
                {
                    sky = "sky " + w.skyMaterial.shader.name;
                    if (sky.Length > 42) sky = sky.Substring(0, 42);
                }
            }
            catch { }
            return "biome depth=" + w.biomeDepth + " ovr=" + w.biomeOverride
                 + " world=" + w.width + "x" + w.height
                 + " fog=" + (w.fogSprite != null ? w.fogSprite.color.a.ToString("0.00") : "-")
                 + " " + sky;
        }
        catch (System.Exception e) { return "biome err " + e.GetType().Name; }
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
        try { lines.Add("atk " + AtkReport); } catch { }
        try { lines.Add("hit " + AtkHitReport); } catch { }
        try { lines.Add("console " + ConsoleReport); } catch { }
        try { lines.Add("ui " + UiReport); } catch { }
        try { lines.Add(GenLine()); } catch { }
        try { lines.Add("menu " + CuMainMenu.Report); } catch { }
        try { lines.Add(BiomeLine()); } catch { }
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
}
