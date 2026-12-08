import CoreGraphics
import Foundation
import ImageIO
import PastePlusCore
import UniformTypeIdentifiers

/// Persists open & up to 5 recently closed pins in `<AppSupport>/PastePlus/Pins/manifest.json` + `<pinId>.png`.
/// All file I/O runs off `MainActor` on a dedicated serial queue with ~300ms debounced atomic writes.
final class PinPersistenceStore: @unchecked Sendable {
    static let shared = PinPersistenceStore()

    struct LoadedPin: @unchecked Sendable {
        let record: PersistedPinRecord
        let baseImage: CGImage
    }

    private let ioQueue = DispatchQueue(label: "local.pasteplus.pin-persistence", qos: .utility)
    private let baseDirectoryProvider: @Sendable () -> URL
    private let debounceNanoseconds: UInt64 = 300_000_000

    private let lock = NSLock()
    private var manifest = PinManifest()
    private var isManifestLoaded = false
    private var pendingDebounceWork: DispatchWorkItem?
    private var pendingCleanupOrphans = false
    private var ensuredDirectoryPath: String?

    init(directoryProvider: @escaping @Sendable () -> URL = { AppPaths.pinsDirectory }) {
        self.baseDirectoryProvider = directoryProvider
    }

    // MARK: - Startup Load (Off MainActor)

    func loadOpenPinsForRestore() async -> (openPins: [LoadedPin], hasRecentlyClosed: Bool) {
        let dir = baseDirectoryProvider()
        return await withCheckedContinuation { continuation in
            ioQueue.async {
                let loadedManifest = self.loadManifestUnlocked(in: dir)
                self.lock.lock()
                self.manifest = loadedManifest
                self.isManifestLoaded = true
                self.lock.unlock()

                var restored: [LoadedPin] = []
                restored.reserveCapacity(loadedManifest.openPins.count)
                for record in loadedManifest.openPins {
                    let url = dir.appendingPathComponent(record.imageFileName)
                    if let cgImage = Self.loadCGImage(from: url) {
                        restored.append(LoadedPin(record: record, baseImage: cgImage))
                    }
                }
                self.cleanupOrphanedFiles(in: dir, manifest: loadedManifest)
                continuation.resume(returning: (restored, !loadedManifest.recentlyClosedPins.isEmpty))
            }
        }
    }

    func peekHasRecentlyClosed() async -> Bool {
        let dir = baseDirectoryProvider()
        return await withCheckedContinuation { continuation in
            ioQueue.async {
                let loaded = self.ensureManifestLoaded(in: dir)
                continuation.resume(returning: !loaded.recentlyClosedPins.isEmpty)
            }
        }
    }

    // MARK: - Mutations

    func upsertOpenPin(record: PersistedPinRecord, baseImage: CGImage?) {
        let dir = baseDirectoryProvider()
        ioQueue.async {
            var current = self.ensureManifestLoaded(in: dir)
            current.upsertOpen(record)
            self.setManifest(current)
            if let baseImage {
                let url = dir.appendingPathComponent(record.imageFileName)
                self.ensureDirectoryExists(dir)
                Self.writePNGAtomically(baseImage, to: url)
            }
            self.scheduleDebouncedManifestWrite(in: dir, cleanupOrphans: false)
        }
    }

    func updateOpenPinGeometryOrState(_ record: PersistedPinRecord) {
        let dir = baseDirectoryProvider()
        ioQueue.async {
            var current = self.ensureManifestLoaded(in: dir)
            guard current.openPins.contains(where: { $0.id == record.id }) else { return }
            current.upsertOpen(record)
            self.setManifest(current)
            self.scheduleDebouncedManifestWrite(in: dir, cleanupOrphans: false)
        }
    }

    func closePin(id: UUID) {
        let dir = baseDirectoryProvider()
        ioQueue.async {
            var current = self.ensureManifestLoaded(in: dir)
            current.closePin(id: id)
            self.setManifest(current)
            self.scheduleDebouncedManifestWrite(in: dir, cleanupOrphans: true)
        }
    }

    func removePinCompletely(id: UUID) {
        let dir = baseDirectoryProvider()
        ioQueue.async {
            var current = self.ensureManifestLoaded(in: dir)
            current.removeCompletely(id: id)
            self.setManifest(current)
            self.scheduleDebouncedManifestWrite(in: dir, cleanupOrphans: true)
        }
    }

    func popMostRecentClosed() async -> (loaded: LoadedPin?, hasMoreClosed: Bool) {
        let dir = baseDirectoryProvider()
        return await withCheckedContinuation { continuation in
            ioQueue.async {
                var current = self.ensureManifestLoaded(in: dir)
                while let popped = current.popMostRecentClosed() {
                    let url = dir.appendingPathComponent(popped.imageFileName)
                    if let cgImage = Self.loadCGImage(from: url) {
                        self.setManifest(current)
                        self.writeManifestAtomically(current, in: dir)
                        continuation.resume(returning: (
                            LoadedPin(record: popped, baseImage: cgImage),
                            !current.recentlyClosedPins.isEmpty
                        ))
                        return
                    }
                    // Broken file: drop this entry and try the next closed pin.
                    current.removeCompletely(id: popped.id)
                }
                self.setManifest(current)
                self.writeManifestAtomically(current, in: dir)
                continuation.resume(returning: (nil, false))
            }
        }
    }

