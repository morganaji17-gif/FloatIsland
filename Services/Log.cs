using System.IO;

namespace FloatIsland.Services;

public static class Log
{
    private static readonly string LogDir;
    private static readonly object Locker = new();
    private const long MaxLogBytes = 5 * 1024 * 1024; // rotate at 5 MB

    static Log()
    {
        LogDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "FloatIsland", "Logs");
        Directory.CreateDirectory(LogDir);
    }

    private static string CurrentFile => Path.Combine(LogDir, $"floatisland_{DateTime.Now:yyyyMMdd}.log");

    /// <summary>Directory the daily log files live in (opened by the tray "Open logs" row).</summary>
    public static string FolderPath => LogDir;

    /// <summary>Full path of today's log file, for the diagnostics block.</summary>
    public static string CurrentPath => CurrentFile;

    /// <summary>Opens the log folder in Explorer. Returns false when the shell refuses.</summary>
    public static bool OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(LogDir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{LogDir}\"")
            {
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("[logs] open folder: " + ex.Message);
            return false;
        }
    }

    private static void Write(string level, string message)
    {
        lock (Locker)
        {
            try
            {
                var file = CurrentFile;

                // Rotate: oversized or stale log gets renamed and replaced
                if (File.Exists(file) && new FileInfo(file).Length > MaxLogBytes)
                {
                    var backup = Path.Combine(LogDir,
                        $"floatisland_{DateTime.Now:yyyyMMdd}_{DateTime.Now:HHmmss}.old.log");
                    File.Move(file, backup);
                    PruneOldBackups();
                }

                var entry = $"[{DateTime.Now:HH:mm:ss.fff}] [{level}] {message}";
                File.AppendAllText(file, entry + "\n");
            }
            catch { /* never throw from logging */ }
        }
    }

    /// <summary>Keeps at most the 3 most recent rotated backups.</summary>
    private static void PruneOldBackups()
    {
        try
        {
            var backups = Directory.GetFiles(LogDir, "*.old.log")
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.CreationTime)
                .ToList();
            foreach (var old in backups.Skip(3))
                old.Delete();
        }
        catch { }
    }

    public static void Info(string m)  => Write("INFO", m);
    public static void Warn(string m)  => Write("WARN", m);
    public static void Error(string m) => Write("ERROR", m);
    public static void Debug(string m) => Write("DEBUG", m);
}
