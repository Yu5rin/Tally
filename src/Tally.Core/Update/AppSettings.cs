using System.Text;
using System.Text.Json;

namespace Tally.Core.Update;

/// <summary>アプリの設定（実行ファイルの隣の settings.json）。通信は更新確認のみで、ここでオフにできる。</summary>
public sealed class AppSettings
{
    public bool CheckUpdatesOnStartup { get; set; } = true;
    /// <summary>「この版は通知しない」を選んだ版。これより新しい版が出たときだけ再び通知する。</summary>
    public string SkippedVersion { get; set; } = "";

    /// <summary>照合を実行するたびに、結果を履歴（history フォルダのSQLite）へ保存する。</summary>
    public bool SaveHistory { get; set; } = true;
    /// <summary>履歴を残す日数。これより古い履歴は起動時に削除する（0 なら削除しない）。</summary>
    public int HistoryRetentionDays { get; set; } = 90;

    public static AppSettings Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path, Encoding.UTF8)) ?? new() : new(); }
        catch { return new(); }   // 壊れていても起動できるよう既定値に戻す
    }

    public void Save(string path)
    {
        try { File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8); }
        catch { /* 書き込めない場所（読み取り専用の配布先など）では保存しない */ }
    }
}
