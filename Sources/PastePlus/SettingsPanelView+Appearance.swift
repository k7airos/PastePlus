import AppKit
import PastePlusCore
import SwiftUI
import UniformTypeIdentifiers

extension SettingsPanelView {
    var appearanceSettings: some View {
        let backdrop = appState.settings.panelBackdrop
        let palettesCount = appState.settings.themeStyle.availablePalettes.count

        return VStack(alignment: .leading, spacing: 18) {
            SettingsAppearanceStagePreview(
                backdropStore: backdropStore,
                backdropSettings: backdrop,
                softness: appState.settings.effectiveClotheslineRailSoftness,
                reduceTransparency: reduceTransparency
            )

            SettingsGroup(title: L("主题形态", "Theme Style")) {
                SettingsThemeStylePicker(
                    selectedStyle: appState.settings.themeStyle,
                    paletteSelectionForStyle: { appState.settings.colorSelection(for: $0) },
                    onSelectStyle: { style in
                        appState.updateSettings { $0.themeStyle = style }
                    }
                )
                .padding(10)
            }

            SettingsGroup(title: L("配色与物理质感", "Palette & Physical Feel")) {
                if palettesCount > 1 {
                    VStack(alignment: .leading, spacing: 8) {
                        Text(L("配色方案", "Color Scheme"))
                            .font(PanelDesign.captionFont.weight(.semibold))
                            .foregroundStyle(PanelDesign.textMuted)

                        SettingsThemePaletteInlineGrid(
                            style: appState.settings.themeStyle,
                            selection: appState.settings.themeColorSelection,
                            onSelect: { selection in
                                appState.updateSettings { $0.themeColorSelection = selection }
                            }
                        )
                    }
                    .padding(.horizontal, 14)
                    .padding(.vertical, 12)

                    SettingsDivider()
                }

                SettingsRow(
                    title: L("表面不透明度", "Surface Opacity"),
                    detail: L(
                        "非晾衣架面板在半透明时自动呈现原生系统毛玻璃，各形态独立记忆",
                        "Non-clothesline panels enable native frosted glass when translucent; saved per style"
                    )
                ) {
                    SettingsSliderControl(
                        value: surfaceOpacityBinding,
                        range: ThemeSurfaceOpacity.minimumOpacity...ThemeSurfaceOpacity.maximumOpacity,
                        valueText: "\(Int((appState.settings.surfaceOpacity * 100).rounded()))%",
                        accessibilityLabel: L("表面不透明度", "Surface Opacity"),
                        accessibilityValue: surfaceOpacityDetail,
                        canReset: appState.settings.isCustomSurfaceOpacity,
                        resetHelp: L("恢复形态默认", "Reset to style default")
                    ) {
                        appState.updateSettings {
                            $0.themeStyleSurfaceOpacity.removeValue(forKey: $0.themeStyle)
                            if $0.themeStyle == .glass {
                                $0.themeStyleSurfaceSolidity.removeValue(forKey: .glass)
                            }
                        }
                    }
                }

                SettingsDivider()

                SettingsRow(
                    title: L("晾衣杆软硬度", "Rail Softness"),
                    detail: L(
                        "数值越高横杆越自然垂弯、卡片顺弧微倾，不改变横杆原有材质",
                        "Adds natural catenary sag and card tilt without changing the rail material"
                    )
                ) {
                    SettingsSliderControl(
                        value: clotheslineSoftnessBinding,
                        range: 0...1,
                        valueText: "\(Int((appState.settings.effectiveClotheslineRailSoftness * 100).rounded()))%",
                        accessibilityLabel: L("晾衣杆软硬度", "Rail Softness"),
                        accessibilityValue: clotheslineSoftnessDetail,
                        canReset: appState.settings.clotheslineRailSoftness != nil,
                        resetHelp: L("恢复形态默认", "Reset to style default")
                    ) {
                        appState.updateSettings { $0.clotheslineRailSoftness = nil }
                    }
                }
            }

            panelBackdropSettingsGroup
                .id("panel_backdrop")
        }
    }

