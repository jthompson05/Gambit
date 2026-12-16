# Gambit

An unofficial Windows desktop app for playing on chess.com, built with WinUI 3 and Fluent Design.
Gambit shows the real chess.com website in a native window (WebView2, the Edge engine) and adds
desktop features around it. It isn't made by or affiliated with Chess.com.

## Install

Gambit runs on Windows 10 (version 2004 or later) and Windows 11, x64. You build it yourself:

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Visual Studio
   isn't needed. The WebView2 Runtime is already part of Windows 11.
2. Clone this repository and, in its folder, run:

   ```powershell
   .\install.ps1
   ```

That builds a Release copy and installs it for your user account in `%LOCALAPPDATA%\Programs\Gambit`,
with a Start menu shortcut and an entry in Settings › Apps (which also uninstalls it). Run it again
to update.

## Features

- **Sign in once.** You sign in on chess.com's own page; the session is kept in
  `%LOCALAPPDATA%\Gambit\WebView2`. Gambit never sees or stores your password.
- **Fluent window.** Mica backdrop and no title bar: a full-height sidebar with back, player
  search and the pages, and the page beside it, edge to edge. The sidebar adapts to window width;
  light, dark or system theme.
- **Fluent theme for chess.com** (Settings › chess.com page › Fluent theme, on by default). Restyles
  the site to match Windows 11: Segoe UI Variable, neutral Windows grays, flat Fluent buttons,
  inputs, switches, tabs, menus and dialogs with WinUI's corners (4 px for controls, 8 px for
  cards, menus and dialogs), and your Windows accent color
  for primary actions, links and selection. Light or dark follows Gambit's theme. The page is
  transparent, so Gambit's Mica window shows through. Turn it off to see chess.com's own look.
- **One sidebar.** chess.com's own menu is hidden and the page is centered at full width
  (Settings › chess.com page). Log in, profile, messages, notifications, friends and log out are
  under Account at the bottom of the sidebar, which shows your avatar once you're signed in.
- **My stats** (native page). Ratings with win/draw/loss bars, puzzle and Puzzle Rush bests,
  recent games with result, opening and accuracy, and daily games waiting for your move.
  Uses chess.com's public API.
- **Find a player** (Ctrl+K). Type a username to open the profile or view stats in Gambit.
- **Daily move alerts.** Windows notifications when it's your turn in a daily game, plus a badge
  on the Daily games item.
- **Mini player** (Ctrl+Shift+M) and **full screen** (F11).
- **Notification area.** Optionally keep running when the window is closed.
- **Ad blocking.** A built-in filter for known ad and tracking servers (on by default), plus
  optional uBlock Origin Lite: Settings › Ad blocking › Install downloads it from the project's
  official GitHub releases. chess.com's own servers are never blocked.

## Keyboard shortcuts

