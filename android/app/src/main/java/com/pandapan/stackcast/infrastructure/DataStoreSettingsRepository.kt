package com.pandapan.stackcast.infrastructure

import androidx.datastore.core.DataStore
import androidx.datastore.preferences.core.Preferences
import androidx.datastore.preferences.core.booleanPreferencesKey
import androidx.datastore.preferences.core.edit
import androidx.datastore.preferences.core.emptyPreferences
import androidx.datastore.preferences.core.intPreferencesKey
import androidx.datastore.preferences.core.stringPreferencesKey
import com.pandapan.stackcast.domain.model.AppSettings
import com.pandapan.stackcast.domain.model.BleConfig
import com.pandapan.stackcast.domain.model.GeminiConfig
import com.pandapan.stackcast.domain.model.LlmBackend
import com.pandapan.stackcast.domain.model.LlmModelConfig
import com.pandapan.stackcast.domain.model.PersonaPrompt
import com.pandapan.stackcast.domain.model.RtmpConfig
import com.pandapan.stackcast.domain.model.StreamProfile
import com.pandapan.stackcast.domain.ports.SettingsRepositoryPort
import java.io.IOException
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.catch
import kotlinx.coroutines.flow.map

/**
 * Jetpack DataStore (Preferences) を用いた [SettingsRepositoryPort] の実装。
 *
 * 配信プロファイルと、AI(ペルソナ) / BLE などの共通設定をPreferencesへ書き込み・読み出しする。
 * ドメイン層は本クラスの詳細を知らず、[SettingsRepositoryPort] インターフェース越しにのみ利用する。
 *
 * @property dataStore 設定値を保存する Preferences DataStore。
 *   本番環境では [settingsDataStore] (Context 拡張) から取得したインスタンスを渡す。
 *   テスト時には [androidx.datastore.preferences.core.PreferenceDataStoreFactory] で
 *   生成した一時ファイル用のインスタンスを注入できる。
 */
