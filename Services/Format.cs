using System.Globalization;

namespace Gambit.Services;

/// <summary>Plain-language formatting helpers for dates, counts and time controls.</summary>
public static class Format
{
    public static string Number(int value) => value.ToString("N0", CultureInfo.CurrentCulture);

    public static string Compact(int value) => value switch
    {
        >= 1_000_000 => $"{value / 1_000_000d:0.#}M",
        >= 10_000 => $"{value / 1_000d:0}K",
        >= 1_000 => $"{value / 1_000d:0.#}K",
        _ => value.ToString(CultureInfo.CurrentCulture),
    };

    public static string Ago(DateTimeOffset? when)
    {
        if (when is null) return "";
        var span = DateTimeOffset.Now - when.Value;
        if (span.TotalSeconds < 0) span = TimeSpan.Zero;
        return span switch
        {
            { TotalMinutes: < 1 } => "just now",
            { TotalMinutes: < 60 } => $"{(int)span.TotalMinutes} min ago",
            { TotalHours: < 24 } => $"{(int)span.TotalHours} h ago",
            { TotalDays: < 2 } => "yesterday",
            { TotalDays: < 7 } => $"{(int)span.TotalDays} days ago",
            _ => when.Value.LocalDateTime.Year == DateTime.Now.Year
                ? when.Value.LocalDateTime.ToString("MMM d", CultureInfo.CurrentCulture)
                : when.Value.LocalDateTime.ToString("MMM d, yyyy", CultureInfo.CurrentCulture),
        };
    }

    public static string MonthYear(DateTimeOffset? when) =>
        when?.LocalDateTime.ToString("MMM yyyy", CultureInfo.CurrentCulture) ?? "";

    public static string TimeLeft(DateTimeOffset? deadline)
    {
        if (deadline is null) return "";
        var span = deadline.Value - DateTimeOffset.Now;
        if (span <= TimeSpan.Zero) return "time is up";
        if (span.TotalDays >= 1) return $"{(int)span.TotalDays} d {span.Hours} h left";
        if (span.TotalHours >= 1) return $"{(int)span.TotalHours} h {span.Minutes} min left";
        return $"{Math.Max(1, span.Minutes)} min left";
    }

    /// <summary>"180+2" → "3+2", "600" → "10 min", "1/86400" → "1 day per move".</summary>
    public static string TimeControl(string tc)
    {
        if (string.IsNullOrEmpty(tc)) return "";
        if (tc.Contains('/'))
        {
            var parts = tc.Split('/');
            if (parts.Length == 2 && int.TryParse(parts[1], out var secs))
            {
                var days = secs / 86400;
                return days == 1 ? "1 day per move" : $"{days} days per move";
            }
            return tc;
        }

        var bits = tc.Split('+');
        if (!int.TryParse(bits[0], out var baseSecs)) return tc;
        string basePart = baseSecs % 60 == 0 ? (baseSecs / 60).ToString(CultureInfo.InvariantCulture) : $"{baseSecs / 60d:0.#}";
        if (bits.Length > 1 && int.TryParse(bits[1], out var inc) && inc > 0)
        {
            return $"{basePart}+{inc}";
        }
        return $"{basePart} min";
    }

    public static string TimeClassName(string timeClass) => timeClass switch
    {
        "rapid" => "Rapid",
        "blitz" => "Blitz",
        "bullet" => "Bullet",
        "daily" => "Daily",
        _ => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(timeClass),
    };

    /// <summary>Segoe Fluent Icons glyph for a time class.</summary>
    public static string TimeClassGlyph(string timeClass) => timeClass switch
    {
        "rapid" => "",     // Stopwatch
        "blitz" => "",     // LightningBolt
        "bullet" => "",    // SpeedHigh
        "daily" => "",     // Calendar
        "tactics" => "",   // Puzzle
        "rush" => "",      // FavoriteStar
        _ => "",           // Game
    };

    public static string ResultReason(string reason) => reason switch
    {
        "checkmated" => "by checkmate",
        "resigned" => "by resignation",
        "timeout" => "on time",
        "abandoned" => "by abandonment",
        "agreed" => "by agreement",
        "repetition" => "by repetition",
        "stalemate" => "by stalemate",
        "insufficient" => "insufficient material",
        "50move" => "50-move rule",
        "timevsinsufficient" => "timeout vs insufficient material",
        _ => "",
    };
}
