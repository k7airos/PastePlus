import PastePlusCore
import PastePlusSync
import SwiftUI

/// 设备栏现在是什么样子。
@MainActor
final class DeviceBarModel: ObservableObject {
    struct Chip: Identifiable, Equatable {
        let id: String
        var name: String
        var platform: SyncPlatform
        /// 不能发过去的原因。能发时为空。
        var obstacle: String?
        /// 在窗口里的位置，原点在左上角。
        let frame: CGRect

        @MainActor
        init(_ device: SyncDeviceStatus, frame: PanelScreenFrame) {
            id = device.id
            name = SyncDeviceDirectory.shared.name(ofDevice: device.id)
            platform = device.platform
            obstacle = device.deliveryObstacle
            self.frame = CGRect(x: frame.x, y: frame.y, width: frame.width, height: frame.height)
        }

        @MainActor
        mutating func refresh(_ device: SyncDeviceStatus) {
            name = SyncDeviceDirectory.shared.name(ofDevice: device.id)
            obstacle = device.deliveryObstacle
        }
    }

    @Published fileprivate(set) var chips: [Chip] = []
    @Published var isShown = false
    @Published var hovered: String?
    /// 刚在它上面松了手，但它现在收不到。
    @Published var refused: String?
    /// 每加一，被拒绝或没送到的那台设备就摇一摇。
    @Published var refusals = 0
    @Published var delivery: OutgoingDelivery?
    /// 卡片已经进了图标，开始走进度。
    @Published var hasLanded = false
    @Published var result: OutgoingDelivery.Phase?
    private(set) var layout = DeviceBarLayout.strip(ideals: [], available: 0, chipHeight: 0)
    private(set) var count = 1
    /// 晾衣架后面就是别的应用，要有自己的底板才看得清。
    private(set) var hasBackdrop = false
    /// 用键盘打开的：提示写按键，设备上标数字。
    private(set) var isKeyboard = false

    /// 每台现在能不能收。
    var ready: [Bool] { chips.map { $0.obstacle == nil } }
    /// 按数字能直接选的有几台。
    var numbered: Int { min(chips.count, 9) }

    /// 亮着的那一台：正在发的，或者停在上面、选中的。收不到的不亮。
    var lit: Chip? {
        let id = delivery?.deviceID ?? hovered
        return chips.first { $0.id == id && (delivery != nil || $0.obstacle == nil) }
    }

    func reset(to chips: [Chip], layout: DeviceBarLayout, count: Int, hasBackdrop: Bool, isKeyboard: Bool) {
        (self.layout, self.count, self.hasBackdrop, self.isKeyboard) = (layout, count, hasBackdrop, isKeyboard)
        (isShown, hovered, refused, delivery, hasLanded, result) = (false, nil, nil, nil, false, nil)
        self.chips = chips
    }

    /// 只更新能不能发，位置不变：正要松手时设备不能跑开。
    func refresh(_ devices: [SyncDeviceStatus]) {
        let known = Dictionary(devices.map { ($0.id, $0) }, uniquingKeysWith: { first, _ in first })
        var updated = chips
        for index in updated.indices { known[updated[index].id].map { updated[index].refresh($0) } }
        if updated != chips { chips = updated }
    }

    // MARK: - 尺寸

    static func iconSize(_ style: DeviceBarLayout.Style) -> CGFloat { style == .shared ? 28 : 26 }

    static func icon(in chip: CGRect, style: DeviceBarLayout.Style) -> CGRect {
        let size = iconSize(style)
        return switch style {
        case .strip: CGRect(x: chip.minX + 7, y: chip.midY - size / 2, width: size, height: size)
        case .shared: CGRect(x: chip.minX + 9, y: chip.midY - size / 2, width: size, height: size)
        case .tiles: CGRect(x: chip.midX - size / 2, y: chip.minY + 6, width: size, height: size)
        }
    }

