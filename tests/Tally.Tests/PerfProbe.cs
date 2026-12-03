using System.Diagnostics;
using ClosedXML.Excel;
using Tally.Core.Matching;
using Tally.Core.Output;
using Tally.Core.Reading;
using Xunit;
using Xunit.Abstractions;
using LoadOptions = Tally.Core.Models.LoadOptions;

namespace Tally.Tests;

public sealed class PerfProbe(ITestOutputHelper o)
{
    /// <summary>性能の手動計測（10万行×20列）。通常のテストでは実行しない。外すには Skip を消す。</summary>
    [Fact(Skip = "手動計測用")]
    public void Probe()
    {
        var dir = Directory.CreateTempSubdirectory("perf").FullName;
        const int N = 100_000, C = 20;
        var rnd = new Random(1);
        foreach (var f in new[] { "a", "b" })
        {
            using var w = new StreamWriter(Path.Combine(dir, f + ".csv"));
            w.WriteLine(string.Join(",", Enumerable.Range(0, C).Select(i => "col" + i)));
            for (var r = 0; r < N; r++)
                w.WriteLine(string.Join(",", Enumerable.Range(0, C).Select(c => c == 0 ? $"K{r:D7}" : (f == "b" && r % 50 == 0 && c == 3 ? "999" : $"v{r % 977}_{c}"))));
        }
        var sw = Stopwatch.StartNew();
        var (a, b) = TableLoader.LoadPair(Path.Combine(dir, "a.csv"), new LoadOptions(), Path.Combine(dir, "b.csv"), new LoadOptions());
        o.WriteLine($"load csv: {sw.ElapsedMilliseconds} ms"); sw.Restart();
        var cfg = new MatchConfig(); cfg.KeyColsA.Add(0); cfg.KeyColsB.Add(0);
        for (var c = 1; c < C; c++) cfg.Pairs.Add(new ColumnPair { ColA = c, ColB = c, Name = "col" + c, Method = CompareMethod.Text });
        var res = TableMatcher.Match(a, b, cfg);
        o.WriteLine($"match: {sw.ElapsedMilliseconds} ms  diff={res.Count(Verdict.Diff)}"); sw.Restart();
        // xlsx の読み込み（ClosedXML で作成→ExcelDataReader で読む）
        using (var wb = new XLWorkbook()) { var ws = wb.AddWorksheet("S"); ws.Cell(1, 1).InsertData(new[] { a.Headers.ToArray() }); ws.Cell(2, 1).InsertData(a.Rows.Select(r => (object[])r.Cast<object>().ToArray()).ToList()); wb.SaveAs(Path.Combine(dir, "a.xlsx")); }
        sw.Restart();
        var ax = TableLoader.Load(Path.Combine(dir, "a.xlsx"), new LoadOptions());
        o.WriteLine($"load xlsx: {sw.ElapsedMilliseconds} ms rows={ax.Rows.Count}"); sw.Restart();
        ResultExporter.Export(Path.Combine(dir, "r.xlsx"), a, b, cfg, res, DateTime.Now);
        o.WriteLine($"export: {sw.ElapsedMilliseconds} ms");
    }
}
