#if PASTEPLUS_DEBUG_TOOLS
import Darwin
import Foundation
import PastePlusCore

/// `pasteplus-cli`：通过调试版 PastePlus 的本地控制通道（0600 Unix Domain Socket，按行 JSON-RPC 2.0）
/// 驱动自调试和自截图。默认连接 PastePlus Debug.app 的数据目录，也可用 `--data-dir` 指定。
@main
struct PastePlusCLI {
    static func main() {
        let args = Array(CommandLine.arguments.dropFirst())
        var dataDir: String? = ProcessInfo.processInfo.environment["PASTEPLUS_DATA_DIR"]
        var timeoutSec = 15
        var positional: [String] = []
        var i = 0
        while i < args.count {
            let arg = args[i]
            if arg == "--data-dir", i + 1 < args.count {
                dataDir = args[i + 1]
                i += 2
                continue
            }
            if arg.hasPrefix("--data-dir=") {
                dataDir = String(arg.dropFirst("--data-dir=".count))
                i += 1
                continue
            }
            if arg == "--timeout", i + 1 < args.count, let ms = Int(args[i + 1]) {
                timeoutSec = max(1, min(120, (ms + 999) / 1000))
                i += 2
                continue
            }
            positional.append(arg)
            i += 1
        }

        guard !positional.isEmpty else {
            printUsage()
            exit(1)
        }

        let supportDir: URL
        if let dataDir, !dataDir.isEmpty {
            supportDir = URL(fileURLWithPath: (dataDir as NSString).expandingTildeInPath, isDirectory: true)
        } else {
            let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
                ?? FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Application Support")
            // 与 DebugDataDirectory.defaultFolderName 一致；正式版没有控制通道。
            supportDir = base.appendingPathComponent("PastePlus Debug", isDirectory: true)
        }

        let socketURL = supportDir.appendingPathComponent("run/control.sock")
        let tokenURL = supportDir.appendingPathComponent("run/control.token")

        guard let token = try? String(contentsOf: tokenURL, encoding: .utf8)
            .trimmingCharacters(in: .whitespacesAndNewlines), !token.isEmpty else {
            fputs("Error: control token not found at \(tokenURL.path). Start PastePlus with --control-plane.\n", stderr)
            exit(2)
        }

        let request: ControlRPCRequest
        let cmd = positional[0].lowercased()
        let rest = Array(positional.dropFirst())
        switch cmd {
        case "status":
            request = ControlRPCRequest(token: token, method: "state.dump")
        case "quit":
            request = ControlRPCRequest(token: token, method: "app.quit")
        case "windows":
            request = ControlRPCRequest(token: token, method: "ui.windows")
        case "tree":
            var params: [String: ControlJSONValue] = [:]
            var idx = 0
            while idx < rest.count {
                switch rest[idx] {
                case "--window" where idx + 1 < rest.count:
                    params["window"] = .string(rest[idx + 1]); idx += 2
                case "--depth", "--max-depth":
                    if idx + 1 < rest.count, let d = Int(rest[idx + 1]) {
                        params["maxDepth"] = .int(Int64(d)); idx += 2
                    } else { idx += 1 }
                case "--max-nodes":
                    if idx + 1 < rest.count, let m = Int(rest[idx + 1]) {
                        params["maxNodes"] = .int(Int64(m)); idx += 2
                    } else { idx += 1 }
                case "--interactive":
                    params["interactiveOnly"] = .bool(true); idx += 1
                case "--all":
                    params["includeInvisible"] = .bool(true); idx += 1
                case "--compact":
                    params["compact"] = .bool(true); idx += 1
                case "--no-popups":
                    params["includePopups"] = .bool(false); idx += 1
                default:
                    idx += 1
                }
            }
            request = ControlRPCRequest(token: token, method: "ui.tree", params: params)
        case "query":
            let (params, _) = parseSelectorArgs(rest)
            request = ControlRPCRequest(token: token, method: "ui.query", params: params)
        case "inspect":
            let (params, _) = parseSelectorArgs(rest)
            request = ControlRPCRequest(token: token, method: "ui.inspect", params: params)
        case "click":
            var (params, extras) = parseSelectorArgs(rest)
            var idx = 0
            while idx < extras.count {
                switch extras[idx] {
                case "--right": params["button"] = .string("right"); idx += 1
                case "--middle": params["button"] = .string("middle"); idx += 1
                case "--double": params["doubleClick"] = .bool(true); idx += 1
                case "--mode" where idx + 1 < extras.count:
                    params["mode"] = .string(extras[idx + 1]); idx += 2
                case "--no-activate": params["activateWindow"] = .bool(false); idx += 1
                default: idx += 1
                }
            }
            request = ControlRPCRequest(token: token, method: "ui.click", params: params)
        case "hover":
            let (params, _) = parseSelectorArgs(rest)
            request = ControlRPCRequest(token: token, method: "ui.hover", params: params)
        case "focus":
            let (params, _) = parseSelectorArgs(rest)
            request = ControlRPCRequest(token: token, method: "ui.focus", params: params)
        case "set-text":
            let (selector, extras) = parseSelectorArgs(rest)
            var params: [String: ControlJSONValue] = ["selector": .object(selector)]
            var textValue: String?
            var idx = 0
            while idx < extras.count {
                switch extras[idx] {
                case "--text-value" where idx + 1 < extras.count:
                    textValue = extras[idx + 1]; idx += 2
                case "--append": params["clear"] = .bool(false); idx += 1
                case "--submit": params["submit"] = .bool(true); idx += 1
                case "--mode" where idx + 1 < extras.count:
                    params["mode"] = .string(extras[idx + 1]); idx += 2
                default:
                    if !extras[idx].hasPrefix("--"), textValue == nil { textValue = extras[idx] }
                    idx += 1
                }
            }
            guard let textValue else {
                fputs("Usage: pasteplus-cli set-text <ref|selector options> <text> [--append] [--submit]\n", stderr)
                exit(1)
            }
            params["text"] = .string(textValue)
            request = ControlRPCRequest(token: token, method: "ui.setText", params: params)
        case "set-value":
            var (params, extras) = parseSelectorArgs(rest)
            guard let numStr = extras.first(where: { Double($0) != nil }), let num = Double(numStr) else {
                fputs("Usage: pasteplus-cli set-value <ref|selector options> <number>\n", stderr)
                exit(1)
            }
            params["value"] = .double(num)
            request = ControlRPCRequest(token: token, method: "ui.setValue", params: params)
        case "toggle":
            var (params, extras) = parseSelectorArgs(rest)
            for extra in extras {
                if extra == "--on" { params["value"] = .bool(true) }
                else if extra == "--off" { params["value"] = .bool(false) }
            }
            request = ControlRPCRequest(token: token, method: "ui.toggle", params: params)
        case "select":
            var (params, extras) = parseSelectorArgs(rest)
            var idx = 0
            while idx < extras.count {
                switch extras[idx] {
                case "--item-index" where idx + 1 < extras.count:
                    if let n = Int(extras[idx + 1]) { params["itemIndex"] = .int(Int64(n)) }; idx += 2
                case "--item-text" where idx + 1 < extras.count:
                    params["itemText"] = .string(extras[idx + 1]); idx += 2
                default: idx += 1
                }
            }
            request = ControlRPCRequest(token: token, method: "ui.select", params: params)
        case "drag":
            var params: [String: ControlJSONValue] = [:]
            var idx = 0
            while idx < rest.count {
                switch rest[idx] {
                case "--from" where idx + 1 < rest.count:
                    params["from"] = .object(["ref": .string(rest[idx + 1])]); idx += 2
                case "--to" where idx + 1 < rest.count:
                    params["to"] = .object(["ref": .string(rest[idx + 1])]); idx += 2
                case "--from-x" where idx + 1 < rest.count:
                    if let n = Int(rest[idx + 1]) { params["fromX"] = .int(Int64(n)) }; idx += 2
                case "--from-y" where idx + 1 < rest.count:
                    if let n = Int(rest[idx + 1]) { params["fromY"] = .int(Int64(n)) }; idx += 2
                case "--to-x" where idx + 1 < rest.count:
                    if let n = Int(rest[idx + 1]) { params["toX"] = .int(Int64(n)) }; idx += 2
                case "--to-y" where idx + 1 < rest.count:
                    if let n = Int(rest[idx + 1]) { params["toY"] = .int(Int64(n)) }; idx += 2
                case "--steps" where idx + 1 < rest.count:
                    if let n = Int(rest[idx + 1]) { params["steps"] = .int(Int64(n)) }; idx += 2
                case "--duration-ms" where idx + 1 < rest.count:
                    if let n = Int(rest[idx + 1]) { params["durationMs"] = .int(Int64(n)) }; idx += 2
                default: idx += 1
                }
            }
            request = ControlRPCRequest(token: token, method: "ui.drag", params: params)
        case "scroll":
            var (params, extras) = parseSelectorArgs(rest)
            var idx = 0
            while idx < extras.count {
                switch extras[idx] {
                case "--dy" where idx + 1 < extras.count:
                    if let d = Double(extras[idx + 1]) { params["deltaY"] = .double(d) }; idx += 2
                case "--dx" where idx + 1 < extras.count:
                    if let d = Double(extras[idx + 1]) { params["deltaX"] = .double(d) }; idx += 2
                case "--top": params["toTop"] = .bool(true); idx += 1
                case "--bottom": params["toBottom"] = .bool(true); idx += 1
                case "--wheel": params["mode"] = .string("wheel"); idx += 1
                default: idx += 1
                }
            }
            request = ControlRPCRequest(token: token, method: "ui.scroll", params: params)
        case "key":
            guard !rest.isEmpty else {
                fputs("Usage: pasteplus-cli key <chord> [--window <key>]\n", stderr)
                exit(1)
            }
            var params: [String: ControlJSONValue] = ["key": .string(rest[0])]
            if let winIdx = rest.firstIndex(of: "--window"), winIdx + 1 < rest.count {
                params["window"] = .string(rest[winIdx + 1])
            }
            request = ControlRPCRequest(token: token, method: "ui.key", params: params)
        case "wait":
            var (params, extras) = parseSelectorArgs(rest)
            var idx = 0
            while idx < extras.count {
                switch extras[idx] {
                case "--gone": params["gone"] = .bool(true); idx += 1
                case "--timeout-ms" where idx + 1 < extras.count:
                    if let ms = Int(extras[idx + 1]) { params["timeoutMs"] = .int(Int64(ms)) }; idx += 2
                default: idx += 1
                }
            }
            request = ControlRPCRequest(token: token, method: "ui.wait", params: params)
        case "show":
            guard !rest.isEmpty else {
                fputs("Usage: pasteplus-cli show <history|todo|settings|collage|dropdown> [--section <name>] [--filter <f>] [--tab <t>]\n", stderr)
                exit(1)
            }
            var params: [String: ControlJSONValue] = ["panel": .string(rest[0])]
            var idx = 1
            while idx < rest.count {
                switch rest[idx] {
                case "--section" where idx + 1 < rest.count: params["section"] = .string(rest[idx + 1]); idx += 2
                case "--filter" where idx + 1 < rest.count: params["filter"] = .string(rest[idx + 1]); idx += 2
                case "--tab" where idx + 1 < rest.count: params["tab"] = .string(rest[idx + 1]); idx += 2
                default: idx += 1
                }
            }
            request = ControlRPCRequest(token: token, method: "panel.show", params: params)
        case "hide":
            let panel = rest.first ?? "all"
            request = ControlRPCRequest(token: token, method: "panel.hide", params: ["panel": .string(panel)])
        case "capture":
            guard !rest.isEmpty else {
                fputs("Usage: pasteplus-cli capture <out.png>\n", stderr)
                exit(1)
            }
            request = ControlRPCRequest(token: token, method: "capture.self", params: ["out": .string(rest[0])])
        case "rpc":
            guard positional.count >= 2 else {
                fputs("Usage: pasteplus-cli [--data-dir <dir>] rpc <method> [jsonParams]\n", stderr)
                exit(1)
            }
            let method = positional[1]
            var params: [String: ControlJSONValue]? = nil
            if positional.count >= 3 {
                let raw = positional[2]
                guard let data = raw.data(using: .utf8),
                      let decoded = try? JSONDecoder().decode([String: ControlJSONValue].self, from: data) else {
                    fputs("Error: invalid JSON params.\n", stderr)
                    exit(1)
                }
                params = decoded
            }
            request = ControlRPCRequest(token: token, method: method, params: params)
        case "clipboard":
            guard positional.count >= 2, positional[1] == "search" else {
                fputs("Usage: pasteplus-cli clipboard search <query> [--limit N]\n", stderr)
                exit(1)
            }
            // 先取出 `--limit N`，剩下的才是查询词，避免只写 `--limit` 时被当成关键词。
            var searchArgs = Array(positional.dropFirst(2))
            var limit = 10
            if let idx = searchArgs.firstIndex(of: "--limit") {
                guard idx + 1 < searchArgs.count, let n = Int(searchArgs[idx + 1]) else {
                    fputs("Usage: pasteplus-cli clipboard search <query> [--limit N]\n", stderr)
                    exit(1)
                }
                limit = n
                searchArgs.removeSubrange(idx...(idx + 1))
            }
            let query = searchArgs.joined(separator: " ")
            request = ControlRPCRequest(
                token: token,
                method: "clipboard.search",
                params: ["query": .string(query), "limit": .int(Int64(limit))]
            )
        case "todo":
            if positional.count >= 2, positional[1] == "list" {
                request = ControlRPCRequest(token: token, method: "todo.list")
            } else if positional.count >= 3, positional[1] == "create" {
                request = ControlRPCRequest(
                    token: token,
                    method: "todo.create",
                    params: ["title": .string(positional[2])]
                )
            } else {
                fputs("Usage: pasteplus-cli todo list | pasteplus-cli todo create <title>\n", stderr)
                exit(1)
            }
        case "pin":
            if positional.count >= 2, positional[1] == "clear" {
                request = ControlRPCRequest(token: token, method: "pin.clear")
            } else {
                fputs("Usage: pasteplus-cli pin clear\n", stderr)
                exit(1)
            }
        default:
            printUsage()
            exit(1)
        }

        if request.method == "ui.wait", let waitMs = request.params?["timeoutMs"]?.intValue {
            timeoutSec = max(timeoutSec, (waitMs + 5999) / 1000)
        }

        do {
            let responseData = try sendRequest(request, to: socketURL, timeoutSec: timeoutSec)
            if let str = String(data: responseData, encoding: .utf8) {
                print(str.trimmingCharacters(in: .whitespacesAndNewlines))
            }
            if let decoded = try? JSONDecoder().decode(ControlRPCResponse.self, from: responseData),
               decoded.error != nil {
                exit(3)
            }
        } catch {
            fputs("Error: \(error.localizedDescription)\n", stderr)
            exit(4)
        }
    }

