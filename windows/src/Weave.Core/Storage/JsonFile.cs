using System.Text.Json;

namespace Weave.Core.Storage;

internal static class JsonFile
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static T? Read<T>(string path)
    {
        if (!File.Exists(path)) return default;
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options);
        }
        catch (JsonException e)
        {
            Log.Warn($"Corrupt {Path.GetFileName(path)}, starting fresh: {e.Message}");
            File.Copy(path, path + ".corrupt", overwrite: true);
            return default;
        }
    }

    /// <summary>Atomic write: temp file + replace.</summary>
    public static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
        File.Move(tmp, path, overwrite: true);
    }
}
