using System.Net;
using System.Text.Json;
using ScreenReader.Speech;
using TwitchChatAgent;

SpeechText.UseEnglish = true;
const string Endpoint = "https://tts.example/proxy/v1/audio/speech?api-version=test";
var calls = new List<string>();
using (var http = new HttpClient(new Handler((request, ct) =>
{
    calls.Add(request.RequestUri!.PathAndQuery);
    Check(request.Headers.Authorization?.ToString() == "Bearer secret", "Bearer authentication");
    return Task.FromResult(request.RequestUri.AbsolutePath.EndsWith("/audio/voices")
        ? new HttpResponseMessage(HttpStatusCode.NotFound)
        : Json("""{"voices":["beta",{"id":"alpha","name":"Alpha"},"beta"]}"""));
})))
{
    var entries = await new CompatibleTtsCatalog(http).GetVoicesAsync(Endpoint, "", "secret", "tts-1", default);
    Check(calls.SequenceEqual(new[] { "/proxy/v1/audio/voices?api-version=test", "/proxy/v1/voices?api-version=test" }), "Prefix, query and fallback URLs");
    Check(entries.Select(item => item.Id).SequenceEqual(new[] { "alpha", "beta" }), "Sorted, unique voice IDs");
    Check(entries[0].DisplayName == "Alpha (alpha)", "Display name preserves ID");
}

foreach (var body in new[]
{
    """{"data":[{"id":"model-1","object":"model"}]}""",
    """{"models":[{"model_id":"model-1","name":"Friendly model"}]}""",
    """["model-1"]"""
})
{
    using var http = new HttpClient(new Handler((request, ct) =>
    {
        Check(request.RequestUri!.PathAndQuery == "/proxy/v1/models?api-version=test", "Models URL");
        Check(request.Headers.Authorization is null, "Optional authentication");
        return Task.FromResult(Json(body));
    }));
    var models = await new CompatibleTtsCatalog(http).GetModelsAsync(Endpoint, "", default);
    Check(models.Single().Id == "model-1", "Models response parsing");
}

using (var http = new HttpClient(new Handler((request, ct) =>
{
    Check(request.RequestUri!.AbsoluteUri == "https://tts.example/custom/voices?model=test", "Explicit catalog URL");
    return Task.FromResult(Json("""{"voices":[{"voice_id":"custom","name":"Custom voice"}]}"""));
})))
{
    var entries = await new CompatibleTtsCatalog(http).GetVoicesAsync(Endpoint, "https://tts.example/custom/voices?model=test", "", "model", default);
    Check(entries.Single().Id == "custom", "Voice ID object parsing");
}

using (var http = new HttpClient(new Handler((request, ct) => throw new Exception("Unexpected HTTP request"))))
{
    var catalog = new CompatibleTtsCatalog(http);
    Check((await catalog.GetVoicesAsync("https://api.openai.com/v1/audio/speech", "", "", "tts-1", default)).Count == 9, "OpenAI legacy model voices");
    Check((await catalog.GetVoicesAsync("https://api.openai.com/v1/audio/speech", "", "", "gpt-4o-mini-tts", default)).Count == 13, "OpenAI built-in voices");
    await Throws<ArgumentException>(() => catalog.GetModelsAsync("file:///tmp/tts", "", default));
    await Throws<ArgumentException>(() => catalog.GetModelsAsync("https://user:password@tts.example/v1/audio/speech", "", default));
}

foreach (var code in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.TooManyRequests, HttpStatusCode.InternalServerError })
{
    var count = 0;
    using var http = new HttpClient(new Handler((request, ct) =>
    {
        count++;
        return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent("secret private details") });
    }));
    var error = await Throws<HttpRequestException>(() => new CompatibleTtsCatalog(http).GetVoicesAsync(Endpoint, "", "secret", "model", default));
    Check(error.StatusCode == code && count == 1 && !error.Message.Contains("secret"), "No fallback on authorization/service errors or private body exposure");
}

foreach (var body in new[] { "<html>not JSON</html>", "{}", """{"voices":[42]}""" })
{
    using var http = new HttpClient(new Handler((request, ct) => Task.FromResult(Json(body))));
    await Throws<InvalidDataException>(() => new CompatibleTtsCatalog(http).GetVoicesAsync(Endpoint, "", "", "model", default));
}

using (var http = new HttpClient(new Handler((request, ct) => Task.FromResult(Json("""{"voices":[]}""")))))
    Check((await new CompatibleTtsCatalog(http).GetVoicesAsync(Endpoint, "", "", "model", default)).Count == 0, "Empty catalog");

using (var http = new HttpClient(new Handler((request, ct) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)))))
    await Throws<InvalidOperationException>(() => new CompatibleTtsCatalog(http).GetVoicesAsync(Endpoint, "", "", "model", default));

using (var http = new HttpClient(new Handler(async (request, ct) =>
{
    await Task.Delay(Timeout.Infinite, ct);
    return Json("[]");
})))
{
    using var cancel = new CancellationTokenSource();
    var task = new CompatibleTtsCatalog(http).GetModelsAsync(Endpoint, "", cancel.Token);
    cancel.Cancel();
    await Throws<OperationCanceledException>(() => task);
}

Console.WriteLine("Compatible TTS catalog checks passed: URLs, models, voices, formats, authentication, fallback, errors, cancellation.");

