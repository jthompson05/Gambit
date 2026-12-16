namespace Gambit.Services;

public sealed record Destination(string Key, string Label, string Glyph, string? Url, string Command, string[] PathPrefixes)
{
    public bool IsNative => Url is null;

    public bool Matches(Uri uri) =>
        PathPrefixes.Any(p => p == "/"
            ? uri.AbsolutePath is "/" or ""
            : uri.AbsolutePath.StartsWith(p, StringComparison.OrdinalIgnoreCase));
}

file static class UriExtensions
{
    // chess.com sends /play/daily to /play/online/new?...opponent=daily
    public static bool IsDailyPlay(this Uri uri) =>
        uri.AbsolutePath.StartsWith("/play/online", StringComparison.OrdinalIgnoreCase)
        && uri.Query.Contains("daily", StringComparison.OrdinalIgnoreCase);
}

public static class Destinations
{
    public const string ChessCom = "https://www.chess.com";

    public static IReadOnlyList<Destination> Main { get; } =
    [
        new("home", "Home", "", $"{ChessCom}/home", "nav:home", ["/home", "/"]),
        new("play", "Play online", "", $"{ChessCom}/play/online", "nav:play", ["/play/online", "/game/live", "/live"]),
        new("bots", "Play bots", "", $"{ChessCom}/play/computer", "nav:bots", ["/play/computer", "/game/computer"]),
        new("puzzles", "Puzzles", "", $"{ChessCom}/puzzles", "nav:puzzles", ["/puzzles", "/puzzle"]),
        new("daily", "Daily games", "", $"{ChessCom}/play/daily", "nav:daily", ["/play/daily", "/game/daily"]),
        new("learn", "Learn", "", $"{ChessCom}/learn", "nav:learn", ["/learn", "/lessons", "/lesson", "/courses", "/drills"]),
        new("analysis", "Analysis board", "", $"{ChessCom}/analysis", "nav:analysis", ["/analysis"]),
        new("stats", "My stats", "", null, "nav:stats", []),
    ];

    public static Destination? ByKey(string key) => Main.FirstOrDefault(d => d.Key == key);

    public static Destination? ByCommand(string command) => Main.FirstOrDefault(d => d.Command == command);

    public static Destination? ForUri(Uri uri)
    {
        if (!IsChessCom(uri)) return null;
        if (uri.IsDailyPlay()) return ByKey("daily");
        return Main.FirstOrDefault(d => !d.IsNative && d.Matches(uri));
    }

    public static bool IsChessCom(Uri uri) =>
        uri.Host.Equals("chess.com", StringComparison.OrdinalIgnoreCase)
        || uri.Host.EndsWith(".chess.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>Sign-in providers that must open inside the app so the login completes.</summary>
    public static bool IsSignInProvider(Uri uri) =>
        new[] { "google.com", "apple.com", "facebook.com", "gstatic.com", "googleusercontent.com" }
            .Any(d => uri.Host.Equals(d, StringComparison.OrdinalIgnoreCase)
                   || uri.Host.EndsWith("." + d, StringComparison.OrdinalIgnoreCase));
}
