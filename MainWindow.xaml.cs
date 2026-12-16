using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Input;
using Gambit.Services;
using Gambit.Views;
using H.NotifyIcon;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace Gambit;

/// <summary>One row in the "Find a player" suggestions.</summary>
public sealed class PlayerSuggestion
{
    public string Username { get; init; } = "";
    public string Primary { get; init; } = "";
    public string Secondary { get; init; } = "";
    public string Glyph { get; init; } = "";
    public BitmapImage? Avatar { get; init; }
    public string Action { get; init; } = "";
    public bool ShowAvatar => Glyph.Length == 0;
    public bool ShowGlyph => Glyph.Length > 0;
    public override string ToString() => Primary;
}

internal sealed class RelayCommand(Action execute) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => execute();
}

public sealed partial class MainWindow : Window
{
    private readonly Dictionary<string, NavigationViewItem> _navItems = [];
    private readonly Dictionary<string, DateTime> _lastCommand = [];
    private readonly BuiltInAdFilter _adFilter = new();
    private readonly DispatcherQueueTimer _snackbarTimer;
    private readonly DispatcherQueueTimer _searchTimer;
    private readonly IntPtr _hwnd;

    private TaskbarIcon? _tray;
    private SiteTweaks? _siteTweaks;
    private string _accountState = "unknown";
    private string? _accountUser;
    private InfoBadge? _dailyBadge;
    private CancellationTokenSource? _searchCts;
    private RectInt32? _normalBounds;
    private string? _pendingUrl;
    private bool _webReady;
    private bool _isLoading;
    private bool _reallyClosing;
    private bool _dialogOpen;

    public MainWindow()
    {
        InitializeComponent();
        _hwnd = WindowNative.GetWindowHandle(this);

        // No title bar: the window's own buttons float over the page's top-right corner, at
        // their smaller size, and Gambit says itself which parts drag the window
        // (UpdateDragRegions).
        AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        Nav.CompactModeThresholdWidth = 0;   // never hide the sidebar: there's no title bar to fall back on
        AppWindow.SetIcon(AppPaths.Asset("Gambit.ico"));
        AppWindow.Title = "Gambit";
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 520;
            presenter.PreferredMinimumHeight = 420;
            _overlapped = presenter;   // reused after the mini player and full screen, settings and all
        }

        _snackbarTimer = DispatcherQueue.CreateTimer();
        _snackbarTimer.Interval = TimeSpan.FromSeconds(2.4);
        _snackbarTimer.IsRepeating = false;
        _snackbarTimer.Tick += async (_, _) =>
        {
            Snackbar.Opacity = 0;
            await Task.Delay(200);
            if (Snackbar.Opacity == 0) SnackbarPopup.IsOpen = false;
        };

        _searchTimer = DispatcherQueue.CreateTimer();
        _searchTimer.Interval = TimeSpan.FromMilliseconds(350);
        _searchTimer.IsRepeating = false;
        _searchTimer.Tick += (_, _) => _ = LookupPlayerAsync(PlayerSearch.Text.Trim());

        BuildNavigation();
        RegisterShortcuts();
        BuildMoreMenu();
        ApplyTooltips();
        BuildAccountMenu();
        Nav.DisplayModeChanged += (_, _) => FollowContent();
        Nav.PaneOpening += (_, _) => OnPaneOpening();
        Nav.PaneClosing += (_, _) => FollowContent();
        RootGrid.LayoutUpdated += (_, _) => UpdateDragRegions();

        ApplyBackdrop();
        ApplyTheme();
        RestorePlacement();
        ApplyChrome();
        ApplyTray();

