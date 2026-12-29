using System.Collections.Generic;
using UnityEngine;

// CiFix: 输入转发层。
// 全局把 Input.GetKey / Input.GetKeyDown / Input.GetKeyUp 改成走这里，
// 这样虚拟按键改变的是"按键状态"，任何脚本里读 KeyBinds 的动作都能被虚拟键触发，
// 不用再逐文件打补丁（原来只接了 PlayerCamera.cs / Body.cs 两个文件）。
// 真实键盘永远保留：先查虚拟键，再落到 Input。
public static class CuKeys
{
    private static readonly HashSet<KeyCode> held = new HashSet<KeyCode>();
    private static readonly HashSet<KeyCode> down = new HashSet<KeyCode>();
    private static readonly HashSet<KeyCode> up = new HashSet<KeyCode>();

    // 每帧由 CuTouch 最先调用，清掉上一帧的瞬时态
    public static void BeginFrame()
    {
        down.Clear();
        up.Clear();
    }

    public static void SetHeld(KeyCode k, bool h)
    {
        if (k == KeyCode.None) return;
        if (h) held.Add(k);
        else held.Remove(k);
    }

    public static void Press(KeyCode k)
    {
        if (k == KeyCode.None) return;
        held.Add(k);
        down.Add(k);
    }

    public static void Release(KeyCode k)
    {
        if (k == KeyCode.None) return;
        held.Remove(k);
        up.Add(k);
    }

    public static void ClearAll()
    {
        held.Clear();
        down.Clear();
        up.Clear();
    }

    // 只看虚拟层自己有没有按住，不叠加真实键盘（CuTouch 判"上一帧状态"用）
    public static bool GetKeyRaw(KeyCode k)
    {
        return k != KeyCode.None && held.Contains(k);
    }

    public static bool GetKey(KeyCode k)
    {
        if (k != KeyCode.None && held.Contains(k)) return true;
        return Input.GetKey(k);
    }

    public static bool GetKeyDown(KeyCode k)
    {
        if (k != KeyCode.None && down.Contains(k)) return true;
        return Input.GetKeyDown(k);
    }

    public static bool GetKeyUp(KeyCode k)
    {
        if (k != KeyCode.None && up.Contains(k)) return true;
        return Input.GetKeyUp(k);
    }
}
