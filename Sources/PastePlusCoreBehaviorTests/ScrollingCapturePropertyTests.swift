import Foundation
import PastePlusCore

/// 长截图状态机属性测试（Stateful Property-Based Tests）：
/// 1. 自动滚动状态机随机动作序列 + 业务不变量 + 最小反例缩减（Shrinking）；
/// 2. 自动滚动策略纯函数边界不变量；
/// 3. 增量拼接状态机随机页面布局 + 随机滚动序列 + 逐行像素真值校验 + 最小反例缩减；
/// 4. 拼接器与自动滚动状态机真实联动不变量。
///
/// 与 Windows 端 `windows/tests/PastePlus.Tests/ScrollingCapturePropertyTests.cs`
/// 使用相同的 SplitMix64 伪随机生成器与种子序列，便于双端同输入差分比对。
///
/// 环境变量：
/// - `PASTEPLUS_PBT_SEED=<uint64>`：只复现指定种子；
/// - `PASTEPLUS_PBT_TRIALS=<int>`：覆盖随机试验轮数（压力压测可用 400；超过 400 次会命中 2,000 组审计记录的已知错拼缺陷，详见专项跟踪）；
/// - `PASTEPLUS_PBT_AUDIT=1`：跑完全部种子并汇总失败；
/// - `PASTEPLUS_PBT_STRICT=1`：忽略已知保守缺口/动画停滞名单，按严格模式审计。
enum ScrollingCapturePropertyTests {
    static let defaultStitcherTrials = 40
    static let defaultSessionTrials = 100
    /// 默认随机次数（40 次拼接 + 100 次联动）的跨端锁定摘要，由 macOS 与 Windows 共同断言。
    static let expectedDefaultStitchDigest: UInt64 = 0xfdf0_d81f_626d_2eea
    static let expectedDefaultSessionDigest: UInt64 = 0x6818_291c_4369_9112

    /// 400 次压力范围内已知的保守缺口种子（均在后续步骤自愈，零错拼、零丢进度、终态无缺口）。
    /// 任何新增误报会立即失败；若后续算法优化消除其中任意种子，也会提示从名单移除。
    private static let knownConservativeGapSeeds: Set<UInt64> = [
        // 非动画页面（大片空白 1px 微滚 / 近似表格叠加吸顶栏变化）：7 例
        3_228_565_689, 3_228_565_721, 3_228_565_733, 3_228_565_743,
        3_228_565_791, 3_228_565_847, 3_228_565_853,
        // 局部条纹动图页面（均自愈、零丢进度）：9 例
        3_228_565_547, 3_228_565_567, 3_228_565_575, 3_228_565_587,
        3_228_565_605, 3_228_565_647, 3_228_565_767, 3_228_565_801,
        3_228_565_875,
    ]
    /// 400 次压力范围内已知的局部动画停滞种子（零错拼，但不要求终态无缺口或无丢进度）。
    private static let knownAnimatedStallSeeds: Set<UInt64> = [
        3_228_565_885,
    ]

    // MARK: - Entry Point

    /// 无像素热循环的轻量滚动状态机属性测试（debug 模式下 <50ms，适合直接挂入默认套件）。
    static func runFastProperties() {
        if let err = runAutoScrollPolicyProperties(seedOverride: nil, trials: 200) {
            expectTrue(false, err)
        }
        if let err = runAutoScrollStateMachineProperties(seedOverride: nil, trials: 200, auditAll: false) {
            expectTrue(false, err)
        }
    }

    /// 固定回归种子集合（含像素对齐热循环；release 下 <0.5s，debug `-Onone` 下约 60s，故默认仅在 release / `--scrolling-pbt` 中运行）。
    static func runFixedRegressions() {
        if let err = runFixedRegressionSeeds() {
            expectTrue(false, err)
        }
    }

    static func runAll(verbose: Bool = false) {
        let env = ProcessInfo.processInfo.environment
        let customSeed = env["PASTEPLUS_PBT_SEED"].flatMap(UInt64.init)
        let customTrials = env["PASTEPLUS_PBT_TRIALS"].flatMap(Int.init).map { max(1, $0) }
        let auditAll = env["PASTEPLUS_PBT_AUDIT"] == "1"
        let strictKnown = env["PASTEPLUS_PBT_STRICT"] == "1"
        func log(_ msg: String) {
            if verbose {
                fputs("[scrolling-pbt] \(msg)\n", stderr)
                fflush(stderr)
            }
        }

        var failures: [String] = []

        log("1/4 AutoScrollPolicy (\(customTrials ?? 200) trials)...")
        if let err = runAutoScrollPolicyProperties(seedOverride: customSeed, trials: customTrials ?? 200) {
            failures.append(err)
        }
        log("2/4 AutoScrollStateMachine (\(customTrials ?? 200) trials)...")
        if let err = runAutoScrollStateMachineProperties(seedOverride: customSeed, trials: customTrials ?? 200, auditAll: auditAll) {
            failures.append(err)
        }
        let stitchTrials = customTrials ?? defaultStitcherTrials
        log("3/4 StitcherStateMachine (\(stitchTrials) trials)...")
        let stitchSummary = runStitcherStateMachineProperties(
            seedOverride: customSeed,
            trials: stitchTrials,
            auditAll: auditAll,
            strictKnown: strictKnown
        )
        if let err = stitchSummary.failure {
            failures.append(err)
        }
        let sessionTrials = customTrials ?? defaultSessionTrials
        log("4/4 IntegratedSession (\(sessionTrials) trials)...")
        let sessionSummary = runIntegratedSessionProperties(
            seedOverride: customSeed,
            trials: sessionTrials,
            auditAll: auditAll
        )
        if let err = sessionSummary.failure {
            failures.append(err)
        }
        if customSeed == nil {
            if let err = runFixedRegressionSeeds() {
                failures.append(err)
            }
        }
        if customSeed == nil && customTrials == nil && !auditAll && !strictKnown {
            if expectedDefaultStitchDigest != 0 && stitchSummary.digestValue != expectedDefaultStitchDigest {
                failures.append(
                    String(
                        format: "[StitcherStateMachine Digest] 跨端摘要漂移 actual=%016llx expected=%016llx（若有意调整拼接算法，请同步更新双端常量）",
                        stitchSummary.digestValue, expectedDefaultStitchDigest
                    )
                )
            }
            if expectedDefaultSessionDigest != 0 && sessionSummary.digestValue != expectedDefaultSessionDigest {
                failures.append(
                    String(
                        format: "[IntegratedSession Digest] 跨端摘要漂移 actual=%016llx expected=%016llx（若有意调整联动状态机，请同步更新双端常量）",
                        sessionSummary.digestValue, expectedDefaultSessionDigest
                    )
                )
            }
        }
        log("done (failures=\(failures.count))")

        if verbose {
            print("SCROLLING_PBT_DIGEST \(stitchSummary.digest) \(sessionSummary.digest)")
            fflush(stdout)
        }

        if !failures.isEmpty {
            let report = "ScrollingCapturePropertyTests 发现 \(failures.count) 处不变量违背:\n\n" + failures.joined(separator: "\n\n---\n\n")
            if verbose {
                fputs(report + "\n", stderr)
                fflush(stderr)
                exit(1)
            }
            expectTrue(false, report)
        }
    }

    // MARK: - 1. Auto-Scroll Policy Pure Properties

    private static func runAutoScrollPolicyProperties(seedOverride: UInt64?, trials: Int) -> String? {
        let seeds: [UInt64] = seedOverride.map { [$0] } ?? (0..<trials).map { UInt64(0xA070_0001 + $0) }
        for seed in seeds {
            var rng = PBTSplitMix64(seed: seed)
            let viewport = Double(rng.nextRange(1, 2401))
            let macStep = ScrollingCaptureAutoScrollPolicy.macOSPixelStep(viewportPoints: viewport)
            if macStep < ScrollingCaptureAutoScrollPolicy.minMacOSPixelStep
                || Double(macStep) > ScrollingCaptureAutoScrollPolicy.maxMacOSPixelStep {
                return "[AutoScrollPolicy] seed=\(seed) viewport=\(viewport) macOSPixelStep=\(macStep) 越界"
            }
            if viewport >= 40.0 {
                let maxStitchShift = ScrollingCapturePolicy.maximumShift(viewHeight: Int(viewport))
                if Int(macStep) >= maxStitchShift {
                    return "[AutoScrollPolicy] seed=\(seed) viewport=\(viewport) macOSPixelStep=\(macStep) >= maximumShift=\(maxStitchShift) 会自造缺口"
                }
            }

            let wheel = ScrollingCaptureAutoScrollPolicy.windowsWheelDelta(viewportDips: viewport)
            if wheel % ScrollingCaptureAutoScrollPolicy.windowsWheelDeltaUnit != 0 || wheel < 120 || wheel > 360 {
                return "[AutoScrollPolicy] seed=\(seed) viewport=\(viewport) windowsWheelDelta=\(wheel) 非法"
            }
            let largerViewport = viewport + Double(rng.nextRange(1, 600))
            let largerWheel = ScrollingCaptureAutoScrollPolicy.windowsWheelDelta(viewportDips: largerViewport)
            if largerWheel < wheel {
                return "[AutoScrollPolicy] seed=\(seed) windowsWheelDelta 不满足单调性: \(viewport)->\(wheel), \(largerViewport)->\(largerWheel)"
            }

            let dx = Double(rng.nextRange(-40, 41))
            let dy = Double(rng.nextRange(-40, 41))
            let scale = Double(rng.nextRange(1, 41)) / 10.0
            let base = ScrollingCaptureAutoScrollPolicy.exceedsMoveThreshold(dx: dx, dy: dy, scale: scale)
            let neg = ScrollingCaptureAutoScrollPolicy.exceedsMoveThreshold(dx: -dx, dy: -dy, scale: scale)
            let swap = ScrollingCaptureAutoScrollPolicy.exceedsMoveThreshold(dx: dy, dy: dx, scale: scale)
            if base != neg || base != swap {
                return "[AutoScrollPolicy] seed=\(seed) exceedsMoveThreshold 不满足对称性 dx=\(dx), dy=\(dy), scale=\(scale)"
            }
            if ScrollingCaptureAutoScrollPolicy.exceedsMoveThreshold(dx: 0, dy: 0, scale: scale) {
                return "[AutoScrollPolicy] seed=\(seed) 原点位移不应触发移动阈值 scale=\(scale)"
            }

            let selX = Double(rng.nextRange(0, 500))
            let selY = Double(rng.nextRange(0, 500))
            let selW = Double(rng.nextRange(40, 1200))
            let selH = Double(rng.nextRange(40, 1200))
            let hudX = selX + Double(rng.nextRange(-50, Int(selW) + 50))
            let hudY = selY + Double(rng.nextRange(-50, Int(selH) + 50))
            let hudW = Double(rng.nextRange(20, 420))
            let hudH = Double(rng.nextRange(20, 120))
            let target = ScrollingCaptureAutoScrollPolicy.safeTargetPoint(
                selectionMinX: selX,
                selectionMinY: selY,
                selectionWidth: selW,
                selectionHeight: selH,
                hudMinX: hudX,
                hudMinY: hudY,
                hudWidth: hudW,
                hudHeight: hudH
            )
            if target.x < selX || target.x > selX + selW || target.y < selY || target.y > selY + selH {
                return "[AutoScrollPolicy] seed=\(seed) safeTargetPoint=\(target) 落在选区外"
            }
        }
        return nil
    }

