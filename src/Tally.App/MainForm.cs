using Tally.Core.Matching;
using Tally.Core.Models;
using Tally.Core.Output;
using Tally.Core.Reading;

namespace Tally.App;

/// <summary>Phase 1の最小UI：ファイル選択 → キー選択 → 実行 → 結果表示 → Excel出力。</summary>
public sealed class MainForm : Form
{
    private readonly TextBox _pathA = new() { AllowDrop = true, Dock = DockStyle.Fill };
    private readonly TextBox _pathB = new() { AllowDrop = true, Dock = DockStyle.Fill };
    private readonly ComboBox _keyA = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly ComboBox _keyB = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly NumericUpDown _headerRow = new() { Minimum = 1, Maximum = 1000, Value = 1 };
    private readonly Button _run = new() { Text = "照合を実行", AutoSize = true, Enabled = false };
    private readonly Button _export = new() { Text = "Excelに出力", AutoSize = true, Enabled = false };
    private readonly Label _summary = new() { AutoSize = true, Text = "A・Bのファイルを選んでください（ドラッグ＆ドロップ可）" };
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
        VirtualMode = true, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells,
    };

    private Table? _a, _b;
    private MatchConfig? _cfg;
    private MatchResult? _result;
    private CancellationTokenSource? _cts;

    public MainForm()
    {
        Text = "Tally 表突合";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? Icon;   // exeに埋め込んだアイコンを使う
        Width = 1000; Height = 650;

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, Padding = new Padding(8) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        top.Controls.Add(new Label { Text = "ファイルA", AutoSize = true }, 0, 0);
        top.Controls.Add(_pathA, 1, 0);
        top.Controls.Add(new Label { Text = "キー列(A)", AutoSize = true }, 2, 0);
        top.Controls.Add(_keyA, 3, 0);
        top.Controls.Add(new Label { Text = "ファイルB", AutoSize = true }, 0, 1);
        top.Controls.Add(_pathB, 1, 1);
        top.Controls.Add(new Label { Text = "キー列(B)", AutoSize = true }, 2, 1);
        top.Controls.Add(_keyB, 3, 1);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 0, 8, 4) };
        bar.Controls.Add(new Label { Text = "見出し行", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        bar.Controls.Add(_headerRow);
        bar.Controls.Add(_run);
        bar.Controls.Add(_export);
        bar.Controls.Add(_summary);
        _summary.Margin = new Padding(12, 6, 0, 0);

        Controls.Add(_grid);
        Controls.Add(bar);
        Controls.Add(top);

        foreach (var tb in new[] { _pathA, _pathB })
        {
            tb.DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
            tb.DragDrop += (s, e) =>
            {
                if (e.Data?.GetData(DataFormats.FileDrop) is string[] f && f.Length > 0) ((TextBox)s!).Text = f[0];
            };
            tb.DoubleClick += (s, _) => Browse((TextBox)s!);
            tb.Leave += (_, _) => TryLoad();
            tb.TextChanged += (_, _) => { if (File.Exists(tb.Text)) TryLoad(); };
        }
        _headerRow.ValueChanged += (_, _) => TryLoad();
        _run.Click += async (_, _) => await RunAsync();
        _export.Click += (_, _) => Export();
        _grid.CellValueNeeded += GridCellValueNeeded;
        _grid.CellFormatting += GridCellFormatting;
        _grid.Columns.Add("v", "判定");
        _grid.Columns.Add("k", "キー");
        _grid.Columns.Add("d", "相違列／理由");
    }

    private static void Browse(TextBox target)
    {
        using var dlg = new OpenFileDialog { Filter = "表ファイル|*.xlsx;*.xlsm;*.xls;*.csv;*.tsv;*.txt|すべて|*.*" };
        if (dlg.ShowDialog() == DialogResult.OK) target.Text = dlg.FileName;
    }

    private void TryLoad()
    {
        _run.Enabled = false; _export.Enabled = false;
        try
        {
            var opt = new LoadOptions { HeaderRow = (int)_headerRow.Value };
            if (File.Exists(_pathA.Text)) { _a = TableLoader.Load(_pathA.Text, opt); Fill(_keyA, _a); }
            if (File.Exists(_pathB.Text)) { _b = TableLoader.Load(_pathB.Text, opt); Fill(_keyB, _b); }
            if (_a != null && _b != null)
            {
                // 同名の列があれば、キー列の初期値をそろえる
                var i = _b.Headers.ToList().IndexOf(_a.Headers[_keyA.SelectedIndex]);
                if (i >= 0) _keyB.SelectedIndex = i;
                _run.Enabled = true;
                _summary.Text = $"A: {_a.Rows.Count}行 / B: {_b.Rows.Count}行を読み込みました";
            }
        }
        catch (Exception ex)
        {
            _summary.Text = "読み込みに失敗: " + ex.Message;
        }
    }

    private static void Fill(ComboBox box, Table t)
    {
        box.Items.Clear();
        foreach (var h in t.Headers) box.Items.Add(h);
        if (box.Items.Count > 0) box.SelectedIndex = 0;
    }

    private async Task RunAsync()
    {
        if (_a == null || _b == null) return;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var a = _a; var b = _b;
        var cfg = new MatchConfig { KeyColsA = { _keyA.SelectedIndex }, KeyColsB = { _keyB.SelectedIndex } };
        // 同名の列を比較列として自動ペア化（キー列は除く）
        for (var i = 0; i < a.Headers.Count; i++)
        {
            var j = b.Headers.ToList().IndexOf(a.Headers[i]);
            if (j >= 0 && i != _keyA.SelectedIndex)
                cfg.Pairs.Add(new ColumnPair { ColA = i, ColB = j, Name = a.Headers[i] });
        }
        _run.Enabled = false;
        _summary.Text = "照合中...";
        try
        {
            var ct = _cts.Token;
            _result = await Task.Run(() => TableMatcher.Match(a, b, cfg, ct), ct);
            _cfg = cfg;
            _grid.RowCount = _result.Rows.Count;
            _grid.Invalidate();
            _summary.Text = $"一致 {_result.Count(Verdict.Match)} / 相違 {_result.Count(Verdict.Diff)} / Aのみ {_result.Count(Verdict.AOnly)} / Bのみ {_result.Count(Verdict.BOnly)} / 要確認 {_result.Count(Verdict.NeedsReview)}";
            _export.Enabled = true;
        }
        catch (Exception ex)
        {
            _summary.Text = "照合に失敗: " + ex.Message;
        }
        finally { _run.Enabled = true; }
    }

    private void Export()
    {
        if (_a == null || _b == null || _cfg == null || _result == null) return;
        using var dlg = new SaveFileDialog
        {
            Filter = "Excel|*.xlsx",
            FileName = ResultExporter.DefaultFileName(_a.Name, _b.Name, DateTime.Now),
        };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        ResultExporter.Export(dlg.FileName, _a, _b, _cfg, _result, DateTime.Now);
        _summary.Text = "出力しました: " + dlg.FileName;
    }

    private void GridCellValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (_result == null || _cfg == null || e.RowIndex >= _result.Rows.Count) return;
        var r = _result.Rows[e.RowIndex];
        e.Value = e.ColumnIndex switch
        {
            0 => ResultExporter.VerdictLabel(r.Verdict),
            1 => r.Key,
            _ => r.Verdict == Verdict.NeedsReview ? r.Reason : string.Join("、", r.DiffPairs.Select(p => _cfg.Pairs[p].Name)),
        };
    }

    private void GridCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (_result == null || e.RowIndex < 0 || e.RowIndex >= _result.Rows.Count) return;
        e.CellStyle!.BackColor = _result.Rows[e.RowIndex].Verdict switch
        {
            Verdict.Diff => Color.FromArgb(0xFF, 0xF2, 0xA8),
            Verdict.AOnly => Color.FromArgb(0xBD, 0xD7, 0xEE),
            Verdict.BOnly => Color.FromArgb(0xF8, 0xCB, 0xAD),
            Verdict.NeedsReview => Color.FromArgb(0xD9, 0xC3, 0xEC),
            _ => Color.White,
        };
    }
}
