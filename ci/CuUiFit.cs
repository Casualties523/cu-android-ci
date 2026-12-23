using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// 超宽屏 UI 补偿。
/// PC 版 UI 是按 1920x1080 设计的；在 2340x1080（21:9）上，CanvasScaler 按高度匹配会让
/// scaleFactor 恒为 1.0，UI 相对屏幕显得又小又散，贴边元素还紧贴屏幕边缘。
/// 这里按屏幕宽高比把参考高度收小一点，让 UI 整体放大；倍数上限 1.08，避免裁掉顶部 43px 内的存档名。
/// 诊断条上有 UI- / UI+ 可以现场微调。
/// </summary>
public static class CuUiFit
{
    public static float Scale;
    private static float applied;
    private static string lastScene = "";
    private static readonly HashSet<int> insetDone = new HashSet<int>();

    public static void Apply()
    {
        try
        {
            string sc = SceneManager.GetActiveScene().name;
            if (string.IsNullOrEmpty(sc)) return;
            if (sc != lastScene)
            {
                lastScene = sc;
                insetDone.Clear();
                applied = -1f;
            }
            if (Scale <= 0f) Scale = 1f;
            FixCanvasScaler();
            // 全场景都要跑，所以必须节流：FixClip 要遍历所有 UI 图形、还可能重建材质，
            // 每帧跑会直接掉帧。画面缩放本身稳定，隔一阵校准一次就够。
            int fc = Time.frameCount;
            if (fc % 20 == 0) FixClip();
            if (fc % 10 == 0) FixBackdrop();
            // 默认缩放 1.0 时一根手指都不碰 canvas，避免和游戏自绘的坐标换算
            // （GlobalDark.uiScale / PlayerCamera.uiScale）打架
            bool restore = Mathf.Abs(Scale - 1f) < 0.001f;
            if (!restore && Mathf.Abs(applied - Scale) < 0.001f) return;
            applied = Scale;

            CanvasScaler[] scs = Object.FindObjectsOfType<CanvasScaler>();
            for (int i = 0; i < scs.Length; i++)
            {
                CanvasScaler s = scs[i];
                if (s == null) continue;
                Vector2 r = s.referenceResolution;
                if (Mathf.Abs(r.x - 1920f) > 0.5f) continue;
                if (Mathf.Abs(r.y - 1080f) > 0.5f) continue;
                if (s.matchWidthOrHeight < 0.5f) continue;
                s.referenceResolution = new Vector2(1920f, 1080f / Scale);
            }
        }
        catch { }
    }

    public static void Nudge(float delta)
    {
        if (Scale <= 0f) Scale = 1f;
        Scale = Mathf.Clamp(Scale + delta, 0.90f, 1.20f);
        applied = -1f;
        Apply();
    }


    public static string BackdropReport = "(bd pending)";

    /// <summary>主菜单整幅像素画的额外缩放系数，1.0 = 按 contain 刚好完整铺满。
    /// 用户觉得画面大到压住 UI 时，这个值往下调即可，会记住。</summary>
    public static float BgScale
    {
        get
        {
            if (bgScale < 0f) { bgScale = 1.0f; PlayerPrefs.DeleteKey("cu_bgscale"); }
            return bgScale;
        }
        set
        {
            bgScale = Mathf.Clamp(value, 0.40f, 1.00f);
            PlayerPrefs.SetFloat("cu_bgscale", bgScale);
            PlayerPrefs.Save();
        }
    }

    private static float bgScale = -1f;

    public static void BgNudge(float delta)
    {
        BgScale = BgScale + delta;
        Apply();
    }

    /// <summary>
    /// 主菜单的背景画（MenuBackground）是按 16:9 画的，宽 2100 逻辑像素；21:9 屏的逻辑宽是 2340，
    /// 左右各差 120，于是两侧露出底色，看着像"没铺满/失衡"。这里只放大背景这一支，
    /// UI（Logo/文字/按钮）完全不动，避免又变成整体放大。
    /// </summary>
    public static string ScalerReport = "(cs pending)";

