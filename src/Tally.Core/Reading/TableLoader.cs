using System.Globalization;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;
using ExcelDataReader;
using Tally.Core.Models;

namespace Tally.Core.Reading;

/// <summary>Excel・CSVを読み取り専用で読み込む。Excelで開いたままのファイルも共有読み取りで開く。</summary>
public static class TableLoader
{
    static TableLoader()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static Table Load(string path, LoadOptions? options = null)
    {
        options ??= new LoadOptions();
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var sheet = "";
        List<string[]> rows;
        switch (ext)
        {
            case ".xlsx" or ".xlsm" or ".xls":
                rows = ReadExcel(path, options, out var names);
                sheet = options.SheetName ?? names.FirstOrDefault() ?? "";
                break;
            case ".csv" or ".tsv" or ".txt":
                rows = ReadCsv(path, options);
                break;
            default:
                throw new NotSupportedException($"未対応の形式です: {ext}");
        }
        var t = BuildTable(Path.GetFileName(path), rows, options);
        return new Table(t.Name, t.Headers, t.Rows)
        {
            SourcePath = path, SheetName = sheet, HeaderRowNumber = Math.Max(1, options.HeaderRow),
            SourceRowNumbers = t.SourceRowNumbers,
        };
    }

    /// <summary>AとBを並列に読み込む（10万行規模のxlsxで待ち時間をほぼ半分にする）。</summary>
    public static (Table A, Table B) LoadPair(string pathA, LoadOptions? optA, string pathB, LoadOptions? optB)
    {
        var ta = Task.Run(() => Load(pathA, optA));
        var tb = Task.Run(() => Load(pathB, optB));
        try { Task.WaitAll(ta, tb); }
        catch (AggregateException ex) { throw ex.InnerExceptions[0]; }
        return (ta.Result, tb.Result);
    }

    /// <summary>Excelのシート名一覧。</summary>
    public static IReadOnlyList<string> GetSheetNames(string path)
    {
        ReadExcel(path, new LoadOptions(), out var names, namesOnly: true);
        return names;
    }

    private static Table BuildTable(string name, List<string[]> rows, LoadOptions o)
    {
        var headerIdx = Math.Max(1, o.HeaderRow) - 1;
        if (headerIdx >= rows.Count)
            return new Table(name, Array.Empty<string>(), new List<string[]>());

        var width = rows.Skip(headerIdx).Max(r => r.Length);
        var headers = new string[width];
        var head = rows[headerIdx];
        var seen = new HashSet<string>();
        for (var i = 0; i < width; i++)
        {
            var h = i < head.Length ? head[i].Trim() : "";
            if (h.Length == 0) h = $"列{i + 1}";
            var unique = h;
            for (var n = 2; !seen.Add(unique); n++) unique = $"{h}({n})";
            headers[i] = unique;
        }

        var last = o.LastRow > 0 ? Math.Min(o.LastRow, rows.Count) : rows.Count;
        var body = new List<string[]>();
        var numbers = new List<int>();
        for (var i = headerIdx + 1; i < last; i++)
        {
            var r = rows[i];
            if (r.All(string.IsNullOrWhiteSpace)) continue;   // 完全な空行は読み飛ばす
            numbers.Add(i + 1);
            var padded = new string[width];
            for (var c = 0; c < width; c++) padded[c] = c < r.Length ? r[c] : "";
            body.Add(padded);
        }
        return new Table(name, headers, body) { SourceRowNumbers = numbers };
    }

