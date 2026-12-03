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

    /// <summary>ファイルの中身の SHA-256（16進）。更新日時と大きさが同じまま書き換えられた（日時を保つコピー・同期ツールなど）場合も見分けるために使う。読めなければ null。</summary>
    public static string? ContentHash(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs));
        }
        catch (Exception) { return null; }
    }

    private const string Stale = "照合したあとに、A のファイルが変更されています。行の位置がずれるおそれがあるため、実行できません。もう一度照合してから実行してください。";

    /// <summary>照合した時点の記録と今を比べる。変わっていれば、その理由を返す（変わっていなければ null）。記録が無いときは確認できないので変更ありとみなす。
    /// hashAtMatch があるときは、更新日時・大きさが同じでも、中身を比べる（読めなければ変更ありとみなす）。</summary>
    public static string? StaleReason(string path, FileStamp? atMatch, string? hashAtMatch = null)
    {
        if (atMatch is null) return "照合したときのファイルの状態を確認できません。もう一度照合してから実行してください。";
        var now = Of(path);
        if (now is null) return "A のファイルが見つかりません。";
        if (now != atMatch) return Stale;
        if (hashAtMatch != null && ContentHash(path) != hashAtMatch) return Stale;
        return null;
    }
}
