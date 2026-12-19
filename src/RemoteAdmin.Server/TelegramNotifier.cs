using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace RemoteAdmin.Server;

/// <summary>
/// Sends the dashboard notifications to Telegram when a bot token and a chat id are set
/// in server.json (telegramBotToken / telegramChatId). Failures never disturb the app.
/// </summary>
internal static class TelegramNotifier
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static string BotToken { get; set; } = "";

    public static string ChatId { get; set; } = "";

    public static bool IsConfigured => BotToken.Length > 0 && ChatId.Length > 0;

    /// <summary>Fire-and-forget push of one alert.</summary>
    public static void Send(string text)
    {
        if (!IsConfigured)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var payload = JsonSerializer.Serialize(new { chat_id = ChatId, text });
                using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                using var response = await Http.PostAsync($"https://api.telegram.org/bot{BotToken}/sendMessage", content);
            }
            catch
            {
                // Push alerting is best effort.
            }
        });
    }
}
