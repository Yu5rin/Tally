using Tally.Core.Automation;
using Xunit;

namespace Tally.Tests;

/// <summary>自動実行画面の表示（待ちの組・最終実行・スケジュールの時刻）の元になる部品。</summary>
public sealed class AutomationStatusTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallya").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }
    private string P(string n) => Path.GetFullPath(Path.Combine(_dir, n));
    private string Log => P("jobs/tally-log.tsv");
    private static readonly DateTime T0 = new(2026, 12, 3, 9, 0, 0);

    private FolderJobConfig Job(params string[] keys)
    {
        Directory.CreateDirectory(P("in")); Directory.CreateDirectory(P("jobs"));
        foreach (var k in keys) { File.WriteAllText(P($"in/A_{k}.xlsx"), "x"); File.WriteAllText(P($"in/B_{k}.xlsx"), "x"); }
        return new FolderJobConfig { Name = "状況" + Guid.NewGuid().ToString("N"), WatchFolder = P("in"), PresetName = "なし", OutputFolder = P("out"), ProcessedFolder = P("done") };
    }

    [Fact]
    public void 見込みは_そろった組を数え_何も書き換えない()
    {
        var c = Job("1", "2");
        File.WriteAllText(P("in/A_3.xlsx"), "x");   // Bが無い組は数えない
        var before = Directory.GetFiles(P("in")).Length;
        var p = FolderJobRunner.Preview(c, Log, T0);
        Assert.Equal(2, p.Ready); Assert.Equal(0, p.Waiting); Assert.Equal(new[] { "1", "2" }, p.Keys);
        Assert.Equal(before, Directory.GetFiles(P("in")).Length);
        Assert.False(File.Exists(Log)); Assert.False(Directory.Exists(P("done")));
    }

    [Fact]
    public void 見込みは_エラーで待っている組と次の再試行時刻を出す()
    {
        var c = Job("1");
        FolderJobRunner.ProcessOnce(c, P("presets"), Log, T0);   // プリセットが無くエラーになり、再試行待ちに入る
        var p = FolderJobRunner.Preview(c, Log, T0.AddSeconds(30));
        Assert.Equal(0, p.Ready); Assert.Equal(1, p.Waiting); Assert.Equal(T0.AddMinutes(1), p.NextTry);
        var later = FolderJobRunner.Preview(c, Log, T0.AddMinutes(2));   // 待ち時間が過ぎれば、また処理される組
        Assert.Equal(1, later.Ready); Assert.Equal(0, later.Waiting);
    }

    [Fact]
    public void 見込みは_監視フォルダが無いときそれと分かる()
    {
        var c = new FolderJobConfig { Name = "x", WatchFolder = P("none") };
        Assert.True(FolderJobRunner.Preview(c, Log, T0).FolderMissing);
    }

    [Fact]
    public void 最終実行は_ジョブごとに新しい行を取り_古いログも読む()
    {
        Directory.CreateDirectory(P("jobs"));
        File.WriteAllLines(Log + ".1", new[] { "2026-12-01 09:00:00\t月次\t一致\ta\tb\t", "2026-12-01 10:00:00\t日次\tエラー\ta\tb\tx" });
        File.WriteAllLines(Log, new[] { "2026-12-02 09:00:00\t月次\t差異あり\ta\tb\t相違2件" });
        var m = RunLog.LastByJob(Log);
        Assert.Equal("差異あり", m["月次"].Status); Assert.Equal(new DateTime(2026, 12, 2, 9, 0, 0), m["月次"].At);
        Assert.Equal("エラー", m["日次"].Status);
        Assert.Empty(RunLog.LastByJob(P("jobs/none.tsv")));
    }

    [Theory]
    [InlineData("<Triggers><CalendarTrigger><StartBoundary>2026-12-03T07:00:00</StartBoundary><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger></Triggers>", "毎日 07:00")]
    [InlineData("<StartBoundary>2026-12-03T18:30:00+09:00</StartBoundary><ScheduleByWeek><DaysOfWeek><Monday /><Tuesday /><Wednesday /><Thursday /><Friday /></DaysOfWeek></ScheduleByWeek>", "平日 18:30")]
    [InlineData("<StartBoundary>2026-12-03T06:05:00</StartBoundary><ScheduleByWeek><DaysOfWeek><Monday /><Saturday /></DaysOfWeek></ScheduleByWeek>", "毎週 06:05")]
    [InlineData("<StartBoundary>2026-12-03T06:05:00</StartBoundary>", "06:05")]
    public void スケジュールの時刻と頻度は_XMLから読める(string xml, string expected) => Assert.Equal(expected, Scheduling.DescribeXml(xml));

    [Fact]
    public void UTC表記のスケジュールは_この_PC_の時刻に直す()
    {
        var expected = new DateTimeOffset(2026, 12, 3, 22, 0, 0, TimeSpan.Zero).ToLocalTime().ToString("HH:mm");
        Assert.Equal("毎日 " + expected, Scheduling.DescribeXml("<StartBoundary>2026-12-03T22:00:00Z</StartBoundary><ScheduleByDay />"));
    }

    [Fact]
    public void スケジュールのXMLが読めなければ_nullを返す() => Assert.Null(Scheduling.DescribeXml("<Task />"));
}
