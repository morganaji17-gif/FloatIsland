using System.Runtime.InteropServices;
using FloatIsland.Models;
using FloatIsland.Services;

namespace FloatIsland.Overlay;

/// <summary>
/// A real Win32 layered popup (WS_EX_LAYERED + UpdateLayeredWindow), the same shape of
/// window this needs. Unlike a WPF <c>AllowsTransparency</c> window it is not forced
/// through WPF's software compositor: we hand it a premultiplied BGRA bitmap each frame
/// and the OS composites it, so drawing is just Skia's rasteriser.
/// </summary>
internal sealed class OverlayWindow : IDisposable
{
    public IntPtr Handle { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Stride { get; private set; }
    public IntPtr Bits { get; private set; }
    public double Scale { get; private set; } = 1.0;

    /// <summary>DIP the island hangs below the top of the monitor. 0 = flush with the top edge.</summary>
    public int VerticalOffsetDip { get; set; }

    /// <summary>Horizontal anchor on the monitor's work area.</summary>
    public IslandAnchor Anchor { get; set; } = IslandAnchor.Center;

    /// <summary>DIP shift from the anchor, negative = left, positive = right.</summary>
    public int HorizontalOffsetDip { get; set; }

    /// <summary>Pure placement maths for the horizontal anchor: centre/left/right over the
    /// work area plus a signed DIP offset, clamped so the window stays on the work area.</summary>
    internal static int AnchorX(int workLeft, int workRight, int width, IslandAnchor anchor, int offsetPx)
    {
        int baseX = anchor switch
        {
            IslandAnchor.Left => workLeft,
            IslandAnchor.Right => workRight - width,
            _ => workLeft + (workRight - workLeft - width) / 2,
        };
        int max = Math.Max(workLeft, workRight - width);
        return Math.Clamp(baseX + offsetPx, workLeft, max);
    }

    /// <summary>Called on every timer tick. Return true when a new frame was drawn
    /// (false skips the composited blit).</summary>
    public Func<bool>? OnFrame;
    public Action<int, int>? OnLeftClick;
    /// <summary>Mouse-down. Return true to capture a drag (e.g. a slider); then
    /// <see cref="OnDrag"/> fires on movement and <see cref="OnLeftUp"/> on release,
    /// and <see cref="OnLeftClick"/> is suppressed for that press.</summary>
    public Func<float, float, bool>? OnLeftDown;
    public Action<float, float>? OnDrag;
    public Action? OnLeftUp;
    public Action? OnRightClick;
    public Action<int, int>? OnMouseMove;
    public Action? OnMouseLeave;
    /// <summary>Vertical wheel over the interactive body; receives the signed wheel delta
    /// (multiples of 120 per notch) and whether Shift was held (lyric timing nudge). Raised
    /// only when the pointer hit-tests onto the body.</summary>
    public Action<int, bool>? OnWheel;
    /// <summary>Raised when a second launch (or another process) asks this island to show.</summary>
    public Action? OnShowRequested;

    /// <summary>Client-space hit test. When it returns false the window reports HTTRANSPARENT
    /// so clicks pass through the empty part of the surface to whatever is behind it.</summary>
    public Func<int, int, bool>? HitTest;

    /// <summary>Raised for a registered global hotkey (id is one of the Hk* constants).</summary>
    public Action<int>? OnHotkey;

    // ---- global hotkeys
    public const int HkPlayPause = 0x5101, HkNext = 0x5102, HkPrev = 0x5103, HkToggle = 0x5104;
    public const uint MOD_ALT = 0x0001, MOD_CONTROL = 0x0002, MOD_SHIFT = 0x0004, MOD_NOREPEAT = 0x4000;
    public const uint VK_SPACE = 0x20, VK_LEFT = 0x25, VK_RIGHT = 0x27, VK_I = 0x49;
    private const int VK_SHIFT = 0x10;

    public bool RegisterHotkey(int id, uint mods, uint vk) => Handle != IntPtr.Zero && RegisterHotKey(Handle, id, mods, vk);

    /// <summary>Win32 modifier word for a configured hotkey modifier pair.</summary>
    internal static uint ModifiersFor(HotkeyModifier modifier) => modifier == HotkeyModifier.CtrlShift
        ? MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT
        : MOD_CONTROL | MOD_ALT | MOD_NOREPEAT;

    public static void UnregisterHotkeys(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return;
        for (int id = HkPlayPause; id <= HkToggle; id++) UnregisterHotKey(handle, id);
    }

    /// <summary>True when the foreground window covers its whole monitor (a game or a
    /// fullscreen video), i.e. the island should get out of the way. Only hides the island when
    /// the foreground window is on the SAME monitor the island sits on: a fullscreen game on a
    /// second display must not hide an island parked on the primary one.</summary>
    public static bool ForegroundIsFullscreen(IntPtr self)
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == self || fg == GetShellWindow() || fg == GetDesktopWindow()) return false;
        if (!GetWindowRect(fg, out var r)) return false;

