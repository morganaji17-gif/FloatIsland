using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace FloatIsland.Setup;

/// <summary>
/// A small native progress window shown while the installer unpacks and writes files.
///
/// The setup is a WinExe that otherwise talks to the user only through MessageBox, so between
/// the "install?" confirmation and the "done" message it would unzip the payload and copy the
/// tree with no feedback at all - a dead gap of several seconds where a user reasonably thinks
/// the double-click did nothing. This window closes that gap: it appears the moment the work
/// starts, shows a status line and a determinate bar, and is driven by the same reporter the
/// copy/extract loops call.
///
/// Kept dependency-free on purpose, consistent with the rest of this project: raw Win32 through
/// P/Invoke instead of pulling in WinForms, so the installer stays a single small exe. The work
/// runs on a background thread; this thread only owns the window and pumps its messages.
/// </summary>
internal sealed class ProgressWindow : IDisposable
{
    private const uint WS_CAPTION = 0x00C00000;
    private const uint WS_SYSMENU = 0x00080000;
    private const uint WS_VISIBLE = 0x10000000;
    private const uint WS_EX_TOPMOST = 0x00000008;
    private const uint WS_EX_APPWINDOW = 0x00040000;

    private const uint WM_DESTROY = 0x0002;
    private const uint WM_PAINT = 0x000F;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_ERASEBKGND = 0x0014;
    private const uint WM_TIMER = 0x0113;
    private const uint WM_APP_DONE = 0x8000 + 1;

    private const uint DT_LEFT = 0x0000;
    private const uint DT_VCENTER = 0x0004;
    private const uint DT_SINGLELINE = 0x0020;
    private const uint DT_END_ELLIPSIS = 0x00008000;

    // COLORREF is 0x00BBGGRR.
    private const uint ColorText = 0x00202020;
    private const uint ColorMuted = 0x00606060;
    private const uint ColorTrack = 0x00E9E9E9;
    private const uint ColorFill = 0x00327D2E;   // the app's green
    private const uint ColorWhite = 0x00FFFFFF;

    private readonly object _gate = new();
    private readonly string _className = "FloatIslandSetupProgress" + Environment.ProcessId;

    private double _fraction;
    private string _status = "Starting\u2026";
    private Exception? _error;
    private IntPtr _hwnd;
    private bool _registered;
    private WndProcDelegate? _wndProc;

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    /// <summary>Shows the window, runs <paramref name="work"/> on a background thread, and blocks
    /// until it finishes. <c>work</c> receives a reporter to publish fraction + status. Any
    /// exception is rethrown here after the window has been torn down, so the caller's normal
    /// error dialog still appears.</summary>
    public void Run(Action<Action<double, string>> work)
    {
        if (!TryCreateWindow())
        {
            // No window (rare: window station problem). Still do the work, just without UI.
            work(static (_, _) => { });
            return;
        }

        UpdateWindow(_hwnd);
        SetTimer(_hwnd, (UIntPtr)1, 30, IntPtr.Zero);

        var worker = new Thread(() =>
        {
            try { work(Report); }
            catch (Exception ex) { _error = ex; }
            finally { PostMessageW(_hwnd, WM_APP_DONE, IntPtr.Zero, IntPtr.Zero); }
        })
        { IsBackground = true, Name = "FloatIslandSetupWork" };
        worker.Start();

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        worker.Join();
        if (_error != null) ExceptionDispatchInfo.Capture(_error).Throw();
    }

    private void Report(double fraction, string status)
    {
        lock (_gate)
        {
            _fraction = Math.Clamp(fraction, 0.0, 1.0);
            if (!string.IsNullOrEmpty(status)) _status = status;
        }
    }

    private bool TryCreateWindow()
    {
        _wndProc = WndProc;
        var hInstance = GetModuleHandleW(null);
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = hInstance,
            hCursor = LoadCursorW(IntPtr.Zero, (IntPtr)32512), // IDC_ARROW
            lpszClassName = _className,
        };
        if (RegisterClassExW(ref wc) == 0 && Marshal.GetLastWin32Error() != 1410) // 1410 = class exists
        {
            _registered = false;
            return false;
        }
        _registered = true;

