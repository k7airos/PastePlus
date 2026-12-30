import Foundation

/// 「设备栏」的排布：拖起卡片时，面板的工具栏让出位置，显示可以发送到的设备。
///
/// 坐标原点在设备栏窗口的左上角，向下为正。窗口比设备大一圈，靠近时的放大和阴影不会被裁掉。
public struct DeviceBarLayout: Equatable, Sendable {
    public enum Style: Equatable, Sendable {
        /// 宽面板：一行，宽度跟着名字走。
        case strip
        /// 320 点宽的小面板：一行平分，图标在左、文字在右。
        case shared
        /// 小面板里有三四台设备：图标在上、文字在下。
        case tiles
    }

    public static let bleed: Double = 14
    public static let spacing: Double = 8
    public static let minimumChipWidth: Double = 112
    public static let maximumChipWidth: Double = 216
    public static let maximumSharedChips = 4
    /// 光标离设备这么近就算停在它上面，两台设备之间没有够不着的缝。
    public static let reach: Double = 8

    public let style: Style
    public let width: Double
    public let height: Double
    public let chips: [PanelScreenFrame]

    /// 宽面板的一行。
    /// - Parameters:
    ///   - ideals: 每台设备完整写出名字需要的宽度。
    ///   - available: 工具栏的宽度。
    ///   - chipHeight: 每台设备的高度。
    /// - Returns: 放不下时先变窄，再放不下就省去排在后面的。
    public static func strip(ideals: [Double], available: Double, chipHeight: Double) -> DeviceBarLayout {
        let room = max(minimumChipWidth, available - 2 * spacing)
        let fitting = max(1, Int((room + spacing) / (minimumChipWidth + spacing)))
        var widths = ideals.prefix(fitting).map { min(max($0, minimumChipWidth), maximumChipWidth) }
        let gaps = Double(max(0, widths.count - 1)) * spacing
        let excess = widths.reduce(0, +) + gaps - room
        if excess > 0 {
            // 从最宽的开始收窄，短名字不受影响。
            var limit = maximumChipWidth
            while widths.map({ min($0, limit) }).reduce(0, +) + gaps > room, limit > minimumChipWidth { limit -= 1 }
            widths = widths.map { min($0, limit) }
        }
        var x = bleed
        let chips = widths.map { width in
            defer { x += width + spacing }
            return PanelScreenFrame(x: x, y: bleed, width: width, height: chipHeight)
        }
        return DeviceBarLayout(
            style: .strip, width: widths.reduce(0, +) + gaps + 2 * bleed, height: chipHeight + 2 * bleed, chips: chips
        )
    }

    /// 小面板的一行，平分整个宽度。
    public static func shared(count: Int, width: Double, height: Double) -> DeviceBarLayout {
        let count = min(max(count, 0), maximumSharedChips)
        let style: Style = count > 2 ? .tiles : .shared
        let gap = 6.0
        let chipHeight = min(height - 2 * gap, style == .tiles ? 62 : 46)
        let chipWidth = (width - 2 * spacing - gap * Double(max(0, count - 1))) / Double(max(count, 1))
        let chips = (0..<count).map { index in
            PanelScreenFrame(
                x: bleed + spacing + Double(index) * (chipWidth + gap), y: bleed + (height - chipHeight) / 2, width: chipWidth, height: chipHeight
            )
        }
        return DeviceBarLayout(style: style, width: width + 2 * bleed, height: height + 2 * bleed, chips: chips)
    }

    /// 光标停在第几台设备上。
    public func chip(at point: PanelPoint) -> Int? {
        let distances = chips.map { chip in
            let dx = max(chip.x - point.x, 0, point.x - chip.maxX)
            let dy = max(chip.y - point.y, 0, point.y - chip.maxY)
            return (dx * dx + dy * dy).squareRoot()
        }
        guard let nearest = distances.indices.min(by: { distances[$0] < distances[$1] }), distances[nearest] <= Self.reach else { return nil }
        return nearest
    }
}

/// 用键盘发送：打开设备栏、挑一台、发出去。
public enum DeviceBarKeys {
    public enum Action: Equatable, Sendable {
        case previous, next
        /// 发给亮着的那台。
        case send
        /// 直接发给第几台，从 0 数起。
        case sendTo(Int)
        case close
        /// 打开设备栏的那个键还没松开，或者又按了一次。
        case ignore
        /// 不归设备栏管：收起它，按键照常交给面板。
        case leave
    }

    /// 主键盘上 1 到 9 的键码。
    private static let numberRow: [UInt16] = [18, 19, 20, 21, 23, 22, 26, 28, 25]

    /// 是不是打开设备栏的键。
    /// - Parameter takesPlainUp: 卡片横着排的面板里，上键正好指向设备栏；竖着排的列表要用它选上一条，只认 ⌘↑。
    public static func opens(keyCode: UInt16, modifiers: RecordPreviewKeys.Modifiers, takesPlainUp: Bool) -> Bool {
        keyCode == 126 && (modifiers == .command || takesPlainUp && modifiers.isEmpty)
    }

    /// 设备栏开着时，一个键做什么。
    /// - Parameter characters: 这个键打出来的字，小键盘的数字按它认。
    public static func action(keyCode: UInt16, modifiers: RecordPreviewKeys.Modifiers, characters: String?, count: Int) -> Action {
        if keyCode == 126, modifiers.isEmpty || modifiers == .command { return .ignore }
        guard modifiers.isEmpty else { return .leave }
        switch keyCode {
        case 123: return .previous
        case 124: return .next
        case 36, 76: return .send
        case 125, 53: return .close
        default:
            // 主键盘的数字按位置认：法语键盘上不按 ⇧ 打出来的是符号。
            guard let number = numberRow.firstIndex(of: keyCode).map({ $0 + 1 }) ?? characters.flatMap({ Int($0) }),
                  number >= 1, number <= count else { return .leave }
            return .sendTo(number - 1)
        }
    }

    /// 打开时亮哪一台：上次发过的那台，它收不到就换第一台能收的。
    public static func initial(ready: [Bool], last: Int?) -> Int? {
        if let last, ready.indices.contains(last), ready[last] { return last }
        return ready.firstIndex(of: true)
    }

    /// 往旁边走一台，跳过收不到的。到头了就停住。
    public static func step(from index: Int?, by offset: Int, ready: [Bool]) -> Int? {
        guard let index else { return ready.firstIndex(of: true) }
        var next = index + offset
        while ready.indices.contains(next) {
            if ready[next] { return next }
            next += offset
        }
        return index
    }
}

/// 发送以后，设备栏还要停留多久。
public enum DeviceBarTiming {
    /// 这么久还没送到，就先把工具栏还给用户，进度转到原来的卡片上。
    public static let patience: TimeInterval = 1.6
    /// 送到以后打勾停一下。
    public static let success: TimeInterval = 1.0
    /// 没送到时要留够时间看清原因。
    public static let failure: TimeInterval = 3.0
    /// 停在不能发送的设备上松手，说明原因。
    public static let refusal: TimeInterval = 1.4
}
