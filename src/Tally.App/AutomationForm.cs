using Tally.Core.Automation;
using Tally.Windows;

namespace Tally.App;

/// <summary>自動実行の管理：フォルダ監視ジョブの追加・編集・有効無効・今すぐ実行、タスクスケジューラへの登録、Windows 起動時の常駐、実行ログ。
/// OS の設定を変える操作（タスク登録・自動起動）は、内容を示して確認してから行う。</summary>
public sealed class AutomationForm : Form
{
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, MultiSelect = false, RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells, VirtualMode = true,
    };
    private readonly Button _add = new() { Text = "追加…", AutoSize = true };
    private readonly Button _edit = new() { Text = "編集…", AutoSize = true };
    private readonly Button _delete = new() { Text = "削除", AutoSize = true };
    private readonly Button _toggle = new() { Text = "有効／無効", AutoSize = true };
    private readonly Button _runNow = new() { Text = "今すぐ実行", AutoSize = true };
    private readonly Button _reg = new() { Text = "スケジュール登録…", AutoSize = true };
    private readonly Button _unreg = new() { Text = "スケジュール解除", AutoSize = true };
    private readonly Button _log = new() { Text = "実行ログ…", AutoSize = true };
    private readonly Button _tray = new() { Text = "常駐を今すぐ開始", AutoSize = true };
    private readonly CheckBox _auto = new() { Text = "Windows にログオンしたとき、常駐を自動で開始する", AutoSize = true };
    private readonly Label _info = new() { AutoSize = true, MaximumSize = new Size(1000, 0) };

    private List<JobEntry> _jobs = new();
    private Dictionary<string, bool> _scheduled = new();
    private Dictionary<string, string> _scheduleText = new();
    private Dictionary<string, FolderJobRunner.PairPreview> _previews = new();
    private Dictionary<string, RunLogEntry> _last = new();
    private bool _previewsLoaded;
    private readonly Label _trayState = new() { AutoSize = true };
    private readonly System.Windows.Forms.Timer _trayTimer = new() { Interval = 5000 };
    private bool _busy, _loadingAuto;
    private int _seq;

    public AutomationForm()
    {
        Text = "Tally - 自動実行（フォルダ監視）";
        Width = 1100; Height = 640;
        FormKit.SetIcon(this); FormKit.RememberPlacement(this, "自動実行");
        foreach (var h in new[] { "有効", "ジョブ名", "監視フォルダ", "プリセット", "通知", "スケジュール", "待ち", "最終実行", "最終結果" }) _grid.Columns.Add(h, h);
        _grid.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _jobs.Count) return;
            var c = _jobs[e.RowIndex].Config;
            e.Value = e.ColumnIndex switch
            {
                0 => c.Enabled ? "○" : "×", 1 => c.Name, 2 => c.WatchFolder, 3 => c.PresetName,
                4 => c.Notify switch { NotifyMode.Always => "毎回", NotifyMode.OnlyIssues => "差異時のみ", _ => "なし" },
                5 => _scheduled.TryGetValue(c.Name, out var s) ? (s ? (_scheduleText.TryGetValue(c.Name, out var tx) && tx.Length > 0 ? tx : "登録済み") : "未登録") : "確認中…",
                6 => PendingText(c.Name),
                7 => _last.TryGetValue(c.Name, out var l) ? l.At.ToString("MM/dd HH:mm") : "—",
                _ => _last.TryGetValue(c.Name, out var l2) ? l2.Status : "—",
            };
        };
        _grid.SelectionChanged += (_, _) => UpdateButtons();
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) Edit(); };

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        bar.Controls.AddRange(new Control[] { _add, _edit, _delete, _toggle, _runNow, _reg, _unreg, _log });
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(8), FlowDirection = FlowDirection.TopDown };
        var note = new Label
        {
            AutoSize = true, MaximumSize = new Size(1000, 0), ForeColor = SystemColors.GrayText,
            Text = "常駐は、Windows のタスクトレイで30秒ごとに有効なジョブを確認し、A・B がそろったら照合して、結果を通知します（二重に起動しません）。" +
                   "スケジュール登録は、決めた時刻に tally-cli でジョブを1回実行します（現在のユーザーで、ログオン中に動きます。管理者権限は不要）。" +
                   "どちらも、同じジョブを同時には処理しません。",
        };
        bottom.Controls.AddRange(new Control[] { _trayState, _auto, _tray, note, _info });
        Controls.Add(_grid); Controls.Add(bottom); Controls.Add(bar);

        _add.Click += (_, _) => Add();
        _edit.Click += (_, _) => Edit();
        _delete.Click += (_, _) => Delete();
        _toggle.Click += (_, _) => Toggle();
        _runNow.Click += async (_, _) => await RunNowAsync();
        _reg.Click += async (_, _) => await RegisterAsync();
        _unreg.Click += async (_, _) => await UnregisterAsync();
        _log.Click += (_, _) => new LogForm(AppPaths.Registry().LogPath).Show(this);
        _tray.Click += (_, _) => StartTray();
        _auto.CheckedChanged += (_, _) => ToggleAutoStart();
        Shown += async (_, _) => { LoadAutoState(); UpdateTrayState(); _trayTimer.Start(); await ReloadAsync(); };
        _trayTimer.Tick += (_, _) => UpdateTrayState();
        FormClosed += (_, _) => _trayTimer.Dispose();
    }

    /// <summary>「待ち」列: 次の確認で処理される組と、エラーで待っている組。</summary>
    private string PendingText(string name)
    {
        if (!_previews.TryGetValue(name, out var p)) return _previewsLoaded ? "読めません" : "確認中…";   // 権限がない・共有が切れているときなど
        if (p.FolderMissing) return "フォルダ無し";
        var parts = new List<string>();
        if (p.Ready > 0) parts.Add($"{p.Ready}組");
        if (p.Waiting > 0) parts.Add($"再試行待ち{p.Waiting}組" + (p.NextTry is { } n ? $"（{n:HH:mm}以降）" : ""));
        return parts.Count > 0 ? string.Join("、", parts) : "なし";
    }

    /// <summary>常駐（タスクトレイ）が動いているか。常駐が持つ名前付きミューテックスがあるかで調べる。</summary>
    private void UpdateTrayState()
    {
        bool running;
        try { running = Mutex.TryOpenExisting(TrayCoordination.MutexName, out var m); m?.Dispose(); }
        catch { return; }
        _trayState.Text = running ? "常駐: 動作中（30秒ごとに監視しています）" : "常駐: 動いていません（「常駐を今すぐ開始」か、自動起動の設定で始めます）";
        _trayState.ForeColor = running ? SystemColors.ControlText : SystemColors.GrayText;
    }

    private JobEntry? Current => _grid.CurrentRow is { } r && r.Index >= 0 && r.Index < _jobs.Count ? _jobs[r.Index] : null;

    private void UpdateButtons()
    {
        var has = Current != null && !_busy;
        foreach (var b in new[] { _edit, _delete, _toggle, _runNow, _reg, _unreg }) b.Enabled = has;
    }

    /// <param name="keepInfo">操作の結果の文を、読み直しで消さない（実行・登録・解除のあと）。</param>
    private async Task ReloadAsync(bool keepInfo = false)
    {
        var seq = ++_seq;
        var (jobs, errors) = AppPaths.Registry().List();
        _jobs = jobs.OrderBy(j => j.Config.Name, StringComparer.CurrentCulture).ToList();
        _scheduled = new(); _scheduleText = new(); _previews = new(); _previewsLoaded = false;
        _grid.RowCount = 0; _grid.RowCount = _jobs.Count; _grid.Invalidate();
        if (!keepInfo || errors.Count > 0) _info.Text = errors.Count > 0 ? "読めないジョブ設定があります: " + string.Join(" / ", errors) : (_jobs.Count == 0 ? "ジョブがありません。「追加」で作ります。" : "");
        UpdateButtons();
        var cfgs = _jobs.Select(j => j.Config).ToList();
        var logPath = AppPaths.Registry().LogPath;
        // schtasks の呼び出しや監視フォルダの確認は時間がかかる（共有フォルダは特に）ので、画面を止めないよう別スレッドで行う
        var state = await Task.Run(() =>
        {
            var reg = new Dictionary<string, bool>(); var text = new Dictionary<string, string>(); var pv = new Dictionary<string, FolderJobRunner.PairPreview>();
            foreach (var c in cfgs)
            {
                try { var d = TaskSchedulerClient.QueryDescription(c.Name); reg[c.Name] = d != null; if (d != null) text[c.Name] = d; } catch { reg[c.Name] = false; }
                try { pv[c.Name] = FolderJobRunner.Preview(c, logPath); } catch { }
            }
            Dictionary<string, RunLogEntry> last;
            try { last = RunLog.LastByJob(logPath); } catch { last = new(); }
            return (reg, text, pv, last);
        });
        if (IsDisposed || seq != _seq) return;
        _scheduled = state.reg; _scheduleText = state.text; _previews = state.pv; _last = state.last; _previewsLoaded = true; _grid.Invalidate();
    }

    private void Add() { using var f = new JobEditForm(null); if (f.ShowDialog(this) == DialogResult.OK) _ = ReloadAsync(); }

    private void Edit()
    {
        if (Current is not { } j) return;
        var oldName = j.Config.Name;
        // 登録済み（または確認中）のスケジュールは古い名前を指したまま残るため、名前は変えさせない
        var locked = !_scheduled.TryGetValue(oldName, out var isReg) || isReg;
        using var f = new JobEditForm(j.Config, locked);
        if (f.ShowDialog(this) != DialogResult.OK) return;
        _ = ReloadAsync();
    }

    private async void Delete()
    {
        if (Current is not { } j) return;
        var name = j.Config.Name;
        if (!_scheduled.TryGetValue(name, out var reg)) { FormKit.Warn(this, "スケジュール登録の状況を確認中です。少し待ってからもう一度お試しください。"); return; }
        var sched = reg ? "\n\nタスクスケジューラの登録も解除します。" : "";
        if (MessageBox.Show(this, $"ジョブ「{name}」の設定を削除します。入力・結果のファイルは消しません。{sched}", "削除の確認", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        _busy = true; UpdateButtons();
        try
        {
            if (reg)
            {
                var r = await Task.Run(() => TaskSchedulerClient.Delete(name));
                if (IsDisposed) return;
                if (r.ExitCode != 0) { FormKit.Warn(this, "タスクスケジューラの登録を解除できなかったため、削除を中止しました。\n" + r.Output, "削除できませんでした"); return; }
            }
            AppPaths.Registry().Delete(name);
        }
        catch (Exception ex) { if (!IsDisposed) FormKit.Warn(this, ex.Message, "削除できませんでした"); }
        finally { _busy = false; if (!IsDisposed) { UpdateButtons(); await ReloadAsync(); } }
    }

    private void Toggle()
    {
        if (Current is not { } j) return;
        try { AppPaths.Registry().SetEnabled(j.Config.Name, !j.Config.Enabled); } catch (Exception ex) { FormKit.Warn(this, ex.Message, "変更できませんでした"); }
        _ = ReloadAsync();
    }

    private async Task RunNowAsync()
    {
        if (Current is not { } j) return;
        var cfg = j.Config; var reg = AppPaths.Registry(); var presets = AppPaths.Presets;
        _busy = true; UpdateButtons(); _info.Text = $"「{cfg.Name}」を処理中…";
        try
        {
            var res = await Task.Run(() =>
            {
                try { return new JobCycleResult(cfg, FolderJobRunner.ProcessOnce(cfg, presets, reg.LogPath, bypassBackoff: true), null); }
                catch (JobBusyException) { return new JobCycleResult(cfg, Array.Empty<FolderJobEntry>(), null, Busy: true); }
                catch (Exception ex) { return new JobCycleResult(cfg, Array.Empty<FolderJobEntry>(), ex.Message); }
            });
            if (IsDisposed) return;
            _info.Text = res.Busy ? "別のプロセス（常駐またはスケジュール実行）が処理中のため、今回は見送りました。"
                : res.Error != null ? "処理できませんでした: " + res.Error
                : res.Entries.Count == 0 ? "そろった A・B の組がありませんでした。"
                : (JobCycle.Decide(res with { Job = new FolderJobConfig { Name = cfg.Name, Notify = NotifyMode.Always, WarnAtCount = cfg.WarnAtCount } })?.Text ?? "");
        }
        finally { _busy = false; if (!IsDisposed) { UpdateButtons(); _ = ReloadAsync(keepInfo: true); } }   // 最終実行・待ちの表示を更新する（結果の文は残す）
    }

    private async Task RegisterAsync()
    {
        if (Current is not { } j) return;
        if (!File.Exists(AppPaths.Cli)) { FormKit.Warn(this, "コマンドライン版（cli\\tally-cli.exe）が見つかりません。配布の zip の構成のまま使ってください。"); return; }
        using var dlg = new ScheduleDialog();
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var name = j.Config.Name; var file = AppPaths.Registry().FilePathFor(name);
        string[] args;
        try { args = Scheduling.CreateArgs(name, AppPaths.Cli, file, AppPaths.Presets, dlg.Time, dlg.Frequency); }
        catch (Exception ex) { FormKit.Warn(this, ex.Message, "登録できません"); return; }
        var text = $"Windows のタスクスケジューラに、次のタスクを登録します（現在のユーザー、管理者権限なし）。\n\nタスク名: {args[3]}\n実行: {(dlg.Frequency == ScheduleFrequency.Daily ? "毎日" : "平日")} {dlg.Time}\nコマンド: {args[^1]}\n\n同じ名前のタスクがあれば置き換えます。登録しますか？";
        if (MessageBox.Show(this, text, "スケジュール登録の確認", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        _busy = true; UpdateButtons();
        try
        {
            var r = await Task.Run(() => TaskSchedulerClient.Run(args));
            if (IsDisposed) return;
            if (r.ExitCode != 0) FormKit.Warn(this, "登録できませんでした。\n" + r.Output, "スケジュール登録");
            else _info.Text = $"「{name}」を {dlg.Time} に登録しました。";
        }
        catch (Exception ex) { if (!IsDisposed) FormKit.Warn(this, ex.Message, "スケジュール登録"); }
        finally { _busy = false; if (!IsDisposed) { UpdateButtons(); await ReloadAsync(keepInfo: true); } }
    }

    private async Task UnregisterAsync()
    {
        if (Current is not { } j) return;
        var name = j.Config.Name;
        if (MessageBox.Show(this, $"タスクスケジューラの登録「{Scheduling.TaskName(name)}」を解除します。ジョブの設定は残ります。", "解除の確認", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        _busy = true; UpdateButtons();
        try
        {
            var r = await Task.Run(() => TaskSchedulerClient.Delete(name));
            if (IsDisposed) return;
            if (r.ExitCode != 0) FormKit.Warn(this, "解除できませんでした（登録されていない可能性があります）。\n" + r.Output, "スケジュール解除");
            else _info.Text = $"「{name}」の登録を解除しました。";
        }
        catch (Exception ex) { if (!IsDisposed) FormKit.Warn(this, ex.Message, "スケジュール解除"); }
        finally { _busy = false; if (!IsDisposed) { UpdateButtons(); await ReloadAsync(keepInfo: true); } }
    }

    private void StartTray()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppPaths.Exe, AutoStart.TrayArgument) { UseShellExecute = false });
            _info.Text = "常駐を開始しました（すでに常駐していれば、何もしません）。タスクトレイのアイコンから管理画面や終了ができます。";
        }
        catch (Exception ex) { FormKit.Warn(this, ex.Message, "常駐を開始できませんでした"); }
    }

    private void LoadAutoState()
    {
        _loadingAuto = true;
        try
        {
            var reg = AutoStartRegistry.Get();
            _auto.Checked = reg == AutoStart.Command(AppPaths.Exe);
            // Tally を別の場所へ移したあとは、登録先が古いままになる
            if (reg != null && !_auto.Checked) _info.Text = "自動起動の登録先が、いまの Tally の場所と異なります。チェックを入れ直すと、いまの場所で登録し直します。";
        }
        catch { _auto.Checked = false; }
        _loadingAuto = false;
    }

    private void ToggleAutoStart()
    {
        if (_loadingAuto) return;
        var want = _auto.Checked;
        var text = want
            ? $"Windows にログオンしたとき、Tally が常駐（フォルダ監視）を自動で始めるようにします。\n\n登録先: 現在のユーザーの「スタートアップ」（レジストリ HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run、値名 {AutoStart.ValueName}）\n実行: {AutoStart.Command(AppPaths.Exe)}\n\nよろしいですか？"
            : "Windows ログオン時の自動起動を解除します。よろしいですか？";
        var ok = MessageBox.Show(this, text, "自動起動の確認", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK;
        try
        {
            if (ok) { if (want) AutoStartRegistry.Enable(AppPaths.Exe); else AutoStartRegistry.Disable(); }
        }
        catch (Exception ex) { FormKit.Warn(this, ex.Message, "自動起動の設定"); ok = false; }
        if (!ok) { _loadingAuto = true; _auto.Checked = !want; _loadingAuto = false; }
    }

    /// <summary>スケジュールの時刻と頻度を選ぶ小さな画面。</summary>
    private sealed class ScheduleDialog : Form
    {
        private readonly DateTimePicker _time = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Value = DateTime.Today.AddHours(7), Width = 90 };
        private readonly ComboBox _freq = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
        public string Time => _time.Value.ToString("HH:mm");
        public ScheduleFrequency Frequency => _freq.SelectedIndex == 1 ? ScheduleFrequency.Weekdays : ScheduleFrequency.Daily;

        public ScheduleDialog()
        {
            Text = "スケジュール登録"; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterParent;
            Width = 360; Height = 160;
            _freq.Items.AddRange(new object[] { "毎日", "平日（月〜金）" }); _freq.SelectedIndex = 0;
            var ok = new Button { Text = "次へ", DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, AutoSize = true };
            var p = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12) };
            p.Controls.AddRange(new Control[] { new Label { Text = "実行する時刻", AutoSize = true, Margin = new Padding(0, 6, 4, 0) }, _time, _freq, ok, cancel });
            Controls.Add(p); AcceptButton = ok; CancelButton = cancel;
        }
    }
}
