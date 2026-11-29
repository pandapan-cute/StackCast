package com.pandapan.stackcast.domain.model

/**
 * 応答生成に使用するLLMの接続先を表す列挙型。
 *
 * [LOCAL] はオンデバイスの MediaPipe GenAI、[GEMINI] は Gemini API (クラウド) を指す。
 * 設定画面で切り替え、配信開始時にインフラ層の対応する実装を選択する。
 */
enum class LlmBackend {
    /** 端末上の MediaPipe GenAI モデルで推論する。 */
    LOCAL,

    /** Gemini API へHTTPリクエストを送って推論する。 */
    GEMINI
}
