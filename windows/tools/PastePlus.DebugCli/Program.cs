using System.Text;
using System.Text.Json.Nodes;
using PastePlus.Core.DebugTools;

namespace PastePlus.DebugCli;

/// <summary>
/// <c>pasteplus-debug-cli</c>：通过 Windows 调试版 PastePlus 的本地命名管道控制通道（JSON-RPC 2.0）
/// 检查控件树、驱动通用 UI 交互、查询状态与自截图。
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);

        var dataDir = Environment.GetEnvironmentVariable("PASTEPLUS_DATA_DIR");
        var timeoutMs = 15000;
        var positional = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--data-dir" && i + 1 < args.Length)
            {
                dataDir = args[++i];
                continue;
            }
            if (arg.StartsWith("--data-dir=", StringComparison.Ordinal))
            {
                dataDir = arg["--data-dir=".Length..];
                continue;
            }
            if (arg == "--timeout" && i + 1 < args.Length && int.TryParse(args[++i], out var t))
            {
                timeoutMs = Math.Clamp(t, 500, 120000);
                continue;
            }
            positional.Add(arg);
        }

        if (positional.Count == 0 || positional[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return positional.Count == 0 ? 1 : 0;
        }

        var resolvedDir = string.IsNullOrWhiteSpace(dataDir)
            ? DebugControlClient.DefaultDataDirectory()
            : Path.GetFullPath(dataDir);

        string method;
        JsonObject? parameters;
        try
        {
            (method, parameters) = BuildRequest(positional);
            if (method == "ui.wait" && parameters is not null
                && UiTreeOptions.ReadInt(parameters, "timeoutMs") is { } waitMs)
            {
                timeoutMs = Math.Max(timeoutMs, waitMs + 5000);
            }
        }
        catch (ArgumentException error)
        {
            Console.Error.WriteLine($"Error: {error.Message}");
            return 1;
        }

        try
        {
            var response = await DebugControlClient.SendAsync(
                resolvedDir,
                method,
                parameters,
                TimeSpan.FromMilliseconds(timeoutMs));
            Console.WriteLine(ControlPlaneProtocol.FormatResponse(response));
            return response.Error is null ? 0 : 3;
        }
        catch (FileNotFoundException error)
        {
            Console.Error.WriteLine($"Error: {error.Message}");
            return 2;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Error: {error.Message}");
            return 4;
        }
    }

    private static (string Method, JsonObject? Params) BuildRequest(IReadOnlyList<string> args)
    {
        var cmd = args[0].ToLowerInvariant();
        var rest = args.Skip(1).ToArray();

        switch (cmd)
        {
            case "status":
                return ("state.dump", null);

            case "quit":
                return ("app.quit", null);

            case "windows":
                return ("ui.windows", null);

            case "rpc":
            {
                if (rest.Length < 1) throw new ArgumentException("Usage: rpc <method> [jsonParams]");
                JsonObject? obj = null;
                if (rest.Length >= 2)
                {
                    var node = JsonNode.Parse(rest[1]) as JsonObject
                        ?? throw new ArgumentException("jsonParams must be a JSON object.");
                    obj = node;
                }
                return (rest[0], obj);
            }

            case "tree":
            {
                var p = new JsonObject();
                for (var i = 0; i < rest.Length; i++)
                {
                    switch (rest[i])
                    {
                        case "--window" when i + 1 < rest.Length: p["window"] = rest[++i]; break;
                        case "--depth" or "--max-depth" when i + 1 < rest.Length && int.TryParse(rest[++i], out var d): p["maxDepth"] = d; break;
                        case "--max-nodes" when i + 1 < rest.Length && int.TryParse(rest[++i], out var m): p["maxNodes"] = m; break;
                        case "--interactive": p["interactiveOnly"] = true; break;
                        case "--all": p["includeInvisible"] = true; break;
                        case "--compact": p["compact"] = true; break;
                        case "--no-popups": p["includePopups"] = false; break;
                    }
                }
                return ("ui.tree", p);
            }

            case "query":
                return ("ui.query", ParseSelectorArgs(rest, out _));

            case "inspect":
                return ("ui.inspect", ParseSelectorArgs(rest, out _));

            case "click":
            {
                var p = ParseSelectorArgs(rest, out var extras);
                for (var i = 0; i < extras.Count; i++)
                {
                    switch (extras[i])
                    {
                        case "--right": p["button"] = "right"; break;
                        case "--middle": p["button"] = "middle"; break;
                        case "--double": p["doubleClick"] = true; break;
                        case "--mode" when i + 1 < extras.Count: p["mode"] = extras[++i]; break;
                        case "--no-activate": p["activateWindow"] = false; break;
                    }
                }
                return ("ui.click", p);
            }

            case "hover":
                return ("ui.hover", ParseSelectorArgs(rest, out _));

            case "focus":
                return ("ui.focus", ParseSelectorArgs(rest, out _));

            case "set-text":
            {
                var selector = ParseSelectorArgs(rest, out var extras);
                string? text = null;
                var p = new JsonObject { ["selector"] = selector };
                for (var i = 0; i < extras.Count; i++)
                {
                    switch (extras[i])
                    {
                        case "--text-value" when i + 1 < extras.Count: text = extras[++i]; break;
                        case "--append": p["clear"] = false; break;
                        case "--submit": p["submit"] = true; break;
                        case "--mode" when i + 1 < extras.Count: p["mode"] = extras[++i]; break;
                        default:
                            if (!extras[i].StartsWith("--", StringComparison.Ordinal) && text is null) text = extras[i];
                            break;
                    }
                }
                if (text is null) throw new ArgumentException("Usage: set-text <ref|selector options> <text> [--append] [--submit]");
                p["text"] = text;
                return ("ui.setText", p);
            }

            case "set-value":
            {
                var p = ParseSelectorArgs(rest, out var extras);
                double? value = null;
                foreach (var extra in extras)
                {
                    if (double.TryParse(extra, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                    {
                        value = parsed;
                        break;
                    }
                }
                if (!value.HasValue) throw new ArgumentException("Usage: set-value <ref|selector options> <number>");
                p["value"] = value.Value;
                return ("ui.setValue", p);
            }

            case "toggle":
            {
                var p = ParseSelectorArgs(rest, out var extras);
                foreach (var extra in extras)
                {
                    if (extra == "--on") p["value"] = true;
                    else if (extra == "--off") p["value"] = false;
                }
                return ("ui.toggle", p);
            }

            case "select":
            {
                var p = ParseSelectorArgs(rest, out var extras);
                for (var i = 0; i < extras.Count; i++)
                {
                    switch (extras[i])
                    {
                        case "--item-index" when i + 1 < extras.Count && int.TryParse(extras[++i], out var itemIdx): p["itemIndex"] = itemIdx; break;
                        case "--item-text" when i + 1 < extras.Count: p["itemText"] = extras[++i]; break;
                    }
                }
                return ("ui.select", p);
            }

            case "drag":
            {
                var p = new JsonObject();
                for (var i = 0; i < rest.Length; i++)
                {
                    switch (rest[i])
                    {
                        case "--from" when i + 1 < rest.Length: p["from"] = new JsonObject { ["ref"] = rest[++i] }; break;
                        case "--to" when i + 1 < rest.Length: p["to"] = new JsonObject { ["ref"] = rest[++i] }; break;
                        case "--from-x" when i + 1 < rest.Length && int.TryParse(rest[++i], out var fx): p["fromX"] = fx; break;
                        case "--from-y" when i + 1 < rest.Length && int.TryParse(rest[++i], out var fy): p["fromY"] = fy; break;
                        case "--to-x" when i + 1 < rest.Length && int.TryParse(rest[++i], out var tx): p["toX"] = tx; break;
                        case "--to-y" when i + 1 < rest.Length && int.TryParse(rest[++i], out var ty): p["toY"] = ty; break;
                        case "--steps" when i + 1 < rest.Length && int.TryParse(rest[++i], out var steps): p["steps"] = steps; break;
                        case "--duration-ms" when i + 1 < rest.Length && int.TryParse(rest[++i], out var dur): p["durationMs"] = dur; break;
                    }
                }
                return ("ui.drag", p);
            }

            case "scroll":
            {
                var p = ParseSelectorArgs(rest, out var extras);
                for (var i = 0; i < extras.Count; i++)
                {
                    switch (extras[i])
                    {
                        case "--dy" when i + 1 < extras.Count && double.TryParse(extras[++i], System.Globalization.CultureInfo.InvariantCulture, out var dy): p["deltaY"] = dy; break;
                        case "--dx" when i + 1 < extras.Count && double.TryParse(extras[++i], System.Globalization.CultureInfo.InvariantCulture, out var dx): p["deltaX"] = dx; break;
                        case "--top": p["toTop"] = true; break;
                        case "--bottom": p["toBottom"] = true; break;
                        case "--into-view": p["intoView"] = true; break;
                        case "--wheel": p["mode"] = "wheel"; break;
                    }
                }
                return ("ui.scroll", p);
            }

            case "key":
            {
                if (rest.Length < 1) throw new ArgumentException("Usage: key <chord> [--window <key>]");
                var p = new JsonObject { ["key"] = rest[0] };
                for (var i = 1; i < rest.Length; i++)
                {
                    if (rest[i] == "--window" && i + 1 < rest.Length) p["window"] = rest[++i];
                }
                return ("ui.key", p);
            }

            case "wait":
            {
                var p = ParseSelectorArgs(rest, out var extras);
                for (var i = 0; i < extras.Count; i++)
                {
                    switch (extras[i])
                    {
                        case "--gone": p["gone"] = true; break;
                        case "--timeout-ms" when i + 1 < extras.Count && int.TryParse(extras[++i], out var ms): p["timeoutMs"] = ms; break;
                    }
                }
                return ("ui.wait", p);
            }

            case "show":
            {
                if (rest.Length < 1) throw new ArgumentException("Usage: show <history|tray|settings|collage|todo|qr> [--section <name>] [--tab <tab>]");
                var p = new JsonObject { ["panel"] = rest[0] };
                for (var i = 1; i < rest.Length; i++)
                {
                    switch (rest[i])
                    {
                        case "--section" when i + 1 < rest.Length: p["section"] = rest[++i]; break;
                        case "--tab" when i + 1 < rest.Length: p["tab"] = rest[++i]; break;
                    }
                }
                return ("panel.show", p);
            }

            case "hide":
            {
                var panel = rest.Length >= 1 ? rest[0] : "all";
                return ("panel.hide", new JsonObject { ["panel"] = panel });
            }

            case "capture":
            {
                if (rest.Length < 1) throw new ArgumentException("Usage: capture <out.png> [--window <key>]");
                var p = new JsonObject { ["out"] = rest[0] };
                for (var i = 1; i < rest.Length; i++)
                {
                    if (rest[i] == "--window" && i + 1 < rest.Length) p["window"] = rest[++i];
                }
                return ("capture.self", p);
            }

            default:
                throw new ArgumentException($"Unknown command '{cmd}'. Run with --help for usage.");
        }
    }

    private static JsonObject ParseSelectorArgs(string[] args, out List<string> extras)
    {
        var p = new JsonObject();
        extras = [];
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--ref" when i + 1 < args.Length: p["ref"] = args[++i]; break;
                case "--window" when i + 1 < args.Length: p["window"] = args[++i]; break;
                case "--id" or "--automation-id" when i + 1 < args.Length: p["automationId"] = args[++i]; break;
                case "--name" when i + 1 < args.Length: p["name"] = args[++i]; break;
                case "--name-contains" when i + 1 < args.Length: p["nameContains"] = args[++i]; break;
                case "--text" when i + 1 < args.Length: p["text"] = args[++i]; break;
                case "--text-contains" when i + 1 < args.Length: p["textContains"] = args[++i]; break;
                case "--type" when i + 1 < args.Length: p["type"] = args[++i]; break;
                case "--role" when i + 1 < args.Length: p["role"] = args[++i]; break;
                case "--index" when i + 1 < args.Length && int.TryParse(args[++i], out var idx): p["index"] = idx; break;
                case "--limit" when i + 1 < args.Length && int.TryParse(args[++i], out var lim): p["limit"] = lim; break;
                case "--interactive": p["interactive"] = true; break;
                case "--all": p["visibleOnly"] = false; break;
                default:
                    if (!arg.StartsWith("--", StringComparison.Ordinal) && p.Count == 0 && IsRefHandle(arg))
                    {
                        p["ref"] = arg;
                    }
                    else
                    {
                        extras.Add(arg);
                    }
                    break;
            }
        }
        return p;
    }

    private static bool IsRefHandle(string token)
    {
        var hash = token.IndexOf('#');
        if (hash <= 0 || hash >= token.Length - 1) return false;
        var numPart = token[(hash + 1)..];
        if (!numPart.All(char.IsAsciiDigit)) return false;
        var prefix = token[..hash];
        var colon = prefix.IndexOf(':');
        if (colon >= 0)
        {
            if (colon < 2 || prefix[0] != 'g' || !prefix[1..colon].All(char.IsAsciiDigit)) return false;
            prefix = prefix[(colon + 1)..];
        }
        return prefix.Length > 0 && prefix.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            """
            Usage: pasteplus-debug-cli [--data-dir <dir>] [--timeout <ms>] <command> [options]

            Commands:
              status                                   Dump app state, settings, counts, and windows
              windows                                  List all live PastePlus windows (HWND, bounds, popups)
              tree [--window <key>] [--depth N] [--interactive] [--compact] [--all]
                                                       Dump WinUI control tree + open popups with ref handles
              query [selector options]                 Find matching controls (returns refs, bounds, actions)
              inspect <ref | selector options>         Inspect one control in detail
              click <ref | selector options> [--right] [--double] [--mode auto|invoke|input]
              hover <ref | selector options>           Move cursor over a control
              focus <ref | selector options>           Focus a control
              set-text <ref | selector> <text> [--append] [--submit] [--mode auto|input]
              set-value <ref | selector> <number>      Set Slider or NumberBox value
              toggle <ref | selector> [--on | --off]   Toggle Switch / CheckBox / ToggleButton
              scroll <ref | selector> [--dy N] [--dx N] [--top | --bottom | --into-view | --wheel]
              key <chord> [--window <key>]             Send keyboard chord (e.g. Ctrl+F, Enter, Escape)
              wait <selector options> [--gone] [--timeout-ms N]
              show <history|tray|settings|collage|todo|qr> [--section <name>] [--tab <tab>]
              hide [panel|all]
              capture <out.png> [--window <key>]       Capture a PastePlus window to PNG
              rpc <method> [jsonParams]                Raw JSON-RPC 2.0 call
              quit                                     Gracefully exit debug PastePlus

            Selector options:
              --ref <window#id>  --window <key>  --id <automationId>
              --name <exact>     --name-contains <subtext>
              --text <exact>     --text-contains <subtext>
              --type <ClrType>   --role <role>  --index <N>  --interactive  --all
            """);
    }
}
