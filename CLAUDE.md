# Tally 開発ルール

仕様は `docs/仕様書.md`（v0.2）。開発フェーズは仕様書の「開発フェーズ」に従い、現在は Phase 1（表突合MVP）。

## 構成
- `src/Tally.Core`: UIに依存しないエンジン（読み込み・正規化・照合・Excel出力）。画面版・CLI版・フォルダ監視で共通利用する。
- `src/Tally.App`: WinForms UI（net8.0-windows）。ロジックは持たず Core を呼ぶだけにする。
  アイコンは `src/Tally.App/Assets/Tally.ico`（exeとウィンドウに設定）。元画像は `icon.png`。
- `tests/Tally.Tests`: xUnit。エンジンの変更には必ずテストを付ける。

## ビルドとテスト
- Linux（クラウドセッション）: `dotnet test tests/Tally.Tests`（.NET 8 SDKは `apt-get install -y dotnet-sdk-8.0`）。
  Linux の SDK には WindowsDesktop が無く、`Tally.App` はビルドできない。UI変更はWindowsで `dotnet build Tally.sln` して確認する。
- Windows: `dotnet build Tally.sln` / `dotnet test`。

## 方針
- 元ファイルは変更しない（読み込みは共有読み取り専用）。
- 通信は更新の確認とダウンロード（GitHub の公開リリースへのGETのみ。データや利用者情報は送らない）に限る。それ以外の通信は一切行わない。ライブラリは商用利用可能なOSS（MIT/Apache-2.0等）に限る。
- 正規化は比較用の値を作るだけで、元データは書き換えない。
