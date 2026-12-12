using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Microsoft.Extensions.Logging;
using StackCast.Domain.Comments;
using StackCast.Domain.Common;

namespace StackCast.Infrastructure.TikTok;

/// <summary>
/// Node.js サイドカー（TikTok-Live-Connector）を起動し、ローカル WebSocket で受け取ったコメントを返す。
/// 取得失敗やサイドカーの終了は次回の取得で再起動する。
/// </summary>
public sealed class TikTokSidecarCommentSource : ICommentSource, IDisposable
{
    internal const string Stage = "TikTokコメント取得";

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ConnectRetryDelay = TimeSpan.FromMilliseconds(200);

    private readonly string _uniqueId;
    private readonly string _nodeExecutable;
    private readonly string _scriptPath;
    private readonly ILogger<TikTokSidecarCommentSource> _logger;
    private readonly ConcurrentQueue<LiveComment> _queue = new();
    private Session? _session;
    private bool _disposed;

    /// <summary>
    /// 取得対象のユーザー名、Node 実行ファイル、サイドカーのスクリプトパスを指定する。
    /// </summary>
    public TikTokSidecarCommentSource(
        string uniqueId,
        string nodeExecutable,
        string scriptPath,
        ILogger<TikTokSidecarCommentSource> logger)
    {
        _uniqueId = uniqueId;
        _nodeExecutable = nodeExecutable;
        _scriptPath = scriptPath;
        _logger = logger;
    }

    /// <inheritdoc />
    public CommentPlatform Platform => CommentPlatform.TikTok;

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<LiveComment>>> FetchNewCommentsAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return Result<IReadOnlyList<LiveComment>>.Failure(Stage, "取得元は破棄されています。");
        }

        if (_session is null)
        {
            try
            {
                _session = await StartSessionAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "TikTok サイドカーの起動に失敗しました。");
                return Result<IReadOnlyList<LiveComment>>.Failure(Stage, $"サイドカーの起動に失敗しました: {ex.Message}");
            }
        }

        var session = _session;
        if (session.Fault is { } fault)
        {
            DisposeSession();
            return Result<IReadOnlyList<LiveComment>>.Failure(Stage, fault);
        }

        var comments = new List<LiveComment>();
        while (_queue.TryDequeue(out var comment))
        {
            comments.Add(comment);
        }

        return Result<IReadOnlyList<LiveComment>>.Success(comments);
    }

    /// <summary>
    /// サイドカーのプロセスと WebSocket を閉じる。
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DisposeSession();
    }

    private async Task<Session> StartSessionAsync(CancellationToken cancellationToken)
    {
        var port = FindFreePort();
        var startInfo = new ProcessStartInfo
        {
            FileName = _nodeExecutable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add(_scriptPath);
        startInfo.ArgumentList.Add(_uniqueId);
        startInfo.ArgumentList.Add(port.ToString());

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var session = new Session(process);
        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                _logger.LogWarning("TikTok サイドカー: {Line}", e.Data);
            }
        };
        process.Exited += (_, _) => session.MarkExited(process.ExitCode);

        if (!process.Start())
        {
            throw new InvalidOperationException("Node.js プロセスを起動できませんでした。");
        }

        process.BeginErrorReadLine();

        ClientWebSocket socket;
        try
        {
            socket = await ConnectWithRetryAsync(port, session, cancellationToken);
        }
        catch (Exception)
        {
            KillProcess(process);
            process.Dispose();
            throw;
        }

        session.Socket = socket;
        _ = Task.Run(() => ReceiveLoopAsync(session, socket), CancellationToken.None);
        return session;
    }

    private async Task<ClientWebSocket> ConnectWithRetryAsync(int port, Session session, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + ConnectTimeout;
        var uri = new Uri($"ws://127.0.0.1:{port}/");
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var socket = new ClientWebSocket();
            try
            {
                await socket.ConnectAsync(uri, cancellationToken);
                return socket;
            }
            catch (WebSocketException) when (DateTimeOffset.UtcNow < deadline && !session.HasExited)
            {
                socket.Dispose();
                await Task.Delay(ConnectRetryDelay, cancellationToken);
            }
        }
    }

    private async Task ReceiveLoopAsync(Session session, ClientWebSocket socket)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer, CancellationToken.None);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        session.SetFaultIfEmpty("サイドカーとの接続が閉じられました。");
                        return;
                    }

                    message.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                HandleMessage(session, Encoding.UTF8.GetString(message.ToArray()));
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            session.SetFaultIfEmpty($"サイドカーとの通信に失敗しました: {ex.Message}");
        }
    }

    private void HandleMessage(Session session, string json)
    {
        TikTokSidecarEvent parsed;
        try
        {
            parsed = TikTokSidecarMessageParser.Parse(json, DateTimeOffset.UtcNow);
        }
        catch (System.Text.Json.JsonException ex)
        {
            _logger.LogWarning(ex, "サイドカーの JSON を解析できませんでした。");
            return;
        }

        switch (parsed.Kind)
        {
            case TikTokSidecarEventKind.Chat or TikTokSidecarEventKind.Join or TikTokSidecarEventKind.Gift when parsed.Comment is { } comment:
                _queue.Enqueue(comment);
                break;
            case TikTokSidecarEventKind.Status when parsed.Detail == "streamEnd":
                session.SetFaultIfEmpty("配信が終了しました。");
                break;
            case TikTokSidecarEventKind.Status when parsed.Detail == "disconnected":
                session.SetFaultIfEmpty("TikTok から切断されました。");
                break;
            case TikTokSidecarEventKind.Error:
                _logger.LogWarning("TikTok サイドカーのエラー: {Detail}", parsed.Detail);
                session.RecordError(parsed.Detail ?? "サイドカーでエラーが発生しました。");
                break;
        }
    }

    private void DisposeSession()
    {
        var session = _session;
        _session = null;
        if (session is null)
        {
            return;
        }

        session.Socket?.Dispose();
        KillProcess(session.Process);
        session.Process.Dispose();
    }

    private static void KillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // 既に終了している場合は何もしない。
        }
    }

    private static int FindFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>
    /// 起動中のサイドカー 1 回分の状態。
    /// </summary>
    private sealed class Session(Process process)
    {
        private string? _fault;
        private string? _lastError;

        public Process Process { get; } = process;

        public ClientWebSocket? Socket { get; set; }

        public bool HasExited { get; private set; }

        /// <summary>
        /// 取得を続けられなくなった理由。null なら正常。
        /// </summary>
        public string? Fault => Volatile.Read(ref _fault);

        /// <summary>
        /// 直近のライブラリエラー。単発のエラーでは取得を止めず、終了時の説明に使う。
        /// </summary>
        public void RecordError(string error)
        {
            Volatile.Write(ref _lastError, error);
        }

        public void MarkExited(int exitCode)
        {
            HasExited = true;
            var last = Volatile.Read(ref _lastError);
            var suffix = last is null ? string.Empty : $" 最後のエラー: {last}";
            SetFaultIfEmpty($"サイドカーが終了しました（終了コード {exitCode}）。{suffix}");
        }

        public void SetFaultIfEmpty(string fault)
        {
            Interlocked.CompareExchange(ref _fault, fault, null);
        }
    }
}
