using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace Tally.Core.Documents;

/// <summary>文書形式ごとのテキスト抽出。読み込みは読み取り専用で、元ファイルは変更しない。</summary>
public static class DocumentReader
{
    public static DocumentContent Read(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".txt" or ".md" => ReadText(path),
            ".docx" => DocxExtractor.Read(path),
            ".pptx" => PptxExtractor.Read(path),
            ".pdf" => PdfExtractor.Read(path, Ocr),
            ".doc" or ".ppt" => ReadLegacy(path, ext),
            _ => throw new NotSupportedException($"未対応の形式です: {ext}"),
        };
    }

    /// <summary>スキャンPDFの文字認識。未設定（null）なら、文字の無いページは警告を付けて読み飛ばす。</summary>
    public static IPdfOcr? Ocr { get; set; }

    /// <summary>旧形式（.doc/.ppt）を変換するもの。既定は Word／PowerPoint（COM）。テストでは差し替える。</summary>
    public static IOfficeConverter Converter { get; set; } = new ComOfficeConverter();

    /// <summary>.doc/.ppt を一時フォルダで .docx/.pptx に変換して読む。元ファイルは読み取りのみで、一時ファイルは必ず消す。</summary>
    private static DocumentContent ReadLegacy(string path, string ext)
    {
        var tmp = Directory.CreateTempSubdirectory("tally-conv").FullName;
        try
        {
            var dest = Path.Combine(tmp, Path.GetFileNameWithoutExtension(path) + (ext == ".doc" ? ".docx" : ".pptx"));
            Converter.Convert(path, dest);
            var d = ext == ".doc" ? DocxExtractor.Read(dest) : PptxExtractor.Read(dest);
            d.Name = Path.GetFileName(path); d.Path = path; d.Modified = File.GetLastWriteTime(path);
            return d;
        }
        finally { try { Directory.Delete(tmp, true); } catch { /* 一時ファイルの削除失敗は無視 */ } }
    }

    internal static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static DocumentContent ReadText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var enc = Reading.TableLoader.DetectEncoding(bytes);
        var doc = new DocumentContent { Name = Path.GetFileName(path), Path = path, Modified = File.GetLastWriteTime(path) };
        var n = 0;
        foreach (var line in enc.GetString(bytes).TrimStart('﻿').Split('\n'))
        {
            var t = line.TrimEnd('\r');
            n++;
            if (t.Trim().Length == 0) continue;   // 空行は比較対象にしない
            doc.Blocks.Add(new TextBlock { Index = doc.Blocks.Count, Kind = BlockKind.Paragraph, Text = t, Location = $"{n}行目", Page = 0 });
        }
        return doc;
    }
}

/// <summary>docx: 本文・表・ヘッダー・フッター・脚注・テキストボックスのテキストを抽出する。</summary>
public static class DocxExtractor
{
    public static DocumentContent Read(string path)
    {
        using var fs = DocumentReader.OpenShared(path);
        var ms = new MemoryStream();
        fs.CopyTo(ms);
        ms.Position = 0;
        using var wd = WordprocessingDocument.Open(ms, false);
        var doc = new DocumentContent { Name = Path.GetFileName(path), Path = path, Modified = File.GetLastWriteTime(path) };
        Extract(wd, doc, keepSource: false);
        return doc;
    }

    /// <summary>開いている文書から抽出する。keepSourceがtrueならSourceに要素を保持する（マークアップ用）。</summary>
    public static void Extract(WordprocessingDocument wd, DocumentContent doc, bool keepSource)
    {
        var main = wd.MainDocumentPart ?? throw new InvalidDataException("本文がありません。");
        var body = main.Document?.Body ?? throw new InvalidDataException("本文がありません。");
        var paraNo = 0; var tableNo = 0;

        void Add(BlockKind kind, Paragraph p, string location, string group = "")
        {
            var text = ParagraphText(p);
            if (text.Trim().Length == 0) return;
            doc.Blocks.Add(new TextBlock
            {
                Index = doc.Blocks.Count, Kind = kind, Text = text, Location = location, Group = group,
                Source = keepSource ? p : null,
            });
        }

        void Walk(OpenXmlElement container)
        {
            foreach (var child in container.ChildElements)
            {
                switch (child)
                {
                    case Paragraph p:
                        paraNo++;
                        Add(BlockKind.Paragraph, p, $"本文 {paraNo}段落目");
                        foreach (var tb in TextBoxParagraphs(p)) Add(BlockKind.TextBox, tb, $"テキストボックス（本文 {paraNo}段落目付近）");
                        break;
                    case Table t:
                        tableNo++;
                        var tn = tableNo; var r = 0;
                        foreach (var row in t.Elements<TableRow>())
                        {
                            r++; var c = 0;
                            foreach (var cell in row.Elements<TableCell>())
                            {
                                c++;
                                foreach (var cp in cell.Elements<Paragraph>())
                                    Add(BlockKind.TableCell, cp, $"表{tn} 行{r} 列{c}", $"表{tn}");
                            }
                        }
                        break;
                    case SdtBlock sdt:
                        if (sdt.SdtContentBlock != null) Walk(sdt.SdtContentBlock);
                        break;
                }
            }
        }
        Walk(body);

        var n = 0;
        foreach (var hp in main.HeaderParts)
            foreach (var p in hp.Header.Descendants<Paragraph>()) { n++; Add(BlockKind.Header, p, $"ヘッダー {n}"); }
        n = 0;
        foreach (var fp in main.FooterParts)
            foreach (var p in fp.Footer.Descendants<Paragraph>()) { n++; Add(BlockKind.Footer, p, $"フッター {n}"); }
        n = 0;
        if (main.FootnotesPart != null)
            foreach (var fn in main.FootnotesPart.Footnotes.Elements<Footnote>())
            {
                if (fn.Type?.Value is { } ft && (ft == FootnoteEndnoteValues.Separator || ft == FootnoteEndnoteValues.ContinuationSeparator)) continue;
                n++;
                foreach (var p in fn.Descendants<Paragraph>()) Add(BlockKind.Footnote, p, $"脚注 {n}");
            }
    }

    /// <summary>段落のテキスト。テキストボックス内・削除済みの文字・互換用の代替表示は含めない。</summary>
    public static string ParagraphText(Paragraph p)
    {
        var sb = new StringBuilder();
        foreach (var el in p.Descendants())
        {
            if (InTextBoxOrFallback(el, p)) continue;
            switch (el)
            {
                case Text t when t.Ancestors<DeletedRun>().Count() == 0: sb.Append(t.Text); break;
                case TabChar: sb.Append('\t'); break;
                case Break br when br.Type == null || br.Type.Value == BreakValues.TextWrapping: sb.Append('\n'); break;
            }
        }
        return sb.ToString();
    }

    private static bool InTextBoxOrFallback(OpenXmlElement el, Paragraph root)
    {
        for (var a = el.Parent; a != null && a != root; a = a.Parent)
            if (a is TextBoxContent or AlternateContentFallback) return true;
        return false;
    }

    private static IEnumerable<Paragraph> TextBoxParagraphs(Paragraph p) =>
        p.Descendants<TextBoxContent>()
         .Where(tb => !tb.Ancestors<AlternateContentFallback>().Any())
         .SelectMany(tb => tb.Descendants<Paragraph>());
}
