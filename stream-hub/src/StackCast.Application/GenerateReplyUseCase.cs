using StackCast.Domain.Common;
using StackCast.Domain.Llm;

namespace StackCast.Application;

/// <summary>
/// 視聴者コメントへの返答を生成する。プロンプト構築、LLM 呼び出し、応答解析、語尾ルール適用を順に行う。
/// </summary>
public sealed class GenerateReplyUseCase
{
    private readonly ILlmClient _llmClient;

    /// <summary>
    /// ユースケースを作る。
    /// </summary>
    /// <param name="llmClient">返答生成に使う LLM クライアント。</param>
    public GenerateReplyUseCase(ILlmClient llmClient)
    {
        _llmClient = llmClient;
    }

    /// <summary>
    /// 返答を生成する。失敗は段階名付きの <see cref="Result{T}"/> で返す。
    /// </summary>
    /// <param name="persona">ペルソナ設定。</param>
    /// <param name="comment">応答対象のコメント。</param>
    /// <param name="history">直前までの会話（古い順）。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    public async Task<Result<ReplyDraft>> ExecuteAsync(
        PersonaSettings persona,
        ViewerComment comment,
        IReadOnlyList<ConversationTurn> history,
        CancellationToken cancellationToken)
    {
        var prompt = ReplyPromptBuilder.BuildPrompt(persona, comment, history);
        return await GenerateDraftAsync(prompt, persona, cancellationToken);
    }

    /// <summary>
    /// コメントがない時間の独り言を、今日のテーマを元に生成する。
    /// </summary>
    /// <param name="persona">ペルソナ設定（今日のテーマを含む）。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    public async Task<Result<ReplyDraft>> GenerateIdleAsync(PersonaSettings persona, CancellationToken cancellationToken)
    {
        var subTheme = ReplyPromptBuilder.PickSubTheme(persona.SubThemes, Random.Shared);
        var prompt = ReplyPromptBuilder.BuildIdlePrompt(persona, subTheme);
        return await GenerateDraftAsync(prompt, persona, cancellationToken);
    }

    /// <summary>
    /// 入室した視聴者への歓迎と、今日のテーマへの導入を生成する。
    /// </summary>
    /// <param name="persona">ペルソナ設定（今日のテーマを含む）。</param>
    /// <param name="viewerName">入室した視聴者の表示名。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    public async Task<Result<ReplyDraft>> GenerateJoinGreetingAsync(
        PersonaSettings persona,
        string viewerName,
        CancellationToken cancellationToken)
    {
        var prompt = ReplyPromptBuilder.BuildJoinPrompt(persona, viewerName);
        return await GenerateDraftAsync(prompt, persona, cancellationToken);
    }

    /// <summary>
    /// ギフトを送ってくれた視聴者へのお礼を生成する。
    /// </summary>
    /// <param name="persona">ペルソナ設定（今日のテーマを含む）。</param>
    /// <param name="viewerName">ギフトを送った視聴者の表示名。</param>
    /// <param name="giftText">ギフトの内容。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    public async Task<Result<ReplyDraft>> GenerateGiftThanksAsync(
        PersonaSettings persona,
        string viewerName,
        string giftText,
        CancellationToken cancellationToken)
    {
        var prompt = ReplyPromptBuilder.BuildGiftPrompt(persona, viewerName, giftText);
        return await GenerateDraftAsync(prompt, persona, cancellationToken);
    }

    private async Task<Result<ReplyDraft>> GenerateDraftAsync(string prompt, PersonaSettings persona, CancellationToken cancellationToken)
    {
        var generated = await _llmClient.GenerateReplyJsonAsync(prompt, cancellationToken);
        if (!generated.IsSuccess || generated.Value is null)
        {
            return Result<ReplyDraft>.Failure(generated.Stage ?? "LLM応答生成", generated.Error ?? "不明なエラー");
        }

        var parsed = ReplyParser.Parse(generated.Value);
        if (!parsed.IsSuccess || parsed.Value is null)
        {
            return Result<ReplyDraft>.Failure(parsed.Stage ?? "LLM応答解析", parsed.Error ?? "不明なエラー");
        }

        var text = ReplyPromptBuilder.ApplyToneEnding(parsed.Value.Text, persona);
        return Result<ReplyDraft>.Success(parsed.Value with { Text = text });
    }
}