    private var panelBackdropSettingsGroup: some View {
        let backdrop = appState.settings.panelBackdrop
        let isHighlighted = highlightedTargetID == "panel_backdrop"

        return SettingsGroup(
            title: L("面板背景图", "Panel Backdrop"),
            footer: L(
                "晾衣架仅在卡片与工具条内透出切片、间隙保持透明；标准卡片栏铺满底板；选图后自动保存本地副本。",
                "Clothesline slices the image inside cards and toolbar with transparent gaps; Cards fills the panel. A local copy is stored automatically."
            )
        ) {
            SettingsRow(
                title: L("自定义背景图", "Custom Backdrop Image"),
                detail: panelBackdropImageDetail,
                isHighlighted: isHighlighted
            ) {
                HStack(spacing: 8) {
                    if backdrop.hasImage {
                        SettingsToggle(isOn: backdropEnabledBinding)

                        Button {
                            chooseBackdropImage()
                        } label: {
                            Text(L("更换…", "Replace…"))
                        }
                        .buttonStyle(CapsuleActionButtonStyle())

                        Button {
                            let cleared = backdropStore.removeImage(currentSettings: appState.settings.panelBackdrop)
                            appState.updateSettings { $0.panelBackdrop = cleared }
                        } label: {
                            Image(appSymbol: "trash", pointSize: 11)
                        }
                        .buttonStyle(IconOnlyButtonStyle())
                        .help(L("清除背景图片", "Remove backdrop image"))
                        .accessibilityLabel(L("清除背景图片", "Remove backdrop image"))
                    } else {
                        Button {
                            chooseBackdropImage()
                        } label: {
                            Label(L("选择图片…", "Choose Image…"), appSymbol: "photo")
                        }
                        .buttonStyle(CapsuleActionButtonStyle())
                    }
                }
            }

            if backdrop.hasImage && backdrop.enabled {
                SettingsDivider()

                SettingsRow(
                    title: L("显影度", "Intensity"),
                    detail: L("控制背景图穿透卡片底色的清晰程度", "How strongly the backdrop shows through cards")
                ) {
                    SettingsSliderControl(
                        value: backdropIntensityBinding,
                        range: PanelBackdropPolicy.intensityRange,
                        valueText: "\(Int((backdrop.imageIntensity * 100).rounded()))%",
                        accessibilityLabel: L("显影度", "Intensity"),
                        canReset: abs(backdrop.imageIntensity - PanelBackdropSettings.default.imageIntensity) >= 0.005,
                        resetHelp: L("恢复默认显影度", "Reset intensity")
                    ) {
                        appState.updateSettings {
                            $0.panelBackdrop.imageIntensity = PanelBackdropSettings.default.imageIntensity
                        }
                    }
                }

                SettingsDivider()

                SettingsRow(
                    title: L("垂直位置", "Vertical Position"),
                    detail: L("长图或竖图可上下微调取景区域", "Pan vertically when cropping tall images")
                ) {
                    SettingsSliderControl(
                        value: backdropVerticalPositionBinding,
                        range: PanelBackdropPolicy.verticalPositionRange,
                        valueText: "\(Int((backdrop.verticalPosition * 100).rounded()))%",
                        accessibilityLabel: L("垂直位置", "Vertical Position"),
                        canReset: abs(backdrop.verticalPosition - PanelBackdropSettings.default.verticalPosition) >= 0.005,
                        resetHelp: L("恢复垂直居中", "Reset to center")
                    ) {
                        appState.updateSettings {
                            $0.panelBackdrop.verticalPosition = PanelBackdropSettings.default.verticalPosition
                        }
                    }
                }

                SettingsDivider()

                SettingsRow(
                    title: L("背景模糊", "Blur"),
                    detail: L("柔化复杂背景纹理，提升文字可读性", "Softens busy details to keep card text crisp")
                ) {
                    SettingsSliderControl(
                        value: backdropBlurRadiusBinding,
                        range: PanelBackdropPolicy.blurRadiusRange,
                        valueText: "\(Int(backdrop.blurRadius.rounded())) pt",
                        accessibilityLabel: L("背景模糊", "Blur"),
                        canReset: backdrop.blurRadius >= 0.05,
                        resetHelp: L("关闭模糊", "Reset blur")
                    ) {
                        appState.updateSettings { $0.panelBackdrop.blurRadius = 0 }
                    }
                }
            }

            if let errorMessage = backdropStore.lastErrorMessage {
                SettingsDivider()
                HStack(spacing: 6) {
                    Image(appSymbol: "exclamationmark.triangle.fill", pointSize: 11)
                        .foregroundStyle(PanelDesign.danger)
                    Text(errorMessage)
                        .font(.system(size: 11))
                        .foregroundStyle(PanelDesign.danger)
                }
                .padding(.horizontal, 14)
                .padding(.vertical, 10)
            }

            if reduceTransparency && backdrop.isActive {
                SettingsDivider()
                HStack(spacing: 6) {
                    Image(appSymbol: "eye.slash", pointSize: 11)
                        .foregroundStyle(PanelDesign.warning)
                    Text(L("已开启系统「减弱透明度」，背景图已暂停。", "Paused while Reduce Transparency is on."))
                        .font(.system(size: 11))
                        .foregroundStyle(PanelDesign.warning)
                }
                .padding(.horizontal, 14)
                .padding(.vertical, 10)
            }
        }
    }

