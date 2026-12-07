import AppKit
import PastePlusCore
import Foundation
import ImageIO
import SwiftUI
import UniformTypeIdentifiers

enum ScreenshotRenderer {
    struct DisplaySource: @unchecked Sendable {
        let displayID: CGDirectDisplayID
        let frame: CGRect
        let backingScaleFactor: Double
        let cgImage: CGImage
    }

    /// Crop → content (annotations + rounded clip) → pad → shadow last.
    static func renderPNG(
        source: CGImage,
        screenFrame: CGRect,
        selection: ScreenshotRect,
        annotations: [ScreenshotAnnotation],
        style: ScreenshotStyle
    ) -> Data? {
        render(
            source: source,
            screenFrame: screenFrame,
            selection: selection,
            annotations: annotations,
            style: style,
            format: .png
        )
    }

    static func renderPNG(
        sources: [DisplaySource],
        selection: ScreenshotRect,
        annotations: [ScreenshotAnnotation],
        style: ScreenshotStyle
    ) -> Data? {
        render(
            sources: sources,
            selection: selection,
            annotations: annotations,
            style: style,
            format: .png
        )
    }

    static func render(
        sources: [DisplaySource],
        selection: ScreenshotRect,
        annotations: [ScreenshotAnnotation],
        style: ScreenshotStyle,
        format: ImageExportFormat
    ) -> Data? {
        let sel = selection.standardized
        guard let cropped = crop(sources: sources, selection: sel) else {
            return nil
        }
        return renderCropped(
            cropped: cropped,
            selection: sel,
            annotations: annotations,
            style: style,
            format: format
        )
    }

    static func render(
        source: CGImage,
        screenFrame: CGRect,
        selection: ScreenshotRect,
        annotations: [ScreenshotAnnotation],
        style: ScreenshotStyle,
        format: ImageExportFormat
    ) -> Data? {
        let sel = selection.standardized
        guard let cropped = crop(
            source: source,
            screenFrame: screenFrame,
            selection: sel
        ) else {
            return nil
        }
        return renderCropped(
            cropped: cropped,
            selection: sel,
            annotations: annotations,
            style: style,
            format: format
        )
    }

    static func renderCropped(
        cropped: CGImage,
        selection: ScreenshotRect,
        annotations: [ScreenshotAnnotation],
        style: ScreenshotStyle,
        format: ImageExportFormat
    ) -> Data? {
        let sel = selection.standardized
        let mosaicSample: CGImage?
        if annotations.contains(where: { $0.kind == .mosaic }) {
            guard let sample = makeMosaicSample(
                source: cropped,
                widthPoints: sel.width,
                heightPoints: sel.height,
                blockSizePoints: style.mosaicBlockSize
            ) else {
                return nil
            }
            mosaicSample = sample
        } else {
            mosaicSample = nil
        }
        return compose(
            cropped: cropped,
            selectionWidthPoints: sel.width,
            annotations: annotations,
            style: style,
            mosaicSample: mosaicSample,
            format: format
        )
    }

    static func mosaicPreviewImage(
        source: CGImage,
        screenFrame: CGRect,
        blockSizePoints: Double
    ) -> NSImage? {
        guard let sample = makeMosaicSample(
            source: source,
            widthPoints: Double(screenFrame.width),
            heightPoints: Double(screenFrame.height),
            blockSizePoints: blockSizePoints
        ) else {
            return nil
        }
        return NSImage(cgImage: sample, size: screenFrame.size)
    }

    static func crop(
        source: CGImage,
        screenFrame: CGRect,
        selection: ScreenshotRect
    ) -> CGImage? {
        let sel = selection.standardized
        guard sel.width > 0, sel.height > 0,
              screenFrame.width > 0, screenFrame.height > 0 else {
            return nil
        }

        let scaleX = Double(source.width) / Double(screenFrame.width)
        let scaleY = Double(source.height) / Double(screenFrame.height)

        let pixelX = (sel.minX - Double(screenFrame.minX)) * scaleX
        let pixelY = (Double(screenFrame.maxY) - sel.maxY) * scaleY
        let pixelW = sel.width * scaleX
        let pixelH = sel.height * scaleY

        var cropRect = CGRect(x: pixelX, y: pixelY, width: pixelW, height: pixelH)
        let bounds = CGRect(x: 0, y: 0, width: source.width, height: source.height)
        cropRect = cropRect.intersection(bounds)
        guard cropRect.width >= 1, cropRect.height >= 1 else {
            return nil
        }
        return source.cropping(to: cropRect.integral)
    }

