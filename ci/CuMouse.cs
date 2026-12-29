using UnityEngine;

// CiFix: 光标位置转发层。
// 安卓上 Input.mousePosition 等于"当前手指的位置"。按虚拟按键时手指在按钮上，
// 光标就会被拽到按钮那里，指哪打哪就废了。这里把游戏里所有 Input.mousePosition
// 改成读 CuMouse.Pos：进游戏后用的是"最后一根没按在虚拟键上的手指"的位置，
// 于是你左手拖光标瞄准、右手按左键/右键，光标不会被按键带走。
public static class CuMouse
{
    // 虚拟层是否接管：进了存档就接管（暂停、设置里也算，光标不该突然跳回去）；
    // 主菜单/读图/编辑态不接管，照旧用真实触摸位置 = 点哪就是左键。
    public static bool TakeOver
    {
        get { return CuTouch.Enabled && !CuTouch.EditMode && CuTouch.WorldReady; }
    }

    // 返回 Vector3：原工程里 Input.mousePosition 参与 Vector3 运算，
    // 换回 Vector2 会让 up = pos - transform.position 这类式子变得有歧义。
    public static Vector3 Pos
    {
        get
        {
            if (TakeOver) return new Vector3(CuTouch.Aim.x, CuTouch.Aim.y, 0f);
            return Input.mousePosition;
        }
    }

    // 屏幕坐标（左下原点）转 GUI 坐标（左上原点），给 OnGUI 用
    public static Vector2 Gui(Vector2 screen)
    {
        return new Vector2(screen.x, Screen.height - screen.y);
    }
}
