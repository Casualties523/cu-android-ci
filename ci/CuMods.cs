// CuMods.cs —— 签名模组加载器（实验版 v1：数据补丁 + 新物品注册）
// 设计要点：
//  1) 模组必须带 mod.sig（RSA-2048/SHA-256 签名，公钥编译进包），验签失败一律拒绝；
//  2) 不依赖游戏任何私有 API 的编译期绑定，ItemInfo 字段一律走反射按名匹配，
//     这样同一份加载器既能跑 1.0.2，也能跑字段一致的 7.0.1 快照；
//  3) 单个模组出错只记日志，不影响游戏启动。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEngine;

public static class CuMods
{
    public class ModRecord
    {
        public string id;
        public string type;
        public string source;
        public bool signatureOk;
        public bool applied;
        public string message = "";
        public int patchCount;
    }

    public static readonly List<ModRecord> All = new List<ModRecord>();
    private static bool _bootstrapped;
    private static bool _applied;
    private static bool _applying;

    public static string Summary
    {
        get
        {
            int ok = 0, bad = 0, patches = 0;
            for (int i = 0; i < All.Count; i++)
            {
                if (All[i].applied) ok++; else bad++;
                patches += All[i].patchCount;
            }
            return "mods " + All.Count + " ok=" + ok + " bad=" + bad + " patch=" + patches;
        }
    }

    public static string Detail()
    {
        if (All.Count == 0) return "mods: none";
        System.Text.StringBuilder sb = new System.Text.StringBuilder();
        for (int i = 0; i < All.Count; i++)
        {
            ModRecord m = All[i];
            sb.Append("\n  ").Append(m.id).Append(" [").Append(m.type).Append("] sig=")
              .Append(m.signatureOk ? "ok" : "BAD")
              .Append(" apply=").Append(m.applied ? "ok" : "no")
              .Append(" patch=").Append(m.patchCount)
              .Append(" ").Append(m.message);
        }
        return sb.ToString();
    }

    // ---------------- 扫描 ----------------

    private static List<string> Roots()
    {
        List<string> roots = new List<string>();
        try { roots.Add(Path.Combine(Application.persistentDataPath, "Mods")); } catch { }
        try { roots.Add("/sdcard/CUMods"); } catch { }
        return roots;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    public static void Boot()
    {
        Bootstrap();
    }

    public static void Bootstrap()
    {
        if (_bootstrapped) return;
        _bootstrapped = true;
        try { ScanAll(); }
        catch (Exception e) { Debug.LogError("[CuMods] scan failed: " + e); }
        Debug.Log("[CuMods] " + Summary + Detail());
    }

    private static void ScanAll()
    {
        // 1) 外部目录（用户自己拷进去的）
        List<string> roots = Roots();
        for (int r = 0; r < roots.Count; r++)
        {
            string root = roots[r];
            if (!Directory.Exists(root)) continue;
            string[] dirs;
            try { dirs = Directory.GetDirectories(root); }
            catch (Exception e) { Debug.LogWarning("[CuMods] 无法读取 " + root + ": " + e.Message); continue; }
            for (int i = 0; i < dirs.Length; i++)
            {
                try { LoadFromDisk(dirs[i]); }
                catch (Exception e) { AddBad(Path.GetFileName(dirs[i]), "disk", e.Message); }
            }
        }

        // 2) 打进包里的内置模组：Resources/Mods/index.txt 每行一个模组目录名，
        //    目录内放 mod.json.bytes 与 mod.sig.bytes（.bytes 保证被当成 TextAsset 打进包）
        TextAsset index = Resources.Load<TextAsset>("Mods/index");
        if (index == null) return;
        string[] lines = index.text.Replace("\r", "").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string dir = lines[i].Trim();
            if (dir.Length == 0 || dir.StartsWith("#")) continue;
            TextAsset jsonAsset = Resources.Load<TextAsset>("Mods/" + dir + "/mod.json");
            TextAsset sigAsset = Resources.Load<TextAsset>("Mods/" + dir + "/mod.sig");
            if (jsonAsset == null) { AddBad(dir, "bundled", "缺 mod.json"); continue; }
            try { LoadBundled(dir, jsonAsset.bytes, sigAsset != null ? sigAsset.bytes : null, "bundled:" + dir); }
            catch (Exception e) { AddBad(dir, "bundled", e.Message); }
        }
    }

