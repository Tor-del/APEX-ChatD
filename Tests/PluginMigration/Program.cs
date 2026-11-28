using System.Text.Json;
using TwitchChatAgent;

var root = Path.Combine(Path.GetTempPath(), "APEX-PluginMigration-" + Guid.NewGuid().ToString("N"));
try
{
    var user = Path.Combine(root, "user");
    var app = Path.Combine(root, "app");
    var state = Path.Combine(user, "plugins.json");
    Package(app, "BundledPlugins", "updater", "old");
    Package(app, "Plugins", "updater", "new");
    Package(app, "BundledPlugins", "edge", "edge");
    Package(user, "Plugins", "custom", "custom");
    Package(user, "Plugins", "disabled", "disabled");
    Package(user, "Plugins", "removed", "removed");
    Package(user, "Plugins", "unreviewed", "unreviewed");
    Package(app, "Plugins", "already-new", "new");
    File.WriteAllText(state, """
        {
          "bundle/updater": {"enabled":false,"removed":false},
          "bundle/edge": {"enabled":false,"removed":true},
          "user/custom": {"enabled":true,"removed":false},
          "user/disabled": {"enabled":false,"removed":false},
          "user/removed": {"enabled":false,"removed":true},
          "already-new": {"enabled":false,"removed":false},
          "user/already-new": {"enabled":true,"removed":false},
          "user/../escape": {"enabled":true,"removed":false}
        }
        """);
    PluginStorageMigration.Run(user, app);
    var saved = JsonSerializer.Deserialize<Dictionary<string, PluginPreference>>(File.ReadAllText(state),
        new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    Check(File.ReadAllText(Path.Combine(app, "Plugins", "updater", "nested", "payload")) == "new", "Installer package wins");
    Check(!saved["updater"].Enabled && !saved["disabled"].Enabled, "Disabled states preserved");
    Check(saved["edge"] == new PluginPreference(true, false), "Old bundled removal used old default");
    Check(saved["custom"].Enabled && !saved["unreviewed"].Enabled, "User consent preserved");
    Check(!saved["already-new"].Enabled, "New preference wins");
    Check(!saved.ContainsKey("../escape"), "Invalid old keys ignored");
    Check(!Directory.Exists(Path.Combine(app, "Plugins", "removed")), "Removed user package stays removed");
    Check(File.Exists(Path.Combine(user, "Plugins", "custom", "nested", "payload")), "Original retained for rollback");
    Directory.Delete(Path.Combine(app, "Plugins", "custom"), recursive: true);
    PluginStorageMigration.Run(user, app);
    Check(!Directory.Exists(Path.Combine(app, "Plugins", "custom")), "Second launch does not resurrect removed package");

    var retryApp = Path.Combine(root, "retry");
    Package(retryApp, "BundledPlugins", "retry", "retry");
    Directory.CreateDirectory(Path.Combine(retryApp, "Plugins"));
    var obstruction = Path.Combine(retryApp, "Plugins", "retry");
    File.WriteAllText(obstruction, "blocked");
    var before = File.ReadAllText(state);
    try { PluginStorageMigration.Run(user, retryApp); throw new Exception("Expected copy failure"); }
    catch (IOException) { }
    Check(before == File.ReadAllText(state), "Failed copy preserves preferences");
    Check(!File.Exists(Path.Combine(retryApp, "Plugins", ".legacy-migrated")), "Failed migration can retry");
    File.Delete(obstruction);
    PluginStorageMigration.Run(user, retryApp);
    Check(File.Exists(Path.Combine(retryApp, "Plugins", "retry", "nested", "payload")), "Retry completes");
    Console.WriteLine("All plugin migration checks passed.");
}
finally
{
    if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
}

static void Package(string root, string folder, string id, string content)
{
    var path = Path.Combine(root, folder, id, "nested");
    Directory.CreateDirectory(path);
    File.WriteAllText(Path.Combine(path, "payload"), content);
}

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    Console.WriteLine("PASS: " + message);
}
