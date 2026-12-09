# StackCast Stream Hub

Windows 上で動く C# / .NET 8（WPF）のデスクトップアプリです。コメント取得、Gemini による返信生成、VOICEVOX による音声合成、音声出力、OBS への字幕送信、ｽﾀｯｸﾁｬﾝ（BLE）の制御を担当します。

要件と仕様は次の文書を参照してください。

- [機能要件一覧](docs/機能要件一覧.md)
- [開発引き継ぎ仕様](docs/開発引き継ぎ仕様.md)
- [実機スモークテスト手順](docs/検証/実機スモークテスト手順.md)
- [配信開始手順](docs/配信開始手順.md)（clone から配信開始までの作業順）

## 前提

- .NET 8 SDK（8.0 以降）
- Windows 10 19041 以降（WinRT の BLE API を使うため）

## 構成

| プロジェクト | 役割 |
|---|---|
| `src/StackCast.Domain` | エンティティ、値オブジェクト、Ports（インターフェース） |
| `src/StackCast.Application` | ユースケース |
| `src/StackCast.Infrastructure` | Ports の具象実装（BLE、Gemini、VOICEVOX、音声出力、OBS、サイドカー） |
| `src/StackCast.Presentation` | WPF の View、ViewModel、DI の組み立て |
| `tests/StackCast.UnitTests` | 単体テスト |
| `tests/StackCast.IntegrationTests` | フェイクを使う結合テスト |

`spike-python/` は BLE 接続の検証に使った使い捨てのコードです。本体には使いません。

## ビルドとテスト

`stream-hub/` で実行します。

```powershell
dotnet build StackCast.sln
dotnet test StackCast.sln
```

アプリを起動する場合は次のコマンドを使います。

```powershell
dotnet run --project stream-hub/src/StackCast.Presentation
```

## 設定

- `src/StackCast.Presentation/appsettings.json` に StackChan の BLE アドレス、Gemini のモデル名、ペルソナ設定を書きます。
- `Subtitle:Port`（既定 `8765`）は字幕サーバーのポートです。OBS のブラウザソースで `http://localhost:8765/` を開くと字幕が表示されます。
- `IdleSpeech:Seconds`（既定 `180`）は、コメント取得中にコメントが来ない時間です。この時間を過ぎると `Persona:DailyTheme` を元に独り言を話します。`0` で無効になります。
- Gemini の API キーは設定ファイルに書かず、環境変数 `GEMINI_API_KEY` で渡します。キーを設定してからアプリを起動してください。

```powershell
setx GEMINI_API_KEY "<your-api-key>"
```

`setx` は保存のみを行い、すでに起動しているプロセスには反映されません。設定後は VS Code やターミナルを完全に閉じてから開き直し、アプリを起動し直してください。

YouTube のコメント取得は、画面の入力欄に配信の URL（または 11 文字の動画 ID）を入れて「取得開始」を押します。`appsettings.json` の `YouTube:WatchUrl` に書けば起動時に初期表示されます。公式 API キーは不要です。

TikTok のコメント取得は、Node.js サイドカーを使います。初回だけ次を実行してください（Node.js が必要です）。

```powershell
cd sidecar\tiktok
npm.cmd install
```

画面の入力欄にユーザー名（`@name`、`name`、または `tiktok.com/@name` の URL）を入れて「取得開始」を押します。`appsettings.json` の `TikTok:Username` に書けば起動時に初期表示されます。`TikTok:NodeExecutable` には Node.js の実行ファイル（既定は `node`）を指定できます。配信中でないユーザーを指定すると、画面にエラーが表示されます。
