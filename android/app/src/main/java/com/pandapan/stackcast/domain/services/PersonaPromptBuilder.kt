package com.pandapan.stackcast.domain.services

import com.pandapan.stackcast.domain.model.LiveComment
import com.pandapan.stackcast.domain.model.ConversationTurn
import com.pandapan.stackcast.domain.model.PersonaPrompt

/**
 * [PersonaPrompt] と [LiveComment]、直前の会話履歴を組み合わせて
 * LLM へ投入する単一テキストプロンプトを構築するドメインサービス。
 *
 * また、LLMが生成した応答テキストに対してキャラクターの語尾ルールを機械的に適用する
 * 後処理も担う。ドメイン層に属するため Android SDK には一切依存しない純粋 Kotlin で実装する。
 */
class PersonaPromptBuilder {

    /**
     * LLMへ入力する単一テキストプロンプトを構築する。
     *
     * システムプロンプト・キャラクター設定・語尾ルール・禁止ワード・直前の会話履歴・最新コメントを
     * 1つのテキストにまとめ、LLMがそのままプロンプトとして解釈できる形式で返す。
     *
     * @param persona 適用するキャラクターのペルソナ設定。
     * @param comment 応答対象となる最新のライブコメント。
     * @param conversationHistory 直前までの会話履歴 (コメントとAI返答の組、古い順)。
     * @return LLMに渡す単一テキストプロンプト。
     */
    fun buildPrompt(
        persona: PersonaPrompt,
        comment: LiveComment,
        conversationHistory: List<ConversationTurn> = emptyList()
    ): String {
        // 毎回送るプロンプトのトークン数を抑えるため、空の項目は見出しごと省略する。
        // 履歴は直近のやり取りだけ渡し、古い文脈で返答が引きずられないようにする。
        val recentHistory = conversationHistory.takeLast(MAX_PROMPT_HISTORY_TURNS)

        return buildString {
            appendLine(persona.systemPrompt.ifBlank { DEFAULT_SYSTEM_PROMPT })
            if (persona.characterSetting.isNotBlank()) {
                appendLine("【キャラクター】${persona.characterSetting}")
            }
            if (persona.endingRule.isNotBlank()) {
                appendLine("【語尾】${persona.endingRule}")
            }
            if (persona.ngWords.isNotEmpty()) {
                appendLine("【禁止】${persona.ngWords.joinToString(separator = "、")}")
            }
            if (persona.dailyTheme.isNotBlank()) {
                appendLine("【今日のテーマ】${persona.dailyTheme}")
            }
            if (recentHistory.isNotEmpty()) {
                appendLine("【直前の会話】")
                recentHistory.forEach { turn ->
                    appendLine("視聴者(${turn.comment.author}): ${turn.comment.text}")
                    appendLine("AI: ${turn.responseText}")
                }
            }
            appendLine("【最新コメント】")
            appendLine("${comment.author}: ${comment.text}")
            append(RESPONSE_RULE_TEXT)
        }
    }

    /**
     * コメントがない時間に配信者として話しかける発話用のプロンプトを構築する。
     *
     * 視聴者コメントの代わりに今日のテーマを話題として与え、短い独り言・呼びかけを生成させる。
     *
     * @param persona 適用するキャラクターのペルソナ設定。
     * @return LLMに渡す単一テキストプロンプト。
     */
    fun buildIdlePrompt(persona: PersonaPrompt): String {
        return buildString {
            appendLine(persona.systemPrompt.ifBlank { DEFAULT_SYSTEM_PROMPT })
            if (persona.characterSetting.isNotBlank()) {
                appendLine("【キャラクター】${persona.characterSetting}")
            }
            if (persona.endingRule.isNotBlank()) {
                appendLine("【語尾】${persona.endingRule}")
            }
            if (persona.ngWords.isNotEmpty()) {
                appendLine("【禁止】${persona.ngWords.joinToString(separator = "、")}")
            }
            appendLine("【状況】しばらくコメントが来ていない。")
            if (persona.dailyTheme.isNotBlank()) {
                appendLine("【今日のテーマ】${persona.dailyTheme}")
            }
            append(IDLE_RULE_TEXT)
        }
    }

