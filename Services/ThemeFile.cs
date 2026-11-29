using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace WindowsDaSiTool.Services;

/// <summary>
/// Windows' theme file (".theme", usually
/// %LOCALAPPDATA%\Microsoft\Windows\Themes\Custom.theme) - an INI file.
///
/// Why the tool touches it: at sign-in, Windows copies parts of it back into
/// the registry - on Windows 11 demonstrably the background color
/// ([Control Panel\Colors] Background). The Settings app therefore records
/// every change here as well. The tool used to write only the registry:
/// after the next restart the solid color was the old one again (black).
/// Now it records the wallpaper and the design settings here as well.
///
/// No dependencies, so it can be tested.
/// </summary>
public static class ThemeFile
{
    public const string ColorsSection = @"Control Panel\Colors";
    public const string DesktopSection = @"Control Panel\Desktop";
    public const string CursorsSection = @"Control Panel\Cursors";
    public const string VisualStylesSection = "VisualStyles";
    public const string SlideshowSection = "Slideshow";

    // ------------------------------------------------------------ Content

    /// <summary>
    /// Solid color: only record the color, no slideshow. The image stays - the
    /// Settings app does the same (whether image or color is shown is decided
    /// by BackgroundType in the registry). Windows 11 reads an empty
    /// "Wallpaper=" as "Windows Spotlight" when applying the theme.
    /// </summary>
    public static string ForColor(string content, (byte R, byte G, byte B) color)
        => RemoveSection(Set(content, ColorsSection, "Background", Wallpaper.ColorText(color)), SlideshowSection);

    /// <summary>Image: record path, fit mode and edge color, no slideshow.</summary>
    public static string ForImage(string content, string path, WallpaperSetting? e)
    {
        var t = Set(content, DesktopSection, "Wallpaper", path);
        if (!string.IsNullOrWhiteSpace(e?.Style)) t = Set(t, DesktopSection, "WallpaperStyle", e.Style);
        if (!string.IsNullOrWhiteSpace(e?.Tile)) t = Set(t, DesktopSection, "TileWallpaper", e.Tile);
        if (Wallpaper.ReadColor(e?.Color) is { } border) t = Set(t, ColorsSection, "Background", Wallpaper.ColorText(border));
        return RemoveSection(t, SlideshowSection);
    }

    /// <summary>
    /// The design settings that were set: light/dark, accent color,
    /// "automatic", mouse pointers. Only keys the file already has - what
    /// Windows does not keep there, it does not reset at sign-in either.
    /// </summary>
    public static string ForDesign(string content, IEnumerable<DesignEntry> values)
    {
        var t = content;
        foreach (var e in values)
        {
            var name = e.Name;
            if (e.Key.EndsWith(@"Themes\Personalize", StringComparison.OrdinalIgnoreCase) && e.Kind == "DWord")
            {
                var modeName = e.Value == "0" ? "Dark" : "Light";
                if (name == "SystemUsesLightTheme") t = OnlyIfPresent(t, VisualStylesSection, "SystemMode", modeName);
                else if (name == "AppsUseLightTheme") t = OnlyIfPresent(t, VisualStylesSection, "AppMode", modeName);
            }
            else if (e.Key.EndsWith(@"Windows\DWM", StringComparison.OrdinalIgnoreCase) && name == "ColorizationColor"
                     && int.TryParse(e.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var color))
            {
                t = OnlyIfPresent(t, VisualStylesSection, "ColorizationColor", "0X" + unchecked((uint)color).ToString("X8", CultureInfo.InvariantCulture));
            }
            else if (string.Equals(e.Key, @"Control Panel\Desktop", StringComparison.OrdinalIgnoreCase) && name == "AutoColorization")
            {
                t = OnlyIfPresent(t, VisualStylesSection, "AutoColorization", e.Value);
            }
            else if (string.Equals(e.Key, @"Control Panel\Cursors", StringComparison.OrdinalIgnoreCase)
                     && e.Kind is "String" or "ExpandString")
            {
                // The unnamed value (scheme name) is called "DefaultValue" in the file.
                t = OnlyIfPresent(t, CursorsSection, name.Length == 0 ? "DefaultValue" : name, e.Value);
            }
        }
        return t;
    }

