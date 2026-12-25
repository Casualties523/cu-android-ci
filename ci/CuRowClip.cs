using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 设置页滚动列表：把整行落在 Viewport 之外的行收起来。
///
/// 【为什么不是 shader 裁剪】
/// r57 ~ r74 一直在材质上做 _ClipRect。r74 的实机结论是：
/// 行的背景框被 Mask 正常裁掉了（控制页那几行只剩文字、黑底白框没了），
/// 说明 Unity 自带的裁剪通道是通的，唯独 TMP 文字不裁。
/// TMP 用的是我们重写的 CuTMP shader，它拿 v.vertex.xy（对象局部空间）
/// 去和 _ClipRect（CanvasRenderer / RectMask2D 给的 canvas 空间矩形）比，
/// 两个空间差着一个 pivot 偏移和层级缩放，怎么填都对不上。
///
/// 所以这里彻底不碰 shader、不碰 _ClipRect，改成几何判断：
/// 用世界坐标比较每行和 Viewport 的矩形，整行在外就把这一行所有
/// CanvasRenderer 的 alpha 归零。
///
/// 为什么不会出现「裁掉半行留个缺口」：Viewport 底边比 Panel 底边高 56 单位，
/// 而一行最多 35 单位高，只藏「整行在外」的行，半行露出也越不过面板边框。
///
/// 为什么不碰 blocksRaycasts：r58 那次把可见行的点击挡掉，整页点不动、滑块拖不动。
/// 这里只改 alpha，交互完全不碰。
/// </summary>
public class CuRowClip : MonoBehaviour
{
    private static CuRowClip inst;

    private readonly List<ScrollRect> srs = new List<ScrollRect>();
    private readonly Vector3[] vc = new Vector3[4];
    private readonly Vector3[] rc = new Vector3[4];
    private readonly List<CanvasRenderer> buf = new List<CanvasRenderer>();
    private int tick;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (inst != null) return;
        GameObject go = new GameObject("CuRowClip");
        Object.DontDestroyOnLoad(go);
        inst = go.AddComponent<CuRowClip>();
    }

    private void LateUpdate()
    {
        try
        {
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

            for (int i = 0; i < srs.Count; i++) DoOne(srs[i]);
        }
        catch { }
    }

    private void DoOne(ScrollRect sr)
    {
        if (sr == null || sr.viewport == null || sr.content == null) return;
        RectTransform vp = sr.viewport;
        RectTransform ct = sr.content;
        if (!vp.gameObject.activeInHierarchy || !ct.gameObject.activeInHierarchy) return;

        vp.GetWorldCorners(vc);
        float vpY0 = Mathf.Min(vc[0].y, vc[2].y);
        float vpY1 = Mathf.Max(vc[0].y, vc[2].y);

        int n = ct.childCount;
        for (int i = 0; i < n; i++)
        {
            RectTransform row = ct.GetChild(i) as RectTransform;
            if (row == null) continue;
            row.GetWorldCorners(rc);
            float y0 = Mathf.Min(rc[0].y, rc[2].y);
            float y1 = Mathf.Max(rc[0].y, rc[2].y);
            // 整行都在 Viewport 里才留，只要有一截在外就收起来
            bool inside = (y0 >= vpY0 - 0.5f) && (y1 <= vpY1 + 0.5f);
            SetRowAlpha(row, inside ? 1f : 0f);
        }
    }

    private void SetRowAlpha(RectTransform row, float a)
    {
        buf.Clear();
        row.GetComponentsInChildren(true, buf);
        for (int i = 0; i < buf.Count; i++)
        {
            CanvasRenderer cr = buf[i];
            if (cr != null) cr.SetAlpha(a);
        }
    }
}
