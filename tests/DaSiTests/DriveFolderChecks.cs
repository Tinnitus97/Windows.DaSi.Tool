using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using WindowsDaSiTool.Services;

namespace DaSiTests;

/// <summary>
/// "Folders under C:\": the list (what Windows creates there stays hidden),
/// the availability of the item and - on Windows with real robocopy -
/// backup and restore on a fake drive in the temp folder.
/// </summary>
internal static partial class Program
{
    private static void DriveFoldersCheck(string root)
    {
        Console.WriteLine("\n== Folders under C:\\: list, Windows folders, availability ==");
        Check("Windows folders detected", DriveFolders.IsWindowsFolder("Windows") && DriveFolders.IsWindowsFolder("program files")
            && DriveFolders.IsWindowsFolder("Program Files (x86)") && DriveFolders.IsWindowsFolder("Users") && DriveFolders.IsWindowsFolder("ProgramData")
            && DriveFolders.IsWindowsFolder("$Recycle.Bin") && DriveFolders.IsWindowsFolder("$WinREAgent") && DriveFolders.IsWindowsFolder("System Volume Information")
            && DriveFolders.IsWindowsFolder("XboxGames") && DriveFolders.IsWindowsFolder("Windows10Upgrade"));
        Check("hidden system folder counts as a Windows folder", DriveFolders.IsWindowsFolder("Irgendwas", FileAttributes.Hidden | FileAttributes.System)
            && !DriveFolders.IsWindowsFolder("Irgendwas", FileAttributes.Hidden));
        Check("own folders are not Windows folders", !DriveFolders.IsWindowsFolder("Daten") && !DriveFolders.IsWindowsFolder("Scans")
            && !DriveFolders.IsWindowsFolder("Intel") && !DriveFolders.IsWindowsFolder("Windows-Daten"));
        Check("system drive with backslash", DriveFolders.DefaultRoot().EndsWith('\\') && DriveFolders.DefaultRoot().Length == 3, DriveFolders.DefaultRoot());

        // A fake drive: Windows folders, own folders, the backup itself.
        var c = Path.Combine(root, "laufwerk", "C");
        foreach (var n in new[] { "Windows", "Program Files", "Users", "$Recycle.Bin", "PerfLogs" }) Directory.CreateDirectory(Path.Combine(c, n));
        WriteFile(Path.Combine(c, "Daten", "Rechnungen", "2026.pdf"), new string('r', 1000));
        WriteFile(Path.Combine(c, "Daten", "liste.txt"), new string('l', 24));
        WriteFile(Path.Combine(c, "scans", "scan1.pdf"), new string('s', 500));
        Directory.CreateDirectory(Path.Combine(c, "Leer"));
        var ziel = Path.Combine(c, "DaSi", "DASI_PC_01_01_2026");
        Directory.CreateDirectory(ziel);
        var verknuepft = false;
        try { Directory.CreateSymbolicLink(Path.Combine(c, "Verknuepfung"), Path.Combine(c, "Daten")); verknuepft = true; } catch { }

        var liste = DriveFolders.ListFolders(c, ziel);
        var namen = liste.Select(e => e.Name).ToList();
        Check("list by name, without the folder of the backup", string.Join(",", namen.Where(n => !DriveFolders.IsWindowsFolder(n))) == "Daten,Leer,scans",
            string.Join(",", namen));
        Check("Windows folders marked in the list", liste.Where(e => e.Windows).Select(e => e.Name).OrderBy(n => n).SequenceEqual(new[] { "$Recycle.Bin", "PerfLogs", "Program Files", "Users", "Windows" }),
            string.Join(",", liste.Where(e => e.Windows).Select(e => e.Name)));
        Check("full path per entry", liste.First(e => e.Name == "Daten").Path == Path.Combine(c, "Daten"), liste.First(e => e.Name == "Daten").Path);
        if (verknuepft) Check("shortcut (junction/link) never in the list", !namen.Contains("Verknuepfung"), string.Join(",", namen));
        Check("target elsewhere: DaSi folder appears", DriveFolders.ListFolders(c, Path.Combine(root, "anderswo")).Any(e => e.Name == "DaSi")
            && DriveFolders.ListFolders(c, null).Any(e => e.Name == "DaSi"));
        Check("drive does not exist: empty list", DriveFolders.ListFolders(Path.Combine(root, "gibtsnicht"), null).Count == 0);

        Check("contains: the folder itself and inside it, not next to it", DriveFolders.Contains(Path.Combine(c, "DaSi"), ziel)
            && DriveFolders.Contains(ziel, ziel) && !DriveFolders.Contains(Path.Combine(c, "Da"), ziel) && !DriveFolders.Contains(Path.Combine(c, "Daten"), ziel));
        Check("contains: case does not matter", DriveFolders.Contains(Path.Combine(c, "dasi"), ziel.ToUpperInvariant()) || !OperatingSystem.IsWindows());
        Check("size: all files inside", DriveFolders.SizeOf(Path.Combine(c, "Daten")) == 1024 && DriveFolders.SizeOf(Path.Combine(c, "Leer")) == 0,
            DriveFolders.SizeOf(Path.Combine(c, "Daten")).ToString());
        using (var abbruch = new CancellationTokenSource())
        {
            abbruch.Cancel();
            Check("size: cancelled = -1", DriveFolders.SizeOf(Path.Combine(c, "Daten"), abbruch.Token) == -1);
        }
        Check("size: folder missing = 0", DriveFolders.SizeOf(Path.Combine(c, "Fehlt")) == 0);

        // In the backup.
        var sicherung = Path.Combine(root, "laufwerk", "Sicherung");
        Check("backup without C-Ordner: nothing", !DriveFolders.Exists(sicherung) && DriveFolders.InBackup(sicherung).Count == 0 && !DriveFolders.Exists(null));
        WriteFile(Path.Combine(sicherung, DriveFolders.BackupFolder, "Daten", "liste.txt"));
        Directory.CreateDirectory(Path.Combine(sicherung, DriveFolders.BackupFolder, "Program Files"));
        var gesichert = DriveFolders.InBackup(sicherung);
        Check("backup: folders inside, Windows folders marked", DriveFolders.Exists(sicherung) && gesichert.Count == 2
            && gesichert.Single(e => e.Name == "Program Files").Windows && !gesichert.Single(e => e.Name == "Daten").Windows);

        // Availability of the item.
        var vorher = DriveFolders.Root;
        try
        {
            DriveFolders.Root = c;
            Check("backup: drive present - tile enabled", AppCatalog.ForBackup(BackupItem.Drive, null) is null);
            DriveFolders.Root = Path.Combine(root, "gibtsnicht") + Path.DirectorySeparatorChar;
            Check("backup: drive missing - reason", AppCatalog.ForBackup(BackupItem.Drive, null)?.De.Contains("gibt es hier nicht") == true);
        }
        finally { DriveFolders.Root = vorher; }
        Check("restore: folders in the backup - enabled", AppCatalog.ForRestore(BackupItem.Drive, sicherung) is null);
        WriteFile(Path.Combine(root, "laufwerk", "NurWlan", "WLAN-Profile", "a.xml"));
        Check("restore: no folders in the backup - reason", AppCatalog.ForRestore(BackupItem.Drive, Path.Combine(root, "laufwerk", "NurWlan"))?.De.Contains("keine Ordner von") == true);
        Check("folders under C:\\ alone make a folder a backup", AppCatalog.IsBackup(sicherung));

        if (OperatingSystem.IsWindows()) DriveFoldersWithRobocopy(root, c, ziel);
    }