    private var panelBackdropImageDetail: String {
        guard appState.settings.panelBackdrop.hasImage else {
            return L("未设置 · 支持 PNG / JPG / WebP / HEIC", "None · PNG, JPG, WebP, or HEIC")
        }
        let status = appState.settings.panelBackdrop.enabled
            ? L("已启用", "Active")
            : L("已暂停", "Paused")
        if let size = backdropStore.sourcePixelSize, size.width > 0, size.height > 0 {
            return "\(status) · \(Int(size.width)) × \(Int(size.height)) px"
        }
        return status
    }

    private var backdropEnabledBinding: Binding<Bool> {
        Binding(
            get: { appState.settings.panelBackdrop.enabled },
            set: { next in
                if next && !appState.settings.panelBackdrop.hasImage {
                    chooseBackdropImage()
                    return
                }
                guard next != appState.settings.panelBackdrop.enabled else { return }
                appState.updateSettings { $0.panelBackdrop.enabled = next }
            }
        )
    }

    private var backdropIntensityBinding: Binding<Double> {
        Binding(
            get: { appState.settings.panelBackdrop.imageIntensity },
            set: { value in
                let stepped = (PanelBackdropPolicy.clampedIntensity(value) * 20).rounded() / 20
                guard abs(stepped - appState.settings.panelBackdrop.imageIntensity) >= 0.001 else { return }
                appState.updateSettings { $0.panelBackdrop.imageIntensity = stepped }
            }
        )
    }

    private var backdropVerticalPositionBinding: Binding<Double> {
        Binding(
            get: { appState.settings.panelBackdrop.verticalPosition },
            set: { value in
                let stepped = (PanelBackdropPolicy.clampedVerticalPosition(value) * 50).rounded() / 50
                guard abs(stepped - appState.settings.panelBackdrop.verticalPosition) >= 0.001 else { return }
                appState.updateSettings { $0.panelBackdrop.verticalPosition = stepped }
            }
        )
    }

    private var backdropBlurRadiusBinding: Binding<Double> {
        Binding(
            get: { appState.settings.panelBackdrop.blurRadius },
            set: { value in
                let stepped = PanelBackdropPolicy.clampedBlurRadius(value).rounded()
                guard abs(stepped - appState.settings.panelBackdrop.blurRadius) >= 0.05 else { return }
                appState.updateSettings { $0.panelBackdrop.blurRadius = stepped }
            }
        )
    }

    private func chooseBackdropImage() {
        let panel = NSOpenPanel()
        panel.title = L("选择面板背景图片", "Choose Panel Backdrop Image")
        panel.prompt = L("设为背景", "Use as Backdrop")
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        panel.allowedContentTypes = [.png, .jpeg, .webP, .heic, .image]
        panel.begin { response in
            guard response == .OK, let url = panel.url else { return }
            Task { @MainActor in
                if let updated = backdropStore.importImage(
                    from: url,
                    currentSettings: appState.settings.panelBackdrop
                ) {
                    appState.updateSettings { $0.panelBackdrop = updated }
                }
            }
        }
    }

    private var surfaceOpacityBinding: Binding<Double> {
        Binding(
            get: { appState.settings.surfaceOpacity },
            set: { value in
                let stepped = (ThemeSurfaceOpacity.clampedOpacity(value) * 50).rounded() / 50
                guard abs(stepped - appState.settings.surfaceOpacity) >= 0.001 else { return }
                appState.updateSettings { $0.surfaceOpacity = stepped }
            }
        )
    }

    private var surfaceOpacityDetail: String {
        let pct = "\(Int((appState.settings.surfaceOpacity * 100).rounded()))%"
        return appState.settings.isCustomSurfaceOpacity
            ? pct
            : L("形态默认（\(pct)）", "Style Default (\(pct))")
    }

