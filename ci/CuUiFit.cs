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
            // 只动菜单场景。游戏内 HUD 的缩放一变，触摸坐标换算就可能错位，
            // 之前"进入后逻辑不对"很可能就是这么来的，先彻底隔离。
            if (sc != "PreGen") return;
            if (sc != lastScene)
            {
                lastScene = sc;
                insetDone.Clear();
                applied = -1f;
            }
            if (Scale <= 0f) Scale = 1f;
            FixClip();
            FixBackdrop();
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
            if (bgScale < 0f) bgScale = PlayerPrefs.GetFloat("cu_bgscale", 0.75f);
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
    public static void FixBackdrop()
    {
        try
        {
            RectTransform mb = null;
            RectTransform[] all = Object.FindObjectsOfType<RectTransform>();
            for (int i = 0; i < all.Length; i++)
            {
                RectTransform r = all[i];
                if (r == null) continue;
                if (r.name != "MenuBackground") continue;
                if (r.parent == null || r.parent.GetComponent<Canvas>() == null) continue;
                mb = r;
                break;
            }
            if (mb == null) { BackdropReport = "bd none"; return; }

            float cw = mb.rect.width;
            float ch = mb.rect.height;
            if (cw <= 1f || ch <= 1f) { BackdropReport = "bd w0"; return; }

            // 设计尺寸取子级里最大的一块：原版主菜单是一整幅等比像素画，
            // 各层 RT 尺寸就是这张画的设计分辨率。
            float bw = 0f, bh = 0f;
            for (int i = 0; i < mb.childCount; i++)
            {
                RectTransform r = mb.GetChild(i) as RectTransform;
                if (r == null) continue;
                if (r.rect.width > bw) { bw = r.rect.width; bh = r.rect.height; }
            }
            if (bw < 1f || bh < 1f) { BackdropReport = "bd nosub"; return; }

            // 等比 contain：整幅画完整可见，宽高都不会被裁掉。
            float sc = Mathf.Min(cw / bw, ch / bh) * BgScale;
            sc = Mathf.Clamp(sc, 0.25f, 1.0f);
            if (Mathf.Abs(mb.localScale.x - sc) > 0.002f)
                mb.localScale = new Vector3(sc, sc, 1f);
            BackdropReport = "bd " + Mathf.RoundToInt(bw) + "x" + Mathf.RoundToInt(bh)
                + " in " + Mathf.RoundToInt(cw) + "x" + Mathf.RoundToInt(ch)
                + " x" + sc.ToString("0.000") + " (bg " + BgScale.ToString("0.00") + ")";
        }
        catch (System.Exception e) { BackdropReport = "bd err " + e.GetType().Name; }
    }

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