    /// <summary>If the file has no (usable) image for a solid color, this one - like the Settings app.</summary>
    public const string FallbackImage = @"%SystemRoot%\web\wallpaper\Windows\img0.jpg";

    /// <summary>
    /// The theme file Windows should apply on restore: the user's current one
    /// as a template, with the wallpaper and design settings from the backup.
    ///
    /// For a solid color an image stays registered - that is how the Settings
    /// app does it: whether image or color is shown is decided by BackgroundType
    /// in the registry, and the tool switches it afterwards. Windows 11 reads an
    /// empty "Wallpaper=" or a Spotlight image as "Spotlight" when applying the
    /// theme (verified on Windows 11 25H2).
    /// </summary>
    public static string ForRestore(string template, string displayName, (byte R, byte G, byte B)? color,
                                               string? image, WallpaperSetting? e, IEnumerable<DesignEntry> values)
    {
        var t = ForApplying(template, displayName);
        if (color is { } f)
        {
            t = ForColor(t, f);
            var b = Read(t, DesktopSection, "Wallpaper");
            if (string.IsNullOrWhiteSpace(b) || b.Contains("DesktopSpotlight", StringComparison.OrdinalIgnoreCase))
                t = Set(t, DesktopSection, "Wallpaper", FallbackImage);
        }
        else if (image is not null)
        {
            t = ForImage(t, image, e);
        }
        return ForDesign(t, values);
    }

    /// <summary>
    /// Turns the current theme file into one of our own for Windows to apply:
    /// its own display name, without the template's ID (ThemeId) - otherwise
    /// Windows would consider it the same theme.
    /// </summary>
    public static string ForApplying(string template, string displayName)
    {
        var t = Set(template, "Theme", "DisplayName", displayName);
        return RemoveKey(t, "Theme", "ThemeId");
    }

    // ------------------------------------------------------------ INI

    /// <summary>Value of a key - null if the section or the key does not exist.</summary>
    public static string? Read(string content, string section, string key)
    {
        var (lines, _, _) = SplitLines(content);
        var (from, to) = Section(lines, section);
        if (from < 0) return null;
        int i = Line(lines, from, to, key);
        return i < 0 ? null : lines[i][(lines[i].IndexOf('=') + 1)..].Trim();
    }

    /// <summary>Sets a key - creates it (and the section) if needed.</summary>
    public static string Set(string content, string section, string key, string regValue)
    {
        var (lines, lineBreak, trailingBreak) = SplitLines(content);
        var (from, to) = Section(lines, section);
        if (from < 0)
        {
            while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
            if (lines.Count > 0) lines.Add("");
            lines.Add($"[{section}]");
            lines.Add($"{key}={regValue}");
            return JoinLines(lines, lineBreak, true);
        }
        int i = Line(lines, from, to, key);
        if (i >= 0)
        {
            lines[i] = $"{KeyAsBefore(lines[i])}={regValue}";
        }
        else
        {
            // After the last non-empty line of the section.
            int pos = to;
            while (pos > from + 1 && lines[pos - 1].Trim().Length == 0) pos--;
            lines.Insert(pos, $"{key}={regValue}");
        }
        return JoinLines(lines, lineBreak, trailingBreak);

        static string KeyAsBefore(string line) => line[..line.IndexOf('=')].Trim();
    }

    /// <summary>Sets a key only if it already exists.</summary>
    public static string OnlyIfPresent(string content, string section, string key, string regValue)
        => Read(content, section, key) is null ? content : Set(content, section, key, regValue);

