package com.pandapan.stackcast.presentation.streaming

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.pandapan.stackcast.application.usecase.IdleSpeechUseCase
import com.pandapan.stackcast.application.usecase.StartStreamingUseCase
import com.pandapan.stackcast.application.usecase.StopStreamingUseCase
import com.pandapan.stackcast.application.usecase.ProcessCommentAndRespondUseCase
import com.pandapan.stackcast.domain.model.AiResponse
import com.pandapan.stackcast.domain.model.ConversationTurn
import com.pandapan.stackcast.domain.model.LiveComment
import com.pandapan.stackcast.domain.model.PersonaPrompt
import com.pandapan.stackcast.domain.model.PipelineState
import com.pandapan.stackcast.domain.model.StreamSession
import com.pandapan.stackcast.domain.model.StreamerEvent
import com.pandapan.stackcast.domain.model.StreamingState
import com.pandapan.stackcast.domain.ports.RtmpStreamerPort
import com.pandapan.stackcast.domain.ports.YouTubeChatPort
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.collect
import kotlinx.coroutines.flow.conflate
import kotlinx.coroutines.flow.filter
import kotlinx.coroutines.flow.onEach
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withTimeoutOrNull

/**
 * 配信中画面 ([StreamingFragment]) の状態を保持する ViewModel。
 *
 * [RtmpStreamerPort] の具体的な実装（実機では [StreamingForegroundService] 経由の
 * `RtmpEncoderEngine`、単体テストでは `MockRtmpEncoderEngine`）には依存せず、
 * [attachStreamer] で注入されたポートを介して配信の開始・停止・イベント購読を行う。
 *
 * 状態は [StreamingState.Idle] → [StreamingState.Previewing] → [StreamingState.Starting] → [StreamingState.Streaming] →
 * [StreamingState.Stopping] → [StreamingState.Idle] の順に遷移する。
 * 配信中に予期せぬ切断が発生した場合は、指数バックオフによる簡易的な自動再接続を試みる。
 */
class StreamingViewModel : ViewModel() {

    private val _state = MutableStateFlow<StreamingState>(StreamingState.Idle)

    /** 配信状態の公開ストリーム。 */
    val state: StateFlow<StreamingState> = _state.asStateFlow()

    private var rtmpStreamerPort: RtmpStreamerPort? = null
    private var eventsJob: Job? = null
    private var reconnectJob: Job? = null

    private var lastSession: StreamSession? = null
    private var reconnectAttempt: Int = 0
    private var pipelineJob: Job? = null
    private var idleSpeechJob: Job? = null

    /** コメント到着を通知するチャネル。アイドル発話タイマーのリセットに使う。最新の1件だけ保持する。 */
    private val commentActivity = Channel<Unit>(Channel.CONFLATED)

    /** 返信処理とアイドル発話の音声送出を直列化する。同時に音声・BLEを送らないため。 */
    private val speechMutex = Mutex()

    private val _pipelineState = MutableStateFlow<PipelineState>(PipelineState.Idle)

    /** コメント処理パイプラインの状態。 */
    val pipelineState: StateFlow<PipelineState> = _pipelineState.asStateFlow()

    private val _latestComment = MutableStateFlow<LiveComment?>(null)

    /** 最後に受信したコメント。 */
    val latestComment: StateFlow<LiveComment?> = _latestComment.asStateFlow()

    private val _overlayComment = MutableStateFlow<LiveComment?>(null)

    /**
     * オーバーレイの視聴者コメント欄に表示するコメント。
     * 視聴者コメントの到着で設定し、ｽﾀｯｸﾁｬﾝが自発的に話し始めたときは null に戻して待機表示にする。
     */
    val overlayComment: StateFlow<LiveComment?> = _overlayComment.asStateFlow()

    private val _latestResponse = MutableStateFlow<AiResponse?>(null)

    /** 最後に生成したAI応答。 */
    val latestResponse: StateFlow<AiResponse?> = _latestResponse.asStateFlow()

    private val _spokenText = MutableStateFlow("")

    /** ｽﾀｯｸﾁｬﾝが現在発話している本文。オーバーレイの返答欄に表示する。 */
    val spokenText: StateFlow<String> = _spokenText.asStateFlow()

    /**
     * 発話開始を記録する。返信・アイドル発話の両方から呼ばれ、バックグラウンドスレッドからの呼び出しも安全。
     *
     * @param text 発話する本文。
     */
    fun onSpeechStarted(text: String) {
        _spokenText.value = text
    }

    /**
     * 配信エンジンをこの ViewModel へ接続する。
     *
     * [StreamingForegroundService] とのバインドが完了したタイミングで
     * [StreamingFragment] から呼び出されることを想定している。同一ポートが
     * 既に接続済みの場合は何もしない。
     *
     * @param port 接続するRTMP配信エンジンのポート。
     */
    fun attachStreamer(port: RtmpStreamerPort) {
        if (rtmpStreamerPort === port) return
        rtmpStreamerPort = port
        eventsJob?.cancel()
        eventsJob = viewModelScope.launch {
            port.events.collect { event -> handleEvent(event) }
        }
    }