    // MARK: - 2. Auto-Scroll State Machine Properties (with Shrinking)

    private enum AutoScrollCommand: CustomStringConvertible {
        case start
        case pauseByUser
        case toggle
        case userInterrupt
        case pulseTick
        case stripProgress(delta: Int)
        case coverageGap(Bool)
        case limitReached
        case reset

        var description: String {
            switch self {
            case .start: "start()"
            case .pauseByUser: "pauseByUser()"
            case .toggle: "toggle()"
            case .userInterrupt: "recordUserInterruption()"
            case .pulseTick: "recordPulseTick()"
            case let .stripProgress(delta): "recordStripProgress(delta: \(delta))"
            case let .coverageGap(gap): "recordCoverageGap(\(gap))"
            case .limitReached: "recordLimitReached()"
            case .reset: "reset()"
            }
        }
    }

    private static func generateAutoScrollCommands(rng: inout PBTSplitMix64, count: Int) -> [AutoScrollCommand] {
        var commands: [AutoScrollCommand] = []
        commands.reserveCapacity(count)
        for _ in 0..<count {
            switch rng.nextInt(25) {
            case 0...2: commands.append(.start)
            case 3...4: commands.append(.pauseByUser)
            case 5...6: commands.append(.toggle)
            case 7...8: commands.append(.userInterrupt)
            case 9...14: commands.append(.pulseTick)
            case 15...18: commands.append(.stripProgress(delta: rng.nextRange(-1, 4)))
            case 19...21: commands.append(.coverageGap(rng.nextBool()))
            case 22...23: commands.append(.limitReached)
            default: commands.append(.reset)
            }
        }
        return commands
    }

    private static func evaluateAutoScrollSequence(
        maxStallPulses: Int,
        commands: [AutoScrollCommand]
    ) -> String? {
        var machine = ScrollingCaptureAutoScrollStateMachine(maxStallPulses: maxStallPulses)
        var trace: [String] = []

        for (index, cmd) in commands.enumerated() {
            let beforeState = machine.state
            let beforeRunning = machine.isRunning
            let beforeStrips = machine.stripCount
            let wasTerminal = (beforeState == .finishedAtBottom || beforeState == .finishedAtLimit)

            let action: ScrollingCaptureAutoScrollAction
            switch cmd {
            case .start:
                action = machine.start()
            case .pauseByUser:
                action = machine.pauseByUser()
            case .toggle:
                action = machine.toggle()
            case .userInterrupt:
                action = machine.recordUserInterruption()
            case .pulseTick:
                action = machine.recordPulseTick()
            case let .stripProgress(delta):
                machine.recordStripProgress(stripCount: beforeStrips + delta)
                action = .none
            case let .coverageGap(hasGap):
                action = machine.recordCoverageGap(hasGap)
            case .limitReached:
                action = machine.recordLimitReached()
            case .reset:
                machine.reset()
                action = .none
            }

            let afterState = machine.state
            let afterRunning = machine.isRunning
            trace.append(
                "  #\(index): \(cmd) -> action=\(action) | state: \(beforeState)->\(afterState), strips=\(machine.stripCount), gap=\(machine.hasUnresolvedGap), stall=\(machine.stallPulseCount)"
            )

            func fail(_ reason: String) -> String {
                "\(reason)\nTrace:\n" + trace.joined(separator: "\n")
            }

            // 不变量 1：isRunning 与 state 严格一致
            if afterRunning != (afterState == .running) {
                return fail("isRunning(\(afterRunning)) 与 state(\(afterState)) 不一致")
            }
            // 不变量 2：运行态绝不允许存在未解决缺口
            if afterState == .running && machine.hasUnresolvedGap {
                return fail("state == .running 但 hasUnresolvedGap == true")
            }
            // 不变量 3：暂停原因一致性 —— 处于 pausedByGap 时必须确实有未解决缺口
            if afterState == .pausedByGap && !machine.hasUnresolvedGap {
                return fail("state == .pausedByGap 但 hasUnresolvedGap == false（缺口已消失但状态卡死在 pausedByGap）")
            }
            // 不变量 4：停滞计数边界
            if !afterRunning && machine.stallPulseCount != 0 {
                return fail("非运行态(\(afterState)) 的 stallPulseCount=\(machine.stallPulseCount) 未清零")
            }
            if machine.stallPulseCount < 0 || machine.stallPulseCount >= machine.maxStallPulses {
                return fail("stallPulseCount=\(machine.stallPulseCount) 超出 [0, \(machine.maxStallPulses))")
            }
            // 不变量 5：非 reset 时 stripCount 单调不减
            if case .reset = cmd {
                if machine.stripCount != 0 || machine.hasUnresolvedGap || afterState != .manual {
                    return fail("reset() 后未回到干净初始态")
                }
            } else {
                if machine.stripCount < beforeStrips {
                    return fail("非 reset 时 stripCount 倒退: \(beforeStrips) -> \(machine.stripCount)")
                }
                // 不变量 6：终态锁死，非 reset 不得离开终态或触发注入
                if wasTerminal {
                    if action != .none {
                        return fail("处于终态 \(beforeState) 时非 reset 动作返回了 \(action)")
                    }
                    if afterState != beforeState {
                        return fail("处于终态 \(beforeState) 时被非 reset 动作改写为 \(afterState)")
                    }
                }
            }
            // 不变量 7：动作与运行态跃迁严格一一对应
            switch action {
            case .startInjecting:
                if beforeRunning || !afterRunning {
                    return fail("返回 startInjecting 但运行态跃迁为 \(beforeRunning)->\(afterRunning)")
                }
            case .stopInjecting:
                if !beforeRunning || afterRunning {
                    return fail("返回 stopInjecting 但运行态跃迁为 \(beforeRunning)->\(afterRunning)")
                }
            case .stopAndFinish:
                if !beforeRunning || afterRunning || afterState != .finishedAtBottom || machine.stripCount <= 1 {
                    return fail("返回 stopAndFinish 但状态非法: \(beforeState)->\(afterState), strips=\(machine.stripCount)")
                }
            case .injectPulse:
                if !beforeRunning || !afterRunning {
                    return fail("返回 injectPulse 但运行态跃迁为 \(beforeRunning)->\(afterRunning)")
                }
            case .none:
                if case .reset = cmd {
                    // reset 允许直接退出运行态（调用方负责停 timer）
                } else if beforeRunning != afterRunning {
                    return fail("返回 none 但运行态发生静默变化: \(beforeState)->\(afterState)")
                }
            }
            // 不变量 8：清除缺口绝不偷偷自动重启
            if case .coverageGap(false) = cmd, !beforeRunning && afterRunning {
                return fail("recordCoverageGap(false) 偷偷自动重启了自动滚动")
            }
        }
        return nil
    }

    private static func runAutoScrollStateMachineProperties(seedOverride: UInt64?, trials: Int, auditAll: Bool = false) -> String? {
        let seeds: [UInt64] = seedOverride.map { [$0] } ?? (0..<trials).map { UInt64(0xB070_0001 + $0) }
        var seenReasons: [String: (count: Int, example: String)] = [:]
        for seed in seeds {
            var rng = PBTSplitMix64(seed: seed)
            let maxStall = rng.nextRange(1, 7)
            let commands = generateAutoScrollCommands(rng: &rng, count: 80)
            if let raw = evaluateAutoScrollSequence(maxStallPulses: maxStall, commands: commands) {
                if !auditAll {
                    let (minimal, reason) = pbtShrink(commands, initialFailure: raw, minLength: 1) {
                        evaluateAutoScrollSequence(maxStallPulses: maxStall, commands: $0)
                    }
                    return "[AutoScrollStateMachine PBT] seed=\(seed) maxStallPulses=\(maxStall) 失败 (从 \(commands.count) 步缩减到 \(minimal.count) 步):\n\(reason)"
                }
                let key = String(raw.split(separator: "\n").first ?? "unknown")
                if var entry = seenReasons[key] {
                    entry.count += 1
                    seenReasons[key] = entry
                } else {
                    let (minimal, reason) = pbtShrink(commands, initialFailure: raw, minLength: 1) {
                        evaluateAutoScrollSequence(maxStallPulses: maxStall, commands: $0)
                    }
                    seenReasons[key] = (1, "seed=\(seed) maxStall=\(maxStall) (\(commands.count)->\(minimal.count) 步):\n\(reason)")
                }
            }
        }
        if seenReasons.isEmpty { return nil }
        let summary = seenReasons.sorted { $0.value.count > $1.value.count }
            .map { "[\($0.value.count)/\(seeds.count) seeds] \($0.value.example)" }
            .joined(separator: "\n\n")
        return "[AutoScrollStateMachine PBT AUDIT]\n\(summary)"
    }

    // MARK: - 3. Stitcher State Machine Properties (Random Pages + Random Scroll Traces + Shrinking)

    private struct Rgb {
        let r: UInt8
        let g: UInt8
        let b: UInt8
    }

    private struct PixelRect: CustomStringConvertible {
        let x: Int
        let y: Int
        let width: Int
        let height: Int

        func contains(x px: Int, y py: Int) -> Bool {
            px >= x && px < x + width && py >= y && py < y + height
        }

        var description: String { "(\(x),\(y),\(width)x\(height))" }
    }

    private final class PixelCanvas {
        let width: Int
        let height: Int
        var rgba: [UInt8]

        init(width: Int, height: Int, background: Rgb) {
            self.width = width
            self.height = height
            self.rgba = [UInt8](repeating: 0, count: width * height * 4)
            fillRect(x: 0, y: 0, w: width, h: height, color: background)
        }

