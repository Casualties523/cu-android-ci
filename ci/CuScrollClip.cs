using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 设置页滚动列表的裁剪接管。
///
/// 【原理，别再绕弯路】
/// Unity 的 ScrollRect 裁剪是把"可见矩形"写进界面材质的 _ClipRect，由 shader 丢弃矩形外像素。
/// 但这套自动填充只对走 materialForRendering 的 UI 图形有效——TextMeshPro 走自己的
/// 材质通道，不读 Unity 塞的值，所以 TMP 文字永远无视 Mask / RectMask2D。
///
/// 而这个包里的 TMP shader（Assets/Shader/TextMeshPro_Distance Field.shader，我们重写的）
/// 本身就有 _ClipRect 属性和比较逻辑，只是材质上的默认值是 (-32767,-32767,32767,32767)
/// ——等价于"永不裁剪"。所以列表行从 r57 起一直照画到面板外面。
///
/// 结论：不需要剔行、不需要缩放、不需要碰点击。只要把 viewport 的世界矩形
/// 主动写进这些材质的 _ClipRect，shader 自己就会裁。
/// 坐标系一致性：UI 顶点在 shader 里就是世界坐标（Canvas 的 model matrix 为单位阵），
/// viewport.GetWorldCorners 拿到的也正是世界坐标，两者可直接比较。
/// </summary>
public class CuScrollClip : MonoBehaviour
{
    private static CuScrollClip inst;

    private readonly List<ScrollRect> srs = new List<ScrollRect>();
    // 每个 viewport 各持一份克隆，避免两个滚动列表共用材质时互相覆盖裁剪矩形
    private readonly Dictionary<string, Material> clones = new Dictionary<string, Material>();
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

        Vector3[] c = new Vector3[4];
        vp.GetWorldCorners(c);
        float x0 = Mathf.Min(c[0].x, c[2].x);
        float x1 = Mathf.Max(c[0].x, c[2].x);
        float y0 = Mathf.Min(c[0].y, c[2].y);
        float y1 = Mathf.Max(c[0].y, c[2].y);
        if (x1 - x0 < 2f || y1 - y0 < 2f) return;

        Vector4 clip = new Vector4(x0, y0, x1, y1);
        int vpId = vp.GetInstanceID();

        Graphic[] gs = ct.GetComponentsInChildren<Graphic>(true);
        for (int i = 0; i < gs.Length; i++)
        {
            Graphic g = gs[i];
            if (g == null) continue;
            Material src = g.sharedMaterial;
            if (src == null) continue;
            // 只处理 shader 真有 _ClipRect 的材质；没有的（部分背景）交给 RectMask2D 管
            if (!src.HasProperty("_ClipRect")) continue;

            Material cm = Clone(src, vpId);
            if (cm == null) continue;

            // sharedMaterial 的 setter 对 TMP 会重建网格，只在真的换了才赋值
            if (!ReferenceEquals(g.sharedMaterial, cm)) g.sharedMaterial = cm;

            // 标准 UI 材质（边框/背景用的 UI/Default）要靠 keyword 才执行裁剪判断，
            // 我们自己重写的 TMP shader 没用 keyword（直接乘），两者都设上不会冲突。
            if (!cm.IsKeywordEnabled("UNITY_UI_CLIP_RECT")) cm.EnableKeyword("UNITY_UI_CLIP_RECT");
            cm.SetVector("_ClipRect", clip);
        }
    }

    private Material Clone(Material src, int vpId)
    {
        string key = src.GetInstanceID() + "_" + vpId;
        Material cm;
        if (clones.TryGetValue(key, out cm) && cm != null) return cm;
        cm = new Material(src);
        cm.name = src.name + " (CuClip)";
        clones[key] = cm;
        return cm;
    }
}
