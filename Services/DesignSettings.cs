using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindowsDaSiTool.Services;

/// <summary>
/// The groups of the design values. German on purpose: they are stored in
/// Design.json ("Gruppe") and read from there by every version - 1.3.0, for
/// instance, recognizes the mouse pointers by "Mauszeiger". For the log,
/// <see cref="Label"/> gives each group's name in the current language.
/// </summary>
public static class DesignGroups
{
    public const string Colors = "Farben";
    public const string Accent = "Akzentfarbe";
    public const string Pointer = "Mauszeiger";
    public const string Taskbar = "Taskleiste";
    public const string Start = "Start";
    public const string FolderOptions = "Ordneroptionen";

    /// <summary>The group's name for the log in the current language; an unknown group as it is.</summary>
    public static string Label(string group, Func<string, string, string> tr) => group switch
    {
        Colors => tr(Colors, "colors"),
        Accent => tr(Accent, "accent color"),
        Pointer => tr(Pointer, "mouse pointer"),
        Taskbar => tr(Taskbar, "taskbar"),
        Start => tr(Start, "Start"),
        FolderOptions => tr(FolderOptions, "folder options"),
        _ => group,
    };
}

/// <summary>A value from the user's registry (HKEY_CURRENT_USER).</summary>
/// <param name="Group">One of <see cref="DesignGroups"/> - stored in Design.json as "Gruppe".</param>
/// <param name="Key">Path under HKEY_CURRENT_USER.</param>
/// <param name="Name">Name of the value; "" is the default value.</param>
public sealed record DesignValue(string Group, string Key, string Name);

/// <summary>A backed-up value.</summary>
/// <remarks>
/// The JSON names are the German names of version 1.2.8 and older - backups
/// written by any version stay readable, and older versions read new ones.
/// </remarks>
public sealed class DesignEntry
{
    [JsonPropertyName("Gruppe")] public string Group { get; set; } = "";
    [JsonPropertyName("Schluessel")] public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>"DWord", "String", "ExpandString" or "Binary".</summary>
    [JsonPropertyName("Typ")] public string Kind { get; set; } = "";
    /// <summary>DWord as a number, text as is, binary as Base64.</summary>
    [JsonPropertyName("Wert")] public string Value { get; set; } = "";
}

/// <summary>The file Design\Design.json - wallpaper and settings in one.</summary>
/// <remarks>
/// The JSON names are the German names of version 1.2.8 and older - backups
/// written by any version stay readable, and older versions read new ones.
/// </remarks>
public sealed class DesignBackup
{
    public int Version { get; set; } = 2;
    [JsonPropertyName("Rechner")] public string Computer { get; set; } = "";
    [JsonPropertyName("Erstellt")] public DateTime Created { get; set; }
    /// <summary>Image or solid color; null if there was nothing fixed to back up (slideshow).</summary>
    [JsonPropertyName("Hintergrund")] public WallpaperSetting? Wallpaper { get; set; }
    [JsonPropertyName("Werte")] public List<DesignEntry> Values { get; set; } = new();

