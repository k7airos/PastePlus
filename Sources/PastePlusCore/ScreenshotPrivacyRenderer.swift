import CoreGraphics
import CoreImage
import Foundation

/// 隐私遮挡（像素马赛克 / 高斯模糊）与聚光灯（统一挖空暗色蒙版）的纯 CoreGraphics / CoreImage 渲染核心。
/// 供 `ScreenshotRenderer` 与 `PastePlusCoreBehaviorTests` 共用，确保实时预览、导出结果与自动化像素回归测试一致。
public enum ScreenshotPrivacyRenderer {
    private static let sharedCIContext = CIContext(options: [
        .cacheIntermediates: false
    ])

    /// 强度（屏幕点，6…36）到高斯模糊标准差（像素）的换算，与 Windows 端 `blockPixels * 0.5` 对齐。
    public static func gaussianBlurSigmaPixels(
        intensityPoints: Double,
        pointsToPixels: Double
    ) -> Double {
        let clampedIntensity = intensityPoints.isFinite
            ? min(
                max(intensityPoints, ScreenshotStyle.mosaicBlockSizeRange.lowerBound),
                ScreenshotStyle.mosaicBlockSizeRange.upperBound
            )
            : ScreenshotStyle.defaultMosaicBlockSize
        let scale = pointsToPixels.isFinite && pointsToPixels > 0 ? pointsToPixels : 1.0
        return max(0.5, clampedIntensity * scale * 0.5)
    }

    /// 生成像素马赛克低分辨率采样图。
    public static func makeMosaicSample(
        source: CGImage,
        widthPoints: Double,
        heightPoints: Double,
        blockSizePoints: Double
    ) -> CGImage? {
        guard widthPoints > 0, heightPoints > 0, blockSizePoints > 0 else { return nil }
        let sampleWidth = max(1, Int((widthPoints / blockSizePoints).rounded(.up)))
        let sampleHeight = max(1, Int((heightPoints / blockSizePoints).rounded(.up)))
        let colorSpace = source.colorSpace ?? CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB()
        guard let cg = CGContext(
            data: nil,
            width: sampleWidth,
            height: sampleHeight,
            bitsPerComponent: 8,
            bytesPerRow: 0,
            space: colorSpace,
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ) else {
            return nil
        }
        let bounds = CGRect(x: 0, y: 0, width: sampleWidth, height: sampleHeight)
        cg.clear(bounds)
        cg.interpolationQuality = .medium
        cg.draw(source, in: bounds)
        return cg.makeImage()
    }

    /// 使用 CoreImage `CIGaussianBlur` 生成无黑边晕的高斯模糊图像：
    /// 先 `.clampedToExtent()` 无限延展边缘像素再滤波并裁回原尺寸，消除边界采样透明黑导致的暗边。
    public static func makeGaussianBlurImage(
        source: CGImage,
        sigmaPixels: Double
    ) -> CGImage? {
        guard source.width >= 1, source.height >= 1 else { return nil }
        let sigma = sigmaPixels.isFinite ? max(0.5, sigmaPixels) : 7.0
        let ciImage = CIImage(cgImage: source)
        let extent = ciImage.extent
        guard !extent.isEmpty else { return nil }
        let blurred = ciImage
            .clampedToExtent()
            .applyingFilter("CIGaussianBlur", parameters: [kCIInputRadiusKey: sigma])
            .cropped(to: extent)
        let colorSpace = source.colorSpace ?? CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB()
        return sharedCIContext.createCGImage(
            blurred,
            from: extent,
            format: .RGBA8,
            colorSpace: colorSpace
        )
    }

