namespace Tally.Core.Matching;

/// <summary>正規化オプション（仕様書「表突合：正規化オプション」）。キーと比較列で別々に持てる。</summary>
public sealed class NormalizeOptions
{
    public bool TrimEdges { get; set; } = true;
    public bool RemoveInnerSpaces { get; set; }
    public bool UnifyWidth { get; set; } = true;
    public bool IgnoreCase { get; set; } = true;
    public bool IgnoreHiraKata { get; set; }
    public bool IgnoreLeadingZeros { get; set; }
    public bool UnifyDate { get; set; } = true;
    public bool UnifyNumber { get; set; } = true;
    public bool UnifyHyphen { get; set; } = true;
    public bool UnifyBrackets { get; set; } = true;
    public bool IgnoreCorporateForm { get; set; }
    public bool RemoveNewlines { get; set; } = true;
    public bool EmptyAsZero { get; set; }
    public bool EmptyAsDash { get; set; }

    public NormalizeOptions Clone() => (NormalizeOptions)MemberwiseClone();
}
