using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TextCore.LowLevel;

/// <summary>
/// 运行时自建 TMP 动态字体（绕开 AssetRipper 导出的坏图集）。
///
/// 为什么要有这个：
///   PC 版原包的 unifont 是多张 1024 图集 + 运行时动态补字。AssetRipper 反导出时把它们
///   合成一张 4096x8192，而字形表的 UV 仍按原图集算 —— 坐标错位，汉字全部取错位置
///   （"简体中文" -> "漸固 爷"）。改 asset 里任何参数都救不回来，因为坏的是"表与图的关系"。
///
/// 做法：
///   不从导出的 .asset 读，直接用 TMP_API 从 OTF 现场造一张新字体资产，
///   然后把界面文字的 fallback 链里所有 unifont 换成它。
///   OTF 由 CI 拷到 Assets/Resources/CuFont/unifont.otf，所以运行时拿得到。
/// </summary>
public static class CuFontFix
{
    private const string OTF_PATH = "CuFont/unifont";
    private const int POINT_SIZE = 90;
    private const int PADDING = 9;
    private const int ATLAS = 1024;

    private static TMP_FontAsset dyn;
    private static bool ready;
    private static bool booted;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Boot()
    {
        if (booted) return;
        booted = true;
        try
        {
            Build();
        }
        catch (System.Exception e)
        {
            Debug.LogError("[CuFont] build failed: " + e);
        }
        try
        {
            // 场景加载钩子只能覆盖"加载时已在场景里"的文字。第 11 层那种世界里后生成的
            // 东西（EndLab 里的科学家 Talker、各种 NPC）是 WorldGeneration 运行时 Instantiate
            // 的，它们的 TMP 字体还指着导出时的坏 unifont —— 结果就是"人说话但一个字不显示"。
            // 所以再挂一只常驻物体，低频扫一遍，把新冒出来的文字也换成运行时那张动态字体。
            GameObject host = new GameObject("[CuFontSweep]");
            UnityEngine.Object.DontDestroyOnLoad(host);
            host.AddComponent<CuFontSweep>();
        }
        catch (System.Exception e)
        {
            Debug.LogError("[CuFont] sweep hook failed: " + e);
        }
        try
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
        }
        catch (System.Exception e)
        {
            Debug.LogError("[CuFont] hook failed: " + e);
        }
    }

    private static void Build()
    {
        Font font = Resources.Load<Font>(OTF_PATH);
        if (font == null)
        {
            Debug.LogError("[CuFont] OTF missing at Resources/" + OTF_PATH);
            return;
        }

        // 1024 图集是照 XiaoQ 实测可跑的配置来的；多图集打开，容量用完 TMP 自己扩容。
        dyn = TMP_FontAsset.CreateFontAsset(
            font, POINT_SIZE, PADDING, GlyphRenderMode.SDFAA,
            ATLAS, ATLAS, AtlasPopulationMode.Dynamic, true);

        if (dyn == null)
        {
            Debug.LogError("[CuFont] CreateFontAsset returned null");
            return;
        }

        dyn.name = "CuDynUnifont";
        ready = true;

        // 全局兜底也挂上，漏网的 Text 至少还能出字。
        try
        {
            List<TMP_FontAsset> gf = TMP_Settings.fallbackFontAssets;
            if (gf != null && !gf.Contains(dyn)) gf.Add(dyn);
        }
        catch (System.Exception e)
        {
            Debug.LogError("[CuFont] global fallback failed: " + e);
        }

        Debug.Log("[CuFont] dynamic unifont ready (" + POINT_SIZE + "pt/" + ATLAS + ")");
    }

    private static void OnSceneLoaded(Scene s, LoadSceneMode m)
    {
        try
        {
            Apply();
        }
        catch (System.Exception e)
        {
            Debug.LogError("[CuFont] apply failed: " + e);
        }
    }

    /// <summary>运行时造出来的动态 unifont（还没造好时为 null）。给控制台这类运行时才实例化的界面用。</summary>
    public static TMP_FontAsset Dynamic
    {
        get { return ready ? dyn : null; }
    }

    /// <summary>把场景里所有指向导出的 unifont 的字体/兜底链换成运行时那张。</summary>
    public static void Apply()
    {
        if (!ready || dyn == null) return;

        TMP_Text[] texts = Object.FindObjectsOfType<TMP_Text>(true);
        int swapped = 0;
        for (int i = 0; i < texts.Length; i++)
        {
            TMP_Text t = texts[i];
            if (t == null) continue;
            TMP_FontAsset f = t.font;
            if (f == dyn) continue;
            // 主字体本身就是 unifont（正文/设置项），直接换成动态版
            if (f != null && IsBad(f))
            {
                t.font = dyn;
                swapped++;
                continue;
            }
            // 其余字体：只清掉坏 unifont，再把动态版接到链尾
            if (f != null) Scrub(f);
        }

        // store 里还有一批没实例化的字体资产（预制体切场景时才会用到）
        TMP_FontAsset[] all = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
        for (int i = 0; i < all.Length; i++)
        {
            TMP_FontAsset f = all[i];
            if (f == null || f == dyn) continue;
            if (IsBad(f)) continue;
            Scrub(f);
        }

        Debug.Log("[CuFont] apply texts=" + texts.Length + " swapped=" + swapped);
    }

    private static bool IsBad(TMP_FontAsset f)
    {
        if (f == null || f == dyn) return false;
        string n = f.name;
        if (string.IsNullOrEmpty(n)) return false;
        return n.ToLower().Contains("unifont") || n == "CuDynUnifont";
    }

    private static void Scrub(TMP_FontAsset f)
    {
        if (f == null || f == dyn) return;
        List<TMP_FontAsset> list = f.fallbackFontAssetTable;
        if (list == null)
        {
            list = new List<TMP_FontAsset>();
            f.fallbackFontAssetTable = list;
        }
        bool dirty = false;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (list[i] == null || IsBad(list[i]))
            {
                list.RemoveAt(i);
                dirty = true;
            }
        }
        if (!list.Contains(dyn))
        {
            list.Add(dyn);
            dirty = true;
        }
        // 就地改 List 有时不会触发 TMP 的哈希失效，重挂一份确保生效
        if (dirty) f.fallbackFontAssetTable = new List<TMP_FontAsset>(list);
    }

    /// <summary>把新冒出来、字体还是坏 unifont 的文字换掉。给 CuFontSweep 定格调用。</summary>
    public static void SweepNew()
    {
        if (!ready || dyn == null) return;
        int swapped = 0;
        try
        {
            TMP_Text[] texts = Object.FindObjectsOfType<TMP_Text>(true);
            for (int i = 0; i < texts.Length; i++)
            {
                TMP_Text t = texts[i];
                if (t == null) continue;
                TMP_FontAsset f = t.font;
                if (f == null || f == dyn || !IsBad(f)) continue;
                t.font = dyn;
                swapped++;
            }
        }
        catch (System.Exception e)
        {
            Debug.LogError("[CuFont] sweep failed: " + e);
        }
        if (swapped > 0) Debug.Log("[CuFont] sweep swapped=" + swapped);
    }
}


/// <summary>
/// 低频扫新文字：把运行时才生成、字体还指着坏 unifont 的 TMP 换成动态字体。
/// 只在场景里的文字数量变了 / 发现坏字体时才动作，平时就是个空 Update。
/// </summary>
public class CuFontSweep : MonoBehaviour
{
    private float t;

    private void Update()
    {
        t += Time.unscaledDeltaTime;
        if (t < 1.0f) return;
        t = 0f;
        CuFontFix.SweepNew();
    }
}
