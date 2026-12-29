using System.Net.Sockets;
using System.Net.WebSockets;

namespace PastePlus.Sync;

/// <summary>一条连接的字节流。直连是 TCP，经过中继时是 WebSocket，上面的分帧、握手和加密完全一样。</summary>
internal abstract class SyncPipe : IDisposable
{
    /// <summary>返回 0 表示对方不会再发了。</summary>
    public abstract ValueTask<int> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellation);

    public abstract ValueTask SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellation);

    /// <summary>告诉对方这边说完了。</summary>
    public abstract void EndSending();

    public abstract void Dispose();
}

internal sealed class SyncSocketPipe(Socket socket) : SyncPipe
{
    public override ValueTask<int> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellation) =>
        socket.ReceiveAsync(buffer, SocketFlags.None, cancellation);

    public override async ValueTask SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellation)
    {
        while (data.Length > 0) data = data[await socket.SendAsync(data, SocketFlags.None, cancellation).ConfigureAwait(false)..];
    }

    public override void EndSending() => socket.Shutdown(SocketShutdown.Send);

    public override void Dispose() => socket.Dispose();
}

/// <summary>一帧装在一条消息里发出去。中继会把长的拆开，收的时候不看消息的边界。</summary>
internal sealed class SyncWebSocketPipe(WebSocket socket) : SyncPipe
{
    public override async ValueTask<int> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellation)
    {
        while (true)
        {
            var got = await socket.ReceiveAsync(buffer, cancellation).ConfigureAwait(false);
            if (got.MessageType != WebSocketMessageType.Binary) return 0;
            if (got.Count > 0) return got.Count;
        }
    }

    public override ValueTask SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellation) =>
        socket.SendAsync(data, WebSocketMessageType.Binary, endOfMessage: true, cancellation);

    /// <summary>
    /// 不发关闭通知：它紧跟着数据到达时，macOS 的系统组件偶尔会丢掉还没读的最后一句。
    /// 对方听到告别以后会自己断开。
    /// </summary>
    public override void EndSending()
    {
    }

    public override void Dispose()
    {
        socket.Abort();
        socket.Dispose();
    }
}
