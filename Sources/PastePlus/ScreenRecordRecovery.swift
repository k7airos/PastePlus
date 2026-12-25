@preconcurrency import AVFoundation
import CoreGraphics
import CoreVideo
import Foundation
import PastePlusCore

/// 退出应用时保住录屏：能生成成品就写进录屏输出目录，否则挪出系统临时目录，下次启动再找回。
enum ScreenRecordRecovery {
    enum Outcome: Sendable {
        /// 已生成视频文件。
        case saved(URL)
        /// 仍生成不了，内容留在这个文件夹里。
        case kept(URL)
    }

    private static let manifestName = "manifest.json"
    /// 同一份找不回的内容只提示一次。
    private static let reportedName = "reported"

    static var directory: URL {
        AppPaths.supportDirectory.appendingPathComponent("RecordingRecovery", isDirectory: true)
    }

    /// 在 `deadline` 前尽量写出成品；返回 nil 表示已转存到恢复目录或没有可存的内容。
    static func save(
        video: URL?,
        spool: ScreenRecordFrameSpoolResult?,
        framesPerSecond: Int,
        outputDirectory: URL,
        deadline: Date
    ) async -> URL? {
        let fileManager = FileManager.default
        let destination = unusedOutputURL(in: outputDirectory)
        do {
            try fileManager.createDirectory(at: outputDirectory, withIntermediateDirectories: true)
            if let video, fileManager.fileExists(atPath: video.path) {
                let install = Task { try await ScreenRecordExporter.installFinishedFileOffMain(from: video, to: destination) }
                let timeout = Task {
                    try await Task.sleep(nanoseconds: UInt64(max(0, deadline.timeIntervalSinceNow) * 1_000_000_000))
                    install.cancel()
                }
                defer { timeout.cancel() }
                try await install.value
            } else if let spool {
                try await writeMP4(frames: spool.frames, framesPerSecond: framesPerSecond, to: destination, deadline: deadline)
                await ScreenRecordExporter.discardSpool(spool)
            } else {
                return nil
            }
            DiagnosticLogger.info(.screenshot, "record saved at quit path=\(destination.path)")
            return destination
        } catch {
            DiagnosticLogger.warn(.screenshot, "record save at quit failed=\(error.localizedDescription)")
            stash(video: video, spool: spool, framesPerSecond: framesPerSecond, outputDirectory: outputDirectory)
            return nil
        }
    }

    /// 只做同卷重命名，瞬间完成；系统清理临时目录或重启都不会再动到这些内容。
    static func stash(
        video: URL?,
        spool: ScreenRecordFrameSpoolResult?,
        framesPerSecond: Int,
        outputDirectory: URL
    ) {
        let fileManager = FileManager.default
        let folder = directory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        do {
            var manifest = ScreenRecordRecoveryManifest(
                videoFileName: nil,
                frames: [],
                framesPerSecond: framesPerSecond,
                outputDirectoryPath: outputDirectory.path
            )
            try fileManager.createDirectory(at: directory, withIntermediateDirectories: true)
            if let video, fileManager.fileExists(atPath: video.path) {
                try fileManager.createDirectory(at: folder, withIntermediateDirectories: true)
                try fileManager.moveItem(at: video, to: folder.appendingPathComponent(video.lastPathComponent))
                manifest.videoFileName = video.lastPathComponent
            } else if let spool, fileManager.fileExists(atPath: spool.directory.path) {
                try fileManager.moveItem(at: spool.directory, to: folder)
                manifest.frames = spool.frames.map { frame in
                    ScreenRecordRecoveryManifest.Frame(
                        fileName: frame.url.lastPathComponent,
                        time: frame.presentationTime,
                        width: frame.width,
                        height: frame.height,
                        bytesPerRow: frame.bytesPerRow,
                        bitmapInfo: frame.bitmapInfo
                    )
                }
            } else {
                return
            }
            try JSONEncoder().encode(manifest).write(to: folder.appendingPathComponent(manifestName), options: .atomic)
            DiagnosticLogger.warn(.screenshot, "record stashed for next launch path=\(folder.path)")
        } catch {
            DiagnosticLogger.warn(.screenshot, "record stash failed=\(error.localizedDescription)")
        }
    }