        var fgMon = MonitorFromWindow(fg, 2 /*MONITOR_DEFAULTTONEAREST*/);
        if (fgMon == IntPtr.Zero) return false;
        var selfMon = self == IntPtr.Zero ? IntPtr.Zero : MonitorFromWindow(self, 2 /*MONITOR_DEFAULTTONEAREST*/);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(fgMon, ref mi)) return false;
        var m = mi.rcMonitor;
        bool covers = CoversMonitor(r.Left, r.Top, r.Right, r.Bottom, m.Left, m.Top, m.Right, m.Bottom);
        return ShouldHideForForeground(fgMon, selfMon, covers);
    }

    /// <summary>Pure monitor-identity gate: the foreground app only counts as a fullscreen
    /// obstruction when it sits on the island's own monitor.</summary>
    internal static bool ShouldHideForForeground(IntPtr fgMonitor, IntPtr selfMonitor, bool coversMonitor) =>
        fgMonitor != IntPtr.Zero && selfMonitor != IntPtr.Zero && fgMonitor == selfMonitor && coversMonitor;

    /// <summary>Pure bounds check: does the foreground rect cover the monitor rect (within the
    /// 2px slack Windows leaves around a borderless fullscreen window)?</summary>
    internal static bool CoversMonitor(int left, int top, int right, int bottom,
        int monLeft, int monTop, int monRight, int monBottom, int tolerance = 2) =>
        left <= monLeft + tolerance && top <= monTop + tolerance
        && right >= monRight - tolerance && bottom >= monBottom - tolerance;

    private IntPtr _memDc, _dib, _oldBmp;
    private bool _disposed;

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_LAYERED = 0x00080000;
    private const uint WS_EX_TRANSPARENT = 0x00000020;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const uint WS_EX_TOPMOST = 0x00000008;
    private const byte AC_SRC_OVER = 0x00, AC_SRC_ALPHA = 0x01;
    private const uint ULW_ALPHA = 0x02;
    private const uint WM_TIMER = 0x0113, WM_DESTROY = 0x0002, WM_DISPLAYCHANGE = 0x007E, WM_NCHITTEST = 0x0084, WM_HOTKEY = 0x0312;
    private const uint WM_LBUTTONDOWN = 0x0201, WM_RBUTTONUP = 0x0205, WM_MOUSEMOVE = 0x0200, WM_MOUSELEAVE = 0x02A3, WM_SETCURSOR = 0x0020, WM_LBUTTONUP = 0x0202;
    private const uint WM_MOUSEWHEEL = 0x020A;
    private const uint WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104, WM_GETDLGCODE = 0x0087;
    private const int SW_SHOWNOACTIVATE = 4;
    private const int GWL_EXSTYLE = -20;

    private bool _trackingLeave;
    private bool _dragging;
    private bool _clickThrough;

    /// <summary>0 = arrow, 1 = hand. Set by the host from the current hover state.</summary>
    public int CursorKind;

    /// <summary>Whole-island opacity, folded into the layered-window blend (255 = opaque).</summary>
    public byte WindowAlpha = 255;

    private void TrackLeave()
    {
        if (_trackingLeave) return;
        _trackingLeave = true;
        var tme = new TRACKMOUSEEVENT { cbSize = Marshal.SizeOf<TRACKMOUSEEVENT>(), dwFlags = 2 /*TME_LEAVE*/, hwndTrack = Handle };
        TrackMouseEvent(ref tme);
    }

    public void Hide() => ShowWindow(Handle, 0);
    public void Show2() => ShowWindow(Handle, SW_SHOWNOACTIVATE);
    public bool IsVisible => Handle != IntPtr.Zero && IsWindowVisible(Handle);

    /// <summary>Polls the pointer and keeps the window click-through everywhere except the
    /// interactive body. A layered window hit-tests by its alpha channel, so the drop shadow
    /// and glow halo (alpha &gt; 0) swallowed clicks aimed at whatever was underneath;
    /// WM_NCHITTEST/HTTRANSPARENT only forwards to windows in the same thread, so it never
    /// helped a cross-process click. WS_EX_TRANSPARENT does. Returns the pointer in client
    /// pixels plus whether it is over the body, so hover can follow the pointer even while the
    /// window itself is not receiving mouse messages.</summary>
    public (int X, int Y, bool Inside) PollPointer()
    {
        if (Handle == IntPtr.Zero) return (0, 0, false);
        GetCursorPos(out var p);
        GetWindowRect(Handle, out var r);
        var (x, y, inWindow) = ClientPoint(p.X, p.Y, r.Left, r.Top, Width, Height);
        bool inside = inWindow && (HitTest?.Invoke(x, y) ?? false);
        SetClickThrough(WantsClickThrough(_dragging, inside));
        return (x, y, inside);
    }

    /// <summary>Pure client-space pointer math, split from the P/Invoke so the bounds check
    /// can be asserted without a real cursor.</summary>
    internal static (int X, int Y, bool InWindow) ClientPoint(
        int cursorX, int cursorY, int left, int top, int width, int height)
    {
        int x = cursorX - left, y = cursorY - top;
        return (x, y, x >= 0 && y >= 0 && x < width && y < height);
    }

    /// <summary>Click-through only when the pointer is off the body; an in-flight drag keeps
    /// the window interactive even if the pointer slips outside it.</summary>
    internal static bool WantsClickThrough(bool dragging, bool insideBody) => !dragging && !insideBody;

    /// <summary>Signed high word of a WM_MOUSEWHEEL wParam (120 per notch, negative = down).</summary>
    internal static int WheelDelta(long wParam) => (short)((wParam >> 16) & 0xFFFF);

    private void SetClickThrough(bool on)
    {
        if (Handle == IntPtr.Zero || on == _clickThrough) return;
        long ex = GetWindowLongPtr(Handle, GWL_EXSTYLE).ToInt64();
        long next = on ? (ex | WS_EX_TRANSPARENT) : (ex & ~(long)WS_EX_TRANSPARENT);
        if (next != ex) SetWindowLongPtr(Handle, GWL_EXSTYLE, new IntPtr(next));
        _clickThrough = on;
        // The window stops receiving mouse messages while transparent; clear the leave-tracking
        // latch so re-entering the body re-registers WM_MOUSELEAVE.
        if (on) _trackingLeave = false;
    }

    /// <summary>Posts WM_CLOSE, used by the live demo/self-check to end its own message loop.</summary>
    public void PostClose()
    {
        if (Handle != IntPtr.Zero) PostMessage(Handle, 0x0010 /*WM_CLOSE*/, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Reads the alpha of one pixel in the DIB (used by the live self-check).</summary>
    public byte SampleAlpha(int x, int y)
    {
        if (Bits == IntPtr.Zero || x < 0 || y < 0 || x >= Width || y >= Height) return 0;
        return Marshal.ReadByte(Bits, y * Stride + x * 4 + 3);
    }

    // --------------------------------------------------------- cross-instance show
    public const uint WM_SHOW_REQUESTED = 0x8002; // WM_APP + 2

    /// <summary>Finds an already-running Skia island window, if any. Matched by class only:
    /// the window title can come back truncated from the layered/tool window (measured "F"),
    /// and a title match then silently finds nothing - which is how a second launch ended up
    /// doing nothing at all.</summary>
    public static IntPtr FindExisting() => FindWindow("FloatIslandSkia", null);

    /// <summary>Asks a running island (in another process) to show itself.</summary>
    public static void RequestShow(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero) PostMessage(hwnd, WM_SHOW_REQUESTED, IntPtr.Zero, IntPtr.Zero);
    }

    // --------------------------------------------------------------------- tray
    private const uint WM_TRAY = 0x8001;          // WM_APP + 1
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 0x10;
    private const uint NIIF_INFO = 1, NIIF_WARNING = 2;
    private const uint IMAGE_ICON = 1, LR_LOADFROMFILE = 0x10, LR_DEFAULTSIZE = 0x40;
    private const uint MF_STRING = 0, MF_SEPARATOR = 0x800, MF_CHECKED = 8, MF_GRAYED = 1;
    private const uint TPM_RIGHTBUTTON = 2, TPM_RETURNCMD = 0x100, TPM_NONOTIFY = 0x80;

    /// <summary>One row in the tray context menu. A <see cref="Separator"/> row ignores its text.
    /// <see cref="Command"/> is the stable English command key used for dispatch; <see cref="Text"/>
    /// is the localized display label.</summary>
    public readonly record struct TrayItem(string Text, bool Checked = false, bool Enabled = true,
        bool Separator = false, string? Command = null);

    /// <summary>Queried on every right-click, so the menu can show live state (the startup
    /// flag, a pending update) without this window knowing anything about them.</summary>
    public Func<IReadOnlyList<TrayItem>>? TrayMenu;

    /// <summary>Receives the index of the chosen row within the list returned by <see cref="TrayMenu"/>.</summary>
    public Action<int>? OnTrayCommand;

    /// <summary>Left click or double click on the tray icon.</summary>
    public Action? OnTrayActivate;

    /// <summary>Adds a notification-area icon: left click activates, right click opens the menu.</summary>
    public void EnableTray(string iconPath, string tip)
    {
        IntPtr icon = LoadImage(IntPtr.Zero, iconPath, IMAGE_ICON, 0, 0, LR_LOADFROMFILE | LR_DEFAULTSIZE);
        if (icon == IntPtr.Zero) Log.Warn($"tray: icon not loaded from '{iconPath}'");
        var data = NewTrayData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        data.hIcon = icon;
        data.szTip = tip;
        _trayAdded = Shell_NotifyIcon(NIM_ADD, ref data);
        if (!_trayAdded) Log.Warn("tray: Shell_NotifyIcon failed");
    }

    /// <summary>Swaps the hover text without re-adding the icon.</summary>
    public void UpdateTrayTip(string tip)
    {
        if (!_trayAdded) return;
        var data = NewTrayData();
        data.uFlags = NIF_TIP;
        data.szTip = tip;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    /// <summary>Raises a tray balloon. Windows 10+ renders this as a normal toast, which is
    /// how the app tells the user something without stealing focus.</summary>
    public void ShowBalloon(string title, string text, bool warning = false)
    {
        if (!_trayAdded) return;
        var data = NewTrayData();
        data.uFlags = NIF_INFO;
        data.szInfoTitle = title;
        data.szInfo = text;
        data.dwInfoFlags = warning ? NIIF_WARNING : NIIF_INFO;
        data.uTimeoutOrVersion = 8000;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    public void RemoveTray()
    {
        if (!_trayAdded) return;
        var data = NewTrayData();
        Shell_NotifyIcon(NIM_DELETE, ref data);
        _trayAdded = false;
    }

    private NOTIFYICONDATA NewTrayData() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = Handle,
        uID = 1,
        // Load-bearing: with NIF_MESSAGE set but this left at 0, Windows posts the click to
        // WM_NULL and the tray icon silently never responds.
        uCallbackMessage = WM_TRAY,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    private void ShowTrayMenu()
    {
        var items = TrayMenu?.Invoke() ?? Array.Empty<TrayItem>();
        IntPtr menu = CreatePopupMenu();
        var ids = new Dictionary<int, int>();          // command id -> index into items
        uint id = 1;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Separator) { AppendMenu(menu, MF_SEPARATOR, 0, null); continue; }
            uint flags = MF_STRING;
            if (item.Checked) flags |= MF_CHECKED;
            if (!item.Enabled) flags |= MF_GRAYED;
            AppendMenu(menu, flags, id, item.Text);
            ids[(int)id] = i;
            id++;
        }

        GetCursorPos(out var pt);
        // Without SetForegroundWindow the popup survives a click elsewhere and looks stuck.
        SetForegroundWindow(Handle);
        int cmd = TrackPopupMenu(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY, pt.X, pt.Y, 0, Handle, IntPtr.Zero);
        DestroyMenu(menu);
        // TrackPopupMenu leaves an empty message behind; without this the next menu can need
        // two clicks to open.
        PostMessage(Handle, 0x0000 /*WM_NULL*/, IntPtr.Zero, IntPtr.Zero);

        if (cmd > 0 && ids.TryGetValue(cmd, out int index)) OnTrayCommand?.Invoke(index);
    }

    private bool _trayAdded;

    /// <summary>NOTIFYICONDATAW, Vista+ layout: carries the balloon fields so
    /// <see cref="ShowBalloon"/> can reuse the struct the icon was added with.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int cx, int cy, uint load);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr menu, uint flags, uint id, string? text);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hwnd, IntPtr rect);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);

    private static readonly Dictionary<IntPtr, OverlayWindow> Live = new();
    private static WndProcDelegate? _proc; // keep alive

    public OverlayWindow(double widthDip, double heightDip)
    {
        EnsureClass();
        SetProcessDpiAwarenessContext(new IntPtr(-4));   // PER_MONITOR_AWARE_V2 (no-op if the manifest already set it)

        int w = (int)Math.Round(widthDip), h = (int)Math.Round(heightDip);
        Handle = CreateWindowEx(
            WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST,
            "FloatIslandSkia", "FloatIsland",
            WS_POPUP,
            0, 0, w, h, IntPtr.Zero, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);

        if (Handle == IntPtr.Zero) throw new InvalidOperationException("CreateWindowEx failed: " + Marshal.GetLastWin32Error());
        // The title passed to CreateWindowEx does not survive on this layered tool window
        // (read back as a single character), so set it explicitly - the window is otherwise
        // nameless to anything that looks it up by name.
        SetWindowTextW(Handle, "FloatIsland");
        Live[Handle] = this;

        Scale = GetDpiForWindow(Handle) / 96.0;
        CreateSurface((int)Math.Round(widthDip * Scale), (int)Math.Round(heightDip * Scale));
        PlaceTopCentre();
    }

    /// <summary>Resizes the surface and recentres the window at the top edge.</summary>
    public void Resize(double widthDip, double heightDip)
    {
        int w = (int)Math.Round(widthDip * Scale);
        int h = (int)Math.Round(heightDip * Scale);
        if (w == Width && h == Height) { PlaceTopCentre(); return; }
        FreeSurface();
        CreateSurface(w, h);
        PlaceTopCentre();
    }

    public void Show()
    {
        PlaceTopCentre();
        ShowWindow(Handle, SW_SHOWNOACTIVATE);
        Present();
    }

    public void PlaceTopCentre() => PlaceAt(MonitorForCursor());

    /// <summary>Sits the island on a specific monitor (0-based). Falls back to the pointer's
    /// monitor when <paramref name="index"/> is out of range or negative.</summary>
    public void PlaceOnMonitor(int index)
    {
        var mons = Monitors();
        PlaceAt(index >= 0 && index < mons.Count ? mons[index] : MonitorForCursor());
    }

    public static int MonitorCount() => Monitors().Count;

    public static List<IntPtr> Monitors()
    {
        var list = new List<IntPtr>();
        MonitorEnumProc cb = (IntPtr m, IntPtr hdc, ref RECT r, IntPtr data) => { list.Add(m); return true; };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);
        return list;
    }

    private static IntPtr MonitorForCursor()
    {
        GetCursorPos(out var cur);
        var mon = MonitorFromPoint(cur, 2 /*MONITOR_DEFAULTTONEAREST*/);
        return mon == IntPtr.Zero ? MonitorFromPoint(new POINT { X = 0, Y = 0 }, 1 /*PRIMARY*/) : mon;
    }

    private void PlaceAt(IntPtr mon)
    {
        if (mon == IntPtr.Zero) return;
        _lastMon = mon;

        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(mon, ref mi);

        // Horizontally positioned over the usable width (work area) by anchor + offset, so a
        // side/top taskbar can't make it look off-centre; the panel still hangs from the very
        // top of the monitor.
        int wl = mi.rcWork.Left, wr = mi.rcWork.Right;
        int ww = wr - wl;
        int x = AnchorX(wl, wr, Width, Anchor, (int)Math.Round(HorizontalOffsetDip * Scale));
        int top = mi.rcMonitor.Top + (int)Math.Round(VerticalOffsetDip * Scale);

        SetWindowPos(Handle, IntPtr.Zero, x, top, Width, Height, 0x0040 /*SWP_SHOWWINDOW*/);
        Log.Info($"[skia] place win={Width}x{Height} monitor={mi.rcMonitor.Right - mi.rcMonitor.Left}@({mi.rcMonitor.Left},{mi.rcMonitor.Top}) work={ww}@({wl}) anchor={Anchor} hoff={HorizontalOffsetDip} x={x} centre={x + Width / 2} scale={Scale:F2}");
    }

    /// <summary>Moves the island to whichever monitor the pointer is on (only when it changes).</summary>
    public void FollowCursorMonitor()
    {
        if (Handle == IntPtr.Zero) return;
        GetCursorPos(out var cur);
        var mon = MonitorFromPoint(cur, 2 /*MONITOR_DEFAULTTONEAREST*/);
        if (mon == IntPtr.Zero || mon == _lastMon) return;
        PlaceTopCentre();
    }

    private IntPtr _lastMon;

    private void CreateSurface(int w, int h)
    {
        Width = w; Height = h; Stride = w * 4;
        IntPtr screenDc = GetDC(IntPtr.Zero);
        _memDc = CreateCompatibleDC(screenDc);

        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h,          // top-down
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0,      // BI_RGB
            },
            bmiColors = new byte[256 * 4]
        };
        _dib = CreateDIBSection(screenDc, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
        Bits = bits;
        _oldBmp = SelectObject(_memDc, _dib);
        ReleaseDC(IntPtr.Zero, screenDc);
    }

    private void FreeSurface()
    {
        if (_memDc != IntPtr.Zero)
        {
            if (_oldBmp != IntPtr.Zero) SelectObject(_memDc, _oldBmp);
            DeleteDC(_memDc);
        }
        if (_dib != IntPtr.Zero) DeleteObject(_dib);
        _memDc = _dib = _oldBmp = Bits = IntPtr.Zero;
    }

    /// <summary>Pushes the current DIB to the window (one composited frame).</summary>
    public void Present()
    {
        if (Handle == IntPtr.Zero) return;
        IntPtr screenDc = GetDC(IntPtr.Zero);
        // pptDst is the window's NEW screen position: passing {0,0} would teleport it to the
        // top-left on every frame, undoing SetWindowPos. Pass the current rect instead.
        GetWindowRect(Handle, out var rect);
        var dst = new POINT { X = rect.Left, Y = rect.Top };
        var size = new SIZE { cx = Width, cy = Height };
        var src = new POINT { X = 0, Y = 0 };
        var blend = new BLENDFUNCTION { BlendOp = AC_SRC_OVER, SourceConstantAlpha = WindowAlpha, AlphaFormat = AC_SRC_ALPHA };
        UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, _memDc, ref src, 0, ref blend, ULW_ALPHA);
        ReleaseDC(IntPtr.Zero, screenDc);

        long now = Environment.TickCount64;
        if (now - _lastRectLog > 2000)
        {
            _lastRectLog = now;
            Log.Debug($"[skia] rect L={rect.Left} T={rect.Top} W={rect.Right - rect.Left} H={rect.Bottom - rect.Top} centre={rect.Left + (rect.Right - rect.Left) / 2}");
        }
    }

    private long _lastRectLog;

    public void StartTimer(uint ms)
    {
        SetFrameInterval(ms);
        // paint one frame immediately so the window is never blank
        if (OnFrame?.Invoke() == true) Present();
    }

    /// <summary>0 stops the timer; otherwise the tick interval in ms. Hidden states use a
    /// slow poll so the process is effectively idle instead of blitting 100+ times a second.</summary>
    public void SetFrameInterval(uint ms)
    {
        if (ms == _frameMs) return;
        _frameMs = ms;
        bool wantHiRes = ms > 0 && ms <= 16;
        if (wantHiRes != _hiResTimer)
        {
            if (wantHiRes) timeBeginPeriod(1);
            else timeEndPeriod(1);
            _hiResTimer = wantHiRes;
        }
        KillTimer(Handle, (IntPtr)1);
        if (ms > 0) SetTimer(Handle, (IntPtr)1, ms, IntPtr.Zero);
    }

    private uint _frameMs = uint.MaxValue;
    private bool _hiResTimer;

    public void Close()
    {
        if (Handle != IntPtr.Zero) DestroyWindow(Handle);
    }

    // ------------------------------------------------------------------ window class
    private static void EnsureClass()
    {
        if (_proc != null) return;
        _proc = WndProc;
        var wc = new WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = _proc,
            hInstance = GetModuleHandle(null),
            lpszClassName = "FloatIslandSkia",
            hCursor = LoadCursor(IntPtr.Zero, 32512u),   // IDC_ARROW ---- without it Windows shows the busy cursor
        };
        RegisterClassEx(ref wc);
    }

    private static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (Live.TryGetValue(hWnd, out var self))
        {
            switch (msg)
            {
                case WM_TIMER:
                    if (self.OnFrame?.Invoke() == true) self.Present();
                    return IntPtr.Zero;
                case WM_LBUTTONDOWN:
                {
                    int x = (short)(lParam.ToInt64() & 0xFFFF), y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                    self._dragging = self.OnLeftDown?.Invoke(x, y) ?? false;
                    if (self._dragging) SetCapture(hWnd);
                    else self.OnLeftClick?.Invoke(x, y);
                    return IntPtr.Zero;
                }
                case WM_MOUSEMOVE:
                    self.TrackLeave();
                    {
                        int x = (short)(lParam.ToInt64() & 0xFFFF), y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                        self.OnMouseMove?.Invoke(x, y);
                        if (self._dragging) self.OnDrag?.Invoke(x, y);
                    }
                    return IntPtr.Zero;
                case WM_LBUTTONUP:
                    if (self._dragging)
                    {
                        self._dragging = false;
                        ReleaseCapture();
                        self.OnLeftUp?.Invoke();
                    }
                    return IntPtr.Zero;
                case WM_MOUSELEAVE:
                    self._trackingLeave = false;
                    self.OnMouseLeave?.Invoke();
                    return IntPtr.Zero;
                case WM_MOUSEWHEEL:
                {
                    // wParam high word = signed delta; lParam = SCREEN coordinates, unlike the
                    // other mouse messages, so shift into client space before hit-testing.
                    int delta = WheelDelta(wParam.ToInt64());
                    long lp = lParam.ToInt64();
                    int sx = (short)(lp & 0xFFFF), sy = (short)((lp >> 16) & 0xFFFF);
                    GetWindowRect(hWnd, out var wr);
                    bool hit = self.HitTest?.Invoke(sx - wr.Left, sy - wr.Top) ?? false;
                    bool shift = (GetKeyState(VK_SHIFT) & 0x8000) != 0;
                    if (hit && delta != 0) self.OnWheel?.Invoke(delta, shift);
                    return IntPtr.Zero;
                }
                case WM_SETCURSOR:
                    SetCursor(LoadCursor(IntPtr.Zero, self.CursorKind == 1 ? 32649u : 32512u)); // IDC_HAND : IDC_ARROW
                    return new IntPtr(1);                                                        // TRUE ---- handled
                case WM_TRAY:
                    uint trayMsg = (uint)(lParam.ToInt64() & 0xFFFF);
                    if (trayMsg == 0x0205 /*WM_RBUTTONUP*/) self.ShowTrayMenu();
                    else if (trayMsg == 0x0202 /*WM_LBUTTONUP*/ || trayMsg == 0x0203 /*WM_LBUTTONDBLCLK*/)
                        self.OnTrayActivate?.Invoke();
                    return IntPtr.Zero;
                case WM_RBUTTONUP:
                    self.OnRightClick?.Invoke();
                    return IntPtr.Zero;
                case WM_SHOW_REQUESTED:
                    self.OnShowRequested?.Invoke();
                    return IntPtr.Zero;
                case WM_HOTKEY:
                    self.OnHotkey?.Invoke((int)wParam);
                    return IntPtr.Zero;
                case WM_NCHITTEST:
                {
                    long lp = lParam.ToInt64();
                    int sx = (short)(lp & 0xFFFF), sy = (short)((lp >> 16) & 0xFFFF);
                    GetWindowRect(hWnd, out var wr);
                    bool hit = self.HitTest?.Invoke(sx - wr.Left, sy - wr.Top) ?? false;
                    return new IntPtr(hit ? 1 /*HTCLIENT*/ : -1 /*HTTRANSPARENT*/);
                }
                case WM_DISPLAYCHANGE:
                    self.PlaceTopCentre();
                    return IntPtr.Zero;
                case WM_DESTROY:
                    Live.Remove(hWnd);
                    PostQuitMessage(0);
                    return IntPtr.Zero;
            }
        }
        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hiResTimer) { timeEndPeriod(1); _hiResTimer = false; }
        FreeSurface();
    }

    /// <summary>Runs the native message pump until the window is destroyed.</summary>
    public static void RunLoop()
    {
        while (GetMessage(out MSG m, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref m);
            DispatchMessage(ref m);
        }
    }

    // --------------------------------------------------------------------- interop
    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int cbSize;
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256 * 4)] public byte[] bmiColors;
    }

    /// <summary>Windows' "Show animations" accessibility setting (SPI_GETCLIENTAREAANIMATION).
    /// Defaults to true when the query fails so the island never loses its animation for no
    /// reason; a user who disabled system animations gets the snap path.</summary>
    public static bool SystemAnimationsEnabled()
    {
        try
        {
            return !SystemParametersInfo(0x1042, 0, out int enabled, 0) || enabled != 0;
        }
        catch { return true; }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, out int value, uint winIni);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint dwExStyle, string lpClassName, string lpWindowName,
        uint dwStyle, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dstDc, ref POINT dst, ref SIZE size, IntPtr srcDc, ref POINT src, uint key, ref BLENDFUNCTION blend, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool SetWindowTextW(IntPtr h, string text);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? cls, string? win);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO mi);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] private static extern short GetKeyState(int vKey);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
    }
    [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr h, IntPtr id, uint elapse, IntPtr proc);
    [DllImport("user32.dll")] private static extern bool KillTimer(IntPtr h, IntPtr id);
    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint uPeriod);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint uPeriod);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT tme);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursor(IntPtr hInstance, uint lpCursorName);
    [DllImport("user32.dll")] private static extern IntPtr SetCursor(IntPtr cursor);
    [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT
    {
        public int cbSize;
        public uint dwFlags;
        public IntPtr hwndTrack;
        public uint dwHoverTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam, lParam;
        public uint time;
        public int ptX, ptY;
    }
}
