using Tally.Core.Automation;
using Xunit;

namespace Tally.Tests;

public sealed class RetryTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallyr").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }
    private string P(string n) => Path.GetFullPath(Path.Combine(_dir, n));

    /// <summary>プリセットが無いので、組を見つけるたびにエラーになるジョブ。名前は並列実行のロックと重ならないよう毎回変える。</summary>
    private FolderJobConfig ErrorJob()
    {
        Directory.CreateDirectory(P("in")); Directory.CreateDirectory(P("jobs"));
        File.WriteAllText(P("in/A_1.xlsx"), "x"); File.WriteAllText(P("in/B_1.xlsx"), "x");
        return new FolderJobConfig { Name = "再試行" + Guid.NewGuid().ToString("N"), WatchFolder = P("in"), PresetName = "なし", OutputFolder = P("out"), ProcessedFolder = P("done") };
    }

    private static readonly DateTime T0 = new(2026, 12, 3, 9, 0, 0);
    private string Log => P("jobs/tally-log.tsv");
    private int LogLines => File.Exists(Log) ? File.ReadAllLines(Log).Count(l => l.Length > 0) : 0;
    private List<FolderJobEntry> Run(FolderJobConfig c, DateTime t, bool bypass = false) => FolderJobRunner.ProcessOnce(c, P("presets"), Log, t, bypass);

    [Fact]
    public void エラーの組は_失敗が続くほど間隔を空けて再試行し_ログに積み続けない()
    {
        var c = ErrorJob();
        var first = Assert.Single(Run(c, T0));
        Assert.Equal(JobRunner.ExitError, first.Result.ExitCode);
        Assert.Contains("再試行", first.Result.Message);
        Assert.Equal(1, LogLines);
        Assert.True(File.Exists(P("in/A_1.xlsx")));   // エラーのときは入力を動かさない
        // 30 秒後の確認は見送る（ログも増えない）
        Assert.Empty(Run(c, T0.AddSeconds(30))); Assert.Equal(1, LogLines);
        // 1 分たったら再試行（次の待ちは 5 分）
        Assert.Single(Run(c, T0.AddMinutes(1))); Assert.Equal(2, LogLines);
        Assert.Empty(Run(c, T0.AddMinutes(1).AddMinutes(4))); Assert.Equal(2, LogLines);
        Assert.Single(Run(c, T0.AddMinutes(1).AddMinutes(5))); Assert.Equal(3, LogLines);
    }

    [Fact]
    public void 待ち時間は最後の間隔で頭打ちになる()
    {
        var c = ErrorJob();
        var t = T0;
        for (var i = 0; i < 8; i++) { Assert.Single(Run(c, t)); t += FolderJobRunner.RetryDelays[Math.Min(i + 1, FolderJobRunner.RetryDelays.Length) - 1]; }
        Assert.Empty(Run(c, t.AddMinutes(-1)));
        Assert.Equal(8, LogLines);
    }

    [Fact]
    public void 利用者の操作とファイルの更新は_待たずに再試行する()
    {
        var c = ErrorJob();
        Run(c, T0);
        Assert.Empty(Run(c, T0.AddSeconds(30)));
        Assert.Single(Run(c, T0.AddSeconds(30), bypass: true));   // 画面の「今すぐ実行」
        Assert.Empty(Run(c, T0.AddSeconds(40)));
        File.WriteAllText(P("in/A_1.xlsx"), "直したファイル");     // ファイルが変われば、署名が変わる
        Assert.Single(Run(c, T0.AddSeconds(41)));
    }

    [Fact]
    public void 直った組は_エラー状態から消え_ほかのジョブの状態には触れない()
    {
        var c = ErrorJob();
        Run(c, T0);
        var errPath = FolderJobRunner.ErrorStatePath(Log, c.Name);
        Assert.True(File.Exists(errPath));
        var other = ErrorJob(); other.WatchFolder = P("in");   // 別のジョブ（別の状態ファイル）
        Assert.NotEqual(errPath, FolderJobRunner.ErrorStatePath(Log, other.Name));
        // 組が無くなったら（利用者が取り除いた）、次の処理で状態を片づける
        File.Delete(P("in/A_1.xlsx"));
        Run(c, T0.AddMinutes(2));
        Assert.False(File.Exists(errPath));
    }

    [Fact]
    public void 壊れたエラー状態の行は読み飛ばして処理を続ける()
    {
        var c = ErrorJob();
        Directory.CreateDirectory(P("jobs"));
        File.WriteAllText(FolderJobRunner.ErrorStatePath(Log, c.Name), "x\ty\tz\nだけ\n\t\t\n");
        Assert.Single(Run(c, T0));
    }

    [Fact]
    public void 実行ログは大きくなったら_dot1へ移し_画面は両方を読む_処理済みの記録は移さない()
    {
        Directory.CreateDirectory(P("jobs"));
        SharedFile.AppendLine(Log, "2026-12-01 09:00:00\tジョブ\t一致\tA\tB\t古い");
        SharedFile.RotateIfLarge(Log, 10);
        Assert.False(File.Exists(Log)); Assert.True(File.Exists(Log + ".1"));
        SharedFile.AppendLine(Log, "2026-12-02 09:00:00\tジョブ\t一致\tA\tB\t新しい");
        var read = RunLog.Read(Log, 10);
        Assert.Equal(new[] { "新しい", "古い" }, read.Select(r => r.Message).ToArray());   // 新しい順
        // 小さいうちは移さない・移し先が既にあっても、最新の「.1」に置き換える（新しいログは失わない）
        SharedFile.RotateIfLarge(Log, 1_000_000); Assert.True(File.Exists(Log));
        SharedFile.RotateIfLarge(Log, 10);
        Assert.Equal("新しい", RunLog.Read(Log, 10).Single().Message);
        // 処理済みの記録は、ログと別に持ち、移し替えない
        var processed = Log + ".processed";
        SharedFile.AppendLine(processed, new string('x', 100));
        FolderJobRunner.ProcessOnce(ErrorJob(), P("presets"), Log, T0);
        Assert.True(File.Exists(processed)); Assert.Single(SharedFile.ReadAllLines(processed));
    }

    [Fact]
    public void 登録では別のジョブになる名前でも_状態ファイルは重ならない()
    {
        // JobRegistry は続いた不正文字を1つの「_」にまとめるため、「a//b」と「a__b」は別のジョブとして保存できる
        Assert.NotEqual(FolderJobRunner.ErrorStatePath(Log, "a//b"), FolderJobRunner.ErrorStatePath(Log, "a__b"));
        Assert.Equal(FolderJobRunner.ErrorStatePath(Log, "月次"), FolderJobRunner.ErrorStatePath(Log, "月次"));
    }

    [Fact]
    public void 待ち時間で見送った組の数を返す()
    {
        var c = ErrorJob();
        FolderJobRunner.ProcessOnce(c, P("presets"), Log, T0, false, out var w0);
        Assert.Equal(0, w0);
        FolderJobRunner.ProcessOnce(c, P("presets"), Log, T0.AddSeconds(30), false, out var w1);
        Assert.Equal(1, w1);
        FolderJobRunner.ProcessOnce(c, P("presets"), Log, T0.AddSeconds(31), true, out var w2);   // 利用者の操作は待たない
        Assert.Equal(0, w2);
    }

    [Fact]
    public void 監視フォルダが一時的に見えなくても_待っている組の状態は消えない()
    {
        var c = ErrorJob();
        for (var i = 0; i < 3; i++) Run(c, T0.AddMinutes(i * 10));   // 待ちが 30 分の段階まで進める
        var moved = P("in-moved"); Directory.Move(P("in"), moved);
        Assert.Empty(Run(c, T0.AddMinutes(31)));                     // 監視フォルダが見えない回
        Directory.Move(moved, P("in"));
        Assert.Empty(Run(c, T0.AddMinutes(32)));                     // 戻ったあとも、まだ待ち時間の中
        Assert.Equal(3, LogLines);
    }

    [Fact]
    public void 他が掴んでいて組から外れた回でも_入力が変わっていなければ待ち状態は残る()
    {
        var c = ErrorJob();
        for (var i = 0; i < 3; i++) Run(c, T0.AddMinutes(i * 10));
        using (new FileStream(P("in/A_1.xlsx"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Empty(Run(c, T0.AddMinutes(31)));                 // 使用中のファイルは組にならない
        Assert.Empty(Run(c, T0.AddMinutes(32)));                     // 解放後も、まだ待ち時間の中（状態が消えて即再試行になっていない）
        Assert.Equal(3, LogLines);
    }
}
