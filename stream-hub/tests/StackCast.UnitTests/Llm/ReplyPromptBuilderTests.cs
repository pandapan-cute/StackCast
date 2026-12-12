using StackCast.Domain.Llm;

namespace StackCast.UnitTests.Llm;

public class ReplyPromptBuilderTests
{
    private static readonly PersonaSettings NoEndingPersona = new("", "", "", [], "", []);

    [Fact]
    public void 独り言のプロンプトにはサブテーマが指定されたときだけ含まれる()
    {
        var persona = new PersonaSettings("", "", "", [], "今日はゲーム", []);

        var withSub = ReplyPromptBuilder.BuildIdlePrompt(persona, "夢の話");
        var withoutSub = ReplyPromptBuilder.BuildIdlePrompt(persona);

        Assert.Contains("【今日のテーマ】今日はゲーム", withSub);
        Assert.Contains("【サブテーマ】夢の話", withSub);
        Assert.DoesNotContain("【サブテーマ】", withoutSub);
    }

    [Fact]
    public void サブテーマは候補が空か空白だけならnullになる()
    {
        var random = new Random(0);

        Assert.Null(ReplyPromptBuilder.PickSubTheme([], random));
        Assert.Null(ReplyPromptBuilder.PickSubTheme(["", "  "], random));
    }

    [Fact]
    public void サブテーマは空の候補を除いた中から選ばれる()
    {
        var random = new Random(0);

        for (var i = 0; i < 20; i++)
        {
            Assert.Equal("休日", ReplyPromptBuilder.PickSubTheme(["", "休日", " "], random));
        }
    }

    [Fact]
    public void 直前の会話は直近3件だけがプロンプトに入る()
    {
        var history = Enumerable.Range(1, 5)
            .Select(i => new ConversationTurn(new ViewerComment("user", $"質問{i}"), $"回答{i}"))
            .ToList();

        var prompt = ReplyPromptBuilder.BuildPrompt(NoEndingPersona, new ViewerComment("user", "最新"), history);

        Assert.DoesNotContain("質問1", prompt);
        Assert.DoesNotContain("質問2", prompt);
        Assert.Contains("質問3", prompt);
        Assert.Contains("質問5", prompt);
    }

    [Fact]
    public void 語尾が既に付いている返答には語尾を二重に付けない()
    {
        var persona = new PersonaSettings("", "", "なのだ", [], "", []);

        var once = ReplyPromptBuilder.ApplyToneEnding("こんにちは。", persona);
        var twice = ReplyPromptBuilder.ApplyToneEnding(once, persona);

        Assert.Equal("こんにちはなのだ。", once);
        Assert.Equal(once, twice);
    }

    [Fact]
    public void 連続して重複する語句は先頭の1回だけ残す()
    {
        var result = ReplyPromptBuilder.ApplyToneEnding("2022、2022、テストです。", NoEndingPersona);

        Assert.Equal("2022、テストです。", result);
    }
}
