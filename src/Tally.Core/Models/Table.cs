namespace Tally.Core.Models;

/// <summary>読み込んだ表。ヘッダーと行（すべて文字列）を保持する。元ファイルは変更しない。</summary>
public sealed class Table
{
    public Table(string name, IReadOnlyList<string> headers, IReadOnlyList<string[]> rows)
    {
        Name = name;
        Headers = headers;
        Rows = rows;
    }

    public string Name { get; }
    /// <summary>読み込み元のパス（集計表などの派生表では空）。</summary>
    public string SourcePath { get; init; } = "";
    /// <summary>読み込んだシート名（CSVは空）。</summary>
    public string SheetName { get; init; } = "";
    /// <summary>見出し行の位置（1始まり）。</summary>
    public int HeaderRowNumber { get; init; } = 1;
    /// <summary>各データ行の元ファイル上の行番号（1始まり）。派生表では空。</summary>
    public IReadOnlyList<int> SourceRowNumbers { get; init; } = Array.Empty<int>();
    public IReadOnlyList<string> Headers { get; }
    public IReadOnlyList<string[]> Rows { get; }

    public int IndexOf(string header) => IndexOfHeader(header);

    private int IndexOfHeader(string header)
    {
        for (var i = 0; i < Headers.Count; i++)
            if (Headers[i] == header) return i;
        return -1;
    }

    public string Cell(int row, int col)
    {
        var r = Rows[row];
        return col >= 0 && col < r.Length ? r[col] : "";
    }
}

/// <summary>読み込み設定。</summary>
public sealed class LoadOptions
{
    /// <summary>シート名（Excelのみ）。未指定なら先頭シート。</summary>
    public string? SheetName { get; set; }
    /// <summary>見出し行の位置（1始まり）。</summary>
    public int HeaderRow { get; set; } = 1;
    /// <summary>読み込む最終行（1始まり、0=最後まで）。合計行の除外に使う。</summary>
    public int LastRow { get; set; }
    /// <summary>区切り文字。nullなら自動判定。</summary>
    public char? Delimiter { get; set; }
    /// <summary>文字コード名（"UTF-8" "shift_jis" "utf-16"）。nullなら自動判定。</summary>
    public string? EncodingName { get; set; }
}
