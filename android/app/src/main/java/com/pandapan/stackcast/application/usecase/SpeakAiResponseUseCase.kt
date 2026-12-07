package com.pandapan.stackcast.application.usecase

import com.pandapan.stackcast.domain.model.LipSyncMotion
import com.pandapan.stackcast.domain.ports.RtmpAudioSinkPort
import com.pandapan.stackcast.domain.ports.StackChanPort
import com.pandapan.stackcast.domain.ports.TtsPort
import com.pandapan.stackcast.domain.services.LipSyncCalculator

/**
 * AI応答テキストを音声化し、RTMP配信とｽﾀｯｸﾁｬﾝの口パクへ送出するユースケース。
 *
 * コメントへの返答とコメントがない時間の発話で同じ経路を使うため、音声化以降の処理を切り出している。
 * 失敗は段階名付きの [Result.failure] として返す。
 *
 * @property ttsPort テキストからPCM音声を生成するポート。
 * @property audioSink 生成した音声をRTMP配信へ供給するポート。
 * @property stackChanPort 口パク用のモーションを送信するポート。
 * @property lipSyncCalculator 音声から口の開閉量を算出するドメインサービス。
 * @property logger 進捗を出力するロガー。
 * @property onSpeechStart 音声化が完了し、これから発話する本文を通知するコールバック (オーバーレイ表示用)。
 */
class SpeakAiResponseUseCase(
    private val ttsPort: TtsPort,
    private val audioSink: RtmpAudioSinkPort,
    private val stackChanPort: StackChanPort,
    private val lipSyncCalculator: LipSyncCalculator = LipSyncCalculator(),
    private val logger: PipelineLogger = NoOpPipelineLogger,
    private val onSpeechStart: (String) -> Unit = {}
) {
    /**
     * 応答テキストを音声化して配信・口パクへ送る。
     *
     * @param responseText 発話する応答テキスト。
     * @param logLabel ログに付与する識別子 (例: "commentId=1" や "idle")。
     * @return 送信した口パクモーション。失敗時は段階名付きの [Result.failure]。
     */
    suspend operator fun invoke(responseText: String, logLabel: String): Result<List<LipSyncMotion>> {
        val audio = ttsPort.synthesizeToPcm(responseText)
            .mapFailure("TTS音声合成")
            .getOrElse { return Result.failure(it) }
        val audioDurationMs = if (audio.sampleRateHz > 0) {
            audio.samples.size * 1_000L / audio.sampleRateHz
        } else {
            0L
        }
        logger.info(TAG, "tts pcm generated: $logLabel, sampleRateHz=${audio.sampleRateHz}, sampleCount=${audio.samples.size}, durationMs=$audioDurationMs")

        val motions = lipSyncCalculator.calculate(audio)
        logger.info(TAG, "lip sync calculated: $logLabel, motionCount=${motions.size}, ${summarizeMotions(motions)}")
        onSpeechStart(responseText)

        audioSink.submit(audio).mapFailure("RTMP音声供給").getOrElse { return Result.failure(it) }
        // 既定経路ではPCMをRTMPへ直接注入するため、端末スピーカー再生は行わない。
        if (!stackChanPort.isConnected()) {
            logger.warn(TAG, "stackchan is not connected: $logLabel")
            return Result.failure(PipelineException("BLEモーション送信", "ｽﾀｯｸﾁｬﾝが接続されていません。"))
        }

        logger.info(TAG, "sending lip sync motion to stackchan: $logLabel, motionCount=${motions.size}")
        stackChanPort.sendLipSyncMotion(motions)
            .mapFailure("BLEモーション送信")
            .getOrElse { return Result.failure(it) }
        logger.info(TAG, "stackchan send completed: $logLabel")

        return Result.success(motions)
    }

    private fun summarizeMotions(motions: List<LipSyncMotion>): String {
        if (motions.isEmpty()) return "lipOpening=min=0.000,max=0.000,avg=0.000"
        val openings = motions.map { it.lipOpening.value }
        val min = openings.minOrNull() ?: 0.0
        val max = openings.maxOrNull() ?: 0.0
        val avg = openings.average()
        val first = openings.firstOrNull() ?: 0.0
        val last = openings.lastOrNull() ?: 0.0
        return "lipOpening=min=${formatDouble(min)},max=${formatDouble(max)},avg=${formatDouble(avg)},first=${formatDouble(first)},last=${formatDouble(last)}"
    }

    private fun formatDouble(value: Double): String = String.format(java.util.Locale.US, "%.3f", value)

    private fun <T> Result<T>.mapFailure(stage: String): Result<T> =
        fold(
            onSuccess = { Result.success(it) },
            onFailure = { Result.failure(PipelineException(stage, it.message ?: "処理に失敗しました。", it)) }
        )

    private companion object {
        const val TAG = "StackCastPipeline"
    }
}
