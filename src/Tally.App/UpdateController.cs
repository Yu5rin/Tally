using System.Diagnostics;
using Tally.Core.Update;

namespace Tally.App;

/// <summary>更新の確認・ダウンロード・差し替えの画面側。通信は GitHub の最新リリースの問い合わせとzipの取得だけ。</summary>
internal sealed class UpdateController
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly Form _owner;
    private readonly string _settingsPath = Path.Combine(AppContext.BaseDirectory, "settings.json");
    private bool _busy;

    public AppSettings Settings { get; private set; }

    public UpdateController(Form owner) { _owner = owner; Settings = AppSettings.Load(_settingsPath); }

    public static Version Current => typeof(UpdateController).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) : new Version(0, 0, 0);

    /// <summary>前回の更新の結果（成功・失敗とその理由）があれば、一度だけ知らせる。</summary>
    public void ShowPreviousResult()
    {
        var path = Path.Combine(AppContext.BaseDirectory, UpdateInstaller.ResultFileName);
        try
        {
            if (!File.Exists(path)) return;
            var lines = File.ReadAllText(path).Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            File.Delete(path);
            if (lines.Count == 0) return;
            var ok = lines[0].TrimStart('\uFEFF') == "OK";
            MessageBox.Show(_owner, string.Join("\n", lines.Skip(1)) + (ok ? $"\n\n現在の版: {Current}" : ""), ok ? "Tally の更新" : "Tally の更新に失敗しました", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        catch { /* 結果を読めなくても、起動は続ける */ }
    }

    public void SetCheckOnStartup(bool on) { Settings.CheckUpdatesOnStartup = on; Settings.Save(_settingsPath); }

    /// <summary>起動時の自動確認（設定でオフにできる）。新版がなければ何も表示しない。</summary>
    public async Task CheckOnStartupAsync()
    {
        if (!Settings.CheckUpdatesOnStartup) return;
        var info = await UpdateChecker.CheckAsync(Http, Current);
        if (info == null || info.Version.ToString() == Settings.SkippedVersion) return;
        await OfferAsync(info, fromStartup: true);
    }

    /// <summary>メニューの「更新を確認」。結果を必ず表示する。</summary>
    public async Task CheckManuallyAsync()
    {
        if (_busy) return;
        var info = await UpdateChecker.CheckAsync(Http, Current);
        if (info == null) { MessageBox.Show(_owner, $"現在の版（{Current}）が最新か、確認できませんでした（通信できない場合も含みます）。", "更新の確認", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        await OfferAsync(info, fromStartup: false);
    }

    private async Task OfferAsync(UpdateInfo info, bool fromStartup)
    {
        if (_busy) return;
        var notes = info.Notes.Length > 600 ? info.Notes[..600] + "…" : info.Notes;
        var buttons = fromStartup ? MessageBoxButtons.YesNoCancel : MessageBoxButtons.YesNo;
        var text = $"新しい版 {info.Tag} があります（現在 {Current}）。\n\n{notes}\n\n今すぐ更新しますか？（ダウンロード後に Tally を再起動します）"
                 + (fromStartup ? "\n\n「いいえ」: 今回は更新しない　「キャンセル」: この版は通知しない" : "");
        var r = MessageBox.Show(_owner, text, "Tally の更新", buttons, MessageBoxIcon.Question);
        if (r == DialogResult.Cancel) { Settings.SkippedVersion = info.Version.ToString(); Settings.Save(_settingsPath); return; }
        if (r != DialogResult.Yes) return;

        _busy = true;
        var zip = Path.Combine(Path.GetTempPath(), "Tally-update", info.AssetName);
        try
        {
            _owner.Text += "（更新をダウンロード中…）";
            await UpdateInstaller.DownloadAsync(Http, info, zip);
            if (!UpdateInstaller.Verify(zip, info.Sha256)) throw new InvalidDataException("ダウンロードしたファイルのSHA256が一致しません。更新を中止しました。");
            Apply(zip);
        }
        catch (Exception ex)
        {
            MessageBox.Show(_owner, "更新できませんでした。\n" + ex.Message, "Tally の更新", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { _busy = false; _owner.Text = _owner.Text.Replace("（更新をダウンロード中…）", ""); }
    }

    /// <summary>メニューの「zipファイルから更新」。通信せず、手元の zip を使う。</summary>
    public void UpdateFromZip()
    {
        using var dlg = new OpenFileDialog { Filter = "Tally 更新用zip|*.zip", Title = "新しい版の zip を選択" };
        if (dlg.ShowDialog(_owner) != DialogResult.OK) return;
        try
        {
            if (MessageBox.Show(_owner, "選んだ zip で Tally を更新して再起動します。よろしいですか？", "zipから更新", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                Apply(dlg.FileName);
        }
        catch (Exception ex) { MessageBox.Show(_owner, "更新できませんでした。\n" + ex.Message, "zipから更新", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    /// <summary>zipを展開し、自分の終了後にファイルを差し替えて再起動するスクリプトを起動して、アプリを閉じる。</summary>
    private void Apply(string zip)
    {
        // 常駐（タスクトレイ）が動いていると、ファイルを掴んでいて上書きできない。終了してよいか確かめ、更新後に再開する
        var trayRunning = TrayCoordination.IsTrayRunning();
        if (trayRunning)
        {
            var ok = MessageBox.Show(_owner, "常駐（タスクトレイのフォルダ監視）が動いています。更新のため、いったん終了し、更新後に再開します。よろしいですか？\n\n（スケジュール実行が処理中のときは、終わるまで最大60秒待ちます）", "Tally の更新", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK;
            if (!ok) return;
        }
        var staging = Path.Combine(Path.GetTempPath(), "Tally-update", "staging");
        UpdateInstaller.Stage(zip, staging);
        var script = Path.Combine(Path.GetTempPath(), "Tally-update", "apply.ps1");
        // Windows PowerShell 5.1 は BOM なしだと日本語パスを誤読するため UTF-8 BOM 付きで書く
        File.WriteAllText(script, UpdateInstaller.BuildApplyScript(Environment.ProcessId, staging, AppContext.BaseDirectory.TrimEnd('\\', '/'), restartTray: trayRunning), new System.Text.UTF8Encoding(true));
        Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\"") { UseShellExecute = false, CreateNoWindow = true });
        // 展開とスクリプトの起動に成功してから常駐に終了を頼む（失敗したときに、常駐だけが止まったままにならない）。スクリプトが終了を待って差し替え、再開する
        if (trayRunning) TrayCoordination.RequestTrayExit();
        Application.Exit();
    }
}
