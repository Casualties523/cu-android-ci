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

    private void LateUpdate()
    {
        // 蓝心的 Update 每帧都会抖 root.position/scale，环心必须在这之后落，才不会被抖开。
        try { SyncRing(); } catch { }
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
        try { ScanCargo(); } catch { }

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
    private static Font uiFont;

    public static bool PanelOn { get { return panelOn; } }

    /// <summary>指令栏用：on 常开（不自动关），off 立即关。</summary>
    public static void SetPanel(bool v)
    {
        panelOn = v;
        panelUntil = 0f;
        panelNext = 0f;
    }

    /// <summary>定时开：sec 秒后自动关（0 或负数 = 常开）。手势开面板就走这个。</summary>
    public static void OpenPanelTimed(float sec)
    {
        panelOn = true;
        panelUntil = (sec > 0f) ? (Time.unscaledTime + sec) : 0f;
        panelNext = 0f;
    }

    /// <summary>保留给指令栏：开/关切换。</summary>
    public static void TogglePanel()
    {
        if (panelOn) { panelOn = false; panelUntil = 0f; panelNext = 0f; }
        else OpenPanelTimed(10f);
    }

    public static float PanelAutoCloseIn
    {
        get { return (panelOn && panelUntil > 0f) ? Mathf.Max(0f, panelUntil - Time.unscaledTime) : -1f; }
    }

    private static void HandlePanelGesture()
    {
        try
        {
            // 呼出入口只有这一个：五指按住满 3 秒。误触到五指也要按满 3 秒才出，
            // 出来之后 10 秒自动关（不常开、不再用手势关，避免"关不掉"）。
            if (Input.touchCount >= 5)
            {
                if (holdSince < 0f) holdSince = Time.unscaledTime;
                else if (!holdUsed && Time.unscaledTime - holdSince >= 3f)
                {
                    holdUsed = true;
                    OpenPanelTimed(10f);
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

    // ---- 辐射白点兜底 ----
    // DamagePass 要是一帧都没执行（run=0），就在 IMGUI 上补一层等效白点：
    // 稀疏亮点贴图按强度给 alpha、随机横向偏移 + 恒速下滚。shader 那边一旦跑起来
    // （DmgPassRuns>0）这里自动让位，不会双份。
    static Texture2D _radDot;
    static float _radScroll;
    public static int RadFxDrawn;

    static Texture2D RadDotTex()
    {
        if (_radDot != null) return _radDot;
        int n = 64;
        Texture2D t = new Texture2D(n, n, TextureFormat.RGBA32, false);
        t.wrapMode = TextureWrapMode.Repeat;
        t.filterMode = FilterMode.Point;
        Color32[] px = new Color32[n * n];
        for (int i = 0; i < px.Length; i++) px[i] = new Color32(255, 255, 255, 0);
        int cnt = (n * n) / 70;
        for (int k = 0; k < cnt; k++)
        {
            int x = UnityEngine.Random.Range(0, n);
            int y = UnityEngine.Random.Range(0, n);
            px[y * n + x] = new Color32(255, 255, 255, 255);
        }
        t.SetPixels32(px);
        t.Apply();
        _radDot = t;
        return t;
    }

    void RadFxOnGUI()
    {
        try
        {
            if (DmgPassRuns > 0) return;
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            float rad = 0f;
            try { if (PlayerCamera.main != null) rad = Mathf.Clamp01(PlayerCamera.main.irradiateIntensity); } catch { }
            if (RadForce > rad) rad = Mathf.Clamp01(RadForce);
            if (rad <= 0.01f) return;
            _radScroll += Time.unscaledDeltaTime * 0.45f;
            Texture2D tex = RadDotTex();
            GUI.color = new Color(1f, 1f, 1f, Mathf.Clamp01(rad * 0.85f));
            GUI.DrawTextureWithTexCoords(new Rect(0f, 0f, Screen.width, Screen.height), tex,
                new Rect(UnityEngine.Random.value, _radScroll, 3f, 2f));
            GUI.color = Color.white;
            RadFxDrawn++;
        }
        catch { }
    }

    private void OnGUI()
    {
        RadFxOnGUI();

        try
        {
            // 老版（r91 那版）就是这么画的：IMGUI 默认字体在 IL2CPP 包里字形表是坏的，
            // 先显式取引擎自带 LegacyRuntime.ttf，取不到再退回默认。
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

            int fs = Mathf.Max(10, Mathf.RoundToInt(Screen.height / 92f));
            GUI.skin.label.fontSize = fs;
            GUI.skin.label.wordWrap = true;     // 长行自动折行，不切字也不穿框（老版就是这个行为）

            if (!panelOn) return;

            if (Time.unscaledTime >= panelNext)
            {
                panelNext = Time.unscaledTime + 1f;
                panelLines = PanelLines();
            }
            if (panelLines == null || panelLines.Length == 0) return;

            // 几何完全照老版：左上角 8,8 起、宽 62% 屏宽、高 = 行高×行数×1.6 + 14，最高 56% 屏高，
            // 再用 BeginGroup 把超出的内容裁进框里。
            int lineH = fs + 3;
            int w = Mathf.RoundToInt(Screen.width * 0.62f);
            int h = Mathf.RoundToInt(lineH * panelLines.Length * 1.6f) + 14;
            int hardMax = Mathf.RoundToInt(Screen.height * 0.56f);
            if (h > hardMax) h = hardMax;

            GUI.color = new Color(0f, 0f, 0f, 0.66f);
            GUI.DrawTexture(new Rect(8, 8, w, h), Texture2D.whiteTexture);
            GUI.color = Color.white;

            GUI.BeginGroup(new Rect(8, 8, w, h));
            GUILayout.BeginArea(new Rect(6, 4, w - 12, h - 8));
            for (int i = 0; i < panelLines.Length; i++) GUILayout.Label(panelLines[i]);
            GUILayout.EndArea();
            GUI.EndGroup();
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

    // ---- 第 9 层"货物"（BlueHeart）本体不显示取证 ----
    // 现场：波纹环出来了（环是 blueheart 的子物体 Square，scale 1000，材质 BlueHeartPulse），
    // 但环中心是空气。本体是 blueheart 根节点上的 SpriteRenderer
    //（材质 Sprite-Unlit-Default + Sprite/blueheart）+ Light2D(青, 3, r34)。
    // 这一行把本体这一串的真实运行时状态打出来，判读：
    //   sr=OFF      -> 渲染器被关掉了（游戏逻辑/裁剪）
    //   sr=on/hid   -> 渲染器开着但相机没把它算进可见（被遮挡/裁剪）
    //   sprite=nosprite / shader=nomat -> 引用断了
    //   light=OFF   -> 光源也没了，说明整串挂掉，不只是画不出来
    //   scr=x,y     -> 它被投影到屏幕哪个点，和环心对得上就说明位置没错
    // 另外 CargoFxOnGUI 会把这支 sprite 的贴图直接画在那个屏幕点上（IMGUI 兜底），
    // 能看见 = 贴图数据和坐标都没问题，断的是世界层那条绘制链。
    public static string CargoReport = "-";
    public static int CargoFxDrawn;
    static float cargoNext;
    static SpriteRenderer cargoSr;
    static global::BlueHeart cargoCached;

    static void ScanCargo()
    {
        if (Time.unscaledTime < cargoNext) return;
        cargoNext = Time.unscaledTime + 0.4f;
        try
        {
            global::BlueHeart bh = global::BlueHeart.main;
            if (bh == null)
            {
                CargoReport = "none";
                cargoSr = null;
                cargoCached = null;
                return;
            }
            if (!ReferenceEquals(cargoCached, bh))
            {
                cargoCached = bh;
                cargoSr = bh.GetComponent<SpriteRenderer>();
            }
            Transform tr = bh.transform;
            string sr = "null";
            if (cargoSr != null)
            {
                string sh = "-";
                try { sh = (cargoSr.sharedMaterial != null) ? cargoSr.sharedMaterial.shader.name : "nomat"; } catch { }
                string sp = (cargoSr.sprite != null) ? cargoSr.sprite.name : "nosprite";
                string tex = "-";
                try { tex = (cargoSr.sprite != null && cargoSr.sprite.texture != null) ? "tex" : "notex"; } catch { }
                sr = (cargoSr.enabled ? "on" : "OFF") + "/" + (cargoSr.isVisible ? "vis" : "hid")
                   + " sprite=" + sp + "/" + tex + " shader=" + sh
                   + " ord=" + cargoSr.sortingLayerName + ":" + cargoSr.sortingOrder
                   + " a=" + cargoSr.color.a.ToString("0.00")
                   + " size=" + cargoSr.bounds.size.x.ToString("0.0") + "x" + cargoSr.bounds.size.y.ToString("0.0")
                   + " mat=" + ((cargoSr.sharedMaterial != null) ? cargoSr.sharedMaterial.name : "nomat");
            }
            string li = "-";
            try
            {
                UnityEngine.Rendering.Universal.Light2D l =
                    bh.GetComponent<UnityEngine.Rendering.Universal.Light2D>();
                if (l != null)
                    li = (l.enabled ? "on" : "OFF") + "/" + l.intensity.ToString("0.0")
                       + "/r" + l.pointLightOuterRadius.ToString("0.0");
                else li = "null";
            }
            catch { li = "err"; }
            string kid = "-";
            try
            {
                int n = tr.childCount;
                for (int i = 0; i < n && i < 3; i++)
                {
                    Transform c = tr.GetChild(i);
                    SpriteRenderer cs = c.GetComponent<SpriteRenderer>();
                    if (cs == null) continue;
                    string csh = (cs.sharedMaterial != null) ? cs.sharedMaterial.shader.name : "nomat";
                    if (csh.Length > 22) csh = csh.Substring(csh.Length - 22);
                    kid += (kid == "-" ? "" : " ") + c.name + ":" + (cs.enabled ? "on" : "OFF")
                         + "/" + (cs.isVisible ? "vis" : "hid") + "/" + csh + "/" + cs.sortingOrder;
                }
            }
            catch { }
            string ring = "-";
            try
            {
                Transform sq = tr.Find("Square");
                if (sq != null)
                    ring = sq.position.x.ToString("0.0") + "," + sq.position.y.ToString("0.0");
            }
            catch { }
            // spr=：sprite 自身的图幅/轴心/贴图尺寸/ppu。反导出把 tight 包围盒或轴心改坏的，
            // 会画在离 transform 原点很远的地方，看起来就像"环跟本体不是一个地方"。
            string spr = "-";
            try
            {
                Sprite s2 = (cargoSr != null) ? cargoSr.sprite : null;
                if (s2 != null)
                {
                    spr = s2.rect.width.ToString("0") + "x" + s2.rect.height.ToString("0")
                        + " piv" + s2.pivot.x.ToString("0.00") + "," + s2.pivot.y.ToString("0.00")
                        + " tex" + ((s2.texture != null) ? (s2.texture.width + "x" + s2.texture.height) : "null")
                        + " ppu" + s2.pixelsPerUnit.ToString("0");
                }
            }
            catch { }
            // pod=：货物里的高功率钻机子物体（视觉上那个白色锥体）。它挂载 root 上方一段距离，
            // 所以"环心 vs 看起来的货物"天然有落差 —— 这条就是为了把这个落差量出来。
            string pod = "-";
            try
            {
                Transform pt = tr.Find("highpowereddrillpod");
                if (pt != null)
                {
                    SpriteRenderer ps = pt.GetComponent<SpriteRenderer>();
                    pod = pt.position.x.ToString("0.0") + "," + pt.position.y.ToString("0.0");
                    if (ps != null)
                        pod += " o" + (ps.enabled ? "n" : "FF") + "/" + ps.sortingLayerName + ":" + ps.sortingOrder
                             + "/" + ((ps.sprite != null) ? ps.sprite.name : "nosprite")
                             + "/" + ((ps.sharedMaterial != null) ? ps.sharedMaterial.shader.name : "nomat");
                    else pod += " /nosr";
                }
            }
            catch { }
            // blk=：本体所在格的数据方块 id/血量。若这里是非 0，说明本体在数据上就是"埋在方块里"。
            string blk = "-";
            try
            {
                WorldGeneration w = WorldGeneration.world;
                if (w != null)
                {
                    Vector2Int c = w.WorldToBlockPos(tr.position);
                    ushort b = w.GetBlock(c);
                    BlockInfo bi = w.GetBlockInfo(b);
                    blk = b + "/" + ((bi != null) ? bi.health.ToString("0") : "?") + "@" + c.x + "," + c.y;
                }
            }
            catch { }
            string sc = "-";
            float d = -1f;
            try
            {
                Camera cam = CargoCam();
                if (cam != null)
                {
                    Vector3 s = cam.WorldToScreenPoint(tr.position);
                    sc = s.x.ToString("0") + "," + s.y.ToString("0") + ",z" + s.z.ToString("0");
                }
                if (PlayerCamera.main != null && PlayerCamera.main.body != null)
                    d = Vector2.Distance(tr.position, PlayerCamera.main.body.transform.position);
            }
            catch { }
            CargoReport = "pos=" + tr.position.x.ToString("0.0") + "," + tr.position.y.ToString("0.0")
                + " scale=" + tr.localScale.x.ToString("0.00") + "," + tr.localScale.y.ToString("0.00")
                + " sr=" + sr + " light=" + li
                + " ring=" + ring + " pod=" + pod + " blk=" + blk + " spr=" + spr
                + " kids=" + kid + " scr=" + sc + " dist=" + d.ToString("0")
                + " mode=" + CargoMode
                + ((CargoMode >= 5) ? (" rt=" + ringTargetName + " cont=" + ringTopName
                    + " rg=" + ringOffset.x.ToString("0.0") + "," + ringOffset.y.ToString("0.0")
                    + " bh=" + bhCount + " pods=" + podCount) : "")
                + " near=" + nearInfo + " stray=" + strayInfo
                + ((CargoMode >= 5) ? (" anch=" + anchInfo + " trg=" + podInfo
                    + " sq=" + sqInfo + " tels=" + telsInfo + " ply=" + plyInfo + " cam=" + camInfo) : "")
                + " rings=" + ringsInfo + " cams=" + camsInfo
                + " plyScr=" + plyScrInfo + " pnear=" + pnearInfo
                + " cuRing=" + ringInfo;
        }
        catch (System.Exception e)
        {
            CargoReport = "ERR " + e.GetType().Name;
        }
    }

    // ---- 货物本体不显示：现场 A/B 开关（cu cargo 0|1|2|3）----
    // 探针已证明：渲染器开着、相机也算它可见、材质/贴图/坐标全对，可世界里就是没有。
    // 剩下只能是"被别的东西压住"或"这条材质链没画出来"，所以做成能当场切的几种：
    //   cu cargo 1  本体 sortingOrder 顶到 30000（被地形/石块按排序压住的话 -> 会冒出来）
    //   cu cargo 2  把 WallHole 世界背景板那批渲染器全关掉（被整屏背景板糊住的话 -> 会冒出来）
    //   cu cargo 3  本体材质换成内置 Sprites/Default（贴图显式塞进去）—— 绕开 URP 2D 精灵那条链
    //   cu cargo 5  环心顶到钻机（那个白色锥体）的可见中心 —— 让波纹从货物上散开
    //   cu cargo 0  复原
    // 默认 7：环摆到蓝心自己的可见包围盒中心（它就是货），cu cargo 5 可切"顶到钻机"、6 切回原点对照。
    // cu col —— 只读取值，不改任何东西：把"角色碰撞体 / 视觉主体 / 脚底 / 格数"一次打印出来，
    // 用来判断某个角色的盒子是偏大偏小、还是整体上下错了位（1 格 = 1 世界单位）。
    public static string GapLine()
    {
        try
        {
            if (PlayerCamera.main == null) return "gap: no cam";
            Body b = PlayerCamera.main.body;
            if (b == null) return "gap: no body";
            BoxCollider2D c = b.col;
            if (c == null) return "gap: no box";
            int mask = LayerMask.GetMask("Ground");
            float px = b.transform.position.x;
            float yBox = b.transform.position.y + c.offset.y;
            float yBot = yBox - c.size.y * 0.5f;
            string r = "gap";
            float[] ys = new float[] { yBox, yBot + 0.1f, yBot - 0.6f };
            for (int i = 0; i < ys.Length; i++)
            {
                RaycastHit2D hr = Physics2D.Raycast(new Vector2(px, ys[i]), Vector2.right, 4f, mask);
                RaycastHit2D hl = Physics2D.Raycast(new Vector2(px, ys[i]), Vector2.left, 4f, mask);
                float dr = hr ? hr.distance : 4f;
                float dl = hl ? hl.distance : 4f;
                r += " " + dr.ToString("0.00") + "/" + dl.ToString("0.00");
            }
            r += " w=" + (c.size.x + 2f * c.edgeRadius).ToString("0.00");
            int sim = 0, tot = 0;
            Collider2D[] cols = b.GetComponentsInChildren<Collider2D>(true);
            for (int i = 0; i < cols.Length; i++)
            {
                if (cols[i] == null) continue;
                tot++;
                Rigidbody2D rb2 = cols[i].attachedRigidbody;
                if (rb2 != null && rb2.simulated && rb2.gameObject != b.gameObject) sim++;
            }
            r += " sim=" + sim + "/" + tot + " vy=" + b.rb.velocity.y.ToString("0.0");
            return r;
        }
        catch (System.Exception e) { return "gap err " + e.GetType().Name; }
    }

    public static string PlyColLine()
    {
        try
        {
            if (PlayerCamera.main == null) return "col: no cam";
            Body b = PlayerCamera.main.body;
            if (b == null) return "col: no body";
            BoxCollider2D c = b.col;
            if (c == null) return "col " + b.gameObject.name + ": no box";
            float origY = c.size.y / Mathf.Max(0.01f, 1f - 0.5f * b.crouchAmount);
            bool has = false;
            Bounds u = default(Bounds);
            SpriteRenderer[] all = b.GetComponentsInChildren<SpriteRenderer>(true);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] == null || all[i].sprite == null) continue;
                if (!has) { u = all[i].bounds; has = true; }
                else u.Encapsulate(all[i].bounds);
            }
            float boxBot = b.transform.position.y + c.offset.y - c.size.y * 0.5f;
            float boxTop = b.transform.position.y + c.offset.y + c.size.y * 0.5f;
            string r = "col " + b.gameObject.name
                + " box=" + c.size.x.ToString("0.00") + "x" + c.size.y.ToString("0.00")
                + " off=" + c.offset.x.ToString("0.00") + "," + c.offset.y.ToString("0.00")
                + " orig=" + origY.ToString("0.00")
                + " er=" + c.edgeRadius.ToString("0.00")
                + " en=" + (c.enabled ? "on" : "off")
                + " stand=" + (b.standing ? "1" : "0")
                + " cr=" + b.crouchAmount.ToString("0.00")
                + " bot=" + boxBot.ToString("0.00") + " top=" + boxTop.ToString("0.00");
            if (has)
            {
                r += " vis=" + u.size.x.ToString("0.00") + "x" + u.size.y.ToString("0.00")
                    + " vbot=" + u.min.y.ToString("0.00") + " vtop=" + u.max.y.ToString("0.00")
                    + " dv=" + (u.size.y / Mathf.Max(0.01f, c.size.y)).ToString("0.00")
                    + " db=" + (u.min.y - boxBot).ToString("0.00");
            }
            else r += " vis=-";
            r += " pos=" + b.transform.position.x.ToString("0.0") + "," + b.transform.position.y.ToString("0.0");
            return r;
        }
        catch (System.Exception e)
        {
            return "col err " + e.GetType().Name;
        }
    }

    public static int CargoMode = 7;
    static int cargoOrigOrder = int.MinValue;
    static string cargoOrigLayer;
    static Material cargoOrigMat;

    public static string SetCargoMode(int mode)
    {
        CargoMode = mode;
        global::BlueHeart bh = global::BlueHeart.main;
        SpriteRenderer sr = (bh != null) ? bh.GetComponent<SpriteRenderer>() : null;
        if (sr != null && cargoOrigOrder != int.MinValue)
        {
            sr.sortingOrder = cargoOrigOrder;
            if (!string.IsNullOrEmpty(cargoOrigLayer)) sr.sortingLayerName = cargoOrigLayer;
            if (cargoOrigMat != null) sr.sharedMaterial = cargoOrigMat;
        }
        WallHoleToggle(false);
        if (mode != 5 && sqSaved)
        {
            try
            {
                global::BlueHeart[] all = UnityEngine.Object.FindObjectsOfType<global::BlueHeart>();
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i] == null) continue;
                    Transform sq = all[i].transform.Find("Square");
                    if (sq != null) { sq.localPosition = sqLocal0; SpriteRenderer rs = sq.GetComponent<SpriteRenderer>(); if (rs != null) rs.enabled = true; }
                }
                for (int i = 0; i < ringHid.Count; i++) if (ringHid[i] != null) ringHid[i].enabled = true;
                ringHid.Clear();
                ringNudge = Vector3.zero;
                if (cuRingGo != null) { UnityEngine.Object.Destroy(cuRingGo); cuRingGo = null; cuRingSr = null; }
                sqSaved = false;
                CargoAnchor = 1;
            }
            catch { }
        }
        if (mode == 5 || mode == 6 || mode == 7)
        {
            SyncRing();
            return (mode == 6) ? "ring@heart(orig)" : (mode == 7 ? "ring->visible" : "ring->pod");
        }
        if (sr == null) return "no cargo";
        if (mode == 1)
        {
            cargoOrigOrder = sr.sortingOrder;
            cargoOrigLayer = sr.sortingLayerName;
            sr.sortingOrder = 30000;
            return "cargo order 30000";
        }
        if (mode == 2)
        {
            int n = WallHoleToggle(true);
            return "wallhole hidden n=" + n;
        }
        if (mode == 3)
        {
            cargoOrigMat = sr.sharedMaterial;
            Shader sh = Shader.Find("Sprites/Default");
            if (sh == null) return "no Sprites/Default";
            Material m = new Material(sh);
            m.mainTexture = (sr.sprite != null) ? sr.sprite.texture : null;
            m.color = Color.white;
            sr.sharedMaterial = m;
            sr.sortingOrder = (cargoOrigOrder != int.MinValue) ? cargoOrigOrder : sr.sortingOrder;
            return "cargo mat=Sprites/Default tex=" + ((m.mainTexture != null) ? "yes" : "no");
        }
        return "restore";
    }

    static int WallHoleToggle(bool hide)
    {
        int n = 0;
        try
        {
            SpriteRenderer[] all = UnityEngine.Object.FindObjectsOfType<SpriteRenderer>();
            for (int i = 0; i < all.Length; i++)
            {
                SpriteRenderer r = all[i];
                if (r == null || r.sharedMaterial == null) continue;
                string sn = (r.sharedMaterial.shader != null) ? r.sharedMaterial.shader.name : "";
                if (sn.IndexOf("WallHole", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                r.enabled = !hide;
                n++;
            }
        }
        catch { }
        return n;
    }

    // ---- 环心位置（cu cargo 5 / 默认开）----
    // 已确认的结构（静态溯源 + 实机面板读数一致）：
    //   WorldGeneration.GenerateEntityAtPos 只遍历 prefab 的直接子物体，各 Instantiate 到 pos+localPosition，
    //   于是 BlueHeartCont 里的 DOSPAWN（蓝心本体，带 Square 那只画环的）和 highpowereddrillpod（白锥包裹）
    //   在运行时是两只平级物体，相距 17.66 —— 这就是"环和货被拆成两个东西"的根。
    // 环心恒等于 Square 的世界原点（shader 里 center = unity_ObjectToWorld[3].xyz，与原版 GLSL 一致），
    // 所以"环不压在货上"= Square 的原点跟货的可见中心差一截。
    // 处理原则：
    //   · 只写 Square 的 localPosition（环是子物体，跟着走），蓝心本体一概不挪 —— 挪本体会连带改对话距离/光照。
    //   · 货的位置运行时认，不写死坐标：种子换了也照样跟。
    //     A 最近的 highpowereddrillpod 且它的精灵是显示状态 -> 用它的 bounds.center
    //     B 否则蓝心自己的精灵显示着 -> 用它的 bounds.center
    //     C 都不可见 -> 环留在蓝心原点（原版行为）
    //   · cu ring dx dy 现场微调并打印数值。
    public static int CargoAnchor = 1;
    public static bool RingDraw = true;    // cu ring off/on —— 单独关掉 Square 那一支，用来看"屏幕上的环到底是不是它画的"
    public static bool LightOff;           // cu light off/on —— 关掉蓝心的 Light2D，排除光源造成的柔光
    static string plyScrInfo = "-";
    static string pnearInfo = "-";   // 1 自动跟货（默认） / 0 环留在蓝心原点
    static Transform ringTarget;
    static Transform podCacheT;
    static float podCacheTime;
    static string ringTargetName = "-";
    static string ringTopName = "-";
    static Vector3 ringOffset;
    static int bhCount, podCount;
    static string nearInfo = "-";
    static string strayInfo = "-";
    static string podInfo = "-";
    static string camInfo = "-";
    static string sqInfo = "-";
    static string telsInfo = "-";
    static string plyInfo = "-";
    static string ringsInfo = "-";
    static string camsInfo = "-";
    static string anchInfo = "heart";
    static Vector3 sqLocal0 = new Vector3(float.MaxValue, 0f, 0f);
    static bool sqSaved;
    static Vector3 ringNudge;
    static readonly System.Collections.Generic.List<SpriteRenderer> ringHid =
        new System.Collections.Generic.List<SpriteRenderer>();

    static Transform NearestPod(Vector3 from, float maxDist)
    {
        Transform best = null;
        float bd = maxDist;
        try
        {
            global::BuildingEntity[] bes = UnityEngine.Object.FindObjectsOfType<global::BuildingEntity>();
            for (int i = 0; i < bes.Length; i++)
            {
                global::BuildingEntity be = bes[i];
                if (be == null || be.id != "highpowereddrillpod") continue;
                float d = Vector2.Distance(be.transform.position, from);
                if (d < bd) { bd = d; best = be.transform; }
            }
        }
        catch { }
        if (best != null) return best;
        try
        {
            SpriteRenderer[] all = UnityEngine.Object.FindObjectsOfType<SpriteRenderer>();
            for (int i = 0; i < all.Length; i++)
            {
                SpriteRenderer r = all[i];
                if (r == null || r.sprite == null) continue;
                if (r.gameObject.name.IndexOf("drillpod", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                float d = Vector2.Distance(r.bounds.center, from);
                if (d < bd) { bd = d; best = r.transform; }
            }
        }
        catch { }
        return best;
    }

    // cu ring dx dy —— 把环往前推一点（累计），打印推完的 local/world/累计值
    public static string NudgeRing(float dx, float dy)
    {
        global::BlueHeart bh = global::BlueHeart.main;
        if (bh == null) return "no cargo";
        Transform sq = bh.transform.Find("Square");
        if (sq == null) return "no square";
        ringNudge += new Vector3(dx, dy, 0f);
        return "nudge=" + ringNudge.x.ToString("0.0") + "," + ringNudge.y.ToString("0.0")
            + " square local=" + sq.localPosition.x.ToString("0.00") + "," + sq.localPosition.y.ToString("0.00")
            + " world=" + sq.position.x.ToString("0.0") + "," + sq.position.y.ToString("0.0");
    }

    static GameObject cuRingGo;
    static SpriteRenderer cuRingSr;
    static Sprite cuRingSprite;
    static float ringWant, ringHave;
    static string ringInfo = "-";

    static Texture2D cuRingTex;
    static float cuRingBand = -1f;

    static Sprite BuildRingSprite()
    {
        int N = 256;
        cuRingTex = new Texture2D(N, N, TextureFormat.RGBA32, false);
        cuRingTex.wrapMode = TextureWrapMode.Clamp;
        cuRingTex.filterMode = FilterMode.Bilinear;
        cuRingBand = -1f;
        RebandRing(0.05f);
        return Sprite.Create(cuRingTex, new Rect(0f, 0f, N, N), new Vector2(0.5f, 0.5f), N);
    }

    // 环带宽必须跟着半径变：半径 0→500 一路涨，带宽按固定比例涨会变成一圈粗环。
    // 按目标世界宽度反算比例，变化超过 15% 才重烤一次贴图。
    static void RebandRing(float frac)
    {
        if (cuRingTex == null) return;
        if (cuRingBand > 0f && Mathf.Abs(frac - cuRingBand) / cuRingBand < 0.15f) return;
        cuRingBand = frac;
        int N = cuRingTex.width;
        float c = N * 0.5f;
        float rf = 0.60f;
        float hw = Mathf.Clamp(frac, 0.004f, 0.12f);
        Color32[] px = new Color32[N * N];
        for (int y = 0; y < N; y++)
        {
            for (int x = 0; x < N; x++)
            {
                float dx = (x + 0.5f - c) / c, dy = (y + 0.5f - c) / c;
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                float a = Mathf.Clamp01(1f - Mathf.Abs(d - rf) / hw);
                a = a * a;
                px[y * N + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }
        cuRingTex.SetPixels32(px);
        cuRingTex.Apply(false);
    }

    static void EnsureCuRing(SpriteRenderer src)
    {
        if (cuRingGo != null) return;
        if (cuRingSprite == null) cuRingSprite = BuildRingSprite();
        cuRingGo = new GameObject("CuRing2");
        cuRingSr = cuRingGo.AddComponent<SpriteRenderer>();
        cuRingSr.sprite = cuRingSprite;
        Material mm = new Material(Shader.Find("Sprites/Default"));
        mm.mainTexture = cuRingSprite.texture;
        cuRingSr.sharedMaterial = mm;
        if (src != null)
        {
            cuRingSr.sortingLayerName = src.sortingLayerName;
            cuRingSr.sortingOrder = src.sortingOrder;
        }
    }

    static void DrawCuRing(Vector3 anchor, SpriteRenderer src, Transform sq, BlueHeart bh)
    {
        if (cuRingSr == null) return;
        float desired = 0f, edge = 1f;
        Color col = Color.cyan;
        string mfrom = "sq";
        try
        {
            Material mat = null;
            if (bh != null && bh.mat != null) { mat = bh.mat; mfrom = "bh"; }
            else if (src != null) mat = src.material;
            if (mat != null)
            {
                if (mat.HasProperty("_DesiredDistance")) desired = mat.GetFloat("_DesiredDistance");
                if (mat.HasProperty("_EdgeSize")) edge = mat.GetFloat("_EdgeSize");
                if (mat.HasProperty("_Color")) col = mat.GetColor("_Color");
            }
        }
        catch { }
        ringWant = desired;
        bool draw = RingDraw && desired > 0.4f && col.a > 0.01f;
        cuRingSr.enabled = draw;
        if (!draw) { ringInfo = "off d" + desired.ToString("0.0") + "/" + mfrom; return; }
        // 贴图半幅 = 缩放值的 1/2，环半径占半幅 0.60 ⇒ 世界半径 = 0.30*scale，
        // 所以 scale = desired/0.30，之前按 0.60 算，整体只有一半大。
        float sc = desired / 0.30f;
        RebandRing(edge / sc);
        cuRingGo.transform.position = new Vector3(anchor.x, anchor.y, sq.position.z);
        cuRingGo.transform.localScale = new Vector3(sc, sc, 1f);
        cuRingSr.color = new Color(col.r, col.g, col.b, Mathf.Clamp01(col.a));
        ringHave = sc;
        ringInfo = "at" + anchor.x.ToString("0.0") + "," + anchor.y.ToString("0.0")
            + " d" + desired.ToString("0.0") + " sc" + sc.ToString("0.0")
            + " a" + col.a.ToString("0.00") + " bw" + edge.ToString("0.0") + "/" + mfrom;
    }

    static void SyncRing()
    {
        if (CargoMode != 5 && CargoMode != 6 && CargoMode != 7) return;
        // 5 = 环顶到钻机(永远)  6 = 环留在蓝心原点(原版对照)  7 = 只跟"看得见"的那只
        CargoAnchor = (CargoMode == 6) ? 0 : (CargoMode == 7 ? 3 : 2);
        global::BlueHeart m = global::BlueHeart.main;
        if (m == null)
        {
            // 蓝心被销毁（拿完货 → 进入结尾过场 → Object.Destroy）之后，CuRing2 是挂在
            // 场景根上的独立物体，不会跟着没。这里必须主动关掉，否则那圈"正在扩散的半圆"
            // 会永远停在最后的位置上（实机表现就是"圆圈扩散结果被定住、不消失"）。
            if (cuRingSr != null) cuRingSr.enabled = false;
            ringTarget = null;
            ringInfo = "off no-heart";
            return;
        }
        try { bhCount = UnityEngine.Object.FindObjectsOfType<global::BlueHeart>().Length; } catch { }

        Transform sq = m.transform.Find("Square");
        if (sq != null && !sqSaved) { sqLocal0 = sq.localPosition; sqSaved = true; }
        if (sq == null) return;

        // ---- 认货：A 钻机(可见) -> B 蓝心自己(可见) -> C 蓝心原点 ----
        Vector3 anchor = m.transform.position;
        anchInfo = "heart";
        ringTarget = null;
        podCount = 0;
        // NearestPod 内部要扫全部 BuildingEntity / SpriteRenderer，每帧跑一次就是一次
        // 全场景遍历 + 大数组分配（实机上表现为"环一扩散就卡"）。这里改成 0.4 秒认一次货，
        // 中间沿用上次的结果；目标被销毁就立刻重认。
        if (podCacheT == null || Time.unscaledTime - podCacheTime > 0.4f)
        {
            podCacheT = NearestPod(m.transform.position, 40f);
            podCacheTime = Time.unscaledTime;
        }
        Transform pod = podCacheT;
        SpriteRenderer ts = (pod != null) ? pod.GetComponent<SpriteRenderer>() : null;
        if (pod != null) podCount = 1;
        SpriteRenderer selfSr = m.GetComponent<SpriteRenderer>();
        if (CargoAnchor >= 1)
        {
            if (CargoAnchor == 2 && ts != null && ts.sprite != null)
            {
                anchor = ts.bounds.center; ringTarget = pod; anchInfo = "pod"; ringTargetName = pod.name;
                ringTopName = (pod.transform.parent != null) ? pod.transform.parent.name : "-";
                podInfo = anchor.x.ToString("0.0") + "," + anchor.y.ToString("0.0")
                    + " sz" + ts.bounds.size.x.ToString("0.0") + "x" + ts.bounds.size.y.ToString("0.0");
            }
            else if (selfSr != null && selfSr.sprite != null)
            {
                anchor = selfSr.bounds.center; ringTarget = m.transform; anchInfo = "self";
                ringTargetName = m.name; ringTopName = "-";
                podInfo = anchor.x.ToString("0.0") + "," + anchor.y.ToString("0.0")
                    + " sz" + selfSr.bounds.size.x.ToString("0.0") + "x" + selfSr.bounds.size.y.ToString("0.0")
                    + " (pod " + (ts != null ? ((ts.enabled ? "on" : "off") + "/" + (ts.sprite != null ? "spr" : "nospr")) : "none") + ")";
            }
            else
            {
                anchInfo = "heart";
                podInfo = "-";
                ringTargetName = "-"; ringTopName = "-";
            }
        }
        else
        {
            podInfo = "-"; ringTargetName = "-"; ringTopName = "-";
        }

        Vector3 loc = m.transform.InverseTransformPoint(anchor) + ringNudge;
        sq.localPosition = new Vector3(loc.x, loc.y, sqLocal0.z);
        SpriteRenderer sqRs = sq.GetComponent<SpriteRenderer>();
        // 原版那支 shader 不再画环：实机拟合证明它的圆心不等于它自己的物体位置（差 111 单位），
        // 世界坐标拿错了，推物体没用。这里改成"自己生成一张环贴图 + 最普通精灵渲染"，
        // 圆心就是物体原点，位置由 C# 每帧直接摆在货的可见中心，半径仍跟原版 _DesiredDistance。
        if (sqRs != null) sqRs.enabled = false;
        EnsureCuRing(sqRs);
        DrawCuRing(anchor, sqRs, sq, m.GetComponent<BlueHeart>());
        try
        {
            UnityEngine.Rendering.Universal.Light2D l2 =
                m.GetComponent<UnityEngine.Rendering.Universal.Light2D>();
            if (l2 != null) l2.enabled = !LightOff;
        }
        catch { }
        ringOffset = anchor - m.transform.position;

        // 环心实测（Square 世界原点）与它的可见包围盒
        try
        {
            SpriteRenderer rsq = sq.GetComponent<SpriteRenderer>();
            string bx = "nospr";
            if (rsq != null && rsq.sprite != null)
            {
                Bounds bb = rsq.bounds;
                bx = bb.center.x.ToString("0.0") + "," + bb.center.y.ToString("0.0")
                    + " sz" + bb.size.x.ToString("0") + "x" + bb.size.y.ToString("0");
            }
            sqInfo = "loc" + sq.localPosition.x.ToString("0.0") + "," + sq.localPosition.y.ToString("0.0")
                + " w" + sq.position.x.ToString("0.0") + "," + sq.position.y.ToString("0.0") + " bnd" + bx;
        }
        catch { }
        try
        {
            Transform tl = m.transform.Find("Tesla");
            telsInfo = (tl != null) ? (tl.position.x.ToString("0.0") + "," + tl.position.y.ToString("0.0")) : "none";
        }
        catch { }
        try
        {
            if (PlayerCamera.main != null && PlayerCamera.main.body != null)
                plyInfo = PlayerCamera.main.body.transform.position.x.ToString("0.0") + ","
                    + PlayerCamera.main.body.transform.position.y.ToString("0.0");
        }
        catch { }
        // cam=：真正在渲染的那台（PlayerCamera 上的 Camera），screen 换算必须用它
        try
        {
            Camera cam = CargoCam();
            if (cam != null)
            {
                Vector3 sh = cam.WorldToScreenPoint(sq.position);
                camInfo = cam.name + "@" + cam.transform.position.x.ToString("0.0") + "," + cam.transform.position.y.ToString("0.0")
                    + " o" + cam.orthographicSize.ToString("0.0")
                    + " px/u" + (Screen.height / (2f * cam.orthographicSize)).ToString("0.0")
                    + " ringScr=" + sh.x.ToString("0") + "," + sh.y.ToString("0");
            }
        }
        catch { }
        // plyScr=：玩家在屏幕上的落点（用来校验"相机确实在渲染的那台"）
        try
        {
            Camera cam = CargoCam();
            if (cam != null && PlayerCamera.main != null && PlayerCamera.main.body != null)
            {
                Vector3 ps = cam.WorldToScreenPoint(PlayerCamera.main.body.transform.position);
                plyScrInfo = ps.x.ToString("0") + "," + ps.y.ToString("0");
            }
        }
        catch { }
        // pnear=：玩家周围 45 单位内的渲染器（环若不在货那边，就在玩家这边，这里是它的候选名单）
        try
        {
            if (PlayerCamera.main != null && PlayerCamera.main.body != null)
            {
                Vector3 pp = PlayerCamera.main.body.transform.position;
                SpriteRenderer[] all3 = UnityEngine.Object.FindObjectsOfType<SpriteRenderer>();
                System.Text.StringBuilder sb4 = new System.Text.StringBuilder();
                int cnt = 0;
                for (int i = 0; i < all3.Length; i++)
                {
                    SpriteRenderer r = all3[i];
                    if (r == null || r.sprite == null) continue;
                    Bounds b = r.bounds;
                    if (Vector2.Distance(b.center, pp) > 45f) continue;
                    if (b.size.x * b.size.y < 6f) continue;
                    cnt++;
                    if (sb4.Length > 150) continue;
                    string shn2 = (r.sharedMaterial != null && r.sharedMaterial.shader != null) ? r.sharedMaterial.shader.name : "";
                    sb4.Append((sb4.Length == 0 ? "" : " | ") + r.gameObject.name + "/"
                        + ((shn2.Length > 14) ? shn2.Substring(shn2.Length - 14) : shn2)
                        + "@" + b.center.x.ToString("0.0") + "," + b.center.y.ToString("0.0")
                        + " sz" + b.size.x.ToString("0.0") + "x" + b.size.y.ToString("0.0")
                        + (r.enabled ? "" : "(OFF)"));
                    if (cnt >= 6) break;
                }
                pnearInfo = cnt + " " + sb4.ToString();
            }
        }
        catch { }

        // rings=：场上还有几支同 shader 的环（多出来的是换图残留，会乱画）
        try
        {
            SpriteRenderer[] all2 = UnityEngine.Object.FindObjectsOfType<SpriteRenderer>();
            int rn = 0; System.Text.StringBuilder sb2 = new System.Text.StringBuilder();
            for (int i = 0; i < all2.Length; i++)
            {
                SpriteRenderer r = all2[i];
                if (r == null || r.sharedMaterial == null || r.sharedMaterial.shader == null) continue;
                if (r.sharedMaterial.shader.name.IndexOf("Pulse", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                rn++;
                if (rn <= 4 && sb2.Length < 110)
                    sb2.Append((sb2.Length == 0 ? "" : " ") + r.gameObject.name
                        + "@" + r.transform.position.x.ToString("0") + "," + r.transform.position.y.ToString("0")
                        + (r.enabled ? "" : "(OFF)"));
            }
            ringsInfo = rn + " " + sb2.ToString();
        }
        catch { }
        // cams=：所有相机（找真正渲染的那台）
        try
        {
            Camera[] cs = Camera.allCameras;
            System.Text.StringBuilder sb3 = new System.Text.StringBuilder();
            for (int i = 0; i < cs.Length && i < 4; i++)
            {
                Camera cc = cs[i];
                if (cc == null) continue;
                sb3.Append((sb3.Length == 0 ? "" : " ") + cc.name
                    + "@" + cc.transform.position.x.ToString("0") + "," + cc.transform.position.y.ToString("0")
                    + ":o" + cc.orthographicSize.ToString("0") + ":d" + cc.depth.ToString("0")
                    + (cc.enabled ? "" : "(OFF)") + (cc.targetTexture != null ? "(RT)" : ""));
            }
            camsInfo = (sb3.Length > 0) ? sb3.ToString() : "none";
        }
        catch { }

        // 残留蓝心（换图没被 Clear 清掉的老实例）：它的环关掉
        try
        {
            global::BlueHeart[] all = UnityEngine.Object.FindObjectsOfType<global::BlueHeart>();
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] == null || ReferenceEquals(all[i], m)) continue;
                Transform sq2 = all[i].transform.Find("Square");
                SpriteRenderer rs = (sq2 != null) ? sq2.GetComponent<SpriteRenderer>() : null;
                if (rs != null && rs.enabled) { rs.enabled = false; ringHid.Add(rs); }
                if (sb.Length < 90)
                    sb.Append((sb.Length == 0 ? "" : " ") + all[i].transform.position.x.ToString("0")
                        + "," + all[i].transform.position.y.ToString("0") + (rs != null ? "(hid)" : ""));
            }
            strayInfo = (sb.Length > 0) ? sb.ToString() : "-";
        }
        catch { }

        // near=：蓝心旁边 60 单位内最大的三块精灵（盯"货到底是什么东西"）
        try
        {
            SpriteRenderer[] all = UnityEngine.Object.FindObjectsOfType<SpriteRenderer>();
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            float[] areas = new float[3]; string[] txt = new string[3];
            for (int i = 0; i < all.Length; i++)
            {
                SpriteRenderer r = all[i];
                if (r == null || !r.enabled || r.sprite == null) continue;
                Bounds b = r.bounds;
                if (Vector2.Distance(b.center, m.transform.position) > 60f) continue;
                float area = b.size.x * b.size.y;
                if (area < 4f) continue;
                string shn = (r.sharedMaterial != null && r.sharedMaterial.shader != null) ? r.sharedMaterial.shader.name : "";
                string t = r.gameObject.name + "/" + ((shn.Length > 12) ? shn.Substring(shn.Length - 12) : shn)
                    + "@" + b.center.x.ToString("0.0") + "," + b.center.y.ToString("0.0")
                    + " sz" + b.size.x.ToString("0.0") + "x" + b.size.y.ToString("0.0");
                for (int k = 0; k < 3; k++)
                    if (area > areas[k]) { areas[k] = area; txt[k] = t; break; }
            }
            for (int k = 0; k < 3; k++) if (txt[k] != null) sb.Append((sb.Length == 0 ? "" : " | ") + txt[k]);
            if (sb.Length > 0) nearInfo = sb.ToString();
        }
        catch { }
    }

    static Camera CargoCam()
    {
        try
        {
            if (PlayerCamera.main != null)
            {
                Camera c = PlayerCamera.main.GetComponent<Camera>();
                if (c != null) return c;
            }
        }
        catch { }
        return Camera.main;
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

    // 指令栏"开一会儿自己没了"的取证：谁在关、关了第几次、最后一次是哪一秒
    public static int ConsoleToggles = 0;
    public static float ConsoleLastToggleT = -1f;
    public static int ConsoleLastToggleKind = -1;

    // ---- 辐射颗粒/全屏 pass 取证 ----
    // 目标明确：搞清"靠近辐射屏幕上没有白点"到底断在哪一段：
    //   1) RadiationLine 有没有在生效（irr=）
    //   2) 每帧写进 DmgMat 的 _RadAmount 是多少（amt=）
    //   3) 这支全屏 pass 到底执行过没有（run=）
    public static int ScreenPassRuns = 0;
    public static int DmgPassRuns = 0;
    public static string ScreenPassLast = "-";

    /// <summary>全屏 pass 真的执行时被调用一次（CuScreenPass 里挂的）。</summary>
    public static void ScreenPassRan(Material m)
    {
        ScreenPassRuns++;
        try
        {
            string nm = (m != null) ? m.name : "null";
            float rad = (m != null && m.HasProperty("_RadAmount")) ? m.GetFloat("_RadAmount") : -1f;
            ScreenPassLast = nm + " rad=" + rad.ToString("0.000");
            if (nm.IndexOf("Dmg", System.StringComparison.OrdinalIgnoreCase) >= 0) DmgPassRuns++;
        }
        catch { }
    }

    /// <summary>手动把 DmgMat 的 _RadAmount 顶住（cu rad 0.6），不受玩家状态影响。</summary>
    public static float RadForce = -1f;

    public static string RadLine()
    {
        string irr = "-", act = "-";
        try { irr = PlayerCamera.main.irradiateIntensity.ToString("0.000"); } catch { }
        try { act = RadiationLine.line != null && RadiationLine.line.active ? "1" : "0"; } catch { }
        string amt = "-";
        try
        {
            if (PlayerCamera.main != null && PlayerCamera.main.damagePass != null)
                amt = PlayerCamera.main.damagePass.GetFloat("_RadAmount").ToString("0.000");
        }
        catch { }
        return "rad irr=" + irr + " line=" + act + " amt=" + amt
             + " run=" + ScreenPassRuns + "/" + DmgPassRuns + " fx=" + RadFxDrawn + " force=" + RadForce.ToString("0.00")
             + " last=" + ScreenPassLast;
    }

    public static void NoteConsoleToggle(int kind, float t)
    {
        ConsoleToggles++;
        ConsoleLastToggleT = t;
        ConsoleLastToggleKind = kind;
    }

    public static string ConsoleToggleReport
    {
        get
        {
            if (ConsoleToggles <= 0) return "tog=0";
            return "tog=" + ConsoleToggles + " last=" + (ConsoleLastToggleKind == 1 ? "open" : "close")
                 + "@" + ConsoleLastToggleT.ToString("0.0") + "s";
        }
    }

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
        try { lines.Add("dig " + DigReport + "   ent " + DigEnter + "   fb " + CiDig.Hits + "/" + CiDig.Misses + " rr " + CiDig.Rerouted + " " + CiDig.Last); } catch { }
        try { lines.Add("atk " + AtkReport); } catch { }
        try { lines.Add("hit " + AtkHitReport); } catch { }
        try { lines.Add("console " + ConsoleReport + "   " + ConsoleToggleReport); } catch { }
        try { lines.Add(RadLine()); } catch { }
        try { lines.Add("cargo " + CargoReport); } catch { }
        try { lines.Add(GapLine()); } catch { }
        try { lines.Add(PlyColLine()); } catch { }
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