    /// <summary>
    /// 反导出包里 CanvasScaler 经常整段失效（脚本引用断了就不执行），Canvas 于是按 1 单位=1 像素
    /// 走默认缩放，整套 UI（含主菜单整幅画）一起被放大 2 倍多。这里把根 Canvas 的缩放模式
    /// 重新钉成 1920x1080 高度匹配，和原版 PC 一致。
    /// </summary>
    public static void FixCanvasScaler()
    {
        try
        {
            List<Canvas> csList = new List<Canvas>();
            GameObject[] cRoots = SceneManager.GetActiveScene().GetRootGameObjects();
            for (int ri = 0; ri < cRoots.Length; ri++)
            {
                if (cRoots[ri] == null) continue;
                csList.AddRange(cRoots[ri].GetComponentsInChildren<Canvas>(true));
            }
            Canvas[] cs = csList.ToArray();
            int done = 0;
            string lastRep = "none";
            for (int i = 0; i < cs.Length; i++)
            {
                Canvas c = cs[i];
                if (c == null || !c.isRootCanvas) continue;
                // 自己加的光标画布不参与：它要始终按屏幕像素 1:1
                if (c.name == "CuCursorCanvas") continue;
                // 直接接管：反导出包里的 CanvasScaler 常常是空壳/引用断了，
                // 光改它的参数不会生效（上一轮就是这么白改的）。这里干脆把它关掉，
                // 自己按"屏幕高 / 1080"给画布定缩放，等价于原版的高度匹配。
                CanvasScaler sc = c.GetComponent<CanvasScaler>();
                if (sc != null) sc.enabled = false;
                // 整套 UI 都是按 PC 的 1920x1080 设计的，这里按"等比 expand"钉死：
                // sf = min(宽/1920, 高/1080)。2340x1080 上等于 1.0，
                // 逻辑画布就是 2340x1080，等于把 PC 版原样放到宽屏里，所有界面布局一致。
                float want = Mathf.Min(Screen.width / 1920f, Screen.height / 1080f);
                if (want < 0.2f) want = 0.2f;
                c.scaleFactor = want;
                lastRep = c.name + " sf" + c.scaleFactor.ToString("0.00")
                    + " want" + want.ToString("0.00")
                    + " " + Mathf.RoundToInt(c.pixelRect.width) + "x" + Mathf.RoundToInt(c.pixelRect.height);
                done++;
            }
            ScalerReport = "cs n" + done + " " + lastRep;
        }
        catch (System.Exception e) { ScalerReport = "cs err " + e.GetType().Name; }
    }

    /// <summary>
    /// 从场景根往下把整棵树的 RectTransform 都拿全（includeInactive）。
    /// Object.FindObjectsOfType 只会给到当前处于激活状态的对象，
    /// 主菜单的很多层在开场/切页时是被 SetActive(false) 的，用它找就会漏，
    /// 上一版报告 bd none 就是这么来的。
    /// </summary>
    private static RectTransform[] AllRects()
    {
        List<RectTransform> list = new List<RectTransform>();
        UnityEngine.SceneManagement.Scene scn = SceneManager.GetActiveScene();
        GameObject[] roots = scn.GetRootGameObjects();
        for (int i = 0; i < roots.Length; i++)
        {
            if (roots[i] == null) continue;
            list.AddRange(roots[i].GetComponentsInChildren<RectTransform>(true));
        }
        return list.ToArray();
    }

