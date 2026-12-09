using StackCast.Domain.Common;

namespace StackCast.Domain.Subtitle;

/// <summary>
/// 配信画面に表示する字幕カード。視聴者コメントは省略できる（手動の返答テストなど）。
/// </summary>
/// <param name="AuthorName">コメントした視聴者の名前。コメントが無い場合は null。</param>
/// <param name="CommentText">視聴者のコメント本文。コメントが無い場合は null。</param>
/// <param name="ReplyText">ｽﾀｯｸﾁｬﾝの返答本文。</param>
public sealed record SubtitleCard(string? AuthorName, string? CommentText, string ReplyText);

/// <summary>
/// 字幕カードを配信画面へ送る出力先。表示側は OBS のブラウザソースを想定する。
/// </summary>
public interface ISubtitleSink
{
    /// <summary>字幕カードを表示する。</summary>
    /// <param name="card">表示する字幕カード。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>送信結果。失敗時は段階名と原因を持つ。</returns>
    Task<Result> ShowAsync(SubtitleCard card, CancellationToken cancellationToken);

    /// <summary>表示中の字幕を消去する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>送信結果。失敗時は段階名と原因を持つ。</returns>
    Task<Result> ClearAsync(CancellationToken cancellationToken);
}
