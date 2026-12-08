import Foundation

/// Persisted pin metadata stored in `<AppSupport>/PastePlus/Pins/manifest.json`.
public struct PersistedPinRecord: Codable, Equatable, Sendable, Identifiable {
    public static let opacityRange: ClosedRange<Double> = 0.2...1.0
    public static let zoomRange: ClosedRange<Double> = 0.35...4.0

    public var id: UUID
    /// Base image PNG filename inside `<AppSupport>/PastePlus/Pins/`, e.g. `<id>.png`.
    public var imageFileName: String
    /// Original selection width in screen points (used to scale normalized strokes/corner radii identically).
    public var selectionWidthPoints: Double
    public var annotations: [ScreenshotAnnotation]
    public var style: ScreenshotStyle
    public var frameOriginX: Double
    public var frameOriginY: Double
    public var displayWidth: Double
    public var displayHeight: Double
    public var zoom: Double
    public var opacity: Double
    public var recordID: UUID?
    public var isOpen: Bool
    public var closedAt: Date?
    public var createdAt: Date

    private enum CodingKeys: String, CodingKey {
        case id
        case imageFileName
        case selectionWidthPoints
        case annotations
        case style
        case frameOriginX
        case frameOriginY
        case displayWidth
        case displayHeight
        case zoom
        case opacity
        case recordID
        case isOpen
        case closedAt
        case createdAt
    }

    public init(
        id: UUID = UUID(),
        imageFileName: String? = nil,
        selectionWidthPoints: Double,
        annotations: [ScreenshotAnnotation] = [],
        style: ScreenshotStyle = .default,
        frameOriginX: Double,
        frameOriginY: Double,
        displayWidth: Double,
        displayHeight: Double,
        zoom: Double = 1.0,
        opacity: Double = 1.0,
        recordID: UUID? = nil,
        isOpen: Bool = true,
        closedAt: Date? = nil,
        createdAt: Date = Date()
    ) {
        self.id = id
        self.imageFileName = imageFileName ?? "\(id.uuidString).png"
        self.selectionWidthPoints = max(1, selectionWidthPoints)
        self.annotations = annotations
        self.style = style
        self.frameOriginX = frameOriginX.isFinite ? frameOriginX : 0
        self.frameOriginY = frameOriginY.isFinite ? frameOriginY : 0
        self.displayWidth = max(40, displayWidth.isFinite ? displayWidth : 40)
        self.displayHeight = max(40, displayHeight.isFinite ? displayHeight : 40)
        self.zoom = Self.clampedZoom(zoom)
        self.opacity = Self.clampedOpacity(opacity)
        self.recordID = recordID
        self.isOpen = isOpen
        self.closedAt = closedAt
        self.createdAt = createdAt
    }

    public init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        let id = try container.decode(UUID.self, forKey: .id)
        let imageFileName = try container.decodeIfPresent(String.self, forKey: .imageFileName)
        let selectionWidthPoints = try container.decodeIfPresent(Double.self, forKey: .selectionWidthPoints) ?? 100
        let annotations = (try? container.decodeIfPresent([ScreenshotAnnotation].self, forKey: .annotations)) ?? []
        let style = (try? container.decodeIfPresent(ScreenshotStyle.self, forKey: .style)) ?? .default
        let originX = try container.decodeIfPresent(Double.self, forKey: .frameOriginX) ?? 0
        let originY = try container.decodeIfPresent(Double.self, forKey: .frameOriginY) ?? 0
        let displayWidth = try container.decodeIfPresent(Double.self, forKey: .displayWidth) ?? selectionWidthPoints
        let displayHeight = try container.decodeIfPresent(Double.self, forKey: .displayHeight) ?? 100
        let zoom = try container.decodeIfPresent(Double.self, forKey: .zoom) ?? 1.0
        let opacity = try container.decodeIfPresent(Double.self, forKey: .opacity) ?? 1.0
        let recordID = try? container.decodeIfPresent(UUID.self, forKey: .recordID)
        let isOpen = try container.decodeIfPresent(Bool.self, forKey: .isOpen) ?? true
        let closedAt = try? container.decodeIfPresent(Date.self, forKey: .closedAt)
        let createdAt = (try? container.decodeIfPresent(Date.self, forKey: .createdAt)) ?? Date()

