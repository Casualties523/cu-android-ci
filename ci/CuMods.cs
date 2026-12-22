// CuMods.cs —— 签名模组加载器（v1.1：数据层）
// 设计要点：
//  1) 模组必须带 mod.sig（RSA-2048/SHA-256，公钥编译进包），验签失败一律拒绝；
//  2) 不绑定任何私有 API：ItemInfo 字段全部按名反射匹配，同一份加载器既能跑 1.0.2，
//     也能跑字段基本一致的 7.0.1 快照（缺字段降级、不抛异常）；
//  3) 单个模组出错只记日志，不拦截游戏启动；strict 模式可把「有字段没写进去」当失败。
using System;
using System.Collections;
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
        public int order;
        public bool strict;
        public bool signatureOk;
        public bool applied;
        public string message = "";
        public int fieldsOk;
        public int fieldsFail;
        public readonly List<string> log = new List<string>();

        public void Note(string s)
        {
            if (log.Count < 6) log.Add(s);
        }
    }

    public static readonly List<ModRecord> All = new List<ModRecord>();
    private static bool _bootstrapped;
    private static bool _applying;

    public static string GameVersion
    {
        get { try { return Application.version; } catch { return "?"; } }
    }

    public static string Summary
    {
        get
        {
            int ok = 0, bad = 0, f = 0, miss = 0;
            for (int i = 0; i < All.Count; i++)
            {
                if (All[i].applied) ok++; else bad++;
                f += All[i].fieldsOk;
                miss += All[i].fieldsFail;
            }
            return "mods " + All.Count + " ok=" + ok + " bad=" + bad + " fields=" + f + " miss=" + miss;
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
              .Append(" fields=").Append(m.fieldsOk).Append("/").Append(m.fieldsOk + m.fieldsFail)
              .Append(" ").Append(m.message);
            for (int j = 0; j < m.log.Count; j++) sb.Append("\n     - ").Append(m.log[j]);
        }
        return sb.ToString();
    }

    // ---------------- 启动 / 扫描 ----------------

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
        All.Sort(delegate (ModRecord a, ModRecord b)
        {
            int c = a.order.CompareTo(b.order);
            return c != 0 ? c : string.CompareOrdinal(a.id, b.id);
        });
        Debug.Log("[CuMods] game=" + GameVersion + " " + Summary + Detail());
    }

    /// <summary>主模组目录：Android/data/<pkg>/files/Mods，免权限可写。</summary>
    public static string PrimaryDir
    {
        get
        {
            try { return Path.Combine(Application.persistentDataPath, "Mods"); }
            catch { return "?"; }
        }
    }

    private static List<string> Roots()
    {
        List<string> roots = new List<string>();
        try { roots.Add(PrimaryDir); } catch { }
        try { roots.Add("/sdcard/CUMods"); } catch { }
        return roots;
    }

    /// <summary>把包内的内置模组落盘到主目录一次，让用户在文件管理器里看得见、改得动。</summary>
    private static void SeedBundled(string dir, byte[] raw, byte[] sig)
    {
        try
        {
            string dst = Path.Combine(PrimaryDir, dir);
            string jsonPath = Path.Combine(dst, "mod.json");
            if (File.Exists(jsonPath)) return;              // 已存在（用户可能改过）不覆盖
            Directory.CreateDirectory(dst);
            File.WriteAllBytes(jsonPath, raw);
            if (sig != null) File.WriteAllBytes(Path.Combine(dst, "mod.sig"), sig);
            Debug.Log("[CuMods] seeded " + dir + " -> " + dst);
        }
        catch (Exception e) { Debug.LogWarning("[CuMods] seed " + dir + " failed: " + e.Message); }
    }

    private static bool HasId(string id)
    {
        for (int i = 0; i < All.Count; i++) if (All[i].id == id) return true;
        return false;
    }

    private static void ScanAll()
    {
        // 1) 外部目录（用户自己拷进去的）——先扫，外部同 id 优先级高于内置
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

        // 2) 打进包里的内置模组：Resources/Mods/index.txt 一行一个目录名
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
            byte[] sigBytes = sigAsset != null ? sigAsset.bytes : null;
            SeedBundled(dir, jsonAsset.bytes, sigBytes);
            try
            {
                LoadBundled(dir, jsonAsset.bytes, sigBytes, "bundled:" + dir);
                // 去重：外部同名包已加载时，内置这份作废（外部优先）
                ModRecord last = All[All.Count - 1];
                for (int k = 0; k < All.Count - 1; k++)
                {
                    if (All[k].id == last.id)
                    {
                        All.RemoveAt(All.Count - 1);
                        All[k].Note("外部同 id 包覆盖了内置包");
                        break;
                    }
                }
            }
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
        if (!rec.signatureOk) { rec.message = "验签失败（被改过或不是本密钥签发）"; return; }

        JObject json;
        try { json = JObject.Parse(System.Text.Encoding.UTF8.GetString(raw)); }
        catch (Exception e) { rec.message = "json 解析失败: " + e.Message; return; }

        rec.type = (string)(json["type"] ?? "patch");
        string declaredId = (string)json["id"];
        if (!string.IsNullOrEmpty(declaredId)) rec.id = declaredId;
        rec.order = json["order"] != null ? (int)json["order"] : 0;
        rec.strict = json["strict"] != null && (bool)json["strict"];

        int schema = json["schemaVersion"] != null ? (int)json["schemaVersion"] : 1;
        if (schema > 2)
        {
            rec.message = "schemaVersion=" + schema + " 高于本加载器支持的 2，拒绝加载";
            return;
        }
        if (schema < 2) rec.Note("schemaVersion<2，按兼容模式读取");

        // 兼容声明：模组声明能跑在哪些版本上
        JArray targets = json["targets"] as JArray;
        if (targets != null)
        {
            bool matched = false;
            for (int i = 0; i < targets.Count; i++)
            {
                string t = (string)targets[i];
                if (t == "1.0.2" || t == "7.0.1") matched = true;
            }
            if (!matched)
            {
                rec.message = "targets 不含 1.0.2/7.0.1，跳过";
                return;
            }
            string gv = GameVersion;
            bool inList = false;
            for (int i = 0; i < targets.Count; i++) if ((string)targets[i] == gv) inList = true;
            if (!string.IsNullOrEmpty(gv) && gv != "?" && !inList)
                rec.Note("本机版本 " + gv + " 不在 targets 内，按字段降级加载");
        }

        rec.applied = true;
        rec.message = "签名通过，待应用";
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

    /// <summary>由 Item.SetupItems() 末尾调用；SetupItems 可能被多次调用，这里每次重放（幂等）。</summary>
    public static void OnItemsReady()
    {
        if (_applying) return;
        _applying = true;
        try
        {
            if (Item.GlobalItems == null) { Debug.LogWarning("[CuMods] GlobalItems 为空，跳过应用"); return; }
            CheckRequires();
            for (int i = 0; i < All.Count; i++)
            {
                ModRecord rec = All[i];
                if (!rec.applied) continue;
                rec.fieldsOk = 0;
                rec.fieldsFail = 0;
                rec.log.Clear();
                try { ApplyOne(rec); }
                catch (Exception e)
                {
                    rec.applied = false;
                    rec.message = "应用失败: " + e.GetType().Name + " " + e.Message;
                    Debug.LogError("[CuMods] " + rec.id + " " + rec.message);
                }
                if (rec.strict && rec.fieldsFail > 0)
                {
                    rec.applied = false;
                    rec.message = "strict 模式：有 " + rec.fieldsFail + " 个字段没写进去，整包判失败";
                }
            }
        }
        catch (Exception e) { Debug.LogError("[CuMods] OnItemsReady: " + e); }
        finally { _applying = false; }
        try { BuildEntities(); }
        catch (Exception e) { Debug.LogError("[CuMods] BuildEntities: " + e); }
        Debug.Log("[CuMods] applied -> " + Summary + Detail());
    }

    /// <summary>requires 依赖检查：依赖的模组必须存在且验签通过，缺了只停掉自己。</summary>
    private static void CheckRequires()
    {
        for (int i = 0; i < All.Count; i++)
        {
            ModRecord rec = All[i];
            if (!rec.applied) continue;
            JObject json = ReadJson(rec);
            if (json == null) continue;
            JArray req = json["requires"] as JArray;
            if (req == null) continue;
            for (int r = 0; r < req.Count; r++)
            {
                string need = (string)req[r];
                bool found = false;
                for (int k = 0; k < All.Count; k++)
                    if (All[k].id == need && All[k].applied && All[k].signatureOk) found = true;
                if (!found)
                {
                    rec.applied = false;
                    rec.message = "缺少依赖模组 " + need + "，跳过";
                    Debug.LogWarning("[CuMods] " + rec.id + ": " + rec.message);
                }
            }
        }
    }

    public static ModRecord Find(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        for (int i = 0; i < All.Count; i++) if (All[i].id == id) return All[i];
        return null;
    }

    public static JObject JsonOf(string id)
    {
        ModRecord rec = Find(id);
        return rec == null ? null : ReadJson(rec);
    }

    private static JObject ReadJson(ModRecord rec)
    {
        byte[] raw = ReadRaw(rec);
        if (raw == null) return null;
        try { return JObject.Parse(System.Text.Encoding.UTF8.GetString(raw)); }
        catch { return null; }
    }

    private static byte[] ReadRaw(ModRecord rec)
    {
        if (rec.source.StartsWith("disk:"))
        {
            string p = Path.Combine(rec.source.Substring(5), "mod.json");
            if (File.Exists(p)) return File.ReadAllBytes(p);
        }
        else if (rec.source.StartsWith("bundled:"))
        {
            TextAsset ta = Resources.Load<TextAsset>("Mods/" + rec.source.Substring(8) + "/mod.json");
            if (ta != null) return ta.bytes;
        }
        return null;
    }

    private static void ApplyOne(ModRecord rec)
    {
        JObject json = ReadJson(rec);
        if (json == null) { rec.message = "应用阶段读不到 mod.json"; rec.applied = false; return; }

        string type = (string)(json["type"] ?? "patch");
        if (type == "patch") ApplyPatch(rec, json);
        else if (type == "newitem") ApplyNewItem(rec, json);
        else { rec.message = "未知 type: " + type; rec.applied = false; }
    }

    private static void ApplyPatch(ModRecord rec, JObject json)
    {
        JArray patches = json["patches"] as JArray;
        if (patches == null) { rec.message = "patch 模组缺 patches"; return; }
        int touchedItems = 0;
        for (int i = 0; i < patches.Count; i++)
        {
            JObject p = patches[i] as JObject;
            if (p == null) continue;
            string itemId = (string)p["item"];
            JObject set = p["set"] as JObject;
            if (string.IsNullOrEmpty(itemId) || set == null) continue;
            if (!Item.GlobalItems.ContainsKey(itemId))
            {
                rec.fieldsFail += set.Count;
                rec.Note("没有物品 " + itemId);
                continue;
            }
            ItemInfo info = Item.GlobalItems[itemId];
            bool tagsTouched = false;
            foreach (JProperty prop in set.Properties())
            {
                if (SetField(info, prop.Name, prop.Value, rec)) rec.fieldsOk++;
                else
                {
                    rec.fieldsFail++;
                    rec.Note(itemId + "." + prop.Name + " 写不进去（字段不存在 / 类型不符 / 动作委托）");
                }
                if (prop.Name == "tags") tagsTouched = true;
            }
            // tags 是缓存型字段：改完必须重算，否则 GetTags() 还是旧值
            if (tagsTouched) { try { info.SetTags(); } catch { } }
            touchedItems++;
        }
        rec.message = "已改 " + touchedItems + " 个物品、" + rec.fieldsOk + " 个字段";
    }

    private static void ApplyNewItem(ModRecord rec, JObject json)
    {
        string itemId = (string)(json["itemId"] ?? json["id"]);
        JObject def = json["item"] as JObject;
        if (string.IsNullOrEmpty(itemId) || def == null) { rec.message = "newitem 缺 item/itemId"; return; }
        if (Item.GlobalItems.ContainsKey(itemId)) { rec.message = "id 与原版冲突，拒绝覆盖"; return; }

        ItemInfo info;
        string inheritFrom = (string)def["inheritFrom"];
        if (!string.IsNullOrEmpty(inheritFrom))
        {
            if (!Item.GlobalItems.ContainsKey(inheritFrom))
            {
                rec.message = "inheritFrom=" + inheritFrom + " 不存在";
                return;
            }
            info = CloneItemInfo(Item.GlobalItems[inheritFrom]);
        }
        else info = new ItemInfo();

        bool tagsTouched = false;
        foreach (JProperty prop in def.Properties())
        {
            if (IsEntityKey(prop.Name)) continue;
            if (SetField(info, prop.Name, prop.Value, rec)) rec.fieldsOk++;
            else { rec.fieldsFail++; rec.Note("item." + prop.Name + " 写不进去（字段不存在 / 类型不符 / 动作委托）"); }
            if (prop.Name == "tags") tagsTouched = true;
        }

        JObject displayName = json["displayName"] as JObject;
        if (displayName != null)
        {
            string name = LangValue(displayName);
            if (!string.IsNullOrEmpty(name)) { info.fullName = name; rec.fieldsOk++; }
        }
        JObject desc = json["description"] as JObject;
        if (desc != null)
        {
            string d = LangValue(desc);
            if (!string.IsNullOrEmpty(d)) { info.description = d; rec.fieldsOk++; }
        }

        if (string.IsNullOrEmpty(info.fullName)) info.fullName = itemId;
        info.SetTags();
        Item.GlobalItems[itemId] = info;
        rec.message = "已注册新物品 " + itemId + "（v1 只有数据，预制体/贴图待 v2）";
    }

    /// <summary>item 对象里这些键是「实体生成控制项」，不是 ItemInfo 字段。</summary>
    private static bool IsEntityKey(string name)
    {
        return name == "inheritFrom" || name == "prefab" || name == "sprite" || name == "spriteSize";
    }

    /// <summary>v2：为声明了 prefab/sprite 的 newitem 生成实体模板并注册进 CuRes。</summary>
    private static void BuildEntities()
    {
        for (int i = 0; i < All.Count; i++)
        {
            ModRecord rec = All[i];
            if (!rec.applied || rec.type != "newitem") continue;
            JObject json = ReadJson(rec);
            if (json == null) continue;
            string itemId = (string)(json["itemId"] ?? json["id"]);
            if (string.IsNullOrEmpty(itemId)) continue;
            if (CuRes.Has(itemId)) continue;                       // 幂等：已生成过

            JObject def = json["item"] as JObject;
            if (def == null) continue;
            string from = (string)def["prefab"];
            if (string.IsNullOrEmpty(from)) from = (string)def["inheritFrom"];
            if (string.IsNullOrEmpty(from)) { rec.Note(itemId + " 没有 prefab/inheritFrom，只有数据"); continue; }

            Sprite sprite = null;
            string spriteFile = (string)def["sprite"];
            if (!string.IsNullOrEmpty(spriteFile))
            {
                sprite = CuModAssets.LoadSprite(rec.id, spriteFile, 100f);
                if (sprite == null) rec.Note(itemId + " 的贴图 " + spriteFile + " 装载失败，沿用原图");
            }

            UnityEngine.Vector2? size = null;
            JArray sizeArr = def["spriteSize"] as JArray;
            if (sizeArr != null && sizeArr.Count == 2)
                size = new UnityEngine.Vector2((float)sizeArr[0], (float)sizeArr[1]);

            GameObject tmpl = CuRes.CloneAs(from, itemId, sprite, size);
            if (tmpl == null) { rec.Note(itemId + " 实体生成失败（克隆源 " + from + " 不可用）"); continue; }
            CuRes.Register(itemId, tmpl);
            rec.Note("实体已生成 " + itemId + " ← 克隆自 " + from);
        }
    }

    private static string LangValue(JObject obj)
    {
        string v = (string)obj["zh-CN"];
        if (!string.IsNullOrEmpty(v)) return v;
        v = (string)obj["EN"];
        if (!string.IsNullOrEmpty(v)) return v;
        JProperty first = obj.Properties().FirstOrDefault();
        return first != null ? (string)first.Value : null;
    }

    /// <summary>深拷贝 ItemInfo（MemberwiseClone + List 字段换新容器，避免补丁串味到原物品）。</summary>
    private static ItemInfo CloneItemInfo(ItemInfo src)
    {
        MethodInfo mc = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);
        ItemInfo clone = (ItemInfo)mc.Invoke(src, null);
        FieldInfo[] fields = typeof(ItemInfo).GetFields(BindingFlags.Public | BindingFlags.Instance);
        for (int i = 0; i < fields.Length; i++)
        {
            object v = fields[i].GetValue(clone);
            IList list = v as IList;
            if (list == null || fields[i].FieldType.IsArray) continue;
            try
            {
                IList copy = (IList)Activator.CreateInstance(fields[i].FieldType);
                for (int j = 0; j < list.Count; j++) copy.Add(list[j]);
                fields[i].SetValue(clone, copy);
            }
            catch { }
        }
        return clone;
    }

    // ---------------- 字段写入 ----------------

    private static bool SetField(object target, string name, JToken value, ModRecord rec)
    {
        Type t = target.GetType();
        Type fieldType = null;
        FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.Instance);
        PropertyInfo pi = f == null ? t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance) : null;
        if (f != null) fieldType = f.FieldType;
        else if (pi != null) { if (!pi.CanWrite) return false; fieldType = pi.PropertyType; }
        else return false;

        // 委托类字段（使用动作）不能由模组改：直接判失败，由调用方统一记一条原因
        if (typeof(Delegate).IsAssignableFrom(fieldType)) return false;

        object converted;
        if (!TryConvert(value, fieldType, out converted)) return false;
        try
        {
            if (f != null) f.SetValue(target, converted);
            else pi.SetValue(target, converted, null);
            return true;
        }
        catch { return false; }
    }

    private static bool TryConvert(JToken tok, Type t, out object result)
    {
        result = null;
        try
        {
            if (t == typeof(string)) { result = tok.Type == JTokenType.Null ? "" : tok.ToString(); return true; }
            if (t == typeof(int)) { result = tok.Type == JTokenType.Float ? (int)Math.Round((double)tok) : (int)tok; return true; }
            if (t == typeof(float)) { result = (float)(double)tok; return true; }
            if (t == typeof(double)) { result = (double)tok; return true; }
            if (t == typeof(bool)) { result = tok.Type == JTokenType.Integer ? ((int)tok != 0) : (bool)tok; return true; }
            if (t == typeof(byte)) { result = (byte)(int)tok; return true; }
            if (t.IsEnum) { result = tok.Type == JTokenType.String ? Enum.Parse(t, (string)tok, true) : Enum.ToObject(t, (int)tok); return true; }

            // List<T>：元素有 (string) 构造函数时按字符串数组建（如 qualities: ["dressing"]）
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
            {
                Type elem = t.GetGenericArguments()[0];
                ConstructorInfo ctor = elem.GetConstructor(new Type[] { typeof(string) });
                if (ctor == null) return false;
                JArray arr = tok as JArray;
                if (arr == null) return false;
                IList list = (IList)Activator.CreateInstance(t);
                for (int i = 0; i < arr.Count; i++) list.Add(ctor.Invoke(new object[] { (string)arr[i] }));
                result = list;
                return true;
            }

            // 对象型字段（Recognition 等）：接受 {字段:值} 形式
            if (tok.Type == JTokenType.Object)
            {
                object boxed = tok.ToObject(t);
                result = boxed;
                return boxed != null;
            }
        }
        catch { }
        return false;
    }
}
