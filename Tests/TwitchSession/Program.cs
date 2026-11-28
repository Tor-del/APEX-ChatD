using System.Reflection;
using System.Text.Json;
using TwitchChatAgent;

var method = typeof(TwitchClient).GetMethod("ReadWelcomeTimeout", BindingFlags.Static | BindingFlags.NonPublic)!;
int Read(string session, int? previous = null, string type = "\"session_welcome\"")
{
    using var json = JsonDocument.Parse("{\"metadata\":{\"message_type\":" + type + "},\"payload\":{\"session\":" + session + "}}");
    try { return (int)method.Invoke(null, [json.RootElement, previous])!; }
    catch (TargetInvocationException ex) { throw ex.InnerException!; }
}
void Expect(int expected, string session, int? previous = null)
{
    var actual = Read(session, previous);
    if (actual != expected) throw new Exception($"Expected {expected}, got {actual}");
}
void Reject(string session, int? previous = null, string type = "\"session_welcome\"")
{
    try { Read(session, previous, type); }
    catch (IOException) { return; }
    throw new Exception("Malformed welcome must trigger a reconnect (IOException).");
}

Expect(10, "{\"keepalive_timeout_seconds\":10}");
Expect(600, "{\"keepalive_timeout_seconds\":600}", 10);
Expect(30, "{\"keepalive_timeout_seconds\":null}", 30);
Expect(30, "{}", 30);
Reject("{\"keepalive_timeout_seconds\":null}");
Reject("{}");
Reject("{\"keepalive_timeout_seconds\":\"10\"}", 30);
Reject("{\"keepalive_timeout_seconds\":0}", 30);
Reject("{\"keepalive_timeout_seconds\":601}", 30);
Reject("{\"keepalive_timeout_seconds\":10}", 30, "\"session_reconnect\"");
Reject("{\"keepalive_timeout_seconds\":10}", 30, "123");
Reject("null", 30);
Console.WriteLine("Passed 12 Twitch welcome/reconnect regression cases.");

namespace TwitchChatAgent
{
    internal static class Ui
    {
        public static string T(string text) => text;
        public static string F(string text, params object?[] args) => string.Format(text, args);
    }
    internal sealed record ChatMessagePart
    {
        public static ChatMessagePart[] Read(JsonElement _) => [];
    }
}
