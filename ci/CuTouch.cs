using System.Collections.Generic;
using UnityEngine;

// 安卓触屏层：左下四方向键（左/右/蹲/上）+ 右下动作键，全部圆形，可拖动改位置并保存。
// 不依赖 EventSystem/UIToolkit，直接读 Input.touches 自己判命中，OnGUI 自绘。
//
// r131 起两件事变了：
// 1) 只"进游戏后才活"：主菜单/设置/暂停/读图时整层不画也不吃输入（防误触），
//    进场后 0.8 秒淡入（"慢慢显现"）。
// 2) 按键状态写进 CuKeys 转发层：游戏里所有 Input.GetKey* 都被改成读 CuKeys，
//    于是 25 个 KeyBinds 动作（制作/医疗/拉栓/弹匣…）任意一处调用点都能被虚拟键触发。
// 3) 按下时记归属手指：手指从旁边滑进按钮不再算按下（原来的滑入误触源）。
[DefaultExecutionOrder(-10000)]
public class CuTouch : MonoBehaviour
{
    private static CuTouch inst;
    public static bool Enabled = true;
    public static bool EditMode = false;
    public static bool UseCircle = true;
    public static Vector2 Stick = Vector2.zero;

    private class Btn
    {
        public string act;
        public string label;
        public Vector2 pos;
        public float size;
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

    private static readonly Dictionary<string, bool> heldMap = new Dictionary<string, bool>();
    private static readonly Dictionary<string, float> downMap = new Dictionary<string, float>();
    private readonly Dictionary<int, int> owner = new Dictionary<int, int>();

    private int dragFinger = -1;
    private int dragBtn = -1;
    private static Texture2D circleTex;
    private static float appear;

