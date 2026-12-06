using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WindowsDaSiTool.Services;

/// <summary>
/// The fonts someone installed themselves - for the item "Design".
///
/// Windows lists its fonts in two places: for all users in
/// HKLM\...\Fonts (the files in C:\Windows\Fonts) and, since Windows 10 1809,
/// "only for me" in HKCU\...\Fonts (the files in
/// %LOCALAPPDATA%\Microsoft\Windows\Fonts). Fonts of the user's own are
/// always backed up. Of the machine-wide ones only those Windows did not
/// bring: the files of Windows (also of its language packs and optional
/// features) belong to TrustedInstaller, every font installed later belongs
/// to whoever installed it - the user or a program's setup. Windows itself
/// cannot tell those two apart.
///
/// On restore the fonts are installed for all users - this also works if the
/// tool runs under another account, and older programs that do not see
/// per-user fonts find them too.
/// </summary>
[SupportedOSPlatform("windows")]
public static class UserFonts
{
    /// <summary>The subfolder in Design.</summary>
    public const string FolderName = "Schriftarten";

    /// <summary>The same key below HKLM (for all users) and below the user's key (only for them).</summary>
    public const string RegistryKeyPath = @"Software\Microsoft\Windows NT\CurrentVersion\Fonts";

    /// <summary>NT SERVICE\TrustedInstaller - owner of all files Windows installs itself.</summary>
    public const string TrustedInstallerSid = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

    /// <summary>A font as listed in the registry.</summary>
    /// <param name="Name">The value's name, e.g. "Roboto Regular (TrueType)".</param>
    /// <param name="Path">The full path of the file.</param>
    /// <param name="ForUserOnly">Installed "only for me" (HKCU)?</param>
    public sealed record Font(string Name, string Path, bool ForUserOnly);

    /// <summary>C:\Windows\Fonts.</summary>
    public static string WindowsFontsFolder() => Environment.GetFolderPath(Environment.SpecialFolder.Fonts);

    /// <summary>The file of a registry value: a bare file name lies in the fonts folder of Windows, a full path stays as it is.</summary>
    internal static string FilePath(string data, string fontsFolder)
        => System.IO.Path.IsPathRooted(data) ? data : System.IO.Path.Combine(fontsFolder, data);

