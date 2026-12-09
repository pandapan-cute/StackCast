using StackCast.Domain.Comments;
using StackCast.Infrastructure.YouTube;

namespace StackCast.UnitTests.YouTube;

public class YouTubeChatResponseParserTests
{
    [Fact]
    public void テキストのコメントと次の継続トークンを取り出し_IDや本文が無い項目は読み飛ばす()
    {
        const string json = """
            {"continuationContents":{"liveChatContinuation":{
              "continuations":[{"timedContinuationData":{"continuation":"NEXT"}}],
              "actions":[
                {"addChatItemAction":{"item":{"liveChatTextMessageRenderer":{"id":"c1","timestampUsec":"1700000000000000","authorName":{"simpleText":"alice"},"message":{"runs":[{"text":"こんにちは"}]}}}}},
                {"addChatItemAction":{"item":{"liveChatTextMessageRenderer":{"authorName":{"simpleText":"noid"},"message":{"simpleText":"x"}}}}},
                {"addChatItemAction":{"item":{"liveChatTextMessageRenderer":{"id":"c2","authorName":{"simpleText":"bob"},"message":{"runs":[{"text":"hi "},{"emoji":{}},{"text":"there"}]}}}}}
              ]}}}
            """;

        var page = YouTubeChatResponseParser.Parse(json);

        Assert.Equal("NEXT", page.Continuation);
        Assert.Collection(
            page.Comments,
            first =>
            {
                Assert.Equal(CommentPlatform.YouTube, first.Platform);
                Assert.Equal("c1", first.Id);
                Assert.Equal("alice", first.Author);
                Assert.Equal("こんにちは", first.Text);
            },
            second =>
            {
                Assert.Equal("c2", second.Id);
                Assert.Equal("hi there", second.Text);
            });
    }
}
