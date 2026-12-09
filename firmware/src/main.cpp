/**
 * @file main.cpp
 * @brief StackCast ｽﾀｯｸﾁｬﾝ BLE 受信ファームウェア (M5Stack CoreS3)
 * 
 * Android アプリ (StackCast) から BLE 経由で送信された LipSyncMotion パケットを受信し、
 * M5Avatar による表情・口パク描画およびサーボモーターのパン/チルト駆動を行います。
 */

#include <M5Unified.h>
#include <Avatar.h>
#include <NimBLEDevice.h>
#include "ble_protocol.h"

using namespace m5avatar;

// ============================================================================
// 純正ボディのサーボ設定 (公式 Stack-chan の M5StackChan 設定と同じ値)
// ============================================================================
// 首サーボは PWM ではなく、UART 1 本で ID 指定して角度を送るシリアルサーボ (SCS)。
// サーボ電源は PY32 IO エキスパンダ (内部 I2C) の GPIO0 で ON/OFF する。
#define SERVO_UART_TX_PIN 6
#define SERVO_UART_RX_PIN 7
#define SERVO_UART_BAUD 1000000
#define SERVO_ID_YAW 1    // 水平首振り (Yaw)
#define SERVO_ID_PITCH 2  // 垂直首振り (Pitch)
#define SERVO_ZERO_YAW 460
#define SERVO_ZERO_PITCH 620
#define PY32_I2C_ADDRESS 0x6F
#define PY32_SERVO_POWER_PIN 0
#define SERVO_CENTER_DEG 90  // アプリ側の角度 90 度を正面とする
// 発話中の首の移動時間 (ms)。20ms ごとの目標更新を、この時間をかけて滑らかに追従させる
#define SERVO_MOVE_TIME_MS 200

// ============================================================================
// グローバル変数
// ============================================================================
Avatar avatar;
HardwareSerial servoBus(1);

NimBLEServer* pServer = nullptr;
NimBLECharacteristic* pTxCharacteristic = nullptr;

bool isConnected = false;
bool servoTorqueOn = false;

// 目標サーボ角度
int currentYaw = 90;
int currentPitch = 90;

// ============================================================================
// サーボ制御関数
// ============================================================================
// 純正ボディのサーボは PWM ではなく、UART のシリアルサーボ (SCS) に ID で指令を送る。
// サーボ電源は PY32 IO エキスパンダ (内部 I2C) の出力で ON/OFF する。
constexpr uint8_t SCS_CMD_WRITE = 0x03;
constexpr uint8_t SCS_ADDR_TORQUE_ENABLE = 40;
constexpr uint8_t SCS_ADDR_GOAL_POSITION = 42;

constexpr uint8_t PY32_REG_DIRECTION = 0x03;
constexpr uint8_t PY32_REG_OUTPUT = 0x05;
constexpr uint8_t PY32_REG_PULL_UP = 0x09;
constexpr uint8_t PY32_REG_PULL_DOWN = 0x0B;
constexpr uint32_t PY32_I2C_FREQ = 100000;

void py32WriteBit(uint8_t reg, uint8_t bit, bool value) {
    uint8_t v = M5.In_I2C.readRegister8(PY32_I2C_ADDRESS, reg, PY32_I2C_FREQ);
    v = value ? (v | (1 << bit)) : (v & ~(1 << bit));
    M5.In_I2C.writeRegister8(PY32_I2C_ADDRESS, reg, v, PY32_I2C_FREQ);
}

// サーボ電源の出力設定 (公式と同じ: 出力方向 + プルアップ、プルダウン無効)
void initServoPowerPin() {
    py32WriteBit(PY32_REG_DIRECTION, PY32_SERVO_POWER_PIN, true);
    py32WriteBit(PY32_REG_PULL_UP, PY32_SERVO_POWER_PIN, true);
    py32WriteBit(PY32_REG_PULL_DOWN, PY32_SERVO_POWER_PIN, false);
}

void setServoPower(bool on) {
    py32WriteBit(PY32_REG_OUTPUT, PY32_SERVO_POWER_PIN, on);
}

