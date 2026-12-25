import CoreGraphics
import Foundation
import PastePlusCore

/// 截图高斯模糊（隐私遮挡双模式）与聚光灯工具的核心行为与像素级回归测试。
enum BlurSpotlightTests {
    static func runAll() throws {
        try legacyConfigAndAnnotationDecodingFallsBackSafely()
        try gaussianBlurSmoothsSeamHasNoDarkEdgeHaloAndSupportsRestoreMask()
        try singleMultiAndOverlappingSpotlightsRenderUnifiedMaskAndLayerOrder()
        spotlightHitTestPriorityMoveResizeAndRecolorRules()
        try pinPersistenceRoundTripsBlurAndSpotlightAnnotations()
    }

    private static func fail(_ message: String) -> Never {
        fputs("BlurSpotlightTests FAILED: \(message)\n", stderr)
        exit(1)
    }

    private static func assertTrue(_ condition: Bool, _ message: String) {
        if !condition { fail(message) }
    }

    private static func assertEqual<T: Equatable>(_ actual: T, _ expected: T, _ message: String) {
        if actual != expected {
            fail("\(message) (actual=\(actual), expected=\(expected))")
        }
    }

    // MARK: - 1. Legacy Compatibility

    private static func legacyConfigAndAnnotationDecodingFallsBackSafely() throws {
        let decoder = JSONDecoder()

        // 旧版 ScreenshotStyle JSON 缺少 mosaicStyle / spotlightOpacity / spotlightCornerRadius。
        let legacyStyleJSON = #"{"cornerRadius":12,"mosaicBlockSize":18}"#
        let decodedStyle = try decoder.decode(ScreenshotStyle.self, from: Data(legacyStyleJSON.utf8))
        assertEqual(decodedStyle.mosaicStyle, .pixelate, "旧配置缺省 mosaicStyle 应回落到 pixelate")
        assertEqual(decodedStyle.spotlightOpacity, ScreenshotStyle.defaultSpotlightOpacity, "旧配置缺省 spotlightOpacity 应回落到 0.55")
        assertEqual(decodedStyle.spotlightCornerRadius, ScreenshotStyle.defaultSpotlightCornerRadius, "旧配置缺省 spotlightCornerRadius 应回落到 8")

        // 未知枚举值与越界数值安全回落/夹紧。
        let unknownEnumJSON = """
        {
            "mosaicStyle": "futureGlassBlur",
            "lastAnnotationTool": "futureLaser",
            "spotlightOpacity": 9.5,
            "spotlightCornerRadius": -20
        }
        """
        let fallbackStyle = try decoder.decode(ScreenshotStyle.self, from: Data(unknownEnumJSON.utf8))
        assertEqual(fallbackStyle.mosaicStyle, .pixelate, "未知 mosaicStyle 应安全回落到 pixelate")
        assertEqual(fallbackStyle.lastAnnotationTool, .rectangle, "未知工具枚举应安全回落到 rectangle")
        assertEqual(fallbackStyle.spotlightOpacity, ScreenshotStyle.spotlightOpacityRange.upperBound, "越界 spotlightOpacity 应夹紧到上限")
        assertEqual(fallbackStyle.spotlightCornerRadius, ScreenshotStyle.spotlightCornerRadiusRange.lowerBound, "负 spotlightCornerRadius 应夹紧到 0")

        // 新字段正常编解码往返。
        let customStyle = ScreenshotStyle(
            mosaicBlockSize: 20,
            mosaicStyle: .gaussianBlur,
            spotlightOpacity: 0.72,
            spotlightCornerRadius: 16,
            lastAnnotationTool: .spotlight,
            defaultAnnotationTool: .spotlight
        )
        let encoded = try JSONEncoder().encode(customStyle)
        let roundTripped = try decoder.decode(ScreenshotStyle.self, from: encoded)
        assertEqual(roundTripped.mosaicStyle, .gaussianBlur, "gaussianBlur 往返应保持一致")
        assertTrue(abs(roundTripped.spotlightOpacity - 0.72) < 1e-6, "spotlightOpacity 往返应保持一致")
        assertEqual(roundTripped.spotlightCornerRadius, 16, "spotlightCornerRadius 往返应保持一致")
        assertEqual(roundTripped.lastAnnotationTool, .spotlight, "spotlight 工具往返应保持一致")

        // 旧版马赛克标注缺省 mosaicStyle 应视为 pixelate。
        let legacyMosaicJSON = """
        {
            "id": "\(UUID().uuidString)",
            "kind": "mosaic",
            "startX": 0.1,
            "startY": 0.1,
            "endX": 0.4,
            "endY": 0.4,
            "lineWidthNormalized": 0.012,
            "text": "",
            "color": "red"
        }
        """
        let legacyMosaic = try decoder.decode(ScreenshotAnnotation.self, from: Data(legacyMosaicJSON.utf8))
        assertEqual(legacyMosaic.mosaicStyle, nil, "旧标注缺少 mosaicStyle 时应解码为 nil")
        assertEqual(legacyMosaic.resolvedMosaicStyle, .pixelate, "旧标注缺省解析模式应为 pixelate")

        // 含未知 mosaicStyle 的标注也安全回落到 pixelate。
        let unknownMosaicJSON = """
        {
            "id": "\(UUID().uuidString)",
            "kind": "mosaic",
            "startX": 0.1,
            "startY": 0.1,
            "endX": 0.4,
            "endY": 0.4,
            "mosaicStyle": "unknownFutureMode"
        }
        """
        let unknownMosaic = try decoder.decode(ScreenshotAnnotation.self, from: Data(unknownMosaicJSON.utf8))
        assertEqual(unknownMosaic.resolvedMosaicStyle, .pixelate, "未知标注 mosaicStyle 应安全回落到 pixelate")
    }

