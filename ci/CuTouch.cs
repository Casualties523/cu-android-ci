using System.Collections.Generic;
using UnityEngine;

// 安卓触屏层：左下四方向键（左/右/蹲/上）+ 右下动作键，全部圆形，可拖动改位置并保存。
// 不依赖 EventSystem/UIToolkit，直接读 Input.touches 自己判命中，OnGUI 自绘。
// 方向键复用游戏原本的 left/right/up/down 绑定（蹲 = down），动作键走 Held()/Down()。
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

    private int dragFinger = -1;
    private int dragBtn = -1;
    private static Texture2D circleTex;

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

    private void Update()
    {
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

            if (phaseDown)
            {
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
                for (int b = 0; b < defs.Length; b++)
                {
                    if (BtnRect(defs[b]).Contains(gp)) heldMap[defs[b].act] = true;
                }
            }
        }
    }

    private void OnGUI()
    {
        if (!Enabled) return;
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
            GUI.color = new Color(1f, 1f, 1f, a);
            if (UseCircle) GUI.DrawTexture(r, ct, ScaleMode.StretchToFill, true);
            else GUI.Box(r, GUIContent.none);
            GUI.color = new Color(1f, 1f, 1f, EditMode ? 0.8f : 1f);
            GUI.Label(r, defs[i].label, st);
        }

        if (EditMode)
        {
            GUI.color = new Color(1f, 0.85f, 0.2f, 0.95f);
            GUI.Label(new Rect(0f, 8f, Screen.width, 44f), "键位编辑：拖动任意键调整位置，松手自动保存", st);
        }

        Rect gr = GearRect();
        GUI.color = new Color(1f, 1f, 1f, EditMode ? 0.85f : 0.35f);
        GUI.DrawTexture(gr, ct, ScaleMode.StretchToFill, true);
        GUI.color = Color.white;
        GUI.Label(gr, "键", st);
        GUI.color = Color.white;
    }
}
