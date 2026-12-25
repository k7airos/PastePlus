#if PASTEPLUS_DEBUG_TOOLS
using PastePlus.Core.DebugTools;
using PastePlus.Core.Models;
using PastePlus.Core.Records;
using PastePlus.Core.Services;
using PastePlus.Core.Settings;
using PastePlus.Core.Storage;

namespace PastePlus.App.DebugTools;

/// <summary>为隔离调试目录生成结构化演示数据（历史记录、收藏夹、待办），便于自动化测试。</summary>
internal static class DebugDemoSeedBuilder
{
    public static void Seed(string profile, HistoryStore store, HistoryService history)
    {
        var lang = DebugLaunchOptions.ResolveDemoSeedLanguage(profile);
        var isEn = lang == "en";

        var samples = isEn
            ? new (string Text, bool Favorite, string App)[]
            {
                ("PastePlus Windows Debug Control Plane ready — supports full UI tree inspection and universal interaction.", true, "WindowsTerminal"),
                ("https://pasteplus.akang.store/en", true, "msedge"),
                ("dotnet test windows/tests/PastePlus.Tests && dotnet build windows/PastePlus.Windows.sln", false, "Code"),
                ("Release checklist: verify Native AOT packaging, theme switching, and cross-device sync.", false, "Notepad"),
            }
            : new (string Text, bool Favorite, string App)[]
            {
                ("PastePlus Windows 调试控制通道已就绪，支持完整控件树检查与通用交互。", true, "WindowsTerminal"),
                ("https://pasteplus.akang.store", true, "msedge"),
                ("dotnet test windows/tests/PastePlus.Tests && dotnet build windows/PastePlus.Windows.sln", false, "Code"),
                ("发版前检查：核对 Native AOT 打包、双层主题切换、钉图穿透与跨设备同步。", false, "Notepad"),
            };

        var insertedIds = new List<Guid>();
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < samples.Length; i++)
        {
            var (text, favorite, app) = samples[i];
            var timestamp = now.AddMinutes(-(samples.Length - i) * 3);
            var record = ClipboardRecordFactory.Create(
                new ClipboardPayload.Text(text),
                ClipboardHistoryLimits.Default,
                timestamp,
                new SourceApp(app, null, null));
            var stored = favorite ? record with { FavoritedAt = timestamp } : record;
            var canonical = store.Upsert(stored, ClipboardHistoryLimits.Default);
            if (favorite && canonical is not null) insertedIds.Add(canonical.Id);
        }

        if (insertedIds.Count > 0)
        {
            var groupName = isEn ? "Release Assets" : "发版素材";
            history.CreateGroup(groupName, colorIndex: 0, insertedIds, startCollecting: false);
        }

        store.SaveTodo(new TodoRecord
        {
            Title = isEn ? "Verify Windows debug control plane UI tree" : "验证 Windows 调试通道控件树检查",
            Detail = isEn ? "Inspect Settings, History, and Tray windows via pasteplus-debug-cli." : "用 pasteplus-debug-cli 检查设置、历史和托盘窗口。",
            Priority = "high",
            Category = TodoRecord.DefaultCategory,
            Created = now.AddMinutes(-10),
        });
        store.SaveTodo(new TodoRecord
        {
            Title = isEn ? "Run Native AOT Release build gate" : "校验 Release 包零调试符号门禁",
            Detail = "",
            Priority = "normal",
            Category = TodoRecord.DefaultCategory,
            Created = now.AddMinutes(-5),
        });
    }
}
#endif
