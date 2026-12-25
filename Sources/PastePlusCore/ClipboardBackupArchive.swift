import Foundation
import SQLite3
import zlib

public enum ClipboardBackupPlatform: String, Codable, Equatable, Sendable {
    case macos
    case windows
}

public enum ClipboardBackupImportMode: String, Codable, Equatable, Sendable {
    case merge
    case replace
}

public struct ClipboardBackupManifest: Codable, Equatable, Sendable {
    public let formatVersion: Int
    public let schemaVersion: Int
    public let platform: ClipboardBackupPlatform
    public let appVersion: String
    public let createdAt: Date
    public let recordCount: Int
    public let favoriteCount: Int
    public let groupCount: Int
    public let todoCount: Int
    public let qrCodeCount: Int
    public let imageFileCount: Int
    public let qrCodeFileCount: Int

    public init(
        formatVersion: Int = ClipboardBackupArchive.currentFormatVersion,
        schemaVersion: Int = SQLiteDatabaseStore.schemaVersion,
        platform: ClipboardBackupPlatform = .macos,
        appVersion: String,
        createdAt: Date,
        recordCount: Int,
        favoriteCount: Int,
        groupCount: Int,
        todoCount: Int,
        qrCodeCount: Int,
        imageFileCount: Int,
        qrCodeFileCount: Int
    ) {
        self.formatVersion = formatVersion
        self.schemaVersion = schemaVersion
        self.platform = platform
        self.appVersion = appVersion
        self.createdAt = createdAt
        self.recordCount = recordCount
        self.favoriteCount = favoriteCount
        self.groupCount = groupCount
        self.todoCount = todoCount
        self.qrCodeCount = qrCodeCount
        self.imageFileCount = imageFileCount
        self.qrCodeFileCount = qrCodeFileCount
    }
}

public struct ClipboardBackupInspection: Equatable, Sendable {
    public let manifest: ClipboardBackupManifest
    public let archiveSizeBytes: Int64

    public init(manifest: ClipboardBackupManifest, archiveSizeBytes: Int64) {
        self.manifest = manifest
        self.archiveSizeBytes = archiveSizeBytes
    }
}

public struct ClipboardBackupExportResult: Equatable, Sendable {
    public let archiveURL: URL
    public let manifest: ClipboardBackupManifest
    public let archiveSizeBytes: Int64

    public init(archiveURL: URL, manifest: ClipboardBackupManifest, archiveSizeBytes: Int64) {
        self.archiveURL = archiveURL
        self.manifest = manifest
        self.archiveSizeBytes = archiveSizeBytes
    }
}

public struct ClipboardBackupImportResult: Equatable, Sendable {
    public let mode: ClipboardBackupImportMode
    public let manifest: ClipboardBackupManifest
    public let importedRecordCount: Int
    public let mergedDuplicateRecordCount: Int
    public let importedGroupCount: Int
    public let importedTodoCount: Int
    public let importedQRCodeCount: Int
    public let copiedImageFileCount: Int
    public let copiedQRCodeFileCount: Int
    public let safetyBackupPath: String?

    public init(
        mode: ClipboardBackupImportMode,
        manifest: ClipboardBackupManifest,
        importedRecordCount: Int,
        mergedDuplicateRecordCount: Int,
        importedGroupCount: Int,
        importedTodoCount: Int,
        importedQRCodeCount: Int,
        copiedImageFileCount: Int,
        copiedQRCodeFileCount: Int,
        safetyBackupPath: String?
    ) {
        self.mode = mode
        self.manifest = manifest
        self.importedRecordCount = importedRecordCount
        self.mergedDuplicateRecordCount = mergedDuplicateRecordCount
        self.importedGroupCount = importedGroupCount
        self.importedTodoCount = importedTodoCount
        self.importedQRCodeCount = importedQRCodeCount
        self.copiedImageFileCount = copiedImageFileCount
        self.copiedQRCodeFileCount = copiedQRCodeFileCount
        self.safetyBackupPath = safetyBackupPath
    }
}

public enum ClipboardBackupError: Error, LocalizedError, Equatable {
    case invalidArchive(String)
    case unsafeEntryPath(String)
    case archiveLimitExceeded(String)
    case missingManifest
    case unsupportedFormatVersion(Int)
    case unsupportedSchemaVersion(Int)
    case missingDatabase
    case corruptDatabase(String)
    case ioFailed(String)

    public var errorDescription: String? {
        switch self {
        case let .invalidArchive(message):
            L("备份文件无效或已损坏：\(message)", "Backup archive is invalid or corrupted: \(message)")
        case let .unsafeEntryPath(path):
            L("备份文件包含不安全路径，已拒绝导入：\(path)", "Backup archive contains an unsafe path and was rejected: \(path)")
        case let .archiveLimitExceeded(message):
            L("备份文件超出安全大小或条目限制：\(message)", "Backup archive exceeds safety size or entry limits: \(message)")
        case .missingManifest:
            L("备份文件缺少 manifest.json 清单。", "Backup archive is missing manifest.json.")
        case let .unsupportedFormatVersion(version):
            L("备份格式版本 \(version) 不受当前版本支持，请升级 PastePlus。", "Backup format version \(version) is not supported. Please update PastePlus.")
        case let .unsupportedSchemaVersion(version):
            L("备份数据库版本 \(version) 不受当前版本支持，请升级 PastePlus。", "Backup database schema version \(version) is not supported. Please update PastePlus.")
        case .missingDatabase:
            L("备份文件缺少 database.sqlite3 数据库。", "Backup archive is missing database.sqlite3.")
        case let .corruptDatabase(message):
            L("备份中的数据库校验失败：\(message)", "Database validation in backup failed: \(message)")
        case let .ioFailed(message):
            L("备份读写失败：\(message)", "Backup I/O failed: \(message)")
        }
    }
}

public struct ClipboardBackupArchiveLimits: Equatable, Sendable {
    public let maxEntries: Int
    public let maxEntryBytes: Int64
    public let maxTotalBytes: Int64

    public static let `default` = ClipboardBackupArchiveLimits(
        maxEntries: 100_000,
        maxEntryBytes: 2 * 1024 * 1024 * 1024,
        maxTotalBytes: 4 * 1024 * 1024 * 1024
    )

    public init(maxEntries: Int, maxEntryBytes: Int64, maxTotalBytes: Int64) {
        self.maxEntries = maxEntries
        self.maxEntryBytes = maxEntryBytes
        self.maxTotalBytes = maxTotalBytes
    }
}

/// 跨平台本地备份（`.ppbackup` 标准 PKZIP 归档）读写器。
/// 零外部依赖：使用系统 `zlib` 实现标准 Store / Deflate 与 CRC32，100% 兼容 .NET `ZipArchive` 和系统 `unzip`。
public enum ClipboardBackupArchive {
    public static let currentFormatVersion = 1
    public static let maximumReadableSchemaVersion = 3
    public static let fileExtension = "ppbackup"

    static let manifestEntryName = "manifest.json"
    static let databaseEntryName = "database.sqlite3"
    static let imagesPrefix = "images/"
    static let qrCodesPrefix = "qrcodes/"

    private static let sqliteMagic = Data("SQLite format 3\0".utf8)

