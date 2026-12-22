namespace Loupedeck.HomeAssistantPlugin.Tests;

using System.Text.Json;

internal static class J
{
    // A JsonElement from JSON text.
    public static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    public static EntitySpec Spec(string entity, string? label = null, string? icon = null, string? service = null, string? data = null) =>
        new(entity, label, icon, service, data == null ? null : Parse(data));

    public static EntityState State(string entity, string state, string attributes = "{}") => new(entity, state, Parse(attributes));

    public static Config Config(string json) => Loupedeck.HomeAssistantPlugin.Config.Normalize(Parse(json));

    public static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "home-assistant-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}

// Records what the keys ask Home Assistant to do.
internal sealed class FakeCaller : ICaller
{
    public List<string> Calls { get; } = [];

    public Task CallService(string domain, string service, string entityId, JsonElement? data = null)
    {
        this.Calls.Add($"{domain}.{service} {entityId} {data?.GetRawText() ?? "{}"}");
        return Task.CompletedTask;
    }

    public void Reconnect() => this.Calls.Add("reconnect");
}
