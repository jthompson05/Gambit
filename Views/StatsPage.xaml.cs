using Gambit.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;

namespace Gambit.Views;

public sealed class RatingCardVm
{
    public string Title { get; init; } = "";
    public string Glyph { get; init; } = "";
    public string Rating { get; init; } = "";
    public string BestText { get; init; } = "";
    public string RecordText { get; init; } = "";
    public bool HasRecord { get; init; }
    public GridLength WinWidth { get; init; }
    public GridLength DrawWidth { get; init; }
    public GridLength LossWidth { get; init; }
    public string AutomationName => $"{Title} rating {Rating}. {BestText}. {RecordText}";

    public static RatingCardVm From(RatingStat stat)
    {
        var (title, glyph) = stat.Key switch
        {
            "chess_rapid" => ("Rapid", Format.TimeClassGlyph("rapid")),
            "chess_blitz" => ("Blitz", Format.TimeClassGlyph("blitz")),
            "chess_bullet" => ("Bullet", Format.TimeClassGlyph("bullet")),
            "chess_daily" => ("Daily", Format.TimeClassGlyph("daily")),
            "tactics" => ("Puzzles", Format.TimeClassGlyph("tactics")),
            _ => (stat.Key, Format.TimeClassGlyph("")),
        };

        var total = stat.Wins + stat.Losses + stat.Draws;
        var best = stat.Key == "tactics"
            ? (stat.BestDate is null ? "Highest rating" : $"Highest rating · {Format.MonthYear(stat.BestDate)}")
            : stat.Best is null ? "No best rating yet" : $"Best {Format.Number(stat.Best.Value)}" + (stat.BestDate is null ? "" : $" · {Format.MonthYear(stat.BestDate)}");

        return new RatingCardVm
        {
            Title = title,
            Glyph = glyph,
            Rating = stat.Rating is null ? "—" : Format.Number(stat.Rating.Value),
            BestText = best,
            HasRecord = total > 0,
            RecordText = total == 0 ? "" : $"{Format.Number(stat.Wins)} won · {Format.Number(stat.Draws)} drawn · {Format.Number(stat.Losses)} lost",
            WinWidth = new GridLength(Math.Max(stat.Wins, 0.0001), GridUnitType.Star),
            DrawWidth = new GridLength(Math.Max(stat.Draws, 0.0001), GridUnitType.Star),
            LossWidth = new GridLength(Math.Max(stat.Losses, 0.0001), GridUnitType.Star),
        };
    }

    public static RatingCardVm PuzzleRush(int best) => new()
    {
        Title = "Puzzle Rush",
        Glyph = Format.TimeClassGlyph("rush"),
        Rating = Format.Number(best),
        BestText = "Best score",
    };
}

public sealed class GameRowVm
{
    public string Url { get; init; } = "";
    public bool IsWin { get; init; }
    public bool IsLoss { get; init; }
    public bool IsDraw { get; init; }
    public string Opponent { get; init; } = "";
    public string OpponentRating { get; init; } = "";
    public string Details { get; init; } = "";
    public string TimeControl { get; init; } = "";
    public string Glyph { get; init; } = "";
    public string When { get; init; } = "";
    public string AutomationName { get; init; } = "";

    public static GameRowVm From(GameSummary g)
    {
        var resultWord = g.Result switch { GameResult.Win => "Won", GameResult.Loss => "Lost", _ => "Draw" };
        var reason = Format.ResultReason(g.ResultReason);
        var parts = new List<string> { g.PlayedWhite ? "White" : "Black" };
        if (reason.Length > 0) parts.Add($"{resultWord} {reason}");
        else parts.Add(resultWord);
        if (!string.IsNullOrEmpty(g.Opening)) parts.Add(g.Opening!);
        if (g.MyAccuracy is { } accuracy) parts.Add($"Accuracy {accuracy:0.0}");

        var details = string.Join(" · ", parts);
        return new GameRowVm
        {
            Url = g.Url,
            IsWin = g.Result == GameResult.Win,
            IsLoss = g.Result == GameResult.Loss,
            IsDraw = g.Result == GameResult.Draw,
            Opponent = g.Opponent,
            OpponentRating = g.OpponentRating > 0 ? $"({g.OpponentRating})" : "",
            Details = details,
            TimeControl = $"{Format.TimeClassName(g.TimeClass)} {Format.TimeControl(g.TimeControl)}",
            Glyph = Format.TimeClassGlyph(g.TimeClass),
            When = Format.Ago(g.EndTime),
            AutomationName = $"{resultWord} against {g.Opponent}, {Format.TimeClassName(g.TimeClass)}, {Format.Ago(g.EndTime)}. {details}",
        };
    }
}

public sealed class WaitingGameVm
{
    public string Url { get; init; } = "";
    public string Title { get; init; } = "";
    public string Details { get; init; } = "";
    public string AutomationName => $"{Title}. {Details}. Open game";
}

public sealed partial class StatsPage : Page, IRefreshable
{
    private string _username = "";
    private bool _isMe;
    private string? _profileUrl;
    private CancellationTokenSource? _cts;

    public StatsPage()
    {
        InitializeComponent();
        ToolTipService.SetToolTip(RefreshButton, Shortcuts.Tip("Refresh", "reload"));
        ToolTipService.SetToolTip(OpenProfileButton, "Open this profile on Chess.com");
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var requested = (e.Parameter as string)?.Trim();
        var mine = Settings.Current.Username.Trim();
        _username = string.IsNullOrEmpty(requested) ? mine : requested;
        _isMe = string.Equals(_username, mine, StringComparison.OrdinalIgnoreCase);
        Show();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _cts?.Cancel();
        base.OnNavigatedFrom(e);
    }

