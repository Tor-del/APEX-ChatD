using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace TwitchChatAgent;

internal sealed class CompatibleTtsCatalog(HttpClient http)
{
    internal sealed record Entry(string Id, string Name)
    {
        public string DisplayName => Name == Id ? Id : $"{Name} ({Id})";
    }

    public static Uri ValidateUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException(Ui.Translate("Укажите полный HTTP(S)-адрес сервиса.", "Enter the full HTTP(S) service URL."));
        return uri;
    }

    private static Uri CatalogUrl(Uri speech, string resource, bool audio)
    {
        var path = speech.AbsolutePath.TrimEnd('/');
        var suffix = "/audio/speech";
        var prefix = path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? path[..^suffix.Length] : path[..(path.LastIndexOf('/') + 1)].TrimEnd('/');
        return new UriBuilder(speech) { Path = prefix + (audio ? "/audio/" : "/") + resource }.Uri;
    }

    public Task<IReadOnlyList<Entry>> GetModelsAsync(string endpoint, string apiKey, CancellationToken ct) =>
        LoadAsync([CatalogUrl(ValidateUrl(endpoint), "models", false)], "models", apiKey, ct);

    public Task<IReadOnlyList<Entry>> GetVoicesAsync(string endpoint, string catalogUrl, string apiKey, string model, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var speech = ValidateUrl(endpoint);
        if (!string.IsNullOrWhiteSpace(catalogUrl))
            return LoadAsync([ValidateUrl(catalogUrl)], "voices", apiKey, ct);
        // OpenAI publishes its built-in voices in the documentation, without a list endpoint.
        if (speech.Scheme == "https" && speech.Host.Equals("api.openai.com", StringComparison.OrdinalIgnoreCase) &&
            speech.IsDefaultPort && speech.AbsolutePath.TrimEnd('/') == "/v1/audio/speech")
        {
            string[] ids = model is "tts-1" or "tts-1-hd"
                ? ["alloy", "ash", "coral", "echo", "fable", "nova", "onyx", "sage", "shimmer"]
                : ["alloy", "ash", "ballad", "cedar", "coral", "echo", "fable", "marin", "nova", "onyx", "sage", "shimmer", "verse"];
            return Task.FromResult<IReadOnlyList<Entry>>(ids.Select(id => new Entry(id, id)).ToArray());
        }
        return LoadAsync([CatalogUrl(speech, "voices", true), CatalogUrl(speech, "voices", false)], "voices", apiKey, ct);
    }

    private async Task<IReadOnlyList<Entry>> LoadAsync(Uri[] urls, string kind, string apiKey, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        foreach (var url in urls.Distinct())
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrWhiteSpace(apiKey))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
                continue;
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException(Ui.Translate(
                    $"Каталог TTS вернул HTTP {(int)response.StatusCode}. Проверьте адрес, ключ и права доступа.",
                    $"The TTS catalog returned HTTP {(int)response.StatusCode}. Check the URL, key and permissions."), null, response.StatusCode);
            try
            {
                await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, timeout.Token).ConfigureAwait(false);
                using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                using var json = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
                return Parse(json.RootElement, kind);
            }
            catch (JsonException)
            {
                throw new InvalidDataException(Ui.Translate("Каталог TTS вернул некорректный JSON.", "The TTS catalog returned invalid JSON."));
            }
        }
        throw new InvalidOperationException(kind == "voices"
            ? Ui.Translate("Сервис не предоставляет каталог по стандартным адресам. Укажите URL списка голосов или введите голос вручную.",
                "The service has no catalog at the standard URLs. Set the voice list URL or enter a voice manually.")
            : Ui.Translate("Сервис не предоставляет список моделей. Введите модель вручную.", "The service does not provide a model list. Enter a model manually."));
    }

    private static IReadOnlyList<Entry> Parse(JsonElement root, string kind)
    {
        var array = root;
        if (root.ValueKind == JsonValueKind.Object && !root.TryGetProperty(kind, out array))
            root.TryGetProperty("data", out array);
        if (array.ValueKind != JsonValueKind.Array)
            throw InvalidCatalog();
        var result = new List<Entry>();
        foreach (var item in array.EnumerateArray())
        {
            var id = item.ValueKind == JsonValueKind.String ? item.GetString()
                : ReadString(item, "id") ?? ReadString(item, kind == "voices" ? "voice_id" : "model_id") ?? ReadString(item, "name");
            if (!string.IsNullOrWhiteSpace(id)) result.Add(new(id, ReadString(item, "name") ?? id));
        }
        if (array.GetArrayLength() > 0 && result.Count == 0) throw InvalidCatalog();
        return result.DistinctBy(item => item.Id).OrderBy(item => item.Name).ToArray();
    }

    private static string? ReadString(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static InvalidDataException InvalidCatalog() => new(Ui.Translate(
        "Неизвестный формат каталога TTS. Можно указать значение вручную.", "Unknown TTS catalog format. You can enter the value manually."));
}
