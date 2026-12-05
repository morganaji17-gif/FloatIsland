using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace FloatIsland.Services;

/// <summary>
/// Checks GitHub Releases for a newer build and can hand the user a one-click upgrade.
/// Read-only by design: the background check never touches the disk or the network beyond
/// one API call, and nothing is downloaded or run without an explicit user action.
/// </summary>
public sealed class UpdateService
{
    public const string Owner = "morganaji17-gif";
    public const string RepoName = "FloatIsland";
    public const string ReleasePage = $"https://github.com/{Owner}/{RepoName}/releases/latest";

    /// <summary>Preferred upgrade asset; falls back to the zip when it is missing.</summary>
    private const string SetupAsset = "FloatIsland.Setup.exe";
    private const string ZipAsset = "FloatIsland-win-x64.zip";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        // GitHub's API answers 403 to any request without a User-Agent, so this is load-bearing.
        c.DefaultRequestHeaders.UserAgent.ParseAdd("FloatIsland-Updater/1.0");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    /// <summary>Current build version, read from the same assembly the badge uses.</summary>
    public static Version Current => typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0, 0);

    public static string CurrentLabel
    {
        get { var v = Current; return $"v{v.Major}.{v.Minor}.{v.Build}"; }
    }

    /// <summary>A release newer than the running build, with whatever assets it carries.</summary>
    public sealed record UpdateInfo(
        Version Version, string Tag, string? Title, string? Notes, string? PageUrl,
        string? SetupUrl, string? ZipUrl)
    {
        public string Label => $"v{Version.Major}.{Version.Minor}.{Version.Build}";
        /// <summary>True when this release carries something the app can install by itself.</summary>
        public bool SelfInstallable => !string.IsNullOrEmpty(SetupUrl);
    }

    /// <summary>Returns the newest release when it is strictly newer than <paramref name="current"/>,
    /// otherwise null. Drafts and pre-releases are ignored; network failures are not errors.</summary>
    public async Task<UpdateInfo?> CheckAsync(Version current, CancellationToken ct = default)
    {
        try
        {
            string json = await Http.GetStringAsync(
                $"https://api.github.com/repos/{Owner}/{RepoName}/releases/latest", ct);

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean()) return null;
            if (root.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()) return null;

            string tag = Str(root, "tag_name") ?? "";
            if (!TryParseTag(tag, out var version)) return null;
            if (version <= current) return null;

            string? setup = null, zip = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                foreach (var a in assets.EnumerateArray())
                {
                    string? name = Str(a, "name");
                    string? url = Str(a, "browser_download_url");
                    if (url == null) continue;
                    if (name == SetupAsset) setup = url;
                    else if (name == ZipAsset) zip = url;
                }

            var info = new UpdateInfo(version, tag, Str(root, "name"), Str(root, "body"),
                                      Str(root, "html_url") ?? ReleasePage, setup, zip);
            Log.Info($"[update] {info.Tag} available (running {CurrentLabel})");
            return info;
        }
        catch (Exception ex)
        {
            // Offline, rate-limited, or behind a captive portal: not worth surfacing.
            Log.Debug("[update] check: " + ex.Message);
            return null;
        }
    }

    /// <summary>Downloads the setup asset and starts it. The caller must close the app;
    /// the installer deletes and replaces the files this process is holding open.</summary>
    public async Task<bool> DownloadAndRunInstallerAsync(UpdateInfo info, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(info.SetupUrl)) return false;
        try
        {
            string dir = Path.Combine(Path.GetTempPath(), "FloatIslandUpdate");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, $"FloatIsland.Setup-{info.Version}.exe");

            using (var resp = await Http.GetAsync(info.SetupUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
                await src.CopyToAsync(dst, ct);
            }

            Log.Info($"[update] installer downloaded: {file}");
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("[update] installer download: " + ex.Message);
            return false;
        }
    }

    /// <summary>Opens the release page in the default browser (used when there is nothing
    /// self-installable, or when the user just wants to read the notes).</summary>
    public static void OpenReleasePage(string? url = null)
    {
        try { Process.Start(new ProcessStartInfo(url ?? ReleasePage) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn("[update] open release page: " + ex.Message); }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool TryParseTag(string tag, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(tag)) return false;
        var text = tag.Trim().TrimStart('v', 'V');
        if (!Version.TryParse(text, out var parsed) || parsed == null) return false;
        // Normalise so a 3-part tag compares against a 4-part assembly version.
        version = parsed.Build >= 0 ? parsed : new Version(parsed.Major, parsed.Minor, 0);
        if (version.Revision < 0) version = new Version(version.Major, version.Minor, version.Build, 0);
        return true;
    }
}
