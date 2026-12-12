# AGENTS.md

このファイルは、リポジトリ内でコードを生成・編集する AI エージェント向けの運用指示です。
**StackCast** は、配信・コメント取得・AI 返信・音声合成・ｽﾀｯｸﾁｬﾝ制御を担当するリポジトリです。

---

## 🗂️ リポジトリ構成と適用範囲

| フォルダ | 内容 | 適用するルール |
|---|---|---|
| `stream-hub/` | 新アプリ（C# / .NET 8、WPF） | 本ファイル |
| `android/` | 旧アプリ（Kotlin / Android） | [android/AGENTS.md](android/AGENTS.md) |
| `firmware/` | ｽﾀｯｸﾁｬﾝ（M5Stack CoreS3）のファームウェア | 既存コードを読むのみ。BLE 仕様の参照元 |
| `stream-hub/spike-python/`、`stream-hub/spike/` | 検証用の使い捨てコード | 本体へ流用しない。変更は最小限 |

`stream-hub/` の要件と仕様は次の文書を正とします。
- [機能要件一覧.md](stream-hub/docs/機能要件一覧.md)
- [開発引き継ぎ仕様.md](stream-hub/docs/開発引き継ぎ仕様.md)
- 実機検証の手順は `stream-hub/docs/検証/` に置く

---

## 🤖 システム概要（stream-hub）

Windows 上で動くデスクトップアプリです。次の機能を持ちます。

- YouTube / TikTok のコメント取得（公式 API は使わない）
- Gemini API による返信と表情の生成（JSON 構造化出力）
- VOICEVOX による音声合成と、WAV 解析によるリップシンク時系列の生成
- 音声出力（発話と BGM のソフトウェアミックス、発話中の BGM ダッキング）
- OBS ブラウザソースへの字幕送信（ローカル WebSocket）
- BLE によるｽﾀｯｸﾁｬﾝ制御（表情、リップシンク、サーボ）

映像と配信は OBS Studio が担当します。本アプリは配信映像を扱いません。

---

## 🏗️ アーキテクチャ（stream-hub）

### 1. 技術スタック

- **言語 / ランタイム**: C# 12 / .NET 8 以上。TFM は `net8.0-windows10.0.19041.0`（WinRT の BLE API を使うため）
- **UI**: WPF（MVVM）。ViewModel は `CommunityToolkit.Mvvm` の利用を推奨
- **DI**: コンストラクタインジェクション。組み立ては `App` 起動時のコンポジションルートで行う
- **テスト**: xUnit。フェイク実装を使う結合テストを中心にする

### 2. 層構成とプロジェクト

依存方向は一方向です（Presentation → Application → Domain ← Infrastructure）。

```text
stream-hub/src/
├── StackCast.Domain/          # エンティティ、値オブジェクト、ドメインサービス、Result 型、Ports（インターフェース）
├── StackCast.Application/     # ユースケース（ProcessCommentAndRespond など）。Ports を組み合わせて処理を進める
├── StackCast.Infrastructure/  # Ports の具象実装（BLE、Gemini、VOICEVOX、NAudio、OBS WebSocket、Node サイドカー、Innertube）
└── StackCast.Presentation/    # WPF の View、ViewModel、DI の組み立て
```

- **Domain**: `System` 以外の外部ライブラリ、WPF、WinRT に依存しない。
- **Ports**: 外部連携（コメント取得、LLM、TTS、BLE、字幕、音声出力）は Domain にインターフェースとして定義する。
- **Infrastructure**: Ports を実装する。差し替えが必要になったら新しい具象クラスを追加し、DI の登録だけを変える（例: 公式 YouTube API への切り替え）。
- **BLE**: 接続・Heartbeat・表情・リップシンク送信を、責務を持つクラスとして実装する。検証用コードをそのままコピーしない。

### 3. 非同期処理と UI

