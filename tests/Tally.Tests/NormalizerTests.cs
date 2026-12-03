using Tally.Core.Matching;
using Xunit;

namespace Tally.Tests;

public class NormalizerTests
{
    private static string N(string s, Action<NormalizeOptions>? tweak = null)
    {
        var o = new NormalizeOptions();
        tweak?.Invoke(o);
        return Normalizer.Normalize(s, o);
    }

    [Fact] public void 前後空白と全角半角を統一する() => Assert.Equal("a001", N(" Ａ００１　"));
    [Fact] public void 大文字小文字を区別しない() => Assert.Equal(N("abc"), N("ABC"));
    [Fact] public void 区別する設定なら別値() => Assert.NotEqual(N("abc", o => o.IgnoreCase = false), N("ABC", o => o.IgnoreCase = false));
    [Fact] public void 半角カナを全角にそろえる() => Assert.Equal("ネジ", N("ﾈｼﾞ"));
    [Fact] public void ひらがなカタカナ無視は既定OFF() => Assert.NotEqual(N("ねじ"), N("ネジ"));
    [Fact] public void ひらがなカタカナ無視をONにすると一致() => Assert.Equal(N("ねじ", o => o.IgnoreHiraKata = true), N("ネジ", o => o.IgnoreHiraKata = true));
    [Fact] public void 日付表記を統一する()
    {
        Assert.Equal("2026-12-03", N("2026/12/3"));
        Assert.Equal("2026-12-03", N("2026-12-03"));
        Assert.Equal("2026-12-03", N("2026年12月3日"));
        Assert.Equal("2026-12-03", N("R8.12.3"));
    }
    [Fact] public void 数値表記を統一する()
    {
        Assert.Equal("1000", N("1,000"));
        Assert.Equal("1000", N("1000.0"));
        Assert.Equal("1000", N("￥1,000"));
    }
    [Fact] public void 先頭ゼロの品番は数値化しない() => Assert.Equal("00123", N("00123"));
    [Fact] public void 先頭ゼロ無視() => Assert.Equal("123", N("00123", o => o.IgnoreLeadingZeros = true));
    [Fact] public void ハイフン類を統一する() { Assert.Equal("a-1", N("A－1")); Assert.Equal("a-1", N("A‐1")); Assert.Equal("a-1", N("A―1")); }
    [Fact] public void 長音はカタカナ内では維持() => Assert.Equal("ケーブル", N("ケーブル"));
    [Fact] public void 括弧と株を統一する() => Assert.Equal("(株)山田製作所", N("㈱山田製作所"));
    [Fact] public void 法人格を無視する() => Assert.Equal("山田製作所", N("(株)山田製作所", o => o.IgnoreCorporateForm = true));
    [Fact] public void 改行を除去する() => Assert.Equal("ab", N("a\nb"));
    [Fact] public void 空欄と0を同一視() => Assert.Equal(N("0"), N("", o => o.EmptyAsZero = true));
    [Fact] public void 空欄とハイフンを同一視() => Assert.Equal(N("", o => o.EmptyAsDash = true), N("-", o => o.EmptyAsDash = true));
    [Fact] public void 存在しない日付は日付扱いしない() => Assert.Equal("2026/2/30", N("2026/2/30"));
}
