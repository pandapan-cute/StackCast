using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StackCast.Domain.Common;
using StackCast.Domain.Subtitle;

namespace StackCast.Infrastructure.Subtitle;

/// <summary>
/// ローカル HTTP / WebSocket サーバーで字幕を配信する <see cref="ISubtitleSink"/> の実装。
/// OBS のブラウザソースで <c>http://localhost:{port}/</c> を開くと字幕ページが表示され、
/// <c>/ws</c> の WebSocket で送られる最新の字幕を反映する。待ち受けは localhost のみ。
/// </summary>
public sealed class LocalSubtitleServer : ISubtitleSink, IAsyncDisposable
{
    private const string Stage = "字幕送信";
    private const string WebSocketPath = "/ws";
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(5);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>字幕ページ。コメントと返答の 2 段のカードを画面下部に表示する。背景は透過する。</summary>
    private const string PageHtml = """
        <!doctype html>
        <html lang="ja">
        <head>
        <meta charset="utf-8">
        <title>StackCast 字幕</title>
        <style>
          html, body { margin: 0; height: 100%; background: transparent; overflow: hidden;
            font-family: "Yu Gothic UI", "Meiryo", sans-serif; }
          #stage { position: absolute; left: 24px; right: 24px; bottom: 24px; display: none; }
          .card { background: rgba(18, 20, 24, 0.64); border: 1px solid rgba(255, 255, 255, 0.1);
            border-radius: 12px; padding: 12px 16px; color: #fff; text-shadow: 0 1px 3px rgba(0, 0, 0, 0.6); }
          #comment { display: none; margin-bottom: 10px; font-size: 26px; }
          #author { color: #a0aec0; font-weight: bold; margin-right: 8px; }
          #commentText { color: #e2e8f0; }
          #reply { display: none; border-left: 4px solid #00e5ff; font-size: 36px; line-height: 1.4; }
          #badge { display: inline-block; font-size: 18px; color: #00e5ff; background: rgba(0, 229, 255, 0.2);
            border: 1px solid rgba(0, 229, 255, 0.4); border-radius: 6px; padding: 2px 10px; margin-bottom: 6px; }
          #replyText { margin: 0; white-space: pre-wrap; word-break: break-word; }
        </style>
        </head>
        <body>
        <div id="stage">
          <div id="comment" class="card"><span id="author"></span><span id="commentText"></span></div>
          <div id="reply" class="card"><span id="badge">スタックチャン</span><p id="replyText"></p></div>
        </div>
        <script>
          const stage = document.getElementById('stage');
          const comment = document.getElementById('comment');
          const reply = document.getElementById('reply');
          function render(msg) {
            document.getElementById('author').textContent = msg.authorName ? msg.authorName + ':' : '';
            document.getElementById('commentText').textContent = msg.commentText || '';
            document.getElementById('replyText').textContent = msg.replyText || '';
            comment.style.display = msg.commentText ? 'block' : 'none';
            reply.style.display = msg.replyText ? 'block' : 'none';
            stage.style.display = (msg.commentText || msg.replyText) ? 'block' : 'none';
          }
          function connect() {
            const ws = new WebSocket('ws://' + location.host + '/ws');
            ws.onmessage = e => render(JSON.parse(e.data));
            ws.onclose = () => setTimeout(connect, 2000);
          }
          connect();
        </script>
        </body>
        </html>
        """;

    private readonly int _port;
    private readonly ILogger<LocalSubtitleServer> _logger;
    private readonly HttpListener _listener = new();
    private readonly ConcurrentDictionary<Guid, WebSocket> _clients = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private string _latestJson = Serialize(EmptyMessage);

    /// <summary>
    /// 待ち受けるポート番号と、ログ出力先を受け取る。起動は <see cref="Start"/> で行う。
    /// </summary>
    /// <param name="port">localhost で待ち受けるポート番号。</param>
    /// <param name="logger">ログの出力先。</param>
    public LocalSubtitleServer(int port, ILogger<LocalSubtitleServer> logger)
    {
        _port = port;
        _logger = logger;
    }

    /// <summary>
    /// サーバーを起動する。ポートが使われている場合などは失敗結果を返し、字幕送信は失敗のまま続く。
    /// </summary>
    /// <returns>起動結果。失敗時は段階名と原因を持つ。</returns>
    public Result Start()
    {
        try
        {
            _listener.Prefixes.Add($"http://localhost:{_port}/");
            _listener.Start();
        }
        catch (HttpListenerException ex)
        {
            _logger.LogError(ex, "字幕サーバーを起動できませんでした（ポート {Port}）", _port);
            return Result.Failure("字幕サーバー起動", $"ポート {_port} で待ち受けできません: {ex.Message}");
        }

        _ = AcceptLoopAsync(_lifetime.Token);
        return Result.Success();
    }

    /// <inheritdoc />
    public Task<Result> ShowAsync(SubtitleCard card, CancellationToken cancellationToken) =>
        PublishAsync(new SubtitleMessage(card.AuthorName, card.CommentText, card.ReplyText), cancellationToken);

