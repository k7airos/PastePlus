using PastePlus.Core.Localization;
using PastePlus.Core.Settings;
using Xunit;

namespace PastePlus.Tests;

public sealed class PinDoubleClickTests
{
    [Fact]
    public void SettingsCodecDefaultsLegacyAndMalformedPinDoubleClickActionAndRoundTripsAll()
    {
        Assert.Equal(PinDoubleClickAction.EditAnnotations, new AppSettings().PinDoubleClickAction);

        // 旧配置缺省时回落默认「重新编辑」
        var legacy = SettingsCodec.Decode(SettingsCodec.Parse("""{"schemaVersion":1}"""u8.ToArray()));
        Assert.Equal(PinDoubleClickAction.EditAnnotations, legacy.PinDoubleClickAction);

        // 未知值与错误类型安全回落，且不破坏相邻配置
        var unknown = SettingsCodec.Decode(SettingsCodec.Parse(
            """{"schemaVersion":1,"pinDoubleClickAction":"futureUnknownAction","restorePinsOnLaunch":false}"""u8.ToArray()));
        Assert.Equal(PinDoubleClickAction.EditAnnotations, unknown.PinDoubleClickAction);
        Assert.False(unknown.RestorePinsOnLaunch);

        var wrongType = SettingsCodec.Decode(SettingsCodec.Parse(
            """{"schemaVersion":1,"pinDoubleClickAction":123}"""u8.ToArray()));
        Assert.Equal(PinDoubleClickAction.EditAnnotations, wrongType.PinDoubleClickAction);

        // 全部枚举值编解码往返一致，且保持未知键不丢
        var original = SettingsCodec.Parse("""{"futureKey":"keep"}"""u8.ToArray());
        foreach (var action in PinDoubleClickPolicy.All)
        {
            var encoded = SettingsCodec.Parse(SettingsCodec.Encode(new AppSettings { PinDoubleClickAction = action }, original));
            Assert.Equal(action.RawValue(), encoded["pinDoubleClickAction"]!.GetValue<string>());
            Assert.Equal("keep", encoded["futureKey"]!.GetValue<string>());
            var decoded = SettingsCodec.Decode(encoded);
            Assert.Equal(action, decoded.PinDoubleClickAction);
        }

        // 大小写与空白容错解析
        Assert.Equal(PinDoubleClickAction.ClosePin, PinDoubleClickPolicy.Parse(" CLOSEPIN "));
        Assert.Equal(PinDoubleClickAction.ActualSize, PinDoubleClickPolicy.Parse("actualsize"));
        Assert.Equal(PinDoubleClickAction.EditAnnotations, PinDoubleClickPolicy.Parse(null));
    }

