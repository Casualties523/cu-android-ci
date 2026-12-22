using System.Collections.Generic;
using UnityEngine;

// CI 诊断层：把运行时错误直接画到屏幕上，方便只有手机、没有 logcat 的时候截图定位。
// 三指同时点按屏幕可切换显示/隐藏。
public class CiDiag : MonoBehaviour
{
    private static CiDiag inst;
    private static readonly List<string> lines = new List<string>();
    private static int errCount;
    private bool show = true;
    private float tapTime = -1f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Boot()
    {
        if (inst != null) return;
        GameObject go = new GameObject("CiDiag");
        Object.DontDestroyOnLoad(go);
        inst = go.AddComponent<CiDiag>();
    }

    private void Awake()
    {
        Application.logMessageReceived += OnLog;
    }

    private void OnDestroy()
    {
        Application.logMessageReceived -= OnLog;
    }

    private void OnLog(string msg, string stack, LogType type)
    {
        if (type == LogType.Log) return;
        errCount++;
        if (lines.Count >= 60) lines.RemoveAt(0);
        string s = msg;
        if (s.Length > 220) s = s.Substring(0, 220);
        lines.Add("[" + type + "] " + s);
    }

    private void Update()
    {
        if (Input.touchCount >= 3)
        {
            if (tapTime < 0f) tapTime = Time.unscaledTime;
            else if (Time.unscaledTime - tapTime > 0.35f)
            {
                show = !show;
                tapTime = -1f;
            }
        }
        else
        {
            tapTime = -1f;
        }
    }

    private void OnGUI()
    {
        if (!show) return;
        int fs = Mathf.Max(12, Mathf.RoundToInt(Screen.height / 78f));
        GUI.skin.label.fontSize = fs;
        GUI.skin.label.wordWrap = false;

        int w = Mathf.RoundToInt(Screen.width * 0.72f);
        int lineH = fs + 4;
        int rows = Mathf.Min(lines.Count, 14);
        int h = lineH * (rows + 4) + 12;

        GUI.color = new Color(0f, 0f, 0f, 0.62f);
        GUI.DrawTexture(new Rect(8, 8, w, h), Texture2D.whiteTexture);
        GUI.color = Color.white;

        GUILayout.BeginArea(new Rect(14, 12, w - 12, h - 8));
        GUILayout.Label("screen " + Screen.width + "x" + Screen.height + "  fps " + Mathf.RoundToInt(1f / Mathf.Max(Time.unscaledDeltaTime, 0.0001f)));
        GUILayout.Label("cam " + (Camera.main != null ? "ok" : "NULL") + "  scene " + UnityEngine.SceneManagement.SceneManager.GetActiveScene().name + "  err " + errCount);
        GUILayout.Label("--- last errors (3-finger tap to hide) ---");
        int start = Mathf.Max(0, lines.Count - 14);
        for (int i = start; i < lines.Count; i++)
        {
            GUILayout.Label(lines[i]);
        }
        GUILayout.EndArea();
    }
}
