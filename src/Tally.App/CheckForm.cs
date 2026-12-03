using Tally.Core.Checking;
using Tally.Core.Models;
using Tally.Core.Reading;

namespace Tally.App;

/// <summary>単体チェック：1つの表を読み込み、重複・空欄・桁数・書式の揺れ・範囲・許可リスト・外れ値を洗い出す。</summary>
public sealed class CheckForm : Form
{
    private readonly TextBox _path = new();
    private readonly ComboBox _sheet = new() { DropDownStyle = ComboBoxStyle.DropDown, Width = 160 };
    private readonly NumericUpDown _headerRow = new() { Minimum = 1, Maximum = 1000, Value = 1, Width = 60 };
    private readonly Label _headers = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4), Text = "列（見出し）: ファイルを選ぶと表示します" };
    private readonly DataGridView _rules = new() { Dock = DockStyle.Fill, AllowUserToAddRows = true, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
    private readonly Button _run = new() { Text = "チェックを実行", AutoSize = true, Enabled = false };
    private readonly Button _saveRules = new() { Text = "ルールを保存", AutoSize = true };
    private readonly Button _loadRules = new() { Text = "ルールを読込", AutoSize = true };
    private readonly Button _export = new() { Text = "Excelに出力", AutoSize = true, Enabled = false };
    private readonly Label _summary = new() { AutoSize = true, Text = "表ファイルを選び、チェックのルールを入力してください" };
    private readonly DataGridView _result = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        MultiSelect = false, VirtualMode = true, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells,
    };

    private Table? _table;
    private List<CheckIssue> _issues = new();
    private int _loadSeq;

    public CheckForm()
    {
        Text = "Tally - 単体チェック";
        Width = 1000; Height = 760;
        FormKit.SetIcon(this); FormKit.RememberPlacement(this, "単体チェック");
        FormKit.EnableDrop(_path);

        var typeCol = new DataGridViewComboBoxColumn { HeaderText = "種類", FlatStyle = FlatStyle.Flat, FillWeight = 22 };
        typeCol.Items.AddRange(CheckRuleBuilder.Types.Select(t => (object)t.Label).ToArray());
        _rules.Columns.Add(typeCol);
        _rules.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "列（見出し名。重複・必須は「、」区切りで複数可）", FillWeight = 38 });
        _rules.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "パラメータ", FillWeight = 40 });

        var hint = new Label
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4), ForeColor = SystemColors.GrayText,
            Text = string.Join("\r\n", CheckRuleBuilder.Types.Where(t => t.ParamHint.Length > 0).Select(t => $"{t.Label}: {t.ParamHint}")),
        };

        var file = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        file.Controls.Add(new Label { Text = "シート", AutoSize = true, Margin = new Padding(0, 6, 4, 0) }); file.Controls.Add(_sheet);
        file.Controls.Add(new Label { Text = "見出し行", AutoSize = true, Margin = new Padding(8, 6, 4, 0) }); file.Controls.Add(_headerRow);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        bar.Controls.AddRange(new Control[] { _run, _saveRules, _loadRules, _export, _summary });
        _summary.Margin = new Padding(12, 6, 0, 0);

        foreach (var h in new[] { "行", "列", "種別", "内容" }) _result.Columns.Add(h, h);
        _result.CellValueNeeded += (_, e) =>
        {
            if (_table == null || e.RowIndex < 0 || e.RowIndex >= _issues.Count) return;
            var i = _issues[e.RowIndex];
            e.Value = e.ColumnIndex switch
            {
                0 => i.Row < _table.SourceRowNumbers.Count ? _table.SourceRowNumbers[i.Row] : i.Row + 2,
                1 => i.Column < _table.Headers.Count ? _table.Headers[i.Column] : $"列{i.Column + 1}",
                2 => TableChecker.KindLabel(i.Kind), _ => i.Message,
            };
        };

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 230 };
        var upper = new Panel { Dock = DockStyle.Fill };
        upper.Controls.Add(_rules); upper.Controls.Add(hint); upper.Controls.Add(_headers);
        split.Panel1.Controls.Add(upper);
        split.Panel2.Controls.Add(_result);

        Controls.Add(split);
        Controls.Add(bar);
        Controls.Add(file);
        Controls.Add(FormKit.PathPanel(("表ファイル", _path, FormKit.BrowseButton(_path, "表ファイル|*.xlsx;*.xlsm;*.xls;*.csv;*.tsv;*.txt|すべて|*.*"))));

        _path.TextChanged += async (_, _) => { if (File.Exists(FormKit.Clean(_path.Text))) await LoadAsync(refreshSheets: true); };
        _sheet.SelectionChangeCommitted += async (_, _) => await LoadAsync(refreshSheets: false);
        _headerRow.ValueChanged += async (_, _) => await LoadAsync(refreshSheets: false);
        _run.Click += (_, _) => Run();
        _saveRules.Click += (_, _) => SaveRules();
        _loadRules.Click += (_, _) => LoadRules();
        _export.Click += (_, _) => Export();
    }

    private LoadOptions Options() => new() { HeaderRow = (int)_headerRow.Value, SheetName = string.IsNullOrWhiteSpace(SheetText()) ? null : SheetText() };
    // SelectionChangeCommitted の時点では Text が前の値のままのことがあるため、選択項目を優先する
    private string SheetText() => _sheet.SelectedItem?.ToString() ?? _sheet.Text;

    private async Task LoadAsync(bool refreshSheets)
    {
        var path = FormKit.Clean(_path.Text);
        if (!File.Exists(path)) return;
        var seq = ++_loadSeq;
        try
        {
            if (refreshSheets)
            {
                var sheets = await Task.Run(() => TableLoader.GetSheetNames(path));
                if (IsDisposed || seq != _loadSeq) return;
                _sheet.Items.Clear(); _sheet.Items.AddRange(sheets.Cast<object>().ToArray());
                _sheet.Text = sheets.Count > 0 ? sheets[0] : "";
            }
            var opt = Options();
            var t = await Task.Run(() => TableLoader.Load(path, opt));
            if (IsDisposed || seq != _loadSeq) return;   // 読み込み中に別の指定へ変わった／画面が閉じられた
            _table = t; _issues = new(); _result.RowCount = 0; _export.Enabled = false;
            _headers.Text = "列（見出し）: " + string.Join("、", t.Headers);
            _run.Enabled = true;
            _summary.Text = $"{t.Rows.Count} 行を読み込みました";
        }
        catch (Exception ex)
        {
            if (IsDisposed || seq != _loadSeq) return;
            _table = null; _run.Enabled = false; _headers.Text = "列（見出し）: 読み込めませんでした"; _summary.Text = ex.Message;
        }
    }

    private List<CheckRuleSpec> Specs()
    {
        var list = new List<CheckRuleSpec>();
        foreach (DataGridViewRow r in _rules.Rows)
        {
            if (r.IsNewRow) continue;
            var label = r.Cells[0].Value?.ToString() ?? "";
            var type = CheckRuleBuilder.Types.FirstOrDefault(t => t.Label == label)?.Type;
            if (type == null && (r.Cells[1].Value ?? "").ToString()!.Length == 0) continue;   // 空の行は無視
            list.Add(new CheckRuleSpec(type ?? label, r.Cells[1].Value?.ToString() ?? "", r.Cells[2].Value?.ToString() ?? ""));
        }
        return list;
    }

    private List<CheckRule>? BuildRules()
    {
        if (_table == null) return null;
        var specs = Specs();
        if (specs.Count == 0) { FormKit.Warn(this, "チェックのルールを1つ以上入力してください。"); return null; }
        var rules = new List<CheckRule>();
        for (var i = 0; i < specs.Count; i++)
        {
            try { rules.Add(CheckRuleBuilder.Build(specs[i], _table.Headers)); }
            catch (Exception ex) { FormKit.Warn(this, $"{i + 1} 行目のルール: {ex.Message}", "ルールを確認してください"); return null; }
        }
        return rules;
    }

    private void Run()
    {
        if (BuildRules() is not { } rules || _table == null) return;
        try
        {
            _issues = TableChecker.Run(_table, rules);
            _result.RowCount = 0; _result.RowCount = _issues.Count; _result.Invalidate();
            _export.Enabled = _issues.Count > 0;
            _summary.Text = _issues.Count == 0 ? "指摘はありませんでした" : $"{_issues.Count} 件の指摘: " + string.Join(" / ", _issues.GroupBy(i => i.Kind).Select(g => $"{TableChecker.KindLabel(g.Key)} {g.Count()}"));
        }
        catch (Exception ex) { FormKit.Warn(this, ex.Message, "チェックできませんでした"); }
    }

    private void SaveRules()
    {
        if (BuildRules() is not { } rules) return;
        if (_table == null) { FormKit.Warn(this, "先にチェック対象の表ファイルを選んでください。"); return; }
        var dest = FormKit.SaveAs(this, "チェックルール|*.json", "チェックルール.json", new[] { _table.SourcePath });
        if (dest == null) return;
        try { CheckRuleBuilder.Save(dest, rules, _table.Headers); _summary.Text = "ルールを保存しました: " + dest; }
        catch (Exception ex) { FormKit.Warn(this, ex.Message, "保存できませんでした"); }
    }

    private void LoadRules()
    {
        // 保存したルールは列を見出し名で持つので、当てはめる表を先に読み込んでおく
        if (_table == null) { FormKit.Warn(this, "先にチェック対象の表ファイルを選んでください。"); return; }
        using var dlg = new OpenFileDialog { Filter = "チェックルール|*.json|すべて|*.*" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var loaded = CheckRuleBuilder.Load(dlg.FileName, _table.Headers);
            var rules = loaded.Rules;
            var headers = _table.Headers;
            _rules.Rows.Clear();
            foreach (var r in rules)
            {
                var s = CheckRuleBuilder.Describe(r, headers);
                _rules.Rows.Add(CheckRuleBuilder.Label(s.Type), s.Columns, s.Param);
            }
            _summary.Text = $"{rules.Count} 件のルールを読み込みました";
            if (loaded.LegacyColumnNumbers)
                FormKit.Warn(this, "古い形式（列の番号で保存）のルールです。いまの表の同じ番号の列に当てはめました。列の並びが違う表では別の列になるため、一覧の列名を必ず確かめてください。保存し直すと、列名で保存されます。", "ルールの列を確かめてください");
        }
        catch (Exception ex) { FormKit.Warn(this, ex.Message, "読み込めませんでした"); }
    }

    private void Export()
    {
        if (_table == null) return;
        var dest = FormKit.SaveAs(this, "Excel|*.xlsx", $"単体チェック_{Path.GetFileNameWithoutExtension(_table.SourcePath)}_{DateTime.Now:yyyyMMdd_HHmm}.xlsx", new[] { _table.SourcePath });
        if (dest == null) return;
        try { TableChecker.Export(dest, _table, _issues); FormKit.OfferOpen(this, dest); }
        catch (Exception ex) { FormKit.Warn(this, ex.Message, "出力できませんでした"); }
    }
}