    [Fact]
    public void FormatMenuTitleAnnotatesOnlyBoundActionWithoutDuplicateParentheses()
    {
        using (AppLocalization.WithResolvedLanguage(ResolvedAppLanguage.ZhHans))
        {
            Assert.Equal(
                "关闭钉图（Esc / 双击）",
                PinDoubleClickPolicy.FormatMenuTitle("关闭钉图", "Esc", PinDoubleClickAction.ClosePin, PinDoubleClickAction.ClosePin));
            Assert.Equal(
                "关闭钉图（Esc）",
                PinDoubleClickPolicy.FormatMenuTitle("关闭钉图", "Esc", PinDoubleClickAction.ClosePin, PinDoubleClickAction.EditAnnotations));
            Assert.Equal(
                "下载（双击）",
                PinDoubleClickPolicy.FormatMenuTitle("下载", null, PinDoubleClickAction.Download, PinDoubleClickAction.Download));
            Assert.Equal(
                "下载",
                PinDoubleClickPolicy.FormatMenuTitle("下载", null, PinDoubleClickAction.Download, PinDoubleClickAction.ClosePin));
            Assert.Equal(
                "编辑标注（Ctrl+E / 双击）",
                PinDoubleClickPolicy.FormatMenuTitle("编辑标注", "Ctrl+E", PinDoubleClickAction.EditAnnotations, PinDoubleClickAction.EditAnnotations));

            // 设为「无操作」时任何菜单项均不附加双击标注
            foreach (var action in PinDoubleClickPolicy.All)
            {
                if (action == PinDoubleClickAction.None) continue;
                Assert.Equal(
                    "操作",
                    PinDoubleClickPolicy.FormatMenuTitle("操作", null, action, PinDoubleClickAction.None));
                Assert.Equal(
                    "操作（Esc）",
                    PinDoubleClickPolicy.FormatMenuTitle("操作", "Esc", action, PinDoubleClickAction.None));
            }
        }

        using (AppLocalization.WithResolvedLanguage(ResolvedAppLanguage.ZhHant))
        {
            Assert.Equal(
                "關閉釘圖（Esc / 雙擊）",
                PinDoubleClickPolicy.FormatMenuTitle("關閉釘圖", "Esc", PinDoubleClickAction.ClosePin, PinDoubleClickAction.ClosePin));
            Assert.Equal(
                "下載（雙擊）",
                PinDoubleClickPolicy.FormatMenuTitle("下載", null, PinDoubleClickAction.Download, PinDoubleClickAction.Download));
        }

        using (AppLocalization.WithResolvedLanguage(ResolvedAppLanguage.En))
        {
            Assert.Equal(
                "Close Pin (Esc / Double-click)",
                PinDoubleClickPolicy.FormatMenuTitle("Close Pin", "Esc", PinDoubleClickAction.ClosePin, PinDoubleClickAction.ClosePin));
            Assert.Equal(
                "Close Pin (Esc)",
                PinDoubleClickPolicy.FormatMenuTitle("Close Pin", "Esc", PinDoubleClickAction.ClosePin, PinDoubleClickAction.None));
            Assert.Equal(
                "Download (Double-click)",
                PinDoubleClickPolicy.FormatMenuTitle("Download", null, PinDoubleClickAction.Download, PinDoubleClickAction.Download));
            Assert.Equal(
                "Recognize Text (OCR) (Double-click)",
                PinDoubleClickPolicy.FormatMenuTitle("Recognize Text (OCR)", null, PinDoubleClickAction.RecognizeText, PinDoubleClickAction.RecognizeText));
        }
    }

