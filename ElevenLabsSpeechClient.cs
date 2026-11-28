using System.Net.Http.Json;
using System.Text.Json;

namespace TwitchChatAgent;

internal sealed class ElevenLabsSpeechClient(HttpClient http)
{
    public const string DefaultModel = "eleven_multilingual_v2";
    private const string BaseUrl = "https://api.elevenlabs.io";
    internal sealed record Voice(string Id, string Name)
    {
        public string DisplayName => $"{Name} ({Id})";
    }

    public async Task<IReadOnlyList<Voice>> GetVoicesAsync(string apiKey, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var voices = new List<Voice>();
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        string? next = null;
        do
        {
            var url = BaseUrl + "/v2/voices?page_size=100&include_total_count=false";
            if (next is not null) url += "&next_page_token=" + Uri.EscapeDataString(next);
            using var request = CreateRequest(HttpMethod.Get, url, apiKey);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            CheckResponse(response);
            using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
            foreach (var voice in json.RootElement.GetProperty("voices").EnumerateArray())
            {
                var id = voice.GetProperty("voice_id").GetString();
                if (!string.IsNullOrWhiteSpace(id))
                    voices.Add(new(id, voice.GetProperty("name").GetString() ?? id));
            }
            if (!json.RootElement.GetProperty("has_more").GetBoolean()) break;
            next = json.RootElement.GetProperty("next_page_token").GetString();
            if (string.IsNullOrEmpty(next) || !tokens.Add(next))
                throw new InvalidDataException(Ui.Translate("ElevenLabs вернул некорректную страницу голосов.", "ElevenLabs returned an invalid voice page."));
        } while (true);
        return voices.DistinctBy(voice => voice.Id).OrderBy(voice => voice.Name).ToArray();
    }

    public async Task SynthesizeAsync(string text, string voice, string model, string apiKey, int rate,
        Stream destination, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(voice) || string.IsNullOrWhiteSpace(model))
            throw new ArgumentException(Ui.Translate("Укажите Voice ID и модель ElevenLabs.", "Enter the ElevenLabs Voice ID and model."));
        using var request = CreateRequest(HttpMethod.Post,
            BaseUrl + "/v1/text-to-speech/" + Uri.EscapeDataString(voice) + "?output_format=mp3_44100_128", apiKey);
        request.Headers.Accept.ParseAdd("audio/mpeg");
        request.Content = JsonContent.Create(new
        {
            text, model_id = model,
            voice_settings = new { speed = Math.Clamp(1 + rate / 100.0, 0.7, 1.2) }
        });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        CheckResponse(response);
        var type = response.Content.Headers.ContentType?.MediaType ?? "";
        if (type.Contains("json", StringComparison.OrdinalIgnoreCase) || type.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Ui.Translate("ElevenLabs вернул текст вместо аудио.", "ElevenLabs returned text instead of audio."));
        using var audio = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var buffer = new byte[16384];
        long length = 0;
        int read;
        while ((read = await audio.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) != 0)
        {
            length += read;
            if (length > 100_000_000)
                throw new InvalidDataException(Ui.Translate("Ответ ElevenLabs превышает 100 МБ.", "The ElevenLabs response exceeds 100 MB."));
            await destination.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
        }
        if (length == 0)
            throw new InvalidDataException(Ui.Translate("ElevenLabs вернул пустое аудио.", "ElevenLabs returned empty audio."));
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string url, string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new ArgumentException(Ui.Translate("Введите ключ API ElevenLabs.", "Enter your ElevenLabs API key."));
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("xi-api-key", apiKey.Trim());
        return request;
    }

    private static void CheckResponse(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        // Do not expose response bodies: they can contain the submitted text or account details.
        var hint = (int)response.StatusCode switch
        {
            401 or 403 => Ui.Translate("Проверьте ключ API и права доступа.", "Check the API key and permissions."),
            402 => Ui.Translate("Проверьте баланс и тариф аккаунта.", "Check the account balance and plan."),
            429 => Ui.Translate("Достигнут лимит запросов или квота аккаунта.", "The request limit or account quota was reached."),
            _ => Ui.Translate("Проверьте модель, Voice ID и доступность сервиса.", "Check the model, Voice ID and service availability.")
        };
        throw new HttpRequestException($"ElevenLabs: HTTP {(int)response.StatusCode}. {hint}", null, response.StatusCode);
    }
}
