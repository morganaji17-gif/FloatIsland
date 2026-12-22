using System.Globalization;
using FloatIsland.Models;

namespace FloatIsland.Services;

/// <summary>
/// Display-only localization. Every menu label, tray command and wire value stays in its
/// canonical English form so parsing and click dispatch never depend on the UI language;
/// the renderer translates at draw time through <see cref="T(string)"/>.
/// </summary>
public static class Strings
{
    private static UiLanguage _resolved = UiLanguage.English;

    /// <summary>The concrete language currently applied (never <see cref="UiLanguage.System"/>).</summary>
    public static UiLanguage Resolved => _resolved;
    public static bool IsIndonesian => _resolved == UiLanguage.Indonesian;

    /// <summary>Resolves <see cref="UiLanguage.System"/> against Windows' two-letter UI code.</summary>
    public static UiLanguage Resolve(UiLanguage setting, string? twoLetterUiCode) => setting switch
    {
        UiLanguage.English => UiLanguage.English,
        UiLanguage.Indonesian => UiLanguage.Indonesian,
        _ => string.Equals(twoLetterUiCode, "id", StringComparison.OrdinalIgnoreCase)
            ? UiLanguage.Indonesian : UiLanguage.English,
    };

    /// <summary>Applies a language setting for the rest of the session.</summary>
    public static void Configure(UiLanguage setting) =>
        _resolved = Resolve(setting, CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);

    /// <summary>Translates a canonical English display label to the active UI language.</summary>
    public static string T(string en) => IsIndonesian ? Id(en) : en;

    /// <summary>Picks one of two literals by the active UI language.</summary>
    public static string T(string en, string id) => IsIndonesian ? id : en;

    private static string Id(string en) => en switch
    {
        // menu (island) rows - canonical English in, Indonesian shown
        "Music" => "Musik",
        "Lyrics" => "Lirik",
        "Lyrics sync" => "Sinkron lirik",
        "Output" => "Keluaran",
        "Launch at startup" => "Jalankan saat startup",
        "Hide when stopped" => "Sembunyi saat berhenti",
        "Hide when fullscreen" => "Sembunyi saat layar penuh",
        "Media hotkeys" => "Hotkey media",
        "Settings" => "Pengaturan",
        "Collapse" => "Ciutkan",
        "Exit" => "Keluar",

        // settings rows
        "Back" => "Kembali",
        "Scale" => "Skala",
        "Opacity" => "Opasitas",
        "Accent" => "Aksen",
        "Visualizer" => "Visualizer",
        "Monitor" => "Monitor",
        "Follow pointer" => "Ikuti kursor",
        "Language" => "Bahasa",
        "Player source" => "Sumber pemutar",
        "Position" => "Posisi",
        "Hotkeys" => "Hotkey",
        "System" => "Sistem",
        "English" => "English",
        "Indonesian" => "Indonesia",
        "Spotify only" => "Hanya Spotify",
        "Any player" => "Pemutar apa saja",
        "Center" => "Tengah",
        "Left" => "Kiri",
        "Right" => "Kanan",
        "Ctrl+Alt" => "Ctrl+Alt",
        "Ctrl+Shift" => "Ctrl+Shift",
        "Bars" => "Batang",
        "Dots" => "Titik",
        "Pulse" => "Denyut",
        "Auto" => "Otomatis",
        "Local" => "Lokal",
        "Off" => "Mati",
        "Spicy API" => "API Spicy",
        "LRCLIB" => "LRCLIB",
        "TTML" => "TTML",

        // collapsed / status
        "Waiting for Spotify…" => "Menunggu Spotify…",
        "Waiting for a player…" => "Menunggu pemutar…",
        "Spotify isn't running — Open" => "Spotify tidak berjalan — Buka",
        "No media player — Retry" => "Tidak ada pemutar — Coba lagi",
        "Instrumental · no lyrics" => "Instrumental · tanpa lirik",
        "Loading lyrics…" => "Memuat lirik…",
        "No lyrics found" => "Lirik tidak ditemukan",
        "Master volume" => "Volume utama",
        "Mute" => "Bisu",
        "Lyrics sync reset" => "Sinkron lirik diatur ulang",
        "Source: " => "Sumber: ",
        "Downloading update…" => "Mengunduh pembaruan…",

        // tray
        "Show island" => "Tampilkan pulau",
        "Peek on startup" => "Intip saat startup",
        "Open logs" => "Buka log",
        "Copy diagnostics" => "Salin diagnostik",
        "Check for updates" => "Periksa pembaruan",
        "Update to" => "Perbarui ke",
        "Skip" => "Lewati",
        "About" => "Tentang",
        "Quit" => "Keluar",
        "left click to show" => "klik kiri untuk menampilkan",

        // balloons / notifications
        "Checking for updates…" => "Memeriksa pembaruan…",
        "You are on the latest version" => "Anda memakai versi terbaru",
        "Update available" => "Pembaruan tersedia",
        "is out. Right-click the tray icon and choose Update to install it." =>
            "sudah tersedia. Klik kanan ikon tray dan pilih Perbarui untuk memasangnya.",
        "Update skipped" => "Pembaruan dilewati",
        "will not be offered again. Choose Check for updates to re-enable." =>
            "tidak akan ditawarkan lagi. Pilih Periksa pembaruan untuk mengaktifkan lagi.",
        "Downloading update" => "Mengunduh pembaruan",
        "the app closes, updates in place and restarts." =>
            "aplikasi menutup, memperbarui di tempat, lalu mulai lagi.",
        "Portable copy" => "Salinan portabel",
        "Opening the" => "Membuka",
        "download page" => "halaman unduhan",
        "Update failed" => "Pembaruan gagal",
        "Could not download the installer. Opening the release page." =>
            "Gagal mengunduh installer. Membuka halaman rilis.",
        "Diagnostics copied" => "Diagnostik disalin",
        "Could not copy diagnostics to the clipboard." =>
            "Gagal menyalin diagnostik ke clipboard.",
        "Could not open the log folder." =>
            "Tidak dapat membuka folder log.",
        "Dynamic island for Spotify. Right-click for the menu, click the island to resize it." =>
            "Pulau dinamis untuk Spotify. Klik kanan untuk menu, klik pulau untuk mengubah ukurannya.",
        "This is a packaged (MSIX) install - Windows keeps it up to date." =>
            "Ini pemasangan terpaket (MSIX) - Windows yang memperbaruinya.",
        "This copy runs from" => "Salinan ini berjalan dari",
        "unzip it over the same folder to update." =>
            "ekstrak ke folder yang sama untuk memperbarui.",
        "Downloading" => "Mengunduh",
        "Hotkeys unavailable" => "Hotkey tidak tersedia",
        "Could not register" => "Gagal mendaftarkan",
        "hotkeys" => "hotkey",
        "another app is already using them." => "aplikasi lain sudah memakainya.",
        "No player active" => "Tidak ada pemutar aktif",
        "Start playback in any media player and the island will pick it up." =>
            "Mulai pemutaran di pemutar media apa pun dan pulau akan menangkapnya.",
        "Spotify not detected" => "Spotify tidak terdeteksi",
        "Trying to open Spotify…" => "Mencoba membuka Spotify…",
        _ => en,
    };
}
