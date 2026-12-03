using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tally.Core.Update;

public sealed record UpdateInfo(Version Version, string Tag, string Notes, string AssetName, string DownloadUrl, long Size, string Sha256);

/// <summary>
/// GitHub の最新リリースを1回だけ問い合わせて、新しい版があるか調べる。
/// 送るのは公開APIへのGETだけで、利用者の情報や使用データは送らない。
/// </summary>
public static class UpdateChecker
{
    public const string Repository = "Yu5rin/Tally";

    public static Uri LatestUrl(string repository = Repository) => new($"https://api.github.com/repos/{repository}/releases/latest");

    /// <summary>新しい版があれば返す。無ければ null。通信失敗は例外にせず null（起動を妨げない）。</summary>
    public static async Task<UpdateInfo?> CheckAsync(HttpClient http, Version current, string repository = Repository, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestUrl(repository));
            req.Headers.UserAgent.ParseAdd("Tally-UpdateCheck");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var res = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;
            return Parse(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false), current);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or OperationCanceledException) { return null; }
    }

    public static UpdateInfo? Parse(string json, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var pr) && pr.GetBoolean()) return null;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!TryParseVersion(tag, out var v) || v <= current) return null;

        var body = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            if (!name.EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase)) continue;
            var url = a.GetProperty("browser_download_url").GetString() ?? "";
            if (!IsTrustedUrl(url)) continue;
            var sha = "";
            if (a.TryGetProperty("digest", out var dg) && dg.GetString() is { } ds && ds.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) sha = ds[7..];
            if (sha.Length == 0) sha = Regex.Match(body, @"(?<![0-9a-fA-F])[0-9a-fA-F]{64}(?![0-9a-fA-F])").Value;
            if (sha.Length != 64) continue;   // 検証できない配布物は案内しない
            return new UpdateInfo(v, tag, body, name, url, a.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0, sha.ToLowerInvariant());
        }
        return null;
    }

    public static bool TryParseVersion(string text, out Version v)
    {
        var t = text.Trim().TrimStart('v', 'V');
        var cut = t.IndexOfAny(new[] { '-', '+' });
        if (cut >= 0) t = t[..cut];
        var ok = Version.TryParse(t, out var parsed);
        v = parsed ?? new Version(0, 0);
        return ok;
    }

    /// <summary>ダウンロード先はGitHubの配布元のhttpsだけ許可する。</summary>
    public static bool IsTrustedUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return false;
        var h = u.Host.ToLowerInvariant();
        return h == "github.com" || h.EndsWith(".githubusercontent.com") || h == "objects.githubusercontent.com";
    }
}
