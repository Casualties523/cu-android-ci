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
            if (sc != lastScene)
            {
                lastScene = sc;
                insetDone.Clear();
                applied = -1f;
            }
            if (Scale <= 0f)
            {
                float aspect = (float)Screen.width / Mathf.Max(1f, (float)Screen.height);
                Scale = aspect <= 1.80f ? 1f : Mathf.Clamp(1f + (aspect - 1.80f) * 0.22f, 1f, 1.08f);
            }
            if (Mathf.Abs(applied - Scale) < 0.001f) return;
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
            PushEdgeInsets();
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
