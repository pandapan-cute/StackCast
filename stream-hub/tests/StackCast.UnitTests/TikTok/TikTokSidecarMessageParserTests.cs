using StackCast.Domain.Comments;
using StackCast.Infrastructure.TikTok;

namespace StackCast.UnitTests.TikTok;

public class TikTokSidecarMessageParserTests
{
    private static readonly DateTimeOffset ReceivedAt = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void chatメッセージはmsgIdと投稿時刻を使ってLiveCommentにする()
    {
        const string json = """
            {"type":"chat","msgId":"m1","userId":"u1","uniqueId":"alice_id","nickname":"Alice","comment":"こんにちは","createTime":"1700000000000"}
            """;

        var parsed = TikTokSidecarMessageParser.Parse(json, ReceivedAt);

        Assert.Equal(TikTokSidecarEventKind.Chat, parsed.Kind);
        Assert.NotNull(parsed.Comment);
        Assert.Equal(CommentPlatform.TikTok, parsed.Comment.Platform);
        Assert.Equal("m1", parsed.Comment.Id);
        Assert.Equal("Alice", parsed.Comment.Author);
        Assert.Equal("こんにちは", parsed.Comment.Text);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1700000000000), parsed.Comment.ReceivedAt);
    }

    [Fact]
    public void msgIdが無い場合はユーザーと時刻と本文からIDを作り_nicknameが無ければuniqueIdを使う()
    {
        const string json = """
            {"type":"chat","userId":"u9","uniqueId":"bob_id","comment":"hi","createTime":"1700000001000"}
            """;

        var parsed = TikTokSidecarMessageParser.Parse(json, ReceivedAt);

        Assert.NotNull(parsed.Comment);
        Assert.Equal("u9:1700000001000:hi", parsed.Comment.Id);
        Assert.Equal("bob_id", parsed.Comment.Author);
    }

    [Fact]
    public void memberメッセージは入室イベントのLiveCommentにする()
    {
        const string json = """
            {"type":"member","msgId":"j1","userId":"u2","uniqueId":"carol_id","nickname":"Carol","createTime":"1700000002000"}
            """;

        var parsed = TikTokSidecarMessageParser.Parse(json, ReceivedAt);

        Assert.Equal(TikTokSidecarEventKind.Join, parsed.Kind);
        Assert.NotNull(parsed.Comment);
        Assert.Equal(CommentKind.Join, parsed.Comment.Kind);
        Assert.Equal("j1", parsed.Comment.Id);
        Assert.Equal("Carol", parsed.Comment.Author);
    }

    [Fact]
    public void giftメッセージはギフト名と個数を含むGiftのLiveCommentにする()
    {
        const string json = """
            {"type":"gift","msgId":"g1","userId":"u3","uniqueId":"dave_id","nickname":"Dave","createTime":"1700000003000","giftName":"Rose","repeatCount":"3"}
            """;

        var parsed = TikTokSidecarMessageParser.Parse(json, ReceivedAt);

        Assert.Equal(TikTokSidecarEventKind.Gift, parsed.Kind);
        Assert.NotNull(parsed.Comment);
        Assert.Equal(CommentKind.Gift, parsed.Comment.Kind);
        Assert.Equal("g1", parsed.Comment.Id);
        Assert.Equal("Dave", parsed.Comment.Author);
        Assert.Equal("ギフト「Rose」×3を送りました", parsed.Comment.Text);
    }

    [Fact]
    public void statusとerrorは詳細文字列として返し_本文の無いchatはUnknownになる()
    {
        var status = TikTokSidecarMessageParser.Parse("""{"type":"status","state":"streamEnd"}""", ReceivedAt);
        var error = TikTokSidecarMessageParser.Parse("""{"type":"error","message":"ルームが見つかりません"}""", ReceivedAt);
        var emptyChat = TikTokSidecarMessageParser.Parse("""{"type":"chat","userId":"u1","comment":"  "}""", ReceivedAt);

        Assert.Equal(new TikTokSidecarEvent(TikTokSidecarEventKind.Status, null, "streamEnd"), status);
        Assert.Equal(new TikTokSidecarEvent(TikTokSidecarEventKind.Error, null, "ルームが見つかりません"), error);
        Assert.Equal(TikTokSidecarEventKind.Unknown, emptyChat.Kind);
    }
}
