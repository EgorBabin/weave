using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Weave.Core.Net;
using Weave.Core.Protocol;

namespace Weave.Core.Features;

public sealed record TelegramSettings
{
    public bool Enabled { get; init; }
    public string? Token { get; init; }
    /// <summary>Telegram username allowed to use the bot (without @).</summary>
    public string? Username { get; init; }
    /// <summary>Numeric user id, bound on the first message from <see cref="Username"/>; only this id is obeyed afterwards.</summary>
    public long? UserId { get; init; }
}

/// <summary>What the bot can do on this PC (wired to the real features in the app; faked in tests).</summary>
public interface ITelegramActions
{
    string PcName { get; }
    void Power(string action);
    void SetTimer(string action, TimeSpan delay);
    void CancelTimer();
    PowerTimer? Timer { get; }
    byte[]? Capture(string target);
    IReadOnlyList<WindowInfo> Windows();
    IReadOnlyList<PeerSession> Phones { get; }
    BatteryStateBody? Battery(string deviceId);
    Task RingAsync(PeerSession phone);
    bool IsWatched { get; }
}

/// <summary>
/// Telegram bot for when you're away from home: power, timer, screenshots of the screen or one window, find my phone,
/// status. Long polling over HTTPS, no library. Only the configured user is obeyed; everyone else is ignored silently.
/// </summary>
public sealed class TelegramBot : IAsyncDisposable
{
    private const string Api = "https://api.telegram.org/bot";
    private readonly HttpClient _http;
    private readonly ITelegramActions _pc;
    private readonly Func<TelegramSettings> _settings;
    private readonly Action<TelegramSettings> _save;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private long _offset;
    private string? _offsetToken;

    public TelegramBot(HttpClient http, ITelegramActions pc, Func<TelegramSettings> settings, Action<TelegramSettings> save)
    {
        _http = http;
        _pc = pc;
        _settings = settings;
        _save = save;
    }

    /// <summary>Human-readable state for the settings UI ("@name_bot is running", "invalid token"…).</summary>
    public event Action<string, bool>? StatusChanged;

    public string? BotName { get; private set; }
    public string Status { get; private set; } = "off";

    private void SetStatus(string status, bool online)
    {
        Status = status;
        StatusChanged?.Invoke(status, online);
    }

    public void Start()
    {
        if (_loop is not null) return;
        var s = _settings();
        if (!s.Enabled || string.IsNullOrWhiteSpace(s.Token) || string.IsNullOrWhiteSpace(s.Username))
        {
            SetStatus("off", false);
            return;
        }
        var token = s.Token.Trim();
        if (_offsetToken != token) _offset = 0;
        _offsetToken = token;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        SetStatus("starting", false);
        _loop = Task.Run(() => RunAsync(token, ct));
    }

    public async Task StopAsync()
    {
        _cts?.Cancel();
        if (_loop is not null) await _loop;
        _cts?.Dispose();
        _cts = null;
        _loop = null;
    }

