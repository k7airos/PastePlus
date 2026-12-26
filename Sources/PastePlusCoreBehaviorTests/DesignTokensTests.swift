import Foundation
import PastePlusCore

extension PastePlusCoreBehaviorTests {
    private struct DesignTokensDocument: Decodable {
        struct Spacing: Decodable {
            let xs: Double
            let sm: Double
            let md: Double
            let lg: Double
            let xl: Double
            let twoXL: Double

            private enum CodingKeys: String, CodingKey {
                case xs, sm, md, lg, xl
                case twoXL = "2xl"
            }
        }

        struct ControlHeights: Decodable {
            let microHitTarget: Double
            let compact: Double
            let standard: Double
            let prominent: Double
        }

        struct SettingsLayout: Decodable {
            let compactDropdownWidth: Double
            let sidebarWidth: Double
            let contentMaxWidth: Double
            let rowHorizontalInset: Double
            let rowMinHeightSingle: Double
            let rowMinHeightDouble: Double
            let slotCompactWidth: Double
            let slotStandardWidth: Double
            let slotWideWidth: Double
        }

        struct FontStep: Decodable {
            let size: Double
            let lineHeight: Double
            let rowTitleLineHeight: Double?
        }

        struct Typography: Decodable {
            let minFontSize: Double
            let scale: [String: FontStep]
        }

        struct States: Decodable {
            let disabledOpacity: Double
            let cardSelectedBorderOpacity: Double
            let controlSelectedBorderOpacity: Double
        }

        struct StyleTokens: Decodable {
            let panelCorner: Double
            let popoverCorner: Double
            let cardCorner: Double
            let hangingCardCorner: Double
            let tileCorner: Double
            let controlCorner: Double
            let segmentedThumbCorner: Double
            let themePreviewCorner: Double
            let mediaCorner: Double
            let selectionBorderWidth: Double
        }

        struct PaletteTokens: Decodable {
            let nameZh: String
            let nameEn: String
            let style: String
            let appearance: String
            let bgBase: String
            let bgElevated: String
            let bgElevatedAlpha: Double?
            let bgHighlight: String
            let bgHighlightAlpha: Double?
            let bgHover: String
            let bgHoverAlpha: Double?
            let textPrimary: String
            let textSecondary: String
            let textMuted: String
            let textDim: String
            let accent: String
            let accentSecondary: String?
            let accentForeground: String
            let danger: String
            let dangerFill: String
            let dangerForeground: String
            let success: String
            let successForeground: String
            let warning: String
            let kindText: String?
            let kindLink: String?
            let kindImage: String?
            let qrTint: String?
        }

        let version: String
        let spacing: Spacing
        let controlHeights: ControlHeights
        let settingsLayout: SettingsLayout
        let typography: Typography
        let states: States
        let styles: [String: StyleTokens]
        let palettes: [String: PaletteTokens]
    }

    private struct SRGB {
        let r: Double
        let g: Double
        let b: Double

        init(hex: String) throws {
            let trimmed = hex.hasPrefix("#") ? String(hex.dropFirst()) : hex
            guard trimmed.count == 6, let raw = UInt32(trimmed, radix: 16) else {
                throw NSError(
                    domain: "DesignTokensTests",
                    code: 1,
                    userInfo: [NSLocalizedDescriptionKey: "Invalid hex color: \(hex)"]
                )
            }
            self.r = Double((raw >> 16) & 0xFF) / 255.0
            self.g = Double((raw >> 8) & 0xFF) / 255.0
            self.b = Double(raw & 0xFF) / 255.0
        }

        func blended(over bg: SRGB, alpha: Double) -> SRGB {
            SRGB(
                r: r * alpha + bg.r * (1.0 - alpha),
                g: g * alpha + bg.g * (1.0 - alpha),
                b: b * alpha + bg.b * (1.0 - alpha)
            )
        }

        private init(r: Double, g: Double, b: Double) {
            self.r = r
            self.g = g
            self.b = b
        }

