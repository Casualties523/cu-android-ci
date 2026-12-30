// CuRes.cs —— 预制体路由层（v2 第二步）
//
// 游戏里物品/实体的预制体全部靠 Resources.Load(<id>) 拿，而 Unity 的 Resources.Load
// 无法在运行时注入自定义对象。所以给这些「按 id 取预制体」的站点加一层：
//   CuRes.Load(id) → 先查模组表，miss 再回落 Resources.Load(id)
// 行为与原来完全一致，只有模组注册过的 id 才会走新表。
//
// 模组新物品的模板是「克隆原版预制体」得到的：改成新 id、换 Sprite。
// 模板必须留在场景里且是 active 的，否则 Instantiate 出来的实例也是 inactive（物品会隐形），
// 因此模板被挪到极远处，相机看不见、也不影响玩法。
using System;
using System.Collections.Generic;
using UnityEngine;

public static class CuRes
{
    private static readonly Dictionary<string, GameObject> _mod = new Dictionary<string, GameObject>();
    public static int Registered;

    /// <summary>只查原版 Resources，不走模组表（用于取克隆源）。</summary>
    public static GameObject LoadFromGame(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        try { return Resources.Load(id) as GameObject; }
        catch (Exception e) { Debug.LogWarning("[CuRes] Resources.Load(" + id + "): " + e.Message); return null; }
    }

    public static GameObject Load(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        GameObject go;
        if (_mod.TryGetValue(id, out go) && go != null) return go;
        return LoadFromGame(id);
    }

    /// <summary>
    /// 反导出精灵兜底：AssetRipper 导出的 Sprite 资产偶尔带着坏掉的网格/UV 数据，
    /// 挂到 Image 上就渲染成一个白方块（原版是有图的，比如骨头/脱臼图标）。
    /// 这里用同一张贴图现场造一个等效 Sprite —— 尺寸、轴心都沿用资产里的值，
    /// 贴图没加载出来就原样返回，不制造新的空白。
    /// </summary>
    public static Sprite FixSprite(Sprite s, float ppu, string tag)
    {
        if (s == null) { Debug.LogWarning("[CuRes] sprite null: " + tag); return s; }
        Texture2D tex = null;
        try { tex = s.texture; } catch { }
        if (tex == null) { Debug.LogWarning("[CuRes] sprite tex null: " + tag + " (" + s.name + ")"); return s; }
        try
        {
            Rect r = s.rect;
            if (r.width <= 0f || r.height <= 0f) r = new Rect(0f, 0f, tex.width, tex.height);
            Vector2 piv = new Vector2(s.pivot.x / Mathf.Max(1f, r.width), s.pivot.y / Mathf.Max(1f, r.height));
            Sprite made = Sprite.Create(tex, r, piv, (ppu > 0f) ? ppu : s.pixelsPerUnit, 0, SpriteMeshType.FullRect);
            made.name = s.name + "_cu";
            Debug.Log("[CuRes] sprite rebuilt: " + tag + " " + s.name + " " + r.width + "x" + r.height
                + " ppu" + ((ppu > 0f) ? ppu : s.pixelsPerUnit) + " tex" + tex.width + "x" + tex.height);
            return made;
        }
        catch (Exception e)
        {
            Debug.LogWarning("[CuRes] FixSprite " + tag + ": " + e.Message);
            return s;
        }
    }

    public static bool Has(string id)
    {
        return !string.IsNullOrEmpty(id) && _mod.ContainsKey(id);
    }

    /// <summary>仅测试用：清空注册表。</summary>
    public static void ClearForTest()
    {
        _mod.Clear();
        Registered = 0;
    }

    /// <summary>所有已注册的模板（给控制台 spawn 补全用）。</summary>
    public static List<GameObject> AllTemplates()
    {
        List<GameObject> list = new List<GameObject>();
        foreach (KeyValuePair<string, GameObject> kv in _mod)
            if (kv.Value != null) list.Add(kv.Value);
        return list;
    }

    /// <summary>注册一个新物品的预制体模板。</summary>
    public static void Register(string id, GameObject template)
    {
        if (string.IsNullOrEmpty(id) || template == null) return;
        _mod[id] = template;
        Registered++;
    }

    /// <summary>克隆原版预制体并改造成新物品：换 name / id / sprite / 尺寸。</summary>
    public static GameObject CloneAs(string sourceId, string newId, Sprite sprite, Vector2? size)
    {
        GameObject src = LoadFromGame(sourceId);
        if (src == null) { Debug.LogWarning("[CuRes] 克隆源不存在: " + sourceId); return null; }

        GameObject clone = null;
        try { clone = UnityEngine.Object.Instantiate(src); }
        catch (Exception e) { Debug.LogWarning("[CuRes] Instantiate " + sourceId + ": " + e.Message); return null; }
        if (clone == null) return null;

        clone.name = newId;
        try { UnityEngine.Object.DontDestroyOnLoad(clone); } catch { }
        // 模板留在场景外，避免挡住镜头；不能 SetActive(false)，否则实例化出来也是关闭的
        try { clone.transform.position = new Vector3(10000f, 10000f, 0f); } catch { }

        Item it = clone.GetComponent<Item>();
        if (it != null) it.id = newId;

        SpriteRenderer sr = clone.GetComponent<SpriteRenderer>();
        if (sr != null)
        {
            if (sprite != null)
            {
                sr.sprite = sprite;
                if (size == null && sprite.texture != null && sprite.texture.width > 0)
                {
                    // 没给尺寸时按原比例推一个，免得新图被拉成 0.75×1.75 的旧框
                    float w = sprite.texture.width / 100f;
                    float h = sprite.texture.height / 100f;
                    sr.size = new Vector2(w, h);
                }
            }
            if (size != null) sr.size = size.Value;
        }

        // 注意：这里只改 name / Item.id / sprite / size —— 任何组件状态（Collider.enabled、
        // Rigidbody.simulated 等）都会被复制到实例上，所以模板上不能动，否则新物品会捡不起来。

        return clone;
    }
}