    /// 供实时浮层缓存的降采样模糊预览图（逻辑屏幕点尺寸，Retina 下仅 1/4 像素量，拖拽流畅且边缘无暗晕）。
    public static func makeGaussianBlurPreviewImage(
        source: CGImage,
        widthPoints: Double,
        heightPoints: Double,
        intensityPoints: Double
    ) -> CGImage? {
        guard widthPoints >= 1, heightPoints >= 1 else { return nil }
        let targetW = max(1, min(source.width, Int(widthPoints.rounded())))
        let targetH = max(1, min(source.height, Int(heightPoints.rounded())))
        let effectiveScale = Double(targetW) / max(widthPoints, 1)
        let sigma = gaussianBlurSigmaPixels(intensityPoints: intensityPoints, pointsToPixels: effectiveScale)

        let workingSource: CGImage
        if targetW < source.width || targetH < source.height {
            let colorSpace = source.colorSpace ?? CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB()
            guard let cg = CGContext(
                data: nil,
                width: targetW,
                height: targetH,
                bitsPerComponent: 8,
                bytesPerRow: 0,
                space: colorSpace,
                bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
            ) else {
                return nil
            }
            cg.interpolationQuality = .high
            cg.draw(source, in: CGRect(x: 0, y: 0, width: targetW, height: targetH))
            guard let downsampled = cg.makeImage() else { return nil }
            workingSource = downsampled
        } else {
            workingSource = source
        }
        return makeGaussianBlurImage(source: workingSource, sigmaPixels: sigma)
    }

    /// 在 `contentRect`（CoreGraphics y 向上坐标系）中绘制一组隐私遮挡标注（马赛克或高斯模糊）。
    public static func drawMosaicAnnotations(
        _ annotations: [ScreenshotAnnotation],
        pixelateSample: CGImage?,
        blurSample: CGImage?,
        in contentRect: CGRect,
        context: CGContext
    ) {
        for annotation in annotations where annotation.kind == .mosaic {
            let minX = min(annotation.startX, annotation.endX)
            let maxX = max(annotation.startX, annotation.endX)
            let minY = min(annotation.startY, annotation.endY)
            let maxY = max(annotation.startY, annotation.endY)
            let rect = CGRect(
                x: contentRect.minX + minX * contentRect.width,
                y: contentRect.minY + (1 - maxY) * contentRect.height,
                width: (maxX - minX) * contentRect.width,
                height: (maxY - minY) * contentRect.height
            )
            guard rect.width > 0, rect.height > 0 else { continue }

            let style = annotation.resolvedMosaicStyle
            guard let sample = (style == .gaussianBlur ? blurSample : pixelateSample) else {
                continue
            }
            context.saveGState()
            context.clip(to: rect)
            context.interpolationQuality = style == .gaussianBlur ? .high : .none
            context.draw(sample, in: contentRect)
            context.restoreGState()
        }
    }

    /// 多个聚光灯共享同一暗色蒙版时的有效压暗强度（以最新一条为准）。
    public static func resolvedSpotlightOpacity(for spotlights: [ScreenshotAnnotation]) -> Double {
        spotlights.last?.resolvedSpotlightOpacity ?? ScreenshotStyle.defaultSpotlightOpacity
    }

    /// 计算聚光灯焦点圆角矩形路径。
    public static func spotlightRoundedPath(
        for annotation: ScreenshotAnnotation,
        in contentRect: CGRect,
        imageWidth: Double,
        imageHeight: Double,
        yAxisUp: Bool = true
    ) -> CGPath {
        let minX = min(annotation.startX, annotation.endX)
        let maxX = max(annotation.startX, annotation.endX)
        let minY = min(annotation.startY, annotation.endY)
        let maxY = max(annotation.startY, annotation.endY)
        let rect: CGRect
        if yAxisUp {
            rect = CGRect(
                x: contentRect.minX + minX * contentRect.width,
                y: contentRect.minY + (1 - maxY) * contentRect.height,
                width: (maxX - minX) * contentRect.width,
                height: (maxY - minY) * contentRect.height
            )
        } else {
            rect = CGRect(
                x: contentRect.minX + minX * contentRect.width,
                y: contentRect.minY + minY * contentRect.height,
                width: (maxX - minX) * contentRect.width,
                height: (maxY - minY) * contentRect.height
            )
        }
        guard rect.width > 0, rect.height > 0 else {
            return CGPath(rect: .zero, transform: nil)
        }
        let shorter = min(imageWidth, imageHeight)
        let radius = CGFloat(annotation.resolvedCornerRadius(
            selectionShortSide: shorter,
            rectWidth: Double(rect.width),
            rectHeight: Double(rect.height)
        ))
        if radius > 0.25 {
            return CGPath(roundedRect: rect, cornerWidth: radius, cornerHeight: radius, transform: nil)
        }
        return CGPath(rect: rect, transform: nil)
    }

