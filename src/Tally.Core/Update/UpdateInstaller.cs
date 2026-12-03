using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Tally.Core.Update;

/// <summary>更新zipの取得・検証・展開と、差し替えスクリプトの生成。通信するのは Download だけ。</summary>
public static class UpdateInstaller
{
    public static async Task DownloadAsync(HttpClient http, UpdateInfo info, string destZip, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!UpdateChecker.IsTrustedUrl(info.DownloadUrl)) throw new InvalidOperationException("ダウンロード先が許可されていません。");
        using var req = new HttpRequestMessage(HttpMethod.Get, info.DownloadUrl);
        req.Headers.UserAgent.ParseAdd("Tally-UpdateCheck");
        using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        var total = res.Content.Headers.ContentLength ?? info.Size;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destZip))!);
        await using (var src = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var dst = File.Create(destZip))
        {
            var buf = new byte[81920]; long done = 0; int n;
            while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                done += n; if (total > 0) progress?.Report((double)done / total);
            }
        }
    }

    public static string Sha256(string file)
    {
        using var fs = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    public static bool Verify(string zip, string expectedSha256) =>
        string.Equals(Sha256(zip), expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>zipを展開する。フォルダの外へ出るパス（../）は拒否する。実行ファイル（exeName）が含まれない zip は更新用ではないとみなす。</summary>
    public static void Stage(string zip, string stagingDir, string exeName = "Tally.exe")
    {
        if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true);
        Directory.CreateDirectory(stagingDir);
        var root = Path.GetFullPath(stagingDir) + Path.DirectorySeparatorChar;
        using var za = ZipFile.OpenRead(zip);
        if (!za.Entries.Any(e => e.FullName.Equals(exeName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException($"{exeName} が含まれていません。Tally の更新用 zip ではありません。");
        foreach (var e in za.Entries)
        {
            var dest = Path.GetFullPath(Path.Combine(stagingDir, e.FullName));
            if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("不正なパスを含む zip です: " + e.FullName);
            if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) { Directory.CreateDirectory(dest); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            e.ExtractToFile(dest, true);
        }
    }

    /// <summary>
    /// アプリの終了を待って、展開済みのファイルを実行フォルダへ上書きし、再起動するPowerShellスクリプトを作る。
    /// zipに含まれないファイル（presets・settings.json・履歴など）は触らない。失敗したときは元のファイルへ戻す。
    /// </summary>
    /// <summary>差し替えの結果（成功・失敗とその理由）を書くファイル名。次の起動時に画面で知らせる。</summary>
    public const string ResultFileName = ".update-result.txt";

    public static string BuildApplyScript(int processId, string stagingDir, string appDir, string exeName = "Tally.exe", bool restartTray = false)
    {
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        sb.AppendLine($"$staging = {Q(stagingDir)}; $app = {Q(appDir)}; $exe = {Q(exeName)}");
        sb.AppendLine("$backup = Join-Path $app '.update-backup'");
        sb.AppendLine("$result = Join-Path $app '" + ResultFileName + "'");
        // 成功・失敗のどちらでも、画面と（止めていたなら）常駐を元どおり起動する。常駐は二重起動しないので、動いたままでも害はない
        sb.AppendLine("function Relaunch { Start-Process (Join-Path $app $exe)" + (restartTray ? "; Start-Process (Join-Path $app $exe) -ArgumentList '/tray'" : "") + " }");
        sb.AppendLine("function Finish($ok, $msg) { try { $head = if ($ok) { 'OK' } else { 'NG' }; [IO.File]::WriteAllText($result, $head + [Environment]::NewLine + $msg, (New-Object Text.UTF8Encoding($true))) } catch { } }");
        sb.AppendLine($"try {{ Wait-Process -Id {processId} -Timeout 60 }} catch {{ }}");
        // 常駐（Tally.exe /tray）やスケジュール実行中の tally-cli が、同じフォルダのファイルを掴んだままだと上書きに失敗する。終わるのを待つ
        sb.AppendLine("$deadline = (Get-Date).AddSeconds(60)");
        sb.AppendLine("do {");
        sb.AppendLine("  $busy = @(Get-Process -Name 'Tally','tally-cli' -ErrorAction SilentlyContinue | Where-Object { $_.Id -ne $PID -and $_.Path -and $_.Path.StartsWith($app, [StringComparison]::OrdinalIgnoreCase) })");
        sb.AppendLine("  if ($busy.Count -gt 0) { Start-Sleep -Seconds 1 }");
        sb.AppendLine("} while ($busy.Count -gt 0 -and (Get-Date) -lt $deadline)");
        sb.AppendLine("if ($busy.Count -gt 0) { Finish $false ('更新を中止しました。まだ動いている Tally（' + (($busy | ForEach-Object { $_.ProcessName }) -join '、') + '）を終了してから、もう一度更新してください。'); Relaunch; exit 1 }");
        sb.AppendLine("if (Test-Path $backup) { Remove-Item $backup -Recurse -Force }");
        sb.AppendLine("New-Item -ItemType Directory -Path $backup | Out-Null");
        sb.AppendLine("$files = Get-ChildItem $staging -Recurse -File");
        sb.AppendLine("$done = @()");
        sb.AppendLine("try {");
        sb.AppendLine("  foreach ($f in $files) {");
        sb.AppendLine("    $rel = $f.FullName.Substring($staging.Length).TrimStart('\\','/')");
        sb.AppendLine("    $target = Join-Path $app $rel");
        sb.AppendLine("    New-Item -ItemType Directory -Path (Split-Path $target) -Force | Out-Null");
        sb.AppendLine("    if (Test-Path $target) { $b = Join-Path $backup $rel; New-Item -ItemType Directory -Path (Split-Path $b) -Force | Out-Null; Copy-Item $target $b -Force }");
        sb.AppendLine("    Copy-Item $f.FullName $target -Force");
        sb.AppendLine("    $done += $rel");
        sb.AppendLine("  }");
        sb.AppendLine("} catch {");
        sb.AppendLine("  $err = $_.Exception.Message");
        sb.AppendLine("  foreach ($rel in $done) { $b = Join-Path $backup $rel; $t = Join-Path $app $rel; if (Test-Path $b) { Copy-Item $b $t -Force } else { Remove-Item $t -Force -ErrorAction SilentlyContinue } }");
        sb.AppendLine("  Finish $false ('更新に失敗したため、元の状態に戻しました: ' + $err)");
        sb.AppendLine("  Relaunch");
        sb.AppendLine("  exit 1");
        sb.AppendLine("}");
        sb.AppendLine("Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue");
        sb.AppendLine("Remove-Item $backup -Recurse -Force -ErrorAction SilentlyContinue");
        sb.AppendLine("Finish $true '更新しました。'");
        sb.AppendLine("Relaunch");
        return sb.ToString();
    }
}
