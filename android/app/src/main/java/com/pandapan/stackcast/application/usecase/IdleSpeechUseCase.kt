package com.pandapan.stackcast.application.usecase

import com.pandapan.stackcast.domain.model.PersonaPrompt
import com.pandapan.stackcast.domain.ports.LlmInferencePort
import com.pandapan.stackcast.domain.services.PersonaPromptBuilder

/**
 * コメントがしばらく来ていない時間に、配信者として一言話すユースケース。
 *
 * 視聴者コメントの代わりに今日のテーマを元にLLMで一言を生成し、
 * [SpeakAiResponseUseCase] で音声化・配信・口パクまで送出する。
 *
 * @property llmInferencePort 一言を生成するLLM推論ポート。
 * @property speakAiResponse 生成した一言を発話させるユースケース。
 * @property personaPromptBuilder アイドル用プロンプトの構築と語尾ルール適用を行うドメインサービス。
 * @property logger 進捗を出力するロガー。
 */
class IdleSpeechUseCase(
    private val llmInferencePort: LlmInferencePort,
    private val speakAiResponse: SpeakAiResponseUseCase,
    private val personaPromptBuilder: PersonaPromptBuilder = PersonaPromptBuilder(),
    private val logger: PipelineLogger = NoOpPipelineLogger
) {
    /**
     * アイドル発話を1回実行する。
     *
     * @param persona 適用するキャラクターのペルソナ設定 (今日のテーマを含む)。
     * @return 発話したテキスト。失敗時は段階名付きの [Result.failure]。
     */
    suspend operator fun invoke(persona: PersonaPrompt): Result<String> {
        val prompt = personaPromptBuilder.buildIdlePrompt(persona)
        val rawText = llmInferencePort.generateResponse(prompt)
            .getOrElse { return fail(PipelineException("LLM応答生成", it.message ?: "処理に失敗しました。", it)) }
        val text = personaPromptBuilder.applyToneEnding(rawText, persona)
        if (text.isBlank()) {
            return fail(PipelineException("LLM応答生成", "アイドル発話の本文が空でした。"))
        }
        logger.info(TAG, "idle speech generated: textLength=${text.length}")

        speakAiResponse(text, "idle").getOrElse { return fail(it) }
        return Result.success(text)
    }

    /** 失敗を警告ログに残してから返す。次の周回で再試行される。 */
    private fun fail(error: Throwable): Result<String> {
        logger.warn(TAG, "idle speech failed: ${error.message}")
        return Result.failure(error)
    }

    private companion object {
        const val TAG = "StackCastPipeline"
    }
}
