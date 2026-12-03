using Tally.Core.Matching;
using Tally.Core.Models;
using Tally.Core.Output;

namespace Tally.App;

/// <summary>マージ出力：照合結果をもとに、A側の表をB側の値で更新したファイルを別名で作る。元ファイルは変更しない。</summary>
public sealed class MergeForm : Form
{
    private readonly Table _a, _b;
    private readonly MatchConfig _cfg;
    private readonly MatchResult _result;
    private readonly HashSet<int> _selected;

    private readonly CheckBox _overwrite = new() { Text = "相違したセルを B の値で上書きする", Checked = true, AutoSize = true };
    private readonly CheckedListBox _columns = new() { Height = 110, Dock = DockStyle.Top, CheckOnClick = true };
    private readonly CheckBox _addB = new() { Text = "B のみの行を、表の末尾に追加する", AutoSize = true };
    private readonly ComboBox _aOnly = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly CheckBox _onlySelected = new() { AutoSize = true };
    private readonly Label _preview = new() { AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
    private readonly Button _go = new() { Text = "別名で出力…", AutoSize = true };
    private readonly Button _close = new() { Text = "閉じる", AutoSize = true, DialogResult = DialogResult.Cancel };

    private readonly Func<string?>? _staleCheck;

    /// <param name="staleCheck">照合のあとで A のファイルが変わっていないかの確認。変わっていれば理由を返す（行番号がずれて別の行へ書くのを防ぐ）。</param>
    public MergeForm(Table a, Table b, MatchConfig cfg, MatchResult result, HashSet<int> selectedRows, Func<string?>? staleCheck = null)
    {
        _a = a; _b = b; _cfg = cfg; _result = result; _selected = selectedRows; _staleCheck = staleCheck;
        Text = "Tally - マージ出力";
        Width = 520; Height = 520; MinimizeBox = false; MaximizeBox = false; StartPosition = FormStartPosition.CenterParent;
        FormKit.SetIcon(this);

        foreach (var p in cfg.Pairs) _columns.Items.Add(p.Name, true);
        _aOnly.Items.AddRange(new object[] { "そのまま残す", "「削除予定」の印を付ける", "削除する" });
        _aOnly.SelectedIndex = 0;
        _onlySelected.Text = _selected.Count > 0 ? $"結果一覧で選択中の {_selected.Count} 行だけを反映する" : "結果一覧で行を選択すると、その行だけを反映できます";
        _onlySelected.Enabled = _selected.Count > 0;

        var note = new Label
        {
            AutoSize = false, Height = 60, Dock = DockStyle.Top, ForeColor = SystemColors.GrayText,
            Text = "A のファイルのコピーに、B の値を反映します。書式・数式・他のシートは保持し、更新したセルには色と旧値のコメントを付け、「変更一覧」シートを追加します。数式のセルは上書きしません。",
        };
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(8) };
        panel.Controls.Add(_overwrite);
        panel.Controls.Add(new Label { Text = "上書きする列（チェックした列だけ）", AutoSize = true, Margin = new Padding(16, 6, 0, 0) });
        _columns.Dock = DockStyle.None; _columns.Width = 440; _columns.Margin = new Padding(16, 0, 0, 6);
        panel.Controls.Add(_columns);
        panel.Controls.Add(_addB);
        panel.Controls.Add(new Label { Text = "A のみの行", AutoSize = true, Margin = new Padding(0, 8, 0, 0) });
        panel.Controls.Add(_aOnly);
        panel.Controls.Add(_onlySelected);
        panel.Controls.Add(_preview);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        bar.Controls.Add(_close); bar.Controls.Add(_go);

        Controls.Add(panel); Controls.Add(bar); Controls.Add(note);
        CancelButton = _close;

        foreach (var c in new Control[] { _overwrite, _addB, _aOnly, _onlySelected }) { if (c is CheckBox cb) cb.CheckedChanged += (_, _) => UpdatePreview(); else if (c is ComboBox cmb) cmb.SelectedIndexChanged += (_, _) => UpdatePreview(); }
        _columns.ItemCheck += (_, _) => BeginInvoke(new Action(UpdatePreview));
        _go.Click += async (_, _) => await GoAsync();

        // マージは A が .xlsx のときだけできる（エンジン側の制限）
        var src = a.SourcePath;
        if (string.IsNullOrEmpty(src) || !src.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            _go.Enabled = false;
            _preview.Text = "マージできるのは、A が .xlsx のときだけです（CSV・.xls・.xlsm は非対応）。";
        }
        else UpdatePreview();
    }

