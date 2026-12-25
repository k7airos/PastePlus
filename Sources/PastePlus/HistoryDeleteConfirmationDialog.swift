import AppKit
import PastePlusCore
import SwiftUI

/// 删除确认框在面板内的按键结果。
enum HistoryDeleteKeyResult {
    case handled
    case cancel
    case confirm(HistoryDeletion)
}

/// 通用面板内非模态确认框的焦点选项（默认焦点恒定在取消/安全选项）。
enum PanelConfirmationChoice: Equatable, Hashable {
    case cancel
    case secondary
    case confirm
}

/// 通用非模态确认框配置（供历史批量删除、清空历史、同步移除设备、删除 AI 服务等共用）。
struct PanelConfirmationConfig: Equatable {
    var systemImage: String
    var title: String
    var message: String
    var cancelTitle: String
    var secondaryTitle: String?
    var confirmTitle: String
    var isDestructive: Bool
    var canConfirm: Bool
    var keyboardHint: String

    init(
        systemImage: String = "exclamationmark.triangle",
        title: String,
        message: String,
        cancelTitle: String = L("取消", "Cancel"),
        secondaryTitle: String? = nil,
        confirmTitle: String = L("确认", "Confirm"),
        isDestructive: Bool = true,
        canConfirm: Bool = true,
        keyboardHint: String = L("← → 切换　↩ 执行", "← → Switch  ↩ OK")
    ) {
        self.systemImage = systemImage
        self.title = title
        self.message = message
        self.cancelTitle = cancelTitle
        self.secondaryTitle = secondaryTitle
        self.confirmTitle = confirmTitle
        self.isDestructive = isDestructive
        self.canConfirm = canConfirm
        self.keyboardHint = keyboardHint
    }
}

extension HistoryDeleteConfirmation {
    /// 确认框打开期间接管面板按键：左右键切换按钮，Tab 走遍勾选框和按钮，空格切换勾选，
    /// 回车只执行焦点所在的按钮（焦点在勾选框上时无动作），Esc 取消。
    /// 返回 nil 表示不处理（例如 ⌘ 组合键），其余按键一律吞掉，避免落到搜索框或列表。
    mutating func handleKey(_ event: NSEvent) -> HistoryDeleteKeyResult? {
        let modifiers = event.modifierFlags
            .intersection(.deviceIndependentFlagsMask)
            .intersection([.command, .option, .control])
        guard modifiers.isEmpty else { return nil }
        switch event.keyCode {
        case 123:
            if focusedOption == nil { moveFocus(toConfirm: false) }
        case 124:
            if focusedOption == nil { moveFocus(toConfirm: true) }
        case 48:
            advanceFocus(backward: event.modifierFlags.contains(.shift))
        case 49:
            if !event.isARepeat { toggleFocusedOption() }
        case 53:
            return .cancel
        case 36, 76:
            if focusedOption != nil { return .handled }
            guard focusedChoice == .confirm, canConfirm else { return .cancel }
            return .confirm(deletion)
        default:
            break
        }
        return .handled
    }

    /// 勾选框的显示顺序：删除全部（可选），同时删除收藏（可选）。
    private mutating func toggleFocusedOption() {
        guard let focusedOption else { return }
        if showsDeleteAllOption && focusedOption == 0 {
            setDeleteAll(!deleteAll)
        } else {
            setIncludeFavorites(!includeFavorites)
        }
    }
}

/// 确认框里的附加勾选项。
struct PanelConfirmationOption {
    var title: String
    var isOn: Bool
    var isEnabled = true
    var toggle: () -> Void
}

/// 通用窗口内非模态主题化确认框（宽 320pt，严格遵循五套主题几何、WCAG AA 危险按钮与焦点环规范）。
/// 勾选项可用 Tab / Shift+Tab 到达、空格切换；回车只触发焦点所在的按钮。
struct PanelConfirmationDialog: View {
    var config: PanelConfirmationConfig
    var externalFocus: Binding<PanelConfirmationChoice>?
    /// 与 `externalFocus` 配套：焦点所在的勾选项序号。
    var externalOptionFocus: Binding<Int?>?
    var onCancel: () -> Void
    var onSecondary: (() -> Void)?
    var onConfirm: () -> Void
    var options: [PanelConfirmationOption]

