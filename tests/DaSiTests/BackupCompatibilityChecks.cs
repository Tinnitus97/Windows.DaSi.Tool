using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DaSiTesting;
using WindowsDaSiTool.Services;

namespace DaSiTests;

/// <summary>
/// Backups written by earlier versions must stay restorable. The files under
/// tests/DaSiTests/fixtures/backup-1.2.8 were written by version 1.2.8, before the
/// code got English names. Each one is read with the current code and written again:
/// the values must match, and the file must come out character for character the same.
/// Since 1.3.5 Beta 4 some of them lie in folders of their own (the pinned programs
/// in Angeheftete-Programme) - their content stays the same.
/// </summary>
internal static partial class Program
{
    private static string FixtureBackup()
        => Path.Combine(Fakes.Repository(), "tests", "DaSiTests", "fixtures", "backup-1.2.8");

    private static void BackupCompatibilityCheck(string root)
    {
        Console.WriteLine("\n== Backup of 1.2.8: read and write back unchanged ==");
        var old = FixtureBackup();
        var fresh = Path.Combine(root, "kompatibel");
        Directory.CreateDirectory(fresh);
        bool SameContent(params string[] rel) => SameFile(rel, rel);
        bool SameFile(string[] before, string[] now)
        {
            var a = Path.Combine(old, Path.Combine(before));
            var n = Path.Combine(fresh, Path.Combine(now));
            // Line endings follow the platform (and git's checkout settings) - the content must match.
            static string Text(string f) => File.ReadAllText(f).Replace("\r\n", "\n");
            return File.Exists(a) && File.Exists(n) && Text(a) == Text(n);
        }
        var created = new DateTime(2026, 11, 20, 18, 45, 0);

        // Design.json: design settings and wallpaper in one file.
        var d = DesignSettings.Load(old);
        Check("Design.json of 1.2.8: header read", d is { Version: 2, Computer: "DESKTOP-ALT" } && d.Created == created);
        Check("Design.json of 1.2.8: values read",
            d is { Values.Count: 2 }
            && d.Values[0] is { Group: "Farben", Key: @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", Name: "AppsUseLightTheme", Kind: "DWord", Value: "0" }
            && d.Values[1] is { Group: "Mauszeiger", Name: "", Kind: "String", Value: "Windows-Standard (große Zeiger)" });
        Check("Design.json of 1.2.8: wallpaper read",
            d?.Wallpaper is { Kind: "Bild", Color: "0 99 177", Style: "10", Tile: "0", Image: "Strand.jpg", ImagePath: @"C:\Users\Anwender\Pictures\Strand.jpg", Profile: @"C:\Users\Anwender" });
        if (d is not null) DesignSettings.Save(fresh, d);
        Check("Design.json: written back character for character the same", SameContent(DesignSettings.FolderName, DesignSettings.FileName));

        // Hintergrundbild\Hintergrund.json: the wallpaper in the older format.
        var h = Wallpaper.Load(Path.Combine(old, "Hintergrundbild"));
        Check("Hintergrund.json of 1.2.8 read",
            h is { Kind: "Volltonfarbe", Color: "107 105 214", Style: "6", Tile: "0", Image: null, ImagePath: null, Profile: @"C:\Users\Anwender" }
            && Wallpaper.IsSolidColor(h));
        Directory.CreateDirectory(Path.Combine(fresh, "Hintergrundbild"));
        if (h is not null) Wallpaper.Save(Path.Combine(fresh, "Hintergrundbild"), h);
        Check("Hintergrund.json: written back character for character the same", SameContent("Hintergrundbild", WallpaperSetting.FileName));

        // Desktop-Symbole\Symbolpositionen.json: the icon positions.
        var s = DesktopIcons.Load(DesktopIcons.FilePath(old));
        Check("Symbolpositionen.json of 1.2.8: header read",
            s is { Version: 1, Computer: "DESKTOP-ALT", User: "Anwender", Width: 1920, Height: 1080, AutoArrange: false, SnapToGrid: true } && s.Created == created);
        Check("Symbolpositionen.json of 1.2.8: icons read",
            s is { Icons.Count: 2 }
            && s.Icons[0] == new DesktopIcon("Präsentation.pptx", "Präsentation", 100, 200)
            && s.Icons[1] == new DesktopIcon("::{645FF040-5081-101B-9F08-00AA002F954E}", "Papierkorb", 10, 10));
        if (s is not null) DesktopIcons.Save(Path.Combine(fresh, DesktopIcons.FolderName), s);
        Check("Symbolpositionen.json: written back character for character the same", SameContent(DesktopIcons.FolderName, DesktopIcons.FileName));
        Check("Symbolpositionen.json: availability detects the backup", AppCatalog.HasDesktopIcons(old));

        // Desktop-Symbole\Taskleiste\Taskleiste.json: the pinned taskbar icons.
        var t = Taskbar.Load(old);
        Check("Taskleiste.json of 1.2.8 read",
            t is { Version: 1, Computer: "DESKTOP-ALT", Shortcuts.Count: 2, Taskband.Count: 1 } && t.Created == created
            && t.Shortcuts.SequenceEqual(new[] { "Firefox.lnk", "Microsoft Edge.lnk" })
            && t.Taskband[0] is { Name: "Favorites", Kind: "Binary", Value: "AKQDAAA=" });
        if (t is not null) Taskbar.Save(fresh, t);
        Check("Taskleiste.json: written back character for character the same - into Angeheftete-Programme",
            SameFile(new[] { DesktopIcons.FolderName, Taskbar.FolderName, Taskbar.FileName }, new[] { BackupFolders.PinnedPrograms, Taskbar.FileName }));

        // Thunderbird-Extern\Postfaecher.json: mail folders outside the profile.
        var path = Path.Combine(old, BackupService.ThunderbirdExternalFolder, BackupService.ExternalMailFile);
        var p = File.Exists(path) ? BackupService.DeserializeExternalMail(File.ReadAllText(path)) : null;
        Check("Postfaecher.json of 1.2.8 read",
            p is { UserFolder: @"C:\Users\Anwender", Mailboxes.Count: 1 }
            && p.Mailboxes[0] is { Profile: @"Profiles\abcd1234.default-release", Server: "Archiv", Folder: @"D:\Mail\Archiv", BackupSubfolder: "1" });
        Directory.CreateDirectory(Path.Combine(fresh, BackupService.ThunderbirdExternalFolder));
        if (p is not null)
            File.WriteAllText(Path.Combine(fresh, BackupService.ThunderbirdExternalFolder, BackupService.ExternalMailFile), BackupService.SerializeExternalMail(p));
        Check("Postfaecher.json: written back character for character the same", SameContent(BackupService.ThunderbirdExternalFolder, BackupService.ExternalMailFile));
    }
}