    /// 完整写出名字和每一步的提示需要的宽度。拖拽途中宽度不变，设备不会挪位置。
    static func idealWidth(_ device: SyncDeviceStatus, count: Int, isKeyboard: Bool) -> Double {
        let hints = device.deliveryObstacle.map { [$0] }
            ?? [restHint(isKeyboard), litHint(count, isKeyboard), L("正在发送 100%", "Sending 100%")]
        let name = (SyncDeviceDirectory.shared.name(ofDevice: device.id) as NSString)
            .size(withAttributes: [.font: NSFont.systemFont(ofSize: 12, weight: .semibold)]).width
        let widths = hints.map { ($0 as NSString).size(withAttributes: [.font: NSFont.systemFont(ofSize: 10, weight: .medium)]).width }
        return Double(max(name, widths.max() ?? 0).rounded(.up)) + 7 + 26 + 9 + 14 + (isKeyboard ? 14 : 0)
    }

    static func restHint(_ isKeyboard: Bool) -> String { isKeyboard ? L("可以发送", "Ready") : L("拖到这里发送", "Drop here to send") }

    static func litHint(_ count: Int, _ isKeyboard: Bool) -> String {
        switch (isKeyboard, count > 1) {
        case (true, true): L("回车发送 \(count) 条", "Return to send \(count)")
        case (true, false): L("回车发送", "Return to send")
        case (false, true): L("松手发送 \(count) 条", "Release to send \(count)")
        case (false, false): L("松手发送", "Release to send")
        }
    }
}

struct DeviceBarView: View {
    @ObservedObject var model: DeviceBarModel

    @ObservedObject private var theme = PanelThemeController.shared
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        let _ = theme.revision
        ZStack(alignment: .topLeading) {
            backdrop
            DeviceBarHighlight(model: model)
            ForEach(Array(model.chips.enumerated()), id: \.element.id) { index, chip in
                DeviceBarChip(model: model, chip: chip, number: model.isKeyboard && model.chips.count > 1 && index < model.numbered ? index + 1 : nil)
                    .frame(width: chip.frame.width, height: chip.frame.height)
                    .offset(x: chip.frame.minX, y: chip.frame.minY + (model.isShown || reduceMotion ? 0 : 8))
                    .opacity(model.isShown ? 1 : 0)
                    // 一个接一个出现，一起离开。
                    .animation(
                        !model.isShown ? .easeIn(duration: 0.16)
                            : reduceMotion ? .easeOut(duration: 0.15) : .spring(response: 0.34, dampingFraction: 0.74).delay(Double(index) * 0.05),
                        value: model.isShown
                    )
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .accessibilityElement(children: .contain)
        .accessibilityLabel(L("可以发送到的设备", "Devices to send to"))
    }

    /// 所有设备共用一块底，设备自己不再画框。盖在面板上时没有描边，悬在别的应用上面时才要。
    @ViewBuilder
    private var backdrop: some View {
        if let first = model.chips.first, let last = model.chips.last {
            let area = first.frame.union(last.frame).insetBy(dx: -4, dy: -4)
            let shape = PanelChromeShape(role: .panel, corner: PanelDesign.controlCorner + 4)
            shape
                .fill(ViewportBackdropColor.solid(PanelDesign.bgElevated))
                .overlay { if !model.hasBackdrop { shape.fill(PanelDesign.bgHover) } }
                .overlay { if model.hasBackdrop { shape.strokeBorder(PanelDesign.hairline, lineWidth: 1) } }
                .shadow(
                    color: model.hasBackdrop && !PanelDesign.isBrutal ? PanelDesign.elevatedShadow : .clear, radius: PanelDesign.usesHardShadow ? 0 : 6, y: 2
                )
                .frame(width: area.width, height: area.height)
                .offset(x: area.minX, y: area.minY)
                .opacity(model.isShown ? 1 : 0)
                .animation(.easeOut(duration: 0.16), value: model.isShown)
        }
    }
}

/// 整排只有一块高亮，从一台滑到另一台。
///
/// 挑设备时描边，和选中的卡片同一个样子；发出去以后描边收掉，只留一层淡底，
/// 让图标外的进度圈和最后的对勾成为唯一亮着的东西。
private struct DeviceBarHighlight: View {
    @ObservedObject var model: DeviceBarModel

    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        let chip = model.lit
        let isChoosing = model.delivery == nil
        let shape = PanelChromeShape(role: .control, corner: PanelDesign.controlCorner)
        ZStack(alignment: .topLeading) {
            if let chip {
                shape
                    .fill(tint.opacity(isChoosing ? 0.14 : 0.10))
                    .overlay { shape.strokeBorder(PanelDesign.accent, lineWidth: PanelDesign.selectionBorderWidth).opacity(isChoosing ? 1 : 0) }
                    .frame(width: chip.frame.width, height: chip.frame.height)
                    .offset(x: chip.frame.minX, y: chip.frame.minY)
                    .transition(.opacity)
            }
        }
        .opacity(model.isShown ? 1 : 0)
        .animation(reduceMotion ? nil : .spring(response: 0.26, dampingFraction: 0.86), value: chip?.id)
        .animation(.easeOut(duration: 0.18), value: isChoosing)
        .animation(.easeOut(duration: 0.2), value: model.result)
        .animation(.easeOut(duration: 0.16), value: model.isShown)
        .accessibilityHidden(true)
    }

