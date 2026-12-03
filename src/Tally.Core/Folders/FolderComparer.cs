using System.Security.Cryptography;
using ClosedXML.Excel;

namespace Tally.Core.Folders;

public enum FolderVerdict { Same, Changed, AOnly, BOnly }

public sealed record FolderEntry(string RelativePath, FolderVerdict Verdict, long? SizeA, long? SizeB, DateTime? ModifiedA, DateTime? ModifiedB);

/// <summary>2つのフォルダをファイル単位で比べる。内容はSHA-256で判定し、元ファイルは読み取りのみ。</summary>
public static class FolderComparer
{
    public static List<FolderEntry> Compare(string folderA, string folderB, bool recursive = true)
    {
        if (!Directory.Exists(folderA)) throw new DirectoryNotFoundException("Aのフォルダがありません: " + folderA);
        if (!Directory.Exists(folderB)) throw new DirectoryNotFoundException("Bのフォルダがありません: " + folderB);
        var opt = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var a = Index(folderA, opt); var b = Index(folderB, opt);
        var keys = a.Keys.Union(b.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(k => k, StringComparer.OrdinalIgnoreCase);
        var list = new List<FolderEntry>();
        foreach (var k in keys)
        {
            var ha = a.TryGetValue(k, out var fa); var hb = b.TryGetValue(k, out var fb);
            var v = ha && hb ? (fa!.Length == fb!.Length && Hash(fa.FullName) == Hash(fb.FullName) ? FolderVerdict.Same : FolderVerdict.Changed)
                  : ha ? FolderVerdict.AOnly : FolderVerdict.BOnly;
            list.Add(new FolderEntry(k, v, fa?.Length, fb?.Length, fa?.LastWriteTime, fb?.LastWriteTime));
        }
        return list;
    }

    private static Dictionary<string, FileInfo> Index(string root, SearchOption opt) =>
        Directory.GetFiles(root, "*", opt).Select(f => new FileInfo(f))
            .ToDictionary(f => Path.GetRelativePath(root, f.FullName).Replace('\\', '/'), StringComparer.OrdinalIgnoreCase);

    private static string Hash(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    public static string Label(FolderVerdict v) => v switch
    {
        FolderVerdict.Same => "同一", FolderVerdict.Changed => "内容が違う", FolderVerdict.AOnly => "Aのみ", _ => "Bのみ",
    };

    public static void Export(string path, string folderA, string folderB, IReadOnlyList<FolderEntry> entries)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("フォルダ比較");
        ws.Cell(1, 1).Value = "A: " + folderA; ws.Cell(2, 1).Value = "B: " + folderB;
        var h = new[] { "ファイル", "判定", "Aサイズ", "Bサイズ", "A更新日時", "B更新日時" };
        for (var i = 0; i < h.Length; i++) { var c = ws.Cell(4, i + 1); c.Value = h[i]; c.Style.Font.Bold = true; }
        var r = 5;
        foreach (var e in entries)
        {
            ws.Cell(r, 1).Value = e.RelativePath; ws.Cell(r, 2).Value = Label(e.Verdict);
            if (e.SizeA is { } sa) ws.Cell(r, 3).Value = sa; if (e.SizeB is { } sb) ws.Cell(r, 4).Value = sb;
            if (e.ModifiedA is { } ma) ws.Cell(r, 5).Value = ma; if (e.ModifiedB is { } mb) ws.Cell(r, 6).Value = mb;
            if (e.Verdict != FolderVerdict.Same) ws.Range(r, 1, r, 6).Style.Fill.BackgroundColor = e.Verdict == FolderVerdict.Changed ? XLColor.FromHtml("#FFF2CC") : XLColor.FromHtml("#FCE4D6");
            r++;
        }
        ws.Columns().AdjustToContents();
        wb.SaveAs(path);
    }
}
