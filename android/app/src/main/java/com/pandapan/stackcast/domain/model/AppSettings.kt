package com.pandapan.stackcast.domain.model

/**
 * 設定画面で管理する全設定をまとめた集約ルート的な値オブジェクト。
 *
 * 配信設定・AI(ペルソナ)設定・BLE設定の3つの値オブジェクトを束ね、
 * `SettingsRepositoryPort` の入出力単位として扱う。
 *
 * @property rtmpConfig 配信 (RTMP) 設定。
 * @property personaPrompt AIキャラクターのペルソナ設定。
 * @property bleConfig ｽﾀｯｸﾁｬﾝ BLE 接続設定。
 * @property llmModelConfig オンデバイスLLMモデルファイルのダウンロード設定。
 * @property youtubeMockMode YouTubeの代わりにモックコメントを使うかどうか。
 * @property youtubeContinuation Innertubeチャット取得に使う継続トークン。
 * @property youtubeWatchUrl YouTube Liveのwatch URL。
 * @property llmBackend 応答生成に使うLLMの接続先 (ローカル / Gemini API)。
 * @property geminiConfig Gemini API の接続設定。[llmBackend] が [LlmBackend.GEMINI] の場合に使用する。
 */
data class AppSettings(
    val rtmpConfig: RtmpConfig = RtmpConfig(),
    val personaPrompt: PersonaPrompt = PersonaPrompt(),
    val bleConfig: BleConfig = BleConfig(),
    val llmModelConfig: LlmModelConfig = LlmModelConfig(),
    val youtubeMockMode: Boolean = true,
    val youtubeContinuation: String = "",
    val youtubeWatchUrl: String = "",
    val llmBackend: LlmBackend = LlmBackend.LOCAL,
    val geminiConfig: GeminiConfig = GeminiConfig()
)