    // MARK: - 2. Gaussian Blur + No Edge Halo + Restore Mask

    private static func gaussianBlurSmoothsSeamHasNoDarkEdgeHaloAndSupportsRestoreMask() throws {
        // 2a. 全白图大半径模糊，边缘与四角绝无黑边晕。
        let whiteWidth = 64
        let whiteHeight = 64
        let whiteImage = makeTestCGImage(width: whiteWidth, height: whiteHeight) { _, _ in (255, 255, 255, 255) }
        guard let blurredWhite = ScreenshotPrivacyRenderer.makeGaussianBlurImage(source: whiteImage, sigmaPixels: 18.0) else {
            fail("纯白图高斯模糊返回 nil")
        }
        let whitePixels = readRGBAPixels(blurredWhite)
        let edgePoints = [
            (0, 0), (whiteWidth - 1, 0), (0, whiteHeight - 1), (whiteWidth - 1, whiteHeight - 1),
            (whiteWidth / 2, 0), (0, whiteHeight / 2), (whiteWidth / 2, whiteHeight / 2)
        ]
        for (px, py) in edgePoints {
            let rgba = pixelAt(whitePixels, width: whiteWidth, x: px, y: py)
            assertTrue(
                rgba.r >= 253 && rgba.g >= 253 && rgba.b >= 253,
                "全白图高斯模糊边界 (\(px),\(py)) 不应出现暗边晕，实际 rgb=(\(rgba.r),\(rgba.g),\(rgba.b))"
            )
        }

        // 2b. 高对比度黑白分界图：左侧黑 (0,0,0)，右侧白 (255,255,255)。
        // 在分界处添加高斯模糊区域，并用还原橡皮擦擦回一小段原始锐利像素。
        let width = 120
        let height = 80
        let splitImage = makeTestCGImage(width: width, height: height) { x, _ in
            x < width / 2 ? (0, 0, 0, 255) : (255, 255, 255, 255)
        }
        let blurAnnotation = ScreenshotAnnotation(
            kind: .mosaic,
            startX: 0.2,
            startY: 0.1,
            endX: 0.8,
            endY: 0.9,
            mosaicStyle: .gaussianBlur
        )
        // 在下方 y = 0.75 处用还原橡皮擦涂抹穿过黑白分界线，恢复锐利原图。
        let restoreAnnotation = ScreenshotAnnotation(
            kind: .eraser,
            startX: 0,
            startY: 0,
            endX: 0,
            endY: 0,
            lineWidthNormalized: 0.16,
            points: [ScreenshotPoint(x: 0.35, y: 0.75), ScreenshotPoint(x: 0.65, y: 0.75)]
        )
        let style = ScreenshotStyle(mosaicBlockSize: 16, mosaicStyle: .gaussianBlur)
        guard let composited = ScreenshotPrivacyRenderer.renderCompositeForTesting(
            cropped: splitImage,
            selectionWidthPoints: Double(width),
            annotations: [blurAnnotation, restoreAnnotation],
            style: style
        ) else {
            fail("高斯模糊 + 还原橡皮擦合成失败")
        }
        let pixels = readRGBAPixels(composited)

        // 上半段（y=24，未被还原橡皮擦触碰）在分界线两侧应平滑过渡（中间灰度，既非纯黑也非纯白）。
        let blurLeft = pixelAt(pixels, width: width, x: width / 2 - 2, y: 24)
        let blurRight = pixelAt(pixels, width: width, x: width / 2 + 2, y: 24)
        assertTrue(blurLeft.r > 20 && blurLeft.r < 235, "模糊分界左侧应平滑过渡，实际 r=\(blurLeft.r)")
        assertTrue(blurRight.r > 20 && blurRight.r < 235, "模糊分界右侧应平滑过渡，实际 r=\(blurRight.r)")
        assertTrue(blurLeft.r < blurRight.r, "模糊过渡应保持左暗右亮，实际 \(blurLeft.r) vs \(blurRight.r)")

        // 模糊框外（x=5, y=24 和 x=115, y=24）保持原始锐利像素。
        assertEqual(pixelAt(pixels, width: width, x: 5, y: 24).r, 0, "模糊框外左侧应保持原始黑色")
        assertEqual(pixelAt(pixels, width: width, x: width - 5, y: 24).r, 255, "模糊框外右侧应保持原始白色")

        // 下半段被还原橡皮擦擦过的位置（y=60）在分界线紧邻处应恢复原始锐利黑/白！
        let restoredLeft = pixelAt(pixels, width: width, x: width / 2 - 2, y: 60)
        let restoredRight = pixelAt(pixels, width: width, x: width / 2 + 2, y: 60)
        assertTrue(restoredLeft.r <= 5, "还原橡皮擦应将模糊左侧恢复为原始黑，实际 r=\(restoredLeft.r)")
        assertTrue(restoredRight.r >= 250, "还原橡皮擦应将模糊右侧恢复为原始白，实际 r=\(restoredRight.r)")
    }

