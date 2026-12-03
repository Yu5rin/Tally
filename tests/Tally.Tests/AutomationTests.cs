using Tally.Core.Automation;
using Xunit;

namespace Tally.Tests;

public sealed class AutomationTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallya").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string P(string n) => Path.Combine(_dir, n);

    private FolderJobConfig Job(string name = "月次") => new()
    {
        Name = name, WatchFolder = P("in"), PresetName = "月次", OutputFolder = P("out"), ProcessedFolder = P("done"),
    };

    private static JobResult R(int exit, int diff = 0, int a = 0, int b = 0, int rev = 0, string path = "x.xlsx") => new(exit, path, 0, diff, a, b, rev, "");
    private static FolderJobEntry E(JobResult r) => new("k", "a", "b", r);

    [Fact]
    public void 旧形式のジョブJSONは_新しい項目が既定値で読める()
    {
        File.WriteAllText(P("old.json"), "{\"Name\":\"月次\",\"WatchFolder\":\"C:\\\\in\",\"PresetName\":\"月次\",\"OutputFolder\":\"C:\\\\out\"}");
        var c = FolderJobConfig.Load(P("old.json"));
        Assert.True(c.Enabled); Assert.Equal(NotifyMode.Always, c.Notify); Assert.Equal(0, c.WarnAtCount);
        c.Notify = NotifyMode.OnlyIssues; c.Save(P("new.json"));
        Assert.Contains("OnlyIssues", File.ReadAllText(P("new.json")));
        Assert.Equal(NotifyMode.OnlyIssues, FolderJobConfig.Load(P("new.json")).Notify);
    }

    [Fact]
    public void 登録簿は保存_一覧_名前変更_削除_有効無効ができる()
    {
        var reg = new JobRegistry(P("jobs"));
        reg.Save(Job("月次"), null);
        reg.Save(Job("週次"), null);
        Assert.Equal(2, reg.List().Jobs.Count);
        reg.Save(Job("月次改"), "月次");   // 名前変更で古いファイルが残らない
        Assert.Equal(new[] { "月次改", "週次" }, reg.List().Jobs.Select(j => j.Config.Name).OrderBy(x => x).ToArray());
        reg.SetEnabled("週次", false);
        Assert.False(reg.List().Jobs.Single(j => j.Config.Name == "週次").Config.Enabled);
        reg.Delete("週次");
        Assert.Single(reg.List().Jobs);
        Assert.Throws<InvalidOperationException>(() => reg.Save(Job("月次改"), null));   // 同名の上書きは拒否
    }

    [Fact]
    public void 壊れたジョブ設定は_一覧のエラーに出て_他のジョブは読める()
    {
        var reg = new JobRegistry(P("jobs"));
        reg.Save(Job("月次"), null);
        File.WriteAllText(Path.Combine(P("jobs"), "壊れ.json"), "{ not json");
        var (jobs, errors) = reg.List();
        Assert.Single(jobs); Assert.Single(errors);
    }

    [Fact]
    public void 検証は_出力フォルダが監視パターンに一致する輪や不備を拒否する()
    {
        Assert.Empty(JobRegistry.Validate(Job()));
        var c = Job(); c.PatternA = "A.xlsx";
        Assert.NotEmpty(JobRegistry.Validate(c));          // * が無い
        c = Job(); c.ProcessedFolder = c.WatchFolder;
        Assert.NotEmpty(JobRegistry.Validate(c));          // 処理済み=監視フォルダ
        c = Job(); c.OutputFolder = c.WatchFolder; c.PatternA = "*.xlsx";
        Assert.NotEmpty(JobRegistry.Validate(c));          // 結果が入力として拾われる輪
        c = Job(); c.Name = " ";
        Assert.NotEmpty(JobRegistry.Validate(c));
    }

    [Fact]
    public void 同じジョブは同時に処理できない_ロックは解放後に取り直せる()
    {
        var c = Job();
        var g1 = JobLock.TryAcquire(c);
        Assert.NotNull(g1);
        Assert.Null(JobLock.TryAcquire(c));
        Assert.Throws<JobBusyException>(() => FolderJobRunner.ProcessOnce(c, P("presets"), P("l.tsv")));
        g1!.Dispose();
        var g2 = JobLock.TryAcquire(c);
        Assert.NotNull(g2); g2!.Dispose();
    }

    [Fact]
    public void ログは新しい順に読め_壊れた行と書き込み中でも読める()
    {
        File.WriteAllText(P("l.tsv"), "2026-12-01 09:00:00\t月次\t一致\ta1\tb1\t全件一致\r\nゴミ行\r\n2026-12-02 09:00:00\t月次\t差異あり\ta2\tb2\t相違3\r\n");
        using var hold = new FileStream(P("l.tsv"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        var log = RunLog.Read(P("l.tsv"));
        Assert.Equal(2, log.Count);
        Assert.Equal("差異あり", log[0].Status);
        Assert.Empty(RunLog.Read(P("無い.tsv")));
        Assert.Single(RunLog.Read(P("l.tsv"), 1));
    }

    [Fact]
    public void 通知の判定_条件ごと()
    {
        var c = Job();
        JobCycleResult Res(params JobResult[] rs) => new(c, rs.Select(E).ToList(), null);
        Assert.Equal("全件一致", JobCycle.Decide(Res(R(0)))!.Text);
        c.Notify = NotifyMode.OnlyIssues;
        Assert.Null(JobCycle.Decide(Res(R(0))));
        var n = JobCycle.Decide(Res(R(1, diff: 3, a: 1)))!;
        Assert.Equal("相違3件、Aのみ1件", n.Text); Assert.Equal(NotificationLevel.Info, n.Level); Assert.Equal("x.xlsx", n.OpenPath);
        c.WarnAtCount = 4;
        Assert.Equal(NotificationLevel.Warning, JobCycle.Decide(Res(R(1, diff: 3, a: 1)))!.Level);
        Assert.Equal(NotificationLevel.Error, JobCycle.Decide(Res(R(2)))!.Level);
        Assert.Null(JobCycle.Decide(Res()));   // 処理した組が無い
        c.Notify = NotifyMode.Never;
        Assert.Null(JobCycle.Decide(Res(R(2))));
        c.Notify = NotifyMode.Always;
        Assert.Equal(NotificationLevel.Error, JobCycle.Decide(new JobCycleResult(c, Array.Empty<FolderJobEntry>(), "プリセットが無い"))!.Level);
        Assert.Null(JobCycle.Decide(new JobCycleResult(c, Array.Empty<FolderJobEntry>(), null, Busy: true)));
    }

    [Fact]
    public void スケジュール引数は_決まった形で作られ_不正は拒否する()
    {
        var a = Scheduling.CreateArgs("月次", @"C:\T\cli\tally-cli.exe", @"C:\T\jobs\月次.json", @"C:\T\presets", "7:05", ScheduleFrequency.Weekdays);
        Assert.Equal(new[] { "/Create", "/F", "/TN", @"Tally\月次", "/SC", "WEEKLY", "/D", "MON,TUE,WED,THU,FRI", "/ST", "07:05", "/TR" }, a.Take(11).ToArray());
        Assert.Equal("\"C:\\T\\cli\\tally-cli.exe\" /job \"C:\\T\\jobs\\月次.json\" /presets \"C:\\T\\presets\"", a[11]);
        Assert.Contains("DAILY", Scheduling.CreateArgs("a", "c", "j", "p", "23:59", ScheduleFrequency.Daily));
        Assert.Throws<FormatException>(() => Scheduling.CreateArgs("a", "c", "j", "p", "24:00", ScheduleFrequency.Daily));
        Assert.Throws<FormatException>(() => Scheduling.CreateArgs("a", "c", "j", "p", "abc", ScheduleFrequency.Daily));
        Assert.Throws<ArgumentException>(() => Scheduling.CreateArgs("a", "c\"x", "j", "p", "07:00", ScheduleFrequency.Daily));
        Assert.Throws<ArgumentException>(() => Scheduling.CreateArgs("a", new string('c', 300), "j", "p", "07:00", ScheduleFrequency.Daily));
        Assert.Equal(@"Tally\a_b_c", Scheduling.TaskName("a/b:c"));
        Assert.Equal(new[] { "/Delete", "/F", "/TN", @"Tally\月次" }, Scheduling.DeleteArgs("月次"));
        Assert.Equal("\"C:\\T\\Tally.exe\" /tray", AutoStart.Command(@"C:\T\Tally.exe"));
    }

    [Fact]
    public void 壊れたジョブ設定は_常駐の周期でエラーとして返る()
    {
        var reg = new JobRegistry(P("jobs"));
        reg.Save(Job("月次"), null);
        File.WriteAllText(Path.Combine(P("jobs"), "b.json"), "{bad");
        var res = JobCycle.RunOnce(reg, P("presets"));
        Assert.Contains(res, r => r.Error != null && r.Job.Name == "b.json");
        Assert.Equal(NotificationLevel.Error, JobCycle.Decide(res.First(r => r.Error != null && r.Job.Name == "b.json"))!.Level);
    }

    [Fact]
    public void 一時フォルダが使えないときは_処理中ではなくエラーにする()
    {
        // 一時フォルダの環境変数は OS で違う（Windows は TMP/TEMP、Linux は TMPDIR）ので、すべて差し替える
        var names = new[] { "TMP", "TEMP", "TMPDIR" };
        var old = names.ToDictionary(n => n, Environment.GetEnvironmentVariable);
        try
        {
            foreach (var n in names) Environment.SetEnvironmentVariable(n, P("存在しない"));
            Assert.ThrowsAny<IOException>(() => JobLock.TryAcquire(Job()));
        }
        finally { foreach (var n in names) Environment.SetEnvironmentVariable(n, old[n]); }
    }

    [Fact]
    public void 末尾が円記号のパスも_引用符を壊さずに渡す()
    {
        var a = Scheduling.CreateArgs("a", @"C:\T\cli.exe", @"C:\T\j.json", @"D:\", "07:00", ScheduleFrequency.Daily);
        Assert.EndsWith("/presets \"D:\\\\\"", a[^1]);
    }

    [Fact]
    public void 共有ログへの追記は_BOMを1回だけ付け_開いたままでも追記できる()
    {
        SharedFile.AppendLine(P("s.tsv"), "1行目");
        using var hold = new FileStream(P("s.tsv"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        SharedFile.AppendLine(P("s.tsv"), "2行目");
        Assert.Equal(new[] { "1行目", "2行目" }, SharedFile.ReadAllLines(P("s.tsv")).Select(x => x.TrimStart('\uFEFF')).ToArray());
        var bytes = File.ReadAllBytes(P("s.tsv"));
        Assert.Equal(1, Enumerable.Range(0, bytes.Length - 2).Count(i => bytes[i] == 0xEF && bytes[i + 1] == 0xBB && bytes[i + 2] == 0xBF));
    }
}
