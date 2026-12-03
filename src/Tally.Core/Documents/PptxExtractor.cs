using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;
using C = DocumentFormat.OpenXml.Drawing.Charts;

namespace Tally.Core.Documents;

/// <summary>pptx: スライドごとに、テキストボックス・図形内の文字・表・グラフのタイトル・発表者ノートを抽出し、図形の位置とサイズも取得する。</summary>
public static class PptxExtractor
{
    private const double EmuPerPoint = 12700.0;

    public static DocumentContent Read(string path)
    {
        using var fs = DocumentReader.OpenShared(path);
        var ms = new MemoryStream();
        fs.CopyTo(ms);
        ms.Position = 0;
        using var pd = PresentationDocument.Open(ms, false);
        var doc = new DocumentContent { Name = Path.GetFileName(path), Path = path, Modified = File.GetLastWriteTime(path) };
        Extract(pd, doc, keepSource: false);
        return doc;
    }

    public static void Extract(PresentationDocument pd, DocumentContent doc, bool keepSource)
    {
        var pres = pd.PresentationPart ?? throw new InvalidDataException("プレゼンテーションがありません。");
        var ids = pres.Presentation.SlideIdList?.Elements<P.SlideId>().ToList() ?? new();
        var no = 0;
        foreach (var id in ids)
        {
            no++;
            if (pres.GetPartById(id.RelationshipId!) is not SlidePart sp) continue;
            var info = ReadSlide(sp, no, doc, keepSource);
            doc.Slides.Add(info);
        }
    }

    private static SlideInfo ReadSlide(SlidePart sp, int no, DocumentContent doc, bool keepSource)
    {
        var shapes = new List<ShapeInfo>();
        var tree = sp.Slide.CommonSlideData?.ShapeTree;
        if (tree != null) CollectShapes(tree, no, shapes, doc, keepSource, sp);

        var notes = new StringBuilder();
        var np = sp.NotesSlidePart;
        if (np != null)
            foreach (var s in np.NotesSlide.Descendants<P.Shape>())
            {
                var ph = s.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?.GetFirstChild<P.PlaceholderShape>();
                if (IsType(ph, P.PlaceholderValues.SlideImage, P.PlaceholderValues.SlideNumber, P.PlaceholderValues.Header, P.PlaceholderValues.Footer, P.PlaceholderValues.DateAndTime)) continue;
                var text = TextOf(s.TextBody);
                if (text.Trim().Length == 0) continue;
                if (notes.Length > 0) notes.Append('\n');
                notes.Append(text);
            }
        if (notes.Length > 0)
            doc.Blocks.Add(new TextBlock { Index = doc.Blocks.Count, Kind = BlockKind.SlideNote, Text = notes.ToString(), Location = $"スライド{no} 発表者ノート", Page = no, Group = "ノート" });

        var title = shapes.FirstOrDefault(s => s.IsTitle)?.Text ?? shapes.FirstOrDefault(s => s.Text.Trim().Length > 0)?.Text ?? "";
        var body = string.Join("\n", shapes.Where(s => !s.IsTitle).Select(s => s.Text).Where(t => t.Trim().Length > 0));
        var info = new SlideInfo { Number = no, Title = title, Body = body, Notes = notes.ToString(), Source = keepSource ? sp : null };
        info.Shapes.AddRange(shapes);
        return info;
    }

