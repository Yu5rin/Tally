# 配布用 zip の中身を検査する。足りないもの・入ってはいけないものがあれば、一覧を出して失敗する。
# リリース（タグの push）では下書きを作る前に、CI では毎回、同じ検査をする。
param([Parameter(Mandatory = $true)][string]$Zip)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$path = (Resolve-Path $Zip).Path
$archive = [IO.Compression.ZipFile]::OpenRead($path)
try { $names = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\', '/') } | Where-Object { -not $_.EndsWith('/') }) }
finally { $archive.Dispose() }

$problems = New-Object System.Collections.Generic.List[string]

# 入っているべきもの
foreach ($need in @('Tally.exe', 'Tally.dll', 'Tally.Core.dll', 'cli/tally-cli.exe', 'cli/tally-cli.dll', 'licenses/THIRD-PARTY-NOTICES.txt')) {
    if ($names -notcontains $need) { $problems.Add("入っていません: $need") }
}
# 同梱フォント（IPAゴシック）のライセンス全文。ファイル名の日本語に依存しないよう、licenses 直下の .txt の数で見る
$licenseFiles = @($names | Where-Object { $_ -like 'licenses/*.txt' })
if ($licenseFiles.Count -lt 2) { $problems.Add("licenses フォルダのライセンス文書が足りません（$($licenseFiles.Count) 件。THIRD-PARTY-NOTICES とフォントのライセンスの2件が必要）") }

# 入ってはいけないもの（デバッグ用ファイル、利用者のデータ・設定・ログ）
$forbidden = @('*.pdb', 'jobs/*', 'presets/*', 'history/*', 'settings.json', 'window-state.json', 'error.log', '.update-result.txt', '*.db', 'tally-log*')
foreach ($n in $names) {
    foreach ($pat in $forbidden) {
        if ($n -like $pat -or ($n.Split('/')[-1]) -like $pat) { $problems.Add("入ってはいけないファイルです: $n"); break }
    }
}

if ($problems.Count -gt 0) {
    Write-Host "zip の検査に失敗しました（$path）:"
    $problems | ForEach-Object { Write-Host "  - $_" }
    exit 1
}
Write-Host "zip の検査に成功しました（$($names.Count) ファイル）: $path"