        Activated += (_, e) =>
        {
            _mainActive = e.WindowActivationState != WindowActivationState.Deactivated;
            // After WinUI's own handling of the same event, so our title bar states win.
            Post(UpdateActiveLook);
        };
        RootGrid.ActualThemeChanged += (_, _) => OnThemeChanged();   // Windows' own theme, while Gambit follows it
        RootGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPointerPressed), true);
        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnClosing;
        Settings.Changed += name => Post(() => OnSettingChanged(name));

        if (App.Instance?.Alerts is { } alerts)
        {
            alerts.WaitingChanged += OnDailyWaitingChanged;
        }

        _ = InitializeWebViewAsync();
    }

    private CoreWebView2? _core;
    private CoreWebView2Controller? _controller;
    private WebWindow? _webWindow;
    private (int X, int Y, int W, int H) _webWindowBounds;

    public CoreWebView2? Core => _core;

    /// <summary>
    /// The page runs in windowed WebView2, for Edge's touchpad glide and pinch-zoom, inside a child window kept
    /// over the content area (see WebWindow for why, and for how it gets input inside WinUI).
    /// </summary>
    private async Task TryCreateWebWindowAsync(CoreWebView2Environment environment)
    {
        try
        {
            _webWindow = new WebWindow(_hwnd);
            _controller = await environment.CreateCoreWebView2ControllerAsync(
                CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)_webWindow.Handle));
            _core = _controller.CoreWebView2;
            _webWindow.LetPageTakeInput();
            // See-through until the page paints, so Mica shows rather than a flat color.
            _controller.DefaultBackgroundColor = Colors.Transparent;
            _webWindow.Resized += (w, h) =>
            {
                if (_controller is not null) _controller.Bounds = new Windows.Foundation.Rect(0, 0, w, h);
            };

            Web.Visibility = Visibility.Collapsed;
            WebSlot.SizeChanged += (_, _) => UpdateWebWindow();
            RootGrid.LayoutUpdated += (_, _) => UpdateWebWindow();
            UpdateWebWindow();
        }
        catch (Exception ex)
        {
            Log.Error("Could not create the page window; using WinUI's WebView2 control", ex);
            _controller?.Close();
            _controller = null;
            _core = null;
            _webWindow?.Dispose();
            _webWindow = null;
        }
    }

    /// <summary>Keeps the page window over WebSlot, and shows it only when the page is on screen.</summary>
    private void UpdateWebWindow()
    {
        if (_webWindow is null || _controller is null || WebSlot.XamlRoot is null) return;

        var visible = !IsNativePageShown && !_dialogOpen
            && WebHost.Visibility == Visibility.Visible
            && AppWindow.IsVisible && !IsIconic(_hwnd)
            && WebSlot.ActualWidth > 0 && WebSlot.ActualHeight > 0;

        if (visible)
        {
            // In physical pixels within Gambit's window: the page window is its child.
            var scale = WebSlot.XamlRoot.RasterizationScale;
            var origin = WebSlot.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
            // Edges rounded rather than sizes, so the page reaches the window's edges exactly.
            var left = (int)Math.Round(origin.X * scale);
            var top = (int)Math.Round(origin.Y * scale);
            var right = (int)Math.Round((origin.X + WebSlot.ActualWidth) * scale);
            var bottom = (int)Math.Round((origin.Y + WebSlot.ActualHeight) * scale);
            var bounds = (left, top, right - left, bottom - top);
            // While the sidebar slides, the page keeps a width of at least _holdWidth (see FollowContent).
            if (_holdWidth > bounds.Item3) bounds.Item3 = _holdWidth;
            if (bounds != _webWindowBounds)
            {
                var sameSize = bounds.Item3 == _webWindowBounds.W && bounds.Item4 == _webWindowBounds.H;
                _webWindowBounds = bounds;
                if (sameSize)
                {
                    _webWindow.MoveTo(bounds.Item1, bounds.Item2);
                }
                else
                {
                    _webWindow.SetBounds(bounds.Item1, bounds.Item2, bounds.Item3, bounds.Item4);
                    _controller.Bounds = new Windows.Foundation.Rect(0, 0, bounds.Item3, bounds.Item4);
                }
            }
        }

        if (_webWindow.IsVisible != visible)
        {
            _webWindow.Show(visible);
            _controller.IsVisible = visible;
        }
        UpdateLoadingBar();
    }

    private long _followUntil;
    private bool _following;

    /// <summary>
    /// The page's width while the sidebar opens, in physical pixels (0: none). The page window
    /// can't be animated with the sidebar, so Gambit moves it every frame instead. WinUI narrows
    /// the page's spot at once and slides it into place; following that as it is would leave an
    /// empty strip along the window's right edge and make the page lay itself out again mid-slide.
    /// So the page keeps its width while it slides (reaching past the window's edge, out of sight)
    /// and narrows near the end of the slide, when only a few pixels are left to go.
    /// (Closing needs none of this: the page's spot widens, reaching past the edge anyway.)
    /// </summary>
    private int _holdWidth;
    private int _slideTarget, _slideDistance;

    private void OnPaneOpening()
    {
        if (_webWindow is { IsVisible: true } && _controller is not null && WebSlot.XamlRoot is not null
            && Nav.DisplayMode == NavigationViewDisplayMode.Expanded && !IsCompactOverlay && !IsFullScreen)
        {
            _holdWidth = _webWindowBounds.W;
            _slideDistance = (int)Math.Round((Nav.OpenPaneLength - Nav.CompactPaneLength) * WebSlot.XamlRoot.RasterizationScale);
            _slideTarget = _webWindowBounds.X + _slideDistance;
        }
        FollowContent();
    }

    /// <summary>
    /// The sidebar slides with an animated render transform when it opens, closes or changes
    /// mode. That moves the page's spot without a layout pass, so without LayoutUpdated, and the
    /// page would stay behind. Follow the spot frame by frame until the animation is over.
    /// </summary>
    private void FollowContent()
    {
        _followUntil = Environment.TickCount64 + 700;
        if (_following) return;
        _following = true;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnFollowFrame;
    }

    private void OnFollowFrame(object? sender, object e)
    {
        UpdateWebWindow();
        // 95% of the way there: the page takes its final width.
        var done = Environment.TickCount64 >= _followUntil;
        if (_holdWidth > 0 && (done || _slideTarget - _webWindowBounds.X <= _slideDistance / 20))
        {
            _holdWidth = 0;
            UpdateWebWindow();
        }
        if (!done) return;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnFollowFrame;
        _following = false;
    }

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    // ───────────────────────────── Navigation ─────────────────────────────

    private void BuildNavigation()
    {
        foreach (var d in Destinations.Main)
        {
            if (d.IsNative)
            {
                Nav.MenuItems.Add(new NavigationViewItemSeparator());
            }

            var item = new NavigationViewItem
            {
                Content = d.Label,
                Tag = d.Key,
                Icon = new FontIcon { Glyph = d.Glyph },
            };
            SetTip(item, Shortcuts.Tip(d.Label, d.Command));
            AutomationProperties.SetAcceleratorKey(item, Shortcuts.TextFor(d.Command));
            Nav.MenuItems.Add(item);
            _navItems[d.Key] = item;
        }

        _dailyBadge = new InfoBadge { Visibility = Visibility.Collapsed };
        _navItems["daily"].InfoBadge = _dailyBadge;
    }

    private void Nav_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.IsSettingsInvoked)
        {
            ShowSettings();
            return;
        }

        var container = args.InvokedItemContainer as NavigationViewItem;
        var tag = container?.Tag as string;
        if (tag == "mini")
        {
            SetMiniPlayer(true);
        }
        else if (container is not null && tag is "account" or "more")
        {
            // Beside the sidebar, bottom edges lined up with the item
            (tag == "account" ? AccountMenu : MoreMenu).ShowAt(container, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
            {
                Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.RightEdgeAlignedBottom,
            });
        }
        else if (tag is not null && Destinations.ByKey(tag) is { } destination)
        {
            Navigate(destination);
        }
    }

    private void Navigate(Destination destination)
    {
        if (destination.IsNative)
        {
            ShowStats(null);
            return;
        }

        ShowWeb();
        NavigateWeb(destination.Url!);
        SelectNav(destination.Key);
        AppTitleBar.Subtitle = destination.Label;
    }

    private void SelectNav(string? key)
    {
        Nav.SelectedItem = key is not null && _navItems.TryGetValue(key, out var item) ? item : null;
    }

    /// <summary>Opens a chess.com URL (from a notification, the stats page, or search).</summary>
    public void OpenUrl(string url)
    {
        ShowWeb();
        NavigateWeb(url);
    }

    public void ShowStats(string? username)
    {
        var mine = string.IsNullOrWhiteSpace(username)
            || string.Equals(username.Trim(), Settings.Current.Username.Trim(), StringComparison.OrdinalIgnoreCase);
        ShowNativePage(typeof(StatsPage), mine ? "My stats" : $"Stats · {username!.Trim()}", username);
        SelectNav("stats");
    }

    public void ShowSettings()
    {
        ShowNativePage(typeof(SettingsPage), "Settings", null);
        Nav.SelectedItem = Nav.SettingsItem;
    }

    private void ShowNativePage(Type pageType, string subtitle, object? parameter)
    {
        WebHost.Visibility = Visibility.Collapsed;
        PageFrame.Visibility = Visibility.Visible;
        PageFrame.Navigate(pageType, parameter, new EntranceNavigationTransitionInfo());
        PageFrame.BackStack.Clear();
        ApplyTopStripColor();
        ApplyChrome();
        AppTitleBar.Subtitle = subtitle;
        UpdateWebWindow();
        UpdateNavigationState();
    }

    private void ShowWeb()
    {
        if (WebHost.Visibility == Visibility.Visible) return;
        PageFrame.Visibility = Visibility.Collapsed;
        WebHost.Visibility = Visibility.Visible;
        ApplyTopStripColor();
        SamplePageTop();
        ApplyChrome();
        UpdateWebWindow();
        SyncWithPage();
        UpdateNavigationState();
    }

    private bool IsNativePageShown => PageFrame.Visibility == Visibility.Visible;

    private void NavigateWeb(string url)
    {
        if (!_webReady || _core is null)
        {
            _pendingUrl = url;
            return;
        }
        _core.Navigate(url);
    }

    private void GoBack()
    {
        if (IsNativePageShown)
        {
            ShowWeb();
        }
        else if (_core?.CanGoBack == true)
        {
            _core.GoBack();
        }
    }

    private void GoForward()
    {
        if (!IsNativePageShown && _core?.CanGoForward == true)
        {
            _core.GoForward();
        }
    }

    private void Reload()
    {
        if (IsNativePageShown)
        {
            (PageFrame.Content as IRefreshable)?.Refresh();
            return;
        }
        if (_core is null) return;
        if (_isLoading) _core.Stop();
        else _core.Reload();
    }

    private void UpdateNavigationState()
    {
        var core = _core;
        BackButton.IsEnabled = IsNativePageShown || core?.CanGoBack == true;
        ForwardButton.IsEnabled = !IsNativePageShown && core?.CanGoForward == true;
        Nav.IsBackEnabled = BackButton.IsEnabled;
        ForwardMenuItem.IsEnabled = ForwardButton.IsEnabled;
        CopyLinkMenuItem.IsEnabled = !IsNativePageShown && core is not null;
        OpenExternalMenuItem.IsEnabled = !IsNativePageShown && core is not null;
    }

    /// <summary>Highlights the sidebar item and subtitle that match the page on screen.</summary>
    private void SyncWithPage()
    {
        if (IsNativePageShown || _core is null) return;
        if (!Uri.TryCreate(_core.Source, UriKind.Absolute, out var uri)) return;

        var destination = Destinations.ForUri(uri);
        SelectNav(destination?.Key);
        AppTitleBar.Subtitle = destination?.Label ?? CleanTitle(_core.DocumentTitle);
    }

    private static string CleanTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";
        foreach (var suffix in new[] { " - Chess.com", " | Chess.com", " - chess.com" })
        {
            if (title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                title = title[..^suffix.Length];
            }
        }
        return title.Length > 48 ? title[..47] + "…" : title;
    }

    // ───────────────────────────── Web view ─────────────────────────────

    private async Task InitializeWebViewAsync()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.WebViewData);
            var options = new CoreWebView2EnvironmentOptions
            {
                AreBrowserExtensionsEnabled = true,
                // Scrolling that feels like Edge: Microsoft's "Windows scrolling personality"
                // (fast start, eased stop, and steps sized to the page) on top of smooth scrolling.
                AdditionalBrowserArguments = "--enable-smooth-scrolling --enable-features=WindowsScrollingPersonality,PercentBasedScrolling,ImpulseScrollAnimations",
            };
#if DEBUG
            // Dev builds only: lets tools on this PC inspect the page (Edge's edge://inspect or the CDP).
            options.AdditionalBrowserArguments += " --remote-debugging-port=9229";
#endif
            var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, AppPaths.WebViewData, options);

            await TryCreateWebWindowAsync(environment);
            if (_core is null)
            {
                // Fallback if the page's own window couldn't be made: WinUI's WebView2 control
                // (visual hosting). The touchpad arrives as plain wheel events, so no glide, but
                // it always gets input.
                Web.Visibility = Visibility.Visible;
                await Web.EnsureCoreWebView2Async(environment);
                _core = Web.CoreWebView2;
                Web.DefaultBackgroundColor = Colors.Transparent;
            }

            var core = _core;
            var settings = core.Settings;
#if DEBUG
            settings.AreDevToolsEnabled = true;    // F12 and Inspect, in development builds only
#else
            settings.AreDevToolsEnabled = false;