    // MARK: - 3. Unified Single / Multi / Overlapping Spotlight + Layer Order

    private static func singleMultiAndOverlappingSpotlightsRenderUnifiedMaskAndLayerOrder() throws {
        let width = 120
        let height = 100
        let baseR: UInt8 = 200
        let baseG: UInt8 = 160
        let baseB: UInt8 = 120
        let baseImage = makeTestCGImage(width: width, height: height) { _, _ in (baseR, baseG, baseB, 255) }
        let opacity = 0.55
        let expectedDimR = Int((Double(baseR) * (1.0 - opacity)).rounded()) // 90
        let expectedDimG = Int((Double(baseG) * (1.0 - opacity)).rounded()) // 72
        let expectedDimB = Int((Double(baseB) * (1.0 - opacity)).rounded()) // 54

        // 3a. 单焦点聚光灯（带圆角）：焦点内原色，焦点外精确压暗，大圆角外角被压暗。
        let focus1 = ScreenshotAnnotation(
            kind: .spotlight,
            startX: 0.1,
            startY: 0.15,
            endX: 0.45,
            endY: 0.65,
            cornerRadiusNormalized: 0.12, // 12px on shorter=100
            spotlightOpacity: opacity
        )
        guard let singleOut = ScreenshotPrivacyRenderer.renderCompositeForTesting(
            cropped: baseImage,
            selectionWidthPoints: Double(width),
            annotations: [focus1],
            style: .default
        ) else {
            fail("单焦点聚光灯渲染失败")
        }
        let singlePixels = readRGBAPixels(singleOut)
        let singleInside = pixelAt(singlePixels, width: width, x: 32, y: 40)
        let singleOutside = pixelAt(singlePixels, width: width, x: 100, y: 80)
        let singleOuterCorner = pixelAt(singlePixels, width: width, x: 12, y: 15) // 圆角外侧像素
        assertPixelClose(singleInside, (baseR, baseG, baseB), tolerance: 1, "单焦点内部应保留原色")
        assertPixelClose(singleOutside, (UInt8(expectedDimR), UInt8(expectedDimG), UInt8(expectedDimB)), tolerance: 2, "单焦点外部应精确按 0.55 压暗")
        assertTrue(Int(singleOuterCorner.r) < 120, "圆角外角像素应被压暗，实际 r=\(singleOuterCorner.r)")

        // 3b. 双分离焦点聚光灯 + 位于暗区的前景红色矩形：
        // 两个焦点内部都保留原色，外部仅单层压暗（绝不叠加成 200*(0.45^2)≈40！），前景红色保持全亮。
        let focus2 = ScreenshotAnnotation(
            kind: .spotlight,
            startX: 0.55,
            startY: 0.15,
            endX: 0.90,
            endY: 0.65,
            cornerRadiusNormalized: 0.08,
            spotlightOpacity: opacity
        )
        let foregroundRect = ScreenshotAnnotation(
            kind: .rectangle,
            startX: 0.10,
            startY: 0.78,
            endX: 0.90,
            endY: 0.92,
            lineWidthNormalized: 0.04,
            color: .red
        )
        guard let multiOut = ScreenshotPrivacyRenderer.renderCompositeForTesting(
            cropped: baseImage,
            selectionWidthPoints: Double(width),
            annotations: [focus1, focus2, foregroundRect],
            style: .default,
            drawForeground: { annotation, contentRect, _, _, cg in
                if annotation.kind == .rectangle {
                    let minX = min(annotation.startX, annotation.endX) * contentRect.width
                    let maxX = max(annotation.startX, annotation.endX) * contentRect.width
                    let minY = (1 - max(annotation.startY, annotation.endY)) * contentRect.height
                    let maxY = (1 - min(annotation.startY, annotation.endY)) * contentRect.height
                    cg.setFillColor(red: 1, green: 0, blue: 0, alpha: 1)
                    cg.fill(CGRect(x: minX, y: minY, width: maxX - minX, height: maxY - minY))
                }
            }
        ) else {
            fail("双焦点聚光灯渲染失败")
        }
        let multiPixels = readRGBAPixels(multiOut)
        assertPixelClose(pixelAt(multiPixels, width: width, x: 32, y: 40), (baseR, baseG, baseB), tolerance: 1, "双焦点：焦点 1 内部应保留原色")
        assertPixelClose(pixelAt(multiPixels, width: width, x: 86, y: 40), (baseR, baseG, baseB), tolerance: 1, "双焦点：焦点 2 内部应保留原色")
        assertPixelClose(
            pixelAt(multiPixels, width: width, x: 60, y: 40), // 两焦点之间的背景区
            (UInt8(expectedDimR), UInt8(expectedDimG), UInt8(expectedDimB)),
            tolerance: 2,
            "双焦点外部必须单层压暗，绝不能叠加变黑"
        )
        // 前景红色位于暗区之上，必须保持全亮红 (255, 0, 0) 而非被聚光灯压暗！
        let fgPixel = pixelAt(multiPixels, width: width, x: 60, y: 85)
        assertTrue(fgPixel.r >= 250 && fgPixel.g <= 5 && fgPixel.b <= 5, "前景标注必须绘制在聚光灯之上保持全亮，实际 rgb=(\(fgPixel.r),\(fgPixel.g),\(fgPixel.b))")

        // 3c. 重叠双焦点聚光灯：交集区域也必须保持明亮原色（不能出现 even-odd 反黑）。
        let overlap1 = ScreenshotAnnotation(kind: .spotlight, startX: 0.15, startY: 0.2, endX: 0.65, endY: 0.7, spotlightOpacity: opacity)
        let overlap2 = ScreenshotAnnotation(kind: .spotlight, startX: 0.35, startY: 0.3, endX: 0.85, endY: 0.8, spotlightOpacity: opacity)
        guard let overlapOut = ScreenshotPrivacyRenderer.renderCompositeForTesting(
            cropped: baseImage,
            selectionWidthPoints: Double(width),
            annotations: [overlap1, overlap2],
            style: .default
        ) else {
            fail("重叠聚光灯渲染失败")
        }
        let overlapPixels = readRGBAPixels(overlapOut)
        assertPixelClose(pixelAt(overlapPixels, width: width, x: 60, y: 50), (baseR, baseG, baseB), tolerance: 1, "重叠聚光灯交集处应保持原色，禁止反黑")
        assertPixelClose(pixelAt(overlapPixels, width: width, x: 5, y: 5), (UInt8(expectedDimR), UInt8(expectedDimG), UInt8(expectedDimB)), tolerance: 2, "重叠聚光灯外部应保持单层压暗")
    }