// SCS 書き込みパケット: FF FF ID LEN CMD ADDR DATA... CHK
// LEN = DATA 長 + 3 (CMD, ADDR, CHK)、CHK = (ID から DATA までの和) の反転下位8bit
void scsWrite(uint8_t id, uint8_t addr, const uint8_t* data, uint8_t dataLen) {
    uint8_t buf[16];
    uint8_t length = dataLen + 3;
    uint8_t sum = id + length + SCS_CMD_WRITE + addr;
    uint8_t n = 0;
    buf[n++] = 0xFF;
    buf[n++] = 0xFF;
    buf[n++] = id;
    buf[n++] = length;
    buf[n++] = SCS_CMD_WRITE;
    buf[n++] = addr;
    for (uint8_t i = 0; i < dataLen; i++) {
        buf[n++] = data[i];
        sum += data[i];
    }
    buf[n++] = (uint8_t)~sum;

    // サーボからの応答 (ステータスパケット) が溜まらないよう、送信前に受信バッファを空にする
    while (servoBus.available()) {
        servoBus.read();
    }
    servoBus.write(buf, n);
}

void scsWriteTorque(uint8_t id, bool enable) {
    uint8_t value = enable ? 1 : 0;
    scsWrite(id, SCS_ADDR_TORQUE_ENABLE, &value, 1);
}

void scsWritePositionInTime(uint8_t id, uint16_t raw, uint16_t timeMs) {
    // 位置 (2 bytes) と移動時間 (2 bytes) を続けて書く。上位バイトを先に送る。
    uint8_t data[4] = {
        (uint8_t)(raw >> 8), (uint8_t)(raw & 0xFF),
        (uint8_t)(timeMs >> 8), (uint8_t)(timeMs & 0xFF),
    };
    scsWrite(id, SCS_ADDR_GOAL_POSITION, data, 4);
}

// 角度 (アプリ側の度数, 90 が正面) を公式の可動域でクランプし、サーボの raw 値 (0〜1000) に変換する。
// 角度は 0.1 度単位に直し、1 単位あたり 0.32 raw 進める (公式 m5stackchan-servo と同じ係数)。
uint16_t degreesToRaw(int degrees, int zeroRaw, int minDeci, int maxDeci) {
    int deci = constrain((degrees - SERVO_CENTER_DEG) * 10, minDeci, maxDeci);
    int raw = zeroRaw + (int)(deci * 0.32f);
    return (uint16_t)constrain(raw, 0, 1000);
}

// timeMs 0 は即座に動かす。0 より大きい場合はその時間かけて目標へ動く。
void writeYawPitchRaw(int yaw, int pitch, uint16_t timeMs = 0) {
    // 公式の可動域: Yaw ±1280 (0.1度)、Pitch 50〜850 (0.1度)
    scsWritePositionInTime(SERVO_ID_YAW, degreesToRaw(yaw, SERVO_ZERO_YAW, -1280, 1280), timeMs);
    scsWritePositionInTime(SERVO_ID_PITCH, degreesToRaw(pitch, SERVO_ZERO_PITCH, 50, 850), timeMs);
}

void setServoTorque(bool enable);

void initServos() {
    initServoPowerPin();
    servoBus.begin(SERVO_UART_BAUD, SERIAL_8N1, SERVO_UART_RX_PIN, SERVO_UART_TX_PIN);
    M5_LOGI("Servo bus ready: UART1 TX=%d RX=%d", SERVO_UART_TX_PIN, SERVO_UART_RX_PIN);

    setServoTorque(true);
    writeYawPitchRaw(90, 90);
}

// 起動時に Yaw を 80度 → 100度 → 90度 と小さく動かし、サーボが実際に動くか確認する。
// 動かない場合は電源 (PY32 の出力) とシリアル配線を確認する。
void sweepYawForCheck() {
    const int angles[] = {80, 100, 90};
    for (int angle : angles) {
        scsWritePositionInTime(SERVO_ID_YAW, degreesToRaw(angle, SERVO_ZERO_YAW, -1280, 1280), 0);
        M5_LOGI("Servo check: Yaw=%d", angle);
        delay(700);
    }
    currentYaw = 90;
}

void setServoTorque(bool enable) {
    if (enable == servoTorqueOn) return;

    if (enable) {
        // 電源を入れてから torque を有効にする
        setServoPower(true);
        delay(100);
        scsWriteTorque(SERVO_ID_YAW, true);
        scsWriteTorque(SERVO_ID_PITCH, true);
        servoTorqueOn = true;
        M5_LOGI("Servo torque ON");
    } else {
        scsWriteTorque(SERVO_ID_YAW, false);
        scsWriteTorque(SERVO_ID_PITCH, false);
        setServoPower(false);
        servoTorqueOn = false;
        M5_LOGI("Servo torque OFF (power off)");
    }
}

