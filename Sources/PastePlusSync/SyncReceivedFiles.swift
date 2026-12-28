import Foundation

/// 从其他设备收到的文件。它们只存在这里，所以跟着历史走：卡片在，文件就在；卡片没了，文件也删掉。
public struct SyncReceivedFiles: Sendable {
    /// 还有人用的文件：历史里的全部，其中收藏了的不受占用上限限制。
    public struct Use: Sendable {
        public var history: [URL]
        public var favorites: [URL]

        public init(history: [URL], favorites: [URL]) {
            self.history = history
            self.favorites = favorites
        }
    }

    public static let limit: Int64 = 2 << 30

    /// 同步的状态目录。
    public let directory: URL
    /// 刚收到的可能还没记进历史，或者正要粘贴，先留一小时。
    package var grace: TimeInterval = 3600
    package var limit = Self.limit

    public init(in syncDirectory: URL) {
        directory = syncDirectory.appendingPathComponent("Received", isDirectory: true)
    }

    /// 同一个文件夹可能有几种写法，例如经过符号链接，所以只看最后两层。
    public func contains(_ path: String) -> Bool { path.contains("/" + directory.pathComponents.suffix(2).joined(separator: "/") + "/") }

    /// 一共占了多少。文件多时要数一会儿，不要在主线程上调用。
    public var size: Int64 { folders.reduce(0) { $0 + Self.size(of: $1) } }

    public var isEmpty: Bool { folders.isEmpty }

    /// 删掉历史里已经没有的；还超出上限时，从最早收到的开始删。
    public func clean(keeping use: Use) {
        let (wanted, favorites) = (names(of: use.history), names(of: use.favorites))
        let dated = folders.filter { !favorites.contains($0.lastPathComponent) }.map { url in
            (url, (try? url.resourceValues(forKeys: [.addedToDirectoryDateKey]))?.addedToDirectoryDate ?? .distantPast)
        }.sorted { $0.1 > $1.1 }
        var kept: Int64 = 0
        for (url, date) in dated {
            let isRecent = Date().timeIntervalSince(date) < grace
            let isWanted = isRecent || wanted.contains(url.lastPathComponent)
            if isWanted { kept += Self.size(of: url) }
            if !isWanted || kept > limit && !isRecent { try? FileManager.default.removeItem(at: url) }
        }
    }

    /// 每次收到的文件各有一个文件夹，要留就整个留下。
    private var folders: [URL] {
        (try? FileManager.default.contentsOfDirectory(at: directory, includingPropertiesForKeys: [.addedToDirectoryDateKey], options: .skipsHiddenFiles)) ?? []
    }

    /// 路径里每一层的名字。收到的文件夹名都不一样，认名字就够了；比整段路径的话，换一种写法就会误删。
    private func names(of files: [URL]) -> Set<String> { Set(files.flatMap(\.pathComponents)) }

    private static func size(of folder: URL) -> Int64 {
        let keys: Set<URLResourceKey> = [.totalFileAllocatedSizeKey]
        let walker = FileManager.default.enumerator(at: folder, includingPropertiesForKeys: Array(keys))
        var total: Int64 = 0
        while let url = walker?.nextObject() as? URL { total += Int64((try? url.resourceValues(forKeys: keys))?.totalFileAllocatedSize ?? 0) }
        return total
    }
}
