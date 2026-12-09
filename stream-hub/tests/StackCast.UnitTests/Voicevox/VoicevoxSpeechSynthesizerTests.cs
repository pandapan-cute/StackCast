using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using StackCast.Infrastructure.Voicevox;

namespace StackCast.UnitTests.Voicevox;

public class VoicevoxSpeechSynthesizerTests
{
    private const string BaseUrl = "http://127.0.0.1:50021";
    private static readonly byte[] WavBytes = [0x52, 0x49, 0x46, 0x46];

    [Fact]
    public async Task audio_queryの結果をそのままsynthesisへ渡しWAVを返す()
    {
        var handler = new RoutingHandler(new Dictionary<string, (HttpStatusCode, byte[])>
        {
            ["/audio_query"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes("""{"speedScale":1.0}""")),
            ["/synthesis"] = (HttpStatusCode.OK, WavBytes),
        });
        var synthesizer = new VoicevoxSpeechSynthesizer(new HttpClient(handler), BaseUrl, 3, NullLogger<VoicevoxSpeechSynthesizer>.Instance);

        var result = await synthesizer.SynthesizeAsync("こんにちは", CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(WavBytes, result.Value);
        Assert.Contains("speaker=3", handler.Requests[0].Url);
        Assert.Contains(Uri.EscapeDataString("こんにちは"), handler.Requests[0].Url);
        Assert.Equal("""{"speedScale":1.0}""", handler.Requests[1].Body);
    }

    [Fact]
    public async Task VOICEVOXに接続できない場合は音声合成の段階名で失敗する()
    {
        var handler = new RoutingHandler(new Dictionary<string, (HttpStatusCode, byte[])>(), throwConnectionError: true);
        var synthesizer = new VoicevoxSpeechSynthesizer(new HttpClient(handler), BaseUrl, 3, NullLogger<VoicevoxSpeechSynthesizer>.Instance);

        var result = await synthesizer.SynthesizeAsync("テスト", CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("音声合成", result.Stage);
        Assert.Contains("接続できません", result.Error);
    }

    private sealed class RoutingHandler(Dictionary<string, (HttpStatusCode Status, byte[] Body)> responses, bool throwConnectionError = false)
        : HttpMessageHandler
    {
        public List<(string Url, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (throwConnectionError)
            {
                throw new HttpRequestException("connection refused");
            }

            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri!.AbsoluteUri, body));

            var (status, bytes) = responses[request.RequestUri!.AbsolutePath];
            return new HttpResponseMessage(status) { Content = new ByteArrayContent(bytes) };
        }
    }
}
