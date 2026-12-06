import AppKit
import PastePlusCore
import SwiftUI
import UniformTypeIdentifiers

extension SettingsPanelView {
    var appearanceSettings: some View {
        VStack(alignment: .leading, spacing: 20) {
            SettingsThemePicker(selection: themeBinding)

            // 只有半透明主题才有这一项，值按主题分别保存，说明放在问号气泡里。
            if PanelTheme.current.supportsTranslucency {
                SettingsGroup {
                    SettingsRow(
                        title: L("不透明度", "Opacity"),
                        help: L("背景太透时往右调实，仅影响「\(PanelTheme.current.name)」。", "Increase opacity for contrast. Applies only to \"\(PanelTheme.current.name)\".")
                    ) {
                        HStack(spacing: 8) {
                            Slider(value: surfaceSolidityBinding, in: 0...1)
                                .frame(width: 200)
                                .accessibilityLabel(L("不透明度", "Opacity"))
                                .accessibilityValue(surfaceSolidityDetail)
                            Button {
                                appState.updateSettings { $0.surfaceSolidity = 0 }
                            } label: {
                                Image(appSymbol: "arrow.counterclockwise", pointSize: 11)
                            }
                            .buttonStyle(IconOnlyButtonStyle())
                            .disabled(appState.settings.surfaceSolidity == 0)
                            .help(L("恢复主题原样", "Reset"))
                            .accessibilityLabel(L("恢复主题原样", "Reset"))
                        }
                    }
                }
            }

            SettingsAdvancedSection(
                isExpanded: advancedBinding(for: .appearance),
                subtitle: L("为卡片栏与晾衣架设置自定义背景图片", "Custom backdrop image for Cards and Clothesline"),
                hasUnseenBadge: appState.settings.settingsGuidance.hasUnseenFeatures(in: .appearance, isAdvanced: true),
                customizedCount: appearanceAdvancedCustomizedCount
            ) {
                panelBackdropSettingsGroup
                    .id("panel_backdrop")
            }
        }
    }

    private var appearanceAdvancedCustomizedCount: Int {
        let backdrop = appState.settings.panelBackdrop
        return (backdrop.enabled || backdrop.hasImage) ? 1 : 0
    }

