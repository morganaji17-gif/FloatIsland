using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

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

    /// <summary>Add/Remove Programs key name the installer writes; also the HKCU Run value name.</summary>
    public const string AppId = "FloatIsland";

    /// <summary>Preferred upgrade asset; falls back to the zip when it is missing.</summary>
    private const string SetupAsset = "FloatIsland.Setup.exe";
    private const string ZipAsset = "FloatIsland-win-x64.zip";
    private const string SumsAsset = "SHA256SUMS.txt";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        // GitHub's API answers 403 to any request without a User-Agent, so this is load-bearing.
        c.DefaultRequestHeaders.UserAgent.ParseAdd("FloatIsland-Updater/1.0");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    /// <summary>The folder this build is running from, without a trailing separator.</summary>
    public static string RunningDir =>
        Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);

    // ---------------------------------------------------------------- package id

    private const int APPMODEL_ERROR_NO_PACKAGE = 15700;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, StringBuilder? packageFullName);

    /// <summary>True when running from an MSIX package. A packaged app must not update itself by
    /// downloading and running an installer - the App Installer owns that, and writing to
    /// %LOCALAPPDATA%\Programs is outside the MSIX model. The update check is skipped there.</summary>
    public static bool IsPackaged
    {
        get
        {
            try
            {
                int length = 0;
                int rc = GetCurrentPackageFullName(ref length, null);
                return rc != APPMODEL_ERROR_NO_PACKAGE;
            }
            catch { return false; }
        }
    }

    /// <summary>Returns the current directory when it is a registered install. If registry
    /// metadata is absent or stale, recognize the installer's default per-user directory only
    /// when its adjacent uninstaller exists. A random portable copy still returns null.</summary>
    public static string? InstalledDir()
    {
        string mine;
        try { mine = RunningDir; }
        catch { return null; }

        string? installLocation = null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{AppId}");
            installLocation = key?.GetValue("InstallLocation") as string;
        }
        catch { /* use the deterministic installer's default-location check below */ }

        return ClassifyInstalledDirectory(mine, installLocation, DefaultInstallDir,
            hasUninstaller: File.Exists(Path.Combine(mine, "Uninstall.exe")));
    }

    internal static string DefaultInstallDirForTest() => DefaultInstallDir;

    private static string DefaultInstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "FloatIsland");

    internal static string? InstalledDirForTest(string runningDir, string? installLocation, bool hasUninstaller) =>
        ClassifyInstalledDirectory(runningDir, installLocation, DefaultInstallDir, hasUninstaller);

    private static string? ClassifyInstalledDirectory(string runningDir, string? installLocation,
                                                       string defaultDir, bool hasUninstaller)
    {
        string mine = Path.GetFullPath(runningDir).TrimEnd(Path.DirectorySeparatorChar);
        if (installLocation is not null &&
            string.Equals(mine, Path.GetFullPath(installLocation).TrimEnd(Path.DirectorySeparatorChar),
                          StringComparison.OrdinalIgnoreCase))
            return mine;
        string expected = Path.GetFullPath(defaultDir).TrimEnd(Path.DirectorySeparatorChar);
        return hasUninstaller && string.Equals(mine, expected, StringComparison.OrdinalIgnoreCase) ? mine : null;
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
        string? SetupUrl, string? ZipUrl, string? SumsUrl = null)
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

            string? setup = null, zip = null, sums = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                foreach (var a in assets.EnumerateArray())
                {
                    string? name = Str(a, "name");
                    string? url = Str(a, "browser_download_url");
                    if (url == null) continue;
                    if (name == SetupAsset) setup = url;
                    else if (name == ZipAsset) zip = url;
                    else if (name == SumsAsset) sums = url;
                }

            var info = new UpdateInfo(version, tag, Str(root, "name"), Str(root, "body"),
                                      Str(root, "html_url") ?? ReleasePage, setup, zip, sums);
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

    /// <summary>Download progress as a whole percentage: -1 when the total is unknown,
    /// 0..100 otherwise, clamped to 100 once received reaches total.</summary>
    internal static int PercentOf(long received, long total)
    {
        if (total <= 0) return -1;
        if (received <= 0) return 0;
        if (received >= total) return 100;
        return (int)Math.Clamp(received * 100 / total, 0, 99);
    }

    /// <summary>True when a release should stay quiet because the user skipped it:
    /// a usable <paramref name="skipped"/> version (leading v/V stripped, malformed ignored)
    /// at or above the offered release.</summary>
    internal static bool IsVersionSkipped(Version offered, string? skipped)
    {
        if (string.IsNullOrWhiteSpace(skipped)) return false;
        string text = skipped.Trim().TrimStart('v', 'V');
        if (!Version.TryParse(text, out var skip) || skip == null) return false;
        int cmp = offered.CompareTo(skip);
        return cmp <= 0;
    }

    /// <summary>Downloads the setup asset and starts it against <paramref name="targetDir"/>.
    /// <paramref name="progress"/> receives (bytesReceived, totalBytes; -1 when unknown).
    /// The caller must close the app; the installer deletes and replaces the files this process
    /// is holding open, then relaunches from the same folder.</summary>
    public async Task<bool> DownloadAndRunInstallerAsync(UpdateInfo info, string targetDir,
        Action<long, long>? progress = null, CancellationToken ct = default)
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
                long total = resp.Content.Headers.ContentLength ?? -1;
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
                var buffer = new byte[81920];
                long received = 0;
                int n;
                while ((n = await src.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                    received += n;
                    progress?.Invoke(received, total);
                }
                progress?.Invoke(received, total <= 0 ? received : total);
            }

            Log.Info($"[update] installer downloaded: {file}");

            // Never execute a binary pulled from the network without checking it against the
            // release's own SHA256SUMS.txt. The build is unsigned, so this checksum is the one
            // integrity statement the release makes; missing sums are refused, not skipped.
            string actual = await Sha256HexAsync(file, ct);
            string? sumsText = null;
            if (!string.IsNullOrEmpty(info.SumsUrl))
            {
                using var sumsResp = await Http.GetAsync(info.SumsUrl, ct);
                if (sumsResp.IsSuccessStatusCode) sumsText = await sumsResp.Content.ReadAsStringAsync(ct);
            }
            string? expected = sumsText == null ? null : ParseSumsFor(sumsText, SetupAsset);
            if (expected == null || !string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(file); } catch { }
                Log.Error($"[update] checksum verification failed " +
                          $"({(expected == null ? "no SHA256SUMS entry" : "mismatch")}); deleted {file}");
                return false;
            }
            Log.Info($"[update] installer SHA-256 verified: {actual}");

            // --dir is the whole point: upgrading into the folder we are already running from,
            // rather than letting setup fall back to its default location and leave a twin.
            // --silent because the balloon already asked; --launch so the island comes back.
            var psi = new ProcessStartInfo(file)
            {
                UseShellExecute = true,
                Arguments = $"--silent --launch --dir \"{targetDir}\"",
            };
            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("[update] installer download: " + ex.Message);
            return false;
        }
    }

    /// <summary>Finds <paramref name="fileName"/> in a <c>sha256sum</c>-style listing and
    /// returns its lowercase hex digest. Accepts the GNU two-space separator and the binary
    /// <c>*</c> marker, CRLF or LF, case-insensitive filename; rejects malformed lines.</summary>
    internal static string? ParseSumsFor(string sumsText, string fileName)
    {
        if (string.IsNullOrWhiteSpace(sumsText) || string.IsNullOrWhiteSpace(fileName)) return null;
        foreach (var raw in sumsText.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length < 66) continue;
            int sep = 0;
            while (sep < line.Length && !char.IsWhiteSpace(line[sep])) sep++;
            if (sep != 64) continue;
            bool hex = true;
            for (int i = 0; i < 64; i++)
                if (!Uri.IsHexDigit(line[i])) { hex = false; break; }
            if (!hex) continue;
            var rest = line[sep..].TrimStart();
            if (rest.StartsWith('*')) rest = rest[1..];
            if (!string.Equals(rest, fileName, StringComparison.OrdinalIgnoreCase)) continue;
            return line[..64].ToLowerInvariant();
        }
        return null;
    }

    internal static async Task<string> Sha256HexAsync(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                                            81920, useAsync: true);
        var hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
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
