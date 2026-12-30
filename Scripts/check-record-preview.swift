// 历史面板预览窗和收藏夹网格的界面检查。由 check-record-preview.sh 编译，直接用应用里的真实界面。
// 窗口都压在桌面图片下面，也不激活应用，不会打扰正在用电脑的人；数据写在临时目录里。
import AppKit
import ObjectiveC
@testable import PastePlus
import PastePlusCore
@testable import PastePlusSync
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

/// 内容在后台读取和解码，电脑忙的时候要久一点：等到出来为止，最多 6 秒。
@MainActor
private func until(_ condition: () -> Bool) async {
    for _ in 0..<120 where !condition() { await wait(0.05) }
}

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

/// 界面截图那样的小图：四周一圈细边，窗口有没有切掉或留白一眼就能看出来。
private func writeSmallImage(_ url: URL, width: Int, height: Int, isTransparent: Bool) {
    let context = CGContext(
        data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
        space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
    )!
    let area = CGRect(x: 0, y: 0, width: width, height: height)
    if !isTransparent {
        context.setFillColor(NSColor.white.cgColor)
        context.fill(area)
        context.setStrokeColor(NSColor.systemRed.cgColor)
        context.stroke(area.insetBy(dx: 1, dy: 1), width: 2)
    }
    context.setFillColor(NSColor.systemBlue.cgColor)
    context.fillEllipse(in: area.insetBy(dx: Double(width) * 0.25, dy: Double(height) * 0.25))
    let destination = CGImageDestinationCreateWithURL(url as CFURL, "public.png" as CFString, 1, nil)!
    CGImageDestinationAddImage(destination, context.makeImage()!, nil)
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

- [ ] 收藏夹网格
- [x] 卡片栏、晾衣架和跟随光标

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
    let dropdown = MenuBarDropdownController()
    let preview = RecordPreviewController.shared
    var pasted: [ClipboardRecord] = []
    private(set) var style = HistoryPanelStyle.cards
    private(set) var host: NSView!

    init(state: AppState) {
        self.state = state
        panel = FloatingPanelController(title: "check", size: NSSize(width: 720, height: 520), presentation: .historyDefault)
        panel.setAutoHide(false)
        preview.attach(to: panel, as: .panel)
        preview.attach(to: dropdown, as: .dropdown)
        dropdown.setAutoHideSuspended(true)
        dropdown.setContent(MenuBarDropdownView(
            appState: state, session: dropdown.session,
            onPaste: { [weak self] in self?.pasted.append($0); self?.dropdown.hide() }, onOpenSettings: {}, onClose: { [weak self] in self?.dropdown.hide() }
        ))
    }

    var window: NSWindow { style == .cursor ? dropdown.debugWindow : panel.debugWindow }
    var isPanelVisible: Bool { style == .cursor ? dropdown.isVisible : panel.isVisible }
    var previewWindow: NSWindow? { preview.debugWindow }

    func show(_ style: HistoryPanelStyle, _ placement: HistoryPanelPlacement) async {
        panel.hide(animated: false)
        dropdown.hide(animated: false)
        preview.releaseWindow()
        self.style = style
        state.updateSettings { $0.historyPanelStyle = style; $0.historyPanelPlacement = placement; $0.autoHidePanels = false }
        if style == .cursor {
            // 指针在屏幕左边时预览在右侧，在右边时在左侧。
            let screen = NSScreen.screens[0].visibleFrame
            dropdown.show(atCursor: NSPoint(x: placement == .top ? screen.maxX - 100 : screen.minX + 100, y: screen.maxY - 100), targetTab: .all)
            await wait(0.8)
            return
        }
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
    func key(_ code: UInt16, _ modifiers: NSEvent.ModifierFlags = [], _ characters: String = "", isRepeat: Bool = false) -> Bool {
        let event = NSEvent.keyEvent(
            with: .keyDown, location: .zero, modifierFlags: modifiers, timestamp: ProcessInfo.processInfo.systemUptime,
            windowNumber: window.windowNumber, context: nil, characters: characters, charactersIgnoringModifiers: characters, isARepeat: isRepeat, keyCode: code
        )!
        return descendants(KeyboardHandlingView.KeyMonitorView.self, of: window.contentView!).first?.onKeyDown?(event) ?? false
    }

    /// 面板的上半截和盖在上面的设备栏，合成一张。
    func captureDevices(_ name: String) {
        guard let folder = ProcessInfo.processInfo.environment["PREVIEW_SHOTS"], let bar = DeviceBar.shared.debugPanel else { return }
        typealias Create = @convention(c) (CGRect, UInt32, UInt32, UInt32) -> Unmanaged<CGImage>?
        guard let symbol = dlsym(dlopen(nil, RTLD_NOW), "CGWindowListCreateImage") else { return }
        let create = unsafeBitCast(symbol, to: Create.self)
        let area = bar.frame.insetBy(dx: -40, dy: -14), scale = 2.0
        let context = CGContext(
            data: nil, width: Int(area.width * scale), height: Int(area.height * scale), bitsPerComponent: 8, bytesPerRow: 0,
            space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        )!
        context.scaleBy(x: scale, y: scale)
        context.setFillColor(CGColor(gray: 0.55, alpha: 1))
        context.fill(CGRect(origin: .zero, size: area.size))
        for window in [window, bar] where window.isVisible {
            guard let image = create(.null, CGWindowListOption.optionIncludingWindow.rawValue, UInt32(window.windowNumber), CGWindowImageOption.boundsIgnoreFraming.rawValue)?.takeRetainedValue() else { continue }
            context.draw(image, in: window.frame.offsetBy(dx: -area.minX, dy: -area.minY))
        }
        try? NSBitmapImageRep(cgImage: context.makeImage()!).representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: "\(folder)/\(name).png"))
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
        let smallURL = AppPaths.imagesDirectory.appendingPathComponent("small.png")
        writeSmallImage(smallURL, width: 420, height: 260, isTransparent: false)
        let iconURL = AppPaths.imagesDirectory.appendingPathComponent("icon.png")
        writeSmallImage(iconURL, width: 64, height: 64, isTransparent: true)
        let icon = await insert(.image, nil, image: iconURL.path, name: "icon")
        let small = await insert(.image, nil, image: smallURL.path, name: "small")
        let short = await insert(.text, "周五下午三点开会，记得带上电脑。", name: "short")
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
        if part == nil || part == "sizes" { await checkSizes(session, [photo, tall, wide, small, icon], short: short) }
        if part == nil || part == "typing" { await checkSpaceInSearch(session) }
        if part == nil || part == "mouse" {
            await checkEyeButton(session)
            await checkSearch(session, long)
        }
        if part == nil || part == "folder" { await checkFolderGrid(session, state) }
        if part == nil || part == "themes" { await checkThemes(session, state, [("photo", photo), ("small", small), ("markdown", note), ("short", short)]) }
        if part == nil || part == "devices" { await checkDevices(session, state) }
        if part == nil || part == "memory" { await checkMemory(session) }
    }

    // MARK: 按键和内容

    fileprivate static func checkKeys(_ session: Session) async throws {
        let preview = session.preview
        for (style, placement) in [(HistoryPanelStyle.clothesline, HistoryPanelPlacement.top), (.cards, .bottom), (.clothesline, .bottom), (.cards, .top), (.cursor, .bottom), (.cursor, .top)] {
            if let only = ProcessInfo.processInfo.environment["PREVIEW_STYLE"], only != "\(style)" { continue }
            let next: UInt16 = style == .cursor ? 125 : 124
            print("\(style) \(placement)")
            await session.show(style, placement)
            // 收藏夹排在记录前面时，先移到第一张大图。
            var steps = 0
            while !preview.debugState.contains("6000x4000"), steps < 6 {
                if !preview.isOpen { session.key(16, .command) }
                await wait(0.3)
                if !preview.debugState.contains("6000x4000") { session.key(next) }
                await wait(0.3)
                steps += 1
            }
            session.key(53)
            check(!preview.isOpen && session.isPanelVisible, "Esc closes the preview only")
            check(session.key(49, [], " "), "space is taken")
            await wait(0.7)
            check(preview.isOpen && session.previewWindow?.isVisible == true, "space opens the preview")
            await until { preview.debugState.contains("image 6000x4000") }
            check(preview.debugState.contains("image 6000x4000"), "photo: \(preview.debugState)")
            let frame = session.previewWindow?.frame ?? .zero
            check(!frame.intersects(session.window.frame), "the preview sits beside the panel")
            if style == .cursor {
                check((placement == .top) == (frame.midX < session.window.frame.midX), "the preview is on the wider side")
            } else {
                check((placement == .top) == (frame.midY < session.window.frame.midY), "the preview is on the free side")
            }
            func edge() -> CGFloat {
                let frame = session.previewWindow?.frame ?? .zero
                if style == .cursor { return placement == .top ? frame.maxX : frame.minX }
                return placement == .top ? frame.maxY : frame.minY
            }
            let anchor = edge()
            session.capture("\(style)-\(placement)-photo")

            for _ in 0..<8 { session.key(24, .command) }
            await wait(1)
            await until { preview.debugState.contains("pixels=6000x4000") }
            check(preview.debugState.contains("pixels=6000x4000"), "zooming in reads the full image: \(preview.debugState)")
            session.key(29, .command)
            session.key(next)
            await wait(0.6)
            await until { preview.debugState.contains("formatted=true") && preview.debugState.contains("offset=0 ") }
            check(preview.debugState.contains("formatted=true") && preview.debugState.contains("offset=0 "), "Markdown from the start: \(preview.debugState)")
            check(edge() == anchor, "the side next to the panel stays put")
            session.capture("\(style)-\(placement)-markdown")
            session.key(next)
            await wait(0.8)
            await until { preview.debugState.contains("image 1600x16000") }
            check(preview.debugState.contains("image 1600x16000"), "long screenshot: \(preview.debugState)")
            session.capture("\(style)-\(placement)-tall")
            let before = preview.debugState
            session.key(121)
            await wait(0.2)
            await until { preview.debugState != before }
            check(preview.debugState != before, "Page Down scrolls")
            session.key(next)
            await wait(0.8)
            await until { preview.debugState.contains("text ") && preview.debugState.contains("textkit2=true") }
            check(preview.debugState.contains("text ") && preview.debugState.contains("textkit2=true"), "long text: \(preview.debugState)")
            session.capture("\(style)-\(placement)-long")
            session.key(next)
            await wait(0.5)
            await until { preview.debugState.contains("note.md") && preview.debugState.contains("formatted=true") }
            check(preview.debugState.contains("note.md") && preview.debugState.contains("formatted=true"), "Markdown file: \(preview.debugState)")
            session.key(36)
            await until { session.previewWindow?.isVisible == false }
            check(session.pasted.last?.kind == .file && !preview.isOpen && session.previewWindow?.isVisible == false, "Return pastes and closes both")
        }
    }

    /// 图片窗口贴着图片，没有大块留白；放大时窗口跟着变大，点住的地方不跑。
    fileprivate static func checkSizes(_ session: Session, _ images: [ClipboardRecord], short: ClipboardRecord) async {
        for style in [HistoryPanelStyle.clothesline, .cursor] {
            print("window size, \(style)")
            await session.show(style, .bottom)
            for record in images {
                session.preview.open(.init(item: .record(record), query: ""), from: style == .cursor ? .dropdown : .panel) {}
                await wait(0.6)
                guard let window = session.previewWindow, let view = descendants(RecordPreviewImageView.self, of: window.contentView!).last else {
                    check(false, "\(record.contentHash) is shown")
                    continue
                }
                let shown = view.documentVisibleRect.intersection(view.documentView!.frame)
                let filled = shown.width * shown.height * view.magnification * view.magnification / (window.frame.width * window.frame.height)
                check(filled > 0.97, "\(record.contentHash): \(Int(window.frame.width))x\(Int(window.frame.height)), image covers \(Int(filled * 100))%")
                session.preview.showControls(for: nil)
                await wait(0.3)
                session.capture("size-\(style)-\(record.contentHash)")
                let before = window.frame
                session.key(24, .command)
                session.key(24, .command)
                await wait(0.4)
                let zoomed = view.documentVisibleRect
                let isInside = view.documentView!.frame.insetBy(dx: -1, dy: -1).contains(zoomed)
                check(window.frame.width >= before.width && window.frame.height >= before.height && isInside, "zoomed to \(Int(window.frame.width))x\(Int(window.frame.height)), no gaps")
                session.capture("size-\(style)-\(record.contentHash)-zoomed")
                // 看清原图后缩回去：一步一帧，不能卡。
                for _ in 0..<6 { session.key(24, .command) }
                await wait(0.8)
                session.key(29, .command)
                var slowest = 0.0
                for _ in 0..<25 {
                    let tick = ProcessInfo.processInfo.systemUptime
                    await wait(0.01)
                    slowest = max(slowest, ProcessInfo.processInfo.systemUptime - tick - 0.01)
                }
                print(String(format: "  zooming out: longest main-thread stall %.0f ms", slowest * 1000))
                check(slowest < 0.1, "zooming stays smooth")
            }
            session.preview.open(.init(item: .record(short), query: ""), from: style == .cursor ? .dropdown : .panel) {}
            await wait(0.5)
            let size = session.previewWindow?.frame.size ?? .zero
            check(size.height < 100 && size.width < 400, "a short sentence gets a small window: \(size)")
            session.capture("size-\(style)-short")
            session.preview.close()
            await wait(0.3)
        }
    }

    /// 光标真的在搜索框里时按空格。面板打开时光标默认就在那里。
    fileprivate static func checkSpaceInSearch(_ session: Session) async {
        for style in [HistoryPanelStyle.clothesline, .cards, .cursor] {
            let next: UInt16 = style == .cursor ? 125 : 124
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
            func press(_ code: UInt16, _ text: String) async {
                if !session.key(code, [], text) { editor.insertText(text, replacementRange: editor.selectedRange()) }
                await wait(0.05)
            }
            await press(49, " ")
            await wait(0.4)
            check(session.preview.isOpen && editor.string.isEmpty, "empty search: space previews, nothing typed")
            await press(49, " ")
            check(!session.preview.isOpen && editor.string.isEmpty, "space closes it again")
            session.key(next)
            await press(49, " ")
            await wait(0.4)
            check(session.preview.isOpen && editor.string.isEmpty, "arrow, then space previews")
            session.key(53)

            await press(35, "P")
            await press(0, "a")
            await press(49, " ")
            check(!session.preview.isOpen && editor.string == "Pa ", "typing a query: space is typed (\"\(editor.string)\")")
            editor.insertText("Pa", replacementRange: NSRange(location: 0, length: 3))
            await wait(1)
            session.key(next)
            await press(49, " ")
            await wait(0.4)
            check(session.preview.isOpen && editor.string == "Pa", "query, arrow, then space previews: \(session.preview.debugState.prefix(60))")
            session.key(53)
            await press(0, "s")
            await press(49, " ")
            check(!session.preview.isOpen && editor.string == "Pas ", "typing again: space is typed (\"\(editor.string)\")")
            session.key(53)
            await wait(0.3)
        }
    }

    /// 鼠标停在卡片上点小眼睛：打开预览，不当作点卡片；再点一次关掉。
    fileprivate static func checkEyeButton(_ session: Session) async {
        for style in [HistoryPanelStyle.clothesline, .cards, .cursor] {
            print("eye button, \(style)")
            await session.show(style, .bottom)
            let cards = descendants(DragSourceNSView.self, of: session.window.contentView!).filter { $0.onPreview != nil }
                .sorted { style == .cursor ? $0.convert(NSPoint.zero, to: nil).y > $1.convert(NSPoint.zero, to: nil).y : $0.convert(NSPoint.zero, to: nil).x < $1.convert(NSPoint.zero, to: nil).x }
            guard cards.count > 2 else { return check(false, "cards are on screen") }
            let card = cards[1]
            card.onHoverChange(true)
            if style == .cursor {
                // 小面板的悬停由 SwiftUI 判断，照实给它一次鼠标移动。
                let event = NSEvent.mouseEvent(
                    with: .mouseMoved, location: card.convert(NSPoint(x: card.bounds.midX, y: card.bounds.midY), to: nil), modifierFlags: [],
                    timestamp: ProcessInfo.processInfo.systemUptime, windowNumber: session.window.windowNumber, context: nil, eventNumber: 0, clickCount: 0, pressure: 0
                )!
                for view in descendants(NSView.self, of: session.window.contentView!) where String(describing: type(of: view)).contains("HostingView") {
                    for area in view.trackingAreas { (area.owner as? NSResponder)?.mouseEntered(with: event) }
                    view.mouseMoved(with: event)
                }
                await wait(0.4)
            }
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
            let companion = style == .cursor ? session.dropdown.companionFrame?() : session.panel.companionFrame?()
            check(companion != nil && companion == session.previewWindow?.frame, "a click in the preview counts as inside the panel")
            if let window = session.previewWindow {
                let move = NSEvent.mouseEvent(
                    with: .mouseMoved, location: NSPoint(x: 40, y: window.frame.height / 2), modifierFlags: [], timestamp: 0,
                    windowNumber: window.windowNumber, context: nil, eventNumber: 0, clickCount: 0, pressure: 0
                )!
                window.mouseMoved(with: move)
                check(session.preview.model.showsControls, "moving the pointer shows the buttons")
                await wait(1.9)
                check(!session.preview.model.showsControls, "they go away when it rests")
            }
            click()
            await wait(0.3)
            check(!session.preview.isOpen, "the eye closes it again")
        }
    }

    /// 搜索以后打开长文，直接停在第一处匹配。
    fileprivate static func checkSearch(_ session: Session, _ long: ClipboardRecord) async {
        print("search")
        await session.show(.cards, .bottom)
        session.preview.open(.init(item: .record(long), query: "关键词"), from: .panel) {}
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

    /// PREVIEW_STYLE=cards|clothesline|cursor 只画一种形态，可以同时跑几份。按键检查也认它。
    fileprivate static func checkThemes(_ session: Session, _ state: AppState, _ records: [(String, ClipboardRecord)]) async {
        guard ProcessInfo.processInfo.environment["PREVIEW_SHOTS"] != nil else { return }
        let only = ProcessInfo.processInfo.environment["PREVIEW_STYLE"]
        for style in [HistoryPanelStyle.cards, .clothesline, .cursor] where only == nil || only == "\(style)" {
            for theme in ThemeStyle.allCases {
                state.updateSettings { $0.themeStyle = theme }
                await session.show(style, .bottom)
                for (name, record) in records {
                    session.preview.open(.init(item: .record(record), query: ""), from: style == .cursor ? .dropdown : .panel) {}
                    await wait(0.6)
                    session.preview.showControls(for: nil)
                    await wait(0.25)
                    session.capture("theme-\(theme)-\(style)-\(name)")
                }
                session.preview.close()
            }
        }
        state.updateSettings { $0.themeStyle = .standard }
    }

    // MARK: 设备栏

    /// 假设备，发送停在界面这一层，不会真的发出去。
    private static func device(_ index: Int, _ name: String, _ platform: SyncPlatform, isReady: Bool = true) -> SyncDeviceStatus {
        SyncDeviceStatus(id: "check-\(index)", name: name, color: index, platform: platform, connection: isReady ? .lan : .offline, direct: isReady ? .ready : .unknown)
    }

    private static func report(_ fraction: Double, _ phase: SyncDeliveryStatus.Phase = .running) {
        for delivery in OutgoingDeliveries.shared.byRecord.values {
            for token in delivery.unfinishedTokens {
                var status = SyncDeliveryStatus(id: token, deviceID: delivery.deviceID)
                (status.total, status.completed, status.phase) = (100, Int64(fraction * 100), phase)
                OutgoingDeliveries.shared.handle(status)
            }
        }
    }

    fileprivate static func checkDevices(_ session: Session, _ state: AppState) async {
        let bar = DeviceBar.shared
        let all = [device(1, "MacBook Air", .mac), device(2, "书房的台式机", .windows), device(3, "Mac mini", .mac, isReady: false)]
        var isChoosing: Bool { bar.debugState.contains("choosing=true") }
        func lit(_ index: Int) -> Bool { bar.debugState.contains("hovered=check-\(index) ") }
        func sent() -> [String] { Set(OutgoingDeliveries.shared.byRecord.values.filter { !$0.phase.isFinished }.map(\.deviceID)).sorted() }
        let only = ProcessInfo.processInfo.environment["PREVIEW_STYLE"]
        for style in [HistoryPanelStyle.cards, .clothesline, .cursor] where only == nil || only == "\(style)" {
            print("devices \(style)")
            let up: NSEvent.ModifierFlags = style == .cursor ? .command : []
            let next: UInt16 = style == .cursor ? 125 : 124
            SyncController.shared.debugDevices([])
            UserDefaults.standard.removeObject(forKey: "deviceBarLastDevice")
            await session.show(style, .bottom)
            // 收藏夹排在最前面，它不能发送，先走到记录上。
            for _ in 0..<2 { session.key(next); await wait(0.1) }
            session.key(126, up)
            check(!isChoosing, "without devices the key keeps its old job")
            SyncController.shared.debugDevices(all)
            for _ in 0..<2 { session.key(next); await wait(0.1) }
            session.key(126, up, isRepeat: true)
            check(!isChoosing, "a held key does not open it")
            session.key(next)
            await wait(0.2)
            if style == .cursor {
                session.key(126)
                check(!isChoosing, "plain up still selects the row above")
                await wait(0.2)
            }
            check(session.key(126, up) && isChoosing && lit(1), "opens on the first device: \(bar.debugState)")
            session.key(126, up, isRepeat: true)
            check(isChoosing, "holding the key keeps it open")
            await wait(0.5)
            session.key(124)
            check(lit(2), "right moves on")
            session.key(124)
            check(lit(2), "an offline device is skipped")
            session.key(20, [], "3")
            check(isChoosing && bar.debugState.contains("refused=check-3") && sent().isEmpty, "its number is refused")
            session.key(53)
            check(!isChoosing && session.isPanelVisible, "Esc only closes the device bar")
            await wait(0.4)
            session.key(126, .command)
            check(isChoosing, "command-up opens it everywhere")
            check(!session.key(0, [], "a") && !isChoosing, "typing closes it and goes on to the search box")
            await wait(0.4)
            session.key(126, up)
            session.key(124)
            await wait(0.4)
            let pasted = session.pasted.count
            check(session.key(36) && sent() == ["check-2"] && session.pasted.count == pasted, "return sends and does not paste: \(sent())")
            await wait(0.7)
            report(0.4)
            await wait(0.3)
            report(1, .delivered)
            await wait(0.4)
            check(bar.debugState.contains("result=delivered"), "delivered")
            await wait(1.8)
            check(session.isPanelVisible && bar.debugPanel?.isVisible == false, "the toolbar comes back, the panel stays")
            session.key(126, up)
            check(lit(2), "remembers the last device")
            session.key(18, [], "1")
            check(sent() == ["check-1"], "a number sends right away")
            report(1, .delivered)
            await wait(2)

            // 刚好没有一台能收：不亮，上线以后自己亮起来。
            SyncController.shared.debugDevices([device(1, "MacBook Air", .mac, isReady: false)])
            session.key(126, up)
            check(isChoosing && bar.debugState.contains("hovered=-"), "nothing lights up when nobody can receive")
            session.key(36)
            check(isChoosing && sent().isEmpty, "return does not send")
            SyncController.shared.debugDevices([device(1, "MacBook Air", .mac)])
            await wait(0.1)
            check(lit(1), "a device that comes online lights up")
            if let window = bar.debugPanel, let point = bar.debugPoint(0) {
                await wait(0.4)
                let location = window.convertPoint(fromScreen: point)
                let click = NSEvent.mouseEvent(
                    with: .leftMouseDown, location: location, modifierFlags: [], timestamp: 0,
                    windowNumber: window.windowNumber, context: nil, eventNumber: 0, clickCount: 1, pressure: 1
                )!
                window.contentView?.hitTest(location)?.mouseDown(with: click)
                check(sent() == ["check-1"], "a click sends too")
                report(1, .delivered)
                await wait(2)
            }
            session.key(126, up)
            check(isChoosing, "opens again")
            session.panel.hide(animated: false)
            session.dropdown.hide(animated: false)
            await wait(0.4)
            check(!isChoosing && bar.debugPanel?.isVisible == false, "hiding the panel closes it")
        }
        for style in [HistoryPanelStyle.cards, .clothesline, .cursor] where only == nil || only == "\(style)" {
            await captureDeviceThemes(session, state, style, all)
        }
        SyncController.shared.debugDevices([])
    }

    /// 每个主题一组：挑设备、发送中、送到、没送到。
    private static func captureDeviceThemes(_ session: Session, _ state: AppState, _ style: HistoryPanelStyle, _ all: [SyncDeviceStatus]) async {
        guard ProcessInfo.processInfo.environment["PREVIEW_SHOTS"] != nil else { return }
        let up: NSEvent.ModifierFlags = style == .cursor ? .command : []
        for theme in ThemeStyle.allCases {
            state.updateSettings { $0.themeStyle = theme }
            for devices in style == .cursor ? [all, Array(all.prefix(2))] : [all] {
                SyncController.shared.debugDevices(devices)
                await session.show(style, .bottom)
                let name = "devices-\(theme)-\(style)\(devices.count)"
                for _ in 0..<2 { session.key(style == .cursor ? 125 : 124); await wait(0.1) }
                session.key(126, up)
                await wait(0.6)
                session.captureDevices(name + "-1choose")
                session.key(18, [], "1")
                await wait(0.8)
                report(0.4)
                await wait(0.4)
                session.captureDevices(name + "-2sending")
                report(1, .delivered)
                await wait(0.5)
                session.captureDevices(name + "-3delivered")
                await wait(1.6)
                session.key(126, up)
                await wait(0.3)
                session.key(18, [], "1")
                await wait(0.5)
                report(0.4, .failed(.closed))
                await wait(0.5)
                session.captureDevices(name + "-4failed")
            }
        }
        state.updateSettings { $0.themeStyle = .standard }
    }

    // MARK: 内存

    private static func writeLargePNG(_ url: URL, width: Int, height: Int, hue: CGFloat) {
        let bytes = PagedBytes(zeroedCount: width * height * 4)
        bytes.withUnsafeMutableBytes { raw in
            guard let base = raw.baseAddress,
                  let context = CGContext(
                      data: base, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4,
                      space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: PagedBitmap.bitmapInfo.rawValue
                  ) else { return }
            context.setFillColor(NSColor(hue: hue, saturation: 0.3, brightness: 0.92, alpha: 1).cgColor)
            context.fill(CGRect(x: 0, y: 0, width: width, height: height))
            let step = max(width, height) / 48
            for index in 0..<450 {
                context.setFillColor(NSColor(hue: CGFloat((index * 53) % 100) / 100, saturation: 0.55, brightness: 0.85, alpha: 0.5).cgColor)
                context.fillEllipse(in: CGRect(x: (index * 7919) % width, y: (index * 104_729) % height, width: step, height: step))
            }
        }
        let bitmap = PagedBitmap(bytes: bytes, width: width, height: height, bytesPerRow: width * 4, colorSpaceName: CGColorSpace.sRGB)
        let destination = CGImageDestinationCreateWithURL(url as CFURL, "public.png" as CFString, 1, nil)!
        CGImageDestinationAddImage(destination, bitmap.makeCGImage()!, nil)
        precondition(CGImageDestinationFinalize(destination))
    }

    fileprivate static func checkMemory(_ session: Session) async {
        print("50 photos + full-res zoomed PNG/JPEG reclaim")
        await session.show(.cards, .bottom)
        // 先走一遍，让卡片缩略图和界面缓存都到位，之后的变化才是预览带来的。
        for _ in 0..<60 { session.key(124); await wait(0.12) }
        for _ in 0..<60 { session.key(123); await wait(0.01) }
        await wait(1)
        for _ in 0..<2 { session.key(16, .command); await wait(0.6); session.key(53); await wait(0.4) }
        // 准备 3 张 4K 大分辨率 PNG + 1 张 2400 万像素 JPEG + 1 张 1600x16000 长图，专门覆盖全分辨率解码与放大瓦片渲染路径。
        let largeSamples: [(record: ClipboardRecord, width: Int, height: Int)] = (0..<3).map { index in
            let width = 4096 - index * 4, height = 2304
            let url = AppPaths.imagesDirectory.appendingPathComponent("memory-large-\(index).png")
            writeLargePNG(url, width: width, height: height, hue: CGFloat(index) / 3)
            let now = Date()
            let record = ClipboardRecord(
                kind: .image, preview: "memory-large-\(index)", text: nil, imagePath: url.path,
                sourceApplicationName: "Finder", sourceApplicationBundleIdentifier: "com.apple.finder",
                contentHash: "memory-large-\(index)", createdAt: now, lastUsedAt: now
            )
            return (record, width, height)
        } + [
            (
                ClipboardRecord(
                    kind: .image, preview: "memory-jpeg-0", text: nil,
                    imagePath: AppPaths.imagesDirectory.appendingPathComponent("big-0.jpg").path,
                    sourceApplicationName: "Finder", sourceApplicationBundleIdentifier: "com.apple.finder",
                    contentHash: "memory-jpeg-0", createdAt: Date(), lastUsedAt: Date()
                ), 6000, 4000
            ),
            (
                ClipboardRecord(
                    kind: .image, preview: "memory-tall", text: nil,
                    imagePath: AppPaths.imagesDirectory.appendingPathComponent("tall.jpg").path,
                    sourceApplicationName: "Finder", sourceApplicationBundleIdentifier: "com.apple.finder",
                    contentHash: "memory-tall", createdAt: Date(), lastUsedAt: Date()
                ), 1600, 16_000
            )
        ]
        _ = malloc_zone_pressure_relief(nil, 0)
        await wait(0.3)
        let before = memoryMB()

        // 1. 连续快切 50 张 2400 万像素大图，检查流畅度与峰值。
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
        await wait(0.5)

        // 2. 两轮全分辨率放大压测（大 PNG + 大 JPEG + 超长截图），每轮关闭后等静置销毁并测量是否持续累积。
        func runZoomRound(_ label: String) async -> Double {
            for sample in largeSamples {
                let sizeToken = "image \(sample.width)x\(sample.height)"
                let expectedPixels = "pixels=\(sample.width)x\(sample.height)"
                session.preview.open(.init(item: .record(sample.record), query: ""), from: .panel) {}
                await until { session.preview.debugState.contains(sizeToken) && !session.preview.debugState.contains("decoded=0.000") }
                await wait(0.25)
                for _ in 0..<8 { session.key(24, .command) }
                await wait(0.6)
                await until { session.preview.debugState.contains(expectedPixels) }
                check(session.preview.debugState.contains(expectedPixels), "\(label) full detail \(sample.record.contentHash): \(session.preview.debugState)")
                peak = max(peak, memoryMB())
            }
            session.key(53)
            // 等待 3 秒静置销毁窗口 + 表面回收 + malloc 压力释放。
            await wait(3.8)
            _ = malloc_zone_pressure_relief(nil, 0)
            await wait(0.3)
            return memoryMB()
        }

        let afterRound1 = await runZoomRound("round1")
        check(session.previewWindow == nil, "idle preview window is torn down even while panel stays visible")
        let afterRound2 = await runZoomRound("round2")
        check(session.previewWindow == nil, "idle preview window is torn down after round2")

        session.panel.hide(animated: false)
        ImagePreviewCache.clear()
        await wait(0.5)
        _ = malloc_zone_pressure_relief(nil, 0)
        await wait(0.3)
        let afterHide = memoryMB()

        print(String(
            format: "  before %.0f MB, peak %.0f MB, round1 %.0f MB, round2 %.0f MB, hidden %.0f MB, longest main-thread stall %.0f ms",
            before, peak, afterRound1, afterRound2, afterHide, slowest * 1000
        ))
        check(afterRound1 - before < 30, "memory returns to where it was after round1")
        check(afterRound2 - afterRound1 < 15, "repeated full-res PNG/JPEG zoom does not accumulate memory")
        check(afterHide - before < 30, "hidden panel memory stays near baseline")
    }
}
