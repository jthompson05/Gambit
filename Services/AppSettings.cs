using System.Text.Json;

namespace Gambit.Services;

public static class AppPaths
{
    public const string ProjectUrl = "https://github.com/jthompson05/Gambit";

    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Gambit" + Profile.Suffix);

    public static string WebViewData => Path.Combine(Root, "WebView2");
    public static string Extensions => Path.Combine(Root, "Extensions");
    public static string SettingsFile => Path.Combine(Root, "settings.json");
    public static string LogFile => Path.Combine(Root, "gambit.log");
    public static string Asset(string name) => Path.Combine(AppContext.BaseDirectory, "Assets", name);
}

/// <summary>
/// Debug builds only: set GAMBIT_PROFILE (letters and digits) to run a second, separate copy
/// with its own sign-in and settings (%LOCALAPPDATA%\Gambit-name), for example to test or take
/// screenshots signed out while your everyday copy stays open. Release builds ignore it.
/// </summary>
public static class Profile
{
    public static string Suffix { get; } = Read();

    private static string Read()
    {
#if DEBUG
        var name = Environment.GetEnvironmentVariable("GAMBIT_PROFILE");
        if (!string.IsNullOrEmpty(name) && name.All(char.IsAsciiLetterOrDigit)) return "-" + name;
#endif
        return "";
    }
}

public sealed class WindowPlacement
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; }
}

public sealed class AppSettings
{
    public string Username { get; set; } = "";

    // Appearance
    public string Theme { get; set; } = "System";      // System | Light | Dark
    public string Backdrop { get; set; } = "Mica";     // Mica | MicaAlt | Acrylic
    public bool HideSiteMenu { get; set; } = true;     // hide chess.com's own sidebar
    public bool FluentSiteTheme { get; set; } = true;  // restyle chess.com in Fluent, light or dark

    // Window
    public bool CloseToTray { get; set; }
    public bool RestoreLastPage { get; set; } = true;
    public string LastUrl { get; set; } = "";
    public WindowPlacement? Window { get; set; }
    public bool TrayHintShown { get; set; }

    // Notifications
    public bool MoveAlerts { get; set; } = true;
    public int MoveAlertMinutes { get; set; } = 5;
    public List<string> NotifiedMoves { get; set; } = [];

    // Ad blocking
    public bool BlockAds { get; set; } = true;
    public bool UseUBlockLite { get; set; } = true;
}

/// <summary>Loads and saves settings as JSON in %LOCALAPPDATA%\Gambit.</summary>
public static class Settings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly Lock Gate = new();

    public static AppSettings Current { get; private set; } = new();

    /// <summary>Raised on the UI thread after a setting changes. The argument is the property name.</summary>
    public static event Action<string>? Changed;

    public static void Load()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            if (File.Exists(AppPaths.SettingsFile))
            {
                Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile), Json) ?? new();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not read settings; using defaults", ex);
            Current = new();
        }
    }

    public static void Save()
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.Root);
                var tmp = AppPaths.SettingsFile + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Json));
                File.Move(tmp, AppPaths.SettingsFile, overwrite: true);
            }
            catch (Exception ex)
            {
                Log.Error("Could not save settings", ex);
            }
        }
    }

    /// <summary>Applies a change, saves, and notifies listeners.</summary>
    public static void Update(string name, Action<AppSettings> apply)
    {
        apply(Current);
        Save();
        Changed?.Invoke(name);
    }
}

public static class Log
{
    private static readonly Lock Gate = new();

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex is null ? message : $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.Root);
                var info = new FileInfo(AppPaths.LogFile);
                if (info.Exists && info.Length > 512 * 1024)
                {
                    info.Delete();
                }
                File.AppendAllText(AppPaths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging must never take the app down.
        }
    }
}