    static func crop(
        sources: [DisplaySource],
        selection: ScreenshotRect
    ) -> CGImage? {
        let sel = selection.standardized
        guard sel.width > 0, sel.height > 0, !sources.isEmpty else {
            return nil
        }
        let descriptors = sources.map {
            ScreenshotDisplayDescriptor(
                displayID: $0.displayID,
                frame: ScreenshotRect(
                    x: Double($0.frame.minX),
                    y: Double($0.frame.minY),
                    width: Double($0.frame.width),
                    height: Double($0.frame.height)
                ),
                backingScaleFactor: $0.backingScaleFactor,
                pixelWidth: $0.cgImage.width,
                pixelHeight: $0.cgImage.height
            )
        }
        guard let plan = ScreenshotMultiDisplayGeometry.plan(selection: sel, displays: descriptors) else {
            return nil
        }
        if plan.isSingleDisplay,
           let slice = plan.slices.first,
           let single = sources.first(where: { $0.displayID == slice.displayID }) {
            // Single-display fast path: zero extra composite allocation.
            return crop(source: single.cgImage, screenFrame: single.frame, selection: sel)
        }
        return cropMultiDisplay(sources: sources, selection: sel, plan: plan)
    }

    static func cropMultiDisplay(
        sources: [DisplaySource],
        selection: ScreenshotRect,
        plan explicitPlan: ScreenshotMultiDisplayPlan? = nil
    ) -> CGImage? {
        let sel = selection.standardized
        guard sel.width > 0, sel.height > 0 else { return nil }
        let plan: ScreenshotMultiDisplayPlan
        if let explicitPlan {
            plan = explicitPlan
        } else {
            let descriptors = sources.map {
                ScreenshotDisplayDescriptor(
                    displayID: $0.displayID,
                    frame: ScreenshotRect(
                        x: Double($0.frame.minX),
                        y: Double($0.frame.minY),
                        width: Double($0.frame.width),
                        height: Double($0.frame.height)
                    ),
                    backingScaleFactor: $0.backingScaleFactor,
                    pixelWidth: $0.cgImage.width,
                    pixelHeight: $0.cgImage.height
                )
            }
            guard let computed = ScreenshotMultiDisplayGeometry.plan(selection: sel, displays: descriptors) else {
                return nil
            }
            plan = computed
        }

        let width = plan.canvasPixelWidth
        let height = plan.canvasPixelHeight
        guard width > 0, height > 0 else { return nil }
        let colorSpace = CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB()
        guard let cg = CGContext(
            data: nil,
            width: width,
            height: height,
            bitsPerComponent: 8,
            bytesPerRow: width * 4,
            space: colorSpace,
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ) else {
            return nil
        }
        cg.interpolationQuality = .high
        cg.clear(CGRect(x: 0, y: 0, width: width, height: height))

        for slice in plan.slices {
            guard let source = sources.first(where: { $0.displayID == slice.displayID }) else { continue }
            let bounds = CGRect(x: 0, y: 0, width: source.cgImage.width, height: source.cgImage.height)
            let srcRect = CGRect(
                x: slice.sourceCropPixelRect.minX,
                y: slice.sourceCropPixelRect.minY,
                width: slice.sourceCropPixelRect.width,
                height: slice.sourceCropPixelRect.height
            ).intersection(bounds).integral
            guard srcRect.width >= 1, srcRect.height >= 1,
                  let croppedSlice = source.cgImage.cropping(to: srcRect) else {
                continue
            }
            let dstRect = CGRect(
                x: slice.destinationPixelRect.minX,
                y: slice.destinationPixelRect.minY,
                width: slice.destinationPixelRect.width,
                height: slice.destinationPixelRect.height
            )
            cg.draw(croppedSlice, in: dstRect)
        }
        return cg.makeImage()
    }

