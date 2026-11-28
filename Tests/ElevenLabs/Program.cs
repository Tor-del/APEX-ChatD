using System.Net;
using System.Text.Json;
using TwitchChatAgent;

var requests = 0;
using (var http = new HttpClient(new Handler(async (request, ct) =>
{
    requests++;
    Check(request.Headers.GetValues("xi-api-key").Single() == "test-key", "API key header");
    Check(request.Headers.Authorization is null, "No Bearer authorization");
    Check(request.RequestUri!.AbsoluteUri == "https://api.elevenlabs.io/v1/text-to-speech/voice-id?output_format=mp3_44100_128", "Speech URL");
    using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
    Check(json.RootElement.GetProperty("text").GetString() == "Привет!", "Unicode text");
    Check(json.RootElement.GetProperty("model_id").GetString() == "eleven_multilingual_v2", "Model ID");
    Check(json.RootElement.GetProperty("voice_settings").GetProperty("speed").GetDouble() == 1.2, "Speed limited to provider range");
    return new(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
})))
{
    using var audio = new MemoryStream();
    var client = new ElevenLabsSpeechClient(http);
    await client.SynthesizeAsync("Привет!", "voice-id", ElevenLabsSpeechClient.DefaultModel, "test-key", 100, audio, default);
    Check(audio.ToArray().SequenceEqual(new byte[] { 1, 2, 3 }), "Audio copied");
    await Throws<ArgumentException>(() => client.SynthesizeAsync("text", "voice-id", "model", "", 0, audio, default));
    Check(requests == 1, "Missing key rejected before request");
}

var pages = 0;
using (var http = new HttpClient(new Handler((request, ct) =>
{
    pages++;
    Check(request.RequestUri!.AbsolutePath == "/v2/voices", "Voice catalog URL");
    Check(request.Headers.GetValues("xi-api-key").Single() == "test-key", "Catalog authorization");
    if (pages == 2) Check(request.RequestUri.Query.Contains("next_page_token=next%2Bpage"), "Escaped pagination token");
    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent(pages == 1
            ? """{"voices":[{"voice_id":"b","name":"Beta"}],"has_more":true,"next_page_token":"next+page"}"""
            : """{"voices":[{"voice_id":"a","name":"Alpha"},{"voice_id":"b","name":"Beta"}],"has_more":false}""")
    });
})))
{
    var voices = await new ElevenLabsSpeechClient(http).GetVoicesAsync("test-key", default);
    Check(pages == 2 && voices.Select(v => v.Id).SequenceEqual(new[] { "a", "b" }), "All pages sorted and deduplicated");
}

foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.PaymentRequired, HttpStatusCode.TooManyRequests })
{
    using var http = new HttpClient(new Handler((request, ct) => Task.FromResult(new HttpResponseMessage(status)
    {
        Content = new StringContent("private submitted text and secret key")
    })));
    var error = await Throws<HttpRequestException>(() => new ElevenLabsSpeechClient(http).GetVoicesAsync("test-key", default));
    Check(error.StatusCode == status && !error.Message.Contains("private"), "Safe HTTP error with status");
}

foreach (var (body, type) in new[] { ("", "audio/mpeg"), ("{}", "application/json"), ("error", "text/plain") })
{
    using var http = new HttpClient(new Handler((request, ct) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent(body, System.Text.Encoding.UTF8, type)
    })));
    using var audio = new MemoryStream();
    await Throws<InvalidDataException>(() => new ElevenLabsSpeechClient(http).SynthesizeAsync("text", "voice", "model", "test-key", 0, audio, default));
}

using (var http = new HttpClient(new Handler(async (request, ct) =>
{
    await Task.Delay(Timeout.Infinite, ct);
    return new(HttpStatusCode.OK);
})))
{
    using var cancellation = new CancellationTokenSource();
    using var audio = new MemoryStream();
    var task = new ElevenLabsSpeechClient(http).SynthesizeAsync("text", "voice", "model", "test-key", 0, audio, cancellation.Token);
    cancellation.Cancel();
    await Throws<OperationCanceledException>(() => task);
}
Console.WriteLine("ElevenLabs HTTP checks passed: synthesis, authentication, pagination, errors, invalid audio, cancellation.");

static void Check(bool value, string label)
{
    if (!value) throw new Exception(label);
}

static async Task<T> Throws<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T ex) { return ex; }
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