    private var clotheslineSoftnessBinding: Binding<Double> {
        Binding(
            get: { appState.settings.effectiveClotheslineRailSoftness },
            set: { value in
                let stepped = (ClotheslineRailSoftness.clamped(value) * 20).rounded() / 20
                guard abs(stepped - appState.settings.effectiveClotheslineRailSoftness) >= 0.001 else { return }
                appState.updateSettings { $0.clotheslineRailSoftness = stepped }
            }
        )
    }

    private var clotheslineSoftnessDetail: String {
        let value = appState.settings.effectiveClotheslineRailSoftness
        let pct = "\(Int((value * 100).rounded()))%"
        return appState.settings.clotheslineRailSoftness == nil
            ? L("形态默认（\(pct)）", "Style Default (\(pct))")
            : pct
    }
}

/// 外观页顶部实时微缩桌面预览台：
/// 1:1 联动展示当前主题形态的真实横杆材质、物理悬挂件、晾衣杆软硬度弧度、表面不透明度与自定义背景图切片。
private struct SettingsAppearanceStagePreview: View {
    @ObservedObject var backdropStore: PanelBackdropImageStore
    @ObservedObject private var theme = PanelThemeController.shared
    let backdropSettings: PanelBackdropSettings
    let softness: Double
    let reduceTransparency: Bool

    @Environment(\.displayScale) private var displayScale

    private static let stageCoordinateSpace = "SettingsAppearanceLiveStage"
    private static let railTopOffset: CGFloat = 14
    private static let unitScale: CGFloat = 0.64
    private static let unscaledCardWidth: CGFloat = CGFloat(ClotheslineLayout.cardWidth)
    private static let unscaledCardHeight: CGFloat = 94

    var body: some View {
        let _ = theme.revision
        let stageShape = PanelChromeShape(role: .card)
        let liveSag = CGFloat(ClotheslineRailSoftness.viewportSag(softness: softness)) * 0.68
        let showCustomBackdrop = backdropSettings.hasImage && backdropSettings.enabled && !reduceTransparency
        let scrimAlpha = PanelBackdropPolicy.scrimOpacity(
            intensity: backdropSettings.imageIntensity,
            isDark: PanelDesign.isDark,
            reduceTransparency: reduceTransparency
        )

        GeometryReader { proxy in
            let stageSize = proxy.size
            ZStack(alignment: .top) {
                ambientWallpaperCanvas(size: stageSize)

                // 真实视口横杆（拉丝金属 / 玻璃灯管 / 战术导轨 / 像素铁链 / 工字钢）
                ClotheslineViewportRail(sag: liveSag, themeRevision: theme.revision)
                    .padding(.top, Self.railTopOffset)

                // 3 张等距悬挂的微缩卡片（带真实悬挂件与悬链倾角）
                ForEach(0..<3, id: \.self) { index in
                    let xRatio: CGFloat = switch index {
                    case 0: 0.22
                    case 1: 0.50
                    default: 0.78
                    }
                    let centerX = stageSize.width * xRatio
                    let sagY = liveSag > 0.05
                        ? CGFloat(ClotheslineRailSoftness.catenaryOffsetY(
                            x: Double(centerX),
                            viewportWidth: Double(stageSize.width),
                            sag: Double(liveSag)
                        ))
                        : 0
                    let slopeDeg = liveSag > 0.05
                        ? ClotheslineRailSoftness.catenarySlopeDegrees(
                            x: Double(centerX),
                            viewportWidth: Double(stageSize.width),
                            sag: Double(liveSag)
                        ) * ClotheslineRailSoftness.catenaryCardTiltFactor
                        : 0
                    let rodScreenY = Self.railTopOffset + CGFloat(ClotheslineLayout.rodInset + ClotheslineLayout.rodThickness / 2) + sagY
                    miniHangingUnit(
                        index: index,
                        isSelected: index == 1,
                        stageSize: stageSize,
                        centerX: centerX,
                        rodScreenY: rodScreenY,
                        backdropImage: showCustomBackdrop ? backdropStore.previewImage : nil,
                        scrimAlpha: scrimAlpha,
                        tiltDegrees: slopeDeg
                    )
                    .position(
                        x: centerX,
                        y: rodScreenY
                    )
                }

                // 右上角静默状态铭牌
                HStack(spacing: 5) {
                    Circle()
                        .fill(PanelDesign.accent)
                        .frame(width: 5.5, height: 5.5)
                    Text("\(PanelTheme.current.styleName) · \(PanelTheme.current.paletteName)")
                        .font(.system(size: 10.5, weight: .semibold))
                        .foregroundStyle(PanelDesign.textPrimary)
                        .lineLimit(1)
                }
                .padding(.horizontal, 8)
                .padding(.vertical, 3.5)
                .background(PanelDesign.bgElevated.opacity(0.86))
                .clipShape(PanelChromeShape(role: .capsule))
                .overlay(
                    PanelChromeBorder(
                        role: .capsule,
                        color: PanelDesign.borderSubtle,
                        calibrationColor: PanelDesign.accentSecondary
                    )
                )
                .padding(.top, 8)
                .padding(.trailing, 10)
                .frame(maxWidth: .infinity, alignment: .topTrailing)
            }
            .coordinateSpace(name: Self.stageCoordinateSpace)
            .onAppear {
                if backdropSettings.hasImage {
                    backdropStore.prepareSettingsPreview(size: stageSize, displayScale: displayScale)
                }
            }
            .onChange(of: stageSize) { _, newSize in
                if backdropSettings.hasImage {
                    backdropStore.prepareSettingsPreview(size: newSize, displayScale: displayScale)
                }
            }
            .onChange(of: displayScale) { _, newScale in
                if backdropSettings.hasImage {
                    backdropStore.prepareSettingsPreview(size: stageSize, displayScale: newScale)
                }
            }
            .onChange(of: backdropSettings) { _, next in
                if next.hasImage {
                    backdropStore.prepareSettingsPreview(size: stageSize, displayScale: displayScale)
                } else {
                    backdropStore.clearSettingsPreview()
                }
            }
            .onDisappear {
                backdropStore.clearSettingsPreview()
            }
        }
        .frame(height: 132)
        .clipShape(stageShape)
        .overlay(
            PanelChromeBorder(
                role: .card,
                color: PanelDesign.borderSubtle,
                calibrationColor: PanelDesign.accent
            )
        )
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(L("主题实时预览：\(PanelTheme.current.styleName)，\(PanelTheme.current.paletteName)", "Live theme preview: \(PanelTheme.current.styleName), \(PanelTheme.current.paletteName)"))
    }

