using System.Text.RegularExpressions;

namespace StackCast.Infrastructure.TikTok;

/// <summary>
/// 入力文字列（ユーザー名、@付きユーザー名、配信 URL）から TikTok のユーザー名を取り出す。
/// </summary>
public static partial class TikTokUsername
{
    /// <summary>
    /// 入力からユーザー名を取り出す。認識できない場合は null を返す。
    /// </summary>
    public static string? Parse(string input)
    {
        var trimmed = input.Trim();
        var match = UrlPattern().Match(trimmed);
        if (match.Success)
        {
            return match.Groups["name"].Value;
        }

        var bare = trimmed.TrimStart('@');
        return NamePattern().IsMatch(bare) ? bare : null;
    }

    [GeneratedRegex(@"tiktok\.com/@(?<name>[A-Za-z0-9._]+)", RegexOptions.IgnoreCase)]
    private static partial Regex UrlPattern();

    [GeneratedRegex(@"^[A-Za-z0-9._]{2,24}$")]
    private static partial Regex NamePattern();
}
