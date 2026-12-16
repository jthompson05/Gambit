using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace Gambit.Services;

public sealed record PlayerProfile(
    string Username,
    string DisplayName,
    string? Name,
    string? Title,
    string? AvatarUrl,
    string ProfileUrl,
    string? CountryCode,
    string? CountryName,
    int Followers,
    DateTimeOffset? Joined,
    DateTimeOffset? LastOnline,
    string? League);

public sealed record RatingStat(
    string Key,
    int? Rating,
    int? Best,
    DateTimeOffset? BestDate,
    int Wins,
    int Losses,
    int Draws);

public sealed record PlayerStats(IReadOnlyList<RatingStat> Ratings, int? PuzzleRushBest);

public enum GameResult { Win, Loss, Draw }

public sealed record GameSummary(
    string Url,
    string TimeClass,
    string TimeControl,
    DateTimeOffset EndTime,
    bool PlayedWhite,
    GameResult Result,
    string ResultReason,
    string Opponent,
    int OpponentRating,
    int MyRating,
    string? Opening,
    double? MyAccuracy);

public sealed record DailyGame(string Url, string Opponent, bool MyTurn, DateTimeOffset? MoveBy, DateTimeOffset? LastActivity);

/// <summary>
/// Client for chess.com's public, read-only Published-Data API (api.chess.com/pub).
/// No sign-in or key is needed. Requests are made one at a time, as the API asks.
/// </summary>
public static class ChessComApi
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly SemaphoreSlim Serial = new(1, 1);

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Gambit", "1.0"));
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("(unofficial desktop client)"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    public static bool IsValidUsername(string? text) =>
        !string.IsNullOrWhiteSpace(text)
        && text.Trim().Length is >= 3 and <= 25
        && text.Trim().All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    private static async Task<JsonNode?> GetAsync(string url, CancellationToken ct)
    {
        await Serial.WaitAsync(ct);
        try
        {
            using var response = await Http.GetAsync(url, ct);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                return null;
            }
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                await Task.Delay(1500, ct);
                using var retry = await Http.GetAsync(url, ct);
                retry.EnsureSuccessStatusCode();
                return JsonNode.Parse(await retry.Content.ReadAsStringAsync(ct));
            }
            response.EnsureSuccessStatusCode();
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
        }
        finally
        {
            Serial.Release();
        }
    }

    private static string Player(string username) =>
        $"https://api.chess.com/pub/player/{Uri.EscapeDataString(username.Trim().ToLowerInvariant())}";

    public static async Task<PlayerProfile?> GetProfileAsync(string username, CancellationToken ct = default)
    {
        var j = await GetAsync(Player(username), ct);
        if (j is null) return null;

        string? countryCode = j["country"]?.GetValue<string>()?.Split('/').LastOrDefault();
        var user = j["username"]?.GetValue<string>() ?? username;
        var name = j["name"]?.GetValue<string>();
        return new PlayerProfile(
            Username: user,
            DisplayName: string.IsNullOrWhiteSpace(name) ? user : name!,
            Name: name,
            Title: j["title"]?.GetValue<string>(),
            AvatarUrl: j["avatar"]?.GetValue<string>(),
            ProfileUrl: j["url"]?.GetValue<string>() ?? $"https://www.chess.com/member/{user}",
            CountryCode: countryCode,
            CountryName: CountryName(countryCode),
            Followers: j["followers"]?.GetValue<int>() ?? 0,
            Joined: FromUnix(j["joined"]),
            LastOnline: FromUnix(j["last_online"]),
            League: j["league"]?.GetValue<string>());
    }

    public static async Task<PlayerStats?> GetStatsAsync(string username, CancellationToken ct = default)
    {
        var j = await GetAsync(Player(username) + "/stats", ct);
        if (j is null) return null;

        var list = new List<RatingStat>();
        foreach (var key in new[] { "chess_rapid", "chess_blitz", "chess_bullet", "chess_daily" })
        {
            var node = j[key];
            if (node is null) continue;
            list.Add(new RatingStat(
                key,
                node["last"]?["rating"]?.GetValue<int>(),
                node["best"]?["rating"]?.GetValue<int>(),
                FromUnix(node["best"]?["date"]),
                node["record"]?["win"]?.GetValue<int>() ?? 0,
                node["record"]?["loss"]?.GetValue<int>() ?? 0,
                node["record"]?["draw"]?.GetValue<int>() ?? 0));
        }

        var tactics = j["tactics"];
        if (tactics?["highest"]?["rating"] is { } highest)
        {
            list.Add(new RatingStat("tactics", highest.GetValue<int>(), highest.GetValue<int>(),
                FromUnix(tactics["highest"]?["date"]), 0, 0, 0));
        }

        int? rush = j["puzzle_rush"]?["best"]?["score"]?.GetValue<int>();
        return new PlayerStats(list, rush);
    }

    /// <summary>Most recent finished games, newest first, from the latest monthly archives.</summary>
    public static async Task<IReadOnlyList<GameSummary>> GetRecentGamesAsync(string username, int count, CancellationToken ct = default)
    {
        var archives = await GetAsync(Player(username) + "/games/archives", ct);
        var months = archives?["archives"]?.AsArray().Select(n => n!.GetValue<string>()).Reverse().ToList() ?? [];

        var games = new List<GameSummary>();
        foreach (var month in months.Take(3))
        {
            var j = await GetAsync(month, ct);
            foreach (var g in j?["games"]?.AsArray() ?? [])
            {
                if (g is not null && ParseGame(g, username) is { } summary)
                {
                    games.Add(summary);
                }
            }
            if (games.Count >= count) break;
        }

        return games.OrderByDescending(g => g.EndTime).Take(count).ToList();
    }

    /// <summary>The player's ongoing daily (correspondence) games.</summary>
    public static async Task<IReadOnlyList<DailyGame>> GetDailyGamesAsync(string username, CancellationToken ct = default)
    {
        var j = await GetAsync(Player(username) + "/games", ct);
        var me = username.Trim().ToLowerInvariant();
        var result = new List<DailyGame>();
        foreach (var g in j?["games"]?.AsArray() ?? [])
        {
            if (g is null) continue;
            var white = (g["white"]?.GetValue<string>() ?? "").Split('/').Last();
            var black = (g["black"]?.GetValue<string>() ?? "").Split('/').Last();
            var turn = g["turn"]?.GetValue<string>() ?? "";
            bool iAmWhite = string.Equals(white, me, StringComparison.OrdinalIgnoreCase);
            bool myTurn = (iAmWhite && turn == "white") || (!iAmWhite && turn == "black");
            result.Add(new DailyGame(
                g["url"]?.GetValue<string>() ?? "",
                iAmWhite ? black : white,
                myTurn,
                FromUnix(g["move_by"]),
                FromUnix(g["last_activity"])));
        }
        return result;
    }

    private static GameSummary? ParseGame(JsonNode g, string username)
    {
        var white = g["white"];
        var black = g["black"];
        if (white is null || black is null) return null;

        bool playedWhite = string.Equals(white["username"]?.GetValue<string>(), username.Trim(), StringComparison.OrdinalIgnoreCase);
        var me = playedWhite ? white : black;
        var them = playedWhite ? black : white;
        var myResult = me["result"]?.GetValue<string>() ?? "";
        var theirResult = them["result"]?.GetValue<string>() ?? "";

        var result = myResult switch
        {
            "win" => GameResult.Win,
            "agreed" or "repetition" or "stalemate" or "insufficient" or "50move" or "timevsinsufficient" => GameResult.Draw,
            _ => GameResult.Loss,
        };

        double? accuracy = g["accuracies"]?[playedWhite ? "white" : "black"]?.GetValue<double>();

        return new GameSummary(
            Url: g["url"]?.GetValue<string>() ?? "",
            TimeClass: g["time_class"]?.GetValue<string>() ?? "",
            TimeControl: g["time_control"]?.GetValue<string>() ?? "",
            EndTime: FromUnix(g["end_time"]) ?? DateTimeOffset.MinValue,
            PlayedWhite: playedWhite,
            Result: result,
            ResultReason: result == GameResult.Win ? theirResult : myResult,
            Opponent: them["username"]?.GetValue<string>() ?? "?",
            OpponentRating: them["rating"]?.GetValue<int>() ?? 0,
            MyRating: me["rating"]?.GetValue<int>() ?? 0,
            Opening: OpeningName(g["eco"]?.GetValue<string>()),
            MyAccuracy: accuracy);
    }

    /// <summary>"https://www.chess.com/openings/Sicilian-Defense-Old-Sicilian-2...Nc6" → "Sicilian Defense Old Sicilian".</summary>
    private static string? OpeningName(string? ecoUrl)
    {
        if (string.IsNullOrEmpty(ecoUrl)) return null;
        var slug = ecoUrl.TrimEnd('/').Split('/').Last();
        var words = slug.Split('-')
            .TakeWhile(w => w.Length > 0 && !char.IsDigit(w[0]) && !w.Contains("..."))
            .ToList();
        return words.Count == 0 ? null : Uri.UnescapeDataString(string.Join(' ', words));
    }

    private static string? CountryName(string? code)
    {
        if (string.IsNullOrEmpty(code)) return null;
        return code.ToUpperInvariant() switch
        {
            "XE" => "England",
            "XS" => "Scotland",
            "XW" => "Wales",
            "XX" => null,
            _ => TryRegion(code),
        };

        static string? TryRegion(string code)
        {
            try { return new RegionInfo(code).DisplayName; }
            catch { return null; }
        }
    }

    private static DateTimeOffset? FromUnix(JsonNode? node)
    {
        try
        {
            var seconds = node?.GetValue<long>();
            return seconds is > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds.Value) : null;
        }
        catch
        {
            return null;
        }
    }
}