    private static List<string[]> ReadExcel(string path, LoadOptions o, out List<string> sheetNames, bool namesOnly = false)
    {
        sheetNames = new List<string>();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = ExcelReaderFactory.CreateReader(fs);
        var result = new List<string[]>();
        var found = false;
        do
        {
            sheetNames.Add(reader.Name);
            if (found || namesOnly) continue;   // シート名だけ欲しいときは、行を読まない（大きなファイルで待たせない）
            if (o.SheetName != null && reader.Name != o.SheetName) continue;
            found = true;
            while (reader.Read())
            {
                var row = new string[reader.FieldCount];
                for (var c = 0; c < row.Length; c++) row[c] = CellToString(reader.GetValue(c));
                result.Add(row);
            }
            ExpandMerged(result, reader.MergeCells);
        } while (reader.NextResult());

        if (o.SheetName != null && !found)
            throw new InvalidOperationException($"シートが見つかりません: {o.SheetName}");
        return result;
    }

    /// <summary>結合セルは左上の値を結合範囲全体に展開する。</summary>
    private static void ExpandMerged(List<string[]> rows, CellRange[]? merged)
    {
        if (merged == null) return;
        foreach (var m in merged)
        {
            if (m.FromRow >= rows.Count || m.FromColumn >= rows[m.FromRow].Length) continue;
            var v = rows[m.FromRow][m.FromColumn];
            for (var r = m.FromRow; r <= m.ToRow && r < rows.Count; r++)
                for (var c = m.FromColumn; c <= m.ToColumn && c < rows[r].Length; c++)
                    rows[r][c] = v;
        }
    }

    internal static string CellToString(object? v) => v switch
    {
        null => "",
        string s => s,
        DateTime d => d.TimeOfDay == TimeSpan.Zero ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                                                   : d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        double d => FormatDouble(d),
        bool b => b ? "TRUE" : "FALSE",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? "",
    };

    private static string FormatDouble(double d)
    {
        if (d == Math.Floor(d) && Math.Abs(d) < 1e15) return ((long)d).ToString(CultureInfo.InvariantCulture);
        return d.ToString("0.###############", CultureInfo.InvariantCulture);
    }

    // ---- CSV ----

    private static List<string[]> ReadCsv(string path, LoadOptions o)
    {
        byte[] bytes;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var ms = new MemoryStream())
        {
            fs.CopyTo(ms);
            bytes = ms.ToArray();
        }
        var enc = o.EncodingName != null ? Encoding.GetEncoding(o.EncodingName) : DetectEncoding(bytes);
        var text = enc.GetString(bytes).TrimStart('﻿');
        var delimiter = o.Delimiter ?? DetectDelimiter(text, Path.GetExtension(path));

        var cfg = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = false,
            Delimiter = delimiter.ToString(),
            BadDataFound = null,
            MissingFieldFound = null,
            DetectColumnCountChanges = false,
            IgnoreBlankLines = false,   // 空行を詰めると見出し行・最終行の位置がExcelとずれる
        };
        var rows = new List<string[]>();
        using var sr = new StringReader(text);
        using var csv = new CsvReader(sr, cfg);
        while (csv.Read())
        {
            var n = csv.Parser.Count;
            var row = new string[n];
            for (var i = 0; i < n; i++) row[i] = csv.GetField(i) ?? "";
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>BOM → 厳密UTF-8 → Shift_JIS の順で文字コードを判定する。</summary>
    public static Encoding DetectEncoding(byte[] b)
    {
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return new UTF8Encoding(false);
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode;
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode;
        try
        {
            new UTF8Encoding(false, true).GetString(b);
            return new UTF8Encoding(false);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(932);
        }
    }

    public static char DetectDelimiter(string text, string ext)
    {
        if (ext.Equals(".tsv", StringComparison.OrdinalIgnoreCase)) return '\t';
        // 先頭行の区切り文字数を基準に、各行の列数が揃っている候補を選ぶ（金額のカンマ等で誤判定しない）
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).Take(20).ToArray();
        if (lines.Length == 0) return ',';
        var best = ',';
        var bestScore = 0;
        foreach (var d in new[] { ',', '\t', ';' })
        {
            var head = lines[0].Count(ch => ch == d);
            if (head == 0) continue;
            var score = lines.Count(l => l.Count(ch => ch == d) == head);
            if (score > bestScore) { best = d; bestScore = score; }
        }
        return best;
    }
}
