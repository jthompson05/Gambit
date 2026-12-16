<div align="center">

<img src="Assets/Gambit.png" width="96" alt="">

# Gambit

**Chess.com as a real Windows 11 app.**

An unofficial desktop client for Chess.com, built with WinUI 3 and Fluent Design.

[![Build](https://github.com/jthompson05/Gambit/actions/workflows/build.yml/badge.svg)](https://github.com/jthompson05/Gambit/actions/workflows/build.yml)
[![Latest release](https://img.shields.io/github/v/release/jthompson05/Gambit?label=download)](https://github.com/jthompson05/Gambit/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

<img src="docs/screenshots/play-dark.png" alt="Gambit playing a bot in the dark theme, with its sidebar open">

</div>

Gambit puts the real Chess.com website in a native Windows window and builds the desktop around it:
a Fluent sidebar, a Windows 11 look for the whole site, native stats, move alerts, a mini player and
keyboard shortcuts for everything. You sign in on Chess.com's own page, and everything you can do on
the site works the same.

Gambit is in active development. The `main` branch is always the latest version, and new
releases are built from it.

## Download

1. Download **`Gambit-Setup-…-x64.exe`** from the [latest release](https://github.com/jthompson05/Gambit/releases/latest).
2. Run it. It installs for your account only, with no administrator prompt, and adds Gambit to the
   Start menu. Settings › Apps uninstalls it.

Runs on Windows 11 and Windows 10 (version 2004 or later), x64. .NET and the Windows App SDK are
included; the page uses the Microsoft Edge WebView2 Runtime, which comes with Windows 11 and is
kept up to date on Windows 10 by Microsoft Edge.

> **"Windows protected your PC"?** Gambit isn't code-signed yet, so SmartScreen warns about new
> downloads. Choose **More info › Run anyway**. Every release is built from this repository's
> source by [GitHub Actions](https://github.com/jthompson05/Gambit/actions/workflows/build.yml).

Prefer not to install? The release also has a `.zip`: unzip it anywhere and run `Gambit.exe`.

## Features

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/puzzles-light.png" alt="Puzzles in the light theme"></td>
    <td width="50%"><img src="docs/screenshots/stats-dark.png" alt="The native stats page"></td>
  </tr>
  <tr>
    <td align="center"><sub>Light or dark, following Windows or your choice</sub></td>
    <td align="center"><sub>My stats: ratings, records and recent games at a glance</sub></td>
  </tr>
</table>

- **Fluent theme for Chess.com.** Restyles the site to match Windows 11: Segoe UI, Windows' own
  grays, WinUI's controls and corners, and your accent color. The page is see-through, so the
  window's Mica material shows behind it. Turn it off anytime to see Chess.com's own look.
- **One sidebar.** Chess.com's menu is replaced by a Windows sidebar with every page, player
  search, your account, notifications and messages.
- **My stats.** A native page with your ratings, win/draw/loss records, puzzle bests, recent games
  with openings and accuracy, and daily games waiting for your move. Look up anyone else's too.
- **Find a player** with <kbd>Ctrl</kbd>+<kbd>K</kbd>: open their profile or their stats.
- **Daily move alerts.** A Windows notification when it's your turn in a daily game.
- **Mini player** (<kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>M</kbd>): a small window that stays on top,
  for watching or playing alongside other work. **Full screen** with <kbd>F11</kbd>.
- **Ad blocking.** A built-in filter for ad and tracking servers, plus optional
  [uBlock Origin Lite](https://github.com/uBlockOrigin/uBOL-home) in one click. Chess.com's own
  servers are never blocked.
- **Keeps running in the notification area** if you want it to, so alerts keep coming.
- **Touchpad and zoom like Edge:** smooth scrolling, glide and pinch-zoom.

<img src="docs/screenshots/settings-dark.png" alt="Gambit's settings">

## Privacy

- You sign in on Chess.com's own page. Gambit never sees or stores your password.
- Your sign-in and settings stay on your PC, in `%LOCALAPPDATA%\Gambit`.
- Apart from the Chess.com site itself, Gambit connects only to Chess.com's public data API (for
  stats and move alerts), and to GitHub if you choose to install uBlock Origin Lite.

## Keyboard shortcuts

Press <kbd>F1</kbd> in the app to see them all. They work while the Chess.com page has focus, too.

| Go to | | Page | | Window | |
|---|---|---|---|---|---|
| Home | Ctrl+1 | Back / Forward | Alt+← / Alt+→ | Sidebar | Ctrl+B |
| Play online | Ctrl+2 | Reload | F5 or Ctrl+R | Full screen | F11 |
| Play bots | Ctrl+3 | Copy link | Ctrl+Shift+C | Mini player | Ctrl+Shift+M |
| Puzzles | Ctrl+4 | Open in browser | Ctrl+Shift+O | Quit | Ctrl+Q |
| Daily games | Ctrl+5 | Find on page | Ctrl+F | | |
| Learn | Ctrl+6 | Zoom | Ctrl+ + / − / 0 | | |
| Analysis board | Ctrl+7 | | | | |
| My stats | Ctrl+8 | | | | |
| Find a player | Ctrl+K | | | | |
| Settings | Ctrl+, | | | | |

## Command line

Handy for desktop shortcuts. If Gambit is already open, it switches the open window.

```
Gambit.exe --page play        (home, play, bots, puzzles, daily, learn, analysis, stats)
Gambit.exe --stats <username>
Gambit.exe --open <Chess.com link>
```

## Build from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Visual Studio isn't
needed. From the repository folder:

```powershell
.\install.ps1     # build a Release copy and install it for your account (Start menu, Settings › Apps)
.\dev.ps1         # close Gambit, build Debug and start it (add -NoRun to only build)
```

In a Debug build, Gambit reads `Web\chesscom.css` (layout) and `Web\fluent-theme.css` (the theme)
straight from the source folder and re-applies them to the open page whenever you save. Debug
builds also turn on Edge's developer tools (F12 and Inspect) and open the DevTools port
`127.0.0.1:9229`, and `GAMBIT_PROFILE=<name>` runs a second, separate copy with its own sign-in
and settings, for example to test signed out.

**Releases.** Pushing a tag such as `v1.1.0` makes GitHub Actions build the installer and the zip
and publish them as a release. Every push and pull request is built too, with the files attached
to the run.

<details>
<summary>How it works</summary>

**The page window.** The page runs in windowed WebView2 inside `Services/WebWindow.cs`, a child
window of Gambit's kept over the content area (`UpdateWebWindow`), which gives Edge's native touchpad
glide and pinch-zoom. Inside a WinUI 3 window a child window normally gets no input at all
(microsoft-ui-xaml #10826). What makes the difference is Chromium's "Intermediate D3D Window",
which it marks click-through (`WS_EX_TRANSPARENT`); `WebWindow` clears that flag on every such
window Chromium makes, and the page gets its input. The page window has no background of its own
and the page's is transparent, so Gambit's Mica shows through. The sidebar moves with animated
render transforms, so `FollowContent` keeps the page window in step frame by frame. If the page
window can't be made, Gambit falls back to WinUI's `WebView2` control.

**The theme.** Most of it re-points Chess.com's own design tokens (`--color-*`, fonts, radii) and
its `cc-*` components. Chess.com renders those with hashed class names (`cc-button-primary_b359d5b`),
so selectors match both forms: `:is(.cc-x, [class*="cc-x_"])`.

**Long paths.** When the project sits in a very deep folder, `Directory.Build.props` moves `obj`
and `bin` to `%TEMP%\Gambit.build`, because the WinUI XAML compiler fails on paths over 260
characters.

| | |
|---|---|
| `MainWindow.xaml(.cs)` | Sidebar, page window, shortcuts, window modes, notification area icon |
| `Views/StatsPage` | Native stats page |
| `Views/SettingsPage` | Settings (Windows Settings style, Community Toolkit SettingsCard) |
| `Views/ShortcutsDialog` | Keyboard shortcuts dialog |
| `Services/Shortcuts.cs` | The one list of shortcuts that drives accelerators, page script, tooltips and the dialog |
| `Services/ChessComApi.cs` | Chess.com Published-Data API client |
| `Services/SiteTweaks.cs` | Injects `Web/chesscom.css`, sets its flags, reports sign-in state |
| `Services/AdBlocking.cs` | Built-in filter and uBlock Origin Lite installer |
| `Services/MoveAlerts.cs` | Daily move polling and Windows notifications |
| `Styles/SidebarSplitView.xaml` | WinUI's SplitView style with a gentler sidebar slide |
| `installer/Gambit.iss` | The setup program (Inno Setup) |
| `.github/workflows/build.yml` | Builds, packages and releases |

</details>

## License

[MIT](LICENSE). `Styles/SidebarSplitView.xaml` is adapted from WinUI's own SplitView style in
[microsoft-ui-xaml](https://github.com/microsoft/microsoft-ui-xaml), Copyright (c) Microsoft
Corporation, also under the MIT License.

Chess.com is a trademark of Chess.com, LLC. Gambit is an independent project and isn't endorsed by
or affiliated with Chess.com.
