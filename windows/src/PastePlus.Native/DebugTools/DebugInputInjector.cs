#if PASTEPLUS_DEBUG_TOOLS
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace PastePlus.Native.DebugTools;

public enum DebugMouseButton
{
    Left,
    Right,
    Middle,
}

/// <summary>
/// 调试通道专用的 Win32 输入注入器（鼠标移动/点击/右键/双击/拖拽/滚轮、快捷键组合、Unicode 文本输入）。
/// 仅在 PASTEPLUS_DEBUG_TOOLS 下编译；正式版不编入。
/// </summary>
public static partial class DebugInputInjector
{
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    public static bool MoveCursor(int screenX, int screenY)
    {
        var (nx, ny) = NormalizeVirtualDesktop(screenX, screenY);
        var inputs = new INPUT[]
        {
            Mouse(nx, ny, 0, MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_ABSOLUTE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_VIRTUALDESK),
        };
        return Send(inputs) > 0;
    }

    public static async Task<bool> ClickAsync(int screenX, int screenY, DebugMouseButton button = DebugMouseButton.Left, bool doubleClick = false)
    {
        var (nx, ny) = NormalizeVirtualDesktop(screenX, screenY);
        var (down, up) = ButtonFlags(button);
        var moveFlag = MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_ABSOLUTE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_VIRTUALDESK;

        var first = new INPUT[]
        {
            Mouse(nx, ny, 0, moveFlag),
            Mouse(nx, ny, 0, down | MOUSE_EVENT_FLAGS.MOUSEEVENTF_ABSOLUTE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_VIRTUALDESK),
            Mouse(nx, ny, 0, up | MOUSE_EVENT_FLAGS.MOUSEEVENTF_ABSOLUTE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_VIRTUALDESK),
        };
        if (Send(first) == 0) return false;
        if (!doubleClick) return true;

        // 让出 UI 线程，确保第一击消息被消息泵消费后再发第二击。
        await Task.Delay(40).ConfigureAwait(false);
        var second = new INPUT[]
        {
            Mouse(nx, ny, 0, down | MOUSE_EVENT_FLAGS.MOUSEEVENTF_ABSOLUTE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_VIRTUALDESK),
            Mouse(nx, ny, 0, up | MOUSE_EVENT_FLAGS.MOUSEEVENTF_ABSOLUTE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_VIRTUALDESK),
        };
        return Send(second) > 0;
    }

    public static async Task<bool> DragAsync(
        int fromX,
        int fromY,
        int toX,
        int toY,
        DebugMouseButton button = DebugMouseButton.Left,
        int steps = 12,
        int durationMs = 180)
    {
        var clampedSteps = Math.Clamp(steps, 2, 60);
        var delayMs = Math.Clamp(durationMs / clampedSteps, 4, 80);
        var (down, up) = ButtonFlags(button);
        var abs = MOUSE_EVENT_FLAGS.MOUSEEVENTF_ABSOLUTE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_VIRTUALDESK;

        var (sx, sy) = NormalizeVirtualDesktop(fromX, fromY);
        if (Send([
            Mouse(sx, sy, 0, MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE | abs),
            Mouse(sx, sy, 0, down | abs),
        ]) == 0)
        {
            return false;
        }

        for (var i = 1; i <= clampedSteps; i++)
        {
            await Task.Delay(delayMs).ConfigureAwait(false);
            var t = (double)i / clampedSteps;
            var x = (int)Math.Round(fromX + (toX - fromX) * t);
            var y = (int)Math.Round(fromY + (toY - fromY) * t);
            var (nx, ny) = NormalizeVirtualDesktop(x, y);
            Send([Mouse(nx, ny, 0, MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE | abs)]);
        }

        var (ex, ey) = NormalizeVirtualDesktop(toX, toY);
        return Send([Mouse(ex, ey, 0, up | abs)]) > 0;
    }

    public static bool Wheel(int screenX, int screenY, int delta, bool horizontal = false)
    {
        var (nx, ny) = NormalizeVirtualDesktop(screenX, screenY);
        var flag = horizontal ? MOUSE_EVENT_FLAGS.MOUSEEVENTF_HWHEEL : MOUSE_EVENT_FLAGS.MOUSEEVENTF_WHEEL;
        var inputs = new INPUT[]
        {
            Mouse(nx, ny, 0, MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_ABSOLUTE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_VIRTUALDESK),
            Mouse(nx, ny, unchecked((uint)delta), flag),
        };
        return Send(inputs) > 0;
    }

