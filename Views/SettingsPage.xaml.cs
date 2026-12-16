using Gambit.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Web.WebView2.Core;
using Windows.System;

namespace Gambit.Views;

public sealed partial class SettingsPage : Page
{
    private bool _loading;
    private bool _busy;

    public SettingsPage()
    {
        InitializeComponent();
    }

    private static MainWindow? Window => App.Instance?.Window;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _loading = true;

        var s = Settings.Current;
        UsernameBox.Text = s.Username;
        Select(ThemeBox, s.Theme);
        Select(BackdropBox, s.Backdrop);
        HideMenuToggle.IsOn = s.HideSiteMenu;
        FluentThemeToggle.IsOn = s.FluentSiteTheme;
        NativeTouchpadToggle.IsOn = s.NativeTouchpad;
        DevToolsToggle.IsOn = s.DeveloperTools;
        TrayToggle.IsOn = s.CloseToTray;
        RestoreToggle.IsOn = s.RestoreLastPage;
        AlertsToggle.IsOn = s.MoveAlerts;
        Select(IntervalBox, s.MoveAlertMinutes.ToString());
        BlockAdsToggle.IsOn = s.BlockAds;
        UBlockToggle.IsOn = s.UseUBlockLite;

        TrayCard.Description = $"Closing the window hides Gambit in the notification area, so move alerts keep coming. Use Quit ({Shortcuts.TextFor("quit")}) to exit.";
        ShortcutsCard.Description = $"See every shortcut. Press {Shortcuts.TextFor("shortcuts")} anytime.";
        AboutExpander.Description = $"Version {typeof(App).Assembly.GetName().Version?.ToString(3)}";
        DataFolderCard.Description = AppPaths.Root;
        UpdateAlertsHint();

