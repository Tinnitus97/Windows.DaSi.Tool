using System;
using System.Diagnostics.CodeAnalysis;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32;

namespace WindowsDaSiTool.Services;

/// <summary>What a user's registry says about the desktop wallpaper.</summary>
/// <param name="Image">Control Panel\Desktop\WallPaper - empty for a solid color.</param>
/// <param name="Color">Control Panel\Colors\Background ("R G B"), otherwise the color of the running session.</param>
/// <param name="BackgroundType">Explorer\Wallpapers\BackgroundType: 0 image, 1 solid color, 2 slideshow, 3 Spotlight.</param>
/// <param name="Style">WallpaperStyle ("10" Fill, "6" Fit ...).</param>
/// <param name="Tile">TileWallpaper.</param>
/// <param name="DesktopImages">Wallpapers of the individual virtual desktops (Windows 11).</param>
public sealed record WallpaperState(string? Image, string? Color, int? BackgroundType, string? Style, string? Tile,
                                      IReadOnlyList<string> DesktopImages);

/// <param name="Registered">Is the wallpaper in the user's registry afterwards?</param>
/// <param name="Displayed">Did Windows take it over for the running session?</param>
/// <param name="VirtualDesktops">This many virtual desktops had a wallpaper of their own - aligned.</param>
/// <param name="Theme">What happened to Windows' theme file (Custom.theme).</param>
/// <param name="ExplorerError">null: set through Explorer (IDesktopWallpaper); otherwise why not - then through SystemParametersInfo.</param>
public sealed record WallpaperApplied(bool Registered, bool Displayed, int VirtualDesktops, ThemeFileResult? Theme = null,
                                        string? ExplorerError = null);

/// <param name="FilePath">The current theme file, if known.</param>
/// <param name="Changed">Was it adjusted?</param>
/// <param name="Reason">Why not - null if it already matched or was adjusted.</param>
public sealed record ThemeFileResult(string? FilePath, bool Changed, string? Reason);

/// <summary>
/// Reads and sets a user's desktop wallpaper.
///
/// Why not simply SystemParametersInfo with SPIF_UPDATEINIFILE: it writes
/// to the PROCESS's HKEY_CURRENT_USER. The tool runs with admin rights - if
/// someone enters another account's credentials in the UAC dialog, that is
/// the other account's registry. The wallpaper then shows right away, but
/// is registered for the wrong user: after the next restart of Explorer or
/// Windows it is gone again (black or the old one).
///
/// So: write the registry values ourselves into the key of the signed-in
/// user (HKEY_USERS\&lt;SID&gt;) and call SystemParametersInfo only for the
/// running session - with SPIF_UPDATEINIFILE only if the tool runs as
/// exactly this user. Otherwise Windows' cache of the user's wallpaper
/// (TranscodedWallpaper) is discarded as well, so Windows reads the image
/// anew at the next sign-in instead of showing the old state.
///
/// By the way, an Explorer restart does NOT reload the wallpaper - it
/// belongs to the session (verified on Windows). What counts is what the
/// registry says at the next sign-in.
///
/// Windows 11 can also remember a wallpaper per virtual desktop and sets it
/// again when switching or signing in - that one is aligned as well.
/// </summary>
[SupportedOSPlatform("windows")]
public static class UserWallpaper
{
    public const string DesktopKey = @"Control Panel\Desktop";
    public const string ColorsKey = @"Control Panel\Colors";
    public const string WallpapersKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Wallpapers";
    public const string VirtualDesktopsKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops\Desktops";

    /// <summary>Does the tool run as the user with this SID? (null: unknown - then the process counts.)</summary>
    public static bool IsProcessUser(string? sid)
    {
        if (string.IsNullOrEmpty(sid)) return true;
        try
        {
            using var me = WindowsIdentity.GetCurrent();
            return string.Equals(me.User?.Value, sid, StringComparison.OrdinalIgnoreCase);
        }
        catch { return true; }
    }

