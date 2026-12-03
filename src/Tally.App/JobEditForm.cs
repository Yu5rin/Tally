using Tally.Core.Automation;
using Tally.Core.Presets;

namespace Tally.App;

/// <summary>フォルダ監視ジョブの追加・編集。保存の前に Core の検証を通す。</summary>
public sealed class JobEditForm : Form
{
    private readonly TextBox _name = new(), _watch = new(), _patA = new(), _patB = new(), _out = new(), _done = new();
    private readonly ComboBox _preset = new() { DropDownStyle = ComboBoxStyle.DropDown, Width = 240 };
    private readonly ComboBox _notify = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
    private readonly NumericUpDown _warn = new() { Minimum = 0, Maximum = 1000000, Width = 100 };
    private readonly CheckBox _enabled = new() { Text = "有効にする", Checked = true, AutoSize = true };
    private readonly Label _err = new() { AutoSize = true, ForeColor = Color.Firebrick, MaximumSize = new Size(640, 0) };
    private readonly string? _previousName;

    public FolderJobConfig? Result { get; private set; }

    public JobEditForm(FolderJobConfig? existing, bool lockName = false)
    {
        _previousName = existing?.Name;
        Text = existing == null ? "ジョブの追加" : "ジョブの編集";
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterParent;
        Width = 760; Height = 520;
        FormKit.SetIcon(this);

        try { _preset.Items.AddRange(new PresetStore(AppPaths.Presets).LoadAll().Select(x => (object)x.Name).ToArray()); } catch { /* 一覧が取れなくても手入力できる */ }
        _notify.Items.AddRange(new object[] { "毎回通知する", "差異・エラーのときだけ通知する", "通知しない" });
        foreach (var t in new[] { _watch, _out, _done }) FormKit.EnableDrop(t);

        var c = existing ?? new FolderJobConfig();
        if (lockName) { _name.ReadOnly = true; _name.BackColor = SystemColors.Control; }
        _name.Text = c.Name; _watch.Text = c.WatchFolder; _patA.Text = c.PatternA; _patB.Text = c.PatternB;
        _preset.Text = c.PresetName; _out.Text = c.OutputFolder; _done.Text = c.ProcessedFolder;
        _notify.SelectedIndex = (int)c.Notify; _warn.Value = Math.Max(0, c.WarnAtCount); _enabled.Checked = c.Enabled;

        var p = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(8) };
        p.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        p.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        void Row(string label, Control box, Control? extra = null)
        {
            p.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 8, 3) });
            if (box is TextBox) box.Dock = DockStyle.Fill;
            p.Controls.Add(box);
            p.Controls.Add(extra ?? new Label());
        }
        Row("ジョブ名", _name, lockName ? new Label { Text = "スケジュール登録中は変えられません", AutoSize = true, ForeColor = SystemColors.GrayText } : null);
        Row("監視フォルダ", _watch, FormKit.BrowseButton(_watch, "", true));
        Row("Aのファイル名", _patA);
        Row("Bのファイル名", _patB);
        Row("プリセット", _preset);
        Row("結果の出力先", _out, FormKit.BrowseButton(_out, "", true));
        Row("処理済みの移動先", _done, FormKit.BrowseButton(_done, "", true));
        Row("通知", _notify);
        Row("警告にする件数", _warn);
        Row("", _enabled);
        p.Controls.Add(new Label { Text = "ファイル名の「*」の部分が同じAとBを1組にします（例: A_*.xlsx と B_*.xlsx）。処理済みの移動先は、監視フォルダと別にしてください。警告にする件数は、相違・Aのみ・Bのみ・要確認の合計がこの件数以上のとき通知を「警告」にします（0 は使わない）。", AutoSize = true, MaximumSize = new Size(700, 0), ForeColor = SystemColors.GrayText }, 0, p.RowCount);
        p.SetColumnSpan(p.Controls[^1], 3);

        var ok = new Button { Text = "保存", DialogResult = DialogResult.None, AutoSize = true };
        var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, AutoSize = true };
        ok.Click += (_, _) => Save();
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        bar.Controls.AddRange(new Control[] { cancel, ok });
        _err.Dock = DockStyle.Bottom; _err.Padding = new Padding(8, 0, 8, 0);
        Controls.Add(p); Controls.Add(_err); Controls.Add(bar);
        AcceptButton = ok; CancelButton = cancel;
    }

    private void Save()
    {
        var cfg = new FolderJobConfig
        {
            Name = FormKit.Clean(_name.Text), WatchFolder = FormKit.Clean(_watch.Text), PatternA = FormKit.Clean(_patA.Text), PatternB = FormKit.Clean(_patB.Text),
            PresetName = _preset.Text.Trim(), OutputFolder = FormKit.Clean(_out.Text), ProcessedFolder = FormKit.Clean(_done.Text),
            Notify = (NotifyMode)Math.Max(0, _notify.SelectedIndex), WarnAtCount = (int)_warn.Value, Enabled = _enabled.Checked,
        };
        try
        {
            AppPaths.Registry().Save(cfg, _previousName);
            Result = cfg;
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) { _err.Text = ex.Message; }
    }
}
