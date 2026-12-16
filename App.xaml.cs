using Gambit.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;

namespace Gambit;

public partial class App : Application
{
    public static App? Instance { get; private set; }

    public MainWindow? Window { get; private set; }

    public MoveAlerts? Alerts { get; private set; }

    private DispatcherQueue? _ui;

    public App()
    {
        Instance = this;
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            Log.Error("Unhandled exception", e.Exception);
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _ui = DispatcherQueue.GetForCurrentThread();
        Settings.Load();

        Toasts.OpenRequested += url => _ui.TryEnqueue(() =>
        {
            Window?.BringToFront();
            if (!string.IsNullOrEmpty(url)) Window?.OpenUrl(url);
        });
        Toasts.Initialize();

        Alerts = new MoveAlerts(_ui);

        Window = new MainWindow();
        Window.Activate();

        // Launched by clicking a notification while Gambit wasn't running.
        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        HandleActivation(activation);
        HandleCommandLine(Environment.GetCommandLineArgs().Skip(1).ToList());

        Alerts.Restart();
    }

    /// <summary>Called when a second copy of Gambit was started; it hands its activation to us.</summary>
    public void OnRedirectedActivation(AppActivationArguments e) => _ui?.TryEnqueue(() =>
    {
        Window?.BringToFront();
        HandleActivation(e);
        if (e.Kind == ExtendedActivationKind.Launch
            && e.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch)
        {
            HandleCommandLine(SplitCommandLine(launch.Arguments).Skip(1).ToList());
        }
    });

    private static void HandleActivation(AppActivationArguments activation)
    {
        if (activation.Kind == ExtendedActivationKind.AppNotification
            && activation.Data is AppNotificationActivatedEventArgs toast)
        {
            Toasts.HandleArguments(toast.Arguments);
        }
    }

    /// <summary>
    /// Command-line options, handy for desktop shortcuts:
    ///   --page play|bots|puzzles|daily|learn|analysis|stats|home
    ///   --stats &lt;username&gt;
    ///   --open &lt;chess.com URL&gt;
    /// </summary>
    private void HandleCommandLine(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count - 1; i++)
        {
            var value = args[i + 1];
            switch (args[i].ToLowerInvariant())
            {
                case "--page" when Destinations.ByKey(value.ToLowerInvariant()) is { } d:
                    Window?.Execute(d.Command);
                    break;
                case "--stats" when ChessComApi.IsValidUsername(value):
                    Window?.ShowStats(value);
                    break;
                case "--open" when Uri.TryCreate(value, UriKind.Absolute, out var uri) && Destinations.IsChessCom(uri):
                    Window?.OpenUrl(uri.ToString());
                    break;
            }
        }
    }

    private static IEnumerable<string> SplitCommandLine(string commandLine) =>
        System.Text.RegularExpressions.Regex.Matches(commandLine ?? "", "\"([^\"]*)\"|(\\S+)")
            .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);

    public void Quit()
    {
        Alerts?.Dispose();
        Window?.CloseForReal();
        Exit();
    }
}