    /// 将 1 个或多个聚光灯合并为单一统一暗色蒙版层并同时挖空所有焦点圆角矩形：
    /// 使用独立透明度层先整体铺暗再 `.clear` 挖洞，既保证单层压暗不叠加，又避免焦点交叠处出现 even-odd 反黑伪影。
    public static func drawUnifiedSpotlightMask(
        _ spotlights: [ScreenshotAnnotation],
        in contentRect: CGRect,
        imageWidth: Double,
        imageHeight: Double,
        context: CGContext,
        yAxisUp: Bool = true
    ) {
        guard !spotlights.isEmpty, contentRect.width > 0, contentRect.height > 0 else { return }
        let opacity = resolvedSpotlightOpacity(for: spotlights)
        context.saveGState()
        context.clip(to: contentRect)
        context.beginTransparencyLayer(in: contentRect, auxiliaryInfo: nil)
        context.setFillColor(red: 0, green: 0, blue: 0, alpha: CGFloat(opacity))
        context.fill(contentRect)
        context.setBlendMode(.clear)
        for spotlight in spotlights {
            let path = spotlightRoundedPath(
                for: spotlight,
                in: contentRect,
                imageWidth: imageWidth,
                imageHeight: imageHeight,
                yAxisUp: yAxisUp
            )
            context.addPath(path)
            context.fillPath()
        }
        context.endTransparencyLayer()
        context.restoreGState()
    }

    /// 绘制单条还原涂抹橡皮擦（恢复 `source` 对应笔迹下的原始像素）。
    public static func drawRestoreMask(
        _ annotation: ScreenshotAnnotation,
        source: CGImage,
        in contentRect: CGRect,
        imageWidth: Double,
        imageHeight: Double,
        context: CGContext
    ) {
        let canvasPoints = annotation.points.map {
            ScreenshotPoint(
                x: contentRect.minX + $0.x * contentRect.width,
                y: contentRect.minY + (1 - $0.y) * contentRect.height
            )
        }
        guard let first = canvasPoints.first else { return }
        let shorter = min(imageWidth, imageHeight)
        let lineWidth = max(1, annotation.lineWidthNormalized * shorter)
        let clipPath: CGPath?
        if canvasPoints.count == 1 {
            let r = lineWidth / 2
            clipPath = CGPath(
                ellipseIn: CGRect(x: first.x - r, y: first.y - r, width: lineWidth, height: lineWidth),
                transform: nil
            )
        } else {
            let points = ScreenshotPenGeometry.strokePoints(canvasPoints, lineWidth: lineWidth)
            let mutable = CGMutablePath()
            mutable.move(to: CGPoint(x: points[0].x, y: points[0].y))
            for point in points.dropFirst() {
                mutable.addLine(to: CGPoint(x: point.x, y: point.y))
            }
            clipPath = mutable.copy(
                strokingWithWidth: CGFloat(lineWidth),
                lineCap: .round,
                lineJoin: .round,
                miterLimit: 4
            )
        }
        guard let clipPath else { return }
        context.saveGState()
        context.addPath(clipPath)
        context.clip()
        context.draw(source, in: contentRect)
        context.restoreGState()
    }

