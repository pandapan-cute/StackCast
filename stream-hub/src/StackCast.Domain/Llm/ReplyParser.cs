using System.Text.Json;
using StackCast.Domain.Common;
using StackCast.Domain.StackChan;

namespace StackCast.Domain.Llm;

/// <summary>
/// LLM が返した本文（構造化出力の JSON）を <see cref="ReplyDraft"/> に変換する。
/// JSON として読めない場合は本文全体を返答とし、表情は通常にする。
/// </summary>
public static class ReplyParser
{
    private const string Stage = "LLM応答解析";

    /// <summary>
    /// LLM の本文を解析する。
    /// </summary>
    /// <param name="rawText">LLM が返した本文。</param>
    public static Result<ReplyDraft> Parse(string rawText)
    {
        var trimmed = rawText.Trim();
        if (trimmed.Length == 0)
        {
            return Result<ReplyDraft>.Failure(Stage, "LLM の応答が空です。");
        }

        try
        {
            using var document = JsonDocument.Parse(trimmed);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("reply", out var replyElement)
                || replyElement.ValueKind != JsonValueKind.String)
            {
                return Fallback(trimmed);
            }

            var reply = replyElement.GetString()?.Trim() ?? string.Empty;
            if (reply.Length == 0)
            {
                return Result<ReplyDraft>.Failure(Stage, "返答本文が空です。");
            }

            return Result<ReplyDraft>.Success(new ReplyDraft(reply, ParseExpression(document.RootElement)));
        }
        catch (JsonException)
        {
            return Fallback(trimmed);
        }
    }

    private static Result<ReplyDraft> Fallback(string text) =>
        Result<ReplyDraft>.Success(new ReplyDraft(text, StackChanExpression.Neutral));

    /// <summary>
    /// <c>expression</c> を表情に変換する。範囲外や欠落は通常（Neutral）に丸める。
    /// </summary>
    private static StackChanExpression ParseExpression(JsonElement root)
    {
        if (!root.TryGetProperty("expression", out var element) || element.ValueKind != JsonValueKind.String)
        {
            return StackChanExpression.Neutral;
        }

        // Enum.TryParse は "7" のような数値文字列も受け付けるため、IsDefined で範囲を確認する。
        return Enum.TryParse<StackChanExpression>(element.GetString(), ignoreCase: true, out var expression)
               && Enum.IsDefined(expression)
            ? expression
            : StackChanExpression.Neutral;
    }
}