    private MergeOptions Options()
    {
        var opt = new MergeOptions { AddBOnly = _addB.Checked, AOnly = _aOnly.SelectedIndex switch { 1 => AOnlyAction.MarkPlanned, 2 => AOnlyAction.Delete, _ => AOnlyAction.Keep } };   // 選択肢の並びと enum の並びは違う
        var names = _columns.CheckedItems.Cast<string>().ToList();
        // 列を1つも選ばないのに上書きだけが有効だと「全列」になってしまうため、上書き自体を無効にする
        opt.OverwriteDiffs = _overwrite.Checked && names.Count > 0;
        if (names.Count < _columns.Items.Count) opt.OverwriteColumns = names.ToHashSet();   // 全列なら空（=全比較列）
        if (_onlySelected.Checked && _selected.Count > 0) opt.SelectedRows = new HashSet<int>(_selected);
        return opt;
    }

    private void UpdatePreview()
    {
        if (!_go.Enabled) return;
        var o = Options();
        bool In(int i) => o.SelectedRows == null || o.SelectedRows.Contains(i);
        var diffCells = 0;
        for (var i = 0; i < _result.Rows.Count; i++)
        {
            var r = _result.Rows[i];
            if (r.Verdict != Verdict.Diff || !In(i) || !o.OverwriteDiffs) continue;
            diffCells += r.DiffPairs.Count(p => o.OverwriteColumns.Count == 0 || o.OverwriteColumns.Contains(_cfg.Pairs[p].Name));
        }
        var bOnly = o.AddBOnly ? Enumerable.Range(0, _result.Rows.Count).Count(i => _result.Rows[i].Verdict == Verdict.BOnly && In(i)) : 0;
        var aOnly = o.AOnly == AOnlyAction.Keep ? 0 : Enumerable.Range(0, _result.Rows.Count).Count(i => _result.Rows[i].Verdict == Verdict.AOnly && In(i));
        _preview.Text = $"反映の見込み: セルの上書き {diffCells} 件 / 行の追加 {bOnly} 件 / A のみ行の{(o.AOnly == AOnlyAction.Delete ? "削除" : "印付け")} {aOnly} 件（数式のセルは除く）";
    }

    private async Task GoAsync()
    {
        if (_staleCheck?.Invoke() is { } stale) { FormKit.Warn(this, stale); return; }
        var o = Options();
        if (!o.OverwriteDiffs && !o.AddBOnly && o.AOnly == AOnlyAction.Keep) { FormKit.Warn(this, "反映する内容を1つ以上選んでください。"); return; }
        var name = $"{Path.GetFileNameWithoutExtension(_a.SourcePath)}_マージ_{DateTime.Now:yyyyMMdd_HHmm}.xlsx";
        var dest = FormKit.SaveAs(this, "Excel|*.xlsx", name, new[] { _a.SourcePath, _b.SourcePath }, Path.GetDirectoryName(_a.SourcePath));
        if (dest == null) return;
        _go.Enabled = false; UseWaitCursor = true;
        try
        {
            var report = await Task.Run(() => MergeWriter.Write(dest, _a, _b, _cfg, _result, o));
            if (IsDisposed) return;
            var msg = $"更新 {report.Updated} / 追加 {report.Added} / 削除 {report.Deleted} / 削除予定の印 {report.Marked}"
                + (report.SkippedFormula > 0 ? $"\n数式のセルのため上書きしなかったもの {report.SkippedFormula} 件（「変更一覧」シートに記録）" : "");
            MessageBox.Show(this, msg + "\n\n" + dest, "マージを出力しました");
            FormKit.OfferOpen(this, dest);
        }
        catch (Exception ex)
        {
            if (!IsDisposed) FormKit.Warn(this, ex.Message, "マージできませんでした");
        }
        finally { if (!IsDisposed) { UseWaitCursor = false; _go.Enabled = true; } }
    }
}
