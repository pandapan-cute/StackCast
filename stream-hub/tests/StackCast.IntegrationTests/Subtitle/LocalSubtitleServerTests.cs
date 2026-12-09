using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using StackCast.Domain.Subtitle;
using StackCast.Infrastructure.Subtitle;

namespace StackCast.IntegrationTests.Subtitle;

public sealed class LocalSubtitleServerTests
{
    [Fact]
    public async Task ShowAsync_SendsCardToConnectedWebSocketClient()
    {
        var port = GetFreePort();
        await using var server = new LocalSubtitleServer(port, NullLogger<LocalSubtitleServer>.Instance);
        Assert.True(server.Start().IsSuccess);

        using var client = new ClientWebSocket();
        using var connectTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await client.ConnectAsync(new Uri($"ws://localhost:{port}/ws"), connectTimeout.Token);

        // 接続直後は現在の字幕（空）が届く。その後の ShowAsync の内容を確認する。
        await ReceiveTextAsync(client);
        var shown = await server.ShowAsync(new SubtitleCard("テスト視聴者", "こんにちは", "やあ、いらっしゃい"), CancellationToken.None);
        Assert.True(shown.IsSuccess);

        using var root = JsonDocument.Parse(await ReceiveTextAsync(client));
        Assert.Equal("テスト視聴者", root.RootElement.GetProperty("authorName").GetString());
        Assert.Equal("こんにちは", root.RootElement.GetProperty("commentText").GetString());
        Assert.Equal("やあ、いらっしゃい", root.RootElement.GetProperty("replyText").GetString());
    }

    [Fact]
    public async Task ShowAsync_BeforeStart_ReturnsFailure()
    {
        await using var server = new LocalSubtitleServer(GetFreePort(), NullLogger<LocalSubtitleServer>.Instance);

        var result = await server.ShowAsync(new SubtitleCard(null, null, "返答"), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("字幕送信", result.Stage);
    }

    /// <summary>テスト用に空きポート番号を取得する。</summary>
    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>WebSocket から 1 メッセージ分のテキストを受信する。</summary>
    private static async Task<string> ReceiveTextAsync(ClientWebSocket client)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[4096];
        var received = await client.ReceiveAsync(buffer, timeout.Token);
        return Encoding.UTF8.GetString(buffer, 0, received.Count);
    }
}
