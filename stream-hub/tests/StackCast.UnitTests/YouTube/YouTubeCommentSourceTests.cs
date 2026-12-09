using System.Net;
using System.Net.Http;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using StackCast.Infrastructure.YouTube;

namespace StackCast.UnitTests.YouTube;

public class YouTubeCommentSourceTests
{
    private const string WatchHtml =
        """<script>{"INNERTUBE_API_KEY":"KEY123","INNERTUBE_CONTEXT":{"client":{"clientName":"WEB"}},"continuation":"CONT1"}</script>""";

    [Fact]
    public async Task 取得ごとに継続トークンを進めて次の要求に使う()
    {
        var handler = new RoutingHandler(
            WatchHtml,
            (HttpStatusCode.OK, """{"continuationContents":{"liveChatContinuation":{"continuations":[{"continuation":"NEXT"}]}}}"""),
            (HttpStatusCode.OK, """{"continuationContents":{"liveChatContinuation":{"continuations":[{"continuation":"NEXT2"}]}}}"""));
        var source = CreateSource(handler);

        await source.FetchNewCommentsAsync(CancellationToken.None);
        await source.FetchNewCommentsAsync(CancellationToken.None);

        Assert.Contains("\"continuation\":\"CONT1\"", handler.ChatPayloads[0]);
        Assert.Contains("\"continuation\":\"NEXT\"", handler.ChatPayloads[1]);
    }

    [Fact]
    public async Task HTTPエラーは再試行後に失敗となり_継続トークンを伏せる()
    {
        var handler = new RoutingHandler(
            WatchHtml,
            (HttpStatusCode.InternalServerError, """{"error":"bad","continuation":"SECRET"}"""),
            (HttpStatusCode.InternalServerError, """{"error":"bad","continuation":"SECRET"}"""),
            (HttpStatusCode.InternalServerError, """{"error":"bad","continuation":"SECRET"}"""));
        var source = CreateSource(handler);

        var result = await source.FetchNewCommentsAsync(CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("YouTubeコメント取得", result.Stage);
        Assert.Contains("HTTP 500", result.Error);
        Assert.DoesNotContain("SECRET", result.Error);
        Assert.Equal(3, handler.ChatPayloads.Count);
    }

    private static YouTubeCommentSource CreateSource(HttpMessageHandler handler) =>
        new(new HttpClient(handler), "abcdefghijk", NullLogger<YouTubeCommentSource>.Instance, TimeSpan.Zero);

    /// <summary>視聴ページには固定の HTML を返し、チャット要求には用意した応答を順に返す。</summary>
    private sealed class RoutingHandler(string watchHtml, params (HttpStatusCode Status, string Body)[] chatResponses)
        : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Body)> _chatResponses = new(chatResponses);

        public List<string> ChatPayloads { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if ((request.RequestUri?.AbsolutePath ?? string.Empty) == "/watch")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(watchHtml, Encoding.UTF8, "text/html"),
                };
            }

            ChatPayloads.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            var (status, body) = _chatResponses.Dequeue();
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
        }
    }
}
