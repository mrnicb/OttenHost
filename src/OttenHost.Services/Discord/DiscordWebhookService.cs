using System.Net.Http.Json;
using OttenHost.Core.Models;

namespace OttenHost.Services.Discord;

public sealed class DiscordWebhookService
{
    private readonly HttpClient _httpClient;

    public DiscordWebhookService(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    }

    public async Task SendEventAsync(DiscordWebhookSettings settings, string title, string description, int colorHex)
    {
        if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.WebhookUrl))
            return;

        var isAllowed = title switch
        {
            var t when t.Contains("gestartet", StringComparison.OrdinalIgnoreCase) => settings.NotifyOnStart,
            var t when t.Contains("gestoppt", StringComparison.OrdinalIgnoreCase) => settings.NotifyOnStop,
            var t when t.Contains("abgestürzt", StringComparison.OrdinalIgnoreCase) => settings.NotifyOnCrash,
            var t when t.Contains("Update", StringComparison.OrdinalIgnoreCase) => settings.NotifyOnUpdate,
            var t when t.Contains("Backup", StringComparison.OrdinalIgnoreCase) => settings.NotifyOnBackup,
            _ => true
        };

        if (!isAllowed)
            return;

        await PostEmbedAsync(settings.WebhookUrl, title, description, colorHex);
    }

    public Task SendTestMessageAsync(string webhookUrl)
        => PostEmbedAsync(webhookUrl, "OttenHost Webhook Test", "Die Discord-Webhook-Verbindung funktioniert einwandfrei!", 0x3B82F6);

    private async Task PostEmbedAsync(string webhookUrl, string title, string description, int colorHex)
    {
        if (string.IsNullOrWhiteSpace(webhookUrl))
            return;

        try
        {
            var payload = new
            {
                username = "OttenHost",
                embeds = new[]
                {
                    new
                    {
                        title,
                        description,
                        color = colorHex,
                        timestamp = DateTimeOffset.UtcNow.ToString("o")
                    }
                }
            };

            using var resp = await _httpClient.PostAsJsonAsync(webhookUrl.Trim(), payload);
        }
        catch
        {
            // Webhook delivery failures must never crash server operations
        }
    }
}
