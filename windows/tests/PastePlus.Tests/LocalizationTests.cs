using PastePlus.Core.Diagnostics;
using PastePlus.Core.Localization;
using PastePlus.Core.Models;
using PastePlus.Core.Presentation;
using PastePlus.Core.Services;
using PastePlus.Core.Settings;
using PastePlus.Updates;
using Xunit;

namespace PastePlus.Tests;

public sealed class LocalizationTests
{
    [Theory]
    [InlineData(AppLanguage.System, "zh-CN", ResolvedAppLanguage.ZhHans)]
    [InlineData(AppLanguage.System, "zh-Hans", ResolvedAppLanguage.ZhHans)]
    [InlineData(AppLanguage.System, "zh-Hans-TW", ResolvedAppLanguage.ZhHans)]
    [InlineData(AppLanguage.System, "zh-CHS", ResolvedAppLanguage.ZhHans)]
    [InlineData(AppLanguage.System, "zh-SG", ResolvedAppLanguage.ZhHans)]
    [InlineData(AppLanguage.System, "zh-TW", ResolvedAppLanguage.ZhHant)]
    [InlineData(AppLanguage.System, "zh_TW", ResolvedAppLanguage.ZhHant)]
    [InlineData(AppLanguage.System, "zh-HK", ResolvedAppLanguage.ZhHant)]
    [InlineData(AppLanguage.System, "zh-MO", ResolvedAppLanguage.ZhHant)]
    [InlineData(AppLanguage.System, "zh-Hant", ResolvedAppLanguage.ZhHant)]
    [InlineData(AppLanguage.System, "zh-Hant-TW", ResolvedAppLanguage.ZhHant)]
    [InlineData(AppLanguage.System, "zh-CHT", ResolvedAppLanguage.ZhHant)]
    [InlineData(AppLanguage.System, "zh", ResolvedAppLanguage.ZhHans)]
    [InlineData(AppLanguage.System, "en-US", ResolvedAppLanguage.En)]
    [InlineData(AppLanguage.System, "ja-JP", ResolvedAppLanguage.En)]
    [InlineData(AppLanguage.System, "", ResolvedAppLanguage.En)]
    [InlineData(AppLanguage.ZhHans, "en-US", ResolvedAppLanguage.ZhHans)]
    [InlineData(AppLanguage.ZhHant, "en-US", ResolvedAppLanguage.ZhHant)]
    [InlineData(AppLanguage.En, "zh-CN", ResolvedAppLanguage.En)]
    [InlineData(AppLanguage.En, "zh-TW", ResolvedAppLanguage.En)]
    public void ResolveFollowsPreferenceAndSystemLocale(AppLanguage preference, string locale, ResolvedAppLanguage expected)
    {
        Assert.Equal(expected, AppLocalization.Resolve(preference, locale));
    }

    [Fact]
    public void LanguageCodeRoundTripsAndFallsBackToSystem()
    {
        Assert.Equal("system", AppLocalization.Encode(AppLanguage.System));
        Assert.Equal("zh-Hans", AppLocalization.Encode(AppLanguage.ZhHans));
        Assert.Equal("zh-Hant", AppLocalization.Encode(AppLanguage.ZhHant));
        Assert.Equal("en", AppLocalization.Encode(AppLanguage.En));
        Assert.Equal(AppLanguage.System, AppLocalization.Decode("system"));
        Assert.Equal(AppLanguage.ZhHans, AppLocalization.Decode("zh-Hans"));
        Assert.Equal(AppLanguage.ZhHans, AppLocalization.Decode("zh_Hans"));
        Assert.Equal(AppLanguage.ZhHans, AppLocalization.Decode("zh-CN"));
        Assert.Equal(AppLanguage.ZhHans, AppLocalization.Decode("zh-SG"));
        Assert.Equal(AppLanguage.ZhHans, AppLocalization.Decode("zh-CHS"));
        Assert.Equal(AppLanguage.ZhHans, AppLocalization.Decode("zh"));
        Assert.Equal(AppLanguage.ZhHant, AppLocalization.Decode("zh-Hant"));
        Assert.Equal(AppLanguage.ZhHant, AppLocalization.Decode("zh_Hant"));
        Assert.Equal(AppLanguage.ZhHant, AppLocalization.Decode("zh-TW"));
        Assert.Equal(AppLanguage.ZhHant, AppLocalization.Decode("zh_TW"));
        Assert.Equal(AppLanguage.ZhHant, AppLocalization.Decode("zh-HK"));
        Assert.Equal(AppLanguage.ZhHant, AppLocalization.Decode("zh_HK"));
        Assert.Equal(AppLanguage.ZhHant, AppLocalization.Decode("zh-MO"));
        Assert.Equal(AppLanguage.ZhHant, AppLocalization.Decode("zh_MO"));
        Assert.Equal(AppLanguage.ZhHant, AppLocalization.Decode("zh-CHT"));
        Assert.Equal(AppLanguage.En, AppLocalization.Decode("en"));
        Assert.Equal(AppLanguage.System, AppLocalization.Decode("unknown"));
        Assert.Equal(AppLanguage.System, AppLocalization.Decode(null));
    }

