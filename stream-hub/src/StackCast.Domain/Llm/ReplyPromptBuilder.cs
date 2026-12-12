using System.Text;
using System.Text.RegularExpressions;

namespace StackCast.Domain.Llm;

/// <summary>
/// ペルソナ設定とコメントから LLM 用のプロンプトを組み立て、返答に語尾ルールを適用する。
/// 旧 Android 版 PersonaPromptBuilder の移植。
/// </summary>
public static class ReplyPromptBuilder
{
    /// <summary>プロンプトに含める直前の会話の最大件数。</summary>
    private const int MaxPromptHistoryTurns = 3;

    /// <summary>役割指示が空のときに使う既定値。</summary>
    private const string DefaultSystemPrompt =
        "あなたはライブ配信のAIキャラクターです。視聴者のコメントに明るく親しみやすく答えてください。";

    private const string ResponseRuleText =
        "【ルール】\n" +
        "- 最新コメントに直接答える。質問には結論と具体的な答えを先に示す。\n" +
        "- 1〜2文の短い日本語の口語にする。文は必ず最後まで書き切る。\n" +
        "- 同じ語句や文を繰り返さない。英語では答えない。";

    private const string IdleRuleText =
        "【ルール】\n" +
        "- 視聴者に向けて、今日のテーマ（サブテーマがあれば組み合わせて）に沿った短い独り言か呼びかけを1〜2文で話す。\n" +
        "- 質問への回答ではないので、答えを求める形にしすぎない。\n" +
        "- 文は必ず最後まで書き切る。英語では話さない。";

    private const string JoinRuleText =
        "【ルール】\n" +
        "- 入室してくれた人の名前を呼び、「見てくれてありがとう」と歓迎する。\n" +
        "- 今日のテーマを一言添えて、話の入り口を作る。\n" +
        "- 1〜2文の短い日本語の口語にする。文は必ず最後まで書き切る。英語では話さない。";

    private const string GiftRuleText =
        "【ルール】\n" +
        "- ギフトを送ってくれた人の名前を呼び、ギフトのお礼を言う。\n" +
        "- 嬉しさが伝わるように、短く元気な口調にする。\n" +
        "- 1〜2文の短い日本語の口語にする。文は必ず最後まで書き切る。英語では話さない。";

    /// <summary>語尾ルール適用時に一旦取り除き、後で付け直す句読点。</summary>
    private static readonly string[] TrailingPunctuations = ["。", "！", "？", "!", "?", ".", "、"];

    /// <summary>連続重複判定でトークンとみなす文字の並び。</summary>
    private static readonly Regex TokenPattern = new("[0-9A-Za-z一-龯ぁ-ゔァ-ヴー々〆〤]+", RegexOptions.Compiled);

    /// <summary>連続重複判定で区切りとして許容する文字。</summary>
    private static readonly HashSet<char> SeparatorCharacters =
    [
        '、', '。', '，', '．', ',', '.', '！', '？', '!', '?', ' ', '\t', '\n', '\r', '・', '：', ':',
        '；', ';', '／', '/', '「', '」', '『', '』', '（', '）', '(', ')', '[', ']', '【', '】'
    ];

    /// <summary>
    /// 視聴者コメントへの返答用プロンプトを組み立てる。
    /// </summary>
    /// <param name="persona">ペルソナ設定。</param>
    /// <param name="comment">応答対象のコメント。</param>
    /// <param name="history">直前までの会話（古い順）。直近 3 件だけを使う。</param>
    public static string BuildPrompt(PersonaSettings persona, ViewerComment comment, IReadOnlyList<ConversationTurn> history)
    {
        var builder = new StringBuilder();
        AppendPersonaSections(builder, persona);

        var recentHistory = history.TakeLast(MaxPromptHistoryTurns).ToList();
        if (recentHistory.Count > 0)
        {
            builder.AppendLine("【直前の会話】");
            foreach (var turn in recentHistory)
            {
                builder.AppendLine($"視聴者({turn.Comment.Author}): {turn.Comment.Text}");
                builder.AppendLine($"AI: {turn.ResponseText}");
            }
        }

        builder.AppendLine("【最新コメント】");
        builder.AppendLine($"{comment.Author}: {comment.Text}");
        builder.Append(ResponseRuleText);
        return builder.ToString();
    }

    /// <summary>
    /// コメントがない時間に、今日のテーマ（と指定があればサブテーマ）を話題とした独り言用のプロンプトを組み立てる。
    /// </summary>
    /// <param name="persona">ペルソナ設定。</param>
    /// <param name="subTheme">今回の独り言に組み合わせるサブテーマ。null なら今日のテーマだけを使う。</param>
    public static string BuildIdlePrompt(PersonaSettings persona, string? subTheme = null)
    {
        var builder = new StringBuilder();
        AppendPersonaSections(builder, persona);
        builder.AppendLine("【状況】しばらくコメントが来ていない。");
        if (!string.IsNullOrWhiteSpace(persona.DailyTheme))
        {
            builder.AppendLine($"【今日のテーマ】{persona.DailyTheme}");
        }

        if (!string.IsNullOrWhiteSpace(subTheme))
        {
            builder.AppendLine($"【サブテーマ】{subTheme}");
        }

        builder.Append(IdleRuleText);
        return builder.ToString();
    }