    // MARK: - 4. Hit-Test Priority, Move, Resize & Recolor

    private static func spotlightHitTestPriorityMoveResizeAndRecolorRules() {
        let spotlight = ScreenshotAnnotation(
            kind: .spotlight,
            startX: 0.2,
            startY: 0.2,
            endX: 0.7,
            endY: 0.7,
            cornerRadiusNormalized: 0.08,
            spotlightOpacity: 0.6
        )
        let innerArrow = ScreenshotAnnotation(
            kind: .arrow,
            startX: 0.3,
            startY: 0.4,
            endX: 0.5,
            endY: 0.4,
            color: .blue
        )
        // 即使聚光灯在数组后方，命中焦点内部的箭头仍应优先选中箭头。
        let hitArrow = ScreenshotAnnotationHitTest.annotation(atX: 0.4, y: 0.4, in: [innerArrow, spotlight])
        assertEqual(hitArrow?.id, innerArrow.id, "聚光灯内的前景标注应优先命中")

        // 点击聚光灯内空白处应命中聚光灯。
        let hitSpotlight = ScreenshotAnnotationHitTest.annotation(atX: 0.6, y: 0.6, in: [innerArrow, spotlight])
        assertEqual(hitSpotlight?.id, spotlight.id, "点击聚光灯内空白处应选中聚光灯")

        // 聚光灯不支持编号与改色。
        assertTrue(!ScreenshotAnnotationKind.spotlight.supportsSequenceNumber, "聚光灯不支持序号")
        assertTrue(ScreenshotAnnotationRecolor.targetIndex(in: [spotlight], selectedID: spotlight.id, color: .green) == nil, "聚光灯不参与改色")

        // 移动应限制在 [0, 1] 选区内。
        let moved = spotlight.moved(dx: 0.5, dy: -0.5)
        assertTrue(abs(moved.endX - 1.0) < 1e-6 && abs(moved.startX - 0.5) < 1e-6, "聚光灯右移应贴边且保持宽度")
        assertTrue(abs(moved.startY - 0.0) < 1e-6 && abs(moved.endY - 0.5) < 1e-6, "聚光灯上移应贴边且保持高度")

        // 缩放手柄命中与拖拽缩放。
        let selection = ScreenshotRect(x: 100, y: 200, width: 400, height: 200)
        // 聚光灯在 AppKit 屏幕坐标中的右下角：(100 + 0.7*400, 200 + 200 - 0.7*200) = (380, 260)
        let handle = ScreenshotAnnotationResize.handle(atScreenX: 380, y: 260, for: spotlight, in: selection)
        assertEqual(handle, .bottomRight, "应命中聚光灯右下缩放手柄")

        let resized = ScreenshotAnnotationResize.resized(
            spotlight,
            handle: .bottomRight,
            toNormalizedX: 0.9,
            y: 0.85
        )
        assertTrue(abs(resized.startX - 0.2) < 1e-6 && abs(resized.startY - 0.2) < 1e-6, "拖动右下角时左上角应固定")
        assertTrue(abs(resized.endX - 0.9) < 1e-6 && abs(resized.endY - 0.85) < 1e-6, "右下角应缩放到目标坐标")
    }

