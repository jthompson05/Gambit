using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.Web.WebView2.Core;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Gambit.Services;

/// <summary>
/// Adjusts the chess.com page: injects the stylesheets in Web\ (layout tweaks and the
/// Fluent theme), sets the attributes they key off, passes in Windows' accent colors,
/// and reports whether you're signed in. In a Debug build the stylesheets are read from
/// the source folder and re-applied to the open page whenever one is saved.
/// </summary>
public sealed class SiteTweaks : IDisposable
{
    /// <summary>Applied in this order.</summary>
    private static readonly string[] CssFiles = ["chesscom.css", "fluent-theme.css"];

    private readonly DispatcherQueue _ui;
    private readonly UISettings _uiSettings = new();
    private CoreWebView2? _core;
    private string? _scriptId;
    private FileSystemWatcher? _watcher;
    private DispatcherQueueTimer? _reloadTimer;

    public SiteTweaks(DispatcherQueue ui)
    {
        _ui = ui;
        // The Windows accent color can change while Gambit is open.
        _uiSettings.ColorValuesChanged += (_, _) => _ui.TryEnqueue(() => _ = RefreshAsync());
    }

    /// <summary>The Web folder: the source copy in Debug builds, else the one next to the app.</summary>
    public static string WebDir
    {
        get
        {
            var sourceDir = typeof(SiteTweaks).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "GambitSourceDir")?.Value;
            if (sourceDir is not null)
            {
                var source = Path.Combine(sourceDir, "Web");
                if (Directory.Exists(source)) return source;
            }
            return Path.Combine(AppContext.BaseDirectory, "Web");
        }
    }

    /// <summary>Radius of the page's top-left corner, in pixels. 0: the page now sits flush against the sidebar.</summary>
    public double CornerRadius { get; private set; }

    /// <summary>"dark" or "light": Gambit's own theme, which the Fluent page theme follows.</summary>
    public string Scheme { get; private set; } = "dark";

    public async Task AttachAsync(CoreWebView2 core)
    {
        _core = core;
        await RegisterAsync();
        WatchForEdits();
    }

    public void SetCornerRadius(double radius)
    {
        if (Math.Abs(radius - CornerRadius) < 0.1) return;
        CornerRadius = radius;
        _ = RefreshAsync();
    }

    public void SetScheme(string scheme)
    {
        if (scheme == Scheme) return;
        Scheme = scheme;
        _ = RefreshAsync();
    }

    /// <summary>Re-applies the stylesheets and flags, both for the open page and for pages loaded later.</summary>
    public async Task RefreshAsync()
    {
        if (_core is null) return;
        await RegisterAsync();
        try
        {
            await _core.ExecuteScriptAsync($"window.__gambitTweaks && window.__gambitTweaks.update({Payload()});");
        }
        catch (Exception ex)
        {
            Log.Error("Could not update the page's stylesheet", ex);
        }
    }

    private async Task RegisterAsync()
    {
        if (_core is null) return;
        if (_scriptId is not null)
        {
            _core.RemoveScriptToExecuteOnDocumentCreated(_scriptId);
        }
        _scriptId = await _core.AddScriptToExecuteOnDocumentCreatedAsync(BuildScript());
    }

    private string Payload()
    {
        // The theme file holds @font-face rules, which can't be switched off by an
        // attribute, so it's only injected while the Fluent theme is on.
        var files = Settings.Current.FluentSiteTheme ? CssFiles : CssFiles.Where(f => f != "fluent-theme.css");
        var css = string.Join("\n\n", files.Select(name =>
        {
            var path = Path.Combine(WebDir, name);
            try { return File.Exists(path) ? File.ReadAllText(path) : ""; }
            catch (Exception ex) { Log.Error("Could not read " + path, ex); return ""; }
        }));

        return JsonSerializer.Serialize(new
        {
            css,
            nav = Settings.Current.HideSiteMenu ? "hidden" : "shown",
            ads = Settings.Current.BlockAds ? "hidden" : "shown",
            theme = Settings.Current.FluentSiteTheme ? "fluent" : "default",
            scheme = Scheme,
            corner = $"{CornerRadius:0}px",
            accent = AccentPalette(),
        });
    }

    /// <summary>
    /// Windows accent colors, picked the way WinUI does: lighter shades on dark
    /// backgrounds, darker shades on light ones.
    /// </summary>
    private Dictionary<string, string> AccentPalette()
    {
        var dark = Scheme == "dark";
        var fill = _uiSettings.GetColorValue(dark ? UIColorType.AccentLight2 : UIColorType.AccentDark1);
        var text = _uiSettings.GetColorValue(dark ? UIColorType.AccentLight3 : UIColorType.AccentDark2);
        var textHover = _uiSettings.GetColorValue(dark ? UIColorType.AccentLight2 : UIColorType.AccentDark3);

        return new Dictionary<string, string>
        {
            ["--gambit-accent"] = Css(fill),
            ["--gambit-accent-hover"] = Css(fill, 0.9),
            ["--gambit-accent-pressed"] = Css(fill, 0.8),
            ["--gambit-accent-subtle"] = Css(fill, dark ? 0.18 : 0.14),
            ["--gambit-accent-text"] = Css(text),
            ["--gambit-accent-text-hover"] = Css(textHover),
            ["--gambit-on-accent"] = dark ? "#000000" : "#FFFFFF",
            ["--gambit-on-accent-secondary"] = dark ? "rgba(0, 0, 0, 0.5)" : "rgba(255, 255, 255, 0.7)",
        };
    }

    private static string Css(Color c, double alpha = 1) => alpha >= 1
        ? $"#{c.R:X2}{c.G:X2}{c.B:X2}"
        : $"rgba({c.R}, {c.G}, {c.B}, {alpha.ToString("0.###", CultureInfo.InvariantCulture)})";

    private string BuildScript() => $$"""
        (() => {
          if (window.top !== window) return;
          if (!/(^|\.)chess\.com$/i.test(location.hostname)) return;

          let current = {{Payload()}};
          let style = null;
          let originalMode;   // chess.com's own light/dark class, restored when the Fluent theme is off

          // Rounded corner: copy the page's own background into CSS variables so
          // html::before can repaint it with the top-left corner cut out. With the Fluent
          // theme the page is transparent and Gambit's own rounded layer shows instead.
          const transparent = (c) => !c || c === 'transparent' || /^rgba\(.*,\s*0\)$/.test(c);
          const corner = () => {
            const root = document.documentElement, body = document.body;
            if (!root) return;
            if (current.corner === '0px' || !body) { root.removeAttribute('data-gambit-corner'); return; }
            root.removeAttribute('data-gambit-corner');
            const pick = (el) => { const cs = getComputedStyle(el); return { color: cs.backgroundColor, image: cs.backgroundImage, size: cs.backgroundSize, position: cs.backgroundPosition, repeat: cs.backgroundRepeat }; };
            const html = pick(root);
            const src = (!transparent(html.color) || html.image !== 'none') ? html : pick(body);
            root.style.setProperty('--gambit-bg-color', src.color);
            root.style.setProperty('--gambit-bg-image', src.image);
            root.style.setProperty('--gambit-bg-size', src.size);
            root.style.setProperty('--gambit-bg-position', src.position);
            root.style.setProperty('--gambit-bg-repeat', src.repeat);
            root.style.setProperty('--gambit-corner', current.corner);
            // Only cut the corner once there's a real background to paint.
            if (!transparent(src.color) || src.image !== 'none') root.setAttribute('data-gambit-corner', '');
          };
          let cornerQueued = false;
          const queueCorner = () => { if (cornerQueued) return; cornerQueued = true; requestAnimationFrame(() => { cornerQueued = false; corner(); }); };

          // Cut the corner from the page's very first frame. chess.com paints its new page a
          // second or two before DOMContentLoaded, so while the page loads, check just before
          // every frame whether its stylesheets or classes changed, and re-cut if they did.
          let cornerKey = null, pageLoaded = false;
          const cornerStarted = performance.now();
          const earlyCorner = () => {
            const root = document.documentElement, body = document.body;
            const key = root ? [root.className, body ? body.className : '', document.styleSheets.length].join('|') : '';
            if (root && key !== cornerKey) { cornerKey = key; corner(); }
            if (!pageLoaded && performance.now() - cornerStarted < 15000) requestAnimationFrame(earlyCorner);
          };
          requestAnimationFrame(earlyCorner);
          window.addEventListener('load', () => setTimeout(() => { pageLoaded = true; }, 1000));

          // The Fluent theme follows Gambit's light/dark setting, so switch chess.com's
          // own mode class to match; its light and dark styles then line up with ours.
          const syncMode = (root) => {
            const fluent = current.theme === 'fluent';
            if (fluent) {
              if (originalMode === undefined) originalMode = root.classList.contains('light-mode') ? 'light-mode' : root.classList.contains('dark-mode') ? 'dark-mode' : null;
              const want = current.scheme + '-mode', other = current.scheme === 'dark' ? 'light-mode' : 'dark-mode';
              if (root.classList.contains(other)) root.classList.remove(other);
              if (!root.classList.contains(want)) root.classList.add(want);
            } else if (originalMode !== undefined) {
              root.classList.remove('light-mode', 'dark-mode');
              if (originalMode) root.classList.add(originalMode);
              originalMode = undefined;
            }
          };

          const setAttr = (root, name, value) => { if (root.getAttribute(name) !== value) root.setAttribute(name, value); };

          // Whether chess.com's evaluation-bar column is empty (live games), for the stylesheet
          // to collapse it. Checked once a second, and the flag only changes when that does: a
          // CSS :has() check restyled the whole page on every move of a game review.
          const checkEval = () => {
            const root = document.documentElement, bar = document.getElementById('evaluation');
            const empty = !!bar && bar.childElementCount === 0 && !bar.textContent.trim();
            if (root && root.hasAttribute('data-gambit-noeval') !== empty) root.toggleAttribute('data-gambit-noeval', empty);
          };

          const apply = () => {
            const root = document.documentElement;
            if (!root) return;
            setAttr(root, 'data-gambit-nav', current.nav);
            setAttr(root, 'data-gambit-ads', current.ads);
            setAttr(root, 'data-gambit-theme', current.theme);
            setAttr(root, 'data-gambit-scheme', current.scheme);
            for (const [name, value] of Object.entries(current.accent || {})) {
              if (root.style.getPropertyValue(name) !== value) root.style.setProperty(name, value);
            }
            syncMode(root);
            if (!style) {
              style = document.createElement('style');
              style.id = 'gambit-tweaks';
            }
            if (style.textContent !== current.css) style.textContent = current.css;
            if (!style.isConnected) (document.head || root).appendChild(style);
          };

          // This runs before the page's HTML exists, so wait for <html>, then keep the
          // attributes and stylesheet in place if the page rewrites <html> or <head>.
          const watch = () => {
            apply();
            new MutationObserver(apply).observe(document.documentElement, {
              attributes: true,
              attributeFilter: ['data-gambit-nav', 'data-gambit-ads', 'data-gambit-theme', 'data-gambit-scheme', 'class'],
              childList: true,
            });
            // Theme switches change the class on <html> or <body>: copy the new background.
            new MutationObserver(queueCorner).observe(document.documentElement, { attributes: true, attributeFilter: ['class'] });
            document.addEventListener('DOMContentLoaded', () => {
              if (style.parentNode !== document.head) document.head.appendChild(style);
              new MutationObserver(queueCorner).observe(document.body, { attributes: true, attributeFilter: ['class'] });
              corner();
              checkEval();
              setInterval(checkEval, 1000);
            });
            window.addEventListener('load', queueCorner);
          };
          if (document.documentElement) watch();
          else new MutationObserver((_, observer) => {
            if (document.documentElement) { observer.disconnect(); watch(); }
          }).observe(document, { childList: true });

          window.__gambitTweaks = { update: (p) => { current = p; apply(); corner(); } };

          // Tell Gambit whether you're signed in, for the account menu.
          const report = () => {
            let username = null;
            try { username = (window.context && window.context.user && (window.context.user.username || window.context.user.name)) || null; } catch (_) { }
            if (!username) {
              const own = document.querySelector('#sidebar-main-menu a[href*="/member/"], .base-sidebar a[href*="/member/"], #mobile-toolbar a[href*="/member/"]');
              if (own) username = (own.getAttribute('href').split('/member/')[1] || '').split(/[/?#]/)[0] || null;
            }
            const signInLink = document.querySelector('#sidebar-main-menu a[href*="login_and_go"], #sidebar-main-menu a[href*="/register"], .base-sidebar a[href*="login_and_go"], #mobile-toolbar a[href*="login_and_go"]');
            const state = username ? 'in' : (signInLink ? 'out' : 'unknown');
            let avatar = null;
            try { avatar = window.context && window.context.user && (window.context.user.avatarUrl || window.context.user.avatar) || null; } catch (_) { }
            try { window.chrome.webview.postMessage(JSON.stringify({ type: 'account', state, username, avatar })); } catch (_) { }
          };
          if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', () => setTimeout(report, 300));
          else setTimeout(report, 300);
          window.addEventListener('load', () => setTimeout(report, 1500));
        })();
        """;

    private void WatchForEdits()
    {
        var dir = WebDir;
        if (dir.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(dir))
        {
            return;
        }

        _reloadTimer = _ui.CreateTimer();
        _reloadTimer.Interval = TimeSpan.FromMilliseconds(150);
        _reloadTimer.IsRepeating = false;
        _reloadTimer.Tick += async (_, _) =>
        {
            await RefreshAsync();
            Log.Info("Reloaded page styles from " + dir);
        };

        _watcher = new FileSystemWatcher(dir, "*.css")
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
            EnableRaisingEvents = true,
        };
        void Queue() => _ui.TryEnqueue(() => { _reloadTimer.Stop(); _reloadTimer.Start(); });
        _watcher.Changed += (_, _) => Queue();
        _watcher.Created += (_, _) => Queue();
        _watcher.Renamed += (_, _) => Queue();
    }

    public void Dispose() => _watcher?.Dispose();
}
