using StackCast.Infrastructure.YouTube;

namespace StackCast.UnitTests.YouTube;

public class YouTubeWatchPageParserTests
{
    [Fact]
    public void 視聴ページからAPIキーと入れ子を含むcontextと継続トークンを取り出す()
    {
        const string html = """
            <script>ytcfg.set({"INNERTUBE_API_KEY":"KEY123","INNERTUBE_CONTEXT":{"client":{"hl":"}ja"}},"other":"x"});</script>
            <script>{"continuation":"CONT1"}</script>
            """;

        var result = YouTubeWatchPageParser.Parse(html);

        Assert.True(result.IsSuccess);
        Assert.Equal("KEY123", result.Value!.ApiKey);
        Assert.Equal("""{"client":{"hl":"}ja"}}""", result.Value.ContextJson);
        Assert.Equal("CONT1", result.Value.Continuation);
    }

    [Fact]
    public void 継続トークンが無い場合は失敗になる()
    {
        const string html = """<script>{"INNERTUBE_API_KEY":"KEY123","INNERTUBE_CONTEXT":{}}</script>""";

        var result = YouTubeWatchPageParser.Parse(html);

        Assert.False(result.IsSuccess);
        Assert.Equal("YouTubeコメント取得", result.Stage);
    }
}