    // MARK: - 5. Pin Persistence Round-Trip

    private static func pinPersistenceRoundTripsBlurAndSpotlightAnnotations() throws {
        let blur = ScreenshotAnnotation(
            kind: .mosaic,
            startX: 0.1,
            startY: 0.1,
            endX: 0.4,
            endY: 0.3,
            mosaicStyle: .gaussianBlur
        )
        let spotlight = ScreenshotAnnotation(
            kind: .spotlight,
            startX: 0.5,
            startY: 0.2,
            endX: 0.9,
            endY: 0.8,
            cornerRadiusNormalized: 0.1,
            spotlightOpacity: 0.68
        )
        let style = ScreenshotStyle(
            mosaicBlockSize: 22,
            mosaicStyle: .gaussianBlur,
            spotlightOpacity: 0.68,
            spotlightCornerRadius: 14
        )
        let record = PersistedPinRecord(
            selectionWidthPoints: 400,
            annotations: [blur, spotlight],
            style: style,
            frameOriginX: 100,
            frameOriginY: 200,
            displayWidth: 400,
            displayHeight: 300
        )
        let manifest = PinManifest(openPins: [record])
        let data = try manifest.encodeData()
        let decoded = PinManifest.decodeSafely(from: data)

        assertEqual(decoded.openPins.count, 1, "贴图清单应恢复 1 条记录")
        let restored = decoded.openPins[0]
        assertEqual(restored.style.mosaicStyle, .gaussianBlur, "贴图样式应保留高斯模糊模式")
        assertTrue(abs(restored.style.spotlightOpacity - 0.68) < 1e-6, "贴图样式应保留聚光灯压暗强度")
        assertEqual(restored.style.spotlightCornerRadius, 14, "贴图样式应保留聚光灯圆角")
        assertEqual(restored.annotations.count, 2, "贴图应恢复 2 条标注")
        assertEqual(restored.annotations[0].resolvedMosaicStyle, .gaussianBlur, "贴图高斯模糊标注应往返一致")
        assertEqual(restored.annotations[1].kind, .spotlight, "贴图聚光灯标注类型应往返一致")
        assertTrue(abs(restored.annotations[1].resolvedSpotlightOpacity - 0.68) < 1e-6, "贴图聚光灯压暗强度应往返一致")
        assertTrue(abs(restored.annotations[1].cornerRadiusNormalized - 0.1) < 1e-6, "贴图聚光灯圆角应往返一致")
    }