        _loading = false;
        _ = RefreshUBlockAsync();
    }

    private static void Select(ComboBox box, string tag)
    {
        box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == tag) ?? box.Items[0];
    }

    private static string? TagOf(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string;

    private void Toast(string glyph, string text) => Window?.ShowSnackbar(glyph, text);

    // ───────────── Account ─────────────

    private void UsernameBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            SaveUsername();
        }
    }

    private void UsernameBox_LostFocus(object sender, RoutedEventArgs e) => SaveUsername();

    private void SaveUsername()
    {
        var name = UsernameBox.Text.Trim();
        if (name == Settings.Current.Username) return;

        if (name.Length > 0 && !ChessComApi.IsValidUsername(name))
        {
            UsernameDescription.Text = "That doesn't look like a Chess.com username. Use 3 to 25 letters, numbers, - or _.";
            UsernameDescription.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
            return;
        }

        UsernameDescription.ClearValue(TextBlock.ForegroundProperty);
        UsernameDescription.Text = "Used for My stats and daily move alerts. Gambit never sees your password.";
        Settings.Update("Username", s => s.Username = name);
        UpdateAlertsHint();
        Toast("", name.Length == 0 ? "Username removed" : $"Username saved: {name}");
    }

    private async void ClearData_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            Title = "Sign out and clear data?",
            Content = "This signs you out of Chess.com in Gambit and removes cached files and site data. Your Gambit settings stay as they are.",
            PrimaryButtonText = "Clear data",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var core = Window?.Core;
        if (core is null) return;
        try
        {
            ClearDataButton.IsEnabled = false;
            await core.Profile.ClearBrowsingDataAsync();
            Settings.Update("LastUrl", s => s.LastUrl = "");
            Toast("", "Signed out and cleared browsing data");
        }
        catch (Exception ex)
        {
            Log.Error("Clearing browsing data failed", ex);
            Toast("", "Couldn't clear browsing data");
        }
        finally
        {
            ClearDataButton.IsEnabled = true;
        }
    }

    // ───────────── Appearance and window ─────────────

    private void ThemeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || TagOf(ThemeBox) is not { } theme) return;
        Settings.Update("Theme", s => s.Theme = theme);
    }

    private void BackdropBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || TagOf(BackdropBox) is not { } backdrop) return;
        Settings.Update("Backdrop", s => s.Backdrop = backdrop);
    }

    private void NativeTouchpadToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Settings.Update("NativeTouchpad", s => s.NativeTouchpad = NativeTouchpadToggle.IsOn);
        Toast("", "Restart Gambit to switch how the page is hosted");
    }

    private void FluentThemeToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Settings.Update("FluentSiteTheme", s => s.FluentSiteTheme = FluentThemeToggle.IsOn);
    }

    private void HideMenuToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Settings.Update("HideSiteMenu", s => s.HideSiteMenu = HideMenuToggle.IsOn);
    }

    private void DevToolsToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Settings.Update("DeveloperTools", s => s.DeveloperTools = DevToolsToggle.IsOn);
    }

    private void TrayToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Settings.Update("CloseToTray", s => s.CloseToTray = TrayToggle.IsOn);
    }

    private void RestoreToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Settings.Update("RestoreLastPage", s => s.RestoreLastPage = RestoreToggle.IsOn);
    }

    // ───────────── Notifications ─────────────

    private void AlertsToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Settings.Update("MoveAlerts", s => s.MoveAlerts = AlertsToggle.IsOn);
        UpdateAlertsHint();
    }

    private void IntervalBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !int.TryParse(TagOf(IntervalBox), out var minutes)) return;
        Settings.Update("MoveAlertMinutes", s => s.MoveAlertMinutes = minutes);
    }

    private void TestAlert_Click(object sender, RoutedEventArgs e)
    {
        if (!Toasts.IsAvailable)
        {
            Toast("", "Windows notifications aren't available for Gambit");
            return;
        }
        Toasts.ShowMessage("Test notification", "When it's your move in a daily game, you'll get an alert like this.");
    }

    private void UpdateAlertsHint()
    {
        AlertsHint.IsOpen = Settings.Current.MoveAlerts && string.IsNullOrWhiteSpace(Settings.Current.Username);
    }

    // ───────────── Ad blocking ─────────────

    private void BlockAdsToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Settings.Update("BlockAds", s => s.BlockAds = BlockAdsToggle.IsOn);
        _ = RefreshUBlockAsync();
    }

    private void UBlockToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Settings.Update("UseUBlockLite", s => s.UseUBlockLite = UBlockToggle.IsOn);
        _ = RefreshUBlockAsync();
    }

    private async Task RefreshUBlockAsync()
    {
        var core = Window?.Core;
        UBlockProgress.Visibility = Visibility.Collapsed;
        if (core is null)
        {
            ShowUBlock("Available once the Chess.com page has loaded.", install: false, remove: false, toggle: false);
            return;
        }

        var (state, version) = await UBlockLite.GetStateAsync(core.Profile);
        if (_busy) return;

        switch (state)
        {
            case UBlockState.Unsupported:
                ShowUBlock("This version of the WebView2 runtime can't load browser extensions. The built-in blocker still works.", false, false, false);
                break;
            case UBlockState.NotInstalled:
                ShowUBlock("Blocks more ads and trackers than the built-in filter. Gambit downloads it (about 9 MB) from the project's official GitHub releases.", true, false, false);
                break;
            default:
                var on = Settings.Current.BlockAds && Settings.Current.UseUBlockLite;
                var status = !Settings.Current.BlockAds
                    ? "Installed. Paused because Block ads is off."
                    : on ? "Installed and on." : "Installed and off.";
                ShowUBlock(version is null ? status : $"Version {version}. {status}", false, true, true);
                UBlockToggle.IsEnabled = Settings.Current.BlockAds;
                break;
        }
    }

    private void ShowUBlock(string status, bool install, bool remove, bool toggle)
    {
        UBlockStatus.Text = status;
        UBlockInstallButton.Visibility = install ? Visibility.Visible : Visibility.Collapsed;
        UBlockRemoveButton.Visibility = remove ? Visibility.Visible : Visibility.Collapsed;
        UBlockToggle.Visibility = toggle ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void UBlockInstall_Click(object sender, RoutedEventArgs e)
    {
        var core = Window?.Core;
        if (core is null || _busy) return;

        _busy = true;
        UBlockInstallButton.IsEnabled = false;
        UBlockProgress.Visibility = Visibility.Visible;
        UBlockProgress.IsIndeterminate = true;
        UBlockStatus.Text = "Downloading uBlock Origin Lite…";

        var progress = new Progress<double>(p =>
        {
            UBlockProgress.IsIndeterminate = false;
            UBlockProgress.Value = p * 100;
            UBlockStatus.Text = $"Downloading uBlock Origin Lite… {p:P0}";
        });

        try
        {
            var version = await UBlockLite.InstallAsync(core.Profile, progress);
            Settings.Update("UseUBlockLite", s => s.UseUBlockLite = true);
            UBlockToggle.IsOn = true;
            Toast("", $"uBlock Origin Lite {version} installed");
        }
        catch (Exception ex)
        {
            Log.Error("Installing uBlock Origin Lite failed", ex);
            Toast("", "Couldn't install uBlock Origin Lite");
        }
        finally
        {
            _busy = false;
            UBlockInstallButton.IsEnabled = true;
            await RefreshUBlockAsync();
        }
    }

    private async void UBlockRemove_Click(object sender, RoutedEventArgs e)
    {
        var core = Window?.Core;
        if (core is null || _busy) return;
        try
        {
            _busy = true;
            await UBlockLite.RemoveAsync(core.Profile);
            Toast("", "uBlock Origin Lite removed");
        }
        catch (Exception ex)
        {
            Log.Error("Removing uBlock Origin Lite failed", ex);
            Toast("", "Couldn't remove uBlock Origin Lite");
        }
        finally
        {
            _busy = false;
            await RefreshUBlockAsync();
        }
    }

    private void UBlockLink_Click(object sender, RoutedEventArgs e) =>
        _ = Launcher.LaunchUriAsync(new Uri(UBlockLite.ProjectUrl));

    // ───────────── Keyboard and about ─────────────

    private void ShortcutsCard_Click(object sender, RoutedEventArgs e) => Window?.Execute("shortcuts");

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.Root);
        _ = Launcher.LaunchFolderPathAsync(AppPaths.Root);
    }
}
