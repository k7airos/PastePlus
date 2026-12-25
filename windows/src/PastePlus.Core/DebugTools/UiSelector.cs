#if PASTEPLUS_DEBUG_TOOLS
using System.Text.Json.Nodes;

namespace PastePlus.Core.DebugTools;

/// <summary>
/// 控件查询选择器：支持按 ref、窗口名、automationId、name/text（精确或包含）、控件类型、角色与索引定位节点。
/// </summary>
public sealed record UiSelector
{
    public string? Ref { get; init; }
    public string? Window { get; init; }
    public string? AutomationId { get; init; }
    public string? Name { get; init; }
    public string? NameContains { get; init; }
    public string? Text { get; init; }
    public string? TextContains { get; init; }
    public string? Tooltip { get; init; }
    public string? Type { get; init; }
    public string? Role { get; init; }
    public bool? Interactive { get; init; }
    public bool VisibleOnly { get; init; } = true;
    public bool? Enabled { get; init; }
    public int Index { get; init; }

    public bool HasAnyFilter =>
        Ref is not null
        || Window is not null
        || AutomationId is not null
        || Name is not null
        || NameContains is not null
        || Text is not null
        || TextContains is not null
        || Tooltip is not null
        || Type is not null
        || Role is not null
        || Interactive.HasValue
        || Enabled.HasValue;

    public static UiSelector Parse(JsonObject parameters, bool ignoreTopLevelText = false)
    {
        var hasNestedSelector = parameters["selector"] is JsonObject;
        var source = parameters["selector"] as JsonObject ?? parameters;
        return new UiSelector
        {
            Ref = UiTreeOptions.ReadString(source, "ref") ?? UiTreeOptions.ReadString(parameters, "ref"),
            Window = UiTreeOptions.ReadString(source, "window") ?? UiTreeOptions.ReadString(parameters, "window"),
            AutomationId = UiTreeOptions.ReadString(source, "automationId") ?? UiTreeOptions.ReadString(source, "id"),
            Name = UiTreeOptions.ReadString(source, "name"),
            NameContains = UiTreeOptions.ReadString(source, "nameContains"),
            Text = (!hasNestedSelector && ignoreTopLevelText) ? null : UiTreeOptions.ReadString(source, "text"),
            TextContains = UiTreeOptions.ReadString(source, "textContains"),
            Tooltip = UiTreeOptions.ReadString(source, "tooltip"),
            Type = UiTreeOptions.ReadString(source, "type"),
            Role = UiTreeOptions.ReadString(source, "role"),
            Interactive = UiTreeOptions.ReadBool(source, "interactive") ?? UiTreeOptions.ReadBool(source, "interactiveOnly"),
            VisibleOnly = UiTreeOptions.ReadBool(source, "visibleOnly") ?? !(UiTreeOptions.ReadBool(source, "includeInvisible") ?? false),
            Enabled = UiTreeOptions.ReadBool(source, "enabled"),
            Index = Math.Max(0, UiTreeOptions.ReadInt(source, "index") ?? UiTreeOptions.ReadInt(parameters, "index") ?? 0),
        };
    }

    public bool Matches(UiNodeSnapshot node)
    {
        if (Ref is not null && !node.Ref.Equals(Ref, StringComparison.OrdinalIgnoreCase))
            return false;
        if (Window is not null && !node.Window.Equals(Window, StringComparison.OrdinalIgnoreCase))
            return false;
        if (VisibleOnly && !node.Visible)
            return false;
        if (Enabled.HasValue && node.Enabled != Enabled.Value)
            return false;
        if (Interactive.HasValue && node.Interactive != Interactive.Value)
            return false;
        if (Type is not null && !node.Type.Equals(Type, StringComparison.OrdinalIgnoreCase))
            return false;
        if (Role is not null && !string.Equals(node.Role, Role, StringComparison.OrdinalIgnoreCase))
            return false;
        if (AutomationId is not null && !string.Equals(node.AutomationId, AutomationId, StringComparison.OrdinalIgnoreCase))
            return false;
        if (Name is not null && !string.Equals(node.Name, Name, StringComparison.OrdinalIgnoreCase))
            return false;
        if (NameContains is not null && (node.Name is null || !node.Name.Contains(NameContains, StringComparison.OrdinalIgnoreCase)))
            return false;
        if (Tooltip is not null && (node.Tooltip is null || !node.Tooltip.Contains(Tooltip, StringComparison.OrdinalIgnoreCase)))
            return false;

        if (Text is not null)
        {
            var matched = string.Equals(node.Text, Text, StringComparison.OrdinalIgnoreCase)
                || string.Equals(node.Name, Text, StringComparison.OrdinalIgnoreCase)
                || string.Equals(node.Value, Text, StringComparison.OrdinalIgnoreCase);
            if (!matched) return false;
        }

        if (TextContains is not null)
        {
            var matched = (node.Text?.Contains(TextContains, StringComparison.OrdinalIgnoreCase) ?? false)
                || (node.Name?.Contains(TextContains, StringComparison.OrdinalIgnoreCase) ?? false)
                || (node.Value?.Contains(TextContains, StringComparison.OrdinalIgnoreCase) ?? false)
                || (node.Tooltip?.Contains(TextContains, StringComparison.OrdinalIgnoreCase) ?? false);
            if (!matched) return false;
        }

        return true;
    }

    public IReadOnlyList<UiNodeSnapshot> MatchAll(IEnumerable<UiNodeSnapshot> roots, int limit = 200)
    {
        var matches = new List<UiNodeSnapshot>();
        foreach (var root in roots)
        {
            foreach (var node in root.DescendantsAndSelf())
            {
                if (!Matches(node)) continue;
                matches.Add(node);
                if (matches.Count >= limit) return matches;
            }
        }
        return matches;
    }

    /// <summary>
    /// 按选择器解析单个目标节点。若未指定 Type/AutomationId 且有多个匹配，优先挑选交互节点（Interactive=true）以减少点中内部 TextBlock 的情况。
    /// </summary>
    public UiNodeSnapshot? Resolve(IEnumerable<UiNodeSnapshot> roots)
    {
        var all = MatchAll(roots, limit: Math.Max(64, Index + 16));
        if (all.Count == 0) return null;

        if (Ref is null && Type is null && Interactive is null)
        {
            var interactive = all.Where(n => n.Interactive).ToList();
            if (interactive.Count > Index) return interactive[Index];
        }

        return Index < all.Count ? all[Index] : null;
    }
}
#endif
