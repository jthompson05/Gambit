using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace Gambit.Services;

/// <summary>Windows notifications (toasts) for Gambit.</summary>
public static class Toasts
{
    public static bool IsAvailable { get; private set; }

    /// <summary>Raised when the user clicks a notification. The argument is the game or page URL to open.</summary>
    public static event Action<string>? OpenRequested;

    public static void Initialize()
    {
        try
        {
            var manager = AppNotificationManager.Default;
            manager.NotificationInvoked += (_, e) => HandleArguments(e.Arguments);
            manager.Register("Gambit", new Uri(AppPaths.Asset("Gambit.png")));
            IsAvailable = true;
        }
        catch (Exception ex)
        {
            Log.Error("Windows notifications are unavailable", ex);
        }
    }

    public static void HandleArguments(IDictionary<string, string> args)
    {
        if (args.TryGetValue("url", out var url) && !string.IsNullOrEmpty(url))
        {
            OpenRequested?.Invoke(url);
        }
        else
        {
            OpenRequested?.Invoke("");
        }
    }

    public static void ShowYourMove(DailyGame game)
    {
        if (!IsAvailable) return;
        var builder = new AppNotificationBuilder()
            .AddArgument("url", game.Url)
            .AddText($"Your move against {game.Opponent}")
            .AddText(game.MoveBy is null ? "Daily game" : $"Daily game · {Format.TimeLeft(game.MoveBy)}")
            .AddButton(new AppNotificationButton("Open game").AddArgument("url", game.Url))
            .SetTag(TagFor(game.Url))
            .SetGroup("moves");
        AppNotificationManager.Default.Show(builder.BuildNotification());
    }

    public static void ShowMessage(string title, string body)
    {
        if (!IsAvailable) return;
        var builder = new AppNotificationBuilder().AddArgument("url", "").AddText(title).AddText(body);
        AppNotificationManager.Default.Show(builder.BuildNotification());
    }

    private static string TagFor(string url)
    {
        var id = url.TrimEnd('/').Split('/').Last();
        return id.Length > 16 ? id[^16..] : id;
    }
}

/// <summary>
/// Checks your daily games on a timer while Gambit is running and sends a
/// notification when it becomes your turn. Uses the public API, so it works
/// even while the window is hidden in the notification area.
/// </summary>
public sealed class MoveAlerts : IDisposable
{
    private readonly DispatcherQueue _ui;
    private CancellationTokenSource? _cts;

    public MoveAlerts(DispatcherQueue ui) => _ui = ui;

    /// <summary>Raised on the UI thread with the number of daily games waiting for your move.</summary>
    public event Action<IReadOnlyList<DailyGame>>? WaitingChanged;

    public IReadOnlyList<DailyGame> Waiting { get; private set; } = [];

    public void Restart()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        if (string.IsNullOrWhiteSpace(Settings.Current.Username))
        {
            Publish([]);
            return;
        }
        _ = Task.Run(() => LoopAsync(ct), ct);
    }

    public Task CheckNowAsync() => CheckAsync(CancellationToken.None);

    private async Task LoopAsync(CancellationToken ct)
    {
        try
        {
            await CheckAsync(ct);
            var minutes = Math.Clamp(Settings.Current.MoveAlertMinutes, 1, 60);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(minutes));
            while (await timer.WaitForNextTickAsync(ct))
            {
                await CheckAsync(ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task CheckAsync(CancellationToken ct)
    {
        var username = Settings.Current.Username;
        if (string.IsNullOrWhiteSpace(username)) return;

        try
        {
            var games = await ChessComApi.GetDailyGamesAsync(username, ct);
            var waiting = games.Where(g => g.MyTurn).ToList();
            Publish(waiting);

            if (!Settings.Current.MoveAlerts) return;

            var seen = Settings.Current.NotifiedMoves;
            var fresh = waiting.Where(g => !seen.Contains(KeyFor(g))).ToList();
            if (fresh.Count == 0) return;

            _ui.TryEnqueue(() =>
            {
                foreach (var game in fresh)
                {
                    Toasts.ShowYourMove(game);
                    seen.Add(KeyFor(game));
                }
                if (seen.Count > 200) seen.RemoveRange(0, seen.Count - 200);
                Settings.Save();
            });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error("Daily game check failed", ex);
        }
    }

    private void Publish(IReadOnlyList<DailyGame> waiting) => _ui.TryEnqueue(() =>
    {
        Waiting = waiting;
        WaitingChanged?.Invoke(waiting);
    });

    // A new notification for each new position: the opponent's last move changes last_activity.
    private static string KeyFor(DailyGame g) => $"{g.Url}|{g.LastActivity?.ToUnixTimeSeconds()}";

    public void Dispose() => _cts?.Cancel();
}
