using System.Net.Http.Headers;
using System.Text.Json;

namespace TwitchChatAgent;

internal sealed record ChatBadge(string SetId, string Version, string ImageUrl, string Title, bool IsChannel)
{
    public bool IsSystem => TwitchBadges.IsSystemBadge(SetId);
}

// Keep image metadata in memory; the badges worn by a user always come from each message.
internal sealed class TwitchBadges
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private Dictionary<(string Set, string Version), ChatBadge> global = new(), channel = new();
    private string? channelId;
    private DateTimeOffset refreshAfter;

    public async Task RefreshAsync(TwitchModeration session, CancellationToken ct)
    {
        if (channelId != session.ChannelId)
        {
            channel = new();
            channelId = session.ChannelId;
            refreshAfter = default;
        }
        if (DateTimeOffset.UtcNow < refreshAfter) return;
        var results = await Task.WhenAll(LoadAsync("chat/badges/global", session, false, ct),
            LoadAsync("chat/badges?broadcaster_id=" + Uri.EscapeDataString(session.ChannelId), session, true, ct));
        if (results[0] is { } globals) global = globals;
        if (results[1] is { } channels) channel = channels;
        refreshAfter = DateTimeOffset.UtcNow.AddMinutes(results.All(result => result is not null) ? 60 : 1);
    }

    private static async Task<Dictionary<(string, string), ChatBadge>?> LoadAsync(
        string path, TwitchModeration session, bool isChannel, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.twitch.tv/helix/" + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
            request.Headers.Add("Client-Id", session.ClientId);
            using var response = await Http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return ReadCatalog(json.RootElement, isChannel);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            TwitchDiagnostics.Failure("badges-catalog", ex);
            return null;
        }
    }

    internal static Dictionary<(string, string), ChatBadge> ReadCatalog(JsonElement root, bool isChannel)
    {
        var result = new Dictionary<(string, string), ChatBadge>();
        foreach (var set in root.GetProperty("data").EnumerateArray())
        {
            var setId = set.GetProperty("set_id").GetString()!;
            foreach (var version in set.GetProperty("versions").EnumerateArray())
            {
                var id = version.GetProperty("id").GetString()!;
                var url = version.GetProperty("image_url_2x").GetString();
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                    uri.Host != "static-cdn.jtvnw.net") continue;
                result[(setId, id)] = new(setId, id, uri.AbsoluteUri,
                    version.GetProperty("title").GetString() ?? setId, isChannel || IsChannelRole(setId));
            }
        }
        return result;
    }

    internal static bool IsChannelRole(string setId) => setId is
        "broadcaster" or "moderator" or "vip" or "subscriber" or "founder" or "bits" or "bits-leader" or
        "sub-gifter" or "sub-gift-leader" or "artist";

    internal static bool IsSystemBadge(string setId) => setId is
        "broadcaster" or "moderator" or "vip" or "artist" or "staff" or "admin" or "global_mod";

    public static ChatBadge[] Preview()
    {
        // Local samples allow checking both modes without a Twitch connection or CDN access.
        ChatBadge Sample(string id, string color, string glyph, string title, bool isChannel)
        {
            var svg = $"<svg xmlns='http://www.w3.org/2000/svg' width='36' height='36'><rect width='36' height='36' rx='4' fill='{color}'/><text x='18' y='26' text-anchor='middle' font-family='Segoe UI' font-size='26' fill='white'>{glyph}</text></svg>";
            return new(id, "1", "data:image/svg+xml;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(svg)), title, isChannel);
        }
        return [Sample("sample-channel", "#168546", "S", Ui.T("Пример значка канала"), true),
            Sample("moderator", "#168546", "M", Ui.T("Пример системного значка"), true),
            Sample("sample-global", "#9146FF", "★", Ui.T("Пример глобального значка"), false)];
    }

    public ChatBadge[] Read(JsonElement message)
    {
        var result = new List<ChatBadge>();
        foreach (var badge in message.GetProperty("badges").EnumerateArray())
        {
            var key = (badge.GetProperty("set_id").GetString()!, badge.GetProperty("id").GetString()!);
            if (channel.TryGetValue(key, out var image) || global.TryGetValue(key, out image)) result.Add(image);
        }
        return result.ToArray();
    }
}
