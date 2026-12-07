package com.pandapan.stackcast.application.usecase

import com.pandapan.stackcast.domain.model.AiResponse
import com.pandapan.stackcast.domain.model.ConversationTurn
import com.pandapan.stackcast.domain.model.LiveComment
import com.pandapan.stackcast.domain.model.LipSyncMotion
import com.pandapan.stackcast.domain.model.PersonaPrompt
import com.pandapan.stackcast.domain.ports.RtmpAudioSinkPort
import com.pandapan.stackcast.domain.ports.StackChanPort
import com.pandapan.stackcast.domain.ports.TtsPort
import com.pandapan.stackcast.domain.services.LipSyncCalculator

/**
 * コメント1件をAI応答・音声化・RTMP供給・StackChan送信まで処理するユースケース。
 *
 * 各段階を個別に検証できるよう、失敗は段階名付きの [Result.failure] として返す。
 */
class ProcessCommentAndRespondUseCase(
    private val generateAiResponse: GenerateAiResponseUseCase,
    private val ttsPort: TtsPort,
    private val audioSink: RtmpAudioSinkPort,
    private val stackChanPort: StackChanPort,
    private val lipSyncCalculator: LipSyncCalculator = LipSyncCalculator(),
    private val logger: PipelineLogger = NoOpPipelineLogger,
    private val speakAiResponse: SpeakAiResponseUseCase = SpeakAiResponseUseCase(
        ttsPort = ttsPort,
        audioSink = audioSink,
        stackChanPort = stackChanPort,
        lipSyncCalculator = lipSyncCalculator,
        logger = logger
    )
) {
    /**
     * 指定コメントをパイプラインへ通す。
     *
     * @param comment 対象コメント。
     * @param persona 応答に適用するペルソナ。
     * @param conversationHistory 直前までの会話履歴 (コメントとAI返答の組)。
     */
    suspend operator fun invoke(
        comment: LiveComment,
        persona: PersonaPrompt,
        conversationHistory: List<ConversationTurn> = emptyList()
    ): Result<PipelineResult> {
        logger.info(TAG, "start comment pipeline: commentId=${comment.id}, author=${comment.author}, textLength=${comment.text.length}")

        val response = generateAiResponse(comment, persona, conversationHistory)
            .mapFailure("LLM応答生成")
            .getOrElse { return Result.failure(it) }
        logger.info(TAG, "ai response generated: commentId=${comment.id}, responseLength=${response.responseText.length}, model=${response.modelName}, executionTimeMs=${response.executionTimeMs}")

        val motions = speakAiResponse(response.responseText, "commentId=${comment.id}")
            .getOrElse { return Result.failure(it) }

        return Result.success(PipelineResult(response, motions))
    }

    private fun <T> Result<T>.mapFailure(stage: String): Result<T> =
        fold(
            onSuccess = { Result.success(it) },
            onFailure = { Result.failure(PipelineException(stage, it.message ?: "処理に失敗しました。", it)) }
        )

    private companion object {
        const val TAG = "StackCastPipeline"
    }
}

/**
 * コメント処理パイプラインのログ出力先。
 */
interface PipelineLogger {
    fun info(tag: String, message: String)
    fun warn(tag: String, message: String)
}

/**
 * ログを出力しない既定実装。
 */
object NoOpPipelineLogger : PipelineLogger {
    override fun info(tag: String, message: String) = Unit
    override fun warn(tag: String, message: String) = Unit
}

/**
 * コメント処理の段階を含むパイプライン例外。
 */
class PipelineException(
    val stage: String,
    message: String,
    cause: Throwable? = null
) : IllegalStateException("$stage: $message", cause)

/**
 * 1件分のパイプライン処理結果。
 */
data class PipelineResult(
    val response: AiResponse,
    val motions: List<LipSyncMotion>
)