    /** カメラプレビューだけを開始し、RTMP配信は開始しない。 */
    fun startPreview() {
        val port = rtmpStreamerPort
        if (port == null) {
            _state.value = StreamingState.Error("配信エンジンが初期化されていません。")
            return
        }
        if (_state.value !is StreamingState.Idle) return
        port.startPreview()
            .onSuccess { _state.value = StreamingState.Previewing }
            .onFailure { error ->
                _state.value = StreamingState.Error(error.message ?: "プレビュー開始に失敗しました。")
            }
    }

    /**
     * 配信を開始する。既に開始処理中・配信中の場合は無視される。
     *
     * @param session 配信先URLおよびエンコードパラメータ。
     */
    fun startStreaming(session: StreamSession) {
        val port = rtmpStreamerPort
        if (port == null) {
            _state.value = StreamingState.Error("配信エンジンが初期化されていません。")
            return
        }
        if (_state.value is StreamingState.Starting || _state.value is StreamingState.Streaming) return

        reconnectJob?.cancel()
        reconnectAttempt = 0
        lastSession = session
        _state.value = StreamingState.Starting

        viewModelScope.launch {
            StartStreamingUseCase(port)(session).onFailure { error ->
                _state.value = StreamingState.Error(error.message ?: "配信開始に失敗しました。")
            }
        }
    }

    /** 配信を終了する。ユーザー操作による明示的な終了のため、自動再接続は行わない。 */
    fun stopStreaming() {
        val port = rtmpStreamerPort ?: return
        if (_state.value is StreamingState.Previewing) {
            port.stopPreview()
                .onSuccess { _state.value = StreamingState.Idle }
                .onFailure { error ->
                    _state.value = StreamingState.Error(error.message ?: "プレビュー停止に失敗しました。")
                }
            return
        }
        reconnectJob?.cancel()
        lastSession = null
        reconnectAttempt = 0
        _state.value = StreamingState.Stopping

        viewModelScope.launch {
            StopStreamingUseCase(port)()
                .onSuccess { _state.value = StreamingState.Idle }
                .onFailure { error ->
                    _state.value = StreamingState.Error(error.message ?: "配信停止に失敗しました。")
                }

        }
    }

    /**
     * コメント取得から応答・音声・モーション送信までを開始する。
     *
     * [idleSpeech] が指定されている場合は、コメントが一定時間来ない間に配信者として一言話すループも並行して動かす。
     *
     * @param chat コメント取得ポート。
     * @param processCommentAndRespond コメント処理ユースケース。
     * @param persona 応答に適用するペルソナ。
     * @param idleSpeech コメントがない時間の発話ユースケース。null の場合は発話しない。
     */
    fun startCommentPipeline(
        chat: YouTubeChatPort,
        processCommentAndRespond: ProcessCommentAndRespondUseCase,
        persona: PersonaPrompt,
        idleSpeech: IdleSpeechUseCase? = null
    ) {
        if (pipelineJob?.isActive == true) return
        _pipelineState.value = PipelineState.Listening
        pipelineJob = viewModelScope.launch {
            val history = ArrayDeque<ConversationTurn>()
            try {
                chat.comments()
                    // 届いたコメントは、古さに関係なくアイドル発話タイマーをリセットする。
                    .onEach { commentActivity.trySend(Unit) }
                    // 配信の文脈から外れた古いコメントには返信しないよう、一定時間より古いものを除外する。
                    .filter { comment -> isFreshComment(comment) }
                    // 処理中に届いた待ちコメントは捨て、常に最新の1件だけを処理する。
                    // 処理が遅れても古い順に溜まり続けないようにするため。
                    .conflate()
                    .collect { comment ->
                    _latestComment.value = comment
                    _overlayComment.value = comment
                    _pipelineState.value = PipelineState.Processing(comment)
                    speechMutex.withLock {
                        processCommentAndRespond(comment, persona, history.toList())
                    }
                        .onSuccess { result ->
                            _latestResponse.value = result.response
                            history.addLast(ConversationTurn(comment, result.response.responseText))
                            if (history.size > MAX_HISTORY_SIZE) history.removeFirst()
                            _pipelineState.value = PipelineState.Completed(comment, result.response)
                        }
                        .onFailure { error ->
                            val pipelineError = error as? com.pandapan.stackcast.application.usecase.PipelineException
                            _pipelineState.value = PipelineState.Error(
                                comment,
                                pipelineError?.stage ?: "コメント処理",
                                error.message ?: "処理に失敗しました。"
                            )
                        }
                    _pipelineState.value = PipelineState.Listening
                }
            } catch (error: Throwable) {
                if (error !is kotlinx.coroutines.CancellationException) {
                    _pipelineState.value = PipelineState.Error(
                        null,
                        "コメント取得",
                        error.message ?: "コメント取得に失敗しました。"
                    )
                }
            }
        }
        if (idleSpeech != null) startIdleSpeechLoop(idleSpeech, persona)
    }