    /// 像素级合成辅助（供核心回归测试直接验证模糊/马赛克、还原橡皮擦、单一统一聚光灯蒙版与前景标注层级）。
    public static func renderCompositeForTesting(
        cropped: CGImage,
        selectionWidthPoints: Double,
        annotations: [ScreenshotAnnotation],
        style: ScreenshotStyle,
        drawForeground: ((ScreenshotAnnotation, CGRect, Double, Double, CGContext) -> Void)? = nil
    ) -> CGImage? {
        let width = cropped.width
        let height = cropped.height
        guard width >= 1, height >= 1 else { return nil }
        let imageWidth = Double(width)
        let imageHeight = Double(height)
        let scale = ScreenshotExportLayout.pointsToPixels(
            imageWidth: imageWidth,
            selectionWidthPoints: selectionWidthPoints
        )
        let selectionHeightPoints = imageHeight / max(scale, 0.0001)

        let needsPixelate = annotations.contains { $0.kind == .mosaic && $0.resolvedMosaicStyle == .pixelate }
        let needsBlur = annotations.contains { $0.kind == .mosaic && $0.resolvedMosaicStyle == .gaussianBlur }
        let pixelateSample = needsPixelate
            ? makeMosaicSample(
                source: cropped,
                widthPoints: selectionWidthPoints,
                heightPoints: selectionHeightPoints,
                blockSizePoints: style.mosaicBlockSize
            )
            : nil
        let blurSample = needsBlur
            ? makeGaussianBlurImage(
                source: cropped,
                sigmaPixels: gaussianBlurSigmaPixels(
                    intensityPoints: style.mosaicBlockSize,
                    pointsToPixels: scale
                )
            )
            : nil

        let colorSpace = CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB()
        guard let cg = CGContext(
            data: nil,
            width: width,
            height: height,
            bitsPerComponent: 8,
            bytesPerRow: width * 4,
            space: colorSpace,
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue | CGBitmapInfo.byteOrder32Big.rawValue
        ) else {
            return nil
        }
        let contentRect = CGRect(x: 0, y: 0, width: width, height: height)
        cg.setShouldAntialias(true)
        cg.setAllowsAntialiasing(true)
        cg.draw(cropped, in: contentRect)

        let segments = ScreenshotAnnotationLayering.segments(from: annotations)
        let spotlights = ScreenshotAnnotationLayering.spotlights(in: annotations)

        if spotlights.isEmpty {
            for segment in segments {
                if !segment.mosaics.isEmpty {
                    drawMosaicAnnotations(
                        segment.mosaics,
                        pixelateSample: pixelateSample,
                        blurSample: blurSample,
                        in: contentRect,
                        context: cg
                    )
                }
                for annotation in segment.highlighters {
                    drawForeground?(annotation, contentRect, imageWidth, imageHeight, cg)
                }
                for annotation in segment.foregrounds {
                    drawForeground?(annotation, contentRect, imageWidth, imageHeight, cg)
                }
                if let restoreMask = segment.restoreMask {
                    drawRestoreMask(
                        restoreMask,
                        source: cropped,
                        in: contentRect,
                        imageWidth: imageWidth,
                        imageHeight: imageHeight,
                        context: cg
                    )
                }
            }
        } else {
            // 1. 隐私层（马赛克/模糊 + 还原橡皮擦）
            for segment in segments {
                if !segment.mosaics.isEmpty {
                    drawMosaicAnnotations(
                        segment.mosaics,
                        pixelateSample: pixelateSample,
                        blurSample: blurSample,
                        in: contentRect,
                        context: cg
                    )
                }
                if let restoreMask = segment.restoreMask {
                    drawRestoreMask(
                        restoreMask,
                        source: cropped,
                        in: contentRect,
                        imageWidth: imageWidth,
                        imageHeight: imageHeight,
                        context: cg
                    )
                }
            }
            // 2. 单一统一聚光灯暗色蒙版（位于原图与马赛克/模糊层之上、前景标注之下）
            drawUnifiedSpotlightMask(
                spotlights,
                in: contentRect,
                imageWidth: imageWidth,
                imageHeight: imageHeight,
                context: cg,
                yAxisUp: true
            )
            // 3. 荧光笔与前景标注叠在聚光灯之上
            for segment in segments {
                for annotation in segment.highlighters {
                    drawForeground?(annotation, contentRect, imageWidth, imageHeight, cg)
                }
                for annotation in segment.foregrounds {
                    drawForeground?(annotation, contentRect, imageWidth, imageHeight, cg)
                }
            }
        }
        return cg.makeImage()
    }
}