    /// <summary>
    /// Which fonts are backed up: the user's own all, the machine-wide ones
    /// only if Windows did not bring them; only files that exist and each
    /// file name once (the backup puts them all in one folder).
    /// </summary>
    internal static List<Font> Select(IEnumerable<Font> fonts, Func<string, bool> isWindowsFont, Func<string, bool> exists)
    {
        var chosen = new List<Font>();
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // The user's own first: if the same file name is installed twice, theirs wins.
        foreach (var f in fonts.OrderBy(f => f.ForUserOnly ? 0 : 1))
        {
            if (!exists(f.Path)) continue;
            if (!f.ForUserOnly && isWindowsFont(f.Path)) continue;
            if (!files.Add(System.IO.Path.GetFileName(f.Path))) continue;
            chosen.Add(f);
        }
        return chosen.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>All fonts in the registry: those of the user (below <paramref name="userRoot"/>) and those for all users.</summary>
    public static List<Font> Installed(RegistryKey userRoot)
    {
        var folder = WindowsFontsFolder();
        var fonts = new List<Font>();
        Read(userRoot, forUserOnly: true, folder, fonts);
        Read(Registry.LocalMachine, forUserOnly: false, folder, fonts);
        return fonts;
    }

    private static void Read(RegistryKey root, bool forUserOnly, string folder, List<Font> into)
    {
        using var k = root.OpenSubKey(RegistryKeyPath);
        if (k is null) return;
        foreach (var name in k.GetValueNames())
            if (k.GetValue(name) is string data && data.Trim().Length > 0)
                into.Add(new Font(name, FilePath(Environment.ExpandEnvironmentVariables(data.Trim()), folder), forUserOnly));
    }

    /// <summary>The fonts someone installed themselves (see the class).</summary>
    public static List<Font> OwnFonts(RegistryKey userRoot) => Select(Installed(userRoot), IsWindowsFont, File.Exists);

    /// <summary>
    /// Did Windows bring this font? Its files belong to TrustedInstaller. If
    /// the owner cannot be read: yes - better one font too few in the backup
    /// than all of Windows' fonts in it.
    /// </summary>
    public static bool IsWindowsFont(string path)
    {
        try
        {
            var owner = new FileInfo(path).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier));
            return owner is null || owner.Value == TrustedInstallerSid;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// The font families Microsoft Office installs for all users (the Western set of
    /// Office 2010 up to Microsoft 365). Windows cannot tell them from fonts someone
    /// installed - they do not belong to TrustedInstaller either. They come back with
    /// Office; on a computer without Office they would only be clutter (one test PC
    /// had 200 of them).
    /// </summary>
    private static readonly string[] OfficeFamilies =
    {
        "Agency FB", "Algerian", "Arial Narrow", "Arial Rounded MT Bold", "Baskerville Old Face", "Bauhaus 93", "Bell MT",
        "Berlin Sans FB", "Berlin Sans FB Demi", "Bernard MT Condensed", "Blackadder ITC", "Bodoni MT", "Bodoni MT Black",
        "Bodoni MT Condensed", "Bodoni MT Poster Compressed", "Book Antiqua", "Bookman Old Style", "Bookshelf Symbol 7",
        "Bradley Hand ITC", "Britannic Bold", "Broadway", "Brush Script MT", "Californian FB", "Calisto MT", "Castellar",
        "Centaur", "Century", "Century Gothic", "Century Schoolbook", "Chiller", "Colonna MT", "Cooper Black",
        "Copperplate Gothic Bold", "Copperplate Gothic Light", "Curlz MT", "Edwardian Script ITC", "Elephant", "Engravers MT",
        "Eras Bold ITC", "Eras Demi ITC", "Eras Light ITC", "Eras Medium ITC", "Felix Titling", "Footlight MT Light", "Forte",
        "Franklin Gothic Book", "Franklin Gothic Demi", "Franklin Gothic Demi Cond", "Franklin Gothic Heavy",
        "Franklin Gothic Medium Cond", "Freestyle Script", "French Script MT", "Garamond", "Gigi", "Gill Sans MT",
        "Gill Sans MT Condensed", "Gill Sans MT Ext Condensed Bold", "Gill Sans Ultra Bold", "Gill Sans Ultra Bold Condensed",
        "Gloucester MT Extra Condensed", "Goudy Old Style", "Goudy Stout", "Haettenschweiler", "Harlow Solid Italic",
        "Harrington", "High Tower Text", "Imprint MT Shadow", "Informal Roman", "Jokerman", "Juice ITC", "Kristen ITC",
        "Kunstler Script", "Lucida Bright", "Lucida Calligraphy", "Lucida Fax", "Lucida Handwriting", "Lucida Sans",
        "Lucida Sans Typewriter", "Magneto", "Maiandra GD", "Matura MT Script Capitals", "Mistral", "Modern No. 20",
        "Monotype Corsiva", "MS Outlook", "MS Reference Sans Serif", "MS Reference Specialty", "MT Extra", "Niagara Engraved",
        "Niagara Solid", "OCR A Extended", "Old English Text MT", "Onyx", "Palace Script MT", "Papyrus", "Parchment", "Perpetua",
        "Perpetua Titling MT", "Playbill", "Poor Richard", "Pristina", "Rage Italic", "Ravie", "Rockwell", "Rockwell Condensed",
        "Rockwell Extra Bold", "Script MT Bold", "Showcard Gothic", "Snap ITC", "Stencil", "Tempus Sans ITC", "Tw Cen MT",
        "Tw Cen MT Condensed", "Tw Cen MT Condensed Extra Bold", "Viner Hand ITC", "Vivaldi", "Vladimir Script", "Wide Latin",
        "Wingdings 2", "Wingdings 3",
    };

    /// <summary>Words a font's name adds to its family for the style - in the German and the English Windows.</summary>
    private static readonly HashSet<string> StyleWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "Fett", "Kursiv", "Standard", "Normal", "Halbfett", "Leicht", "Schmal", "Schräg",
        "Bold", "Italic", "Regular", "Roman", "Demi", "Demibold", "Semibold", "Light", "Medium", "Heavy", "Black",
        "Condensed", "Cond", "Compressed", "Extra", "Ext", "Ultra", "Oblique", "Book", "Poster",
    };

