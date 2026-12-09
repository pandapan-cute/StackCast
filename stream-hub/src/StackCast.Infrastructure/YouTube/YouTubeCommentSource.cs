using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using StackCast.Domain.Comments;
using StackCast.Domain.Common;

namespace StackCast.Infrastructure.YouTube;

/// <summary>
/// YouTube Live のチャットを Innertube（非公式）で取得する <see cref="ICommentSource"/> の実装。
/// 視聴ページから API キーと継続トークンを得て、get_live_chat を呼ぶたびに継続トークンを進める。
/// </summary>
public sealed class YouTubeCommentSource : ICommentSource
{
    /// <summary>失敗時の段階名。</summary>
    internal const string Stage = "YouTubeコメント取得";

    private const string UnknownError = "不明なエラー";
    private const string ChatEndpointFormat = "https://www.youtube.com/youtubei/v1/live_chat/get_live_chat?key=";
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36";
    private const int MaxAttempts = 3;
    private const int MaxErrorBodyLength = 500;

    private static readonly Regex ContinuationValuePattern =
        new(@"""continuation""\s*:\s*""[^""]*""", RegexOptions.Compiled);
    private static readonly Regex WhitespacePattern = new(@"\s+", RegexOptions.Compiled);

    private readonly HttpClient _httpClient;
    private readonly string _watchPageUrl;
    private readonly ILogger<YouTubeCommentSource> _logger;
    private readonly TimeSpan _retryBaseDelay;

    private YouTubeWatchPageConfig? _config;
    private string? _continuation;

    /// <summary>
    /// コメント取得元を作る。
    /// </summary>
    /// <param name="httpClient">HTTP 通信に使うクライアント。タイムアウトは呼び出し側で設定する。</param>
    /// <param name="videoId">11 文字の YouTube 動画 ID。</param>
    /// <param name="logger">ログ出力先。URL や API キーは出力しない。</param>
    /// <param name="retryBaseDelay">再試行の基準待ち時間。試行 n 回目の後に <c>n × 基準</c> 待つ。</param>
    public YouTubeCommentSource(
        HttpClient httpClient,
        string videoId,
        ILogger<YouTubeCommentSource> logger,
        TimeSpan? retryBaseDelay = null)
    {
        _httpClient = httpClient;
        _watchPageUrl = $"https://www.youtube.com/watch?v={Uri.EscapeDataString(videoId)}";
        _logger = logger;
        _retryBaseDelay = retryBaseDelay ?? TimeSpan.FromMilliseconds(500);
    }

    /// <inheritdoc />
    public CommentPlatform Platform => CommentPlatform.YouTube;

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<LiveComment>>> FetchNewCommentsAsync(CancellationToken cancellationToken)
    {
        // 視聴ページは設定が無い時だけ読む。失敗した場合は次の周期で再度読む。
        var config = _config;
        if (config is null)
        {
            var loaded = await LoadWatchPageAsync(cancellationToken);
            if (loaded.Value is not { } watchPage)
            {
                return Result<IReadOnlyList<LiveComment>>.Failure(Stage, ErrorOf(loaded));
            }

            config = watchPage;
            _config = watchPage;
            _continuation = watchPage.Continuation;
        }

        var continuation = _continuation;
        if (continuation is null)
        {
            _config = null;
            return Result<IReadOnlyList<LiveComment>>.Failure(Stage, "継続トークンがありません。");
        }

        var payload = new JsonObject
        {
            ["context"] = JsonNode.Parse(config.ContextJson),
            ["continuation"] = continuation,
        }.ToJsonString();
        var url = ChatEndpointFormat + Uri.EscapeDataString(config.ApiKey);

        var response = await SendWithRetryAsync(
            () => new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            },
            cancellationToken);
        if (!response.IsSuccess)
        {
            return Result<IReadOnlyList<LiveComment>>.Failure(Stage, ErrorOf(response));
        }

        YouTubeChatPage page;
        try
        {
            page = YouTubeChatResponseParser.Parse(response.Value ?? string.Empty);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "YouTube チャット応答を JSON として読めませんでした。");
            return Result<IReadOnlyList<LiveComment>>.Failure(Stage, "応答の JSON を読めませんでした。");
        }

        // 応答が解析できた時だけ継続トークンを進める。次の応答が無ければ視聴ページを読み直す。
        _continuation = page.Continuation;
        if (page.Continuation is null)
        {
            _config = null;
        }

        return Result<IReadOnlyList<LiveComment>>.Success(page.Comments);
    }

    private async Task<Result<YouTubeWatchPageConfig>> LoadWatchPageAsync(CancellationToken cancellationToken)
    {
        var html = await SendWithRetryAsync(() => new HttpRequestMessage(HttpMethod.Get, _watchPageUrl), cancellationToken);
        if (!html.IsSuccess)
        {
            return Result<YouTubeWatchPageConfig>.Failure(Stage, ErrorOf(html));
        }

        return YouTubeWatchPageParser.Parse(html.Value ?? string.Empty);
    }

    /// <summary>
    /// 要求を送り、成功した本文を返す。失敗時は <see cref="MaxAttempts"/> 回まで再試行する。
    /// </summary>
    /// <param name="createRequest">毎回新しく作る要求（<see cref="HttpContent"/> は再利用できないため）。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    private async Task<Result<string>> SendWithRetryAsync(
        Func<HttpRequestMessage> createRequest,
        CancellationToken cancellationToken)
    {
        Result<string> last = Result<string>.Failure(Stage, UnknownError);

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            using var request = createRequest();
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

            try
            {
                using var response = await _httpClient.SendAsync(request, cancellationToken);
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                if (response.IsSuccessStatusCode)
                {
                    return Result<string>.Success(body);
                }

                _logger.LogWarning("YouTube が HTTP {StatusCode} を返しました（試行 {Attempt}）。", (int)response.StatusCode, attempt);
                last = Result<string>.Failure(Stage, $"HTTP {(int)response.StatusCode}: {Sanitize(body)}");
            }
            catch (HttpRequestException ex)
            {
                _logger.LogWarning(ex, "YouTube への通信に失敗しました（試行 {Attempt}）。", attempt);
                last = Result<string>.Failure(Stage, $"通信に失敗しました: {ex.Message}");
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "YouTube がタイムアウトしました（試行 {Attempt}）。", attempt);
                last = Result<string>.Failure(Stage, "タイムアウトしました。");
            }

            if (attempt < MaxAttempts)
            {
                await Task.Delay(_retryBaseDelay * attempt, cancellationToken);
            }
        }

        return last;
    }

    private static string ErrorOf<T>(Result<T> result) => result.Error ?? UnknownError;

    /// <summary>
    /// エラー本文から継続トークンを隠し、空白を詰めて長さを切り詰める。
    /// </summary>
    private static string Sanitize(string body)
    {
        var redacted = ContinuationValuePattern.Replace(body, @"""continuation"":""[REDACTED]""");
        var collapsed = WhitespacePattern.Replace(redacted, " ").Trim();
        return collapsed.Length <= MaxErrorBodyLength
            ? collapsed
            : collapsed[..MaxErrorBodyLength] + "...";
    }
}
