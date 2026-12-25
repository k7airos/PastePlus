#if PASTEPLUS_DEBUG_TOOLS
using System.Text.Json.Nodes;

namespace PastePlus.Core.DebugTools;

public readonly record struct UiBounds(double X, double Y, double Width, double Height)
{
    public double CenterX => X + Width / 2.0;
    public double CenterY => Y + Height / 2.0;
    public bool IsNonEmpty => Width > 0 && Height > 0;

    public JsonObject ToJson() => new()
    {
        ["x"] = Math.Round(X, 2),
        ["y"] = Math.Round(Y, 2),
        ["width"] = Math.Round(Width, 2),
        ["height"] = Math.Round(Height, 2),
    };
}

public readonly record struct UiScreenBounds(int X, int Y, int Width, int Height)
{
    public int CenterX => X + Width / 2;
    public int CenterY => Y + Height / 2;
    public bool IsNonEmpty => Width > 0 && Height > 0;

    public JsonObject ToJson() => new()
    {
        ["x"] = X,
        ["y"] = Y,
        ["width"] = Width,
        ["height"] = Height,
    };
}

/// <summary>
/// 控件树节点快照：描述 WinUI 3 可视树和浮层弹窗中的任意元素，100% 纯数据结构、无反射、可跨平台单测。
/// </summary>
public sealed record UiNodeSnapshot
{
    public required string Ref { get; init; }
    public required string Window { get; init; }
    public required string Type { get; init; }
    public string? Role { get; init; }
    public string? AutomationId { get; init; }
    public string? Name { get; init; }
    public string? Tooltip { get; init; }
    public string? Text { get; init; }
    public string? Value { get; init; }
    public bool? Checked { get; init; }
    public bool? Selected { get; init; }
    public bool Visible { get; init; }
    public bool Enabled { get; init; } = true;
    public bool Focused { get; init; }
    public bool Interactive { get; init; }
    public bool IsPopup { get; init; }
    public IReadOnlyList<string> Actions { get; init; } = Array.Empty<string>();
    public UiBounds Bounds { get; init; }
    public UiScreenBounds ScreenBounds { get; init; }
    public IReadOnlyList<UiNodeSnapshot> Children { get; init; } = Array.Empty<UiNodeSnapshot>();

    /// <summary>判断节点是否携带可供筛选/展示的语义信息（紧凑模式下用于折叠纯布局容器）。</summary>
    public bool HasSemanticInfo =>
        Interactive
        || Focused
        || !string.IsNullOrWhiteSpace(AutomationId)
        || !string.IsNullOrWhiteSpace(Name)
        || !string.IsNullOrWhiteSpace(Tooltip)
        || !string.IsNullOrWhiteSpace(Text)
        || !string.IsNullOrWhiteSpace(Value)
        || Checked.HasValue
        || Selected.HasValue
        || IsPopup;

    public JsonObject ToJson(bool includeChildren = true, bool compact = false)
    {
        var obj = new JsonObject
        {
            ["ref"] = Ref,
            ["window"] = Window,
            ["type"] = Type,
        };
        if (!string.IsNullOrWhiteSpace(Role)) obj["role"] = Role;
        if (!string.IsNullOrWhiteSpace(AutomationId)) obj["automationId"] = AutomationId;
        if (!string.IsNullOrWhiteSpace(Name)) obj["name"] = Name;
        if (!string.IsNullOrWhiteSpace(Tooltip)) obj["tooltip"] = Tooltip;
        if (!string.IsNullOrWhiteSpace(Text)) obj["text"] = Text;
        if (Value is not null) obj["value"] = Value;
        if (Checked.HasValue) obj["checked"] = Checked.Value;
        if (Selected.HasValue) obj["selected"] = Selected.Value;

        if (!compact || !Visible) obj["visible"] = Visible;
        if (!compact || !Enabled) obj["enabled"] = Enabled;
        if (Focused) obj["focused"] = true;
        if (Interactive) obj["interactive"] = true;
        if (IsPopup) obj["isPopup"] = true;

        if (Actions.Count > 0)
        {
            var actions = new JsonArray();
            foreach (var action in Actions) actions.Add((JsonNode?)JsonValue.Create(action));
            obj["actions"] = actions;
        }

        if (Bounds.IsNonEmpty) obj["bounds"] = Bounds.ToJson();
        if (ScreenBounds.IsNonEmpty) obj["screenBounds"] = ScreenBounds.ToJson();

        if (includeChildren && Children.Count > 0)
        {
            var children = new JsonArray();
            foreach (var child in Children) children.Add((JsonNode)child.ToJson(includeChildren: true, compact));
            obj["children"] = children;
        }

        return obj;
    }

