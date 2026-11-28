using System.IO;
using System.Text.Json;

namespace TwitchChatAgent;

internal sealed record PluginPreference(bool Enabled, bool Removed);

internal static class PluginStorageMigration
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void Run(string userRoot, string appRoot)
    {
        var packages = Path.Combine(appRoot, "Plugins");
        var marker = Path.Combine(packages, ".legacy-migrated");
        if (Directory.Exists(packages)) RejectLink(packages);
        if (File.Exists(marker)) return;

        var statePath = Path.Combine(userRoot, "plugins.json");
        var preferences = new Dictionary<string, PluginPreference>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(statePath))
        {
            var saved = JsonSerializer.Deserialize<Dictionary<string, PluginPreference>>(File.ReadAllBytes(statePath), Json);
            if (saved is not null)
                foreach (var (key, value) in saved)
                    if (value is not null) preferences[key] = value;
        }

        // Bundled packages had priority in the old loader. Never overwrite a
        // package supplied by the new installer with an older legacy copy.
        Migrate(Path.Combine(appRoot, "BundledPlugins"), "bundle/", bundled: true);
        Migrate(Path.Combine(userRoot, "Plugins"), "user/", bundled: false);
        // Also preserve preferences when the installer already supplied the
        // package but its previous directory no longer exists.
        foreach (var prefix in new[] { "bundle/", "user/" })
            foreach (var (key, value) in preferences.ToArray())
                if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    var name = key[prefix.Length..];
                    if (!ValidName(name)) continue;
                    preferences.TryAdd(name, prefix == "bundle/" && value.Removed
                        ? new(true, false) : value);
                }

        Directory.CreateDirectory(packages);
        Directory.CreateDirectory(userRoot);
        File.WriteAllBytes(statePath + ".tmp", JsonSerializer.SerializeToUtf8Bytes(preferences, Json));
        File.Move(statePath + ".tmp", statePath, overwrite: true);
        // Keep legacy keys and files for rollback. The marker prevents removed
        // plugins from being copied back on subsequent launches.
        File.WriteAllText(marker, "1");

        void Migrate(string source, string prefix, bool bundled)
        {
            if (!Directory.Exists(source)) return;
            RejectLink(source);
            foreach (var directory in Directory.EnumerateDirectories(source))
            {
                RejectLink(directory);
                var name = Path.GetFileName(directory);
                if (!ValidName(name)) continue;
                preferences.TryGetValue(prefix + name, out var old);
                if (!bundled && old?.Removed == true) continue;
                var destination = Path.Combine(packages, name);
                if (!Directory.Exists(destination))
                {
                    Directory.CreateDirectory(packages);
                    var stage = Path.Combine(packages, ".migration-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        Copy(directory, stage);
                        Directory.Move(stage, destination);
                    }
                    finally
                    {
                        if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
                    }
                }
                // Unreviewed user packages with no saved preference were off.
                preferences.TryAdd(name, bundled
                    ? old is { Removed: false } ? old : new(true, false)
                    : old ?? new(false, false));
            }
        }
    }

    private static bool ValidName(string name) => name.Length > 0 && name is not "." and not ".." &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static void Copy(string source, string destination)
    {
        RejectLink(source);
        Directory.CreateDirectory(destination);
        foreach (var path in Directory.EnumerateFileSystemEntries(source))
        {
            RejectLink(path);
            var target = Path.Combine(destination, Path.GetFileName(path));
            if (Directory.Exists(path)) Copy(path, target);
            else File.Copy(path, target);
        }
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Legacy plugin packages cannot contain links.");
    }
}
