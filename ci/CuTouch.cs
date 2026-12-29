using System.Collections.Generic;
using UnityEngine;

// 安卓触屏层：左下四方向键（左/右/蹲/上）+ 右下动作键，全部圆形，可拖动改位置并保存。
// 不依赖 EventSystem/UIToolkit，直接读 Input.touches 自己判命中，OnGUI 自绘。
//
// r131：只"进游戏后才活"（主菜单/设置/暂停/读图不画也不吃输入），进场 0.8 秒淡入；
//       按键状态写进 CuKeys，游戏里所有 Input.GetKey* 都从这里读；
//       按下时记归属手指，手指从旁边滑进按钮不再算按下。
// r132：设置→控制→「触屏按键布局」进编辑态（暂停中也能画）：点阵网格 + 全部键位高亮，
//       拖动移位，按住 0.5 秒后左右滑动改直径，底部 保存 / 重置默认 / 返回。
[DefaultExecutionOrder(-10000)]
public class CuTouch : MonoBehaviour
{
    private static CuTouch inst;
    public static bool Enabled = true;
    public static bool EditMode = false;
    public static bool UseCircle = true;
    public static Vector2 Stick = Vector2.zero;
    // 光标位置（屏幕坐标，左下原点）：只由"没按在虚拟键上的手指"更新，按着按键时保持不动
    public static Vector2 Aim = Vector2.zero;
    private static bool aimInit = false;
    // 存档内光标是"拖动式"：按下记锚点，之后跟手指走相对位移，按下瞬间不跳到手指上
    private int aimFinger = -1;
    private Vector2 aimAnchor;
    private Vector2 aimBase;

    private const float SIZE_MIN = 0.030f;
    private const float SIZE_MAX = 0.115f;

    private class Btn
    {
        public string act;
        public string label;
        public Vector2 pos;
        public float size;
        public int mode;   // 0=按住型（手指按着才算按） 1=开关型（点一下锁住，再点一下松开）
    }

    private static readonly Btn[] defs = new Btn[]
    {
        // 十字方向：左 / 右 / 上 / 蹲(down)
        new Btn { act = "left",            label = "左", pos = new Vector2(0.055f, 0.720f), size = 0.058f },
        new Btn { act = "right",           label = "右", pos = new Vector2(0.205f, 0.720f), size = 0.058f },
        new Btn { act = "up",              label = "上", pos = new Vector2(0.130f, 0.635f), size = 0.058f },
        new Btn { act = "down",            label = "蹲", pos = new Vector2(0.130f, 0.805f), size = 0.058f },
        // 动作
        new Btn { act = "jump",            label = "跳", pos = new Vector2(0.900f, 0.620f), size = 0.065f },
        new Btn { act = "attack",          label = "攻", pos = new Vector2(0.965f, 0.740f), size = 0.062f },
        new Btn { act = "iteminteract",    label = "交", pos = new Vector2(0.820f, 0.745f), size = 0.058f },
        new Btn { act = "switchhands",     label = "换", pos = new Vector2(0.905f, 0.855f), size = 0.052f },
        new Btn { act = "toggleinventory", label = "包", pos = new Vector2(0.780f, 0.620f), size = 0.052f },
    };

    private static readonly Vector2[] defPos = new Vector2[defs.Length];
    private static readonly float[] defSize = new float[defs.Length];
    private static bool defsCaptured = false;

    private static readonly Dictionary<string, bool> heldMap = new Dictionary<string, bool>();
    private static readonly Dictionary<string, float> downMap = new Dictionary<string, float>();
    private static readonly Dictionary<string, bool> latchMap = new Dictionary<string, bool>();
    private readonly Dictionary<int, int> owner = new Dictionary<int, int>();

    private static Texture2D circleTex;
    private static Texture2D whiteTex;
    private static float appear;

    // 编辑态手势
    private int pressFinger = -1;
    private int activeBtn = -1;
    private Vector2 pressGp;
    private Vector2 pressPos0;
    private float pressSize0;
    private float pressT;
    private bool moved;
    private bool scaling;
    private int barFinger = -1;
    private int barHit = -1;