    static func compose(
        cropped: CGImage,
        selectionWidthPoints: Double,
        annotations: [ScreenshotAnnotation],
        style: ScreenshotStyle,
        mosaicSample: CGImage? = nil,
        format: ImageExportFormat = .png
    ) -> Data? {
        let contentWidth = cropped.width
        let contentHeight = cropped.height
        let imageWidth = Double(contentWidth)
        let imageHeight = Double(contentHeight)
        guard contentWidth >= 1, contentHeight >= 1 else { return nil }

        let scale = ScreenshotExportLayout.pointsToPixels(
            imageWidth: imageWidth,
            selectionWidthPoints: selectionWidthPoints
        )
        let radius = ScreenshotExportLayout.scaledCornerRadius(
            style: style,
            imageWidth: imageWidth,
            imageHeight: imageHeight,
            selectionWidthPoints: selectionWidthPoints
        )

        // 1) Canvas = content + transparent spacing + shadow bleed.
        let pixelLayout = ScreenshotExportLayout.pixelAlignedCanvas(
            imageWidth: contentWidth,
            imageHeight: contentHeight,
            style: style,
            selectionWidthPoints: selectionWidthPoints
        )
        let blur = ScreenshotExportLayout.scaledShadowBlur(style: style, pointsToPixels: scale)
        let drawsShadow = style.shadowEnabled && blur > 0.5
        let croppedHasAlpha = ImageExportEncoder.hasAlpha(cropped)

        // Single-pass fast path when cropped pixels are opaque (or shadow is disabled):
        // avoids allocating/copying a second full-resolution bitmap and casts shadow from a vector path.
        if !drawsShadow || !croppedHasAlpha {
            let contentRect = CGRect(
                x: pixelLayout.contentOriginX,
                y: pixelLayout.contentOriginY,
                width: contentWidth,
                height: contentHeight
            )
            guard let rep = renderCanvasBitmap(
                cropped: cropped,
                canvasWidth: pixelLayout.width,
                canvasHeight: pixelLayout.height,
                contentRect: contentRect,
                pointsToPixels: scale,
                annotations: annotations,
                cornerRadius: radius,
                mosaicSample: mosaicSample,
                shadowBlur: drawsShadow ? blur : nil
            ) else {
                return nil
            }
            return encode(rep: rep, format: format)
        }

        // 2) Fallback two-pass path for transparent crops with shadow (e.g. irregular multi-display slices)
        // so the shadow follows the exact alpha silhouette.
        guard let contentRep = renderContentBitmap(
            cropped: cropped,
            imageWidth: contentWidth,
            imageHeight: contentHeight,
            pointsToPixels: scale,
            annotations: annotations,
            cornerRadius: radius,
            mosaicSample: mosaicSample
        ) else {
            return nil
        }

        guard pixelLayout.width > 0, pixelLayout.height > 0,
              let contentCGImage = contentRep.cgImage,
              let rep = makeBitmap(width: pixelLayout.width, height: pixelLayout.height) else {
            return nil
        }

        NSGraphicsContext.saveGraphicsState()
        guard let context = NSGraphicsContext(bitmapImageRep: rep) else {
            NSGraphicsContext.restoreGraphicsState()
            return nil
        }
        NSGraphicsContext.current = context
        context.imageInterpolation = .high
        let cg = context.cgContext
        cg.setShouldAntialias(true)
        cg.setAllowsAntialiasing(true)
        cg.clear(CGRect(x: 0, y: 0, width: pixelLayout.width, height: pixelLayout.height))

        let contentRect = CGRect(
            x: pixelLayout.contentOriginX,
            y: pixelLayout.contentOriginY,
            width: contentWidth,
            height: contentHeight
        )

        // 3) Shadow last — draw finished rounded content onto pixel-aligned padded canvas.
        cg.saveGState()
        cg.setShadow(
            offset: CGSize(width: 0, height: -blur * ScreenshotExportLayout.shadowOffsetPerBlur),
            blur: CGFloat(blur),
            color: NSColor.black.withAlphaComponent(0.42).cgColor
        )
        cg.draw(contentCGImage, in: contentRect)
        cg.restoreGState()

        NSGraphicsContext.restoreGraphicsState()
        return encode(rep: rep, format: format)
    }

