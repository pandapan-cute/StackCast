using StackCast.Domain.Llm;
using StackCast.Domain.StackChan;

namespace StackCast.UnitTests.Llm;

public class ReplyParserTests
{
    [Fact]
    public void 構造化JSONからreplyと表情を取り出す()
    {
        var result = ReplyParser.Parse("""{"reply":"こんにちは","expression":"happy"}""");

        Assert.True(result.IsSuccess);
        Assert.Equal("こんにちは", result.Value!.Text);
        Assert.Equal(StackChanExpression.Happy, result.Value.Expression);
    }

    [Theory]
    [InlineData("""{"reply":"やあ","expression":"7"}""")]
    [InlineData("""{"reply":"やあ","expression":"unknown"}""")]
    [InlineData("""{"reply":"やあ"}""")]
    public void 範囲外や欠落した表情は通常に丸める(string json)
    {
        var result = ReplyParser.Parse(json);

        Assert.True(result.IsSuccess);
        Assert.Equal(StackChanExpression.Neutral, result.Value!.Expression);
    }

    [Fact]
    public void JSONでない応答は本文全体を通常表情の返答として扱う()
    {
        var result = ReplyParser.Parse("ただのテキストです");

        Assert.True(result.IsSuccess);
        Assert.Equal("ただのテキストです", result.Value!.Text);
        Assert.Equal(StackChanExpression.Neutral, result.Value.Expression);
    }

    [Fact]
    public void 空の応答は失敗になる()
    {
        var result = ReplyParser.Parse("   ");

        Assert.False(result.IsSuccess);
        Assert.Equal("LLM応答解析", result.Stage);
    }
}
