// CuModsPanel.cs —— 模组面板（四指同按 0.35s 呼出/收起）
// 只读展示 CuMods.All，不改任何游戏状态；验签失败、字段没写进去都能一眼看出是哪包、为什么。
using System.Collections.Generic;
using System.Text;
using UnityEngine;

public class CuModsPanel : MonoBehaviour
{
    public static CuModsPanel Instance;

    private bool show;
    private float held = -1f;
    private Vector2 scroll;
    private static readonly StringBuilder sb = new StringBuilder();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Boot()
    {
        if (Instance != null) return;
        GameObject go = new GameObject("CuModsPanel");
        Object.DontDestroyOnLoad(go);
        Instance = go.AddComponent<CuModsPanel>();
    }

    private void Update()
    {
        // 四指同按 0.35s 切换；与 CiDiag 的三指手势区分开
        if (Input.touchCount >= 4)
        {
            if (held < 0f) held = Time.unscaledTime;
            else if (Time.unscaledTime - held > 0.35f)
            {
                show = !show;
                scroll.y = 0f;
                held = -1f;
            }
        }
        else held = -1f;
    }

    private void OnGUI()
    {
        if (!show) return;
        int fs = Mathf.Max(10, Mathf.RoundToInt(Screen.height / 78f));
        GUIStyle st = new GUIStyle(GUI.skin.label);
        st.fontSize = fs;
        st.wordWrap = true;
        st.richText = true;

        float w = Screen.width * 0.9f;
        float h = Screen.height * 0.8f;
        float x = (Screen.width - w) * 0.5f;
        float y = (Screen.height - h) * 0.5f;

        GUI.color = new Color(0f, 0f, 0f, 0.88f);
        GUI.DrawTexture(new Rect(x, y, w, h), Texture2D.whiteTexture);
        GUI.color = Color.white;

        List<CuMods.ModRecord> all = CuMods.All;
        int ok = 0, bad = 0;
        for (int i = 0; i < all.Count; i++) { if (all[i].applied) ok++; else bad++; }

        GUILayout.BeginArea(new Rect(x + fs, y + fs, w - fs * 2f, h - fs * 2f));
        GUILayout.Label("<b>MODS</b>  game " + CuMods.GameVersion + "   loaded " + ok + " / failed " + bad
                        + "   (" + all.Count + " found)", st);
        GUILayout.Label("dir: " + CuMods.PrimaryDir, st);
        GUILayout.Label("4-finger tap to close", st);
        GUILayout.Space(fs * 0.5f);

        scroll = GUILayout.BeginScrollView(scroll);
        if (all.Count == 0)
        {
            GUILayout.Label("no mods found.\nPut a signed folder (mod.json + mod.sig) into the dir above.\n"
                            + "外部目录为空；内置模组未打进本包。", st);
        }
        for (int i = 0; i < all.Count; i++)
        {
            CuMods.ModRecord m = all[i];
            sb.Length = 0;
            sb.Append(m.applied ? "<color=#7CFC7C>[OK]</color> " : "<color=#FF6B6B>[FAIL]</color> ");
            sb.Append("<b>").Append(m.id).Append("</b>");
            if (!string.IsNullOrEmpty(m.type)) sb.Append("  <color=#9AD0FF>").Append(m.type).Append("</color>");
            sb.Append("  sig=").Append(m.signatureOk ? "ok" : "<color=#FF6B6B>BAD</color>");
            sb.Append("  fields=").Append(m.fieldsOk).Append("/").Append(m.fieldsOk + m.fieldsFail);
            if (m.strict) sb.Append("  strict");
            sb.Append("\n     src: ").Append(m.source);
            if (!string.IsNullOrEmpty(m.message)) sb.Append("\n     ").Append(m.message);
            for (int j = 0; j < m.log.Count; j++) sb.Append("\n     - ").Append(m.log[j]);
            GUILayout.Label(sb.ToString(), st);
            GUILayout.Space(fs * 0.4f);
        }
        GUILayout.EndScrollView();
        GUILayout.EndArea();
    }
}
