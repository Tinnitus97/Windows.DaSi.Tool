using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DaSiTesting;
using WindowsDaSiTool.Services;

namespace DaSiTests;

/// <summary>
/// Backups written by earlier versions must stay restorable - and backups written
/// now must stay readable for earlier versions. The files under
/// tests/DaSiTests/fixtures/backup-1.2.8 were written by version 1.2.8, before the
/// code got English names. Each one is read with the current code and written again:
/// the values must match, and the file must come out character for character the same.
/// </summary>
internal static partial class Program
{
    private static string FixtureBackup()
        => Path.Combine(Fakes.Repository(), "tests", "DaSiTests", "fixtures", "backup-1.2.8");

    private static void BackupCompatibilityCheck(string root)
    {
        Console.WriteLine("\n== Sicherung von 1.2.8: lesen und gleich zurueckschreiben ==");
        var alt = FixtureBackup();
        var neu = Path.Combine(root, "kompatibel");
        Directory.CreateDirectory(neu);
        bool Gleich(params string[] rel)
        {
            var a = Path.Combine(alt, Path.Combine(rel));
            var n = Path.Combine(neu, Path.Combine(rel));
            // Line endings follow the platform (and git's checkout settings) - the content must match.
            static string Text(string f) => File.ReadAllText(f).Replace("\r\n", "\n");
            return File.Exists(a) && File.Exists(n) && Text(a) == Text(n);
        }
        var erstellt = new DateTime(2026, 11, 20, 18, 45, 0);

        // Design.json: design settings and wallpaper in one file.
        var d = DesignSettings.Load(alt);
        Check("Design.json von 1.2.8: Kopf gelesen", d is { Version: 2, Computer: "DESKTOP-ALT" } && d.Created == erstellt);
        Check("Design.json von 1.2.8: Werte gelesen",
            d is { Values.Count: 2 }
            && d.Values[0] is { Group: "Farben", Key: @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", Name: "AppsUseLightTheme", Kind: "DWord", Value: "0" }
            && d.Values[1] is { Group: "Mauszeiger", Name: "", Kind: "String", Value: "Windows-Standard (große Zeiger)" });
        Check("Design.json von 1.2.8: Hintergrund gelesen",
            d?.Wallpaper is { Kind: "Bild", Color: "0 99 177", Style: "10", Tile: "0", Image: "Strand.jpg", ImagePath: @"C:\Users\Anwender\Pictures\Strand.jpg", Profile: @"C:\Users\Anwender" });
        if (d is not null) DesignSettings.Save(neu, d);
        Check("Design.json: Zeichen fuer Zeichen gleich zurueckgeschrieben", Gleich(DesignSettings.FolderName, DesignSettings.FileName));

        // Hintergrundbild\Hintergrund.json: the wallpaper in the older format.
        var h = Wallpaper.Load(Path.Combine(alt, "Hintergrundbild"));
        Check("Hintergrund.json von 1.2.8 gelesen",
            h is { Kind: "Volltonfarbe", Color: "107 105 214", Style: "6", Tile: "0", Image: null, ImagePath: null, Profile: @"C:\Users\Anwender" }
            && Wallpaper.IsSolidColor(h));
        Directory.CreateDirectory(Path.Combine(neu, "Hintergrundbild"));
        if (h is not null) Wallpaper.Save(Path.Combine(neu, "Hintergrundbild"), h);
        Check("Hintergrund.json: Zeichen fuer Zeichen gleich zurueckgeschrieben", Gleich("Hintergrundbild", WallpaperSetting.FileName));

        // Desktop-Symbole\Symbolpositionen.json: the icon positions.
        var s = DesktopIcons.Load(DesktopIcons.FilePath(alt));
        Check("Symbolpositionen.json von 1.2.8: Kopf gelesen",
            s is { Version: 1, Computer: "DESKTOP-ALT", User: "Anwender", Width: 1920, Height: 1080, AutoArrange: false, SnapToGrid: true } && s.Created == erstellt);
        Check("Symbolpositionen.json von 1.2.8: Symbole gelesen",
            s is { Icons.Count: 2 }
            && s.Icons[0] == new DesktopIcon("Präsentation.pptx", "Präsentation", 100, 200)
            && s.Icons[1] == new DesktopIcon("::{645FF040-5081-101B-9F08-00AA002F954E}", "Papierkorb", 10, 10));
        if (s is not null) DesktopIcons.Save(Path.Combine(neu, DesktopIcons.FolderName), s);
        Check("Symbolpositionen.json: Zeichen fuer Zeichen gleich zurueckgeschrieben", Gleich(DesktopIcons.FolderName, DesktopIcons.FileName));
        Check("Symbolpositionen.json: Verfuegbarkeit erkennt die Sicherung", AppCatalog.HasDesktopIcons(alt));

        // Desktop-Symbole\Taskleiste\Taskleiste.json: the pinned taskbar icons.
        var t = Taskbar.Load(alt);
        Check("Taskleiste.json von 1.2.8 gelesen",
            t is { Version: 1, Computer: "DESKTOP-ALT", Shortcuts.Count: 2, Taskband.Count: 1 } && t.Created == erstellt
            && t.Shortcuts.SequenceEqual(new[] { "Firefox.lnk", "Microsoft Edge.lnk" })
            && t.Taskband[0] is { Name: "Favorites", Kind: "Binary", Value: "AKQDAAA=" });
        if (t is not null) Taskbar.Save(neu, t);
        Check("Taskleiste.json: Zeichen fuer Zeichen gleich zurueckgeschrieben", Gleich(DesktopIcons.FolderName, Taskbar.FolderName, Taskbar.FileName));

        // Thunderbird-Extern\Postfaecher.json: mail folders outside the profile.
        var pfad = Path.Combine(alt, BackupService.ThunderbirdExternalFolder, BackupService.ExternalMailFile);
        var p = File.Exists(pfad) ? BackupService.DeserializeExternalMail(File.ReadAllText(pfad)) : null;
        Check("Postfaecher.json von 1.2.8 gelesen",
            p is { UserFolder: @"C:\Users\Anwender", Mailboxes.Count: 1 }
            && p.Mailboxes[0] is { Profile: @"Profiles\abcd1234.default-release", Server: "Archiv", Folder: @"D:\Mail\Archiv", BackupSubfolder: "1" });
        Directory.CreateDirectory(Path.Combine(neu, BackupService.ThunderbirdExternalFolder));
        if (p is not null)
            File.WriteAllText(Path.Combine(neu, BackupService.ThunderbirdExternalFolder, BackupService.ExternalMailFile), BackupService.SerializeExternalMail(p));
        Check("Postfaecher.json: Zeichen fuer Zeichen gleich zurueckgeschrieben", Gleich(BackupService.ThunderbirdExternalFolder, BackupService.ExternalMailFile));
    }
}
