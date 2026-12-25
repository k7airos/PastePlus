import Foundation
import PastePlusCore
import SQLite3

enum ClipboardBackupTests {
    static func runAll() throws {
        try exportCreatesValidZipArchiveAndStripsSettings()
        try mergeImportDeduplicatesPreservesFavoritesLaterLastUsedAndLocalSettings()
        try replaceImportCreatesSafetyBackupReplacesDataAndPreservesSettings()
        try legacyAbsolutePathsAreNormalizedCrossPlatform()
        try securityAndCorruptionGuardsRejectBadArchives()
        try crossPlatformWindowsStyleAndDataDescriptorZipInterop()
    }

    // MARK: - Helpers

    private static func makeTempDir(_ label: String) throws -> URL {
        let dir = FileManager.default.temporaryDirectory
            .appendingPathComponent("PastePlus-backup-test-\(label)-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }

    private static func makeStore(in root: URL) throws -> (store: SQLiteDatabaseStore, images: URL, qrs: URL) {
        let images = root.appendingPathComponent("Images", isDirectory: true)
        let qrs = root.appendingPathComponent("QRCodes", isDirectory: true)
        try FileManager.default.createDirectory(at: images, withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: qrs, withIntermediateDirectories: true)
        let store = SQLiteDatabaseStore(
            databaseURL: root.appendingPathComponent("database.sqlite3"),
            imageDirectory: images,
            qrCodeDirectory: qrs
        )
        try store.open()
        return (store, images, qrs)
    }

    private static func assertTrue(_ condition: Bool, _ message: String = "") {
        if !condition {
            fatalError("ClipboardBackupTests failed: \(message)")
        }
    }

    private static func assertEqual<T: Equatable>(_ lhs: T, _ rhs: T, _ message: String = "") {
        if lhs != rhs {
            fatalError("ClipboardBackupTests failed: \(lhs) != \(rhs) \(message)")
        }
    }

    private static func runUnzipTest(at archiveURL: URL) throws {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/unzip")
        process.arguments = ["-t", "-qq", archiveURL.path]
        try process.run()
        process.waitUntilExit()
        assertEqual(process.terminationStatus, 0, "system unzip -t must pass on macOS-generated .ppbackup")
    }

    private static func countSettingsRows(in sqliteURL: URL) throws -> Int {
        var db: OpaquePointer?
        assertEqual(sqlite3_open_v2(sqliteURL.path, &db, SQLITE_OPEN_READONLY, nil), SQLITE_OK)
        defer { if let db { sqlite3_close(db) } }
        var stmt: OpaquePointer?
        assertEqual(sqlite3_prepare_v2(db, "SELECT COUNT(*) FROM settings", -1, &stmt, nil), SQLITE_OK)
        defer { sqlite3_finalize(stmt) }
        assertEqual(sqlite3_step(stmt), SQLITE_ROW)
        return Int(sqlite3_column_int64(stmt, 0))
    }

    // MARK: - Tests

    private static func exportCreatesValidZipArchiveAndStripsSettings() throws {
        let root = try makeTempDir("export")
        defer { try? FileManager.default.removeItem(at: root) }
        let (store, images, qrs) = try makeStore(in: root)
        defer { store.close() }

        var settings = AppSettings()
        settings.isMonitoringPaused = true
        settings.keepHistoryOrderAfterPaste = true
        try store.saveSettings(settings)

        let t0 = Date(timeIntervalSince1970: floor(Date().timeIntervalSince1970) - 600)
        let unlimited = ClipboardHistoryLimits(retentionDays: 0)
        let textRec = try ClipboardRecordFactory.record(from: .text("hello backup world"), now: t0)
        _ = try store.upsertRecord(textRec, limits: unlimited)
        try store.setFavorite(id: textRec.id, date: t0.addingTimeInterval(5))

        let png = try QRCodeImageGenerator.pngData(for: "image-payload")
        let sidecar = Data("native-pasteboard-bytes".utf8)
        var imgRec = try ClipboardRecordFactory.record(
            from: .image(data: png, fileExtension: "png", pasteboardData: sidecar),
            now: t0.addingTimeInterval(10)
        )
        let imgURL = images.appendingPathComponent(imgRec.contentHash)
        try png.write(to: imgURL)
        try sidecar.write(to: ClipboardImageStorage.pasteboardURL(for: imgURL))
        imgRec.imagePath = imgURL.lastPathComponent
        _ = try store.upsertRecord(imgRec, limits: unlimited)

        let group = ClipboardGroup(name: "Pinned Docs", colorIndex: 2, createdAt: t0, updatedAt: t0.addingTimeInterval(20))
        try store.createGroup(group, recordIDs: [textRec.id])

        let todo = TodoItem(
            title: "Verify backup",
            detail: "Check cross-platform restore",
            categoryPath: "Work",
            sourceRecordID: textRec.id,
            createdAt: t0.addingTimeInterval(30)
        )
        try store.saveTodo(todo)

        let qrFileName = "qr-sample.png"
        try png.write(to: qrs.appendingPathComponent(qrFileName))
        let qr = QRCodeRecord(content: "https://akang.store", imagePath: qrFileName, sourceRecordID: textRec.id, createdAt: t0.addingTimeInterval(40))
        try store.saveQRCode(qr)

        let archiveURL = root.appendingPathComponent("export.ppbackup")
        let exported = try ClipboardBackupArchive.exportBackup(
            from: store,
            imagesDirectory: images,
            qrCodesDirectory: qrs,
            to: archiveURL,
            appVersion: "0.28.0",
            now: t0.addingTimeInterval(100)
        )

        assertEqual(exported.manifest.formatVersion, 1)
        assertEqual(exported.manifest.schemaVersion, SQLiteDatabaseStore.schemaVersion)
        assertEqual(exported.manifest.platform, .macos)
        assertEqual(exported.manifest.appVersion, "0.28.0")
        assertEqual(exported.manifest.recordCount, 2)
        assertEqual(exported.manifest.favoriteCount, 1)
        assertEqual(exported.manifest.groupCount, 1)
        assertEqual(exported.manifest.todoCount, 1)
        assertEqual(exported.manifest.qrCodeCount, 1)
        assertEqual(exported.manifest.imageFileCount, 2, "image + .pasteboard sidecar")
        assertEqual(exported.manifest.qrCodeFileCount, 1)

        // 系统 unzip -t 必须 100% 校验通过
        try runUnzipTest(at: archiveURL)

        let inspected = try ClipboardBackupArchive.inspect(archiveURL: archiveURL)
        assertEqual(inspected.manifest, exported.manifest)

        // 确认导出的 database.sqlite3 中 settings 表已清空，且归档包含所有预期条目
        let reader = try PKZipReader(url: archiveURL)
        let names = Set(reader.entries.map(\.name))
        assertTrue(names.contains("manifest.json"))
        assertTrue(names.contains("database.sqlite3"))
        assertTrue(names.contains("images/\(imgURL.lastPathComponent)"))
        assertTrue(names.contains("images/\(imgURL.lastPathComponent).pasteboard"))
        assertTrue(names.contains("qrcodes/\(qrFileName)"))

        let dbEntry = reader.entries.first { $0.name == "database.sqlite3" }!
        let extractedDB = root.appendingPathComponent("extracted.sqlite3")
        _ = try reader.extractEntryToFile(dbEntry, destinationURL: extractedDB, maxEntryBytes: 64 * 1024 * 1024, remainingTotalBytes: 64 * 1024 * 1024)
        assertEqual(try countSettingsRows(in: extractedDB), 0, "exported backup DB must not contain local settings")
    }

    private static func mergeImportDeduplicatesPreservesFavoritesLaterLastUsedAndLocalSettings() throws {
        let srcRoot = try makeTempDir("merge-src")
        let dstRoot = try makeTempDir("merge-dst")
        defer {
            try? FileManager.default.removeItem(at: srcRoot)
            try? FileManager.default.removeItem(at: dstRoot)
        }
        let (srcStore, srcImages, srcQRs) = try makeStore(in: srcRoot)
        let (dstStore, dstImages, dstQRs) = try makeStore(in: dstRoot)
        defer {
            srcStore.close()
            dstStore.close()
        }

        let base = Date(timeIntervalSince1970: floor(Date().timeIntervalSince1970) - 600)
        let unlimited = ClipboardHistoryLimits(retentionDays: 0)

        // 源库（备份）：含共享记录（较晚 lastUsedAt，未收藏）、独有文本、图片+附件、分组、待办、二维码
        var sharedInSrc = try ClipboardRecordFactory.record(from: .text("shared content"), now: base)
        sharedInSrc.lastUsedAt = base.addingTimeInterval(500)
        _ = try srcStore.upsertRecord(sharedInSrc, limits: unlimited)

        let onlyInSrc = try ClipboardRecordFactory.record(from: .text("from backup only"), now: base.addingTimeInterval(10))
        _ = try srcStore.upsertRecord(onlyInSrc, limits: unlimited)
        try srcStore.setFavorite(id: onlyInSrc.id, date: base.addingTimeInterval(15))

        let png = try QRCodeImageGenerator.pngData(for: "merge-image")
        let sidecar = Data("merge-pasteboard".utf8)
        var imgInSrc = try ClipboardRecordFactory.record(
            from: .image(data: png, fileExtension: "png", pasteboardData: sidecar),
            now: base.addingTimeInterval(20)
        )
        let imgFileName = imgInSrc.contentHash
        try png.write(to: srcImages.appendingPathComponent(imgFileName))
        try sidecar.write(to: srcImages.appendingPathComponent(imgFileName + ".pasteboard"))
        imgInSrc.imagePath = imgFileName
        _ = try srcStore.upsertRecord(imgInSrc, limits: unlimited)

        let backupGroup = ClipboardGroup(name: "Backup Group", colorIndex: 1, createdAt: base, updatedAt: base.addingTimeInterval(30))
        try srcStore.createGroup(backupGroup, recordIDs: [sharedInSrc.id])

        let backupTodo = TodoItem(title: "Backup Todo", detail: "detail", categoryPath: "Work", sourceRecordID: sharedInSrc.id, createdAt: base.addingTimeInterval(40))
        try srcStore.saveTodo(backupTodo)

        let qrFileName = "backup-qr.png"
        try png.write(to: srcQRs.appendingPathComponent(qrFileName))
        let backupQR = QRCodeRecord(content: "https://example.com/backup", imagePath: qrFileName, sourceRecordID: sharedInSrc.id, createdAt: base.addingTimeInterval(50))
        try srcStore.saveQRCode(backupQR)

        let archiveURL = srcRoot.appendingPathComponent("src.ppbackup")
        _ = try ClipboardBackupArchive.exportBackup(
            from: srcStore,
            imagesDirectory: srcImages,
            qrCodesDirectory: srcQRs,
            to: archiveURL,
            appVersion: "0.28.0",
            now: base.addingTimeInterval(60)
        )

        // 目标库（本机）：含自定义设置、同内容哈希但不同 UUID 的本地记录（已收藏、较早 lastUsedAt）、本地独有记录
        var localSettings = AppSettings()
        localSettings.isMonitoringPaused = true
        localSettings.historyLimits.maximumRecordCount = 777
        try dstStore.saveSettings(localSettings)

        var sharedInDst = try ClipboardRecordFactory.record(from: .text("shared content"), now: base.addingTimeInterval(-100))
        sharedInDst.lastUsedAt = base.addingTimeInterval(100)
        sharedInDst.favoritedAt = base.addingTimeInterval(12)
        _ = try dstStore.upsertRecord(sharedInDst, limits: unlimited)

        let localOnly = try ClipboardRecordFactory.record(from: .text("local only record"), now: base.addingTimeInterval(5))
        _ = try dstStore.upsertRecord(localOnly, limits: unlimited)

        let firstMerge = try ClipboardBackupArchive.importBackup(
            from: archiveURL,
            into: dstStore,
            imagesDirectory: dstImages,
            qrCodesDirectory: dstQRs,
            mode: .merge,
            now: base.addingTimeInterval(600)
        )

        assertEqual(firstMerge.importedRecordCount, 2)
        assertEqual(firstMerge.mergedDuplicateRecordCount, 1)
        assertEqual(firstMerge.importedGroupCount, 1)
        assertEqual(firstMerge.importedTodoCount, 1)
        assertEqual(firstMerge.importedQRCodeCount, 1)
        assertEqual(firstMerge.copiedImageFileCount, 2)
        assertEqual(firstMerge.copiedQRCodeFileCount, 1)
        assertTrue(firstMerge.safetyBackupPath == nil)

        // 校验本机设置未被覆盖
        let loadedSettings = try dstStore.loadSettings()
        assertEqual(loadedSettings.isMonitoringPaused, true)
        assertEqual(loadedSettings.historyLimits.maximumRecordCount, 777)

        // 校验合并后的记录与去重逻辑
        let usage = try dstStore.fetchUsage()
        assertEqual(usage.recordCount, 4) // sharedInDst + localOnly + onlyInSrc + imgInSrc
        let mergedShared = try dstStore.fetchRecord(id: sharedInDst.id)!
        assertEqual(mergedShared.favoritedAt, base.addingTimeInterval(12), "existing favorite timestamp preserved")
        assertEqual(mergedShared.lastUsedAt, base.addingTimeInterval(500), "later lastUsedAt preserved")

        // 校验收藏夹成员已通过 recordIDMap 重映射到本机 UUID
        let members = try dstStore.fetchAllGroupMembers(groupID: backupGroup.id)
        assertEqual(members.map(\.id), [sharedInDst.id])

        // 校验待办与二维码的 sourceRecordID 已重映射到本机 UUID
        let todos = try dstStore.fetchTodos()
        assertEqual(todos.count, 1)
        assertEqual(todos[0].sourceRecordID, sharedInDst.id)

        let qrs = try dstStore.fetchQRCodes()
        assertEqual(qrs.count, 1)
        assertEqual(qrs[0].sourceRecordID, sharedInDst.id)

        // 校验图片、附件与二维码文件已补齐
        assertTrue(FileManager.default.fileExists(atPath: dstImages.appendingPathComponent(imgFileName).path))
        assertTrue(FileManager.default.fileExists(atPath: dstImages.appendingPathComponent(imgFileName + ".pasteboard").path))
        assertTrue(FileManager.default.fileExists(atPath: dstQRs.appendingPathComponent(qrFileName).path))

        // 再次合并导入：完全幂等
        let secondMerge = try ClipboardBackupArchive.importBackup(
            from: archiveURL,
            into: dstStore,
            imagesDirectory: dstImages,
            qrCodesDirectory: dstQRs,
            mode: .merge,
            now: base.addingTimeInterval(700)
        )
        assertEqual(secondMerge.importedRecordCount, 0)
        assertEqual(secondMerge.mergedDuplicateRecordCount, 3)
        assertEqual(secondMerge.importedGroupCount, 0)
        assertEqual(secondMerge.importedTodoCount, 0)
        assertEqual(secondMerge.importedQRCodeCount, 0)
        assertEqual(secondMerge.copiedImageFileCount, 0)
        assertEqual(secondMerge.copiedQRCodeFileCount, 0)
        assertEqual(try dstStore.fetchUsage().recordCount, 4)
    }

    private static func replaceImportCreatesSafetyBackupReplacesDataAndPreservesSettings() throws {
        let srcRoot = try makeTempDir("replace-src")
        let dstRoot = try makeTempDir("replace-dst")
        defer {
            try? FileManager.default.removeItem(at: srcRoot)
            try? FileManager.default.removeItem(at: dstRoot)
        }
        let (srcStore, srcImages, srcQRs) = try makeStore(in: srcRoot)
        let (dstStore, dstImages, dstQRs) = try makeStore(in: dstRoot)
        defer {
            srcStore.close()
            dstStore.close()
        }

        let base = Date(timeIntervalSince1970: floor(Date().timeIntervalSince1970) - 600)
        let unlimited = ClipboardHistoryLimits(retentionDays: 0)
        let backupRec = try ClipboardRecordFactory.record(from: .text("replacement record"), now: base)
        _ = try srcStore.upsertRecord(backupRec, limits: unlimited)
        let archiveURL = srcRoot.appendingPathComponent("replace.ppbackup")
        _ = try ClipboardBackupArchive.exportBackup(
            from: srcStore,
            imagesDirectory: srcImages,
            qrCodesDirectory: srcQRs,
            to: archiveURL,
            appVersion: "0.28.0",
            now: base
        )

        var localSettings = AppSettings()
        localSettings.keepHistoryOrderAfterPaste = true
        try dstStore.saveSettings(localSettings)
        let oldRec = try ClipboardRecordFactory.record(from: .text("old local record"), now: base)
        _ = try dstStore.upsertRecord(oldRec, limits: unlimited)

        let replaceResult = try ClipboardBackupArchive.importBackup(
            from: archiveURL,
            into: dstStore,
            imagesDirectory: dstImages,
            qrCodesDirectory: dstQRs,
            mode: .replace,
            now: base.addingTimeInterval(120)
        )

        assertEqual(replaceResult.importedRecordCount, 1)
        guard let safetyPath = replaceResult.safetyBackupPath else {
            fatalError("replace mode must create a pre-restore safety backup")
        }
        assertTrue(safetyPath.contains(".pre-restore-"))
        assertTrue(FileManager.default.fileExists(atPath: safetyPath))

        // 验证安全备份文件是可读且包含旧数据的有效 SQLite
        let safetyStore = SQLiteDatabaseStore(databaseURL: URL(fileURLWithPath: safetyPath))
        try safetyStore.open()
        defer { safetyStore.close() }
        try safetyStore.integrityCheck()
        assertEqual(try safetyStore.fetchRecord(id: oldRec.id)?.text, "old local record")

        // 验证当前主库已被替换，且本机设置完整保留
        assertTrue(try dstStore.fetchRecord(id: oldRec.id) == nil)
        assertEqual(try dstStore.fetchRecord(id: backupRec.id)?.text, "replacement record")
        assertEqual(try dstStore.loadSettings().keepHistoryOrderAfterPaste, true)
    }

    private static func legacyAbsolutePathsAreNormalizedCrossPlatform() throws {
        assertEqual(ClipboardBackupArchive.normalizeAssetFileName("/Users/alice/Images/foo.png"), "foo.png")
        assertEqual(ClipboardBackupArchive.normalizeAssetFileName("C:\\Users\\bob\\Images\\bar.png"), "bar.png")
        assertEqual(ClipboardBackupArchive.normalizeAssetFileName("plain.png"), "plain.png")
        assertTrue(ClipboardBackupArchive.normalizeAssetFileName("..") == nil)
        assertTrue(ClipboardBackupArchive.normalizeAssetFileName("C:") == nil)

        let root = try makeTempDir("legacy-paths")
        defer { try? FileManager.default.removeItem(at: root) }
        let (srcStore, srcImages, srcQRs) = try makeStore(in: root.appendingPathComponent("src"))
        let (dstStore, dstImages, dstQRs) = try makeStore(in: root.appendingPathComponent("dst"))
        defer {
            srcStore.close()
            dstStore.close()
        }

        // 手工写入带历史绝对路径（含 Windows 风格路径）的记录到备份快照
        let png = try QRCodeImageGenerator.pngData(for: "legacy-img")
        let imgName = "legacy-win.png"
        let qrName = "legacy-qr.png"
        try png.write(to: srcImages.appendingPathComponent(imgName))
        try png.write(to: srcQRs.appendingPathComponent(qrName))

        let t0 = Date(timeIntervalSince1970: floor(Date().timeIntervalSince1970) - 600)
        let unlimited = ClipboardHistoryLimits(retentionDays: 0)
        var rec = try ClipboardRecordFactory.record(from: .image(data: png, fileExtension: "png"), now: t0)
        rec.imagePath = "C:\\Users\\bob\\AppData\\Local\\PastePlusData\\Images\\\(imgName)"
        _ = try srcStore.upsertRecord(rec, limits: unlimited)
        try srcStore.saveQRCode(QRCodeRecord(content: "legacy", imagePath: "/Users/alice/QRCodes/\(qrName)", createdAt: t0))

        let archiveURL = root.appendingPathComponent("legacy.ppbackup")
        _ = try ClipboardBackupArchive.exportBackup(
            from: srcStore,
            imagesDirectory: srcImages,
            qrCodesDirectory: srcQRs,
            to: archiveURL,
            appVersion: "0.28.0",
            now: t0
        )

        _ = try ClipboardBackupArchive.importBackup(
            from: archiveURL,
            into: dstStore,
            imagesDirectory: dstImages,
            qrCodesDirectory: dstQRs,
            mode: .merge,
            now: t0
        )

        let restoredRec = try dstStore.fetchRecord(id: rec.id)!
        assertEqual(restoredRec.imagePath, imgName)
        let restoredQRs = try dstStore.fetchQRCodes()
        assertEqual(restoredQRs.first?.imagePath, qrName)
    }

    private static func securityAndCorruptionGuardsRejectBadArchives() throws {
        let root = try makeTempDir("security")
        defer { try? FileManager.default.removeItem(at: root) }
        let (store, images, qrs) = try makeStore(in: root)
        defer { store.close() }

        let validManifest = Data("""
        {"formatVersion":1,"schemaVersion":2,"platform":"macos","appVersion":"0.28.0","createdAt":"2026-12-25T12:00:00Z","recordCount":0,"favoriteCount":0,"groupCount":0,"todoCount":0,"qrCodeCount":0,"imageFileCount":0,"qrCodeFileCount":0}
        """.utf8)

        // 1. 路径穿越拒绝
        for badPath in ["../evil.txt", "images/../../evil.png", "images/a\\b.png", "/abs/file.png", "unexpected/file.txt"] {
            let zipURL = root.appendingPathComponent("traversal-\(UUID().uuidString).ppbackup")
            let writer = try PKZipWriter(url: zipURL)
            try writer.addEntry(name: "manifest.json", data: validManifest)
            try writer.addEntry(name: "database.sqlite3", data: Data("SQLite format 3\0".utf8))
            try writer.addEntry(name: badPath, data: Data("x".utf8))
            try writer.finish()

            var rejected = false
            do {
                _ = try ClipboardBackupArchive.inspect(archiveURL: zipURL)
            } catch ClipboardBackupError.unsafeEntryPath {
                rejected = true
            }
            assertTrue(rejected, "must reject unsafe path \(badPath)")
        }

        // 2. 符号链接条目拒绝
        do {
            let symlinkZip = root.appendingPathComponent("symlink.ppbackup")
            let writer = try PKZipWriter(url: symlinkZip)
            try writer.addEntry(name: "manifest.json", data: validManifest)
            try writer.addEntry(name: "database.sqlite3", data: Data("SQLite format 3\0".utf8))
            try writer.addEntry(name: "images/link.png", data: Data("/etc/passwd".utf8), compress: false, externalAttributes: (0o120777 << 16))
            try writer.finish()

            var rejected = false
            do {
                _ = try ClipboardBackupArchive.inspect(archiveURL: symlinkZip)
            } catch ClipboardBackupError.unsafeEntryPath {
                rejected = true
            }
            assertTrue(rejected, "must reject symlink entry")
        }

        // 3. ZIP 炸弹 / 大小和条目数超限拒绝
        do {
            let bombZip = root.appendingPathComponent("bomb.ppbackup")
            let writer = try PKZipWriter(url: bombZip)
            try writer.addEntry(name: "manifest.json", data: validManifest)
            try writer.addEntry(name: "database.sqlite3", data: Data(repeating: 0x41, count: 16_384), compress: true)
            try writer.finish()

            var rejectedSize = false
            do {
                _ = try ClipboardBackupArchive.inspect(
                    archiveURL: bombZip,
                    limits: ClipboardBackupArchiveLimits(maxEntries: 10, maxEntryBytes: 1024, maxTotalBytes: 2048)
                )
            } catch ClipboardBackupError.archiveLimitExceeded {
                rejectedSize = true
            }
            assertTrue(rejectedSize, "must reject archive exceeding byte limit")

            var rejectedCount = false
            do {
                _ = try ClipboardBackupArchive.inspect(
                    archiveURL: bombZip,
                    limits: ClipboardBackupArchiveLimits(maxEntries: 1, maxEntryBytes: 1_000_000, maxTotalBytes: 2_000_000)
                )
            } catch ClipboardBackupError.archiveLimitExceeded {
                rejectedCount = true
            }
            assertTrue(rejectedCount, "must reject archive exceeding entry count limit")
        }

        // 4. 不支持的 formatVersion / schemaVersion
        do {
            let badFormatZip = root.appendingPathComponent("bad-format.ppbackup")
            let writer = try PKZipWriter(url: badFormatZip)
            try writer.addEntry(name: "manifest.json", data: Data("""
            {"formatVersion":99,"schemaVersion":2,"platform":"macos","appVersion":"9.0.0","createdAt":"2026-12-25T12:00:00Z","recordCount":0,"favoriteCount":0,"groupCount":0,"todoCount":0,"qrCodeCount":0,"imageFileCount":0,"qrCodeFileCount":0}
            """.utf8))
            try writer.addEntry(name: "database.sqlite3", data: Data("SQLite format 3\0".utf8))
            try writer.finish()

            var rejected = false
            do {
                _ = try ClipboardBackupArchive.inspect(archiveURL: badFormatZip)
            } catch ClipboardBackupError.unsupportedFormatVersion(99) {
                rejected = true
            }
            assertTrue(rejected, "must reject unsupported formatVersion")
        }

        // 5. 损坏的 SQLite 数据库拒绝
        do {
            let corruptDBZip = root.appendingPathComponent("corrupt-db.ppbackup")
            let writer = try PKZipWriter(url: corruptDBZip)
            try writer.addEntry(name: "manifest.json", data: validManifest)
            try writer.addEntry(name: "database.sqlite3", data: Data("not-a-sqlite-database".utf8))
            try writer.finish()

            var rejected = false
            do {
                _ = try ClipboardBackupArchive.importBackup(
                    from: corruptDBZip,
                    into: store,
                    imagesDirectory: images,
                    qrCodesDirectory: qrs,
                    mode: .merge
                )
            } catch ClipboardBackupError.corruptDatabase {
                rejected = true
            }
            assertTrue(rejected, "must reject corrupt database.sqlite3")
        }

        // 6. 非 ZIP 损坏文件拒绝
        do {
            let garbage = root.appendingPathComponent("garbage.ppbackup")
            try Data("totally-broken-archive-data-0123456789".utf8).write(to: garbage)
            var rejected = false
            do {
                _ = try ClipboardBackupArchive.inspect(archiveURL: garbage)
            } catch ClipboardBackupError.invalidArchive {
                rejected = true
            }
            assertTrue(rejected, "must reject non-ZIP file")
        }
    }

    private static func crossPlatformWindowsStyleAndDataDescriptorZipInterop() throws {
        let root = try makeTempDir("interop")
        defer { try? FileManager.default.removeItem(at: root) }

        // 使用标准外部 /usr/bin/zip 构造一个模拟 Windows 端导出的 .ppbackup（含小数秒 ISO-8601 与 Windows 命名附件）
        let stage = root.appendingPathComponent("win-stage", isDirectory: true)
        let stageImages = stage.appendingPathComponent("images", isDirectory: true)
        let stageQRs = stage.appendingPathComponent("qrcodes", isDirectory: true)
        try FileManager.default.createDirectory(at: stageImages, withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: stageQRs, withIntermediateDirectories: true)

        let srcStoreDir = root.appendingPathComponent("win-db-src", isDirectory: true)
        let (srcStore, srcImages, _) = try makeStore(in: srcStoreDir)
        defer { srcStore.close() }
        let t0 = Date(timeIntervalSince1970: floor(Date().timeIntervalSince1970) - 600)
        let unlimited = ClipboardHistoryLimits(retentionDays: 0)
        let png = try QRCodeImageGenerator.pngData(for: "from-windows")
        let winImgName = "win-photo.source.png"
        let winSidecarName = "win-photo.source.pasteboard"
        try png.write(to: srcImages.appendingPathComponent(winImgName))
        try png.write(to: stageImages.appendingPathComponent(winImgName))
        try Data("win-raw-snapshot".utf8).write(to: stageImages.appendingPathComponent(winSidecarName))

        var rec = try ClipboardRecordFactory.record(from: .image(data: png, fileExtension: "png"), now: t0)
        rec.imagePath = winImgName
        _ = try srcStore.upsertRecord(rec, limits: unlimited)
        _ = try srcStore.exportBackupSnapshot(to: stage.appendingPathComponent("database.sqlite3"))

        let manifestJSON = """
        {
          "formatVersion": 1,
          "schemaVersion": 2,
          "platform": "windows",
          "appVersion": "0.28.0",
          "createdAt": "2026-12-25T12:00:00.1234567Z",
          "recordCount": 1,
          "favoriteCount": 0,
          "groupCount": 0,
          "todoCount": 0,
          "qrCodeCount": 0,
          "imageFileCount": 2,
          "qrCodeFileCount": 0
        }
        """
        try Data(manifestJSON.utf8).write(to: stage.appendingPathComponent("manifest.json"))

        let zipURL = root.appendingPathComponent("from-windows.ppbackup")
        let zipProc = Process()
        zipProc.executableURL = URL(fileURLWithPath: "/usr/bin/zip")
        zipProc.currentDirectoryURL = stage
        zipProc.arguments = ["-q", "-r", zipURL.path, "manifest.json", "database.sqlite3", "images"]
        try zipProc.run()
        zipProc.waitUntilExit()
        assertEqual(zipProc.terminationStatus, 0)

        // 导入到 macOS 目标库
        let dstDir = root.appendingPathComponent("mac-dst", isDirectory: true)
        let (dstStore, dstImages, dstQRs) = try makeStore(in: dstDir)
        defer { dstStore.close() }

        let inspected = try ClipboardBackupArchive.inspect(archiveURL: zipURL)
        assertEqual(inspected.manifest.platform, .windows)
        assertEqual(inspected.manifest.recordCount, 1)

        let imported = try ClipboardBackupArchive.importBackup(
            from: zipURL,
            into: dstStore,
            imagesDirectory: dstImages,
            qrCodesDirectory: dstQRs,
            mode: .merge,
            now: t0
        )
        assertEqual(imported.importedRecordCount, 1)
        assertEqual(imported.copiedImageFileCount, 2)
        assertTrue(FileManager.default.fileExists(atPath: dstImages.appendingPathComponent(winImgName).path))
        assertTrue(FileManager.default.fileExists(atPath: dstImages.appendingPathComponent(winSidecarName).path))
    }
}
