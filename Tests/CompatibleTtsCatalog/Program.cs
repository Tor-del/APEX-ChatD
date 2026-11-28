using System.Net;
using TwitchChatAgent;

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