    init(
        config: PanelConfirmationConfig,
        externalFocus: Binding<PanelConfirmationChoice>? = nil,
        externalOptionFocus: Binding<Int?>? = nil,
        onCancel: @escaping () -> Void,
        onSecondary: (() -> Void)? = nil,
        onConfirm: @escaping () -> Void,
        options: [PanelConfirmationOption] = []
    ) {
        self.config = config
        self.externalFocus = externalFocus
        self.externalOptionFocus = externalOptionFocus
        self.onCancel = onCancel
        self.onSecondary = onSecondary
        self.onConfirm = onConfirm
        self.options = options
    }

    @ObservedObject private var theme = PanelThemeController.shared
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency
    @State private var internalFocus: PanelConfirmationChoice = .cancel
    @State private var internalOptionFocus: Int?
    @FocusState private var isDialogKeyFocused: Bool

    private let dialogWidth: CGFloat = 320
    private let columnSpacing: CGFloat = 12
    private let buttonMinWidth: CGFloat = 68

    private var focusedChoice: PanelConfirmationChoice {
        externalFocus?.wrappedValue ?? internalFocus
    }

    private var focusedOption: Int? {
        externalFocus == nil ? internalOptionFocus : externalOptionFocus?.wrappedValue
    }

    private var focus: PanelConfirmationFocus {
        if let focusedOption { return .option(focusedOption) }
        return switch focusedChoice {
        case .cancel: .cancel
        case .secondary: .secondary
        case .confirm: .confirm
        }
    }

    private func setFocusedChoice(_ choice: PanelConfirmationChoice) {
        if let externalFocus {
            externalFocus.wrappedValue = choice
        } else {
            internalFocus = choice
        }
    }

    private var hasSecondary: Bool { config.secondaryTitle != nil && onSecondary != nil }

    private var availableChoices: [PanelConfirmationChoice] {
        var choices: [PanelConfirmationChoice] = [.cancel]
        if hasSecondary {
            choices.append(.secondary)
        }
        if config.canConfirm {
            choices.append(.confirm)
        }
        return choices
    }

