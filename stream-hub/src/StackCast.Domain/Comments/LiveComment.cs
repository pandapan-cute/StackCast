namespace StackCast.Domain.Comments;

/// <summary>コメントの配信元プラットフォーム。</summary>
public enum CommentPlatform
{
    /// <summary>YouTube Live。</summary>
    YouTube,

    /// <summary>TikTok LIVE。</summary>
    TikTok,
}

/// <summary>配信元から取得した視聴者コメント 1 件。</summary>
/// <param name="Platform">配信元プラットフォーム。</param>
/// <param name="Id">配信元が付けるコメント ID。重複排除に使う。</param>
/// <param name="Author">投稿者の表示名。</param>
/// <param name="Text">コメント本文。</param>
/// <param name="ReceivedAt">コメントの投稿時刻。</param>
public sealed record LiveComment(
    CommentPlatform Platform,
    string Id,
    string Author,
    string Text,
    DateTimeOffset ReceivedAt);
