using StackCast.Infrastructure.TikTok;

namespace StackCast.UnitTests.TikTok;

public class TikTokUsernameTests
{
    [Theory]
    [InlineData("@some_user", "some_user")]
    [InlineData("some.user", "some.user")]
    [InlineData("https://www.tiktok.com/@some_user", "some_user")]
    public void ユーザー名_アットマーク付き_URLのいずれからもユーザー名を取り出す(string input, string expected)
    {
        Assert.Equal(expected, TikTokUsername.Parse(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("bad name!")]
    public void 空文字や不正な形式はnullを返す(string input)
    {
        Assert.Null(TikTokUsername.Parse(input));
    }
}