class DataStoreSettingsRepository(
    private val dataStore: DataStore<Preferences>
) : SettingsRepositoryPort {

    override fun observeSettings(): Flow<AppSettings> {
        return dataStore.data
            .catch { throwable ->
                // ファイル破損等の IOException 発生時はクラッシュさせず、空の設定として扱う。
                if (throwable is IOException) {
                    emit(emptyPreferences())
                } else {
                    throw throwable
                }
            }
            .map { preferences -> preferences.toAppSettings() }
    }

    override suspend fun saveSettings(settings: AppSettings) {
        val activeRtmpConfig = settings.activeStreamProfile.rtmpConfig
        dataStore.edit { preferences ->
            preferences[KEY_RTMP_URL] = activeRtmpConfig.rtmpUrl
            preferences[KEY_STREAM_KEY] = activeRtmpConfig.streamKey
            preferences[KEY_RESOLUTION] = activeRtmpConfig.resolution
            preferences[KEY_FRAME_RATE] = activeRtmpConfig.frameRate
            preferences[KEY_BITRATE_KBPS] = activeRtmpConfig.bitrateKbps
            preferences[KEY_STREAM_PROFILES] = StreamProfilePreferencesCodec.encode(settings.streamProfiles)
            preferences[KEY_ACTIVE_STREAM_PROFILE_ID] = settings.activeStreamProfileId

            preferences[KEY_SYSTEM_PROMPT] = settings.personaPrompt.systemPrompt
            preferences[KEY_CHARACTER_SETTING] = settings.personaPrompt.characterSetting
            preferences[KEY_ENDING_RULE] = settings.personaPrompt.endingRule
            preferences[KEY_NG_WORDS] = settings.personaPrompt.ngWords.joinToString(NG_WORDS_DELIMITER)
            preferences[KEY_DAILY_THEME] = settings.personaPrompt.dailyTheme

            preferences[KEY_BLE_DEVICE_ADDRESS] = settings.bleConfig.deviceAddress
            preferences[KEY_BLE_DEVICE_NAME] = settings.bleConfig.deviceName
            preferences[KEY_BLE_AUTO_RECONNECT] = settings.bleConfig.autoReconnect

            preferences[KEY_LLM_MODEL_URL] = settings.llmModelConfig.modelUrl
            preferences[KEY_LLM_HF_ACCESS_TOKEN] = settings.llmModelConfig.huggingFaceAccessToken
            preferences[KEY_YOUTUBE_MOCK_MODE] = settings.youtubeMockMode
            preferences[KEY_YOUTUBE_CONTINUATION] = settings.youtubeContinuation
            preferences[KEY_YOUTUBE_WATCH_URL] = settings.youtubeWatchUrl

            preferences[KEY_LLM_BACKEND] = settings.llmBackend.name
            preferences[KEY_GEMINI_API_KEY] = settings.geminiConfig.apiKey
            preferences[KEY_GEMINI_MODEL_NAME] = settings.geminiConfig.modelName
        }
    }

    /** Preferences の生データを [AppSettings] ドメインモデルへ変換する。 */
    private fun Preferences.toAppSettings(): AppSettings {
        val rtmpConfig = RtmpConfig(
            rtmpUrl = this[KEY_RTMP_URL] ?: "",
            streamKey = this[KEY_STREAM_KEY] ?: "",
            resolution = this[KEY_RESOLUTION] ?: RtmpConfig.DEFAULT_RESOLUTION,
            frameRate = this[KEY_FRAME_RATE] ?: RtmpConfig.DEFAULT_FRAME_RATE,
            bitrateKbps = this[KEY_BITRATE_KBPS] ?: RtmpConfig.DEFAULT_BITRATE_KBPS
        )

        val ngWordsRaw = this[KEY_NG_WORDS] ?: ""
        val personaPrompt = PersonaPrompt(
            systemPrompt = this[KEY_SYSTEM_PROMPT] ?: "",
            characterSetting = this[KEY_CHARACTER_SETTING] ?: "",
            endingRule = this[KEY_ENDING_RULE] ?: "",
            ngWords = if (ngWordsRaw.isBlank()) {
                emptyList()
            } else {
                ngWordsRaw.split(NG_WORDS_DELIMITER).map { it.trim() }.filter { it.isNotEmpty() }
            },
            dailyTheme = this[KEY_DAILY_THEME] ?: ""
        )

        val bleConfig = BleConfig(
            deviceAddress = this[KEY_BLE_DEVICE_ADDRESS] ?: "",
            deviceName = this[KEY_BLE_DEVICE_NAME] ?: "",
            autoReconnect = this[KEY_BLE_AUTO_RECONNECT] ?: true
        )

        val llmModelConfig = LlmModelConfig(
            modelUrl = this[KEY_LLM_MODEL_URL] ?: "",
            huggingFaceAccessToken = this[KEY_LLM_HF_ACCESS_TOKEN] ?: ""
        )

        return AppSettings(
            rtmpConfig = rtmpConfig,
            personaPrompt = personaPrompt,
            bleConfig = bleConfig,
            llmModelConfig = llmModelConfig,
            youtubeMockMode = this[KEY_YOUTUBE_MOCK_MODE] ?: true,
            youtubeContinuation = this[KEY_YOUTUBE_CONTINUATION] ?: "",
            youtubeWatchUrl = this[KEY_YOUTUBE_WATCH_URL] ?: "",
            llmBackend = this[KEY_LLM_BACKEND]
                ?.let { name -> LlmBackend.entries.firstOrNull { it.name == name } }
                ?: LlmBackend.LOCAL,
            geminiConfig = GeminiConfig(
                apiKey = this[KEY_GEMINI_API_KEY] ?: "",
                modelName = this[KEY_GEMINI_MODEL_NAME]
                    ?.takeIf { it.isNotBlank() }
                    ?: GeminiConfig.DEFAULT_MODEL_NAME
            ),
            streamProfiles = StreamProfilePreferencesCodec.decode(this[KEY_STREAM_PROFILES].orEmpty()),
            activeStreamProfileId = this[KEY_ACTIVE_STREAM_PROFILE_ID] ?: StreamProfile.DEFAULT_PROFILE_ID
        )
    }

    private companion object {
        /** NGワードリストを1つの文字列として保存する際の区切り文字。 */
        const val NG_WORDS_DELIMITER = ","

        val KEY_RTMP_URL = stringPreferencesKey("rtmp_url")
        val KEY_STREAM_KEY = stringPreferencesKey("stream_key")
        val KEY_RESOLUTION = stringPreferencesKey("resolution")
        val KEY_FRAME_RATE = intPreferencesKey("frame_rate")
        val KEY_BITRATE_KBPS = intPreferencesKey("bitrate_kbps")
        val KEY_STREAM_PROFILES = stringPreferencesKey("stream_profiles")
        val KEY_ACTIVE_STREAM_PROFILE_ID = stringPreferencesKey("active_stream_profile_id")

        val KEY_SYSTEM_PROMPT = stringPreferencesKey("system_prompt")
        val KEY_CHARACTER_SETTING = stringPreferencesKey("character_setting")
        val KEY_ENDING_RULE = stringPreferencesKey("ending_rule")
        val KEY_NG_WORDS = stringPreferencesKey("ng_words")
        val KEY_DAILY_THEME = stringPreferencesKey("daily_theme")

        val KEY_BLE_DEVICE_ADDRESS = stringPreferencesKey("ble_device_address")
        val KEY_BLE_DEVICE_NAME = stringPreferencesKey("ble_device_name")
        val KEY_BLE_AUTO_RECONNECT = booleanPreferencesKey("ble_auto_reconnect")

        val KEY_LLM_MODEL_URL = stringPreferencesKey("llm_model_url")
        val KEY_LLM_HF_ACCESS_TOKEN = stringPreferencesKey("llm_hf_access_token")
        val KEY_YOUTUBE_MOCK_MODE = booleanPreferencesKey("youtube_mock_mode")
        val KEY_YOUTUBE_CONTINUATION = stringPreferencesKey("youtube_continuation")
        val KEY_YOUTUBE_WATCH_URL = stringPreferencesKey("youtube_watch_url")
        val KEY_LLM_BACKEND = stringPreferencesKey("llm_backend")
        val KEY_GEMINI_API_KEY = stringPreferencesKey("gemini_api_key")
        val KEY_GEMINI_MODEL_NAME = stringPreferencesKey("gemini_model_name")
    }
}
