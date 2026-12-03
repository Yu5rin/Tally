using ClosedXML.Excel;
using Tally.Core.Automation;
using Tally.Core.Matching;
using Tally.Core.Presets;
using Tally.Core.Reading;
using Xunit;
using LoadOptions = Tally.Core.Models.LoadOptions;

namespace Tally.Tests;

public sealed class FolderJobTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallyf").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string P(string n) => Path.Combine(_dir, n);

    private void Book(string path, params (string Id, int Amount)[] rows)
    {
        using var wb = new XLWorkbook(); var ws = wb.AddWorksheet("S");
        ws.Cell(1, 1).Value = "ID"; ws.Cell(1, 2).Value = "金額";
        for (var i = 0; i < rows.Length; i++) { ws.Cell(i + 2, 1).Value = rows[i].Id; ws.Cell(i + 2, 2).Value = rows[i].Amount; }
        wb.SaveAs(path);
    }

    private FolderJobConfig Setup()
    {
        Directory.CreateDirectory(P("in"));
        Book(P("a0.xlsx"), ("A", 1));
        var a = TableLoader.Load(P("a0.xlsx"), new LoadOptions());
        var cfg = new MatchConfig(); cfg.KeyColsA.Add(0); cfg.KeyColsB.Add(0);
        cfg.Pairs.Add(new ColumnPair { ColA = 1, ColB = 1, Name = "金額", Method = CompareMethod.Number });
        new PresetStore(P("presets")).Save(Preset.FromConfig("月次", a, a, cfg, new LoadOptions(), new LoadOptions()));
        return new FolderJobConfig { Name = "月次", WatchFolder = P("in"), PresetName = "月次", OutputFolder = P("out"), ProcessedFolder = P("done") };
    }

    [Fact]
    public void そろった組だけ処理し_結果出力_入力移動_ログ追記()
    {
        var cfg = Setup();
        Book(P("in/A_202611.xlsx"), ("X", 1)); Book(P("in/B_202611.xlsx"), ("X", 2));
        Book(P("in/A_202612.xlsx"), ("X", 1));   // Bが無い組は残す
        var r = FolderJobRunner.ProcessOnce(cfg, P("presets"), P("log/l.tsv"), new DateTime(2026, 12, 3, 9, 0, 0));
        var e = Assert.Single(r);
        Assert.Equal("202611", e.Key); Assert.Equal(1, e.Result.ExitCode);
        Assert.True(File.Exists(e.Result.OutputPath));
        Assert.True(File.Exists(P("done/A_202611.xlsx")) && File.Exists(P("done/B_202611.xlsx")));
        Assert.True(File.Exists(P("in/A_202612.xlsx")));
        var log = File.ReadAllText(P("log/l.tsv"));
        Assert.Contains("差異あり", log); Assert.Contains("A_202611.xlsx", log);
        Assert.Empty(FolderJobRunner.ProcessOnce(cfg, P("presets"), P("log/l.tsv")));   // 再実行しても二重処理しない
    }

    [Fact]
    public void エラー時は入力を動かさずログにエラーを残す()
    {
        var cfg = Setup(); cfg.PresetName = "存在しない";
        Book(P("in/A_1.xlsx"), ("X", 1)); Book(P("in/B_1.xlsx"), ("X", 1));
        var r = FolderJobRunner.ProcessOnce(cfg, P("presets"), P("l.tsv"));
        Assert.Equal(2, Assert.Single(r).Result.ExitCode);
        Assert.True(File.Exists(P("in/A_1.xlsx")));
        Assert.Contains("エラー", File.ReadAllText(P("l.tsv")));
    }

    [Fact]
    public void 書き込み中のファイルは対象にしない()
    {
        var cfg = Setup();
        Book(P("in/A_1.xlsx"), ("X", 1)); Book(P("in/B_1.xlsx"), ("X", 1));
        using var lockStream = new FileStream(P("in/B_1.xlsx"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Empty(FolderJobRunner.FindPairs(cfg));
    }

    [Fact]
    public void ジョブ設定をJSONで保存読込でき_CLIから実行できる()
    {
        var cfg = Setup(); cfg.Save(P("job.json"));
        Assert.Equal("月次", FolderJobConfig.Load(P("job.json")).PresetName);
        Book(P("in/A_1.xlsx"), ("X", 1)); Book(P("in/B_1.xlsx"), ("X", 1));
        var o = new StringWriter(); var e = new StringWriter();
        Assert.Equal(0, CliRunner.Run(new[] { "/job", P("job.json"), "/presets", P("presets") }, o, e, ""));
        Assert.Contains("一致1", o.ToString());
        Assert.True(File.Exists(P("tally-log.tsv")));
    }
}