    private var panelBackdropSettingsGroup: some View {
        let backdrop = appState.settings.panelBackdrop
        let isHighlighted = highlightedTargetID == "panel_backdrop"

        return SettingsGroup(
            title: L("面板背景图", "Panel Backdrop"),
            help: L(
                "晾衣架仅在卡片和工具条内显示，间隙保持透明；标准卡片栏铺在底板；跟随光标不启用。",
                "Clothesline shows slices inside cards and toolbar with transparent gaps; Cards fills the panel; excluded in Cursor mode."
            )
        ) {
            SettingsRow(
                title: L("启用背景图", "Enable Backdrop"),
                help: L(
                    "选图后会自动保存副本，原图移动或删除不影响使用。",
                    "A local copy is kept, so moving or deleting the original file won't break it."
                ),
                isHighlighted: isHighlighted
            ) {
                SettingsToggle(isOn: backdropEnabledBinding)
            }

            SettingsDivider()

            SettingsRow(
                title: L("背景图片", "Backdrop Image"),
                detail: panelBackdropImageDetail
            ) {
                HStack(spacing: 8) {
                    Button {
                        chooseBackdropImage()
                    } label: {
                        Label(
                            backdrop.hasImage ? L("更换图片", "Replace") : L("选择图片", "Choose Image"),
                            appSymbol: "photo"
                        )
                    }
                    .buttonStyle(CapsuleActionButtonStyle(isProminent: !backdrop.hasImage))

                    if backdrop.hasImage {
                        Button {
                            let cleared = backdropStore.removeImage(currentSettings: appState.settings.panelBackdrop)
                            appState.updateSettings { $0.panelBackdrop = cleared }
                        } label: {
                            Text(L("清除", "Clear"))
                        }
                        .buttonStyle(CapsuleActionButtonStyle())
                    }
                }
            }

            if backdrop.hasImage {
                SettingsDivider()

                PanelBackdropSettingsPreviewBar(
                    backdropStore: backdropStore,
                    settings: backdrop,
                    reduceTransparency: reduceTransparency
                )
                .padding(.horizontal, 14)
                .padding(.vertical, 12)

                SettingsDivider()

                SettingsRow(
                    title: L("显影度", "Intensity"),
                    help: L("控制背景图在卡片上的清晰程度。", "Controls how strongly the backdrop shows through.")
                ) {
                    HStack(spacing: 8) {
                        Slider(value: backdropIntensityBinding, in: PanelBackdropPolicy.intensityRange)
                            .frame(width: 180)
                            .accessibilityLabel(L("显影度", "Intensity"))
                            .accessibilityValue("\(Int((backdrop.imageIntensity * 100).rounded()))%")
                        Text("\(Int((backdrop.imageIntensity * 100).rounded()))%")
                            .font(.system(size: 11, weight: .medium, design: .monospaced))
                            .foregroundStyle(PanelDesign.textMuted)
                            .frame(width: 36, alignment: .trailing)
                        Button {
                            appState.updateSettings { $0.panelBackdrop.imageIntensity = PanelBackdropSettings.default.imageIntensity }
                        } label: {
                            Image(appSymbol: "arrow.counterclockwise", pointSize: 11)
                        }
                        .buttonStyle(IconOnlyButtonStyle())
                        .disabled(abs(backdrop.imageIntensity - PanelBackdropSettings.default.imageIntensity) < 0.005)
                        .help(L("恢复默认显影度", "Reset intensity"))
                    }
                }

                SettingsDivider()

                SettingsRow(
                    title: L("垂直位置", "Vertical Position"),
                    help: L("图片较高时可上下调整截取区域。", "Pan vertically when cropping tall images.")
                ) {
                    HStack(spacing: 8) {
                        Slider(value: backdropVerticalPositionBinding, in: PanelBackdropPolicy.verticalPositionRange)
                            .frame(width: 180)
                            .accessibilityLabel(L("垂直位置", "Vertical Position"))
                            .accessibilityValue("\(Int((backdrop.verticalPosition * 100).rounded()))%")
                        Text("\(Int((backdrop.verticalPosition * 100).rounded()))%")
                            .font(.system(size: 11, weight: .medium, design: .monospaced))
                            .foregroundStyle(PanelDesign.textMuted)
                            .frame(width: 36, alignment: .trailing)
                        Button {
                            appState.updateSettings { $0.panelBackdrop.verticalPosition = PanelBackdropSettings.default.verticalPosition }
                        } label: {
                            Image(appSymbol: "arrow.counterclockwise", pointSize: 11)
                        }
                        .buttonStyle(IconOnlyButtonStyle())
                        .disabled(abs(backdrop.verticalPosition - PanelBackdropSettings.default.verticalPosition) < 0.005)
                        .help(L("恢复垂直居中", "Reset to center"))
                    }
                }

                SettingsDivider()

                SettingsRow(
                    title: L("模糊", "Blur"),
                    help: L("轻度模糊背景，让文字更清晰。", "Softens the backdrop for readability.")
                ) {
                    HStack(spacing: 8) {
                        Slider(value: backdropBlurRadiusBinding, in: PanelBackdropPolicy.blurRadiusRange)
                            .frame(width: 180)
                            .accessibilityLabel(L("模糊", "Blur"))
                            .accessibilityValue("\(Int(backdrop.blurRadius.rounded())) pt")
                        Text("\(Int(backdrop.blurRadius.rounded())) pt")
                            .font(.system(size: 11, weight: .medium, design: .monospaced))
                            .foregroundStyle(PanelDesign.textMuted)
                            .frame(width: 36, alignment: .trailing)
                        Button {
                            appState.updateSettings { $0.panelBackdrop.blurRadius = 0 }
                        } label: {
                            Image(appSymbol: "arrow.counterclockwise", pointSize: 11)
                        }
                        .buttonStyle(IconOnlyButtonStyle())
                        .disabled(backdrop.blurRadius < 0.05)
                        .help(L("关闭模糊", "Reset blur"))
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

    private var themeBinding: Binding<AppTheme> {
        Binding {
            appState.settings.theme
        } set: { value in
            appState.updateSettings { $0.theme = value }
        }
    }

    private var panelBackdropImageDetail: String {
        guard appState.settings.panelBackdrop.hasImage else {
            return L("支持 PNG / JPG / WebP / HEIC", "PNG, JPG, WebP, or HEIC")
        }
        if let size = backdropStore.sourcePixelSize, size.width > 0, size.height > 0 {
            return "\(Int(size.width)) × \(Int(size.height)) px"
        }
        return L("已设置", "Selected")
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

    private var surfaceSolidityBinding: Binding<Double> {
        Binding(
            get: { appState.settings.surfaceSolidity },
            set: { value in
                // 滑动时按 5% 一档取整，避免每个像素都写一次设置。
                let stepped = (value * 20).rounded() / 20
                guard stepped != appState.settings.surfaceSolidity else { return }
                appState.updateSettings { $0.surfaceSolidity = stepped }
            }
        )
    }

    private var surfaceSolidityDetail: String {
        let value = appState.settings.surfaceSolidity
        return value == 0 ? L("主题原样", "Theme Default") : L("调实 \(Int((value * 100).rounded()))%", "Opacity +\(Int((value * 100).rounded()))%")
    }
}

/// Horizontal strip preview in Settings › Appearance showing the live cropped backdrop,
/// theme scrim readability, and mini clothesline cutout silhouette.
private struct PanelBackdropSettingsPreviewBar: View {
    @ObservedObject var backdropStore: PanelBackdropImageStore
    let settings: PanelBackdropSettings
    let reduceTransparency: Bool
    @Environment(\.displayScale) private var displayScale

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: 8, style: .continuous)
        let scrimAlpha = PanelBackdropPolicy.scrimOpacity(
            intensity: settings.imageIntensity,
            isDark: PanelDesign.isDark,
            reduceTransparency: reduceTransparency
        )
        let showBackdrop = settings.enabled && !reduceTransparency

        GeometryReader { proxy in
            let size = proxy.size
            ZStack {
                Canvas { context, canvasSize in
                    let tile: CGFloat = 8
                    let light = PanelDesign.isDark ? Color(white: 0.19) : Color(white: 0.94)
                    let dark = PanelDesign.isDark ? Color(white: 0.14) : Color(white: 0.88)
                    context.fill(Path(CGRect(origin: .zero, size: canvasSize)), with: .color(light))
                    var alt = Path()
                    var row = 0
                    for y in stride(from: CGFloat.zero, to: canvasSize.height, by: tile) {
                        var col = 0
                        for x in stride(from: CGFloat.zero, to: canvasSize.width, by: tile) {
                            if (row + col).isMultiple(of: 2) {
                                alt.addRect(CGRect(x: x, y: y, width: tile, height: tile))
                            }
                            col += 1
                        }
                        row += 1
                    }
                    context.fill(alt, with: .color(dark))
                }

                VStack(spacing: 6) {
                    miniCutout(
                        image: showBackdrop ? backdropStore.previewImage : nil,
                        stripSize: size,
                        scrimColor: PanelDesign.bgElevated,
                        scrimAlpha: scrimAlpha,
                        cornerRadius: 10
                    ) {
                        HStack(spacing: 6) {
                            Circle()
                                .fill(PanelDesign.accent)
                                .frame(width: 5, height: 5)
                            RoundedRectangle(cornerRadius: 2)
                                .fill(PanelDesign.textPrimary.opacity(0.65))
                                .frame(width: 62, height: 4)
                            RoundedRectangle(cornerRadius: 2)
                                .fill(PanelDesign.textMuted.opacity(0.5))
                                .frame(width: 22, height: 4)
                        }
                        .padding(.horizontal, 12)
                    }
                    .frame(width: 148, height: 20)

                    Rectangle()
                        .fill(PanelDesign.isDark ? Color.white.opacity(0.32) : Color.black.opacity(0.22))
                        .frame(height: 1.5)
                        .padding(.horizontal, 8)

                    HStack(spacing: 10) {
                        ForEach(0..<3, id: \.self) { index in
                            miniCutout(
                                image: showBackdrop ? backdropStore.previewImage : nil,
                                stripSize: size,
                                scrimColor: PanelDesign.cardFill,
                                scrimAlpha: scrimAlpha,
                                cornerRadius: 6
                            ) {
                                VStack(alignment: .leading, spacing: 4) {
                                    RoundedRectangle(cornerRadius: 2)
                                        .fill(PanelDesign.textPrimary.opacity(0.75))
                                        .frame(width: index == 1 ? 74 : 60, height: 5)
                                    RoundedRectangle(cornerRadius: 2)
                                        .fill(PanelDesign.textMuted.opacity(0.55))
                                        .frame(width: index == 0 ? 52 : 68, height: 4)
                                    Spacer(minLength: 0)
                                    RoundedRectangle(cornerRadius: 2)
                                        .fill(PanelDesign.accent.opacity(index == 0 ? 0.85 : 0.35))
                                        .frame(width: 26, height: 3)
                                }
                                .padding(8)
                                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
                            }
                            .frame(width: 110, height: 54)
                        }
                    }
                }
                .padding(.vertical, 8)
            }
            .coordinateSpace(name: "PanelBackdropSettingsPreview")
            .onAppear {
                backdropStore.prepareSettingsPreview(size: size, displayScale: displayScale)
            }
            .onChange(of: size) { _, newSize in
                backdropStore.prepareSettingsPreview(size: newSize, displayScale: displayScale)
            }
            .onChange(of: displayScale) { _, newScale in
                backdropStore.prepareSettingsPreview(size: size, displayScale: newScale)
            }
            .onChange(of: settings) { _, _ in
                backdropStore.prepareSettingsPreview(size: size, displayScale: displayScale)
            }
        }
        .frame(height: 104)
        .clipShape(shape)
        .overlay(shape.stroke(PanelDesign.hairline, lineWidth: 1))
    }

    private func miniCutout<Content: View>(
        image: NSImage?,
        stripSize: CGSize,
        scrimColor: Color,
        scrimAlpha: Double,
        cornerRadius: CGFloat,
        @ViewBuilder content: () -> Content
    ) -> some View {
        let shape = RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
        let panelSize = stripSize
        return content()
            .background {
                ZStack {
                    if let image, panelSize.width > 0, panelSize.height > 0 {
                        Color.clear
                            .overlay {
                                Image(nsImage: image)
                                    .resizable()
                                    .interpolation(.high)
                                    .frame(width: panelSize.width, height: panelSize.height)
                                    .visualEffect { content, proxy in
                                        let frame = proxy.frame(in: .named("PanelBackdropSettingsPreview"))
                                        return content.offset(
                                            x: panelSize.width * 0.5 - frame.midX,
                                            y: panelSize.height * 0.5 - frame.midY
                                        )
                                    }
                            }
                        ViewportBackdropColor.solid(scrimColor).opacity(scrimAlpha)
                    } else {
                        ViewportBackdropColor.solid(scrimColor)
                    }
                }
                .clipShape(shape)
            }
            .overlay(shape.stroke(PanelDesign.hairline, lineWidth: 0.75))
            .shadow(color: Color.black.opacity(0.18), radius: 3, x: 0, y: 1.5)
    }
}
