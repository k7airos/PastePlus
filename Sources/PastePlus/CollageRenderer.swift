import AppKit
import PastePlusCore
import Foundation
import ImageIO
import UniformTypeIdentifiers

enum CollageRenderer {
    private static let sRGBColorSpace = CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB()

    static func render(
        template: CollageTemplate,
        images: [Int: NSImage],
        placements: [Int: CollageImagePlacement] = [:],
        style: CollageStyle = .default,
        backgroundImage: NSImage? = nil,
        scale: CollageExportScale,
        format: ImageExportFormat
    ) -> Data? {
        let size = CollageExportSize.pixelSize(aspect: template.aspect, scale: scale)
        let width = size.width
        let height = size.height
        guard width > 0, height > 0 else {
            return nil
        }

        let canvas = NSRect(x: 0, y: 0, width: width, height: height)
        let canvasRadius = CollageStyleLayout.scaledLength(style.canvasCornerRadius, exportScale: scale)
        let slotRadius = CollageStyleLayout.scaledLength(style.slotCornerRadius, exportScale: scale)
        let borderWidth = CollageStyleLayout.scaledLength(style.borderWidth, exportScale: scale)
        let isOpaqueCanvas = format == .jpeg
            || (style.backgroundColor.a >= 0.999 && canvasRadius <= 0.5)
        let bitmapInfo: UInt32 = isOpaqueCanvas
            ? (CGBitmapInfo.byteOrder32Big.rawValue | CGImageAlphaInfo.noneSkipLast.rawValue)
            : (CGBitmapInfo.byteOrder32Big.rawValue | CGImageAlphaInfo.premultipliedLast.rawValue)

        guard let cgContext = CGContext(
            data: nil,
            width: width,
            height: height,
            bitsPerComponent: 8,
            bytesPerRow: 0,
            space: sRGBColorSpace,
            bitmapInfo: bitmapInfo
        ) else {
            return nil
        }

        NSGraphicsContext.saveGraphicsState()
        let context = NSGraphicsContext(cgContext: cgContext, flipped: false)
        NSGraphicsContext.current = context
        context.imageInterpolation = .high

        if format == .jpeg {
            NSColor.white.setFill()
            canvas.fill()
        } else if !isOpaqueCanvas {
            cgContext.clear(canvas)
        }

        context.saveGraphicsState()
        if canvasRadius > 0.5 {
            NSBezierPath(roundedRect: canvas, xRadius: canvasRadius, yRadius: canvasRadius).addClip()
        }

        // Background color
        if style.backgroundColor.a > 0.001 {
            nsColor(style.backgroundColor).setFill()
            canvas.fill()
        }

        // Background image (aspect fill)
        if let backgroundImage {
            drawAspectFill(image: backgroundImage, in: canvas, placement: .identity, flipsY: true)
        }

        let laidOut = CollageStyleLayout.layoutSlots(
            template: template,
            canvasWidth: Double(width),
            canvasHeight: Double(height),
            style: style,
            exportScale: scale
        )

        for slot in laidOut {
            // Top-left → AppKit bottom-left
            let slotRect = NSRect(
                x: slot.x,
                y: Double(height) - slot.y - slot.height,
                width: slot.width,
                height: slot.height
            )
            if let image = images[slot.id] {
                draw(
                    image: image,
                    in: slotRect,
                    placement: placements[slot.id] ?? .identity,
                    cornerRadius: slotRadius,
                    flipsY: true
                )
            }
            if borderWidth > 0.25 {
                drawSlotBorder(
                    in: slotRect,
                    cornerRadius: slotRadius,
                    width: borderWidth,
                    color: style.borderColor
                )
            }
        }

        context.restoreGraphicsState()
        NSGraphicsContext.restoreGraphicsState()
        guard let cgImage = cgContext.makeImage() else {
            return nil
        }
        return ImageExportEncoder.encode(cgImage, format: format)
    }

    /// - Parameter flipsY: when true (AppKit bottom-left), positive UI `offsetY` moves the image downward.
    static func draw(
        image: NSImage,
        in rect: NSRect,
        placement: CollageImagePlacement,
        cornerRadius: Double = 0,
        flipsY: Bool
    ) {
        guard rect.width > 0, rect.height > 0 else {
            return
        }
        let imageSize = image.size
        guard imageSize.width > 0, imageSize.height > 0 else {
            return
        }

        let drawSize = CollagePlacementMath.drawSize(
            imageWidth: Double(imageSize.width),
            imageHeight: Double(imageSize.height),
            slotWidth: Double(rect.width),
            slotHeight: Double(rect.height),
            placement: placement
        )
        let offset = CollagePlacementMath.centerOffset(
            placement: placement,
            drawWidth: drawSize.width,
            drawHeight: drawSize.height,
            slotWidth: Double(rect.width),
            slotHeight: Double(rect.height)
        )
        let ox = offset.x
        let oy = flipsY ? -offset.y : offset.y
        let drawRect = NSRect(
            x: Double(rect.midX) - drawSize.width / 2 + ox,
            y: Double(rect.midY) - drawSize.height / 2 + oy,
            width: drawSize.width,
            height: drawSize.height
        )

        NSGraphicsContext.current?.saveGraphicsState()
        if cornerRadius > 0.5 {
            NSBezierPath(
                roundedRect: rect,
                xRadius: min(cornerRadius, Double(rect.width) / 2),
                yRadius: min(cornerRadius, Double(rect.height) / 2)
            ).addClip()
        } else {
            rect.clip()
        }
        image.draw(
            in: drawRect,
            from: NSRect(origin: .zero, size: imageSize),
            operation: .sourceOver,
            fraction: 1.0,
            respectFlipped: true,
            hints: [.interpolation: NSImageInterpolation.high]
        )
        NSGraphicsContext.current?.restoreGraphicsState()
    }

    private static func drawAspectFill(
        image: NSImage,
        in rect: NSRect,
        placement: CollageImagePlacement,
        flipsY: Bool
    ) {
        draw(image: image, in: rect, placement: placement, cornerRadius: 0, flipsY: flipsY)
    }

    private static func drawSlotBorder(
        in rect: NSRect,
        cornerRadius: Double,
        width: Double,
        color: CollageColorRGBA
    ) {
        let path: NSBezierPath
        if cornerRadius > 0.5 {
            path = NSBezierPath(
                roundedRect: rect.insetBy(dx: width / 2, dy: width / 2),
                xRadius: min(cornerRadius, Double(rect.width) / 2),
                yRadius: min(cornerRadius, Double(rect.height) / 2)
            )
        } else {
            path = NSBezierPath(rect: rect.insetBy(dx: width / 2, dy: width / 2))
        }
        path.lineWidth = width
        nsColor(color).setStroke()
        path.stroke()
    }

    private static func nsColor(_ color: CollageColorRGBA) -> NSColor {
        NSColor(
            srgbRed: color.r,
            green: color.g,
            blue: color.b,
            alpha: color.a
        )
    }
}