        @_optimize(speed)
        func setPixel(x: Int, y: Int, color: Rgb) {
            guard x >= 0, x < width, y >= 0, y < height else { return }
            let i = (y * width + x) * 4
            rgba[i] = color.r
            rgba[i + 1] = color.g
            rgba[i + 2] = color.b
            rgba[i + 3] = 255
        }

        @_optimize(speed)
        func fillRect(x: Int, y: Int, w: Int, h: Int, color: Rgb) {
            let x0 = max(0, x)
            let y0 = max(0, y)
            let x1 = min(width, x + w)
            let y1 = min(height, y + h)
            guard x0 < x1, y0 < y1 else { return }
            for py in y0..<y1 {
                let rowBase = py * width * 4
                for px in x0..<x1 {
                    let i = rowBase + px * 4
                    rgba[i] = color.r
                    rgba[i + 1] = color.g
                    rgba[i + 2] = color.b
                    rgba[i + 3] = 255
                }
            }
        }

        @_optimize(speed)
        func drawTextLine(x: Int, y: Int, width w: Int, height h: Int, ink: Rgb, seedPhase: Int) {
            let x0 = max(0, x)
            let y0 = max(0, y)
            let x1 = min(self.width, x + w)
            let y1 = min(self.height, y + h)
            guard x0 < x1, y0 < y1 else { return }
            for py in y0..<y1 {
                let localY = py - y
                for px in x0..<x1 {
                    let localX = px - x
                    let inWordGap = ((localX + seedPhase) % 19) >= 16
                    let stroke = ((localX * 5 + localY * 3 + seedPhase) % 7) != 0
                    if !inWordGap && stroke {
                        setPixel(x: px, y: py, color: ink)
                    }
                }
            }
        }

        func drawCircle(cx: Int, cy: Int, radius: Int, color: Rgb) {
            let r2 = radius * radius
            for dy in (-radius)...radius {
                for dx in (-radius)...radius where dx * dx + dy * dy <= r2 {
                    setPixel(x: cx + dx, y: cy + dy, color: color)
                }
            }
        }

        @_optimize(speed)
        func blitRows(from source: PixelCanvas, srcY: Int, dstY: Int, rowCount: Int) {
            let count = min(rowCount, min(source.height - srcY, height - dstY))
            guard count > 0 else { return }
            let byteCount = count * width * 4
            let srcStart = srcY * source.width * 4
            let dstStart = dstY * width * 4
            rgba.replaceSubrange(dstStart..<(dstStart + byteCount), with: source.rgba[srcStart..<(srcStart + byteCount)])
        }

        @_optimize(speed)
        func blitRect(from source: PixelCanvas, srcX: Int, srcY: Int, dstX: Int, dstY: Int, w: Int, h: Int) {
            for dy in 0..<h {
                let sy = srcY + dy
                let ty = dstY + dy
                guard sy >= 0, sy < source.height, ty >= 0, ty < height else { continue }
                for dx in 0..<w {
                    let sx = srcX + dx
                    let tx = dstX + dx
                    guard sx >= 0, sx < source.width, tx >= 0, tx < width else { continue }
                    let si = (sy * source.width + sx) * 4
                    let ti = (ty * width + tx) * 4
                    rgba[ti] = source.rgba[si]
                    rgba[ti + 1] = source.rgba[si + 1]
                    rgba[ti + 2] = source.rgba[si + 2]
                    rgba[ti + 3] = 255
                }
            }
        }

        func sliceRows(startY: Int, rowCount: Int) -> PixelCanvas {
            let out = PixelCanvas(width: width, height: rowCount, background: Rgb(r: 0, g: 0, b: 0))
            out.blitRows(from: self, srcY: startY, dstY: 0, rowCount: rowCount)
            return out
        }

        func toPixelBuffer() -> ScrollingCapturePixelBuffer {
            ScrollingCapturePixelBuffer(width: width, height: height, rgba: rgba)
        }
    }

    private enum ContentKind: Int, CustomStringConvertible {
        case articleLight = 0
        case articleDark = 1
        case uniformTable = 2
        case sparseChat = 3
        case codeDark = 4
        case articleWithBlank = 5

        var description: String {
            switch self {
            case .articleLight: "articleLight"
            case .articleDark: "articleDark"
            case .uniformTable: "uniformTable"
            case .sparseChat: "sparseChat"
            case .codeDark: "codeDark"
            case .articleWithBlank: "articleWithBlank"
            }
        }
    }

    private enum ChromeKind: Int, CustomStringConvertible {
        case none = 0
        case fixedHeader = 1
        case fixedFooter = 2
        case headerAndFooter = 3
        case delayedStickyHeader = 4
        case shrinkingHeader = 5
        case fixedSidebar = 6
        case animatedRegion = 7

        var description: String {
            switch self {
            case .none: "none"
            case .fixedHeader: "fixedHeader"
            case .fixedFooter: "fixedFooter"
            case .headerAndFooter: "headerAndFooter"
            case .delayedStickyHeader: "delayedStickyHeader"
            case .shrinkingHeader: "shrinkingHeader"
            case .fixedSidebar: "fixedSidebar"
            case .animatedRegion: "animatedRegion"
            }
        }
    }

    private struct SyntheticPage {
        let seed: UInt64
        let width: Int
        let viewHeight: Int
        let maxOffset: Int
        var maxOutputHeight: Int
        let contentKind: ContentKind
        let chromeKind: ChromeKind
        let page: PixelCanvas
        let header: PixelCanvas?
        let shortHeader: PixelCanvas?
        let footer: PixelCanvas?
        let sidebar: PixelCanvas?
        let thresholdOffset: Int
        let animRect: PixelRect?
        let compareStartX: Int

        var summary: String {
            "w=\(width) vh=\(viewHeight) pageH=\(page.height) maxOut=\(maxOutputHeight) content=\(contentKind) chrome=\(chromeKind)"
        }

        @_optimize(speed)
        func renderViewport(offset: Int, frameIndex: Int) -> ScrollingCapturePixelBuffer {
            let clamped = max(0, min(maxOffset, offset))
            let frame = page.sliceRows(startY: clamped, rowCount: viewHeight)
            switch chromeKind {
            case .none:
                break
            case .fixedHeader:
                if let header {
                    frame.blitRows(from: header, srcY: 0, dstY: 0, rowCount: header.height)
                }
            case .fixedFooter:
                if let footer {
                    frame.blitRows(from: footer, srcY: 0, dstY: viewHeight - footer.height, rowCount: footer.height)
                }
            case .headerAndFooter:
                if let header {
                    frame.blitRows(from: header, srcY: 0, dstY: 0, rowCount: header.height)
                }
                if let footer {
                    frame.blitRows(from: footer, srcY: 0, dstY: viewHeight - footer.height, rowCount: footer.height)
                }
            case .delayedStickyHeader:
                if clamped >= thresholdOffset, let header {
                    frame.blitRows(from: header, srcY: 0, dstY: 0, rowCount: header.height)
                }
            case .shrinkingHeader:
                if let active = (clamped >= thresholdOffset ? shortHeader : header) {
                    frame.blitRows(from: active, srcY: 0, dstY: 0, rowCount: active.height)
                }
            case .fixedSidebar:
                if let sidebar {
                    frame.blitRect(from: sidebar, srcX: 0, srcY: 0, dstX: 0, dstY: 0, w: sidebar.width, h: viewHeight)
                }
            case .animatedRegion:
                if let rect = animRect {
                    var rng = PBTSplitMix64(seed: UInt64(frameIndex * 1009 + 77) ^ seed)
                    let boxColor = Rgb(r: rng.nextByte(30, 240), g: rng.nextByte(30, 240), b: rng.nextByte(30, 240))
                    let stripeColor = Rgb(r: rng.nextByte(30, 240), g: rng.nextByte(30, 240), b: rng.nextByte(30, 240))
                    for py in rect.y..<(rect.y + rect.height) {
                        let vy = py - clamped
                        guard vy >= 0, vy < viewHeight else { continue }
                        for px in rect.x..<(rect.x + rect.width) {
                            let stripe = ((px + py + frameIndex * 7) % 12) < 6
                            frame.setPixel(x: px, y: vy, color: stripe ? boxColor : stripeColor)
                        }
                    }
                }
            }
            return frame.toPixelBuffer()
        }

        func expectedCanvas(height targetHeight: Int) -> PixelCanvas {
            let clamped = min(targetHeight, page.height)
            let expected = page.sliceRows(startY: 0, rowCount: clamped)
            switch chromeKind {
            case .fixedHeader, .shrinkingHeader:
                if let header {
                    expected.blitRows(from: header, srcY: 0, dstY: 0, rowCount: min(header.height, clamped))
                }
            case .fixedFooter:
                if let footer, clamped >= footer.height {
                    expected.blitRows(from: footer, srcY: 0, dstY: clamped - footer.height, rowCount: footer.height)
                }
            case .headerAndFooter:
                if let header {
                    expected.blitRows(from: header, srcY: 0, dstY: 0, rowCount: min(header.height, clamped))
                }
                if let footer, clamped >= footer.height {
                    expected.blitRows(from: footer, srcY: 0, dstY: clamped - footer.height, rowCount: footer.height)
                }
            case .none, .delayedStickyHeader, .fixedSidebar, .animatedRegion:
                break
            }
            return expected
        }
    }

