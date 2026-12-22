using System.Diagnostics;

namespace FloatIsland.Services;

/// <summary>Finds the Spotify desktop process and launches it through its <c>spotify:</c>
/// URI handler (the packaged Store app has no direct exe path the user can rely on).</summary>
internal static class SpotifyLocator
{
    public static bool IsRunning()
    {
        try
        {
            var procs = Process.GetProcessesByName("Spotify");
            bool any = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            return any;
        }
        catch (Exception ex)
        {
            Log.Debug("[spotify] process probe: " + ex.Message);
            return false;
        }
    }

    /// <summary>Opens Spotify via the registered URI scheme. Returns false when no handler
    /// is installed (the shell throws Win32Exception in that case).</summary>
    public static bool Open()
    {
        try
        {
            Process.Start(new ProcessStartInfo("spotify:") { UseShellExecute = true });
            Log.Info("[spotify] launch requested via spotify:");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("[spotify] launch failed: " + ex.Message);
            return false;
        }
    }
}
