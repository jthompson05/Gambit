using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;

namespace Gambit.Services;

/// <summary>
/// Built-in request filter. Requests to well-known ad and tracking servers are
/// answered with an empty "blocked" response. chess.com's own servers are never
/// blocked, so games and logins can't break because of it.
/// </summary>
public sealed class BuiltInAdFilter
{
    private static readonly string[] BlockedDomains =
    [
        "doubleclick.net", "googlesyndication.com", "googleadservices.com", "adservice.google.com",
        "googletagservices.com", "google-analytics.com", "amazon-adsystem.com", "adnxs.com",
        "rubiconproject.com", "pubmatic.com", "openx.net", "criteo.com", "criteo.net",
        "casalemedia.com", "indexww.com", "33across.com", "sharethrough.com", "teads.tv",
        "smartadserver.com", "yieldmo.com", "3lift.com", "triplelift.com", "media.net",
        "taboola.com", "outbrain.com", "adsrvr.org", "rlcdn.com", "moatads.com",
        "doubleverify.com", "adsafeprotected.com", "quantserve.com", "scorecardresearch.com",
        "bidswitch.net", "contextweb.com", "lijit.com", "sovrn.com", "gumgum.com",
        "onetag-sys.com", "sonobi.com", "adform.net", "smaato.net", "unrulymedia.com",
        "seedtag.com", "connatix.com", "primis.tech", "freestar.io", "pub.network",
        "id5-sync.com", "crwdcntrl.net", "bluekai.com", "exelator.com", "agkn.com",
        "adsymptotic.com", "media6degrees.com", "tapad.com", "liadm.com", "zemanta.com",
    ];

    private static readonly string[] NeverBlock = ["chess.com", "chesscomfiles.com", "chess.com.cdn.cloudflare.net"];

    private CoreWebView2? _core;

    public bool Enabled { get; set; }

    public int BlockedOnPage { get; private set; }

    public void Attach(CoreWebView2 core)
    {
        _core = core;
        foreach (var domain in BlockedDomains)
        {
            AddFilter(core, $"*://*.{domain}/*");
            AddFilter(core, $"*://{domain}/*");
        }
        core.WebResourceRequested += OnWebResourceRequested;
        core.NavigationStarting += (_, _) => BlockedOnPage = 0;
    }

    private static void AddFilter(CoreWebView2 core, string pattern)
    {
        try
        {
            // Include requests made from iframes and workers, where most ad code runs.
            core.AddWebResourceRequestedFilter(pattern, CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        }
        catch (Exception)
        {
            core.AddWebResourceRequestedFilter(pattern, CoreWebView2WebResourceContext.All);
        }
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (!Enabled || _core is null) return;
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)) return;
        if (!ShouldBlock(uri.Host)) return;

        e.Response = _core.Environment.CreateWebResourceResponse(null, 403, "Blocked by Gambit", "");
        BlockedOnPage++;
    }

    public static bool ShouldBlock(string host)
    {
        host = host.ToLowerInvariant();
        if (NeverBlock.Any(d => host == d || host.EndsWith("." + d, StringComparison.Ordinal))) return false;
        return BlockedDomains.Any(d => host == d || host.EndsWith("." + d, StringComparison.Ordinal));
    }
}

public enum UBlockState { NotInstalled, Installed, Disabled, Unsupported }

