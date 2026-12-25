using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 设置页列表"一页装下"适配。
///
/// 背景（重要，别再走弯路）：
/// 这个包的 TMP 文字 shader 是 AssetRipper 重建出来的克隆版本，没有 _ClipRect，
/// 所以 RectMask2D / Mask 这套官方裁剪对设置行完全无效——行该穿出面板照样穿出去。
/// 之前试过两种补丁都失败：
///   1) 逐行 CanvasRenderer.cull：连可见行的边框一起剔掉（框没了），而且顶部仍漏。
///   2) 越界行 CanvasGroup.blocksRaycasts=false：把可见行的点击也挡了（整页点不动）。
///
/// 现在改成根本不依赖裁剪：把 ScrollRect.content 等比缩放到 viewport 高度以内，
/// 一页全部显示、不留滚动。装得下就没有越界，也就不需要剔、不需要挡，
/// 绘制和点击都保持原样。
///
/// 长文本页（语言的致谢段，内容高度远超一页）不缩放，保持原样滚动，
/// 避免把整段缩成看不清的小字。
/// </summary>
public class CuScrollClip : MonoBehaviour
{
    private static CuScrollClip inst;

    private readonly List<ScrollRect> srs = new List<ScrollRect>();
    private readonly Dictionary<int, float> applied = new Dictionary<int, float>();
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
            if ((++tick % 20) == 1 || srs.Count == 0)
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
                Fit(sr);
            }
        }
        catch { }
    }

    private static readonly Vector3 One = new Vector3(1f, 1f, 1f);

    private void Fit(ScrollRect sr)
    {
        RectTransform vp = sr.viewport;
        RectTransform ct = sr.content;
        if (!vp.gameObject.activeInHierarchy || !ct.gameObject.activeInHierarchy) return;

        float vh = vp.rect.height;
        float ch = ct.rect.height;
        if (vh < 2f || ch < 2f) return;

        float ratio = vh / ch;

        // ratio >= 0.38 视为"设置页这种略微超出一页"的内容 -> 缩放装下；
        // ratio 更小说明是长文本（语言的致谢段），保持原样滚动，别缩成蚂蚁字。
        float target = (ratio < 0.995f && ratio >= 0.38f) ? ratio : 1f;

        int key = sr.GetInstanceID();
        float prev;
        bool known = applied.TryGetValue(key, out prev);
        bool sameTarget = known && Mathf.Abs(prev - target) < 0.001f;
        bool sameScale = Mathf.Abs(ct.localScale.x - target) < 0.001f;
        if (sameTarget && sameScale) return;
        applied[key] = target;

        ct.localScale = target >= 0.999f ? One : new Vector3(target, target, 1f);

        bool scroll = target >= 0.999f;
        sr.vertical = scroll;
        sr.horizontal = false;
        if (!scroll)
        {
            // 装下了就不许拖，避免滑块/开关的拖动被 ScrollRect 抢走
            ct.anchoredPosition = Vector2.zero;
        }
    }
}
