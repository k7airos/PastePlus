using System.Net.WebSockets;

namespace PastePlus.Sync;

/// <summary>不登录，只和中继说一句话：要试用、查一个开通码、凭连接码找另一台电脑。说完就断开。</summary>
internal static class SyncRelayErrand
{
    /// <returns>中继的答复，或者办不成的原因，两样总有一样。</returns>
    public static async Task<(SyncRelayMessage? Answer, SyncRelayState? Problem)> RunAsync(SyncRelayMessage question, SyncRelayAddress address)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(SyncRelayClient.Patience));
            using var socket = await address.OpenAsync("/v1/control", token: null, limit.Token).ConfigureAwait(false);
            var buffer = new byte[64 << 10];
            while (await SyncRelayClient.ReceiveAsync(socket, buffer, limit.Token).ConfigureAwait(false) is { } message)
            {
                if (message.Type == "denied") return (null, message.Problem ?? SyncRelayState.Busy);
                if (message.Type != "challenge") return (message, null);
                await socket.SendAsync(
                    SyncJson.Encode(question with { V = 1 }, SyncJson.Wire.SyncRelayMessage), WebSocketMessageType.Text, endOfMessage: true, limit.Token).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is SyncException || SyncRelayClient.IsConnectionError(error))
        {
        }
        return (null, SyncRelayState.Unreachable);
    }
}