    /// Single-pass canvas render: optional vector-cast shadow, rounded clip, cropped image, and annotations.
    private static func renderCanvasBitmap(
        cropped: CGImage,
        canvasWidth: Int,
        canvasHeight: Int,
        contentRect: CGRect,
        pointsToPixels: Double,
        annotations: [ScreenshotAnnotation],
        cornerRadius: Double,
        mosaicSample: CGImage?,
        shadowBlur: Double?
    ) -> NSBitmapImageRep? {
        let containsMosaic = annotations.contains(where: { $0.kind == .mosaic })
        guard !containsMosaic || mosaicSample != nil else { return nil }
        guard canvasWidth > 0, canvasHeight > 0,
              let rep = makeBitmap(width: canvasWidth, height: canvasHeight) else {
            return nil
        }

        NSGraphicsContext.saveGraphicsState()
        guard let context = NSGraphicsContext(bitmapImageRep: rep) else {
            NSGraphicsContext.restoreGraphicsState()
            return nil
        }
        NSGraphicsContext.current = context
        context.imageInterpolation = .high
        let cg = context.cgContext
        cg.setShouldAntialias(true)
        cg.setAllowsAntialiasing(true)
        cg.setFlatness(0.1)

        let canvasBounds = CGRect(x: 0, y: 0, width: canvasWidth, height: canvasHeight)
        cg.clear(canvasBounds)

        if let shadowBlur {
            // Slight inset keeps the black shadow caster from peeking through anti-aliased rounded corners.
            let inset: CGFloat = (cornerRadius > 0.25 && contentRect.width > 2 && contentRect.height > 2) ? 0.75 : 0
            let casterRect = contentRect.insetBy(dx: inset, dy: inset)
            let casterRadius = max(0, cornerRadius - Double(inset))
            cg.saveGState()
            cg.setShadow(
                offset: CGSize(width: 0, height: -shadowBlur * ScreenshotExportLayout.shadowOffsetPerBlur),
                blur: CGFloat(shadowBlur),
                color: NSColor.black.withAlphaComponent(0.42).cgColor
            )
            cg.setFillColor(NSColor.black.cgColor)
            cg.addPath(continuousRoundedPath(in: casterRect, radius: casterRadius))
            cg.fillPath()
            cg.restoreGState()
        }

        cg.saveGState()
        if cornerRadius > 0.25 {
            cg.addPath(continuousRoundedPath(in: contentRect, radius: cornerRadius))
            cg.clip()
        } else if contentRect.origin != .zero || Int(contentRect.width) != canvasWidth || Int(contentRect.height) != canvasHeight {
            cg.clip(to: contentRect)
        }

        cg.draw(cropped, in: contentRect)
        drawAnnotationLayers(
            annotations,
            cropped: cropped,
            in: contentRect,
            imageWidth: Double(cropped.width),
            imageHeight: Double(cropped.height),
            pointsToPixels: pointsToPixels,
            mosaicSample: mosaicSample,
            context: cg
        )
        cg.restoreGState()

        NSGraphicsContext.restoreGraphicsState()
        return rep
    }

    private static func drawAnnotationLayers(
        _ annotations: [ScreenshotAnnotation],
        cropped: CGImage,
        in contentRect: NSRect,
        imageWidth: Double,
        imageHeight: Double,
        pointsToPixels: Double,
        mosaicSample: CGImage?,
        context cg: CGContext
    ) {
        let segments = ScreenshotAnnotationLayering.segments(from: annotations)
        for segment in segments {
            if let mosaicSample, !segment.mosaics.isEmpty {
                drawMosaicAnnotations(segment.mosaics, sample: mosaicSample, in: contentRect, context: cg)
            }
            if !segment.highlighters.isEmpty {
                drawAnnotations(
                    segment.highlighters,
                    in: contentRect,
                    imageWidth: imageWidth,
                    imageHeight: imageHeight,
                    pointsToPixels: pointsToPixels
                )
            }
            if !segment.foregrounds.isEmpty {
                drawAnnotations(
                    segment.foregrounds,
                    in: contentRect,
                    imageWidth: imageWidth,
                    imageHeight: imageHeight,
                    pointsToPixels: pointsToPixels
                )
            }
            if let restoreMask = segment.restoreMask {
                drawRestoreMask(
                    restoreMask,
                    cropped: cropped,
                    in: contentRect,
                    imageWidth: imageWidth,
                    imageHeight: imageHeight,
                    context: cg
                )
            }
        }
    }

    /// Image + annotations clipped to a continuous rounded rect. Corners are transparent alpha.
    private static func renderContentBitmap(
        cropped: CGImage,
        imageWidth: Int,
        imageHeight: Int,
        pointsToPixels: Double,
        annotations: [ScreenshotAnnotation],
        cornerRadius: Double,
        mosaicSample: CGImage?
    ) -> NSBitmapImageRep? {
        renderCanvasBitmap(
            cropped: cropped,
            canvasWidth: imageWidth,
            canvasHeight: imageHeight,
            contentRect: CGRect(x: 0, y: 0, width: imageWidth, height: imageHeight),
            pointsToPixels: pointsToPixels,
            annotations: annotations,
            cornerRadius: cornerRadius,
            mosaicSample: mosaicSample,
            shadowBlur: nil
        )
    }