        var relativeLuminance: Double {
            func linearize(_ c: Double) -> Double {
                c <= 0.04045 ? (c / 12.92) : pow((c + 0.055) / 1.055, 2.4)
            }
            return 0.2126 * linearize(r) + 0.7152 * linearize(g) + 0.0722 * linearize(b)
        }

        static func contrastRatio(_ a: SRGB, _ b: SRGB) -> Double {
            let l1 = a.relativeLuminance
            let l2 = b.relativeLuminance
            return (max(l1, l2) + 0.05) / (min(l1, l2) + 0.05)
        }
    }

    private static func sourceBlock(_ source: String, from start: String, to end: String) -> String {
        guard let head = source.range(of: start),
              let tail = source.range(of: end, range: head.upperBound..<source.endIndex)
        else { return "" }
        return String(source[head.lowerBound..<tail.upperBound])
    }

    /// 把 `name: Color(...)` 归一成 `RRGGBB@alpha`，只认色值目录里用到的几种写法。
    private static func sourceColor(_ block: String, _ name: String) -> String? {
        let pattern = "\\b\(name): Color(?:\\(hex: 0x([0-9A-Fa-f]{6})(?:, opacity: ([0-9.]+))?\\)|\\.(white|black))(?:\\.opacity\\(([0-9.]+)\\))?"
        guard let regex = try? NSRegularExpression(pattern: pattern),
              let match = regex.firstMatch(in: block, range: NSRange(block.startIndex..., in: block))
        else { return nil }
        func group(_ index: Int) -> String? {
            Range(match.range(at: index), in: block).map { String(block[$0]) }
        }
        let hex = group(1)?.uppercased() ?? (group(3) == "white" ? "FFFFFF" : "000000")
        let alpha = (group(2) ?? group(4)).flatMap(Double.init) ?? 1.0
        return "\(hex)@\(alpha)"
    }

    private static func sourceNumber(_ source: String, after prefixPattern: String) -> Double? {
        guard let range = source.range(of: prefixPattern + "[0-9]+(\\.[0-9]+)?", options: .regularExpression),
              let value = source[range].range(of: "[0-9]+(\\.[0-9]+)?$", options: .regularExpression)
        else { return nil }
        return Double(source[range][value])
    }

    /// 历史、晾衣架与菜单栏下拉的布局数值和「收藏」页键盘顺序。
    private static func waveTwoLayoutContractsPass() {
        expectTrue((200...240).contains(HistoryPanelLayout.searchFieldWidth))
        // 色带要让开 2pt 选中边框。
        expectTrue(HistoryPanelLayout.membershipStripeTopInset >= 4)
        expectTrue(ClotheslineLayout.membershipStripeBottomInset >= 4)
        // 28pt 控件上下至少各留 6pt，不能贴着工具条边框。
        expectTrue(ClotheslineLayout.toolbarCapsuleHeight >= 28 + 6 * 2)
        expectEqual(ClotheslineLayout.toolbarViewportMargin, 32)
        // 工具条距面板顶边 6pt，下沿与横杆区之间也要留空。
        expectTrue(6 + ClotheslineLayout.toolbarCapsuleHeight + 4 <= ClotheslineLayout.toolbarZoneHeight)
        expectEqual(MenuBarDropdownLayout.folderTileHeight, 56)
        expectTrue((64...72).contains(MenuBarDropdownLayout.favoriteCardHeight))
        expectEqual(MenuBarDropdownLayout.favoriteThumbnailSide, 44)

        // 3 个收藏夹（两列两行）+ 2 条收藏。
        func move(_ index: Int, _ direction: MenuBarDropdownLayout.SelectionMove) -> Int {
            MenuBarDropdownLayout.favoritesIndex(from: index, move: direction, folderCount: 3, total: 5)
        }
        expectEqual(move(0, .down), 2)
        expectEqual(move(1, .down), 2)
        expectEqual(move(2, .down), 3)
        expectEqual(move(3, .down), 4)
        expectEqual(move(4, .down), 4)
        expectEqual(move(4, .up), 3)
        expectEqual(move(3, .up), 2)
        expectEqual(move(2, .up), 0)
        expectEqual(move(0, .up), 0)
        expectEqual(move(0, .right), 1)
        expectEqual(move(2, .right), 2)
        expectEqual(move(3, .right), 3)
        expectEqual(move(3, .left), 3)
        // 只有收藏夹、只有收藏、空列表。
        expectEqual(MenuBarDropdownLayout.favoritesIndex(from: 1, move: .down, folderCount: 2, total: 2), 1)
        expectEqual(MenuBarDropdownLayout.favoritesIndex(from: 0, move: .up, folderCount: 0, total: 3), 0)
        expectEqual(MenuBarDropdownLayout.favoritesIndex(from: 0, move: .down, folderCount: 0, total: 0), 0)
    }