    /// <summary>
    /// サブテーマの候補から空の項目を除き、ランダムに 1 つ選ぶ。候補が無ければ null を返す。
    /// </summary>
    /// <param name="subThemes">サブテーマの候補。</param>
    /// <param name="random">乱数源。</param>
    public static string? PickSubTheme(IReadOnlyList<string> subThemes, Random random)
    {
        var candidates = subThemes.Where(theme => !string.IsNullOrWhiteSpace(theme)).ToList();
        return candidates.Count == 0 ? null : candidates[random.Next(candidates.Count)];
    }

    /// <summary>
    /// 入室した視聴者を歓迎し、今日のテーマに話を繋げるためのプロンプトを組み立てる。
    /// </summary>
    /// <param name="persona">ペルソナ設定（今日のテーマを含む）。</param>
    /// <param name="viewerName">入室した視聴者の表示名。</param>
    public static string BuildJoinPrompt(PersonaSettings persona, string viewerName)
    {
        var builder = new StringBuilder();
        AppendPersonaSections(builder, persona);
        builder.AppendLine($"【状況】{viewerName} さんが配信に入室した。");
        builder.Append(JoinRuleText);
        return builder.ToString();
    }

    /// <summary>
    /// ギフトを送ってくれた視聴者へのお礼用プロンプトを組み立てる。
    /// </summary>
    /// <param name="persona">ペルソナ設定。</param>
    /// <param name="viewerName">ギフトを送った視聴者の表示名。</param>
    /// <param name="giftText">ギフトの内容（例: ギフト「バラ」×3を送りました）。</param>
    public static string BuildGiftPrompt(PersonaSettings persona, string viewerName, string giftText)
    {
        var builder = new StringBuilder();
        AppendPersonaSections(builder, persona);
        builder.AppendLine($"【状況】{viewerName} さんが{giftText}。");
        builder.Append(GiftRuleText);
        return builder.ToString();
    }

    /// <summary>
    /// 返答に語尾ルールを適用する。末尾の句読点を外して語尾を入れ、句読点を付け直す。
    /// 既に語尾で終わっている場合は二重に付けない。連続する重複トークンも除去する。
    /// </summary>
    /// <param name="responseText">LLM が返した本文。</param>
    /// <param name="persona">ペルソナ設定。</param>
    public static string ApplyToneEnding(string responseText, PersonaSettings persona)
    {
        var ending = persona.EndingRule.Trim();
        var normalized = CollapseConsecutiveDuplicateTokens(responseText.Trim());

        if (ending.Length == 0 || normalized.Length == 0)
        {
            return normalized;
        }

        var punctuation = TrailingPunctuations.FirstOrDefault(p => normalized.EndsWith(p, StringComparison.Ordinal));
        var body = punctuation is null ? normalized : normalized[..^punctuation.Length];

        if (body.EndsWith(ending, StringComparison.Ordinal))
        {
            return normalized;
        }

        return body + ending + (punctuation ?? string.Empty);
    }

    private static void AppendPersonaSections(StringBuilder builder, PersonaSettings persona)
    {
        builder.AppendLine(string.IsNullOrWhiteSpace(persona.SystemPrompt) ? DefaultSystemPrompt : persona.SystemPrompt);
        if (!string.IsNullOrWhiteSpace(persona.CharacterSetting))
        {
            builder.AppendLine($"【キャラクター】{persona.CharacterSetting}");
        }

        if (!string.IsNullOrWhiteSpace(persona.EndingRule))
        {
            builder.AppendLine($"【語尾】{persona.EndingRule}");
        }

        if (persona.NgWords.Count > 0)
        {
            builder.AppendLine($"【禁止】{string.Join("、", persona.NgWords)}");
        }

        if (!string.IsNullOrWhiteSpace(persona.DailyTheme))
        {
            builder.AppendLine($"【今日のテーマ】{persona.DailyTheme}");
        }
    }

    /// <summary>
    /// 区切り記号や空白を挟んで同じトークンが連続した場合、先頭の 1 回だけを残す。
    /// 生成崩壊による「2022, 2022, 2022」のような反復を抑える。
    /// </summary>
    private static string CollapseConsecutiveDuplicateTokens(string text)
    {
        var matches = TokenPattern.Matches(text);
        if (matches.Count == 0)
        {
            return text;
        }

        var builder = new StringBuilder();
        var cursor = 0;
        string? lastEmittedToken = null;

        foreach (Match match in matches)
        {
            var separator = text[cursor..match.Index];
            cursor = match.Index + match.Length;

            var isDuplicate = match.Value == lastEmittedToken && separator.All(c => char.IsWhiteSpace(c) || SeparatorCharacters.Contains(c));
            if (isDuplicate)
            {
                continue;
            }

            if (separator.Any(c => !char.IsWhiteSpace(c)))
            {
                builder.Append(separator);
            }

            builder.Append(match.Value);
            lastEmittedToken = match.Value;
        }

        builder.Append(text[cursor..]);
        return builder.ToString().Trim();
    }
}