    public void Refresh() => Show();

    private void Show()
    {
        ErrorBar.IsOpen = false;
        if (string.IsNullOrWhiteSpace(_username))
        {
            ContentPanel.Visibility = Visibility.Collapsed;
            EmptyState.Visibility = Visibility.Visible;
            UsernameBox.Focus(FocusState.Programmatic);
            return;
        }

        EmptyState.Visibility = Visibility.Collapsed;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var ct = cts.Token;

        var firstLoad = ContentPanel.Visibility != Visibility.Visible;
        if (firstLoad)
        {
            LoadingRing.IsActive = true;
        }
        RefreshButton.IsEnabled = false;

        try
        {
            var profile = await ChessComApi.GetProfileAsync(_username, ct);
            if (ct.IsCancellationRequested) return;
            if (profile is null)
            {
                ShowError($"There's no Chess.com player named “{_username}”.", "Check the spelling in Settings, or search for the player with Ctrl+K.");
                return;
            }

            var stats = await ChessComApi.GetStatsAsync(_username, ct);
            var games = await ChessComApi.GetRecentGamesAsync(_username, 15, ct);
            IReadOnlyList<DailyGame> waiting = [];
            if (_isMe)
            {
                waiting = (await ChessComApi.GetDailyGamesAsync(_username, ct)).Where(g => g.MyTurn).ToList();
            }
            if (ct.IsCancellationRequested) return;

            RenderProfile(profile);
            RenderRatings(stats);
            RenderWaiting(waiting);
            GamesRepeater.ItemsSource = games.Select(GameRowVm.From).ToList();
            NoGamesText.Visibility = games.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            ContentPanel.Visibility = Visibility.Visible;
            ContentPanel.Opacity = 1;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Error("Loading stats failed", ex);
            ShowError("Couldn't load stats from Chess.com.", "Check your internet connection, then try again.");
        }
        finally
        {
            if (_cts == cts)
            {
                LoadingRing.IsActive = false;
                RefreshButton.IsEnabled = true;
            }
        }
    }

    private void ShowError(string title, string message)
    {
        ContentPanel.Visibility = Visibility.Collapsed;
        ErrorBar.Title = title;
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }

    private void RenderProfile(PlayerProfile p)
    {
        _profileUrl = p.ProfileUrl;
        Avatar.DisplayName = p.DisplayName;
        Avatar.ProfilePicture = p.AvatarUrl is null ? null : new BitmapImage(new Uri(p.AvatarUrl));

        NameText.Text = p.DisplayName;
        TitleBadge.Visibility = p.Title is null ? Visibility.Collapsed : Visibility.Visible;
        TitleBadgeText.Text = p.Title ?? "";

        var details = new List<string> { p.Username };
        if (p.CountryName is { } country) details.Add(country);
        if (p.Joined is { } joined) details.Add($"Joined {Format.MonthYear(joined)}");
        if (p.Followers > 0) details.Add(p.Followers == 1 ? "1 follower" : $"{Format.Compact(p.Followers)} followers");
        DetailsText.Text = string.Join("  ·  ", details);
        OnlineText.Text = p.LastOnline is null ? "" : $"Last online {Format.Ago(p.LastOnline)}";

        OtherPlayerBar.IsOpen = !_isMe;
        OtherPlayerBar.Title = $"Viewing {p.Username}";
        MyStatsButton.Visibility = string.IsNullOrWhiteSpace(Settings.Current.Username) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RenderRatings(PlayerStats? stats)
    {
        var cards = stats?.Ratings.Select(RatingCardVm.From).ToList() ?? [];
        if (stats?.PuzzleRushBest is int rush)
        {
            cards.Add(RatingCardVm.PuzzleRush(rush));
        }
        RatingsRepeater.ItemsSource = cards;
    }

    private void RenderWaiting(IReadOnlyList<DailyGame> waiting)
    {
        WaitingSection.Visibility = waiting.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        WaitingHeader.Text = waiting.Count == 1 ? "Your move in 1 daily game" : $"Your move in {waiting.Count} daily games";
        WaitingRepeater.ItemsSource = waiting.Select(g => new WaitingGameVm
        {
            Url = g.Url,
            Title = $"Against {g.Opponent}",
            Details = g.MoveBy is null ? "Daily game" : $"Daily game · {Format.TimeLeft(g.MoveBy)}",
        }).ToList();
    }

    private void OpenGame_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string url && url.Length > 0)
        {
            App.Instance?.Window?.OpenUrl(url);
        }
    }

    private void OpenProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_profileUrl is not null) App.Instance?.Window?.OpenUrl(_profileUrl);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Show();

    private void MyStats_Click(object sender, RoutedEventArgs e)
    {
        _username = Settings.Current.Username.Trim();
        _isMe = true;
        Show();
    }

    private void UsernameBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            SaveUsername();
        }
    }

    private void SaveUsername_Click(object sender, RoutedEventArgs e) => SaveUsername();

    private void SaveUsername()
    {
        var name = UsernameBox.Text.Trim();
        if (!ChessComApi.IsValidUsername(name))
        {
            UsernameError.Text = "Enter a Chess.com username: 3 to 25 letters, numbers, - or _.";
            UsernameError.Visibility = Visibility.Visible;
            return;
        }
        UsernameError.Visibility = Visibility.Collapsed;
        Settings.Update("Username", s => s.Username = name);
        _username = name;
        _isMe = true;
        Show();
    }
}