    @_optimize(speed)
    private static func buildArticleCanvas(width: Int, height: Int, seed: UInt64, darkTheme: Bool, leftMargin: Int = 8) -> PixelCanvas {
        var rng = PBTSplitMix64(seed: seed)
        let bg = darkTheme ? Rgb(r: 22, g: 24, b: 30) : Rgb(r: 248, g: 249, b: 251)
        let cardBg = darkTheme ? Rgb(r: 32, g: 36, b: 46) : Rgb(r: 236, g: 240, b: 246)
        let divider = darkTheme ? Rgb(r: 54, g: 60, b: 74) : Rgb(r: 212, g: 218, b: 228)
        let canvas = PixelCanvas(width: width, height: height, background: bg)

        var y = 6
        var blockIndex = 0
        let contentWidth = max(24, width - leftMargin - 8)
        while y < height - 6 {
            let kind = rng.nextInt(10)
            if kind == 0 && y + 48 < height {
                let h = rng.nextRange(34, 56)
                let cardX = leftMargin + rng.nextRange(0, max(1, contentWidth / 6))
                let cardW = max(24, contentWidth - (cardX - leftMargin) - rng.nextRange(0, min(12, max(1, contentWidth / 6))))
                let phase = rng.nextInt(500)
                let baseR = darkTheme ? rng.nextRange(40, 130) : rng.nextRange(70, 190)
                let baseG = darkTheme ? rng.nextRange(50, 150) : rng.nextRange(80, 200)
                let baseB = darkTheme ? rng.nextRange(70, 180) : rng.nextRange(90, 215)
                var py = 0
                while py < h && y + py < height {
                    for px in 0..<cardW {
                        let r = UInt8((baseR + px * 3 + py * 2 + phase) % 256)
                        let g = UInt8((baseG + py * 5 + (px ^ py) + phase) % 256)
                        let b = UInt8((baseB + px * 2 + py * 4 + phase) % 256)
                        canvas.setPixel(x: cardX + px, y: y + py, color: Rgb(r: r, g: g, b: b))
                    }
                    py += 1
                }
                y += h + rng.nextRange(8, 14)
            } else if kind == 1 && y + 26 < height {
                let accent = darkTheme
                    ? Rgb(r: rng.nextByte(110, 230), g: rng.nextByte(130, 240), b: rng.nextByte(180, 255))
                    : Rgb(r: rng.nextByte(20, 110), g: rng.nextByte(50, 140), b: rng.nextByte(130, 220))
                canvas.fillRect(x: leftMargin, y: y, w: 4, h: 12, color: accent)
                let minHeading = min(max(16, contentWidth / 3), max(17, contentWidth - 4))
                let maxHeading = max(minHeading + 1, contentWidth - 4)
                let headingW = rng.nextRange(minHeading, maxHeading)
                let headingInk = darkTheme ? Rgb(r: 232, g: 236, b: 244) : Rgb(r: 24, g: 28, b: 36)
                canvas.drawTextLine(x: leftMargin + 8, y: y + 2, width: max(8, headingW - 8), height: 8, ink: headingInk, seedPhase: blockIndex * 13 + rng.nextInt(97))
                canvas.fillRect(x: leftMargin, y: y + 16, w: contentWidth, h: 1, color: divider)
                y += 22
            } else if kind == 2 && y + 30 < height {
                let h = rng.nextRange(22, 34)
                canvas.fillRect(x: leftMargin, y: y, w: contentWidth, h: h, color: cardBg)
                canvas.fillRect(x: leftMargin, y: y, w: 3, h: h, color: darkTheme ? Rgb(r: 120, g: 170, b: 255) : Rgb(r: 48, g: 108, b: 210))
                let ink = darkTheme
                    ? Rgb(r: rng.nextByte(175, 225), g: rng.nextByte(180, 230), b: rng.nextByte(190, 240))
                    : Rgb(r: rng.nextByte(40, 85), g: rng.nextByte(45, 90), b: rng.nextByte(55, 105))
                let w1 = max(14, contentWidth - 18 - rng.nextInt(max(1, min(20, contentWidth / 3))))
                let p1 = rng.nextInt(300)
                canvas.drawTextLine(x: leftMargin + 8, y: y + 5, width: w1, height: 5, ink: ink, seedPhase: p1)
                let w2 = max(12, contentWidth - 24 - rng.nextInt(max(1, min(26, contentWidth / 3))))
                let p2 = rng.nextInt(300)
                canvas.drawTextLine(x: leftMargin + 8, y: y + 14, width: w2, height: 5, ink: ink, seedPhase: p2)
                y += h + 7
            } else {
                let lineH = rng.nextRange(5, 8)
                let indent = rng.nextInt(5) == 0 ? 10 : 0
                let maxW = max(16, contentWidth - indent)
                let lineW = rng.nextRange(max(12, maxW / 3), maxW + 1)
                let ink = darkTheme
                    ? Rgb(r: rng.nextByte(180, 235), g: rng.nextByte(185, 238), b: rng.nextByte(195, 245))
                    : Rgb(r: rng.nextByte(25, 95), g: rng.nextByte(28, 98), b: rng.nextByte(35, 108))
                canvas.drawTextLine(x: leftMargin + indent, y: y, width: lineW, height: lineH, ink: ink, seedPhase: blockIndex * 17 + rng.nextInt(251))
                y += lineH + rng.nextRange(5, 10)
            }
            blockIndex += 1
        }
        return canvas
    }

    private static func buildHeaderCanvas(width: Int, height: Int, seed: UInt64) -> PixelCanvas {
        var rng = PBTSplitMix64(seed: seed)
        let header = PixelCanvas(width: width, height: height, background: Rgb(r: 24, g: 28, b: 38))
        header.drawCircle(cx: 14, cy: height / 2, radius: min(6, max(2, height / 4)), color: Rgb(r: 76, g: 154, b: 255))
        header.drawTextLine(x: 26, y: height / 2 - 3, width: min(38, max(16, width - 86)), height: 6, ink: Rgb(r: 236, g: 240, b: 248), seedPhase: rng.nextInt(100))
        header.fillRect(x: width - 54, y: height / 2 - 5, w: 28, h: 10, color: Rgb(r: 44, g: 52, b: 68))
        header.drawTextLine(x: width - 50, y: height / 2 - 2, width: 20, height: 4, ink: Rgb(r: 170, g: 182, b: 200), seedPhase: rng.nextInt(100))
        header.fillRect(x: width - 20, y: height / 2 - 5, w: 12, h: 10, color: Rgb(r: 62, g: 128, b: 240))
        header.fillRect(x: 0, y: height - 2, w: width, h: 2, color: Rgb(r: 66, g: 76, b: 98))
        return header
    }

    private static func buildFooterCanvas(width: Int, height: Int, darkTheme: Bool) -> PixelCanvas {
        let bg = darkTheme ? Rgb(r: 28, g: 32, b: 42) : Rgb(r: 238, g: 241, b: 246)
        let border = darkTheme ? Rgb(r: 64, g: 72, b: 90) : Rgb(r: 192, g: 199, b: 212)
        let fieldBg = darkTheme ? Rgb(r: 18, g: 20, b: 28) : Rgb(r: 255, g: 255, b: 255)
        let placeholder = darkTheme ? Rgb(r: 118, g: 128, b: 148) : Rgb(r: 142, g: 150, b: 165)
        let bar = PixelCanvas(width: width, height: height, background: bg)
        bar.fillRect(x: 0, y: 0, w: width, h: 2, color: border)
        bar.fillRect(x: 8, y: 7, w: width - 46, h: height - 14, color: border)
        bar.fillRect(x: 9, y: 8, w: width - 48, h: height - 16, color: fieldBg)
        bar.drawTextLine(x: 14, y: height / 2 - 2, width: max(20, width - 76), height: 4, ink: placeholder, seedPhase: 42)
        bar.fillRect(x: width - 32, y: 8, w: 24, h: height - 16, color: Rgb(r: 48, g: 124, b: 246))
        bar.drawTextLine(x: width - 27, y: height / 2 - 2, width: 14, height: 4, ink: Rgb(r: 245, g: 248, b: 255), seedPhase: 7)
        return bar
    }

    private static func buildSidebarCanvas(width: Int, height: Int, darkTheme: Bool, seed: UInt64) -> PixelCanvas {
        var rng = PBTSplitMix64(seed: seed)
        let bg = darkTheme ? Rgb(r: 26, g: 30, b: 40) : Rgb(r: 232, g: 236, b: 244)
        let border = darkTheme ? Rgb(r: 56, g: 64, b: 80) : Rgb(r: 196, g: 204, b: 218)
        let sidebar = PixelCanvas(width: width, height: height, background: bg)
        sidebar.fillRect(x: width - 2, y: 0, w: 2, h: height, color: border)

        var y = 10
        var item = 0
        while y + 18 < height {
            let iconColor = Rgb(r: rng.nextByte(60, 210), g: rng.nextByte(80, 220), b: rng.nextByte(100, 240))
            if width <= 36 {
                sidebar.fillRect(x: 6, y: y, w: max(8, width - 14), h: 12, color: iconColor)
            } else {
                if item == 2 {
                    sidebar.fillRect(x: 4, y: y - 2, w: width - 10, h: 16, color: darkTheme ? Rgb(r: 45, g: 58, b: 86) : Rgb(r: 208, g: 222, b: 246))
                }
                sidebar.drawCircle(cx: 12, cy: y + 6, radius: 4, color: iconColor)
                let labelInk = darkTheme ? Rgb(r: 205, g: 214, b: 228) : Rgb(r: 42, g: 50, b: 66)
                let labelW = max(10, width - 38 - rng.nextInt(max(1, min(14, width - 40))))
                sidebar.drawTextLine(x: 20, y: y + 3, width: labelW, height: 5, ink: labelInk, seedPhase: item * 23 + rng.nextInt(40))
                sidebar.fillRect(x: width - 14, y: y + 3, w: 8, h: 6, color: darkTheme ? Rgb(r: 70, g: 80, b: 102) : Rgb(r: 186, g: 196, b: 214))
            }
            y += 22
            item += 1
        }
        return sidebar
    }

    @_optimize(speed)
    private static func buildUniformTableCanvas(width: Int, height: Int, rowHeight: Int, seed: UInt64) -> PixelCanvas {
        var rng = PBTSplitMix64(seed: seed)
        let page = PixelCanvas(width: width, height: height, background: Rgb(r: 250, g: 251, b: 253))
        let evenBg = Rgb(r: 250, g: 251, b: 253)
        let oddBg = Rgb(r: 242, g: 245, b: 250)
        let grid = Rgb(r: 216, g: 222, b: 232)
        let textInk = Rgb(r: 42, g: 48, b: 62)
        let col1 = 36
        let col2 = min(width - 40, 96)
        let col3 = min(width - 20, col2 + 28)

        var rowIdx = 0
        while rowIdx * rowHeight < height {
            let y = rowIdx * rowHeight
            let h = min(rowHeight, height - y)
            page.fillRect(x: 0, y: y, w: width, h: h, color: (rowIdx % 2 == 0) ? evenBg : oddBg)
            page.fillRect(x: 0, y: y + h - 1, w: width, h: 1, color: grid)
            page.fillRect(x: col1, y: y, w: 1, h: h, color: grid)
            page.fillRect(x: col2, y: y, w: 1, h: h, color: grid)
            page.fillRect(x: col3, y: y, w: 1, h: h, color: grid)

            if h >= 12 {
                page.fillRect(x: 6, y: y + 7, w: 16, h: 6, color: Rgb(r: 90, g: 100, b: 120))
                for bit in 0..<6 where ((rowIdx >> bit) & 1) != 0 {
                    page.fillRect(x: 23 + bit * 2, y: y + 7, w: 2, h: 6, color: Rgb(r: 42, g: 68, b: 128))
                }
                let midW = max(12, col2 - col1 - 18)
                page.drawTextLine(x: col1 + 5, y: y + 7, width: midW, height: 6, ink: textInk, seedPhase: 100)
                let tailW = rng.nextRange(6, 12)
                page.drawTextLine(x: col1 + 6 + midW, y: y + 7, width: tailW, height: 6, ink: textInk, seedPhase: rowIdx * 29 + rng.nextInt(113))
                let statusKind = (rowIdx % 7 == 0) ? 1 : ((rowIdx % 11 == 0) ? 2 : 0)
                let pillColor: Rgb = switch statusKind {
                case 0: Rgb(r: 62, g: 152, b: 104)
                case 1: Rgb(r: 218, g: 152, b: 46)
                default: Rgb(r: 204, g: 78, b: 82)
                }
                page.fillRect(x: col2 + 5, y: y + 7, w: 16, h: 6, color: pillColor)
                let numW = rng.nextRange(6, 14)
                page.drawTextLine(x: col3 + 4, y: y + 7, width: numW, height: 6, ink: Rgb(r: 55, g: 65, b: 85), seedPhase: rowIdx * 37 + rng.nextInt(89))
            }
            rowIdx += 1
        }
        return page
    }

