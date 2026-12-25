using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 开局前「自定义游戏设置」面板的滚动接管。
///
/// 【为什么单独一套】
/// 这个面板不是设置页（SettingsMenu），它由 PreRunScript 按 RunSetting 逐行 Utils.Create 进
/// customSettingContent 手工堆叠（anchoredPosition = -(num + h/2)，最后 sizeDelta.y = num）。
/// CuSettingsScroll 只认 SettingsMenu.content，所以这里一直没人管：
///   · 行堆得比视口高 → 最底部「蜗牛追杀」溢出到视口外，看不见也摸不到；
///   · 原生 ScrollRect 的拖拽在这套 Canvas 上收不到事件（面板的点击也一起失灵），
///     表现就是"按不动"。
///
/// 所以这里做两件事，都不碰 Unity 的组件开关：
///   1. 高度兜底：按子项真实世界包围盒补 content 高度（只许补大，绝不压小，
///      压小会让可滚范围变 0，反而彻底拖不动）；
///   2. 应急拖动：直接读原始 Input（不依赖 EventSystem/射线），
///      位移通过 verticalNormalizedPosition 写回 ScrollRect，滚动条会跟着走；
///      一旦发现 content 位置被 ScrollRect 自己改过，本次拖动立刻让位，避免双倍滚动。
/// </summary>
public class CuPreRunPanel : MonoBehaviour
{
    private static CuPreRunPanel inst;

    private PreRunScript pre;
    private ScrollRect sr;
    private RectTransform viewport;
    private RectTransform content;

    private bool dragging;
    private bool nativeTookOver;
    private float lastPointerY;
    private Vector2 lastWritten;
    private int lastFrame = -1;
    private int bindTry;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (inst != null) return;
        GameObject go = new GameObject("CuPreRunPanel");
        Object.DontDestroyOnLoad(go);
        inst = go.AddComponent<CuPreRunPanel>();
    }

    private void Update()
    {
        try
        {
            if (Time.frameCount == lastFrame) return;
            lastFrame = Time.frameCount;

            if (pre == null)
            {
                pre = Object.FindObjectOfType<PreRunScript>();
                if (pre == null) { dragging = false; return; }
            }

            if (content == null || content != pre.customSettingContent)
            {
                // 面板是展开时才建行的，前几帧 content 上还没有子项，重试有上限
                if (bindTry++ > 600) return;
                if (!Bind()) return;
            }
            if (content == null || viewport == null) return;

            FixContentHeight();
            HandleDrag();
        }
        catch { }
    }

    private bool Bind()
    {
        content = pre != null ? pre.customSettingContent : null;
        viewport = null;
        sr = null;
        dragging = false;
        nativeTookOver = false;
        if (content == null) return false;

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

        // 绝不 disable：滚动条、回位、惯性全在它身上
        if (sr != null && !sr.enabled) sr.enabled = true;
        if (sr != null && sr.viewport == null && viewport != null) sr.viewport = viewport;

        lastWritten = content.anchoredPosition;
        return content != null && viewport != null;
    }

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
        if (nativeTookOver) return;

        // 位置被别人改过 → ScrollRect 自己在响应，让位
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

        // 手指上滑 => 看下面 => normalizedPosition 减小
        float v = 1f - (content.anchoredPosition.y / max);
        v -= d / max;
        v = Mathf.Clamp01(v);

        if (sr != null)
        {
            sr.StopMovement();
            sr.verticalNormalizedPosition = v;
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
