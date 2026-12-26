import Foundation
import Network

/// 不登录，只和中继说一句话：要试用、查一个开通码、凭连接码找另一台电脑。说完就断开。
///
/// 只在引擎的队列上使用。
final class SyncRelayErrand: @unchecked Sendable {
    typealias Reply = (Result<SyncRelayMessage, SyncRelayStatus.Problem>) -> Void

    private let connection: NWConnection
    private var question: SyncRelayMessage
    private var reply: Reply?

    private init(_ connection: NWConnection, _ question: SyncRelayMessage, _ reply: @escaping Reply) {
        (self.connection, self.question, self.reply) = (connection, question, reply)
        self.question.v = 1
    }

    static func run(_ question: SyncRelayMessage, at address: SyncRelayAddress, on queue: DispatchQueue, reply: @escaping Reply) {
        guard let connection = SyncRelayClient.open(address, "/v1/control") else { return reply(.failure(.unreachable)) }
        let errand = SyncRelayErrand(connection, question, reply)
        connection.stateUpdateHandler = { change in
            switch change {
            case .ready:
                // 对方说完就断开，那时答复可能还没读到。之后断没断，由读的那一头发现。
                connection.stateUpdateHandler = nil
                errand.receive()
            case .failed, .cancelled, .waiting: errand.finish(.failure(.unreachable))
            default: break
            }
        }
        connection.start(queue: queue)
        queue.asyncAfter(deadline: .now() + SyncRelayClient.patience) { errand.finish(.failure(.unreachable)) }
    }

    private func receive() {
        connection.receiveMessage { data, _, _, error in
            guard let data, error == nil, let message = try? SyncJSON.decode(SyncRelayMessage.self, from: data) else {
                return self.finish(.failure(.unreachable))
            }
            switch message.type {
            case "challenge":
                SyncRelayClient.send(self.question, on: self.connection)
                self.receive()
            case "denied": self.finish(.failure(.init(reason: message.reason) ?? .busy))
            default: self.finish(.success(message))
            }
        }
    }

    private func finish(_ result: Result<SyncRelayMessage, SyncRelayStatus.Problem>) {
        guard let reply else { return }
        self.reply = nil
        connection.stateUpdateHandler = nil
        connection.cancel()
        reply(result)
    }
}