    @_optimize(speed)
    private static func buildSparseChatCanvas(width: Int, height: Int, seed: UInt64, darkTheme: Bool) -> PixelCanvas {
        var rng = PBTSplitMix64(seed: seed)
        let bg = darkTheme ? Rgb(r: 20, g: 22, b: 28) : Rgb(r: 245, g: 247, b: 250)
        let incomingBg = darkTheme ? Rgb(r: 40, g: 44, b: 56) : Rgb(r: 228, g: 232, b: 240)
        let outgoingBg = darkTheme ? Rgb(r: 36, g: 92, b: 180) : Rgb(r: 56, g: 132, b: 246)
        let incomingInk = darkTheme ? Rgb(r: 224, g: 230, b: 240) : Rgb(r: 34, g: 40, b: 52)
        let outgoingInk = Rgb(r: 244, g: 248, b: 255)
        let page = PixelCanvas(width: width, height: height, background: bg)

        var y = 14
        var msg = 0
        while y + 30 < height {
            let outgoing = (msg % 3 == 1) || (rng.nextInt(2) == 1)
            let lines = rng.nextRange(1, 4)
            let bubbleW = rng.nextRange(40, max(44, min(96, width - 34)))
            let bubbleH = 8 + lines * 8
            let bubbleX = outgoing ? (width - 10 - bubbleW) : 24
            if !outgoing {
                let avatar = Rgb(r: rng.nextByte(70, 210), g: rng.nextByte(70, 210), b: rng.nextByte(90, 220))
                page.drawCircle(cx: 12, cy: y + 8, radius: 6, color: avatar)
            }
            page.fillRect(x: bubbleX, y: y, w: bubbleW, h: bubbleH, color: outgoing ? outgoingBg : incomingBg)
            for l in 0..<lines {
                let lw = max(14, bubbleW - 12 - rng.nextInt(max(1, bubbleW / 4)))
                page.drawTextLine(
                    x: bubbleX + 6,
                    y: y + 5 + l * 8,
                    width: lw,
                    height: 4,
                    ink: outgoing ? outgoingInk : incomingInk,
                    seedPhase: msg * 31 + l * 17 + rng.nextInt(97)
                )
            }
            y += bubbleH + rng.nextRange(18, 32)
            msg += 1
        }
        return page
    }

    @_optimize(speed)
    private static func buildCodeCanvas(width: Int, height: Int, seed: UInt64) -> PixelCanvas {
        var rng = PBTSplitMix64(seed: seed)
        let bg = Rgb(r: 24, g: 26, b: 34)
        let gutterBg = Rgb(r: 30, g: 33, b: 43)
        let gutterBorder = Rgb(r: 50, g: 56, b: 70)
        let gutterW = 26
        let page = PixelCanvas(width: width, height: height, background: bg)
        page.fillRect(x: 0, y: 0, w: gutterW, h: height, color: gutterBg)
        page.fillRect(x: gutterW, y: 0, w: 1, h: height, color: gutterBorder)

        let palette: [Rgb] = [
            Rgb(r: 198, g: 120, b: 221),
            Rgb(r: 97, g: 175, b: 239),
            Rgb(r: 152, g: 195, b: 121),
            Rgb(r: 229, g: 192, b: 123),
            Rgb(r: 171, g: 178, b: 191),
            Rgb(r: 102, g: 112, b: 130)
        ]

        let lineH = 14
        var line = 0
        while line * lineH < height - 4 {
            let y = line * lineH + 3
            for bit in 0..<7 where (((line + 1) >> bit) & 1) != 0 {
                page.fillRect(x: 4 + bit * 3, y: y + 1, w: 2, h: 6, color: Rgb(r: 118, g: 128, b: 150))
            }
            if line % 9 != 8 {
                let indent = rng.nextInt(4) * 8
                var x = gutterW + 6 + indent
                let tokens = rng.nextRange(2, 6)
                for t in 0..<tokens {
                    guard x + 10 < width - 6 else { break }
                    let tokenW = rng.nextRange(8, min(34, width - 6 - x + 1))
                    let color = palette[rng.nextInt(palette.count)]
                    page.drawTextLine(x: x, y: y + 1, width: tokenW, height: 6, ink: color, seedPhase: line * 41 + t * 13 + rng.nextInt(61))
                    x += tokenW + 5
                }
            }
            line += 1
        }
        return page
    }

    private static func generateSyntheticPage(seed: UInt64, rng: inout PBTSplitMix64) -> SyntheticPage {
        let widths = [128, 160, 192]
        let viewHeights = [200, 240, 280]
        let width = widths[rng.nextInt(widths.count)]
        let viewHeight = viewHeights[rng.nextInt(viewHeights.count)]
        let maxOffset = rng.nextRange(viewHeight * 2, viewHeight * 4)
        let pageHeight = maxOffset + viewHeight

        let chromeKind = ChromeKind(rawValue: rng.nextInt(8))!
        let contentKind: ContentKind
        if chromeKind == .fixedSidebar {
            contentKind = rng.nextBool() ? .articleLight : .articleDark
        } else {
            contentKind = ContentKind(rawValue: rng.nextInt(6))!
        }

        let darkTheme = (contentKind == .articleDark || contentKind == .codeDark)
        var header: PixelCanvas?
        var shortHeader: PixelCanvas?
        var footer: PixelCanvas?
        var sidebar: PixelCanvas?
        var thresholdOffset = 0
        var animRect: PixelRect?
        var compareStartX = 0

        let leftMargin: Int
        if chromeKind == .fixedSidebar {
            let sw = rng.nextRange(24, width / 2 + 1)
            sidebar = buildSidebarCanvas(width: sw, height: viewHeight, darkTheme: rng.nextBool(), seed: seed &+ 11)
            compareStartX = sw
            leftMargin = sw + 6
        } else {
            leftMargin = 8
        }

        let page: PixelCanvas
        switch contentKind {
        case .articleLight:
            page = buildArticleCanvas(width: width, height: pageHeight, seed: seed &+ 101, darkTheme: false, leftMargin: leftMargin)
        case .articleDark:
            page = buildArticleCanvas(width: width, height: pageHeight, seed: seed &+ 101, darkTheme: true, leftMargin: leftMargin)
        case .uniformTable:
            page = buildUniformTableCanvas(width: width, height: pageHeight, rowHeight: rng.nextRange(20, 26), seed: seed &+ 101)
        case .sparseChat:
            page = buildSparseChatCanvas(width: width, height: pageHeight, seed: seed &+ 101, darkTheme: rng.nextBool())
        case .codeDark:
            page = buildCodeCanvas(width: width, height: pageHeight, seed: seed &+ 101)
        case .articleWithBlank:
            let p = buildArticleCanvas(width: width, height: pageHeight, seed: seed &+ 101, darkTheme: false, leftMargin: leftMargin)
            let blankH = rng.nextRange(viewHeight / 3, viewHeight / 2)
            let blankStart = rng.nextRange(viewHeight / 2, max(viewHeight / 2 + 1, maxOffset - blankH))
            p.fillRect(x: 0, y: blankStart, w: width, h: blankH, color: Rgb(r: 248, g: 249, b: 251))
            page = p
        }

        switch chromeKind {
        case .none, .fixedSidebar:
            break
        case .fixedHeader:
            let hh = rng.nextRange(24, min(46, viewHeight / 5))
            header = buildHeaderCanvas(width: width, height: hh, seed: seed &+ 202)
        case .fixedFooter:
            let fh = rng.nextRange(24, min(42, viewHeight / 5))
            footer = buildFooterCanvas(width: width, height: fh, darkTheme: darkTheme)
        case .headerAndFooter:
            let hh = rng.nextRange(24, 34)
            let fh = rng.nextRange(24, 34)
            header = buildHeaderCanvas(width: width, height: hh, seed: seed &+ 202)
            footer = buildFooterCanvas(width: width, height: fh, darkTheme: darkTheme)
        case .delayedStickyHeader:
            let hh = rng.nextRange(24, 32)
            thresholdOffset = rng.nextRange(40, 100)
            let nav = buildHeaderCanvas(width: width, height: hh, seed: seed &+ 202)
            page.blitRows(from: nav, srcY: 0, dstY: thresholdOffset, rowCount: hh)
            header = nav
        case .shrinkingHeader:
            let tallH = rng.nextRange(40, 48)
            let shortH = rng.nextRange(20, 26)
            thresholdOffset = rng.nextRange(30, 75)
            header = buildHeaderCanvas(width: width, height: tallH, seed: seed &+ 202)
            shortHeader = buildHeaderCanvas(width: width, height: shortH, seed: seed &+ 303)
        case .animatedRegion:
            let aw = min(44, width / 3)
            let ah = min(56, viewHeight / 4)
            let ax = width - aw - 8
            let ay = rng.nextRange(viewHeight / 2, max(viewHeight / 2 + 1, maxOffset))
            animRect = PixelRect(x: ax, y: ay, width: aw, height: ah)
        }

        let useTightLimit = rng.nextInt(4) == 0
        let maxOutputHeight = useTightLimit
            ? viewHeight + rng.nextRange(160, max(161, maxOffset - 40))
            : ScrollingCapturePolicy.maxOutputHeight

        return SyntheticPage(
            seed: seed,
            width: width,
            viewHeight: viewHeight,
            maxOffset: maxOffset,
            maxOutputHeight: maxOutputHeight,
            contentKind: contentKind,
            chromeKind: chromeKind,
            page: page,
            header: header,
            shortHeader: shortHeader,
            footer: footer,
            sidebar: sidebar,
            thresholdOffset: thresholdOffset,
            animRect: animRect,
            compareStartX: compareStartX
        )
    }

