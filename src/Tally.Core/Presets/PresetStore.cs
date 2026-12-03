using System.Text.Json;
using Tally.Core.Models;

namespace Tally.Core.Presets;

/// <summary>プリセットをJSONファイルとして保存・読込する。共有は、ファイルを共有フォルダ経由で渡すだけでよい。</summary>
public sealed class PresetStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // 日本語を読める形で保存
    };

    private readonly string _dir;
    /// <summary>プリセットの保存先フォルダ。</summary>
    public string Directory => _dir;
    public PresetStore(string directory)
    {
        _dir = directory;   // フォルダは、保存するときに作る（読むだけのときに空のフォルダを作らない）
    }

    public string Save(Preset p)
    {
        var path = PathFor(p.Name);
        System.IO.Directory.CreateDirectory(_dir);
        File.WriteAllText(path, JsonSerializer.Serialize(p, Json));
        return path;
    }

    public Preset Load(string name)
    {
        var path = PathFor(name);
        if (!File.Exists(path)) throw new FileNotFoundException($"プリセット「{name}」が見つかりません（探した場所: {_dir}）。画面で保存したプリセットは、Tally.exe の隣の presets フォルダにあります。/presets で場所を指定できます。");
        return ReadFile(path);
    }

    public IReadOnlyList<Preset> LoadAll() => !System.IO.Directory.Exists(_dir) ? new List<Preset>() :
        System.IO.Directory.GetFiles(_dir, "*.json").Select(ReadFile).OrderBy(p => p.Name).ToList();

    public void Delete(string name)
    {
        var p = PathFor(name);
        if (File.Exists(p)) File.Delete(p);
    }

    /// <summary>プリセットを別の場所へ書き出す（共有用）。</summary>
    public void Export(string name, string destination) => File.Copy(PathFor(name), destination, true);

    /// <summary>書き出されたプリセットを読み込んで保存する。</summary>
    public Preset Import(string file)
    {
        var p = ReadFile(file);
        Save(p);
        return p;
    }

    /// <summary>2表の列構成が一致する保存済みプリセット（「前回の設定で照合しますか？」の提案用）。</summary>
    public Preset? Suggest(Table a, Table b) => LoadAll().FirstOrDefault(p => p.MatchesLayout(a, b));

    private static Preset ReadFile(string path) =>
        JsonSerializer.Deserialize<Preset>(File.ReadAllText(path), Json)
        ?? throw new InvalidDataException($"プリセットを読めません: {path}");

    private string PathFor(string name)
    {
        var safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        if (safe.Length == 0) throw new ArgumentException("プリセット名が空です。");
        return Path.Combine(_dir, safe + ".json");
    }
}
