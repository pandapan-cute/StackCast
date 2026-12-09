using System.Net;
using System.Net.Http;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using StackCast.Infrastructure.Llm;

namespace StackCast.UnitTests.Llm;

public class GeminiLlmClientTests
{
    private const string ApiKey = "test-key";

    [Fact]
    public async Task APIキーはヘッダで送りURLには含めない()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, """{"candidates":[{"content":{"parts":[{"text":"{}"}]}}]}""");
        var client = CreateClient(handler);

        await client.GenerateReplyJsonAsync("hi", CancellationToken.None);

        Assert.NotNull(handler.LastRequest);
        Assert.Equal(ApiKey, handler.LastRequest!.Headers.GetValues("x-goog-api-key").Single());
        Assert.DoesNotContain(ApiKey, handler.LastRequest.RequestUri!.ToString());
    }

    [Fact]
    public async Task 思考パートを除いた本文を返す()
    {
        var handler = new FakeHandler(HttpStatusCode.OK,
            """{"candidates":[{"content":{"parts":[{"text":"考え中","thought":true},{"text":"{\"reply\":\"ok\"}"}]}}]}""");
        var client = CreateClient(handler);

        var result = await client.GenerateReplyJsonAsync("hi", CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("{\"reply\":\"ok\"}", result.Value);
    }

    [Fact]
    public async Task MAX_TOKENSで途中終了した応答は失敗になる()
    {
        var handler = new FakeHandler(HttpStatusCode.OK,
            """{"candidates":[{"finishReason":"MAX_TOKENS","content":{"parts":[{"text":"{\"reply\":\"途"}]}}]}""");
        var client = CreateClient(handler);

        var result = await client.GenerateReplyJsonAsync("hi", CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("LLM応答生成", result.Stage);
    }

    [Fact]
    public async Task HTTPエラーは失敗として返す()
    {
        var handler = new FakeHandler(HttpStatusCode.InternalServerError, "{}");
        var client = CreateClient(handler);

        var result = await client.GenerateReplyJsonAsync("hi", CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Contains("500", result.Error);
    }

    private static GeminiLlmClient CreateClient(HttpMessageHandler handler) =>
        new(new HttpClient(handler), ApiKey, "test-model", NullLogger<GeminiLlmClient>.Instance);

    private sealed class FakeHandler(HttpStatusCode statusCode, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }
}
