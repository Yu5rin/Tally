using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tally.Core.Documents;

public enum BlockKind { Paragraph, TableCell, Header, Footer, Footnote, TextBox, SlideText, SlideTable, SlideNote, PdfLine }

/// <summary>位置とサイズ（スライドは1/100mm相当のEMUではなくpt換算、PDFはpt）。</summary>
public readonly record struct Box(double X, double Y, double W, double H);

/// <summary>文書から取り出した1つのテキスト単位（段落・表のセル・スライドの図形など）。</summary>
public sealed class TextBlock
{
    public int Index { get; init; }
    public BlockKind Kind { get; init; }
    public string Text { get; init; } = "";
    /// <summary>「本文 3段落目」「表1 行2 列3」「スライド2 図形『タイトル』」のような箇所表示。</summary>
    public string Location { get; init; } = "";
    /// <summary>ページ番号（1始まり、不明は0）。スライドはスライド番号。</summary>
    public int Page { get; init; }
    /// <summary>図形名・表番号など、まとまりの識別子。</summary>
    public string Group { get; init; } = "";
    public Box? Box { get; init; }
    /// <summary>OCR（文字認識）で得たテキスト。認識誤りがあり得るので、差異は人が確かめる。</summary>
    public bool IsOcr { get; init; }
    /// <summary>マークアップ出力で元の要素を特定するための参照（抽出した文書を開いている間だけ有効）。</summary>
    public object? Source { get; init; }
}

public sealed class DocumentContent
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public DateTime Modified { get; set; }
    public List<TextBlock> Blocks { get; } = new();
    /// <summary>読み込み時の注意（OCRが使えず比較できないページなど）。画面・レポートで利用者に見せる。</summary>
    public List<string> Warnings { get; } = new();
    /// <summary>pptxのみ。スライド単位の情報。</summary>
    public List<SlideInfo> Slides { get; } = new();
}

public sealed class ShapeInfo
{
    public string Name { get; init; } = "";
    public string Text { get; init; } = "";
    public Box? Box { get; init; }
    public bool IsTitle { get; init; }
    public object? Source { get; init; }
}

public sealed class SlideInfo
{
    public int Number { get; init; }
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    public string Notes { get; init; } = "";
    public List<ShapeInfo> Shapes { get; } = new();
    public object? Source { get; init; }
}

/// <summary>比較オプション（仕様書「文書比較：テキスト抽出と差分検出」）。</summary>
public sealed class DocCompareOptions
{
    public bool IgnoreWhitespace { get; set; } = true;
    public bool IgnoreWidth { get; set; } = true;
    public bool IgnorePunctuation { get; set; }
    public bool ExcludeHeaderFooter { get; set; }
    public bool IncludeTables { get; set; } = true;

    private static readonly Regex Punct = new(@"[、。，．,.・！？!?：:；;「」『』()（）\[\]【】]", RegexOptions.Compiled);

    /// <summary>比較用の文字列にする。</summary>
    public string Normalize(string s) => NormalizeWithMap(s).Text;

    /// <summary>
    /// 比較用の文字列と、各文字が元の文字列のどの位置に当たるかの対応を返す。
    /// 空白・句読点を無視する設定では該当の文字を取り除き、全角半角は1文字ずつ統一する。
    /// </summary>
    public (string Text, int[] Map) NormalizeWithMap(string s)
    {
        var sb = new StringBuilder(s.Length);
        var map = new List<int>(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c is '\r' or '\n') c = ' ';
            if (IgnoreWhitespace && char.IsWhiteSpace(c)) continue;
            if (IgnorePunctuation && Punct.IsMatch(c.ToString())) continue;
            var t = IgnoreWidth && !char.IsSurrogate(c) ? c.ToString().Normalize(NormalizationForm.FormKC) : c.ToString();
            foreach (var ch in t) { sb.Append(ch); map.Add(i); }
        }
        return (sb.ToString(), map.ToArray());
    }

    public bool Includes(TextBlock b)
    {
        if (ExcludeHeaderFooter && b.Kind is BlockKind.Header or BlockKind.Footer) return false;
        if (!IncludeTables && b.Kind is BlockKind.TableCell or BlockKind.SlideTable) return false;
        return true;
    }
}
