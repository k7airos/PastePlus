#if PASTEPLUS_DEBUG_TOOLS
using System.Buffers.Binary;
using System.IO.Compression;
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
                ("# PastePlus Release Notes\n\nImmersive record previews support **Markdown**, long text, and zoomable images.\n\n- Press `Space` or `Ctrl+Y` to toggle preview\n- Press `↑` or `Ctrl+↑` to send to a synced device\n- [x] Keyboard focus stays on the history panel\n\n| Feature | Shortcut |\n| --- | --- |\n| Preview | Space / Ctrl+Y |\n| Send to Device | ↑ / Ctrl+↑ |\n\n```csharp\nvar stage = new RecordPreviewStage(panel, placement, screen);\n```", true, "Code"),
                ("PastePlus Windows Debug Control Plane ready — supports full UI tree inspection and universal interaction.\n\nThis is a longer plain text snippet designed to verify scrolling, search match highlighting, and adaptive preview sizing across themes.", true, "WindowsTerminal"),
                ("https://pasteplus.akang.store/en", true, "msedge"),
                ("dotnet test windows/tests/PastePlus.Tests && dotnet build windows/PastePlus.Windows.sln", false, "Code"),
                ("Release checklist: verify Native AOT packaging, theme switching, and cross-device sync.", false, "Notepad"),
            }
            : new (string Text, bool Favorite, string App)[]
            {
                ("# PastePlus 沉浸式预览说明\n\n支持 **Markdown** 自动排版、长文本搜索高亮与大图自适应缩放。\n\n- 按 `Space` 或 `Ctrl+Y` 快速开关预览\n- 按 `↑` 或 `Ctrl+↑` 用键盘发送到同步设备\n- [x] 预览窗不抢焦点，方向键直接连着看\n\n| 功能 | 快捷键 |\n| --- | --- |\n| 记录预览 | Space / Ctrl+Y |\n| 发送到设备 | ↑ / Ctrl+↑ |\n\n```csharp\nvar stage = new RecordPreviewStage(panel, placement, screen);\n```", true, "Code"),
                ("PastePlus Windows 调试控制通道已就绪，支持完整控件树检查与通用交互。\n\n这是一段用于验证长文预览、搜索词高亮定位以及不同主题下窗口表面适配的测试文本。", true, "WindowsTerminal"),
                ("https://pasteplus.akang.store", true, "msedge"),
                ("dotnet test windows/tests/PastePlus.Tests && dotnet build windows/PastePlus.Windows.sln", false, "Code"),
                ("发版前检查：核对 Native AOT 打包、双层主题切换、钉图穿透与跨设备同步。", false, "Notepad"),
            };

        var insertedIds = new List<Guid>();
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < samples.Length; i++)
        {
            var (text, favorite, app) = samples[i];
            var timestamp = now.AddMinutes(-(samples.Length - i + 1) * 3);
            var record = ClipboardRecordFactory.Create(
                new ClipboardPayload.Text(text),
                ClipboardHistoryLimits.Default,
                timestamp,
                new SourceApp(app, null, null));
            var stored = favorite ? record with { FavoritedAt = timestamp } : record;
            var canonical = store.Upsert(stored, ClipboardHistoryLimits.Default);
            if (favorite && canonical is not null) insertedIds.Add(canonical.Id);
        }

        // 添加一张演示用渐变图片，便于预览大图与图片页核对。
        var samplePng = BuildGradientPng(640, 400);
        var imageRecord = ClipboardRecordFactory.Create(
            new ClipboardPayload.Image(samplePng),
            ClipboardHistoryLimits.Default,
            now.AddMinutes(-1),
            new SourceApp("PastePlus", null, null));
        var storedImage = store.Upsert(imageRecord with { FavoritedAt = now.AddMinutes(-1) }, ClipboardHistoryLimits.Default, imageBytes: samplePng);
        if (storedImage is not null) insertedIds.Add(storedImage.Id);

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

    private static byte[] BuildGradientPng(int width, int height)
    {
        var raw = new byte[height * (1 + width * 4)];
        for (var y = 0; y < height; y++)
        {
            var row = y * (1 + width * 4);
            raw[row] = 0;
            for (var x = 0; x < width; x++)
            {
                var p = row + 1 + x * 4;
                var fx = (double)x / Math.Max(1, width - 1);
                var fy = (double)y / Math.Max(1, height - 1);
                var grid = ((x / 40) + (y / 40)) % 2 == 0 ? 16 : 0;
                raw[p] = (byte)Math.Clamp((int)(40 + fx * 155 + grid), 0, 255);
                raw[p + 1] = (byte)Math.Clamp((int)(55 + fy * 135 + grid), 0, 255);
                raw[p + 2] = (byte)Math.Clamp((int)(145 + (1 - fx) * 95 + grid), 0, 255);
                raw[p + 3] = 255;
            }
        }
        using var ms = new MemoryStream();
        ms.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8; ihdr[9] = 6;
        WriteChunk(ms, "IHDR"u8, ihdr);
        using (var compressed = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true)) zlib.Write(raw);
            WriteChunk(ms, "IDAT"u8, compressed.ToArray());
        }
        WriteChunk(ms, "IEND"u8, []);
        return ms.ToArray();
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        output.Write(len);
        output.Write(type);
        output.Write(data);
        var crc = Crc32(type, data);
        BinaryPrimitives.WriteUInt32BigEndian(len, crc);
        output.Write(len);
    }

    private static uint Crc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in type) crc = Step(crc, b);
        foreach (var b in data) crc = Step(crc, b);
        return ~crc;

        static uint Step(uint c, byte b)
        {
            c ^= b;
            for (var i = 0; i < 8; i++) c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320u : c >> 1;
            return c;
        }
    }
}
#endif