        const int w = 480, h = 168;
        int x = (GetSystemMetrics(0) - w) / 2;
        int y = (GetSystemMetrics(1) - h) / 2;
        _hwnd = CreateWindowExW(
            WS_EX_TOPMOST | WS_EX_APPWINDOW, _className, "Float Island Setup",
            WS_CAPTION | WS_SYSMENU | WS_VISIBLE, x, y, w, h,
            IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) { _registered = false; return false; }
        return true;
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_PAINT:
                Paint(hwnd);
                return IntPtr.Zero;
            case WM_ERASEBKGND:
                return (IntPtr)1;                 // background is painted in WM_PAINT
            case WM_TIMER:
                InvalidateRect(hwnd, IntPtr.Zero, false);
                return IntPtr.Zero;
            case WM_APP_DONE:
                DestroyWindow(hwnd);
                return IntPtr.Zero;
            case WM_CLOSE:
                return IntPtr.Zero;               // closing mid-install would strand a half copy
            case WM_DESTROY:
                KillTimer(hwnd, (UIntPtr)1);
                PostQuitMessage(0);
                return IntPtr.Zero;
            default:
                return DefWindowProcW(hwnd, msg, wParam, lParam);
        }
    }

    private void Paint(IntPtr hwnd)
    {
        var ps = new PAINTSTRUCT { rgbReserved = new byte[32] };
        var hdc = BeginPaint(hwnd, ref ps);
        try
        {
            GetClientRect(hwnd, out var rc);
            var bg = CreateSolidBrush(ColorWhite);
            FillRect(hdc, ref rc, bg);
            DeleteObject(bg);

            SetBkMode(hdc, 1); // TRANSPARENT

            const int margin = 22;

            string status;
            double frac;
            lock (_gate) { status = _status; frac = _fraction; }

            // Heading.
            var headFont = CreateFontW(-16, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 0, 0, "Segoe UI");
            var old = SelectObject(hdc, headFont);
            SetTextColor(hdc, ColorText);
            var head = new RECT { left = margin, top = margin, right = rc.right - margin, bottom = margin + 24 };
            DrawTextW(hdc, "Float Island Setup", -1, ref head, DT_LEFT | DT_SINGLELINE | DT_VCENTER);
            SelectObject(hdc, old);
            DeleteObject(headFont);

            // Status line + percentage.
            string pct = ((int)Math.Round(frac * 100)).ToString() + "%";
            var bodyFont = CreateFontW(-14, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 0, 0, "Segoe UI");
            var oldBody = SelectObject(hdc, bodyFont);
            SetTextColor(hdc, ColorMuted);
            var statusRect = new RECT { left = margin, top = margin + 28, right = rc.right - margin - 52, bottom = margin + 50 };
            DrawTextW(hdc, status, -1, ref statusRect, DT_LEFT | DT_SINGLELINE | DT_END_ELLIPSIS | DT_VCENTER);
            var pctRect = new RECT { left = rc.right - margin - 52, top = margin + 28, right = rc.right - margin, bottom = margin + 50 };
            DrawTextW(hdc, pct, -1, ref pctRect, DT_LEFT | DT_SINGLELINE | DT_VCENTER);
            SelectObject(hdc, oldBody);
            DeleteObject(bodyFont);

            // Determinate bar.
            const int barH = 14;
            int barBottom = rc.bottom - margin;
            var track = new RECT { left = margin, top = barBottom - barH, right = rc.right - margin, bottom = barBottom };
            var trackBrush = CreateSolidBrush(ColorTrack);
            FillRect(hdc, ref track, trackBrush);
            DeleteObject(trackBrush);

            int span = track.right - track.left;
            int fillW = (int)Math.Round(span * frac);
            if (fillW > 0)
            {
                var fill = track;
                fill.right = track.left + fillW;
                var fillBrush = CreateSolidBrush(ColorFill);
                FillRect(hdc, ref fill, fillBrush);
                DeleteObject(fillBrush);
            }
        }
        finally
        {
            EndPaint(hwnd, ref ps);
        }
    }

    public void Dispose()
    {
        if (_registered)
        {
            try { UnregisterClassW(_className, GetModuleHandleW(null)); } catch { }
            _registered = false;
        }
    }

    // ---------------------------------------------------------------- interop

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PAINTSTRUCT
    {
        public IntPtr hdc;
        public int fErase;
        public RECT rcPaint;
        public int fRestore;
        public int fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] rgbReserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UnregisterClassW(string className, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName,
        uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr hInstance, IntPtr param);

    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool UpdateWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetMessageW(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessageW(ref MSG msg);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern UIntPtr SetTimer(IntPtr hwnd, UIntPtr id, uint elapse, IntPtr timerFunc);
    [DllImport("user32.dll")] private static extern bool KillTimer(IntPtr hwnd, UIntPtr id);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hwnd, ref PAINTSTRUCT ps);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT ps);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out RECT rc);
    // FillRect lives in user32, not gdi32 - it is one of the user32 rectangle helpers.
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr hdc, ref RECT rc, IntPtr brush);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr cursorName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DrawTextW(IntPtr hdc, string text, int count, ref RECT rc, uint format);

    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr hdc, uint color);

    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(int height, int width, int escapement, int orientation,
        int weight, uint italic, uint underline, uint strikeOut, uint charSet, uint outPrecision,
        uint clipPrecision, uint quality, uint pitchAndFamily, string faceName);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
}