    /// 启动时把上次退出时留下的录屏写进录屏输出目录。
    static func recoverPending() async -> [Outcome] {
        let fileManager = FileManager.default
        let folders = (try? fileManager.contentsOfDirectory(at: directory, includingPropertiesForKeys: nil)) ?? []
        var outcomes: [Outcome] = []
        for folder in folders {
            let manifestURL = folder.appendingPathComponent(manifestName)
            guard let data = try? Data(contentsOf: manifestURL),
                  let manifest = try? JSONDecoder().decode(ScreenRecordRecoveryManifest.self, from: data),
                  manifest.isUsable else {
                continue
            }
            let outputDirectory = URL(fileURLWithPath: manifest.outputDirectoryPath, isDirectory: true)
            let destination = unusedOutputURL(in: outputDirectory)
            do {
                try fileManager.createDirectory(at: outputDirectory, withIntermediateDirectories: true)
                if let name = manifest.videoFileName {
                    try await ScreenRecordExporter.installFinishedFileOffMain(
                        from: folder.appendingPathComponent(name),
                        to: destination
                    )
                } else {
                    let frames = manifest.frames.map { frame in
                        ScreenRecordFrameFile(
                            url: folder.appendingPathComponent(frame.fileName),
                            presentationTime: frame.time,
                            width: frame.width,
                            height: frame.height,
                            bytesPerRow: frame.bytesPerRow,
                            bitmapInfo: frame.bitmapInfo
                        )
                    }
                    try await writeMP4(
                        frames: frames,
                        framesPerSecond: manifest.framesPerSecond,
                        to: destination,
                        deadline: nil
                    )
                }
                try? fileManager.removeItem(at: folder)
                outcomes.append(.saved(destination))
            } catch {
                DiagnosticLogger.warn(.screenshot, "record recovery failed=\(error.localizedDescription)")
                let marker = folder.appendingPathComponent(reportedName)
                if !fileManager.fileExists(atPath: marker.path) {
                    fileManager.createFile(atPath: marker.path, contents: Data())
                    outcomes.append(.kept(folder))
                }
            }
        }
        return outcomes
    }

    /// 同一秒里已有同名成品时加序号，不覆盖。
    private static func unusedOutputURL(in directory: URL) -> URL {
        let formatter = DateFormatter()
        formatter.dateFormat = "yyyyMMdd-HHmmss"
        let timestamp = formatter.string(from: Date())
        var candidate = ScreenRecordExporter.makeOutputURL(directory: directory, format: .mp4, timestamp: timestamp)
        var index = 2
        while FileManager.default.fileExists(atPath: candidate.path) {
            candidate = ScreenRecordExporter.makeOutputURL(directory: directory, format: .mp4, timestamp: "\(timestamp)-\(index)")
            index += 1
        }
        return candidate
    }

    // MARK: - Frames to MP4

    private static func writeMP4(
        frames: [ScreenRecordFrameFile],
        framesPerSecond: Int,
        to url: URL,
        deadline: Date?
    ) async throws {
        try await Task.detached(priority: .userInitiated) {
            try encodeMP4(frames: frames, framesPerSecond: framesPerSecond, to: url, deadline: deadline)
        }.value
    }

