using Tally.Core.Automation;

namespace Tally.App;

/// <summary>フォルダ監視の実行ログ（tally-log.tsv）の表示。新しい順。</summary>
public sealed class LogForm : Form
{
    private readonly string _logPath;
    private readonly DataGridView _grid = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false, VirtualMode = true, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells, SelectionMode = DataGridViewSelectionMode.FullRowSelect };
    private readonly Button _reload = new() { Text = "再読込", AutoSize = true };
    private readonly Label _info = new() { AutoSize = true };
    private List<RunLogEntry> _list = new();
    private int _seq;

    public LogForm(string logPath)
    {
        _logPath = logPath;
        Text = "Tally - 実行ログ"; Width = 1100; Height = 600;
        FormKit.SetIcon(this); FormKit.RememberPlacement(this, "実行ログ");
        foreach (var h in new[] { "日時", "ジョブ", "結果", "A", "B", "内容" }) _grid.Columns.Add(h, h);
        _grid.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _list.Count) return;
            var x = _list[e.RowIndex];
            e.Value = e.ColumnIndex switch { 0 => x.At.ToString("yyyy/MM/dd HH:mm:ss"), 1 => x.Job, 2 => x.Status, 3 => x.FileA, 4 => x.FileB, _ => x.Message };
        };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        bar.Controls.AddRange(new Control[] { _reload, _info });
        _info.Margin = new Padding(12, 6, 0, 0);
        Controls.Add(_grid); Controls.Add(bar);
        _reload.Click += async (_, _) => await LoadAsync();
        Shown += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        var seq = ++_seq; var path = _logPath;
        try
        {
            var list = await Task.Run(() => RunLog.Read(path, 1000));
            if (IsDisposed || seq != _seq) return;
            _list = list; _grid.RowCount = 0; _grid.RowCount = _list.Count; _grid.Invalidate();
            _info.Text = File.Exists(path) ? $"{_list.Count}件（新しい順、最大1000件）" : "まだログがありません。";
        }
        catch (Exception ex) { if (!IsDisposed) FormKit.Warn(this, ex.Message, "ログを読めませんでした"); }
    }
}
