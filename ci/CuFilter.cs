// CuFilter.cs —— 游戏内滤镜面板（三指同按 0.8s 呼出 / 收起）
//
// 为什么要有这东西：
//   反导出工程里 URP 的 Volume 后处理全部只剩 AssetRipper 的空壳 shader，
//   原版的全局压暗、径向暗角、颗粒、色调映射一律丢失 —— 实测同版本原版
//   （XiaoQ 1.0.2）中心亮度 62、地面 27，我们直出是 100 / 65，亮了 1.6~2.4 倍，
//   而且完全没有暗角，所以看着又平又亮、没有颗粒。
//   与其在 CI 里一轮一轮猜参数，这里把效果做成游戏内可调，自己拉到自己满意。
//
// 效果写在 SH_SPRITE 里（fix_render.py），只作用于世界的 SpriteRenderer / Tilemap，
// UI 走 Unity 内置 UI/Default，不受影响 —— 和原版一致（原版 UI 也没被压暗）。
using UnityEngine;
using UnityEngine.SceneManagement;

public class CuFilter : MonoBehaviour
{
    public static CuFilter Instance;

    const string PP = "cu_flt_";

    // ---- 当前参数（会被写进 shader 全局 uniform）----
    public static float Bright = 0.82f;   // 全局亮度
    public static float Vig = 1.6f;       // 径向暗角强度（越大暗得越狠、收得越紧）
    public static float Grain = 0.12f;    // 颗粒幅度
    public static float Contrast = 1.0f;  // 对比度
    public static float Sat = 1.0f;       // 饱和度
    public static float Warm = 0.0f;      // 色温 -1 冷 / +1 暖
    public static bool Enabled = false;    // 默认关：先让 URP 自己的后处理出效果，不够再手动开这层

    bool show;
    float held = -1f;
    bool dirty = true;

    // ---- 预设 ----
    struct Preset
    {
        public string name;
        public float b, v, g, c, s, w;
        public Preset(string n, float b, float v, float g, float c, float s, float w)
        { name = n; this.b = b; this.v = v; this.g = g; this.c = c; this.s = s; this.w = w; }
    }
    static readonly Preset[] Presets = new Preset[]
    {
        // 按 XiaoQ 1.0.2 实机截图量化反推的一组起点
        new Preset("XIAOQ-LIKE", 0.82f, 1.6f, 0.10f, 1.00f, 1.00f, 0.00f),
        // 原版直出（不做任何处理），用来对比"我们到底差了多少"
        new Preset("VANILLA",     1.00f, 0.0f, 0.00f, 1.00f, 1.00f, 0.00f),
        // 更狠的暗场，接近原版地下的观感
        new Preset("DARK",        0.45f, 3.6f, 0.16f, 1.08f, 0.92f, -0.15f),
        // 偏亮偏灰，6.6.0 那种观感
        new Preset("BRIGHT",      0.92f, 1.2f, 0.06f, 0.96f, 0.88f, 0.06f),
    };

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Boot()
    {
        LoadPrefs();
        Push(false);                             // 先关掉，等确认进的是游戏世界再开，避免主菜单被暗角压暗
        GameObject go = new GameObject("CuFilter");
        Object.DontDestroyOnLoad(go);
        Instance = go.AddComponent<CuFilter>();
    }

    static bool _lastOn;

    static void LoadPrefs()
    {
        if (PlayerPrefs.GetInt(PP + "ok", 0) == 0) return;
        Bright   = PlayerPrefs.GetFloat(PP + "b", Bright);
        Vig      = PlayerPrefs.GetFloat(PP + "v", Vig);
        Grain    = PlayerPrefs.GetFloat(PP + "g", Grain);
        Contrast = PlayerPrefs.GetFloat(PP + "c", Contrast);
        Sat      = PlayerPrefs.GetFloat(PP + "s", Sat);
        Warm     = PlayerPrefs.GetFloat(PP + "w", Warm);
        Enabled  = PlayerPrefs.GetInt(PP + "on", 0) != 0;
    }

    static void SavePrefs()
    {
        PlayerPrefs.SetFloat(PP + "b", Bright);
        PlayerPrefs.SetFloat(PP + "v", Vig);
        PlayerPrefs.SetFloat(PP + "g", Grain);
        PlayerPrefs.SetFloat(PP + "c", Contrast);
        PlayerPrefs.SetFloat(PP + "s", Sat);
        PlayerPrefs.SetFloat(PP + "w", Warm);
        PlayerPrefs.SetInt(PP + "on", Enabled ? 1 : 0);
        PlayerPrefs.SetInt(PP + "ok", 1);
        PlayerPrefs.Save();
    }

    static void ResetPrefs()
    {
        Bright = 0.82f; Vig = 1.6f; Grain = 0.12f;
        Contrast = 1.0f; Sat = 1.0f; Warm = 0.0f;
        SavePrefs();
    }