        self.init(
            id: id,
            imageFileName: imageFileName,
            selectionWidthPoints: selectionWidthPoints,
            annotations: annotations,
            style: style,
            frameOriginX: originX,
            frameOriginY: originY,
            displayWidth: displayWidth,
            displayHeight: displayHeight,
            zoom: zoom,
            opacity: opacity,
            recordID: recordID,
            isOpen: isOpen,
            closedAt: closedAt,
            createdAt: createdAt
        )
    }

    public static func clampedOpacity(_ value: Double) -> Double {
        guard value.isFinite else { return 1.0 }
        return min(max(value, opacityRange.lowerBound), opacityRange.upperBound)
    }

    public static func clampedZoom(_ value: Double) -> Double {
        guard value.isFinite else { return 1.0 }
        return min(max(value, zoomRange.lowerBound), zoomRange.upperBound)
    }
}

/// 贴图缩放计算策略（覆盖鼠标滚轮、触控板双指捏合、双指顺滑滑动及智能缩放）。
public enum PinZoomPolicy {
    public static func scaleAfterMagnification(current: Double, magnification: Double) -> Double {
        guard magnification.isFinite else { return PersistedPinRecord.clampedZoom(current) }
        let clampedStep = min(max(magnification, -0.5), 0.5)
        return PersistedPinRecord.clampedZoom(current * exp(clampedStep))
    }

    public static func scaleAfterScroll(
        current: Double,
        deltaY: Double,
        deltaX: Double,
        isDirectionInverted: Bool,
        hasPreciseDeltas: Bool,
        isMomentum: Bool
    ) -> Double? {
        if hasPreciseDeltas && isMomentum {
            return nil
        }
        if hasPreciseDeltas && abs(deltaX) > abs(deltaY) {
            return nil
        }
        guard deltaY.isFinite, abs(deltaY) > 0.01 else {
            return nil
        }
        let direction = isDirectionInverted ? 1.0 : -1.0
        let sensitivity = hasPreciseDeltas ? 0.006 : 0.012
        let step = min(max(deltaY * direction * sensitivity, -0.35), 0.35)
        return PersistedPinRecord.clampedZoom(current * exp(step))
    }

    public static func scaleAfterSmartMagnify(current: Double) -> Double {
        abs(current - 1.0) > 0.01 ? 1.0 : 1.5
    }

    /// 计算在 `(anchorX, anchorY)` 处缩放后的图片原点，使光标指向的像素保持原地不动。
    public static func zoomedImageOrigin(
        currentImageRect: ScreenshotRect,
        newWidth: Double,
        newHeight: Double,
        anchorX: Double,
        anchorY: Double
    ) -> (x: Double, y: Double) {
        let u = currentImageRect.width > 0
            ? min(max((anchorX - currentImageRect.minX) / currentImageRect.width, 0), 1)
            : 0.5
        let v = currentImageRect.height > 0
            ? min(max((anchorY - currentImageRect.minY) / currentImageRect.height, 0), 1)
            : 0.5
        return (x: anchorX - u * newWidth, y: anchorY - v * newHeight)
    }

    /// 缩放结束后柔和校准位置：能放进屏幕可见区时留出安全边距；单轴大于屏幕时避免一侧留白、另一侧却悬空在屏外。
    public static func settledImageOrigin(
        for imageRect: ScreenshotRect,
        in visibleFrame: ScreenshotRect,
        margin: Double = 8
    ) -> (x: Double, y: Double) {
        (
            x: settleAxis(
                minVal: imageRect.minX,
                length: imageRect.width,
                boundsMin: visibleFrame.minX,
                boundsMax: visibleFrame.maxX,
                margin: margin
            ),
            y: settleAxis(
                minVal: imageRect.minY,
                length: imageRect.height,
                boundsMin: visibleFrame.minY,
                boundsMax: visibleFrame.maxY,
                margin: margin
            )
        )
    }

