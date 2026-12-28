import AppKit
import PastePlusCore
import QuickLookThumbnailing
import SwiftUI
import UniformTypeIdentifiers

extension ClipboardRecord {
    /// Absolute paths of a `.file` record (stored one per line in `text`).
    var filePaths: [String] {
        guard kind == .file, let text else { return [] }
        return text.split(separator: "\n").map(String.init)
    }

    var panelFileSummaryText: String {
        L("\(filePaths.count) 个项目", filePaths.count == 1 ? "1 item" : "\(filePaths.count) items")
    }
}

/// Facts about one stored path, read when its card appears (never at copy time).
struct FileItemInfo: Sendable {
    var exists: Bool
    var isDirectory: Bool
    var byteCount: Int64?
    var typeDescription: String?
}

/// What a file card shows in its header; computed off the main thread when the card appears.
struct FileRecordSummary: Sendable {
    /// Specific kind of the item(s), e.g. "PDF 文档" or "文件夹".
    var typeTitle: String
    /// Size of the file, or the combined size of several files; nil for folders or unknown.
    var sizeText: String?
    var isMissing: Bool
    var firstExists: Bool
}

/// 缓存的缩略图；`isIcon` 表示只是类型图标，不是文件内容。
final class FileThumbnail {
    let image: NSImage
    let isIcon: Bool

    init(image: NSImage, isIcon: Bool) {
        self.image = image
        self.isIcon = isIcon
    }
}

enum FileRecordSupport {
    /// Reads metadata only; call off the main thread (network volumes can be slow).
    nonisolated static func info(at path: String) -> FileItemInfo {
        let url = URL(fileURLWithPath: path)
        guard let values = try? url.resourceValues(forKeys: [
            .isDirectoryKey, .fileSizeKey, .contentTypeKey
        ]) else {
            return FileItemInfo(exists: false, isDirectory: false)
        }
        return FileItemInfo(
            exists: true,
            isDirectory: values.isDirectory ?? false,
            byteCount: values.fileSize.map(Int64.init),
            typeDescription: values.contentType?.localizedDescription
        )
    }

    /// Header facts for a file record: reads at most the first 50 paths.
    nonisolated static func summary(for paths: [String]) -> FileRecordSummary {
        let infos = paths.prefix(50).map { (path: $0, info: info(at: $0)) }
        let existing = infos.filter { $0.info.exists }
        guard !existing.isEmpty else {
            // 从其他设备收到的文件占满上限后会从最早的开始清理，和用户自己移走、删掉的不是一回事。
            let isCleaned = paths.contains(where: SyncController.receivedFiles.contains)
            return FileRecordSummary(typeTitle: isCleaned ? L("文件已清理", "File Cleaned Up") : L("文件已不存在", "File Missing"), sizeText: nil, isMissing: true, firstExists: false)
        }
        func label(_ entry: (path: String, info: FileItemInfo)) -> String {
            if entry.info.isDirectory { return L("文件夹", "Folder") }
            // Short, language-neutral labels ("GIF", "MP4", "PDF"); extensionless files fall back
            // to the system description.
            let ext = (entry.path as NSString).pathExtension.uppercased()
            if !ext.isEmpty { return ext }
            return entry.info.typeDescription ?? L("文件", "File")
        }
        let labels = Set(existing.map(label))
        let title = labels.count == 1 ? (labels.first ?? L("文件", "File")) : L("多个项目", "Multiple Items")
        let totalBytes = existing.reduce(Int64(0)) { $0 + ($1.info.isDirectory ? 0 : ($1.info.byteCount ?? 0)) }
        return FileRecordSummary(
            typeTitle: title,
            sizeText: totalBytes > 0 ? ByteCountFormatter.string(fromByteCount: totalBytes, countStyle: .file) : nil,
            isMissing: existing.count < infos.count,
            firstExists: infos.first?.info.exists ?? false
        )
    }

    /// Pasteboard-ready URLs for the paths that still exist.
    static func existingURLs(for record: ClipboardRecord) -> [URL] {
        record.filePaths
            .filter { FileManager.default.fileExists(atPath: $0) }
            .map { URL(fileURLWithPath: $0) }
    }

    @MainActor
    private static let thumbnails: NSCache<NSString, FileThumbnail> = {
        let cache = NSCache<NSString, FileThumbnail>()
        cache.countLimit = 48
        cache.totalCostLimit = 10 * 1024 * 1024
        return cache
    }()

    @MainActor
    static func clearThumbnails() {
        thumbnails.removeAllObjects()
    }

    @MainActor
    static func cachedThumbnail(for path: String, side: CGFloat) -> FileThumbnail? {
        thumbnails.object(forKey: "\(path)#\(Int(side))" as NSString)
    }