    /**
     * LLMが生成した応答テキストに対して、ペルソナの語尾ルールを機械的に適用する。
     *
     * 応答テキストの末尾がすでに指定の語尾で終わっている場合は変更しない。
     * それ以外の場合は、末尾の句読点 (「。」「！」「？」等) を一旦取り除いたうえで
     * 語尾ルールの文字列を挿入し、句読点を再度末尾へ付与する。
     *
     * @param responseText LLMが生成した応答テキスト (加工前)。
     * @param persona 適用するキャラクターのペルソナ設定。
     * @return 語尾ルールが適用された応答テキスト。
     */
    fun applyToneEnding(responseText: String, persona: PersonaPrompt): String {
        val ending = persona.endingRule.trim()
        val trimmedResponse = normalizeResponseText(responseText)

        if (ending.isBlank() || trimmedResponse.isBlank()) {
            return trimmedResponse
        }

        val trailingPunctuation = TRAILING_PUNCTUATIONS.firstOrNull { trimmedResponse.endsWith(it) }
        val body = if (trailingPunctuation != null) {
            trimmedResponse.removeSuffix(trailingPunctuation)
        } else {
            trimmedResponse
        }

        // すでに指定の語尾で終わっている場合は二重付与を避ける。
        if (body.endsWith(ending)) {
            return trimmedResponse
        }

        return body + ending + (trailingPunctuation ?: "")
    }

    /**
     * LLM 応答の連続反復を簡易的に除去する。
     *
     * 同じ語句・同じ数字・同じ短い断片が区切り記号や空白を挟んで連続した場合は、
     * 先頭の1回だけを残して以降を落とす。生成崩壊時の「2022, 2022, 2022」や
     * 「私、私、私」のような反復を抑えるための後処理である。
     *
     * @param responseText LLM が生成した応答テキスト。
     * @return 連続反復を簡易除去した応答テキスト。
     */
    private fun normalizeResponseText(responseText: String): String {
        val trimmed = responseText.trim()
        if (trimmed.isBlank()) {
            return trimmed
        }
        return collapseConsecutiveDuplicateTokens(trimmed)
    }

    /**
     * 区切り記号や空白を挟んだ連続重複トークンを1つにまとめる。
     *
     * @param text 正規化対象の応答テキスト。
     * @return 連続する重複トークンを間引いた文字列。
     */
    private fun collapseConsecutiveDuplicateTokens(text: String): String {
        val matches = RESPONSE_TOKEN_PATTERN.findAll(text).toList()
        if (matches.isEmpty()) {
            return text
        }

        val builder = StringBuilder()
        var cursor = 0
        var lastEmittedToken: String? = null

        for (match in matches) {
            val token = match.value
            val separator = text.substring(cursor, match.range.first)
            val isDuplicate = token == lastEmittedToken && separator.all { it.isWhitespace() || it in SEPARATOR_CHARACTERS }

            if (isDuplicate) {
                cursor = match.range.last + 1
                continue
            }

            if (separator.any { !it.isWhitespace() }) {
                builder.append(separator)
            }
            builder.append(token)
            lastEmittedToken = token
            cursor = match.range.last + 1
        }

        builder.append(text.substring(cursor))
        return builder.toString().trim()
    }

    private companion object {
        /** プロンプトに含める直前の会話の最大件数。 */
        const val MAX_PROMPT_HISTORY_TURNS = 3

        /** 設定画面のシステムプロンプトが空の場合に使う既定の役割指示。 */
        const val DEFAULT_SYSTEM_PROMPT =
            "あなたはライブ配信のAIキャラクターです。視聴者のコメントに明るく親しみやすく答えてください。"

        /** 応答の品質ルール。重複指示を避け、文の途中切れと英語出力を防ぐ。 */
        const val RESPONSE_RULE_TEXT =
            "【ルール】\n" +
                "- 最新コメントに直接答える。質問には結論と具体的な答えを先に示す。\n" +
                "- 1〜2文の短い日本語の口語にする。文は必ず最後まで書き切る。\n" +
                "- 同じ語句や文を繰り返さない。英語では答えない。"

        /** アイドル発話時の品質ルール。視聴者への呼びかけとして短く自然な日本語にする。 */
        const val IDLE_RULE_TEXT =
            "【ルール】\n" +
                "- 視聴者に向けて、今日のテーマに沿った短い独り言か呼びかけを1〜2文で話す。\n" +
                "- 質問への回答ではないので、答えを求める形にしすぎない。\n" +
                "- 文は必ず最後まで書き切る。英語では話さない。"

        /** 語尾ルール適用時に一旦取り除き、後で付け直す句読点の一覧。 */
        val TRAILING_PUNCTUATIONS = listOf("。", "！", "？", "!", "?", ".", "、")

        /** 応答の反復除去でトークン扱いする文字の範囲。 */
        val RESPONSE_TOKEN_PATTERN = Regex("[0-9A-Za-z一-龯ぁ-ゔァ-ヴー々〆〤]+")

        /** 連続重複判定時に区切り記号として許容する文字。 */
        val SEPARATOR_CHARACTERS = setOf('、', '。', '，', '．', ',', '.', '！', '？', '!', '?', ' ', '\t', '\n', '\r', '・', '：', ':', '；', ';', '／', '/', '「', '」', '『', '』', '（', '）', '(', ')', '[', ']', '【', '】')
    }
}
