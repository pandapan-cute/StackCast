package com.pandapan.stackcast.presentation.streaming

import com.pandapan.stackcast.application.usecase.GenerateAiResponseUseCase
import com.pandapan.stackcast.application.usecase.ProcessCommentAndRespondUseCase
import com.pandapan.stackcast.domain.model.LiveComment
import com.pandapan.stackcast.domain.model.PersonaPrompt
import com.pandapan.stackcast.domain.model.StreamSession
import com.pandapan.stackcast.domain.model.StreamingState
import com.pandapan.stackcast.domain.ports.LlmInferencePort
import com.pandapan.stackcast.infrastructure.ble.FakeStackChanAdapter
import com.pandapan.stackcast.infrastructure.llm.MockLlmInferenceEngine
import com.pandapan.stackcast.infrastructure.rtmp.MockRtmpEncoderEngine
import com.pandapan.stackcast.infrastructure.rtmp.RecordingRtmpAudioSink
import com.pandapan.stackcast.infrastructure.tts.MockTtsEngine
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.flowOf
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test

/**
 * [StreamingViewModel] の状態遷移を検証する単体テスト。
 *
 * 実際のカメラ・ネットワークを用いず [MockRtmpEncoderEngine] を接続することで、
 * `Idle` → `Starting` → `Streaming` → `Stopping` → `Idle` という配信状態の
 * 遷移フローを [com.pandapan.stackcast.infrastructure.rtmp.RtmpEncoderEngine] を
 * 実機なしで検証できる。
 */
@OptIn(ExperimentalCoroutinesApi::class)
class StreamingIntegrationTest {

    private val testDispatcher = StandardTestDispatcher()

    @Before
    fun setUp() {
        // ViewModel が内部で使用する viewModelScope は Dispatchers.Main に依存するため、
        // テスト用のディスパッチャへ差し替える。
        Dispatchers.setMain(testDispatcher)
    }

    @After
    fun tearDown() {
        Dispatchers.resetMain()
    }

    private val testSession = StreamSession(rtmpUrl = "rtmp://example.com/live", streamKey = "test-key")

    @Test
    fun `配信エンジン未接続の場合はエラー状態になる`() = runTest {
        val viewModel = StreamingViewModel()

        viewModel.startStreaming(testSession)

        assertTrue(viewModel.state.value is StreamingState.Error)
    }

    @Test
    fun `startStreamingでIdleからStarting経てStreamingへ遷移する`() = runTest {
        val viewModel = StreamingViewModel()
        val engine = MockRtmpEncoderEngine(connectDelayMillis = 50L, logger = {})
        viewModel.attachStreamer(engine)

        assertEquals(StreamingState.Idle, viewModel.state.value)

        viewModel.startStreaming(testSession)
        assertTrue(
            "配信開始直後はStartingになるはず",
            viewModel.state.value is StreamingState.Starting
        )

        testDispatcher.scheduler.advanceUntilIdle()

        val streamingState = viewModel.state.value
        assertTrue("接続成功後はStreamingになるはず", streamingState is StreamingState.Streaming)
    }

    @Test
    fun `startPreviewでは配信を開始せずPreviewingになる`() = runTest {
        val viewModel = StreamingViewModel()
        val engine = MockRtmpEncoderEngine(connectDelayMillis = 50L, logger = {})
        viewModel.attachStreamer(engine)

        viewModel.startPreview()

        assertEquals(StreamingState.Previewing, viewModel.state.value)
        assertTrue(!engine.isStreaming())
    }

    @Test
    fun `stopStreamingでStreamingからStopping経てIdleへ遷移する`() = runTest {
        val viewModel = StreamingViewModel()
        val engine = MockRtmpEncoderEngine(connectDelayMillis = 50L, logger = {})
        viewModel.attachStreamer(engine)

        viewModel.startStreaming(testSession)
        testDispatcher.scheduler.advanceUntilIdle()
        assertTrue(viewModel.state.value is StreamingState.Streaming)

        viewModel.stopStreaming()
        testDispatcher.scheduler.advanceUntilIdle()

        assertEquals(StreamingState.Idle, viewModel.state.value)
        assertTrue(!engine.isStreaming())
    }

