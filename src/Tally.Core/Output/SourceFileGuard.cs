namespace Tally.Core.Output;

/// <summary>ファイルの更新日時と大きさ。照合のあとにファイルが書き換えられていないかの確認に使う。</summary>
public readonly record struct FileStamp(DateTime LastWriteUtc, long Length)
{
    public static FileStamp? Of(string path)
    {
        try
        {
            var f = new FileInfo(path);
            return f.Exists ? new FileStamp(f.LastWriteTimeUtc, f.Length) : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>照合した時点の記録と今を比べる。変わっていれば、その理由を返す（変わっていなければ null）。記録が無いときは確認できないので変更ありとみなす。</summary>
    public static string? StaleReason(string path, FileStamp? atMatch)
    {
        if (atMatch is null) return "照合したときのファイルの状態を確認できません。もう一度照合してから実行してください。";
        var now = Of(path);
        if (now is null) return "A のファイルが見つかりません。";
        return now == atMatch ? null : "照合したあとに、A のファイルが変更されています。行の位置がずれるおそれがあるため、実行できません。もう一度照合してから実行してください。";
    }
}
