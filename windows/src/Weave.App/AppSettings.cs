using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Weave.Core.Features;

namespace Weave.App;

/// <summary>User preferences for features, stored in features.json next to the host settings.</summary>
public sealed record AppSettings
{
    public bool ClipboardSync { get; init; } = true;
    public FocusSettings Focus { get; init; } = new();
    public string SaveFolder { get; init; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Weave");

    /// <summary>Per-device answer to "let this phone see/control the screen?".</summary>
    public Dictionary<string, RemoteAccess> RemoteAccess { get; init; } = [];

    /// <summary>Telegram bot. The token is kept only in memory here and stored DPAPI-encrypted (<see cref="TelegramTokenEnc"/>).</summary>
    [JsonIgnore] public TelegramSettings Telegram { get; init; } = new();
    public bool TelegramEnabled { get; init; }
    public string? TelegramUsername { get; init; }
    public long? TelegramUserId { get; init; }
    public string? TelegramTokenEnc { get; init; }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };
    private static string PathFor(string dir) => System.IO.Path.Combine(dir, "features.json");

    private static readonly byte[] Entropy = "weave-telegram-v1"u8.ToArray();

    public static AppSettings Load(string dir)
    {
        AppSettings s;
        try { s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(PathFor(dir)), Json) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException) { return new(); }
        string? token = null;
        if (s.TelegramTokenEnc is { Length: > 0 } enc)
        {
            try
            {
                token = System.Text.Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(
                    Convert.FromBase64String(enc), Entropy, System.Security.Cryptography.DataProtectionScope.CurrentUser));
            }
            catch (Exception e) when (e is FormatException or System.Security.Cryptography.CryptographicException) { }
        }
        return s with { Telegram = new TelegramSettings { Enabled = s.TelegramEnabled, Token = token, Username = s.TelegramUsername, UserId = s.TelegramUserId } };
    }

    public void Save(string dir)
    {
        var t = Telegram;
        var enc = string.IsNullOrEmpty(t.Token) ? null : Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(
            System.Text.Encoding.UTF8.GetBytes(t.Token), Entropy, System.Security.Cryptography.DataProtectionScope.CurrentUser));
        var disk = this with { TelegramEnabled = t.Enabled, TelegramUsername = t.Username, TelegramUserId = t.UserId, TelegramTokenEnc = enc };
        File.WriteAllText(PathFor(dir), JsonSerializer.Serialize(disk, Json));
    }
}
