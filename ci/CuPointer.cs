using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;

// CiFix: 让"虚拟光标"能驱动游戏内的 uGUI（医疗面板的肢体高亮、制作面板的按钮、物品悬浮说明…）。
//
// 这些界面原本靠 StandaloneInputModule 每帧读 Input.mousePosition 来做 RaycastAll：
// 在安卓上那等于"最后一根手指的位置"，所以玩家接着拖着虚拟光标、界面却永远停在手指那点，
// 表现为"光标指到腿上了，面板里还是胸""制作面板点不动"。
//
// 做法：进存档接管光标时，把 EventSystem 自带的输入模块关掉，改成我们按 CuTouch.Aim 自己做
// RaycastAll 并派发 enter/exit/down/up/click。退出接管（回菜单、开设置、编辑态）时原模块再打开，
// 那时真实触摸照旧生效。
[DefaultExecutionOrder(-9999)]
public class CuPointer : MonoBehaviour
{
    private static CuPointer inst;

    private EventSystem es;
    private BaseInputModule mod;
    private GameObject hover;
    private PointerEventData ped;
    private readonly List<RaycastResult> hits = new List<RaycastResult>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (inst != null) return;
        GameObject go = new GameObject("CuPointer");
        Object.DontDestroyOnLoad(go);
        inst = go.AddComponent<CuPointer>();
    }

    // 只在"这三个面板开着"时才接管 uGUI：医疗面板 / 制作面板 / 商人交易。
    // 其余时候（跑图、开枪、背包）原生输入模块保持启用，触屏照旧能按，光标只负责瞄准。
    public static bool PanelOpen
    {
        get
        {
            PlayerCamera pc = PlayerCamera.main;
            if (pc == null) return false;
            if (pc.woundView != null && pc.woundView.activeSelf) return true;
            if (pc.craftingPanel != null && pc.craftingPanel.activeSelf) return true;
            if (pc.tradeMenu != null && pc.tradeMenu.activeSelf) return true;
            return false;
        }
    }

    private bool TakeOver
    {
        get { return CuMouse.TakeOver && PanelOpen; }
    }

    private void Update()
    {
        if (es == null)
        {
            es = EventSystem.current;
            mod = null;
            hover = null;
            if (es == null) return;
        }

        bool want = TakeOver;

        // 缓存模块：EventSystem.currentInputModule 在模块被关掉后会变 null，所以直接取组件
        if (mod == null) mod = es.GetComponent<BaseInputModule>();
        if (mod != null && mod.enabled != !want) mod.enabled = !want;

        if (!want) { ClearHover(); return; }

        if (ped == null) ped = new PointerEventData(es);
        Vector3 p = CuMouse.Pos;
        ped.Reset();
        ped.position = new Vector2(p.x, p.y);
        ped.pointerId = -1;                                  // -1 = 鼠标左键，-2 = 鼠标右键
        ped.button = PointerEventData.InputButton.Left;
        ped.delta = Vector2.zero;

        hits.Clear();
        es.RaycastAll(ped, hits);
        GameObject tgt = null;
        for (int i = 0; i < hits.Count; i++)
        {
            GameObject g = hits[i].gameObject;
            if (g == null) continue;
            if (!g.activeInHierarchy) continue;
            tgt = g;
            break;
        }

        if (tgt != hover)
        {
            if (hover != null) ExecuteEvents.Execute(hover, ped, ExecuteEvents.pointerExitHandler);
            hover = tgt;
            if (hover != null) ExecuteEvents.Execute(hover, ped, ExecuteEvents.pointerEnterHandler);
        }

        HandleClick(ped);
    }

    // 左键/右键的按下与抬起都按"光标当前停在谁身上"派发，和 StandaloneInputModule 的做法一致
    private void HandleClick(PointerEventData left)
    {
        DispatchButton(left, KeyCode.Mouse0, PointerEventData.InputButton.Left, -1);
        DispatchButton(left, KeyCode.Mouse1, PointerEventData.InputButton.Right, -2);
    }

    private void DispatchButton(PointerEventData baseData, KeyCode key, PointerEventData.InputButton btn, int pid)
    {
        bool down = CuKeys.GetKeyDown(key);
        bool up = CuKeys.GetKeyUp(key);
        if (!down && !up) return;
        if (hover == null) return;

        PointerEventData d = new PointerEventData(es);
        d.position = baseData.position;
        d.delta = Vector2.zero;
        d.pointerId = pid;
        d.button = btn;
        d.clickCount = 1;
        d.pointerPress = hover;
        d.rawPointerPress = hover;

        if (down)
        {
            d.pointerPress = hover;
            ExecuteEvents.Execute(hover, d, ExecuteEvents.pointerDownHandler);
        }
        if (up)
        {
            ExecuteEvents.Execute(hover, d, ExecuteEvents.pointerUpHandler);
            if (btn == PointerEventData.InputButton.Left)
                ExecuteEvents.Execute(hover, d, ExecuteEvents.pointerClickHandler);
            d.pointerPress = null;
        }
    }

    private void ClearHover()
    {
        if (hover == null) return;
        if (ped == null) { hover = null; return; }
        ExecuteEvents.Execute(hover, ped, ExecuteEvents.pointerExitHandler);
        hover = null;
    }
}