    private enum StitchCommand: CustomStringConvertible {
        case feedOffset(Int)
        case samplePreview

        var description: String {
            switch self {
            case let .feedOffset(offset): "feed(offset=\(offset))"
            case .samplePreview: "preview()"
            }
        }
    }

    private static func generateScrollTrace(
        page: SyntheticPage,
        allowJumps: Bool,
        rng: inout PBTSplitMix64
    ) -> [StitchCommand] {
        var commands: [StitchCommand] = [.feedOffset(0)]
        var currentOffset = 0
        var anchorEstimate = 0
        let safeMaxStep = max(16, (page.viewHeight - (page.header?.height ?? 0) - (page.footer?.height ?? 0)) * 45 / 100)
        let steps = rng.nextRange(24, 40)

        for _ in 0..<steps {
            let roll = rng.nextInt(20)
            if roll == 0 {
                commands.append(.samplePreview)
                continue
            }

            if roll <= 2 {
                // 停在原地（测试重复帧或纯动画帧）
                commands.append(.feedOffset(currentOffset))
            } else if roll <= 5 {
                // 触控板微滚 1..5px
                currentOffset = min(page.maxOffset, currentOffset + rng.nextRange(1, 6))
                commands.append(.feedOffset(currentOffset))
                if currentOffset <= anchorEstimate + safeMaxStep {
                    anchorEstimate = max(anchorEstimate, currentOffset)
                }
            } else if roll <= 11 {
                // 正常向下推进
                let delta = rng.nextRange(8, safeMaxStep + 1)
                currentOffset = min(page.maxOffset, currentOffset + delta)
                commands.append(.feedOffset(currentOffset))
                if currentOffset <= anchorEstimate + safeMaxStep {
                    anchorEstimate = max(anchorEstimate, currentOffset)
                }
            } else if roll <= 14 {
                // 向上回滚（allowJumps=false 时保持安全重叠步长；allowJumps=true 时允许跨越大段回滚）
                let maxUp = allowJumps ? max(11, page.viewHeight * 70 / 100) : safeMaxStep
                let delta = rng.nextRange(10, max(11, maxUp + 1))
                currentOffset = max(0, currentOffset - delta)
                commands.append(.feedOffset(currentOffset))
            } else if roll <= 16 && allowJumps {
                // 故意跳屏制造缺口（超过 1.1x 视口）
                let jump = rng.nextRange(page.viewHeight + 20, page.viewHeight * 15 / 10 + 30)
                currentOffset = min(page.maxOffset, max(currentOffset, anchorEstimate) + jump)
                commands.append(.feedOffset(currentOffset))
            } else {
                // 回到锚点附近（修复缺口或从高位回落）
                let delta = rng.nextRange(-24, safeMaxStep + 1)
                currentOffset = max(0, min(page.maxOffset, anchorEstimate + delta))
                commands.append(.feedOffset(currentOffset))
                if currentOffset > anchorEstimate {
                    anchorEstimate = currentOffset
                }
            }
        }
        return commands
    }

    private enum NoJumpExpectation {
        /// 允许跳屏：仅校验像素与状态契约，不限制缺口/进度。
        case jumpsAllowed
        /// 纯安全重叠：不得残留缺口、不得丢进度、不得触发缺口。
        case strict
        /// 已知保守缺口名单：允许途中触发缺口，但必须自愈、终态无缺口、零错拼且不丢进度。
        case knownConservativeGap
        /// 已知局部动画停滞名单：必须零错拼，允许停滞或报缺口。
        case knownAnimatedStall
    }

    private struct StitchEvalResult {
        let failure: String?
        let digest: UInt64
    }

    private static func evaluateStitchTrace(
        page: SyntheticPage,
        commands: [StitchCommand],
        expectation: NoJumpExpectation,
        checkKnownStillReproduces: Bool = false
    ) -> StitchEvalResult {
        let acc = ScrollingCaptureAccumulator(
            width: page.width,
            height: page.viewHeight,
            maxOutputHeight: page.maxOutputHeight
        )
        var trace: [String] = []
        var frameIndex = 0
        var atLimit = false
        var digest: UInt64 = 14695981039346656037
        var sawCoverageGap = false
        var maxVisitedOffset = 0

        func mix(_ value: Int) {
            digest ^= UInt64(bitPattern: Int64(value))
            digest &*= 1099511628211
        }

        func fail(_ reason: String) -> StitchEvalResult {
            StitchEvalResult(
                failure: "[\(page.summary)]\n\(reason)\nTrace:\n" + trace.joined(separator: "\n"),
                digest: digest
            )
        }

        for (stepIdx, cmd) in commands.enumerated() {
            switch cmd {
            case .samplePreview:
                let preview = acc.preview()
                if acc.stripCount == 0 {
                    if preview != nil {
                        return fail("步 #\(stepIdx): 尚未收到任何帧时 preview() 应返回 nil")
                    }
                } else {
                    guard let preview else {
                        return fail("步 #\(stepIdx): 已接收 \(acc.stripCount) 段但 preview() 返回 nil")
                    }
                    if preview.width <= 0 || preview.height <= 0 || preview.width > page.width {
                        return fail("步 #\(stepIdx): preview 尺寸非法 \(preview.width)x\(preview.height)")
                    }
                }
                trace.append("  #\(stepIdx): preview() ok (h=\(acc.estimatedHeight))")

            case let .feedOffset(offset):
                let prevHeight = acc.estimatedHeight
                let prevStrips = acc.stripCount
                let prevGap = acc.hasCoverageGap
                let wasAtLimit = atLimit
                let anchorBefore = prevStrips > 0 ? prevHeight - page.viewHeight : -1

                let frame = page.renderViewport(offset: offset, frameIndex: frameIndex)
                frameIndex += 1
                let step = acc.accept(frame)
                if step == .limit { atLimit = true }
                if step == .coverageGap || acc.hasCoverageGap { sawCoverageGap = true }
                maxVisitedOffset = max(maxVisitedOffset, offset)

                let stepCode: Int = switch step {
                case .waiting: 0
                case .kept: 1
                case .coverageGap: 2
                case .gapCleared: 3
                case .limit: 4
                }
                mix(stepCode)
                mix(acc.estimatedHeight)
                mix(acc.stripCount)
                mix(acc.hasCoverageGap ? 1 : 0)

                trace.append(
                    "  #\(stepIdx): feed(offset=\(offset)) -> \(step) | h:\(prevHeight)->\(acc.estimatedHeight), strips:\(prevStrips)->\(acc.stripCount), gap:\(prevGap)->\(acc.hasCoverageGap), trunc=\(acc.truncated)"
                )

                // 不变量 1：高度单调且不越界
                if acc.estimatedHeight < prevHeight {
                    return fail("步 #\(stepIdx): estimatedHeight 倒退 \(prevHeight)->\(acc.estimatedHeight)")
                }
                if acc.estimatedHeight > page.maxOutputHeight {
                    return fail("步 #\(stepIdx): estimatedHeight=\(acc.estimatedHeight) 超过 maxOutputHeight=\(page.maxOutputHeight)")
                }
                if acc.stripCount < prevStrips {
                    return fail("步 #\(stepIdx): stripCount 倒退 \(prevStrips)->\(acc.stripCount)")
                }

                // 不变量 2：到达上限后彻底停滞
                if wasAtLimit {
                    if step != .waiting || acc.estimatedHeight != prevHeight || acc.stripCount != prevStrips || acc.hasCoverageGap != prevGap {
                        return fail("步 #\(stepIdx): 达到 limit 后状态继续变动 step=\(step)")
                    }
                    continue
                }

                // 不变量 3：返回码与状态转移严格一致
                switch step {
                case .kept:
                    if acc.estimatedHeight <= prevHeight || acc.stripCount != prevStrips + 1 || acc.hasCoverageGap {
                        return fail("步 #\(stepIdx): 返回 .kept 但高度/段数/缺口状态违背契约")
                    }
                case .limit:
                    let hitHeight = acc.estimatedHeight >= page.maxOutputHeight
                    let hitStrips = acc.stripCount >= ScrollingCapturePolicy.maxStrips
                    if (!hitHeight && !hitStrips) || acc.hasCoverageGap {
                        return fail("步 #\(stepIdx): 返回 .limit 但未触及上限或仍带缺口")
                    }
                case .coverageGap:
                    if prevGap || !acc.hasCoverageGap || acc.estimatedHeight != prevHeight || acc.stripCount != prevStrips {
                        return fail("步 #\(stepIdx): 返回 .coverageGap 但状态转移违背契约")
                    }
                case .gapCleared:
                    if !prevGap || acc.hasCoverageGap || acc.estimatedHeight != prevHeight || acc.stripCount != prevStrips {
                        return fail("步 #\(stepIdx): 返回 .gapCleared 但状态转移违背契约")
                    }
                case .waiting:
                    if acc.estimatedHeight != prevHeight || acc.stripCount != prevStrips || acc.hasCoverageGap != prevGap {
                        return fail("步 #\(stepIdx): 返回 .waiting 但状态发生变动")
                    }
                }

                // 不变量 4：回滚到已覆盖区域（offset <= anchorBefore）绝不增长高度
                if prevStrips > 0 && offset <= anchorBefore && acc.estimatedHeight > prevHeight {
                    return fail("步 #\(stepIdx): offset=\(offset) <= 当前锚点 \(anchorBefore)，回滚不应增加高度 (\(prevHeight)->\(acc.estimatedHeight))")
                }
            }
        }

        // 不变量 5：终态 compose() 逐行像素与真值页面完全一致（零脏图铁律）
        guard let result = acc.compose() else {
            return fail("compose() 返回 nil，期望高度=\(acc.estimatedHeight)")
        }
        mix(result.image.height)
        mix(result.truncated ? 1 : 0)

        if result.image.height != acc.estimatedHeight {
            return fail("compose() 实际高度(\(result.image.height)) != estimatedHeight(\(acc.estimatedHeight))")
        }
        if result.stripCountUsed != acc.stripCount {
            return fail("compose() stripCountUsed(\(result.stripCountUsed)) != stripCount(\(acc.stripCount))")
        }
        if result.truncated != acc.truncated {
            return fail("compose() truncated(\(result.truncated)) != acc.truncated(\(acc.truncated))")
        }

        // 校验像素逐行匹配
        let expected = page.expectedCanvas(height: result.image.height)
        let actualRgba = result.image.rgba
        if let mismatch = firstRowMismatch(
            actual: actualRgba,
            expected: expected.rgba,
            width: page.width,
            height: result.image.height,
            compareStartX: page.compareStartX,
            ignoredMask: page.animRect
        ) {
            let sourceRow = findMatchingRow(
                actual: actualRgba,
                actualY: mismatch,
                expected: page.page.rgba,
                expectedHeight: page.page.height,
                width: page.width,
                compareStartX: page.compareStartX,
                ignoredMask: page.animRect
            )
            let detail: String
            if let sourceRow {
                let shift = sourceRow - mismatch
                detail = shift > 0 ? "跳过/漏了 \(shift) 行（对应原页 y=\(sourceRow)）" : "重复/多了 \(-shift) 行（对应原页 y=\(sourceRow)）"
            } else {
                detail = "在原页面中找不到匹配行（可能混入固定顶栏/底栏或错拼）"
            }
            return fail("终态像素校验失败（高度=\(result.image.height)）：首个不匹配行 y=\(mismatch)，\(detail)")
        }

        // 不变量 6（仅在纯安全步长模式检查）：先验终态无缺口与不丢进度，再校验途中是否触发误报缺口
        if expectation != .jumpsAllowed && !atLimit {
            let minExpected = min(
                page.maxOutputHeight,
                maxVisitedOffset + page.viewHeight - (ScrollingCapturePolicy.minimumNovelRows(viewHeight: page.viewHeight) - 1)
            )
            let hasFinalGap = acc.hasCoverageGap
            let lostProgress = result.image.height < minExpected
            switch expectation {
            case .jumpsAllowed:
                break
            case .strict:
                if hasFinalGap {
                    return fail("纯安全重叠滚动结束时仍残留未消除的 coverageGap")
                }
                if lostProgress {
                    return fail("纯安全重叠滚动中静默丢失进度：actual=\(result.image.height) < expected>=\(minExpected)")
                }
                if sawCoverageGap {
                    return fail("纯安全重叠滚动中意外触发了 coverageGap")
                }
            case .knownConservativeGap:
                if hasFinalGap {
                    return fail("已知保守缺口种子结束时未自愈，仍残留 coverageGap")
                }
                if lostProgress {
                    return fail("已知保守缺口种子丢失了进度：actual=\(result.image.height) < expected>=\(minExpected)")
                }
                if checkKnownStillReproduces && !sawCoverageGap {
                    return fail("已知保守缺口种子已不再触发 coverageGap，请从 knownConservativeGapSeeds 中移除")
                }
            case .knownAnimatedStall:
                if checkKnownStillReproduces && !sawCoverageGap && !hasFinalGap && !lostProgress {
                    return fail("已知动画停滞种子已恢复正常，请从 knownAnimatedStallSeeds 中移除")
                }
            }
        }

        return StitchEvalResult(failure: nil, digest: digest)
    }

