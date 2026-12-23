using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// 1.0.2 的主菜单是一张可点的像素画：热区由 AdaptiveButton 驱动，靠 Input.mousePosition
// 悬停才显示文字，手机上没有悬停，等于看不见也点不准。
// 这里在左下角补一排常显按钮，直接调用 AdaptiveButton.action 对应的同一套入口。
public static class CuMainMenu
{
    public static string Report = "-";

    private static GameObject root;

    public static void Install()
    {
        try
        {
            if (SceneManager.GetActiveScene().name != "PreGen") return;
            if (root != null) return;

            Canvas cv = null;
            foreach (var c in UnityEngine.Object.FindObjectsOfType<Canvas>())
            {
                if (c.name == "Canvas") { cv = c; break; }
            }
            if (cv == null) return;

            Transform mb = cv.transform.Find("MenuBackground");
            if (mb == null) return;

            var items = new List<AdaptiveButton>();
            foreach (Transform child in mb)
            {
                var ab = child.GetComponentInChildren<AdaptiveButton>(true);
                if (ab != null) items.Add(ab);
            }
            if (items.Count == 0) return;

            items.Sort((a, b) => Order(a.action).CompareTo(Order(b.action)));

            var proto = items[0].text;
            if (proto == null) return;

            root = new GameObject("CuMainMenu", typeof(RectTransform));
            var rootRt = root.GetComponent<RectTransform>();
            rootRt.SetParent(cv.transform, false);
            rootRt.anchorMin = new Vector2(0f, 0f);
            rootRt.anchorMax = new Vector2(0f, 0f);
            rootRt.pivot = new Vector2(0f, 0f);
            rootRt.anchoredPosition = new Vector2(20f, 26f);
            rootRt.sizeDelta = new Vector2(320f, 460f);

            float h = 76f, gap = 10f;
            int i = 0;
            foreach (var ab in items)
            {
                string label = Label(ab);
                if (string.IsNullOrEmpty(label)) continue;
                int act = (int)ab.action;
                float y = i * (h + gap);
                MakeButton(root.transform, proto, new Vector2(0f, y), new Vector2(320f, h), label, act);
                i++;
            }
            Report = "menu " + i;
        }
        catch (Exception e)
        {
            Report = "err " + e.GetType().Name;
        }
    }

    private static int Order(AdaptiveButton.MenuAction a)
    {
        switch (a)
        {
            case AdaptiveButton.MenuAction.Play: return 0;
            case AdaptiveButton.MenuAction.Settings: return 1;
            case AdaptiveButton.MenuAction.Tutorial: return 2;
            case AdaptiveButton.MenuAction.Credits: return 3;
            case AdaptiveButton.MenuAction.Quit: return 4;
        }
        return 5;
    }

    private static string Label(AdaptiveButton ab)
    {
        string t = ab.text != null ? ab.text.text : null;
        if (!string.IsNullOrEmpty(t))
        {
            t = t.Replace("\n", string.Empty).Trim();
            if (t.Length > 0) return t;
        }
        switch (ab.action)
        {
            case AdaptiveButton.MenuAction.Play: return "下潜 / Start";
            case AdaptiveButton.MenuAction.Settings: return "设置 / Settings";
            case AdaptiveButton.MenuAction.Tutorial: return "教程 / Tutorial";
            case AdaptiveButton.MenuAction.Credits: return "制作名单 / Credits";
            case AdaptiveButton.MenuAction.Quit: return "退出 / Quit";
        }
        return null;
    }

    private static void MakeButton(Transform parent, TextMeshProUGUI proto, Vector2 pos, Vector2 size, string label, int act)
    {
        var go = new GameObject("btn_" + act, typeof(RectTransform), typeof(Image), typeof(Button));
        var rt = go.GetComponent<RectTransform>();
        rt.SetParent(parent, false);
        rt.anchorMin = new Vector2(0f, 0f);
        rt.anchorMax = new Vector2(0f, 0f);
        rt.pivot = new Vector2(0f, 0f);
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;

        var img = go.GetComponent<Image>();
        img.color = new Color(0f, 0f, 0f, 0.62f);
        img.raycastTarget = true;

        var btn = go.GetComponent<Button>();
        btn.targetGraphic = img;
        btn.onClick.AddListener(delegate { Fire(act); });

        var clone = UnityEngine.Object.Instantiate(proto.gameObject, go.transform);
        clone.name = "label";
        var crt = clone.GetComponent<RectTransform>();
        crt.anchorMin = Vector2.zero;
        crt.anchorMax = Vector2.one;
        crt.pivot = new Vector2(0.5f, 0.5f);
        crt.offsetMin = new Vector2(8f, 4f);
        crt.offsetMax = new Vector2(-8f, -4f);
        var tmp = clone.GetComponent<TextMeshProUGUI>();
        if (tmp != null)
        {
            tmp.text = label;
            tmp.color = Color.white;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Ellipsis;
            tmp.raycastTarget = false;
        }
        // 原 Text 上可能挂着随悬停淡出的脚本，去掉，保证常显
        foreach (var mb in clone.GetComponents<MonoBehaviour>())
        {
            if (mb != null && mb != tmp) UnityEngine.Object.Destroy(mb);
        }
    }

    private static void Fire(int act)
    {
        var pr = PreRunScript.instance;
        if (pr == null) return;
        switch (act)
        {
            case (int)AdaptiveButton.MenuAction.Play:
                if (pr.runSettingsScreen != null) pr.runSettingsScreen.SetActive(true);
                PlayerCamera.PlayUISound("click");
                break;
            case (int)AdaptiveButton.MenuAction.Settings:
                SettingsMenu.OpenMenu(pr.mainCanvas != null ? pr.mainCanvas.transform : null);
                break;
            case (int)AdaptiveButton.MenuAction.Tutorial:
                pr.StartTutorial();
                PlayerCamera.PlayUISound("click");
                break;
            case (int)AdaptiveButton.MenuAction.Credits:
                pr.StartCoroutine("SwitchToCredits");
                PlayerCamera.PlayUISound("click");
                break;
            case (int)AdaptiveButton.MenuAction.Quit:
                pr.Quit();
                break;
        }
    }
}
