using Tally.Core.Automation;

namespace Tally.App;

/// <summary>常駐（タスクトレイ）。一定間隔で、有効なフォルダ監視ジョブを1回ずつ処理し、結果を吹き出しで知らせる。処理は別スレッドで行い、前回が終わるまで次を始めない。</summary>
internal sealed class TrayContext : ApplicationContext
{
    private const int PollSeconds = 30;
    private readonly NotifyIcon _icon = new() { Text = "Tally（フォルダ監視）", Visible = true };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = PollSeconds * 1000 };
    private readonly ToolStripMenuItem _status = new("待機中") { Enabled = false };
    private AutomationForm? _form;
    private string? _openOnClick;
    private bool _running;
    private readonly EventWaitHandle _exitEvent = new(false, EventResetMode.ManualReset, TrayCoordination.ExitEventName);
    private readonly HashSet<string> _notifiedErrors = new();   // 直らないエラーを30秒ごとに知らせ続けないため

    public TrayContext()
    {
        try { _icon.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { _icon.Icon = SystemIcons.Application; }
        var menu = new ContextMenuStrip();
        var open = new ToolStripMenuItem("管理画面を開く(&O)"); open.Click += (_, _) => ShowManager();
        var now = new ToolStripMenuItem("今すぐ確認(&C)"); now.Click += async (_, _) => await PollAsync(manual: true);
        var exit = new ToolStripMenuItem("終了(&X)"); exit.Click += async (_, _) => { _status.Text = "終了します…"; while (_running) await Task.Delay(500); ExitThread(); };
        menu.Items.AddRange(new ToolStripItem[] { _status, new ToolStripSeparator(), open, now, new ToolStripSeparator(), exit });
        _icon.ContextMenuStrip = menu;
        _icon.DoubleClick += (_, _) => ShowManager();
        _icon.BalloonTipClicked += (_, _) => OpenResult();
        _timer.Tick += async (_, _) => await PollAsync();
        _timer.Start();
        _ = PollAsync();   // 起動直後にも1回確認する
        // 更新などから終了を頼まれたら、処理中ならその回が終わってから終了する
        var ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();   // メニューを作った後なので、画面のスレッドの文脈が取れる
        new Thread(() =>
        {
            try { _exitEvent.WaitOne(); } catch (ObjectDisposedException) { return; }   // 通常の終了で閉じられたとき
            ui.Post(async _ => { while (_running) await Task.Delay(500); ExitThread(); }, null);
        }) { IsBackground = true }.Start();
    }

    private void ShowManager()
    {
        if (_form == null || _form.IsDisposed) { _form = new AutomationForm(); _form.Show(); }
        else { _form.WindowState = FormWindowState.Normal; _form.Activate(); }
    }

    private void OpenResult()
    {
        var p = _openOnClick;
        if (string.IsNullOrEmpty(p)) { ShowManager(); return; }
        try
        {
            if (File.Exists(p)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(p) { UseShellExecute = true });
            else if (Directory.Exists(p)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(p) { UseShellExecute = true });
        }
        catch { /* 開けなくても監視は続ける */ }
    }

    private async Task PollAsync(bool manual = false)
    {
        if (_running) return;   // 前回の処理が終わっていなければ見送る
        _running = true;
        _status.Text = "確認中…";
        try
        {
            var results = await Task.Run(() => JobCycle.RunOnce(AppPaths.Registry(), AppPaths.Presets, bypassBackoff: manual));
            var notes = results.Select(JobCycle.Decide).Where(n => n != null).Select(n => n!).ToList();
            // 前回と同じエラーは、直るまで繰り返し知らせない（直ったら、また起きたときに知らせる）
            var errorTexts = notes.Where(n => n.Level == NotificationLevel.Error).Select(n => n.Title + "|" + n.Text).ToHashSet();
            // 再試行の待ち時間で見送っている組があるジョブは、通知済みのエラーを忘れない（忘れると、再試行のたびに同じエラーを知らせ直す）
            foreach (var w in results.Where(r => r.Waiting > 0))
                foreach (var k in _notifiedErrors.Where(k => k.StartsWith($"Tally: {w.Job.Name}|", StringComparison.Ordinal)).ToList()) errorTexts.Add(k);
            notes = notes.Where(n => n.Level != NotificationLevel.Error || !_notifiedErrors.Contains(n.Title + "|" + n.Text)).ToList();
            _notifiedErrors.IntersectWith(errorTexts); _notifiedErrors.UnionWith(errorTexts);
            if (notes.Count > 0) Notify(notes);
            _status.Text = $"最終確認 {DateTime.Now:HH:mm:ss}（{results.Count}件のジョブ）";
        }
        catch (Exception ex) { _status.Text = "確認できませんでした: " + ex.Message; }
        finally { _running = false; }
    }

    private void Notify(List<JobNotification> notes)
    {
        var level = notes.Max(n => n.Level);
        var icon = level switch { NotificationLevel.Error => ToolTipIcon.Error, NotificationLevel.Warning => ToolTipIcon.Warning, _ => ToolTipIcon.Info };
        _openOnClick = notes.Count == 1 ? notes[0].OpenPath : null;
        var title = notes.Count == 1 ? notes[0].Title : $"Tally: {notes.Count}件のジョブが完了";
        var text = string.Join("\n", notes.Select(n => notes.Count == 1 ? n.Text : $"{n.Title.Replace("Tally: ", "")}: {n.Text}"));
        if (text.Length > 250) text = text[..247] + "…";
        _icon.ShowBalloonTip(10000, title, text, icon);
    }

    protected override void ExitThreadCore()
    {
        _timer.Stop(); _exitEvent.Dispose(); _icon.Visible = false; _icon.Dispose(); _form?.Dispose();
        base.ExitThreadCore();
    }
}
