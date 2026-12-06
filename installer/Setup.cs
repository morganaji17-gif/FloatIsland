using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FloatIsland.Setup;

/// <summary>
/// Everything the installer and the uninstaller actually do. Kept apart from the UI flow in
/// <see cref="Program"/> so it can run headless (<c>--silent</c>) for scripted installs.
/// </summary>
internal static class Setup
{
    public const string AppName = "Float Island";
    public const string ExeName = "FloatIsland.exe";
    public const string AppId = "FloatIsland";
    public const string ProjectUrl = "https://github.com/morganaji17-gif/FloatIsland";

    private const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string UninstallKeyRoot = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string PayloadName = "payload.zip";

    public static string Version =>
        typeof(Setup).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    /// <summary>Per-user location. No administrator rights are needed anywhere in this flow.</summary>
    public static string DefaultDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "FloatIsland");

    private static string AppExe(string dir) => Path.Combine(dir, ExeName);
    private static string UninstallerExe(string dir) => Path.Combine(dir, "Uninstall.exe");
    private static string StartMenuLink => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk");
    private static string DesktopLink => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk");

    // ------------------------------------------------------------------ install

    /// <summary>True when this appId already has an Add/Remove Programs entry, i.e. a real
    /// install exists and this run is an upgrade of it rather than a fresh install.</summary>
    public static bool IsRegistered(string appId)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"{UninstallKeyRoot}\{appId}");
            return key != null;
        }
        catch { return false; }
    }

    private static string? AutostartValue(string appId)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(appId) as string;
        }
        catch { return null; }
    }

    /// <summary>
    /// Installs or upgrades.
    ///
    /// <paramref name="startup"/> / <paramref name="desktop"/> are nullable on purpose: null means
    /// "decide for me", and the decision differs between the two cases. On a fresh install both
    /// default to yes. On an upgrade they are left exactly as the user had them - a bare setup
    /// run defaults to enabling autostart and creating a desktop shortcut, which would silently
    /// flip a setting the user had turned off every time they took an update.
    /// </summary>
    public static void Install(string dir, string appId, bool register, bool? startup, bool? desktop, bool silent)
    {
        // A silent run has nowhere to draw and must not block; an interactive run shows the
        // progress window so the unpack/write phase is never a dead gap.
        if (silent) { InstallCore(dir, appId, register, startup, desktop, static (_, _) => { }); return; }
        using var progress = new ProgressWindow();
        progress.Run(report => InstallCore(dir, appId, register, startup, desktop, report));
    }

    private static void InstallCore(string dir, string appId, bool register, bool? startup, bool? desktop,
                                    Action<double, string> report)
    {
        bool upgrade = IsRegistered(appId) || File.Exists(AppExe(dir));
        LogLine($"install {Version} -> '{dir}' appId={appId} " +
                $"startup={startup?.ToString() ?? "auto"} desktop={desktop?.ToString() ?? "auto"} " +
                $"register={register} upgrade={upgrade}");
        report(0.02, "Closing the running app\u2026");
        StopRunningApp();

        string staging = Path.Combine(Path.GetTempPath(), "FloatIslandSetup_" + Guid.NewGuid().ToString("N"));
        try
        {
            report(0.05, "Unpacking the app\u2026");
            Directory.CreateDirectory(staging);
            using (var payload = OpenPayload())
            using (var zip = new ZipArchive(payload, ZipArchiveMode.Read))
                ExtractWithProgress(zip, staging, report);

            Directory.CreateDirectory(dir);
            // An upgrade must not leave the previous build behind: the payload is the whole
            // truth about what this version ships.
            foreach (var file in Directory.EnumerateFiles(dir)) TryDelete(file);
            foreach (var sub in Directory.EnumerateDirectories(dir)) TryDeleteDir(sub);

            CopyTreeWithProgress(staging, dir, report);
        }
        finally { TryDeleteDir(staging); }

        if (!File.Exists(AppExe(dir)))
            throw new FileNotFoundException(
                $"The embedded payload did not contain {ExeName}. Rebuild with installer/build.ps1.", AppExe(dir));

        report(0.92, "Creating shortcuts\u2026");

        // The uninstaller lives next to the app, so Add/Remove Programs keeps working even
        // after the downloaded setup.exe has been deleted from the Downloads folder.
        // Retried: an antivirus scanner can hold a freshly written exe for a second or two,
        // and a single File.Copy there would abort an install that has already succeeded.
        CopyWithRetry(Environment.ProcessPath!, UninstallerExe(dir));

        WriteShortcut(StartMenuLink, AppExe(dir), "", dir);
        // On an upgrade an existing desktop link is refreshed and a missing one stays missing;
        // it is never deleted, because a hard "don't want one" would take away a shortcut the
        // user may have created themselves.
        bool wantDesktop = desktop ?? (upgrade ? File.Exists(DesktopLink) : true);
        if (wantDesktop) WriteShortcut(DesktopLink, AppExe(dir), "", dir);
        else TryDelete(DesktopLink);

        // Same HKCU Run value the in-app "Launch at startup" toggle reads and writes, so the
        // installer and the tray menu never disagree about the state.
        bool wantStartup = startup ?? (upgrade ? AutostartValue(appId) != null : true);
        if (wantStartup) SetAutostart(appId, AppExe(dir));
        else ClearAutostart(appId);

        if (register) RegisterUninstall(dir, appId);

        report(1.0, "Finishing\u2026");
        LogLine($"install ok (desktop={wantDesktop} startup={wantStartup})");
    }

    // ---------------------------------------------------------------- uninstall

    public static void Uninstall(string dir, string appId, bool register, bool silent)
    {
        if (silent) { UninstallCore(dir, appId, register, static (_, _) => { }); return; }
        using var progress = new ProgressWindow();
        progress.Run(report => UninstallCore(dir, appId, register, report));
    }

    private static void UninstallCore(string dir, string appId, bool register, Action<double, string> report)
    {
        report(0.05, "Stopping the app\u2026");
        LogLine($"uninstall '{dir}' appId={appId} register={register}");
        StopRunningApp();

        report(0.3, "Removing shortcuts\u2026");
        TryDelete(StartMenuLink);
        TryDelete(DesktopLink);
        ClearAutostart(appId);

        report(0.55, "Updating the app list\u2026");
        if (register)
            try { Registry.CurrentUser.DeleteSubKeyTree($@"{UninstallKeyRoot}\{appId}", false); }
            catch (Exception ex) { LogLine("arp delete: " + ex.Message); }

        report(0.75, "Deleting files\u2026");
        DeleteInstallDir(dir);

        report(1.0, "Finishing\u2026");
        LogLine("uninstall ok");
    }

    /// <summary>Deletes the install folder, refusing anything that does not look like ours.</summary>
    private static void DeleteInstallDir(string dir)
    {
        if (!Directory.Exists(dir)) { LogLine("install dir already gone"); return; }

        string full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar);
        if (string.Equals(full, Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
            || string.Equals(full, Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase))
        {
            LogLine($"refusing to delete '{full}'");
            return;
        }

        if (!File.Exists(AppExe(dir)) && !File.Exists(UninstallerExe(dir)))
        {
            LogLine("install dir does not contain Float Island; leaving it alone");
            return;
        }

        string? self = Environment.ProcessPath;
        if (self != null && IsInside(dir, self))
        {
            // We are running from the folder we have to delete. Hand it to a detached shell
            // that waits for this process to exit: rmdir cannot remove a file in use.
            LogLine("self-delete: scheduling folder removal");
            Process.Start(new ProcessStartInfo("cmd.exe",
                $"/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"{dir}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            return;
        }

        TryDeleteDir(dir);
    }

    private static bool IsInside(string dir, string path)
    {
        string root = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    // -------------------------------------------------------------- registry

    private static void RegisterUninstall(string dir, string appId)
    {
        using var key = Registry.CurrentUser.CreateSubKey($@"{UninstallKeyRoot}\{appId}")
            ?? throw new InvalidOperationException("Could not create the uninstall registry key.");

        long bytes = 0;
        try { bytes = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length); }
        catch { /* size is cosmetic */ }

        string uninstaller = UninstallerExe(dir);
        key.SetValue("DisplayName", AppName);
        key.SetValue("DisplayVersion", Version);
        key.SetValue("Publisher", "Float Island contributors");
        key.SetValue("InstallLocation", dir);
        key.SetValue("DisplayIcon", AppExe(dir) + ",0");
        key.SetValue("UninstallString", $"\"{uninstaller}\" --uninstall --dir \"{dir}\" --appid {appId}");
        key.SetValue("QuietUninstallString", $"\"{uninstaller}\" --uninstall --dir \"{dir}\" --appid {appId} --silent");
        key.SetValue("URLInfoAbout", ProjectUrl);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
        // Without these Windows offers "Modify"/"Repair" buttons that have nothing behind them.
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, bytes / 1024), RegistryValueKind.DWord);
    }

    private static void SetAutostart(string appId, string exe)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        key?.SetValue(appId, $"\"{exe}\"");
        LogLine($"autostart on -> {exe}");
    }

    private static void ClearAutostart(string appId)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            if (key?.GetValue(appId) != null) { key.DeleteValue(appId, false); LogLine("autostart off"); }
        }
        catch (Exception ex) { LogLine("autostart clear: " + ex.Message); }
    }

    // --------------------------------------------------------------- shortcuts

    private static void WriteShortcut(string lnkPath, string target, string args, string workDir)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(lnkPath)!);
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(target);
            link.SetArguments(args);
            link.SetWorkingDirectory(workDir);
            link.SetDescription(AppName + " - dynamic island for Spotify");
            link.SetIconLocation(target, 0);
            ((IPersistFile)link).Save(lnkPath, true);
            LogLine($"shortcut -> {lnkPath}");
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    // -------------------------------------------------------------------- app

    private static void StopRunningApp()
    {
        try
        {
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName)))
            {
                try { p.Kill(entireProcessTree: true); p.WaitForExit(4000); LogLine($"stopped the running app (pid {p.Id})"); }
                catch (Exception ex) { LogLine($"stop pid {p.Id}: {ex.Message}"); }
            }
        }
        catch (Exception ex) { LogLine("stop: " + ex.Message); }
    }

    public static void Launch(string dir)
    {
        try
        {
            Process.Start(new ProcessStartInfo(AppExe(dir)) { UseShellExecute = true, WorkingDirectory = dir });
            LogLine("launched");
        }
        catch (Exception ex) { LogLine("launch: " + ex.Message); }
    }

    // ------------------------------------------------------------------ files

    private static Stream OpenPayload()
    {
        var asm = typeof(Setup).Assembly;
        string? name = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(PayloadName, StringComparison.OrdinalIgnoreCase));
        if (name == null)
            throw new InvalidOperationException(
                "This setup.exe has no embedded payload. Build it with installer/build.ps1 " +
                "rather than `dotnet build`.");
        return asm.GetManifestResourceStream(name)!;
    }

    /// <summary>Unzips the embedded payload entry by entry so the bar advances with real work,
    /// not a timer. Each target is re-rooted and checked, so a hostile or corrupt zip cannot
    /// write outside the staging folder (zip-slip).</summary>
    private static void ExtractWithProgress(ZipArchive zip, string destination, Action<double, string> report)
    {
        string root = Path.GetFullPath(destination);
        string rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var entries = zip.Entries;
        int total = entries.Count;
        int done = 0;
        Directory.CreateDirectory(root);

        foreach (var entry in entries)
        {
            string target = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!target.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"payload entry escapes the install folder: {entry.FullName}");

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(target);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var source = entry.Open();
                using var sink = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
                source.CopyTo(sink);
            }

            done++;
            report(0.05 + 0.65 * (total == 0 ? 1.0 : (double)done / total), $"Unpacking {done}/{total}\u2026");
        }
    }

    private static void CopyTreeWithProgress(string from, string to, Action<double, string> report)
    {
        int total = 0;
        try { total = Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).Count(); }
        catch { /* the fraction is cosmetic; the copy still runs */ }
        int done = 0;

        void Copy(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (var file in Directory.EnumerateFiles(source))
            {
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
                done++;
                report(0.72 + 0.18 * (total == 0 ? 1.0 : (double)done / total), $"Writing {done}/{total}\u2026");
            }
            foreach (var dir in Directory.EnumerateDirectories(source))
                Copy(dir, Path.Combine(destination, Path.GetFileName(dir)));
        }

        Copy(from, to);
    }

    /// <summary>File.Copy with a short exponential backoff. A freshly written executable can
    /// be held briefly by a scanner or by another instance still exiting.</summary>
    private static void CopyWithRetry(string source, string destination)
    {
        const int attempts = 8;
        for (int i = 0; i < attempts; i++)
        {
            try
            {
                File.Copy(source, destination, overwrite: true);
                return;
            }
            catch (IOException) when (i < attempts - 1)
            {
                Thread.Sleep(150 * (i + 1));
            }
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { LogLine($"delete '{path}': {ex.Message}"); }
    }

    private static void TryDeleteDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); }
        catch (Exception ex) { LogLine($"rmdir '{path}': {ex.Message}"); }
    }

    // ------------------------------------------------------------------ output

    private static readonly string LogPath = Path.Combine(Path.GetTempPath(), "FloatIsland-setup.log");

    /// <summary>Appended for every install/uninstall. A WinExe has no console, so this file is
    /// the only way a silent run can be inspected afterwards.</summary>
    public static void LogLine(string message)
    {
        try { File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}"); }
        catch { /* never fail because logging failed */ }
    }

    private const uint MB_OK = 0x0, MB_YESNO = 0x4;
    private const uint MB_ICONINFORMATION = 0x40, MB_ICONWARNING = 0x30, MB_ICONQUESTION = 0x20;
    private const uint MB_TOPMOST = 0x40000, MB_SETFOREGROUND = 0x10000;

    public static bool Confirm(string caption, string text) =>
        MessageBoxW(IntPtr.Zero, text, caption, MB_YESNO | MB_ICONQUESTION | MB_TOPMOST | MB_SETFOREGROUND) == 6;

    public static void Info(string caption, string text) =>
        MessageBoxW(IntPtr.Zero, text, caption, MB_OK | MB_ICONINFORMATION | MB_TOPMOST | MB_SETFOREGROUND);

    public static void Warn(string caption, string text) =>
        MessageBoxW(IntPtr.Zero, text, caption, MB_OK | MB_ICONWARNING | MB_TOPMOST | MB_SETFOREGROUND);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    // -------------------------------------------------------- shell link interop

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, Guid("0000010b-0000-0000-C000-000000000046"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string? pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }
}
