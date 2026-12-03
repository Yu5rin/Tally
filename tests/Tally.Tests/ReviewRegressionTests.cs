using ClosedXML.Excel;
using Tally.Core.Automation;
using Tally.Core.Matching;
using Tally.Core.Output;
using Tally.Core.Presets;
using Tally.Core.Reading;
using Xunit;
using LoadOptions = Tally.Core.Models.LoadOptions;

namespace Tally.Tests;

public sealed class ReviewRegressionTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallyz").FullName;
    public void Dispose() { Directory.Delete(_dir, true); }
    private string P(string n) { return Path.Combine(_dir, n); }
    private void Book(string path, string id, string amount)
    {
        using var wb = new XLWorkbook(); var ws = wb.AddWorksheet("S");
        ws.Cell(1, 1).Value = "ID"; ws.Cell(1, 2).Value = "金額";
        ws.Cell(2, 1).Value = id; ws.Cell(2, 2).Value = amount;
        wb.SaveAs(path);
    }

    private MatchConfig Cfg(CompareMethod m)
    {
        var cfg = new MatchConfig(); cfg.KeyColsA.Add(0); cfg.KeyColsB.Add(0);
        cfg.Pairs.Add(new ColumnPair { ColA = 1, ColB = 1, Name = "金額", Method = m });
        return cfg;
    }

    [Fact]
    public void R1_処理済みフォルダ空だと毎回再処理()
    {
        Directory.CreateDirectory(P("in"));
        Book(P("a0.xlsx"), "A", "1");
        var a = TableLoader.Load(P("a0.xlsx"), new LoadOptions());
        new PresetStore(P("presets")).Save(Preset.FromConfig("月次", a, a, Cfg(CompareMethod.Number), new LoadOptions(), new LoadOptions()));
        var job = new FolderJobConfig { Name = "月次", WatchFolder = P("in"), PresetName = "月次", OutputFolder = P("out"), ProcessedFolder = "" };
        Book(P("in/A_1.xlsx"), "X", "1"); Book(P("in/B_1.xlsx"), "X", "2");
        Assert.Single(FolderJobRunner.ProcessOnce(job, P("presets"), P("l.tsv"), new DateTime(2026, 1, 1, 9, 0, 0)));
        Assert.Empty(FolderJobRunner.ProcessOnce(job, P("presets"), P("l.tsv"), new DateTime(2026, 1, 1, 9, 5, 0)));
    }

    [Fact]
    public void R2_マージ出力先がBの元ファイルでも拒否されない()
    {
        Book(P("a.xlsx"), "X", "1"); Book(P("b.xlsx"), "X", "2");
        var a = TableLoader.Load(P("a.xlsx")); var b = TableLoader.Load(P("b.xlsx")); var cfg = Cfg(CompareMethod.Number);
        var res = TableMatcher.Match(a, b, cfg);
        var before = File.ReadAllBytes(P("b.xlsx"));
        Exception? ex = null;
        try { MergeWriter.Write(P("b.xlsx"), a, b, cfg, res, new MergeOptions()); } catch (Exception e) { ex = e; }
        Assert.NotNull(ex);
        Assert.Equal(before, File.ReadAllBytes(P("b.xlsx")));
    }

    [Fact]
    public void R2b_書き戻し先が相手側の元ファイルでも拒否されない()
    {
        Book(P("a.xlsx"), "X", "1"); Book(P("b.xlsx"), "X", "2");
        var a = TableLoader.Load(P("a.xlsx")); var b = TableLoader.Load(P("b.xlsx")); var cfg = Cfg(CompareMethod.Number);
        var res = TableMatcher.Match(a, b, cfg);
        var before = File.ReadAllBytes(P("b.xlsx"));
        Exception? ex = null;
        try { ResultWriteBack.Write(P("b.xlsx"), a, true, res, cfg, b); } catch (Exception e) { ex = e; }
        Assert.NotNull(ex);
        Assert.Equal(before, File.ReadAllBytes(P("b.xlsx")));
    }

    [Fact]
    public void R3_文字列の値がマージで数値化される()
    {
        Book(P("a.xlsx"), "X", "1");
        File.WriteAllText(P("b.csv"), "ID,金額\nX,1\nY,1E5\n");
        var a = TableLoader.Load(P("a.xlsx")); var b = TableLoader.Load(P("b.csv")); var cfg = Cfg(CompareMethod.Text);
        var res = TableMatcher.Match(a, b, cfg);
        MergeWriter.Write(P("m.xlsx"), a, b, cfg, res, new MergeOptions { AddBOnly = true });
        using var wb = new XLWorkbook(P("m.xlsx"));
        Assert.Equal("1E5", wb.Worksheet("S").Cell(3, 2).GetFormattedString());
    }

    [Fact]
    public void 処理済みフォルダが監視フォルダと同じ設定は拒否する()
    {
        Directory.CreateDirectory(P("in"));
        var job = new FolderJobConfig { WatchFolder = P("in"), ProcessedFolder = P("in") + "/", PresetName = "x" };
        Assert.Throws<InvalidOperationException>(() => FolderJobRunner.ProcessOnce(job, P("presets"), P("l.tsv")));
    }

    [Fact]
    public void 文書マークアップの出力先が旧版の元ファイルでも拒否する()
    {
        TestFiles.Pptx(P("old.pptx"), ("売上", "100万円です", null));
        TestFiles.Pptx(P("new.pptx"), ("売上", "120万円です", null));
        var diff = Tally.Core.Documents.SlideDiffer.Compare(Tally.Core.Documents.DocumentReader.Read(P("old.pptx")), Tally.Core.Documents.DocumentReader.Read(P("new.pptx")));
        var before = File.ReadAllBytes(P("old.pptx"));
        Assert.Throws<InvalidOperationException>(() => Tally.Core.DocOutput.PptxMarkup.Write(P("new.pptx"), P("old.pptx"), diff));
        Assert.Equal(before, File.ReadAllBytes(P("old.pptx")));
    }
}