    private static func settleAxis(
        minVal: Double,
        length: Double,
        boundsMin: Double,
        boundsMax: Double,
        margin: Double
    ) -> Double {
        let span = boundsMax - boundsMin
        if length <= span - margin * 2 {
            return min(max(minVal, boundsMin + margin), boundsMax - margin - length)
        }
        if length <= span {
            return min(max(minVal, boundsMin), boundsMax - length)
        }
        return min(max(minVal, boundsMax - length), boundsMin)
    }
}

/// Manifest tracking currently open pins and up to `maxRecentlyClosed` closed pins.
public struct PinManifest: Codable, Equatable, Sendable {
    public static let currentVersion = 1
    public static let maxRecentlyClosed = 5

    public var version: Int
    public var openPins: [PersistedPinRecord]
    public var recentlyClosedPins: [PersistedPinRecord]

    private enum CodingKeys: String, CodingKey {
        case version
        case openPins
        case recentlyClosedPins
    }

    public init(
        version: Int = PinManifest.currentVersion,
        openPins: [PersistedPinRecord] = [],
        recentlyClosedPins: [PersistedPinRecord] = []
    ) {
        self.version = version
        self.openPins = openPins
        self.recentlyClosedPins = Array(recentlyClosedPins.prefix(Self.maxRecentlyClosed))
    }

    public init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        version = try container.decodeIfPresent(Int.self, forKey: .version) ?? Self.currentVersion
        let rawOpen = (try? container.decodeIfPresent([PersistedPinRecord].self, forKey: .openPins)) ?? []
        let rawClosed = (try? container.decodeIfPresent([PersistedPinRecord].self, forKey: .recentlyClosedPins)) ?? []
        var seenOpen: Set<UUID> = []
        openPins = rawOpen.filter { seenOpen.insert($0.id).inserted }
        var seenClosed: Set<UUID> = []
        recentlyClosedPins = Array(
            rawClosed
                .filter { !seenOpen.contains($0.id) && seenClosed.insert($0.id).inserted }
                .prefix(Self.maxRecentlyClosed)
        )
    }

    public static func decodeSafely(from data: Data) -> PinManifest {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        return (try? decoder.decode(PinManifest.self, from: data)) ?? PinManifest()
    }

    public func encodeData() throws -> Data {
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        return try encoder.encode(self)
    }

    public mutating func upsertOpen(_ record: PersistedPinRecord) {
        var normalized = record
        normalized.isOpen = true
        normalized.closedAt = nil
        recentlyClosedPins.removeAll { $0.id == normalized.id }
        if let index = openPins.firstIndex(where: { $0.id == normalized.id }) {
            openPins[index] = normalized
        } else {
            openPins.append(normalized)
        }
    }

    public mutating func closePin(id: UUID, closedAt: Date = Date()) {
        guard let index = openPins.firstIndex(where: { $0.id == id }) else { return }
        var record = openPins.remove(at: index)
        record.isOpen = false
        record.closedAt = closedAt
        recentlyClosedPins.removeAll { $0.id == id }
        recentlyClosedPins.insert(record, at: 0)
        pruneClosed()
    }

    public mutating func popMostRecentClosed() -> PersistedPinRecord? {
        guard !recentlyClosedPins.isEmpty else { return nil }
        var record = recentlyClosedPins.removeFirst()
        record.isOpen = true
        record.closedAt = nil
        upsertOpen(record)
        return record
    }

    public mutating func removeCompletely(id: UUID) {
        openPins.removeAll { $0.id == id }
        recentlyClosedPins.removeAll { $0.id == id }
    }

    public mutating func pruneClosed(maxClosed: Int = PinManifest.maxRecentlyClosed) {
        let limit = max(0, maxClosed)
        if recentlyClosedPins.count > limit {
            recentlyClosedPins = Array(recentlyClosedPins.prefix(limit))
        }
    }

    public var referencedImageFileNames: Set<String> {
        var names = Set(openPins.map(\.imageFileName))
        for record in recentlyClosedPins {
            names.insert(record.imageFileName)
        }
        return names
    }

    public func orphanedImageFileNames(existingFiles: [String]) -> [String] {
        let referenced = referencedImageFileNames
        return existingFiles.filter { fileName in
            fileName.lowercased().hasSuffix(".png") && !referenced.contains(fileName)
        }
    }
}
