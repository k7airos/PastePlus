#if PASTEPLUS_DEBUG_TOOLS
import AppKit
import Foundation
import PastePlusCore

/// 控件树检查与通用 UI 交互 RPC 路由（与 Windows DebugControlRouter `ui.*` 方法完全对齐）。
extension ControlPlaneRouter {
    func handleUI(_ request: ControlRPCRequest) async -> ControlRPCResponse {
        let params = request.params ?? [:]
        switch request.method {
        case "ui.windows":
            let inspected = uiInspector.inspectWindows(liveWindows())
            let items: [ControlJSONValue] = inspected.map { item in
                .object([
                    "key": .string(item.entry.key),
                    "windowNumber": .int(Int64(item.windowNumber)),
                    "title": .string(item.entry.window.title),
                    "visible": .bool(item.entry.isVisible),
                    "scale": .double((item.scale * 1000).rounded() / 1000),
                    "popupCount": .int(Int64(item.popupCount)),
                    "bounds": item.bounds.toJSON()
                ])
            }
            return .success(id: request.id, result: .object([
                "count": .int(Int64(items.count)),
                "windows": .array(items)
            ]))

        case "ui.tree":
            let options = DebugUITreeOptions.parse(params)
            let result = uiInspector.captureTree(windows: liveWindows(), options: options, refreshRefCache: true)
            return .success(id: request.id, result: .object([
                "windowCount": .int(Int64(result.roots.count)),
                "nodeCount": .int(Int64(result.totalNodes)),
                "truncated": .bool(result.truncated),
                "roots": .array(result.roots.map { $0.toJSON(includeChildren: true, compact: options.compact) })
            ]))

        case "ui.query":
            let selector = DebugUISelector.parse(params)
            let limit = max(1, min(500, params["limit"]?.intValue ?? 50))
            let matches = uiInspector.query(windows: liveWindows(), selector: selector, limit: limit)
            return .success(id: request.id, result: .object([
                "count": .int(Int64(matches.count)),
                "items": .array(matches.map { $0.toJSON(includeChildren: false, compact: false) })
            ]))

        case "ui.inspect":
            let selector = DebugUISelector.parse(params)
            guard selector.hasAnyFilter else {
                return .failure(id: request.id, code: ControlRPCError.invalidParams, message: "Provide a selector (ref/automationId/name/text/type).")
            }
            guard let resolved = uiInspector.resolve(windows: liveWindows(), selector: selector) else {
                return .failure(id: request.id, code: ControlRPCError.notFound, message: "No matching UI element found.")
            }
            return .success(id: request.id, result: resolved.snapshot.toJSON(includeChildren: false, compact: false))

        case "ui.wait":
            return await handleUIWait(id: request.id, params: params)

        case "ui.click":
            return await uiInteractor.click(id: request.id, windows: liveWindows(), params: params)

        case "ui.hover":
            return await uiInteractor.hover(id: request.id, windows: liveWindows(), params: params)

        case "ui.drag":
            return await uiInteractor.drag(id: request.id, windows: liveWindows(), params: params)

        case "ui.setText":
            return await uiInteractor.setText(id: request.id, windows: liveWindows(), params: params)

        case "ui.setValue":
            return uiInteractor.setValue(id: request.id, windows: liveWindows(), params: params)

        case "ui.toggle":
            return uiInteractor.toggle(id: request.id, windows: liveWindows(), params: params)

        case "ui.select":
            return uiInteractor.select(id: request.id, windows: liveWindows(), params: params)

        case "ui.focus":
            return uiInteractor.focus(id: request.id, windows: liveWindows(), params: params)

        case "ui.scroll":
            return await uiInteractor.scroll(id: request.id, windows: liveWindows(), params: params)

        case "ui.key":
            return await uiInteractor.key(id: request.id, windows: liveWindows(), params: params)

        default:
            return .failure(id: request.id, code: ControlRPCError.methodNotFound, message: "Unknown method '\(request.method)'.")
        }
    }

    private func handleUIWait(id: ControlJSONValue?, params: [String: ControlJSONValue]) async -> ControlRPCResponse {
        let selector = DebugUISelector.parse(params)
        guard selector.hasAnyFilter else {
            return .failure(id: id, code: ControlRPCError.invalidParams, message: "Provide a selector for ui.wait.")
        }
        let waitGone = params["gone"]?.boolValue ?? false
        let timeoutMs = max(100, min(60_000, params["timeoutMs"]?.intValue ?? params["timeout"]?.intValue ?? 5000))
        let intervalMs = max(30, min(1000, params["intervalMs"]?.intValue ?? 100))
        let expectedText = DebugUITreeOptions.readNonEmpty(params, "expectedText")
        let expectedValue = DebugUITreeOptions.readNonEmpty(params, "expectedValue")
        let expectedChecked = params["expectedChecked"]?.boolValue

        let started = Date()
        while true {
            let matches = uiInspector.query(windows: liveWindows(), selector: selector, limit: 1, cacheMatches: false)
            let probe = matches.first
            let elapsedMs = Int64(Date().timeIntervalSince(started) * 1000)

            if waitGone {
                if probe == nil {
                    return .success(id: id, result: .object([
                        "ok": .bool(true),
                        "gone": .bool(true),
                        "elapsedMs": .int(elapsedMs)
                    ]))
                }
            } else if let probe {
                let textOk = expectedText == nil
                    || probe.text?.caseInsensitiveCompare(expectedText!) == .orderedSame
                    || probe.name?.caseInsensitiveCompare(expectedText!) == .orderedSame
                let valueOk = expectedValue == nil
                    || probe.value?.caseInsensitiveCompare(expectedValue!) == .orderedSame
                let checkedOk = expectedChecked == nil || probe.checked == expectedChecked
                if textOk && valueOk && checkedOk {
                    return .success(id: id, result: .object([
                        "ok": .bool(true),
                        "elapsedMs": .int(elapsedMs),
                        "node": probe.toJSON(includeChildren: false, compact: false)
                    ]))
                }
            }

            if elapsedMs >= Int64(timeoutMs) {
                return .failure(
                    id: id,
                    code: ControlRPCError.timeout,
                    message: waitGone
                        ? "Timed out after \(timeoutMs)ms waiting for element to disappear."
                        : "Timed out after \(timeoutMs)ms waiting for matching element."
                )
            }
            try? await Task.sleep(nanoseconds: UInt64(intervalMs) * 1_000_000)
        }
    }

    private func liveWindows() -> [DebugUITreeInspector.LiveWindowEntry] {
        debugLiveWindowsProvider()
    }
}
#endif