    /// Synchronously flushes any pending debounced manifest write (called on app quit).
    func flush() {
        let dir = baseDirectoryProvider()
        ioQueue.sync {
            self.lock.lock()
            self.pendingDebounceWork?.cancel()
            self.pendingDebounceWork = nil
            self.pendingCleanupOrphans = false
            let loaded = self.isManifestLoaded
            let snapshot = self.manifest
            self.lock.unlock()
            guard loaded else { return }
            self.writeManifestAtomically(snapshot, in: dir)
            self.cleanupOrphanedFiles(in: dir, manifest: snapshot)
        }
    }

    // MARK: - Internal I/O Helpers

    private func ensureManifestLoaded(in dir: URL) -> PinManifest {
        lock.lock()
        let loaded = isManifestLoaded
        let current = manifest
        lock.unlock()
        if loaded {
            return current
        }
        let disk = loadManifestUnlocked(in: dir)
        lock.lock()
        if !isManifestLoaded {
            manifest = disk
            isManifestLoaded = true
        }
        let result = manifest
        lock.unlock()
        return result
    }

    private func setManifest(_ newManifest: PinManifest) {
        lock.lock()
        manifest = newManifest
        isManifestLoaded = true
        lock.unlock()
    }

    private func scheduleDebouncedManifestWrite(in dir: URL, cleanupOrphans: Bool) {
        lock.lock()
        pendingDebounceWork?.cancel()
        pendingCleanupOrphans = pendingCleanupOrphans || cleanupOrphans
        let work = DispatchWorkItem { [weak self] in
            guard let self else { return }
            self.lock.lock()
            self.pendingDebounceWork = nil
            let shouldCleanup = self.pendingCleanupOrphans
            self.pendingCleanupOrphans = false
            let snapshot = self.manifest
            self.lock.unlock()
            self.writeManifestAtomically(snapshot, in: dir)
            if shouldCleanup {
                self.cleanupOrphanedFiles(in: dir, manifest: snapshot)
            }
        }
        pendingDebounceWork = work
        lock.unlock()
        ioQueue.asyncAfter(deadline: .now() + .nanoseconds(Int(debounceNanoseconds)), execute: work)
    }

    private func ensureDirectoryExists(_ dir: URL) {
        if ensuredDirectoryPath == dir.path, FileManager.default.fileExists(atPath: dir.path) {
            return
        }
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        ensuredDirectoryPath = dir.path
    }

    private func loadManifestUnlocked(in dir: URL) -> PinManifest {
        let url = dir.appendingPathComponent("manifest.json")
        guard let data = try? Data(contentsOf: url) else {
            return PinManifest()
        }
        return PinManifest.decodeSafely(from: data)
    }

    private func writeManifestAtomically(_ manifest: PinManifest, in dir: URL) {
        do {
            ensureDirectoryExists(dir)
            let data = try manifest.encodeData()
            let target = dir.appendingPathComponent("manifest.json")
            try Self.atomicWrite(data: data, to: target)
        } catch {
            DiagnosticLogger.warn(.screenshot, "pin manifest write failed=\(error.localizedDescription)")
        }
    }

    private func cleanupOrphanedFiles(in dir: URL, manifest: PinManifest) {
        let fm = FileManager.default
        guard let entries = try? fm.contentsOfDirectory(atPath: dir.path) else { return }
        let orphans = manifest.orphanedImageFileNames(existingFiles: entries)
        for name in orphans {
            try? fm.removeItem(at: dir.appendingPathComponent(name))
        }
    }

    private static func writePNGAtomically(_ image: CGImage, to target: URL) {
        guard let data = encodePNG(image) else { return }
        do {
            try atomicWrite(data: data, to: target)
        } catch {
            DiagnosticLogger.warn(.screenshot, "pin base png write failed=\(error.localizedDescription)")
        }
    }

    private static func atomicWrite(data: Data, to target: URL) throws {
        let temp = target.deletingLastPathComponent()
            .appendingPathComponent(".\(target.lastPathComponent).tmp-\(UUID().uuidString)")
        try data.write(to: temp, options: [])
        _ = try FileManager.default.replaceItemAt(target, withItemAt: temp)
    }

    private static func encodePNG(_ image: CGImage) -> Data? {
        let data = NSMutableData()
        guard let destination = CGImageDestinationCreateWithData(
            data,
            UTType.png.identifier as CFString,
            1,
            nil
        ) else {
            return nil
        }
        CGImageDestinationAddImage(destination, image, nil)
        guard CGImageDestinationFinalize(destination) else {
            return nil
        }
        return data as Data
    }

    private static func loadCGImage(from url: URL) -> CGImage? {
        guard FileManager.default.fileExists(atPath: url.path),
              let source = CGImageSourceCreateWithURL(url as CFURL, nil) else {
            return nil
        }
        return CGImageSourceCreateImageAtIndex(source, 0, nil)
    }
}
