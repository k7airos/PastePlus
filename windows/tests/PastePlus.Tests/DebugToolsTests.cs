#if PASTEPLUS_DEBUG_TOOLS
using System.IO.Pipes;
using System.Text.Json.Nodes;
using PastePlus.Core.DebugTools;

namespace PastePlus.Tests;

public sealed class DebugToolsTests
{
    [Fact]
    public void LaunchOptions_CliOverridesEnvironmentAndDerivesStableInstanceId()
    {
        var env = new Dictionary<string, string?>
        {
            ["PASTEPLUS_DATA_DIR"] = @"C:\EnvDebugDir",
            ["PASTEPLUS_CONTROL_PLANE"] = "1",
            ["PASTEPLUS_NO_HOTKEYS"] = "true",
            ["PASTEPLUS_DEMO_SEED"] = "showcase",
        };

        var options = DebugLaunchOptions.Parse(
            ["--data-dir", @"C:\Temp\MyDebug\", "--no-updates", "--no-clipboard-monitor", "--demo-seed=showcase-en"],
            key => env.GetValueOrDefault(key));

        Assert.Equal(@"C:\Temp\MyDebug\", options.DataDirectoryOverride);
        Assert.True(options.EnableControlPlane);
        Assert.True(options.DisableHotKeys);
        Assert.True(options.DisableUpdates);
        Assert.True(options.DisableClipboardMonitor);
        Assert.Equal("showcase-en", options.DemoSeedProfile);
        Assert.True(options.RequiresIsolatedDataDirectory);
        Assert.StartsWith("dir-", options.InstanceId);

        // 大小写和末尾斜杠不同但表示同一路径时，生成的 InstanceId 保持一致。
        var sameDir = DebugLaunchOptions.Parse(["--data-dir", @"c:/temp/mydebug"]);
        Assert.Equal(options.InstanceId, sameDir.InstanceId);
        Assert.Equal("en", DebugLaunchOptions.ResolveDemoSeedLanguage(options.DemoSeedProfile));
    }

    [Fact]
    public void DataDirectoryPolicy_RefusesProductionOverlapAndForeignDirectories()
    {
        var prod = new[] { @"C:\Users\Alice\AppData\Local\PastePlusData" };

        Assert.Equal(
            DebugDataDirectoryPolicy.Verdict.RefuseOverlapsProduction,
            DebugDataDirectoryPolicy.Evaluate(@"c:\users\alice\appdata\local\pasteplusdata", prod, true, true, []));
        Assert.Equal(
            DebugDataDirectoryPolicy.Verdict.RefuseOverlapsProduction,
            DebugDataDirectoryPolicy.Evaluate(@"C:\Users\Alice\AppData\Local\PastePlusData\sub", prod, false, false, []));
        Assert.Equal(
            DebugDataDirectoryPolicy.Verdict.RefuseOverlapsProduction,
            DebugDataDirectoryPolicy.Evaluate(@"C:\Users\Alice\AppData\Local", prod, true, true, []));

        // 同级前缀相似但不重叠的目录应放行。
        Assert.Equal(
            DebugDataDirectoryPolicy.Verdict.Claim,
            DebugDataDirectoryPolicy.Evaluate(@"C:\Users\Alice\AppData\Local\PastePlusData Debug", prod, false, false, []));

        // 空目录或仅含桌面缓存文件可认领；已有其他文件且缺少标记文件时拒绝。
        Assert.Equal(
            DebugDataDirectoryPolicy.Verdict.Claim,
            DebugDataDirectoryPolicy.Evaluate(@"C:\Temp\empty-debug", prod, true, true, ["desktop.ini", "Thumbs.db"]));
        Assert.Equal(
            DebugDataDirectoryPolicy.Verdict.RefuseForeignContents,
            DebugDataDirectoryPolicy.Evaluate(@"C:\Temp\foreign", prod, true, true, ["notes.txt"]));
        Assert.Equal(
            DebugDataDirectoryPolicy.Verdict.Use,
            DebugDataDirectoryPolicy.Evaluate(@"C:\Temp\claimed", prod, true, true, [DebugDataDirectoryPolicy.MarkerFileName, "database.sqlite3"]));

        var removable = DebugDataDirectoryPolicy.RemovableEntryNames(
            ["run", "Logs", DebugDataDirectoryPolicy.MarkerFileName, "database.sqlite3", "Images"]);
        Assert.Equal(["database.sqlite3", "Images"], removable);

        // UNC / 设备路径前缀与相对分段规范化。
        Assert.True(DebugDataDirectoryPolicy.Overlaps(@"\\?\UNC\server\share\PastePlusData", @"\\server\share\PastePlusData\sub"));
        Assert.True(DebugDataDirectoryPolicy.Overlaps(@"\\.\C:\Users\Alice\AppData\Local\PastePlusData", @"C:\Users\Alice\AppData\Local\Other\..\PastePlusData"));
    }

    [Fact]
    public void SecretRedactor_SearchResultPreviewBlocksKeySideChannel()
    {
        const string secret = "deploy key sk-proj-ABCDEFGHIJKLMNOPQRSTUV for staging";
        Assert.Null(DebugSecretRedactor.SearchResultPreview(secret, "sk-proj-ABC", "Notes"));
        Assert.Null(DebugSecretRedactor.SearchResultPreview("sk-proj-ABCDEFGHIJKLMNOPQRSTUV", "redacted", null));

        var visible = DebugSecretRedactor.SearchResultPreview(secret, "staging", "Notes");
        Assert.NotNull(visible);
        Assert.Equal("deploy key [REDACTED:API_KEY] for staging", visible!.Value.Text);
        Assert.True(visible.Value.DidRedact);

        Assert.NotNull(DebugSecretRedactor.SearchResultPreview(secret, "notes", "Notes"));
        Assert.NotNull(DebugSecretRedactor.SearchResultPreview(secret, "", null));
    }

    [Fact]
    public void UiSelector_IgnoreTopLevelTextPreventsSetTextCollision()
    {
        var flat = new JsonObject
        {
            ["name"] = "搜索设置",
            ["text"] = "毛玻璃",
        };
        var parsed = UiSelector.Parse(flat, ignoreTopLevelText: true);
        Assert.Equal("搜索设置", parsed.Name);
        Assert.Null(parsed.Text);

        var nested = new JsonObject
        {
            ["selector"] = new JsonObject { ["text"] = "旧文案" },
            ["text"] = "新文案",
        };
        var parsedNested = UiSelector.Parse(nested, ignoreTopLevelText: true);
        Assert.Equal("旧文案", parsedNested.Text);
    }

    [Fact]
    public void ControlPlaneProtocol_RoundTripsRequestsResponsesAndRedactsSecrets()
    {
        var raw = ControlPlaneProtocol.FormatRequest(
            "ui.click",
            new JsonObject { ["ref"] = "settings#12", ["mode"] = "auto" },
            token: "secret-token",
            id: JsonValue.Create(42));

        var (req, err) = ControlPlaneProtocol.ParseRequest(raw);
        Assert.Null(err);
        Assert.NotNull(req);
        Assert.Equal("ui.click", req!.Method);
        Assert.Equal("secret-token", req.Token);
        Assert.Equal("settings#12", req.Params["ref"]!.GetValue<string>());
        Assert.Equal(42, req.Id!.GetValue<int>());

        var responseLine = ControlPlaneProtocol.FormatResponse(
            ControlRpcResponse.Success(req.Id, new JsonObject { ["ok"] = true }));
        var decoded = ControlPlaneProtocol.ParseResponse(responseLine);
        Assert.Null(decoded.Error);
        Assert.True(decoded.Result!["ok"]!.GetValue<bool>());

        var errorLine = ControlPlaneProtocol.FormatResponse(
            ControlRpcResponse.Failure(req.Id, ControlRpcErrorCodes.Unauthorized, "Bad token"));
        var decodedErr = ControlPlaneProtocol.ParseResponse(errorLine);
        Assert.NotNull(decodedErr.Error);
        Assert.Equal(ControlRpcErrorCodes.Unauthorized, decodedErr.Error!.Code);

        var (redacted, didRedact) = DebugSecretRedactor.Redact("Authorization: Bearer abcdef1234567890 and key sk-proj-1234567890abcdef1234");
        Assert.True(didRedact);
        Assert.DoesNotContain("abcdef1234567890", redacted);
        Assert.DoesNotContain("sk-proj-1234567890abcdef1234", redacted);
        Assert.Contains("[REDACTED:TOKEN]", redacted);
        Assert.Contains("[REDACTED:API_KEY]", redacted);
    }

    [Fact]
    public void UiSelector_MatchesByAttributesPrefersInteractiveAndPrunesTree()
    {
        var labelNode = new UiNodeSnapshot
        {
            Ref = "settings#3",
            Window = "settings",
            Type = "TextBlock",
            Role = "text",
            Text = "外观",
            Visible = true,
            Interactive = false,
            Bounds = new UiBounds(12, 48, 60, 20),
            ScreenBounds = new UiScreenBounds(112, 148, 60, 20),
        };
        var navButton = new UiNodeSnapshot
        {
            Ref = "settings#2",
            Window = "settings",
            Type = "Button",
            Role = "button",
            AutomationId = "settings.nav.appearance",
            Name = "外观",
            Text = "外观",
            Visible = true,
            Interactive = true,
            Actions = ["click", "focus"],
            Bounds = new UiBounds(8, 40, 140, 36),
            ScreenBounds = new UiScreenBounds(108, 140, 140, 36),
            Children = [labelNode],
        };
        var searchBox = new UiNodeSnapshot
        {
            Ref = "settings#4",
            Window = "settings",
            Type = "TextBox",
            Role = "textInput",
            Name = "搜索设置",
            Value = "毛玻璃",
            Visible = true,
            Interactive = true,
            Actions = ["setText", "focus"],
        };
        var hiddenNode = new UiNodeSnapshot
        {
            Ref = "settings#5",
            Window = "settings",
            Type = "Button",
            Name = "隐藏按钮",
            Visible = false,
            Interactive = true,
        };
        var layoutWrapper = new UiNodeSnapshot
        {
            Ref = "settings#1",
            Window = "settings",
            Type = "Grid",
            Visible = true,
            Interactive = false,
            Children = [navButton, searchBox, hiddenNode],
        };

        // 按文本查找时，应优先命中外层可交互按钮而非内层纯 TextBlock。
        var resolved = new UiSelector { Text = "外观" }.Resolve([layoutWrapper]);
        Assert.NotNull(resolved);
        Assert.Equal("settings#2", resolved!.Ref);

        // 按 automationId 精确命中。
        var byId = new UiSelector { AutomationId = "settings.nav.appearance" }.Resolve([layoutWrapper]);
        Assert.Equal("settings#2", byId?.Ref);

        // 默认跳过不可见节点，显式 VisibleOnly=false 可查到。
        Assert.Null(new UiSelector { Name = "隐藏按钮" }.Resolve([layoutWrapper]));
        Assert.Equal("settings#5", new UiSelector { Name = "隐藏按钮", VisibleOnly = false }.Resolve([layoutWrapper])?.Ref);

        // 仅交互裁剪应折叠无语义的 Grid 与 TextBlock，保留交互控件。
        var interactiveOnly = UiNodeSnapshot.PruneTree([layoutWrapper], interactiveOnly: true, compact: false);
        Assert.Equal(3, interactiveOnly.Count);
        Assert.Equal("settings#2", interactiveOnly[0].Ref);
        Assert.Empty(interactiveOnly[0].Children);

        // 紧凑序列化输出无反射、包含 screenBounds 与 actions。
        var json = navButton.ToJson(includeChildren: false, compact: true);
        Assert.Equal("settings#2", json["ref"]!.GetValue<string>());
        Assert.Equal(108, json["screenBounds"]!["x"]!.GetValue<int>());
        Assert.True(json["interactive"]!.GetValue<bool>());
    }

    [Fact]
    public void UiKeySpec_ParsesChordsAndRejectsInvalidTokens()
    {
        Assert.True(UiKeySpec.TryParse("Ctrl+Shift+V", out var chord, out _));
        Assert.NotNull(chord);
        Assert.Equal([UiKeySpec.VkControl, UiKeySpec.VkShift], chord!.Modifiers);
        Assert.Equal((ushort)'V', chord.VirtualKey);

        Assert.True(UiKeySpec.TryParse("Alt+F4", out var altF4, out _));
        Assert.Equal([UiKeySpec.VkMenu], altF4!.Modifiers);
        Assert.Equal((ushort)0x73, altF4.VirtualKey);

        Assert.True(UiKeySpec.TryParse("Escape", out var esc, out _));
        Assert.Empty(esc!.Modifiers);
        Assert.Equal(UiKeySpec.VkEscape, esc.VirtualKey);

        Assert.False(UiKeySpec.TryParse("Ctrl+NotARealKey", out _, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public async Task ControlPlaneProtocol_WorksEndToEndOverInProcessPipe()
    {
        var pipeName = $"pp_{Guid.NewGuid().ToString("N")[..12]}";
        const string token = "test-session-token-1234";

        using var server = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        var serverTask = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync();
            var line = await ControlPlaneProtocol.ReadLineAsync(server, CancellationToken.None);
            var (req, err) = ControlPlaneProtocol.ParseRequest(line);
            Assert.Null(err);
            Assert.Equal(token, req!.Token);
            Assert.Equal("ui.windows", req.Method);
            var reply = ControlPlaneProtocol.FormatResponse(
                ControlRpcResponse.Success(req.Id, new JsonObject { ["count"] = 2 }));
            await ControlPlaneProtocol.WriteLineAsync(server, reply, CancellationToken.None);
        });

        var response = await DebugControlClient.SendToPipeAsync(pipeName, token, "ui.windows");
        await serverTask;

        Assert.Null(response.Error);
        Assert.Equal(2, response.Result!["count"]!.GetValue<int>());
    }
}
#endif
