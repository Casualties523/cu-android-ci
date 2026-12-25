using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 开局前「自定义游戏设置」面板：滚动 + 点击接管。
///
/// 【为什么必须整套接管】
/// PreGen 场景里根本没有 GraphicRaycaster（按 guid 查过，数量 0），也没有 CanvasScaler。
/// 也就是说这个场景的 UGUI 控件从设计上就收不到 EventSystem 的指针事件 —— 开关、滑条、
/// 下拉"全局不能按"不是某个控件坏了，是整条射线链不存在。游戏自己的难度卡片是在
/// PreRunScript.Update 里直接读 Input 实现的，所以卡片能点、面板里的控件不能点。
///
/// 另外 RunSettingBool.prefab 的 toggleTransition = 0（None），Checkmark 的透明度只在
/// SetIsOnWithoutNotify 那一下被改，之后就不同步 —— 表现是"所有开关都勾着"。
///
/// 因此这里做四件事，全部不 disable 任何 Unity 组件：
///   1. 高度兜底：按子项真实包围盒补 content 高度（只补大，绝不压小）；
///   2. 应急拖动：读原始 Input，位移写回 verticalNormalizedPosition，滚动条跟随；
///   3. 视觉同步：每帧把 Checkmark.enabled 对齐 Toggle.isOn，修掉"全勾着"；
///   4. 点击接管：没有 GraphicRaycaster 时，按坐标命中行，直接操作控件
///      （Toggle 翻转 / Slider 按 x 比例 / Dropdown 循环），走它们自己的 onValueChanged，
///      和原生点击是同一条回调链，不绕过 RunSettingDisplay。
/// </summary>
public class CuPreRunPanel : MonoBehaviour
{
    private static CuPreRunPanel inst;

    private PreRunScript pre;
    private ScrollRect sr;
    private RectTransform viewport;
    private RectTransform content;
    private Canvas canvas;

    private bool dragging;
    private bool nativeTookOver;
    private bool sliderMode;
    private Slider activeSlider;
    private float lastPointerY;
    private Vector2 lastWritten;
    private Vector2 downPos;
    private float downTime;
    private bool moved;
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

    /// <summary>这块面板所在的 Canvas 没有 GraphicRaycaster 时，UGUI 事件是死的，点击得我们自己来。</summary>
    private bool NoRaycasterOnCanvas()
    {
        return canvas != null && canvas.GetComponent<GraphicRaycaster>() == null;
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
                if (bindTry++ > 1200) return;
                if (!Bind()) return;
            }
            if (content == null || viewport == null) return;