    // 只在这一层为真时虚拟键才活：有存档、世界已生成、不在过场、没开暂停/设置
    public static bool InGame
    {
        get
        {
            WorldGeneration w = WorldGeneration.world;
            if (w == null || !w.worldExists || w.generatingWorld) return false;
            if (w.cutsceneActive) return false;
            if (PauseHandler.paused) return false;
            if (SettingsMenu.instance != null) return false;
            if (PlayerCamera.main == null) return false;
            return true;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (inst != null) return;
        GameObject go = new GameObject("CuTouch");
        Object.DontDestroyOnLoad(go);
        inst = go.AddComponent<CuTouch>();
        LoadLayout();
    }

    private static void LoadLayout()
    {
        for (int i = 0; i < defs.Length; i++)
        {
            defs[i].pos.x = PlayerPrefs.GetFloat("cutouch." + defs[i].act + ".x", defs[i].pos.x);
            defs[i].pos.y = PlayerPrefs.GetFloat("cutouch." + defs[i].act + ".y", defs[i].pos.y);
        }
    }

    public static void SaveLayout()
    {
        for (int i = 0; i < defs.Length; i++)
        {
            PlayerPrefs.SetFloat("cutouch." + defs[i].act + ".x", defs[i].pos.x);
            PlayerPrefs.SetFloat("cutouch." + defs[i].act + ".y", defs[i].pos.y);
        }
        PlayerPrefs.Save();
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

    // 动作 -> 当前键位（跟着玩家在设置里改的键走）
    private static KeyCode KeyOf(string act)
    {
        return KeyBinds.GetBind(act);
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
                float ring = d > 0.80f ? 1.25f : 1f;
                float a = Mathf.Clamp01((1f - d) * 6f) * ring;
                circleTex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
        }
        circleTex.Apply();
        return circleTex;
    }

    private void ReleaseAll()
    {
        for (int i = 0; i < defs.Length; i++) heldMap[defs[i].act] = false;
        owner.Clear();
        dragFinger = -1;
        dragBtn = -1;
        CuKeys.ClearAll();
    }

    private void Update()
    {
        CuKeys.BeginFrame();

        if (!Enabled || !InGame)
        {
            ReleaseAll();
            appear = 0f;
            return;
        }
        appear = Mathf.Min(1f, appear + Time.unscaledDeltaTime / 0.8f);

        for (int i = 0; i < defs.Length; i++) heldMap[defs[i].act] = false;

        bool hasTouch = Input.touchCount > 0;
        int n = hasTouch ? Input.touchCount : 0;
        if (!hasTouch && (Input.GetMouseButton(0) || Input.GetMouseButtonDown(0))) n = 1;

        for (int i = 0; i < n; i++)
        {
            Vector2 raw; int fid; bool phaseDown, phaseHold, phaseUp;
            if (hasTouch)
            {
                Touch t = Input.GetTouch(i);
                raw = t.position; fid = t.fingerId;
                phaseDown = t.phase == TouchPhase.Began;
                phaseHold = t.phase == TouchPhase.Moved || t.phase == TouchPhase.Stationary;
                phaseUp = t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled;
            }
            else
            {
                raw = Input.mousePosition; fid = -99;
                phaseDown = Input.GetMouseButtonDown(0);
                phaseHold = Input.GetMouseButton(0);
                phaseUp = Input.GetMouseButtonUp(0);
            }
            Vector2 gp = ToGui(raw);

            if (phaseDown && GearRect().Contains(gp))
            {
                EditMode = !EditMode;
                if (!EditMode) SaveLayout();
                continue;
            }

            if (EditMode)
            {
                if (phaseDown)
                {
                    for (int b = 0; b < defs.Length; b++)
                    {
                        if (BtnRect(defs[b]).Contains(gp)) { dragFinger = fid; dragBtn = b; break; }
                    }
                }
                if (dragFinger == fid && dragBtn >= 0 && phaseHold)
                {
                    Vector2 np = new Vector2(gp.x / Screen.width, gp.y / Screen.height);
                    defs[dragBtn].pos = Vector2.Lerp(defs[dragBtn].pos, np, 0.5f);
                }
                if (phaseUp && dragFinger == fid) { dragFinger = -1; dragBtn = -1; SaveLayout(); }
                continue;
            }

            // 按下那一刻决定归属：之后这根手指不管滑到哪儿都只按着那一个键
            if (phaseDown)
            {
                for (int b = 0; b < defs.Length; b++)
                {
                    if (BtnRect(defs[b]).Contains(gp))
                    {
                        owner[fid] = b;
                        heldMap[defs[b].act] = true;
                        downMap[defs[b].act] = Time.unscaledTime;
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

        // 把本帧的按下状态写进 CuKeys（游戏侧所有 Input.GetKey* 都从这里读）
        for (int i = 0; i < defs.Length; i++)
        {
            Btn b = defs[i];
            bool now = heldMap[b.act];
            KeyCode k = KeyOf(b.act);
            bool prev = CuKeys.GetKeyRaw(k);
            if (now && !prev) { CuKeys.Press(k); }
            else if (!now && prev) { CuKeys.Release(k); }
        }
    }

    private void OnGUI()
    {
        if (!Enabled || !InGame || appear <= 0.01f) return;
        GUIStyle st = new GUIStyle(GUI.skin.label);
        st.alignment = TextAnchor.MiddleCenter;
        st.fontSize = Mathf.RoundToInt(Mathf.Min(Screen.width, Screen.height) * 0.026f);
        st.normal.textColor = Color.white;
        st.fontStyle = FontStyle.Bold;

        Texture2D ct = CircleTex();

        for (int i = 0; i < defs.Length; i++)
        {
            Rect r = BtnRect(defs[i]);
            bool h = Held(defs[i].act);
            float a = EditMode ? 0.45f : (h ? 0.62f : 0.24f);
            GUI.color = new Color(1f, 1f, 1f, a * appear);
            if (UseCircle) GUI.DrawTexture(r, ct, ScaleMode.StretchToFill, true);
            else GUI.Box(r, GUIContent.none);
            GUI.color = new Color(1f, 1f, 1f, (EditMode ? 0.8f : 1f) * appear);
            GUI.Label(r, defs[i].label, st);
        }

        if (EditMode)
        {
            GUI.color = new Color(1f, 0.85f, 0.2f, 0.95f * appear);
            GUI.Label(new Rect(0f, 8f, Screen.width, 44f), "键位编辑：拖动任意键调整位置，松手自动保存", st);
        }

        Rect gr = GearRect();
        GUI.color = new Color(1f, 1f, 1f, (EditMode ? 0.85f : 0.35f) * appear);
        GUI.DrawTexture(gr, ct, ScaleMode.StretchToFill, true);
        GUI.color = new Color(1f, 1f, 1f, appear);
        GUI.Label(gr, "键", st);
        GUI.color = Color.white;
    }
}
