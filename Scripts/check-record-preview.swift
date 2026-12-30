// 历史面板预览窗和收藏夹网格的界面检查。由 check-record-preview.sh 编译，直接用应用里的真实界面。
// 窗口都压在桌面图片下面，也不激活应用，不会打扰正在用电脑的人；数据写在临时目录里。
import AppKit
import ObjectiveC
@testable import PastePlus
import PastePlusCore
import SwiftUI

@MainActor private var failures = 0

@MainActor
private func check(_ condition: Bool, _ message: String) {
    print(condition ? "  ok   \(message)" : "  FAIL \(message)")
    if !condition { failures += 1 }
}

extension NSWindow {
    @objc func quietOrder(_: Any?) { order(.below, relativeTo: 0) }
    @objc func quietOrderRegardless() { order(.below, relativeTo: 0) }
    @objc func quietKey() {}
    @objc func quietLevel(_: Int) { quietLevel(Int(CGWindowLevelForKey(.desktopWindow)) - 1) }
}

extension NSApplication {
    @objc func quietActivate(_: Bool) {}
}

@MainActor
private func keepWindowsQuiet() {
    func swap(_ type: AnyClass, _ a: Selector, _ b: Selector) {
        method_exchangeImplementations(class_getInstanceMethod(type, a)!, class_getInstanceMethod(type, b)!)
    }
    swap(NSWindow.self, #selector(NSWindow.makeKeyAndOrderFront(_:)), #selector(NSWindow.quietOrder(_:)))
    swap(NSWindow.self, #selector(NSWindow.orderFrontRegardless), #selector(NSWindow.quietOrderRegardless))
    swap(NSWindow.self, #selector(NSWindow.makeKey), #selector(NSWindow.quietKey))
    swap(NSWindow.self, #selector(setter: NSWindow.level), #selector(NSWindow.quietLevel(_:)))
    swap(NSApplication.self, #selector(NSApplication.activate(ignoringOtherApps:)), #selector(NSApplication.quietActivate(_:)))
}

private func memoryMB() -> Double {
    var info = task_vm_info_data_t()
    var count = mach_msg_type_number_t(MemoryLayout<task_vm_info_data_t>.size / MemoryLayout<natural_t>.size)
    _ = withUnsafeMutablePointer(to: &info) { $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
        task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count)
    } }
    return Double(info.phys_footprint) / 1_048_576
}

private func wait(_ seconds: Double) async { try? await Task.sleep(for: .seconds(seconds)) }

@MainActor
private func descendants<T: NSView>(_ type: T.Type, of view: NSView) -> [T] {
    view.subviews.flatMap { ($0 as? T).map { [$0] } ?? [] + descendants(type, of: $0) }
}

/// 有噪点的大图，压缩后也不小，和真实照片接近。
private func writeImage(_ url: URL, width: Int, height: Int, hue: CGFloat) {
    let context = CGContext(
        data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
        space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue
    )!
    context.setFillColor(NSColor(hue: hue, saturation: 0.35, brightness: 0.95, alpha: 1).cgColor)
    context.fill(CGRect(x: 0, y: 0, width: width, height: height))
    let step = max(width, height) / 60
    for index in 0..<900 {
        context.setFillColor(NSColor(hue: CGFloat((index * 37) % 100) / 100, saturation: 0.6, brightness: 0.8, alpha: 0.5).cgColor)
        context.fillEllipse(in: CGRect(x: (index * 7919) % width, y: (index * 104_729) % height, width: step, height: step))
    }
    NSGraphicsContext.current = NSGraphicsContext(cgContext: context, flipped: false)
    for y in stride(from: 40, to: height, by: 200) {
        ("第 \((height - y) / 200) 行  The quick brown fox" as NSString).draw(at: NSPoint(x: 60, y: y), withAttributes: [.font: NSFont.systemFont(ofSize: 42), .foregroundColor: NSColor.black])
    }
    NSGraphicsContext.current = nil
    let destination = CGImageDestinationCreateWithURL(url as CFURL, "public.jpeg" as CFString, 1, nil)!
    CGImageDestinationAddImage(destination, context.makeImage()!, [kCGImageDestinationLossyCompressionQuality: 0.8] as CFDictionary)
    precondition(CGImageDestinationFinalize(destination))
}

private let markdown = """
---
title: 更新说明
---
# PastePlus 预览

历史面板里直接看 **大图**、*长文* 和 `Markdown`，不用先贴到屏幕上。
第二行接着写，见 [说明](https://example.com)。

## 更新内容

- 空格打开预览
- 方向键切换
  - 窗口不动，只换内容
  - 正在看的位置不会跳
1. 先完整显示
2. 再放大看细节

- [ ] 菜单栏下拉窗口
- [x] 卡片栏和晾衣架

> 引用一段话，看左边的竖线。
> 第二行引用。

```swift
let preview = RecordPreviewController.shared
preview.open(request, edge: .bottom)
```

| 操作 | 按键 | 说明 |
| --- | --- | --- |
| 打开 | 空格 | 搜索框为空时 |
| 关闭 | Esc | |

---

![示意图](https://example.com/a.png)

最后一段。
"""

@MainActor
private final class Session {
    let state: AppState
    let panel: FloatingPanelController
    let preview = RecordPreviewController.shared
    var pasted: [ClipboardRecord] = []
    private(set) var host: NSView!

    init(state: AppState) {
        self.state = state
        panel = FloatingPanelController(title: "check", size: NSSize(width: 720, height: 520), presentation: .historyDefault)
        panel.setAutoHide(false)
        preview.attach(to: panel)
    }

    var window: NSWindow { panel.debugWindow }
    var previewWindow: NSWindow? { preview.debugWindow }

    func show(_ style: HistoryPanelStyle, _ placement: HistoryPanelPlacement) async {
        panel.hide(animated: false)
        preview.releaseWindow()
        state.updateSettings { $0.historyPanelStyle = style; $0.historyPanelPlacement = placement; $0.autoHidePanels = false }
        panel.setPresentation((style == .clothesline ? PanelPresentation.historyClothesline : .historyDefault).placed(at: placement.edge))
        let onPaste: (ClipboardRecord) -> Void = { [weak self] in self?.pasted.append($0); self?.panel.hide(reason: "paste") }
        let onClose: () -> Void = { [weak self] in self?.panel.hide(reason: "close") }
        if style == .clothesline {
            let store = ClotheslineHitRegionStore()
            panel.setClickThroughContent(ClotheslineHistoryPanelView(
                appState: state, onPaste: onPaste, onPasteDerived: onPaste, onViewTodos: {}, onOpenCollage: {}, onOpenSettings: {},
                onClose: onClose, onAutoHideSuspensionChange: { _ in }, hitRegionStore: store
            ), regionStore: store)
        } else {
            panel.setContent(HistoryPanelView(
                appState: state, onPaste: onPaste, onPasteDerived: onPaste, onViewTodos: {}, onOpenCollage: {}, onOpenSettings: {},
                onClose: onClose, onAutoHideSuspensionChange: { _ in }
            ), scrollsHorizontallyWithWheel: true)
        }
        state.prepareHistoryPresentation()
        panel.show(animated: false)
        await wait(0.8)
    }

    /// 直接交给面板的按键入口，不经过系统键盘。
    @discardableResult
    func key(_ code: UInt16, _ modifiers: NSEvent.ModifierFlags = [], _ characters: String = "") -> Bool {
        let event = NSEvent.keyEvent(
            with: .keyDown, location: .zero, modifierFlags: modifiers, timestamp: ProcessInfo.processInfo.systemUptime,
            windowNumber: window.windowNumber, context: nil, characters: characters, charactersIgnoringModifiers: characters, isARepeat: false, keyCode: code
        )!
        return descendants(KeyboardHandlingView.KeyMonitorView.self, of: window.contentView!).first?.onKeyDown?(event) ?? false
    }

    func capture(_ name: String) {
        guard let folder = ProcessInfo.processInfo.environment["PREVIEW_SHOTS"] else { return }
        typealias Create = @convention(c) (CGRect, UInt32, UInt32, UInt32) -> Unmanaged<CGImage>?
        guard let symbol = dlsym(dlopen(nil, RTLD_NOW), "CGWindowListCreateImage") else { return }
        let create = unsafeBitCast(symbol, to: Create.self)
        for (window, suffix) in [(previewWindow, ""), (window, "-panel")] {
            guard let window, window.isVisible, let image = create(.null, CGWindowListOption.optionIncludingWindow.rawValue, UInt32(window.windowNumber), CGWindowImageOption.boundsIgnoreFraming.rawValue)?.takeRetainedValue() else { continue }
            try? NSBitmapImageRep(cgImage: image).representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: "\(folder)/\(name)\(suffix).png"))
        }
    }
}

@main
@MainActor
enum RecordPreviewCheck {
    static func main() {
        guard CommandLine.arguments.count == 2, (try? DebugDataDirectory.configure(requestedPath: CommandLine.arguments[1], bundleIdentifier: nil)) != nil,
              DebugDataDirectory.isIsolated else {
            print("usage: check <new empty directory>")
            exit(2)
        }
        _ = NSApplication.shared
        NSApp.setActivationPolicy(.prohibited)
        keepWindowsQuiet()
        Task { @MainActor in
            do { try await run() } catch {
                print("FAIL \(error)")
                exit(1)
            }
            print(failures == 0 ? "RecordPreviewCheck passed" : "RecordPreviewCheck: \(failures) failed")
            exit(failures == 0 ? 0 : 1)
        }
        NSApp.run()
    }

    static func run() async throws {
        let state = AppState()
        state.load()
        await state.refreshGroups()
        try FileManager.default.createDirectory(at: AppPaths.imagesDirectory, withIntermediateDirectories: true)
        let files = AppPaths.supportDirectory
        var clock = Date().addingTimeInterval(-10_000)
        func insert(_ kind: ClipboardKind, _ text: String?, image: String? = nil, name: String) async -> ClipboardRecord {
            clock.addTimeInterval(1)
            let record = ClipboardRecord(
                kind: kind, preview: text.map { String($0.prefix(200)) } ?? name, text: text, imagePath: image, sourceApplicationName: "Finder",
                sourceApplicationBundleIdentifier: "com.apple.finder", contentHash: name, createdAt: clock, lastUsedAt: clock
            )
            check(await state.insertRecord(record), "insert \(name)")
            return record
        }
        // 从旧到新插入，最后一条排在最前。前面 50 张是 2400 万像素的大图。
        let templates = (0..<5).map { AppPaths.imagesDirectory.appendingPathComponent("big-\($0).jpg") }
        for (index, url) in templates.enumerated() { writeImage(url, width: 6000, height: 4000, hue: CGFloat(index) / 5) }
        for index in 0..<50 {
            let url = AppPaths.imagesDirectory.appendingPathComponent("photo-\(index).jpg")
            try FileManager.default.linkItem(at: templates[index % 5], to: url)
            _ = await insert(.image, nil, image: url.path, name: "photo-\(index)")
        }
        let tallURL = AppPaths.imagesDirectory.appendingPathComponent("tall.jpg")
        writeImage(tallURL, width: 1600, height: 16_000, hue: 0.6)
        let wideURL = AppPaths.imagesDirectory.appendingPathComponent("wide.jpg")
        writeImage(wideURL, width: 5000, height: 600, hue: 0.1)
        let noteURL = files.appendingPathComponent("note.md")
        try Data(markdown.utf8).write(to: noteURL)
        let longText = (0..<12_000).map { "第 \($0) 行，这是一段用来检查长文滚动的文字。" }.joined(separator: "\n") + "\n关键词在最后"
        let wide = await insert(.image, nil, image: wideURL.path, name: "wide")
        let file = await insert(.file, noteURL.path, name: "file")
        let long = await insert(.text, longText, name: "long")
        let tall = await insert(.image, nil, image: tallURL.path, name: "tall")
        let note = await insert(.text, markdown, name: "markdown")
        let photo = await insert(.image, nil, image: templates[0].path, name: "first")
        _ = await state.createGroup(name: "配图", colorIndex: 1, recordIDs: [photo.id, tall.id, wide.id, note.id, file.id, long.id], startCollecting: false)
        await state.refreshHistoryPage(query: HistoryQuery())

        let session = Session(state: state)
        let part = ProcessInfo.processInfo.environment["PREVIEW_PART"]
        if part == nil || part == "keys" { try await checkKeys(session) }
        if part == nil || part == "typing" { await checkSpaceInSearch(session) }
        if part == nil || part == "mouse" {
            await checkEyeButton(session)
            await checkSearch(session, long)
        }
        if part == nil || part == "folder" { await checkFolderGrid(session, state) }
        if part == nil || part == "themes" { await checkThemes(session, state) }
        if part == nil || part == "memory" { await checkMemory(session) }
    }

    // MARK: 按键和内容

    fileprivate static func checkKeys(_ session: Session) async throws {
        let preview = session.preview
        for (style, placement) in [(HistoryPanelStyle.clothesline, HistoryPanelPlacement.top), (.cards, .bottom), (.clothesline, .bottom), (.cards, .top)] {
            print("\(style) \(placement)")
            await session.show(style, placement)
            // 收藏夹排在记录前面时，先移到第一张大图。
            var steps = 0
            while !preview.debugState.contains("6000"), steps < 6 {
                if !preview.isOpen { session.key(16, .command) }
                await wait(0.1)
                if !preview.debugState.contains("6000") { session.key(124) }
                await wait(0.1)
                steps += 1
            }
            session.key(53)
            check(!preview.isOpen && session.panel.isVisible, "Esc closes the preview only")
            check(session.key(49, [], " "), "space is taken")
            await wait(0.7)
            check(preview.isOpen && session.previewWindow?.isVisible == true, "space opens the preview")
            check(preview.debugState.contains("image 6000x4000"), "photo: \(preview.debugState)")
            let frame = session.previewWindow?.frame ?? .zero
            check(!frame.intersects(session.window.frame), "the preview sits beside the panel")
            check((placement == .top) == (frame.midY < session.window.frame.midY), "the preview is on the free side")
            session.capture("\(style)-\(placement)-photo")

            session.key(24, .command)
            session.key(24, .command)
            await wait(0.8)
            check(preview.debugState.contains("pixels=6000x4000"), "zooming in reads the full image: \(preview.debugState)")
            session.key(29, .command)
            session.key(124)
            await wait(0.6)
            check(preview.debugState.contains("formatted=true"), "Markdown: \(preview.debugState)")
            check(session.previewWindow?.frame == frame, "the window stays put")
            session.capture("\(style)-\(placement)-markdown")
            session.key(124)
            await wait(0.8)
            check(preview.debugState.contains("image 1600x16000"), "long screenshot: \(preview.debugState)")
            session.capture("\(style)-\(placement)-tall")
            let before = preview.debugState
            session.key(121)
            await wait(0.2)
            check(preview.debugState != before, "Page Down scrolls")
            session.key(124)
            await wait(0.8)
            check(preview.debugState.contains("text ") && preview.debugState.contains("textkit2=true"), "long text: \(preview.debugState)")
            session.capture("\(style)-\(placement)-long")
            session.key(124)
            await wait(0.5)
            check(preview.debugState.contains("note.md") && preview.debugState.contains("formatted=true"), "Markdown file: \(preview.debugState)")
            session.key(36)
            await wait(0.4)
            check(session.pasted.last?.kind == .file && !preview.isOpen && session.previewWindow?.isVisible == false, "Return pastes and closes both")
        }
    }

    /// 光标真的在搜索框里时按空格。面板打开时光标默认就在那里。
    fileprivate static func checkSpaceInSearch(_ session: Session) async {
        for style in [HistoryPanelStyle.clothesline, .cards] {
            print("space with the cursor in the search field, \(style)")
            await session.show(style, .top)
            let window = session.window
            print("  cursor on open: \(type(of: window.firstResponder as Any)) \(window.firstResponder is NSTextView)")
            if !(window.firstResponder is NSTextView) {
                if let field = descendants(NSTextField.self, of: window.contentView!).first(where: \.isEditable) { window.makeFirstResponder(field) }
                await wait(0.3)
            }
            guard let editor = window.firstResponder as? NSTextView else { return check(false, "the cursor is in the search field") }
            // 面板没接的按键照常交给输入框，和系统一样。
            func press(_ code: UInt16, _ text: String) {
                if !session.key(code, [], text) { editor.insertText(text, replacementRange: editor.selectedRange()) }
            }
            press(49, " ")
            await wait(0.4)
            check(session.preview.isOpen && editor.string.isEmpty, "empty search: space previews, nothing typed")
            press(49, " ")
            check(!session.preview.isOpen && editor.string.isEmpty, "space closes it again")
            session.key(124)
            press(49, " ")
            await wait(0.4)
            check(session.preview.isOpen && editor.string.isEmpty, "arrow, then space previews")
            session.key(53)

            press(35, "P")
            press(0, "a")
            press(49, " ")
            check(!session.preview.isOpen && editor.string == "Pa ", "typing a query: space is typed (\"\(editor.string)\")")
            editor.insertText("Pa", replacementRange: NSRange(location: 0, length: 3))
            await wait(1)
            session.key(124)
            press(49, " ")
            await wait(0.4)
            check(session.preview.isOpen && editor.string == "Pa", "query, arrow, then space previews: \(session.preview.debugState.prefix(60))")
            session.key(53)
            press(0, "s")
            press(49, " ")
            check(!session.preview.isOpen && editor.string == "Pas ", "typing again: space is typed (\"\(editor.string)\")")
            session.key(53)
            await wait(0.3)
        }
    }

    /// 鼠标停在卡片上点小眼睛：打开预览，不当作点卡片；再点一次关掉。
    fileprivate static func checkEyeButton(_ session: Session) async {
        for style in [HistoryPanelStyle.clothesline, .cards] {
            print("eye button, \(style)")
            await session.show(style, .bottom)
            let cards = descendants(DragSourceNSView.self, of: session.window.contentView!).filter { $0.onPreview != nil }
                .sorted { $0.convert(NSPoint.zero, to: nil).x < $1.convert(NSPoint.zero, to: nil).x }
            guard cards.count > 2 else { return check(false, "cards are on screen") }
            let card = cards[1]
            card.onHoverChange(true)
            await wait(0.4)
            session.capture("eye-\(style)")
            // 晾衣架的卡片比视图矮，从下往上找到能点的地方。
            var spot = NSPoint(x: card.bounds.maxX - 16, y: 0)
            let isDown = card.isFlipped
            for offset in stride(from: 1.0, to: card.bounds.height, by: 1) {
                spot.y = isDown ? card.bounds.maxY - offset : offset
                if card.currentVisualCardRect().contains(spot) { break }
            }
            spot.y += isDown ? -14 : 14
            func click() {
                for type in [NSEvent.EventType.leftMouseDown, .leftMouseUp] {
                    let event = NSEvent.mouseEvent(
                        with: type, location: card.convert(spot, to: nil), modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime,
                        windowNumber: session.window.windowNumber, context: nil, eventNumber: 0, clickCount: 1, pressure: 1
                    )!
                    if type == .leftMouseDown { card.mouseDown(with: event) } else { card.mouseUp(with: event) }
                }
            }
            click()
            await wait(0.5)
            check(session.preview.isOpen, "the eye opens the preview: \(session.preview.debugState)")
            click()
            await wait(0.3)
            check(!session.preview.isOpen, "the eye closes it again")
        }
    }

    /// 搜索以后打开长文，直接停在第一处匹配。
    fileprivate static func checkSearch(_ session: Session, _ long: ClipboardRecord) async {
        print("search")
        await session.show(.cards, .bottom)
        session.preview.open(.init(item: .record(long), query: "关键词"), edge: .bottom) {}
        await wait(1)
        session.capture("search")
        let state = session.preview.debugState
        let offset = state.components(separatedBy: "offset=").last.flatMap { Int($0.prefix { $0.isNumber }) } ?? 0
        check(!state.contains("match=-") && offset > 100_000, "scrolled to the match: \(state)")
        session.preview.close()
    }

    // MARK: 收藏夹网格

    /// 网格里每张卡片的每个位置都要点得到它自己。
    fileprivate static func checkFolderGrid(_ session: Session, _ state: AppState) async {
        print("folder grid")
        guard let summary = state.groups.first else { return check(false, "folder exists") }
        let grid = FolderGridState(appState: state)
        grid.open(summary.group.id, anchor: summary.id)
        await wait(0.5)
        let hosting = NSHostingView(rootView: FolderGridPopover(
            grid: grid, appState: state, summary: summary, drag: RecordDragHandlers(began: { _, _ in }, ended: { _, _ in }, failed: {})
        ))
        let window = NSWindow(contentRect: NSRect(origin: .zero, size: hosting.fittingSize), styleMask: [.borderless], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        window.contentView = hosting
        window.orderFrontRegardless()
        await wait(1.2)
        let tiles = descendants(DragSourceNSView.self, of: hosting)
        check(tiles.count == summary.memberCount, "\(tiles.count) of \(summary.memberCount) cards can be clicked")
        var missed = 0, total = 0
        for tile in tiles {
            for x in stride(from: tile.bounds.minX + 3, to: tile.bounds.maxX, by: 6) {
                for y in stride(from: tile.bounds.minY + 3, to: tile.bounds.maxY, by: 6) {
                    total += 1
                    // 内容视图是最外层，命中测试用窗口坐标。
                    if hosting.hitTest(hosting.superview!.convert(tile.convert(NSPoint(x: x, y: y), to: nil), from: nil)) !== tile { missed += 1 }
                }
            }
        }
        check(total > 0 && missed == 0, "\(missed) of \(total) points miss their card")
        window.orderOut(nil)
    }

    // MARK: 主题

    fileprivate static func checkThemes(_ session: Session, _ state: AppState) async {
        guard ProcessInfo.processInfo.environment["PREVIEW_SHOTS"] != nil else { return }
        for style in ThemeStyle.allCases {
            state.updateSettings { $0.themeStyle = style }
            await session.show(.cards, .bottom)
            for _ in 0..<6 where !session.preview.debugState.contains("formatted") {
                if !session.preview.isOpen { session.key(16, .command) }
                await wait(0.15)
                if !session.preview.debugState.contains("formatted") { session.key(124) }
                await wait(0.15)
            }
            await wait(0.4)
            session.capture("theme-\(style)")
            session.key(121)
            await wait(0.2)
            session.capture("theme-\(style)-end")
        }
        state.updateSettings { $0.themeStyle = .standard }
    }

    // MARK: 内存

    fileprivate static func checkMemory(_ session: Session) async {
        print("50 photos")
        await session.show(.cards, .bottom)
        // 先走一遍，让卡片缩略图和界面缓存都到位，之后的变化才是预览带来的。
        for _ in 0..<60 { session.key(124); await wait(0.12) }
        for _ in 0..<60 { session.key(123); await wait(0.01) }
        await wait(1)
        for _ in 0..<2 { session.key(16, .command); await wait(0.6); session.key(53); await wait(0.4) }
        _ = malloc_zone_pressure_relief(nil, 0)
        let before = memoryMB()
        session.key(16, .command)
        for _ in 0..<5 { session.key(124); await wait(0.05) }
        var peak = 0.0, slowest = 0.0, seen = 0
        for _ in 0..<50 {
            session.key(124)
            await Task.yield()
            for _ in 0..<16 {
                let tick = ProcessInfo.processInfo.systemUptime
                await wait(0.02)
                slowest = max(slowest, ProcessInfo.processInfo.systemUptime - tick - 0.02)
            }
            if session.preview.debugState.contains("image 6000x4000"), !session.preview.debugState.contains("decoded=0.000") { seen += 1 }
            peak = max(peak, memoryMB())
        }
        check(seen >= 45, "\(seen) photos were read clearly")
        session.key(53)
        await wait(0.8)
        _ = malloc_zone_pressure_relief(nil, 0)
        await wait(0.3)
        let after = memoryMB()
        print(String(format: "  before %.0f MB, peak %.0f MB, after %.0f MB, longest main-thread stall %.0f ms", before, peak, after, slowest * 1000))
        check(after - before < 30, "memory returns to where it was")
    }
}