    /// <summary>
    /// One of the fonts Microsoft Office installs? Its name is an Office family,
    /// followed by nothing but style words: "Agency FB Fett", "Arial Narrow Bold
    /// Italic" - but not a font of the user's own like "Garamond Premier Pro".
    /// </summary>
    public static bool IsOfficeFont(string registryName)
    {
        var name = DisplayName(registryName);
        foreach (var family in OfficeFamilies)
        {
            if (name.Equals(family, StringComparison.OrdinalIgnoreCase)) return true;
            if (name.StartsWith(family + " ", StringComparison.OrdinalIgnoreCase)
                && name[(family.Length + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries).All(StyleWords.Contains))
                return true;
        }
        return false;
    }

    /// <summary>"Roboto Regular (TrueType)" -> "Roboto Regular" - for the log.</summary>
    public static string DisplayName(string name)
    {
        var shorter = Regex.Replace(name, @"\s*\((TrueType|OpenType|All res|VGA res)[^)]*\)\s*$", "", RegexOptions.IgnoreCase).Trim();
        return shorter.Length > 0 ? shorter : name;
    }

    /// <summary>The names for the log - at most <paramref name="max"/>, then how many more.</summary>
    public static string Names(IReadOnlyCollection<string> names, int max, Func<string, string, string> tr)
    {
        var shown = string.Join(", ", names.Take(max));
        return names.Count <= max ? shown : shown + tr($" und {names.Count - max} weitere", $" and {names.Count - max} more");
    }

    /// <summary>Where fonts are installed on restore.</summary>
    /// <param name="Folder">The folder the files go into.</param>
    /// <param name="Key">The registry key they are listed in.</param>
    /// <param name="Load">Load them into the running session right away (otherwise from the next start on).</param>
    public sealed record Target(string Folder, RegistryKey Key, bool Load) : IDisposable
    {
        public void Dispose() => Key.Dispose();
    }

    /// <summary>For all users: C:\Windows\Fonts and HKLM. Needs administrator rights.</summary>
    public static Target Machine()
        => new(WindowsFontsFolder(),
               Registry.LocalMachine.CreateSubKey(RegistryKeyPath, writable: true)
               ?? throw new InvalidOperationException(Loc.Tr("Der Schlüssel für Schriftarten lässt sich nicht öffnen.", "The fonts key cannot be opened.")),
               Load: true);

    public enum Outcome { Installed, Present, Failed }

    /// <summary>
    /// Installs one font: copies the file, lists it in the registry and loads
    /// it. A font that is already there - same name or same file - stays as it
    /// is: it may be newer than the one in the backup.
    /// </summary>
    public static (Outcome Outcome, string? Error) Install(string source, FontEntry font, Target target)
    {
        var file = System.IO.Path.GetFileName(font.File);
        var destination = System.IO.Path.Combine(target.Folder, file);
        if (target.Key.GetValue(font.Name) is not null || File.Exists(destination)) return (Outcome.Present, null);
        bool copied = false;
        try
        {
            File.Copy(source, destination);
            copied = true;
            // In the fonts folder of Windows the registry holds only the file name, elsewhere the full path.
            bool inWindowsFolder = string.Equals(System.IO.Path.GetFullPath(target.Folder).TrimEnd('\\'),
                                                 System.IO.Path.GetFullPath(WindowsFontsFolder()).TrimEnd('\\'),
                                                 StringComparison.OrdinalIgnoreCase);
            target.Key.SetValue(font.Name, inWindowsFolder ? file : destination, RegistryValueKind.String);
            if (target.Load) AddFontResourceW(destination);
            return (Outcome.Installed, null);
        }
        catch (Exception ex)
        {
            if (copied) try { File.Delete(destination); } catch { /* then it stays unused */ }
            return (Outcome.Failed, ex.Message);
        }
    }

    /// <summary>Removes a font from the running session again (the file stays) - for undoing an installation.</summary>
    public static bool Unload(string path) => RemoveFontResourceW(path);

    /// <summary>Tells the running programs that there are new fonts.</summary>
    public static void Announce()
        => SendMessageTimeoutW(HWND_BROADCAST, WM_FONTCHANGE, UIntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 2000, out _);

    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);
    private const uint WM_FONTCHANGE = 0x001D, SMTO_ABORTIFHUNG = 0x0002;

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern int AddFontResourceW(string lpFileName);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveFontResourceW(string lpFileName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, UIntPtr wParam, IntPtr lParam,
                                                     uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);
}