    private async Task RunAsync(string token, CancellationToken ct)
    {
        var delay = TimeSpan.FromSeconds(5);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var me = await CallAsync(token, "getMe", null, ct);
                BotName = (string?)me?["username"];
                SetStatus("@" + BotName, true);
                Log.Info($"Telegram bot @{BotName} running");
                delay = TimeSpan.FromSeconds(5);
                while (!ct.IsCancellationRequested)
                {
                    var updates = await CallAsync(token, "getUpdates",
                        new JsonObject { ["offset"] = _offset, ["timeout"] = 50, ["allowed_updates"] = new JsonArray("message", "callback_query") }, ct);
                    foreach (var u in updates?.AsArray() ?? [])
                    {
                        ct.ThrowIfCancellationRequested();
                        _offset = (long)u!["update_id"]! + 1;
                        try { await HandleAsync(token, u, ct); }
                        catch (Exception e) when (e is not OperationCanceledException) { Log.Warn($"Telegram update failed: {e.Message}"); }
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (TelegramException e) when (e.Status == HttpStatusCode.Unauthorized || e.Status == HttpStatusCode.NotFound)
            {
                SetStatus("bad_token", false);
                Log.Warn("Telegram: invalid bot token");
                return;
            }
            catch (Exception e)
            {
                SetStatus("offline", false);
                Log.Info($"Telegram unreachable ({e.Message}), retrying in {delay.TotalSeconds:0} s");
                try { await Task.Delay(delay, ct); } catch (OperationCanceledException) { return; }
                delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 120));
            }
        }
    }

    // ---------------- Authorisation ----------------

    /// <summary>True if this Telegram user may control the PC. Binds the numeric id on first contact.</summary>
    private bool Authorize(JsonNode? from, JsonNode? chat)
    {
        if ((string?)chat?["type"] != "private" || from?["id"] is null) return false;
        var s = _settings();
        var id = (long?)from["id"];
        if (!s.Enabled || id != (long?)chat["id"]) return false;
        if (s.UserId is { } bound) return id == bound;
        var name = ((string?)from["username"])?.TrimStart('@');
        var want = s.Username?.Trim().TrimStart('@');
        if (id is null || string.IsNullOrEmpty(want) || !string.Equals(name, want, StringComparison.OrdinalIgnoreCase)) return false;
        _save(s with { UserId = id });
        Log.Info($"Telegram bot bound to @{name} ({id})");
        return true;
    }

    // ---------------- Commands ----------------

    internal static class Btn
    {
        public const string Screen = "🖥 Экран", Windows = "🪟 Окна", Lock = "🔒 Блокировка", Sleep = "😴 Сон",
            Timer = "⏲ Таймер", Shutdown = "⏻ Выключить", Restart = "🔁 Перезагрузить", Find = "📱 Найти телефон", Status = "ℹ️ Статус";
    }

    private static JsonObject Keyboard() => new()
    {
        ["keyboard"] = new JsonArray(
            Row(Btn.Screen, Btn.Windows), Row(Btn.Lock, Btn.Sleep), Row(Btn.Timer, Btn.Shutdown),
            Row(Btn.Restart, Btn.Find), Row(Btn.Status)),
        ["resize_keyboard"] = true,
        ["is_persistent"] = true,
    };

    private static JsonArray Row(params string[] labels) => new([.. labels.Select(l => (JsonNode)new JsonObject { ["text"] = l })]);

    private static JsonObject Inline(params (string Text, string Data)[][] rows) => new()
    {
        ["inline_keyboard"] = new JsonArray([.. rows.Select(r => (JsonNode)new JsonArray([.. r.Select(b => (JsonNode)new JsonObject { ["text"] = b.Text, ["callback_data"] = b.Data })]))]),
    };

    private async Task HandleAsync(string token, JsonNode u, CancellationToken ct)
    {
        if (u["callback_query"] is { } cb)
        {
            if (!Authorize(cb["from"], cb["message"]?["chat"])) return;
            await CallAsync(token, "answerCallbackQuery", new JsonObject { ["callback_query_id"] = (string?)cb["id"] }, ct);
            var chat = (long)cb["message"]!["chat"]!["id"]!;
            await OnCallbackAsync(token, chat, (long?)cb["message"]?["message_id"], (string?)cb["data"] ?? "", ct);
            return;
        }
        if (u["message"] is not { } m || !Authorize(m["from"], m["chat"])) return;
        var chatId = (long)m["chat"]!["id"]!;
        var text = ((string?)m["text"] ?? "").Trim();
        await OnTextAsync(token, chatId, text, ct);
    }

    private async Task OnTextAsync(string token, long chat, string text, CancellationToken ct)
    {
        switch (text)
        {
            case Btn.Screen:
                await SendPhotoAsync(token, chat, "all", "🖥 " + _pc.PcName, ct);
                break;
            case Btn.Windows:
                var windows = _pc.Windows().Take(20).ToList();
                if (windows.Count == 0) { await SendAsync(token, chat, "Нет открытых окон.", null, ct); break; }
                await SendAsync(token, chat, "Какое окно показать?",
                    Inline([.. windows.Select(w => new[] { (Trim(w.Title, 40), "win:" + w.Id) })]), ct);
                break;
            case Btn.Lock:
                _pc.Power("lock");
                await SendAsync(token, chat, "🔒 Компьютер заблокирован.", null, ct);
                break;
            case Btn.Sleep:
                await SendAsync(token, chat, "Усыпить компьютер?", Inline([("😴 Да, усыпить", "pw:sleep")]), ct);
                break;
            case Btn.Shutdown:
                await SendAsync(token, chat, "Выключить компьютер?", Inline([("⏻ Да, выключить", "pw:shutdown")]), ct);
                break;
            case Btn.Restart:
                await SendAsync(token, chat, "Перезагрузить компьютер?", Inline([("🔁 Да, перезагрузить", "pw:restart")]), ct);
                break;
            case Btn.Timer:
                var current = _pc.Timer is { } t ? $"Сейчас: {ActionRu(t.Action)} в {t.At.ToLocalTime():HH:mm}.\n" : "";
                await SendAsync(token, chat, current + "Когда?", Inline(
                    [("Выключить через 15 мин", "tm:shutdown:15"), ("30 мин", "tm:shutdown:30")],
                    [("1 ч", "tm:shutdown:60"), ("2 ч", "tm:shutdown:120")],
                    [("Сон через 30 мин", "tm:sleep:30"), ("Сон через 1 ч", "tm:sleep:60")],
                    [("✖ Отменить таймер", "tm:cancel")]), ct);
                break;
            case Btn.Find:
                if (_pc.Phones.FirstOrDefault() is { } phone)
                {
                    await _pc.RingAsync(phone);
                    await SendAsync(token, chat, $"📱 {phone.Device.Name} звонит.", null, ct);
                }
                else await SendAsync(token, chat, "Телефон сейчас не на связи с компьютером.", null, ct);
                break;
            case Btn.Status:
                await SendAsync(token, chat, PcStatus(), null, ct);
                break;
            default: // /start, /help and anything else: show the menu
                await SendAsync(token, chat, $"Weave на {_pc.PcName}. Что сделать?", Keyboard(), ct);
                break;
        }
    }

    private async Task OnCallbackAsync(string token, long chat, long? messageId, string data, CancellationToken ct)
    {
        var parts = data.Split(':');
        switch (parts[0])
        {
            case "pw" when parts.Length == 2 && PowerControl.Actions.Contains(parts[1]):
                await SendAsync(token, chat, parts[1] switch
                {
                    "sleep" => "😴 Усыпляю…", "restart" => "🔁 Перезагружаю…", "shutdown" => "⏻ Выключаю…", _ => "Готово.",
                }, null, ct);
                _pc.Power(parts[1]);
                break;
            case "tm" when parts.Length == 2 && parts[1] == "cancel":
                _pc.CancelTimer();
                await SendAsync(token, chat, "Таймер отменён.", null, ct);
                break;
            case "tm" when parts.Length == 3 && int.TryParse(parts[2], out var minutes):
                _pc.SetTimer(parts[1], TimeSpan.FromMinutes(minutes));
                await SendAsync(token, chat, $"⏲ {ActionRu(parts[1])} в {DateTime.Now.AddMinutes(minutes):HH:mm}. Предупрежу на ПК за минуту.", null, ct);
                break;
            case "shot" when parts.Length >= 2 && messageId is { } shotMsg:
                await EditPhotoAsync(token, chat, shotMsg, string.Join(':', parts[1..]), data, "🖥 " + _pc.PcName, ct);
                break;
            case "win" when parts.Length >= 2:
                var title = _pc.Windows().FirstOrDefault(w => w.Id == parts[1])?.Title ?? "Окно";
                if (parts.Length == 3 && parts[2] == "r" && messageId is { } winMsg)
                    await EditPhotoAsync(token, chat, winMsg, "window:" + parts[1], data, title, ct);
                else
                    await SendPhotoAsync(token, chat, "window:" + parts[1], title, ct);
                break;
        }
    }

    private string PcStatus()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"💻 {_pc.PcName}: работает {FormatUptime(TimeSpan.FromMilliseconds(Environment.TickCount64))}");
        if (_pc.Timer is { } t) sb.AppendLine($"⏲ {ActionRu(t.Action)} в {t.At.ToLocalTime():HH:mm}");
        if (_pc.IsWatched) sb.AppendLine("👁 Экран сейчас смотрят с телефона");
        var phone = _pc.Phones.FirstOrDefault();
        if (phone is null) sb.AppendLine("📱 Телефон не на связи");
        else
        {
            var b = _pc.Battery(phone.Device.DeviceId);
            var via = phone.Connection.Transport == "bluetooth" ? "Bluetooth" : "Wi-Fi";
            sb.AppendLine($"📱 {phone.Device.Name}: на связи ({via})" + (b is null ? "" : $", заряд {b.Level}%{(b.Charging ? " ⚡" : "")}"));
        }
        return sb.ToString().TrimEnd();
    }

    private static string FormatUptime(TimeSpan t) => t.TotalDays >= 1 ? $"{(int)t.TotalDays} д {t.Hours} ч" : $"{t.Hours} ч {t.Minutes} мин";
    private static string ActionRu(string a) => a switch { "sleep" => "Сон", "restart" => "Перезагрузка", "hibernate" => "Гибернация", _ => "Выключение" };
    private static string Trim(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";

    // ---------------- Bot API ----------------

    private async Task SendAsync(string token, long chat, string text, JsonObject? markup, CancellationToken ct)
    {
        var body = new JsonObject { ["chat_id"] = chat, ["text"] = text };
        if (markup is not null) body["reply_markup"] = markup;
        await CallAsync(token, "sendMessage", body, ct);
    }

    private async Task SendPhotoAsync(string token, long chat, string target, string caption, CancellationToken ct)
    {
        var jpeg = _pc.Capture(target);
        if (jpeg is null) { await SendAsync(token, chat, "Не удалось сделать снимок (окно закрыто или ПК заблокирован).", null, ct); return; }
        var refresh = target.StartsWith("window:") ? "win:" + target[7..] + ":r" : "shot:" + target;
        using var form = new MultipartFormDataContent
        {
            { new StringContent(chat.ToString()), "chat_id" },
            { new StringContent(caption), "caption" },
            { new StringContent(Inline([("🔄 Обновить", refresh)]).ToJsonString()), "reply_markup" },
            { Jpeg(jpeg), "photo", "screen.jpg" },
        };
        await PostAsync(token, "sendPhoto", form, ct);
    }

    private async Task EditPhotoAsync(string token, long chat, long messageId, string target, string data, string caption, CancellationToken ct)
    {
        var jpeg = _pc.Capture(target);
        if (jpeg is null) return;
        var media = new JsonObject { ["type"] = "photo", ["media"] = "attach://photo", ["caption"] = $"{caption} · {DateTime.Now:HH:mm:ss}" };
        using var form = new MultipartFormDataContent
        {
            { new StringContent(chat.ToString()), "chat_id" },
            { new StringContent(messageId.ToString()), "message_id" },
            { new StringContent(media.ToJsonString()), "media" },
            { new StringContent(Inline([("🔄 Обновить", data)]).ToJsonString()), "reply_markup" },
            { Jpeg(jpeg), "photo", "screen.jpg" },
        };
        await PostAsync(token, "editMessageMedia", form, ct);
    }

    private static ByteArrayContent Jpeg(byte[] data)
    {
        var c = new ByteArrayContent(data);
        c.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return c;
    }

    private async Task<JsonNode?> CallAsync(string token, string method, JsonObject? body, CancellationToken ct)
    {
        using var content = new StringContent((body ?? new JsonObject()).ToJsonString(), Encoding.UTF8, "application/json");
        return await PostAsync(token, method, content, ct);
    }

    private async Task<JsonNode?> PostAsync(string token, string method, HttpContent content, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(method == "getUpdates" ? 70 : 30));
        using var resp = await _http.PostAsync(Api + token + "/" + method, content, timeout.Token);
        var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync(timeout.Token));
        if (!resp.IsSuccessStatusCode || json?["ok"]?.GetValue<bool>() != true)
            throw new TelegramException(resp.StatusCode, (string?)json?["description"] ?? resp.ReasonPhrase ?? "error");
        return json["result"];
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    public sealed class TelegramException(HttpStatusCode status, string message) : Exception(message)
    {
        public HttpStatusCode Status { get; } = status;
    }
}
