using System.Globalization;
using Microsoft.Extensions.Logging;
using StackCast.Domain.Common;
using StackCast.Domain.StackChan;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Security.Cryptography;

namespace StackCast.Infrastructure.StackChan;

/// <summary>
/// WinRT の BLE API で StackChan に接続し、表情とリップシンクを送る <see cref="IStackChanController"/> の実装。
/// 広告に UUID が含まれない機器があるため、スキャンではなく設定された BLE アドレスへ直接接続する。
/// 切断時は Heartbeat ループが指数バックオフで再接続する。
/// </summary>
public sealed class StackChanBleClient : IStackChanController
{
    /// <summary>StackChan の GATT サービス UUID。</summary>
    public static readonly Guid ServiceUuid = Guid.Parse("7A0247E7-8E88-409B-A959-ABAA88B3E3B0");

    /// <summary>ホスト → 端末（Write）のキャラクタリスティック UUID。</summary>
    public static readonly Guid RxUuid = Guid.Parse("7A0247E8-8E88-409B-A959-ABAA88B3E3B0");

    /// <summary>端末 → ホスト（Notify）のキャラクタリスティック UUID。</summary>
    public static readonly Guid TxUuid = Guid.Parse("7A0247E9-8E88-409B-A959-ABAA88B3E3B0");

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);

    /// <summary>接続前に広告を待つ上限時間。</summary>
    private static readonly TimeSpan AdvertisementWaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PongTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan InitialBackoff = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);

    private readonly ulong _address;
    private readonly string _addressText;
    private readonly ILogger<StackChanBleClient> _logger;

    // GATT 操作と接続状態の変更はこのゲートで直列化する
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _heartbeatCts = new();
    private readonly Task _heartbeatTask;

    private BluetoothLEDevice? _device;
    private GattCharacteristic? _rx;
    private GattCharacteristic? _tx;
    private TaskCompletionSource<bool>? _pongWaiter;
    private ushort _heartbeatSequence;
    private TimeSpan _backoff = InitialBackoff;
    private DateTimeOffset _nextConnectAttempt = DateTimeOffset.MinValue;
    private bool _disposed;

    /// <summary>
    /// クライアントを作り、Heartbeat ループを開始する。
    /// </summary>
    /// <param name="bluetoothAddress">StackChan の BLE アドレス（例: <c>44:1B:F6:E4:82:99</c>）。</param>
    /// <param name="logger">ログ出力先。</param>
    public StackChanBleClient(string bluetoothAddress, ILogger<StackChanBleClient> logger)
    {
        _address = ParseAddress(bluetoothAddress);
        _addressText = bluetoothAddress;
        _logger = logger;
        _heartbeatTask = Task.Run(() => HeartbeatLoopAsync(_heartbeatCts.Token));
    }

    /// <summary>
    /// <c>AA:BB:CC:DD:EE:FF</c> 形式の BLE アドレスを 48 ビットの整数へ変換する。
    /// </summary>
    /// <param name="bluetoothAddress">区切り記号付きの 16 進アドレス。</param>
    /// <exception cref="ArgumentException">形式が不正な場合。</exception>
    public static ulong ParseAddress(string bluetoothAddress)
    {
        var hex = bluetoothAddress.Replace(":", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal);
        if (hex.Length != 12 || !ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
        {
            throw new ArgumentException("BLE アドレスは 'AA:BB:CC:DD:EE:FF' 形式で指定してください。", nameof(bluetoothAddress));
        }

        return value;
    }

    /// <inheritdoc />
    public async Task<Result> SetExpressionAsync(StackChanExpression expression, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var connected = await EnsureConnectedLockedAsync(cancellationToken);
            if (!connected.IsSuccess)
            {
                return connected;
            }

            return await WriteLockedAsync("表情送信", StackChanPacketCodec.EncodeExpression(expression), cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Result> PlaySpeechLipSyncAsync(IReadOnlyList<LipSyncPoint> points, CancellationToken cancellationToken)
    {
        if (points.Count == 0)
        {
            return Result.Success();
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var connected = await EnsureConnectedLockedAsync(cancellationToken);
            if (!connected.IsSuccess)
            {
                return connected;
            }

            // sequence 0 が発話の先頭パケットになるため、発話ごとに 0 から振る
            ushort sequence = 0;
            for (var start = 0; start < points.Count; start += StackChanPacketCodec.MaxPointsPerScPacket)
            {
                var count = Math.Min(StackChanPacketCodec.MaxPointsPerScPacket, points.Count - start);
                var chunk = points.Skip(start).Take(count).ToArray();
                var written = await WriteLockedAsync("リップシンク送信", StackChanPacketCodec.EncodeLipSync(sequence, chunk), cancellationToken);
                if (!written.IsSuccess)
                {
                    return written;
                }

                sequence++;
            }

            return Result.Success();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _heartbeatCts.CancelAsync();
        try
        {
            await _heartbeatTask;
        }
        catch (OperationCanceledException)
        {
            // Heartbeat ループの停止待ちなので無視する
        }

        await _gate.WaitAsync();
        try
        {
            ResetLocked();
        }
        finally
        {
            _gate.Release();
        }

        _heartbeatCts.Dispose();
        _gate.Dispose();
    }

    private bool IsConnectedLocked() =>
        _device is not null
        && _rx is not null
        && _tx is not null
        && _device.ConnectionStatus == BluetoothConnectionStatus.Connected;

    /// <summary>接続済みなら何もしない。未接続なら、再接続待ち時間を過ぎていれば接続を試みる。</summary>
    private async Task<Result> EnsureConnectedLockedAsync(CancellationToken cancellationToken)
    {
        if (IsConnectedLocked())
        {
            return Result.Success();
        }

        if (DateTimeOffset.UtcNow < _nextConnectAttempt)
        {
            return Result.Failure("BLE接続", $"再接続待ちです（{_nextConnectAttempt.LocalDateTime:HH:mm:ss} 以降に再試行）");
        }

        var result = await ConnectLockedAsync(cancellationToken);
        if (result.IsSuccess)
        {
            _backoff = InitialBackoff;
            _logger.LogInformation("StackChan に接続しました: {Address}", _addressText);
            return result;
        }

        _logger.LogWarning("StackChan への接続に失敗しました: {Error}", result.Error);
        _nextConnectAttempt = DateTimeOffset.UtcNow + _backoff;
        _backoff = TimeSpan.FromTicks(Math.Min(_backoff.Ticks * 2, MaxBackoff.Ticks));
        ResetLocked();
        return result;
    }

    /// <summary>
    /// 指定アドレスの広告を受信するまで待つ。上限に達しても例外にはせず、キャッシュ済み機器として接続を試みる。
    /// </summary>
    /// <summary>
    /// 例外を画面表示用の文字列にする。WinRT の例外はメッセージが空のことがあるため、型と HResult も含める。
    /// </summary>
    private static string DescribeException(Exception ex)
    {
        var message = string.IsNullOrWhiteSpace(ex.Message) ? "（メッセージなし）" : ex.Message;
        return $"{ex.GetType().Name} 0x{ex.HResult:X8}: {message}";
    }

    private async Task WaitForAdvertisementAsync(ulong address, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
        {
            if (args.BluetoothAddress == address)
            {
                seen.TrySetResult();
            }
        }

        watcher.Received += OnReceived;
        watcher.Start();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);
            await seen.Task.WaitAsync(timeoutCts.Token);
            _logger.LogInformation("StackChan の広告を受信しました: {Address}", _addressText);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("広告を {Seconds} 秒以内に受信できませんでした。接続を試みます: {Address}", timeout.TotalSeconds, _addressText);
        }
        finally
        {
            watcher.Received -= OnReceived;
            watcher.Stop();
        }
    }

    private async Task<Result> ConnectLockedAsync(CancellationToken cancellationToken)
    {
        const string stage = "BLE接続";
        BluetoothLEDevice? device = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ConnectTimeout);
            var token = timeout.Token;

            // Windows は一度も広告を受信していない機器を FromBluetoothAddressAsync で解決できない。
            // 先に広告を待ってから接続する（bleak の Python 版と同じ順序）。
            await WaitForAdvertisementAsync(_address, AdvertisementWaitTimeout, token);

            device = await BluetoothLEDevice.FromBluetoothAddressAsync(_address).AsTask(token);
            if (device is null)
            {
                return Result.Failure(stage, $"アドレス {_addressText} のデバイスが見つかりません");
            }

            // 広告に UUID が無いため、キャッシュではなく実機から取得する。
            // UUID 指定の取得は Windows で Unreachable になったため、bleak と同じく全サービスを取得してから絞り込む。
            var services = await device.GetGattServicesAsync(BluetoothCacheMode.Uncached).AsTask(token);
            if (services.Status != GattCommunicationStatus.Success)
            {
                return Result.Failure(stage, $"サービス取得に失敗: {services.Status}");
            }

            var service = services.Services.FirstOrDefault(s => s.Uuid == ServiceUuid);
            if (service is null)
            {
                return Result.Failure(stage, $"サービス {ServiceUuid} が見つかりません");
            }

            var rx = await GetCharacteristicAsync(service, RxUuid, token);
            var tx = await GetCharacteristicAsync(service, TxUuid, token);
            if (rx is null || tx is null)
            {
                return Result.Failure(stage, "RX / TX キャラクタリスティックが見つかりません");
            }

            var notify = await tx.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(token);
            if (notify != GattCommunicationStatus.Success)
            {
                return Result.Failure(stage, $"Notify の有効化に失敗: {notify}");
            }

            tx.ValueChanged += OnValueChanged;
            device.ConnectionStatusChanged += OnConnectionStatusChanged;
            _device = device;
            _rx = rx;
            _tx = tx;
            device = null; // 所有権を _device に移したので finally で破棄しない
            return Result.Success();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Result.Failure(stage, $"タイムアウト（{ConnectTimeout.TotalSeconds:0} 秒）");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "BLE接続で例外が発生しました: {Address}", _addressText);
            return Result.Failure(stage, DescribeException(ex));
        }
        finally
        {
            device?.Dispose();
        }
    }

    private static async Task<GattCharacteristic?> GetCharacteristicAsync(
        GattDeviceService service, Guid uuid, CancellationToken cancellationToken)
    {
        var result = await service.GetCharacteristicsForUuidAsync(uuid, BluetoothCacheMode.Uncached).AsTask(cancellationToken);
        return result.Status == GattCommunicationStatus.Success && result.Characteristics.Count > 0
            ? result.Characteristics[0]
            : null;
    }

    /// <summary>1 パケットを書き込む。書き込み失敗時は接続を破棄し、次回の操作で再接続させる。</summary>
    private async Task<Result> WriteLockedAsync(string stage, byte[] packet, CancellationToken cancellationToken)
    {
        var rx = _rx;
        if (rx is null)
        {
            return Result.Failure(stage, "未接続です");
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(OperationTimeout);
            var status = await rx.WriteValueAsync(
                CryptographicBuffer.CreateFromByteArray(packet),
                GattWriteOption.WriteWithResponse).AsTask(timeout.Token);
            if (status != GattCommunicationStatus.Success)
            {
                ResetLocked();
                return Result.Failure(stage, $"書き込みに失敗: {status}");
            }

            return Result.Success();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            ResetLocked();
            return Result.Failure(stage, $"タイムアウト（{OperationTimeout.TotalSeconds:0} 秒）");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "BLE送信で例外が発生しました: {Address}", _addressText);
            ResetLocked();
            return Result.Failure(stage, DescribeException(ex));
        }
    }

    /// <summary>Heartbeat を送り、Pong が返れば true を返す。</summary>
    private async Task<bool> PingLockedAsync(CancellationToken cancellationToken)
    {
        var waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pongWaiter = waiter;
        try
        {
            var written = await WriteLockedAsync("Heartbeat送信", StackChanPacketCodec.EncodeHeartbeat(++_heartbeatSequence), cancellationToken);
            if (!written.IsSuccess)
            {
                return false;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(PongTimeout);
            await waiter.Task.WaitAsync(timeout.Token);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            _pongWaiter = null;
        }
    }

    /// <summary>一定間隔で接続を確認し、Heartbeat で生存を確かめる。失敗時は次の周期で再接続する。</summary>
    private async Task HeartbeatLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(HeartbeatInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                await _gate.WaitAsync(cancellationToken);
                try
                {
                    var connected = await EnsureConnectedLockedAsync(cancellationToken);
                    if (connected.IsSuccess && !await PingLockedAsync(cancellationToken))
                    {
                        _logger.LogWarning("Heartbeat に Pong が返りませんでした。接続を作り直します。");
                        ResetLocked();
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Heartbeat ループで例外が発生しました。");
                }
                finally
                {
                    _gate.Release();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Dispose による停止
        }
    }

    private void OnValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        CryptographicBuffer.CopyToByteArray(args.CharacteristicValue, out var data);
        if (StackChanPacketCodec.IsPong(data))
        {
            var waiter = _pongWaiter;
            waiter?.TrySetResult(true);
        }
    }

    private void OnConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
        {
            _logger.LogWarning("StackChan の BLE 接続が切れました。次の送信または Heartbeat で再接続します。");
        }
    }

    /// <summary>購読を解除し、デバイスを破棄する。呼び出し側は <see cref="_gate"/> を保持していること。</summary>
    private void ResetLocked()
    {
        if (_tx is not null)
        {
            _tx.ValueChanged -= OnValueChanged;
        }

        if (_device is not null)
        {
            _device.ConnectionStatusChanged -= OnConnectionStatusChanged;
            _device.Dispose();
        }

        _device = null;
        _rx = null;
        _tx = null;
    }
}
