using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 设置页滚动接管。
///
/// 症状：设置列表内容超出面板，右侧也有滚动条，但手指拖不动，后面的行看不到。
/// 原因是这个 ScrollRect 收不到拖动事件（游戏自己的指针系统在设置页打开时仍在跑，
/// 触摸被世界层吃掉），不是布局问题。
///
/// 做法：不跟事件系统纠缠，直接读 Input 的原始触摸/鼠标，按手指位移滚动 content，
/// 并把 ScrollRect 本身停掉（避免两边同时改位置打架）。
/// content 高度按最后一个子项的真实底部重算，保证可滚范围一定对。
/// </summary>
public class CuSettingsScroll : MonoBehaviour
{
    private static CuSettingsScroll inst;

    private SettingsMenu menu;
    private ScrollRect sr;
    private RectTransform viewport;
    private RectTransform content;

    private bool dragging;
    private float lastPointerY;
    private int lastFrame = -1;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (inst != null) return;
        GameObject go = new GameObject("CuSettingsScroll");
        Object.DontDestroyOnLoad(go);
        inst = go.AddComponent<CuSettingsScroll>();
    }

    private void Update()
    {
        try
        {
            if (Time.frameCount == lastFrame) return;
            lastFrame = Time.frameCount;

            if (menu == null) menu = Object.FindObjectOfType<SettingsMenu>();
            if (menu == null)
            {
                dragging = false;
                return;
            }
            if (content == null || content != menu.content) Bind();
            if (content == null || viewport == null) return;

            FixContentHeight();
            HandleDrag();
        }
        catch { }
    }

    private void Bind()
    {
        content = menu.content;
        viewport = null;
        sr = null;
        if (content == null) return;

        Transform t = content.parent;
        int guard = 0;
        while (t != null && guard++ < 8)
        {
            ScrollRect s = t.GetComponent<ScrollRect>();
            if (s != null)
            {
                sr = s;
                viewport = s.viewport != null ? s.viewport : t as RectTransform;
                break;
            }
            t = t.parent;
        }
        if (viewport == null) viewport = content.parent as RectTransform;
        if (sr != null) sr.enabled = false;   // 位置由我们全权接管
        dragging = false;
    }

    /// <summary>按子项真实底部重算 content 高度，保证一定滚得动。</summary>
    private void FixContentHeight()
    {
        int n = content.childCount;
        if (n == 0) return;
        float maxBottom = 0f;
        for (int i = 0; i < n; i++)
        {
            RectTransform ch = content.GetChild(i) as RectTransform;
            if (ch == null) continue;
            float bottom = -ch.anchoredPosition.y + ch.rect.height * 0.5f;
            if (bottom > maxBottom) maxBottom = bottom;
        }
        float vpH = viewport.rect.height;
        float want = Mathf.Max(maxBottom, vpH);
        if (Mathf.Abs(content.sizeDelta.y - want) > 0.5f)
            content.sizeDelta = new Vector2(content.sizeDelta.x, want);
    }

    private void HandleDrag()
    {
        float y;
        bool down;
        if (Input.touchCount > 0)
        {
            Touch tc = Input.GetTouch(0);
            y = tc.position.y;
            down = tc.phase == TouchPhase.Moved || tc.phase == TouchPhase.Stationary;
            if (tc.phase == TouchPhase.Began) { dragging = InViewport(tc.position); lastPointerY = y; return; }
            if (tc.phase == TouchPhase.Ended || tc.phase == TouchPhase.Canceled) { dragging = false; return; }
        }
        else
        {
            y = Input.mousePosition.y;
            down = Input.GetMouseButton(0);
            if (Input.GetMouseButtonDown(0)) { dragging = InViewport(Input.mousePosition); lastPointerY = y; return; }
            if (Input.GetMouseButtonUp(0)) { dragging = false; return; }
        }

        if (!down || !dragging) { lastPointerY = y; return; }

        float d = y - lastPointerY;      // 手指上滑 => d > 0 => 看下面的内容
        lastPointerY = y;
        if (Mathf.Abs(d) < 0.01f) return;

        float max = Mathf.Max(0f, content.sizeDelta.y - viewport.rect.height);
        Vector2 p = content.anchoredPosition;
        p.y = Mathf.Clamp(p.y + d, 0f, max);
        content.anchoredPosition = p;
    }

    private bool InViewport(Vector2 screenPos)
    {
        if (viewport == null) return false;
        Vector3[] c = new Vector3[4];
        viewport.GetWorldCorners(c);
        Vector2 a = RectTransformUtility.WorldToScreenPoint(null, c[0]);
        Vector2 b = RectTransformUtility.WorldToScreenPoint(null, c[2]);
        float minX = Mathf.Min(a.x, b.x), maxX = Mathf.Max(a.x, b.x);
        float minY = Mathf.Min(a.y, b.y), maxY = Mathf.Max(a.y, b.y);
        return screenPos.x >= minX && screenPos.x <= maxX && screenPos.y >= minY && screenPos.y <= maxY;
    }
}
