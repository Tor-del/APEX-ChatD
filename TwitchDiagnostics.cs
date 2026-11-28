using System.IO;

namespace TwitchChatAgent;

internal static class TwitchDiagnostics
{
    private static readonly object Gate = new();

    // Only call with fixed event names and numeric protocol data, never tokens,
    // response bodies, URLs, account names or exception messages.
    public static void Write(string entry)
    {
        try
        {
            lock (Gate)
            {
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TwitchChatAgent");
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, "twitch-diagnostics.log");
                if (File.Exists(path) && new FileInfo(path).Length >= 256 * 1024)
                    File.Move(path, path + ".previous", overwrite: true);
                File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} {entry}{Environment.NewLine}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Diagnostics must not interrupt a session, including on a full disk.
        }
    }

    public static void Failure(string stage, Exception error) =>
        Write($"{stage} exception={error.GetType().Name}" +
            (error is System.Net.Http.HttpRequestException { StatusCode: { } status } ? $" http={(int)status}" : ""));
}
