package com.pandapan.stackcast.domain.model

/**
 * 設定画面で管理する全設定をまとめた集約ルート的な値オブジェクト。
 *
 * 配信プロファイルと共通のAI(ペルソナ)・BLE設定を束ね、
 * `SettingsRepositoryPort` の入出力単位として扱う。
 *
 * @property rtmpConfig 選択中プロファイルのRTMP設定。旧設定との互換用に保持する。
 * @property personaPrompt AIキャラクターのペルソナ設定。
 * @property bleConfig ｽﾀｯｸﾁｬﾝ BLE 接続設定。
 * @property llmModelConfig オンデバイスLLMモデルファイルのダウンロード設定。
 * @property youtubeMockMode YouTubeの代わりにモックコメントを使うかどうか。
 * @property youtubeContinuation Innertubeチャット取得に使う継続トークン。
 * @property youtubeWatchUrl YouTube Liveのwatch URL。
 * @property llmBackend 応答生成に使うLLMの接続先 (ローカル / Gemini API)。
 * @property geminiConfig Gemini API の接続設定。[llmBackend] が [LlmBackend.GEMINI] の場合に使用する。
 * @property streamProfiles 保存済み配信プロファイル。旧設定との互換用に空の場合は [rtmpConfig] から表示用を生成する。
 * @property activeStreamProfileId 現在選択されている配信プロファイルID。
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
    val geminiConfig: GeminiConfig = GeminiConfig(),
    val streamProfiles: List<StreamProfile> = emptyList(),
    val activeStreamProfileId: String = StreamProfile.DEFAULT_PROFILE_ID
) {
    /** 旧形式のRTMP設定も含め、画面や配信処理で利用できるプロファイル一覧。 */
    val profilesForUse: List<StreamProfile>
        get() = streamProfiles.ifEmpty { listOf(StreamProfile.legacy(rtmpConfig)) }

    /** 選択中プロファイル。IDが見つからない場合は一覧の先頭へ安全に切り替える。 */
    val activeStreamProfile: StreamProfile
        get() = profilesForUse.firstOrNull { it.id == activeStreamProfileId } ?: profilesForUse.first()
}