    @Test
    fun `ビットレート更新イベントがStreaming状態へ反映される`() = runTest {
        val viewModel = StreamingViewModel()
        val engine = MockRtmpEncoderEngine(connectDelayMillis = 10L, logger = {})
        viewModel.attachStreamer(engine)

        viewModel.startStreaming(testSession)
        testDispatcher.scheduler.advanceUntilIdle()

        val state = viewModel.state.value
        assertTrue(state is StreamingState.Streaming)
        assertEquals(testSession.videoBitrateBps.toLong(), (state as StreamingState.Streaming).bitrateBps)
    }

    @Test
    fun `コメントパイプラインが開始されると最新コメントと応答がViewModelに反映される`() = runTest {
        val viewModel = StreamingViewModel()
        val stackChan = FakeStackChanAdapter().apply { connect("mock") }
        val process = ProcessCommentAndRespondUseCase(
            generateAiResponse = GenerateAiResponseUseCase(MockLlmInferenceEngine(0L), "mock"),
            ttsPort = MockTtsEngine(millisPerCharacter = 1),
            audioSink = RecordingRtmpAudioSink(),
            stackChanPort = stackChan
        )
        val testComment = LiveComment("c1", "テスト視聴者", "こんにちは！", System.currentTimeMillis())
        val mockChatPort = object : com.pandapan.stackcast.domain.ports.YouTubeChatPort {
            override fun comments() = flowOf(testComment)
        }

        viewModel.startCommentPipeline(mockChatPort, process, PersonaPrompt())
        testDispatcher.scheduler.advanceUntilIdle()

        assertEquals(testComment, viewModel.latestComment.value)
        assertNotNull(viewModel.latestResponse.value)
        assertTrue(viewModel.latestResponse.value!!.responseText.isNotEmpty())
    }

    @Test
    fun `古いコメントは返信対象から除外される`() = runTest {
        val viewModel = StreamingViewModel()
        val stackChan = FakeStackChanAdapter().apply { connect("mock") }
        val process = ProcessCommentAndRespondUseCase(
            generateAiResponse = GenerateAiResponseUseCase(MockLlmInferenceEngine(0L), "mock"),
            ttsPort = MockTtsEngine(millisPerCharacter = 1),
            audioSink = RecordingRtmpAudioSink(),
            stackChanPort = stackChan
        )
        val staleComment = LiveComment("old", "古い視聴者", "古いコメント", 1000L)
        val mockChatPort = object : com.pandapan.stackcast.domain.ports.YouTubeChatPort {
            override fun comments() = flowOf(staleComment)
        }

        viewModel.startCommentPipeline(mockChatPort, process, PersonaPrompt())
        testDispatcher.scheduler.advanceUntilIdle()

        assertNull(viewModel.latestComment.value)
        assertNull(viewModel.latestResponse.value)
    }

    @Test
    fun `次の応答プロンプトには直前の視聴者コメントとAI返答が含まれる`() = runTest {
        val viewModel = StreamingViewModel()
        val stackChan = FakeStackChanAdapter().apply { connect("mock") }
        val prompts = mutableListOf<String>()
        val llm = object : LlmInferencePort {
            override suspend fun generateResponse(prompt: String): Result<String> {
                prompts.add(prompt)
                return Result.success("返答${prompts.size}")
            }

            override fun isModelLoaded(): Boolean = true
        }
        val process = ProcessCommentAndRespondUseCase(
            generateAiResponse = GenerateAiResponseUseCase(llm, "mock"),
            ttsPort = MockTtsEngine(millisPerCharacter = 1),
            audioSink = RecordingRtmpAudioSink(),
            stackChanPort = stackChan
        )
        val firstComment = LiveComment("c1", "視聴者A", "昨日の配信で話した映画って何？", System.currentTimeMillis())
        val secondComment = LiveComment("c2", "視聴者B", "その映画の続編も見た？", System.currentTimeMillis())
        val mockChatPort = object : com.pandapan.stackcast.domain.ports.YouTubeChatPort {
            override fun comments() = flowOf(firstComment, secondComment)
        }

        viewModel.startCommentPipeline(mockChatPort, process, PersonaPrompt())
        testDispatcher.scheduler.advanceUntilIdle()

        assertEquals(2, prompts.size)
        assertTrue(prompts[1].contains("視聴者(視聴者A): 昨日の配信で話した映画って何？"))
        assertTrue(prompts[1].contains("AI: 返答1"))
        assertTrue(prompts[1].contains("視聴者B: その映画の続編も見た？"))
    }
}
