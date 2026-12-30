import AppKit
import PastePlusCore
import SwiftUI

/// 记录的颜色识别信息。颜色值记录在卡片里以实色色块呈现。
struct HistoryRecordColorInfo {
    let color: PickedColor
    let fill: Color
    let ink: Color
    let mutedInk: Color

    init?(record: ClipboardRecord) {
        guard record.kind == .text else { return nil }
        let candidate = record.text ?? record.preview
        // 颜色值（#RRGGBB、rgb()、hsl() 等）都很短。长文本不可能是颜色，
        // 直接跳过：这个初始化在每张卡片每次重绘时都会执行，
        // 对一大段复制来的文本做解析是纯粹的浪费。
        guard candidate.utf8.count <= 80,
              let color = PickedColorParsing.parse(candidate) else {
            return nil
        }
        self.color = color
        fill = Color(
            red: Double(color.r) / 255,
            green: Double(color.g) / 255,
            blue: Double(color.b) / 255
        )
        // Readable ink on the color fill (dark on light swatches, light on dark).
        ink = PickedColorParsing.prefersDarkForeground(color) ? Color.black.opacity(0.88) : Color.white.opacity(0.95)
        mutedInk = ink.opacity(0.72)
    }
}

/// 历史记录卡片的内容部分：类型、时间、预览、来源与长度。
///
/// 标准卡片栏与晾衣架的相纸外壳不同，但内容语义一致，因此共用这一份渲染。
struct HistoryCardContent: View {
    var record: ClipboardRecord
    var colorInfo: HistoryRecordColorInfo?

    /// 直接订阅主题控制器：只靠环境值时，按钮样式等被 SwiftUI 缓存的部分
    /// 切换主题后不会重画，要等悬停之类的内部状态变化才更新。
    @ObservedObject private var themeController = PanelThemeController.shared
    @Environment(\.isHistoryMultiSelecting) private var isMultiSelecting
    @Environment(\.showsHistoryPreviewButton) private var showsPreviewButton
    private var themeRevision: UInt { themeController.revision }
    @State private var fileSummary: FileRecordSummary?
    @State private var fileCheck = 0

    private struct FileCheck: Hashable {
        var record: ClipboardRecord.ID
        var number: Int
    }

    private var isColorCard: Bool { colorInfo != nil }

    private var primaryInk: Color { colorInfo?.ink ?? PanelDesign.textPrimary }
    private var mutedInk: Color { colorInfo?.mutedInk ?? PanelDesign.textMuted }
    private var kindTint: Color { colorInfo?.ink.opacity(0.75) ?? record.kind.panelTint }

    var body: some View {
        let _ = themeRevision
        content
            .onReceive(SyncController.shared.$receivedSize.dropFirst()) { _ in
                // 面板一直留着，收到的文件被清理后，卡片要跟着写明。
                if record.kind == .file { fileCheck &+= 1 }
            }
            .task(id: FileCheck(record: record.id, number: fileCheck)) {
                guard record.kind == .file else { return }
                let paths = record.filePaths
                fileSummary = await Task.detached(priority: .utility) {
                    FileRecordSupport.summary(for: paths)
                }.value
            }
    }

    private var content: some View {
        VStack(alignment: .leading, spacing: 0) {
            header
                .padding(.horizontal, 12)
                .padding(.top, 10)
                .padding(.bottom, 6)

            preview
                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
                .padding(.horizontal, 12)

            footer
                .padding(.horizontal, 12)
                .padding(.top, 8)
                .padding(.bottom, 10)
        }
    }

    /// File cards show the specific type (e.g. "PDF 文档") instead of the generic "文件".
    private var headerTitle: String {
        if isColorCard { return L("颜色", "Color") }
        if record.kind == .file { return fileSummary?.typeTitle ?? record.kind.panelTitle }
        return record.kind.panelTitle
    }

    private var isFile: Bool { record.kind == .file }

    private var formattingState: ClipboardTextFormattingState {
        guard !isFile, !isColorCard else { return .none }
        return ClipboardTextFormattingState.state(for: record)
    }

    private dynamic var header: ViewPart<some View> { ViewPart {
        // File headers carry a specific type plus a size, so they use smaller type and tighter
        // spacing, and never truncate with "…" on the narrow clothesline cards.
        HStack(alignment: .center, spacing: isFile ? 5 : 6) {
            Text(headerTitle)
                .font(.system(size: isFile ? 11 : 12, weight: .semibold))
                .foregroundStyle(isColorCard ? primaryInk : (fileSummary?.isMissing == true ? PanelDesign.warning : kindTint))
                .lineLimit(1)
                .fixedSize(horizontal: true, vertical: false)
                .layoutPriority(2)
            if let badgeTitle = formattingState.badgeTitle {
                let badgeTint = formattingState.isMarkup ? PanelDesign.accent : PanelDesign.kindText
                Text(badgeTitle)
                    .font(.system(size: 10, weight: .medium))
                    .foregroundStyle(PanelDesign.textPrimary)
                    .lineLimit(1)
                    .fixedSize(horizontal: true, vertical: false)
                    .padding(.horizontal, 5)
                    .padding(.vertical, 1)
                    .background(badgeTint.opacity(0.12))
                    .clipShape(PanelChromeShape(role: .capsule))
                    .overlay(
                        PanelChromeShape(role: .capsule)
                            .strokeBorder(badgeTint.opacity(0.36), lineWidth: 1)
                    )
                    .help(formattingState.tooltip)
                    .layoutPriority(1.5)
            }
            if let size = fileSummary?.sizeText {
                Text(size)
                    .font(.system(size: 10, weight: .medium))
                    .foregroundStyle(mutedInk)
                    .lineLimit(1)
                    .fixedSize(horizontal: true, vertical: false)
                    .layoutPriority(1)
            }
            Text(record.panelRelativeAge)
                .font(.system(size: 10, weight: .medium))
                .foregroundStyle(mutedInk)
                .lineLimit(1)
            Spacer(minLength: isFile ? 0 : 4)
            if record.isFavorite {
                Image(appSymbol: "star.fill", pointSize: 10)
                    .foregroundStyle(isColorCard ? mutedInk : PanelDesign.warning)
                    .help(L("已收藏", "Favorited"))
            }
            if isMultiSelecting {
                // 多选模式下右上角放勾选圆，隐藏贴边装饰图标并让出宽度，避免叠打。
                Color.clear
                    .frame(width: MultiSelectCheckmark.side + 4, height: 14)
            } else if isColorCard {
                PanelChromeShape(role: .card, corner: min(3, PanelDesign.mediaCorner))
                    .fill(primaryInk.opacity(0.12))
                    .frame(width: 14, height: 14)
                    .overlay(
                        PanelChromeShape(role: .card, corner: min(3, PanelDesign.mediaCorner))
                            .stroke(primaryInk.opacity(0.45), lineWidth: 1)
                    )
            } else if !isFile {
                AppIcon(
                    systemName: record.kind.panelFooterIcon,
                    size: .xs,
                    style: .plain,
                    foregroundColor: PanelDesign.textDim
                )
            }
        }
    } }

