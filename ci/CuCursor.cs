using UnityEngine;
using UnityEngine.UI;

// 安卓上没有系统鼠标指针，这里自绘一个跟随触点的光标，保证“看得见指针、指哪点哪”。
// 完全不吃 UI 射线（不挂 GraphicRaycaster、raycastTarget = false），不会挡住游戏点击。
public class CuCursor : MonoBehaviour
{
    private static CuCursor inst;
    private RectTransform rt;
    private Image img;
    private Canvas canvas;
    private float lastActive;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (inst != null) return;
        GameObject go = new GameObject("CuCursor");
        Object.DontDestroyOnLoad(go);
        inst = go.AddComponent<CuCursor>();
    }

    private void Awake()
    {
        GameObject cgo = new GameObject("CuCursorCanvas");
        cgo.transform.SetParent(transform, false);
        canvas = cgo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32000;

        GameObject igo = new GameObject("Cursor");
        igo.transform.SetParent(cgo.transform, false);
        img = igo.AddComponent<Image>();
        img.raycastTarget = false;
        Sprite sp = null;
        Texture2D tex = Resources.Load<Texture2D>("ci_cursor");
        if (tex != null)
        {
            sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0f, 1f), 100f);
        }
        if (sp != null)
        {
            img.sprite = sp;
            img.SetNativeSize();
        }
        else
        {
            img.color = new Color(1f, 1f, 1f, 0.85f);
            img.rectTransform.sizeDelta = new Vector2(24f, 24f);
        }
        rt = img.rectTransform;
        rt.pivot = new Vector2(0f, 1f);
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.zero;

        Cursor.visible = false;
    }

    private void Update()
    {
        bool touched = Input.touchCount > 0;
        if (touched)
        {
            Touch t = Input.GetTouch(0);
            if (t.phase != TouchPhase.Ended && t.phase != TouchPhase.Canceled)
            {
                lastActive = Time.unscaledTime;
            }
        }
        else if (Input.GetMouseButton(0) || Input.GetMouseButtonDown(0))
        {
            lastActive = Time.unscaledTime;
        }

        // 存档里光标常亮（触摸拖动的光标，松手也不能消失），菜单里才按"触摸后 3 秒"淡出
        bool visible = CuTouch.WorldReady || touched || (Time.unscaledTime - lastActive) < 3f;
        if (img != null) img.enabled = visible;
        if (!visible) return;

        Vector3 pv = CuMouse.Pos;   // 存档里取拖动式光标位置，菜单里就是真实触摸位置
        Vector2 p = new Vector2(pv.x, pv.y);
        // Overlay Canvas：canvas 坐标就是屏幕像素
        rt.position = new Vector3(p.x, p.y, 0f);
    }
}