    /// <summary>深度优先扁平化整棵子树。</summary>
    public IEnumerable<UiNodeSnapshot> DescendantsAndSelf()
    {
        yield return this;
        foreach (var child in Children)
        {
            foreach (var nested in child.DescendantsAndSelf()) yield return nested;
        }
    }

    /// <summary>
    /// 按紧凑或仅交互模式裁剪纯布局外壳（例如无标识的 Grid / StackPanel），提升子节点到父级。
    /// </summary>
    public static IReadOnlyList<UiNodeSnapshot> PruneTree(
        IReadOnlyList<UiNodeSnapshot> roots,
        bool interactiveOnly,
        bool compact)
    {
        if (!interactiveOnly && !compact) return roots;
        var result = new List<UiNodeSnapshot>();
        foreach (var root in roots)
        {
            result.AddRange(PruneNode(root, interactiveOnly, compact));
        }
        return result;
    }

    private static IReadOnlyList<UiNodeSnapshot> PruneNode(
        UiNodeSnapshot node,
        bool interactiveOnly,
        bool compact)
    {
        var prunedChildren = new List<UiNodeSnapshot>();
        foreach (var child in node.Children)
        {
            prunedChildren.AddRange(PruneNode(child, interactiveOnly, compact));
        }

        var keep = interactiveOnly
            ? node.Interactive
            : (node.HasSemanticInfo || prunedChildren.Count > 1);

        if (keep)
        {
            return [node with { Children = prunedChildren }];
        }

        return prunedChildren;
    }
}

public sealed record UiTreeOptions
{
    public string? Window { get; init; }
    public int MaxDepth { get; init; } = 24;
    public int MaxNodes { get; init; } = 2500;
    public bool IncludeInvisible { get; init; }
    public bool InteractiveOnly { get; init; }
    public bool Compact { get; init; }
    public bool IncludePopups { get; init; } = true;

    public static UiTreeOptions Parse(JsonObject parameters)
    {
        return new UiTreeOptions
        {
            Window = ReadString(parameters, "window"),
            MaxDepth = Math.Clamp(ReadInt(parameters, "maxDepth") ?? ReadInt(parameters, "depth") ?? 24, 1, 64),
            MaxNodes = Math.Clamp(ReadInt(parameters, "maxNodes") ?? 2500, 1, 10000),
            IncludeInvisible = ReadBool(parameters, "includeInvisible") ?? false,
            InteractiveOnly = ReadBool(parameters, "interactiveOnly") ?? false,
            Compact = ReadBool(parameters, "compact") ?? false,
            IncludePopups = ReadBool(parameters, "includePopups") ?? true,
        };
    }

    public static string? ReadString(JsonObject obj, string key) =>
        obj[key] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    public static int? ReadInt(JsonObject obj, string key)
    {
        if (obj[key] is not JsonValue v) return null;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<double>(out var d)) return (int)Math.Round(d);
        return null;
    }

    public static bool? ReadBool(JsonObject obj, string key) =>
        obj[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    public static double? ReadDouble(JsonObject obj, string key)
    {
        if (obj[key] is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<int>(out var i)) return i;
        return null;
    }
}
#endif