    private static void CollectShapes(OpenXmlElement parent, int no, List<ShapeInfo> shapes, DocumentContent doc, bool keepSource, SlidePart sp)
    {
        foreach (var child in parent.ChildElements)
        {
            switch (child)
            {
                case P.Shape s:
                {
                    var name = s.NonVisualShapeProperties?.NonVisualDrawingProperties?.Name?.Value ?? "図形";
                    var ph = s.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?.GetFirstChild<P.PlaceholderShape>();
                    var isTitle = IsType(ph, P.PlaceholderValues.Title, P.PlaceholderValues.CenteredTitle);
                    var skip = IsType(ph, P.PlaceholderValues.SlideNumber, P.PlaceholderValues.Footer, P.PlaceholderValues.DateAndTime);
                    var text = TextOf(s.TextBody);
                    var box = BoxOf(s.ShapeProperties?.Transform2D);
                    shapes.Add(new ShapeInfo { Name = name, Text = skip ? "" : text, Box = box, IsTitle = isTitle, Source = keepSource ? s : null });
                    if (!skip && text.Trim().Length > 0)
                        doc.Blocks.Add(new TextBlock
                        {
                            Index = doc.Blocks.Count, Kind = BlockKind.SlideText, Text = text, Page = no, Group = name,
                            Location = $"スライド{no} 図形「{name}」", Box = box, Source = keepSource ? s : null,
                        });
                    break;
                }
                case P.GroupShape g:
                    CollectShapes(g, no, shapes, doc, keepSource, sp);
                    break;
                case P.GraphicFrame gf:
                {
                    var name = gf.NonVisualGraphicFrameProperties?.NonVisualDrawingProperties?.Name?.Value ?? "表";
                    var box = BoxOf(gf.Transform);
                    var table = gf.Descendants<A.Table>().FirstOrDefault();
                    if (table != null)
                    {
                        var r = 0; var all = new StringBuilder();
                        foreach (var row in table.Elements<A.TableRow>())
                        {
                            r++; var c = 0;
                            foreach (var cell in row.Elements<A.TableCell>())
                            {
                                c++;
                                var text = TextOf(cell.TextBody);
                                if (text.Trim().Length == 0) continue;
                                all.Append(text).Append('\n');
                                doc.Blocks.Add(new TextBlock
                                {
                                    Index = doc.Blocks.Count, Kind = BlockKind.SlideTable, Text = text, Page = no, Group = name,
                                    Location = $"スライド{no} 表「{name}」行{r} 列{c}", Box = box, Source = keepSource ? gf : null,
                                });
                            }
                        }
                        shapes.Add(new ShapeInfo { Name = name, Text = all.ToString().TrimEnd(), Box = box, Source = keepSource ? gf : null });
                        break;
                    }
                    var chartRef = gf.Descendants<C.ChartReference>().FirstOrDefault();
                    if (chartRef?.Id?.Value is { } rid && sp.GetPartById(rid) is ChartPart cp)
                    {
                        var title = string.Concat(cp.ChartSpace.Descendants<C.Title>().Take(1).SelectMany(t => t.Descendants<A.Text>()).Select(t => t.Text));
                        shapes.Add(new ShapeInfo { Name = name, Text = title, Box = box, Source = keepSource ? gf : null });
                        if (title.Trim().Length > 0)
                            doc.Blocks.Add(new TextBlock
                            {
                                Index = doc.Blocks.Count, Kind = BlockKind.SlideText, Text = title, Page = no, Group = name,
                                Location = $"スライド{no} グラフ「{name}」タイトル", Box = box, Source = keepSource ? gf : null,
                            });
                    }
                    break;
                }
            }
        }
    }

    private static bool IsType(P.PlaceholderShape? ph, params P.PlaceholderValues[] types) =>
        ph?.Type?.Value is { } v && types.Contains(v);

    private static string TextOf(OpenXmlCompositeElement? body)
    {
        if (body == null) return "";
        var lines = body.Descendants<A.Paragraph>().Select(p => string.Concat(p.Descendants().Select(e => e switch
        {
            A.Text t => t.Text,
            A.Break => "\v",
            _ => "",
        })).Replace('\v', ' '));
        return string.Join("\n", lines).TrimEnd();
    }

    private static Box? BoxOf(A.Transform2D? x) => x?.Offset != null && x.Extents != null
        ? new Box((x.Offset.X?.Value ?? 0) / EmuPerPoint, (x.Offset.Y?.Value ?? 0) / EmuPerPoint,
                  (x.Extents.Cx?.Value ?? 0) / EmuPerPoint, (x.Extents.Cy?.Value ?? 0) / EmuPerPoint) : null;

    private static Box? BoxOf(P.Transform? x) => x?.Offset != null && x.Extents != null
        ? new Box((x.Offset.X?.Value ?? 0) / EmuPerPoint, (x.Offset.Y?.Value ?? 0) / EmuPerPoint,
                  (x.Extents.Cx?.Value ?? 0) / EmuPerPoint, (x.Extents.Cy?.Value ?? 0) / EmuPerPoint) : null;
}