    // MARK: - Pixel Helpers

    private static func makeTestCGImage(
        width: Int,
        height: Int,
        pixel: (Int, Int) -> (UInt8, UInt8, UInt8, UInt8)
    ) -> CGImage {
        var bytes = [UInt8](repeating: 0, count: width * height * 4)
        for y in 0..<height {
            for x in 0..<width {
                let (r, g, b, a) = pixel(x, y)
                let idx = (y * width + x) * 4
                bytes[idx] = r
                bytes[idx + 1] = g
                bytes[idx + 2] = b
                bytes[idx + 3] = a
            }
        }
        let colorSpace = CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB()
        let provider = CGDataProvider(data: Data(bytes) as CFData)!
        return CGImage(
            width: width,
            height: height,
            bitsPerComponent: 8,
            bitsPerPixel: 32,
            bytesPerRow: width * 4,
            space: colorSpace,
            bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.premultipliedLast.rawValue | CGBitmapInfo.byteOrder32Big.rawValue),
            provider: provider,
            decode: nil,
            shouldInterpolate: false,
            intent: .defaultIntent
        )!
    }

    private static func readRGBAPixels(_ image: CGImage) -> [UInt8] {
        let w = image.width
        let h = image.height
        var bytes = [UInt8](repeating: 0, count: w * h * 4)
        let colorSpace = CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB()
        let cg = CGContext(
            data: &bytes,
            width: w,
            height: h,
            bitsPerComponent: 8,
            bytesPerRow: w * 4,
            space: colorSpace,
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue | CGBitmapInfo.byteOrder32Big.rawValue
        )!
        cg.draw(image, in: CGRect(x: 0, y: 0, width: w, height: h))
        return bytes
    }

    private static func pixelAt(_ pixels: [UInt8], width: Int, x: Int, y: Int) -> (r: UInt8, g: UInt8, b: UInt8, a: UInt8) {
        let idx = (y * width + x) * 4
        return (pixels[idx], pixels[idx + 1], pixels[idx + 2], pixels[idx + 3])
    }

    private static func assertPixelClose(
        _ actual: (r: UInt8, g: UInt8, b: UInt8, a: UInt8),
        _ expected: (UInt8, UInt8, UInt8),
        tolerance: Int,
        _ message: String
    ) {
        let dr = abs(Int(actual.r) - Int(expected.0))
        let dg = abs(Int(actual.g) - Int(expected.1))
        let db = abs(Int(actual.b) - Int(expected.2))
        if dr > tolerance || dg > tolerance || db > tolerance {
            fail("\(message) (actual=(\(actual.r),\(actual.g),\(actual.b)), expected=(\(expected.0),\(expected.1),\(expected.2)), tol=\(tolerance))")
        }
    }
}
