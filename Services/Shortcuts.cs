using System.Text.Json;
using Windows.System;

namespace Gambit.Services;

public enum ShortcutScope
{
    /// <summary>Handled by Gambit, both in the app chrome and while the chess.com page has focus.</summary>
    App,
    /// <summary>Handled by Gambit in the app chrome; inside the page the browser engine handles it natively.</summary>
    Native,
    /// <summary>Built into the browser engine. Listed for reference only.</summary>
    Reference,
}

public sealed record ShortcutInfo(
    string Group,
    string Label,
    string Command,
    VirtualKeyModifiers Modifiers,
    VirtualKey Key,
    string KeyText,
    ShortcutScope Scope = ShortcutScope.App)
{
    public IReadOnlyList<string> Keys
    {
        get
        {
            var keys = new List<string>();
            if (Modifiers.HasFlag(VirtualKeyModifiers.Control)) keys.Add("Ctrl");
            if (Modifiers.HasFlag(VirtualKeyModifiers.Menu)) keys.Add("Alt");
            if (Modifiers.HasFlag(VirtualKeyModifiers.Shift)) keys.Add("Shift");
            keys.Add(KeyText);
            return keys;
        }
    }

    public string Display => string.Join("+", Keys);
}

/// <summary>
/// The single source of truth for keyboard shortcuts. The same list drives the
/// XAML accelerators, the script that forwards keys from the web page, the
/// tooltips, and the Keyboard shortcuts dialog.
/// </summary>
public static class Shortcuts
{
    private const VirtualKeyModifiers Ctrl = VirtualKeyModifiers.Control;
    private const VirtualKeyModifiers CtrlShift = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift;
    private const VirtualKeyModifiers Alt = VirtualKeyModifiers.Menu;
    private const VirtualKeyModifiers None = VirtualKeyModifiers.None;

    private const VirtualKey Comma = (VirtualKey)188;   // VK_OEM_COMMA
    private const VirtualKey Slash = (VirtualKey)191;   // VK_OEM_2
    private const VirtualKey Plus = (VirtualKey)187;    // VK_OEM_PLUS
    private const VirtualKey Minus = (VirtualKey)189;   // VK_OEM_MINUS

    public static IReadOnlyList<ShortcutInfo> All { get; } =
    [
        new("Go to", "Home", "nav:home", Ctrl, VirtualKey.Number1, "1"),
        new("Go to", "Play online", "nav:play", Ctrl, VirtualKey.Number2, "2"),
        new("Go to", "Play bots", "nav:bots", Ctrl, VirtualKey.Number3, "3"),
        new("Go to", "Puzzles", "nav:puzzles", Ctrl, VirtualKey.Number4, "4"),
        new("Go to", "Daily games", "nav:daily", Ctrl, VirtualKey.Number5, "5"),
        new("Go to", "Learn", "nav:learn", Ctrl, VirtualKey.Number6, "6"),
        new("Go to", "Analysis board", "nav:analysis", Ctrl, VirtualKey.Number7, "7"),
        new("Go to", "My stats", "nav:stats", Ctrl, VirtualKey.Number8, "8"),
        new("Go to", "Find a player", "search", Ctrl, VirtualKey.K, "K"),
        new("Go to", "Settings", "settings", Ctrl, Comma, ","),

        new("Page", "Back", "back", Alt, VirtualKey.Left, "Left", ShortcutScope.Native),
        new("Page", "Forward", "forward", Alt, VirtualKey.Right, "Right", ShortcutScope.Native),
        new("Page", "Reload", "reload", None, VirtualKey.F5, "F5", ShortcutScope.Native),
        new("Page", "Reload", "reload", Ctrl, VirtualKey.R, "R", ShortcutScope.Native),
        new("Page", "Copy link to this page", "copyLink", CtrlShift, VirtualKey.C, "C"),
        new("Page", "Open this page in your browser", "openExternal", CtrlShift, VirtualKey.O, "O"),
        new("Page", "Find on page", "find", Ctrl, VirtualKey.F, "F", ShortcutScope.Reference),
        new("Page", "Zoom in", "zoomIn", Ctrl, Plus, "+", ShortcutScope.Reference),
        new("Page", "Zoom out", "zoomOut", Ctrl, Minus, "-", ShortcutScope.Reference),
        new("Page", "Reset zoom", "zoomReset", Ctrl, VirtualKey.Number0, "0", ShortcutScope.Reference),

        new("Window", "Show or hide the sidebar", "togglePane", Ctrl, VirtualKey.B, "B"),
        new("Window", "Full screen", "fullscreen", None, VirtualKey.F11, "F11"),
        new("Window", "Mini player", "mini", CtrlShift, VirtualKey.M, "M"),
        new("Window", "Quit Gambit", "quit", Ctrl, VirtualKey.Q, "Q"),

        new("Help", "Keyboard shortcuts", "shortcuts", None, VirtualKey.F1, "F1"),
        new("Help", "Keyboard shortcuts", "shortcuts", Ctrl, Slash, "/"),
    ];

    /// <summary>The first shortcut for a command, e.g. "Ctrl+2", for tooltips and menus.</summary>
    public static string TextFor(string command) =>
        All.FirstOrDefault(s => s.Command == command)?.Display ?? "";

    /// <summary>A tooltip such as "Play online (Ctrl+2)".</summary>
    public static string Tip(string label, string command)
    {
        var keys = TextFor(command);
        return keys.Length == 0 ? label : $"{label} ({keys})";
    }

    /// <summary>
    /// Script injected into every chess.com page. It catches Gambit's own
    /// shortcuts before the page sees them and forwards them to the app, so the
    /// shortcuts keep working while you are clicking on the board.
    /// </summary>
    public static string BuildInjectedScript()
    {
        var map = All
            .Where(s => s.Scope == ShortcutScope.App)
            .Select(s => new
            {
                key = JsKey(s),
                ctrl = s.Modifiers.HasFlag(VirtualKeyModifiers.Control),
                shift = s.Modifiers.HasFlag(VirtualKeyModifiers.Shift),
                alt = s.Modifiers.HasFlag(VirtualKeyModifiers.Menu),
                cmd = s.Command,
            });

        var json = JsonSerializer.Serialize(map);
        return $$"""
            (() => {
              if (window.__gambitKeys) return;
              window.__gambitKeys = true;
              const map = {{json}};
              window.addEventListener('keydown', (e) => {
                if (e.repeat) return;
                const key = (e.key || '').toLowerCase();
                const ctrl = e.ctrlKey || e.metaKey;
                const hit = map.find(m => m.key === key && m.ctrl === ctrl && m.shift === e.shiftKey && m.alt === e.altKey);
                if (!hit) return;
                e.preventDefault();
                e.stopImmediatePropagation();
                try { window.chrome.webview.postMessage(JSON.stringify({ type: 'shortcut', cmd: hit.cmd })); } catch (_) { }
              }, true);
            })();
            """;
    }

    private static string JsKey(ShortcutInfo s) => s.KeyText.ToLowerInvariant();
}
