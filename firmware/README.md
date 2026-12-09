# StackCast ｽﾀｯｸﾁｬﾝ BLE 受信ファームウェア (M5Stack CoreS3)

## 概要

`StackCast` Android アプリから Bluetooth Low Energy (BLE) 経由で送信されるリップシンク開度および首振りサーボ角度パケットを受信し、M5Stack CoreS3 上の `M5Avatar`（口パク・表情）とパン/チルトサーボをリアルタイム連動させるファームウェアです。

---

## 🛠️ ハードウェア仕様・ピン配置

- **ターゲットボード**: M5Stack CoreS3 (ESP32-S3)
- **アドバタイズ名**: `StackChan-CoreS3`
- **純正ボディの首サーボ制御 (公式 Stack-chan と同じ方式)**:
  - 首サーボはシリアルサーボ (SCS)。PWM ではないため、`GPIO 1` / `GPIO 2` の PWM 出力では動きません。
  - サーボ通信: UART 1, TX `GPIO 6`, RX `GPIO 7`, 1,000,000 bps
  - サーボ ID: 水平 (Yaw) = `1`, 垂直 (Pitch) = `2`
  - サーボ電源: 内部 I2C の PY32 IO エキスパンダ (アドレス `0x6F`) の出力 0 で ON/OFF。起動時に ON、切断時に OFF
  - 正面 (90 度) の raw 値: Yaw `460`, Pitch `620`
  - 参考: 公式 `stack-chan/stack-chan` の `M5StackChan` サーボ実装

---

## 📡 BLE 通信仕様

- **サービス UUID**: `7A0247E7-8E88-409B-A959-ABAA88B3E3B0`
- **RX キャラクタリスティック (書き込み: Android -> ｽﾀｯｸﾁｬﾝ)**: `7A0247E8-8E88-409B-A959-ABAA88B3E3B0` (Write / Write Without Response)
- **TX キャラクタリスティック (通知: ｽﾀｯｸﾁｬﾝ -> Android)**: `7A0247E9-8E88-409B-A959-ABAA88B3E3B0` (Notify)

### パケットフォーマット

すべてのパケットは先頭 1 バイトのヘッダ `0xAA` (RX) から始まります。

#### 0. 発話リップシンク・モーションパケット (`"SC"` ヘッダ, 可変長)

Android アプリが発話 (TTS) に同期して送る口パク・首振りの時系列データです。各点は発話開始からの時刻 (ms) 付きで、受信後に時刻基準で再生します。

| オフセット | 型 | 説明 |
| --- | --- | --- |
| 0-1 | ASCII | ヘッダ (`S` `C`) |
| 2 | uint8 | バージョン (`1`) |
| 3-4 | uint16 (LE) | シーケンス番号。`0` は発話の先頭パケットを示し、再生基準時刻を設定する |
| 5 | uint8 | 点の数 `count` |
| 6 + 7×i | | 点 i (7 bytes) |

点のフォーマット (7 bytes):

| オフセット | 型 | 説明 |
| --- | --- | --- |
| 0-3 | uint32 (LE) | 発話開始からの時刻 `timestampMs` |
| 4 | uint8 | 口の開度 `lip` (0 ~ 255) |
| 5-6 | int16 (LE) | 水平角度 `yaw` (中央 90度, Android 側は 60 ~ 120度の範囲で送信) |

発話が終わり、最後の点から 500ms 以上経過すると口を閉じ、首を中央 (90度) に戻します。切断時はキューを破棄して中央に戻します。

#### 1. リップシンク & サーボ角度パケット (Type: `0x01`, 計 7 bytes)

| オフセット | 型 | 説明 |
| --- | --- | --- |
| 0 | uint8 | ヘッダ (`0xAA`) |
| 1 | uint8 | タイプ (`0x01`) |
| 2 | uint8 | 口の開度 `lipOpening` (0 ~ 100) |
| 3-4 | int16 (LE) | 水平角度 `yawAngle` (0 ~ 180度, 90が中央) |
| 5-6 | int16 (LE) | 垂直角度 `pitchAngle` (45 ~ 135度, 90が中央) |

#### 2. 表情指定パケット (Type: `0x02`, 計 3 bytes)

- `[0xAA] [0x02] [expression: 0:Neutral, 1:Happy, 2:Angry, 3:Sad, 4:Doubt, 5:Sleep]`

#### 3. サーボトルク制御パケット (Type: `0x03`, 計 3 bytes)

- `[0xAA] [0x03] [enable: 0=脱力(トルクオフ), 1=トルクオン]`

#### 4. ハートビート Ping/Pong (Type: `0x10`, 計 4 bytes)

- 送信: `[0xAA] [0x10] [sequence: uint16]`
- 返信: `[0x55] [0x10] [sequence: uint16]` (TX Notify)

---

## 🚀 ビルド & 書き込み手順

M5Stack CoreS3 を USB ケーブルで PC に接続した状態で、以下のコマンドを実行します。

PlatformIO Core CLIを使用してビルドおよび書き込みを行います。

### 1. ビルドの検証

```bash
pio run -d firmware
```

### 2. 実機への書き込み

```bash
pio run -d firmware -t upload
```

### 3. シリアルモニターで動作確認

```bash
pio device monitor -b 115200
```

起動時に `BLE Advertising started: StackChan-CoreS3` と出力され、画面にスタックちゃんの顔（アバター）が表示されれば準備完了です！
スマホの `nRF Connect` でスキャンすると `StackChan-CoreS3` が見つかるようになります。