    private var tint: Color {
        switch model.result {
        case .delivered: PanelDesign.success
        case .failed: PanelDesign.danger
        default: PanelDesign.accent
        }
    }
}

private struct DeviceBarChip: View {
    @ObservedObject var model: DeviceBarModel
    let chip: DeviceBarModel.Chip
    let number: Int?

    var body: some View {
        let isTarget = model.delivery?.deviceID == chip.id
        DeviceBarChipContent(
            chip: chip, style: model.layout.style, count: model.count, number: model.delivery == nil ? number : nil, isKeyboard: model.isKeyboard,
            isHovered: model.hovered == chip.id, isRefused: model.refused == chip.id,
            delivery: isTarget ? model.delivery : nil, hasLanded: isTarget && model.hasLanded, result: isTarget ? model.result : nil
        )
        .modifier(DeviceBarShake(trigger: isTarget || model.refused == chip.id ? model.refusals : 0))
        // 松手以后，只剩收到的那台是亮的。
        .opacity(model.delivery != nil && !isTarget ? 0.35 : 1)
        .animation(.easeOut(duration: 0.18), value: model.delivery != nil)
    }
}

private struct DeviceBarChipContent: View {
    let chip: DeviceBarModel.Chip
    let style: DeviceBarLayout.Style
    let count: Int
    let number: Int?
    let isKeyboard: Bool
    let isHovered: Bool
    let isRefused: Bool
    let delivery: OutgoingDelivery?
    let hasLanded: Bool
    let result: OutgoingDelivery.Phase?

