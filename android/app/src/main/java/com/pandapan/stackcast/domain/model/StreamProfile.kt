package com.pandapan.stackcast.domain.model

/** 配信先サービスを表す。 */
enum class StreamPlatform {
    /** YouTube Live。 */
    YOUTUBE,

    /** RTMP配信が利用可能なTikTok Live。 */
    TIKTOK
}

/**
 * 配信映像の向き。画面レイアウトは向きに応じてアプリ側で固定する。
 *
 * @property resolution 向きに対応する固定出力解像度。
 */
enum class VideoOrientation(val resolution: String) {
    /** 横向き16:9。 */
    LANDSCAPE("1280x720"),

    /** 縦向き9:16。 */
    PORTRAIT("720x1280")
}

/**
 * 配信先と映像出力条件をまとめた保存可能な配信プロファイル。
 *
 * @property id プロファイルを識別する一意なID。
 * @property name 設定画面で表示する名前。
 * @property platform 配信先サービス。
 * @property orientation 映像の向き。画面内レイアウトの編集値は保持しない。
 * @property rtmpConfig 接続先とエンコード品質。
 */
data class StreamProfile(
    val id: String,
    val name: String,
    val platform: StreamPlatform,
    val orientation: VideoOrientation,
    val rtmpConfig: RtmpConfig
) {
    /** 配信プロファイルの既定値。 */
    companion object {
        /** 既存設定から移行する際に使う既定プロファイルID。 */
        const val DEFAULT_PROFILE_ID = "youtube-landscape"

        /** 旧RTMP設定を維持した既定プロファイルを生成する。 */
        fun legacy(config: RtmpConfig): StreamProfile {
            val parts = config.resolution.lowercase().split("x")
            val width = parts.getOrNull(0)?.toIntOrNull() ?: 0
            val height = parts.getOrNull(1)?.toIntOrNull() ?: 0
            val orientation = if (height > width) VideoOrientation.PORTRAIT else VideoOrientation.LANDSCAPE
            val name = if (orientation == VideoOrientation.PORTRAIT) "YouTube 縦" else "YouTube 横"
            return StreamProfile(DEFAULT_PROFILE_ID, name, StreamPlatform.YOUTUBE, orientation, config)
        }
    }
}