    private static func sendRequest(_ request: ControlRPCRequest, to socketURL: URL, timeoutSec: Int) throws -> Data {
        let fd = socket(AF_UNIX, SOCK_STREAM, 0)
        guard fd >= 0 else {
            throw NSError(domain: "PastePlusCLI", code: Int(errno), userInfo: [NSLocalizedDescriptionKey: "socket() failed"])
        }
        defer { close(fd) }

        var tv = timeval(tv_sec: timeoutSec, tv_usec: 0)
        _ = setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &tv, socklen_t(MemoryLayout<timeval>.size))
        _ = setsockopt(fd, SOL_SOCKET, SO_SNDTIMEO, &tv, socklen_t(MemoryLayout<timeval>.size))

        var addr = sockaddr_un()
        addr.sun_family = sa_family_t(AF_UNIX)
        let pathBytes = Array(socketURL.path.utf8)
        let maxLen = MemoryLayout.size(ofValue: addr.sun_path)
        guard pathBytes.count < maxLen else {
            throw NSError(domain: "PastePlusCLI", code: 1, userInfo: [NSLocalizedDescriptionKey: "socket path too long"])
        }
        withUnsafeMutablePointer(to: &addr.sun_path) { ptr in
            ptr.withMemoryRebound(to: UInt8.self, capacity: maxLen) { dst in
                for i in 0..<pathBytes.count {
                    dst[i] = pathBytes[i]
                }
                dst[pathBytes.count] = 0
            }
        }

