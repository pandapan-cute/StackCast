using System.Text.Json;
using StackCast.Domain.Comments;

namespace StackCast.Infrastructure.YouTube;

/// <summary>get_live_chat 1 回分の応答。次回取得用の継続トークンとコメントを持つ。</summary>
/// <param name="Continuation">次回取得に使う継続トークン。見つからなければ null。</param>
/// <param name="Comments">今回の応答に含まれるコメント（応答内の順）。</param>
public sealed record YouTubeChatPage(string? Continuation, IReadOnlyList<LiveComment> Comments);

/// <summary>
/// YouTube の get_live_chat 応答（JSON）を解析する。
/// </summary>
public static class YouTubeChatResponseParser
{
    /// <summary>
    /// 応答 JSON を解析する。本文が空のコメントや ID の無いコメントは読み飛ばす。
    /// </summary>
    /// <param name="json">get_live_chat の応答 JSON。</param>
    public static YouTubeChatPage Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var comments = new List<LiveComment>();
        string? continuation = null;
        Walk(document.RootElement, comments, ref continuation);
        return new YouTubeChatPage(continuation, comments);
    }

    /// <summary>
    /// JSON を文書順にたどり、最初の継続トークンと各コメントを集める。
    /// </summary>
    private static void Walk(JsonElement element, List<LiveComment> comments, ref string? continuation)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (continuation is null
                        && IsContinuationKey(property.Name)
                        && property.Value.ValueKind == JsonValueKind.String)
                    {
                        continuation = property.Value.GetString();
                    }

                    if (property.Name == "liveChatTextMessageRenderer")
                    {
                        var comment = ParseRenderer(property.Value);
                        if (comment is not null)
                        {
                            comments.Add(comment);
                        }
                    }

                    Walk(property.Value, comments, ref continuation);
                }

                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Walk(item, comments, ref continuation);
                }

                break;
        }
    }

    private static bool IsContinuationKey(string name) =>
        name is "continuation" or "continuationToken";

    /// <summary>
    /// <c>liveChatTextMessageRenderer</c> を <see cref="LiveComment"/> に変換する。ID か本文が無ければ null。
    /// </summary>
    private static LiveComment? ParseRenderer(JsonElement renderer)
    {
        if (renderer.ValueKind != JsonValueKind.Object
            || !renderer.TryGetProperty("id", out var idElement)
            || idElement.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var id = idElement.GetString();
        var text = ReadMessage(renderer);
        if (string.IsNullOrEmpty(id) || string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var author = ReadSimpleText(renderer, "authorName") ?? "不明";
        return new LiveComment(CommentPlatform.YouTube, id, author, text, ReadTimestamp(renderer));
    }

    /// <summary>
    /// <c>message</c> の <c>simpleText</c> または <c>runs[].text</c> を連結して返す。絵文字など text を持たない run は無視する。
    /// </summary>
    private static string? ReadMessage(JsonElement renderer)
    {
        if (!renderer.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (message.TryGetProperty("simpleText", out var simpleText) && simpleText.ValueKind == JsonValueKind.String)
        {
            return simpleText.GetString()?.Trim();
        }

        if (!message.TryGetProperty("runs", out var runs) || runs.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var builder = new System.Text.StringBuilder();
        foreach (var run in runs.EnumerateArray())
        {
            if (run.TryGetProperty("text", out var runText) && runText.ValueKind == JsonValueKind.String)
            {
                builder.Append(runText.GetString());
            }
        }

        return builder.ToString().Trim();
    }

    private static string? ReadSimpleText(JsonElement renderer, string propertyName)
    {
        if (renderer.TryGetProperty(propertyName, out var container)
            && container.ValueKind == JsonValueKind.Object
            && container.TryGetProperty("simpleText", out var simpleText)
            && simpleText.ValueKind == JsonValueKind.String)
        {
            return simpleText.GetString();
        }

        return null;
    }

    /// <summary>
    /// <c>timestampUsec</c>（マイクロ秒の文字列）を時刻にする。無ければ現在時刻。
    /// </summary>
    private static DateTimeOffset ReadTimestamp(JsonElement renderer)
    {
        if (renderer.TryGetProperty("timestampUsec", out var timestamp)
            && timestamp.ValueKind == JsonValueKind.String
            && long.TryParse(timestamp.GetString(), out var microseconds))
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(microseconds / 1000);
        }

        return DateTimeOffset.UtcNow;
    }
}
