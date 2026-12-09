"""使い捨ての BLE 接続検証スクリプト (実機スモークテスト用)。

StackChan のアドレスを指定してスキャン → 接続 → サービス確認 → Notify 有効化 →
表情パケット送信 → 切断、の一連をログに出す。
Blue Falcon 版 (spike/) と同じ手順を Bleak で再現し、Windows の BLE 経路が使えるかを判断する。
"""

import asyncio
import sys
from datetime import datetime

from bleak import BleakClient, BleakScanner

# 検証対象 StackChan の BLE アドレス (Windows では MAC 形式)
STACKCHAN_ADDRESS = "44:1B:F6:E4:82:99"

# GATT UUID (firmware/include/ble_protocol.h と一致させる)
SERVICE_UUID = "7A0247E7-8E88-409B-A959-ABAA88B3E3B0"
RX_UUID = "7A0247E8-8E88-409B-A959-ABAA88B3E3B0"  # Write 用
TX_UUID = "7A0247E9-8E88-409B-A959-ABAA88B3E3B0"  # Notify 用

# スキャンで StackChan を見つけるまでの待ち時間 (秒)
SCAN_TIMEOUT_SEC = 30.0

# 接続・探索・書き込みの待ち時間 (秒)
OP_TIMEOUT_SEC = 15.0

# 表情パケットのヘッダとタイプ (firmware の 0xAA 送信 / 0x02 Expression)
HEADER_TO_DEVICE = 0xAA
TYPE_EXPRESSION = 0x02
TYPE_HEARTBEAT = 0x10

# 表情 ID: 0 Neutral, 1 Happy, 2 Angry
EXPRESSION_SEQUENCE = [(1, "happy"), (2, "angry"), (0, "neutral")]

# Heartbeat などの通知を待つ時間 (秒)
NOTIFY_WAIT_SEC = 5.0


def log(message: str) -> None:
    """タイムスタンプ付きで標準出力へ書き出す。

    Args:
        message: 出力するメッセージ。
    """
    now = datetime.now().strftime("%H:%M:%S.%f")[:-3]
    print(f"[{now}] {message}", flush=True)


def make_notify_handler(pong_event: asyncio.Event):
    """TX の通知を受けてログに出し、Pong (Heartbeat 応答) なら待機中のイベントを立てるハンドラを作る。

    Args:
        pong_event: Pong 受信時に set するイベント。

    Returns:
        Bleak の start_notify に渡すコールバック。
    """

    def handler(_sender, data: bytearray) -> None:
        log(f"受信(TX): {data.hex(' ').upper()}")
        # 応答の先頭は 0x55 (TX ヘッダ)、2 バイト目が Heartbeat タイプ 0x10
        if len(data) >= 2 and data[1] == TYPE_HEARTBEAT:
            pong_event.set()

    return handler


async def run() -> int:
    """検証の一連を実行する。

    Returns:
        成功なら 0、失敗なら 1。
    """
    log(f"スキャン開始: {STACKCHAN_ADDRESS} ({SCAN_TIMEOUT_SEC:.0f} 秒)")
    device = await BleakScanner.find_device_by_address(STACKCHAN_ADDRESS, timeout=SCAN_TIMEOUT_SEC)
    if device is None:
        log("失敗: スキャンでアドレスが見つからなかった")
        return 1
    log(f"発見: name={device.name} address={device.address}")

    async with BleakClient(device, timeout=OP_TIMEOUT_SEC) as client:
        log(f"接続完了: connected={client.is_connected}")

        services = client.services
        service = services.get_service(SERVICE_UUID)
        if service is None:
            log(f"失敗: サービス {SERVICE_UUID} が見つからない")
            return 1
        if services.get_characteristic(RX_UUID) is None or services.get_characteristic(TX_UUID) is None:
            log("失敗: RX または TX キャラクタリスティックが見つからない")
            return 1
        log("サービス / キャラクタリスティック確認: OK")

        pong_event = asyncio.Event()
        await client.start_notify(TX_UUID, make_notify_handler(pong_event))
        log("Notify 有効化")

        for expression_id, name in EXPRESSION_SEQUENCE:
            packet = bytes([HEADER_TO_DEVICE, TYPE_EXPRESSION, expression_id])
            await client.write_gatt_char(RX_UUID, packet, response=True)
            log(f"送信 expression={name} packet={packet.hex(' ').upper()} result=OK")
            await asyncio.sleep(2.0)

        # Heartbeat (Ping) を送り、Pong が Notify で返るかを確認する
        ping_sequence = 1
        ping = bytes([HEADER_TO_DEVICE, TYPE_HEARTBEAT]) + ping_sequence.to_bytes(2, "little")
        await client.write_gatt_char(RX_UUID, ping, response=True)
        log(f"送信 Ping packet={ping.hex(' ').upper()}")
        try:
            await asyncio.wait_for(pong_event.wait(), timeout=NOTIFY_WAIT_SEC)
            log("Pong 受信: Notify 経路 OK")
        except asyncio.TimeoutError:
            log("Pong 未受信: Notify 経路を確認できず")

        await client.stop_notify(TX_UUID)
        log("切断します")

    log("切断完了")
    return 0


def main() -> int:
    """エントリポイント。例外は失敗としてログに出す。

    Returns:
        成功なら 0、失敗なら 1。
    """
    sys.stdout.reconfigure(encoding="utf-8")
    try:
        return asyncio.run(run())
    except Exception as e:  # 実機検証用のため、どの例外でもログに残す
        log(f"失敗: {type(e).__name__}: {e}")
        return 1


if __name__ == "__main__":
    sys.exit(main())