    public static void FixBackdrop()
    {
        try
        {
            if (SceneManager.GetActiveScene().name != "PreGen") { BackdropReport = "bd skip"; return; }
            // 关键教训：反导出包里那个容器的名字根本不可靠（上一版按 "MenuBackground"
            // 找，运行时一个都匹配不到，报告一直是 bd none —— 也就是说缩放代码从来没执行过）。
            // 改成按结构找：主菜单那几层物件的 sizeDelta 恰好是 2100x1180，
            // 找到它们，再取它们共同的父级当缩放容器。
            RectTransform[] all = AllRects();
            RectTransform gauge = null;
            RectTransform mb = null;
            for (int i = 0; i < all.Length; i++)
            {
                RectTransform r = all[i];
                if (r == null) continue;
                if (Mathf.Abs(Mathf.Abs(r.sizeDelta.x) - 2100f) > 2f) continue;
                if (Mathf.Abs(Mathf.Abs(r.sizeDelta.y) - 1180f) > 2f) continue;
                RectTransform p = r.parent as RectTransform;
                if (p == null) continue;
                if (p.GetComponent<Canvas>() != null) continue;   // 直接挂画布上的不当容器
                gauge = r;
                mb = p;
                break;
            }
            if (gauge == null || mb == null)
            {
                BackdropReport = "bd nogauge " + all.Length;
                return;
            }
            bool found = true;

            if (!bdBaseSet || bdBaseOwner != mb)
            {
                bdBase = mb.localScale;
                bdBaseSet = true;
                bdBaseOwner = mb;
            }
            mb.localScale = bdBase;
            // 上一帧给贴图层做的反向补偿先还原，保证量尺和幂等
            for (int i = 0; i < mb.childCount; i++)
            {
                RectTransform r0 = mb.GetChild(i) as RectTransform;
                if (r0 == null) continue;
                if (Mathf.Abs(r0.anchorMin.x - r0.anchorMax.x) < 0.5f) continue;
                r0.localScale = Vector3.one;
            }

            float rw = Mathf.Abs(gauge.sizeDelta.x);
            float rh = Mathf.Abs(gauge.sizeDelta.y);
            if (rw < 2f || rh < 2f) { rw = Mathf.Abs(gauge.rect.width); rh = Mathf.Abs(gauge.rect.height); }
            if (rw < 2f || rh < 2f) { BackdropReport = "bd w0"; return; }

            // 量"屏幕上真实占多少像素"：ScreenSpaceOverlay 画布的世界坐标就是屏幕像素，
            // GetWorldCorners 得到的宽高已经把 canvas.scaleFactor 算进去了。
            // 之前用 sizeDelta*lossyScale 量，Overlay 画布的 transform 不反映 scaleFactor，
            // 于是永远量成 2100x1180、只算出 0.91 的缩小量，看着就跟没改一样。
            Vector3[] corners = new Vector3[4];
            gauge.GetWorldCorners(corners);
            float curW = Mathf.Abs(corners[2].x - corners[0].x);
            float curH = Mathf.Abs(corners[2].y - corners[0].y);
            float ls = Mathf.Abs(gauge.lossyScale.x);
            if (curW < 2f || curH < 2f) { BackdropReport = "bd wc0"; return; }

            float sw = Screen.width, sh = Screen.height;
            if (sw < 2 || sh < 2) { BackdropReport = "bd scr0"; return; }

            // 等比 contain
            float s = Mathf.Min(sw / curW, sh / curH);
            s = Mathf.Clamp(s, 0.05f, 4f);
            mb.localScale = new Vector3(bdBase.x * s, bdBase.y * s, bdBase.z);

            // 主菜单是"三层叠一起"的结构：
            //   ① 贴图层（Sky/云/山/洞/地板/Overlay，全部是 stretch 到父级铺满的）——要一直铺满屏幕
            //   ② 物件层（睡袋/MP3/收音机/实验台/胶囊，2100x1180 固定尺寸）——上面挂着隐形可点击热区
            //   ③ 相机层（清屏底色）
            // 整块 MenuBackground 缩到 s 以后，物件和热区会一起缩、对齐关系不变；
            // 但贴图层也跟着缩就会在四周露黑边，所以这里给贴图层做 1/s 反算，把它撑回原来的铺满范围。
            float inv = 1f / Mathf.Max(s, 0.01f);
            for (int i = 0; i < mb.childCount; i++)
            {
                RectTransform r1 = mb.GetChild(i) as RectTransform;
                if (r1 == null) continue;
                // 只处理 stretch 到父级的贴图层；固定尺寸的物件层保持跟随父级缩放
                if (Mathf.Abs(r1.anchorMin.x - r1.anchorMax.x) < 0.5f) continue;
                r1.localScale = new Vector3(inv, inv, 1f);
            }

            BackdropReport = (found ? "bd g2100 " : "bd gself ")
                + Mathf.RoundToInt(curW) + "x" + Mathf.RoundToInt(curH)
                + " ls" + ls.ToString("0.00") + " ->x" + s.ToString("0.000");
        }
        catch (System.Exception e) { BackdropReport = "bd err " + e.GetType().Name; }
    }

    private static Vector3 bdBase;
    private static bool bdBaseSet;
    private static RectTransform bdBaseOwner;

    public static string ClipReport = "(clip pending)";