    /// 把当前参数写进 shader 全局 uniform；_CuReady 是"已初始化"标记，
    /// 没置位时 SH_SPRITE 会原样输出，避免这个脚本没编进来时整屏发黑。
    static void Push(bool on)
    {
        Shader.SetGlobalFloat("_CuBright", Bright);
        Shader.SetGlobalFloat("_CuVig", Vig);
        Shader.SetGlobalFloat("_CuGrain", Grain);
        Shader.SetGlobalFloat("_CuContrast", Contrast);
        Shader.SetGlobalFloat("_CuSat", Sat);
        Shader.SetGlobalFloat("_CuWarm", Warm);
        Shader.SetGlobalFloat("_CuReady", on ? 1f : 0f);
        _lastOn = on;
    }

    private void Update()
    {
        if (Input.touchCount >= 3)
        {
            if (held < 0f) held = Time.unscaledTime;
            else if (Time.unscaledTime - held > 0.8f)
            {
                show = !show;
                held = -1f;
            }
        }
        else held = -1f;

        // 只在游戏世界里启用：主菜单（PreGen）是已经验收过的那一版，不要被滤镜改掉
        bool inWorld = Enabled && SceneManager.GetActiveScene().name == "SampleScene";
        if (dirty || inWorld != _lastOn) { Push(inWorld); dirty = false; }
    }

    private void OnGUI()
    {
        if (!show) return;

        int fs = Mathf.Max(10, Mathf.RoundToInt(Screen.height / 74f));
        GUIStyle st = new GUIStyle(GUI.skin.label);
        st.fontSize = fs;
        st.richText = true;
        st.wordWrap = true;

        float w = Screen.width * 0.72f;
        float h = Screen.height * 0.86f;
        float x = (Screen.width - w) * 0.5f;
        float y = (Screen.height - h) * 0.5f;

        GUI.color = new Color(0f, 0f, 0f, 0.9f);
        GUI.DrawTexture(new Rect(x, y, w, h), Texture2D.whiteTexture);
        GUI.color = Color.white;

        GUILayout.BeginArea(new Rect(x + fs, y + fs, w - fs * 2f, h - fs * 2f));
        GUILayout.Label("<b>FILTER</b>   enabled=" + (Enabled ? "ON" : "OFF") + "   3-finger 0.8s to close", st);
        if (GUILayout.Button(Enabled ? "TURN OFF (use URP as-is)" : "TURN ON (add manual tone layer)", GUILayout.Height(fs * 2.2f)))
        {
            Enabled = !Enabled;
            dirty = true;
        }
        GUILayout.Space(fs * 0.4f);

        Bright   = Slider("BRIGHT", Bright, 0.10f, 1.60f, st, fs);
        Vig      = Slider("VIGNETTE", Vig, 0.0f, 5.0f, st, fs);
        Grain    = Slider("GRAIN", Grain, 0.0f, 0.40f, st, fs);
        Contrast = Slider("CONTRAST", Contrast, 0.50f, 2.00f, st, fs);
        Sat      = Slider("SATURATION", Sat, 0.0f, 2.00f, st, fs);
        Warm     = Slider("WARMTH", Warm, -1.0f, 1.0f, st, fs);

        GUILayout.Space(fs * 0.5f);
        GUILayout.BeginHorizontal();
        for (int i = 0; i < Presets.Length; i++)
        {
            if (GUILayout.Button(Presets[i].name, GUILayout.Height(fs * 2.2f)))
            {
                Bright = Presets[i].b; Vig = Presets[i].v; Grain = Presets[i].g;
                Contrast = Presets[i].c; Sat = Presets[i].s; Warm = Presets[i].w;
            }
        }
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("SAVE", GUILayout.Height(fs * 2.0f)))
        {
            SavePrefs();
        }
        if (GUILayout.Button("RESET", GUILayout.Height(fs * 2.0f)))
        {
            ResetPrefs();
        }
        GUILayout.EndHorizontal();

        GUILayout.Space(fs * 0.4f);
        GUILayout.Label("now:  b=" + Bright.ToString("0.00")
                        + "  vig=" + Vig.ToString("0.00")
                        + "  grain=" + Grain.ToString("0.00")
                        + "  con=" + Contrast.ToString("0.00")
                        + "  sat=" + Sat.ToString("0.00")
                        + "  warm=" + Warm.ToString("0.00"), st);
        GUILayout.Label("SAVE 才会记住；RESET 回 XiaoQ 那组起点。这行数值可以直接报给我，我烧成默认。", st);

        GUILayout.EndArea();

        // 拖完立刻生效（OnGUI 每帧多次调用，这里统一推一次，幂等）
        Push(_lastOn);
        dirty = false;
    }

    static float Slider(string label, float val, float lo, float hi, GUIStyle st, int fs)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(label + "  " + val.ToString("0.00"), st, GUILayout.Width(fs * 9.5f));
        float nv = GUILayout.HorizontalSlider(val, lo, hi, GUILayout.Height(fs * 2.0f));
        GUILayout.EndHorizontal();
        return nv;
    }
}
