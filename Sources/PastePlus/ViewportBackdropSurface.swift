import AppKit
import PastePlusCore
import SwiftUI

private struct PanelBackdropViewportSizeKey: EnvironmentKey {
    static let defaultValue: CGSize = .zero
}

extension EnvironmentValues {
    /// Full panel viewport size in points, used by `ViewportBackdropSurface` to lock slices
    /// into the panel's root coordinate space without re-running layout during horizontal scroll.
    var panelBackdropViewportSize: CGSize {
        get { self[PanelBackdropViewportSizeKey.self] }
        set { self[PanelBackdropViewportSizeKey.self] = newValue }
    }
}

/// Renders the exact viewport-locked slice of the shared custom backdrop image inside any
/// rounded card or floating toolbar, topped with a theme-matched scrim for readability.
///
/// Uses macOS 14 `.visualEffect` so horizontal scrolling stays strictly inside the render
/// pipeline without triggering SwiftUI body recomputation, and counter-rotates / counter-scales
/// around the element's center so tilted or hovered clothesline cards stay pixel-locked.
struct ViewportBackdropSurface<ClipShape: Shape>: View {
    let shape: ClipShape
    let coordinateSpaceName: String
    let scrimColor: Color
    let isDark: Bool
    var backdrop: PanelBackdropSnapshot
    var secondaryTint: Color? = nil
    var counterRotation: Angle = .zero
    var counterScale: CGFloat = 1
    var catenarySag: CGFloat = 0

    @Environment(\.panelBackdropViewportSize) private var viewportSize
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency

    var body: some View {
        if let image = backdrop.image,
           backdrop.isActive,
           !reduceTransparency,
           viewportSize.width > 0,
           viewportSize.height > 0
        {
            let panelSize = viewportSize
            let spaceName = coordinateSpaceName
            let safeScale = max(0.01, counterScale)
            let scrimOpacity = PanelBackdropPolicy.scrimOpacity(
                intensity: backdrop.imageIntensity,
                isDark: isDark,
                reduceTransparency: reduceTransparency
            )
            ZStack {
                Color.clear
                    .overlay {
                        Image(nsImage: image)
                            .resizable()
                            .interpolation(.high)
                            .frame(width: panelSize.width, height: panelSize.height)
                            .visualEffect { content, proxy in
                                let frame = proxy.frame(in: .named(spaceName))
                                let sagY: CGFloat
                                let slopeDeg: Double
                                if catenarySag > 0.05 {
                                    sagY = CGFloat(ClotheslineRailSoftness.catenaryOffsetY(
                                        x: Double(frame.midX),
                                        viewportWidth: Double(panelSize.width),
                                        sag: Double(catenarySag)
                                    ))
                                    slopeDeg = ClotheslineRailSoftness.catenarySlopeDegrees(
                                        x: Double(frame.midX),
                                        viewportWidth: Double(panelSize.width),
                                        sag: Double(catenarySag)
                                    ) * ClotheslineRailSoftness.catenaryCardTiltFactor
                                } else {
                                    sagY = 0
                                    slopeDeg = 0
                                }
                                return content
                                    .offset(
                                        x: panelSize.width * 0.5 - frame.midX,
                                        y: panelSize.height * 0.5 - (frame.midY + sagY)
                                    )
                                    .rotationEffect(.degrees(-slopeDeg))
                            }
                            .rotationEffect(-counterRotation)
                            .scaleEffect(1 / safeScale)
                    }
                ViewportBackdropColor.solid(scrimColor).opacity(scrimOpacity)
                if let secondaryTint {
                    secondaryTint
                }
            }
            .clipShape(shape)
            .allowsHitTesting(false)
        } else {
            shape
                .fill(ViewportBackdropColor.solid(scrimColor))
                .allowsHitTesting(false)
        }
    }
}

@MainActor
enum ViewportBackdropColor {
    private static var solidCache: [Color: Color] = [:]

    /// Strips any existing alpha from translucent theme tokens (such as `.glass`) so scrim
    /// opacity stays predictable across all themes.
    static func solid(_ color: Color) -> Color {
        if let cached = solidCache[color] {
            return cached
        }
        let resolved: Color
        if let srgb = NSColor(color).usingColorSpace(.sRGB) {
            resolved = Color(nsColor: srgb.withAlphaComponent(1))
        } else {
            resolved = color
        }
        if solidCache.count >= 64 {
            solidCache.removeAll(keepingCapacity: true)
        }
        solidCache[color] = resolved
        return resolved
    }
}

extension View {
    func preparePanelBackdrop(
        store: PanelBackdropImageStore,
        viewportSize: CGSize,
        displayScale: CGFloat,
        isPanelVisible: Bool,
        setting: PanelBackdropSettings
    ) -> some View {
        self
            .onAppear {
                store.prepare(viewportSize: viewportSize, displayScale: displayScale)
            }
            .onChange(of: viewportSize) { _, newSize in
                store.prepare(viewportSize: newSize, displayScale: displayScale)
            }
            .onChange(of: displayScale) { _, newScale in
                store.prepare(viewportSize: viewportSize, displayScale: newScale)
            }
            .onChange(of: isPanelVisible) { _, visible in
                if visible {
                    store.prepare(viewportSize: viewportSize, displayScale: displayScale)
                }
            }
            .onChange(of: setting) { _, _ in
                store.prepare(viewportSize: viewportSize, displayScale: displayScale)
            }
    }
}
