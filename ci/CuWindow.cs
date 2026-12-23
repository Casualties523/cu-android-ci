using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// 让菜单窗口能像 6.6.0 快照版那样拖动。
/// 只在 PreGen（主菜单）场景生效，只挂到直接位于 Canvas 下的设置窗口根节点上：
/// 拖动 tab 栏/边框/空白处会移动整个窗口；拖 ScrollRect 里的内容仍然滚列表（ScrollRect 先接管），
/// 点 tab、按按钮也照旧，互不干扰。位置写 PlayerPrefs，下次进菜单还原。
/// </summary>
public static class CuWindow
{
    public static string Report = "(win pending)";
    static string lastScene;
    const string PrefX = "cuwin.x.";
    const string PrefY = "cuwin.y.";

    public static void Install()
    {
        try
        {
            string sc = SceneManager.GetActiveScene().name;
            if (sc != "PreGen")
            {
                if (sc != lastScene) Report = "win off (" + sc + ")";
                lastScene = sc;
                return;
            }
            if (sc != lastScene)
            {
                lastScene = sc;
                Report = "(win scanning)";
            }

            int attached = 0;
            RectTransform[] all = Object.FindObjectsOfType<RectTransform>();
            for (int i = 0; i < all.Length; i++)
            {
                RectTransform r = all[i];
                if (r == null) continue;
                if (r.GetComponent<CuDragWindow>() != null) { attached++; continue; }
                if (r.parent == null) continue;
                if (r.parent.GetComponent<Canvas>() == null) continue;   // 必须是 Canvas 的直接子级
                if (!IsWindow(r.name)) continue;
                r.gameObject.AddComponent<CuDragWindow>().Init(r);
                attached++;
            }
            Report = "win " + attached;
        }
        catch (System.Exception e)
        {
            Report = "win err " + e.GetType().Name;
        }
    }

    static bool IsWindow(string n)
    {
        if (string.IsNullOrEmpty(n)) return false;
        if (n == "Canvas" || n == "GlobalDark(Clone)") return false;
        return n.Contains("Settings") || n == "Console" || n == "EndLab" || n == "Tutorial";
    }
}

/// <summary>挂在窗口根节点上的拖拽器。子元素上没被消费的拖拽会冒泡到这里。</summary>
public class CuDragWindow : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
{
    RectTransform panel;
    Canvas canvas;
    Vector2 home;

    public void Init(RectTransform p)
    {
        panel = p;
        canvas = GetComponentInParent<Canvas>();
        home = p.anchoredPosition;

        string key = p.name;
        if (PlayerPrefs.HasKey(CuWindow_PrefX + key) && PlayerPrefs.HasKey(CuWindow_PrefY + key))
        {
            p.anchoredPosition = new Vector2(
                PlayerPrefs.GetFloat(CuWindow_PrefX + key, home.x),
                PlayerPrefs.GetFloat(CuWindow_PrefY + key, home.y));
        }
    }

    const string CuWindow_PrefX = "cuwin.x.";
    const string CuWindow_PrefY = "cuwin.y.";

    float Sf()
    {
        if (canvas == null) canvas = GetComponentInParent<Canvas>();
        if (canvas != null && canvas.scaleFactor > 0.0001f) return canvas.scaleFactor;
        return 1f;
    }

    public void OnBeginDrag(PointerEventData e)
    {
        if (panel == null) return;
        panel.SetAsLastSibling();
    }

    public void OnDrag(PointerEventData e)
    {
        if (panel == null) return;
        panel.anchoredPosition += e.delta / Sf();
        Clamp();
    }

    public void OnEndDrag(PointerEventData e)
    {
        if (panel == null) return;
        PlayerPrefs.SetFloat(CuWindow_PrefX + panel.name, panel.anchoredPosition.x);
        PlayerPrefs.SetFloat(CuWindow_PrefY + panel.name, panel.anchoredPosition.y);
        PlayerPrefs.Save();
    }

    void Clamp()
    {
        float sf = Sf();
        float sw = Screen.width / sf;
        float sh = Screen.height / sf;
        float w = panel.rect.width;
        float h = panel.rect.height;
        float keep = 120f;   // 至少留这么多在屏幕内，防止拖丢
        Vector2 p = panel.anchoredPosition;
        p.x = Mathf.Clamp(p.x, -sw * 0.5f - w * 0.5f + keep, sw * 0.5f + w * 0.5f - keep);
        p.y = Mathf.Clamp(p.y, -sh * 0.5f - h * 0.5f + keep, sh * 0.5f + h * 0.5f - keep);
        panel.anchoredPosition = p;
    }
}
