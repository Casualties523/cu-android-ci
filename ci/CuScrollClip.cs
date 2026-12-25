using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 只做一件事：设置页切 tab 时把滚动位置拉回顶部。
///
/// 【裁剪不在这里做了，交还给 Unity 的 RectMask2D】
/// r57 ~ r73 一直在手搓裁剪：往材质写 _ClipRect。两个方向都试过（世界坐标、对象局部坐标），
/// 都没裁。真正的原因是 CuUiFit 里那段代码每 20 帧把 viewport 上的 RectMask2D 和 Mask
/// 强制 enabled=false —— 等于把 Unity 自带的裁剪通道关掉，然后自己手搓一个坐标系还填错了量级。
/// 两边同时失效，所以一版都没成。
///
/// r74 起裁剪完全交给 RectMask2D（CuUiFit 里负责挂上并启用），这里不要再碰材质，
/// 否则会和它抢同一份 _ClipRect。
/// </summary>
public class CuScrollClip : MonoBehaviour
{
    private static CuScrollClip inst;

    private readonly List<ScrollRect> srs = new List<ScrollRect>();
    // viewportId -> 当前页的「指纹」。只看子项数不够：不同 tab 行数可能相同，
    // 那种情况切页不会触发回位，就停在上一页的滚动位置了。
    // 用「数量 + 首尾子项名」做指纹，换页必变。
    private readonly Dictionary<int, string> lastSig = new Dictionary<int, string>();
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
                if (!sr.viewport.gameObject.activeInHierarchy || !sr.content.gameObject.activeInHierarchy) continue;

                int vpId = sr.viewport.GetInstanceID();
                int cc = sr.content.childCount;
                string sig = cc + "|";
                if (cc > 0)
                {
                    sig += sr.content.GetChild(0).name + "|" + sr.content.GetChild(cc - 1).name;
                }
                string prev;
                if (lastSig.TryGetValue(vpId, out prev) && prev != sig)
                {
                    // 换页了：新页从第一行开始，别停在上一页的滚动位置
                    sr.StopMovement();
                    sr.content.anchoredPosition = Vector2.zero;
                    sr.verticalNormalizedPosition = 1f;
                }
                lastSig[vpId] = sig;
            }
        }
        catch { }
    }
}
