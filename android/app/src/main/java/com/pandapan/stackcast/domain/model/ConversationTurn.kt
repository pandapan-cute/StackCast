package com.pandapan.stackcast.domain.model

/**
 * 視聴者コメントと、それに対するAIの返答を組み合わせた会話履歴の1往復。
 *
 * @property comment AI返答の対象となった視聴者コメント。
 * @property responseText コメントに対して生成されたAI返答。
 */
data class ConversationTurn(
    val comment: LiveComment,
    val responseText: String
)
