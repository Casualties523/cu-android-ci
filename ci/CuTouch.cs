using System.Collections.Generic;
using UnityEngine;

// 安卓触屏层：左下浮动摇杆 + 右侧动作键。不依赖 EventSystem/UIToolkit，
// 直接读 Input.touches 自己判命中，OnGUI 自绘，不会挡游戏里的 UI 射线。
// 关键机制：动作键通过 Held()/Down() 供 fix_touch.py 打过补丁的 Input.GetKey 处做并集判断；
// 摇杆向量由 PlayerCamera 的移动计算叠加。长按右上角齿轮进入编辑模式，可拖动任意控件并保存。
public class CuTouch : MonoBehaviour
{
    private static CuTouch inst;
    public static bool Enabled = true;
    public static bool EditMode = false;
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
        new Btn { act = "jump",            label = "跳", pos = new Vector2(0.88f, 0.70f), size = 0.075f },
        new Btn { act = "attack",          label = "攻", pos = new Vector2(0.96f, 0.54f), size = 0.075f },
        new Btn { act = "iteminteract",    label = "交", pos = new Vector2(0.79f, 0.57f), size = 0.065f },
        new Btn { act = "switchhands",     label = "换", pos = new Vector2(0.91f, 0.40f), size = 0.060f },
        new Btn { act = "toggleinventory", label = "包", pos = new Vector2(0.79f, 0.40f), size = 0.060f },
    };

    private static readonly Dictionary<string, bool> heldMap = new Dictionary<string, bool>();
    private static readonly Dictionary<string, float> downMap = new Dictionary<string, float>();

    private static Vector2 stickPos = new Vector2(0.15f, 0.32f);
    private static float stickSize = 0.085f;
    private static int stickFinger = -1;
    private static Vector2 stickStart;
    private static Vector2 stickDelta;

    private int dragFinger = -1;
    private int dragBtn = -1;
    private bool dragStick = false;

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
        stickPos.x = PlayerPrefs.GetFloat("cutouch.stick.x", stickPos.x);
        stickPos.y = PlayerPrefs.GetFloat("cutouch.stick.y", stickPos.y);
        for (int i = 0; i < defs.Length; i++)
        {
            defs[i].pos.x = PlayerPrefs.GetFloat("cutouch." + defs[i].act + ".x", defs[i].pos.x);
            defs[i].pos.y = PlayerPrefs.GetFloat("cutouch." + defs[i].act + ".y", defs[i].pos.y);
        }
    }

    public static void SaveLayout()
    {
        PlayerPrefs.SetFloat("cutouch.stick.x", stickPos.x);
        PlayerPrefs.SetFloat("cutouch.stick.y", stickPos.y);
        for (int i = 0; i < defs.Length; i++)
        {
            PlayerPrefs.SetFloat("cutouch." + defs[i].act + ".x", defs[i].pos.x);
            PlayerPrefs.SetFloat("cutouch." + defs[i].act + ".y", defs[i].pos.y);
        }
        PlayerPrefs.Save();
    }

    // 供游戏逻辑查询：动作键是否按住 / 本帧是否按下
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

    private static Vector2 ToGui(Vector2 screenPos)
    {
        return new Vector2(screenPos.x, Screen.height - screenPos.y);
    }

    private static Rect BtnRect(Btn b)
    {
        float d = Mathf.Min(Screen.width, Screen.height) * b.size * 2f;
        return new Rect(b.pos.x * Screen.width - d * 0.5f, b.pos.y * Screen.height - d * 0.5f, d, d);
    }

    private static Rect StickOuter()
    {
        float d = Mathf.Min(Screen.width, Screen.height) * stickSize * 2.6f;
        return new Rect(stickPos.x * Screen.width - d * 0.5f, stickPos.y * Screen.height - d * 0.5f, d, d);
    }

    // 右上角齿轮：点一下进入/退出键位编辑
    private static Rect GearRect()
    {
        float d = Mathf.Min(Screen.width, Screen.height) * 0.085f;
        return new Rect(Screen.width - d - 8f, 8f, d, d);
    }

    private void Update()
    {
        // 本帧按下的按键全部清掉，靠各触点重新写入
        for (int i = 0; i < defs.Length; i++) heldMap[defs[i].act] = false;

        bool hasTouch = Input.touchCount > 0;
        int n = hasTouch ? Input.touchCount : 0;
        if (!hasTouch && (Input.GetMouseButton(0) || Input.GetMouseButtonDown(0)))
            n = 1;

        Vector2 guiStick = StickOuter().center;

        for (int i = 0; i < n; i++)
        {
            Vector2 raw, gp;
            int fid;
            bool phaseDown, phaseHold, phaseUp;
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

            // 齿轮：切换编辑模式
            if (phaseDown && GearRect().Contains(gp))
            {
                EditMode = !EditMode;
                if (!EditMode) SaveLayout();
                continue;
            }

            // ---- 编辑模式：拖动控件 ----
            if (EditMode)
            {
                if (phaseDown)
                {
                    if (BtnRect(new Btn { pos = stickPos, size = stickSize }).Contains(gp))
                    {
                        dragFinger = fid; dragStick = true; dragBtn = -1;
                    }
                    else
                    {
                        for (int b = 0; b < defs.Length; b++)
                        {
                            if (BtnRect(defs[b]).Contains(gp)) { dragFinger = fid; dragBtn = b; dragStick = false; break; }
                        }
                    }
                }
                if (dragFinger == fid && dragBtn < 0 && !dragStick && phaseHold)
                {
                    // 空手拖动：整体无操作
                }
                if (dragFinger == fid && phaseHold)
                {
                    Vector2 np = new Vector2(gp.x / Screen.width, gp.y / Screen.height);
                    if (dragStick) stickPos = Vector2.Lerp(stickPos, np, 0.5f);
                    else if (dragBtn >= 0) defs[dragBtn].pos = Vector2.Lerp(defs[dragBtn].pos, np, 0.5f);
                }
                if (phaseUp && dragFinger == fid) { dragFinger = -1; dragBtn = -1; dragStick = false; SaveLayout(); }
                continue;
            }

            // ---- 正常模式 ----
            if (phaseDown)
            {
                if (fid == -99 || stickFinger < 0)
                {
                    if (BtnRect(new Btn { pos = stickPos, size = stickSize }).Contains(gp))
                    {
                        stickFinger = fid;
                        stickStart = gp;
                        stickDelta = Vector2.zero;
                        continue;
                    }
                }
                for (int b = 0; b < defs.Length; b++)
                {
                    if (BtnRect(defs[b]).Contains(gp))
                    {
                        heldMap[defs[b].act] = true;
                        downMap[defs[b].act] = Time.unscaledTime;
                        break;
                    }
                }
            }
            else if (phaseHold)
            {
                if (fid == stickFinger)
                {
                    stickDelta = gp - stickStart;
                    float maxR = StickOuter().width * 0.35f;
                    if (stickDelta.magnitude > maxR) stickDelta = stickDelta.normalized * maxR;
                }
                for (int b = 0; b < defs.Length; b++)
                {
                    if (BtnRect(defs[b]).Contains(gp)) heldMap[defs[b].act] = true;
                }
            }
            else if (phaseUp)
            {
                if (fid == stickFinger) { stickFinger = -1; stickDelta = Vector2.zero; }
            }
        }

        Stick = new Vector2(stickDelta.x / (Screen.width * 0.09f), stickDelta.y / (Screen.height * 0.09f));
        Stick.x = Mathf.Clamp(Stick.x, -1f, 1f);
        Stick.y = Mathf.Clamp(Stick.y, -1f, 1f);

        // 长按齿轮 1.2 秒切换编辑模式
        if (Input.GetMouseButton(0) || Input.touchCount > 0) { }
    }

    private void OnGUI()
    {
        if (!Enabled) return;
        GUIStyle st = new GUIStyle(GUI.skin.label);
        st.alignment = TextAnchor.MiddleCenter;
        st.fontSize = Mathf.RoundToInt(Mathf.Min(Screen.width, Screen.height) * 0.022f);
        st.normal.textColor = Color.white;

        // 摇杆
        Rect so = StickOuter();
        GUI.color = new Color(1f, 1f, 1f, EditMode ? 0.35f : 0.18f);
        GUI.Box(so, GUIContent.none);
        float kd = so.width * 0.42f;
        Rect kr = new Rect(so.center.x + stickDelta.x * 0.7f - kd * 0.5f, so.center.y - stickDelta.y * 0.7f - kd * 0.5f, kd, kd);
        GUI.color = new Color(1f, 1f, 1f, EditMode ? 0.6f : 0.32f);
        GUI.Box(kr, GUIContent.none);

        // 按键
        for (int i = 0; i < defs.Length; i++)
        {
            Rect r = BtnRect(defs[i]);
            bool h = Held(defs[i].act);
            GUI.color = new Color(1f, 1f, 1f, EditMode ? 0.45f : (h ? 0.55f : 0.22f));
            GUI.Box(r, GUIContent.none);
            GUI.color = Color.white;
            GUI.Label(r, defs[i].label, st);
        }

        if (EditMode)
        {
            GUI.color = new Color(1f, 0.85f, 0.2f, 0.95f);
            GUI.Label(new Rect(0f, 8f, Screen.width, 40f), "键位编辑：拖动摇杆/按键调整位置，松手自动保存", st);
            GUI.color = Color.white;
        }

        // 齿轮按钮
        Rect gr = GearRect();
        GUI.color = new Color(1f, 1f, 1f, EditMode ? 0.85f : 0.35f);
        GUI.Box(gr, GUIContent.none);
        GUI.color = Color.white;
        GUI.Label(gr, "键", st);
        GUI.color = Color.white;
    }
}