    /// 跨平台规范化历史遗留绝对路径（同时兼容 macOS `/` 与 Windows `\` 分隔符），
    /// 返回安全的单层文件名；包含非法字符或空值时返回 nil。
    public static func normalizeAssetFileName(_ rawPath: String) -> String? {
        let trimmed = rawPath.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return nil }
        let segments = trimmed.split(whereSeparator: { $0 == "/" || $0 == "\\" })
        guard let last = segments.last else { return nil }
        let candidate = String(last)
        return isSafeSingleFileName(candidate) ? candidate : nil
    }

    static func isSafeSingleFileName(_ name: String) -> Bool {
        guard !name.isEmpty, name != ".", name != ".." else { return false }
        for scalar in name.unicodeScalars {
            if scalar.value < 0x20 || scalar.value == 0x7F { return false }
            if scalar == "/" || scalar == "\\" || scalar == ":" { return false }
        }
        return true
    }

    /// 预检 `.ppbackup` / `.zip` 归档：校验 ZIP 结构、路径安全、大小限制与 `manifest.json`，不修改本机数据。
    public static func inspect(
        archiveURL: URL,
        limits: ClipboardBackupArchiveLimits = .default
    ) throws -> ClipboardBackupInspection {
        let fileSize = try regularFileSize(at: archiveURL)
        let reader = try PKZipReader(url: archiveURL, limits: limits)
        let entriesByName = try validateArchiveEntries(reader.entries, limits: limits)
        guard let manifestEntry = entriesByName[manifestEntryName] else {
            throw ClipboardBackupError.missingManifest
        }
        guard entriesByName[databaseEntryName] != nil else {
            throw ClipboardBackupError.missingDatabase
        }
        let manifestData = try reader.extractEntryData(manifestEntry, maxBytes: min(limits.maxEntryBytes, 4 * 1024 * 1024))
        let manifest = try decodeAndValidateManifest(manifestData)
        return ClipboardBackupInspection(manifest: manifest, archiveSizeBytes: fileSize)
    }

    /// 导出本机数据库快照（已清除 `settings` 表并规范化相对路径）及关联图片/二维码到 `.ppbackup`。
    public static func exportBackup(
        from store: SQLiteDatabaseStore,
        imagesDirectory: URL,
        qrCodesDirectory: URL,
        to destinationURL: URL,
        appVersion: String,
        now: Date = Date()
    ) throws -> ClipboardBackupExportResult {
        let fm = FileManager.default
        let stagingDir = fm.temporaryDirectory
            .appendingPathComponent("PastePlus-backup-export-\(UUID().uuidString)", isDirectory: true)
        try fm.createDirectory(at: stagingDir, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        defer { try? fm.removeItem(at: stagingDir) }

        let snapshotURL = stagingDir.appendingPathComponent(databaseEntryName)
        let snapshotSummary = try store.exportBackupSnapshot(to: snapshotURL)

        var imageFiles: [(entryName: String, sourceURL: URL)] = []
        var seenImages = Set<String>()
        for rawPath in snapshotSummary.referencedImagePaths.sorted() {
            guard let resolved = resolveExistingAsset(rawPath, under: imagesDirectory),
                  let safeName = normalizeAssetFileName(resolved.lastPathComponent) else {
                continue
            }
            if seenImages.insert(safeName).inserted {
                imageFiles.append((imagesPrefix + safeName, resolved))
            }
            // macOS 附件为 `<image>.pasteboard`；若曾导入过 Windows 备份，也兼容 `ChangeExtension(.pasteboard)`。
            let sidecars: [URL] = [
                ClipboardImageStorage.pasteboardURL(for: resolved),
                resolved.deletingPathExtension().appendingPathExtension("pasteboard")
            ]
            for sidecar in sidecars {
                guard fm.fileExists(atPath: sidecar.path),
                      let sidecarName = normalizeAssetFileName(sidecar.lastPathComponent),
                      seenImages.insert(sidecarName).inserted else {
                    continue
                }
                imageFiles.append((imagesPrefix + sidecarName, sidecar))
            }
        }

        var qrFiles: [(entryName: String, sourceURL: URL)] = []
        var seenQRs = Set<String>()
        for rawPath in snapshotSummary.referencedQRCodePaths.sorted() {
            guard let resolved = resolveExistingAsset(rawPath, under: qrCodesDirectory),
                  let safeName = normalizeAssetFileName(resolved.lastPathComponent) else {
                continue
            }
            if seenQRs.insert(safeName).inserted {
                qrFiles.append((qrCodesPrefix + safeName, resolved))
            }
        }

        let normalizedCreatedAt = Date(timeIntervalSince1970: floor(now.timeIntervalSince1970))
        let manifest = ClipboardBackupManifest(
            formatVersion: currentFormatVersion,
            schemaVersion: SQLiteDatabaseStore.schemaVersion,
            platform: .macos,
            appVersion: appVersion.isEmpty ? "0.0.0" : appVersion,
            createdAt: normalizedCreatedAt,
            recordCount: snapshotSummary.recordCount,
            favoriteCount: snapshotSummary.favoriteCount,
            groupCount: snapshotSummary.groupCount,
            todoCount: snapshotSummary.todoCount,
            qrCodeCount: snapshotSummary.qrCodeCount,
            imageFileCount: imageFiles.count,
            qrCodeFileCount: qrFiles.count
        )
        let manifestData = try encodeManifest(manifest)

        let parentDir = destinationURL.deletingLastPathComponent()
        try fm.createDirectory(at: parentDir, withIntermediateDirectories: true)
        let temporaryArchiveURL = stagingDir.appendingPathComponent("archive.ppbackup.tmp")
        let writer = try PKZipWriter(url: temporaryArchiveURL, modificationDate: now)
        try writer.addEntry(name: manifestEntryName, data: manifestData, compress: true)
        try writer.addFileEntry(name: databaseEntryName, sourceURL: snapshotURL, compress: true)
        for item in imageFiles {
            try writer.addFileEntry(name: item.entryName, sourceURL: item.sourceURL, compress: shouldCompressAsset(item.entryName))
        }
        for item in qrFiles {
            try writer.addFileEntry(name: item.entryName, sourceURL: item.sourceURL, compress: shouldCompressAsset(item.entryName))
        }
        try writer.finish()

        try? fm.setAttributes([.posixPermissions: 0o600], ofItemAtPath: temporaryArchiveURL.path)
        if fm.fileExists(atPath: destinationURL.path) {
            _ = try fm.replaceItemAt(destinationURL, withItemAt: temporaryArchiveURL)
        } else {
            try fm.moveItem(at: temporaryArchiveURL, to: destinationURL)
        }
        let archiveSize = try regularFileSize(at: destinationURL)
        return ClipboardBackupExportResult(
            archiveURL: destinationURL,
            manifest: manifest,
            archiveSizeBytes: archiveSize
        )
    }

    /// 校验并导入 `.ppbackup` / `.zip` 归档到指定 SQLite 数据库与资源目录。
    /// 绝不覆盖本机 `settings` 表；`replace` 模式会先生成 `database.sqlite3.pre-restore-<timestamp>.bak`。
    public static func importBackup(
        from archiveURL: URL,
        into store: SQLiteDatabaseStore,
        imagesDirectory: URL,
        qrCodesDirectory: URL,
        mode: ClipboardBackupImportMode,
        now: Date = Date(),
        limits: ClipboardBackupArchiveLimits = .default
    ) throws -> ClipboardBackupImportResult {
        let fm = FileManager.default
        let reader = try PKZipReader(url: archiveURL, limits: limits)
        let entriesByName = try validateArchiveEntries(reader.entries, limits: limits)
        guard let manifestEntry = entriesByName[manifestEntryName] else {
            throw ClipboardBackupError.missingManifest
        }
        guard let databaseEntry = entriesByName[databaseEntryName] else {
            throw ClipboardBackupError.missingDatabase
        }
        let manifestData = try reader.extractEntryData(manifestEntry, maxBytes: min(limits.maxEntryBytes, 4 * 1024 * 1024))
        let manifest = try decodeAndValidateManifest(manifestData)

        let stagingDir = fm.temporaryDirectory
            .appendingPathComponent("PastePlus-backup-import-\(UUID().uuidString)", isDirectory: true)
        try fm.createDirectory(at: stagingDir, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        defer { try? fm.removeItem(at: stagingDir) }

        let extractedDBURL = stagingDir.appendingPathComponent(databaseEntryName)
        let extractedImagesDir = stagingDir.appendingPathComponent("images", isDirectory: true)
        let extractedQRsDir = stagingDir.appendingPathComponent("qrcodes", isDirectory: true)
        try fm.createDirectory(at: extractedImagesDir, withIntermediateDirectories: true)
        try fm.createDirectory(at: extractedQRsDir, withIntermediateDirectories: true)

        var totalExtractedBytes: Int64 = Int64(manifestData.count)
        let dbBytes = try reader.extractEntryToFile(
            databaseEntry,
            destinationURL: extractedDBURL,
            maxEntryBytes: limits.maxEntryBytes,
            remainingTotalBytes: limits.maxTotalBytes - totalExtractedBytes
        )
        totalExtractedBytes += dbBytes

        try validateExtractedSQLiteDatabase(at: extractedDBURL)

        var stagedImageNames: [String] = []
        var stagedQRNames: [String] = []
        for entry in reader.entries {
            if entry.isDirectory { continue }
            if entry.name.hasPrefix(imagesPrefix) {
                let fileName = String(entry.name.dropFirst(imagesPrefix.count))
                let dest = extractedImagesDir.appendingPathComponent(fileName)
                let written = try reader.extractEntryToFile(
                    entry,
                    destinationURL: dest,
                    maxEntryBytes: limits.maxEntryBytes,
                    remainingTotalBytes: limits.maxTotalBytes - totalExtractedBytes
                )
                totalExtractedBytes += written
                stagedImageNames.append(fileName)
            } else if entry.name.hasPrefix(qrCodesPrefix) {
                let fileName = String(entry.name.dropFirst(qrCodesPrefix.count))
                let dest = extractedQRsDir.appendingPathComponent(fileName)
                let written = try reader.extractEntryToFile(
                    entry,
                    destinationURL: dest,
                    maxEntryBytes: limits.maxEntryBytes,
                    remainingTotalBytes: limits.maxTotalBytes - totalExtractedBytes
                )
                totalExtractedBytes += written
                stagedQRNames.append(fileName)
            }
        }

        // 先复制缺失图片与二维码文件（记录本次新创建文件以便事务失败时回滚清理），
        // 这样数据库导入事务中能立即读取真实文件体积写入 image_bytes。
        try fm.createDirectory(at: imagesDirectory, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        try fm.createDirectory(at: qrCodesDirectory, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])

        var newlyCreatedAssets: [URL] = []
        var copiedImageCount = 0
        var copiedQRCount = 0
        do {
            for name in stagedImageNames {
                let src = extractedImagesDir.appendingPathComponent(name)
                let dst = imagesDirectory.appendingPathComponent(name)
                if try installStagedAsset(from: src, to: dst, overwrite: mode == .replace, createdTracker: &newlyCreatedAssets) {
                    copiedImageCount += 1
                }
            }
            for name in stagedQRNames {
                let src = extractedQRsDir.appendingPathComponent(name)
                let dst = qrCodesDirectory.appendingPathComponent(name)
                if try installStagedAsset(from: src, to: dst, overwrite: mode == .replace, createdTracker: &newlyCreatedAssets) {
                    copiedQRCount += 1
                }
            }

            let dbResult = try store.restoreFromBackupDatabase(
                at: extractedDBURL,
                mode: mode,
                now: now
            )

            return ClipboardBackupImportResult(
                mode: mode,
                manifest: manifest,
                importedRecordCount: dbResult.importedRecordCount,
                mergedDuplicateRecordCount: dbResult.mergedDuplicateRecordCount,
                importedGroupCount: dbResult.importedGroupCount,
                importedTodoCount: dbResult.importedTodoCount,
                importedQRCodeCount: dbResult.importedQRCodeCount,
                copiedImageFileCount: copiedImageCount,
                copiedQRCodeFileCount: copiedQRCount,
                safetyBackupPath: dbResult.safetyBackupPath
            )
        } catch {
            for url in newlyCreatedAssets {
                try? fm.removeItem(at: url)
            }
            throw error
        }
    }

    // MARK: - Internal helpers

    private static func installStagedAsset(
        from sourceURL: URL,
        to destinationURL: URL,
        overwrite: Bool,
        createdTracker: inout [URL]
    ) throws -> Bool {
        let fm = FileManager.default
        if fm.fileExists(atPath: destinationURL.path) {
            if !overwrite { return false }
            let temp = destinationURL.appendingPathExtension("restore-tmp-\(UUID().uuidString)")
            try fm.copyItem(at: sourceURL, to: temp)
            try? fm.setAttributes([.posixPermissions: 0o600], ofItemAtPath: temp.path)
            _ = try fm.replaceItemAt(destinationURL, withItemAt: temp)
            return true
        }
        try fm.copyItem(at: sourceURL, to: destinationURL)
        try? fm.setAttributes([.posixPermissions: 0o600], ofItemAtPath: destinationURL.path)
        createdTracker.append(destinationURL)
        return true
    }

    private static func resolveExistingAsset(_ rawPath: String, under root: URL) -> URL? {
        let fm = FileManager.default
        if let safeName = normalizeAssetFileName(rawPath) {
            let direct = root.appendingPathComponent(safeName)
            if fm.fileExists(atPath: direct.path) {
                return direct
            }
        }
        if (rawPath as NSString).isAbsolutePath {
            let absolute = URL(fileURLWithPath: rawPath).standardizedFileURL.resolvingSymlinksInPath()
            let resolvedRoot = root.standardizedFileURL.resolvingSymlinksInPath()
            let prefix = resolvedRoot.path.hasSuffix("/") ? resolvedRoot.path : resolvedRoot.path + "/"
            if absolute.path.hasPrefix(prefix), fm.fileExists(atPath: absolute.path) {
                return absolute
            }
        }
        return nil
    }

    private static func shouldCompressAsset(_ entryName: String) -> Bool {
        let ext = (entryName as NSString).pathExtension.lowercased()
        switch ext {
        case "png", "jpg", "jpeg", "webp", "heic", "gif", "zip", "gz":
            return false
        default:
            return true
        }
    }

    private static func regularFileSize(at url: URL) throws -> Int64 {
        do {
            let attrs = try FileManager.default.attributesOfItem(atPath: url.path)
            return (attrs[.size] as? NSNumber)?.int64Value ?? 0
        } catch {
            throw ClipboardBackupError.ioFailed(error.localizedDescription)
        }
    }

    private static func encodeManifest(_ manifest: ClipboardBackupManifest) throws -> Data {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        encoder.dateEncodingStrategy = .custom { date, encoder in
            var container = encoder.singleValueContainer()
            let formatter = ISO8601DateFormatter()
            formatter.formatOptions = [.withInternetDateTime]
            formatter.timeZone = TimeZone(secondsFromGMT: 0)
            try container.encode(formatter.string(from: date))
        }
        return try encoder.encode(manifest)
    }

    private static func decodeAndValidateManifest(_ data: Data) throws -> ClipboardBackupManifest {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .custom { decoder in
            let container = try decoder.singleValueContainer()
            let raw = try container.decode(String.self)
            let withFractional = ISO8601DateFormatter()
            withFractional.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
            if let date = withFractional.date(from: raw) {
                return date
            }
            let plain = ISO8601DateFormatter()
            plain.formatOptions = [.withInternetDateTime]
            if let date = plain.date(from: raw) {
                return date
            }
            throw DecodingError.dataCorruptedError(in: container, debugDescription: "Invalid ISO8601 date: \(raw)")
        }
        let manifest: ClipboardBackupManifest
        do {
            manifest = try decoder.decode(ClipboardBackupManifest.self, from: data)
        } catch {
            throw ClipboardBackupError.invalidArchive("manifest.json: \(error.localizedDescription)")
        }
        guard manifest.formatVersion == currentFormatVersion else {
            throw ClipboardBackupError.unsupportedFormatVersion(manifest.formatVersion)
        }
        guard manifest.schemaVersion >= 1 && manifest.schemaVersion <= maximumReadableSchemaVersion else {
            throw ClipboardBackupError.unsupportedSchemaVersion(manifest.schemaVersion)
        }
        return manifest
    }

    private static func validateArchiveEntries(
        _ entries: [PKZipEntry],
        limits: ClipboardBackupArchiveLimits
    ) throws -> [String: PKZipEntry] {
        guard entries.count <= limits.maxEntries else {
            throw ClipboardBackupError.archiveLimitExceeded("entries \(entries.count) > \(limits.maxEntries)")
        }
        var declaredTotal: Int64 = 0
        var map: [String: PKZipEntry] = [:]
        for entry in entries {
            try validateEntrySecurity(entry)
            if entry.isDirectory {
                guard entry.name == imagesPrefix || entry.name == qrCodesPrefix else {
                    throw ClipboardBackupError.unsafeEntryPath(entry.name)
                }
                continue
            }
            guard map[entry.name] == nil else {
                throw ClipboardBackupError.invalidArchive("duplicate entry \(entry.name)")
            }
            guard entry.uncompressedSize <= UInt64(limits.maxEntryBytes) else {
                throw ClipboardBackupError.archiveLimitExceeded("\(entry.name) exceeds per-entry limit")
            }
            let (nextTotal, overflow) = declaredTotal.addingReportingOverflow(Int64(entry.uncompressedSize))
            guard !overflow && nextTotal <= limits.maxTotalBytes else {
                throw ClipboardBackupError.archiveLimitExceeded("archive total size exceeds limit")
            }
            declaredTotal = nextTotal
            map[entry.name] = entry
        }
        return map
    }

    private static func validateEntrySecurity(_ entry: PKZipEntry) throws {
        if entry.isSymlink {
            throw ClipboardBackupError.unsafeEntryPath(entry.name)
        }
        let name = entry.name
        guard !name.isEmpty else {
            throw ClipboardBackupError.unsafeEntryPath(name)
        }
        if name.hasPrefix("/") || name.hasPrefix("\\") || name.contains("\\") || name.contains("\0") {
            throw ClipboardBackupError.unsafeEntryPath(name)
        }
        for scalar in name.unicodeScalars where scalar.value < 0x20 || scalar.value == 0x7F {
            throw ClipboardBackupError.unsafeEntryPath(name)
        }
        let parts = name.split(separator: "/", omittingEmptySubsequences: false)
        for part in parts where part == "." || part == ".." {
            throw ClipboardBackupError.unsafeEntryPath(name)
        }
        if entry.isDirectory {
            guard name == imagesPrefix || name == qrCodesPrefix else {
                throw ClipboardBackupError.unsafeEntryPath(name)
            }
            return
        }
        if name == manifestEntryName || name == databaseEntryName {
            return
        }
        if name.hasPrefix(imagesPrefix) {
            let fileName = String(name.dropFirst(imagesPrefix.count))
            guard isSafeSingleFileName(fileName) else {
                throw ClipboardBackupError.unsafeEntryPath(name)
            }
            return
        }
        if name.hasPrefix(qrCodesPrefix) {
            let fileName = String(name.dropFirst(qrCodesPrefix.count))
            guard isSafeSingleFileName(fileName) else {
                throw ClipboardBackupError.unsafeEntryPath(name)
            }
            return
        }
        throw ClipboardBackupError.unsafeEntryPath(name)
    }

    private static func validateExtractedSQLiteDatabase(at url: URL) throws {
        let handle = try FileHandle(forReadingFrom: url)
        let header = try handle.read(upToCount: sqliteMagic.count) ?? Data()
        try? handle.close()
        guard header == sqliteMagic else {
            throw ClipboardBackupError.corruptDatabase(L("不是有效的 SQLite 数据库文件", "Not a valid SQLite database file"))
        }

        var db: OpaquePointer?
        let openCode = sqlite3_open_v2(url.path, &db, SQLITE_OPEN_READONLY | SQLITE_OPEN_FULLMUTEX, nil)
        guard openCode == SQLITE_OK, let db else {
            let message = db.map { String(cString: sqlite3_errmsg($0)) } ?? "open failed"
            if let db { sqlite3_close(db) }
            throw ClipboardBackupError.corruptDatabase(message)
        }
        defer { sqlite3_close(db) }

        let integrity = try querySingleText(db, sql: "PRAGMA integrity_check")
        guard integrity == "ok" else {
            throw ClipboardBackupError.corruptDatabase(integrity ?? "integrity_check failed")
        }
        let userVersion = try querySingleInt(db, sql: "PRAGMA user_version")
        guard userVersion <= maximumReadableSchemaVersion else {
            throw ClipboardBackupError.unsupportedSchemaVersion(userVersion)
        }
        let hasRecordsTable = try querySingleInt(
            db,
            sql: "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'clipboard_records'"
        )
        guard hasRecordsTable == 1 else {
            throw ClipboardBackupError.corruptDatabase(L("缺少 clipboard_records 数据表", "Missing clipboard_records table"))
        }
    }

    private static func querySingleText(_ db: OpaquePointer, sql: String) throws -> String? {
        var stmt: OpaquePointer?
        guard sqlite3_prepare_v2(db, sql, -1, &stmt, nil) == SQLITE_OK else {
            throw ClipboardBackupError.corruptDatabase(String(cString: sqlite3_errmsg(db)))
        }
        defer { sqlite3_finalize(stmt) }
        guard sqlite3_step(stmt) == SQLITE_ROW else { return nil }
        guard let cStr = sqlite3_column_text(stmt, 0) else { return nil }
        return String(cString: cStr)
    }

    private static func querySingleInt(_ db: OpaquePointer, sql: String) throws -> Int {
        var stmt: OpaquePointer?
        guard sqlite3_prepare_v2(db, sql, -1, &stmt, nil) == SQLITE_OK else {
            throw ClipboardBackupError.corruptDatabase(String(cString: sqlite3_errmsg(db)))
        }
        defer { sqlite3_finalize(stmt) }
        guard sqlite3_step(stmt) == SQLITE_ROW else { return 0 }
        return Int(sqlite3_column_int64(stmt, 0))
    }
}

// MARK: - Pure Swift + zlib Standard PKZIP Writer & Reader

public struct PKZipEntry: Equatable, Sendable {
    public let name: String
    public let compressionMethod: UInt16
    public let generalPurposeBitFlag: UInt16
    public let crc32: UInt32
    public let compressedSize: UInt64
    public let uncompressedSize: UInt64
    public let localHeaderOffset: UInt64
    public let versionMadeBy: UInt16
    public let externalAttributes: UInt32

    public var isDirectory: Bool {
        name.hasSuffix("/")
    }

    public var isSymlink: Bool {
        let hostOS = versionMadeBy >> 8
        // Unix (3) 或 macOS (19) 下的 externalAttributes 高 16 位保存 POSIX st_mode
        if hostOS == 3 || hostOS == 19 {
            let fileType = (externalAttributes >> 16) & 0o170000
            if fileType == 0o120000 { return true }
        } else {
            // 即使 versionMadeBy 未标 Unix，只要高 16 位显式标记 S_IFLNK 也按符号链接拒绝
            let fileType = (externalAttributes >> 16) & 0o170000
            if fileType == 0o120000 { return true }
        }
        return false
    }
}

public final class PKZipWriter {
    private struct WrittenEntry {
        let nameData: Data
        let method: UInt16
        let crc: UInt32
        let compressedSize: UInt64
        let uncompressedSize: UInt64
        let localHeaderOffset: UInt64
        let usesZip64: Bool
        let externalAttributes: UInt32
    }

    private let handle: FileHandle
    private let dosTime: UInt16
    private let dosDate: UInt16
    private var currentOffset: UInt64 = 0
    private var entries: [WrittenEntry] = []
    private var finished = false

    public init(url: URL, modificationDate: Date = Date()) throws {
        FileManager.default.createFile(atPath: url.path, contents: nil, attributes: [.posixPermissions: 0o600])
        do {
            handle = try FileHandle(forWritingTo: url)
        } catch {
            throw ClipboardBackupError.ioFailed(error.localizedDescription)
        }
        let dos = Self.dosTimestamp(for: modificationDate)
        dosTime = dos.time
        dosDate = dos.date
    }

    deinit {
        try? handle.close()
    }

    public func addEntry(
        name: String,
        data: Data,
        compress: Bool = true,
        externalAttributes: UInt32 = (0o100644 << 16)
    ) throws {
        guard !finished else {
            throw ClipboardBackupError.ioFailed("ZIP writer already finished")
        }
        let nameData = Data(name.utf8)
        let uncompressedSize = UInt64(data.count)
        let crc = Self.computeCRC32(data)

        var method: UInt16 = 0
        var payload = data
        if compress && !data.isEmpty {
            let deflated = try Self.deflateRaw(data)
            if deflated.count < data.count {
                method = 8
                payload = deflated
            }
        }
        let compressedSize = UInt64(payload.count)
        let localOffset = currentOffset
        let needsZip64Size = uncompressedSize >= 0xFFFF_FFFF || compressedSize >= 0xFFFF_FFFF
        let needsZip64Offset = localOffset >= 0xFFFF_FFFF
        let versionNeeded: UInt16 = (needsZip64Size || needsZip64Offset) ? 45 : 20

        var localExtra = Data()
        if needsZip64Size {
            localExtra.appendLE(UInt16(0x0001))
            localExtra.appendLE(UInt16(16))
            localExtra.appendLE(uncompressedSize)
            localExtra.appendLE(compressedSize)
        }

        var localHeader = Data()
        localHeader.reserveCapacity(30 + nameData.count + localExtra.count)
        localHeader.appendLE(UInt32(0x0403_4B50))
        localHeader.appendLE(versionNeeded)
        localHeader.appendLE(UInt16(0x0800)) // UTF-8 filename flag
        localHeader.appendLE(method)
        localHeader.appendLE(dosTime)
        localHeader.appendLE(dosDate)
        localHeader.appendLE(crc)
        localHeader.appendLE(needsZip64Size ? UInt32.max : UInt32(compressedSize))
        localHeader.appendLE(needsZip64Size ? UInt32.max : UInt32(uncompressedSize))
        localHeader.appendLE(UInt16(nameData.count))
        localHeader.appendLE(UInt16(localExtra.count))
        localHeader.append(nameData)
        localHeader.append(localExtra)

        try writeChunk(localHeader)
        if !payload.isEmpty {
            try writeChunk(payload)
        }

        entries.append(WrittenEntry(
            nameData: nameData,
            method: method,
            crc: crc,
            compressedSize: compressedSize,
            uncompressedSize: uncompressedSize,
            localHeaderOffset: localOffset,
            usesZip64: needsZip64Size || needsZip64Offset,
            externalAttributes: externalAttributes
        ))
    }

    public func addFileEntry(name: String, sourceURL: URL, compress: Bool = true) throws {
        let data: Data
        do {
            data = try Data(contentsOf: sourceURL, options: .mappedIfSafe)
        } catch {
            throw ClipboardBackupError.ioFailed(error.localizedDescription)
        }
        try addEntry(name: name, data: data, compress: compress)
    }

    public func finish() throws {
        guard !finished else { return }
        finished = true
        let cdStartOffset = currentOffset
        var cdData = Data()
        for entry in entries {
            let needsZip64Uncompressed = entry.uncompressedSize >= 0xFFFF_FFFF
            let needsZip64Compressed = entry.compressedSize >= 0xFFFF_FFFF
            let needsZip64Offset = entry.localHeaderOffset >= 0xFFFF_FFFF
            let needsZip64 = needsZip64Uncompressed || needsZip64Compressed || needsZip64Offset

            var extraPayload = Data()
            if needsZip64Uncompressed { extraPayload.appendLE(entry.uncompressedSize) }
            if needsZip64Compressed { extraPayload.appendLE(entry.compressedSize) }
            if needsZip64Offset { extraPayload.appendLE(entry.localHeaderOffset) }
            var cdExtra = Data()
            if !extraPayload.isEmpty {
                cdExtra.appendLE(UInt16(0x0001))
                cdExtra.appendLE(UInt16(extraPayload.count))
                cdExtra.append(extraPayload)
            }

            let versionNeeded: UInt16 = (entry.usesZip64 || needsZip64) ? 45 : 20
            let versionMadeBy: UInt16 = (3 << 8) | versionNeeded // Unix

            cdData.appendLE(UInt32(0x0201_4B50))
            cdData.appendLE(versionMadeBy)
            cdData.appendLE(versionNeeded)
            cdData.appendLE(UInt16(0x0800)) // UTF-8
            cdData.appendLE(entry.method)
            cdData.appendLE(dosTime)
            cdData.appendLE(dosDate)
            cdData.appendLE(entry.crc)
            cdData.appendLE(needsZip64Compressed ? UInt32.max : UInt32(entry.compressedSize))
            cdData.appendLE(needsZip64Uncompressed ? UInt32.max : UInt32(entry.uncompressedSize))
            cdData.appendLE(UInt16(entry.nameData.count))
            cdData.appendLE(UInt16(cdExtra.count))
            cdData.appendLE(UInt16(0)) // comment length
            cdData.appendLE(UInt16(0)) // disk number start
            cdData.appendLE(UInt16(0)) // internal file attributes
            cdData.appendLE(entry.externalAttributes)
            cdData.appendLE(needsZip64Offset ? UInt32.max : UInt32(entry.localHeaderOffset))
            cdData.append(entry.nameData)
            cdData.append(cdExtra)
        }
        try writeChunk(cdData)
        let cdSize = UInt64(cdData.count)
        let entryCount = UInt64(entries.count)

        let needsZip64EOCD = entryCount >= 0xFFFF || cdSize >= 0xFFFF_FFFF || cdStartOffset >= 0xFFFF_FFFF
        if needsZip64EOCD {
            let zip64EOCDOffset = currentOffset
            var zip64EOCD = Data()
            zip64EOCD.appendLE(UInt32(0x0606_4B50))
            zip64EOCD.appendLE(UInt64(44))
            zip64EOCD.appendLE(UInt16((3 << 8) | 45))
            zip64EOCD.appendLE(UInt16(45))
            zip64EOCD.appendLE(UInt32(0))
            zip64EOCD.appendLE(UInt32(0))
            zip64EOCD.appendLE(entryCount)
            zip64EOCD.appendLE(entryCount)
            zip64EOCD.appendLE(cdSize)
            zip64EOCD.appendLE(cdStartOffset)
            try writeChunk(zip64EOCD)

            var locator = Data()
            locator.appendLE(UInt32(0x0706_4B50))
            locator.appendLE(UInt32(0))
            locator.appendLE(zip64EOCDOffset)
            locator.appendLE(UInt32(1))
            try writeChunk(locator)
        }

        var eocd = Data()
        eocd.appendLE(UInt32(0x0605_4B50))
        eocd.appendLE(UInt16(0))
        eocd.appendLE(UInt16(0))
        eocd.appendLE(entryCount >= 0xFFFF ? UInt16.max : UInt16(entryCount))
        eocd.appendLE(entryCount >= 0xFFFF ? UInt16.max : UInt16(entryCount))
        eocd.appendLE(cdSize >= 0xFFFF_FFFF ? UInt32.max : UInt32(cdSize))
        eocd.appendLE(cdStartOffset >= 0xFFFF_FFFF ? UInt32.max : UInt32(cdStartOffset))
        eocd.appendLE(UInt16(0))
        try writeChunk(eocd)
        try handle.synchronize()
        try handle.close()
    }

    private func writeChunk(_ data: Data) throws {
        do {
            try handle.write(contentsOf: data)
            currentOffset += UInt64(data.count)
        } catch {
            throw ClipboardBackupError.ioFailed(error.localizedDescription)
        }
    }

    static func computeCRC32(_ data: Data) -> UInt32 {
        var crc = zlib.crc32(0, nil, 0)
        data.withUnsafeBytes { rawBuffer in
            guard let base = rawBuffer.bindMemory(to: Bytef.self).baseAddress else { return }
            var remaining = rawBuffer.count
            var offset = 0
            while remaining > 0 {
                let chunk = min(remaining, 1_048_576)
                crc = zlib.crc32(crc, base.advanced(by: offset), uInt(chunk))
                offset += chunk
                remaining -= chunk
            }
        }
        return UInt32(crc & 0xFFFF_FFFF)
    }

    static func deflateRaw(_ input: Data) throws -> Data {
        if input.isEmpty { return Data() }
        var stream = z_stream()
        let initResult = deflateInit2_(
            &stream,
            Z_DEFAULT_COMPRESSION,
            Z_DEFLATED,
            -MAX_WBITS,
            8,
            Z_DEFAULT_STRATEGY,
            ZLIB_VERSION,
            Int32(MemoryLayout<z_stream>.size)
        )
        guard initResult == Z_OK else {
            throw ClipboardBackupError.ioFailed("deflateInit2 failed (\(initResult))")
        }
        defer { deflateEnd(&stream) }

        var output = Data()
        let chunkSize = 65_536
        var outBuffer = [UInt8](repeating: 0, count: chunkSize)

        try input.withUnsafeBytes { rawBuffer in
            guard let base = rawBuffer.bindMemory(to: Bytef.self).baseAddress else { return }
            var inputOffset = 0
            let totalInput = rawBuffer.count

            while true {
                if stream.avail_in == 0 && inputOffset < totalInput {
                    let feed = min(totalInput - inputOffset, 1_048_576)
                    stream.next_in = UnsafeMutablePointer(mutating: base.advanced(by: inputOffset))
                    stream.avail_in = uInt(feed)
                    inputOffset += feed
                }
                let flush = (inputOffset >= totalInput) ? Z_FINISH : Z_NO_FLUSH
                let status: Int32 = outBuffer.withUnsafeMutableBufferPointer { outPtr in
                    stream.next_out = outPtr.baseAddress
                    stream.avail_out = uInt(chunkSize)
                    return deflate(&stream, flush)
                }
                let produced = chunkSize - Int(stream.avail_out)
                if produced > 0 {
                    output.append(outBuffer, count: produced)
                }
                if status == Z_STREAM_END {
                    break
                }
                if status != Z_OK && status != Z_BUF_ERROR {
                    throw ClipboardBackupError.ioFailed("deflate failed (\(status))")
                }
            }
        }
        return output
    }

    private static func dosTimestamp(for date: Date) -> (time: UInt16, date: UInt16) {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(secondsFromGMT: 0)!
        let comps = calendar.dateComponents([.year, .month, .day, .hour, .minute, .second], from: date)
        let year = min(max((comps.year ?? 1980), 1980), 2107)
        let month = min(max((comps.month ?? 1), 1), 12)
        let day = min(max((comps.day ?? 1), 1), 31)
        let hour = min(max((comps.hour ?? 0), 0), 23)
        let minute = min(max((comps.minute ?? 0), 0), 59)
        let second = min(max((comps.second ?? 0), 0), 59)
        let dosDate = UInt16(((year - 1980) << 9) | (month << 5) | day)
        let dosTime = UInt16((hour << 11) | (minute << 5) | (second / 2))
        return (dosTime, dosDate)
    }
}

public final class PKZipReader {
    public let entries: [PKZipEntry]
    private let handle: FileHandle
    private let fileSize: UInt64

    public init(url: URL, limits: ClipboardBackupArchiveLimits = .default) throws {
        let attrs: [FileAttributeKey: Any]
        do {
            attrs = try FileManager.default.attributesOfItem(atPath: url.path)
            handle = try FileHandle(forReadingFrom: url)
        } catch {
            throw ClipboardBackupError.ioFailed(error.localizedDescription)
        }
        let size = (attrs[.size] as? NSNumber)?.uint64Value ?? 0
        fileSize = size
        guard size >= 22 else {
            throw ClipboardBackupError.invalidArchive("file too small to be a ZIP archive")
        }
        entries = try Self.parseCentralDirectory(handle: handle, fileSize: size, maxEntries: limits.maxEntries)
    }

    deinit {
        try? handle.close()
    }

    public func extractEntryData(_ entry: PKZipEntry, maxBytes: Int64) throws -> Data {
        var result = Data()
        _ = try streamEntry(entry, maxBytes: maxBytes) { bytes in
            result.append(contentsOf: bytes)
        }
        return result
    }

    public func extractEntryToFile(
        _ entry: PKZipEntry,
        destinationURL: URL,
        maxEntryBytes: Int64,
        remainingTotalBytes: Int64
    ) throws -> Int64 {
        let limit = min(maxEntryBytes, remainingTotalBytes)
        guard limit >= 0 else {
            throw ClipboardBackupError.archiveLimitExceeded("archive total size limit exceeded")
        }
        FileManager.default.createFile(atPath: destinationURL.path, contents: nil, attributes: [.posixPermissions: 0o600])
        let outHandle: FileHandle
        do {
            outHandle = try FileHandle(forWritingTo: destinationURL)
        } catch {
            throw ClipboardBackupError.ioFailed(error.localizedDescription)
        }
        defer { try? outHandle.close() }
        let written = try streamEntry(entry, maxBytes: limit) { chunk in
            try outHandle.write(contentsOf: chunk)
        }
        return written
    }

    private func streamEntry(
        _ entry: PKZipEntry,
        maxBytes: Int64,
        sink: (UnsafeBufferPointer<UInt8>) throws -> Void
    ) throws -> Int64 {
        if (entry.generalPurposeBitFlag & 0x0001) != 0 {
            throw ClipboardBackupError.invalidArchive("encrypted ZIP entries are not supported")
        }
        guard entry.compressionMethod == 0 || entry.compressionMethod == 8 else {
            throw ClipboardBackupError.invalidArchive("unsupported compression method \(entry.compressionMethod)")
        }
        guard entry.uncompressedSize <= UInt64(max(0, maxBytes)) else {
            throw ClipboardBackupError.archiveLimitExceeded("\(entry.name) exceeds size limit")
        }

        let localHeader = try readBytes(at: entry.localHeaderOffset, count: 30)
        guard localHeader.readUInt32LE(at: 0) == 0x0403_4B50 else {
            throw ClipboardBackupError.invalidArchive("invalid local file header for \(entry.name)")
        }
        let localNameLen = UInt64(localHeader.readUInt16LE(at: 26))
        let localExtraLen = UInt64(localHeader.readUInt16LE(at: 28))
        let (dataOffset, offsetOverflow) = entry.localHeaderOffset
            .addingReportingOverflow(30)
            .partialValue
            .addingReportingOverflow(localNameLen)
        let (finalDataOffset, extraOverflow) = dataOffset.addingReportingOverflow(localExtraLen)
        let (dataEnd, endOverflow) = finalDataOffset.addingReportingOverflow(entry.compressedSize)
        guard !offsetOverflow && !extraOverflow && !endOverflow && dataEnd <= fileSize else {
            throw ClipboardBackupError.invalidArchive("entry payload out of bounds for \(entry.name)")
        }

        var crc = zlib.crc32(0, nil, 0)
        var totalProduced: Int64 = 0

        if entry.compressionMethod == 0 {
            guard entry.compressedSize == entry.uncompressedSize else {
                throw ClipboardBackupError.invalidArchive("stored entry size mismatch for \(entry.name)")
            }
            var remaining = entry.compressedSize
            var cursor = finalDataOffset
            while remaining > 0 {
                let step = Int(min(remaining, 65_536))
                let chunk = try readBytes(at: cursor, count: step)
                totalProduced += Int64(chunk.count)
                if totalProduced > maxBytes {
                    throw ClipboardBackupError.archiveLimitExceeded("\(entry.name) exceeded extraction limit")
                }
                try chunk.withUnsafeBytes { raw in
                    let typed = raw.bindMemory(to: UInt8.self)
                    if let base = typed.baseAddress, !typed.isEmpty {
                        crc = zlib.crc32(crc, base, uInt(typed.count))
                        try sink(typed)
                    }
                }
                cursor += UInt64(step)
                remaining -= UInt64(step)
            }
        } else {
            // Method 8: raw deflate
            if entry.uncompressedSize == 0 && entry.compressedSize == 0 {
                return 0
            }
            var stream = z_stream()
            let initStatus = inflateInit2_(&stream, -MAX_WBITS, ZLIB_VERSION, Int32(MemoryLayout<z_stream>.size))
            guard initStatus == Z_OK else {
                throw ClipboardBackupError.ioFailed("inflateInit2 failed (\(initStatus))")
            }
            defer { inflateEnd(&stream) }

            let outChunkSize = 65_536
            var outBuffer = [UInt8](repeating: 0, count: outChunkSize)
            var remainingCompressed = entry.compressedSize
            var cursor = finalDataOffset
            var streamEnded = false

            while !streamEnded {
                var inData = Data()
                if remainingCompressed > 0 {
                    let readLen = Int(min(remainingCompressed, 65_536))
                    inData = try readBytes(at: cursor, count: readLen)
                    cursor += UInt64(readLen)
                    remainingCompressed -= UInt64(readLen)
                }

                try inData.withUnsafeBytes { rawIn in
                    stream.next_in = rawIn.bindMemory(to: Bytef.self).baseAddress.map { UnsafeMutablePointer(mutating: $0) }
                    stream.avail_in = uInt(rawIn.count)

                    while true {
                        let status: Int32 = outBuffer.withUnsafeMutableBufferPointer { outPtr in
                            stream.next_out = outPtr.baseAddress
                            stream.avail_out = uInt(outChunkSize)
                            return inflate(&stream, Z_NO_FLUSH)
                        }
                        let produced = outChunkSize - Int(stream.avail_out)
                        if produced > 0 {
                            totalProduced += Int64(produced)
                            if totalProduced > maxBytes {
                                throw ClipboardBackupError.archiveLimitExceeded("\(entry.name) exceeded extraction limit")
                            }
                            try outBuffer.withUnsafeBufferPointer { buf in
                                let slice = UnsafeBufferPointer(start: buf.baseAddress, count: produced)
                                if let base = slice.baseAddress {
                                    crc = zlib.crc32(crc, base, uInt(produced))
                                    try sink(slice)
                                }
                            }
                        }
                        if status == Z_STREAM_END {
                            streamEnded = true
                            break
                        }
                        if status == Z_BUF_ERROR && stream.avail_in == 0 {
                            break
                        }
                        if status != Z_OK {
                            throw ClipboardBackupError.invalidArchive("deflate stream corrupted for \(entry.name) (\(status))")
                        }
                        if stream.avail_in == 0 && stream.avail_out > 0 {
                            break
                        }
                    }
                }

                if !streamEnded && remainingCompressed == 0 {
                    throw ClipboardBackupError.invalidArchive("truncated deflate stream for \(entry.name)")
                }
            }
        }

        guard UInt64(totalProduced) == entry.uncompressedSize else {
            throw ClipboardBackupError.invalidArchive("uncompressed size mismatch for \(entry.name)")
        }
        let actualCRC = UInt32(crc & 0xFFFF_FFFF)
        guard actualCRC == entry.crc32 else {
            throw ClipboardBackupError.invalidArchive("CRC32 mismatch for \(entry.name)")
        }
        return totalProduced
    }

    private func readBytes(at offset: UInt64, count: Int) throws -> Data {
        guard count >= 0, offset <= fileSize, UInt64(count) <= fileSize - offset else {
            throw ClipboardBackupError.invalidArchive("unexpected end of ZIP archive")
        }
        if count == 0 { return Data() }
        do {
            try handle.seek(toOffset: offset)
            guard let data = try handle.read(upToCount: count), data.count == count else {
                throw ClipboardBackupError.invalidArchive("unexpected end of ZIP archive")
            }
            return data
        } catch let err as ClipboardBackupError {
            throw err
        } catch {
            throw ClipboardBackupError.ioFailed(error.localizedDescription)
        }
    }

    private static func parseCentralDirectory(
        handle: FileHandle,
        fileSize: UInt64,
        maxEntries: Int
    ) throws -> [PKZipEntry] {
        let maxSearchLen = Int(min(fileSize, UInt64(65_535 + 22)))
        let searchStart = fileSize - UInt64(maxSearchLen)
        try handle.seek(toOffset: searchStart)
        guard let tail = try handle.read(upToCount: maxSearchLen), tail.count == maxSearchLen else {
            throw ClipboardBackupError.invalidArchive("unable to read ZIP trailer")
        }

        var foundEOCDRelative: Int?
        var idx = tail.count - 22
        while idx >= 0 {
            if tail.readUInt32LE(at: idx) == 0x0605_4B50 {
                let commentLen = Int(tail.readUInt16LE(at: idx + 20))
                if idx + 22 + commentLen == tail.count {
                    foundEOCDRelative = idx
                    break
                }
            }
            idx -= 1
        }
        guard let eocdRel = foundEOCDRelative else {
            throw ClipboardBackupError.invalidArchive("missing ZIP end of central directory")
        }

        let eocdAbsoluteOffset = searchStart + UInt64(eocdRel)
        var totalEntries = UInt64(tail.readUInt16LE(at: eocdRel + 10))
        var cdSize = UInt64(tail.readUInt32LE(at: eocdRel + 12))
        var cdOffset = UInt64(tail.readUInt32LE(at: eocdRel + 16))

        // ZIP64 EOCD Locator 检查
        if (totalEntries == 0xFFFF || cdSize == 0xFFFF_FFFF || cdOffset == 0xFFFF_FFFF),
           eocdAbsoluteOffset >= 20 {
            try handle.seek(toOffset: eocdAbsoluteOffset - 20)
            if let locator = try handle.read(upToCount: 20),
               locator.count == 20,
               locator.readUInt32LE(at: 0) == 0x0706_4B50 {
                let zip64EOCDOffset = locator.readUInt64LE(at: 8)
                guard zip64EOCDOffset + 56 <= fileSize else {
                    throw ClipboardBackupError.invalidArchive("invalid ZIP64 EOCD offset")
                }
                try handle.seek(toOffset: zip64EOCDOffset)
                guard let zip64 = try handle.read(upToCount: 56),
                      zip64.count == 56,
                      zip64.readUInt32LE(at: 0) == 0x0606_4B50 else {
                    throw ClipboardBackupError.invalidArchive("invalid ZIP64 EOCD record")
                }
                totalEntries = zip64.readUInt64LE(at: 32)
                cdSize = zip64.readUInt64LE(at: 40)
                cdOffset = zip64.readUInt64LE(at: 48)
            }
        }

        guard totalEntries <= UInt64(maxEntries) else {
            throw ClipboardBackupError.archiveLimitExceeded("entries \(totalEntries) > \(maxEntries)")
        }
        // 中央目录本身限制最多 128 MiB，防止畸形归档分配过大缓冲区
        guard cdSize <= 128 * 1024 * 1024,
              cdOffset <= fileSize,
              cdSize <= fileSize - cdOffset else {
            throw ClipboardBackupError.invalidArchive("central directory out of bounds")
        }

        try handle.seek(toOffset: cdOffset)
        guard let cdData = try handle.read(upToCount: Int(cdSize)), cdData.count == Int(cdSize) else {
            throw ClipboardBackupError.invalidArchive("truncated central directory")
        }

        var entries: [PKZipEntry] = []
        entries.reserveCapacity(Int(totalEntries))
        var cursor = 0
        while cursor < cdData.count {
            guard cursor + 46 <= cdData.count,
                  cdData.readUInt32LE(at: cursor) == 0x0201_4B50 else {
                throw ClipboardBackupError.invalidArchive("invalid central directory entry header")
            }
            let versionMadeBy = cdData.readUInt16LE(at: cursor + 4)
            let flags = cdData.readUInt16LE(at: cursor + 8)
            let method = cdData.readUInt16LE(at: cursor + 10)
            let crc = cdData.readUInt32LE(at: cursor + 16)
            var compressedSize = UInt64(cdData.readUInt32LE(at: cursor + 20))
            var uncompressedSize = UInt64(cdData.readUInt32LE(at: cursor + 24))
            let nameLen = Int(cdData.readUInt16LE(at: cursor + 28))
            let extraLen = Int(cdData.readUInt16LE(at: cursor + 30))
            let commentLen = Int(cdData.readUInt16LE(at: cursor + 32))
            let externalAttr = cdData.readUInt32LE(at: cursor + 38)
            var localOffset = UInt64(cdData.readUInt32LE(at: cursor + 42))

            let nameStart = cursor + 46
            let extraStart = nameStart + nameLen
            let nextCursor = extraStart + extraLen + commentLen
            guard nextCursor <= cdData.count else {
                throw ClipboardBackupError.invalidArchive("truncated central directory entry")
            }
            let nameSlice = cdData.subdata(in: nameStart..<extraStart)
            guard let name = String(data: nameSlice, encoding: .utf8) else {
                throw ClipboardBackupError.invalidArchive("non-UTF8 filename in ZIP")
            }

            if compressedSize == 0xFFFF_FFFF || uncompressedSize == 0xFFFF_FFFF || localOffset == 0xFFFF_FFFF {
                var extraCursor = extraStart
                let extraEnd = extraStart + extraLen
                while extraCursor + 4 <= extraEnd {
                    let headerID = cdData.readUInt16LE(at: extraCursor)
                    let fieldSize = Int(cdData.readUInt16LE(at: extraCursor + 2))
                    let fieldStart = extraCursor + 4
                    let fieldEnd = fieldStart + fieldSize
                    guard fieldEnd <= extraEnd else { break }
                    if headerID == 0x0001 {
                        var zCursor = fieldStart
                        if uncompressedSize == 0xFFFF_FFFF, zCursor + 8 <= fieldEnd {
                            uncompressedSize = cdData.readUInt64LE(at: zCursor)
                            zCursor += 8
                        }
                        if compressedSize == 0xFFFF_FFFF, zCursor + 8 <= fieldEnd {
                            compressedSize = cdData.readUInt64LE(at: zCursor)
                            zCursor += 8
                        }
                        if localOffset == 0xFFFF_FFFF, zCursor + 8 <= fieldEnd {
                            localOffset = cdData.readUInt64LE(at: zCursor)
                            zCursor += 8
                        }
                        break
                    }
                    extraCursor = fieldEnd
                }
            }

            entries.append(PKZipEntry(
                name: name,
                compressionMethod: method,
                generalPurposeBitFlag: flags,
                crc32: crc,
                compressedSize: compressedSize,
                uncompressedSize: uncompressedSize,
                localHeaderOffset: localOffset,
                versionMadeBy: versionMadeBy,
                externalAttributes: externalAttr
            ))
            cursor = nextCursor
            if entries.count > maxEntries {
                throw ClipboardBackupError.archiveLimitExceeded("entries exceeded \(maxEntries)")
            }
        }
        return entries
    }
}

private extension Data {
    mutating func appendLE(_ value: UInt16) {
        var le = value.littleEndian
        Swift.withUnsafeBytes(of: &le) { append(contentsOf: $0) }
    }

    mutating func appendLE(_ value: UInt32) {
        var le = value.littleEndian
        Swift.withUnsafeBytes(of: &le) { append(contentsOf: $0) }
    }

    mutating func appendLE(_ value: UInt64) {
        var le = value.littleEndian
        Swift.withUnsafeBytes(of: &le) { append(contentsOf: $0) }
    }

    func readUInt16LE(at offset: Int) -> UInt16 {
        UInt16(self[offset]) | (UInt16(self[offset + 1]) << 8)
    }

    func readUInt32LE(at offset: Int) -> UInt32 {
        UInt32(self[offset])
            | (UInt32(self[offset + 1]) << 8)
            | (UInt32(self[offset + 2]) << 16)
            | (UInt32(self[offset + 3]) << 24)
    }

    func readUInt64LE(at offset: Int) -> UInt64 {
        let low = UInt64(readUInt32LE(at: offset))
        let high = UInt64(readUInt32LE(at: offset + 4))
        return low | (high << 32)
    }
}