    private static void LoadFromDisk(string dir)
    {
        string jsonPath = Path.Combine(dir, "mod.json");
        string sigPath = Path.Combine(dir, "mod.sig");
        if (!File.Exists(jsonPath)) { AddBad(Path.GetFileName(dir), "disk", "缺 mod.json"); return; }
        byte[] raw = File.ReadAllBytes(jsonPath);
        byte[] sig = File.Exists(sigPath) ? Convert.FromBase64String(File.ReadAllText(sigPath).Trim()) : null;
        LoadBytes(Path.GetFileName(dir), raw, sig, "disk:" + dir);
    }

    private static void LoadBundled(string id, byte[] raw, byte[] sig, string source)
    {
        byte[] sigBytes = null;
        if (sig != null)
        {
            string s = System.Text.Encoding.UTF8.GetString(sig).Trim();
            try { sigBytes = Convert.FromBase64String(s); } catch { sigBytes = null; }
        }
        LoadBytes(id, raw, sigBytes, source);
    }

    private static void LoadBytes(string id, byte[] raw, byte[] sig, string source)
    {
        ModRecord rec = new ModRecord();
        rec.id = id;
        rec.source = source;
        All.Add(rec);
        if (sig == null) { rec.message = "无签名文件，拒绝加载"; return; }
        rec.signatureOk = CuModCrypto.Verify(raw, sig);
        if (!rec.signatureOk) { rec.message = "验签失败（被改过或非本密钥签发）"; return; }

        JObject json;
        try { json = JObject.Parse(System.Text.Encoding.UTF8.GetString(raw)); }
        catch (Exception e) { rec.message = "json 解析失败: " + e.Message; return; }

        rec.type = (string)(json["type"] ?? "patch");
        string dirId = (string)json["id"];
        if (!string.IsNullOrEmpty(dirId)) rec.id = dirId;

        // 兼容声明：模组声明自己能跑在哪些版本上（1.0.2 / 7.0.1）
        JArray targets = json["targets"] as JArray;
        if (targets != null)
        {
            bool matched = false;
            for (int i = 0; i < targets.Count; i++)
            {
                string t = (string)targets[i];
                if (t == "1.0.2" || t == "7.0.1") matched = true;
            }
            if (!matched) { rec.message = "targets 不含 1.0.2/7.0.1，跳过"; return; }
        }
        rec.applied = true; // 验签通过即视为启用；真正应用在 OnItemsReady
        rec.message = "签名通过";
    }

    private static void AddBad(string id, string type, string msg)
    {
        ModRecord rec = new ModRecord();
        rec.id = id;
        rec.type = type;
        rec.source = type;
        rec.message = msg;
        All.Add(rec);
    }

    // ---------------- 应用 ----------------

    /// <summary>由 Item.SetupItems() 末尾调用；SetupItems 可能被多次调用，这里做幂等重放。</summary>
    public static void OnItemsReady()
    {
        if (_applying) return;
        _applying = true;
        _applied = true;
        try
        {
            if (Item.GlobalItems == null) { Debug.LogWarning("[CuMods] GlobalItems 为空，跳过应用"); return; }
            for (int i = 0; i < All.Count; i++)
            {
                ModRecord rec = All[i];
                if (!rec.applied) continue;
                try { ApplyOne(rec); }
                catch (Exception e)
                {
                    rec.applied = false;
                    rec.message = "应用失败: " + e.GetType().Name + " " + e.Message;
                    Debug.LogError("[CuMods] " + rec.id + " " + rec.message);
                }
            }
        }
        catch (Exception e) { Debug.LogError("[CuMods] OnItemsReady: " + e); }
        finally { _applying = false; }
        Debug.Log("[CuMods] applied -> " + Summary + Detail());
    }