    /// <inheritdoc />
    public Task<Result> ClearAsync(CancellationToken cancellationToken) => PublishAsync(EmptyMessage, cancellationToken);

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        _lifetime.Cancel();
        _listener.Close();
        foreach (var socket in _clients.Values)
        {
            socket.Abort();
        }

        _clients.Clear();
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// 最新の字幕を保存し、接続中のすべての表示先へ送る。待ち受けしていなければ失敗を返す。
    /// </summary>
    private async Task<Result> PublishAsync(SubtitleMessage message, CancellationToken cancellationToken)
    {
        if (!_listener.IsListening)
        {
            return Result.Failure(Stage, "字幕サーバーが起動していません。");
        }

        await _sendLock.WaitAsync(cancellationToken);
        try
        {
            _latestJson = Serialize(message);
            foreach (var (id, socket) in _clients)
            {
                if (!await TrySendAsync(socket, _latestJson, cancellationToken))
                {
                    _clients.TryRemove(id, out _);
                }
            }

            return Result.Success();
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>接続を次々に受け付け、HTTP と WebSocket の処理を個別のタスクに渡す。</summary>
    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync().WaitAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is OperationCanceledException or HttpListenerException or ObjectDisposedException)
            {
                // 終了時はリスナーが閉じられ、ここで抜ける。
                return;
            }

            _ = HandleRequestAsync(context, cancellationToken);
        }
    }

    /// <summary>
    /// <c>/</c> は字幕ページを返し、<c>/ws</c> の WebSocket 接続は表示先として登録する。
    /// </summary>
    private async Task HandleRequestAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        var path = context.Request.Url?.AbsolutePath;
        try
        {
            if (context.Request.IsWebSocketRequest && path == WebSocketPath)
            {
                var socketContext = await context.AcceptWebSocketAsync(subProtocol: null);
                await ServeClientAsync(socketContext.WebSocket, cancellationToken);
                return;
            }

            await WriteResponseAsync(context.Response, path == "/", cancellationToken);
        }
        catch (Exception ex) when (ex is HttpListenerException or WebSocketException or IOException or OperationCanceledException)
        {
            _logger.LogDebug(ex, "字幕サーバーの接続処理が中断されました: {Path}", path);
        }
    }

    /// <summary>表示先に最新の字幕を送り、切断されるまで受信を待つ。切断後は登録を外す。</summary>
    private async Task ServeClientAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        await _sendLock.WaitAsync(cancellationToken);
        try
        {
            _clients[id] = socket;
            if (!await TrySendAsync(socket, _latestJson, cancellationToken))
            {
                _clients.TryRemove(id, out _);
                return;
            }
        }
        finally
        {
            _sendLock.Release();
        }

        try
        {
            var buffer = new byte[256];
            while (socket.State == WebSocketState.Open)
            {
                var received = await socket.ReceiveAsync(buffer, cancellationToken);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            _logger.LogDebug(ex, "字幕の表示先との接続が切れました。");
        }
        finally
        {
            _clients.TryRemove(id, out _);
            socket.Dispose();
        }
    }

    /// <summary>
    /// 1 件の表示先へ字幕を送る。タイムアウトや切断は失敗として false を返す（呼び出し元が登録を外す）。
    /// </summary>
    private async Task<bool> TrySendAsync(WebSocket socket, string json, CancellationToken cancellationToken)
    {
        if (socket.State != WebSocketState.Open)
        {
            return false;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SendTimeout);
        try
        {
            await socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, endOfMessage: true, timeout.Token);
            return true;
        }
        catch (Exception ex) when ((ex is WebSocketException or OperationCanceledException) && !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "字幕の送信に失敗しました。この表示先を外します。");
            return false;
        }
    }

    /// <summary>字幕ページ（<c>/</c>）を返す。それ以外のパスは 404 を返す。</summary>
    private static async Task WriteResponseAsync(HttpListenerResponse response, bool isPage, CancellationToken cancellationToken)
    {
        var body = Encoding.UTF8.GetBytes(isPage ? PageHtml : "Not Found");
        response.StatusCode = isPage ? (int)HttpStatusCode.OK : (int)HttpStatusCode.NotFound;
        response.ContentType = isPage ? "text/html; charset=utf-8" : "text/plain; charset=utf-8";
        response.ContentLength64 = body.Length;
        await response.OutputStream.WriteAsync(body, cancellationToken);
        response.Close();
    }

    private static string Serialize(SubtitleMessage message) => JsonSerializer.Serialize(message, JsonOptions);

    /// <summary>字幕消去を表す空のメッセージ。</summary>
    private static readonly SubtitleMessage EmptyMessage = new(null, null, null);

    /// <summary>字幕ページへ送る 1 件分の内容。キーは camelCase で送る。</summary>
    private sealed record SubtitleMessage(string? AuthorName, string? CommentText, string? ReplyText);
}
