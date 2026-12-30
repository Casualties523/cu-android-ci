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
    public static bool UseCircle = false;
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
        public float aspect = 1f;   // 宽/高：默认正方格，跳跃键是宽格
        public int mode;   // 0=按住型（手指按着才算按） 1=开关型（点一下锁住，再点一下松开）
    }

    private static readonly Btn[] defs = new Btn[]
    {
        // 落点全部按参考版截图归一化量出来的（x/2340, y/1080），默认尺寸按参考版键框 ~119px 反推
        // 摇杆（外方框 + 中间小方块，按住拖出去输出方向）
        new Btn { act = "stick",           label = "",         pos = new Vector2(0.166f, 0.760f), size = 0.100f },
        // 左列
        new Btn { act = "pause",           label = "设置",     pos = new Vector2(0.039f, 0.186f), size = 0.055f },
        new Btn { act = "toggleinventory", label = "背包",     pos = new Vector2(0.039f, 0.380f), size = 0.055f },
        new Btn { act = "woundview",       label = "医疗面板", pos = new Vector2(0.039f, 0.562f), size = 0.055f },
        new Btn { act = "altview",         label = "聚焦",     pos = new Vector2(0.039f, 0.701f), size = 0.055f, mode = 1 },
        // 中左：左右键（参考版两颗最大的键）
        new Btn { act = "attack",          label = "左键",     pos = new Vector2(0.127f, 0.498f), size = 0.066f },
        new Btn { act = "iteminteract",    label = "右键",     pos = new Vector2(0.216f, 0.498f), size = 0.066f },
        // 中下
        new Btn { act = "throw",           label = "丢物品",   pos = new Vector2(0.296f, 0.690f), size = 0.052f },
        new Btn { act = "switchhands",     label = "切换手",   pos = new Vector2(0.297f, 0.800f), size = 0.052f },
        new Btn { act = "zoomview",        label = "放大",     pos = new Vector2(0.498f, 0.800f), size = 0.052f },
        // 右下：宽格 + 大三角箭头
        new Btn { act = "jump",            label = "跳跃键",   pos = new Vector2(0.860f, 0.762f), size = 0.065f, aspect = 2.5f },
        // 右上 / 右列
        new Btn { act = "cyclespeed",      label = ">",        pos = new Vector2(0.820f, 0.079f), size = 0.055f },
        new Btn { act = "console",         label = "指令栏",   pos = new Vector2(0.878f, 0.086f), size = 0.055f },
        new Btn { act = "favourite",       label = "收藏",     pos = new Vector2(0.822f, 0.222f), size = 0.055f },
        new Btn { act = "raw:Return",      label = "回车 OK",  pos = new Vector2(0.937f, 0.222f), size = 0.055f },
        new Btn { act = "marksmanrack",    label = "拉栓",     pos = new Vector2(0.882f, 0.344f), size = 0.055f },
        new Btn { act = "craft",           label = "制作面板", pos = new Vector2(0.941f, 0.348f), size = 0.062f },
        new Btn { act = "marksmanunload",  label = "弹夹",     pos = new Vector2(0.882f, 0.476f), size = 0.055f },
        new Btn { act = "bark",            label = "叫卖",     pos = new Vector2(0.941f, 0.479f), size = 0.055f },
        new Btn { act = "ragdoll",         label = "布娃娃",   pos = new Vector2(0.941f, 0.620f), size = 0.058f },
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
    private static bool suppressPrev;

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

    // 真正在玩：没有暂停、没开设置页（暂停/设置页里光标交回系统，指哪点哪）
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
        inst.stickBtn = StickIndex();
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

    private static int StickIndex()
    {
        for (int i = 0; i < defs.Length; i++) if (defs[i].act == ACT_STICK) return i;
        return -1;
    }

    // 默认布局改一次就 +1：老存档里存过的旧落点会按"版本不符"整层重置一次
    private const int LAYOUT_VER = 3;

    private static void LoadLayout()
    {
        CaptureDefaults();
        if (PlayerPrefs.GetInt("cutouch.ver", 0) != LAYOUT_VER)
        {
            for (int i = 0; i < defs.Length; i++)
            {
                defs[i].pos = defPos[i];
                defs[i].size = defSize[i];
            }
            PlayerPrefs.SetInt("cutouch.ver", LAYOUT_VER);
            SaveLayout();
            return;
        }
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
        PlayerPrefs.SetInt("cutouch.ver", LAYOUT_VER);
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
        // 编辑时游戏继续跑：参考版也是开着网格看真实画面，不是停在暂停画面
        if (PauseHandler.main != null && PauseHandler.main.isPaused) PauseHandler.TogglePause();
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
    private const string ACT_STICK = "stick";        // 摇杆：输出 左/右/上/蹲 四个方向
    private const string ACT_ZOOM = "zoomview";      // 放大：按住缩小相机 orthographicSize，松手还原

    // 摇杆状态
    private int stickFinger = -1;
    private int stickBtn = -1;
    private Vector2 stickAnchor;
    private static Vector2 stickOff = Vector2.zero;
    private static readonly bool[] stickDir = new bool[4];   // 0左 1右 2上 3蹲
    private static bool zoomOn = false;
    private static float zoomBase = -1f;

    private static KeyCode KeyOf(string act)
    {
        if (act.StartsWith("raw:"))
        {
            KeyCode k;
            if (System.Enum.TryParse<KeyCode>(act.Substring(4), out k)) return k;
            return KeyCode.None;
        }
        if (act == ACT_SPEED || act == ACT_ZOOM || act == ACT_STICK) return KeyCode.None;
        if (act == "stickleft") return KeyBinds.GetBind("left");
        if (act == "stickright") return KeyBinds.GetBind("right");
        if (act == "stickup") return KeyBinds.GetBind("up");
        if (act == "stickdown") return KeyBinds.GetBind("down");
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
        float w = d * Mathf.Max(1f, b.aspect);
        return new Rect(b.pos.x * Screen.width - w * 0.5f, b.pos.y * Screen.height - d * 0.5f, w, d);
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

    // 交易界面里只留左键、右键两格；其它键既不画也不响应。光标照常按锚点拖。
    private static bool BtnAlive(Btn b, bool suppress)
    {
        return !suppress || b.act == "attack" || b.act == "iteminteract";
    }

    // 商人交易界面开着时整层触屏键收起：它既挡视线也挡光标。
    // 光标拖动必须继续（交易界面只能靠光标点），按键则一律不响应。
    private static bool UiSuppressed()
    {
        PlayerCamera pc = PlayerCamera.main;
        return pc != null && pc.tradeMenu != null && pc.tradeMenu.activeSelf;
    }

    private void ReleaseAll()
    {
        latchMap.Clear();
        for (int i = 0; i < defs.Length; i++) heldMap[defs[i].act] = false;
        owner.Clear();
        for (int i = 0; i < 4; i++) stickDir[i] = false;
        stickFinger = -1;
        stickOff = Vector2.zero;
        if (zoomOn)
        {
            zoomOn = false;
            if (zoomBase > 0f && Camera.main != null) Camera.main.orthographicSize = zoomBase;
        }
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
        // 打开设置页（或纯暂停）时整层收起：这时屏幕上只留系统光标，玩家点什么是什么
        if (!InGame)
        {
            ReleaseAll();
            appear = 0f;
            return;
        }
        appear = Mathf.Min(1f, appear + Time.unscaledDeltaTime / 0.8f);
        if (!aimInit) { Aim = Input.mousePosition; aimInit = true; }

        for (int i = 0; i < defs.Length; i++) heldMap[defs[i].act] = false;

        bool suppress = UiSuppressed();
        if (suppress && !suppressPrev)
        {
            // 交易界面刚打开：把按着的虚拟键全部松掉，别让左键/拉栓卡在按下状态
            owner.Clear();
            latchMap.Clear();
            stickFinger = -1;
            stickOff = Vector2.zero;
            for (int b = 0; b < defs.Length; b++)
            {
                KeyCode kk = KeyOf(defs[b].act);
                if (CuKeys.GetKeyRaw(kk)) CuKeys.Release(kk);
            }
            for (int i2 = 0; i2 < 4; i2++) stickDir[i2] = false;
        }
        suppressPrev = suppress;

        bool hasTouch = Input.touchCount > 0;
        int n = hasTouch ? Input.touchCount : 0;
        if (!hasTouch && (Input.GetMouseButton(0) || Input.GetMouseButtonDown(0))) n = 1;

        for (int i = 0; i < n; i++)
        {
            Vector2 gp; int fid; bool phaseDown, phaseHold, phaseUp;
            if (!ReadTouch(hasTouch, i, out gp, out fid, out phaseDown, out phaseHold, out phaseUp)) continue;

            // 这根手指没落在任何虚拟键上 -> 它是在拖光标（相对拖动，不是指哪跳哪）
            // 暂停 / 设置页打开时（InGame=false）不拖光标：光标冻结、由画布直接点按
            bool onButton = false;
            for (int b = 0; b < defs.Length; b++)
            {
                if (!BtnAlive(defs[b], suppress)) continue;
                if (BtnRect(defs[b]).Contains(gp)) { onButton = true; break; }
            }
            // 正在拖光标的那根手指，划过任何按键都不算"按在按键上"：否则光标
            // 拖到按键那片区域就停住不动，手感上就是断触。
            if (fid == aimFinger) onButton = false;
            if (!onButton && !InGame)
            {
                if (phaseUp && fid == aimFinger) aimFinger = -1;
            }
            else if (!onButton)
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
                    if (!BtnAlive(defs[b], suppress)) continue;
                    if (BtnRect(defs[b]).Contains(gp))
                    {
                        if (defs[b].act == ACT_STICK)
                        {
                            stickFinger = fid;
                            stickBtn = b;
                            stickAnchor = gp;
                            stickOff = Vector2.zero;
                        }
                        else if (defs[b].act == ACT_SPEED)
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
                if (stickFinger == fid && stickBtn >= 0 && stickBtn < defs.Length)
                {
                    UpdateStick(gp);
                    if (phaseUp) { stickFinger = -1; stickOff = Vector2.zero; }
                    continue;
                }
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

        SyncStick();
        SyncZoom();
    }

    // 摇杆：分区判定（死区外按主轴输出四个方向之一，和原版 A/D/W/S 对齐）
    private void UpdateStick(Vector2 gp)
    {
        float side = Mathf.Min(Screen.width, Screen.height) * defs[stickBtn].size * 2f;
        float lim = side * 0.5f - side * 0.21f;
        Vector2 d = gp - stickAnchor;
        if (lim > 1f && d.magnitude > lim) d = d.normalized * lim;
        stickOff = d;
    }

    private void SyncStick()
    {
        float side = (stickBtn >= 0 && stickBtn < defs.Length)
            ? Mathf.Min(Screen.width, Screen.height) * defs[stickBtn].size * 2f : 200f;
        float dz = side * 0.14f;
        bool left = stickOff.x < -dz, right = stickOff.x > dz;
        bool up = stickOff.y < -dz, down = stickOff.y > dz;
        SetDir(0, "stickleft", left);
        SetDir(1, "stickright", right);
        SetDir(2, "stickup", up);
        SetDir(3, "stickdown", down);
    }

    private static void SetDir(int idx, string act, bool now)
    {
        if (stickDir[idx] == now) return;
        stickDir[idx] = now;
        KeyCode k = KeyOf(act);
        if (k == KeyCode.None) return;
        if (now) CuKeys.Press(k);
        else CuKeys.Release(k);
    }

    // 放大：按住把相机 orthographicSize 收到 0.72 倍（视野放大），松手原值还原
    private static void SyncZoom()
    {
        Camera cam = Camera.main;
        bool on = Held(ACT_ZOOM);
        if (cam == null) { zoomOn = false; zoomBase = -1f; return; }
        if (on && !zoomOn)
        {
            zoomBase = cam.orthographicSize;
            zoomOn = true;
        }
        else if (!on && zoomOn)
        {
            if (zoomBase > 0f) cam.orthographicSize = zoomBase;
            zoomOn = false;
        }
        if (on && zoomOn && zoomBase > 0f) cam.orthographicSize = zoomBase * 0.72f;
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
        // 只在实际操控时出现：存档内、没暂停、没开设置页（编辑态走 DrawEdit）
        if (!WorldReady || !InGame || appear <= 0.01f) return;
        bool hideOthers = UiSuppressed();   // 交易界面里只留左右键
        Texture2D wt = WhiteTex();

        for (int i = 0; i < defs.Length; i++)
        {
            if (!BtnAlive(defs[i], hideOthers)) continue;
            Rect r = BtnRect(defs[i]);
            if (defs[i].act == ACT_STICK) { DrawStick(r, wt); continue; }
            bool h = Held(defs[i].act);
            BorderOnly(r, h ? 6f : 3f, wt);
            if (defs[i].act == "jump") { JumpArrow(r, wt); continue; }
            ShadowLabel(r, LabelOf(defs[i]), FitStyle(r, LabelOf(defs[i]), 0.030f));
        }
        GUI.color = Color.white;
    }

    // 只有描边，框里完全透明（参考版那层白底是它自己的模型，这里不要）
    private void BorderOnly(Rect r, float t, Texture2D wt)
    {
        GUI.color = new Color(1f, 1f, 1f, appear);
        GUI.DrawTexture(new Rect(r.x, r.y, r.width, t), wt);
        GUI.DrawTexture(new Rect(r.x, r.y + r.height - t, r.width, t), wt);
        GUI.DrawTexture(new Rect(r.x, r.y, t, r.height), wt);
        GUI.DrawTexture(new Rect(r.x + r.width - t, r.y, t, r.height), wt);
    }

    // 文字不透明，加一层深色描影保证在亮地形上也看得清
    private void ShadowLabel(Rect r, string tx, GUIStyle st)
    {
        if (string.IsNullOrEmpty(tx)) return;
        float off = Mathf.Max(1.5f, st.fontSize * 0.06f);
        GUI.color = new Color(0f, 0f, 0f, 0.75f * appear);
        GUI.Label(new Rect(r.x + off, r.y + off, r.width, r.height), tx, st);
        GUI.color = new Color(1f, 1f, 1f, appear);
        GUI.Label(r, tx, st);
    }

    // 跳跃键：宽格里一个大三角箭头（照参考版），左边小字标签
    private void JumpArrow(Rect r, Texture2D wt)
    {
        float h = r.height * 0.62f;
        float w = h * 1.05f;
        Rect tri = new Rect(r.x + r.width - w - r.width * 0.10f, r.y + (r.height - h) * 0.5f, w, h);
        GUI.color = new Color(1f, 1f, 1f, appear);
        GUI.DrawTexture(tri, TriTex(), ScaleMode.StretchToFill, true);
        GUI.color = new Color(1f, 1f, 1f, appear);
        GUIStyle st = FitStyle(new Rect(r.x, r.y, r.width * 0.52f, r.height), "跳跃键", 0.030f);
        ShadowLabel(new Rect(r.x + r.width * 0.04f, r.y, r.width * 0.48f, r.height), "跳跃键", st);
    }

    private static Texture2D triTex;

    private static Texture2D TriTex()
    {
        if (triTex != null) return triTex;
        int s = 64;
        triTex = new Texture2D(s, s, TextureFormat.RGBA32, false);
        triTex.hideFlags = HideFlags.HideAndDontSave;
        triTex.wrapMode = TextureWrapMode.Clamp;
        for (int y = 0; y < s; y++)
        {
            // Texture 的 y=0 在底部；要"尖朝上"，底部最宽
            float t = 1f - (float)y / (s - 1);           // 0 底 -> 1 顶
            float half = 0.5f * (1f - t);
            for (int x = 0; x < s; x++)
            {
                float u = Mathf.Abs((x + 0.5f) / s - 0.5f);
                float a = Mathf.Clamp01((half - u) * s * 0.9f);
                triTex.SetPixel(x, y, new Color(1f, 1f, 1f, a * 0.92f));
            }
        }
        triTex.Apply();
        return triTex;
    }

    // 半透明底 + 描边（只有编辑态/摇杆旋钮用得到，正式游玩态不用填充）
    private void BoxStyle(Rect r, float fillA, float lineA, Texture2D wt)
    {
        if (fillA > 0.001f)
        {
            GUI.color = new Color(1f, 1f, 1f, fillA * appear);
            GUI.DrawTexture(r, wt, ScaleMode.StretchToFill, true);
        }
        GUI.color = new Color(1f, 1f, 1f, lineA * appear);
        float t = 3f;
        GUI.DrawTexture(new Rect(r.x, r.y, r.width, t), wt);
        GUI.DrawTexture(new Rect(r.x, r.y + r.height - t, r.width, t), wt);
        GUI.DrawTexture(new Rect(r.x, r.y, t, r.height), wt);
        GUI.DrawTexture(new Rect(r.x + r.width - t, r.y, t, r.height), wt);
    }

    // 摇杆：外方框 + 中间可拖出的小方块
    private void DrawStick(Rect r, Texture2D wt)
    {
        bool on = Mathf.Abs(stickOff.x) > 1f || Mathf.Abs(stickOff.y) > 1f;
        BorderOnly(r, on ? 6f : 3f, wt);
        float side = r.width * 0.42f;
        Vector2 c = new Vector2(r.x + r.width * 0.5f + stickOff.x, r.y + r.height * 0.5f + stickOff.y);
        Rect k = new Rect(c.x - side * 0.5f, c.y - side * 0.5f, side, side);
        GUI.color = new Color(1f, 1f, 1f, (on ? 0.26f : 0.14f) * appear);
        GUI.DrawTexture(k, wt, ScaleMode.StretchToFill, true);
        GUI.color = new Color(1f, 1f, 1f, 0.80f * appear);
        float t = 2f;
        GUI.DrawTexture(new Rect(k.x, k.y, k.width, t), wt);
        GUI.DrawTexture(new Rect(k.x, k.y + k.height - t, k.width, t), wt);
        GUI.DrawTexture(new Rect(k.x, k.y, t, k.height), wt);
        GUI.DrawTexture(new Rect(k.x + k.width - t, k.y, t, k.height), wt);
        GUI.color = Color.white;
    }

    // 标签按方框宽度自动缩字号（长中文标签不溢出）
    private GUIStyle FitStyle(Rect r, string text, float h)
    {
        GUIStyle st = new GUIStyle(GUI.skin.label);
        st.alignment = TextAnchor.MiddleCenter;
        st.normal.textColor = Color.white;
        st.fontStyle = FontStyle.Bold;
        int n = string.IsNullOrEmpty(text) ? 1 : text.Length;
        float byH = r.height * 0.42f;
        float byW = r.width / (n * 1.04f);
        float fs = Mathf.Min(Mathf.Min(Screen.width, Screen.height) * h, Mathf.Min(byH, byW));
        st.fontSize = Mathf.Max(10, Mathf.RoundToInt(fs));
        return st;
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
            if (defs[i].act == ACT_STICK)
            {
                BoxStyle(r, 0.14f, 0.60f, wt);
                float kside = r.width * 0.42f;
                Rect k = new Rect(r.x + r.width * 0.5f - kside * 0.5f, r.y + r.height * 0.5f - kside * 0.5f, kside, kside);
                GUI.color = new Color(1f, 1f, 1f, 0.45f);
                GUI.DrawTexture(k, wt, ScaleMode.StretchToFill, true);
            }
            else BoxStyle(r, 0.08f, 0.90f, wt);
            if (act)
            {
                GUI.color = new Color(1f, 0.85f, 0.2f, 0.9f);
                GUI.DrawTexture(new Rect(r.x - 3f, r.y - 3f, r.width + 6f, 6f), wt);
                GUI.DrawTexture(new Rect(r.x - 3f, r.y + r.height - 3f, r.width + 6f, 6f), wt);
                GUI.DrawTexture(new Rect(r.x - 3f, r.y - 3f, 6f, r.height + 6f), wt);
                GUI.DrawTexture(new Rect(r.x + r.width - 3f, r.y - 3f, 6f, r.height + 6f), wt);
            }
            GUI.color = Color.white;
            string tx = LabelOf(defs[i]);
            ShadowLabel(r, tx, FitStyle(r, tx, 0.030f));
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