    /// 模拟桌面柔和多层背景，使 50%–100% 表面不透明度变化肉眼清晰可辨。
    private func ambientWallpaperCanvas(size: CGSize) -> some View {
        ZStack {
            LinearGradient(
                colors: PanelDesign.isDark
                    ? [
                        Color(red: 0.11, green: 0.13, blue: 0.18),
                        Color(red: 0.15, green: 0.14, blue: 0.21),
                        Color(red: 0.10, green: 0.13, blue: 0.16)
                    ]
                    : [
                        Color(red: 0.89, green: 0.92, blue: 0.96),
                        Color(red: 0.94, green: 0.91, blue: 0.95),
                        Color(red: 0.88, green: 0.92, blue: 0.94)
                    ],
                startPoint: .topLeading,
                endPoint: .bottomTrailing
            )

            // 两团柔和色斑：拖动表面不透明度滑块时能直观看出卡片透底程度变化
            Circle()
                .fill(PanelDesign.accent.opacity(PanelDesign.isDark ? 0.28 : 0.22))
                .frame(width: 140, height: 140)
                .blur(radius: 26)
                .offset(x: -size.width * 0.20, y: 18)

            Circle()
                .fill(PanelDesign.accentSecondary.opacity(PanelDesign.isDark ? 0.24 : 0.18))
                .frame(width: 130, height: 130)
                .blur(radius: 24)
                .offset(x: size.width * 0.22, y: 24)
        }
    }

