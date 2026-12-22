using System.Runtime.InteropServices;
using System.Threading;

namespace FloatIsland.Services;

/// <summary>Minimal CF_UNICODETEXT clipboard writer with the usual open-retry loop.</summary>
internal static class ClipboardText
{
    private const uint CF_UNICODETEXT = 13;
    private const uint GMEM_MOVEABLE = 0x0002;

    /// <summary>Copies <paramref name="text"/> to the clipboard. Retries a few times because
    /// another process frequently holds the clipboard open for a few milliseconds.</summary>
    public static bool Set(string text)
    {
        text ??= string.Empty;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            if (!OpenClipboard(IntPtr.Zero))
            {
                Thread.Sleep(25);
                continue;
            }
            try
            {
                EmptyClipboard();
                int bytes = (text.Length + 1) * 2;
                IntPtr handle = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes);
                if (handle == IntPtr.Zero) return false;
                IntPtr ptr = GlobalLock(handle);
                if (ptr == IntPtr.Zero) { GlobalFree(handle); return false; }
                try
                {
                    if (text.Length > 0) Marshal.Copy(text.ToCharArray(), 0, ptr, text.Length);
                    Marshal.WriteInt16(ptr, text.Length * 2, 0); // null terminator
                }
                finally { GlobalUnlock(handle); }

                if (SetClipboardData(CF_UNICODETEXT, handle) == IntPtr.Zero)
                {
                    GlobalFree(handle);
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("[clipboard] " + ex.Message);
                return false;
            }
            finally { CloseClipboard(); }
        }
        Log.Warn("[clipboard] could not open the clipboard after retries");
        return false;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr hWndNewOwner);
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern IntPtr CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalLock(IntPtr hMem);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr hMem);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr hMem);
}