    /// <summary>
    /// ScrollRect 的 RectMask2D 靠 shader 的 _ClipRect 做裁剪；PC 包里的 UI 材质多半是
    /// AssetRipper 重建的克隆 shader，没有这个属性，于是滚动时文字会穿出面板边框。
    /// 这里把不支持裁剪的 UI 材质换成内置 UI/Default（文字用 UI/Default Font），保住裁剪。
    /// </summary>
    public static void FixClip()
    {
        try
        {
            Shader def = Shader.Find("UI/Default");
            Shader defFont = Shader.Find("UI/Default Font");
            if (def == null)
            {
                ClipReport = "UI/Default missing";
                return;
            }
            System.Text.StringBuilder bad = new System.Text.StringBuilder();
            int fixedCount = 0;
            MaskableGraphic[] gs = Object.FindObjectsOfType<MaskableGraphic>();
            for (int i = 0; i < gs.Length; i++)
            {
                MaskableGraphic g = gs[i];
                if (g == null) continue;
                Material m = g.material;
                if (m == null || m.shader == null) continue;
                if (m.HasProperty("_ClipRect")) continue;
                string sn = m.shader.name;
                if (sn.StartsWith("TextMeshPro")) continue;
                Shader target = (g is Text && defFont != null) ? defFont : def;
                if (target == null) continue;
                Material nm = new Material(target);
                nm.name = "CuUiClip";
                if (nm.HasProperty("_MainTex") && m.HasProperty("_MainTex")) nm.mainTexture = m.mainTexture;
                if (nm.HasProperty("_Color") && m.HasProperty("_Color")) nm.SetColor("_Color", m.GetColor("_Color"));
                g.material = nm;
                fixedCount++;
                if (bad.Length < 70) bad.Append(sn).Append(' ');
            }
            // 软裁剪（RectMask2D 的 _ClipRect）在这套反导出包里实测会漏出边框：
            // 设置页滑块伸到面板外、文字压在底栏上。这里叠一层 stencil 硬遮罩兜底——
            // 同一对象上已有 Image 时加 Mask 并关掉 RectMask2D，避免两套裁剪打架。
            int swapped = 0;
            RectMask2D[] rms = Object.FindObjectsOfType<RectMask2D>(true);
            for (int i = 0; i < rms.Length; i++)
            {
                RectMask2D rm = rms[i];
                if (rm == null) continue;
                GameObject go = rm.gameObject;
                if (go.GetComponent<Mask>() != null) { rm.enabled = false; continue; }
                Image img = go.GetComponent<Image>();
                if (img == null) continue;
                Material im = img.material;
                if (im != null && im.shader != null && !im.HasProperty("_Stencil")) img.material = null;
                Mask mk = go.AddComponent<Mask>();
                mk.showMaskGraphic = false;
                rm.enabled = false;
                swapped++;
            }
            ClipReport = "fixed " + fixedCount + " mask " + swapped + (bad.Length > 0 ? "[" + bad.ToString().TrimEnd() + "]" : "");
        }
        catch (System.Exception e)
        {
            ClipReport = "clip err " + e.GetType().Name;
        }
    }

    /// <summary>贴边的标题/版本标记在 21:9 上会紧贴屏幕边缘，往内收一点。每个对象只收一次。</summary>
    public static void PushEdgeInsets()
    {
        try
        {
            if (Scale <= 1.005f) return;
            string[] names = { "Logo", "Name", "VersionWarning" };
            GameObject[] gos = Object.FindObjectsOfType<GameObject>();
            for (int n = 0; n < names.Length; n++)
            {
                for (int i = 0; i < gos.Length; i++)
                {
                    if (gos[i] == null || gos[i].name != names[n]) continue;
                    RectTransform rt = gos[i].GetComponent<RectTransform>();
                    if (rt == null) continue;
                    if (!insetDone.Add(rt.GetInstanceID())) continue;
                    Vector2 p = rt.anchoredPosition;
                    if (rt.anchorMin.x > 0.99f && rt.anchorMax.x > 0.99f) p.x -= 48f;
                    if (rt.anchorMin.y > 0.99f && rt.anchorMax.y > 0.99f) p.y -= 48f;
                    if (rt.anchorMin.y < 0.01f && rt.anchorMax.y < 0.01f) p.y += 48f;
                    rt.anchoredPosition = p;
                }
            }
        }
        catch { }
    }
}