void updateServoAngles(int yaw, int pitch) {
    if (!servoTorqueOn) return;

    // 安全のため角度を 0〜180 にクランプ
    yaw = constrain(yaw, 0, 180);
    pitch = constrain(pitch, 45, 135); // 垂直は可動域を狭めに制限

    currentYaw = yaw;
    currentPitch = pitch;

    writeYawPitchRaw(currentYaw, currentPitch, SERVO_MOVE_TIME_MS);
}

// ============================================================================
// 発話リップシンク再生キュー
// ============================================================================
// 'SC' パケットの各点は発話開始からの時刻 (ms) 付きで届くため、受信時に即適用せず
// 時刻基準で再生する。BLE 受信コールバックと loop() は別タスクで動くため spinlock で保護する。
struct SpeechPoint {
    uint32_t timestampMs;
    uint8_t lip;
    int16_t yaw;
};

// 20ms 窓で約40秒分の点を保持できる
constexpr size_t SPEECH_QUEUE_CAPACITY = 2048;
// 最後の点を受信してから、発話終了とみなして中立位置へ戻すまでの猶予 (ms)
constexpr uint32_t SPEECH_END_HOLD_MS = 500;

SpeechPoint speechQueue[SPEECH_QUEUE_CAPACITY];
size_t speechHead = 0;
size_t speechCount = 0;
uint32_t speechStartMs = 0;
uint32_t speechLastTsMs = 0;
bool speechActive = false;
portMUX_TYPE speechMux = portMUX_INITIALIZER_UNLOCKED;

// 発話の先頭パケット (seq == 0) で呼ぶ。以前のキューを破棄し、時刻基準を現在時刻に設定する
void startSpeechMotion() {
    portENTER_CRITICAL(&speechMux);
    speechHead = 0;
    speechCount = 0;
    speechLastTsMs = 0;
    speechStartMs = millis();
    speechActive = true;
    portEXIT_CRITICAL(&speechMux);
}

// 切断時などに再生を止め、キューを破棄する
void stopSpeechMotion() {
    portENTER_CRITICAL(&speechMux);
    speechHead = 0;
    speechCount = 0;
    speechLastTsMs = 0;
    speechActive = false;
    portEXIT_CRITICAL(&speechMux);
}

// 点をキューに追加する。キュー満杯時は false を返す
bool enqueueSpeechPoint(const SpeechPoint& point) {
    bool accepted = false;
    portENTER_CRITICAL(&speechMux);
    if (speechCount < SPEECH_QUEUE_CAPACITY) {
        speechQueue[(speechHead + speechCount) % SPEECH_QUEUE_CAPACITY] = point;
        speechCount++;
        if (point.timestampMs > speechLastTsMs) speechLastTsMs = point.timestampMs;
        // 途中で一時的に空になっていた場合も、後続の点で再開する
        speechActive = true;
        accepted = true;
    }
    portEXIT_CRITICAL(&speechMux);
    return accepted;
}

// loop() から毎フレーム呼ぶ。再生時刻に到達した点のうち最新のものだけを適用する
void updateSpeechMotion() {
    SpeechPoint latest{};
    bool hasPoint = false;
    bool finished = false;

    portENTER_CRITICAL(&speechMux);
    if (speechActive) {
        uint32_t elapsed = millis() - speechStartMs;
        while (speechCount > 0 && speechQueue[speechHead].timestampMs <= elapsed) {
            latest = speechQueue[speechHead];
            hasPoint = true;
            speechHead = (speechHead + 1) % SPEECH_QUEUE_CAPACITY;
            speechCount--;
        }
        if (speechCount == 0 && elapsed > speechLastTsMs + SPEECH_END_HOLD_MS) {
            speechActive = false;
            finished = true;
        }
    }
    portEXIT_CRITICAL(&speechMux);

    if (hasPoint) {
        avatar.setMouthOpenRatio(latest.lip / 255.0f);
        updateServoAngles(latest.yaw, currentPitch);
    }
    if (finished) {
        avatar.setMouthOpenRatio(0.0f);
        updateServoAngles(90, 90);
        M5_LOGI("Speech motion finished");
    }
}

// ============================================================================
// 表情マッピング
// ============================================================================
void applyExpression(uint8_t expr) {
    switch (expr) {
        case EXPR_HAPPY:
            avatar.setExpression(Expression::Happy);
            break;
        case EXPR_ANGRY:
            avatar.setExpression(Expression::Angry);
            break;
        case EXPR_SAD:
            avatar.setExpression(Expression::Sad);
            break;
        case EXPR_DOUBT:
            avatar.setExpression(Expression::Doubt);
            break;
        case EXPR_SLEEP:
            avatar.setExpression(Expression::Sleepy);
            break;
        case EXPR_NEUTRAL:
        default:
            avatar.setExpression(Expression::Neutral);
            break;
    }
}

