namespace WindowsDaSiTool.Services;

/// <summary>
/// Names in a backup that stay German - for good.
///
/// Every backup made so far contains exactly these folders and files, and
/// every version of the tool looks for them by these names. Translated, an
/// older backup could no longer be restored, and an older version of the tool
/// would not find a new backup. So they are the one place where German names
/// stand in the code on their own; everything else is English, and every text
/// the user sees comes in both languages through <see cref="Loc.Tr"/>.
///
/// Further fixed names live with the code that owns them, e.g.
/// <see cref="DesignSettings.FolderName"/>, <see cref="DesktopIcons.FolderName"/>
/// or <see cref="AppEntry.BackupFolder"/>.
/// </summary>
public static class BackupFolders
{
    /// <summary>The user profile.</summary>
    public const string Profile = "Benutzerprofil";

    /// <summary>The exported WiFi profiles (XML files of netsh).</summary>
    public const string Wifi = "WLAN-Profile";

    /// <summary>Printers and drivers.</summary>
    public const string Printers = "Drucker";

    /// <summary>The export file of PrintBrm in <see cref="Printers"/>.</summary>
    public const string PrinterExport = "Drucker.printerExport";

    /// <summary>The wallpaper of backups up to version 1.2.6 - since then it is part of Design.</summary>
    public const string LegacyWallpaper = "Hintergrundbild";

    /// <summary>The image's original path in <see cref="LegacyWallpaper"/>.</summary>
    public const string LegacyWallpaperPathFile = "Hintergrundbild-Pfad.txt";

    /// <summary>
    /// The backed-up profile in <see cref="LegacyWallpaper"/>, so the path can be
    /// carried over into a DIFFERENT profile. A file of its own, so even older
    /// versions could still read the path file.
    /// </summary>
    public const string LegacyWallpaperProfileFile = "Hintergrundbild-Profil.txt";

    /// <summary>
    /// File name (without extension) of a wallpaper image that has no name of
    /// its own in the backup, such as the one from Windows' cache. German like
    /// the folders around it; a restore finds it by the name in Design.json.
    /// </summary>
    public const string WallpaperImage = "Hintergrundbild";

    // ---- Since 1.3.5 Beta 4: every part of Design & Desktop in a folder of its own ----
    //
    // Design\Hintergrund, Design\Farben ... (the other design folders are named
    // after their group, DesignGroups), Schriftarten, Desktop-Symbole-Alle and
    // Angeheftete-Programme. Older backups (Design\Design.json, Design\Schriftarten,
    // Desktop-Symbole\Taskleiste, Desktop-Symbole\Public) are still read.

    /// <summary>The wallpaper, below <see cref="DesignSettings.FolderName"/>: Design\Hintergrund.</summary>
    public const string Wallpaper = "Hintergrund";

    /// <summary>The self-installed fonts - a folder of its own, not below Design.</summary>
    public const string Fonts = "Schriftarten";

    /// <summary>The shortcuts of the shared desktops Public and Default (option "Desktop-Symbole-Alle").</summary>
    public const string SharedDesktops = "Desktop-Symbole-Alle";

    /// <summary>The programs pinned to the taskbar.</summary>
    public const string PinnedPrograms = "Angeheftete-Programme";

    /// <summary>Start of the log file of a backup run: Sicherung-Protokoll_&lt;computer&gt;_&lt;date&gt;.txt.</summary>
    public const string BackupReportPrefix = "Sicherung-Protokoll_";

    /// <summary>Start of the log file of a restore run.</summary>
    public const string RestoreReportPrefix = "Wiederherstellung-Protokoll_";
}