    private static func encodeMP4(
        frames: [ScreenRecordFrameFile],
        framesPerSecond: Int,
        to url: URL,
        deadline: Date?
    ) throws {
        guard let first = frames.first else { throw ScreenRecordFrameSpool.SpoolError.noFrames }
        // H.264 只接受偶数尺寸。
        let width = max(2, first.width & ~1)
        let height = max(2, first.height & ~1)
        let partial = url.appendingPathExtension("part")
        let writer = try AVAssetWriter(outputURL: partial, fileType: .mp4)
        var succeeded = false
        defer {
            if !succeeded {
                if writer.status == .writing { writer.cancelWriting() }
                try? FileManager.default.removeItem(at: partial)
            }
        }
        let input = AVAssetWriterInput(mediaType: .video, outputSettings: [
            AVVideoCodecKey: AVVideoCodecType.h264,
            AVVideoWidthKey: width,
            AVVideoHeightKey: height,
            AVVideoColorPropertiesKey: ScreenRecordLiveEncoder.colorProperties,
            AVVideoCompressionPropertiesKey: [
                AVVideoAverageBitRateKey: max(width * height * max(framesPerSecond, 1) / 6, 1_000_000)
            ]
        ])
        input.expectsMediaDataInRealTime = false
        let adaptor = AVAssetWriterInputPixelBufferAdaptor(
            assetWriterInput: input,
            sourcePixelBufferAttributes: [
                kCVPixelBufferPixelFormatTypeKey as String: Int(kCVPixelFormatType_32BGRA),
                kCVPixelBufferWidthKey as String: width,
                kCVPixelBufferHeightKey as String: height
            ]
        )
        guard writer.canAdd(input) else { throw ScreenRecordExporter.ExportError.gifFailed }
        writer.add(input)
        guard writer.startWriting() else { throw writer.error ?? ScreenRecordExporter.ExportError.gifFailed }
        writer.startSession(atSourceTime: .zero)

        let timeline = ScreenRecordRecoveryManifest.videoTimeline(
            for: frames.map(\.presentationTime),
            framesPerSecond: framesPerSecond
        )
        for (frame, time) in zip(frames, timeline.frames) {
            while !input.isReadyForMoreMediaData {
                try checkDeadline(deadline)
                guard writer.status == .writing else { throw writer.error ?? ScreenRecordExporter.ExportError.gifFailed }
                Thread.sleep(forTimeInterval: 0.005)
            }
            try checkDeadline(deadline)
            try autoreleasepool {
                guard let prepared = ScreenRecordGIFPixels.loadPrepared(from: frame),
                      let pool = adaptor.pixelBufferPool,
                      let buffer = pixelBuffer(from: prepared, width: width, height: height, pool: pool),
                      adaptor.append(buffer, withPresentationTime: CMTime(seconds: time, preferredTimescale: 600)) else {
                    throw writer.error ?? ScreenRecordExporter.ExportError.gifFailed
                }
            }
        }
        input.markAsFinished()
        writer.endSession(atSourceTime: CMTime(seconds: timeline.end, preferredTimescale: 600))
        let finished = DispatchSemaphore(value: 0)
        writer.finishWriting { finished.signal() }
        let limit = deadline.map { DispatchTime.now() + max(0.5, $0.timeIntervalSinceNow) } ?? .distantFuture
        guard finished.wait(timeout: limit) == .success, writer.status == .completed else {
            throw writer.error ?? ScreenRecordExporter.ExportError.gifFailed
        }
        try FileManager.default.moveItem(at: partial, to: url)
        succeeded = true
    }

    private static func checkDeadline(_ deadline: Date?) throws {
        if let deadline, Date() >= deadline { throw CancellationError() }
    }

    private static func pixelBuffer(
        from frame: ScreenRecordGIFPixels.Prepared,
        width: Int,
        height: Int,
        pool: CVPixelBufferPool
    ) -> CVPixelBuffer? {
        var created: CVPixelBuffer?
        CVPixelBufferPoolCreatePixelBuffer(nil, pool, &created)
        guard let buffer = created,
              let provider = CGDataProvider(data: frame.pixelData as CFData),
              let space = CGColorSpace(name: CGColorSpace.sRGB),
              let image = CGImage(
                width: frame.width,
                height: frame.height,
                bitsPerComponent: 8,
                bitsPerPixel: 32,
                bytesPerRow: frame.bytesPerRow,
                space: space,
                bitmapInfo: CGBitmapInfo(rawValue: frame.bitmapInfo),
                provider: provider,
                decode: nil,
                shouldInterpolate: false,
                intent: .defaultIntent
              ) else {
            return nil
        }
        CVPixelBufferLockBaseAddress(buffer, [])
        defer { CVPixelBufferUnlockBaseAddress(buffer, []) }
        guard let context = CGContext(
            data: CVPixelBufferGetBaseAddress(buffer),
            width: width,
            height: height,
            bitsPerComponent: 8,
            bytesPerRow: CVPixelBufferGetBytesPerRow(buffer),
            space: space,
            bitmapInfo: CGBitmapInfo.byteOrder32Little.rawValue | CGImageAlphaInfo.premultipliedFirst.rawValue
        ) else {
            return nil
        }
        // 尺寸取偶后最多裁掉一行一列，不缩放。
        context.draw(image, in: CGRect(x: 0, y: height - frame.height, width: frame.width, height: frame.height))
        return buffer
    }
}