/// <summary>
/// Installs uBlock Origin Lite (the Manifest V3 version of uBlock Origin) as a
/// WebView2 browser extension, from the project's official GitHub releases.
/// </summary>
public static class UBlockLite
{
    private const string ReleasesApi = "https://api.github.com/repos/uBlockOrigin/uBOL-home/releases/latest";
    public const string ProjectUrl = "https://github.com/uBlockOrigin/uBOL-home";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Gambit", "1.0"));
        return client;
    }

    private static string Root => Path.Combine(AppPaths.Extensions, "uBOLite");

    public static async Task<CoreWebView2BrowserExtension?> FindAsync(CoreWebView2Profile profile)
    {
        var all = await profile.GetBrowserExtensionsAsync();
        return all.FirstOrDefault(x => x.Name.Contains("uBlock", StringComparison.OrdinalIgnoreCase));
    }

    public static async Task<(UBlockState State, string? Version)> GetStateAsync(CoreWebView2Profile profile)
    {
        try
        {
            var ext = await FindAsync(profile);
            if (ext is null) return (UBlockState.NotInstalled, null);
            return (ext.IsEnabled ? UBlockState.Installed : UBlockState.Disabled, InstalledVersion());
        }
        catch (Exception ex)
        {
            Log.Error("Browser extensions are not available", ex);
            return (UBlockState.Unsupported, null);
        }
    }

    private static string? InstalledVersion()
    {
        if (!Directory.Exists(Root)) return null;
        return Directory.GetDirectories(Root).Select(Path.GetFileName).OrderDescending().FirstOrDefault();
    }

    /// <summary>Downloads the latest release and loads it into the WebView2 profile.</summary>
    public static async Task<string> InstallAsync(CoreWebView2Profile profile, IProgress<double>? progress, CancellationToken ct = default)
    {
        var release = JsonNode.Parse(await Http.GetStringAsync(ReleasesApi, ct))!;
        var version = release["tag_name"]!.GetValue<string>();
        var assets = release["assets"]!.AsArray();

        // WebView2 is built on Edge, so prefer the Edge build, then the Chromium one.
        var asset = assets.FirstOrDefault(a => a!["name"]!.GetValue<string>().EndsWith(".edge.zip", StringComparison.OrdinalIgnoreCase))
                 ?? assets.FirstOrDefault(a => a!["name"]!.GetValue<string>().EndsWith(".chromium.zip", StringComparison.OrdinalIgnoreCase))
                 ?? throw new InvalidOperationException("The latest uBlock Origin Lite release has no Chromium or Edge download.");

        var url = asset["browser_download_url"]!.GetValue<string>();
        var tempZip = Path.Combine(Path.GetTempPath(), $"gambit-ubol-{Guid.NewGuid():N}.zip");
        var tempDir = Path.Combine(Path.GetTempPath(), $"gambit-ubol-{Guid.NewGuid():N}");

        try
        {
            using (var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength ?? 0;
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                await using var target = File.Create(tempZip);
                var buffer = new byte[81920];
                long read = 0;
                int n;
                while ((n = await source.ReadAsync(buffer, ct)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, n), ct);
                    read += n;
                    if (total > 0) progress?.Report((double)read / total);
                }
            }

            ZipFile.ExtractToDirectory(tempZip, tempDir);
            var manifest = Directory.GetFiles(tempDir, "manifest.json", SearchOption.AllDirectories)
                .OrderBy(p => p.Length)
                .FirstOrDefault()
                ?? throw new InvalidOperationException("The download did not contain an extension manifest.");
            var extensionFolder = Path.GetDirectoryName(manifest)!;

            // Each version gets its own folder: WebView2 drops an extension if its files change.
            var destination = Path.Combine(Root, version);
            if (Directory.Exists(destination)) Directory.Delete(destination, recursive: true);
            Directory.CreateDirectory(Root);
            Directory.Move(extensionFolder, destination);

            if (await FindAsync(profile) is { } existing)
            {
                await existing.RemoveAsync();
            }
            await profile.AddBrowserExtensionAsync(destination);

            foreach (var old in Directory.GetDirectories(Root).Where(d => !string.Equals(d, destination, StringComparison.OrdinalIgnoreCase)))
            {
                TryDelete(old);
            }

            Log.Info($"Installed uBlock Origin Lite {version}");
            return version;
        }
        finally
        {
            TryDelete(tempDir);
            try { File.Delete(tempZip); } catch { }
        }
    }

    public static async Task SetEnabledAsync(CoreWebView2Profile profile, bool enabled)
    {
        if (await FindAsync(profile) is { } ext && ext.IsEnabled != enabled)
        {
            await ext.EnableAsync(enabled);
        }
    }

    public static async Task RemoveAsync(CoreWebView2Profile profile)
    {
        if (await FindAsync(profile) is { } ext)
        {
            await ext.RemoveAsync();
        }
        TryDelete(Root);
    }

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch
        {
        }
    }
}
