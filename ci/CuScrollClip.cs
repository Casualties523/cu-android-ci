using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 滚动列表越界裁剪兜底。
///
/// 设置页的选项行是运行时用 Utils.Create 挂到 ScrollRect.content 上的，行高由
/// content.sizeDelta 动态撑开。Viewport 上的 RectMask2D 在这些行上不生效
/// （TMP 文字的 _ClipRect 链路在我们这套包里的表现不稳定），结果是列表末尾几行
/// 直接画到面板外面去（"布娃娃""医疗面板""制作菜单"露在边框下方）。
///
/// 这里不依赖 RectMask2D：直接按 Viewport 的世界矩形判断每一行是否越界，
/// 越界的 CanvasRenderer 设 cull=true 不绘制。滚动时 LateUpdate 每帧重算，
/// 滚回视野就自动恢复。不 SetActive，所以不会触发 VerticalLayoutGroup 重排跳动。
/// </summary>
public class CuScrollClip : MonoBehaviour
{
    private static CuScrollClip inst;

    private readonly List<ScrollRect> srs = new List<ScrollRect>();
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
            // ScrollRect 会随场景切换和设置页开关变化，定期重扫
            if ((++tick % 30) == 1 || srs.Count == 0)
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
                Clip(sr.viewport, sr.content);
            }
        }
        catch { }
    }

    private static void Clip(RectTransform viewport, RectTransform content)
    {
        if (viewport == null || content == null) return;
        if (!viewport.gameObject.activeInHierarchy || !content.gameObject.activeInHierarchy) return;

        Vector3[] vc = new Vector3[4];
        viewport.GetWorldCorners(vc);
        float vMinY = Mathf.Min(vc[0].y, vc[2].y);
        float vMaxY = Mathf.Max(vc[0].y, vc[2].y);

        Vector3[] cc = new Vector3[4];
        int n = content.childCount;
        for (int i = 0; i < n; i++)
        {
            RectTransform ch = content.GetChild(i) as RectTransform;
            if (ch == null) continue;
            ch.GetWorldCorners(cc);
            float cMinY = Mathf.Min(cc[0].y, cc[2].y);
            float cMaxY = Mathf.Max(cc[0].y, cc[2].y);
            bool visible = cMaxY > vMinY + 0.5f && cMinY < vMaxY - 0.5f;

            CanvasRenderer[] crs = ch.GetComponentsInChildren<CanvasRenderer>(true);
            for (int k = 0; k < crs.Length; k++)
            {
                if (crs[k] == null) continue;
                bool want = !visible;
                if (crs[k].cull != want) crs[k].cull = want;
            }
            // 被 cull 的行不该再吃点击（避免误触到看不见的选项）
            CanvasGroup cg = ch.GetComponent<CanvasGroup>();
            if (cg == null && !visible)
            {
                // 只在需要时加，避免每行都塞组件
                cg = ch.gameObject.AddComponent<CanvasGroup>();
            }
            if (cg != null)
            {
                float a = visible ? 1f : 0f;
                if (!Mathf.Approximately(cg.alpha, a)) cg.alpha = a;
                bool block = !visible;
                if (cg.blocksRaycasts != block) cg.blocksRaycasts = block;
            }
        }
    }
}