    @ObservedObject private var directory = SyncDeviceDirectory.shared
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        content(directory.color(ofDevice: chip.id))
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .overlay(alignment: style == .tiles ? .topLeading : .trailing) {
                if let number {
                    // 只写数字，不再套一个键帽框。
                    Text("\(number)")
                        .font(.system(size: 10, weight: .medium, design: .monospaced))
                        .foregroundStyle(isHovered ? PanelDesign.textPrimary : PanelDesign.textMuted)
                        .padding(style == .tiles ? EdgeInsets(top: 5, leading: 7, bottom: 0, trailing: 0) : EdgeInsets(top: 0, leading: 0, bottom: 0, trailing: 9))
                        .opacity(chip.obstacle == nil ? 1 : 0)
                }
            }
            .animation(.easeOut(duration: 0.2), value: result)
            .animation(.easeOut(duration: 0.2), value: chip)
            .accessibilityElement(children: .ignore)
            .accessibilityLabel("\(chip.name)\(L("，", ", "))\(chip.obstacle ?? L("可以发送", "ready"))")
            .accessibilityAddTraits(isHovered ? .isSelected : [])
    }

    private var isFailed: Bool { if case .failed = result { true } else { false } }

    @ViewBuilder
    private func content(_ color: Color) -> some View {
        switch style {
        case .strip, .shared:
            HStack(spacing: 9) {
                icon(color)
                VStack(alignment: .leading, spacing: 1) { labels }.frame(maxWidth: .infinity, alignment: .leading)
            }
            .padding(.leading, style == .strip ? 7 : 9)
            .padding(.trailing, number == nil ? 8 : 22)
        case .tiles:
            VStack(spacing: 2) {
                icon(color).padding(.top, 6)
                VStack(spacing: 0) { labels }.padding(.horizontal, 4)
                Spacer(minLength: 0)
            }
        }
    }

    private func icon(_ color: Color) -> some View {
        DeviceBarIcon(
            platform: chip.platform, color: color, size: DeviceBarModel.iconSize(style),
            isReady: chip.obstacle == nil, delivery: delivery, hasLanded: hasLanded, result: result
        )
    }

    @ViewBuilder
    private var labels: some View {
        Text(chip.name)
            .font(.system(size: style == .tiles ? 11 : 12, weight: .semibold))
            .foregroundStyle(chip.obstacle == nil || delivery != nil ? PanelDesign.textPrimary : PanelDesign.textMuted)
            .lineLimit(1)
            .truncationMode(.middle)
        ZStack(alignment: style == .tiles ? .center : .leading) {
            if let delivery, result == nil {
                DeviceBarProgressText(delivery: delivery, isTile: style == .tiles)
            } else {
                Text(hint)
                    .font(.system(size: 10, weight: .medium))
                    .foregroundStyle(hintColor)
                    .lineLimit(1)
                    .id(hint)
                    .transition(.opacity)
            }
        }
    }

    private var hint: String {
        switch result {
        case .delivered: return L("已送到", "Delivered")
        case .cancelled: return L("已取消", "Cancelled")
        case let .failed(reason): return style == .tiles ? L("没有送到", "Not delivered") : reason // 叹号已经说了没送到，地方留给原因。
        case .sending, .waiting, .paused, nil: break
        }
        if let obstacle = chip.obstacle { return obstacle }
        if style == .tiles, !isKeyboard { return isHovered ? L("松手发送", "Release") : L("拖到这里", "Drop here") }
        if style == .tiles, isHovered { return L("回车发送", "Return") }
        return isHovered ? DeviceBarModel.litHint(count, isKeyboard) : DeviceBarModel.restHint(isKeyboard)
    }

    private var hintColor: Color {
        if isFailed { return PanelDesign.danger }
        if result == .delivered { return PanelDesign.success }
        if isRefused { return PanelDesign.warning }
        // 设备色不保证对比度，悬停只提亮文字。
        return isHovered && chip.obstacle == nil ? PanelDesign.textPrimary : PanelDesign.textMuted
    }
}

/// 「正在发送 35%」。进度变得很勤，单独一小块重绘。
private struct DeviceBarProgressText: View {
    @ObservedObject var delivery: OutgoingDelivery
    let isTile: Bool

    var body: some View {
        Text(text)
            .font(.system(size: 10, weight: .medium))
            .monospacedDigit()
            .foregroundStyle(PanelDesign.textMuted)
            .lineLimit(1)
    }

    private var text: String {
        if delivery.phase == .waiting { return L("等它连上…", "Waiting…") }
        if delivery.phase == .paused { return L("等流量恢复", "Waiting for data") }
        let percent = delivery.percent
        return isTile ? percent ?? L("发送中", "Sending") : [L("正在发送", "Sending"), percent].compactMap(\.self).joined(separator: " ")
    }
}