    [Fact]
    public void SettingsCodecRoundTripsLanguageAndDefaultsLegacyToSystem()
    {
        var legacy = SettingsCodec.Decode(SettingsCodec.Parse("{}"u8.ToArray()));
        Assert.Equal(AppLanguage.System, legacy.Language);

        var en = SettingsCodec.Decode(SettingsCodec.Parse(SettingsCodec.Encode(new AppSettings { Language = AppLanguage.En }, new System.Text.Json.Nodes.JsonObject())));
        Assert.Equal(AppLanguage.En, en.Language);

        var zhHans = SettingsCodec.Decode(SettingsCodec.Parse(SettingsCodec.Encode(new AppSettings { Language = AppLanguage.ZhHans }, new System.Text.Json.Nodes.JsonObject())));
        Assert.Equal(AppLanguage.ZhHans, zhHans.Language);

        var zhHant = SettingsCodec.Decode(SettingsCodec.Parse(SettingsCodec.Encode(new AppSettings { Language = AppLanguage.ZhHant }, new System.Text.Json.Nodes.JsonObject())));
        Assert.Equal(AppLanguage.ZhHant, zhHant.Language);
    }

    [Fact]
    public void CoreStringsSwitchCleanlyBetweenChineseAndEnglish()
    {
        var now = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        var textRecord = new ClipboardRecord
        {
            Id = Guid.NewGuid(),
            Kind = ClipboardKind.Text,
            ContentHash = "h",
            Preview = "hello",
            Text = "hello",
            CreatedAt = now.AddMinutes(-5),
            LastUsedAt = now.AddMinutes(-5),
        };
        var binding = new QuickActionBinding { Action = QuickAction.Paste, Source = QuickActionSource.Favorites, Position = 2 };

        using (AppLocalization.WithResolvedLanguage(ResolvedAppLanguage.En))
        {
            Assert.Equal("Just now", TimeLabel.Format(now.AddSeconds(-10), now));
            Assert.Equal("5m ago", TimeLabel.Format(now.AddMinutes(-5), now));
            Assert.Equal("Text", RecordLabels.KindTitle(textRecord));
            Assert.Equal("Starred", TrayTabs.Title(TrayTab.Favorites));
            Assert.Equal("Red", AnnotationColors.Presets[0].Title);
            Assert.Equal("Recent Todos", TodoRecord.DisplayCategory(TodoRecord.DefaultCategory));
            Assert.Equal(TodoRecord.DefaultCategory, TodoRecord.NormalizeCategory("Recent Todos"));
            Assert.Equal(TodoRecord.DefaultCategory, TodoRecord.NormalizeCategory(""));
            Assert.Equal("Paste · Starred · #2", binding.Title);
            Assert.Equal("History", HotKeySlot.History.Title);
            Assert.Equal("OCR", HotKeySlot.Ocr.Title);
            Assert.Equal("Prev Region", HotKeySlot.PreviousRegion.Title);
            Assert.Equal("Next Region", HotKeySlot.NextRegion.Title);
            Assert.Equal("Star", HotKeySlot.Favorite.Title);
            Assert.Equal("PastePlus Feedback 0.11.0", FeedbackMail.Subject("0.11.0"));
            Assert.Contains("Expected Result:", FeedbackMail.Body("0.11.0", "Windows 11"));
            Assert.Equal("1.0 / 2.0 MB · Connection lost, reconnecting…", new DownloadProgress(1024 * 1024, 2 * 1024 * 1024, 0, Reconnecting: true).Describe());
            Assert.Equal("What's New", ReleaseNotesParser.ParseMarkdown("- Fix crash")[0].Title);
        }

        using (AppLocalization.WithResolvedLanguage(ResolvedAppLanguage.ZhHans))
        {
            Assert.Equal("刚刚", TimeLabel.Format(now.AddSeconds(-10), now));
            Assert.Equal("5 分钟前", TimeLabel.Format(now.AddMinutes(-5), now));
            Assert.Equal("文本", RecordLabels.KindTitle(textRecord));
            Assert.Equal("收藏", TrayTabs.Title(TrayTab.Favorites));
            Assert.Equal("红色", AnnotationColors.Presets[0].Title);
            Assert.Equal("最近待办", TodoRecord.DisplayCategory(TodoRecord.DefaultCategory));
            Assert.Equal("最近待办", TodoRecord.NormalizeCategory("最近待办"));
            Assert.Equal("最近待办", TodoRecord.NormalizeCategory("最近待辦"));
            Assert.Equal("粘贴 · 收藏 · 第 2 项", binding.Title);
            Assert.Equal("历史", HotKeySlot.History.Title);
            Assert.Equal("PastePlus 反馈 0.11.0", FeedbackMail.Subject("0.11.0"));
            Assert.Contains("期望结果：", FeedbackMail.Body("0.11.0", "Windows 11"));
            Assert.Equal("1.0 / 2.0 MB · 连接中断，正在重新连接…", new DownloadProgress(1024 * 1024, 2 * 1024 * 1024, 0, Reconnecting: true).Describe());
            Assert.Equal("更新内容", ReleaseNotesParser.ParseMarkdown("- 修复闪退")[0].Title);
            Assert.Equal("单张", CollageLayout.Titles[0]);
            Assert.Equal(["蓝", "橙", "绿", "紫", "粉", "青", "黄", "灰"], ClipboardGroupPalette.Names);
            Assert.Equal("简体", L("简体", "繁體", "English"));
        }

        using (AppLocalization.WithResolvedLanguage(ResolvedAppLanguage.ZhHant))
        {
            Assert.Equal("剛剛", TimeLabel.Format(now.AddSeconds(-10), now));
            Assert.Equal("5 分鐘前", TimeLabel.Format(now.AddMinutes(-5), now));
            Assert.Equal("文字", RecordLabels.KindTitle(textRecord));
            Assert.Equal("收藏", TrayTabs.Title(TrayTab.Favorites));
            Assert.Equal("紅色", AnnotationColors.Presets[0].Title);
            Assert.Equal("最近待辦", TodoRecord.DisplayCategory(TodoRecord.DefaultCategory));
            Assert.Equal(TodoRecord.DefaultCategory, TodoRecord.NormalizeCategory("最近待辦"));
            Assert.Equal("貼上 · 收藏 · 第 2 項", binding.Title);
            Assert.Equal("PastePlus 意見回饋 0.11.0", FeedbackMail.Subject("0.11.0"));
            Assert.Contains("期望結果：", FeedbackMail.Body("0.11.0", "Windows 11"));
            Assert.Equal("1.0 / 2.0 MB · 連線中斷，正在重新連線…", new DownloadProgress(1024 * 1024, 2 * 1024 * 1024, 0, Reconnecting: true).Describe());
            Assert.Equal("更新內容", ReleaseNotesParser.ParseMarkdown("- 修復閃退")[0].Title);
            Assert.Equal("單張", CollageLayout.Titles[0]);
            Assert.Equal("左右兩分", CollageLayout.Titles[1]);
            Assert.Equal(["藍", "橙", "綠", "紫", "粉", "青", "黃", "灰"], ClipboardGroupPalette.Names);
            Assert.Equal("繁體", L("简体", "繁體", "English"));
        }
    }

    [Theory]
    [InlineData("剪贴板", "剪貼簿")]
    [InlineData("粘贴到光标位置", "貼上到游標位置")]
    [InlineData("文件资源管理器", "檔案總管")]
    [InlineData("快捷键", "快速鍵")]
    [InlineData("默认保存路径", "預設儲存路徑")]
    [InlineData("后台运行与前台激活", "背景運行與前景啟用")]
    [InlineData("运行时", "執行階段")]
    [InlineData("头发与发现", "頭髮與發現")]
    [InlineData("皇后在后面", "皇后在後面")]
    [InlineData("只读文件夹与一只猫", "只讀資料夾與一隻貓")]
    [InlineData("日历与历史", "日曆與歷史")]
    public void TraditionalChineseConverterHandlesTerminologyAndDisambiguation(string input, string expected)
    {
        Assert.Equal(expected, TraditionalChineseConverter.Convert(input));
    }
}
