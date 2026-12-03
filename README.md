# Tally

Excel・CSVの表を突き合わせ、一致・相違・片方のみを自動で洗い出すWindows用デスクトップツール（オフライン完結）。
使い方は [docs/使い方.md](docs/使い方.md)、仕様は [docs/仕様書.md](docs/仕様書.md) を参照。

## 主な機能
- 表の突合: xlsx / xlsm / xls / csv / tsv の読み込み、単一・複合キー（最大5列）、5区分の判定（一致・相違・Aのみ・Bのみ・要確認）、キー加工、前方・後方・部分・あいまい一致、プリセット、Excel出力
- 検査と記録: 単表チェック、数式比較、元ファイルのコピーへの書き戻し・マージ、履歴・確認記録（SQLite）
- 文書比較（画面あり）: Word・PowerPoint・PDF・テキストの差分と、HTML・Excel・Word・PDF（注釈付き／左右対比）・PowerPoint への出力
- 自動化: コマンドライン `tally-cli` とフォルダ監視ジョブ
- フォルダ比較、3表以上の照合

画面（Tally.exe）で使えるのは、表の突合・プリセット・Excel出力と、メニューの「ツール」の文書比較・フォルダ比較・数式比較・単体チェック・3表以上の照合です。表突合の結果には、履歴への保存・確認済み・メモ・マージ出力があります（「ツール」→「履歴」）。フォルダ監視の常駐は未実装で、コマンドライン版で使えます。

## 動作環境・インストール
Windows 10 / 11（64bit）と、[.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)（x64）が必要です。リリースの zip を展開し、`Tally.exe` を起動します。通信は更新の確認とダウンロードのときだけ GitHub に対して行い、照合するデータや利用者の情報は送りません。

## 更新
起動時に新しい版を確認し、あれば更新を案内します（ヘルプ → 「起動時に更新を確認する」でオフにできます）。承認すると zip をダウンロードして SHA256 を検証し、Tally を終了して差し替え、再起動します。差し替えに失敗したときは元の状態に戻します。`presets` や設定、履歴は触りません。通信できない環境では、新しい zip を入手して、ヘルプ → 「zipファイルから更新」で選ぶと、通信せずに同じ手順で更新できます。

## コマンドライン
```powershell
tally-cli /preset 月次 /a A.xlsx /b B.xlsx /out 結果.xlsx
tally-cli /job ジョブ設定.json
```
終了コードは 0（全件一致）、1（差異あり）、2（エラー）です。

## ビルド
.NET 8 SDK が必要です。

```powershell
dotnet build Tally.sln
dotnet test tests/Tally.Tests
dotnet run --project src/Tally.App
```

## 同梱しているフォント
PDF の左右対比に、IPAゴシック（© 独立行政法人情報処理推進機構、IPAフォントライセンス v1.0）を埋め込んで使います。ライセンス全文は、配布 zip の `licenses` フォルダとソースの `src/Tally.Core/Fonts/` にあります。
