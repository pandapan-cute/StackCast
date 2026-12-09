using System.Text.RegularExpressions;
using StackCast.Domain.Common;

namespace StackCast.Infrastructure.YouTube;

/// <summary>視聴ページから取り出した Innertube 呼び出しに必要な値。</summary>
/// <param name="ApiKey">Innertube の API キー。</param>
/// <param name="ContextJson">Innertube の context（JSON オブジェクト）。</param>
/// <param name="Continuation">最初のチャット取得の継続トークン。</param>
public sealed record YouTubeWatchPageConfig(string ApiKey, string ContextJson, string Continuation);

/// <summary>
/// YouTube 視聴ページの HTML から Innertube の設定を取り出す。
/// </summary>
public static class YouTubeWatchPageParser
{
    private static readonly Regex ApiKeyPattern = new(@"""INNERTUBE_API_KEY""\s*:\s*""([^""]+)""", RegexOptions.Compiled);
    private static readonly Regex ContinuationPattern = new(@"""(?:continuation|continuationToken)""\s*:\s*""([^""]+)""", RegexOptions.Compiled);

    /// <summary>
    /// 視聴ページの HTML を解析する。配信中でない場合は継続トークンが無く失敗する。
    /// </summary>
    /// <param name="html">視聴ページの HTML。</param>
    public static Result<YouTubeWatchPageConfig> Parse(string html)
    {
        var apiKey = ApiKeyPattern.Match(html);
        if (!apiKey.Success)
        {
            return Result<YouTubeWatchPageConfig>.Failure(YouTubeCommentSource.Stage, "INNERTUBE_API_KEY が見つかりません。");
        }

        var contextJson = ExtractContextJson(html);
        if (contextJson is null)
        {
            return Result<YouTubeWatchPageConfig>.Failure(YouTubeCommentSource.Stage, "INNERTUBE_CONTEXT が見つかりません。");
        }

        var continuation = ContinuationPattern.Match(html);
        if (!continuation.Success)
        {
            return Result<YouTubeWatchPageConfig>.Failure(YouTubeCommentSource.Stage, "継続トークンが見つかりません。配信が開始されていない可能性があります。");
        }

        return Result<YouTubeWatchPageConfig>.Success(
            new YouTubeWatchPageConfig(apiKey.Groups[1].Value, contextJson, continuation.Groups[1].Value));
    }

    /// <summary>
    /// <c>"INNERTUBE_CONTEXT"</c> の直後にある JSON オブジェクトを、括弧の対応で切り出す。
    /// </summary>
    private static string? ExtractContextJson(string html)
    {
        var keyIndex = html.IndexOf("\"INNERTUBE_CONTEXT\"", StringComparison.Ordinal);
        if (keyIndex < 0)
        {
            return null;
        }

        var start = html.IndexOf('{', keyIndex);
        return start < 0 ? null : ExtractBalancedObject(html, start);
    }

    /// <summary>
    /// <paramref name="start"/> の <c>{</c> から対応する <c>}</c> までを返す。文字列リテラル内の括弧は数えない。
    /// </summary>
    private static string? ExtractBalancedObject(string text, int start)
    {
        var depth = 0;
        var inString = false;
        var escaped = false;

        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (c == '\\')
                {
                    escaped = true;
                }
                else if (c == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (c == '"')
            {
                inString = true;
            }
            else if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return text.Substring(start, i - start + 1);
                }
            }
        }

        return null;
    }
}
