namespace StackCast.Domain.Comments;

/// <summary>コメントの配信元プラットフォーム。</summary>
public enum CommentPlatform
{
    /// <summary>YouTube Live。</summary>
    YouTube,

    /// <summary>TikTok LIVE。</summary>
    TikTok,
}

/// <summary>視聴者イベントの種類。</summary>
public enum CommentKind
{
    /// <summary>通常のチャット投稿。</summary>
    Chat,

    /// <summary>配信への入室。</summary>
    Join,

    /// <summary>ギフトの送信。</summary>
    Gift,
}

/// <summary>配信元から取得した視聴者コメント 1 件。</summary>
/// <param name="Platform">配信元プラットフォーム。</param>
/// <param name="Id">配信元が付けるコメント ID。重複排除に使う。</param>
/// <param name="Author">投稿者の表示名。</param>
/// <param name="Text">コメント本文。入室の場合は表示用の文言。</param>
/// <param name="ReceivedAt">コメントの投稿時刻。</param>
/// <param name="Kind">チャットか入室か。</param>
public sealed record LiveComment(
    CommentPlatform Platform,
    string Id,
    string Author,
    string Text,
    DateTimeOffset ReceivedAt,
    CommentKind Kind = CommentKind.Chat);
