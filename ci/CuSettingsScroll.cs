using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// 设置页滚动：保证 ScrollRect 正常工作，只在原生拖拽确实没响应时才应急接管。
///
/// 【r75 之前这里干了什么，为什么是暗病】
/// 老版本为了绕开「设置页收不到触摸」，直接 `sr.enabled = false` 把 ScrollRect 整个停掉。
/// 这一行连带打死三样东西：
///   1. ScrollRect 不再驱动 Scrollbar —— 滑块死在原地，按它也拖不动；
///   2. verticalNormalizedPosition 的写回不再生效 —— 切 tab 回不了顶部；
///   3. 惯性、边界回弹全部没了，只剩自己按 Input 位移模拟，而那条路一旦 max 算成 0 就彻底不动。
/// 原生和自建两条路同时死，跟裁剪那边「关掉 RectMask2D 再手搓 _ClipRect」是同一个病。
///
/// 所以现在：
///   · ScrollRect 永远保持 enabled，滚动条、回位、惯性全部交回 Unity；
///   · 应急拖动通过 verticalNormalizedPosition 驱动，滚动条会跟着一起走；
///   · 一旦发现原生 ScrollRect 自己在动（content 位置被别人改过），本次拖动立即让位，避免双倍滚动。
/// </summary>
public class CuSettingsScroll : MonoBehaviour
{
    private static CuSettingsScroll inst;

    private SettingsMenu menu;
    private ScrollRect sr;
    private RectTransform viewport;
    private RectTransform content;

    private bool dragging;
    private bool nativeTookOver;
    private float lastPointerY;
    private Vector2 lastWritten;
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
        dragging = false;
        nativeTookOver = false;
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

        // 关键：绝不再禁用。Scrollbar / 回位 / 惯性全靠它。
        if (sr != null && !sr.enabled) sr.enabled = true;
        lastWritten = content.anchoredPosition;
    }

    /// <summary>
    /// 按子项真实底部补足 content 高度。只允许往大了补，不会把正确的高度压小 ——
    /// 压小会让可滚范围变成 0，表现就是「整页拖不动」。
    /// </summary>
    private void FixContentHeight()
    {
        int n = content.childCount;
        if (n == 0) return;

        Vector3[] cc = new Vector3[4];
        content.GetWorldCorners(cc);
        float top = Mathf.Max(cc[1].y, cc[3].y);
        float lowest = top;
        Vector3[] rc = new Vector3[4];
        bool any = false;
        for (int i = 0; i < n; i++)
        {
            RectTransform ch = content.GetChild(i) as RectTransform;
            if (ch == null || !ch.gameObject.activeSelf) continue;
            ch.GetWorldCorners(rc);
            float b = Mathf.Min(rc[0].y, rc[2].y);
            if (b < lowest) lowest = b;
            any = true;
        }
        if (!any) return;

        float scale = content.lossyScale.y;
        if (scale <= 0.0001f) return;
        float want = (top - lowest) / scale;
        if (want > content.sizeDelta.y + 0.5f)
            content.sizeDelta = new Vector2(content.sizeDelta.x, want);
    }

    private void HandleDrag()
    {
        // 原生接管了就让位
        if (nativeTookOver) return;

        // 探测：位置被除我们以外的谁改过，说明 ScrollRect 自己在响应拖拽
        Vector2 cur = content.anchoredPosition;
        if ((cur - lastWritten).sqrMagnitude > 0.25f)
        {
            nativeTookOver = true;
            dragging = false;
            return;
        }

        float y;
        bool down;
        if (Input.touchCount > 0)
        {
            Touch tc = Input.GetTouch(0);
            y = tc.position.y;
            down = true;
            if (tc.phase == TouchPhase.Began)
            {
                dragging = InViewport(tc.position);
                lastPointerY = y;
                nativeTookOver = false;
                return;
            }
            if (tc.phase == TouchPhase.Ended || tc.phase == TouchPhase.Canceled)
            {
                dragging = false;
                return;
            }
        }
        else
        {
            y = Input.mousePosition.y;
            down = Input.GetMouseButton(0);
            if (Input.GetMouseButtonDown(0))
            {
                dragging = InViewport(Input.mousePosition);
                lastPointerY = y;
                nativeTookOver = false;
                return;
            }
            if (Input.GetMouseButtonUp(0)) { dragging = false; return; }
        }

        if (!down || !dragging) { lastPointerY = y; return; }

        float d = y - lastPointerY;
        lastPointerY = y;
        if (Mathf.Abs(d) < 0.5f) return;

        float max = Mathf.Max(0f, content.sizeDelta.y - viewport.rect.height);
        if (max <= 0.5f) return;

        // 手指上滑（d > 0）=> 看下面的内容 => normalizedPosition 减小
        float v = 1f - (content.anchoredPosition.y / max);
        v -= d / max;
        v = Mathf.Clamp01(v);

        if (sr != null)
        {
            sr.StopMovement();
            sr.verticalNormalizedPosition = v;   // 走 ScrollRect，滚动条会自动跟随
        }
        else
        {
            Vector2 p = content.anchoredPosition;
            p.y = Mathf.Clamp((1f - v) * max, 0f, max);
            content.anchoredPosition = p;
        }
        lastWritten = content.anchoredPosition;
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
