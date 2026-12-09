using StackCast.Domain.Common;

namespace StackCast.Domain.Llm;

/// <summary>
/// LLM への返答生成のポート。実装は Infrastructure にあり、Gemini 以外への差し替えはここで行う。
/// 例外を外へ投げず、失敗は <see cref="Result{T}"/> で返す。
/// </summary>
public interface ILlmClient
{
    /// <summary>
    /// プロンプトを送り、返答 JSON（<c>reply</c> と <c>expression</c>）の文字列を受け取る。
    /// </summary>
    /// <param name="prompt">LLM に渡す単一テキストプロンプト。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    Task<Result<string>> GenerateReplyJsonAsync(string prompt, CancellationToken cancellationToken);
}
