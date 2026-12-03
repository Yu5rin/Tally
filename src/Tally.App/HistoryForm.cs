using Tally.Core.History;
using Tally.Core.Matching;
using Tally.Core.Output;

namespace Tally.App;

/// <summary>履歴：過去の照合結果の一覧と再表示、確認済み・メモの確認と編集、古い履歴の削除。</summary>
public sealed class HistoryForm : Form
{
    private readonly string _dbPath;
    private HistoryStore? _store;
    private RunReviews? _reviews;

    private readonly DataGridView _runs = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        MultiSelect = false, VirtualMode = true, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells,
    };
    private readonly DataGridView _rows = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        MultiSelect = false, VirtualMode = true, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells,
    };
    private readonly DataGridView _detail = new()
    {
        Dock = DockStyle.Right, Width = 330, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
    };
    private readonly ComboBox _filter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
    private readonly Button _deleteRun = new() { Text = "この履歴を削除", AutoSize = true, Enabled = false };
    private readonly Button _purge = new() { Text = "古い履歴を削除…", AutoSize = true };
    private readonly Button _reload = new() { Text = "再読込", AutoSize = true };
    private readonly Label _summary = new() { AutoSize = true };

    private IReadOnlyList<RunSummary> _runList = Array.Empty<RunSummary>();
    private List<StoredRow> _allRows = new();
    private List<StoredRow> _shown = new();
    private long _loadedRun = -1;
    private int _seq;

    public HistoryForm(string dbPath)
    {
        _dbPath = dbPath;
        Text = "Tally - 履歴";
        Width = 1200; Height = 760;
        FormKit.SetIcon(this); FormKit.RememberPlacement(this, "履歴");

        foreach (var h in new[] { "日時", "プリセット", "A", "B", "一致", "相違", "Aのみ", "Bのみ", "要確認" }) _runs.Columns.Add(h, h);
        _runs.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _runList.Count) return;
            var r = _runList[e.RowIndex];
            e.Value = e.ColumnIndex switch
            {
                0 => r.At.ToString("yyyy/MM/dd HH:mm"), 1 => r.Preset, 2 => r.FileA, 3 => r.FileB, 4 => r.Match, 5 => r.Diff, 6 => r.AOnly, 7 => r.BOnly, _ => r.Review,
            };
        };
        _runs.SelectionChanged += async (_, _) => await ShowRunAsync();

        _rows.Columns.Add("v", "判定"); _rows.Columns.Add("k", "キー"); _rows.Columns.Add("d", "相違列／理由");
        foreach (DataGridViewColumn c in _rows.Columns) c.ReadOnly = true;
        _rows.Columns.Add(new DataGridViewCheckBoxColumn { Name = "rv", HeaderText = "確認済み", Width = 70 });
        _rows.Columns.Add(new DataGridViewTextBoxColumn { Name = "memo", HeaderText = "メモ", Width = 180 });
        _rows.Columns.Add(new DataGridViewTextBoxColumn { Name = "who", HeaderText = "確認者", ReadOnly = true, Width = 90 });
        _rows.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _shown.Count) return;
            var r = _shown[e.RowIndex];
            e.Value = e.ColumnIndex switch
            {
                0 => ResultExporter.VerdictLabel(r.Verdict), 1 => r.Key,
                2 => r.Verdict == Verdict.NeedsReview ? r.Reason : string.Join("、", r.Cells.Where(c => c.IsDiff).Select(c => c.Name)),
                3 => _reviews?.IsChecked(r.Key) ?? false, 4 => _reviews?.Memo(r.Key) ?? "", _ => _reviews?.Reviewer(r.Key) ?? "",
            };
        };
        _rows.CellValuePushed += (_, e) =>
        {
            if (_reviews == null || e.RowIndex < 0 || e.RowIndex >= _shown.Count) return;
            var key = _shown[e.RowIndex].Key;
            try
            {
                if (e.ColumnIndex == 3) _reviews.SetChecked(key, e.Value is true);
                else if (e.ColumnIndex == 4) _reviews.SetMemo(key, e.Value?.ToString() ?? "");
            }
            catch (Exception ex) { _summary.Text = "確認記録を保存できませんでした: " + ex.Message; }
            _rows.Invalidate();
        };
        _rows.CurrentCellDirtyStateChanged += (_, _) => { if (_rows.IsCurrentCellDirty) _rows.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        _rows.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _shown.Count) return;
            e.CellStyle!.BackColor = _shown[e.RowIndex].Verdict switch
            {
                Verdict.Diff => Color.FromArgb(0xFF, 0xF2, 0xA8), Verdict.AOnly => Color.FromArgb(0xBD, 0xD7, 0xEE),
                Verdict.BOnly => Color.FromArgb(0xF8, 0xCB, 0xAD), Verdict.NeedsReview => Color.FromArgb(0xD9, 0xC3, 0xEC), _ => Color.White,
            };
        };
        _rows.SelectionChanged += (_, _) => ShowDetail();

        _detail.Columns.Add("c", "比較列"); _detail.Columns.Add("a", "A の値"); _detail.Columns.Add("b", "B の値");

        _filter.Items.AddRange(new object[] { "すべて", "一致以外", "相違", "Aのみ", "Bのみ", "要確認", "未確認（一致以外）" });
        _filter.SelectedIndex = 1;
        _filter.SelectedIndexChanged += (_, _) => ApplyFilter();

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        bar.Controls.AddRange(new Control[] { _reload, _deleteRun, _purge, new Label { Text = "表示", AutoSize = true, Margin = new Padding(12, 6, 4, 0) }, _filter, _summary });
        _summary.Margin = new Padding(12, 6, 0, 0);

        var lower = new Panel { Dock = DockStyle.Fill };
        lower.Controls.Add(_rows); lower.Controls.Add(_detail);
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 200 };
        split.Panel1.Controls.Add(_runs); split.Panel2.Controls.Add(lower);

        Controls.Add(split); Controls.Add(bar);

        _reload.Click += (_, _) => LoadRuns();
        _deleteRun.Click += (_, _) => DeleteSelected();
        _purge.Click += (_, _) => Purge();
        FormClosed += (_, _) => _store?.Dispose();
        Shown += (_, _) => LoadRuns();
    }

    private HistoryStore? Store()
    {
        if (_store != null) return _store;
        if (!File.Exists(_dbPath)) return null;
        return _store = new HistoryStore(_dbPath);
    }

    private void LoadRuns()
    {
        try
        {
            var s = Store();
            _runList = s?.ListRuns(null, 500) ?? Array.Empty<RunSummary>();
            _loadedRun = -1; _reviews = null; _allRows = new(); _shown = new();
            _rows.RowCount = 0; _detail.Rows.Clear();
            _runs.RowCount = 0; _runs.RowCount = _runList.Count; _runs.Invalidate();
            _summary.Text = s == null ? "履歴はまだありません（照合を実行すると保存されます）" : $"{_runList.Count} 件の履歴";
            _deleteRun.Enabled = _runList.Count > 0;
            if (_runList.Count > 0) _runs.CurrentCell = _runs.Rows[0].Cells[0];
        }
        catch (Exception ex) { FormKit.Warn(this, ex.Message, "履歴を読み込めませんでした"); }
    }

    private async Task ShowRunAsync()
    {
        if (_runs.CurrentRow is not { } cur || cur.Index < 0 || cur.Index >= _runList.Count || _store == null) return;
        var run = _runList[cur.Index];
        var seq = ++_seq;   // 同じ履歴に戻した場合も、読み込み中の別の履歴の結果を捨てる
        if (run.Id == _loadedRun) return;
        var store = _store; var path = _dbPath;
        try
        {
            // SQLite の接続は複数のスレッドで同時に使えないため、読み込み用に別の接続を開く
            var rows = await Task.Run(() => { using var reader = new HistoryStore(path); return reader.LoadRows(run.Id).ToList(); });
            if (IsDisposed || seq != _seq) return;   // 読み込み中に別の履歴を選んだ／画面が閉じられた
            _rows.CancelEdit(); _reviews = null; _shown = new(); _rows.RowCount = 0;   // 入力途中のメモが、新しい履歴の行に書かれないようにする
            _allRows = rows; _loadedRun = run.Id;
            _reviews = new RunReviews(store, run.Id);
            ApplyFilter();
            var storedMatch = rows.Count(r => r.Verdict == Verdict.Match);
            var countOnly = Math.Max(0, run.Match - storedMatch);   // 件数だけ保存した一致の行（以前の版で保存した履歴は、一致の行も残っている）
            _summary.Text = $"{run.At:yyyy/MM/dd HH:mm} {run.Preset}: {run.FileA} ↔ {run.FileB}（確認済み {_reviews.CheckedCount} 件）"
                + (countOnly > 0 ? $"　一致 {countOnly} 件は件数のみ保存" : "");
        }
        catch (Exception ex)
        {
            if (IsDisposed || seq != _seq) return;
            _summary.Text = "読み込めませんでした: " + ex.Message;
        }
    }

    private void ApplyFilter()
    {
        IEnumerable<StoredRow> q = _allRows;
        q = _filter.SelectedIndex switch
        {
            1 => q.Where(r => r.Verdict != Verdict.Match),
            2 => q.Where(r => r.Verdict == Verdict.Diff), 3 => q.Where(r => r.Verdict == Verdict.AOnly),
            4 => q.Where(r => r.Verdict == Verdict.BOnly), 5 => q.Where(r => r.Verdict == Verdict.NeedsReview),
            6 => q.Where(r => r.Verdict != Verdict.Match && !(_reviews?.IsChecked(r.Key) ?? false)),
            _ => q,
        };
        _shown = q.ToList();
        _rows.RowCount = 0; _rows.RowCount = _shown.Count; _rows.Invalidate();
        ShowDetail();
    }

    private void ShowDetail()
    {
        _detail.Rows.Clear();
        if (_rows.CurrentRow is not { } cur || cur.Index < 0 || cur.Index >= _shown.Count) return;
        foreach (var c in _shown[cur.Index].Cells)
        {
            var i = _detail.Rows.Add(c.Name, c.A, c.B);
            if (c.IsDiff) _detail.Rows[i].DefaultCellStyle.ForeColor = Color.Red;
        }
    }

    private void DeleteSelected()
    {
        if (_runs.CurrentRow is not { } cur || cur.Index < 0 || cur.Index >= _runList.Count || Store() is not { } s) return;
        var run = _runList[cur.Index];
        if (MessageBox.Show(this, $"{run.At:yyyy/MM/dd HH:mm} の履歴を、確認済み・メモごと削除します。元に戻せません。\n\n{run.FileA} ↔ {run.FileB}", "履歴の削除",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
        try { s.DeleteRun(run.Id); LoadRuns(); }
        catch (Exception ex) { FormKit.Warn(this, ex.Message, "削除できませんでした"); }
    }

    private void Purge()
    {
        if (Store() is not { } s) { FormKit.Warn(this, "履歴はまだありません。"); return; }
        using var dlg = new Form { Text = "古い履歴を削除", Width = 360, Height = 160, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false };
        var days = new NumericUpDown { Minimum = 1, Maximum = 3650, Value = 90, Width = 70 };
        var ok = new Button { Text = "削除", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, AutoSize = true };
        var row = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(12) };
        row.Controls.Add(days); row.Controls.Add(new Label { Text = "日より古い履歴を、確認済み・メモごと削除します", AutoSize = true, Margin = new Padding(4, 6, 0, 0) });
        var btn = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        btn.Controls.Add(cancel); btn.Controls.Add(ok);
        dlg.Controls.Add(row); dlg.Controls.Add(btn); dlg.AcceptButton = ok; dlg.CancelButton = cancel;
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var n = s.PurgeOlderThan(DateTime.Now.AddDays(-(double)days.Value));
            LoadRuns();
            _summary.Text = $"{n} 件の履歴を削除しました";
        }
        catch (Exception ex) { FormKit.Warn(this, ex.Message, "削除できませんでした"); }
    }
}
