#if PASTEPLUS_DEBUG_TOOLS
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;

namespace PastePlus.App.DebugTools;

/// <summary>
/// 调试版为自绘 Border 控件（IconButton、FilterPill、ActionPillButton、SegmentedControl）挂接的语义与点击钩子。
/// 使用 ConditionalWeakTable 不增加对象强引用、不泄漏内存；正式版完全不编译。
/// </summary>
internal static class DebugInteraction
{
    internal sealed class Binding
    {
        public string Role { get; init; } = "button";
        public Action? Invoke { get; init; }
        public Func<bool?>? IsSelected { get; init; }
        public Func<string?>? GetText { get; init; }
    }

    private static readonly ConditionalWeakTable<DependencyObject, Binding> Bindings = new();

    public static void Register(
        DependencyObject element,
        string role,
        Action? invoke = null,
        Func<bool?>? isSelected = null,
        Func<string?>? getText = null,
        string? automationId = null)
    {
        Bindings.AddOrUpdate(element, new Binding
        {
            Role = role,
            Invoke = invoke,
            IsSelected = isSelected,
            GetText = getText,
        });
        if (!string.IsNullOrWhiteSpace(automationId) && string.IsNullOrEmpty(AutomationProperties.GetAutomationId(element)))
        {
            AutomationProperties.SetAutomationId(element, automationId);
        }
    }

    public static Binding? Get(DependencyObject element) =>
        Bindings.TryGetValue(element, out var binding) ? binding : null;
}
#endif