    /// Quick Look thumbnail (images, PDF, GIF first frame, video…) falling back to the file icon.
    @MainActor
    static func thumbnail(for path: String, exists: Bool, side: CGFloat) async -> FileThumbnail {
        let key = "\(path)#\(Int(side))" as NSString
        if let cached = thumbnails.object(forKey: key) { return cached }
        let image: NSImage
        var isIcon = true
        if exists {
            let request = QLThumbnailGenerator.Request(
                fileAt: URL(fileURLWithPath: path),
                size: CGSize(width: side, height: side),
                scale: 2,
                representationTypes: .all
            )
            if let representation = try? await QLThumbnailGenerator.shared
                .generateBestRepresentation(for: request) {
                image = representation.nsImage
                isIcon = representation.type == .icon
            } else {
                image = await Task.detached(priority: .utility) {
                    NSWorkspace.shared.icon(forFile: path)
                }.value
            }
        } else {
            image = await Task.detached(priority: .utility) {
                let type = UTType(filenameExtension: (path as NSString).pathExtension) ?? .data
                return NSWorkspace.shared.icon(for: type)
            }.value
        }
        let cost: Int = {
            if let cgImage = image.cgImage(forProposedRect: nil, context: nil, hints: nil) {
                return max(1, cgImage.width * cgImage.height * 4)
            }
            return max(1, Int(side * side * 16))
        }()
        let thumbnail = FileThumbnail(image: image, isIcon: isIcon)
        thumbnails.setObject(thumbnail, forKey: key, cost: cost)
        return thumbnail
    }
}

/// Card body for file records: thumbnail (or icon) with the file name underneath. The type and
/// size live in the card header and the item count in the footer.
struct FileRecordPreview: View {
    var record: ClipboardRecord
    var summary: FileRecordSummary?

    @ObservedObject private var themeController = PanelThemeController.shared
    @Environment(\.isPanelVisible) private var isPanelVisible
    @State private var thumbnail: FileThumbnail?

    private static let thumbnailSide: CGFloat = 192

    private var resolvedThumbnail: FileThumbnail? {
        guard isPanelVisible else { return nil }
        if let thumbnail { return thumbnail }
        guard let first = record.filePaths.first else { return nil }
        return FileRecordSupport.cachedThumbnail(for: first, side: Self.thumbnailSide)
    }

    /// 缩略图下方的文件名：同一类型的文件靠它区分。
    private var fileName: String {
        let paths = record.filePaths
        guard let first = paths.first else { return record.preview }
        let name = (first as NSString).lastPathComponent
        return paths.count == 1 ? name : L("\(name) 等 \(paths.count) 项", "\(name) + \(paths.count - 1) more")
    }

    var body: some View {
        let _ = themeController.revision
        VStack(spacing: PanelDesign.spacingXS) {
            Group {
                if let resolvedThumbnail {
                    Image(nsImage: resolvedThumbnail.image)
                        .resizable()
                        .scaledToFit()
                        .clipShape(PanelChromeShape(role: .card, corner: PanelDesign.mediaCorner))
                        // 白底文档缩略图在浅色卡片上需要描边才看得出边界；类型图标不加框。
                        .overlay {
                            if !resolvedThumbnail.isIcon {
                                PanelChromeShape(role: .card, corner: PanelDesign.mediaCorner)
                                    .strokeBorder(PanelDesign.borderSubtle, lineWidth: 1)
                            }
                        }
                        .opacity(summary?.firstExists == false ? PanelDesign.disabledOpacity : 1)
                } else {
                    Color.clear
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)

            Text(fileName)
                .font(PanelDesign.captionFont)
                .foregroundStyle(summary?.isMissing == true ? PanelDesign.textMuted : PanelDesign.textPrimary)
                .lineLimit(2)
                .truncationMode(.middle)
                .multilineTextAlignment(.center)
                .fixedSize(horizontal: false, vertical: true)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .task(id: isPanelVisible ? record.id : nil) {
            guard isPanelVisible, let first = record.filePaths.first else {
                if thumbnail != nil { thumbnail = nil }
                return
            }
            if let cached = FileRecordSupport.cachedThumbnail(for: first, side: Self.thumbnailSide) {
                if thumbnail !== cached { thumbnail = cached }
                return
            }
            let exists = await Task.detached(priority: .utility) {
                FileRecordSupport.info(at: first).exists
            }.value
            guard !Task.isCancelled else { return }
            let loaded = await FileRecordSupport.thumbnail(
                for: first,
                exists: exists,
                side: Self.thumbnailSide
            )
            guard !Task.isCancelled else { return }
            thumbnail = loaded
        }
        .onDisappear {
            if thumbnail != nil { thumbnail = nil }
        }
    }
}