    // 进存档了（世界存在、不在生成/过场、相机在）——"能不能用触屏键"的硬条件
    public static bool WorldReady
    {
        get
        {
            WorldGeneration w = WorldGeneration.world;
            if (w == null || !w.worldExists || w.generatingWorld) return false;
            if (w.cutsceneActive) return false;
            if (PlayerCamera.main == null) return false;
            return true;
        }
    }

    // 真正在玩：没有暂停、没开设置页
    public static bool InGame
    {
        get
        {
            if (!WorldReady) return false;
            if (PauseHandler.paused) return false;
            if (SettingsMenu.instance != null) return false;
            return true;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (inst != null) return;
        CaptureDefaults();
        GameObject go = new GameObject("CuTouch");
        Object.DontDestroyOnLoad(go);
        inst = go.AddComponent<CuTouch>();
        LoadLayout();
    }

    private static void CaptureDefaults()
    {
        if (defsCaptured) return;
        for (int i = 0; i < defs.Length; i++)
        {
            defPos[i] = defs[i].pos;
            defSize[i] = defs[i].size;
        }
        defsCaptured = true;
    }

    private static void LoadLayout()
    {
        CaptureDefaults();
        for (int i = 0; i < defs.Length; i++)
        {
            defs[i].pos.x = PlayerPrefs.GetFloat("cutouch." + defs[i].act + ".x", defPos[i].x);
            defs[i].pos.y = PlayerPrefs.GetFloat("cutouch." + defs[i].act + ".y", defPos[i].y);
            defs[i].size = PlayerPrefs.GetFloat("cutouch." + defs[i].act + ".s", defSize[i]);
            defs[i].size = Mathf.Clamp(defs[i].size, SIZE_MIN, SIZE_MAX);
            defs[i].mode = PlayerPrefs.GetInt("cutouch." + defs[i].act + ".m", 0);
        }
    }

    public static void SaveLayout()
    {
        CaptureDefaults();
        for (int i = 0; i < defs.Length; i++)
        {
            PlayerPrefs.SetFloat("cutouch." + defs[i].act + ".x", defs[i].pos.x);
            PlayerPrefs.SetFloat("cutouch." + defs[i].act + ".y", defs[i].pos.y);
            PlayerPrefs.SetFloat("cutouch." + defs[i].act + ".s", defs[i].size);
            PlayerPrefs.SetInt("cutouch." + defs[i].act + ".m", defs[i].mode);
        }
        PlayerPrefs.Save();
    }

    public static void ResetLayout()
    {
        CaptureDefaults();
        for (int i = 0; i < defs.Length; i++)
        {
            defs[i].pos = defPos[i];
            defs[i].size = defSize[i];
            // 重置只回位置和大小，开关/按住类型属于用法偏好，保留
        }
        SaveLayout();
    }

    // 进编辑态：暂停中也要能画，所以不看 InGame
    public static void BeginEdit()
    {
        if (!WorldReady) return;
        LoadLayout();
        EditMode = true;
        appear = 1f;
        if (inst != null) inst.ResetGesture();
    }

    private void ResetGesture()
    {
        aimFinger = -1;
        pressFinger = -1;
        activeBtn = -1;
        barFinger = -1;
        barHit = -1;
        moved = false;
        scaling = false;
        owner.Clear();
        ReleaseAll();
    }

    // 设置页「触屏按键布局」那一行点了：先进编辑态，再把设置页关掉。
    // 设置页是从暂停菜单开的，所以退出编辑时 EndEdit 会把暂停解除、回到游戏。
    public static void OpenFromSettings()
    {
        if (!WorldReady) return;
        BeginEdit();
        if (SettingsMenu.instance != null) SettingsMenu.instance.Close();
    }

    public static void EndEdit(bool save)
    {
        EditMode = false;
        if (save) SaveLayout();
        else LoadLayout();
        if (inst != null) inst.ResetGesture();
        if (PauseHandler.main != null && PauseHandler.main.isPaused) PauseHandler.TogglePause();
    }

    public static bool Held(string act)
    {
        if (!Enabled) return false;
        bool v;
        return heldMap.TryGetValue(act, out v) && v;
    }

    public static bool Down(string act)
    {
        if (!Enabled) return false;
        float t;
        return downMap.TryGetValue(act, out t) && Time.unscaledTime - t < 0.15f;
    }

    // 特殊动作：不在 25 个 KeyBinds 里的东西
    private const string ACT_SPEED = "cyclespeed";   // 1x -> 5x -> 20x -> 1x（标签跟着当前速度变成 > / >> / >>>）

    private static KeyCode KeyOf(string act)
    {
        if (act.StartsWith("raw:"))
        {
            KeyCode k;
            if (System.Enum.TryParse<KeyCode>(act.Substring(4), out k)) return k;
            return KeyCode.None;
        }
        if (act == ACT_SPEED) return KeyCode.None;
        return KeyBinds.GetBind(act);
    }

    // 一秒内改速度走原版同一个入口 SetTimeScale，标签直接读 curTimeScale，不用自己记状态
    private static void CycleSpeed()
    {
        PlayerCamera pc = PlayerCamera.main;
        if (pc == null) return;
        PlayerCamera.SpeedType next;
        if (pc.curTimeScale == PlayerCamera.SpeedType.Normal) next = PlayerCamera.SpeedType.Fast;
        else if (pc.curTimeScale == PlayerCamera.SpeedType.Fast) next = PlayerCamera.SpeedType.SuperFast;
        else next = PlayerCamera.SpeedType.Normal;
        pc.SetTimeScale(next);
    }

    private static string LabelOf(Btn b)
    {
        if (b.act == ACT_SPEED)
        {
            PlayerCamera pc = PlayerCamera.main;
            if (pc != null && pc.curTimeScale == PlayerCamera.SpeedType.Fast) return ">>";
            if (pc != null && pc.curTimeScale == PlayerCamera.SpeedType.SuperFast) return ">>>";
            return ">";
        }
        return b.label;
    }

    private static Vector2 ToGui(Vector2 screenPos)
    {
        return new Vector2(screenPos.x, Screen.height - screenPos.y);
    }

    private static Rect BtnRect(Btn b)
    {
        float d = Mathf.Min(Screen.width, Screen.height) * b.size * 2f;
        return new Rect(b.pos.x * Screen.width - d * 0.5f, b.pos.y * Screen.height - d * 0.5f, d, d);
    }

    private static Rect GearRect()
    {
        float d = Mathf.Min(Screen.width, Screen.height) * 0.085f;
        return new Rect(Screen.width - d - 8f, 8f, d, d);
    }

    private static Rect BarRect(int i)
    {
        float w = Mathf.Min(Screen.width * 0.21f, 460f);
        float h = Mathf.Min(Screen.height * 0.11f, 130f);
        float gap = w * 0.08f;
        float total = w * 3f + gap * 2f;
        float x0 = (Screen.width - total) * 0.5f;
        return new Rect(x0 + i * (w + gap), Screen.height - h - h * 0.35f, w, h);
    }

    private static Texture2D CircleTex()
    {
        if (circleTex != null) return circleTex;
        int s = 96;
        circleTex = new Texture2D(s, s, TextureFormat.RGBA32, false);
        circleTex.hideFlags = HideFlags.HideAndDontSave;
        float r = s * 0.5f;
        for (int y = 0; y < s; y++)
        {
            for (int x = 0; x < s; x++)
            {
                float dx = (x + 0.5f - r) / r;
                float dy = (y + 0.5f - r) / r;
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                // 88% 处压一圈细边，边缘更清楚
                float ring = (d > 0.86f && d < 0.94f) ? 1.35f : 1f;
                float a = Mathf.Clamp01((1f - d) * 6f) * ring;
                circleTex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
        }
        circleTex.Apply();
        return circleTex;
    }

    private static Texture2D WhiteTex()
    {
        if (whiteTex != null) return whiteTex;
        whiteTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
        whiteTex.hideFlags = HideFlags.HideAndDontSave;
        whiteTex.SetPixel(0, 0, Color.white);
        whiteTex.Apply();
        return whiteTex;
    }

    private void ReleaseAll()
    {
        latchMap.Clear();
        for (int i = 0; i < defs.Length; i++) heldMap[defs[i].act] = false;
        owner.Clear();
        CuKeys.ClearAll();
    }

    // ---------------------------------------------------------------- 播放态

    private void Update()
    {
        CuKeys.BeginFrame();

        if (!Enabled)
        {
            ReleaseAll();
            appear = 0f;
            return;
        }

        if (EditMode)
        {
            appear = 1f;
            ReleaseAll();
            HandleEditInput();
            return;
        }

        if (!WorldReady)
        {
            ReleaseAll();
            appear = 0f;
            aimInit = false;   // 下次进场重新对准光标，别用上一局的残留位置
            return;
        }
        appear = Mathf.Min(1f, appear + Time.unscaledDeltaTime / 0.8f);
        if (!aimInit) { Aim = Input.mousePosition; aimInit = true; }

        for (int i = 0; i < defs.Length; i++) heldMap[defs[i].act] = false;

        bool hasTouch = Input.touchCount > 0;
        int n = hasTouch ? Input.touchCount : 0;
        if (!hasTouch && (Input.GetMouseButton(0) || Input.GetMouseButtonDown(0))) n = 1;

        for (int i = 0; i < n; i++)
        {
            Vector2 gp; int fid; bool phaseDown, phaseHold, phaseUp;
            if (!ReadTouch(hasTouch, i, out gp, out fid, out phaseDown, out phaseHold, out phaseUp)) continue;

            // 这根手指没落在任何虚拟键上 -> 它是在拖光标（相对拖动，不是指哪跳哪）
            bool onButton = false;
            for (int b = 0; b < defs.Length; b++)
            {
                if (BtnRect(defs[b]).Contains(gp)) { onButton = true; break; }
            }
            if (!onButton)
            {
                if (phaseDown && aimFinger == -1)
                {
                    aimFinger = fid;
                    aimAnchor = gp;
                    aimBase = Aim;
                }
                else if (fid == aimFinger && (phaseHold || phaseUp))
                {
                    Vector2 d = gp - aimAnchor;
                    Aim = new Vector2(
                        Mathf.Clamp(aimBase.x + d.x, 0f, Screen.width),
                        Mathf.Clamp(aimBase.y - d.y, 0f, Screen.height));   // gp 的 y 朝下，屏幕坐标朝上
                    if (phaseUp) aimFinger = -1;
                }
                else if (phaseUp && fid == aimFinger)
                {
                    aimFinger = -1;
                }
            }
            else if (phaseUp && fid == aimFinger)
            {
                aimFinger = -1;
            }

            if (phaseDown)
            {
                for (int b = 0; b < defs.Length; b++)
                {
                    if (BtnRect(defs[b]).Contains(gp))
                    {
                        if (defs[b].act == ACT_SPEED)
                        {
                            CycleSpeed();
                        }
                        else if (defs[b].mode == 1)
                        {
                            // 开关型：点一下翻转，手指抬起后仍然保持
                            bool cur;
                            latchMap.TryGetValue(defs[b].act, out cur);
                            latchMap[defs[b].act] = !cur;
                            if (!cur) downMap[defs[b].act] = Time.unscaledTime;
                        }
                        else
                        {
                            owner[fid] = b;
                        }
                        break;
                    }
                }
            }
            else if (phaseHold || phaseUp)
            {
                int b;
                if (owner.TryGetValue(fid, out b) && b >= 0 && b < defs.Length) heldMap[defs[b].act] = true;
                if (phaseUp) owner.Remove(fid);
            }
        }

        for (int i = 0; i < defs.Length; i++)
        {
            Btn b = defs[i];
            if (b.act == ACT_SPEED) continue;
            if (b.mode == 1)
            {
                bool lat;
                heldMap[b.act] = latchMap.TryGetValue(b.act, out lat) && lat;
            }
            bool now = heldMap[b.act];
            KeyCode k = KeyOf(b.act);
            bool prev = CuKeys.GetKeyRaw(k);
            if (now && !prev) CuKeys.Press(k);
            else if (!now && prev) CuKeys.Release(k);
        }
    }

    private bool ReadTouch(bool hasTouch, int i, out Vector2 gp, out int fid, out bool phaseDown, out bool phaseHold, out bool phaseUp)
    {
        Vector2 raw;
        if (hasTouch)
        {
            Touch t = Input.GetTouch(i);
            raw = t.position;
            fid = t.fingerId;
            phaseDown = t.phase == TouchPhase.Began;
            phaseHold = t.phase == TouchPhase.Moved || t.phase == TouchPhase.Stationary;
            phaseUp = t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled;
        }
        else
        {
            raw = Input.mousePosition;
            fid = -99;
            phaseDown = Input.GetMouseButtonDown(0);
            phaseHold = Input.GetMouseButton(0);
            phaseUp = Input.GetMouseButtonUp(0);
        }
        gp = ToGui(raw);
        return true;
    }

    // ---------------------------------------------------------------- 编辑态

    private void HandleEditInput()
    {
        bool hasTouch = Input.touchCount > 0;
        int n = hasTouch ? Input.touchCount : 0;
        if (!hasTouch && (Input.GetMouseButton(0) || Input.GetMouseButtonDown(0) || Input.GetMouseButtonUp(0))) n = 1;

        for (int i = 0; i < n; i++)
        {
            Vector2 gp; int fid; bool phaseDown, phaseHold, phaseUp;
            if (!ReadTouch(hasTouch, i, out gp, out fid, out phaseDown, out phaseHold, out phaseUp)) continue;

            if (phaseDown)
            {
                barHit = -1;
                for (int b = 0; b < 3; b++)
                {
                    if (BarRect(b).Contains(gp)) { barFinger = fid; barHit = b; break; }
                }
                if (barHit >= 0) continue;

                for (int b = 0; b < defs.Length; b++)
                {
                    if (BtnRect(defs[b]).Contains(gp))
                    {
                        pressFinger = fid;
                        activeBtn = b;
                        pressGp = gp;
                        pressPos0 = defs[b].pos;
                        pressSize0 = defs[b].size;
                        pressT = Time.unscaledTime;
                        moved = false;
                        scaling = false;
                        break;
                    }
                }
                continue;
            }

            if (phaseHold || phaseUp)
            {
                if (barFinger == fid && barHit >= 0)
                {
                    if (phaseUp)
                    {
                        int hit = barHit;
                        barFinger = -1;
                        barHit = -1;
                        FireBar(hit);
                    }
                    continue;
                }

                if (pressFinger == fid && activeBtn >= 0)
                {
                    Btn b = defs[activeBtn];
                    Vector2 d = gp - pressGp;
                    float md = Mathf.Min(Screen.width, Screen.height);

                    if (!scaling)
                    {
                        if (!moved && d.magnitude > md * 0.014f) moved = true;
                        if (!moved && Time.unscaledTime - pressT > 0.5f) scaling = true;
                        if (moved)
                        {
                            b.pos = new Vector2(
                                Mathf.Clamp01(pressPos0.x + d.x / Screen.width),
                                Mathf.Clamp01(pressPos0.y + d.y / Screen.height));
                        }
                    }
                    if (scaling)
                    {
                        b.size = Mathf.Clamp(pressSize0 + d.x / (md * 3.2f), SIZE_MIN, SIZE_MAX);
                    }

                    if (phaseUp)
                    {
                        pressFinger = -1;
                        activeBtn = -1;
                        moved = false;
                        scaling = false;
                        SaveLayout();
                    }
                }
            }
        }
    }

    private void FireBar(int hit)
    {
        if (hit == 0) EndEdit(true);
        else if (hit == 1) ResetLayout();
        else EndEdit(false);
    }

    private void OnGUI()
    {
        if (!Enabled) return;
        if (EditMode) DrawEdit();
        else DrawPlay();
    }

    private void DrawPlay()
    {
        if (!InGame || appear <= 0.01f) return;
        GUIStyle st = LabelStyle(0.026f);
        Texture2D ct = CircleTex();

        for (int i = 0; i < defs.Length; i++)
        {
            Rect r = BtnRect(defs[i]);
            bool h = Held(defs[i].act);
            float a = h ? 0.62f : 0.24f;
            GUI.color = new Color(1f, 1f, 1f, a * appear);
            if (UseCircle) GUI.DrawTexture(r, ct, ScaleMode.StretchToFill, true);
            else GUI.Box(r, GUIContent.none);
            GUI.color = new Color(1f, 1f, 1f, appear);
            GUI.Label(r, LabelOf(defs[i]), st);
        }

        // 准心：证明光标停在你指的地方，没被按键拽走
        Vector2 cg = new Vector2(Aim.x, Screen.height - Aim.y);
        Texture2D wt = WhiteTex();
        GUI.color = new Color(1f, 1f, 1f, 0.75f * appear);
        GUI.DrawTexture(new Rect(cg.x - 12f, cg.y - 1f, 24f, 2f), wt);
        GUI.DrawTexture(new Rect(cg.x - 1f, cg.y - 12f, 2f, 24f), wt);
        GUI.color = Color.white;
    }

    private GUIStyle LabelStyle(float h)
    {
        GUIStyle st = new GUIStyle(GUI.skin.label);
        st.alignment = TextAnchor.MiddleCenter;
        st.fontSize = Mathf.RoundToInt(Mathf.Min(Screen.width, Screen.height) * h);
        st.normal.textColor = Color.white;
        st.fontStyle = FontStyle.Bold;
        return st;
    }

    private void DrawEdit()
    {
        Texture2D wt = WhiteTex();
        Texture2D ct = CircleTex();
        GUIStyle st = LabelStyle(0.026f);
        GUIStyle small = LabelStyle(0.020f);

        // 半透明黑底：挡住底下的游戏画面细节，但还能看见世界轮廓
        GUI.color = new Color(0f, 0f, 0f, 0.62f);
        GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), wt, ScaleMode.StretchToFill, true);

        // 点阵网格：短边 1/12 一格
        float cell = Mathf.Min(Screen.width, Screen.height) / 12f;
        GUI.color = new Color(1f, 1f, 1f, 0.09f);
        for (float x = cell; x < Screen.width; x += cell) GUI.DrawTexture(new Rect(x, 0f, 1f, Screen.height), wt);
        for (float y = cell; y < Screen.height; y += cell) GUI.DrawTexture(new Rect(0f, y, Screen.width, 1f), wt);

        // 键位
        for (int i = 0; i < defs.Length; i++)
        {
            Rect r = BtnRect(defs[i]);
            bool act = (i == activeBtn);
            GUI.color = new Color(1f, 1f, 1f, 0.85f);
            if (UseCircle) GUI.DrawTexture(r, ct, ScaleMode.StretchToFill, true);
            else GUI.Box(r, GUIContent.none);
            if (act)
            {
                GUI.color = new Color(1f, 0.85f, 0.2f, 0.9f);
                GUI.DrawTexture(new Rect(r.x - 3f, r.y - 3f, r.width + 6f, 6f), wt);
                GUI.DrawTexture(new Rect(r.x - 3f, r.y + r.height - 3f, r.width + 6f, 6f), wt);
                GUI.DrawTexture(new Rect(r.x - 3f, r.y - 3f, 6f, r.height + 6f), wt);
                GUI.DrawTexture(new Rect(r.x + r.width - 3f, r.y - 3f, 6f, r.height + 6f), wt);
            }
            GUI.color = Color.white;
            GUI.Label(r, LabelOf(defs[i]), st);
        }

        // 顶部提示
        GUI.color = new Color(1f, 0.85f, 0.2f, 0.95f);
        string tip;
        if (scaling && activeBtn >= 0)
            tip = "键位调整：左右滑动改大小  直径 " + Mathf.RoundToInt(defs[activeBtn].size * 200f) + "%";
        else if (moved && activeBtn >= 0)
            tip = "键位调整：拖动移位，松手自动保存";
        else
            tip = "拖动移位 · 按住 0.5 秒后左右滑动改大小 · 底部可保存/重置/返回";
        GUI.Label(new Rect(0f, Screen.height * 0.04f, Screen.width, 80f), tip, small);

        // 底部条
        string[] names = new string[] { "保存", "重置默认", "返回" };
        for (int b = 0; b < 3; b++)
        {
            Rect r = BarRect(b);
            GUI.color = new Color(1f, 1f, 1f, 0.16f);
            GUI.DrawTexture(r, wt, ScaleMode.StretchToFill, true);
            GUI.color = new Color(1f, 1f, 1f, 0.85f);
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, 3f), wt);
            GUI.DrawTexture(new Rect(r.x, r.y + r.height - 3f, r.width, 3f), wt);
            GUI.DrawTexture(new Rect(r.x, r.y, 3f, r.height), wt);
            GUI.DrawTexture(new Rect(r.x + r.width - 3f, r.y, 3f, r.height), wt);
            GUI.color = Color.white;
            GUI.Label(r, names[b], st);
        }
        GUI.color = Color.white;
    }
}
