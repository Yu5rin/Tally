using System.Security.Cryptography;
using System.Text;

namespace Tally.Core.Automation;

/// <summary>ジョブ単位のロック。プロセスをまたいで有効で、持っているプロセスが終了すれば自動で解放される。</summary>
public static class JobLock
{
    /// <summary>ロックを取れたら、その解放用のオブジェクトを返す。別のプロセスが持っていれば null。</summary>
    public static IDisposable? TryAcquire(FolderJobConfig cfg, string? lockDirectory = null)
    {
        var key = $"{cfg.Name}|{Path.GetFullPath(cfg.WatchFolder.Length == 0 ? "." : cfg.WatchFolder).TrimEnd('/', '\\')}".ToLowerInvariant();
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24];
        var path = Path.Combine(lockDirectory ?? Path.GetTempPath(), $"tally-job-{name}.lock");
        try
        {
            // 他のプロセスが同じファイルを開けないよう、共有なしで開く。閉じれば消える
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException) when (File.Exists(path)) { return null; }   // ロックファイルがあるのに開けない＝別のプロセスが処理中
        // 一時フォルダが無い・パスが長すぎる・空きがない等は「処理中」ではないので、そのまま例外にして利用者に知らせる
        catch (UnauthorizedAccessException) { return null; }
    }
}