    /// <summary>Backup and restore with real robocopy.</summary>
    private static void DriveFoldersWithRobocopy(string root, string c, string zielInC)
    {
        Console.WriteLine("\n== Folders under C:\\: back up and restore (robocopy) ==");
        var abbruch = new CancellationTokenState();
        var runner = new ProcessRunner(abbruch);
        var log = new CapturedLog();
        var sicherung = Path.Combine(root, "laufwerk", "Lauf");
        var d = new BackupService(runner, abbruch, log.Write) { SourcePath = root, BackupPath = sicherung };

        d.BackupDriveFolders(new List<string>()).Wait();
        Check("nothing chosen: notice, no folder", log.Has("Keine Ordner gewählt") && !Directory.Exists(Path.Combine(sicherung, DriveFolders.BackupFolder)), log.Text);

        log.Clear();
        d.BackupDriveFolders(new[] { Path.Combine(c, "Daten"), Path.Combine(c, "scans"), Path.Combine(c, "Weg") }).Wait();
        var gesichert = Path.Combine(sicherung, DriveFolders.BackupFolder);
        Check("two folders backed up, including subfolders", log.Has("Daten gesichert") && log.Has("scans gesichert")
            && File.Exists(Path.Combine(gesichert, "Daten", "Rechnungen", "2026.pdf")) && File.Exists(Path.Combine(gesichert, "scans", "scan1.pdf")), log.Text);
        Check("missing folder: warning, the others anyway", log.Has("Weg gibt es nicht") && !Directory.Exists(Path.Combine(gesichert, "Weg")), log.Text);

        // The backup lives inside one of the chosen folders: it stays out.
        log.Clear();
        new BackupService(runner, abbruch, log.Write) { SourcePath = root, BackupPath = zielInC }.BackupDriveFolders(new[] { Path.Combine(c, "DaSi") }).Wait();
        Check("backup inside the chosen folder: not copied into itself", log.Has("DaSi gesichert")
            && !Directory.Exists(Path.Combine(zielInC, DriveFolders.BackupFolder, "DaSi", "DASI_PC_01_01_2026")), log.Text);

        // Restore onto a new "C:" - once empty, once with a newer file.
        var neu = Path.Combine(root, "laufwerk", "NeuesC");
        WriteFile(Path.Combine(neu, "scans", "scan1.pdf"), "neuer auf dem neuen PC");
        File.SetLastWriteTimeUtc(Path.Combine(neu, "scans", "scan1.pdf"), DateTime.UtcNow.AddDays(1));
        WriteFile(Path.Combine(neu, "scans", "nur-hier.txt"), "bleibt");
        var vorher = DriveFolders.Root;
        try
        {
            DriveFolders.Root = neu + Path.DirectorySeparatorChar;
            log.Clear();
            d.RestoreDriveFolders(new[] { "Daten", "scans", "Fehlt" }).Wait();
            Check("data restored", log.Has("Daten wiederhergestellt") && File.Exists(Path.Combine(neu, "Daten", "Rechnungen", "2026.pdf")), log.Text);
            Check("existing folder: completed, newer file and own files stay", log.Has("gibt es schon")
                && File.ReadAllText(Path.Combine(neu, "scans", "scan1.pdf")) == "neuer auf dem neuen PC" && File.Exists(Path.Combine(neu, "scans", "nur-hier.txt")), log.Text);
            Check("not in the backup: warning", log.Has("Fehlt liegt nicht in der Sicherung"), log.Text);
            log.Clear();
            d.RestoreDriveFolders(new List<string>()).Wait();
            Check("nothing chosen: notice", log.Has("nichts wiederherzustellen"), log.Text);
            log.Clear();
            new BackupService(runner, abbruch, log.Write) { SourcePath = root, BackupPath = Path.Combine(root, "laufwerk", "Leer") }.RestoreDriveFolders(new[] { "Daten" }).Wait();
            Check("backup without folders from C: error", log.Has("[FEHLER] Keine Ordner von"), log.Text);

            abbruch.RequestCancel();
            log.Clear();
            d.BackupDriveFolders(new[] { Path.Combine(c, "Daten") }).Wait();
            d.RestoreDriveFolders(new[] { "Daten" }).Wait();
            abbruch.Reset();
            Check("cancel: nothing copied any more", !log.Has("gesichert") && !log.Has("wiederhergestellt"), log.Text);
        }
        finally { DriveFolders.Root = vorher; }
    }
}