    static func designTokensAndContrastContractsPass() throws {
        let testFileURL = URL(fileURLWithPath: #filePath)
        let repoRoot = testFileURL
            .deletingLastPathComponent() // PastePlusCoreBehaviorTests
            .deletingLastPathComponent() // Sources
            .deletingLastPathComponent() // repo root
        let tokensURL = repoRoot.appendingPathComponent("docs/design-tokens.json")
        let data = try Data(contentsOf: tokensURL)
        let doc = try JSONDecoder().decode(DesignTokensDocument.self, from: data)

        // 1. 间距、高度、布局与核心常量对齐
        expectEqual(doc.spacing.xs, 4)
        expectEqual(doc.spacing.sm, 8)
        expectEqual(doc.spacing.md, 12)
        expectEqual(doc.spacing.lg, 16)
        expectEqual(doc.spacing.xl, 20)
        expectEqual(doc.spacing.twoXL, 24)
        expectTrue(doc.controlHeights.microHitTarget >= 24)
        expectEqual(doc.controlHeights.compact, 28)
        expectEqual(doc.controlHeights.standard, 30)
        expectEqual(doc.controlHeights.prominent, 32)
        expectEqual(doc.settingsLayout.compactDropdownWidth, MenuBarDropdownLayout.preferredWidth)
        expectEqual(doc.states.disabledOpacity, 0.40)
        waveTwoLayoutContractsPass()
        // 设置与拼图窗口尺寸
        expectEqual(SettingsWindowLayout.defaultWidth, 812)
        expectEqual(SettingsWindowLayout.defaultHeight, 600)
        expectEqual(SettingsWindowLayout.sidebarWidth, 212)
        expectEqual(SettingsWindowLayout.contentMaxWidth, 600)
        expectTrue(SettingsWindowLayout.minimumWidth <= SettingsWindowLayout.defaultWidth)
        expectTrue(CollageWindowLayout.minimumWidth == 940 && CollageWindowLayout.minimumHeight == 600)

        // 2. 纯整数字号阶梯（全局下限 10，禁半像素）
        expectEqual(doc.typography.minFontSize, 10)
        let expectedFontRoles: Set<String> = [
            "pageTitle", "sectionTitle", "body", "label", "caption", "mono", "micro"
        ]
        expectEqual(Set(doc.typography.scale.keys), expectedFontRoles)
        for (role, step) in doc.typography.scale {
            expectEqual(step.size.rounded(), step.size, "字号 \(role) 必须为整数: \(step.size)")
            expectTrue(step.size >= doc.typography.minFontSize, "字号 \(role) 不得小于 10: \(step.size)")
            expectEqual(step.lineHeight.rounded(), step.lineHeight, "行高 \(role) 必须为整数: \(step.lineHeight)")
            expectTrue(step.lineHeight > step.size, "行高 \(role) 必须大于字号")
            if let rowTitleLH = step.rowTitleLineHeight {
                expectEqual(rowTitleLH.rounded(), rowTitleLH, "行标题行高必须为整数")
                expectTrue(rowTitleLH > step.size)
            }
        }

        // 3. 5 套形态同心圆角与描边宽度契约
        let expectedStyles: Set<String> = ["standard", "glass", "cyberpunk", "pixel", "brutalism"]
        expectEqual(Set(doc.styles.keys), expectedStyles)
        for (styleID, style) in doc.styles {
            expectTrue(style.panelCorner >= style.popoverCorner, "\(styleID) panelCorner >= popoverCorner")
            expectTrue(style.popoverCorner >= style.cardCorner, "\(styleID) popoverCorner >= cardCorner")
            expectEqual(style.cardCorner, style.hangingCardCorner, "\(styleID) cardCorner == hangingCardCorner")
            expectTrue(style.cardCorner >= style.tileCorner, "\(styleID) cardCorner >= tileCorner")
            expectTrue(style.controlCorner >= style.segmentedThumbCorner, "\(styleID) controlCorner >= segmentedThumbCorner")
            if styleID == "pixel" || styleID == "brutalism" {
                expectEqual(style.panelCorner, 0, "\(styleID) 圆角必须归零")
                expectEqual(style.cardCorner, 0, "\(styleID) 卡片圆角必须归零")
                expectEqual(style.selectionBorderWidth, 2.0, "\(styleID) 选中边宽为 2.0")
            } else {
                expectEqual(style.selectionBorderWidth, 1.5, "\(styleID) 选中边宽为 1.5")
            }
        }

        // 4. 全 9 套配色 WCAG 2.1 AA（≥ 4.5）与 UI 图形边界（≥ 3.0）严格数学校验
        let expectedPalettes: Set<String> = [
            "ink", "paper", "sakura", "glassLight", "glassDark",
            "cyberNight", "pixelNight", "brutalDark", "brutalLight"
        ]
        expectEqual(Set(doc.palettes.keys), expectedPalettes)

        let cardBorderAlpha = doc.states.cardSelectedBorderOpacity
        for (id, p) in doc.palettes {
            let bgBase = try SRGB(hex: p.bgBase)
            let bgElevated = try SRGB(hex: p.bgElevated).blended(over: bgBase, alpha: p.bgElevatedAlpha ?? 1.0)
            let bgHighlight = try SRGB(hex: p.bgHighlight).blended(over: bgBase, alpha: p.bgHighlightAlpha ?? 1.0)
            let bgHover = try SRGB(hex: p.bgHover).blended(over: bgBase, alpha: p.bgHoverAlpha ?? 1.0)

            let textPrimary = try SRGB(hex: p.textPrimary)
            let textSecondary = try SRGB(hex: p.textSecondary)
            let textMuted = try SRGB(hex: p.textMuted)
            let accent = try SRGB(hex: p.accent)
            let accentFg = try SRGB(hex: p.accentForeground)
            let danger = try SRGB(hex: p.danger)
            let dangerFill = try SRGB(hex: p.dangerFill)
            let dangerFg = try SRGB(hex: p.dangerForeground)
            let success = try SRGB(hex: p.success)
            let successFg = try SRGB(hex: p.successForeground)

            func assertTextAA(_ fg: SRGB, _ bg: SRGB, _ label: String) {
                let ratio = SRGB.contrastRatio(fg, bg)
                expectTrue(ratio >= 4.5, "[\(id)] \(label) 对比度 \(String(format: "%.2f", ratio)) < 4.5")
            }
            func assertUIAA(_ fg: SRGB, _ bg: SRGB, _ label: String) {
                let ratio = SRGB.contrastRatio(fg, bg)
                expectTrue(ratio >= 3.0, "[\(id)] \(label) 对比度 \(String(format: "%.2f", ratio)) < 3.0")
            }

            for (surfaceName, surface) in [("bgElevated", bgElevated), ("bgHighlight", bgHighlight), ("bgHover", bgHover)] {
                assertTextAA(textPrimary, surface, "textPrimary/\(surfaceName)")
                assertTextAA(textSecondary, surface, "textSecondary/\(surfaceName)")
                assertTextAA(textMuted, surface, "textMuted/\(surfaceName)")
            }

            assertTextAA(accentFg, accent, "accentForeground/accent")
            assertTextAA(accent, bgElevated, "accent/bgElevated")
            assertTextAA(dangerFg, dangerFill, "dangerForeground/dangerFill")
            assertTextAA(danger, bgElevated, "danger/bgElevated")
            assertTextAA(successFg, success, "successForeground/success")
            assertTextAA(success, bgElevated, "success/bgElevated")

            // 搜索框与输入框的占位文字（textMuted）压在输入框底色上
            let isDarkGlass = p.style == "glass" && p.appearance == "dark"
            let wellColor = try SRGB(hex: "#080A0F")
            var fieldFills = [("fieldFill", isDarkGlass ? wellColor.blended(over: bgElevated, alpha: 0.52) : bgHighlight)]
            if p.style == "glass" {
                // 原生液态玻璃下的内凹底色，透明度随面板不透明度变化。
                let base = isDarkGlass ? wellColor : try SRGB(hex: p.bgHighlight)
                for opacity in [0.0, 0.5, 1.0] {
                    let alpha = NativeLiquidGlassPolicy.recessedWellAlpha(surfaceOpacity: opacity, isDark: isDarkGlass)
                    fieldFills.append(("recessedWell@\(opacity)", base.blended(over: bgElevated, alpha: alpha)))
                }
            }
            for (name, fill) in fieldFills {
                assertTextAA(textMuted, fill, "占位文字/\(name)")
            }

            // 语义色胶囊：文字压在自身 @0.10 叠 bgElevated 的合成底上
            let capsuleSemantics = [
                ("danger", danger), ("success", success), ("warning", try SRGB(hex: p.warning))
            ]
            for (name, color) in capsuleSemantics {
                assertTextAA(color, color.blended(over: bgElevated, alpha: 0.10), "\(name)/自身胶囊底")
            }

            // 实底按钮三态：Hover / Pressed 叠前景反色
            let black = try SRGB(hex: "#000000")
            let white = try SRGB(hex: "#FFFFFF")
            let solidButtons = [
                ("accent", accent, accentFg), ("dangerFill", dangerFill, dangerFg), ("success", success, successFg)
            ]
            for (name, fill, foreground) in solidButtons {
                let inverse = foreground.relativeLuminance > 0.18 ? black : white
                for (state, alpha) in [("常态", 0.0), ("悬停", 0.08), ("按下", 0.14)] {
                    assertTextAA(foreground, inverse.blended(over: fill, alpha: alpha), "\(name) 实底按钮\(state)")
                }
            }

            // 选中描边两级权重：Tier A (1.0) 与 Tier B (0.80) 全线 ≥ 3.0
            assertUIAA(accent, bgBase, "accent@1.0/bgBase")
            assertUIAA(accent, bgElevated, "accent@1.0/bgElevated")
            assertUIAA(accent.blended(over: bgBase, alpha: cardBorderAlpha), bgBase, "accent@0.80/bgBase")
            assertUIAA(accent.blended(over: bgElevated, alpha: cardBorderAlpha), bgElevated, "accent@0.80/bgElevated")

            // 可选语义扩展色（如 sakura 全 10 语义色）
            let optionalSemantics: [(String, String?)] = [
                ("accentSecondary", p.accentSecondary),
                ("warning", p.warning),
                ("kindText", p.kindText),
                ("kindLink", p.kindLink),
                ("kindImage", p.kindImage),
                ("qrTint", p.qrTint)
            ]
            for (name, hexOpt) in optionalSemantics {
                if let hex = hexOpt {
                    assertTextAA(try SRGB(hex: hex), bgElevated, "\(name)/bgElevated")
                }
            }
        }

        // 5. macOS PanelDesign.swift 与 docs/design-tokens.json 零漂移
        // PanelDesign 在可执行 target 里，测试无法 import，按源码逐项解析比对。
        let appSources = repoRoot.appendingPathComponent("Sources/PastePlus")
        let design = try String(contentsOf: appSources.appendingPathComponent("PanelDesign.swift"), encoding: .utf8)

        // 占位文字不用系统默认色：搜索框、输入框、密钥框都显式走 textMuted。
        let components = try String(contentsOf: appSources.appendingPathComponent("PanelComponents.swift"), encoding: .utf8)
        expectEqual(components.components(separatedBy: "prompt: .panelPlaceholder(placeholder)").count - 1, 3)
        expectTrue(components.contains("Text(value).foregroundStyle(PanelDesign.textMuted)"))
        let dropdown = try String(contentsOf: appSources.appendingPathComponent("MenuBarDropdownView.swift"), encoding: .utf8)
        expectEqual(dropdown.components(separatedBy: "prompt: .panelPlaceholder(").count - 1, 2)

        expectFalse(design.contains("Font.custom("), "禁止硬编码缺中文字形的自定义字体（Impact / Menlo）")
        expectFalse(design.contains(".italic()"), "Cyberpunk 禁止斜体标题")

        for (id, p) in doc.palettes {
            let block = sourceBlock(design, from: "static let \(id)Palette = ThemePaletteDefinition(", to: "elevatedShadowOpacity")
            expectFalse(block.isEmpty, "PanelDesign.swift 缺少配色 \(id)")
            expectTrue(block.contains("nameZh: \"\(p.nameZh)\""), "[\(id)] 中文名与 json 不一致")
            expectTrue(block.contains("nameEn: \"\(p.nameEn)\""), "[\(id)] 英文名与 json 不一致")
            expectTrue(block.contains("style: .\(p.style),"), "[\(id)] 形态与 json 不一致")
            expectTrue(block.contains("appearance: .\(p.appearance),"), "[\(id)] 明暗与 json 不一致")

            let colors: [(String, String?, Double?)] = [
                ("bgBase", p.bgBase, nil), ("bgElevated", p.bgElevated, p.bgElevatedAlpha),
                ("bgHighlight", p.bgHighlight, p.bgHighlightAlpha), ("bgHover", p.bgHover, p.bgHoverAlpha),
                ("textPrimary", p.textPrimary, nil), ("textSecondary", p.textSecondary, nil),
                ("textMuted", p.textMuted, nil), ("textDim", p.textDim, nil),
                ("accent", p.accent, nil), ("accentSecondary", p.accentSecondary, nil),
                ("accentForeground", p.accentForeground, nil), ("danger", p.danger, nil),
                ("dangerFill", p.dangerFill, nil), ("dangerForeground", p.dangerForeground, nil),
                ("success", p.success, nil), ("successForeground", p.successForeground, nil),
                ("warning", p.warning, nil), ("kindText", p.kindText, nil),
                ("kindLink", p.kindLink, nil), ("kindImage", p.kindImage, nil), ("qrTint", p.qrTint, nil)
            ]
            for (name, hex, alpha) in colors {
                guard let hex else { continue }
                let expected = "\(hex.dropFirst().uppercased())@\(alpha ?? 1.0)"
                expectEqual(sourceColor(block, name), expected, "[\(id)] \(name) 与 json 不一致")
            }
        }

        let recipeNames = [
            "standard": "softRecipe", "glass": "glassRecipe", "cyberpunk": "cyberpunkRecipe",
            "pixel": "pixelRecipe", "brutalism": "brutalismRecipe"
        ]
        for (styleID, style) in doc.styles {
            let block = sourceBlock(design, from: "static let \(recipeNames[styleID] ?? "?") = ThemeRecipe(", to: "clotheslineFastener:")
            let metrics: [(String, Double)] = [
                ("panelCorner", style.panelCorner), ("popoverCorner", style.popoverCorner),
                ("cardCorner", style.cardCorner), ("hangingCardCorner", style.hangingCardCorner),
                ("tileCorner", style.tileCorner), ("controlCorner", style.controlCorner),
                ("segmentedThumbCorner", style.segmentedThumbCorner),
                ("themePreviewCorner", style.themePreviewCorner), ("mediaCorner", style.mediaCorner),
                ("selectionBorderWidth", style.selectionBorderWidth)
            ]
            for (name, value) in metrics {
                expectEqual(sourceNumber(block, after: "\(name): "), value, "[\(styleID)] \(name) 与 json 不一致")
            }
        }

        let fontVars = [
            "pageTitle": "pageTitleFont", "sectionTitle": "sectionTitleFont", "body": "bodyFont",
            "label": "labelFont", "caption": "captionFont", "mono": "utilityFont", "micro": "microFont"
        ]
        for (role, step) in doc.typography.scale {
            let block = sourceBlock(design, from: "static var \(fontVars[role] ?? "?"): Font {", to: "\n    }")
            expectEqual(sourceNumber(block, after: "size: "), step.size, "字号 \(role) 与 json 不一致")
        }

        let constants: [(String, Double)] = [
            ("hitTargetMicro", doc.controlHeights.microHitTarget),
            ("controlHeightCompact", doc.controlHeights.compact),
            ("controlHeightStandard", doc.controlHeights.standard),
            ("controlHeightProminent", doc.controlHeights.prominent),
            ("slotCompactWidth", doc.settingsLayout.slotCompactWidth),
            ("slotStandardWidth", doc.settingsLayout.slotStandardWidth),
            ("slotWideWidth", doc.settingsLayout.slotWideWidth),
            ("disabledOpacity", doc.states.disabledOpacity),
            ("cardSelectedBorderOpacity", doc.states.cardSelectedBorderOpacity)
        ]
        for (name, value) in constants {
            expectEqual(
                sourceNumber(design, after: "static let \(name): (?:CGFloat|Double) = "),
                value,
                "\(name) 与 json 不一致"
            )
        }

        // Token 与共享组件文件里写死的字号一律为整数且不小于 10
        let fontSizePattern = /(?:system\(size|pointSize):\s*([0-9]+(?:\.[0-9]+)?)/
        for file in ["PanelDesign", "PanelComponents", "AppIcon", "HistoryDeleteConfirmationDialog", "PasteQueueController"] {
            let source = try String(contentsOf: appSources.appendingPathComponent("\(file).swift"), encoding: .utf8)
            for match in source.matches(of: fontSizePattern) {
                let size = Double(match.1) ?? 0
                expectTrue(
                    size >= doc.typography.minFontSize && size.rounded() == size,
                    "\(file).swift 字号 \(match.1) 必须为不小于 10 的整数"
                )
            }
        }

        // 设置中心精修回归守护：像素按钮无文字阴影、12pt 主题卡禁 .black、配色芯片防截断、
        // 版本号跟随主题刷新、? 帮助按钮不撑高标题行、切主题同步搜索框光标色。
        let buttonInteractionBlock = sourceBlock(design, from: "private struct ThemeButtonInteraction", to: "struct IconOnlyButtonStyle")
        expectFalse(buttonInteractionBlock.contains(".shadow("), "ThemeButtonInteraction 禁止对按钮内容施加 .shadow 导致实底主按钮文字发糊")
        expectTrue(design.contains("scheduleFieldEditorCursorSync()"), "切主题后必须同步刷新活动输入框光标色")

        let themeCardFontBlock = sourceBlock(components, from: "private var optionTitleFont: Font", to: "struct SettingsThemePaletteInlineGrid")
        expectFalse(themeCardFontBlock.contains(".black"), "12pt 主题卡标题禁止使用 .black，避免中文发糊")

        let paletteGridBlock = sourceBlock(components, from: "struct SettingsThemePaletteInlineGrid", to: "private struct ThemePaletteOptionChip")
        expectTrue(paletteGridBlock.contains("itemCount == 4 ? 200 : 170"), "配色芯片网格须保证中英文在 812/700 宽下不截断")

        let helpButtonBlock = sourceBlock(components, from: "struct SettingsHelpButton", to: "struct SettingsGroup<Content: View>")
        expectTrue(helpButtonBlock.contains("PanelDesign.hitTargetMicro"), "SettingsHelpButton 须保持 ≥ 24×24 点击热区")
        expectTrue(helpButtonBlock.contains(".padding(.vertical, -5)"), "SettingsHelpButton 须通过负纵向内边距避免撑高标题行间距")

        let settingsPanelSource = try String(contentsOf: appSources.appendingPathComponent("SettingsPanelView.swift"), encoding: .utf8)
        let versionPillBlock = sourceBlock(settingsPanelSource, from: "private struct SettingsCopyableVersionPill", to: "private func copy()")
        expectTrue(versionPillBlock.contains("PanelThemeController.shared"), "左下角版本号须订阅主题控制器，切深色主题不残留浅色灰字")
        expectTrue(versionPillBlock.contains("PanelDesign.textMuted"), "左下角版本号须使用 textMuted，禁止 textDim")
    }
}