    public static WallpaperState Read(RegistryKey root)
    {
        string? image = null, color = null, style = null, tiles = null;
        int? valueType = null;
        try
        {
            using var k = root.OpenSubKey(DesktopKey);
            image = k?.GetValue("WallPaper") as string;
            style = k?.GetValue("WallpaperStyle") as string;
            tiles = k?.GetValue("TileWallpaper") as string;
        }
        catch { /* stays empty */ }
        try
        {
            using var k = root.OpenSubKey(ColorsKey);
            color = k?.GetValue("Background") as string;
        }
        catch { /* then from the session */ }
        if (Wallpaper.ReadColor(color) is null)
        {
            try
            {
                var c = GetSysColor(COLOR_DESKTOP);
                color = Wallpaper.ColorText(((byte)(c & 0xFF), (byte)((c >> 8) & 0xFF), (byte)((c >> 16) & 0xFF)));
            }
            catch { /* stays empty */ }
        }
        try
        {
            using var k = root.OpenSubKey(WallpapersKey);
            if (k?.GetValue("BackgroundType") is int t) valueType = t;
        }
        catch { /* older Windows */ }
        return new WallpaperState(string.IsNullOrWhiteSpace(image) ? null : image, color, valueType, style, tiles,
                                    ReadDesktopImages(root));
    }

    /// <summary>
    /// An image as the wallpaper: register it permanently for the user and
    /// show it in the running session.
    /// </summary>
    /// <param name="isOwnUser">Does the tool run as the user who owns <paramref name="root"/>?</param>
    /// <param name="profile">The user's profile folder - for the user's cache.</param>
    public static WallpaperApplied SetImage(RegistryKey root, bool isOwnUser, string path, WallpaperSetting? e, string? profile = null)
    {
        int vd = WriteImage(root, path, e);
        if (!isOwnUser) DiscardCache(root, profile);
        // Like the Settings app, through Explorer (IDesktopWallpaper) - then it
        // remembers the change itself. Otherwise, or if that does not work:
        // SystemParametersInfo.
        var explorer = isOwnUser ? ViaExplorer(() => ExplorerApi.SetImage(path, e)) : Loc.Tr("Tool läuft unter einem anderen Konto", "the tool runs under another account");
        bool displayed = explorer is null || SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, path, Flags(isOwnUser));
        if (Wallpaper.ReadColor(e?.Color) is { } border) SessionColor(border);