    private static void ApplyOne(ModRecord rec)
    {
        // 重新读一次原始数据（保持单一来源：磁盘/内置）
        byte[] raw = null;
        if (rec.source.StartsWith("disk:"))
        {
            string p = Path.Combine(rec.source.Substring(5), "mod.json");
            if (File.Exists(p)) raw = File.ReadAllBytes(p);
        }
        else if (rec.source.StartsWith("bundled:"))
        {
            TextAsset ta = Resources.Load<TextAsset>("Mods/" + rec.source.Substring(8) + "/mod.json");
            if (ta != null) raw = ta.bytes;
        }
        if (raw == null) { rec.message = "应用阶段读不到 mod.json"; rec.applied = false; return; }

        JObject json = JObject.Parse(System.Text.Encoding.UTF8.GetString(raw));
        string type = (string)(json["type"] ?? "patch");

        if (type == "patch")
        {
            JArray patches = json["patches"] as JArray;
            if (patches == null) { rec.message = "patch 模组缺 patches"; return; }
            int done = 0;
            for (int i = 0; i < patches.Count; i++)
            {
                JObject p = patches[i] as JObject;
                if (p == null) continue;
                string itemId = (string)p["item"];
                JObject set = p["set"] as JObject;
                if (string.IsNullOrEmpty(itemId) || set == null) continue;
                if (!Item.GlobalItems.ContainsKey(itemId)) { Debug.LogWarning("[CuMods] " + rec.id + ": 没有物品 " + itemId); continue; }
                ItemInfo info = Item.GlobalItems[itemId];
                foreach (JProperty prop in set.Properties())
                {
                    if (SetField(info, prop.Name, prop.Value)) done++;
                    else Debug.LogWarning("[CuMods] " + rec.id + ": 字段不存在或类型不符 " + itemId + "." + prop.Name);
                }
            }
            rec.patchCount = done;
            rec.message = "已应用 " + done + " 处字段";
        }
        else if (type == "newitem")
        {
            JObject def = json["item"] as JObject;
            string itemId = (string)(json["itemId"] ?? json["id"]);
            if (def == null || string.IsNullOrEmpty(itemId)) { rec.message = "newitem 缺 item/itemId"; return; }
            if (Item.GlobalItems.ContainsKey(itemId)) { rec.message = "id 与原版冲突，拒绝覆盖"; return; }
            ItemInfo info = new ItemInfo();
            int n = 0;
            foreach (JProperty prop in def.Properties()) if (SetField(info, prop.Name, prop.Value)) n++;
            info.SetTags();
            Item.GlobalItems[itemId] = info;
            rec.patchCount = n;
            rec.message = "已注册新物品 " + itemId + "（v1 仅注册，生成预制体待 v2）";
        }
        else
        {
            rec.message = "未知 type: " + type;
            rec.applied = false;
        }
    }

    private static bool SetField(object target, string name, JToken value)
    {
        Type t = target.GetType();
        FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.Instance);
        if (f != null)
        {
            try
            {
                object v = ConvertToken(value, f.FieldType);
                if (v == null && f.FieldType != typeof(string)) return false;
                f.SetValue(target, v);
                return true;
            }
            catch { return false; }
        }
        PropertyInfo pi = t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        if (pi != null && pi.CanWrite)
        {
            try
            {
                object v = ConvertToken(value, pi.PropertyType);
                if (v == null && pi.PropertyType != typeof(string)) return false;
                pi.SetValue(target, v, null);
                return true;
            }
            catch { return false; }
        }
        return false;
    }

    private static object ConvertToken(JToken tok, Type t)
    {
        if (t == typeof(string)) return (string)tok;
        if (t == typeof(int)) return (int)tok;
        if (t == typeof(float)) return (float)tok;
        if (t == typeof(bool)) return (bool)tok;
        if (t == typeof(byte)) return (byte)(int)tok;
        if (t == typeof(double)) return (double)tok;
        if (t.IsEnum) return Enum.Parse(t, (string)tok, true);
        return tok.ToObject(t);
    }
}