- I/O は `async` / `await` で実装し、`CancellationToken` を受け取る。
- 外部 I/O（HTTP、BLE、WebSocket、子プロセス）には必ずタイムアウトを設定する。
- UI の更新は UI スレッドで行う。`Task.Run` の結果を ViewModel に渡すときに注意する。
- 長時間の配信を前提とし、BLE 切断、ネットワーク断、サイドカー停止でアプリを落とさない。再接続（バックオフ付き）し、ログに残す。

### 4. リソース管理

- BLE（`BluetoothLEDevice`、`GattSession`）、NAudio の出力デバイス、WebSocket、子プロセスは `IDisposable` / `IAsyncDisposable` で確実に解放する。
- アプリ終了時、ウィンドウを閉じた時に解放する経路を用意する。

### 5. エラー処理

- 外部連携の失敗は例外を外へ投げ捨てず、段階名付きの結果型（`Result<T>` など）で返す（例: `LLM応答生成`、`音声合成`、`BLE送信`）。
- 例外はログに残す。ユーザーには UI でエラーを表示する。
- `null` 許容参照型（`<Nullable>enable</Nullable>`）を有効にし、null 許容の強制演算子 `!` は使わない。`?.`、パターンマッチ、ガード節を使う。

---

## 🔐 秘密情報と設定

- Gemini の API キーなど秘密情報はコードにもリポジトリにも書かない。環境変数または OS の資格情報ストアで扱う。
- ログに API キーや認証ヘッダを出さない。
- BLE アドレスは機器ごとに異なるため、設定ファイルに置く（ハードコードしない）。
- 設定ファイルの形式と保存場所は Q13 の決定に従う。

---

## 🛠️ コーディング規約

- **コメント**: すべてのコメント（XML ドキュメントコメント、インラインコメント、TODO）は日本語で書く。
- **XML ドキュメントコメント**: public / internal のクラス、インターフェース、メソッド、プロパティには `/// <summary>` で目的を書く。
- **コメントの量**: 自明なコードには書かない。BLE パケットのバイト配置、リップシンクの時刻処理、ダッキングのゲイン計算、再接続の状態遷移など、意図が読み取りにくい箇所には説明を書く。
- **命名**: クラス・メソッドは PascalCase、ローカル変数は camelCase。非同期メソッドは `Async` で終わらせる。
- **BLE パケット**: 多バイト整数はリトルエンディアン。送受信のバイト列は専用の符号化クラスに閉じ込め、単体テストで検証する。

---

## 🧪 テスト

- 単体テスト: プロンプト組み立て、構造化出力のパース、表情値の丸め、SC パケットの符号化など。`tests/StackCast.UnitTests/`（予定）
- 結合テスト: フェイクの BLE transport、フェイクの Gemini / VOICEVOX を使い、ユースケースを通す。`tests/StackCast.IntegrationTests/`（予定）
- 実機スモーク: ｽﾀｯｸﾁｬﾝ実機での接続、表情、Pong 受信。手順は `stream-hub/docs/検証/` に置く（既存の手順は [実機スモークテスト手順.md](stream-hub/docs/検証/実機スモークテスト手順.md)）。
- テストは振る舞いを確認するものに限り、型や定数だけを確認するテストは書かない。

ビルドとテストのコマンドは、`stream-hub/` 直下の [README.md](/C:/Users/markz/Documents/08_StackCast/stream-hub/README.md) に記載する（`dotnet build` / `dotnet test` in `stream-hub/`）。

---

## 📁 参照ドキュメント

- 機能要件: [stream-hub/docs/機能要件一覧.md](stream-hub/docs/機能要件一覧.md)
- 実装引き継ぎ（BLE、Gemini、VOICEVOX、TikTok サイドカーの仕様）: [stream-hub/docs/開発引き継ぎ仕様.md](stream-hub/docs/開発引き継ぎ仕様.md)
- BLE プロトコルの原典: `firmware/include/ble_protocol.h`、`firmware/src/main.cpp`
- 旧アプリの設計: [android/AGENTS.md](android/AGENTS.md)
