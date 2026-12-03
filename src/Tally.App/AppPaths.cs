using Tally.Core.Automation;

namespace Tally.App;

/// <summary>実行ファイルの隣に置くフォルダ・ファイルの場所（プリセット・ジョブ・設定・履歴）。</summary>
internal static class AppPaths
{
    public static string Base => AppContext.BaseDirectory.TrimEnd('\\', '/');
    public static string Presets => Path.Combine(Base, "presets");
    public static string Jobs => Path.Combine(Base, "jobs");
    /// <summary>配布 zip では、コマンドライン版は cli フォルダに入っている。</summary>
    public static string Cli => Path.Combine(Base, "cli", "tally-cli.exe");
    public static string Exe => Application.ExecutablePath;
    public static JobRegistry Registry() => new(Jobs);
}
