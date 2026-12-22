// CuModAssets.cs —— 模组资源层（v2 第一步：贴图装载 + 完整性校验）
//
// 两条来源、两套信任模型：
//   1) 外部目录（Android/data/<pkg>/files/Mods/<id>/ 或 /sdcard/CUMods/<id>/）
//      资源必须在 mod.json 的 "assets" 里声明 sha256，逐字节校验；未声明的文件一律拒绝。
//      这样签名保护的不只是 mod.json —— 改一个 png 也过不去。
//   2) 包内内置模组（Assets/Resources/Mods/<id>/）
//      直接走 Resources.Load<Texture2D>，不再算哈希：内容在 APK 里，已由 APK 签名保护。
//
// PNG 解码与 Sprite 创建都失败即返回 null，绝不抛异常打断游戏。
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UnityEngine;

public static class CuModAssets
{
    public static int TexOk, TexFail, SpriteCount;
    private static readonly Dictionary<string, Texture2D> _texCache = new Dictionary<string, Texture2D>();
    private static readonly Dictionary<string, Sprite> _spriteCache = new Dictionary<string, Sprite>();

    public static string Summary
    {
        get { return "tex ok=" + TexOk + " fail=" + TexFail + " sprites=" + SpriteCount; }
    }

    public static void ClearCache()
    {
        _texCache.Clear();
        _spriteCache.Clear();
        TexOk = TexFail = SpriteCount = 0;
    }

    // ---------------- 取原始字节 + 校验 ----------------

    /// <summary>取模组资源字节。外部目录的包必须声明 sha256 且校验通过，否则返回 null。</summary>
    public static byte[] ReadAsset(string modId, string file, out string why)
    {
        why = null;
        CuMods.ModRecord rec = CuMods.Find(modId);
        if (rec == null) { why = "没有模组 " + modId; return null; }
        if (!rec.signatureOk) { why = "mod.json 验签未通过"; return null; }

        if (rec.source != null && rec.source.StartsWith("bundled:"))
        {
            // 内置：不在这里读，交给 LoadTexture 走 Resources
            why = "bundled";
            return null;
        }

        string dir = rec.source != null && rec.source.StartsWith("disk:")
            ? rec.source.Substring(5)
            : null;
        if (dir == null) { why = "未知来源"; return null; }

        string path = Path.Combine(dir, file.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path)) { why = "缺文件 " + file; return null; }

        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); }
        catch (Exception e) { why = "读失败 " + e.Message; return null; }

        string declared = DeclaredSha(rec, file);
        if (string.IsNullOrEmpty(declared)) { why = "mod.json 未声明 assets[" + file + "] 的 sha256，拒绝加载"; return null; }

        string actual = Sha256Hex(bytes);
        if (!string.Equals(actual, declared, StringComparison.OrdinalIgnoreCase))
        {
            why = "sha256 不符（文件被改过）";
            return null;
        }
        return bytes;
    }

    private static string DeclaredSha(CuMods.ModRecord rec, string file)
    {
        JObject json = CuMods.JsonOf(rec.id);
        if (json == null) return null;
        JObject assets = json["assets"] as JObject;
        if (assets == null) return null;
        JToken v = assets[file];
        if (v == null) v = assets[file.Replace('/', '\\')];
        return v != null ? (string)v : null;
    }

    public static string Sha256Hex(byte[] data)
    {
        using (SHA256 sha = SHA256.Create())
        {
            byte[] h = sha.ComputeHash(data);
            System.Text.StringBuilder sb = new System.Text.StringBuilder(h.Length * 2);
            for (int i = 0; i < h.Length; i++) sb.Append(h[i].ToString("x2"));
            return sb.ToString();
        }
    }

    // ---------------- 装载 ----------------

    public static Texture2D LoadTexture(string modId, string file)
    {
        string key = modId + "/" + file;
        Texture2D cached;
        if (_texCache.TryGetValue(key, out cached) && cached != null) return cached;

        Texture2D tex = null;
        CuMods.ModRecord rec = CuMods.Find(modId);

        if (rec != null && rec.source != null && rec.source.StartsWith("bundled:"))
        {
            // 内置：Unity 已把 png 导入成 Texture2D 资源
            string resPath = "Mods/" + rec.source.Substring(8) + "/" + StripExt(file);
            try { tex = Resources.Load<Texture2D>(resPath); }
            catch (Exception e) { Debug.LogWarning("[CuModAssets] Resources.Load " + resPath + ": " + e.Message); }
            if (tex == null) { TexFail++; Debug.LogWarning("[CuModAssets] 内置贴图缺失 " + resPath); return null; }
        }
        else
        {
            string why;
            byte[] bytes = ReadAsset(modId, file, out why);
            if (bytes == null) { TexFail++; Debug.LogWarning("[CuModAssets] " + modId + "/" + file + ": " + why); return null; }
            try
            {
                tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!tex.LoadImage(bytes)) { TexFail++; Debug.LogWarning("[CuModAssets] 解码失败 " + file); return null; }
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Bilinear;
            }
            catch (Exception e) { TexFail++; Debug.LogWarning("[CuModAssets] " + file + ": " + e.Message); return null; }
        }

        TexOk++;
        _texCache[key] = tex;
        return tex;
    }

    public static Sprite LoadSprite(string modId, string file, float pixelsPerUnit)
    {
        string key = modId + "/" + file + "@" + pixelsPerUnit;
        Sprite cached;
        if (_spriteCache.TryGetValue(key, out cached) && cached != null) return cached;

        Texture2D tex = LoadTexture(modId, file);
        if (tex == null) return null;

        Sprite sp = null;
        try
        {
            sp = Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f), pixelsPerUnit);
            if (sp != null) sp.name = Path.GetFileNameWithoutExtension(file);
        }
        catch (Exception e) { Debug.LogWarning("[CuModAssets] Sprite.Create " + file + ": " + e.Message); return null; }

        if (sp == null) return null;
        SpriteCount++;
        _spriteCache[key] = sp;
        return sp;
    }

    /// <summary>模组声明了哪些资源（用于面板展示与预检）。</summary>
    public static List<string> DeclaredFiles(string modId)
    {
        List<string> list = new List<string>();
        JObject json = CuMods.JsonOf(modId);
        if (json == null) return list;
        JObject assets = json["assets"] as JObject;
        if (assets == null) return list;
        foreach (JProperty p in assets.Properties()) list.Add(p.Name);
        return list;
    }

    private static string StripExt(string file)
    {
        int dot = file.LastIndexOf('.');
        return dot > 0 ? file.Substring(0, dot) : file;
    }
}