    /// <summary>Removes a key if it exists.</summary>
    public static string RemoveKey(string content, string section, string key)
    {
        var (lines, lineBreak, trailingBreak) = SplitLines(content);
        var (from, to) = Section(lines, section);
        if (from < 0) return content;
        int i = Line(lines, from, to, key);
        if (i < 0) return content;
        lines.RemoveAt(i);
        return JoinLines(lines, lineBreak, trailingBreak);
    }

    /// <summary>Removes a whole section including its header line.</summary>
    public static string RemoveSection(string content, string section)
    {
        var (lines, lineBreak, trailingBreak) = SplitLines(content);
        var (from, to) = Section(lines, section);
        if (from < 0) return content;
        lines.RemoveRange(from, to - from);
        return JoinLines(lines, lineBreak, trailingBreak);
    }

    private static (List<string> Lines, string LineBreak, bool TrailingBreak) SplitLines(string content)
    {
        var lineBreak = content.Contains("\r\n") ? "\r\n" : "\n";
        bool endsWithBreak = content.EndsWith('\n');
        var lines = content.Replace("\r\n", "\n").Split('\n').ToList();
        if (endsWithBreak) lines.RemoveAt(lines.Count - 1);
        return (lines, lineBreak, endsWithBreak);
    }

    private static string JoinLines(List<string> lines, string lineBreak, bool trailingBreak)
        => string.Join(lineBreak, lines) + (trailingBreak ? lineBreak : "");

    /// <summary>[from, to): header line up to the next section; (-1, -1) if the section does not exist.</summary>
    private static (int From, int To) Section(List<string> lines, string section)
    {
        int from = lines.FindIndex(z => string.Equals(z.Trim(), $"[{section}]", StringComparison.OrdinalIgnoreCase));
        if (from < 0) return (-1, -1);
        int to = from + 1;
        while (to < lines.Count && !lines[to].TrimStart().StartsWith('[')) to++;
        return (from, to);
    }

    private static int Line(List<string> lines, int from, int to, string key)
    {
        for (int i = from + 1; i < to; i++)
        {
            int same = lines[i].IndexOf('=');
            if (same > 0 && string.Equals(lines[i][..same].Trim(), key, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    // ------------------------------------------------------------ File

    /// <summary>
    /// Reads the file together with its encoding: Windows usually writes theme
    /// files as UTF-16 with BOM, older or hand-made ones also as ANSI.
    /// </summary>
    public static (string Content, Encoding Encoding) ReadFile(string path)
    {
        var bytes = File.ReadAllBytes(path);
        Encoding encoding;
        int bom;
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) { encoding = new UnicodeEncoding(false, true); bom = 2; }
        else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) { encoding = new UnicodeEncoding(true, true); bom = 2; }
        else if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) { encoding = new UTF8Encoding(true); bom = 3; }
        else { encoding = bytes.All(b => b < 0x80) ? Encoding.ASCII : Ansi(); bom = 0; }
        return (encoding.GetString(bytes, bom, bytes.Length - bom), encoding);
    }

    /// <summary>
    /// Writes back in the same encoding - through a temporary file, so an abort
    /// never leaves half a theme file. If a new value does not fit into ASCII,
    /// it becomes UTF-16 with BOM (Windows reads that as well).
    /// </summary>
    public static void WriteFile(string path, string content, Encoding encoding)
    {
        if (encoding is ASCIIEncoding && content.Any(c => c >= 0x80)) encoding = new UnicodeEncoding(false, true);
        var interimFolder = path + ".dasi-neu";
        using (var f = File.Create(interimFolder))
        {
            var bom = encoding.GetPreamble();
            f.Write(bom, 0, bom.Length);
            var data = encoding.GetBytes(content);
            f.Write(data, 0, data.Length);
        }
        File.Move(interimFolder, path, overwrite: true);
    }

    private static Encoding Ansi()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage);
        }
        catch { return Encoding.Latin1; }
    }
}
