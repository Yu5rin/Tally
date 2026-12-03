using System.IO.Compression;
using System.Net;
using System.Text;
using Tally.Core.Update;
using Xunit;

namespace Tally.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tallyu").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string P(string n) => Path.Combine(_dir, n);

    private static string Release(string tag = "v0.2.0", string url = "https://github.com/Yu5rin/Tally/releases/download/v0.2.0/Tally-v0.2.0-win-x64.zip",
        string? digest = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", bool draft = false, string body = "") =>
        $$"""{"tag_name":"{{tag}}","draft":{{(draft ? "true" : "false")}},"prerelease":false,"body":"{{body}}","assets":[{"name":"Tally-{{tag}}-win-x64.zip","size":1000,"browser_download_url":"{{url}}"{{(digest == null ? "" : $",\"digest\":\"{digest}\"")}}}]}""";

    [Fact]
    public void 新しい版があれば情報を返し_同じ版や古い版は無視する()
    {
        var i = UpdateChecker.Parse(Release(), new Version(0, 1, 1))!;
        Assert.Equal(new Version(0, 2, 0), i.Version); Assert.Equal(new string('a', 64), i.Sha256);
        Assert.Null(UpdateChecker.Parse(Release(), new Version(0, 2, 0)));
        Assert.Null(UpdateChecker.Parse(Release(), new Version(1, 0, 0)));
        Assert.Null(UpdateChecker.Parse(Release(draft: true), new Version(0, 1, 0)));
    }

    [Fact]
    public void SHA256は本文の表からも読め_無ければ案内しない()
    {
        var sha = new string('b', 64);
        Assert.Equal(sha, UpdateChecker.Parse(Release(digest: null, body: "| a | 1 MB | " + sha + " |"), new Version(0, 1, 0))!.Sha256);
        Assert.Null(UpdateChecker.Parse(Release(digest: null, body: "なし"), new Version(0, 1, 0)));
    }

    [Fact]
    public void 配布元がGitHub以外やhttpなら拒否する()
    {
        Assert.Null(UpdateChecker.Parse(Release(url: "https://evil.example.com/a-win-x64.zip"), new Version(0, 1, 0)));
        Assert.Null(UpdateChecker.Parse(Release(url: "http://github.com/a-win-x64.zip"), new Version(0, 1, 0)));
    }

    [Fact]
    public void バージョン表記のゆらぎを読める()
    {
        Assert.True(UpdateChecker.TryParseVersion("v1.2.3", out var v)); Assert.Equal(new Version(1, 2, 3), v);
        Assert.True(UpdateChecker.TryParseVersion("1.2.3-beta+4", out v)); Assert.Equal(new Version(1, 2, 3), v);
        Assert.False(UpdateChecker.TryParseVersion("最新", out _));
    }

    private sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> f) : HttpMessageHandler
    {
        public List<string> Requests { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) { Requests.Add(r.RequestUri!.ToString()); return Task.FromResult(f(r)); }
    }

    [Fact]
    public async Task 確認は最新リリースの1回だけ問い合わせ_失敗しても例外にしない()
    {
        var ok = new Fake(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Release()) });
        Assert.NotNull(await UpdateChecker.CheckAsync(new HttpClient(ok), new Version(0, 1, 0)));
        Assert.Equal(new[] { "https://api.github.com/repos/Yu5rin/Tally/releases/latest" }, ok.Requests);
        Assert.Null(await UpdateChecker.CheckAsync(new HttpClient(new Fake(_ => new HttpResponseMessage(HttpStatusCode.NotFound))), new Version(0, 1, 0)));
        Assert.Null(await UpdateChecker.CheckAsync(new HttpClient(new Fake(_ => throw new HttpRequestException("offline"))), new Version(0, 1, 0)));
        Assert.Null(await UpdateChecker.CheckAsync(new HttpClient(new Fake(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("壊れたJSON") })), new Version(0, 1, 0)));
    }

    private string MakeZip(string name, params (string Path, string Text)[] files)
    {
        var z = P(name);
        using var za = ZipFile.Open(z, ZipArchiveMode.Create);
        foreach (var (p, t) in files) { using var w = new StreamWriter(za.CreateEntry(p).Open(), new UTF8Encoding(false)); w.Write(t); }
        return z;
    }

    [Fact]
    public async Task ダウンロードして検証し_改ざんは検出する()
    {
        var zip = MakeZip("src.zip", ("Tally.exe", "new"));
        var bytes = File.ReadAllBytes(zip);
        var info = new UpdateInfo(new Version(0, 2), "v0.2.0", "", "x-win-x64.zip", "https://github.com/Yu5rin/Tally/releases/download/v0.2.0/x-win-x64.zip", bytes.Length, UpdateInstaller.Sha256(zip));
        var http = new HttpClient(new Fake(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }));
        await UpdateInstaller.DownloadAsync(http, info, P("dl/u.zip"));
        Assert.True(UpdateInstaller.Verify(P("dl/u.zip"), info.Sha256));
        Assert.False(UpdateInstaller.Verify(P("dl/u.zip"), new string('0', 64)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateInstaller.DownloadAsync(http, info with { DownloadUrl = "https://evil.example.com/a.zip" }, P("dl/x.zip")));
    }

    [Fact]
    public void 展開は実行ファイルの有無を確かめ_フォルダ外への書き込みを拒否する()
    {
        UpdateInstaller.Stage(MakeZip("ok.zip", ("Tally.exe", "x"), ("cli/tally-cli.exe", "y")), P("st"));
        Assert.True(File.Exists(P("st/Tally.exe")) && File.Exists(P("st/cli/tally-cli.exe")));
        Assert.Throws<InvalidDataException>(() => UpdateInstaller.Stage(MakeZip("no.zip", ("readme.txt", "x")), P("st2")));
        Assert.Throws<InvalidDataException>(() => UpdateInstaller.Stage(MakeZip("evil.zip", ("Tally.exe", "x"), ("../evil.txt", "z")), P("st3")));
        Assert.False(File.Exists(P("evil.txt")));
    }

    [Fact]
    public void 差し替えスクリプトは終了待ち_バックアップ_復元_再起動を含み_引用符を逃がす()
    {
        var s = UpdateInstaller.BuildApplyScript(1234, @"C:\tmp\st", @"C:\Users\O'Brien\Tally");
        Assert.Contains("Wait-Process -Id 1234", s);
        Assert.Contains(@"'C:\Users\O''Brien\Tally'", s);
        Assert.Contains(".update-backup", s);
        Assert.Contains("Start-Process", s);
        Assert.DoesNotContain("presets", s);   // 利用者のデータは触らない（zipに含まれるものだけ上書き）
    }

    [Fact]
    public void 差し替えスクリプトは_常駐やCLIの終了も待ち_結果をファイルに書き_常駐を再開できる()
    {
        var s = UpdateInstaller.BuildApplyScript(1234, @"C:\tmp\st", @"C:\T", restartTray: true);
        Assert.Contains("Get-Process -Name 'Tally','tally-cli'", s);   // 掴んでいるプロセスの終了を待つ
        Assert.Contains(UpdateInstaller.ResultFileName, s);
        Assert.Contains("Finish $false", s); Assert.Contains("Finish $true", s);
        Assert.Contains("-ArgumentList '/tray'", s);
        Assert.DoesNotContain("-ArgumentList '/tray'", UpdateInstaller.BuildApplyScript(1234, @"C:\tmp\st", @"C:\T"));
        // 失敗（待ち切れず中止・差し替えに失敗して復元）のどちらでも、常駐を再開する
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(s, @"Relaunch(;|\r?\n)").Count);
    }

    [Fact]
    public void 設定は保存読込でき_壊れていれば既定値に戻る()
    {
        Assert.True(new AppSettings().CheckUpdatesOnStartup);
        new AppSettings { CheckUpdatesOnStartup = false, SkippedVersion = "0.2.0" }.Save(P("s.json"));
        var s = AppSettings.Load(P("s.json")); Assert.False(s.CheckUpdatesOnStartup); Assert.Equal("0.2.0", s.SkippedVersion);
        File.WriteAllText(P("bad.json"), "{{{"); Assert.True(AppSettings.Load(P("bad.json")).CheckUpdatesOnStartup);
        Assert.True(AppSettings.Load(P("none.json")).CheckUpdatesOnStartup);
    }
}
