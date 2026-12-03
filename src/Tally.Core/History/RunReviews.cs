namespace Tally.Core.History;

/// <summary>
/// 1回分の実行結果に付けた「確認済み・メモ」。画面から何度も読み書きするため、読み出しを覚えておき、変更はその場で履歴へ保存する。
/// 確認記録は実行（runId）とキーの組で持つ。同じ結果の中でキーが重複する行は、同じ確認記録を共有する。
/// </summary>
public sealed class RunReviews
{
    private readonly HistoryStore _store;
    private readonly Dictionary<string, ReviewRecord> _map;

    public long RunId { get; }

    public RunReviews(HistoryStore store, long runId)
    {
        _store = store; RunId = runId;
        _map = store.GetReviews(runId).ToDictionary(r => r.Key, StringComparer.Ordinal);
    }

    public ReviewRecord? Get(string key) => _map.TryGetValue(key, out var r) ? r : null;
    public bool IsChecked(string key) => Get(key)?.Checked ?? false;
    public string Memo(string key) => Get(key)?.Memo ?? "";
    public string Reviewer(string key) => Get(key)?.Reviewer ?? "";
    /// <summary>いまの確認記録の写し（キー順）。出力の「確認記録」シートに使う。</summary>
    public IReadOnlyList<ReviewRecord> Records => _map.Values.OrderBy(r => r.Key, StringComparer.Ordinal).ToList();

    public int CheckedCount => _map.Values.Count(r => r.Checked);

    public void Set(string key, bool isChecked, string memo)
    {
        _store.SetReview(RunId, key, isChecked, memo);   // 保存に失敗したら例外のまま、覚えている内容は変えない
        _map[key] = new ReviewRecord(RunId, key, isChecked, memo, HistoryStore.CurrentUser, DateTime.Now);
    }

    public void SetChecked(string key, bool isChecked) => Set(key, isChecked, Memo(key));
    public void SetMemo(string key, string memo) => Set(key, IsChecked(key), memo);
}