    [Fact]
    public void ResolveHandlesAllActionsAndInteractionBoundaryGuards()
    {
        // 默认重新编辑：可编辑图片进标注，不可编辑钉图按平台回落智能缩放或原始尺寸
        Assert.Equal(
            PinDoubleClickResolution.EditAnnotations,
            PinDoubleClickPolicy.Resolve(
                PinDoubleClickAction.EditAnnotations,
                isClickThrough: false,
                hasModifierKeys: false,
                isModalOrMenuOpen: false,
                isEditableImage: true,
                isImageContent: true));
        Assert.Equal(
            PinDoubleClickResolution.SmartMagnifyFallback,
            PinDoubleClickPolicy.Resolve(
                PinDoubleClickAction.EditAnnotations,
                isClickThrough: false,
                hasModifierKeys: false,
                isModalOrMenuOpen: false,
                isEditableImage: false,
                isImageContent: false,
                nonEditableEditFallbackToSmartMagnify: true));
        Assert.Equal(
            PinDoubleClickResolution.ActualSize,
            PinDoubleClickPolicy.Resolve(
                PinDoubleClickAction.EditAnnotations,
                isClickThrough: false,
                hasModifierKeys: false,
                isModalOrMenuOpen: false,
                isEditableImage: false,
                isImageContent: false,
                nonEditableEditFallbackToSmartMagnify: false));

        // 交互边界拦截：鼠标穿透态、按住修饰键、弹窗或右键菜单打开时均不触发
        Assert.Equal(
            PinDoubleClickResolution.Ignored,
            PinDoubleClickPolicy.Resolve(
                PinDoubleClickAction.ClosePin,
                isClickThrough: true,
                hasModifierKeys: false,
                isModalOrMenuOpen: false,
                isEditableImage: true,
                isImageContent: true));
        Assert.Equal(
            PinDoubleClickResolution.Ignored,
            PinDoubleClickPolicy.Resolve(
                PinDoubleClickAction.ClosePin,
                isClickThrough: false,
                hasModifierKeys: true,
                isModalOrMenuOpen: false,
                isEditableImage: true,
                isImageContent: true));
        Assert.Equal(
            PinDoubleClickResolution.Ignored,
            PinDoubleClickPolicy.Resolve(
                PinDoubleClickAction.ClosePin,
                isClickThrough: false,
                hasModifierKeys: false,
                isModalOrMenuOpen: true,
                isEditableImage: true,
                isImageContent: true));

        // 文本/非图片钉图在配置 OCR 时安全忽略，图片钉图正常触发
        Assert.Equal(
            PinDoubleClickResolution.Ignored,
            PinDoubleClickPolicy.Resolve(
                PinDoubleClickAction.RecognizeText,
                isClickThrough: false,
                hasModifierKeys: false,
                isModalOrMenuOpen: false,
                isEditableImage: false,
                isImageContent: false));
        Assert.Equal(
            PinDoubleClickResolution.RecognizeText,
            PinDoubleClickPolicy.Resolve(
                PinDoubleClickAction.RecognizeText,
                isClickThrough: false,
                hasModifierKeys: false,
                isModalOrMenuOpen: false,
                isEditableImage: true,
                isImageContent: true));

        // 其余动作直接派发，None 安全忽略
        Assert.Equal(PinDoubleClickResolution.ClosePin, PinDoubleClickPolicy.Resolve(PinDoubleClickAction.ClosePin, false, false, false, true, true));
        Assert.Equal(PinDoubleClickResolution.ActualSize, PinDoubleClickPolicy.Resolve(PinDoubleClickAction.ActualSize, false, false, false, true, true));
        Assert.Equal(PinDoubleClickResolution.Copy, PinDoubleClickPolicy.Resolve(PinDoubleClickAction.Copy, false, false, false, true, true));
        Assert.Equal(PinDoubleClickResolution.Download, PinDoubleClickPolicy.Resolve(PinDoubleClickAction.Download, false, false, false, true, true));
        Assert.Equal(PinDoubleClickResolution.SaveAs, PinDoubleClickPolicy.Resolve(PinDoubleClickAction.SaveAs, false, false, false, true, true));
        Assert.Equal(PinDoubleClickResolution.ToggleClickThrough, PinDoubleClickPolicy.Resolve(PinDoubleClickAction.ToggleClickThrough, false, false, false, true, true));
        Assert.Equal(PinDoubleClickResolution.Ignored, PinDoubleClickPolicy.Resolve(PinDoubleClickAction.None, false, false, false, true, true));
    }

    [Fact]
    public void SettingsSearchCatalogFindsPinDoubleClickUnderHotkeysAdvanced()
    {
        using (AppLocalization.WithResolvedLanguage(ResolvedAppLanguage.ZhHans))
        {
            var zhResults = SettingsSearchCatalog.Search("钉图 双击");
            var zhHit = Assert.Single(zhResults, entry => entry.Id == "key.pin_double_click");
            Assert.Equal("hotkeys", zhHit.SectionId);
            Assert.True(zhHit.ExpandAdvanced);
            Assert.Equal("shortcuts_pin_double_click", zhHit.TargetId);
        }

        using (AppLocalization.WithResolvedLanguage(ResolvedAppLanguage.En))
        {
            var enResults = SettingsSearchCatalog.Search("pin double-click");
            Assert.Contains(enResults, entry => entry.Id == "key.pin_double_click");
        }
    }
}