    private func miniHangingUnit(
        index: Int,
        isSelected: Bool,
        stageSize: CGSize,
        centerX: CGFloat,
        rodScreenY: CGFloat,
        backdropImage: NSImage?,
        scrimAlpha: Double,
        tiltDegrees: Double
    ) -> some View {
        let tokens = PanelDesign.Clothesline.fastenerTokens(isSelected: isSelected)
        let cardTopPadding = ClotheslineFastener.overhang
            + CGFloat(ClotheslineLayout.rodThickness / 2 + ClotheslineLayout.hangGap)
            + tokens.hangDropOffset
        let totalHeight = cardTopPadding + Self.unscaledCardHeight
        let pivotY = ClotheslineFastener.overhang / max(1, totalHeight)
        let cardScreenMidY = rodScreenY + ((cardTopPadding + Self.unscaledCardHeight * 0.5) - ClotheslineFastener.overhang) * Self.unitScale
        let cardShape = PanelChromeShape(role: .card)

        return ZStack(alignment: .top) {
            VStack(alignment: .leading, spacing: 7) {
                HStack(spacing: 6) {
                    RoundedRectangle(cornerRadius: 2.5)
                        .fill(isSelected ? PanelDesign.accent : PanelDesign.textMuted.opacity(0.45))
                        .frame(width: 14, height: 14)
                    RoundedRectangle(cornerRadius: 2.5)
                        .fill(PanelDesign.textPrimary.opacity(0.72))
                        .frame(width: index == 1 ? 76 : 58, height: 6)
                    Spacer(minLength: 0)
                }

                if index == 1 {
                    RoundedRectangle(cornerRadius: 4)
                        .fill(PanelDesign.accent.opacity(PanelDesign.isDark ? 0.22 : 0.15))
                        .frame(maxWidth: .infinity)
                        .frame(height: 34)
                        .overlay(
                            RoundedRectangle(cornerRadius: 4)
                                .stroke(PanelDesign.accent.opacity(0.32), lineWidth: 1)
                        )
                } else {
                    VStack(alignment: .leading, spacing: 5) {
                        RoundedRectangle(cornerRadius: 2)
                            .fill(PanelDesign.textSecondary.opacity(0.60))
                            .frame(width: 126, height: 5)
                        RoundedRectangle(cornerRadius: 2)
                            .fill(PanelDesign.textMuted.opacity(0.45))
                            .frame(width: index == 0 ? 94 : 108, height: 5)
                    }
                    .padding(.top, 2)
                }

                Spacer(minLength: 0)

                HStack {
                    RoundedRectangle(cornerRadius: 2)
                        .fill(PanelDesign.textMuted.opacity(0.38))
                        .frame(width: 42, height: 4)
                    Spacer()
                    RoundedRectangle(cornerRadius: 2)
                        .fill(PanelDesign.accent.opacity(isSelected ? 0.85 : 0.35))
                        .frame(width: 24, height: 4)
                }
            }
            .padding(.top, 16)
            .padding(.horizontal, 12)
            .padding(.bottom, 10)
            .frame(width: Self.unscaledCardWidth, height: Self.unscaledCardHeight)
            .background {
                ZStack {
                    if let backdropImage, stageSize.width > 0, stageSize.height > 0 {
                        Color.clear
                            .overlay {
                                Image(nsImage: backdropImage)
                                    .resizable()
                                    .interpolation(.high)
                                    .frame(
                                        width: stageSize.width / Self.unitScale,
                                        height: stageSize.height / Self.unitScale
                                    )
                                    .offset(
                                        x: (stageSize.width * 0.5 - centerX) / Self.unitScale,
                                        y: (stageSize.height * 0.5 - cardScreenMidY) / Self.unitScale
                                    )
                                    .rotationEffect(.degrees(-tiltDegrees))
                            }
                        ViewportBackdropColor.solid(PanelDesign.cardFill).opacity(scrimAlpha)
                    } else {
                        PanelDesign.cardFill
                    }
                }
                .clipShape(cardShape)
                .shadow(
                    color: PanelDesign.cardShadow(isSelected: isSelected),
                    radius: PanelDesign.usesHardShadow ? 0 : (isSelected ? 10 : 6),
                    x: PanelDesign.usesHardShadow ? 3 : 0,
                    y: PanelDesign.usesHardShadow ? 3 : 3
                )
            }
            .overlay(
                PanelChromeBorder(
                    role: .card,
                    color: isSelected ? PanelDesign.accent : PanelDesign.hairline,
                    calibrationColor: PanelDesign.accentSecondary,
                    lineWidth: isSelected ? PanelDesign.selectionBorderWidth : 1
                )
            )
            .padding(.top, cardTopPadding)

            ClotheslineFastener(isSelected: isSelected, themeRevision: theme.revision)
        }
        .frame(width: Self.unscaledCardWidth, height: totalHeight, alignment: .top)
        .scaleEffect(Self.unitScale, anchor: UnitPoint(x: 0.5, y: pivotY))
        .rotationEffect(.degrees(tiltDegrees), anchor: UnitPoint(x: 0.5, y: pivotY))
        // `.position` 以视图帧中心定位：把锚点从几何中心平移到横杆中线（y = overhang）
        .offset(y: totalHeight * 0.5 - ClotheslineFastener.overhang)
    }
}