        // With SPIF_UPDATEINIFILE, Windows writes the path once more itself -
        // what is there in the end is what counts.
        bool registered = IsRegistered(root, path);
        if (!registered)
        {
            WriteImage(root, path, e);
            registered = IsRegistered(root, path);
        }
        var file = AlignThemeFile(root, profile, t => ThemeFile.ForImage(t, path, e));
        return new WallpaperApplied(registered, displayed, vd, file, explorer);
    }

    /// <summary>
    /// Only the registry - the way Explorer reads it at its next start.
    /// </summary>
    /// <returns>How many virtual desktops had a wallpaper of their own.</returns>
    public static int WriteImage(RegistryKey root, string path, WallpaperSetting? e)
    {
        using (var k = root.CreateSubKey(DesktopKey))
        {
            if (!string.IsNullOrWhiteSpace(e?.Style)) k.SetValue("WallpaperStyle", e.Style);
            if (!string.IsNullOrWhiteSpace(e?.Tile)) k.SetValue("TileWallpaper", e.Tile);
            k.SetValue("WallPaper", path);
        }
        if (Wallpaper.ReadColor(e?.Color) is { } border)
        {
            try
            {
                using var c = root.CreateSubKey(ColorsKey);
                c.SetValue("Background", Wallpaper.ColorText(border));
            }
            catch { /* the edge color is a minor matter */ }
        }
        WriteKind(root, 0);
        return AlignDesktopImages(root, path);
    }

    /// <summary>A solid color as the wallpaper - like Settings > Personalization > Background.</summary>
    public static WallpaperApplied SetColor(RegistryKey root, bool isOwnUser, (byte R, byte G, byte B) color, string? profile = null)
    {
        int vd = WriteColor(root, color);
        if (!isOwnUser) DiscardCache(root, profile);
        // Like the Settings app, through Explorer (IDesktopWallpaper): on
        // Windows 11 it remembers the color itself and would otherwise write the
        // old one back at restart. Otherwise, or if that does not work: without
        // an image the desktop shows the session's color.
        var explorer = isOwnUser ? ViaExplorer(() => ExplorerApi.SetColor(color, turnOff: false)) : Loc.Tr("Tool läuft unter einem anderen Konto", "the tool runs under another account");
        if (explorer is not null) SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, "", Flags(isOwnUser));
        bool displayed = SessionColor(color);

        bool registered = IsColorRegistered(root, color);
        if (!registered)
        {
            WriteColor(root, color);
            registered = IsColorRegistered(root, color);
        }
        var file = AlignThemeFile(root, profile, t => ThemeFile.ForColor(t, color));
        return new WallpaperApplied(registered, displayed, vd, file, explorer);
    }

    /// <summary>null if the call through IDesktopWallpaper worked - otherwise the reason.</summary>
    private static string? ViaExplorer(Action work)
    {
        try { work(); return null; }
        catch (Exception ex) { return $"{ex.GetType().Name}: {ex.Message}"; }
    }

    /// <summary>
    /// Also records a change in the user's current theme file (CurrentTheme,
    /// usually ...\Themes\Custom.theme). At sign-in, Windows copies values from
    /// it back into the registry - without this step a solid color was the old
    /// one again after a restart. Only a file inside the user's profile is
    /// touched, never a Windows theme under C:\Windows.
    /// </summary>
    /// <param name="profile">The user's profile folder; null: the process's.</param>
    public static ThemeFileResult AlignThemeFile(RegistryKey root, string? profile, Func<string, string> adjust)
    {
        profile ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var p = profile.TrimEnd('\\', '/');
        string? path;
        try { path = ThemeFilePath(root, profile); }
        catch (Exception ex) { return new ThemeFileResult(null, false, ex.Message); }
        if (path is null) return new ThemeFileResult(null, false, Loc.Tr("kein aktuelles Design eingetragen", "no current theme registered"));
        if (!path.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase))
            return new ThemeFileResult(path, false, Loc.Tr("Windows-Design außerhalb des Profils - bleibt unverändert", "Windows theme outside the profile - left unchanged"));
        if (!System.IO.File.Exists(path)) return new ThemeFileResult(path, false, Loc.Tr("Datei fehlt", "file missing"));
        try
        {
            var (content, encoding) = ThemeFile.ReadFile(path);
            var fresh = adjust(content);
            if (fresh == content) return new ThemeFileResult(path, false, null);
            ThemeFile.WriteFile(path, fresh, encoding);
            return new ThemeFileResult(path, true, null);
        }
        catch (Exception ex) { return new ThemeFileResult(path, false, ex.Message); }
    }

    /// <summary>Only the registry: color, no image, kind "solid color".</summary>
    public static int WriteColor(RegistryKey root, (byte R, byte G, byte B) color)
    {
        using (var c = root.CreateSubKey(ColorsKey))
            c.SetValue("Background", Wallpaper.ColorText(color));
        using (var k = root.CreateSubKey(DesktopKey))
            k.SetValue("WallPaper", "");
        WriteKind(root, 1);
        return AlignDesktopImages(root, null);
    }

    /// <summary>
    /// Discards Windows' copy of the previous wallpaper - the file
    /// TranscodedWallpaper and the reference to it (TranscodedImageCache). At
    /// the next sign-in Windows then reads the wallpaper from the registry
    /// anew, as for a fresh profile. Only needed if the tool runs under another
    /// account: otherwise Windows renews the copy itself when setting it.
    /// </summary>
    public static void DiscardCache(RegistryKey root, string? profile)
    {
        try
        {
            using var k = root.OpenSubKey(DesktopKey, writable: true);
            k?.DeleteValue("TranscodedImageCache", throwOnMissingValue: false);
        }
        catch { /* then just the file */ }
        try
        {
            if (Wallpaper.Cache(profile) is { } file && System.IO.File.Exists(file))
                System.IO.File.Delete(file);
        }
        catch { /* locked - Windows compares the path anyway */ }
    }

    /// <summary>
    /// Does the desktop show what <paramref name="wanted"/> says? For this the
    /// desktop window itself is captured (even beneath other windows).
    /// Solid color: does the color dominate? Image: is the desktop not black?
    /// </summary>
    /// <returns>null if so or if it cannot be checked - otherwise what is wrong.</returns>
    public static string? Verify(WallpaperState wanted, Func<string, string, string> tr)
    {
        var image = DesktopScreenshot.CaptureDesktopWindow();
        if (image is null) return null;
        var (mostCommon, share) = DesktopScreenshot.MostCommonColor(image);
        // If the capture of the desktop window stays black, PrintWindow may be the
        // cause - then it only counts if the screen is mostly black as well.
        bool black = DesktopScreenshot.IsBlank(image);
        if (wanted.Image is null)
        {
            if (Wallpaper.ReadColor(wanted.Color) is not { } f) return null;
            if (DesktopScreenshot.ColorShare(image, f) >= 0.5) return null;
            if (black && !IsScreenBlack()) return null;
            return tr($"Der Desktop zeigt nicht die Farbe {Wallpaper.Hex(f)}, sondern meist {mostCommon} ({share:P0})",
                      $"The desktop does not show the color {Wallpaper.Hex(f)} but mostly {mostCommon} ({share:P0})");
        }
        return black && IsScreenBlack()
            ? tr($"Der Desktop ist schwarz statt des Bildes {wanted.Image}", $"The desktop is black instead of the image {wanted.Image}")
            : null;
    }

    /// <summary>Is the whole screen mostly black (not just the capture of the desktop window)?</summary>
    internal static bool IsScreenBlack()
    {
        try { return DesktopScreenshot.ColorShare(DesktopScreenshot.CaptureVirtualScreen().Bgra, (0, 0, 0), 10) >= 0.5; }
        catch { return false; }
    }

    /// <summary>What changed in the registry compared to <paramref name="wanted"/> - null if nothing.</summary>
    public static string? Difference(WallpaperState wanted, WallpaperState now, Func<string, string, string> tr)
    {
        if (!string.Equals(wanted.Image ?? "", now.Image ?? "", StringComparison.OrdinalIgnoreCase))
            return tr($"Windows hat das Bild geändert: {wanted.Image ?? "(keins)"} -> {now.Image ?? "(keins)"}",
                      $"Windows changed the image: {wanted.Image ?? "(none)"} -> {now.Image ?? "(none)"}");
        if (wanted.Image is null && Wallpaper.ReadColor(wanted.Color) != Wallpaper.ReadColor(now.Color))
            return tr($"Windows hat die Farbe geändert: {wanted.Color} -> {now.Color}", $"Windows changed the color: {wanted.Color} -> {now.Color}");
        if (wanted.BackgroundType is { } t && now.BackgroundType != t)
            return tr($"Windows hat die Art geändert: {t} -> {now.BackgroundType?.ToString() ?? "-"} (0 Bild, 1 Farbe, 2 Diashow, 3 Blickpunkt)",
                      $"Windows changed the type: {t} -> {now.BackgroundType?.ToString() ?? "-"} (0 image, 1 color, 2 slideshow, 3 Spotlight)");
        return null;
    }

    /// <summary>Set the state <paramref name="wanted"/> once more.</summary>
    public static WallpaperApplied Retry(RegistryKey root, bool isOwnUser, WallpaperState wanted, string? profile)
        => wanted.Image is { } b
            ? SetImage(root, isOwnUser, b, new WallpaperSetting { Style = wanted.Style, Tile = wanted.Tile }, profile)
            : SetColor(root, isOwnUser, Wallpaper.ReadColor(wanted.Color) ?? ((byte)0, (byte)0, (byte)0), profile);

    /// <summary>What can dictate or change the wallpaper from outside - policies, Spotlight, slideshow.</summary>
    /// <param name="withChange">Also name Spotlight and slideshow (Windows normally turns those off itself when the wallpaper is set).</param>
    public static List<string> Influences(RegistryKey root, bool withChange, Func<string, string, string> tr)
    {
        var l = new List<string>();
        try
        {
            using var k = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Policies\System");
            if (k?.GetValue("Wallpaper") is string w)
                l.Add(tr($"Eine Gruppenrichtlinie legt den Hintergrund fest: \"{w}\" - sie gewinnt bei jeder Anmeldung",
                         $"A group policy sets the background: \"{w}\" - it wins at every sign-in"));
        }
        catch { /* carry on */ }
        try
        {
            using var k = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Policies\ActiveDesktop");
            if (k?.GetValue("NoChangingWallPaper") is int n && n != 0)
                l.Add(tr("Eine Richtlinie verbietet das Ändern des Hintergrunds", "A policy prevents changing the background"));
        }
        catch { /* carry on */ }
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\PersonalizationCSP");
            if ((k?.GetValue("DesktopImagePath") ?? k?.GetValue("DesktopImageUrl")) is string p)
                l.Add(tr($"Die Geräteverwaltung (Intune/MDM) legt das Desktopbild fest: {p}", $"Device management (Intune/MDM) sets the desktop image: {p}"));
        }
        catch { /* carry on */ }
        if (!withChange) return l;
        try
        {
            using var k = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\DesktopSpotlight\Settings");
            if (k?.GetValue("EnabledState") is int e && e != 0)
                l.Add(tr("Windows-Blickpunkt für den Desktop ist noch eingeschaltet", "Windows Spotlight for the desktop is still on"));
        }
        catch { /* carry on */ }
        if (ExplorerApi.Slideshow() == true)
            l.Add(tr("Eine Diashow wechselt den Hintergrund", "A slideshow changes the background"));
        return l;
    }

    /// <summary>
    /// The user's current theme file (CurrentTheme), expanded -
    /// %LOCALAPPDATA% etc. relative to THE USER's profile, not the process's.
    /// null if none is registered.
    /// </summary>
    public static string? ThemeFilePath(RegistryKey root, string? profile)
    {
        string? path;
        using (var k = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes"))
            path = k?.GetValue("CurrentTheme") as string;
        if (string.IsNullOrWhiteSpace(path)) return null;
        var p = (profile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).TrimEnd('\\', '/');
        path = path.Replace("%LOCALAPPDATA%", p + @"\AppData\Local", StringComparison.OrdinalIgnoreCase)
                   .Replace("%APPDATA%", p + @"\AppData\Roaming", StringComparison.OrdinalIgnoreCase)
                   .Replace("%USERPROFILE%", p, StringComparison.OrdinalIgnoreCase);
        return Environment.ExpandEnvironmentVariables(path);
    }

    private static bool IsRegistered(RegistryKey root, string path)
        => string.Equals(Read(root).Image, path, StringComparison.OrdinalIgnoreCase);

    private static bool IsColorRegistered(RegistryKey root, (byte R, byte G, byte B) color)
    {
        var s = Read(root);
        return s.Image is null && Wallpaper.ReadColor(s.Color) == color;
    }

    private static uint Flags(bool isOwnUser)
        => isOwnUser ? SPIF_UPDATEINIFILE | SPIF_SENDCHANGE : SPIF_SENDCHANGE;

    /// <summary>
    /// BackgroundType, so Windows and the Settings app know the right kind:
    /// 0 image, 1 solid color. Also before applying a theme file: if it says
    /// "solid color", Windows takes only the color from the file, not the image
    /// (verified on Windows 11).
    /// </summary>
    public static void WriteStyle(RegistryKey root, int valueType) => WriteKind(root, valueType);

    private static void WriteKind(RegistryKey root, int valueType)
    {
        try
        {
            using var k = root.CreateSubKey(WallpapersKey);
            k.SetValue("BackgroundType", valueType, RegistryValueKind.DWord);
        }
        catch { /* older Windows */ }
    }

    /// <summary>The color of the running session - takes effect at once, but only until sign-out.</summary>
    private static bool SessionColor((byte R, byte G, byte B) color)
    {
        try { return SetSysColors(1, new[] { COLOR_DESKTOP }, new[] { Wallpaper.ColorRef(color) }); }
        catch { return false; }
    }

    private static List<string> ReadDesktopImages(RegistryKey root)
    {
        var images = new List<string>();
        try
        {
            using var k = root.OpenSubKey(VirtualDesktopsKey);
            if (k is null) return images;
            foreach (var name in k.GetSubKeyNames())
            {
                using var d = k.OpenSubKey(name);
                if (d?.GetValue("Wallpaper") is string b) images.Add(b);
            }
        }
        catch { /* no virtual desktops */ }
        return images;
    }

    /// <summary>
    /// Virtual desktops with a wallpaper of their own get the new one - for a
    /// solid color (image null) their own one is removed, so they show the
    /// general one.
    /// </summary>
    private static int AlignDesktopImages(RegistryKey root, string? image)
    {
        int n = 0;
        try
        {
            using var k = root.OpenSubKey(VirtualDesktopsKey, writable: true);
            if (k is null) return 0;
            foreach (var name in k.GetSubKeyNames())
            {
                try
                {
                    using var d = k.OpenSubKey(name, writable: true);
                    if (d?.GetValue("Wallpaper") is null) continue;
                    if (image is null) d.DeleteValue("Wallpaper", throwOnMissingValue: false);
                    else d.SetValue("Wallpaper", image);
                    n++;
                }
                catch { /* next one */ }
            }
        }
        catch { /* no virtual desktops */ }
        return n;
    }

    // ------------------------------------------------------------ IDesktopWallpaper

    /// <summary>
    /// The interface the Settings app uses to set the wallpaper as well
    /// (Explorer). Affects the running session and the user the tool runs as.
    /// </summary>
    public static class ExplorerApi
    {
        /// <summary>State according to Explorer, as text - for the log and the tests; null if not reachable.</summary>
        public static string? Snapshot()
        {
            try
            {
                return OnSta(dw =>
                {
                    string image;
                    try { image = dw.GetWallpaper(null) ?? ""; } catch (Exception ex) { image = $"({ex.GetType().Name})"; }
                    var c = dw.GetBackgroundColor();
                    var color = Wallpaper.Hex(((byte)(c & 0xFF), (byte)((c >> 8) & 0xFF), (byte)((c >> 16) & 0xFF)));
                    string status;
                    try { status = dw.GetStatus().ToString(System.Globalization.CultureInfo.InvariantCulture); } catch { status = "?"; }
                    return $"Image={(image.Length == 0 ? "-" : image)}, Color={color}, Position={dw.GetPosition()}, Status={status}, Monitors={dw.GetMonitorDevicePathCount()}";
                });
            }
            catch { return null; }
        }

        /// <summary>Is a slideshow running? null if not reachable.</summary>
        public static bool? Slideshow()
        {
            try { return OnSta(dw => (dw.GetStatus() & 2) != 0); }   // DSS_SLIDESHOW
            catch { return null; }
        }

        /// <summary>One image for all monitors, including fit mode.</summary>
        public static void SetImage(string path, WallpaperSetting? e)
            => OnSta(dw =>
            {
                if (Position(e) is { } pos) dw.SetPosition(pos);
                if (Wallpaper.ReadColor(e?.Color) is { } border) dw.SetBackgroundColor((uint)Wallpaper.ColorRef(border));
                dw.SetWallpaper(null, path);
                return true;
            });

        /// <summary>Solid color: set the color, clear the image (like the Settings app).</summary>
        public static void SetColor((byte R, byte G, byte B) color, bool turnOff)
            => OnSta(dw =>
            {
                dw.SetBackgroundColor((uint)Wallpaper.ColorRef(color));
                if (turnOff) dw.Enable(false);
                else dw.SetWallpaper(null, "");
                return true;
            });

        /// <summary>Turns the wallpaper image back on (after <see cref="SetColor"/> turned it off).</summary>
        public static void Enable() => OnSta(dw => { dw.Enable(true); return true; });

        /// <summary>WallpaperStyle/TileWallpaper -> DESKTOP_WALLPAPER_POSITION.</summary>
        public static int? Position(WallpaperSetting? e)
        {
            if (e?.Tile == "1") return 1;               // Tile
            return e?.Style switch
            {
                "0" => 0,   // Center
                "2" => 2,   // Stretch
                "6" => 3,   // Fit
                "10" => 4,  // Fill
                "22" => 5,  // Span across monitors
                _ => null,
            };
        }

        // The type comes from the COM registration, not from .NET: CoCreateInstance
        // creates the object, and trimming cannot remove anything from it.
        [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "COM class from CLSID - created by COM, not by .NET.")]
        private static T OnSta<T>(Func<IDesktopWallpaper, T> work)
        {
            T outcome = default!;
            Exception? error = null;
            var staThread = new Thread(() =>
            {
                object? obj = null;
                try
                {
                    var valueType = Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD"), throwOnError: true)!;
                    obj = Activator.CreateInstance(valueType);
                    outcome = work((IDesktopWallpaper)obj!);
                }
                catch (Exception ex) { error = ex; }
                finally
                {
                    if (obj is not null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
                }
            });
            staThread.SetApartmentState(ApartmentState.STA);
            staThread.IsBackground = true;
            staThread.Start();
            if (!staThread.Join(TimeSpan.FromSeconds(20))) throw new TimeoutException(Loc.Tr("IDesktopWallpaper antwortet nicht.", "IDesktopWallpaper does not respond."));
            if (error is not null) throw error;
            return outcome;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint index);
        uint GetMonitorDevicePathCount();
        void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out RECT rect);
        void SetBackgroundColor(uint color);
        uint GetBackgroundColor();
        void SetPosition(int position);
        int GetPosition();
        void SetSlideshow(IntPtr items);
        IntPtr GetSlideshow();
        void SetSlideshowOptions(int options, uint tick);
        void GetSlideshowOptions(out int options, out uint tick);
        void AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, int direction);
        int GetStatus();
        void Enable([MarshalAs(UnmanagedType.Bool)] bool enable);
    }

    private const uint SPI_SETDESKWALLPAPER = 0x0014;
    private const uint SPIF_UPDATEINIFILE = 0x01;
    private const uint SPIF_SENDCHANGE = 0x02;
    private const int COLOR_DESKTOP = 1;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint uAction, uint uParam, string? lpvParam, uint fuWinIni);

    [DllImport("user32.dll")]
    private static extern uint GetSysColor(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSysColors(int cElements, int[] lpaElements, int[] lpaRgbValues);
}