Press **F1** or **Ctrl+/** in the app to see them all. They also work while the chess.com page has focus.

| Go to | | Page | | Window | |
|---|---|---|---|---|---|
| Home | Ctrl+1 | Back / Forward | Alt+← / Alt+→ | Sidebar | Ctrl+B |
| Play online | Ctrl+2 | Reload | F5 or Ctrl+R | Full screen | F11 |
| Play bots | Ctrl+3 | Copy link | Ctrl+Shift+C | Mini player | Ctrl+Shift+M |
| Puzzles | Ctrl+4 | Open in browser | Ctrl+Shift+O | | |
| Daily games | Ctrl+5 | Find on page | Ctrl+F | Quit | Ctrl+Q |
| Learn | Ctrl+6 | Zoom | Ctrl+ + / − / 0 | | |
| Analysis | Ctrl+7 | | | | |
| My stats | Ctrl+8 | | | | |
| Find a player | Ctrl+K | | | | |
| Settings | Ctrl+, | | | | |

## Command line

Useful for desktop shortcuts. If Gambit is already open, it switches the open window.

```
Gambit.exe --page play        (home, play, bots, puzzles, daily, learn, analysis, stats)
Gambit.exe --stats <username>
Gambit.exe --open <chess.com URL>
```

## Develop

Quick loop, no packaging: from the repository folder run

```
.\dev.ps1                 # close Gambit, incremental Debug build (~20 s), start it
.\dev.ps1 --page play     # same, opening a page
.\dev.ps1 -NoRun          # build only
```

Changes to how chess.com looks go in `Web\chesscom.css` (layout) and `Web\fluent-theme.css` (the
theme). In a Debug build Gambit reads them from the source folder and re-applies them to the open
page every time you save, with no rebuild.

**How the page is hosted.** By default ("Edge touchpad scrolling (experimental)" in Settings), the page
runs in windowed WebView2 inside `Services/WebWindow.cs`, a child window of Gambit's kept over the
content area (`UpdateWebWindow`). That gives Edge's native touchpad glide and pinch-zoom. Inside a WinUI 3
window a child window normally gets no input at all (microsoft-ui-xaml #10826): WinUI takes it. What
makes the difference is Chromium's "Intermediate D3D Window", which it marks click-through
(`WS_EX_TRANSPARENT`); `WebWindow` clears that flag on every such window Chromium makes, and the page
gets its input. The page window has no background of its own and the page's is transparent, so the
rounded corner the page cuts itself (`UpdateWebClip`) shows Gambit's edge beneath. The sidebar moves
with animated render transforms, which don't cause layout passes, so `FollowContent` keeps the page
window in step frame by frame while it animates. With the setting off, WinUI's `WebView2` control is used instead: input always works,
but the touchpad arrives as plain wheel events with no glide.

Debug builds also open WebView2's DevTools port on `127.0.0.1:9229`, so you can inspect the page
from Edge at `edge://inspect` (Configure… › add `localhost:9229`). Release builds don't.

Most of the theme works by re-pointing chess.com's own design tokens (`--color-*`, fonts, radii)
and its `cc-*` components. chess.com's script renders those with hashed class names
(`cc-button-primary_b359d5b`), so selectors match both forms: `:is(.cc-x, [class*="cc-x_"])`.

## Build

Requires the .NET 10 SDK (no Visual Studio needed). `.\install.ps1` publishes a Release build and installs or updates it for this user (`%LOCALAPPDATA%\Programs\Gambit`, a Start menu shortcut, and an entry in Settings › Apps with an uninstaller). To only package it:

```
dotnet publish Gambit.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained false -o publish
```

When the project sits in a very deep folder, `Directory.Build.props` moves the `obj` and `bin`
folders to `%TEMP%\Gambit.build`, because the WinUI XAML compiler fails on paths over 260 characters.

## Where things are

| | |
|---|---|
| `MainWindow.xaml(.cs)` | Title bar, sidebar, WebView2, shortcuts, window modes, tray icon |
| `Views/StatsPage` | Native stats page |
| `Views/SettingsPage` | Settings (Windows Settings style, Community Toolkit SettingsCard) |
| `Views/ShortcutsDialog` | Keyboard shortcuts dialog |
| `Services/Shortcuts.cs` | The one list of shortcuts that drives accelerators, page script, tooltips and the dialog |
| `Services/ChessComApi.cs` | chess.com Published-Data API client |
| `Services/SiteTweaks.cs` | Injects `Web/chesscom.css`, sets its flags, reports sign-in state |
| `Web/chesscom.css` | Hides chess.com's menu, centers the page, rounds the corner |
| `Services/AdBlocking.cs` | Built-in filter and uBlock Origin Lite installer |
| `Services/MoveAlerts.cs` | Daily move polling and Windows notifications |
| `Styles/SidebarSplitView.xaml` | WinUI's SplitView style with a gentler sidebar slide |
| Settings and logs | `%LOCALAPPDATA%\Gambit` |

## License

[MIT](LICENSE). `Styles/SidebarSplitView.xaml` is adapted from WinUI's own SplitView style in
[microsoft-ui-xaml](https://github.com/microsoft/microsoft-ui-xaml), Copyright (c) Microsoft
Corporation, also under the MIT License.

Chess.com is a trademark of Chess.com, LLC. Gambit is an independent project and isn't endorsed by
or affiliated with Chess.com.