#endif
            settings.IsStatusBarEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            settings.IsGeneralAutofillEnabled = true;
            settings.AreBrowserAcceleratorKeysEnabled = true;
            settings.IsSwipeNavigationEnabled = true;
            settings.IsZoomControlEnabled = true;

            ApplyWebColorScheme();
            await core.AddScriptToExecuteOnDocumentCreatedAsync(Shortcuts.BuildInjectedScript());
            await core.AddScriptToExecuteOnDocumentCreatedAsync(PageTopScript);
            _siteTweaks = new SiteTweaks(DispatcherQueue);
            _siteTweaks.SetScheme(RootGrid.ActualTheme == ElementTheme.Light ? "light" : "dark");
            await _siteTweaks.AttachAsync(core);

            core.WebMessageReceived += OnWebMessageReceived;
            core.NavigationStarting += OnNavigationStarting;
            core.NavigationCompleted += OnNavigationCompleted;
            core.SourceChanged += (_, _) => { SyncWithPage(); UpdateNavigationState(); };
            core.HistoryChanged += (_, _) => UpdateNavigationState();
            core.DocumentTitleChanged += (_, _) => SyncWithPage();
            core.NewWindowRequested += OnNewWindowRequested;
            core.ContextMenuRequested += OnContextMenuRequested;
            core.ContainsFullScreenElementChanged += (_, _) => SetFullScreen(core.ContainsFullScreenElement);

            _adFilter.Enabled = Settings.Current.BlockAds;
            _adFilter.Attach(core);
            await ApplyUBlockAsync();

            _webReady = true;
            core.Navigate(_pendingUrl ?? StartUrl());
            _pendingUrl = null;
        }
        catch (Exception ex)
        {
            Log.Error("WebView2 failed to start", ex);
            WebError.Title = "Couldn't start the web view";
            WebError.Message = "Gambit uses the Microsoft Edge WebView2 Runtime, which comes with Windows 11. Reinstalling or updating it usually fixes this.";
            SetWebError(true);
        }
    }

    private static string StartUrl()
    {
        var last = Settings.Current.LastUrl;
        if (Settings.Current.RestoreLastPage
            && Uri.TryCreate(last, UriKind.Absolute, out var uri)
            && Destinations.IsChessCom(uri))
        {
            return last;
        }
        return Destinations.ByKey("home")!.Url!;
    }

    private void OnNavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme is "about" or "data" or "blob") return;

        if (Destinations.IsChessCom(uri) || Destinations.IsSignInProvider(uri))
        {
            SetLoading(true);
            SetWebError(false);
            return;
        }

        // Links that leave chess.com open in the user's own browser.
        args.Cancel = true;
        _ = Launcher.LaunchUriAsync(uri);
    }

    private void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        SetLoading(false);
        UpdateNavigationState();

        if (args.IsSuccess)
        {
            if (Uri.TryCreate(sender.Source, UriKind.Absolute, out var uri) && Destinations.IsChessCom(uri))
            {
                Settings.Current.LastUrl = sender.Source;
            }
            return;
        }

        if (args.WebErrorStatus is CoreWebView2WebErrorStatus.OperationCanceled or CoreWebView2WebErrorStatus.Unknown)
        {
            return;
        }

        var offline = args.WebErrorStatus is CoreWebView2WebErrorStatus.Disconnected
            or CoreWebView2WebErrorStatus.HostNameNotResolved
            or CoreWebView2WebErrorStatus.CannotConnect
            or CoreWebView2WebErrorStatus.ConnectionAborted
            or CoreWebView2WebErrorStatus.ConnectionReset
            or CoreWebView2WebErrorStatus.Timeout;

        WebError.Title = offline ? "You're offline" : "This page didn't load";
        WebError.Message = offline
            ? "Gambit can't reach Chess.com. Check your internet connection, then try again."
            : "Chess.com didn't respond as expected. Try again in a moment.";
        SetWebError(true);
    }

    private void OnNewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri) || uri.Scheme == "about")
        {
            return;
        }

        // Google, Apple and Facebook sign-in use pop-ups that report back to chess.com.
        // Let WebView2 open those itself so the login can finish.
        if (Destinations.IsSignInProvider(uri))
        {
            return;
        }

        args.Handled = true;
        if (Destinations.IsChessCom(uri))
        {
            sender.Navigate(args.Uri);
        }
        else
        {
            _ = Launcher.LaunchUriAsync(uri);
        }
    }

    /// <summary>
    /// The page's right-click menu: a Fluent menu with what makes sense for what was clicked
    /// (a link, a picture, selected text, a text box, or the page itself), in place of Edge's.
    /// Where chess.com handles right-clicks itself (arrows on the board), nothing changes.
    /// </summary>
    private void OnContextMenuRequested(CoreWebView2 sender, CoreWebView2ContextMenuRequestedEventArgs args)
    {
        var target = args.ContextMenuTarget;
        // Edge's own commands, by name, for the things only the browser can do (copy, paste, ...)
        var browser = args.MenuItems.GroupBy(i => i.Name).ToDictionary(g => g.Key, g => g.First());
        var deferral = args.GetDeferral();
        args.Handled = true;

        var menu = new MenuFlyout();
        void Add(string text, string glyph, Action action, string? keys = null, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
            if (keys is not null) item.KeyboardAcceleratorTextOverride = keys;
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        void AddBrowser(string name, string text, string glyph, string? keys = null)
        {
            if (browser.TryGetValue(name, out var command))
            {
                Add(text, glyph, () => args.SelectedCommandId = command.CommandId, keys, command.IsEnabled);
            }
        }
        void Separator()
        {
            if (menu.Items.Count > 0 && menu.Items[^1] is not MenuFlyoutSeparator) menu.Items.Add(new MenuFlyoutSeparator());
        }
        void CopyText(string text)
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
        }

        if (target.HasLinkUri && Uri.TryCreate(target.LinkUri, UriKind.Absolute, out var link))
        {
            if (Destinations.IsChessCom(link)) Add("Open link", "\uE8A7", () => NavigateWeb(link.AbsoluteUri));
            Add("Open link in your browser", "\uE774", () => _ = Launcher.LaunchUriAsync(link));
            Add("Copy link", "\uE71B", () => { CopyText(link.AbsoluteUri); ShowSnackbar("\uE73E", "Link copied"); });
        }
        if (target.Kind == CoreWebView2ContextMenuTargetKind.Image)
        {
            Separator();
            AddBrowser("copyImage", "Copy image", "\uE8C8");
            AddBrowser("copyImageLocation", "Copy image link", "\uE71B");
            AddBrowser("saveImageAs", "Save image as…", "\uE792");
        }
        if (target.IsEditable)
        {
            Separator();
            AddBrowser("undo", "Undo", "\uE7A7", "Ctrl+Z");
            AddBrowser("redo", "Redo", "\uE7A6", "Ctrl+Y");
            Separator();
            AddBrowser("cut", "Cut", "\uE8C6", "Ctrl+X");
            AddBrowser("copy", "Copy", "\uE8C8", "Ctrl+C");
            AddBrowser("paste", "Paste", "\uE77F", "Ctrl+V");
            Separator();
            AddBrowser("selectAll", "Select all", "\uE8B3", "Ctrl+A");
        }
        else if (target.HasSelection)
        {
            Separator();
            AddBrowser("copy", "Copy", "\uE8C8", "Ctrl+C");
        }
        if (menu.Items.Count == 0)
        {
            // The page itself
            Add("Back", "\uE72B", GoBack, Shortcuts.TextFor("back"), sender.CanGoBack);
            Add("Forward", "\uE72A", GoForward, Shortcuts.TextFor("forward"), sender.CanGoForward);
            Add("Reload", "\uE72C", Reload, Shortcuts.TextFor("reload"));
            Separator();
            Add("Copy link to this page", "\uE71B", CopyLink, Shortcuts.TextFor("copyLink"));
            Add("Open in your browser", "\uE774", OpenInBrowser, Shortcuts.TextFor("openExternal"));
        }
#if DEBUG
        // Inspect, in development builds only
        Separator();
        AddBrowser("inspectElement", "Inspect", "\uEC7A", "Ctrl+Shift+I");
#endif

        // Edge runs its command, if one was picked, once the menu is gone.
        menu.Closed += (_, _) => deferral.Complete();

        // Where the click was, in the page's own (already scaled) pixels from its top-left corner.
        FrameworkElement anchor = _webWindow is not null ? WebSlot : Web;
        try
        {
            menu.ShowAt(anchor, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
            {
                Position = args.Location,
                ShowMode = Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowMode.Standard,
            });
        }
        catch (Exception ex)
        {
            Log.Error("Could not show the page's menu", ex);
            deferral.Complete();
        }
    }

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (!Uri.TryCreate(args.Source, UriKind.Absolute, out var source) || !Destinations.IsChessCom(source))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(args.TryGetWebMessageAsString());
            var root = doc.RootElement;
            var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
            if (type == "shortcut" && root.TryGetProperty("cmd", out var cmd) && cmd.GetString() is { } command)
            {
                Execute(command);
            }
            else if (type == "pageTop")
            {
                SamplePageTop();
            }
            else if (type == "account")
            {
                string? Text(string name) =>
                    root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                OnAccountReported(Text("state") ?? "unknown", Text("username"), Text("avatar"));
            }
        }
        catch (Exception)
        {
            // Not one of ours.
        }
    }

    private void SetLoading(bool loading)
    {
        _isLoading = loading;
        ReloadMenuItem.Text = loading ? "Stop loading" : "Reload";
        UpdateLoadingBar();
    }

    /// <summary>The loading bar floats along the page's top edge while a page loads and the page is on screen.</summary>
    private void UpdateLoadingBar()
    {
        var show = _isLoading && !IsNativePageShown && !_dialogOpen && WebSlot.ActualWidth > 0;
        if (show) LoadingBar.Width = WebSlot.ActualWidth;
        if (LoadingPopup.IsOpen != show) LoadingPopup.IsOpen = show;
    }
    private void ApplyWebColorScheme()
    {
        if (_core is null) return;
        _core.Profile.PreferredColorScheme = Settings.Current.Theme switch
        {
            "Light" => CoreWebView2PreferredColorScheme.Light,
            "Dark" => CoreWebView2PreferredColorScheme.Dark,
            _ => CoreWebView2PreferredColorScheme.Auto,
        };
    }

    private async Task ApplyUBlockAsync()
    {
        if (_core is null) return;
        try
        {
            await UBlockLite.SetEnabledAsync(_core.Profile, Settings.Current.BlockAds && Settings.Current.UseUBlockLite);
        }
        catch (Exception ex)
        {
            Log.Error("Could not update uBlock Origin Lite", ex);
        }
    }

    // ───────────────────────────── Commands and shortcuts ─────────────────────────────

    private void RegisterShortcuts()
    {
        foreach (var shortcut in Shortcuts.All.Where(s => s.Scope != ShortcutScope.Reference))
        {
            var accelerator = new KeyboardAccelerator { Key = shortcut.Key, Modifiers = shortcut.Modifiers };
            var command = shortcut.Command;
            accelerator.Invoked += (_, e) =>
            {
                e.Handled = true;
                Execute(command);
            };
            RootGrid.KeyboardAccelerators.Add(accelerator);
        }
    }

    // The sidebar's menus, opened beside Account and More (see Nav_ItemInvoked)
    private MenuFlyout AccountMenu = null!;
    private MenuFlyout MoreMenu = null!;
    private MenuFlyoutItem ForwardMenuItem = null!;
    private MenuFlyoutItem ReloadMenuItem = null!;
    private MenuFlyoutItem CopyLinkMenuItem = null!;
    private MenuFlyoutItem OpenExternalMenuItem = null!;
    private MenuFlyoutItem FullScreenMenuItem = null!;
    private MenuFlyoutItem ShortcutsMenuItem = null!;
    private MenuFlyoutItem QuitMenuItem = null!;

    private void BuildMoreMenu()
    {
        AccountMenu = new MenuFlyout();
        MoreMenu = new MenuFlyout();
        MenuFlyoutItem Add(string text, string glyph, Action action)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => action();
            MoreMenu.Items.Add(item);
            return item;
        }
        ForwardMenuItem = Add("Forward", "\uE72A", GoForward);
        ReloadMenuItem = Add("Reload", "\uE72C", Reload);
        MoreMenu.Items.Add(new MenuFlyoutSeparator());
        CopyLinkMenuItem = Add("Copy link to this page", "\uE71B", CopyLink);
        OpenExternalMenuItem = Add("Open in your browser", "\uE774", OpenInBrowser);
        MoreMenu.Items.Add(new MenuFlyoutSeparator());
        FullScreenMenuItem = Add("Full screen", "\uE740", () => SetFullScreen(!IsFullScreen));
        ShortcutsMenuItem = Add("Keyboard shortcuts", "\uE765", () => _ = ShowShortcutsAsync());
        MoreMenu.Items.Add(new MenuFlyoutSeparator());
        QuitMenuItem = Add("Quit Gambit", "\uE7E8", () => App.Instance?.Quit());
    }

    private void ApplyTooltips()
    {
        SetTip(BackButton, Shortcuts.Tip("Back", "back"));
        SetTip(ForwardButton, Shortcuts.Tip("Forward", "forward"));
        SetTip(ExitMiniButton, Shortcuts.Tip("Back to full window", "mini"));
        SetTip(MiniNavItem, Shortcuts.Tip("Mini player", "mini"));
        SetTip(MoreNavItem, "More");
        PlayerSearch.PlaceholderText = $"Find a player ({Shortcuts.TextFor("search")})";

        ForwardMenuItem.KeyboardAcceleratorTextOverride = Shortcuts.TextFor("forward");
        ReloadMenuItem.KeyboardAcceleratorTextOverride = Shortcuts.TextFor("reload");
        CopyLinkMenuItem.KeyboardAcceleratorTextOverride = Shortcuts.TextFor("copyLink");
        OpenExternalMenuItem.KeyboardAcceleratorTextOverride = Shortcuts.TextFor("openExternal");
        FullScreenMenuItem.KeyboardAcceleratorTextOverride = Shortcuts.TextFor("fullscreen");
        ShortcutsMenuItem.KeyboardAcceleratorTextOverride = Shortcuts.TextFor("shortcuts");
        QuitMenuItem.KeyboardAcceleratorTextOverride = Shortcuts.TextFor("quit");

        Nav.Loaded += (_, _) =>
        {
            // Start with the sidebar as an icon rail; Ctrl+B or ☰ expands it (inline, so it
            // never has to draw over the page's window).
            Nav.IsPaneOpen = false;
            if (Nav.SettingsItem is NavigationViewItem settingsItem)
            {
                SetTip(settingsItem, Shortcuts.Tip("Settings", "settings"));
            }
        };
    }

    /// <summary>Runs a command from a shortcut, menu, notification or the tray icon.</summary>
    public void Execute(string command)
    {
        // The same key can arrive from both XAML and the page script; act on it once.
        var now = DateTime.UtcNow;
        if (_lastCommand.TryGetValue(command, out var last) && (now - last).TotalMilliseconds < 250)
        {
            return;
        }
        _lastCommand[command] = now;

        if (Destinations.ByCommand(command) is { } destination)
        {
            if (IsCompactOverlay) SetMiniPlayer(false);
            Navigate(destination);
            return;
        }

        switch (command)
        {
            case "search": FocusSearch(); break;
            case "settings": ShowSettings(); break;
            case "back": GoBack(); break;
            case "forward": GoForward(); break;
            case "reload": Reload(); break;
            case "copyLink": CopyLink(); break;
            case "openExternal": OpenInBrowser(); break;
            case "togglePane": if (!IsCompactOverlay && !IsFullScreen) Nav.IsPaneOpen = !Nav.IsPaneOpen; break;
            case "fullscreen": SetFullScreen(!IsFullScreen); break;
            case "mini": SetMiniPlayer(!IsCompactOverlay); break;
            case "quit": App.Instance?.Quit(); break;
            case "shortcuts": _ = ShowShortcutsAsync(); break;
        }
    }

    private void FocusSearch()
    {
        // The page window may have the keyboard focus; hand it back to WinUI's content first.
        if (_webWindow is not null) SetFocus(_hwnd);
        if (IsCompactOverlay) SetMiniPlayer(false);
        if (IsFullScreen) SetFullScreen(false);
        // The search box only shows while the sidebar is open; close it again after the search.
        if (!Nav.IsPaneOpen)
        {
            Nav.IsPaneOpen = true;
            _closePaneAfterSearch = true;
        }
        Post(() => PlayerSearch.Focus(FocusState.Keyboard));
    }

    private bool _closePaneAfterSearch;

    private void CopyLink()
    {
        var url = _core?.Source;
        if (IsNativePageShown || string.IsNullOrEmpty(url)) return;
        var package = new DataPackage();
        package.SetText(url);
        package.SetWebLink(new Uri(url));
        Clipboard.SetContent(package);
        ShowSnackbar("", "Link copied");
    }

    private void OpenInBrowser()
    {
        var url = _core?.Source;
        if (IsNativePageShown || string.IsNullOrEmpty(url)) return;
        _ = Launcher.LaunchUriAsync(new Uri(url));
    }

    private async Task ShowShortcutsAsync()
    {
        if (_dialogOpen) return;
        _dialogOpen = true;
        UpdateWebWindow();
        try
        {
            var dialog = new ShortcutsDialog { XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.ActualTheme };
            await dialog.ShowAsync();
        }
        finally
        {
                _dialogOpen = false;
            UpdateWebWindow();
        }
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        // Mouse back and forward buttons. Inside the page the browser handles these itself.
        var props = e.GetCurrentPoint(RootGrid).Properties;
        if (props.IsXButton1Pressed) Execute("back");
        else if (props.IsXButton2Pressed) Execute("forward");
    }

    // Title bar and command bar handlers
    private void Back_Click(object sender, RoutedEventArgs e) => GoBack();

    // The error banner is part of the layout above the page (nothing can overlay the
    // page's window), so collapse it fully when it's closed.
    private void SetWebError(bool open)
    {
        WebError.IsOpen = open;
        WebError.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
    }

    private void WebError_Closed(InfoBar sender, InfoBarClosedEventArgs args) => SetWebError(false);

    private void Nav_BackRequested(NavigationView sender, NavigationViewBackRequestedEventArgs args) => GoBack();
    private void Reload_Click(object sender, RoutedEventArgs e) => Reload();
    private void Forward_Click(object sender, RoutedEventArgs e) => GoForward();
    private void Mini_Click(object sender, RoutedEventArgs e) => SetMiniPlayer(!IsCompactOverlay);

    // ───────────────────────────── Find a player ─────────────────────────────

    private void PlayerSearch_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;

        _searchTimer.Stop();
        _searchCts?.Cancel();
        var text = sender.Text.Trim();
        if (text.Length == 0)
        {
            sender.ItemsSource = null;
            return;
        }

        sender.ItemsSource = new List<PlayerSuggestion>
        {
            new() { Glyph = "", Primary = $"Looking for “{text}”…", Secondary = "Searching Chess.com" },
        };
        _searchTimer.Start();
    }

    private async Task LookupPlayerAsync(string text)
    {
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        if (text.Length == 0) return;

        if (!ChessComApi.IsValidUsername(text))
        {
            PlayerSearch.ItemsSource = new List<PlayerSuggestion>
            {
                new() { Glyph = "", Primary = "Type a Chess.com username", Secondary = "3 to 25 letters, numbers, - or _" },
            };
            return;
        }

        try
        {
            var profile = await ChessComApi.GetProfileAsync(text, cts.Token);
            if (cts.IsCancellationRequested || PlayerSearch.Text.Trim() != text) return;

            if (profile is null)
            {
                PlayerSearch.ItemsSource = new List<PlayerSuggestion>
                {
                    new() { Glyph = "", Primary = $"No player named “{text}”", Secondary = "Check the spelling and try again" },
                };
                return;
            }

            var details = string.Join(" · ", new[] { profile.Name, profile.CountryName }.Where(s => !string.IsNullOrWhiteSpace(s)));
            PlayerSearch.ItemsSource = new List<PlayerSuggestion>
            {
                new()
                {
                    Username = profile.Username,
                    Avatar = profile.AvatarUrl is null ? null : new BitmapImage(new Uri(profile.AvatarUrl)),
                    Primary = profile.Title is null ? profile.Username : $"{profile.Title} {profile.Username}",
                    Secondary = details.Length > 0 ? $"{details} · Open profile" : "Open profile on Chess.com",
                    Action = "profile",
                },
                new()
                {
                    Username = profile.Username,
                    Glyph = "",
                    Primary = $"View {profile.Username}'s stats",
                    Secondary = "Ratings and recent games, in Gambit",
                    Action = "stats",
                },
            };
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Error("Player lookup failed", ex);
            PlayerSearch.ItemsSource = new List<PlayerSuggestion>
            {
                new() { Glyph = "", Primary = "Couldn't reach Chess.com", Secondary = "Check your connection and try again" },
            };
        }
    }

    private void PlayerSearch_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        // Keep the typed text; the action runs when the suggestion is submitted.
    }

    private void PlayerSearch_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        string? username = null;
        var action = "profile";
        if (args.ChosenSuggestion is PlayerSuggestion chosen)
        {
            if (chosen.Action.Length == 0) return;
            username = chosen.Username;
            action = chosen.Action;
        }
        else if (ChessComApi.IsValidUsername(args.QueryText))
        {
            username = args.QueryText.Trim();
        }

        if (username is null) return;

        sender.Text = "";
        sender.ItemsSource = null;
        if (_closePaneAfterSearch)
        {
            Nav.IsPaneOpen = false;
            _closePaneAfterSearch = false;
        }
        if (action == "stats")
        {
            ShowStats(username);
        }
        else
        {
            OpenUrl($"{Destinations.ChessCom}/member/{Uri.EscapeDataString(username)}");
            if (_webWindow is not null) { _webWindow.Focus(); _controller?.MoveFocus(CoreWebView2MoveFocusReason.Programmatic); }
            else Web.Focus(FocusState.Programmatic);
        }
    }

    // ───────────────────────────── Window modes ─────────────────────────────

    private bool IsFullScreen => AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;

    private bool IsCompactOverlay => AppWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay;

    /// <summary>Gambit's normal window presenter, from startup.</summary>
    private OverlappedPresenter? _overlapped;

    /// <summary>Whether the window was maximized before the mini player or full screen, to come back that way.</summary>
    private bool _wasMaximized;

    private bool IsMaximizedNow => IsZoomed(_hwnd) || AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };

    private void SetFullScreen(bool on)
    {
        if (on == IsFullScreen) return;
        if (on)
        {
            if (IsCompactOverlay) SetMiniPlayer(false);
            _wasMaximized = IsMaximizedNow;
            SwitchPresenter(() => AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen));
            ShowSnackbar("", $"Press {Shortcuts.TextFor("fullscreen")} to exit full screen");
        }
        else
        {
            SwitchPresenter(BackToOverlapped, restoreBounds: true);
        }
    }

    private void SetMiniPlayer(bool on)
    {
        if (on == IsCompactOverlay) return;
        if (on)
        {
            if (IsFullScreen) SetFullScreen(false);
            _wasMaximized = IsMaximizedNow;
            SaveNormalBounds();
            SwitchPresenter(() =>
            {
                var presenter = CompactOverlayPresenter.Create();
                presenter.InitialSize = CompactOverlaySize.Large;
                AppWindow.SetPresenter(presenter);

                // Big enough for a board; Windows caps picture-in-picture windows at its own maximum.
                var scale = GetDpiForWindow(_hwnd) / 96.0;
                AppWindow.Resize(new SizeInt32((int)(500 * scale), (int)(560 * scale)));
            });
            ShowWeb();
        }
        else
        {
            SwitchPresenter(BackToOverlapped, restoreBounds: true);
        }
    }

    /// <summary>
    /// Back to the normal window, not maximized yet. Windows brings back a maximized state
    /// on its own here; moving the window to its saved bounds while it's in that state left
    /// it "maximized" in the wrong place: square corners, its top above the screen.
    /// </summary>
    private void BackToOverlapped()
    {
        if (_overlapped is not null) AppWindow.SetPresenter(_overlapped);
        else AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
        if (IsZoomed(_hwnd))
        {
            if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.Restore();
            if (IsZoomed(_hwnd)) ShowWindow(_hwnd, 9 /* SW_RESTORE */);
        }
    }

    private bool _switchingPresenter;

    /// <summary>Changes window mode without letting the in-between sizes overwrite the saved window bounds.</summary>
    private void SwitchPresenter(Action change, bool restoreBounds = false)
    {
        var bounds = _normalBounds;
        _switchingPresenter = true;
        try
        {
            change();
            if (restoreBounds)
            {
                if (bounds is { } b)
                {
                    bounds = OnScreen(b);
                    AppWindow.MoveAndResize(bounds.Value);
                }
                if (_wasMaximized && AppWindow.Presenter is OverlappedPresenter presenter) presenter.Maximize();
            }
        }
        finally
        {
            _switchingPresenter = false;
        }
        _normalBounds = bounds;
        ApplyChrome();
    }

    /// <summary>Window bounds moved and shrunk as needed to fit the work area of the screen they're on.</summary>
    private static RectInt32 OnScreen(RectInt32 r)
    {
        var work = DisplayArea.GetFromRect(r, DisplayAreaFallback.Nearest).WorkArea;
        var width = Math.Min(r.Width, work.Width);
        var height = Math.Min(r.Height, work.Height);
        var x = Math.Clamp(r.X, work.X, work.X + work.Width - width);
        var y = Math.Clamp(r.Y, work.Y, work.Y + work.Height - height);
        return new RectInt32(x, y, width, height);
    }

    /// <summary>Shows or hides parts of the window for the current mode.</summary>
    private void ApplyChrome()
    {
        var full = IsFullScreen;
        var mini = IsCompactOverlay;

        // The mini player has no sidebar, so it gets a slim strip instead.
        AppTitleBar.Visibility = mini ? Visibility.Visible : Visibility.Collapsed;
        Nav.IsPaneVisible = !full && !mini;
        AppWindow.TitleBar.PreferredHeightOption = mini ? TitleBarHeightOption.Tall : TitleBarHeightOption.Standard;
        TopStrip.Visibility = !mini && !full ? Visibility.Visible : Visibility.Collapsed;
        TopStrip.Height = Math.Max(28, AppWindow.TitleBar.Height / (GetDpiForWindow(_hwnd) / 96.0));
        FullScreenMenuItem.Text = full ? "Exit full screen" : "Full screen";
        UpdateDragRegions();
    }

    private Windows.Graphics.RectInt32[] _captionRects = [];
    private Windows.Graphics.RectInt32[] _passthroughRects = [];

    /// <summary>
    /// With no title bar, tells Windows which parts of the window drag it: the sidebar's empty
    /// stretch between the pages and the items at its bottom, or in the mini player its strip.
    /// The window buttons take care of themselves.
    /// </summary>
    private void UpdateDragRegions()
    {
        if (RootGrid.XamlRoot is null || _reallyClosing || AppWindow?.Presenter is null) return;
        var scale = RootGrid.XamlRoot.RasterizationScale;
        Windows.Graphics.RectInt32 Px(Windows.Foundation.Rect r) => new(
            (int)Math.Round(r.X * scale), (int)Math.Round(r.Y * scale), (int)Math.Round(r.Width * scale), (int)Math.Round(r.Height * scale));
        static Windows.Foundation.Rect Bounds(FrameworkElement e) =>
            e.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, e.ActualWidth, e.ActualHeight));

        Windows.Graphics.RectInt32[] caption = [], passthrough = [];
        if (IsCompactOverlay)
        {
            if (AppTitleBar.ActualHeight > 0)
            {
                caption = [Px(Bounds(AppTitleBar))];
                passthrough = [Px(Bounds(BackButton)), Px(Bounds(ForwardButton)), Px(Bounds(ExitMiniButton))];
            }
        }
        else if (!IsFullScreen)
        {
            var rects = new List<Windows.Graphics.RectInt32>();
            if (TopStrip.ActualHeight > 0) rects.Add(Px(Bounds(TopStrip)));
            if (Nav.MenuItems.OfType<NavigationViewItem>().LastOrDefault() is { ActualHeight: > 0 } last && MiniNavItem.ActualHeight > 0)
            {
                var top = Bounds(last).Bottom;
                var bottom = Bounds(MiniNavItem).Top;
                var width = Nav.IsPaneOpen ? Nav.OpenPaneLength : Nav.CompactPaneLength;
                if (bottom - top > 4) rects.Add(Px(new Windows.Foundation.Rect(0, top, width, bottom - top)));
            }
            caption = [.. rects];
        }

        var source = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        if (!caption.SequenceEqual(_captionRects))
        {
            source.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Caption, caption);
            _captionRects = caption;
        }
        if (!passthrough.SequenceEqual(_passthroughRects))
        {
            source.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, passthrough);
            _passthroughRects = passthrough;
        }
    }
    // ───────────────────────────── Appearance ─────────────────────────────

    // ───────────────────────────── Tooltips ─────────────────────────────

    private readonly Dictionary<FrameworkElement, string> _tips = [];
    private DispatcherQueueTimer? _tipTimer;
    private FrameworkElement? _tipTarget;
    private SteadyBackdrop? _tipBackdrop;

    /// <summary>
    /// Gives an element a tooltip shown in a windowed popup, so it appears above the page's
    /// own window. (XAML's ToolTip draws inside Gambit's window, underneath the page.)
    /// </summary>
    private void SetTip(FrameworkElement element, string text)
    {
        if (_tipTimer is null)
        {
            _tipTimer = DispatcherQueue.CreateTimer();
            _tipTimer.Interval = TimeSpan.FromMilliseconds(500);
            _tipTimer.IsRepeating = false;
            _tipTimer.Tick += (_, _) => ShowTip();
        }

        // Swap out XAML's tooltip (including NavigationView's automatic ones) for ours.
        ToolTipService.SetToolTip(element, new ToolTip { Visibility = Visibility.Collapsed });
        AutomationProperties.SetHelpText(element, text);

        var isNew = !_tips.ContainsKey(element);
        _tips[element] = text;
        if (isNew)
        {
            element.PointerEntered += (_, _) => { _tipTarget = element; _tipTimer.Stop(); _tipTimer.Start(); };
            element.PointerExited += (_, _) => HideTip(element);
            element.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => HideTip(element)), true);
            element.Unloaded += (_, _) => HideTip(element);
        }
        else if (_tipTarget == element && TipPopup.IsOpen)
        {
            TipText.Text = text;
        }
    }

    private void ShowTip()
    {
        var target = _tipTarget;
        if (target is null || target.XamlRoot is null || !_tips.TryGetValue(target, out var text) || text.Length == 0) return;

        // Sidebar labels are already visible when the pane is expanded.
        var inSidebar = target is NavigationViewItem;
        if (inSidebar && Nav.IsPaneOpen) return;

        TipText.Text = text;
        TipBorder.RequestedTheme = RootGrid.ActualTheme;
        // Acrylic like the right-click menu, kept "active" so it doesn't turn flat while the
        // page has the keyboard (Windows counts Gambit's window as inactive then).
        if (_tipBackdrop is null)
        {
            _tipBackdrop = new SteadyBackdrop("Acrylic") { IsInputActive = true };
            TipPopup.SystemBackdrop = _tipBackdrop;
        }
        _tipBackdrop.SetTheme(RootGrid.ActualTheme);
        TipBorder.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = TipBorder.DesiredSize;
        var bounds = target.TransformToVisual(RootGrid).TransformBounds(
            new Windows.Foundation.Rect(0, 0, target.ActualWidth, target.ActualHeight));

        double x, y;
        if (inSidebar)
        {
            x = bounds.Right + 8;
            y = bounds.Top + (bounds.Height - size.Height) / 2;
        }
        else
        {
            x = bounds.Left + (bounds.Width - size.Width) / 2;
            y = bounds.Bottom + 6;
        }
        TipPopup.HorizontalOffset = Math.Clamp(x, 4, Math.Max(4, RootGrid.ActualWidth - size.Width - 4));
        TipPopup.VerticalOffset = Math.Clamp(y, 4, Math.Max(4, RootGrid.ActualHeight - size.Height - 4));
        TipPopup.IsOpen = true;
    }

    private void HideTip(FrameworkElement element)
    {
        if (_tipTarget != element) return;
        _tipTarget = null;
        _tipTimer?.Stop();
        TipPopup.IsOpen = false;
    }

    private SteadyBackdrop? _backdrop;
    private bool _mainActive = true;

    private void ApplyBackdrop()
    {
        _backdrop = new SteadyBackdrop(Settings.Current.Backdrop) { IsInputActive = _mainActive };
        _backdrop.SetTheme(RootGrid.ActualTheme);
        _backdropTheme = RootGrid.ActualTheme;
        SystemBackdrop = _backdrop;
    }

    private void UpdateActiveLook()
    {
        if (_backdrop is not null) _backdrop.IsInputActive = _mainActive;
        TopTitle.Opacity = _mainActive ? 1 : 0.6;   // like Windows' own title bars
        UpdateCaptionButtons();
    }

    // ── The bar above the page, tinted like Safari's ──

    private Windows.UI.Color? _pageColor;

    /// <summary>The page's top color while the page is on screen, else null (Mica shows instead).</summary>
    private Windows.UI.Color? PageColorShown => IsNativePageShown ? null : _pageColor;

    /// <summary>
    /// The bar's color: the page's, and in dark mode a shade darker, so the bar reads as a frame
    /// above the page rather than part of it.
    /// </summary>
    private Windows.UI.Color? BarColor => PageColorShown is { } c && RootGrid.ActualTheme == ElementTheme.Dark
        ? Windows.UI.Color.FromArgb(255, (byte)(c.R * 0.85), (byte)(c.G * 0.85), (byte)(c.B * 0.85))
        : PageColorShown;

    private void ApplyTopStripColor()
    {
        TopStrip.Background = BarColor is { } color ? new SolidColorBrush(color) : null;
        if (BarColor is { } tint) TopTitleText.Foreground = new SolidColorBrush(IsDark(tint) ? Colors.White : Windows.UI.Color.FromArgb(0xE4, 0, 0, 0));
        else TopTitleText.ClearValue(TextBlock.ForegroundProperty);   // the theme's text color, on Mica
        UpdateCaptionButtons();
    }

    private static bool IsDark(Windows.UI.Color c) => 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B < 140;

    private bool _sampling, _sampleAgain;

    /// <summary>
    /// Takes the bar's color from what the page actually shows along its top edge, like Safari:
    /// a quick screenshot, cut down to one row of 64 points. The page's styles can't say what
    /// color a picture, texture or gradient is.
    /// </summary>
    private async void SamplePageTop()
    {
        if (_core is null || IsNativePageShown) return;
        if (Settings.Current.FluentSiteTheme)
        {
            // The Fluent theme makes the page see-through over Mica, so the bar shows Mica too.
            _pageColor = null;
            ApplyTopStripColor();
            return;
        }
        if (_sampling)
        {
            _sampleAgain = true;
            return;
        }
        _sampling = true;
        try
        {
            do
            {
                _sampleAgain = false;
                var color = await CapturePageTopAsync();
                if (_pageColor is { } current && Distance(color, current) > 12)
                {
                    // A new color: look again a moment later, and only take it if it holds. A
                    // touchpad bounce past the top, or a page halfway through loading, shows
                    // colors for an instant that aren't the page's.
                    for (var tries = 0; tries < 4; tries++)
                    {
                        await Task.Delay(250);
                        if (IsNativePageShown || _core is null) return;
                        var again = await CapturePageTopAsync();
                        if (Distance(again, color) <= 12) break;
                        color = again;
                        if (tries == 3) color = current;   // never settled: keep what we had
                    }
                }
                _pageColor = color;
                ApplyTopStripColor();
            }
            while (_sampleAgain && !IsNativePageShown);
        }
        catch (Exception ex)
        {
            Log.Error("Could not sample the page's top color", ex);
        }
        finally
        {
            _sampling = false;
        }
    }

    /// <summary>The page's top edge, as one row of 64 points from a quick screenshot, reduced to its main color.</summary>
    private async Task<Windows.UI.Color> CapturePageTopAsync()
    {
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await _core!.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, stream);
        stream.Seek(0);
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
        const uint columns = 64;
        var transform = new Windows.Graphics.Imaging.BitmapTransform
        {
            // Rows about 3 pixels tall; keep only the top one.
            ScaledWidth = columns,
            ScaledHeight = Math.Max(1, decoder.PixelHeight / 3),
            Bounds = new Windows.Graphics.Imaging.BitmapBounds { X = 0, Y = 0, Width = columns, Height = 1 },
            InterpolationMode = Windows.Graphics.Imaging.BitmapInterpolationMode.Linear,
        };
        var pixels = await decoder.GetPixelDataAsync(
            Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Ignore, transform,
            Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation, Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
        // The last two points can be the page's own scroll bar.
        return DominantColor(pixels.DetachPixelData(), (int)columns - 2);
    }

    private static int Distance(Windows.UI.Color a, Windows.UI.Color b) =>
        Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));

    /// <summary>
    /// The color most of the points share (grouped loosely, so a texture counts as one color),
    /// averaged: the page's background rather than a logo or a card that reaches the top.
    /// </summary>
    private static Windows.UI.Color DominantColor(byte[] bgra, int count)
    {
        var groups = new Dictionary<int, (int B, int G, int R, int N)>();
        for (var i = 0; i < count && i * 4 + 2 < bgra.Length; i++)
        {
            int b = bgra[i * 4], g = bgra[i * 4 + 1], r = bgra[i * 4 + 2];
            var key = (r >> 5) << 6 | (g >> 5) << 3 | (b >> 5);
            groups.TryGetValue(key, out var s);
            groups[key] = (s.B + b, s.G + g, s.R + r, s.N + 1);
        }
        var top = groups.Values.MaxBy(s => s.N);
        return top.N == 0 ? Colors.Black : Windows.UI.Color.FromArgb(255, (byte)(top.R / top.N), (byte)(top.G / top.N), (byte)(top.B / top.N));
    }

    /// <summary>
    /// Tells Gambit when what's along the page's top edge may have changed, so it looks again
    /// (SamplePageTop): once scrolling, touchpad movement (and the bounce past either end) or
    /// resizing settles, as the page loads, and when the element or background at the top changes.
    /// </summary>
    private const string PageTopScript = """
        (() => {
          if (window.top !== window) return;
          let timer = 0, lastKey = '';
          const ping = () => window.chrome?.webview?.postMessage(JSON.stringify({ type: 'pageTop' }));
          const soon = (ms = 150) => { clearTimeout(timer); timer = setTimeout(ping, ms); };
          const check = () => {
            const el = document.elementFromPoint(Math.max(1, innerWidth / 2), 1);
            const style = el && getComputedStyle(el);
            const key = el ? [el.tagName, el.getAttribute('class'), style.backgroundColor, style.backgroundImage.slice(0, 120)].join('|') : '';
            if (key !== lastKey) { lastKey = key; soon(500); }
          };
          // Half a second after the last movement: a touchpad bounce past the top happens with no
          // scrolling at all, after the last wheel event.
          addEventListener('scroll', () => soon(500), { passive: true, capture: true });
          addEventListener('wheel', () => soon(500), { passive: true, capture: true });
          addEventListener('resize', () => soon(250));
          addEventListener('DOMContentLoaded', () => soon(50));
          addEventListener('load', () => { soon(50); setTimeout(ping, 800); });
          setInterval(check, 1000);
        })();
        """;

    private void ApplyTheme()
    {
        RootGrid.RequestedTheme = Settings.Current.Theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        // RootGrid doesn't raise ActualThemeChanged for a change to its own RequestedTheme.
        OnThemeChanged();
        ApplyWebColorScheme();
    }

    private ElementTheme _backdropTheme;

    /// <summary>Everything that follows the theme: the window material, the bar above the page, and the page's scheme.</summary>
    private void OnThemeChanged()
    {
        // A fresh backdrop: an existing one keeps the old theme's tint.
        if (_backdrop is null || _backdropTheme != RootGrid.ActualTheme) ApplyBackdrop();
        ApplyTopStripColor();   // also the caption buttons
        _siteTweaks?.SetScheme(RootGrid.ActualTheme == ElementTheme.Light ? "light" : "dark");
    }

    private void UpdateCaptionButtons()
    {
        var dark = BarColor is { } barColor ? IsDark(barColor) : RootGrid.ActualTheme == ElementTheme.Dark;
        if (AppWindow?.TitleBar is not { } bar) return;   // the window has closed
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = dark ? Colors.White : Colors.Black;
        bar.ButtonHoverForegroundColor = dark ? Colors.White : Colors.Black;
        bar.ButtonPressedForegroundColor = dark ? ColorHelper.FromArgb(0xC5, 0xFF, 0xFF, 0xFF) : ColorHelper.FromArgb(0x9E, 0, 0, 0);
        bar.ButtonHoverBackgroundColor = dark ? ColorHelper.FromArgb(0x15, 0xFF, 0xFF, 0xFF) : ColorHelper.FromArgb(0x0F, 0, 0, 0);
        bar.ButtonPressedBackgroundColor = dark ? ColorHelper.FromArgb(0x0B, 0xFF, 0xFF, 0xFF) : ColorHelper.FromArgb(0x0A, 0, 0, 0);
        bar.ButtonInactiveForegroundColor = dark ? ColorHelper.FromArgb(0x5D, 0xFF, 0xFF, 0xFF) : ColorHelper.FromArgb(0x5C, 0, 0, 0);
    }

    public void ShowSnackbar(string glyph, string text)
    {
        SnackbarGlyph.Glyph = glyph;
        SnackbarText.Text = text;

        // Bottom center of the content area. The popup is its own window, so it shows
        // above the web view's window too.
        Snackbar.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = Snackbar.DesiredSize;
        SnackbarPopup.HorizontalOffset = Math.Max(0, (ContentRoot.ActualWidth - size.Width) / 2);
        SnackbarPopup.VerticalOffset = Math.Max(0, ContentRoot.ActualHeight - size.Height - 32);
        SnackbarPopup.IsOpen = true;
        Snackbar.Opacity = 1;
        _snackbarTimer.Stop();
        _snackbarTimer.Start();

        // Screen readers announce it too.
        var peer = FrameworkElementAutomationPeer.FromElement(Snackbar) ?? FrameworkElementAutomationPeer.CreatePeerForElement(Snackbar);
        peer?.RaiseNotificationEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.ImportantMostRecent, text, "gambit-snackbar");
    }

    private void OnSettingChanged(string name)
    {
        switch (name)
        {
            case "Theme": ApplyTheme(); break;
            case "Backdrop": ApplyBackdrop(); break;
            case "CloseToTray": ApplyTray(); break;
            case "BlockAds":
                _adFilter.Enabled = Settings.Current.BlockAds;
                _ = ApplyUBlockAsync();
                _ = _siteTweaks?.RefreshAsync();
                break;
            case "HideSiteMenu":
            case "FluentSiteTheme":
                _ = _siteTweaks?.RefreshAsync();
                if (name == "FluentSiteTheme")
                {
                    RenewPageBackground();
                    Post(SamplePageTop, Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);   // after the restyle
                }
                break;
            case "UseUBlockLite": _ = ApplyUBlockAsync(); break;
            case "Username":
            case "MoveAlerts":
            case "MoveAlertMinutes":
                App.Instance?.Alerts?.Restart();
                break;
        }
    }

    /// <summary>
    /// Makes WebView2 drop the background it paints beneath the page. When Gambit starts with
    /// the Fluent theme off, the page is opaque, and WebView2 settles on Chromium's dark default
    /// (#121212) for beneath it. Once the theme makes the page see-through, that flat color
    /// shows instead of Mica, on every page until Gambit restarts. Switching the default
    /// background to a solid color and back resets it. This runs from Settings, where the
    /// page is hidden, so the brief solid color never shows.
    /// </summary>
    private void RenewPageBackground()
    {
        if (_controller is not null) _controller.DefaultBackgroundColor = Colors.Black;
        else if (Web.CoreWebView2 is not null) Web.DefaultBackgroundColor = Colors.Black;
        else return;
        Post(() =>
        {
            if (_controller is not null) _controller.DefaultBackgroundColor = Colors.Transparent;
            else Web.DefaultBackgroundColor = Colors.Transparent;
        }, Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
    }

    private bool _closed;

    /// <summary>
    /// Queues work for the UI thread. It's skipped once the window has closed (the window
    /// deactivates as it closes, and work queued then would find it gone), and an error in it is
    /// logged: queued work bypasses Application.UnhandledException, so an exception there would
    /// end the app.
    /// </summary>
    private void Post(Action action, Microsoft.UI.Dispatching.DispatcherQueuePriority priority = Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal) =>
        DispatcherQueue.TryEnqueue(priority, () =>
        {
            if (_closed) return;
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Log.Error("Queued UI work failed", ex);
            }
        });

    private void OnDailyWaitingChanged(IReadOnlyList<DailyGame> waiting)
    {
        if (_dailyBadge is null) return;
        _dailyBadge.Value = waiting.Count;
        _dailyBadge.Visibility = waiting.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var label = waiting.Count switch
        {
            0 => "Daily games",
            1 => "Daily games · 1 waiting for your move",
            _ => $"Daily games · {waiting.Count} waiting for your move",
        };
        SetTip(_navItems["daily"], $"{label} ({Shortcuts.TextFor("nav:daily")})");
        AutomationProperties.SetName(_navItems["daily"], label);
    }

    // ───────────────────────────── Account ─────────────────────────────

    /// <summary>The page reports whether you're signed in to chess.com.</summary>
    private void OnAccountReported(string state, string? username, string? avatar)
    {
        if (state == "unknown") return;
        if (state == "in" && !ChessComApi.IsValidUsername(username)) return;
        if (state == _accountState && string.Equals(username, _accountUser, StringComparison.OrdinalIgnoreCase)) return;

        _accountState = state;
        _accountUser = state == "in" ? username : null;
        BuildAccountMenu();

        if (_accountUser is { } user)
        {
            _ = LoadAvatarAsync(user, avatar);

            // First sign-in: set up My stats and move alerts with this account.
            if (string.IsNullOrWhiteSpace(Settings.Current.Username))
            {
                Settings.Update("Username", s => s.Username = user);
                ShowSnackbar("", $"Signed in as {user}. My stats and move alerts now use this account.");
            }
        }
        else
        {
            SetAccountPicture(null);
        }
    }

    private async Task LoadAvatarAsync(string username, string? avatarUrl)
    {
        try
        {
            avatarUrl ??= (await ChessComApi.GetProfileAsync(username))?.AvatarUrl;
            if (!string.Equals(_accountUser, username, StringComparison.OrdinalIgnoreCase)) return;

            SetAccountPicture(Uri.TryCreate(avatarUrl, UriKind.Absolute, out var uri) ? new BitmapImage(uri) : null);
        }
        catch (Exception ex)
        {
            Log.Error("Could not load the account picture", ex);
        }
    }

    private void BuildAccountMenu()
    {
        AccountMenu.Items.Clear();
        var site = Destinations.ChessCom;

        if (_accountUser is { } user)
        {
            AddAccountItem(user, "", () => OpenUrl($"{site}/member/{Uri.EscapeDataString(user)}"), "Your Chess.com profile");
            AddAccountItem("My stats", "", () => ShowStats(user), shortcut: Shortcuts.TextFor("nav:stats"));
            AccountMenu.Items.Add(new MenuFlyoutSeparator());
            AddAccountItem("Messages", "", () => OpenUrl($"{site}/messages"));
            AddAccountItem("Notifications", "", () => OpenUrl($"{site}/notifications"));
            AddAccountItem("Friends", "", () => OpenUrl($"{site}/friends"));
            AddAccountItem("Chess.com settings", "", () => OpenUrl($"{site}/settings"));
            AccountMenu.Items.Add(new MenuFlyoutSeparator());
            AddAccountItem("Log out", "", () => OpenUrl($"{site}/logout"));

            AccountNavItem.Content = user;
            SetTip(AccountNavItem, $"Signed in as {user}");
            AutomationProperties.SetName(AccountNavItem, $"Account, signed in as {user}");
        }
        else
        {
            AddAccountItem("Log in", "", () => OpenUrl($"{site}/login_and_go?returnUrl={Uri.EscapeDataString(CurrentChessComUrl())}"));
            AddAccountItem("Sign up", "", () => OpenUrl($"{site}/register"));

            AccountNavItem.Content = "Log in";
            SetTip(AccountNavItem, "Log in to Chess.com");
            AutomationProperties.SetName(AccountNavItem, "Account, not signed in");
        }
    }

    private void AddAccountItem(string text, string glyph, Action action, string? tooltip = null, string? shortcut = null)
    {
        var item = new MenuFlyoutItem
        {
            Text = text,
            Icon = new FontIcon { Glyph = glyph },
            Command = new RelayCommand(action),
        };
        if (shortcut is not null) item.KeyboardAcceleratorTextOverride = shortcut;
        if (tooltip is not null) ToolTipService.SetToolTip(item, tooltip);
        AccountMenu.Items.Add(item);
    }

    /// <summary>Your chess.com picture, round, as the Account item's icon; the person glyph without one.</summary>
    private void SetAccountPicture(ImageSource? picture)
    {
        if (picture is null)
        {
            AccountNavItem.Icon = new FontIcon { Glyph = "\uE77B" };
            return;
        }
        var icon = new ImageIcon { Source = picture };
        icon.SizeChanged += (_, e) =>
        {
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(icon);
            var circle = visual.Compositor.CreateEllipseGeometry();
            circle.Center = new System.Numerics.Vector2((float)e.NewSize.Width / 2, (float)e.NewSize.Height / 2);
            circle.Radius = circle.Center;
            visual.Clip = visual.Compositor.CreateGeometricClip(circle);
        };
        AccountNavItem.Icon = icon;
    }

    private string CurrentChessComUrl()
    {
        var source = _core?.Source;
        return Uri.TryCreate(source, UriKind.Absolute, out var uri) && Destinations.IsChessCom(uri)
            && !uri.AbsolutePath.StartsWith("/login", StringComparison.OrdinalIgnoreCase)
            ? source!
            : Destinations.ByKey("home")!.Url!;
    }

    // ───────────────────────────── Rounded page corner ─────────────────────────────

    // ───────────────────────────── Tray icon ─────────────────────────────

    private void ApplyTray()
    {
        if (Settings.Current.CloseToTray && _tray is null)
        {
            try
            {
                var menu = new MenuFlyout();
                menu.Items.Add(new MenuFlyoutItem { Text = "Open Gambit", Command = new RelayCommand(BringToFront) });
                menu.Items.Add(new MenuFlyoutSeparator());
                menu.Items.Add(new MenuFlyoutItem { Text = "Play online", Command = new RelayCommand(() => { BringToFront(); Execute("nav:play"); }) });
                menu.Items.Add(new MenuFlyoutItem { Text = "Puzzles", Command = new RelayCommand(() => { BringToFront(); Execute("nav:puzzles"); }) });
                menu.Items.Add(new MenuFlyoutItem { Text = "Daily games", Command = new RelayCommand(() => { BringToFront(); Execute("nav:daily"); }) });
                menu.Items.Add(new MenuFlyoutSeparator());
                menu.Items.Add(new MenuFlyoutItem { Text = "Quit Gambit", Command = new RelayCommand(() => App.Instance?.Quit()) });

                _tray = new TaskbarIcon
                {
                    ToolTipText = "Gambit",
                    Icon = new System.Drawing.Icon(AppPaths.Asset("Gambit.ico")),
                    ContextMenuMode = ContextMenuMode.PopupMenu,
                    ContextFlyout = menu,
                    NoLeftClickDelay = true,
                    LeftClickCommand = new RelayCommand(BringToFront),
                };
                _tray.ForceCreate(false);
            }
            catch (Exception ex)
            {
                Log.Error("Could not create the tray icon", ex);
                _tray = null;
            }
        }
        else if (!Settings.Current.CloseToTray && _tray is not null)
        {
            _tray.Dispose();
            _tray = null;
        }
    }

    // ───────────────────────────── Window placement and lifetime ─────────────────────────────

    public void BringToFront()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }
        Activate();
        SetForegroundWindow(_hwnd);
    }

    public void CloseForReal()
    {
        _reallyClosing = true;
        Close();
    }

    private void RestorePlacement()
    {
        var scale = GetDpiForWindow(_hwnd) / 96.0;
        var saved = Settings.Current.Window;
        if (saved is { Width: > 300, Height: > 300 }
            && DisplayArea.GetFromRect(new RectInt32(saved.X, saved.Y, saved.Width, saved.Height), DisplayAreaFallback.None) is not null)
        {
            var normal = OnScreen(new RectInt32(saved.X, saved.Y, saved.Width, saved.Height));
            AppWindow.MoveAndResize(normal);
            _normalBounds = normal;
            if (saved.Maximized && AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.Maximize();
            }
            return;
        }

        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var width = Math.Min((int)(1320 * scale), work.Width - (int)(48 * scale));
        var height = Math.Min((int)(900 * scale), work.Height - (int)(48 * scale));
        var bounds = new RectInt32(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height);
        AppWindow.MoveAndResize(bounds);
        _normalBounds = bounds;
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!_switchingPresenter
            && (args.DidPositionChange || args.DidSizeChange)
            && sender.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
        {
            SaveNormalBounds();
        }
        UpdateWebWindow();
        if (args.DidPositionChange) _controller?.NotifyParentWindowPositionChanged();   // keeps the page's popups in place
        if (args.DidPresenterChange)
        {
            FollowContent();
            ApplyChrome();
        }
    }

    private void SaveNormalBounds()
    {
        // Windows can report "restored" for a window that is in fact maximized or minimized.
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored } && !IsZoomed(_hwnd) && !IsIconic(_hwnd))
        {
            _normalBounds = new RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
        }
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_normalBounds is { } b)
        {
            Settings.Current.Window = new WindowPlacement
            {
                X = b.X,
                Y = b.Y,
                Width = b.Width,
                Height = b.Height,
                Maximized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized },
            };
        }
        Settings.Save();

        if (!_reallyClosing && Settings.Current.CloseToTray && _tray is not null)
        {
            args.Cancel = true;
            AppWindow.Hide();
            if (!Settings.Current.TrayHintShown)
            {
                Toasts.ShowMessage("Gambit is still running", "It's in the notification area by the clock. You can change this in Settings.");
                Settings.Update("TrayHintShown", s => s.TrayHintShown = true);
            }
            return;
        }

        _closed = true;
        _tray?.Dispose();
        _tray = null;
        App.Instance?.Alerts?.Dispose();
        _controller?.Close();
        _controller = null;
        _webWindow?.Dispose();
        _webWindow = null;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hwnd);
}

/// <summary>Native pages that can reload their data with F5.</summary>
public interface IRefreshable
{
    void Refresh();
}
