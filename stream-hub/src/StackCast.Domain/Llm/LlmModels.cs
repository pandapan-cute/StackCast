using StackCast.Domain.StackChan;

namespace StackCast.Domain.Llm;

/// <summary>
/// キャラクターのペルソナ設定。空の項目はプロンプトから省略される。
/// </summary>
/// <param name="SystemPrompt">役割指示。空なら既定値を使う。</param>
/// <param name="CharacterSetting">キャラクター設定。</param>
/// <param name="EndingRule">語尾ルール。</param>
/// <param name="NgWords">禁止ワード。</param>
/// <param name="DailyTheme">今日のテーマ。</param>
/// <param name="SubThemes">サブテーマの候補。独り言のたびに 1 つ選び、今日のテーマと組み合わせる。</param>
public sealed record PersonaSettings(
    string SystemPrompt,
    string CharacterSetting,
    string EndingRule,
    IReadOnlyList<string> NgWords,
    string DailyTheme,
    IReadOnlyList<string> SubThemes);

/// <summary>視聴者のコメント 1 件。</summary>
/// <param name="Author">投稿者名。</param>
/// <param name="Text">コメント本文。</param>
public sealed record ViewerComment(string Author, string Text);

/// <summary>直前の会話 1 往復（コメントと AI の返答）。</summary>
/// <param name="Comment">視聴者のコメント。</param>
/// <param name="ResponseText">AI が返した本文。</param>
public sealed record ConversationTurn(ViewerComment Comment, string ResponseText);

/// <summary>LLM が返した返答と、それに合わせる StackChan の表情。</summary>
/// <param name="Text">読み上げ・字幕に使う返答本文。</param>
/// <param name="Expression">返答に合わせる表情。</param>
public sealed record ReplyDraft(string Text, StackChanExpression Expression);