    @_optimize(speed)
    private static func firstRowMismatch(
        actual: [UInt8],
        expected: [UInt8],
        width: Int,
        height: Int,
        compareStartX: Int,
        ignoredMask: PixelRect?
    ) -> Int? {
        for y in 0..<height {
            if !rowsEqual(actual: actual, ay: y, expected: expected, ey: y, width: width, startX: compareStartX, ignoredMask: ignoredMask) {
                return y
            }
        }
        return nil
    }

    @_optimize(speed)
    private static func findMatchingRow(
        actual: [UInt8],
        actualY: Int,
        expected: [UInt8],
        expectedHeight: Int,
        width: Int,
        compareStartX: Int,
        ignoredMask: PixelRect?
    ) -> Int? {
        for ey in 0..<expectedHeight {
            if rowsEqual(actual: actual, ay: actualY, expected: expected, ey: ey, width: width, startX: compareStartX, ignoredMask: ignoredMask) {
                return ey
            }
        }
        return nil
    }

    @_optimize(speed)
    private static func rowsEqual(
        actual: [UInt8],
        ay: Int,
        expected: [UInt8],
        ey: Int,
        width: Int,
        startX: Int,
        ignoredMask: PixelRect?
    ) -> Bool {
        let aBase = ay * width * 4
        let eBase = ey * width * 4
        for x in startX..<width {
            if let mask = ignoredMask, mask.contains(x: x, y: ay) { continue }
            let ai = aBase + x * 4
            let ei = eBase + x * 4
            if actual[ai] != expected[ei] || actual[ai + 1] != expected[ei + 1] || actual[ai + 2] != expected[ei + 2] {
                return false
            }
        }
        return true
    }

    private static func runStitcherStateMachineProperties(
        seedOverride: UInt64?,
        trials: Int,
        auditAll: Bool = false,
        strictKnown: Bool = false
    ) -> (failure: String?, digest: String, digestValue: UInt64) {
        let seeds: [UInt64] = seedOverride.map { [$0] } ?? (0..<trials).map { UInt64(0xC070_0001 + $0) }
        var combinedDigest: UInt64 = 14695981039346656037
        var auditFailures: [String] = []

        let verbose = ProcessInfo.processInfo.environment["PASTEPLUS_PBT_VERBOSE"] == "1"
        for (index, seed) in seeds.enumerated() {
            let t0 = Date().timeIntervalSinceReferenceDate
            var rng = PBTSplitMix64(seed: seed)
            let page = generateSyntheticPage(seed: seed, rng: &rng)
            // 一半试验允许跳屏+回滚混合，一半试验纯合法步长以验证防误报缺口/防静默停滞
            let allowJumps = (seed & 1) == 0
            let expectation: NoJumpExpectation = if allowJumps {
                .jumpsAllowed
            } else if strictKnown {
                .strict
            } else if knownAnimatedStallSeeds.contains(seed) {
                .knownAnimatedStall
            } else if knownConservativeGapSeeds.contains(seed) {
                .knownConservativeGap
            } else {
                .strict
            }
            let commands = generateScrollTrace(page: page, allowJumps: allowJumps, rng: &rng)
            let eval = evaluateStitchTrace(
                page: page,
                commands: commands,
                expectation: expectation,
                checkKnownStillReproduces: !auditAll && !strictKnown
            )
            if verbose {
                let ms = Int((Date().timeIntervalSinceReferenceDate - t0) * 1000)
                fputs("[stitch #\(index) seed=\(seed) \(ms)ms \(page.summary) failed=\(eval.failure != nil)]\n", stderr)
                fflush(stderr)
            }
            combinedDigest ^= eval.digest
            combinedDigest &*= 1099511628211

            if let failure = eval.failure {
                let safeMaxStep = max(16, (page.viewHeight - (page.header?.height ?? 0) - (page.footer?.height ?? 0)) * 45 / 100)
                func preservesNoJumpPrecondition(_ seq: [StitchCommand]) -> Bool {
                    if allowJumps { return true }
                    var maxAnchor = 0
                    var prev = 0
                    for c in seq {
                        guard case let .feedOffset(offset) = c else { continue }
                        if offset > maxAnchor + safeMaxStep { return false }
                        if offset < prev && (prev - offset) > safeMaxStep && (maxAnchor - offset) > safeMaxStep { return false }
                        if offset > maxAnchor { maxAnchor = offset }
                        prev = offset
                    }
                    return true
                }

                if auditAll {
                    let firstTwoLines = failure.split(separator: "\n").prefix(2).joined(separator: " | ")
                    auditFailures.append("seed=\(seed) allowJumps=\(allowJumps): \(firstTwoLines)")
                    continue
                }

                // 保留首帧 feedOffset(0)，对其余步骤做自动缩减
                let tail = Array(commands.dropFirst())
                let (minimalTail, reason) = pbtShrink(tail, initialFailure: failure, minLength: 1, maxAttempts: 48) { candidateTail in
                    let full = [.feedOffset(0)] + candidateTail
                    guard preservesNoJumpPrecondition(full) else { return nil }
                    return evaluateStitchTrace(
                        page: page,
                        commands: full,
                        expectation: expectation,
                        checkKnownStillReproduces: false
                    ).failure
                }
                let header = "[StitcherStateMachine PBT] seed=\(seed) allowJumps=\(allowJumps) 失败 (从 \(commands.count) 步缩减到 \(minimalTail.count + 1) 步):"
                return ("\(header)\n\(reason)", String(format: "%016llx", combinedDigest), combinedDigest)
            }
        }
        if !auditFailures.isEmpty {
            return ("[StitcherStateMachine PBT AUDIT] \(auditFailures.count)/\(seeds.count) failed:\n" + auditFailures.joined(separator: "\n"), String(format: "%016llx", combinedDigest), combinedDigest)
        }
        return (nil, String(format: "%016llx", combinedDigest), combinedDigest)
    }

    // MARK: - 4. Integrated Session (Accumulator + AutoScrollStateMachine) Properties

    private enum SessionAction: CustomStringConvertible {
        case toggleAutoScroll
        case pulseTick
        case manualScroll(Int)
        case jumpGap
        case recoverOverlap(Int)
        case userInterrupt

        var description: String {
            switch self {
            case .toggleAutoScroll: "toggleAutoScroll"
            case .pulseTick: "pulseTick"
            case let .manualScroll(delta): "manualScroll(\(delta))"
            case .jumpGap: "jumpGap"
            case let .recoverOverlap(delta): "recoverOverlap(\(delta))"
            case .userInterrupt: "userInterrupt"
            }
        }
    }

