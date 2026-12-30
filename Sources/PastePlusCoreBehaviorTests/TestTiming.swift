import Foundation

/// 轻量单测耗时记录器：支持串行与并发用例记录，结束时打印总耗时与 Top 慢用例摘要，便于持续防退化。
final class TestTimer: @unchecked Sendable {
    struct Entry: Sendable {
        let name: String
        let seconds: Double
    }

    private let lock = NSLock()
    private var entries: [Entry] = []

    func record(_ name: String, duration: Duration) {
        let comps = duration.components
        let seconds = Double(comps.seconds) + Double(comps.attoseconds) / 1e18
        lock.withLock {
            entries.append(Entry(name: name, seconds: seconds))
        }
    }

    func record(_ name: String, seconds: Double) {
        lock.withLock {
            entries.append(Entry(name: name, seconds: seconds))
        }
    }

    func sortedEntries() -> [Entry] {
        lock.withLock {
            entries.sorted { $0.seconds > $1.seconds }
        }
    }

    func printSummary(label: String, totalDuration: Duration, topCount: Int = 10, verbose: Bool = false) {
        let comps = totalDuration.components
        let totalSeconds = Double(comps.seconds) + Double(comps.attoseconds) / 1e18
        let sorted = sortedEntries()
        let top = sorted.prefix(topCount).map { entry in
            if entry.seconds >= 1.0 {
                return "\(entry.name)=\(String(format: "%.2fs", entry.seconds))"
            } else {
                return "\(entry.name)=\(String(format: "%.0fms", entry.seconds * 1000))"
            }
        }
        print("\(label) in \(String(format: "%.2fs", totalSeconds)) (top \(top.count): \(top.joined(separator: ", ")))")
        if verbose {
            for entry in sorted where entry.seconds >= 0.01 {
                print(String(format: "  %7.3fs  %@", entry.seconds, entry.name))
            }
        }
    }
}