        let rc = withUnsafePointer(to: &addr) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sockPtr in
                connect(fd, sockPtr, socklen_t(MemoryLayout<sockaddr_un>.size))
            }
        }
        guard rc == 0 else {
            throw NSError(
                domain: "PastePlusCLI",
                code: Int(errno),
                userInfo: [NSLocalizedDescriptionKey: "connect(\(socketURL.path)) failed (errno=\(errno))"]
            )
        }

        var payload = try JSONEncoder().encode(request)
        payload.append(0x0A)
        payload.withUnsafeBytes { raw in
            guard let base = raw.baseAddress else { return }
            var written = 0
            while written < payload.count {
                let n = write(fd, base.advanced(by: written), payload.count - written)
                if n < 0 {
                    if errno == EINTR { continue }
                    break
                }
                if n == 0 { break }
                written += n
            }
        }

        var response = Data()
        var chunk = [UInt8](repeating: 0, count: 4096)
        while true {
            let n = read(fd, &chunk, chunk.count)
            if n < 0 {
                if errno == EINTR { continue }
                break
            }
            if n == 0 { break }
            response.append(contentsOf: chunk[0..<n])
            if response.contains(0x0A) { break }
        }
        return response
    }

    private static func parseSelectorArgs(_ args: [String]) -> ([String: ControlJSONValue], [String]) {
        var params: [String: ControlJSONValue] = [:]
        var extras: [String] = []
        var idx = 0
        while idx < args.count {
            let arg = args[idx]
            switch arg {
            case "--ref" where idx + 1 < args.count:
                params["ref"] = .string(args[idx + 1]); idx += 2
            case "--window" where idx + 1 < args.count:
                params["window"] = .string(args[idx + 1]); idx += 2
            case "--id", "--automation-id":
                if idx + 1 < args.count { params["automationId"] = .string(args[idx + 1]); idx += 2 } else { idx += 1 }
            case "--name" where idx + 1 < args.count:
                params["name"] = .string(args[idx + 1]); idx += 2
            case "--name-contains" where idx + 1 < args.count:
                params["nameContains"] = .string(args[idx + 1]); idx += 2
            case "--text" where idx + 1 < args.count:
                params["text"] = .string(args[idx + 1]); idx += 2
            case "--text-contains" where idx + 1 < args.count:
                params["textContains"] = .string(args[idx + 1]); idx += 2
            case "--type" where idx + 1 < args.count:
                params["type"] = .string(args[idx + 1]); idx += 2
            case "--role" where idx + 1 < args.count:
                params["role"] = .string(args[idx + 1]); idx += 2
            case "--index" where idx + 1 < args.count:
                if let n = Int(args[idx + 1]) { params["index"] = .int(Int64(n)) }; idx += 2
            case "--limit" where idx + 1 < args.count:
                if let n = Int(args[idx + 1]) { params["limit"] = .int(Int64(n)) }; idx += 2
            case "--interactive":
                params["interactive"] = .bool(true); idx += 1
            case "--all":
                params["visibleOnly"] = .bool(false); idx += 1
            default:
                if !arg.hasPrefix("--"), params.isEmpty, isRefHandle(arg) {
                    params["ref"] = .string(arg)
                } else {
                    extras.append(arg)
                }
                idx += 1
            }
        }
        return (params, extras)
    }

    private static func isRefHandle(_ token: String) -> Bool {
        guard let hash = token.firstIndex(of: "#"), hash > token.startIndex else { return false }
        let numPart = token[token.index(after: hash)...]
        guard !numPart.isEmpty, numPart.allSatisfy(\.isASCII), numPart.allSatisfy(\.isNumber) else { return false }
        var prefix = token[..<hash]
        if let colon = prefix.firstIndex(of: ":") {
            let gen = prefix[..<colon]
            guard gen.count >= 2, gen.first == "g", gen.dropFirst().allSatisfy(\.isNumber) else { return false }
            prefix = prefix[prefix.index(after: colon)...]
        }
        return !prefix.isEmpty && prefix.allSatisfy { $0.isASCII && ($0.isLetter || $0.isNumber || $0 == "-" || $0 == "_") }
    }

    private static func printUsage() {
        let text = """
        Usage: pasteplus-cli [--data-dir <dir>] <command>
        Commands:
          status
          windows
          tree [--window <key>] [--depth N] [--interactive] [--compact] [--all]
          query [selector options]
          inspect <ref | selector options>
          click <ref | selector options> [--right] [--double] [--mode auto|invoke|input]
          hover <ref | selector options>
          focus <ref | selector options>
          set-text <ref | selector> <text> [--append] [--submit] [--mode auto|input]
          set-value <ref | selector> <number>
          toggle <ref | selector> [--on | --off]
          scroll <ref | selector> [--dy N] [--dx N] [--top | --bottom | --wheel]
          key <chord> [--window <key>]
          wait <selector options> [--gone] [--timeout-ms N]
          show <history|todo|settings|collage|dropdown> [--section <name>] [--filter <f>] [--tab <t>]
          hide [panel|all]
          capture <out.png>
          rpc <method> [jsonParams]
          clipboard search <query> [--limit N]
          todo list | todo create <title>
          pin clear
          quit
        """
        fputs(text + "\n", stderr)
    }
}
#else
import Foundation

/// 不带调试工具的构建（release 配置）没有控制通道，CLI 只给出提示。
@main
struct PastePlusCLI {
    static func main() {
        FileHandle.standardError.write(Data("pasteplus-cli is only available in debug-tools builds (swift build, or Scripts/build-app.sh --debug-tools).\n".utf8))
        exit(1)
    }
}
#endif
