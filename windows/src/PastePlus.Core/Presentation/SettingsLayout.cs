namespace PastePlus.Core.Presentation;

/// <summary>设置窗口的尺寸约定（windows/DESIGN.md「设置窗口」），和 mac 是同一组数字。</summary>
public static class SettingsLayout
{
    public const int WindowWidth = 812;
    public const int WindowHeight = 600;
    public const int MinimumWidth = 700;
    public const int MinimumHeight = 460;
    public const int SidebarWidth = 212;
    /// <summary>阅读列最宽。</summary>
    public const double ColumnMaxWidth = 600;
    /// <summary>卡片里所有行的水平内边距。</summary>
    public const double RowInset = 16;
    public const double RowPadding = 10;
    public const double RowMinHeight = 44;
    /// <summary>带一行说明的行。</summary>
    public const double TallRowMinHeight = 56;
    public const double ControlHeight = 30;

    /// <summary>右侧控件的三档宽度：短单位下拉与步进器、标准下拉与快捷键框、滑块等复合控件。</summary>
    public const double CompactSlot = 124;
    public const double StandardSlot = 168;
    public const double WideSlot = 220;

    public const double SlotSpacing = 8;
    public const double SliderTrackWidth = 136;
    public const double SliderValueWidth = 44;
    public const double SliderResetSize = 24;
    /// <summary>下拉加试听按钮，合起来占一个宽槽。</summary>
    public const double PreviewPickerWidth = 182;
    public const double PreviewButtonSize = 30;

    /// <summary>分段选择最多几项，超过就用下拉。</summary>
    public const int MaximumSegments = 4;

    /// <summary>窗口在工作区里居中后的位置（物理像素）；宽高按缩放换算，放不下时缩到工作区以内。</summary>
    public static (int X, int Y, int Width, int Height) CenteredFrame(
        int areaX, int areaY, int areaWidth, int areaHeight, double width, double height, double scale)
    {
        var pixelWidth = Math.Min((int)Math.Round(width * scale), areaWidth);
        var pixelHeight = Math.Min((int)Math.Round(height * scale), areaHeight);
        return (areaX + (areaWidth - pixelWidth) / 2, areaY + (areaHeight - pixelHeight) / 2, pixelWidth, pixelHeight);
    }

    /// <summary>路径从中间省略：开头的盘符和末尾的文件夹名都看得见。</summary>
    public static string MiddleTruncate(string text, int maximumLength)
    {
        if (text.Length <= maximumLength || maximumLength < 3) return text;
        var keep = maximumLength - 1;
        var head = keep / 3;
        var tail = keep - head;
        // 不把代理对从中间切开。
        if (head > 0 && char.IsHighSurrogate(text[head - 1])) head--;
        if (char.IsLowSurrogate(text[^tail])) tail--;
        return string.Concat(text.AsSpan(0, head), "…", text.AsSpan(text.Length - tail));
    }
}

/// <summary>设置搜索结果的键盘选行。</summary>
public static class SettingsSearchNavigation
{
    /// <summary>↑↓ 移动高亮行，到头绕回另一端；没有结果时停在 0。</summary>
    public static int Move(int current, int count, int delta) =>
        count <= 0 ? 0 : (((current + delta) % count) + count) % count;
}
