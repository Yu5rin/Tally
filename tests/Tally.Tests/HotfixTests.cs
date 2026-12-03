using ClosedXML.Excel;
using Tally.Core.Automation;
using Tally.Core.Checking;
using Tally.Core.Matching;
using Tally.Core.Output;
using Tally.Core.Presets;
using Tally.Core.Reading;
using Xunit;
using LoadOptions = Tally.Core.Models.LoadOptions;

namespace Tally.Tests;

/// <summary>v0.6.1 で直した不具合の回帰テスト。</summary>
public sealed class HotfixTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallyh").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string P(string n) => Path.GetFullPath(Path.Combine(_dir, n));   // Windows でも区切りをそろえる

    [Fact]
    public void チェックルールは見出し名で保存され_列の並びが変わった表でも同じ列を検査する()
    {
        var h1 = new[] { "品番", "数量", "区分" };
        var rules = new List<CheckRule> { CheckRuleBuilder.Build(new CheckRuleSpec("length", "区分", "2"), h1) };
        CheckRuleBuilder.Save(P("r.json"), rules, h1);
        var h2 = new[] { "備考", "品番", "数量", "区分" };   // 翌月は列が1つ増えた
        var loaded = CheckRuleBuilder.Load(P("r.json"), h2);
        Assert.False(loaded.LegacyColumnNumbers);
        Assert.Equal(3, ((LengthRule)Assert.Single(loaded.Rules)).Column);   // 「区分」は4列目になっている
    }

    [Fact]
    public void ルールの列が表に無いときは_黙って別の列にせずエラーにする()
    {
        var h1 = new[] { "品番", "区分" };
        CheckRuleBuilder.Save(P("r.json"), new List<CheckRule> { CheckRuleBuilder.Build(new CheckRuleSpec("required", "区分", ""), h1) }, h1);
        var ex = Assert.Throws<FormatException>(() => CheckRuleBuilder.Load(P("r.json"), new[] { "品番", "数量" }));
        Assert.Contains("区分", ex.Message);
    }

    [Fact]
    public void 古い形式のルール_列番号_も読め_古い形式だと分かる()
    {
        File.WriteAllText(P("old.json"), "[{\"type\":\"length\",\"Column\":1,\"Length\":3}]");
        var r = CheckRuleBuilder.Load(P("old.json"), new[] { "a", "b" });
        Assert.True(r.LegacyColumnNumbers);
        Assert.Equal(1, ((LengthRule)Assert.Single(r.Rules)).Column);
    }

    [Fact]
    public void プリセットが無いときは日本語で探した場所を示し_フォルダを作らない()
    {
        var dir = P("無い/presets");
        var store = new PresetStore(dir);
        var ex = Assert.Throws<FileNotFoundException>(() => store.Load("月次"));
        Assert.Contains("月次", ex.Message); Assert.Contains(dir, ex.Message);
        Assert.False(Directory.Exists(dir));
        Assert.Empty(store.LoadAll());
    }

    [Fact]
    public void CLIの既定のプリセットは_画面と同じ親フォルダのpresetsを使う()
    {
        Directory.CreateDirectory(P("app/cli")); Directory.CreateDirectory(P("app/presets"));
        Assert.Equal(P("app/presets"), CliRunner.ResolvePresetsDir(P("app/cli")));
        Directory.CreateDirectory(P("単独"));
        Assert.Equal(P("単独/presets"), CliRunner.ResolvePresetsDir(P("単独")));   // 親に Tally.exe も presets も無ければ自分の隣
        Directory.CreateDirectory(P("app2/cli")); File.WriteAllText(P("app2/Tally.exe"), "");
        Assert.Equal(P("app2/presets"), CliRunner.ResolvePresetsDir(P("app2/cli")));
    }

    [Fact]
    public void 旧版が作った空のcli_presetsは採用せず_親のpresetsを使う()
    {
        Directory.CreateDirectory(P("app3/cli/presets")); Directory.CreateDirectory(P("app3/presets"));
        File.WriteAllText(P("app3/presets/m.json"), "{}");
        Assert.Equal(P("app3/presets"), CliRunner.ResolvePresetsDir(P("app3/cli")));
        File.WriteAllText(P("app3/cli/presets/own.json"), "{}");   // CLI 専用に置いたプリセットがあれば、そちらを使う
        Assert.Equal(P("app3/cli/presets"), CliRunner.ResolvePresetsDir(P("app3/cli")));
    }

    [Fact]
    public void 日付範囲ルールは_和暦や仏暦の環境でも西暦で保存して読み戻せる()
    {
        var old = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            var th = new System.Globalization.CultureInfo("th-TH");
            System.Globalization.CultureInfo.CurrentCulture = th;
            var headers = new[] { "日付" };
            var rule = CheckRuleBuilder.Build(new CheckRuleSpec("range", "日付", "2020/1/1~2030/12/31"), headers);
            var s = CheckRuleBuilder.Describe(rule, headers);
            Assert.Equal("2020/1/1~2030/12/31", s.Param);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = old; }
    }

    [Fact]
    public void 無効のジョブは_スケジュール実行_tally_cli_job_で見送られ_ファイルは動かない()
    {
        Directory.CreateDirectory(P("in")); File.WriteAllText(P("in/A_1.xlsx"), "x"); File.WriteAllText(P("in/B_1.xlsx"), "x");
        var cfg = new FolderJobConfig { Name = "月次", WatchFolder = P("in"), PresetName = "月次", OutputFolder = P("out"), ProcessedFolder = P("done"), Enabled = false };
        cfg.Save(P("job.json"));
        var o = new StringWriter(); var e = new StringWriter();
        Assert.Equal(0, CliRunner.Run(new[] { "/job", P("job.json") }, o, e, P("presets")));
        Assert.Contains("無効", o.ToString());
        Assert.True(File.Exists(P("in/A_1.xlsx"))); Assert.False(Directory.Exists(P("done")));
    }

    [Fact]
    public void 別のプロセスが処理中の見送りは_失敗_終了コード2_にしない()
    {
        Directory.CreateDirectory(P("in"));
        var cfg = new FolderJobConfig { Name = "月次", WatchFolder = P("in"), PresetName = "月次", OutputFolder = P("out"), ProcessedFolder = P("done") };
        cfg.Save(P("job.json"));
        using var hold = JobLock.TryAcquire(cfg);
        var o = new StringWriter(); var e = new StringWriter();
        Assert.Equal(0, CliRunner.Run(new[] { "/job", P("job.json") }, o, e, P("presets")));
        Assert.Contains("見送り", o.ToString()); Assert.Equal("", e.ToString());
    }

    [Fact]
    public void 要確認シートの行番号は_元ファイルの行と合う()
    {
        void Book(string path, params string[] keys)
        {
            using var wb = new XLWorkbook(); var ws = wb.AddWorksheet("S");
            ws.Cell(1, 1).Value = "題名"; ws.Cell(3, 1).Value = "ID"; ws.Cell(3, 2).Value = "値";   // 見出しは3行目
            var r = 4;
            foreach (var k in keys) { ws.Cell(r, 1).Value = k; ws.Cell(r, 2).Value = 1; r++; if (k == "空") r++; }
            wb.SaveAs(path);
        }
        Book(P("a.xlsx"), "X", "X", "Y");   // X が重複（要確認）
        Book(P("b.xlsx"), "X", "Y");
        var opt = new LoadOptions { HeaderRow = 3 };
        var (a, b) = TableLoader.LoadPair(P("a.xlsx"), opt, P("b.xlsx"), opt);
        var cfg = new MatchConfig(); cfg.KeyColsA.Add(0); cfg.KeyColsB.Add(0);
        cfg.Pairs.Add(new ColumnPair { ColA = 1, ColB = 1, Name = "値" });
        var res = TableMatcher.Match(a, b, cfg);
        ResultExporter.Export(P("out.xlsx"), a, b, cfg, res, DateTime.Now);
        using var wo = new XLWorkbook(P("out.xlsx"));
        var ws = wo.Worksheet("要確認");
        Assert.Equal("X", ws.Cell(2, 1).GetString());
        Assert.Equal(4, ws.Cell(2, 3).GetValue<int>());   // A の X は 4 行目と 5 行目（重複の先頭）
    }

    [Fact]
    public void ファイルの変更確認は_更新があれば理由を返し_変わらなければnull()
    {
        File.WriteAllText(P("a.xlsx"), "1");
        var stamp = FileStamp.Of(P("a.xlsx"));
        Assert.Null(FileStamp.StaleReason(P("a.xlsx"), stamp));
        File.WriteAllText(P("a.xlsx"), "12");   // 大きさが変わる
        Assert.NotNull(FileStamp.StaleReason(P("a.xlsx"), stamp));
        Assert.NotNull(FileStamp.StaleReason(P("a.xlsx"), null));        // 記録が無いときは通さない
        Assert.NotNull(FileStamp.StaleReason(P("無い.xlsx"), stamp));
    }
}