    var body: some View {
        let _ = theme.revision
        let dialogShape = PanelChromeShape(role: .panel, corner: PanelDesign.popoverCorner)
        let iconTint = config.isDestructive ? PanelDesign.danger : PanelDesign.accent

        VStack(spacing: 0) {
            HStack(alignment: .top, spacing: columnSpacing) {
                AppIcon(
                    systemName: config.systemImage,
                    size: .lg,
                    style: .badge(iconTint)
                )

                VStack(alignment: .leading, spacing: 0) {
                    Text(config.title)
                        .font(PanelDesign.sectionTitleFont)
                        .foregroundStyle(PanelDesign.textPrimary)
                        .lineLimit(2)
                        .fixedSize(horizontal: false, vertical: true)

                    Text(config.message)
                        .font(PanelDesign.detailFont)
                        .foregroundStyle(PanelDesign.textSecondary)
                        .lineSpacing(2)
                        .fixedSize(horizontal: false, vertical: true)
                        .padding(.top, 4)

                    if !options.isEmpty {
                        optionList
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            .padding(.horizontal, 16)
            .padding(.top, 16)
            .padding(.bottom, 14)

            Rectangle()
                .fill(PanelDesign.divider)
                .frame(height: 1)

            HStack(spacing: 8) {
                Text(config.keyboardHint)
                    .font(PanelDesign.microFont)
                    .foregroundStyle(PanelDesign.textMuted)
                    .lineLimit(1)
                    .minimumScaleFactor(0.9)
                Spacer(minLength: 8)
                choiceButton(
                    config.cancelTitle,
                    choice: .cancel,
                    role: .cancel,
                    enabled: true,
                    action: onCancel
                )
                if let secondaryTitle = config.secondaryTitle, let onSecondary {
                    choiceButton(
                        secondaryTitle,
                        choice: .secondary,
                        role: .secondary,
                        enabled: true,
                        action: onSecondary
                    )
                }
                choiceButton(
                    config.confirmTitle,
                    choice: .confirm,
                    role: config.isDestructive ? .destructive : .primary,
                    enabled: config.canConfirm
                ) {
                    if config.canConfirm { onConfirm() }
                }
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 10)
        }
        .frame(width: dialogWidth)
        .background {
            NativeLiquidGlassBackground(
                shape: dialogShape,
                layer: .card
            ) {
                dialogShape.fill(PanelDesign.bgElevated)
            }
        }
        .clipShape(dialogShape)
        .overlay(
            PanelChromeBorder(
                role: .panel,
                color: PanelTheme.usesNativeLiquidGlass && !reduceTransparency
                    ? PanelDesign.hairline.opacity(0.32)
                    : PanelDesign.hairline,
                calibrationColor: iconTint,
                corner: PanelDesign.popoverCorner
            )
        )
        .shadow(
            color: PanelDesign.isBrutal
                ? .clear
                : (PanelDesign.usesHardShadow ? PanelDesign.border : PanelDesign.trayShadow),
            radius: PanelDesign.isBrutal || PanelDesign.usesHardShadow ? 0 : 18,
            x: PanelDesign.usesHardShadow ? 4 : 0,
            y: PanelDesign.isBrutal ? 0 : (PanelDesign.usesHardShadow ? 4 : 8)
        )
        .animation(reduceMotion ? nil : PanelDesign.quickAnimation, value: focusedChoice)
        .animation(reduceMotion ? nil : PanelDesign.quickAnimation, value: config)
        .onChange(of: config.canConfirm) { _, canConfirm in
            if !canConfirm && focusedChoice == .confirm {
                setFocusedChoice(.cancel)
            }
        }
        .modifier(DialogKeyboardModifier(
            isEnabled: externalFocus == nil,
            isFocused: $isDialogKeyFocused,
            onMove: moveFocus(delta:),
            onTab: advanceFocus(backward:),
            onSpace: toggleFocusedOption,
            onExecute: executeFocusedChoice,
            onCancel: onCancel
        ))
        .accessibilityElement(children: .contain)
        .accessibilityAddTraits(.isModal)
    }

    private enum ChoiceButtonRole {
        case cancel
        case secondary
        case primary
        case destructive
    }

    private var optionList: some View {
        VStack(alignment: .leading, spacing: 4) {
            ForEach(options.indices, id: \.self) { index in
                ConfirmationOptionCheckbox(
                    title: options[index].title,
                    isOn: options[index].isOn,
                    isFocused: focusedOption == index,
                    action: options[index].toggle
                )
                .disabled(!options[index].isEnabled)
            }
        }
        .padding(.top, 10)
    }

    /// 左右键只在按钮之间移动，焦点在勾选框上时不响应。
    private func moveFocus(delta: Int) {
        guard focusedOption == nil else { return }
        let choices = availableChoices
        guard !choices.isEmpty else { return }
        let currentIndex = choices.firstIndex(of: focusedChoice) ?? 0
        let nextIndex = (currentIndex + delta + choices.count) % choices.count
        setFocusedChoice(choices[nextIndex])
    }

    private func advanceFocus(backward: Bool) {
        let order = PanelConfirmationFocus.order(
            optionsEnabled: options.map(\.isEnabled),
            hasSecondary: hasSecondary,
            canConfirm: config.canConfirm
        )
        switch focus.advanced(in: order, backward: backward) {
        case let .option(index):
            setFocusedChoice(.cancel)
            internalOptionFocus = index
        case .cancel:
            internalOptionFocus = nil
            setFocusedChoice(.cancel)
        case .secondary:
            internalOptionFocus = nil
            setFocusedChoice(.secondary)
        case .confirm:
            internalOptionFocus = nil
            setFocusedChoice(.confirm)
        }
    }

    /// 焦点在勾选框上时切换它并返回 true。
    private func toggleFocusedOption() -> Bool {
        guard let focusedOption, options.indices.contains(focusedOption) else { return false }
        options[focusedOption].toggle()
        return true
    }

    private func executeFocusedChoice() {
        guard focusedOption == nil else { return }
        switch focusedChoice {
        case .cancel:
            onCancel()
        case .secondary:
            onSecondary?()
        case .confirm:
            if config.canConfirm {
                onConfirm()
            } else {
                onCancel()
            }
        }
    }

    private dynamic func choiceButton(
        _ title: String,
        choice: PanelConfirmationChoice,
        role: ChoiceButtonRole,
        enabled: Bool,
        action: @escaping () -> Void
    ) -> ViewPart<some View> { ViewPart {
        let isFocused = focusedOption == nil && focusedChoice == choice
        return ConfirmationChoiceButton(
            title: title,
            isFocused: isFocused,
            isProminent: role == .primary || role == .destructive,
            isDestructive: role == .destructive,
            minWidth: buttonMinWidth,
            action: action
        )
        .disabled(!enabled)
    } }
}

private struct DialogKeyboardModifier: ViewModifier {
    var isEnabled: Bool
    var isFocused: FocusState<Bool>.Binding
    var onMove: (Int) -> Void
    var onTab: (_ backward: Bool) -> Void
    var onSpace: () -> Bool
    var onExecute: () -> Void
    var onCancel: () -> Void

    func body(content: Content) -> some View {
        if isEnabled {
            content
                .focusable()
                .focusEffectDisabled()
                .focused(isFocused)
                .onAppear {
                    isFocused.wrappedValue = true
                }
                .onKeyPress(.leftArrow) {
                    onMove(-1)
                    return .handled
                }
                .onKeyPress(.rightArrow) {
                    onMove(1)
                    return .handled
                }
                // Shift+Tab 在 macOS 上是单独的 backtab 字符。
                .onKeyPress(keys: [.tab, KeyEquivalent("\u{19}")]) { press in
                    onTab(press.key != .tab || press.modifiers.contains(.shift))
                    return .handled
                }
                .onKeyPress(keys: [.space], phases: .down) { _ in
                    onSpace() ? .handled : .ignored
                }
                .onKeyPress(.return) {
                    onExecute()
                    return .handled
                }
                .onKeyPress(.escape) {
                    onCancel()
                    return .handled
                }
        } else {
            content
        }
    }
}

/// 确认框按钮底色。按下态只有 `ButtonStyle` 拿得到，叠层画在文字下面，不影响文字对比度。
private struct ConfirmationFillStyle: ButtonStyle {
    let fill: Color
    /// 实底按钮的文字色；中性按钮传 `nil`。
    let foreground: Color?
    let isHovering: Bool

    func makeBody(configuration: Configuration) -> some View {
        let shape = PanelChromeShape(role: .control)
        configuration.label
            .background {
                ZStack {
                    shape.fill(fill)
                    if configuration.isPressed || isHovering {
                        shape.fill(overlayColor(isPressed: configuration.isPressed))
                    }
                }
            }
    }

    private func overlayColor(isPressed: Bool) -> Color {
        if let foreground {
            return PanelDesign.solidButtonOverlay(on: foreground, isPressed: isPressed)
        }
        return isPressed ? PanelDesign.accent.opacity(0.20) : PanelDesign.textPrimary.opacity(0.08)
    }
}

private struct ConfirmationChoiceButton: View {
    let title: String
    let isFocused: Bool
    let isProminent: Bool
    let isDestructive: Bool
    let minWidth: CGFloat
    let action: () -> Void

    @Environment(\.isEnabled) private var isEnabled
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @ObservedObject private var theme = PanelThemeController.shared
    @State private var isHovering = false

    var body: some View {
        let _ = theme.revision
        let effectiveHover = isEnabled && isHovering
        let shape = PanelChromeShape(role: .control)

        Button(action: action) {
            Text(title)
                .font(PanelDesign.labelFont)
                .lineLimit(1)
                // 三按钮时让底部提示先收缩，按钮文字不截断。
                .fixedSize(horizontal: true, vertical: false)
                .foregroundStyle(foregroundColor)
                .padding(.horizontal, 12)
                .frame(minWidth: minWidth)
                .frame(height: PanelDesign.controlHeightCompact)
                .overlay(
                    PanelChromeBorder(
                        role: .control,
                        color: borderColor(effectiveHover: effectiveHover),
                        calibrationColor: isDestructive ? PanelDesign.danger : PanelDesign.accent
                    )
                )
                .contentShape(shape)
                .panelFocusRing(isFocused: isFocused && isEnabled, role: .control)
        }
        .buttonStyle(ConfirmationFillStyle(
            fill: fillColor,
            foreground: isProminent ? foregroundColor : nil,
            isHovering: effectiveHover
        ))
        .focusEffectDisabled()
        .opacity(isEnabled ? 1 : PanelDesign.disabledOpacity)
        .animation(reduceMotion ? nil : PanelDesign.quickAnimation, value: effectiveHover)
        .onHover { isHovering = isEnabled ? $0 : false }
        .onChange(of: isEnabled) { _, enabled in
            if !enabled { isHovering = false }
        }
        .accessibilityAddTraits(isFocused ? .isSelected : [])
    }

    private var fillColor: Color {
        if isDestructive { return PanelDesign.dangerFill }
        if isProminent { return PanelDesign.accent }
        return PanelDesign.fieldFill
    }

    private var foregroundColor: Color {
        if isDestructive { return PanelDesign.dangerForeground }
        if isProminent { return PanelDesign.accentForeground }
        return PanelDesign.textPrimary
    }

    private func borderColor(effectiveHover: Bool) -> Color {
        if PanelDesign.isBrutal {
            return PanelDesign.textPrimary
        }
        if isDestructive {
            return PanelDesign.isDark ? PanelDesign.danger.opacity(0.65) : Color.clear
        }
        if isProminent {
            return PanelDesign.accent.opacity(0.72)
        }
        return effectiveHover ? PanelDesign.accent.opacity(0.48) : PanelDesign.hairline
    }
}

/// 面板内的删除二次确认框，三种历史面板共用（复用通用 `PanelConfirmationDialog` 外壳与令牌）。
struct HistoryDeleteConfirmationDialog: View {
    @Binding var state: HistoryDeleteConfirmation
    /// 统计当前范围将删除的条数。
    var countMatching: (HistoryDeletion) async -> Int?
    var onCancel: () -> Void
    var onConfirm: (HistoryDeletion) -> Void

    var body: some View {
        PanelConfirmationDialog(
            config: PanelConfirmationConfig(
                systemImage: "trash",
                title: title,
                message: detail,
                cancelTitle: L("取消", "Cancel"),
                confirmTitle: L("删除", "Delete"),
                isDestructive: true,
                canConfirm: state.canConfirm
            ),
            externalFocus: focusBinding,
            externalOptionFocus: Binding(get: { state.focusedOption }, set: { state.focusOption($0) }),
            onCancel: onCancel,
            onConfirm: {
                if state.canConfirm { onConfirm(state.deletion) }
            },
            options: options
        )
        .task(id: state.deletion) {
            let deletion = state.deletion
            let count = await countMatching(deletion)
            guard !Task.isCancelled else { return }
            state.setMatchingCount(count, for: deletion)
        }
    }

    private var focusBinding: Binding<PanelConfirmationChoice> {
        Binding(
            get: { state.focusedChoice == .confirm ? .confirm : .cancel },
            set: { next in
                state.moveFocus(toConfirm: next == .confirm)
            }
        )
    }

    /// 顺序要和按键处理里的序号一致。
    private var options: [PanelConfirmationOption] {
        var options: [PanelConfirmationOption] = []
        if state.showsDeleteAllOption {
            options.append(PanelConfirmationOption(title: L("删除全部历史记录", "Delete all history"), isOn: state.deleteAll) {
                state.setDeleteAll(!state.deleteAll)
            })
        }
        if !state.includeFavoritesLocked {
            options.append(PanelConfirmationOption(
                title: L("同时删除收藏和收藏夹", "Also delete favorites & collections"),
                isOn: state.includeFavorites
            ) {
                state.setIncludeFavorites(!state.includeFavorites)
            })
        }
        return options
    }

    private var title: String {
        if state.deletesAllHistory { return L("删除全部历史记录？", "Delete All History?") }
        switch state.scope {
        case .favorites: return L("删除全部收藏？", "Delete All Favorites?")
        case .all, .kind: return L("删除全部\(state.scopeTitle)记录？", "Delete All \(state.scopeTitle) Items?")
        }
    }

    private var detail: String {
        guard let count = state.matchingCount else { return L("正在统计记录数量…", "Counting matching items…") }
        if count == 0 { return L("没有可删除的记录。", "No items to delete.") }
        return L("将删除 \(count) 条记录，删除后无法恢复。", "This will permanently delete \(count) items.")
    }
}

/// 与面板主题一致的勾选项：方框与文字垂直居中，整行可点，对勾严格使用 `accentForeground`。
private struct ConfirmationOptionCheckbox: View {
    var title: String
    var isOn: Bool
    var isFocused: Bool
    var action: () -> Void

    @ObservedObject private var theme = PanelThemeController.shared
    @Environment(\.isEnabled) private var isEnabled
    @State private var isHovering = false

    var body: some View {
        let _ = theme.revision
        let effectiveHover = isEnabled && isHovering
        let boxCorner: CGFloat = (PanelDesign.isPixel || PanelDesign.isBrutal) ? 0 : 4
        let boxShape = PanelChromeShape(role: .control, corner: boxCorner)

        Button(action: action) {
            HStack(spacing: 8) {
                ZStack {
                    boxShape
                        .fill(isOn ? PanelDesign.accent : (effectiveHover ? PanelDesign.bgHover : Color.clear))
                    boxShape
                        .stroke(
                            isOn
                                ? PanelDesign.accent
                                : (effectiveHover ? PanelDesign.textPrimary : PanelDesign.textMuted),
                            lineWidth: 1.5
                        )
                    if isOn {
                        Image(appSymbol: "checkmark", pointSize: 10)
                            .foregroundStyle(PanelDesign.accentForeground)
                    }
                }
                .frame(width: 15, height: 15)

                Text(title)
                    .font(PanelDesign.detailFont)
                    .foregroundStyle(PanelDesign.textPrimary)
                    .lineLimit(2)
                    .multilineTextAlignment(.leading)
                    .fixedSize(horizontal: false, vertical: true)
            }
            .frame(minHeight: PanelDesign.hitTargetMicro)
            .padding(.horizontal, 4)
            .contentShape(Rectangle())
            .panelFocusRing(isFocused: isFocused && isEnabled, role: .control)
        }
        .buttonStyle(.plain)
        .focusEffectDisabled()
        // 焦点环留出的内边距不改变左对齐。
        .padding(.horizontal, -4)
        .opacity(isEnabled ? 1 : PanelDesign.disabledOpacity)
        .onHover { isHovering = isEnabled ? $0 : false }
        .onChange(of: isEnabled) { _, enabled in
            if !enabled { isHovering = false }
        }
        .accessibilityAddTraits(.isToggle)
        .accessibilityValue(isOn ? L("已勾选", "Checked") : L("未勾选", "Unchecked"))
    }
}

/// 卡片栏、设置页和紧凑面板共用的半透明确认遮罩，挡住下层点击并居中显示确认框。
struct PanelConfirmationScrim<Dialog: View>: View {
    @ViewBuilder var dialog: Dialog

    var body: some View {
        ZStack {
            Color.black.opacity(0.32)
                .contentShape(Rectangle())
                .onTapGesture {}
            dialog
        }
        .transition(.opacity)
    }
}

/// 向后兼容别名：历史面板现有调用保持不变。
typealias HistoryDeleteConfirmationScrim<Dialog: View> = PanelConfirmationScrim<Dialog>
