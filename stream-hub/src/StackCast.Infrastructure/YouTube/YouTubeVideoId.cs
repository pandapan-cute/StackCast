using System.Text.RegularExpressions;

namespace StackCast.Infrastructure.YouTube;

/// <summary>
/// YouTube の配信 URL または動画 ID から 11 文字の動画 ID を取り出す。
/// </summary>
public static class YouTubeVideoId
{
    private static readonly Regex BareIdPattern = new("^[A-Za-z0-9_-]{11}$", RegexOptions.Compiled);
    private static readonly Regex UrlIdPattern = new(@"(?:[?&]v=|youtu\.be/|youtube\.com/live/)([A-Za-z0-9_-]{11})", RegexOptions.Compiled);

    /// <summary>
    /// 入力から動画 ID を取り出す。認識できなければ null を返す。
    /// </summary>
    /// <param name="input">動画 ID、または watch / youtu.be / live の URL。</param>
    public static string? Parse(string input)
    {
        var trimmed = input.Trim();
        if (BareIdPattern.IsMatch(trimmed))
        {
            return trimmed;
        }

        var match = UrlIdPattern.Match(trimmed);
        return match.Success ? match.Groups[1].Value : null;
    }
}