/// 设备的图标。卡片飞进来以后，外面的一圈是进度，送到了变成勾。
private struct DeviceBarIcon: View {
    let platform: SyncPlatform
    let color: Color
    let size: CGFloat
    let isReady: Bool
    let delivery: OutgoingDelivery?
    let hasLanded: Bool
    let result: OutgoingDelivery.Phase?

    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        ZStack {
            switch result {
            case .delivered:
                symbol("checkmark", PanelDesign.success, solidForeground: PanelDesign.successForeground)
            case .failed:
                symbol("exclamationmark", PanelDesign.dangerFill, solidForeground: PanelDesign.dangerForeground)
            default:
                symbol(platform == .mac ? "laptopcomputer" : "desktopcomputer", color)
                    .saturation(isReady || delivery != nil ? 1 : 0.2)
                    .opacity(isReady || delivery != nil ? 1 : 0.6)
                    // 卡片进来的一瞬间，图标被顶一下。
                    .keyframeAnimator(initialValue: 1.0, trigger: hasLanded) { view, scale in
                        view.scaleEffect(scale)
                    } keyframes: { _ in
                        KeyframeTrack {
                            LinearKeyframe(1, duration: 0.01)
                            SpringKeyframe(hasLanded && !reduceMotion ? 1.16 : 1, duration: 0.1)
                            SpringKeyframe(1, duration: 0.24)
                        }
                    }
            }
        }
        .animation(reduceMotion ? .easeOut(duration: 0.15) : .spring(response: 0.3, dampingFraction: 0.6), value: result)
        .overlay {
            // 有了结果就收掉：对勾和叹号自己是实底的，外面再套一圈就乱了。
            if let delivery, hasLanded, result == nil {
                DeviceBarRing(delivery: delivery, color: color, corner: size * 0.29).padding(-3.5)
            }
        }
        .animation(.easeOut(duration: 0.18), value: result)
        .overlay { SyncRipple(color: color, corner: size * 0.29, scale: 1.6, trigger: hasLanded ? 1 : 0, isEnabled: hasLanded) }
        .frame(width: size, height: size)
    }

    /// 给了前景色就画实底结果徽标，否则画浅色设备图标。都没有描边。
    private func symbol(_ name: String, _ color: Color, solidForeground: Color? = nil) -> some View {
        Image(appSymbol: name, pointSize: (size * (solidForeground == nil ? 0.45 : 0.5)).rounded())
            .foregroundStyle(solidForeground ?? color)
            .frame(width: size, height: size)
            .background(PanelChromeShape(role: .control, corner: size * 0.29).fill(solidForeground == nil ? color.opacity(0.18) : color))
            .transition(reduceMotion ? .opacity : .scale(scale: 0.5).combined(with: .opacity))
    }
}

private struct DeviceBarRing: View {
    @ObservedObject var delivery: OutgoingDelivery
    let color: Color
    let corner: CGFloat

    var body: some View {
        // 方角的主题里图标是方的，进度圈跟着方。
        let shape = DeviceBarRingShape(corner: PanelDesign.isBrutal || PanelDesign.usesHardShadow ? 0 : corner + 3.5)
        // 一开始就有一小段，看得出已经在走。
        let progress = delivery.phase == .delivered ? 1 : max(0.07, delivery.fraction)
        ZStack {
            shape.stroke(color.opacity(0.2), lineWidth: 2)
            shape.trim(from: 0, to: progress)
                .stroke(color.opacity(delivery.phase == .waiting || delivery.phase == .paused ? 0.4 : 1), style: StrokeStyle(lineWidth: 2, lineCap: .round))
                .animation(.easeOut(duration: 0.24), value: progress)
        }
        .transition(.opacity)
    }
}

/// 从正上方开始、顺时针走一圈的圆角方框。
private struct DeviceBarRingShape: Shape {
    let corner: CGFloat

    func path(in rect: CGRect) -> Path {
        let radius = min(corner, rect.width / 2, rect.height / 2)
        var path = Path()
        path.move(to: CGPoint(x: rect.midX, y: rect.minY))
        path.addArc(tangent1End: CGPoint(x: rect.maxX, y: rect.minY), tangent2End: CGPoint(x: rect.maxX, y: rect.midY), radius: radius)
        path.addArc(tangent1End: CGPoint(x: rect.maxX, y: rect.maxY), tangent2End: CGPoint(x: rect.midX, y: rect.maxY), radius: radius)
        path.addArc(tangent1End: CGPoint(x: rect.minX, y: rect.maxY), tangent2End: CGPoint(x: rect.minX, y: rect.midY), radius: radius)
        path.addArc(tangent1End: CGPoint(x: rect.minX, y: rect.minY), tangent2End: CGPoint(x: rect.midX, y: rect.minY), radius: radius)
        path.closeSubpath()
        return path
    }
}

/// 不行的时候摇一摇。
private struct DeviceBarShake: ViewModifier {
    let trigger: Int

    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    func body(content: Content) -> some View {
        content.keyframeAnimator(initialValue: 0.0, trigger: trigger) { view, x in
            view.offset(x: x)
        } keyframes: { _ in
            KeyframeTrack {
                let amount = reduceMotion || trigger == 0 ? 0.0 : 1.0
                LinearKeyframe(-6 * amount, duration: 0.06)
                LinearKeyframe(6 * amount, duration: 0.08)
                LinearKeyframe(-4 * amount, duration: 0.07)
                LinearKeyframe(3 * amount, duration: 0.07)
                LinearKeyframe(0, duration: 0.06)
            }
        }
    }
}
