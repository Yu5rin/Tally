# Tally 開発ルール

仕様は `docs/仕様書.md`（v0.2）。開発フェーズは仕様書の「開発フェーズ」に従う。Phase 1〜5 のエンジンと、Phase 6 のうち OCR・.doc/.ppt・フォルダ比較・3表照合・更新機能まで実装済み。文書比較の画面（`DocCompareForm`、Core の `DocumentComparison` を呼ぶ）も実装済み。PDF左右対比出力（`PdfSideBySide`、IPAゴシックを埋め込み）も実装済み。メール下書きは対象外。画面は「ツール」メニューに、文書比較・フォルダ比較・数式比較・単体チェック・3表照合を実装済み（`FormKit` に共通部品、画面のロジックは Core の `CheckRuleBuilder` などに置く）。履歴（`HistoryForm`、保存先は exe の隣の `history/history.db`）・確認済み/メモ・マージ出力（`MergeForm`）の画面も実装済み。フォルダ監視の自動実行（`AutomationForm`・`TrayContext`、`Tally.exe /tray`）も実装済み。ジョブは exe の隣の `jobs/` に置き、Core の `JobRegistry`・`JobCycle`・`Scheduling` を呼ぶ。`schtasks.exe`・自動起動（HKCU Run）は `Tally.Windows` に置く。SQLite の接続はスレッドを跨いで共有せず、バックグラウンドでは別の接続を開く。

## 構成
- `src/Tally.Core`: UIに依存しないエンジン（読み込み・正規化・照合・Excel出力）。画面版・CLI版・フォルダ監視で共通利用する。
- `src/Tally.Windows`: Windows 標準機能を使う部品（スキャンPDFのOCR。net8.0-windows10.0.19041.0）。Core の `IPdfOcr` を実装する。
- `src/Tally.Cli`: コマンドライン版（tally-cli）。
- `src/Tally.App`: WinForms UI（net8.0-windows10.0.19041.0）。ロジックは持たず Core を呼ぶだけにする。
  アイコンは `src/Tally.App/Assets/Tally.ico`（exeとウィンドウに設定）。元画像は `icon.png`。
- `tests/Tally.Tests`: xUnit。エンジンの変更には必ずテストを付ける。

## ビルドとテスト
- Linux（クラウドセッション）: `dotnet test tests/Tally.Tests`（.NET 8 SDKは `apt-get install -y dotnet-sdk-8.0`）。
  Linux の SDK には WindowsDesktop が無く、`Tally.App` はビルドできない（`Tally.Windows` は Linux でもビルドできる）。UI変更はWindowsで `dotnet build Tally.sln` して確認する。
- Windows: `dotnet build Tally.sln` / `dotnet test`。

## 方針
- 元ファイルは変更しない（読み込みは共有読み取り専用）。
- 通信は更新の確認とダウンロード（GitHub の公開リリースへのGETのみ。データや利用者情報は送らない）に限る。それ以外の通信は一切行わない。ライブラリは商用利用可能なOSS（MIT/Apache-2.0等）に限る。同梱フォントはIPAゴシック（IPAフォントライセンス v1.0、OSI承認）のみで、ライセンス全文を `src/Tally.Core/Fonts/` に置く。
- 正規化は比較用の値を作るだけで、元データは書き換えない。