    @ViewBuilder
    private var preview: some View {
        switch record.kind {
        case .image:
            // 卡片图片区域在 2× Retina 下约 304×212 px，320px 既保持清晰又比 512px 省 2.5–4× 内存。
            AsyncImagePreview(path: record.imagePath, maxPixelSize: 320) { image, didLoadPreview in
                if let image {
                    Image(nsImage: image)
                        .resizable()
                        .scaledToFit()
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                        .background(PanelDesign.bgHighlight)
                        .clipShape(PanelChromeShape(role: .card, corner: PanelDesign.mediaCorner))
                } else {
                    Label(
                        didLoadPreview ? L("图片文件不可用", "Image unavailable") : L("图片加载中", "Loading image"),
                        appSymbol: didLoadPreview ? "photo.badge.exclamationmark" : "photo"
                    )
                        .font(.system(size: 12, weight: .medium))
                        .foregroundStyle(PanelDesign.textMuted)
                }
            }
        case .link:
            VStack(alignment: .leading, spacing: 6) {
                if let host = record.urlString.flatMap(URL.init(string:))?.host() {
                    Label(host, appSymbol: "globe")
                        .font(.system(size: 11, weight: .semibold))
                        .foregroundStyle(PanelDesign.accentSecondary)
                }
                Text(record.preview)
                    .font(PanelDesign.bodyFont)
                    .lineSpacing(PanelDesign.bodyLineSpacing)
                    .foregroundStyle(PanelDesign.textPrimary)
                    .lineLimit(4)
            }
        case .file:
            FileRecordPreview(record: record, summary: fileSummary)
        case .text:
            Text(record.preview)
                .font(colorInfo == nil ? PanelDesign.bodyFont : .system(size: 13, weight: .semibold, design: .monospaced))
                .lineSpacing(PanelDesign.bodyLineSpacing)
                .foregroundStyle(colorInfo == nil ? PanelDesign.textPrimary : primaryInk)
                .lineLimit(5)
        }
    }

    private var footer: some View {
        HStack(spacing: 6) {
            SourceApplicationBadge(source: record.source)
            Spacer(minLength: 4)
            Text(record.panelCharacterCountText)
                .lineLimit(1)
                .opacity(showsPreviewButton ? 0 : 1)
                .overlay(alignment: .trailing) {
                    if showsPreviewButton { HistoryCardPreviewButton(ink: primaryInk) }
                }
        }
        .font(.system(size: 10, weight: .medium))
        .foregroundStyle(mutedInk)
    }
}

/// 卡片右下角的预览按钮。只负责样子，点击由盖在卡片上的拖拽源代收。
struct HistoryCardPreviewButton: View {
    /// 能点的范围，从卡片右下角算起。比看到的大一圈。
    static let hitSide: CGFloat = 40

    var ink: Color

    var body: some View {
        Image(appSymbol: "eye", pointSize: 13)
            .foregroundStyle(ink)
            .frame(width: PanelDesign.hitTargetMicro, height: PanelDesign.hitTargetMicro)
            .background(ink.opacity(0.12), in: PanelChromeShape(role: .card, corner: min(PanelDesign.hitTargetMicro / 2, PanelTheme.current.recipe.metrics.cardCorner)))
            .fixedSize()
            // 往上收一点，不压住晾衣架卡片底边的收藏夹色带。
            .offset(y: -4)
            .frame(width: 0, height: 0, alignment: .trailing)
            .help(L("预览（空格）", "Preview (Space)"))
    }
}

/// 小面板里的眼睛。压在文字或图片上面，所以带实色底。
struct CompactPreviewButton: View {
    var body: some View {
        Image(appSymbol: "eye", pointSize: 13)
            .foregroundStyle(PanelDesign.textPrimary)
            .frame(width: PanelDesign.hitTargetMicro, height: PanelDesign.hitTargetMicro)
            .background(ViewportBackdropColor.solid(PanelDesign.bgElevated), in: PanelChromeShape(role: .control, corner: PanelDesign.tileCorner))
            .overlay(PanelChromeBorder(role: .control, color: PanelDesign.borderSubtle, calibrationColor: PanelDesign.accent, corner: PanelDesign.tileCorner))
            .help(L("预览（空格）", "Preview (Space)"))
    }
}
