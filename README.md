# Tally

Excel・CSVの表を突き合わせ、一致・相違・片方のみを自動で洗い出すWindows用デスクトップツール（オフライン完結）。
仕様は [docs/仕様書.md](docs/仕様書.md) を参照。

## 現在の状態（Phase 1：表突合MVP）
- xlsx / xlsm / xls / csv / tsv の読み込み（Shift_JIS・UTF-8・UTF-16の自動判定、見出し行・最終行の指定、結合セルの展開）
- 単一・複合キー（最大5列）での完全一致照合
- 5区分の判定（一致・相違・Aのみ・Bのみ・要確認）と色分け
- 基本の正規化（空白、全角半角、大小、日付・数値・ハイフン・括弧の統一ほか）
- 数値の許容誤差、日付の許容幅
- Excel出力（サマリー／全件／相違／Aのみ／Bのみ／要確認）

## ビルド
.NET 8 SDK が必要です。

```powershell
dotnet build Tally.sln
dotnet test tests/Tally.Tests
dotnet run --project src/Tally.App
```