foreach (var (language, expected) in new (string, string?)[]
{
    ("", null), ("  ", null), ("en", "en"), (" pt-BR ", "pt-BR"), ("Russian", "Russian")
})
{
    using var http = new HttpClient(new Handler(async (request, ct) =>
    {
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var json = body.RootElement;
        var hasLanguage = json.TryGetProperty("language", out var value);
        Check(expected is null ? !hasLanguage : hasLanguage && value.GetString() == expected, "Optional speech language");
        Check(request.Method == HttpMethod.Post && json.GetProperty("model").GetString() == "tts-1" &&
            json.GetProperty("input").GetString() == "Hello" && json.GetProperty("voice").GetString() == "alloy" &&
            json.GetProperty("response_format").GetString() == "mp3" && json.GetProperty("speed").GetDouble() == 1.25,
            "Compatible speech request");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1]) };
    }));
    using var client = new OpenAiSpeechClient(new(Endpoint, "tts-1", ""), http);
    await foreach (var chunk in client.StreamAsync(new("Hello", "alloy", language, 25), default))
        Check(chunk.Length == 1, "Compatible speech response");
}

Console.WriteLine("Compatible TTS speech request checks passed: language presets, manual values and omission.");

const string HubEndpoint = "http://127.0.0.1:8890/v1/audio/speech";
const string RyanVoice = "studio-00000000000000000000000000000001";
const string HubSample = "Привет! Это проверка голоса Qwen Ryan через локальный Hub.";
byte[] pcm = [0x00, 0x00, 0xFF, 0x7F];
using (var http = new HttpClient(new Handler(async (request, ct) =>
{
    using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
    var json = body.RootElement;
    Check(request.Method == HttpMethod.Post && request.RequestUri?.AbsoluteUri == HubEndpoint &&
        request.Headers.Authorization?.ToString() == "Bearer test-key", "Local Hub URL and authentication");
    Check(json.EnumerateObject().Count() == 5 && json.GetProperty("model").GetString() == "qwen3-tts" &&
        json.GetProperty("input").GetString() == HubSample && json.GetProperty("voice").GetString() == RyanVoice &&
        json.GetProperty("language").GetString() == "ru" && json.GetProperty("response_format").GetString() == "pcm",
        "Local Hub PCM request matches the PowerShell request");
    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(pcm) };
})))
{
    using var client = new OpenAiSpeechClient(new(HubEndpoint, "qwen3-tts", "test-key", SpeechAudioFormat.Pcm), http);
    using var audio = new MemoryStream();
    await foreach (var chunk in client.StreamAsync(new(HubSample, RyanVoice, "ru", 0), default))
        audio.Write(chunk);
    Check(client.AudioFormat == SpeechAudioFormat.Pcm && audio.ToArray().SequenceEqual(pcm), "PCM response bytes");
}

foreach (var silence in new[] { false, true })
{
    using var http = new HttpClient(new Handler((request, ct) =>
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(silence ? pcm : [0]) };
        if (silence) response.Headers.Add("X-PCM-Source", "silence");
        return Task.FromResult(response);
    }));
    using var client = new OpenAiSpeechClient(new(HubEndpoint, "qwen3-tts", "", SpeechAudioFormat.Pcm), http);
    var error = await Throws<InvalidDataException>(async () =>
    {
        await foreach (var _ in client.StreamAsync(new(HubSample, RyanVoice, "ru", 0), default)) { }
    });
    Check(error.Message.Contains(silence ? "silence" : "PCM sample", StringComparison.Ordinal), "Invalid PCM response");
}

Console.WriteLine("Compatible TTS PCM checks passed: Hub request, response bytes, fallback silence and incomplete samples.");

const string AdditionalParameters = """
    {
      "instructions": "Speak slowly",
      "maxTokens": 128,
      "stream": false,
      "seed": null,
      "sampling": { "temperature": 0.6 },
      "stops": [".", "!"]
    }
    """;
using (var http = new HttpClient(new Handler(async (request, ct) =>
{
    using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
    using var additional = JsonDocument.Parse(AdditionalParameters);
    var json = body.RootElement;
    foreach (var parameter in additional.RootElement.EnumerateObject())
        Check(JsonElement.DeepEquals(json.GetProperty(parameter.Name), parameter.Value), $"Preserved JSON value for {parameter.Name}");
    Check(json.GetProperty("input").GetString() == "Hello" && json.GetProperty("language").GetString() == "en",
        "Standard fields are sent alongside additional fields");
    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1]) };
})))
{
    OpenAiSpeechClient.ValidateAdditionalParameters(AdditionalParameters);
    using var client = new OpenAiSpeechClient(new(Endpoint, "tts-1", "") { AdditionalParametersJson = AdditionalParameters }, http);
    await foreach (var chunk in client.StreamAsync(new("Hello", "alloy", "en", 0), default))
        Check(chunk.Length == 1, "Compatible speech with additional fields");
}

foreach (var json in new[] { "{", "[]", "null", """{"VOICE":"override"}""", """{"language":"en"}""", """{"seed":1,"seed":2}""" })
{
    await Throws<ArgumentException>(() =>
    {
        OpenAiSpeechClient.ValidateAdditionalParameters(json);
        return Task.CompletedTask;
    });
}

Console.WriteLine("Compatible TTS special parameter checks passed: JSON types, top-level merge and validation.");

static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
{
    Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
};
static void Check(bool condition, string label)
{
    if (!condition) throw new Exception(label);
}
static async Task<T> Throws<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T error) { return error; }
    throw new Exception($"Expected {typeof(T).Name}");
}
sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct);
}
namespace TwitchChatAgent
{
    internal static class Ui
    {
        public static string Translate(string russian, string english) => english;
    }
}
