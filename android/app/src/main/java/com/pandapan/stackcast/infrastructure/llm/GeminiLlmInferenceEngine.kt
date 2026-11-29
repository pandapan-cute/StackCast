package com.pandapan.stackcast.infrastructure.llm

import com.pandapan.stackcast.domain.model.GeminiConfig
import com.pandapan.stackcast.domain.ports.LlmInferencePort
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONArray
import org.json.JSONObject

/**
 * Gemini API (`generateContent`) を用いたクラウドLLM推論エンジン。[LlmInferencePort] のクラウド実装。
 *
 * [MediaPipeLlmInferenceEngine] と同じポートを実装するため、ユースケース側の変更は不要。
 * APIキーは URL ではなく `x-goog-api-key` ヘッダで送信し、ログやURLに残らないようにする。
 * キー未設定・通信失敗・HTTPエラー時は例外を送出せず [Result.failure] を返す。
 *
 * @property apiKey Gemini API キー。空文字の場合は推論せず失敗を返す。
 * @property modelName 使用するモデルコード (例: "gemini-3.8-flash")。
 * @property client HTTP通信に使う OkHttp クライアント。
 * @property maxOutputTokens 応答の最大トークン数。思考モデルは思考過程もこの上限を消費するため、短文でも余裕を持たせる。
 */
class GeminiLlmInferenceEngine(
    private val apiKey: String,
    private val modelName: String = GeminiConfig.DEFAULT_MODEL_NAME,
    private val client: OkHttpClient = DEFAULT_CLIENT,
    private val maxOutputTokens: Int = DEFAULT_MAX_OUTPUT_TOKENS
) : LlmInferencePort {

    override suspend fun generateResponse(prompt: String): Result<String> {
        return withContext(Dispatchers.IO) {
            runCatching {
                check(apiKey.isNotBlank()) { "Gemini APIキーが未設定です。設定画面で入力してください。" }

                val request = Request.Builder()
                    .url("$ENDPOINT_BASE/$modelName:generateContent")
                    .header("x-goog-api-key", apiKey)
                    .post(buildRequestBody(prompt).toRequestBody(JSON_MEDIA_TYPE))
                    .build()

                client.newCall(request).execute().use { response ->
                    val body = response.body?.string().orEmpty()
                    check(response.isSuccessful) {
                        "Gemini APIエラー: HTTP ${response.code} ${body.take(MAX_ERROR_BODY_LENGTH)}"
                    }
                    parseResponseText(body)
                }
            }
        }
    }

    /** APIキーが設定されていれば推論可能とみなす (ローカルモデルのような事前読み込みは不要)。 */
    override fun isModelLoaded(): Boolean = apiKey.isNotBlank()

    /**
     * 単一のユーザーメッセージを含む generateContent 用のリクエストJSONを組み立てる。
     *
     * @param prompt LLMへ入力するプロンプト。
     * @return リクエストボディのJSON文字列。
     */
    private fun buildRequestBody(prompt: String): String {
        val part = JSONObject().put("text", prompt)
        val content = JSONObject().put("parts", JSONArray().put(part))
        val generationConfig = JSONObject().put("maxOutputTokens", maxOutputTokens)
        return JSONObject()
            .put("contents", JSONArray().put(content))
            .put("generationConfig", generationConfig)
            .toString()
    }

    /**
     * generateContent のレスポンスJSONから応答テキストを取り出す。
     *
     * 思考過程を返すモデルでは `thought: true` のパートが含まれるため、それらは読み飛ばし
     * 実際の回答部分だけを連結する。
     *
     * @param json レスポンスボディ (JSON文字列)。
     * @return 連結・トリム済みの応答テキスト。
     * @throws IllegalStateException 候補や本文が存在しない場合。
     */
    private fun parseResponseText(json: String): String {
        val candidate = JSONObject(json).optJSONArray("candidates")?.optJSONObject(0)
            ?: error("Geminiの応答に候補が含まれていません")

        // 出力上限で途中終了した応答は文が途切れているため、読み上げさせずに失敗として扱う。
        check(candidate.optString("finishReason") != FINISH_REASON_MAX_TOKENS) {
            "Geminiの応答が出力上限で途切れました。maxOutputTokens の引き上げを検討してください。"
        }

        val parts = candidate.optJSONObject("content")?.optJSONArray("parts")
            ?: error("Geminiの応答に本文が含まれていません")

        val text = buildString {
            for (i in 0 until parts.length()) {
                val part = parts.optJSONObject(i) ?: continue
                if (part.optBoolean("thought")) continue
                append(part.optString("text"))
            }
        }.trim()

        check(text.isNotEmpty()) { "Geminiの応答テキストが空です" }
        return text
    }

    private companion object {
        const val ENDPOINT_BASE = "https://generativelanguage.googleapis.com/v1beta/models"
        const val DEFAULT_MAX_OUTPUT_TOKENS = 1024
        const val FINISH_REASON_MAX_TOKENS = "MAX_TOKENS"
        const val MAX_ERROR_BODY_LENGTH = 200

        val JSON_MEDIA_TYPE = "application/json; charset=utf-8".toMediaType()

        /** 返信生成が長引いて配信を止めないよう、タイムアウトを明示する。 */
        val DEFAULT_CLIENT: OkHttpClient = OkHttpClient.Builder()
            .connectTimeout(10, TimeUnit.SECONDS)
            .readTimeout(60, TimeUnit.SECONDS)
            .build()
    }
}
