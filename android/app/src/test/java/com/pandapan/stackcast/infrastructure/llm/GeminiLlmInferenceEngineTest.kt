package com.pandapan.stackcast.infrastructure.llm

import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * [GeminiLlmInferenceEngine] のうち、ネットワークや org.json に依存しない挙動を検証する。
 *
 * JVM ユニットテストでは Android 標準の org.json がスタブのため、JSON の組み立て・解析は対象外とし、
 * APIキー未設定時に通信せず失敗を返すことを確認する。
 */
class GeminiLlmInferenceEngineTest {

    @Test
    fun `APIキーが空の場合は通信せず失敗を返す`() = runTest {
        val engine = GeminiLlmInferenceEngine(apiKey = "")

        val result = engine.generateResponse("テスト")

        assertTrue(result.isFailure)
    }

    @Test
    fun `APIキーが空白のみの場合はモデル未読み込み扱いになる`() {
        assertFalse(GeminiLlmInferenceEngine(apiKey = "   ").isModelLoaded())
    }

    @Test
    fun `APIキーが設定されていれば推論可能とみなす`() {
        assertTrue(GeminiLlmInferenceEngine(apiKey = "dummy-key").isModelLoaded())
    }
}
