using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 设置页滚动列表的裁剪接管 + 切页回位。
///
/// 【原理】
/// Unity 的 ScrollRect 裁剪是把"可见矩形"写进界面材质的 _ClipRect，由 shader 丢弃矩形外像素。
/// 但这套自动填充只对走 materialForRendering 的普通 UI 图形有效；TextMeshPro 走自己的材质通道，
/// 不读 Unity 塞的值。所以列表行从 r57 起一直照画到面板外面。
///
/// 这个包的 TMP shader（Assets/Shader/TextMeshPro_Distance Field.shader，我们重写的）
/// 本身有 _ClipRect 属性和比较逻辑，只是材质默认值是 (-32767,-32767,32767,32767) —— 等价于永不裁剪。
/// 所以只要把 viewport 的世界矩形写进材质即可。
///
/// 【TMP 的关键差异，r66 栽在这】
/// 普通 Image/Text 渲染读 Graphic.material；而 TMP 渲染读的是 fontSharedMaterial，
/// 给它设 Graphic.material 只会改到不参与渲染的实例材质（fontMaterial），看起来"毫无效果"。
/// 所以这里对带 fontSharedMaterial 属性的对象（TMP_Text）走那个属性，其余走 material。
/// 这里直接类型判断（工程本身引用了 TextMeshPro），比反射稳：反射在 IL2CPP strip 后可能取不到属性。
///
/// 【切页回位】
/// 切 tab 时 content 的子项会被重建，但 ScrollRect 的滚动位置会保留，导致新页面一进来就停在
/// 上一页的位置、上面还挂着看不见的行。这里在子项数量变化时把位置重置回顶部。
/// </summary>
public class CuScrollClip : MonoBehaviour
{
    private static CuScrollClip inst;

    private readonly List<ScrollRect> srs = new List<ScrollRect>();
    // 每个 viewport 各持一份克隆，避免两个滚动列表共用材质时互相覆盖裁剪矩形
    private readonly Dictionary<string, Material> clones = new Dictionary<string, Material>();
    // viewportId -> 上次看到的 content 子项数，用来判断是否切了页
    private readonly Dictionary<int, int> lastCount = new Dictionary<int, int>();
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

        // 切页时子项会被重建，把滚动位置拉回顶部（否则新页停在上一页的位置）
        int cc = ct.childCount;
        int prevCount;
        if (lastCount.TryGetValue(vpId, out prevCount) && prevCount != cc)
        {
            ct.anchoredPosition = Vector2.zero;
            sr.verticalNormalizedPosition = 1f;
        }
        lastCount[vpId] = cc;

        Vector3[] c = new Vector3[4];
        vp.GetWorldCorners(c);
        float x0 = Mathf.Min(c[0].x, c[2].x);
        float x1 = Mathf.Max(c[0].x, c[2].x);
        float y0 = Mathf.Min(c[0].y, c[2].y);
        float y1 = Mathf.Max(c[0].y, c[2].y);
        if (x1 - x0 < 2f || y1 - y0 < 2f) return;

        Vector4 clip = new Vector4(x0, y0, x1, y1);

        Graphic[] gs = ct.GetComponentsInChildren<Graphic>(true);
        for (int i = 0; i < gs.Length; i++)
        {
            Graphic g = gs[i];
            if (g == null) continue;

            TMP_Text tt = g as TMP_Text;
            Material src = tt != null ? tt.fontSharedMaterial : g.material;
            if (src == null) continue;
            // 只处理 shader 真有 _ClipRect 的材质
            if (!src.HasProperty("_ClipRect")) continue;

            Material cm = Clone(src, vpId);
            if (cm == null) continue;

            if (tt != null)
            {
                // TMP：渲染读 fontSharedMaterial，改 material 是白改
                if (!ReferenceEquals(tt.fontSharedMaterial, cm)) tt.fontSharedMaterial = cm;
            }
            else if (!ReferenceEquals(g.material, cm))
            {
                g.material = cm;
            }

            // 标准 UI 材质（边框/背景用的 UI/Default）要靠 keyword 才执行裁剪判断；
            // 我们重写的 TMP shader 不用 keyword（直接乘），两者都设上不冲突。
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