// ============================================================================
// BLE コールバック
// ============================================================================
class ServerCallbacks : public NimBLEServerCallbacks {
    void onConnect(NimBLEServer* pServer, ble_gap_conn_desc* desc) override {
        isConnected = true;
        M5_LOGI("BLE Client connected: %s", NimBLEAddress(desc->peer_ota_addr).toString().c_str());
        avatar.setExpression(Expression::Happy);
        delay(500);
        avatar.setExpression(Expression::Neutral);
    }

    void onDisconnect(NimBLEServer* pServer) override {
        isConnected = false;
        M5_LOGI("BLE Client disconnected. Restarting advertising...");
        avatar.setExpression(Expression::Sad);
        avatar.setMouthOpenRatio(0.0f);
        stopSpeechMotion();

        // 切断時は安全のためサーボを正面に戻す
        updateServoAngles(90, 90);

        // アドバタイズ再開
        NimBLEDevice::startAdvertising();
    }
};

class RxCallbacks : public NimBLECharacteristicCallbacks {
    void onWrite(NimBLECharacteristic* pCharacteristic) override {
        std::string rxValue = pCharacteristic->getValue();
        if (rxValue.length() == 0) return;

        const uint8_t* data = (const uint8_t*)rxValue.data();
        size_t len = rxValue.length();

        M5_LOGI("RX packet received: len=%u, bytes=%02X %02X %02X %02X %02X %02X %02X %02X",
            (unsigned)len,
            len > 0 ? data[0] : 0,
            len > 1 ? data[1] : 0,
            len > 2 ? data[2] : 0,
            len > 3 ? data[3] : 0,
            len > 4 ? data[4] : 0,
            len > 5 ? data[5] : 0,
            len > 6 ? data[6] : 0,
            len > 7 ? data[7] : 0);

        // 1. Androidアプリ (LipSyncMotionPacketCodec) からの 'SC' リップシンクパケット判定
        // フォーマット: "SC" (2) | version (1) | sequence uint16 LE (2) | count (1) | 点 × count
        // 点: timestampMs uint32 LE (4) | lip uint8 (1) | yaw int16 LE (2)
        if (len >= 6 && data[0] == 'S' && data[1] == 'C') {
            uint8_t version = data[2];
            if (version != 1) {
                M5_LOGW("Unsupported SC version: %u", version);
                return;
            }
            uint16_t sequence = data[3] | (data[4] << 8);
            uint8_t count = data[5];

            // sequence 0 は発話の先頭パケット
            if (sequence == 0) startSpeechMotion();

            size_t accepted = 0;
            for (uint8_t i = 0; i < count; i++) {
                size_t offset = 6 + i * 7;
                if (offset + 7 > len) break;

                SpeechPoint point{};
                point.timestampMs = (uint32_t)data[offset]
                    | ((uint32_t)data[offset + 1] << 8)
                    | ((uint32_t)data[offset + 2] << 16)
                    | ((uint32_t)data[offset + 3] << 24);
                point.lip = data[offset + 4];
                point.yaw = (int16_t)(data[offset + 5] | (data[offset + 6] << 8));
                if (enqueueSpeechPoint(point)) accepted++;
            }
            if (accepted < count) {
                M5_LOGW("SC queue full: seq=%u accepted=%u/%u", sequence, (unsigned)accepted, count);
            }
            M5_LOGI("SC packet: seq=%u count=%u accepted=%u", sequence, count, (unsigned)accepted);
            return;
        }

        if (len < 6 && data[0] == 'S') {
            M5_LOGW("Partial SC packet fragment received: len=%u", (unsigned)len);
            return;
        }

        // 2. コマンドパケット (0xAA ヘッダ) のチェック
        if (data[0] != PACKET_HEADER_RX) {
            M5_LOGW("Invalid packet header: 0x%02X", data[0]);
            return;
        }

        uint8_t type = data[1];

        switch (type) {
            case PACKET_TYPE_LIP_SYNC_SERVO: {
                if (len < sizeof(LipSyncServoPacket)) return;
                const auto* packet = (const LipSyncServoPacket*)data;

                // 1. 口パク開度の適用 (0 ~ 100 -> 0.0 ~ 1.0)
                float ratio = (float)packet->lipOpening / 100.0f;
                ratio = constrain(ratio, 0.0f, 1.0f);
                avatar.setMouthOpenRatio(ratio);

                // 2. サーボ角度の適用
                updateServoAngles(packet->yawAngle, packet->pitchAngle);
                M5_LOGI("PACKET_TYPE_LIP_SYNC_SERVO: lipOpening=%u ratio=%.3f yaw=%d pitch=%d", packet->lipOpening, ratio, packet->yawAngle, packet->pitchAngle);
                break;
            }

            case PACKET_TYPE_EXPRESSION: {
                if (len < sizeof(ExpressionPacket)) return;
                const auto* packet = (const ExpressionPacket*)data;
                applyExpression(packet->expression);
                M5_LOGI("PACKET_TYPE_EXPRESSION: expression=%u", packet->expression);
                break;
            }

            case PACKET_TYPE_SERVO_TORQUE: {
                if (len < sizeof(ServoTorquePacket)) return;
                const auto* packet = (const ServoTorquePacket*)data;
                setServoTorque(packet->enable != 0);
                M5_LOGI("PACKET_TYPE_SERVO_TORQUE: enable=%u", packet->enable);
                break;
            }

            case PACKET_TYPE_HEARTBEAT: {
                if (len < sizeof(HeartbeatPacket)) return;
                const auto* rxPacket = (const HeartbeatPacket*)data;

                // Pong レスポンスを送信
                if (pTxCharacteristic != nullptr) {
                    HeartbeatPacket txPacket;
                    txPacket.header = PACKET_HEADER_TX;
                    txPacket.type = PACKET_TYPE_HEARTBEAT;
                    txPacket.sequence = rxPacket->sequence;

                    pTxCharacteristic->setValue((uint8_t*)&txPacket, sizeof(HeartbeatPacket));
                    pTxCharacteristic->notify();
                }
                break;
            }

            default:
                M5_LOGW("Unknown packet type: 0x%02X", type);
                break;
        }
    }
};

