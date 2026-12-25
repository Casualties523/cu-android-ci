using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 设置页滚动列表的裁剪接管 + 切页回位。
///
/// 【为什么前几版都没用 —— 坐标系错了】
/// 我们重写的 TMP shader（Assets/Shader/TextMeshPro_Distance Field.shader）里：
///     o.mask = float4(v.vertex.xy, ...);   // 顶点对象空间坐标
///     frag 里 float2 pos = i.mask.xy;
///     float2 lo = smoothstep(_ClipRect.xy - soft, _ClipRect.xy + soft, pos);
/// 也就是说 _ClipRect 必须写"**这个对象自己局部空间**里的可见矩形"。
/// r66 / r72 写进去的是 viewport 的**世界坐标**矩形（量级几千），而顶点坐标量级只有几十到几百，
/// smoothstep 全部饱和成 1 —— 等于没裁。这就是"改了没任何变化"的原因。
///
/// 【TMP 与普通 Image 走两条不同的路】
/// - TMP：渲染读的是 fontMaterial（每个文本对象自己的实例材质），把局部矩形写进它的 _ClipRect。
/// - Image / 边框：走 CanvasRenderer 的 per-renderer 裁剪矩形（canvas 空间），
///   这是 RectMask2D 自己用的那条 API，直接调它等价于手动当一次 RectMask2D。
///
/// 【切页回位】
/// 切 tab 时 content 的子项会被重建，但 ScrollRect 的滚动位置会保留，
/// 导致新页面一进来就停在上一页的位置、上面还挂着看不见的行。子项数量变化时把位置重置回顶部。
/// </summary>
public class CuScrollClip : MonoBehaviour
{
    private static CuScrollClip inst;

    private readonly List<ScrollRect> srs = new List<ScrollRect>();
    // viewportId -> 上次看到的 content 子项数，用来判断是否切了页
    private readonly Dictionary<int, int> lastCount = new Dictionary<int, int>();
    private readonly Vector3[] corners = new Vector3[4];
    private readonly List<Graphic> buf = new List<Graphic>(128);
    private int tick;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (inst != null) return;
        GameObject go = new GameObject("CuScrollClip");
        Object.DontDestroyOnLoad(go);
        inst = go.AddComponent<CuScrollClip>();
    }

    private void LateUpdate()
    {
        try
        {
            // 设置页是运行时创建的，ScrollRect 会随页面开关变化，定期重扫
            if ((++tick % 15) == 1 || srs.Count == 0)
            {
                srs.Clear();
                ScrollRect[] all = Object.FindObjectsOfType<ScrollRect>(true);
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i] != null && all[i].viewport != null && all[i].content != null)
                        srs.Add(all[i]);
                }
            }

            for (int i = 0; i < srs.Count; i++)
            {
                ScrollRect sr = srs[i];
                if (sr == null || sr.viewport == null || sr.content == null) continue;
                Apply(sr);
            }
        }
        catch { }
    }

    private void Apply(ScrollRect sr)
    {
        RectTransform vp = sr.viewport;
        RectTransform ct = sr.content;
        if (!vp.gameObject.activeInHierarchy || !ct.gameObject.activeInHierarchy) return;

        int vpId = vp.GetInstanceID();

        // 切页时子项会被重建，把滚动位置拉回顶部
        int cc = ct.childCount;
        int prevCount;
        if (lastCount.TryGetValue(vpId, out prevCount) && prevCount != cc)
        {
            ct.anchoredPosition = Vector2.zero;
            sr.verticalNormalizedPosition = 1f;
        }
        lastCount[vpId] = cc;

        vp.GetWorldCorners(corners);
        // 世界矩形退化（页面还没布局好）就别写，免得把整列裁没
        if (Mathf.Abs(corners[2].x - corners[0].x) < 2f || Mathf.Abs(corners[2].y - corners[0].y) < 2f) return;

        buf.Clear();
        ct.GetComponentsInChildren<Graphic>(true, buf);

        for (int i = 0; i < buf.Count; i++)
        {
            Graphic g = buf[i];
            if (g == null) continue;

            TMP_Text tt = g as TMP_Text;
            if (tt != null)
            {
                ClipTmp(tt, corners);
            }
            else
            {
                ClipGraphic(g, corners);
            }
        }
    }

    /// <summary>TMP 文字：把 viewport 矩形换算成该文本对象自己的局部空间，写进它的实例材质。</summary>
    private void ClipTmp(TMP_Text tt, Vector3[] world)
    {
        if (tt.font == null) return;

        Material fm = tt.fontMaterial; // 每个对象一个实例，安全地写自己那份
        if (fm == null || !fm.HasProperty("_ClipRect")) return;

        RectTransform rt = tt.rectTransform;
        Vector3 a = rt.InverseTransformPoint(world[0]);
        Vector3 b = rt.InverseTransformPoint(world[2]);
        float x0 = Mathf.Min(a.x, b.x), x1 = Mathf.Max(a.x, b.x);
        float y0 = Mathf.Min(a.y, b.y), y1 = Mathf.Max(a.y, b.y);

        fm.SetVector("_ClipRect", new Vector4(x0, y0, x1, y1));
    }

    /// <summary>普通 Image / 边框：用 per-renderer 裁剪矩形，坐标是 canvas 空间。</summary>
    private void ClipGraphic(Graphic g, Vector3[] world)
    {
        Canvas cv = g.canvas;
        if (cv == null) return;
        RectTransform root = cv.rootCanvas != null ? cv.rootCanvas.transform as RectTransform : cv.transform as RectTransform;
        if (root == null) return;

        // 已经有 RectMask2D/Mask 在管这个对象的话，交给它，别抢
        if (g.GetComponentInParent<RectMask2D>() != null) return;

        Vector3 a = root.InverseTransformPoint(world[0]);
        Vector3 b = root.InverseTransformPoint(world[2]);
        float x0 = Mathf.Min(a.x, b.x), x1 = Mathf.Max(a.x, b.x);
        float y0 = Mathf.Min(a.y, b.y), y1 = Mathf.Max(a.y, b.y);

        g.canvasRenderer.EnableRectClipping(new Rect(x0, y0, x1 - x0, y1 - y0));
    }
}
