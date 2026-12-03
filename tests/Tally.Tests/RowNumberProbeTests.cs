using ClosedXML.Excel;
using Tally.Core.Reading;
using Xunit;

namespace Tally.Tests;

public class RowNumberTests
{
    [Fact]
    public void 先頭に空行や空列があっても元ファイルの行番号と列位置が一致する()
    {
        var f = Path.Combine(Path.GetTempPath(), $"rn{Guid.NewGuid():N}.xlsx");
        try
        {
            using (var wb = new XLWorkbook())
            {
                var ws = wb.AddWorksheet("s");
                ws.Cell(3, 2).Value = "工番"; ws.Cell(3, 3).Value = "数量";
                ws.Cell(4, 2).Value = "K1"; ws.Cell(4, 3).Value = 1;
                ws.Cell(6, 2).Value = "K2"; ws.Cell(6, 3).Value = 2;   // 5行目は空行
                wb.SaveAs(f);
            }
            var t = TableLoader.Load(f, new Tally.Core.Models.LoadOptions { HeaderRow = 3 });
            Assert.Equal(new[] { "列1", "工番", "数量" }, t.Headers);   // 列Aは空列
            Assert.Equal(new[] { 4, 6 }, t.SourceRowNumbers.ToArray());
            Assert.Equal("K2", t.Cell(1, 1));
        }
        finally { File.Delete(f); }
    }
}
