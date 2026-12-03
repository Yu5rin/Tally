using Tally.Core.Formulas;

namespace Tally.App;

/// <summary>数式比較：Excel同士で、値だけでなく数式そのものの違いを洗い出す。</summary>
public sealed class FormulaCompareForm : Form
{
    private readonly TextBox _pathOld = new();
    private readonly TextBox _pathNew = new();
    private readonly Button _run = new() { Text = "比較を実行", AutoSize = true };
    private readonly Button _export = new() { Text = "一覧をExcelに出力", AutoSize = true, Enabled = false };
    private readonly Button _colored = new() { Text = "新版のコピーに色付け", AutoSize = true, Enabled = false };
    private readonly Label _summary = new() { AutoSize = true, Text = "旧版と新版のExcelを選んでください（.xlsx / .xlsm）" };
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        MultiSelect = false, VirtualMode = true, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells,
    };

    private List<FormulaDiff> _diffs = new();
    private string _old = "", _new = "";

    public FormulaCompareForm()
    {
        Text = "Tally - 数式比較";
        Width = 1100; Height = 650;
        FormKit.SetIcon(this); FormKit.RememberPlacement(this, "数式比較");
        FormKit.EnableDrop(_pathOld); FormKit.EnableDrop(_pathNew);
        const string filter = "Excel|*.xlsx;*.xlsm|すべて|*.*";

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        bar.Controls.AddRange(new Control[] { _run, _export, _colored, _summary });
        _summary.Margin = new Padding(12, 6, 0, 0);

        foreach (var h in new[] { "判定", "シート", "番地", "旧数式", "新数式", "旧値", "新値" }) _grid.Columns.Add(h, h);
        _grid.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _diffs.Count) return;
            var d = _diffs[e.RowIndex];
            e.Value = e.ColumnIndex switch
            {
                0 => FormulaComparer.KindLabel(d.Kind), 1 => d.Sheet, 2 => d.Address, 3 => d.OldFormula, 4 => d.NewFormula, 5 => d.OldValue, _ => d.NewValue,
            };
        };
        _grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _diffs.Count) return;
            // 数式が値で上書きされた疑いは目立たせる
            if (_diffs[e.RowIndex].Kind == FormulaDiffKind.FormulaToValue) e.CellStyle!.BackColor = Color.FromArgb(0xF8, 0xCB, 0xAD);
        };

        Controls.Add(_grid);
        Controls.Add(bar);
        Controls.Add(FormKit.PathPanel(("旧版", _pathOld, FormKit.BrowseButton(_pathOld, filter)), ("新版", _pathNew, FormKit.BrowseButton(_pathNew, filter))));

        _run.Click += async (_, _) => await RunAsync();
        _export.Click += (_, _) => Export(colored: false);
        _colored.Click += (_, _) => Export(colored: true);
    }

    private async Task RunAsync()
    {
        var o = FormKit.Clean(_pathOld.Text); var n = FormKit.Clean(_pathNew.Text);
        _run.Enabled = false; UseWaitCursor = true; _summary.Text = "比較中…";
        try
        {
            var list = await Task.Run(() => FormulaComparer.Compare(o, n));
            if (IsDisposed) return;
            _diffs = list; _old = o; _new = n;
            _grid.RowCount = 0; _grid.RowCount = list.Count; _grid.Invalidate();
            _export.Enabled = _colored.Enabled = list.Count > 0;
            _summary.Text = list.Count == 0 ? "数式・値の違いは見つかりませんでした"
                : $"{list.Count} 件: " + string.Join(" / ", list.GroupBy(d => d.Kind).Select(g => $"{FormulaComparer.KindLabel(g.Key)} {g.Count()}"));
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            _diffs = new(); _grid.RowCount = 0; _export.Enabled = _colored.Enabled = false; _summary.Text = "比較できませんでした";
            FormKit.Warn(this, ex.Message, "比較できませんでした");
        }
        finally { if (!IsDisposed) { UseWaitCursor = false; _run.Enabled = true; } }
    }

    private void Export(bool colored)
    {
        var name = colored ? $"数式比較_{Path.GetFileNameWithoutExtension(_new)}_{DateTime.Now:yyyyMMdd_HHmm}.xlsx" : $"数式比較_{DateTime.Now:yyyyMMdd_HHmm}.xlsx";
        var dest = FormKit.SaveAs(this, "Excel|*.xlsx", name, new[] { _old, _new }, Path.GetDirectoryName(_new));
        if (dest == null) return;
        try
        {
            if (colored) FormulaComparer.WriteColored(_new, dest, _diffs); else FormulaComparer.Export(dest, _diffs);
            FormKit.OfferOpen(this, dest);
        }
        catch (Exception ex) { FormKit.Warn(this, ex.Message, "出力できませんでした"); }
    }
}
