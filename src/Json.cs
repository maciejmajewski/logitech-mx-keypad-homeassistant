namespace Loupedeck.HomeAssistantPlugin;

using System.Text.Json;

// Tolerant readers over JsonElement. Orca's output and the user's config are
// read field by field, so a missing or mistyped field never throws.
// (No reflection-based deserialisation: the Plugin Service runs plugins in a
// trimmed runtime where it may be switched off.)
internal static class Json
{
    public static JsonElement? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static bool IsObject(this JsonElement? element) => element?.ValueKind == JsonValueKind.Object;

    // The named property, or null when absent, JSON null, or `element` is not an object.
    public static JsonElement? Prop(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value
            : null;

    public static JsonElement? Prop(this JsonElement? element, string name) => element?.Prop(name);

    public static string? AsString(this JsonElement? element) =>
        element?.ValueKind == JsonValueKind.String ? element.Value.GetString() : null;

    public static double? AsNumber(this JsonElement? element) =>
        element?.ValueKind == JsonValueKind.Number ? element.Value.GetDouble() : null;

    public static bool? AsBool(this JsonElement? element) => element?.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    public static string? Str(this JsonElement element, string name) => element.Prop(name).AsString();

    public static double? Num(this JsonElement element, string name) => element.Prop(name).AsNumber();

    public static long? Long(this JsonElement element, string name) => element.Prop(name).AsNumber() is { } n ? (long)n : null;

    public static bool Bool(this JsonElement element, string name, bool fallback = false) => element.Prop(name).AsBool() ?? fallback;

    public static IEnumerable<JsonElement> Items(this JsonElement? element) =>
        element?.ValueKind == JsonValueKind.Array ? element.Value.EnumerateArray() : [];

    public static IEnumerable<JsonElement> Arr(this JsonElement element, string name) => element.Prop(name).Items();

    public static IEnumerable<JsonProperty> Properties(this JsonElement? element) =>
        element?.ValueKind == JsonValueKind.Object ? element.Value.EnumerateObject() : [];
}