    public static bool SendKeyChord(IReadOnlyList<ushort> modifiers, ushort virtualKey)
    {
        var inputs = new List<INPUT>(modifiers.Count * 2 + 2);
        foreach (var mod in modifiers)
        {
            inputs.Add(Key((VIRTUAL_KEY)mod, up: false));
        }
        inputs.Add(Key((VIRTUAL_KEY)virtualKey, up: false));
        inputs.Add(Key((VIRTUAL_KEY)virtualKey, up: true));
        for (var i = modifiers.Count - 1; i >= 0; i--)
        {
            inputs.Add(Key((VIRTUAL_KEY)modifiers[i], up: true));
        }
        return Send([.. inputs]) > 0;
    }

    public static bool SendUnicodeText(string text)
    {
        if (string.IsNullOrEmpty(text)) return true;
        var inputs = new List<INPUT>(text.Length * 2);
        foreach (var ch in text)
        {
            inputs.Add(new INPUT
            {
                type = INPUT_TYPE.INPUT_KEYBOARD,
                Anonymous = new INPUT._Anonymous_e__Union
                {
                    ki = new KEYBDINPUT { wVk = 0, wScan = ch, dwFlags = KEYBD_EVENT_FLAGS.KEYEVENTF_UNICODE },
                },
            });
            inputs.Add(new INPUT
            {
                type = INPUT_TYPE.INPUT_KEYBOARD,
                Anonymous = new INPUT._Anonymous_e__Union
                {
                    ki = new KEYBDINPUT { wVk = 0, wScan = ch, dwFlags = KEYBD_EVENT_FLAGS.KEYEVENTF_UNICODE | KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP },
                },
            });
        }
        return Send([.. inputs]) > 0;
    }

    private static unsafe uint Send(ReadOnlySpan<INPUT> inputs) =>
        PInvoke.SendInput(inputs, sizeof(INPUT));

    private static (int X, int Y) NormalizeVirtualDesktop(int screenX, int screenY)
    {
        var vx = GetSystemMetrics(SmXVirtualScreen);
        var vy = GetSystemMetrics(SmYVirtualScreen);
        var vw = Math.Max(1, GetSystemMetrics(SmCxVirtualScreen));
        var vh = Math.Max(1, GetSystemMetrics(SmCyVirtualScreen));
        var nx = (int)Math.Round(((screenX - vx) * 65535.0) / Math.Max(1, vw - 1));
        var ny = (int)Math.Round(((screenY - vy) * 65535.0) / Math.Max(1, vh - 1));
        return (Math.Clamp(nx, 0, 65535), Math.Clamp(ny, 0, 65535));
    }

    private static (MOUSE_EVENT_FLAGS Down, MOUSE_EVENT_FLAGS Up) ButtonFlags(DebugMouseButton button) => button switch
    {
        DebugMouseButton.Right => (MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTDOWN, MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTUP),
        DebugMouseButton.Middle => (MOUSE_EVENT_FLAGS.MOUSEEVENTF_MIDDLEDOWN, MOUSE_EVENT_FLAGS.MOUSEEVENTF_MIDDLEUP),
        _ => (MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTDOWN, MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTUP),
    };

    private static INPUT Mouse(int x, int y, uint data, MOUSE_EVENT_FLAGS flags) => new()
    {
        type = INPUT_TYPE.INPUT_MOUSE,
        Anonymous = new INPUT._Anonymous_e__Union
        {
            mi = new MOUSEINPUT { dx = x, dy = y, mouseData = data, dwFlags = flags },
        },
    };

    private static INPUT Key(VIRTUAL_KEY key, bool up)
    {
        var flags = up ? KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP : 0;
        if (IsExtendedKey(key)) flags |= KEYBD_EVENT_FLAGS.KEYEVENTF_EXTENDEDKEY;
        return new()
        {
            type = INPUT_TYPE.INPUT_KEYBOARD,
            Anonymous = new INPUT._Anonymous_e__Union
            {
                ki = new KEYBDINPUT { wVk = key, dwFlags = flags },
            },
        };
    }

    private static bool IsExtendedKey(VIRTUAL_KEY key) => key is
        VIRTUAL_KEY.VK_INSERT or VIRTUAL_KEY.VK_DELETE or VIRTUAL_KEY.VK_HOME or VIRTUAL_KEY.VK_END
        or VIRTUAL_KEY.VK_PRIOR or VIRTUAL_KEY.VK_NEXT
        or VIRTUAL_KEY.VK_LEFT or VIRTUAL_KEY.VK_UP or VIRTUAL_KEY.VK_RIGHT or VIRTUAL_KEY.VK_DOWN
        or VIRTUAL_KEY.VK_LWIN or VIRTUAL_KEY.VK_RWIN or VIRTUAL_KEY.VK_RCONTROL or VIRTUAL_KEY.VK_RMENU;

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);
}
#endif
