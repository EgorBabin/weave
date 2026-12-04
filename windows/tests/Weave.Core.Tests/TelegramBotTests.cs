using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Weave.Core.Features;
using Weave.Core.Net;
using Weave.Core.Protocol;

namespace Weave.Core.Tests;

public class TelegramBotTests
{
    private sealed class FakePc : ITelegramActions
    {
        public List<string> Power { get; } = [];
        public string PcName => "TEST-PC";
        void ITelegramActions.Power(string action) => Power.Add(action);
        public void SetTimer(string action, TimeSpan delay) => Power.Add($"timer:{action}:{delay.TotalMinutes}");
        public void CancelTimer() => Power.Add("timer:cancel");
        public PowerTimer? Timer => null;
        public byte[]? Capture(string target) => [0xFF, 0xD8, 0xFF];
        public IReadOnlyList<WindowInfo> Windows() => [new("42", "Claude", "claude")];
        public IReadOnlyList<PeerSession> Phones => [];
        public BatteryStateBody? Battery(string deviceId) => null;
        public Task RingAsync(PeerSession phone) => Task.CompletedTask;
        public bool IsWatched => false;
    }

    /// <summary>Fake Bot API: serves one batch of updates, records every call.</summary>
    private sealed class FakeTelegram(JsonArray updates) : HttpMessageHandler
    {
        private int _served;
        public List<(string Method, string Body)> Calls { get; } = [];
        public TaskCompletionSource BatchProcessed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var method = request.RequestUri!.Segments.Last();
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            lock (Calls) Calls.Add((method, body));
            JsonNode result = method switch
            {
                "getMe" => new JsonObject { ["username"] = "weave_test_bot" },
                "getUpdates" when Interlocked.Exchange(ref _served, 1) == 0 => updates,
                "getUpdates" => await Idle(ct),
                _ => new JsonObject(),
            };
            var json = new JsonObject { ["ok"] = true, ["result"] = result.DeepClone() }.ToJsonString();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }

        private async Task<JsonNode> Idle(CancellationToken ct)
        {
            BatchProcessed.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return new JsonArray();
        }
    }

    private static JsonObject Msg(long updateId, long userId, string username, string text, string chatType = "private") => new()
    {
        ["update_id"] = updateId,
        ["message"] = new JsonObject
        {
            ["from"] = new JsonObject { ["id"] = userId, ["username"] = username },
            ["chat"] = new JsonObject { ["id"] = userId, ["type"] = chatType },
            ["text"] = text,
        },
    };

    private static JsonObject Callback(long updateId, long userId, string data, string chatType = "private") => new()
    {
        ["update_id"] = updateId,
        ["callback_query"] = new JsonObject
        {
            ["id"] = "cb" + updateId,
            ["from"] = new JsonObject { ["id"] = userId, ["username"] = "owner" },
            ["data"] = data,
            ["message"] = new JsonObject { ["message_id"] = 7, ["chat"] = new JsonObject { ["id"] = userId, ["type"] = chatType } },
        },
    };

    [Fact]
    public async Task ObeysOnlyTheOwner_BindsTheirId_AndRunsCommands()
    {
        var api = new FakeTelegram(new JsonArray(
            Msg(0, 555, "owner", TelegramBot.Btn.Screen, "supergroup"),
            Msg(1, 666, "stranger", TelegramBot.Btn.Lock),   // ignored
            Msg(2, 100, "Owner", "/start"),                  // binds id 100 (username match is case-insensitive)
            Msg(3, 100, "owner", TelegramBot.Btn.Lock),
            Callback(4, 100, "pw:sleep"),
            Callback(5, 100, "tm:shutdown:30"),
            Msg(6, 555, "owner", TelegramBot.Btn.Lock),
            Callback(7, 100, "pw:shutdown", "group"),
            Msg(8, 100, "renamed", TelegramBot.Btn.Screen),
            Callback(9, 100, "shot:all")));
        var pc = new FakePc();
        var settings = new TelegramSettings { Enabled = true, Token = "123:abc", Username = "@owner" };
        await using var bot = new TelegramBot(new HttpClient(api), pc, () => settings, s => settings = s);

        bot.Start();
        await api.BatchProcessed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await bot.StopAsync();

        Assert.Equal(["lock", "sleep", "timer:shutdown:30"], pc.Power);
        Assert.Equal(100, settings.UserId);
        Assert.Equal("weave_test_bot", bot.BotName);
        lock (api.Calls)
        {
            Assert.DoesNotContain(api.Calls, c => c.Body.Contains("\"chat_id\":666") || c.Body.Contains("\"chat_id\":555"));
            Assert.Contains(api.Calls, c => c.Method == "sendMessage" && c.Body.Contains("keyboard")); // /start shows the menu
            Assert.Single(api.Calls, c => c.Method == "sendPhoto");
            Assert.Single(api.Calls, c => c.Method == "editMessageMedia");
        }
    }
}
