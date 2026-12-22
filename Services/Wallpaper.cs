using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace WindowsDaSiTool.Services;

/// <summary>What is set as the desktop wallpaper.</summary>
public enum WallpaperKind
{
    /// <summary>An image (file).</summary>
    Image,
    /// <summary>A solid color, no image.</summary>
    SolidColor,
    /// <summary>Slideshow or Windows Spotlight - changing images, nothing fixed to back up.</summary>
    Changing,
    /// <summary>Neither image nor color readable.</summary>
    Unknown,
}

/// <summary>
/// The wallpaper settings stored next to the image: kind, color and fit
/// mode ("Fill", "Fit" ...). Kept as Hintergrund.json in the backup folder
/// "Hintergrundbild" (old format) or inside Design.json.
/// </summary>
/// <remarks>
/// The JSON names are the German names of version 1.2.8 and older - backups
/// written by any version stay readable, and older versions read new ones.
/// </remarks>
public sealed class WallpaperSetting
{
    public const string FileName = "Hintergrund.json";

    /// <summary>
    /// The values of "Art" - German on purpose: stored in every Design.json and
    /// Hintergrund.json, and every version reads them.
    /// </summary>
    public const string KindImage = "Bild", KindSolidColor = "Volltonfarbe";

    /// <summary><see cref="KindImage"/> or <see cref="KindSolidColor"/>.</summary>
    [JsonPropertyName("Art")] public string Kind { get; set; } = KindImage;

    /// <summary>The background color as in the registry: "R G B", e.g. "0 99 177".</summary>
    [JsonPropertyName("Farbe")] public string? Color { get; set; }

    /// <summary>Control Panel\Desktop\WallpaperStyle - 10 Fill, 6 Fit, 2 Stretch, 0 Center/Tile, 22 Span across monitors.</summary>
    [JsonPropertyName("Darstellung")] public string? Style { get; set; }

    /// <summary>Control Panel\Desktop\TileWallpaper - "1" for "Tile".</summary>
    [JsonPropertyName("Kacheln")] public string? Tile { get; set; }

    /// <summary>For an image: the file name in the backup (next to Design.json).</summary>
    [JsonPropertyName("Bild")] public string? Image { get; set; }

    /// <summary>For an image: where it was on the old computer.</summary>
    [JsonPropertyName("BildPfad")] public string? ImagePath { get; set; }

    /// <summary>The backed-up profile - so ImagePath can be carried over to another profile.</summary>
    [JsonPropertyName("Profil")] public string? Profile { get; set; }
}

/// <summary>
/// Desktop wallpaper: read and write the color, detect the kind. No
/// dependencies, so it can be tested - the registry and Windows calls live
/// in BackupService.
/// </summary>
public static class Wallpaper
{
    private static readonly Regex Rgb = new(@"^\s*(\d{1,3})\s+(\d{1,3})\s+(\d{1,3})\s*$", RegexOptions.CultureInvariant);

    /// <summary>"0 99 177" -> (0, 99, 177); anything else -> null.</summary>
    public static (byte R, byte G, byte B)? ReadColor(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = Rgb.Match(text);
        if (!m.Success) return null;
        int r = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        int g = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        int b = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        if (r > 255 || g > 255 || b > 255) return null;
        return ((byte)r, (byte)g, (byte)b);
    }

    /// <summary>(0, 99, 177) -> "0 99 177" - the way the registry stores it.</summary>
    public static string ColorText((byte R, byte G, byte B) f)
        => string.Create(CultureInfo.InvariantCulture, $"{f.R} {f.G} {f.B}");

    /// <summary>(0, 99, 177) -> "#0063B1".</summary>
    public static string Hex((byte R, byte G, byte B) f) => $"#{f.R:X2}{f.G:X2}{f.B:X2}";

    /// <summary>For SetSysColors: 0x00BBGGRR.</summary>
    public static int ColorRef((byte R, byte G, byte B) f) => f.R | (f.G << 8) | (f.B << 16);

