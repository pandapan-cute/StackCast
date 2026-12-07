package com.pandapan.stackcast.application.usecase

import com.pandapan.stackcast.domain.model.PersonaPrompt
import com.pandapan.stackcast.domain.ports.LlmInferencePort
import com.pandapan.stackcast.infrastructure.ble.FakeStackChanAdapter
import com.pandapan.stackcast.infrastructure.rtmp.RecordingRtmpAudioSink
import com.pandapan.stackcast.infrastructure.tts.MockTtsEngine
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * [IdleSpeechUseCase] の単体テスト。
 *
 * LLMに渡すプロンプトの内容と、成功・失敗・空応答時に音声送出が正しく行われるかを検証する。
 */
class IdleSpeechUseCaseTest {
    private val persona = PersonaPrompt(
        characterSetting = "明るく落ち着いた性格。",
        endingRule = "",
        dailyTheme = "春の散歩"
    )

    /** 指定のテキストを返し、受け取ったプロンプトを記録するLLMフェイク。 */
    private class RecordingLlm(private val response: Result<String>) : LlmInferencePort {
        var lastPrompt: String? = null

        override suspend fun generateResponse(prompt: String): Result<String> {
            lastPrompt = prompt
            return response
        }

        override fun isModelLoaded(): Boolean = true
    }

    private fun createUseCase(llm: LlmInferencePort, audioSink: RecordingRtmpAudioSink, stackChan: FakeStackChanAdapter) =
        IdleSpeechUseCase(
            llmInferencePort = llm,
            speakAiResponse = SpeakAiResponseUseCase(
                ttsPort = MockTtsEngine(millisPerCharacter = 1),
                audioSink = audioSink,
                stackChanPort = stackChan
            )
        )

    @Test
    fun `テーマを含むアイドル用プロンプトで生成し音声送出まで行う`() = runTest {
        val llm = RecordingLlm(Result.success("今日は春の散歩日和ですね。"))
        val audioSink = RecordingRtmpAudioSink()
        val stackChan = FakeStackChanAdapter().also { it.connect("mock") }

        val result = createUseCase(llm, audioSink, stackChan)(persona)

        assertTrue(result.isSuccess)
        assertEquals("今日は春の散歩日和ですね。", result.getOrThrow())
        assertTrue(llm.lastPrompt!!.contains("春の散歩"))
        assertTrue(llm.lastPrompt!!.contains("コメントが来ていない"))
        assertEquals(1, audioSink.submittedAudio.size)
        assertTrue(stackChan.sentPackets.isNotEmpty())
    }

    @Test
    fun `LLMが失敗した場合は音声送出を行わずエラーを返す`() = runTest {
        val llm = RecordingLlm(Result.failure(IllegalStateException("モデル未ロード")))
        val audioSink = RecordingRtmpAudioSink()
        val stackChan = FakeStackChanAdapter().also { it.connect("mock") }

        val result = createUseCase(llm, audioSink, stackChan)(persona)

        assertTrue(result.isFailure)
        assertTrue(audioSink.submittedAudio.isEmpty())
        assertTrue(stackChan.sentPackets.isEmpty())
    }

    @Test
    fun `LLMの応答が空白のみの場合は発話せずエラーを返す`() = runTest {
        val llm = RecordingLlm(Result.success("   "))
        val audioSink = RecordingRtmpAudioSink()
        val stackChan = FakeStackChanAdapter().also { it.connect("mock") }

        val result = createUseCase(llm, audioSink, stackChan)(persona)

        assertTrue(result.isFailure)
        assertTrue(audioSink.submittedAudio.isEmpty())
    }
}