            FixContentHeight();
            SyncRowVisuals();
            HandleInput();
        }
        catch { }
    }

    private bool Bind()
    {
        content = pre != null ? pre.customSettingContent : null;
        viewport = null;
        sr = null;
        canvas = null;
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

        if (sr != null && !sr.enabled) sr.enabled = true;
        if (sr != null && sr.viewport == null && viewport != null) sr.viewport = viewport;
        canvas = content.GetComponentInParent<Canvas>();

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

    /// <summary>
    /// toggleTransition=None 时 Checkmark 不会自己跟着 isOn 变，
    /// 这里按 Bool 行的真实 isOn 同步它的可见性，修掉"所有开关都勾着"。
    /// </summary>
    private void SyncRowVisuals()
    {
        int n = content.childCount;
        for (int i = 0; i < n; i++)
        {
            RectTransform row = content.GetChild(i) as RectTransform;
            if (row == null || row.childCount < 2) continue;
            Toggle tg = row.GetChild(1).GetComponent<Toggle>();
            if (tg == null || tg.graphic == null) continue;
            if (tg.graphic.enabled != tg.isOn) tg.graphic.enabled = tg.isOn;
        }
    }

    private Camera UiCamera()
    {
        if (canvas == null) return null;
        return canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
    }

    private void HandleInput()
    {
        if (nativeTookOver) return;

        // ScrollRect 自己在动就让位
        Vector2 cur = content.anchoredPosition;
        if ((cur - lastWritten).sqrMagnitude > 0.25f)
        {
            nativeTookOver = true;
            dragging = false;
            return;
        }

        Vector2 pos;
        bool down;
        bool began;
        bool ended;

        if (Input.touchCount > 0)
        {
            Touch tc = Input.GetTouch(0);
            pos = tc.position;
            down = true;
            began = tc.phase == TouchPhase.Began;
            ended = tc.phase == TouchPhase.Ended || tc.phase == TouchPhase.Canceled;
            if (began) { lastPointerY = pos.y; nativeTookOver = false; }
        }
        else
        {
            pos = Input.mousePosition;
            down = Input.GetMouseButton(0);
            began = Input.GetMouseButtonDown(0);
            ended = Input.GetMouseButtonUp(0);
            if (began) { lastPointerY = pos.y; nativeTookOver = false; }
        }

        if (began)
        {
            downPos = pos;
            downTime = Time.unscaledTime;
            moved = false;
            sliderMode = false;
            activeSlider = null;
            dragging = InViewport(pos);
            if (dragging) activeSlider = FindSliderAt(pos);
            lastPointerY = pos.y;
            return;
        }

        if (ended)
        {
            bool wasDragging = dragging;
            dragging = false;
            // 位移小 + 时间短 = 点一下，不是拖动
            if (wasDragging && !moved && (Time.unscaledTime - downTime) < 0.9f)
                TapAt(pos);
            sliderMode = false;
            activeSlider = null;
            return;
        }

        if (!down) { lastPointerY = pos.y; return; }

        Vector2 delta = pos - downPos;
        if (!moved && delta.sqrMagnitude > 400f) moved = true;   // >20px 判为拖动

        // 滑条行里横向拖：调滑条，不滚页面
        if (activeSlider != null && !sliderMode && moved && Mathf.Abs(delta.x) > Mathf.Abs(delta.y))
            sliderMode = true;

        if (sliderMode && activeSlider != null)
        {
            SetSliderByX(activeSlider, pos);
            return;
        }

        if (!dragging) { lastPointerY = pos.y; return; }

        float d = pos.y - lastPointerY;
        lastPointerY = pos.y;
        if (Mathf.Abs(d) < 0.5f) return;

        float max = Mathf.Max(0f, content.sizeDelta.y - viewport.rect.height);
        if (max <= 0.5f) return;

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

    /// <summary>命中的那一行，按控件类型直接操作，全部走控件自己的 onValueChanged。</summary>
    private void TapAt(Vector2 screenPos)
    {
        if (!NoRaycasterOnCanvas()) return;   // 这个 Canvas 有射线组件就交给 Unity，避免重复触发

        RectTransform row = RowAt(screenPos);
        if (row == null || row.childCount < 2) return;
        Transform ctrl = row.GetChild(1);

        Toggle tg = ctrl.GetComponent<Toggle>();
        if (tg != null)
        {
            tg.isOn = !tg.isOn;            // 触发 onValueChanged -> RunSettingDisplay.UpdateSetting
            if (tg.graphic != null) tg.graphic.enabled = tg.isOn;
            return;
        }

        Slider sl = ctrl.GetComponent<Slider>();
        if (sl != null)
        {
            SetSliderByX(sl, screenPos);
            return;
        }

        TMP_Dropdown dd = ctrl.GetComponent<TMP_Dropdown>();
        if (dd != null && dd.options != null && dd.options.Count > 0)
        {
            dd.value = (dd.value + 1) % dd.options.Count;
            dd.RefreshShownValue();
        }
    }

    private void SetSliderByX(Slider sl, Vector2 screenPos)
    {
        RectTransform rt = sl.transform as RectTransform;
        if (rt == null) return;
        Vector3[] c = new Vector3[4];
        rt.GetWorldCorners(c);
        Vector2 a = RectTransformUtility.WorldToScreenPoint(UiCamera(), c[0]);
        Vector2 b = RectTransformUtility.WorldToScreenPoint(UiCamera(), c[2]);
        float minX = Mathf.Min(a.x, b.x), maxX = Mathf.Max(a.x, b.x);
        if (maxX - minX <= 1f) return;
        float t = Mathf.Clamp01((screenPos.x - minX) / (maxX - minX));
        float v = Mathf.Lerp(sl.minValue, sl.maxValue, t);
        if (sl.wholeNumbers) v = Mathf.Round(v);
        sl.value = v;                       // 触发 onValueChanged -> 写回设置 + 刷数值文本
    }

    private Slider FindSliderAt(Vector2 screenPos)
    {
        RectTransform row = RowAt(screenPos);
        if (row == null || row.childCount < 2) return null;
        return row.GetChild(1).GetComponent<Slider>();
    }

    private RectTransform RowAt(Vector2 screenPos)
    {
        int n = content.childCount;
        Camera cam = UiCamera();
        for (int i = 0; i < n; i++)
        {
            RectTransform row = content.GetChild(i) as RectTransform;
            if (row == null || !row.gameObject.activeSelf) continue;
            if (RectTransformUtility.RectangleContainsScreenPoint(row, screenPos, cam))
                return row;
        }
        return null;
    }

    private bool InViewport(Vector2 screenPos)
    {
        if (viewport == null) return false;
        Vector3[] c = new Vector3[4];
        viewport.GetWorldCorners(c);
        Vector2 a = RectTransformUtility.WorldToScreenPoint(UiCamera(), c[0]);
        Vector2 b = RectTransformUtility.WorldToScreenPoint(UiCamera(), c[2]);
        float minX = Mathf.Min(a.x, b.x), maxX = Mathf.Max(a.x, b.x);
        float minY = Mathf.Min(a.y, b.y), maxY = Mathf.Max(a.y, b.y);
        return screenPos.x >= minX && screenPos.x <= maxX && screenPos.y >= minY && screenPos.y <= maxY;
    }
}
