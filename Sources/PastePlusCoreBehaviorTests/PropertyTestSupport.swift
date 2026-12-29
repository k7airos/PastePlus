import Foundation

/// 跨模块属性测试共享的确定性伪随机生成器（SplitMix64，与 Windows `PropertyTestSupport.cs` 逐位一致）
/// 与 Delta Debugging 最小反例缩减器。
struct PBTSplitMix64 {
    private var state: UInt64

    init(seed: UInt64) { self.state = seed }

    mutating func nextUInt64() -> UInt64 {
        state &+= 0x9E37_79B9_7F4A_7C15
        var z = state
        z = (z ^ (z >> 30)) &* 0xBF58_476D_1CE4_E5B9
        z = (z ^ (z >> 27)) &* 0x94D0_49BB_1331_11EB
        return z ^ (z >> 31)
    }

    mutating func nextInt(_ bound: Int) -> Int {
        precondition(bound > 0)
        return Int(nextUInt64() % UInt64(bound))
    }

    mutating func nextRange(_ minInclusive: Int, _ maxExclusive: Int) -> Int {
        precondition(maxExclusive > minInclusive)
        return minInclusive + nextInt(maxExclusive - minInclusive)
    }

    mutating func nextClosed(_ range: ClosedRange<Int>) -> Int {
        let span = UInt64(range.upperBound - range.lowerBound) + 1
        return range.lowerBound + Int(nextUInt64() % span)
    }

    mutating func nextBool() -> Bool { (nextUInt64() & 1) == 1 }

    mutating func nextByte(_ minInclusive: Int, _ maxExclusive: Int) -> UInt8 {
        UInt8(nextRange(minInclusive, maxExclusive))
    }

    mutating func nextBytes(_ count: Int) -> Data {
        var out = Data(count: count)
        for i in 0..<count { out[i] = UInt8(truncatingIfNeeded: nextUInt64()) }
        return out
    }

    mutating func nextHex(_ byteCount: Int) -> String {
        let digits = Array("0123456789abcdef".utf8)
        var out = [UInt8]()
        out.reserveCapacity(byteCount * 2)
        for _ in 0..<byteCount {
            let b = Int(nextUInt64() & 0xFF)
            out.append(digits[b >> 4])
            out.append(digits[b & 0x0F])
        }
        return String(decoding: out, as: UTF8.self)
    }

    mutating func nextUUID() -> UUID {
        let a = nextUInt64()
        let b = nextUInt64()
        var bytes: [UInt8] = [
            UInt8((a >> 56) & 0xFF), UInt8((a >> 48) & 0xFF), UInt8((a >> 40) & 0xFF), UInt8((a >> 32) & 0xFF),
            UInt8((a >> 24) & 0xFF), UInt8((a >> 16) & 0xFF), UInt8((a >> 8) & 0xFF), UInt8(a & 0xFF),
            UInt8((b >> 56) & 0xFF), UInt8((b >> 48) & 0xFF), UInt8((b >> 40) & 0xFF), UInt8((b >> 32) & 0xFF),
            UInt8((b >> 24) & 0xFF), UInt8((b >> 16) & 0xFF), UInt8((b >> 8) & 0xFF), UInt8(b & 0xFF),
        ]
        bytes[6] = (bytes[6] & 0x0F) | 0x40
        bytes[8] = (bytes[8] & 0x3F) | 0x80
        return UUID(uuid: (
            bytes[0], bytes[1], bytes[2], bytes[3],
            bytes[4], bytes[5], bytes[6], bytes[7],
            bytes[8], bytes[9], bytes[10], bytes[11],
            bytes[12], bytes[13], bytes[14], bytes[15]
        ))
    }
}

/// 通用列表缩减器（Delta Debugging）：把触发失败的长动作序列缩成最小可复现子序列。
func pbtShrink<T>(
    _ items: [T],
    initialFailure: String,
    minLength: Int = 1,
    maxAttempts: Int = 120,
    stillFails: ([T]) -> String?
) -> ([T], String) {
    var current = items
    var lastFailure = initialFailure
    var chunkSize = max(1, current.count / 2)
    var attempts = 0

    while chunkSize >= 1 && current.count > minLength && attempts < maxAttempts {
        var improved = false
        var i = 0
        while i < current.count && current.count > minLength && attempts < maxAttempts {
            let end = min(current.count, i + chunkSize)
            if current.count - (end - i) >= minLength {
                var candidate = current
                candidate.removeSubrange(i..<end)
                attempts += 1
                if let failure = stillFails(candidate) {
                    current = candidate
                    lastFailure = failure
                    improved = true
                    continue
                }
            }
            i += chunkSize
        }
        if !improved {
            if chunkSize == 1 { break }
            chunkSize = max(1, chunkSize / 2)
        }
    }
    return (current, lastFailure)
}
