using Tally.Core.Matching;
using Tally.Core.Models;
using Tally.Core.Reading;

namespace Tally.App;

/// <summary>3表以上の照合：複数の表を、キー列で突き合わせ、値列がすべて同じかを調べる。</summary>
public sealed class MultiMatchForm : Form
{
    private readonly DataGridView _sources = new() { Dock = DockStyle.Top, Height = 170, AllowUserToAddRows = false, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, AllowDrop = true };
    private readonly Button _add = new() { Text = "ファイルを追加…", AutoSize = true };
    private readonly Button _remove = new() { Text = "選択行を外す", AutoSize = true };
    private readonly Button _run = new() { Text = "照合を実行", AutoSize = true };
    private readonly Button _export = new() { Text = "Excelに出力", AutoSize = true, Enabled = false };
    private readonly CheckBox _hideMatch = new() { Text = "一致を隠す", AutoSize = true };
    private readonly Label _summary = new() { AutoSize = true, Text = "2つ以上の表を追加し、キー列と値列を指定してください（ファイルをドロップしても追加できます）" };
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        MultiSelect = false, VirtualMode = true, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells,
    };

    private List<MultiRow> _all = new();
    private List<MultiRow> _shown = new();
    private List<string> _dups = new();
    private List<string> _names = new();

    public MultiMatchForm()
    {
        Text = "Tally - 3表以上の照合";
        Width = 1100; Height = 700;
        FormKit.SetIcon(this); FormKit.RememberPlacement(this, "3表照合");

        _sources.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "ファイル", ReadOnly = true, FillWeight = 40 });
        _sources.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "シート（空欄=先頭）", FillWeight = 14 });
        _sources.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "見出し行", FillWeight = 8 });
        _sources.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "キー列（見出し名）", FillWeight = 19 });
        _sources.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "値列（見出し名）", FillWeight = 19 });
        _sources.DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        _sources.DragDrop += (_, e) => { if (e.Data?.GetData(DataFormats.FileDrop) is string[] f) AddFiles(f); };

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        bar.Controls.AddRange(new Control[] { _add, _remove, _run, _export, _hideMatch, _summary });
        _summary.Margin = new Padding(12, 6, 0, 0);

        _grid.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _shown.Count) return;
            var r = _shown[e.RowIndex];
            e.Value = e.ColumnIndex switch { 0 => r.Key, 1 => MultiExporter.Judge(r), _ => r.Values[e.ColumnIndex - 2] ?? "（なし）" };
        };
        _grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _shown.Count) return;
            e.CellStyle!.BackColor = MultiExporter.Judge(_shown[e.RowIndex]) switch
            {
                "相違" => Color.FromArgb(0xFF, 0xF2, 0xA8), "欠け" => Color.FromArgb(0xF8, 0xCB, 0xAD), _ => Color.White,
            };
        };

        Controls.Add(_grid);
        Controls.Add(bar);
        Controls.Add(_sources);

        _add.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog { Filter = "表ファイル|*.xlsx;*.xlsm;*.xls;*.csv;*.tsv;*.txt|すべて|*.*", Multiselect = true };
            if (dlg.ShowDialog(this) == DialogResult.OK) AddFiles(dlg.FileNames);
        };
        _remove.Click += (_, _) => { foreach (DataGridViewRow r in _sources.SelectedRows.Cast<DataGridViewRow>().ToList()) _sources.Rows.Remove(r); };
        _run.Click += async (_, _) => await RunAsync();
        _hideMatch.CheckedChanged += (_, _) => Apply();
        _export.Click += (_, _) => Export();
    }

    private readonly HashSet<string> _everAdded = new(StringComparer.OrdinalIgnoreCase);   // 一覧から外したファイルも、出力先の保護の対象にする

    private async void AddFiles(IEnumerable<string> files)
    {
        foreach (var f in files.Where(File.Exists))
        {
            _everAdded.Add(f);
            // 見出しの先頭2列を、キー列・値列の初期値にする（後から変更できる）
            string key = "", val = "";
            try
            {
                var path = f;
                var t = await Task.Run(() => TableLoader.Load(path));
                if (IsDisposed) return;
                key = t.Headers.Count > 0 ? t.Headers[0] : ""; val = t.Headers.Count > 1 ? t.Headers[1] : "";
            }
            catch { /* 読めない表は、実行時にエラーとして知らせる */ }
            _sources.Rows.Add(f, "", 1, key, val);
        }
    }

    private async Task RunAsync()
    {
        if (_sources.Rows.Count < 2) { FormKit.Warn(this, "2つ以上の表を追加してください。"); return; }
        var specs = _sources.Rows.Cast<DataGridViewRow>().Select(r => (
            Path: r.Cells[0].Value?.ToString() ?? "", Sheet: r.Cells[1].Value?.ToString() ?? "",
            Header: int.TryParse(r.Cells[2].Value?.ToString(), out var h) && h > 0 ? h : 1,
            Key: r.Cells[3].Value?.ToString() ?? "", Val: r.Cells[4].Value?.ToString() ?? "")).ToList();
        _run.Enabled = false; UseWaitCursor = true; _summary.Text = "照合中…";
        try
        {
            var (rows, dups, names) = await Task.Run(() =>
            {
                var sources = new List<MultiSource>(); var nm = new List<string>();
                foreach (var s in specs)
                {
                    var t = TableLoader.Load(s.Path, new LoadOptions { HeaderRow = s.Header, SheetName = s.Sheet.Length == 0 ? null : s.Sheet });
                    var k = t.IndexOf(s.Key); var v = t.IndexOf(s.Val);
                    if (k < 0) throw new InvalidOperationException($"{Path.GetFileName(s.Path)}: キー列「{s.Key}」が見つかりません。見出し: {string.Join("、", t.Headers)}");
                    if (v < 0) throw new InvalidOperationException($"{Path.GetFileName(s.Path)}: 値列「{s.Val}」が見つかりません。見出し: {string.Join("、", t.Headers)}");
                    sources.Add(new MultiSource(t, k, v));
                    nm.Add(Path.GetFileName(s.Path));
                }
                var (r, d) = MultiMatcher.Match(sources);
                // 同名のファイルが並ぶと見分けがつかないので、番号を付ける
                var names2 = nm.Select((n, i) => nm.Count(x => x == n) > 1 ? $"{n}（{i + 1}）" : n).ToList();
                return (r, d, names2);
            });
            if (IsDisposed) return;
            _all = rows; _dups = dups; _names = names;
            _grid.Columns.Clear();
            _grid.Columns.Add("k", "キー"); _grid.Columns.Add("j", "判定");
            foreach (var n in names) _grid.Columns.Add(n, n);
            Apply();
            _export.Enabled = true;
            var same = rows.Count(r => r.AllEqual); var diff = rows.Count(r => r.AllPresent && !r.AllEqual); var miss = rows.Count(r => !r.AllPresent);
            _summary.Text = $"{rows.Count} キー: 一致 {same} / 相違 {diff} / 欠け {miss}" + (dups.Count > 0 ? $"　キー重複 {dups.Count} 件（最初の1件を使用）" : "");
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            _summary.Text = "照合できませんでした";
            FormKit.Warn(this, ex.Message, "照合できませんでした");
        }
        finally { if (!IsDisposed) { UseWaitCursor = false; _run.Enabled = true; } }
    }

    private void Apply()
    {
        _shown = _all.Where(r => !_hideMatch.Checked || !r.AllEqual).ToList();
        _grid.RowCount = 0; _grid.RowCount = _shown.Count; _grid.Invalidate();
    }

    private void Export()
    {
        var protect = _sources.Rows.Cast<DataGridViewRow>().Select(r => r.Cells[0].Value?.ToString() ?? "").Concat(_everAdded);
        var dest = FormKit.SaveAs(this, "Excel|*.xlsx", $"3表照合_{DateTime.Now:yyyyMMdd_HHmm}.xlsx", protect);
        if (dest == null) return;
        try { MultiExporter.Export(dest, _names, _all, _dups); FormKit.OfferOpen(this, dest); }
        catch (Exception ex) { FormKit.Warn(this, ex.Message, "出力できませんでした"); }
    }
}
