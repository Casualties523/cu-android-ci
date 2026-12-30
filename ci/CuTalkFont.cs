// CuTalkFont.cs —— 把"说话/名牌"这类世界文字的字体换成正文字体。
//
// 症状（第 11 层员工）：句子中间有断处，后面的字干脆不显示。
// 原因：NPC 的 TalkText / 名牌用的是 ScienceUnifont —— 那是个备用字体，只挂了一张
// 1024x1024 的空图集，字形表是空的，全靠运行时按需现烤。中文一句十几个字就把 1024 图集
// 烤满，TMP 烤不进去的字符直接跳过，于是句子从中间开始缺字。
// 正文字体 unifont 就不一样：预烤了 2442 个汉字、多图集自动扩容、fallback 还接了
// NotoAscii + unifont 自己，同样的句子不会掉字。
//
// 做法：低频扫一遍场景里的 TMP，凡是字体名带 unifont/spare 但字形表为空的，换成 unifont。
// 只换字体，不动位置/大小/颜色，也不碰它原有的 fallback 链。
using System.Collections.Generic;
using TMPro;
using UnityEngine;

public static class CuTalkFont
{
    private static TMP_FontAsset main;
    private static bool tried;
    private static int swappedTotal;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Boot()
    {
        GameObject host = new GameObject("[CuTalkFont]");
        Object.DontDestroyOnLoad(host);
        host.AddComponent<CuTalkFontTick>();
    }

    private static TMP_FontAsset Main
    {
        get
        {
            if (tried) return main;
            tried = true;
            try
            {
                TMP_FontAsset[] all = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
                for (int i = 0; i < all.Length; i++)
                {
                    TMP_FontAsset f = all[i];
                    if (f == null) continue;
                    if (f.name != "unifont") continue;
                    main = f;
                    break;
                }
            }
            catch (System.Exception e)
            {
                Debug.LogError("[CuTalk] find unifont: " + e);
            }
            if (main == null) Debug.LogWarning("[CuTalk] main unifont not found");
            return main;
        }
    }

    /// <summary>字形表是否为空的"备用"字体（现烤一张小图集顶不住整句中文）。</summary>
    private static bool IsSparse(TMP_FontAsset f)
    {
        if (f == null || f == main) return false;
        try
        {
            if (f.characterTable != null && f.characterTable.Count >= 200) return false;
            string n = (f.name == null) ? "" : f.name.ToLowerInvariant();
            return n.Contains("unifont") || n.Contains("science") || n.Contains("spare");
        }
        catch { return false; }
    }

    public static void Sweep()
    {
        TMP_FontAsset m = Main;
        if (m == null) return;
        int n = 0;
        try
        {
            TMP_Text[] texts = Object.FindObjectsOfType<TMP_Text>(true);
            for (int i = 0; i < texts.Length; i++)
            {
                TMP_Text t = texts[i];
                if (t == null) continue;
                if (!IsSparse(t.font)) continue;
                t.font = m;
                n++;
            }
        }
        catch (System.Exception e)
        {
            Debug.LogError("[CuTalk] sweep: " + e);
        }
        if (n > 0)
        {
            swappedTotal += n;
            Debug.Log("[CuTalk] swapped=" + n + " total=" + swappedTotal);
        }
    }
}

/// <summary>低频驱动器：世界生成时才 Instantiate 的 NPC 文字不会被场景加载钩子扫到。</summary>
public class CuTalkFontTick : MonoBehaviour
{
    private float t;

    private void Update()
    {
        t += Time.unscaledDeltaTime;
        if (t < 1f) return;
        t = 0f;
        CuTalkFont.Sweep();
    }
}