    private static func makeMosaicSample(
        source: CGImage,
        widthPoints: Double,
        heightPoints: Double,
        blockSizePoints: Double
    ) -> CGImage? {
        guard widthPoints > 0, heightPoints > 0, blockSizePoints > 0 else { return nil }
        let sampleWidth = max(1, Int((widthPoints / blockSizePoints).rounded(.up)))
        let sampleHeight = max(1, Int((heightPoints / blockSizePoints).rounded(.up)))
        guard let rep = makeBitmap(width: sampleWidth, height: sampleHeight) else { return nil }

        NSGraphicsContext.saveGraphicsState()
        guard let context = NSGraphicsContext(bitmapImageRep: rep) else {
            NSGraphicsContext.restoreGraphicsState()
            return nil
        }
        NSGraphicsContext.current = context
        context.imageInterpolation = .medium
        let bounds = NSRect(x: 0, y: 0, width: sampleWidth, height: sampleHeight)
        context.cgContext.clear(bounds)

        let sourceImage = NSImage(
            cgImage: source,
            size: NSSize(width: source.width, height: source.height)
        )
        sourceImage.draw(
            in: bounds,
            from: NSRect(origin: .zero, size: sourceImage.size),
            operation: .copy,
            fraction: 1,
            respectFlipped: true,
            hints: [.interpolation: NSImageInterpolation.medium]
        )
        NSGraphicsContext.restoreGraphicsState()
        return rep.cgImage
    }

    private static func drawMosaicAnnotations(
        _ annotations: [ScreenshotAnnotation],
        sample: CGImage,
        in contentRect: NSRect,
        context: CGContext
    ) {
        let image = NSImage(cgImage: sample, size: contentRect.size)
        for annotation in annotations where annotation.kind == .mosaic {
            let minX = min(annotation.startX, annotation.endX)
            let maxX = max(annotation.startX, annotation.endX)
            let minY = min(annotation.startY, annotation.endY)
            let maxY = max(annotation.startY, annotation.endY)
            let rect = NSRect(
                x: contentRect.minX + minX * contentRect.width,
                y: contentRect.minY + (1 - maxY) * contentRect.height,
                width: (maxX - minX) * contentRect.width,
                height: (maxY - minY) * contentRect.height
            )
            guard rect.width > 0, rect.height > 0 else { continue }

            context.saveGState()
            context.clip(to: rect)
            context.interpolationQuality = .none
            image.draw(
                in: contentRect,
                from: NSRect(origin: .zero, size: image.size),
                operation: .sourceOver,
                fraction: 1,
                respectFlipped: true,
                hints: [.interpolation: NSImageInterpolation.none]
            )
            context.restoreGState()
        }
    }

    private static func makeBitmap(width: Int, height: Int) -> NSBitmapImageRep? {
        guard let rep = NSBitmapImageRep(
            bitmapDataPlanes: nil,
            pixelsWide: width,
            pixelsHigh: height,
            bitsPerSample: 8,
            samplesPerPixel: 4,
            hasAlpha: true,
            isPlanar: false,
            colorSpaceName: .deviceRGB,
            bytesPerRow: 0,
            bitsPerPixel: 0
        ) else {
            return nil
        }
        // Keep point size == pixel size so 1pt drawing maps 1:1 to pixels.
        rep.size = NSSize(width: width, height: height)
        return rep
    }

