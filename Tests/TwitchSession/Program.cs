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

using (var globalJson = JsonDocument.Parse("""
    {"data":[
      {"set_id":"moderator","versions":[{"id":"1","image_url_2x":"https://static-cdn.jtvnw.net/badges/v1/mod/2","title":"Moderator"}]},
      {"set_id":"subscriber","versions":[{"id":"6","image_url_2x":"https://static-cdn.jtvnw.net/badges/v1/default/2","title":"Default subscriber"}]},
      {"set_id":"premium","versions":[{"id":"1","image_url_2x":"https://static-cdn.jtvnw.net/badges/v1/prime/2","title":"Prime"}]},
      {"set_id":"unsafe","versions":[{"id":"1","image_url_2x":"https://example.com/image","title":"Ignore"}]}
    ]}
    """))
using (var channelJson = JsonDocument.Parse("""
    {"data":[{"set_id":"subscriber","versions":[{"id":"6","image_url_2x":"https://static-cdn.jtvnw.net/badges/v1/custom/2","title":"Custom subscriber"}]}]}
    """))
using (var messageJson = JsonDocument.Parse("""
    {"badges":[{"set_id":"premium","id":"1"},{"set_id":"subscriber","id":"6"},{"set_id":"moderator","id":"1"},{"set_id":"unknown","id":"1"}]}
    """))
{
    var globals = TwitchBadges.ReadCatalog(globalJson.RootElement, false);
    var channels = TwitchBadges.ReadCatalog(channelJson.RootElement, true);
    if (globals.Count != 3 || !globals[("moderator", "1")].IsChannel || globals[("premium", "1")].IsChannel)
        throw new Exception("Badge catalog must validate URLs and distinguish channel roles from global badges.");
    var catalog = new TwitchBadges();
    typeof(TwitchBadges).GetField("global", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(catalog, globals);
    typeof(TwitchBadges).GetField("channel", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(catalog, channels);
    var worn = catalog.Read(messageJson.RootElement);
    if (worn.Length != 3 || worn[0].SetId != "premium" || worn[1].Title != "Custom subscriber" || !worn[1].IsChannel)
        throw new Exception("Badges must retain message order, prefer channel artwork, and skip unknown badges.");
    using var noBadges = JsonDocument.Parse("{\"badges\":[]}");
    if (catalog.Read(noBadges.RootElement).Length != 0)
        throw new Exception("Badges must not carry over between messages.");
    var preview = TwitchBadges.Preview();
    if (preview.Length != 3 || preview.Count(badge => badge.IsChannel) != 2 || preview.Count(badge => badge.IsSystem) != 1)
        throw new Exception("Offline preview must demonstrate both modes.");
    foreach (var systemId in new[] { "moderator", "broadcaster", "vip", "artist", "staff", "admin", "global_mod" })
        if (!TwitchBadges.IsSystemBadge(systemId)) throw new Exception("Missing system role: " + systemId);
    foreach (var channelId in new[] { "subscriber", "founder", "bits", "sub-gifter" })
        if (TwitchBadges.IsSystemBadge(channelId)) throw new Exception("Channel support must not be a system badge.");
    if (!globals[("moderator", "1")].IsSystem || globals[("subscriber", "6")].IsSystem || globals[("premium", "1")].IsSystem)
        throw new Exception("Serialized badge metadata must distinguish system roles from channel and global badges.");
}
Console.WriteLine("Passed Twitch badge catalog, precedence, filtering metadata, and preview cases.");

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
