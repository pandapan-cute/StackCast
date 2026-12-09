using StackCast.Domain.Common;

namespace StackCast.Domain.Comments;

/// <summary>
/// 配信元からコメントを取得するポート。実装ごとに取得位置（継続トークン等）を保持する。
/// </summary>
public interface ICommentSource
{
    /// <summary>コメントの配信元プラットフォーム。</summary>
    CommentPlatform Platform { get; }

    /// <summary>
    /// 前回取得以降の新しいコメントを取得する。失敗は段階名付きの結果で返し、例外は外へ投げない。
    /// </summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    Task<Result<IReadOnlyList<LiveComment>>> FetchNewCommentsAsync(CancellationToken cancellationToken);
}