    private static func drawAnnotations(
        _ annotations: [ScreenshotAnnotation],
        in contentRect: NSRect,
        imageWidth: Double,
        imageHeight: Double,
        pointsToPixels: Double
    ) {
        let shorter = min(imageWidth, imageHeight)

        for annotation in annotations {
            let start = CGPoint(
                x: contentRect.minX + annotation.startX * contentRect.width,
                y: contentRect.minY + (1 - annotation.startY) * contentRect.height
            )
            let end = CGPoint(
                x: contentRect.minX + annotation.endX * contentRect.width,
                y: contentRect.minY + (1 - annotation.endY) * contentRect.height
            )
            let lineWidth = max(1, annotation.lineWidthNormalized * shorter)
            let rgb = annotation.color.rgb
            let strokeColor = NSColor(calibratedRed: rgb.r, green: rgb.g, blue: rgb.b, alpha: 1)

            strokeColor.setStroke()
            strokeColor.setFill()

            switch annotation.kind {
            case .line:
                let path = NSBezierPath()
                switch annotation.lineStyle {
                case .solid, .dashed:
                    path.move(to: start)
                    path.line(to: end)
                case .wavy:
                    // 导出画布 y 轴向上，翻转波形与预览保持一致。
                    let points = ScreenshotLineGeometry.wavePoints(
                        startX: Double(start.x),
                        startY: Double(start.y),
                        endX: Double(end.x),
                        endY: Double(end.y),
                        lineWidth: lineWidth,
                        yAxisUp: true
                    )
                    path.move(to: CGPoint(x: points[0].x, y: points[0].y))
                    for point in points.dropFirst() {
                        path.line(to: CGPoint(x: point.x, y: point.y))
                    }
                }
                if annotation.lineStyle == .dashed {
                    let dash = ScreenshotLineGeometry.dashPattern(lineWidth: lineWidth).map { CGFloat($0) }
                    path.setLineDash(dash, count: dash.count, phase: 0)
                }
                path.lineWidth = lineWidth
                path.lineCapStyle = .round
                path.lineJoinStyle = .round
                path.stroke()

            case .pen:
                // 导出画布 y 轴向上：点按内容区换算，波形同样翻转，与预览保持一致。
                let canvasPoints = annotation.points.map {
                    ScreenshotPoint(
                        x: contentRect.minX + $0.x * contentRect.width,
                        y: contentRect.minY + (1 - $0.y) * contentRect.height
                    )
                }
                guard let first = canvasPoints.first else { continue }
                let points: [ScreenshotPoint]
                if canvasPoints.count == 1 {
                    points = [first, first]
                } else if annotation.lineStyle == .wavy {
                    points = ScreenshotPenGeometry.wavePoints(canvasPoints, lineWidth: lineWidth, yAxisUp: true)
                } else {
                    points = ScreenshotPenGeometry.strokePoints(canvasPoints, lineWidth: lineWidth)
                }
                let path = NSBezierPath()
                path.move(to: CGPoint(x: points[0].x, y: points[0].y))
                for point in points.dropFirst() {
                    path.line(to: CGPoint(x: point.x, y: point.y))
                }
                if annotation.lineStyle == .dashed {
                    let dash = ScreenshotLineGeometry.dashPattern(lineWidth: lineWidth).map { CGFloat($0) }
                    path.setLineDash(dash, count: dash.count, phase: 0)
                }
                path.lineWidth = lineWidth
                path.lineCapStyle = .round
                path.lineJoinStyle = .round
                path.stroke()

            case .rectangle:
                let rect = NSRect(
                    x: min(start.x, end.x),
                    y: min(start.y, end.y),
                    width: abs(end.x - start.x),
                    height: abs(end.y - start.y)
                )
                let radius = CGFloat(annotation.rectangleCornerRadius(
                    selectionShortSide: shorter,
                    rectWidth: Double(rect.width),
                    rectHeight: Double(rect.height)
                ))
                let path = radius > 0
                    ? NSBezierPath(roundedRect: rect, xRadius: radius, yRadius: radius)
                    : NSBezierPath(rect: rect)
                path.lineWidth = lineWidth
                path.stroke()

            case .mosaic, .eraser:
                continue

            case .ellipse:
                let rect = NSRect(
                    x: min(start.x, end.x),
                    y: min(start.y, end.y),
                    width: abs(end.x - start.x),
                    height: abs(end.y - start.y)
                )
                let path: NSBezierPath
                if annotation.lineStyle == .wavy {
                    let cx = Double(rect.midX)
                    let cy = Double(rect.midY)
                    let rx = Double(rect.width) / 2
                    let ry = Double(rect.height) / 2
                    let count = 72
                    let ovalPoints = (0...count).map { step -> ScreenshotPoint in
                        let angle = (Double(step) / Double(count)) * (2 * .pi)
                        return ScreenshotPoint(x: cx + rx * cos(angle), y: cy + ry * sin(angle))
                    }
                    let wave = ScreenshotPenGeometry.wavePoints(ovalPoints, lineWidth: lineWidth, yAxisUp: true)
                    path = NSBezierPath()
                    if let first = wave.first {
                        path.move(to: CGPoint(x: first.x, y: first.y))
                        for point in wave.dropFirst() {
                            path.line(to: CGPoint(x: point.x, y: point.y))
                        }
                        path.close()
                    }
                } else {
                    path = NSBezierPath(ovalIn: rect)
                    if annotation.lineStyle == .dashed {
                        let dash = ScreenshotLineGeometry.dashPattern(lineWidth: lineWidth).map { CGFloat($0) }
                        path.setLineDash(dash, count: dash.count, phase: 0)
                    }
                }
                path.lineWidth = lineWidth
                path.lineCapStyle = .round
                path.lineJoinStyle = .round
                path.stroke()

            case .highlighter:
                let highlighterColor = NSColor(
                    calibratedRed: rgb.r,
                    green: rgb.g,
                    blue: rgb.b,
                    alpha: annotation.highlighterOpacity
                )
                if annotation.highlighterStyle == .rectangle {
                    let rect = NSRect(
                        x: min(start.x, end.x),
                        y: min(start.y, end.y),
                        width: abs(end.x - start.x),
                        height: abs(end.y - start.y)
                    )
                    highlighterColor.setFill()
                    NSBezierPath(rect: rect).fill()
                } else {
                    let canvasPoints = annotation.points.map {
                        ScreenshotPoint(
                            x: contentRect.minX + $0.x * contentRect.width,
                            y: contentRect.minY + (1 - $0.y) * contentRect.height
                        )
                    }
                    guard let first = canvasPoints.first else { continue }
                    let points = canvasPoints.count == 1
                        ? [first, first]
                        : ScreenshotPenGeometry.strokePoints(canvasPoints, lineWidth: lineWidth)
                    let path = NSBezierPath()
                    path.move(to: CGPoint(x: points[0].x, y: points[0].y))
                    for point in points.dropFirst() {
                        path.line(to: CGPoint(x: point.x, y: point.y))
                    }
                    path.lineWidth = lineWidth
                    path.lineCapStyle = .round
                    path.lineJoinStyle = .round
                    highlighterColor.setStroke()
                    path.stroke()
                }

            case .stepStamp:
                let stamp = ScreenshotStepStampGeometry.layout(
                    centerX: Double(start.x),
                    centerY: Double(start.y),
                    lineWidth: lineWidth
                )
                let circleRect = NSRect(
                    x: stamp.centerX - stamp.radius,
                    y: stamp.centerY - stamp.radius,
                    width: stamp.radius * 2,
                    height: stamp.radius * 2
                )
                let usesDark = ScreenshotSequenceBadgeGeometry.usesDarkLabel(on: annotation.color)
                let ringColor = usesDark
                    ? NSColor.black.withAlphaComponent(0.45)
                    : NSColor.white.withAlphaComponent(0.92)
                let ringRect = circleRect.insetBy(dx: -stamp.ringWidth / 2, dy: -stamp.ringWidth / 2)
                let ringPath = NSBezierPath(ovalIn: ringRect)
                ringPath.lineWidth = stamp.ringWidth
                ringColor.setStroke()
                ringPath.stroke()

                strokeColor.setFill()
                NSBezierPath(ovalIn: circleRect).fill()

                let label = "\(annotation.sequenceNumber ?? 1)" as NSString
                let attrs: [NSAttributedString.Key: Any] = [
                    .font: NSFont.monospacedDigitSystemFont(ofSize: stamp.fontSize, weight: .bold),
                    .foregroundColor: usesDark ? NSColor.black : NSColor.white
                ]
                let size = label.size(withAttributes: attrs)
                label.draw(
                    at: CGPoint(x: stamp.centerX - size.width / 2, y: stamp.centerY - size.height / 2),
                    withAttributes: attrs
                )

            case .arrow:
                let headLength = max(lineWidth * 3.5, shorter * 0.03)
                // 导出画布 y 轴向上，控制点需翻转法线才与预览同侧。
                let control = ScreenshotCurvedArrowGeometry.controlPoint(
                    startX: Double(start.x),
                    startY: Double(start.y),
                    endX: Double(end.x),
                    endY: Double(end.y),
                    curvature: annotation.curvature,
                    yAxisUp: true
                )
                let isCurved = annotation.curvature != 0
                if let arrow = ScreenshotArrowGeometry.layout(
                    startX: isCurved ? control.x : Double(start.x),
                    startY: isCurved ? control.y : Double(start.y),
                    endX: Double(end.x),
                    endY: Double(end.y),
                    headLength: headLength
                ) {
                    let shaft = NSBezierPath()
                    shaft.move(to: start)
                    let shaftEnd = CGPoint(x: arrow.shaftEnd.x, y: arrow.shaftEnd.y)
                    if isCurved {
                        let controlPoint = CGPoint(x: control.x, y: control.y)
                        // NSBezierPath 只有三次曲线，用等价控制点表达二次曲线。
                        shaft.curve(
                            to: shaftEnd,
                            controlPoint1: CGPoint(
                                x: start.x + (controlPoint.x - start.x) * 2 / 3,
                                y: start.y + (controlPoint.y - start.y) * 2 / 3
                            ),
                            controlPoint2: CGPoint(
                                x: shaftEnd.x + (controlPoint.x - shaftEnd.x) * 2 / 3,
                                y: shaftEnd.y + (controlPoint.y - shaftEnd.y) * 2 / 3
                            )
                        )
                    } else {
                        shaft.line(to: shaftEnd)
                    }
                    shaft.lineWidth = lineWidth
                    shaft.lineCapStyle = isCurved ? .round : .butt
                    shaft.lineJoinStyle = .miter
                    shaft.stroke()

                    let headPath = NSBezierPath()
                    headPath.move(to: CGPoint(x: arrow.tip.x, y: arrow.tip.y))
                    headPath.line(to: CGPoint(x: arrow.left.x, y: arrow.left.y))
                    headPath.line(to: CGPoint(x: arrow.right.x, y: arrow.right.y))
                    headPath.close()
                    headPath.fill()
                }

            case .text:
                let fontSize = max(10 * pointsToPixels, annotation.lineWidthNormalized * shorter)
                let string = ScreenshotTextLayout.attributedText(
                    annotation.text, sequenceNumber: annotation.sequenceNumber,
                    fontSize: fontSize, color: strokeColor
                )
                let textRect = CGRect(
                    x: start.x,
                    y: end.y,
                    width: max(1, end.x - start.x),
                    height: max(1, start.y - end.y)
                )
                string.draw(with: textRect, options: ScreenshotTextLayout.drawingOptions)
            }

            if annotation.kind.drawsSequenceBadge, let number = annotation.sequenceNumber {
                // 导出画布 y 轴向上，「上方」是 y 增大的方向。
                let badge = ScreenshotSequenceBadgeGeometry.layout(
                    startX: Double(start.x),
                    startY: Double(start.y),
                    selectionShortSide: shorter,
                    lineWidth: lineWidth,
                    topEdge: Double(contentRect.maxY),
                    yAxisUp: true
                )
                NSBezierPath(ovalIn: NSRect(
                    x: badge.centerX - badge.radius,
                    y: badge.centerY - badge.radius,
                    width: badge.radius * 2,
                    height: badge.radius * 2
                )).fill()
                let label = "\(number)" as NSString
                let attrs: [NSAttributedString.Key: Any] = [
                    .font: NSFont.monospacedDigitSystemFont(ofSize: badge.fontSize, weight: .bold),
                    .foregroundColor: ScreenshotSequenceBadgeGeometry.usesDarkLabel(on: annotation.color)
                        ? NSColor.black
                        : NSColor.white
                ]
                let size = label.size(withAttributes: attrs)
                label.draw(
                    at: CGPoint(x: badge.centerX - size.width / 2, y: badge.centerY - size.height / 2),
                    withAttributes: attrs
                )
            }
        }
    }

    private static func drawRestoreMask(
        _ annotation: ScreenshotAnnotation,
        cropped: CGImage,
        in contentRect: NSRect,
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
        context.draw(cropped, in: contentRect)
        context.restoreGState()
    }

    private static func continuousRoundedPath(in rect: CGRect, radius: Double) -> CGPath {
        let maxRadius = min(Double(rect.width), Double(rect.height)) / 2
        let clamped = min(max(radius, 0), maxRadius)
        if clamped > 0.25 {
            return Path(
                roundedRect: rect,
                cornerRadius: CGFloat(clamped),
                style: .continuous
            ).cgPath
        }
        return CGPath(rect: rect, transform: nil)
    }

    private static func encode(rep: NSBitmapImageRep, format: ImageExportFormat) -> Data? {
        if format == .png, let data = rep.representation(using: .png, properties: [:]) {
            return data
        }
        guard let cgImage = rep.cgImage else { return nil }
        return ImageExportEncoder.encode(cgImage, format: format)
    }
}
