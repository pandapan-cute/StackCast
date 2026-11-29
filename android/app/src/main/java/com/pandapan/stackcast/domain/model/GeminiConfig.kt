package com.pandapan.stackcast.domain.model

/**
 * Gemini API を利用するための接続設定を表す値オブジェクト。
 *
 * ドメイン層に属するため Android SDK には依存しない。
 *
 * @property apiKey Gemini API キー。空文字の場合はGemini推論を実行できない。
 * @property modelName 使用するモデルコード (例: "gemini-3.8-flash")。
 */
data class GeminiConfig(
    val apiKey: String = "",
    val modelName: String = DEFAULT_MODEL_NAME
) {
    companion object {
        /** 既定で使用するモデルコード。 */
        const val DEFAULT_MODEL_NAME = "gemini-3.8-flash"
    }
}