    /// 模拟真实会话层把 `ScrollingCaptureAccumulator` 的输出喂给 `ScrollingCaptureAutoScrollStateMachine`。
    private static func evaluateIntegratedSession(
        page: SyntheticPage,
        actions: [SessionAction]
    ) -> (failure: String?, digest: UInt64) {
        let acc = ScrollingCaptureAccumulator(
            width: page.width,
            height: page.viewHeight,
            maxOutputHeight: page.maxOutputHeight
        )
        var auto = ScrollingCaptureAutoScrollStateMachine(maxStallPulses: 3)
        var offset = 0
        var frameIndex = 0
        var trace: [String] = []
        var digest: UInt64 = 14695981039346656037

        func mix(_ value: Int) {
            digest ^= UInt64(bitPattern: Int64(value))
            digest &*= 1099511628211
        }

        func feedCurrentFrame(label: String) {
            let step = acc.accept(page.renderViewport(offset: offset, frameIndex: frameIndex))
            frameIndex += 1
            if step == .kept || step == .limit {
                auto.recordStripProgress(stripCount: acc.stripCount)
            }
            if step == .limit {
                _ = auto.recordLimitReached()
            } else if acc.hasCoverageGap {
                _ = auto.recordCoverageGap(true)
            } else if step == .gapCleared {
                _ = auto.recordCoverageGap(false)
            }
            mix(acc.estimatedHeight)
            mix(acc.stripCount)
            mix(acc.hasCoverageGap ? 1 : 0)
            mix(auto.isRunning ? 1 : 0)
            trace.append(
                "  \(label)@offset=\(offset) -> stitch=\(step), strips=\(acc.stripCount), accGap=\(acc.hasCoverageGap) | auto=\(auto.state), autoGap=\(auto.hasUnresolvedGap)"
            )
        }

        // 初始首帧
        feedCurrentFrame(label: "init")

        for (idx, action) in actions.enumerated() {
            switch action {
            case .toggleAutoScroll:
                let act = auto.toggle()
                trace.append("  #\(idx): toggleAutoScroll -> \(act) | auto=\(auto.state), autoGap=\(auto.hasUnresolvedGap)")
            case .pulseTick:
                let act = auto.recordPulseTick()
                trace.append("  #\(idx): pulseTick -> \(act) | auto=\(auto.state), stall=\(auto.stallPulseCount)")
                if act == .injectPulse {
                    let step = Int(ScrollingCaptureAutoScrollPolicy.macOSPixelStep(viewportPoints: Double(page.viewHeight)))
                    offset = min(page.maxOffset, offset + step)
                    feedCurrentFrame(label: "#\(idx).pulseFrame")
                }
            case let .manualScroll(delta):
                _ = auto.recordUserInterruption()
                offset = max(0, min(page.maxOffset, offset + delta))
                feedCurrentFrame(label: "#\(idx).manual(\(delta))")
            case .jumpGap:
                let anchor = max(0, acc.estimatedHeight - page.viewHeight)
                offset = min(page.maxOffset, anchor + page.viewHeight + 60)
                feedCurrentFrame(label: "#\(idx).jumpGap")
            case let .recoverOverlap(delta):
                let anchor = max(0, acc.estimatedHeight - page.viewHeight)
                offset = max(0, min(page.maxOffset, anchor + delta))
                feedCurrentFrame(label: "#\(idx).recover(\(delta))")
            case .userInterrupt:
                let act = auto.recordUserInterruption()
                trace.append("  #\(idx): userInterrupt -> \(act) | auto=\(auto.state)")
            }

            func fail(_ reason: String) -> (String?, UInt64) {
                ("[\(page.summary)]\n\(reason)\nTrace:\n" + trace.joined(separator: "\n"), digest)
            }

            // 联动不变量 1：拼接器有缺口时，自动滚动绝不能处于运行态
            if acc.hasCoverageGap && auto.isRunning {
                return fail("步 #\(idx): 拼接器存在 coverageGap 但自动滚动仍在运行")
            }
            // 联动不变量 2：拼接器已经没有缺口，自动滚动绝不能卡死在 pausedByGap
            if !acc.hasCoverageGap && auto.state == .pausedByGap {
                return fail("步 #\(idx): 拼接器缺口已消除(hasCoverageGap=false)，但自动滚动仍卡在 pausedByGap")
            }
            // 联动不变量 3：两端对未解决缺口的认知必须一致
            if acc.hasCoverageGap != auto.hasUnresolvedGap {
                return fail("步 #\(idx): 缺口状态脱节 acc.hasCoverageGap=\(acc.hasCoverageGap) != auto.hasUnresolvedGap=\(auto.hasUnresolvedGap)")
            }
            // 联动不变量 4：拼接器触发上限后，自动滚动绝不能继续运行
            if acc.estimatedHeight >= page.maxOutputHeight && auto.isRunning {
                return fail("步 #\(idx): 拼接器已达上限但自动滚动仍在运行")
            }
        }
        // 联动不变量 5：会话结束导出时绝不能拼出脏图
        if let result = acc.compose() {
            let expected = page.expectedCanvas(height: result.image.height)
            if let mismatch = firstRowMismatch(
                actual: result.image.rgba,
                expected: expected.rgba,
                width: page.width,
                height: result.image.height,
                compareStartX: page.compareStartX,
                ignoredMask: page.animRect
            ) {
                return ("[\(page.summary)]\n会话终态像素校验失败（高度=\(result.image.height)）：首个不匹配行 y=\(mismatch)\nTrace:\n" + trace.joined(separator: "\n"), digest)
            }
        }
        return (nil, digest)
    }

    private static func runIntegratedSessionProperties(
        seedOverride: UInt64?,
        trials: Int,
        auditAll: Bool = false
    ) -> (failure: String?, digest: String, digestValue: UInt64) {
        let seeds: [UInt64] = seedOverride.map { [$0] } ?? (0..<trials).map { UInt64(0xD070_0001 + $0) }
        var seenReasons: [String: (count: Int, example: String)] = [:]
        var combinedDigest: UInt64 = 14695981039346656037
        for seed in seeds {
            var rng = PBTSplitMix64(seed: seed)
            let page = generateSyntheticPage(seed: seed, rng: &rng)
            var actions: [SessionAction] = []
            let count = rng.nextRange(18, 32)
            for _ in 0..<count {
                switch rng.nextInt(12) {
                case 0...1: actions.append(.toggleAutoScroll)
                case 2...5: actions.append(.pulseTick)
                case 6...7: actions.append(.manualScroll(rng.nextRange(-60, 80)))
                case 8: actions.append(.jumpGap)
                case 9...10: actions.append(.recoverOverlap(rng.nextRange(-20, 60)))
                default: actions.append(.userInterrupt)
                }
            }
            let eval = evaluateIntegratedSession(page: page, actions: actions)
            combinedDigest ^= eval.digest
            combinedDigest &*= 1099511628211
            if let raw = eval.failure {
                if !auditAll {
                    let (minimal, reason) = pbtShrink(actions, initialFailure: raw, minLength: 1) {
                        evaluateIntegratedSession(page: page, actions: $0).failure
                    }
                    return ("[IntegratedSession PBT] seed=\(seed) 失败 (从 \(actions.count) 步缩减到 \(minimal.count) 步):\n\(reason)", String(format: "%016llx", combinedDigest), combinedDigest)
                }
                let lines = raw.split(separator: "\n")
                let key = lines.count >= 2 ? String(lines[1]) : String(lines.first ?? "unknown")
                if var entry = seenReasons[key] {
                    entry.count += 1
                    seenReasons[key] = entry
                } else {
                    let (minimal, reason) = pbtShrink(actions, initialFailure: raw, minLength: 1) {
                        evaluateIntegratedSession(page: page, actions: $0).failure
                    }
                    seenReasons[key] = (1, "seed=\(seed) (\(actions.count)->\(minimal.count) 步):\n\(reason)")
                }
            }
        }
        if seenReasons.isEmpty { return (nil, String(format: "%016llx", combinedDigest), combinedDigest) }
        let summary = seenReasons.sorted { $0.value.count > $1.value.count }
            .map { "[\($0.value.count)/\(seeds.count) seeds] \($0.value.example)" }
            .joined(separator: "\n\n")
        return ("[IntegratedSession PBT AUDIT]\n\(summary)", String(format: "%016llx", combinedDigest), combinedDigest)
    }

    /// 锁定由压力 PBT 与变异测试发现的高价值真实反例，避免默认轮数下调或后续重构回退。
    private static func runFixedRegressionSeeds() -> String? {
        // 1) 3228565555: SparseChat + DelayedStickyHeader 吸顶瞬间不应被小位移吸顶栏否决；
        // 2) 3228565993: SparseChat + HeaderAndFooter 触顶截断时不应把非底栏空白行锁进底栏导致吞行；
        // 3) 3497001248: ArticleLight + DelayedStickyHeader 跨屏跳滚时不应仅靠吸顶栏对齐并把正文切作底栏；
        // 4) 3228565561 / 3228565581 / 3228565759: 位移搜索前早判没动/微回退回归；
        // 5) 3228565609: 静止底栏 glassTolerance 撑高底栏高度回归。
        for seed: UInt64 in [
            3_228_565_555, 3_228_565_993, 3_497_001_248,
            3_228_565_561, 3_228_565_581, 3_228_565_759,
            3_228_565_609,
        ] {
            var rng = PBTSplitMix64(seed: seed)
            let page = generateSyntheticPage(seed: seed, rng: &rng)
            let allowJumps = (seed & 1) == 0
            let commands = generateScrollTrace(page: page, allowJumps: allowJumps, rng: &rng)
            if let failure = evaluateStitchTrace(
                page: page,
                commands: commands,
                expectation: allowJumps ? .jumpsAllowed : .strict
            ).failure {
                return "[FixedRegression Stitcher seed=\(seed)]\n\(failure)"
            }
        }
        // 6) 截断边界专项回归（allowJumps=false）：3228565506@281 与 3228565559@431（覆盖 stripCount > 1 夹取）。
        for (seed, limit): (UInt64, Int) in [(3_228_565_506, 281), (3_228_565_559, 431)] {
            var rng = PBTSplitMix64(seed: seed)
            var page = generateSyntheticPage(seed: seed, rng: &rng)
            page.maxOutputHeight = limit
            let commands = generateScrollTrace(page: page, allowJumps: false, rng: &rng)
            if let failure = evaluateStitchTrace(
                page: page,
                commands: commands,
                expectation: .strict
            ).failure {
                return "[FixedRegression Truncation seed=\(seed) maxOutputHeight=\(limit)]\n\(failure)"
            }
        }
        // 7) 3497000992: UniformTable + FixedHeader 跳屏超一屏时不应在极小重叠上误拼；
        // 8) 3497001248: 会话联动下的 DelayedStickyHeader 跳屏也不得静默拼脏图。
        for seed: UInt64 in [3_497_000_992, 3_497_001_248] {
            var rng = PBTSplitMix64(seed: seed)
            let page = generateSyntheticPage(seed: seed, rng: &rng)
            var actions: [SessionAction] = []
            let count = rng.nextRange(18, 32)
            for _ in 0..<count {
                switch rng.nextInt(12) {
                case 0...1: actions.append(.toggleAutoScroll)
                case 2...5: actions.append(.pulseTick)
                case 6...7: actions.append(.manualScroll(rng.nextRange(-60, 80)))
                case 8: actions.append(.jumpGap)
                case 9...10: actions.append(.recoverOverlap(rng.nextRange(-20, 60)))
                default: actions.append(.userInterrupt)
                }
            }
            if let failure = evaluateIntegratedSession(page: page, actions: actions).failure {
                return "[FixedRegression Session seed=\(seed)]\n\(failure)"
            }
        }
        return nil
    }
}