    /// <summary>
    /// What is configured?
    ///
    /// Windows 10/11 writes BackgroundType (Explorer\Wallpapers) when the user
    /// switches under Settings > Personalization > Background: 0 image, 1 solid
    /// color, 2 slideshow, 3 Windows Spotlight. If the value is missing (older
    /// Windows version, never switched), the image path decides: empty means
    /// solid color.
    /// </summary>
    /// <param name="imagePath">Control Panel\Desktop\WallPaper.</param>
    /// <param name="imagePresent">Does the file exist?</param>
    /// <param name="backgroundType">BackgroundType, if set.</param>
    /// <param name="color">Control Panel\Colors\Background.</param>
    public static WallpaperKind Determine(string? imagePath, bool imagePresent, int? backgroundType, string? color)
    {
        switch (backgroundType)
        {
            case 1:
                return ReadColor(color) is null ? WallpaperKind.Unknown : WallpaperKind.SolidColor;
            case 2:
            case 3:
                // A slideshow is showing an image right now - it is backed up if it exists.
                return imagePresent ? WallpaperKind.Image : WallpaperKind.Changing;
        }
        if (!string.IsNullOrWhiteSpace(imagePath))
            return imagePresent ? WallpaperKind.Image : WallpaperKind.Unknown;
        return ReadColor(color) is null ? WallpaperKind.Unknown : WallpaperKind.SolidColor;
    }

    /// <summary>Windows' own copy of the wallpaper, relative to the profile.</summary>
    public const string TranscodedRel = @"AppData\Roaming\Microsoft\Windows\Themes\TranscodedWallpaper";

    /// <summary>The copy of the currently shown wallpaper in a profile.</summary>
    public static string? Cache(string? profile)
        => string.IsNullOrWhiteSpace(profile) ? null : AppCatalog.PathIn(profile, TranscodedRel);

    /// <summary>
    /// Is the image in Windows' cache - "TranscodedWallpaper" or "CachedFiles"
    /// under AppData\Roaming\Microsoft\Windows\Themes? Windows manages those
    /// files itself: registered as the wallpaper, they get overwritten or
    /// deleted the next time a wallpaper is set.
    /// </summary>
    public static bool IsWindowsCache(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var p = path.Replace('/', '\\');
        if (p.Contains(@"\Roaming\Microsoft\Windows\Themes\", StringComparison.OrdinalIgnoreCase)) return true;
        var name = FileName(p);
        return name.StartsWith("TranscodedWallpaper", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The file extension for the image type based on the first bytes - null if unknown.</summary>
    public static string? ImageExtension(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF) return ".jpg";
        if (header.Length >= 4 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47) return ".png";
        if (header.Length >= 4 && header[0] == 0x47 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x38) return ".gif";
        if (header.Length >= 12 && header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46
            && header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x42 && header[11] == 0x50) return ".webp";
        if (header.Length >= 2 && header[0] == 0x42 && header[1] == 0x4D) return ".bmp";
        return null;
    }

    /// <summary>
    /// The name the image is backed up under or placed into "Bilder" with: its
    /// own - but Windows' cache as "Hintergrundbild.jpg" (matching extension),
    /// and a file without an extension gets the one for its image type.
    /// </summary>
    public static string BackupName(string path, ReadOnlySpan<byte> header)
    {
        var extension = ImageExtension(header);
        if (IsWindowsCache(path)) return BackupFolders.WallpaperImage + (extension ?? ".jpg");
        var name = FileName(path.Replace('/', '\\'));
        if (name.Length == 0) return BackupFolders.WallpaperImage + (extension ?? ".jpg");
        return name.Contains('.') || extension is null ? name : name + extension;
    }

    private static string FileName(string windowsPath)
    {
        int i = windowsPath.LastIndexOf('\\');
        return i < 0 ? windowsPath : windowsPath[(i + 1)..];
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static void Save(string folder, WallpaperSetting e)
        => File.WriteAllText(Path.Combine(folder, WallpaperSetting.FileName), JsonSerializer.Serialize(e, Json));

    /// <summary>Reads Hintergrund.json - null if it does not exist (older backup) or is broken.</summary>
    public static WallpaperSetting? Load(string folder)
    {
        try
        {
            var file = Path.Combine(folder, WallpaperSetting.FileName);
            return File.Exists(file) ? JsonSerializer.Deserialize<WallpaperSetting>(File.ReadAllText(file)) : null;
        }
        catch { return null; }
    }

    /// <summary>true if the backup contains a solid color (and no image is meant).</summary>
    public static bool IsSolidColor(WallpaperSetting? e)
        => e is not null && string.Equals(e.Kind, WallpaperSetting.KindSolidColor, StringComparison.OrdinalIgnoreCase) && ReadColor(e.Color) is not null;
}