    /**
     * コメントが [IDLE_SPEECH_INTERVAL_MILLIS] の間来なければ、一言話すループを開始する。
     *
     * コメントが届くたびに待機時間はリセットされる。発話中にコメントが届いても、
     * 次の周回で処理されるため取りこぼさない。
     *
     * @param idleSpeech アイドル発話ユースケース。
     * @param persona 発話に適用するペルソナ (今日のテーマを含む)。
     */
    private fun startIdleSpeechLoop(idleSpeech: IdleSpeechUseCase, persona: PersonaPrompt) {
        idleSpeechJob?.cancel()
        idleSpeechJob = viewModelScope.launch {
            while (isActive) {
                // タイムアウト前にコメントが届いたら待機をやり直す。
                val receivedComment = withTimeoutOrNull(IDLE_SPEECH_INTERVAL_MILLIS) {
                    commentActivity.receive()
                } != null
                if (receivedComment) continue
                speechMutex.withLock {
                    // 自発発話中は前のコメントを消し、オーバーレイを待機表示に戻す。
                    _overlayComment.value = null
                    idleSpeech(persona)
                }
            }
        }
    }

    /** コメント監視と処理を停止する。 */
    fun stopCommentPipeline() {
        pipelineJob?.cancel()
        pipelineJob = null
        idleSpeechJob?.cancel()
        idleSpeechJob = null
        _pipelineState.value = PipelineState.Idle
    }

    /** 配信エンジンからのイベントを現在の状態へ反映する。 */
    private fun handleEvent(event: StreamerEvent) {
        when (event) {
            is StreamerEvent.ConnectionStarted -> Unit
            StreamerEvent.ConnectionSuccess -> {
                reconnectAttempt = 0
                _state.value = StreamingState.Streaming()
            }
            is StreamerEvent.ConnectionFailed -> handleConnectionLoss(event.reason)
            StreamerEvent.Disconnected -> handleDisconnected()
            is StreamerEvent.AuthError -> _state.value = StreamingState.Error(event.reason)
            is StreamerEvent.BitrateUpdated -> {
                val current = _state.value
                if (current is StreamingState.Streaming) {
                    _state.value = current.copy(bitrateBps = event.bitrateBps)
                }
            }
        }
    }

    /** ユーザー操作による停止処理中は正常終了として扱い、それ以外（配信中の切断）は再接続を試みる。 */
    private fun handleDisconnected() {
        when (_state.value) {
            is StreamingState.Streaming -> handleConnectionLoss("配信サーバーとの接続が切断されました。")
            is StreamingState.Stopping -> _state.value = StreamingState.Idle
            else -> Unit
        }
    }

    /** 配信中の予期しない切断・接続失敗に対し、指数バックオフで自動再接続を試みる。 */
    private fun handleConnectionLoss(reason: String) {
        val session = lastSession
        val port = rtmpStreamerPort
        if (session == null || port == null || reconnectAttempt >= MAX_RECONNECT_ATTEMPTS) {
            _state.value = StreamingState.Error(reason)
            return
        }

        reconnectAttempt += 1
        val backoffMillis = INITIAL_BACKOFF_MILLIS shl (reconnectAttempt - 1)
        _state.value = StreamingState.Starting

        reconnectJob = viewModelScope.launch {
            delay(backoffMillis)
            StartStreamingUseCase(port)(session).onFailure {
                handleConnectionLoss(it.message ?: reason)
            }
        }
    }

    override fun onCleared() {
        super.onCleared()
        eventsJob?.cancel()
        reconnectJob?.cancel()
        pipelineJob?.cancel()
        idleSpeechJob?.cancel()
    }

    private companion object {
        /** 自動再接続の最大試行回数。 */
        const val MAX_RECONNECT_ATTEMPTS = 3

        /** 再接続の初期待機時間 (ms)。試行毎に倍加させる (指数バックオフ)。 */
        const val INITIAL_BACKOFF_MILLIS = 2_000L
        const val MAX_HISTORY_SIZE = 10

        /** 返信対象とみなすコメントの最大経過時間 (ms)。これより古いコメントは処理しない。 */
        const val MAX_COMMENT_AGE_MILLIS = 30_000L

        /** コメントが来ないままこの時間 (ms) が経過したら、配信者として一言話す。 */
        const val IDLE_SPEECH_INTERVAL_MILLIS = 180_000L
    }

    /**
     * コメントが返信対象として新しいかを判定する。
     *
     * @param comment 判定対象のコメント。
     * @return 受信時刻から [MAX_COMMENT_AGE_MILLIS] 以内なら true。
     */
    private fun isFreshComment(comment: LiveComment): Boolean =
        System.currentTimeMillis() - comment.timestamp <= MAX_COMMENT_AGE_MILLIS
}