// ============================================================================
// BLE 初期化
// ============================================================================
void initBLE() {
    NimBLEDevice::init(STACKCHAN_BLE_DEVICE_NAME);
    NimBLEDevice::setPower(ESP_PWR_LVL_P9); // 最大送信電力

    pServer = NimBLEDevice::createServer();
    pServer->setCallbacks(new ServerCallbacks());

    NimBLEService* pService = pServer->createService(STACKCHAN_SERVICE_UUID);

    // RX キャラクタリスティック (書き込み受付)
    NimBLECharacteristic* pRxCharacteristic = pService->createCharacteristic(
        STACKCHAN_RX_CHARACTERISTIC_UUID,
        NIMBLE_PROPERTY::WRITE | NIMBLE_PROPERTY::WRITE_NR
    );
    pRxCharacteristic->setCallbacks(new RxCallbacks());

    // TX キャラクタリスティック (通知送信)
    pTxCharacteristic = pService->createCharacteristic(
        STACKCHAN_TX_CHARACTERISTIC_UUID,
        NIMBLE_PROPERTY::NOTIFY
    );

    pService->start();

    // アドバタイズ設定
    NimBLEAdvertising* pAdvertising = NimBLEDevice::getAdvertising();
    pAdvertising->addServiceUUID(STACKCHAN_SERVICE_UUID);
    pAdvertising->setName(STACKCHAN_BLE_DEVICE_NAME);
    pAdvertising->setScanResponse(true);
    pAdvertising->start();

    M5_LOGI("BLE Advertising started: %s", STACKCHAN_BLE_DEVICE_NAME);
}

// ============================================================================
// セットアップ & ループ
// ============================================================================
void setup() {
    auto cfg = M5.config();
    M5.begin(cfg);

    M5_LOGI("=== StackCast ｽﾀｯｸﾁｬﾝ BLE Firmware Initializing ===");

    // 1. サーボの初期化
    initServos();
    // 配線・電源の動作確認として首を左右に往復させる
    sweepYawForCheck();

    // 2. M5Avatar (アバター画面) の初期化
    avatar.init();
    avatar.setExpression(Expression::Neutral);

    // 3. BLE サーバーの初期化
    initBLE();

    M5_LOGI("=== StackCast ｽﾀｯｸﾁｬﾝ BLE Firmware Ready ===");
}

void loop() {
    M5.update();

    // 本体のタッチ操作などでテスト動作
    if (M5.Touch.getCount() > 0) {
        auto touch = M5.Touch.getDetail();
        if (touch.wasPressed()) {
            M5_LOGI("Screen touched! Cycling expression...");
            static int exprIdx = 0;
            exprIdx = (exprIdx + 1) % 6;
            applyExpression(exprIdx);
        }
    }

    updateSpeechMotion();

    delay(33); // 約30FPSで更新
}
