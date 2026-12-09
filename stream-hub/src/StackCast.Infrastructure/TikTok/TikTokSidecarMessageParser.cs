using System.Text.Json;
using StackCast.Domain.Comments;

namespace StackCast.Infrastructure.TikTok;

/// <summary>
/// サイドカーから届く 1 行分の JSON イベント。
/// </summary>
public enum TikTokSidecarEventKind
{
    Chat,
    Status,
    Error,
    Unknown,
}

/// <summary>
/// サイドカーのイベント。Chat のときは Comment、Status/Error のときは Detail に内容が入る。
/// </summary>
public sealed record TikTokSidecarEvent(TikTokSidecarEventKind Kind, LiveComment? Comment, string? Detail);

/// <summary>
/// サイドカーの JSON メッセージを <see cref="TikTokSidecarEvent"/> に変換する。
/// </summary>
public static class TikTokSidecarMessageParser
{
    /// <summary>
    /// JSON 1 件を解析する。形式が不正な場合は Unknown を返す。
    /// </summary>
    /// <param name="json">サイドカーから受け取った JSON 文字列。</param>
    /// <param name="receivedAt">createTime が無い場合に使う受信時刻。</param>
    public static TikTokSidecarEvent Parse(string json, DateTimeOffset receivedAt)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var type = ReadString(root, "type");

        switch (type)
        {
            case "chat":
                return ParseChat(root, receivedAt);
            case "status":
                return new TikTokSidecarEvent(TikTokSidecarEventKind.Status, null, ReadString(root, "state"));
            case "error":
                return new TikTokSidecarEvent(TikTokSidecarEventKind.Error, null, ReadString(root, "message"));
            default:
                return new TikTokSidecarEvent(TikTokSidecarEventKind.Unknown, null, type);
        }
    }

    private static TikTokSidecarEvent ParseChat(JsonElement root, DateTimeOffset receivedAt)
    {
        var text = ReadString(root, "comment");
        if (string.IsNullOrWhiteSpace(text))
        {
            return new TikTokSidecarEvent(TikTokSidecarEventKind.Unknown, null, "chat without comment");
        }

        var author = ReadString(root, "nickname") ?? ReadString(root, "uniqueId") ?? "unknown";
        var msgId = ReadString(root, "msgId");
        var userId = ReadString(root, "userId") ?? "";
        var createTime = ReadString(root, "createTime");

        // msgId が無い場合は同一ユーザーの同一時刻・同一文を同じコメントとみなす。
        var id = msgId ?? $"{userId}:{createTime}:{text}";
        var receivedTime = long.TryParse(createTime, out var ms)
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
            : receivedAt;

        var comment = new LiveComment(CommentPlatform.TikTok, id, author, text, receivedTime);
        return new TikTokSidecarEvent(TikTokSidecarEventKind.Chat, comment, null);
    }

    private static string? ReadString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }
}
