namespace Loupedeck.HomeAssistantPlugin;

// Where the plugin's own messages go. The plugin points these at the Plugin
// Service log file on load; until then (and in tests) they are dropped.
internal static class Logger
{
    public static Action<string> InfoSink { get; set; } = _ => { };

    public static Action<string> WarnSink { get; set; } = _ => { };

    public static Action<string> ErrorSink { get; set; } = _ => { };

    public static void Info(string message) => InfoSink(message);

    public static void Warn(string message) => WarnSink(message);

    public static void Error(string message) => ErrorSink(message);
}

internal static class Clock
{
    // Milliseconds since the Unix epoch, the unit Orca reports times in.
    public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
