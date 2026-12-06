namespace FloatIsland.Setup;

/// <summary>
/// Float Island setup / uninstaller.
///
/// A normal double-click installs for the current user only, so Windows never shows a UAC
/// prompt. The app is embedded in this executable, which makes the whole flow "unpack, create
/// shortcuts, register an entry in Add/Remove Programs" - and the matching uninstall puts all
/// of it back.
///
/// Scripted / silent use (nothing is asked, exit code 0 on success):
///   FloatIsland.Setup.exe --silent [--dir &lt;path&gt;] [--startup | --no-startup]
///                                  [--desktop | --no-desktop] [--no-register]
///                                  [--appid &lt;id&gt;] [--launch]
///   FloatIsland.Setup.exe --uninstall [--silent] [--dir &lt;path&gt;] [--appid &lt;id&gt;]
///
/// Omitting --startup / --no-startup (and the --desktop pair) means "leave it as it is": a
/// fresh install turns both on, while an upgrade keeps whatever the user already had.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Diagnostic: exercises the progress window end to end (create, paint, worker, tear
        // down) without touching the registry or the disk, so the installer UI path is
        // verifiable on its own.
        if (Has(args, "--progress-selftest")) return ProgressSelfTest();

        // One setup at a time. Two instances racing over the same folder is the one way this
        // flow corrupts itself: both try to write Uninstall.exe and one of them aborts.
        using var single = new Mutex(initiallyOwned: true, @"Local\FloatIslandSetup", out bool owned);
        if (!owned)
        {
            Setup.LogLine("another setup instance is already running; exiting");
            if (!Has(args, "--silent"))
                Setup.Warn("Float Island Setup", "Float Island setup is already running.");
            return 0;
        }

        bool uninstall = Has(args, "--uninstall");
        bool silent = Has(args, "--silent");
        string dir = Value(args, "--dir") ?? Setup.DefaultDir;
        string appId = Value(args, "--appid") ?? Setup.AppId;
        bool register = !Has(args, "--no-register");
        // null = "leave as it is". See Setup.Install: on an upgrade the null path preserves the
        // user's current autostart / desktop-shortcut state instead of resetting it.
        bool? startup = Has(args, "--startup") ? true : Has(args, "--no-startup") ? false : null;
        bool? desktop = Has(args, "--desktop") ? true : Has(args, "--no-desktop") ? false : null;
        bool launch = Has(args, "--launch");
        bool upgrade = Setup.IsRegistered(appId);

        try
        {
            if (uninstall)
            {
                if (!silent && !Setup.Confirm("Remove Float Island?",
                        $"Float Island will be removed from:\n\n{dir}\n\n" +
                        "Your settings and logs in %APPDATA%\\FloatIsland are kept."))
                    return 0;

                Setup.Uninstall(dir, appId, register, silent);
                if (!silent) Setup.Info("Float Island Setup", "Float Island has been removed.");
                return 0;
            }

            if (!silent)
            {
                if (upgrade)
                {
                    if (!Setup.Confirm($"Update Float Island to {Setup.Version}?",
                            $"Float Island is already installed in:\n\n{dir}\n\n" +
                            "It will be closed, replaced with this version, and restarted. " +
                            "Your startup and shortcut settings are kept."))
                        return 0;
                }
                else
                {
                    string options = (startup ?? true) ? "\n  \u2022 Start with Windows" : "";
                    options += (desktop ?? true) ? "\n  \u2022 Desktop shortcut" : "";
                    if (!Setup.Confirm($"Install Float Island {Setup.Version}?",
                            "Float Island installs for this user only, so no administrator rights are needed.\n\n" +
                            $"Location:\n{dir}\n" +
                            (options.Length > 0 ? "\nOptions:" + options + "\n" : "") +
                            "\nRight-click the tray icon any time for the menu; the island itself stays " +
                            "hidden until Spotify is playing."))
                        return 0;
                    // What the dialog just promised. An upgrade keeps whatever it finds.
                    startup = true;
                    desktop = true;
                }
            }

            Setup.Install(dir, appId, register, startup, desktop, silent);

            bool runNow = launch;
            if (!silent && !runNow)
                runNow = Setup.Confirm(upgrade ? "Update complete" : "Installation complete",
                    $"Float Island {Setup.Version} is {(upgrade ? "updated" : "installed")}.\n\nLaunch it now?");

            if (runNow) Setup.Launch(dir);
            return 0;
        }
        catch (Exception ex)
        {
            Setup.LogLine("error: " + ex);
            if (!silent)
                Setup.Warn("Float Island Setup",
                    "Setup could not finish:\n\n" + ex.Message +
                    $"\n\nDetails were written to:\n{Path.Combine(Path.GetTempPath(), "FloatIsland-setup.log")}");
            return 1;
        }
    }

    private static bool Has(string[] args, string flag) =>
        args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

    private static string? Value(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }

    private static int ProgressSelfTest()
    {
        using var progress = new ProgressWindow();
        progress.Run(report =>
        {
            for (int step = 0; step <= 20; step++)
            {
                report(step / 20.0, $"Step {step} of 20");
                Thread.Sleep(60);
            }
        });
        Setup.LogLine("progress-selftest ok");
        return 0;
    }
}
