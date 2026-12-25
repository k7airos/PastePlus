#if PASTEPLUS_DEBUG_TOOLS
namespace PastePlus.Core.DebugTools;

/// <summary>
/// 将人性化按键组合（如 "Ctrl+Shift+V"、"Enter"、"Escape"、"F5"、"Alt+Down"）解析为 Win32 虚拟键码。
/// </summary>
public sealed record UiKeySpec(IReadOnlyList<ushort> Modifiers, ushort VirtualKey)
{
    public const ushort VkBack = 0x08;
    public const ushort VkTab = 0x09;
    public const ushort VkReturn = 0x0D;
    public const ushort VkShift = 0x10;
    public const ushort VkControl = 0x11;
    public const ushort VkMenu = 0x12;
    public const ushort VkEscape = 0x1B;
    public const ushort VkSpace = 0x20;
    public const ushort VkPrior = 0x21;
    public const ushort VkNext = 0x22;
    public const ushort VkEnd = 0x23;
    public const ushort VkHome = 0x24;
    public const ushort VkLeft = 0x25;
    public const ushort VkUp = 0x26;
    public const ushort VkRight = 0x27;
    public const ushort VkDown = 0x28;
    public const ushort VkInsert = 0x2D;
    public const ushort VkDelete = 0x2E;
    public const ushort VkLWin = 0x5B;

    public static bool TryParse(string? chord, out UiKeySpec? spec, out string? error)
    {
        spec = null;
        error = null;
        if (string.IsNullOrWhiteSpace(chord))
        {
            error = "Key chord is empty.";
            return false;
        }

        var parts = chord.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            error = "Key chord is empty.";
            return false;
        }

        var modifiers = new List<ushort>();
        ushort? mainKey = null;

        for (var i = 0; i < parts.Length; i++)
        {
            var token = parts[i];
            var isLast = i == parts.Length - 1;
            if (!isLast && TryParseModifier(token, out var mod))
            {
                if (!modifiers.Contains(mod)) modifiers.Add(mod);
                continue;
            }

            if (isLast && TryParseKey(token, out var vk))
            {
                mainKey = vk;
                continue;
            }

            // 允许单按修饰键本身（如 "Escape" 已在 TryParseKey，而 "Win" 也可单独发）
            if (isLast && TryParseModifier(token, out var loneMod))
            {
                mainKey = loneMod;
                continue;
            }

            error = $"Unknown key token '{token}' in chord '{chord}'.";
            return false;
        }

        if (!mainKey.HasValue)
        {
            error = $"Missing main key in chord '{chord}'.";
            return false;
        }

        spec = new UiKeySpec(modifiers, mainKey.Value);
        return true;
    }

    private static bool TryParseModifier(string token, out ushort vk)
    {
        switch (token.ToLowerInvariant())
        {
            case "ctrl" or "control":
                vk = VkControl;
                return true;
            case "shift":
                vk = VkShift;
                return true;
            case "alt" or "option" or "menu":
                vk = VkMenu;
                return true;
            case "win" or "meta" or "super" or "cmd" or "command":
                vk = VkLWin;
                return true;
            default:
                vk = 0;
                return false;
        }
    }

    private static bool TryParseKey(string token, out ushort vk)
    {
        var lower = token.ToLowerInvariant();
        switch (lower)
        {
            case "enter" or "return": vk = VkReturn; return true;
            case "esc" or "escape": vk = VkEscape; return true;
            case "tab": vk = VkTab; return true;
            case "space" or "spacebar": vk = VkSpace; return true;
            case "backspace" or "back": vk = VkBack; return true;
            case "delete" or "del": vk = VkDelete; return true;
            case "insert" or "ins": vk = VkInsert; return true;
            case "home": vk = VkHome; return true;
            case "end": vk = VkEnd; return true;
            case "pageup" or "pgup": vk = VkPrior; return true;
            case "pagedown" or "pgdn": vk = VkNext; return true;
            case "left" or "arrowleft": vk = VkLeft; return true;
            case "up" or "arrowup": vk = VkUp; return true;
            case "right" or "arrowright": vk = VkRight; return true;
            case "down" or "arrowdown": vk = VkDown; return true;
            case "minus" or "-": vk = 0xBD; return true;
            case "plus" or "equal" or "=": vk = 0xBB; return true;
            case "comma" or ",": vk = 0xBC; return true;
            case "period" or ".": vk = 0xBE; return true;
            case "slash" or "/": vk = 0xBF; return true;
            case "semicolon" or ";": vk = 0xBA; return true;
            case "bracketleft" or "[": vk = 0xDB; return true;
            case "bracketright" or "]": vk = 0xDD; return true;
        }

        if (token.Length == 1)
        {
            var ch = char.ToUpperInvariant(token[0]);
            if (ch is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                vk = ch;
                return true;
            }
        }

        if ((lower.StartsWith('f')) && int.TryParse(lower[1..], out var fn) && fn is >= 1 and <= 24)
        {
            vk = (ushort)(0x6F + fn); // VK_F1 = 0x70
            return true;
        }

        vk = 0;
        return false;
    }
}
#endif
