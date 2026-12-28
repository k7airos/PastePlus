import SwiftUI

/// 上网卡是一张票：上半截写还剩多少，下半截几张撕条，一条是一台电脑的位子。和购买页打出来的是同一张。
///
/// 纸是实物，各种主题下都是白纸黑字，不跟着主题换颜色。
enum SyncTicket {
    static let paper = Color(red: 1, green: 0.992, blue: 0.973)
    static let ink = Color(red: 0.09, green: 0.075, blue: 0.122)
    static let faded = Color(red: 0.427, green: 0.404, blue: 0.467)
    static let warning = Color(red: 0.706, green: 0.325, blue: 0.035)
    static let slot = Color(red: 0.078, green: 0.035, blue: 0.122)

    /// 撕线。
    struct Cut: View {
        var isVertical = false

        var body: some View {
            GeometryReader { proxy in
                Path { path in
                    path.move(to: .zero)
                    path.addLine(to: isVertical ? CGPoint(x: 0, y: proxy.size.height) : CGPoint(x: proxy.size.width, y: 0))
                }
                .stroke(faded.opacity(0.6), style: StrokeStyle(lineWidth: 1, dash: [3, 3]))
            }
            .frame(width: isVertical ? 1 : nil, height: isVertical ? nil : 1)
            .allowsHitTesting(false)
            .accessibilityHidden(true)
        }
    }

    /// 一块纸。撕线两头各缺半个圆，最底下是锯齿。
    struct Piece: Shape {
        /// 缺口在哪几个角上。
        var notches: Set<UnitPoint> = []
        /// 底边有几个齿，零是平的。
        var teeth = 0

        private static let notch: CGFloat = 5
        private static let tooth: CGFloat = 4

        func path(in rect: CGRect) -> Path {
            var path = Path()
            let bottom = rect.maxY - (teeth > 0 ? Self.tooth : 0)
            path.move(to: CGPoint(x: rect.minX, y: rect.minY))
            path.addLine(to: CGPoint(x: rect.maxX, y: rect.minY))
            path.addLine(to: CGPoint(x: rect.maxX, y: bottom))
            let step = rect.width / CGFloat(max(teeth, 1))
            for index in 0..<teeth {
                let x = rect.maxX - CGFloat(index) * step
                path.addLine(to: CGPoint(x: x - step / 2, y: rect.maxY))
                path.addLine(to: CGPoint(x: x - step, y: bottom))
            }
            path.addLine(to: CGPoint(x: rect.minX, y: bottom))
            path.closeSubpath()
            return notches.reduce(path) { rest, corner in
                let center = CGPoint(x: rect.minX + rect.width * corner.x, y: rect.minY + rect.height * corner.y)
                return rest.subtracting(Path(ellipseIn: CGRect(origin: center, size: .zero).insetBy(dx: -Self.notch, dy: -Self.notch)))
            }
        }
    }

    /// 从出票口里一行一行走出来，中间停两下，和热敏打印机一样。
    struct Feed: ViewModifier, Animatable {
        /// 从 0 到 1 匀速走，纸的位置由它换算。
        var time: Double

        static let duration = 1.7
        private static let line: CGFloat = 5
        private static let stops: [(time: Double, paper: Double)] = [(0, 0), (0.34, 0.38), (0.42, 0.38), (0.72, 0.74), (0.79, 0.74), (1, 1)]

        nonisolated var animatableData: Double {
            get { time }
            set { time = newValue }
        }

        static func paper(at time: Double) -> Double {
            guard let next = stops.firstIndex(where: { $0.time >= time }), next > 0 else { return time <= 0 ? 0 : 1 }
            let (from, to) = (stops[next - 1], stops[next])
            return from.paper + (to.paper - from.paper) * (time - from.time) / (to.time - from.time)
        }

        func body(content: Content) -> some View {
            let out = Self.paper(at: time)
            content.visualEffect { view, proxy in
                view.offset(y: -((1 - out) * proxy.size.height / Self.line).rounded() * Self.line)
            }
        }
    }

    /// 图标下面露出来的一小截，点开才看到整张。
    struct Stub: View {
        var body: some View {
            Piece(teeth: 4)
                .fill(paper)
                .overlay { Piece(teeth: 4).stroke(faded.opacity(0.55), lineWidth: 1) }
                .overlay {
                    HStack(spacing: 5) { ForEach(0..<3, id: \.self) { _ in Cut(isVertical: true) } }.padding(.bottom, 5)
                }
                .frame(width: 24, height: 30)
                .shadow(color: .black.opacity(0.2), radius: 1.5, y: 1)
        }
    }
}
