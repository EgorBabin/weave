using System.IO;
using System.Text.Json;
using Weave.Core.Features;

namespace Weave.App;

/// <summary>User preferences for features, stored in features.json next to the host settings.</summary>
public sealed record AppSettings
{
    public bool ClipboardSync { get; init; } = true;
    public FocusSettings Focus { get; init; } = new();
    public string SaveFolder { get; init; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Weave");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static string PathFor(string dir) => System.IO.Path.Combine(dir, "features.json");

    public static AppSettings Load(string dir)
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(PathFor(dir)), Json) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException) { return new(); }
    }

    public void Save(string dir) => File.WriteAllText(PathFor(dir), JsonSerializer.Serialize(this, Json));
}
