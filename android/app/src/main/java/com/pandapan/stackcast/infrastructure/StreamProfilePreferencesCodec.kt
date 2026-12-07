package com.pandapan.stackcast.infrastructure

import com.pandapan.stackcast.domain.model.RtmpConfig
import com.pandapan.stackcast.domain.model.StreamPlatform
import com.pandapan.stackcast.domain.model.StreamProfile
import com.pandapan.stackcast.domain.model.VideoOrientation
import java.util.Base64

/** DataStoreのPreferencesへ配信プロファイルを保存するための符号化処理。 */
internal object StreamProfilePreferencesCodec {
    private const val FIELD_DELIMITER = ","
    private const val FIELD_COUNT = 9

    /** 任意の文字列を含むプロファイル一覧を区切り文字衝突なしで符号化する。 */
    fun encode(profiles: List<StreamProfile>): String = profiles.joinToString("\n") { profile ->
        listOf(
            profile.id,
            profile.name,
            profile.platform.name,
            profile.orientation.name,
            profile.rtmpConfig.rtmpUrl,
            profile.rtmpConfig.streamKey,
            profile.rtmpConfig.resolution,
            profile.rtmpConfig.frameRate.toString(),
            profile.rtmpConfig.bitrateKbps.toString()
        ).joinToString(FIELD_DELIMITER) { value ->
            Base64.getUrlEncoder().withoutPadding().encodeToString(value.toByteArray(Charsets.UTF_8))
        }
    }

    /** 符号化されたプロファイル一覧を復元し、不正な保存値は明示的にエラーにする。 */
    fun decode(serialized: String): List<StreamProfile> {
        if (serialized.isBlank()) return emptyList()
        return serialized.lineSequence().map { row ->
            val fields = row.split(FIELD_DELIMITER)
            check(fields.size == FIELD_COUNT) { "保存された配信プロファイルの形式が不正です。" }
            val values = fields.map { field ->
                String(Base64.getUrlDecoder().decode(field), Charsets.UTF_8)
            }
            val platform = StreamPlatform.entries.firstOrNull { it.name == values[2] }
                ?: error("保存された配信先が不正です: ${values[2]}")
            val orientation = VideoOrientation.entries.firstOrNull { it.name == values[3] }
                ?: error("保存された映像向きが不正です: ${values[3]}")
            val frameRate = values[7].toIntOrNull() ?: error("保存されたフレームレートが不正です。")
            val bitrateKbps = values[8].toIntOrNull() ?: error("保存されたビットレートが不正です。")
            StreamProfile(
                id = values[0],
                name = values[1],
                platform = platform,
                orientation = orientation,
                rtmpConfig = RtmpConfig(
                    rtmpUrl = values[4],
                    streamKey = values[5],
                    resolution = values[6],
                    frameRate = frameRate,
                    bitrateKbps = bitrateKbps
                )
            )
        }.toList()
    }
}