    /// <summary>
    /// "Automatically hide the taskbar". Not a plain value: Windows keeps it as
    /// one bit in a binary value together with the taskbar's position and size
    /// on this screen - see <see cref="DesignSettings.AutoHideOf"/>. null:
    /// unknown (older backup). Not written when null, so files of older
    /// versions stay character for character the same.
    /// </summary>
    [JsonPropertyName("TaskleisteAutomatischAusblenden")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? TaskbarAutoHide { get; set; }

    /// <summary>
    /// Fonts the user installed (not those of Windows) - the files lie in
    /// Design\Schriftarten. null in older backups.
    /// </summary>
    [JsonPropertyName("Schriftarten")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<FontEntry>? Fonts { get; set; }
}

/// <summary>An installed font: its name in the registry and its file in Design\Schriftarten.</summary>
public sealed class FontEntry
{
    /// <summary>As Windows lists it, e.g. "Roboto Regular (TrueType)".</summary>
    public string Name { get; set; } = "";
    [JsonPropertyName("Datei")] public string File { get; set; } = "";
}

/// <summary>
/// Windows' design settings (Personalization) - what belongs to it besides
/// the wallpaper: light/dark for Windows and apps, transparency, accent
/// color, mouse pointers, taskbar, Start and the folder options of Explorer.
///
/// These are values in HKEY_CURRENT_USER. A fixed list is backed up - not
/// the whole key: next to them live interim states and machine-bound values
/// (screen positions, IDs) that do harm on another computer. Values that
/// Windows protects by now (such as the Widgets button) are deliberately
/// missing.
///
/// No dependencies: reading and writing the registry are passed in, so
/// everything can be tested without Windows.
/// </summary>
public static class DesignSettings
{
    public const string FolderName = "Design";
    public const string FileName = "Design.json";

    /// <summary>
    /// The file's name in an interim version - back then only the settings;
    /// the wallpaper was kept separately in "Hintergrundbild". Still read on
    /// restore.
    /// </summary>
    public const string LegacyFileName = "Design-Einstellungen.json";

    private const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string Accent = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent";
    private const string Dwm = @"Software\Microsoft\Windows\DWM";
    private const string Explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer";
    private const string Advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string Search = @"Software\Microsoft\Windows\CurrentVersion\Search";
    private const string Cursors = @"Control Panel\Cursors";

    /// <summary>The mouse pointers of a scheme - each value is the path of a .cur/.ani file.</summary>
    private static readonly string[] CursorNames =
    {
        "Arrow", "Help", "AppStarting", "Wait", "Crosshair", "IBeam", "NWPen", "No", "SizeNS",
        "SizeWE", "SizeNWSE", "SizeNESW", "SizeAll", "UpArrow", "Hand", "Pin", "Person",
    };

    /// <summary>What is backed up.</summary>
    public static readonly IReadOnlyList<DesignValue> Catalog = BuildCatalog();

    private static List<DesignValue> BuildCatalog()
    {
        var k = new List<DesignValue>
        {
            // Settings > Personalization > Colors
            new(DesignGroups.Colors, Personalize, "SystemUsesLightTheme"),
            new(DesignGroups.Colors, Personalize, "AppsUseLightTheme"),
            new(DesignGroups.Colors, Personalize, "EnableTransparency"),
            new(DesignGroups.Colors, Personalize, "ColorPrevalence"),
            // Accent color - Start/taskbar and title bars
            new(DesignGroups.Accent, Accent, "AccentPalette"),
            new(DesignGroups.Accent, Accent, "AccentColorMenu"),
            new(DesignGroups.Accent, Accent, "StartColorMenu"),
            new(DesignGroups.Accent, Dwm, "AccentColor"),
            new(DesignGroups.Accent, Dwm, "AccentColorInactive"),
            new(DesignGroups.Accent, Dwm, "ColorizationColor"),
            new(DesignGroups.Accent, Dwm, "ColorizationAfterglow"),
            new(DesignGroups.Accent, Dwm, "ColorPrevalence"),
            new(DesignGroups.Accent, @"Control Panel\Desktop", "AutoColorization"),
            // Mouse pointers: scheme, size, the individual pointers
            new(DesignGroups.Pointer, Cursors, ""),
            new(DesignGroups.Pointer, Cursors, "Scheme Source"),
            new(DesignGroups.Pointer, Cursors, "CursorBaseSize"),
        };
        k.AddRange(CursorNames.Select(z => new DesignValue(DesignGroups.Pointer, Cursors, z)));
        k.AddRange(new DesignValue[]
        {
            // Settings > Personalization > Taskbar
            new(DesignGroups.Taskbar, Advanced, "TaskbarAl"),
            new(DesignGroups.Taskbar, Advanced, "ShowTaskViewButton"),
            new(DesignGroups.Taskbar, Advanced, "TaskbarGlomLevel"),
            new(DesignGroups.Taskbar, Advanced, "TaskbarSmallIcons"),
            new(DesignGroups.Taskbar, Advanced, "MMTaskbarEnabled"),
            new(DesignGroups.Taskbar, Advanced, "MMTaskbarMode"),
            new(DesignGroups.Taskbar, Advanced, "MMTaskbarGlomLevel"),
            new(DesignGroups.Taskbar, Search, "SearchboxTaskbarMode"),
            new(DesignGroups.Taskbar, Advanced, "ShowCopilotButton"),
            new(DesignGroups.Taskbar, Advanced, "TaskbarBadges"),
            new(DesignGroups.Taskbar, Advanced, "TaskbarFlashing"),
            new(DesignGroups.Taskbar, Advanced, "TaskbarSd"),
            new(DesignGroups.Taskbar, Advanced, "ShowSecondsInSystemClock"),
            new(DesignGroups.Taskbar, Advanced + @"\TaskbarDeveloperSettings", "TaskbarEndTask"),
            new(DesignGroups.Taskbar, Explorer, "EnableAutoTray"),
            // Settings > Personalization > Start
            new(DesignGroups.Start, Advanced, "Start_Layout"),
            new(DesignGroups.Start, Advanced, "Start_TrackDocs"),
            new(DesignGroups.Start, Advanced, "Start_TrackProgs"),
            new(DesignGroups.Start, Advanced, "Start_IrisRecommendations"),
            // Explorer > Options (folder options): view and navigation. Not the
            // per-folder views ("Bags") - those are bound to this computer.
            new(DesignGroups.FolderOptions, Advanced, "Hidden"),
            new(DesignGroups.FolderOptions, Advanced, "HideFileExt"),
            new(DesignGroups.FolderOptions, Advanced, "ShowSuperHidden"),
            new(DesignGroups.FolderOptions, Advanced, "LaunchTo"),
            new(DesignGroups.FolderOptions, Advanced, "SeparateProcess"),
            new(DesignGroups.FolderOptions, Advanced, "PersistBrowsers"),
            new(DesignGroups.FolderOptions, Advanced, "NavPaneExpandToCurrentFolder"),
            new(DesignGroups.FolderOptions, Advanced, "NavPaneShowAllFolders"),
            new(DesignGroups.FolderOptions, Advanced, "AutoCheckSelect"),
            new(DesignGroups.FolderOptions, Advanced, "ShowInfoTip"),
            new(DesignGroups.FolderOptions, Advanced, "FolderContentsInfoTip"),
            new(DesignGroups.FolderOptions, Advanced, "ShowStatusBar"),
            new(DesignGroups.FolderOptions, Advanced, "ShowPreviewHandlers"),
            new(DesignGroups.FolderOptions, Advanced, "IconsOnly"),
            new(DesignGroups.FolderOptions, Advanced, "ShowCompColor"),
            new(DesignGroups.FolderOptions, Advanced, "ShowEncryptCompressedColor"),
            new(DesignGroups.FolderOptions, Advanced, "HideDrivesWithNoMedia"),
            new(DesignGroups.FolderOptions, Advanced, "HideMergeConflicts"),
            new(DesignGroups.FolderOptions, Advanced, "ShowSyncProviderNotifications"),
            new(DesignGroups.FolderOptions, Advanced, "SharingWizardOn"),
            new(DesignGroups.FolderOptions, Advanced, "DontPrettyPath"),
            new(DesignGroups.FolderOptions, Advanced, "UseCompactMode"),
            new(DesignGroups.FolderOptions, Explorer, "ShowFrequent"),
            new(DesignGroups.FolderOptions, Explorer, "ShowRecent"),
            new(DesignGroups.FolderOptions, Explorer, "ShowCloudFilesInQuickAccess"),
            new(DesignGroups.FolderOptions, Explorer, "ShowDriveLettersFirst"),
            new(DesignGroups.FolderOptions, Explorer + @"\CabinetState", "FullPath"),
        });
        return k;
    }

    /// <summary>
    /// Reads all values of the catalog. <paramref name="reader"/> returns
    /// (type, value) for a key and name, or null if the value does not exist.
    /// </summary>
    public static List<DesignEntry> ReadAll(Func<string, string, (string Kind, string Data)?> reader)
    {
        var result = new List<DesignEntry>();
        foreach (var w in Catalog)
        {
            (string Kind, string Data)? v;
            try { v = reader(w.Key, w.Name); } catch { v = null; }
            if (v is null) continue;
            result.Add(new DesignEntry { Group = w.Group, Key = w.Key, Name = w.Name, Kind = v.Value.Kind, Value = v.Value.Data });
        }
        return result;
    }

    /// <summary>
    /// A mouse pointer whose file does not exist here (a custom scheme from the
    /// old computer)? Then it is skipped - otherwise Windows would show no
    /// pointer at all in that place.
    /// </summary>
    /// <param name="filePresent">Does the file exist (after expanding %SystemRoot% etc.)?</param>
    public static bool PointerMissing(DesignEntry e, Func<string, bool> filePresent)
        => e.Group == DesignGroups.Pointer && CursorNames.Contains(e.Name) && e.Kind is "String" or "ExpandString"
           && e.Value.Trim().Length > 0 && !filePresent(e.Value.Trim());

    /// <summary>
    /// Short version for the log, e.g. "Windows dunkel, Apps dunkel,
    /// Transparenz an, Akzentfarbe #0063B1, Mauszeiger "Windows-Standard",
    /// Taskleiste zentriert" (in the UI language).
    /// </summary>
    public static string Summary(IReadOnlyList<DesignEntry> values, Func<string, string, string> tr)
    {
        int? Number(string key, string name)
        {
            var e = values.FirstOrDefault(x => x.Key == key && x.Name == name && x.Kind == "DWord");
            return e is not null && long.TryParse(e.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? unchecked((int)l) : null;
        }
        string LightDark(int v) => v == 0 ? tr("dunkel", "dark") : tr("hell", "light");
        string OnOff(int v) => v == 0 ? tr("aus", "off") : tr("an", "on");

        var parts = new List<string>();
        if (Number(Personalize, "SystemUsesLightTheme") is { } sys) parts.Add(tr($"Windows {LightDark(sys)}", $"Windows {LightDark(sys)}"));
        if (Number(Personalize, "AppsUseLightTheme") is { } apps) parts.Add(tr($"Apps {LightDark(apps)}", $"apps {LightDark(apps)}"));
        if (Number(Personalize, "EnableTransparency") is { } tr1) parts.Add(tr($"Transparenz {OnOff(tr1)}", $"transparency {OnOff(tr1)}"));
        if (Number(@"Control Panel\Desktop", "AutoColorization") == 1)
            parts.Add(tr("Akzentfarbe automatisch", "accent color automatic"));
        else if (Number(Dwm, "AccentColor") is { } accent)
            parts.Add(tr($"Akzentfarbe {AccentHex(accent)}", $"accent color {AccentHex(accent)}"));
        var schema = values.FirstOrDefault(x => x.Key == Cursors && x.Name == "")?.Value;
        if (!string.IsNullOrWhiteSpace(schema)) parts.Add(tr($"Mauszeiger \"{schema}\"", $"pointer \"{schema}\""));
        if (Number(Advanced, "TaskbarAl") is { } al) parts.Add(al == 0 ? tr("Taskleiste links", "taskbar left") : tr("Taskleiste zentriert", "taskbar centered"));
        if (Number(Advanced, "HideFileExt") is { } ext)
            parts.Add(ext == 0 ? tr("Dateiendungen sichtbar", "file extensions shown") : tr("Dateiendungen ausgeblendet", "file extensions hidden"));
        if (Number(Advanced, "Hidden") == 1) parts.Add(tr("versteckte Dateien sichtbar", "hidden files shown"));
        return string.Join(", ", parts);
    }

    /// <summary>Where Windows keeps the taskbar's state: position, size - and "hide automatically".</summary>
    public const string TaskbarStateKey = Explorer + @"\StuckRects3";
    public const string TaskbarStateName = "Settings";

    /// <summary>
    /// "Hide the taskbar automatically" from the binary value StuckRects3\Settings:
    /// bit 0 of byte 8. null if the value is too short to tell.
    ///
    /// Only this bit is carried over, never the whole value: it also holds the
    /// taskbar's position and size in pixels of the old screen.
    /// </summary>
    public static bool? AutoHideOf(byte[]? state)
        => state is { Length: > 8 } ? (state[8] & 0x01) != 0 : null;

    /// <summary>The value of this computer with only the auto-hide bit changed; null if it is too short.</summary>
    public static byte[]? WithAutoHide(byte[]? state, bool on)
    {
        if (state is not { Length: > 8 }) return null;
        var copy = (byte[])state.Clone();
        copy[8] = (byte)(on ? copy[8] | 0x01 : copy[8] & ~0x01);
        return copy;
    }

    /// <summary>DWM color 0xAABBGGRR -> "#RRGGBB".</summary>
    public static string AccentHex(int abgr)
        => $"#{abgr & 0xFF:X2}{(abgr >> 8) & 0xFF:X2}{(abgr >> 16) & 0xFF:X2}";

    /// <summary>Which groups occur - "Farben, Akzentfarbe, Mauszeiger ..." / "colors, accent color, mouse pointer ...".</summary>
    public static string Groups(IEnumerable<DesignEntry> values, Func<string, string, string> tr)
        => string.Join(", ", values.Select(w => w.Group).Distinct().Select(g => DesignGroups.Label(g, tr)));

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string FilePath(string backup) => Path.Combine(backup, FolderName, FileName);

    public static void Save(string backup, DesignBackup s)
    {
        Directory.CreateDirectory(Path.Combine(backup, FolderName));
        File.WriteAllText(FilePath(backup), JsonSerializer.Serialize(s, Json));
    }

    /// <summary>
    /// Design.json - or the interim version's file. null if there is no
    /// (readable) one or it is empty.
    /// </summary>
    public static DesignBackup? Load(string backup)
    {
        foreach (var name in new[] { FileName, LegacyFileName })
        {
            try
            {
                var d = Path.Combine(backup, FolderName, name);
                if (!File.Exists(d)) continue;
                var s = JsonSerializer.Deserialize<DesignBackup>(File.ReadAllText(d));
                if (s is not null && (s.Values.Count > 0 || s.Wallpaper is not null || s.Fonts is { Count: > 0 })) return s;
            }
            catch { /* next one */ }
        }
        return null;
    }

    /// <summary>Are there design settings in the backup?</summary>
    public static bool Exists(string backup) => Load(backup) is not null;

    /// <summary>
    /// Is there design in the backup beyond the fonts - wallpaper or settings?
    /// The fonts are a tile of their own (<see cref="HoldsFonts"/>).
    /// </summary>
    public static bool HoldsDesign(string backup)
        => Load(backup) is { } d && (d.Values.Count > 0 || d.Wallpaper is not null || d.TaskbarAutoHide is not null);

    /// <summary>Are there fonts in the backup?</summary>
    public static bool HoldsFonts(string backup) => Load(backup)?.Fonts is { Count: > 0 };
}
