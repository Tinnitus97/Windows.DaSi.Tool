using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using DaSiTesting;
using WindowsDaSiTool.Services;

namespace DaSiTests;

/// <summary>
/// The backup service (BackupService) as a whole: every action of the queue,
/// with real robocopy, netsh and PrintBrm, on a test profile in the temp
/// folder. Programs are installed by the winget fake; "running browsers" are
/// copies of ping.exe under the browser's name.
/// </summary>
internal static partial class Program
{
    /// <summary>A program like Firefox or Chrome - only with a name of its own, so nothing real is closed.</summary>
    private static readonly AppEntry TestBrowser =
        new(BackupItem.Chrome, "Testbrowser", @"AppData\Local\DaSiTest\Testbrowser\User Data", "dasi-testbrowser", "DaSi.Testbrowser", true);
    private static readonly AppEntry NoPackage =
        new(BackupItem.Edge, "Ohnepaket", @"AppData\Local\DaSiTest\Ohnepaket\User Data", "dasi-ohnepaket", null, true);
    private static readonly AppEntry BrokenPackage =
        new(BackupItem.Brave, "Kaputtpaket", @"AppData\Local\DaSiTest\Kaputtpaket\User Data", "dasi-kaputtpaket", "DaSi.Kaputt", true);

    private static void WriteFile(string path, string content = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    /// <summary>A user profile as it looks on a customer's computer - just small.</summary>
    private static string CreateTestProfile(string path)
    {
        WriteFile(Path.Combine(path, "Documents", "brief.txt"), "Sehr geehrte Damen und Herren");
        WriteFile(Path.Combine(path, "Desktop", "Notizen.txt"), "Einkaufsliste");
        WriteFile(Path.Combine(path, "NTUSER.DAT"), "Registry - darf nie kopiert werden");
        WriteFile(Path.Combine(path, @"AppData\Roaming\Werkzeug\einstellungen.ini"), "a=1");
        WriteFile(Path.Combine(path, @"AppData\Local\Temp\muell.tmp"), "Zwischenspeicher");
        WriteFile(Path.Combine(path, "OneDrive", "Vertrag.docx"), "Cloud");
        // A program profile like Chrome's: data folder with "Local State", profile "Default".
        var data = Path.Combine(path, TestBrowser.ProfileRel);
        WriteFile(Path.Combine(data, "Local State"), "{\"profile\":{}}");
        WriteFile(Path.Combine(data, "Default", "Preferences"), "{\"homepage\":\"https://example.test\"}");
        WriteFile(Path.Combine(data, "Default", "Bookmarks"), "{\"roots\":{}}");
        WriteFile(Path.Combine(data, "Default", "Cache", "Cache_Data", "f_000001"), new string('c', 2000));
        // Opera in three editions.
        var opera = Path.Combine(path, AppCatalog.Opera.Rel);
        WriteFile(Path.Combine(opera, "Opera Stable", "Local State"), "{}");
        WriteFile(Path.Combine(opera, "Opera Stable", "Preferences"), "{}");
        WriteFile(Path.Combine(opera, "Opera GX Stable", "Default", "Preferences"), "{}");
        WriteFile(Path.Combine(opera, "Opera Air", "Local State"), "{}");
        return path;
    }

    /// <summary>Starts a "running browser": ping.exe under another name.</summary>
    private static Process? RunningProcess(string root, string name)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var exe = Path.Combine(root, "prozesse", name + ".exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        if (!File.Exists(exe)) File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), exe);
        return Process.Start(new ProcessStartInfo(exe, "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
    }

    private static bool IsRunning(string name) => Process.GetProcessesByName(name).Length > 0;

    /// <summary>
    /// "Desktop icons + Public and Default": the shortcuts of the shared desktops
    /// next to the profile - backed up and put back. Plain folders: the same on
    /// every system, whoever is signed in.
    /// </summary>
    private static void SharedDesktops(string folder, Func<string, string, BackupService> service, CapturedLog log)
    {
        var owner = Path.Combine(folder, "Users", "Anwender");
        Directory.CreateDirectory(owner);
        var pub = DesktopFiles.SharedDesktop(owner, DesktopFiles.PublicFolderName);
        Directory.CreateDirectory(Path.Combine(pub, "Ordner"));
        File.WriteAllText(Path.Combine(pub, "Programm.lnk"), "lnk");
        File.WriteAllText(Path.Combine(pub, "Seite.url"), "[InternetShortcut]");
        File.WriteAllText(Path.Combine(pub, "Liesmich.txt"), "x");
        File.WriteAllText(Path.Combine(pub, "desktop.ini"), "x");
        var backup = Path.Combine(folder, "Sicherung");
        // From an earlier backup into the same folder: a Default that is gone by now -
        // and a Public in the place up to 1.3.5 Beta 3 (Desktop-Symbole\Public).
        var stale = DesktopFiles.SharedBackupFolder(backup, DesktopFiles.DefaultFolderName);
        Directory.CreateDirectory(stale);
        File.WriteAllText(Path.Combine(stale, "Alt.lnk"), "alt");
        var staleOlder = DesktopFiles.LegacySharedBackupFolder(backup, DesktopFiles.PublicFolderName);
        Directory.CreateDirectory(staleOlder);
        File.WriteAllText(Path.Combine(staleOlder, "Alt.lnk"), "alt");

        log.Clear();
        var d = service(owner, backup);
        d.DesignChoice = new[] { DesignOption.SharedIcons };
        d.BackupDesktopIcons().Wait();
        var saved = DesktopFiles.SharedBackupFolder(backup, DesktopFiles.PublicFolderName);
        Check("Public: its shortcuts in Desktop-Symbole-Alle\\Public - not its folders and files, those named",
            File.Exists(Path.Combine(saved, "Programm.lnk")) && File.Exists(Path.Combine(saved, "Seite.url"))
            && !File.Exists(Path.Combine(saved, "Liesmich.txt")) && !Directory.Exists(Path.Combine(saved, "Ordner")) && !File.Exists(Path.Combine(saved, "desktop.ini"))
            && log.Has("[ERFOLG] 2 Verknüpfung(en) vom Desktop für alle Benutzer (Public) gesichert: Programm, Seite")
            && log.Has("Ordner und Dateien auf dem Desktop für alle Benutzer (Public) werden nicht gesichert") && log.Has("Liesmich.txt"), log.Text);
        Check("Default missing here: said so, nothing of an earlier backup stays - not in the old place either",
            log.Has("Den Desktop für neue Benutzerkonten (Default) gibt es hier nicht") && !Directory.Exists(stale) && !Directory.Exists(staleOlder)
            && !File.Exists(Path.Combine(saved, "Alt.lnk")), log.Text);
        Check("the backup holds shared desktops", AppCatalog.HasSharedDesktops(backup) && AppCatalog.HasDesktopIcons(backup));

        // Without choosing them they stay out - also without any choice (as before the list).
        var without = Path.Combine(folder, "OhneGeteilt");
        service(owner, without).BackupDesktopIcons().Wait();
        var onlyIcons = service(owner, without);
        onlyIcons.DesignChoice = new[] { DesignOption.Icons };
        onlyIcons.BackupDesktopIcons().Wait();
        Check("not chosen: the shared desktops stay out", !Directory.Exists(DesktopFiles.SharedBackupFolder(without, DesktopFiles.PublicFolderName)));

        // Restore next to another profile: missing ones added, existing ones untouched.
        var newOwner = Path.Combine(folder, "Neu", "Users", "Neu");
        Directory.CreateDirectory(newOwner);
        var newPub = DesktopFiles.SharedDesktop(newOwner, DesktopFiles.PublicFolderName);
        Directory.CreateDirectory(newPub);
        File.WriteAllText(Path.Combine(newPub, "Seite.url"), "schon da");
        log.Clear();
        var r = service(newOwner, backup);
        r.DesignChoice = new[] { DesignOption.SharedIcons };
        r.RestoreDesktopIcons().Wait();
        Check("restore: missing shortcuts added on the new Public desktop, existing ones untouched, no error",
            File.ReadAllText(Path.Combine(newPub, "Programm.lnk")) == "lnk" && File.ReadAllText(Path.Combine(newPub, "Seite.url")) == "schon da"
            && log.Has("[ERFOLG] Desktop für alle Benutzer (Public): 1 Verknüpfung(en) dazugelegt, 1 waren schon da und bleiben unangetastet: Programm")
            && !Directory.Exists(DesktopFiles.SharedDesktop(newOwner, DesktopFiles.DefaultFolderName)) && !log.Has("[FEHLER]"), log.Text);

        // A backup up to 1.3.5 Beta 3: the shared desktops in Desktop-Symbole\Public.
        var older = Path.Combine(folder, "AeltereSicherung");
        var olderPub = DesktopFiles.LegacySharedBackupFolder(older, DesktopFiles.PublicFolderName);
        Directory.CreateDirectory(olderPub);
        File.WriteAllText(Path.Combine(olderPub, "Frueher.lnk"), "frueher");
        log.Clear();
        var o = service(newOwner, older);
        o.DesignChoice = new[] { DesignOption.SharedIcons };
        o.RestoreDesktopIcons().Wait();
        Check("a backup up to 1.3.5 Beta 3 (Desktop-Symbole\\Public): read, its shortcuts put back",
            AppCatalog.HasSharedDesktops(older) && File.Exists(Path.Combine(newPub, "Frueher.lnk"))
            && File.ReadAllText(Path.Combine(newPub, "Programm.lnk")) == "lnk" && !log.Has("[FEHLER]"), log.Text);
    }

    private static void BackupServiceCheck(string root)
    {
        Console.WriteLine("\n== Backup service: error cases without a backup ==");
        var c = new CancellationTokenState();
        var runner = new ProcessRunner(c);
        var log = new CapturedLog();
        var baseFolder = Path.Combine(root, "dienst");
        var profile = CreateTestProfile(Path.Combine(baseFolder, "Besitzer"));
        var emptyProfile = Path.Combine(baseFolder, "Leer");
        Directory.CreateDirectory(emptyProfile);
        var empty = Path.Combine(baseFolder, "LeereSicherung");
        Directory.CreateDirectory(empty);
        BackupService Service(string source, string target) => new(runner, c, log.Write) { SourcePath = source, BackupPath = target };

        void RunCase(string name, Action<BackupService> a, string expected, string? source = null, string? target = null)
        {
            log.Clear();
            a(Service(source ?? emptyProfile, target ?? empty));
            Check(name, log.Has(expected), log.Text);
        }
        RunCase("profile restore without a backup", d => d.RestoreUserProfile().Wait(), "[FEHLER] Backup-Ordner nicht gefunden");
        RunCase("back up the profile into the own profile: rejected", d => d.BackupUserProfile().Wait(), "Ziel liegt im Quellverzeichnis", profile, Path.Combine(profile, "Sicherung"));
        RunCase("back up AppData without AppData", d => d.BackupAppDataOnly().Wait(), "[FEHLER] AppData nicht gefunden");
        RunCase("back up cloud without cloud folders", d => d.BackupCloudOnly().Wait(), "kein Cloud-Ordner gefunden");
        RunCase("AppData restore without a backup", d => d.RestoreAppDataOnly().Wait(), "In der Sicherung liegt kein AppData");
        RunCase("cloud restore without a backup", d => d.RestoreCloudOnly().Wait(), "[FEHLER] Backup-Ordner nicht gefunden");
        RunCase("back up a program profile that does not exist", d => d.BackupAppProfile(TestBrowser).Wait(), "[FEHLER] Pfad nicht gefunden");
        RunCase("back up Opera without Opera", d => d.BackupOpera().Wait(), "Kein Opera-Profil gefunden");
        RunCase("Opera restore without a backup", d => d.RestoreOpera().Wait(), "Opera Backup nicht gefunden");
        RunCase("WiFi restore without a backup", d => d.ImportWlan().Wait(), "WLAN Ordner nicht gefunden");
        RunCase("open desktop screenshot without a screenshot", d => d.ShowDesktopScreenshot().Wait(), "kein Desktop-Screenshot");
        RunCase("icon restore without a backup", d => d.RestoreDesktopIcons().Wait(), "weder Symbolpositionen noch Taskleisten-Symbole");
        RunCase("fonts restore without fonts in the backup", d => d.ImportFonts().Wait(), "[FEHLER] Die Sicherung enthält keine Schriftarten.");
        RunCase("only the pinned programs, without a backup", d => { d.DesignChoice = new[] { DesignOption.Pins }; d.RestoreDesktopIcons().Wait(); },
            "weder Symbolpositionen noch Taskleisten-Symbole");
        SharedDesktops(Path.Combine(baseFolder, "geteilt"), Service, log);
        if (OperatingSystem.IsWindows())
        {
            RunCase("back up AppData into the own AppData: rejected", d => d.BackupAppDataOnly().Wait(), "Ziel liegt im Quellverzeichnis", profile, Path.Combine(profile, "AppData", "x"));
            RunCase("printer restore without a backup", d => d.ImportPrinters().Wait(), "Keine Druckersicherung gefunden");
            RunCase("design of another user: rejected", d => d.ExportDesign().Wait(), "[FEHLER] Design: Angemeldet ist", profile);
            RunCase("fonts of another user: rejected, named so", d => d.ExportFonts().Wait(), "[FEHLER] Schriftarten: Angemeldet ist", profile);
            RunCase("desktop screenshot of another user: rejected", d => d.CaptureDesktop().Wait(), "[FEHLER] Kein Desktop-Screenshot", profile);
            RunCase("icons of another user: rejected", d => d.BackupDesktopIcons().Wait(), "Keine Symbolpositionen gesichert", profile);
            RunCase("only the pinned programs of another user: rejected, named so",
                d => { d.DesignChoice = new[] { DesignOption.Pins }; d.BackupDesktopIcons().Wait(); }, "Taskleiste nicht gesichert", profile);
        }
        else
        {
            RunCase("printers without PrintBrm", d => d.ExportPrinters().Wait(), "PrintBrm.exe wurde nicht gefunden");
            RunCase("printer restore without PrintBrm", d => d.ImportPrinters().Wait(), "PrintBrm.exe wurde nicht gefunden");
        }

        DesktopIconsViaService(root, c, runner);

        Console.WriteLine("\n== PrintBrm: error in the output despite exit code 0 ==");
        // Exactly what PrintBrm prints on Windows Server 2025 (exit code 0).
        var english = "Operation mode: restore\r\nTarget server: local machine\r\nThe following error occurred: 0x80070057.\r\nThe parameter is incorrect.\r\n\r\nCheck the eventlog for detailed information about the error which occurred.";
        Check("error code and explanation detected (English)",
            BackupService.PrintBrmError(english) == "The following error occurred: 0x80070057. The parameter is incorrect.", BackupService.PrintBrmError(english));
        Check("error code detected (German)", BackupService.PrintBrmError("Betriebsmodus: Wiederherstellen\nFolgender Fehler ist aufgetreten: 0x80070002.\nDas System kann die Datei nicht finden.")
            ?.Contains("0x80070002") == true);
        Check("success without an error code: no error", BackupService.PrintBrmError("Operation mode: restore\nSuccessfully finished operation.") is null
            && BackupService.PrintBrmError(null) is null && BackupService.PrintBrmError("") is null);

        PrintBrmPartialRestore();

        Console.WriteLine("\n== WiFi: netsh works in a folder without blanks ==");
        var wlanWork = BackupService.WlanWorkFolder();
        Check("work folder without blanks, of its own",
            !wlanWork.Contains(' ') && Path.GetFileName(wlanWork) == "DaSi-WLAN"
            && (!OperatingSystem.IsWindows() || wlanWork.StartsWith(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"), StringComparison.OrdinalIgnoreCase)),
            wlanWork);

        if (!OperatingSystem.IsWindows()) return;

        // ---- Profile, AppData, cloud with real robocopy ----
        Console.WriteLine("\n== Backup service: user profile, AppData and cloud ==");
        var backup = Path.Combine(baseFolder, "Sicherung");
        var outer = Path.Combine(baseFolder, "Spiele-auf-D");
        WriteFile(Path.Combine(outer, "spielstand.sav"));
        try { Directory.CreateSymbolicLink(Path.Combine(profile, "Documents", "Spiele"), outer); } catch { }

        log.Clear();
        var d = Service(profile, backup);
        d.BackupUserProfile().Wait();
        var saved = Path.Combine(backup, "Benutzerprofil");
        Check("profile backed up", log.Has("[ERFOLG] Benutzerprofil gesichert.") && File.Exists(Path.Combine(saved, "Documents", "brief.txt")), log.Text);
        Check("without tick: no AppData, no cloud folders, never NTUSER.DAT",
            !Directory.Exists(Path.Combine(saved, "AppData")) && !Directory.Exists(Path.Combine(saved, "OneDrive")) && !File.Exists(Path.Combine(saved, "NTUSER.DAT")));
        Check("link pointing outside: warning in the log", log.Has("außerhalb des Profils"), log.Text);

        // A folder unticked under "Anpassen ...": not in the backup, the rest is.
        log.Clear();
        var withoutDocs = Path.Combine(baseFolder, "OhneDokumente");
        d = Service(profile, withoutDocs);
        d.ProfileLeftOut = new[] { "Documents", "GibtEsNicht" };
        d.BackupUserProfile().Wait();
        Check("unticked folder: not backed up, the rest is, noted in the log",
            log.Has("[ERFOLG] Benutzerprofil gesichert.") && !Directory.Exists(Path.Combine(withoutDocs, "Benutzerprofil", "Documents"))
            && File.Exists(Path.Combine(withoutDocs, "Benutzerprofil", "Desktop", "Notizen.txt"))
            && log.Has("[INFO] Abgewählt, wird nicht gesichert: Dokumente.") && !log.Has("GibtEsNicht"), log.Text);

        // With AppData and cloud - one file is locked as if by a running program.
        var locked = Path.Combine(profile, @"AppData\Roaming\Werkzeug\gesperrt.db");
        WriteFile(locked, "offen");
        log.Clear();
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            d = Service(profile, backup);
            d.IncludeAppData = true;
            d.IncludeCloud = true;
            d.BackupUserProfile().Wait();
        }
        Check("with tick: AppData without caches, cloud folders included",
            File.Exists(Path.Combine(saved, @"AppData\Roaming\Werkzeug\einstellungen.ini"))
            && !Directory.Exists(Path.Combine(saved, @"AppData\Local\Temp"))
            && File.Exists(Path.Combine(saved, "OneDrive", "Vertrag.docx")), log.Text);
        Check("with tick: noted in the log", log.Has("AppData wird mitgesichert") && log.Has("Cloud-Ordner werden mitgesichert: OneDrive"), log.Text);
        Check("locked file: summarized, list next to the backup, success anyway",
            log.Has("[ERFOLG] Benutzerprofil gesichert - bis auf") && File.Exists(Path.Combine(backup, RobocopySkips.ListFileName)), log.Text);

        // Again without a locked file: the list from before is wrong then and is removed.
        File.Delete(locked);
        log.Clear();
        d = Service(profile, backup);
        d.IncludeAppData = true;
        d.BackupUserProfile().Wait();
        Check("without a locked file: old list removed", log.Has("[ERFOLG] Benutzerprofil gesichert.") && !File.Exists(Path.Combine(backup, RobocopySkips.ListFileName)), log.Text);

        log.Clear();
        d = Service(emptyProfile, Path.Combine(baseFolder, "NurCloud"));
        d.IncludeCloud = true;
        d.BackupUserProfile().Wait();
        Check("cloud wanted, but none there: notice", log.Has("es wurde aber keiner gefunden"), log.Text);

        // Restore into a new profile.
        var fresh = Path.Combine(baseFolder, "Anwender");
        Directory.CreateDirectory(fresh);
        log.Clear();
        d = Service(fresh, backup);
        d.IncludeCloud = true;
        d.RestoreUserProfile().Wait();
        Check("profile restored: documents there, AppData without tick not",
            log.Has("[ERFOLG] Benutzerprofil wiederhergestellt.") && File.Exists(Path.Combine(fresh, "Documents", "brief.txt"))
            && !Directory.Exists(Path.Combine(fresh, "AppData")), log.Text);
        var freshWithout = Path.Combine(baseFolder, "AnwenderOhneDokumente");
        Directory.CreateDirectory(freshWithout);
        log.Clear();
        var withoutDocsRestore = Service(freshWithout, backup);
        withoutDocsRestore.ProfileLeftOut = new[] { "Documents" };
        withoutDocsRestore.RestoreUserProfile().Wait();
        Check("restore with an unticked folder: it stays out, the rest comes back",
            log.Has("[ERFOLG] Benutzerprofil wiederhergestellt.") && !Directory.Exists(Path.Combine(freshWithout, "Documents"))
            && File.Exists(Path.Combine(freshWithout, "Desktop", "Notizen.txt")) && log.Has("[INFO] Abgewählt, wird nicht zurückgeschrieben: Dokumente."), log.Text);
        Check("cloud restored: next to the cloud folder, not into it",
            File.Exists(Path.Combine(fresh, CloudProviders.RestoredFolderName("OneDrive"), "Vertrag.docx")) && !Directory.Exists(Path.Combine(fresh, "OneDrive")), log.Text);
        log.Clear();
        d = Service(fresh, backup);
        d.IncludeAppData = true;
        d.IncludeCloud = true;
        d.RestoreUserProfile().Wait();
        Check("profile restored with AppData", log.Has("AppData wird mit wiederhergestellt") && File.Exists(Path.Combine(fresh, @"AppData\Roaming\Werkzeug\einstellungen.ini")), log.Text);
        Check("cloud restored a second time: completed", log.Has("besteht schon"), log.Text);

        // AppData and cloud without the profile.
        var partsOnly = Path.Combine(baseFolder, "NurTeile");
        log.Clear();
        d = Service(profile, partsOnly);
        d.BackupAppDataOnly().Wait();
        d.BackupCloudOnly().Wait();
        Check("only AppData backed up - in the same place as with the profile",
            log.Has("[ERFOLG] AppData gesichert.") && File.Exists(Path.Combine(partsOnly, @"Benutzerprofil\AppData\Roaming\Werkzeug\einstellungen.ini"))
            && !Directory.Exists(Path.Combine(partsOnly, @"Benutzerprofil\AppData\Local\Temp")), log.Text);
        Check("only cloud backed up", log.Has("[ERFOLG] OneDrive gesichert") && File.Exists(Path.Combine(partsOnly, @"Benutzerprofil\OneDrive\Vertrag.docx")), log.Text);
        var fresh2 = Path.Combine(baseFolder, "Anwender2");
        Directory.CreateDirectory(fresh2);
        log.Clear();
        d = Service(fresh2, partsOnly);
        d.RestoreAppDataOnly().Wait();
        d.RestoreCloudOnly().Wait();
        Check("only AppData restored", log.Has("[ERFOLG] AppData wiederhergestellt.") && File.Exists(Path.Combine(fresh2, @"AppData\Roaming\Werkzeug\einstellungen.ini")), log.Text);
        Check("only cloud restored - next to it", File.Exists(Path.Combine(fresh2, @"OneDrive_wiederhergestellt\Vertrag.docx")), log.Text);
        log.Clear();
        Service(fresh2, empty).RestoreCloudOnly().Wait();
        Check("cloud restore from a backup without cloud: notice", log.Has("[FEHLER] Backup-Ordner nicht gefunden") || log.Has("enthält keine Cloud-Ordner"), log.Text);
        Directory.CreateDirectory(Path.Combine(empty, "Benutzerprofil"));
        log.Clear();
        Service(fresh2, empty).RestoreCloudOnly().Wait();
        Check("backup without cloud folders: notice", log.Has("enthält keine Cloud-Ordner"), log.Text);

        // Running "browsers" are closed before AppData is restored.
        using (var edge = RunningProcess(root, AppCatalog.Edge.ProcessName))
        {
            log.Clear();
            Service(fresh2, partsOnly).RestoreAppDataOnly().Wait();
            Check("running browser closed before writing AppData back", log.Has("Vor dem Zurückschreiben von AppData geschlossen: Edge") && !IsRunning(AppCatalog.Edge.ProcessName), log.Text);
        }

        ProgramProfilesCheck(root, baseFolder, profile, c, runner, log);
        WifiAndPrintersCheck(baseFolder, c, runner, log);
    }

    private static void ProgramProfilesCheck(string root, string baseFolder, string profile, CancellationTokenState c, ProcessRunner runner, CapturedLog log)
    {
        Console.WriteLine("\n== Backup service: program profiles (browsers, Opera) ==");
        var fake = Fakes.WingetFake();
        var folder = Fakes.WingetScenario(root, Scenario(("install.DaSi.Kaputt.code", "1603"), ("install.Opera.OperaGX.code", "0")));
        var winget = new WingetService(runner, c, log.Write)
        {
            FixedCandidates = fake is null ? Array.Empty<string>() : new[] { fake },
            FakeGitHubInstall = () => System.Threading.Tasks.Task.FromResult(false),
        };
        var backup = Path.Combine(baseFolder, "Programme");
        BackupService Service(string source) => new(runner, c, log.Write) { SourcePath = source, BackupPath = backup, Winget = winget };

        using (var p = RunningProcess(root, TestBrowser.ProcessName))
        {
            log.Clear();
            Service(profile).BackupAppProfile(TestBrowser).Wait();
            Check("program profile backed up, running program ended first",
                log.Has("[ERFOLG] Testbrowser Profil gesichert.") && log.Has("Beende Testbrowser") && !IsRunning(TestBrowser.ProcessName), log.Text);
        }
        var saved = Path.Combine(backup, TestBrowser.BackupFolder);
        Check("Chromium caches stay out", File.Exists(Path.Combine(saved, "Default", "Preferences"))
            && !Directory.Exists(Path.Combine(saved, "Default", "Cache")));

        // Restore into a profile that already has a (fresh) browser profile.
        var target = Path.Combine(baseFolder, "Browser-Anwender");
        var present = Path.Combine(target, TestBrowser.ProfileRel);
        WriteFile(Path.Combine(present, "Local State"), "frisch");
        var d = Service(target);
        bool restarted = false;
        // While copying, the browser starts by itself (as after an install).
        d.OnFilesProgress = _ => { if (!restarted) { restarted = true; RunningProcess(root, TestBrowser.ProcessName)?.Dispose(); } };
        log.Clear();
        using (var p = RunningProcess(root, TestBrowser.ProcessName))
            d.RestoreAppProfile(TestBrowser).Wait();
        Check("not installed: installed through winget (fake)", log.Has("Testbrowser wurde per winget installiert"), log.Text);
        Check("previous profile set aside, not deleted", log.Has("Bisheriges Testbrowser-Profil gesichert nach")
            && Directory.GetDirectories(Path.GetDirectoryName(present)!, "User Data_alt_*").Length == 1, log.Text);
        Check("started during the copy: ended and copied again", log.Has("während des Kopierens gestartet") && !IsRunning(TestBrowser.ProcessName), log.Text);
        Check("profile restored and mirrored", log.Has("[ERFOLG] Testbrowser Profil wiederhergestellt (Default)")
            && File.ReadAllText(Path.Combine(present, "Local State")) != "frisch", log.Text);

        // Without a winget package (like Edge) and with a failing install.
        WriteFile(Path.Combine(backup, NoPackage.BackupFolder, "Local State"), "{}");
        WriteFile(Path.Combine(backup, NoPackage.BackupFolder, "Default", "Preferences"), "{}");
        log.Clear();
        Service(target).RestoreAppProfile(NoPackage).Wait();
        Check("without a package: only write back", log.Has("Prüfe, ob Ohnepaket installiert ist") && log.Has("[ERFOLG] Ohnepaket Profil wiederhergestellt"), log.Text);
        log.Clear();
        Service(target).RestoreAppProfile(BrokenPackage).Wait();
        Check("installation fails: warning, backup missing: error",
            log.Has("Kaputtpaket ließ sich per winget nicht installieren") && log.Has("[FEHLER] Kaputtpaket Backup nicht gefunden"), log.Text);

        // Without WingetService: "winget" from the search path - here the fake.
        if (fake is not null)
        {
            var path = Environment.GetEnvironmentVariable("PATH");
            Environment.SetEnvironmentVariable("PATH", Path.GetDirectoryName(fake) + ";" + path);
            try
            {
                Fakes.WriteScenario(folder, Scenario(("install.*.code", WingetErrors.AlreadyInstalled.ToString())));
                log.Clear();
                new BackupService(runner, c, log.Write) { SourcePath = target, BackupPath = backup }.RestoreAppProfile(BrokenPackage).Wait();
                Check("winget from the search path: 'bereits installiert' recognized", log.Has("Kaputtpaket ist bereits installiert"), log.Text);
            }
            finally { Environment.SetEnvironmentVariable("PATH", path); }
        }

        // The existing profile cannot be moved aside: touch nothing.
        var lockHandle = Path.Combine(present, "Default", "Preferences");
        log.Clear();
        using (new FileStream(lockHandle, FileMode.Open, FileAccess.Read, FileShare.None))
            Service(target).RestoreAppProfile(TestBrowser).Wait();
        Check("locked profile: cancelled without changing anything", log.Has("ließ sich nicht beiseitelegen") && File.Exists(lockHandle), log.Text);

        MozillaServiceCheck(baseFolder, Service, log, folder);

        // Opera: all editions, installed, reinstalled or just restored depending on the situation.
        Fakes.WriteScenario(folder, Scenario(("install.*.code", "0")));
        log.Clear();
        Service(profile).BackupOpera().Wait();
        Check("Opera: all editions found and backed up", log.Has("Gefundene Opera-Fassungen: Opera, Opera Air, Opera GX")
            && log.Count("Profil gesichert") == 3, log.Text);
        var operaTarget = Path.Combine(baseFolder, "Opera-Anwender");
        WriteFile(Path.Combine(operaTarget, @"AppData\Local\Programs\Opera\opera.exe"), "installiert");
        log.Clear();
        using (RunningProcess(root, AppCatalog.Opera.ProcessName))
            Service(operaTarget).RestoreOpera().Wait();
        Check("Opera: existing edition recognized", log.Has("Opera ist bereits installiert"), log.Text);
        Check("Opera GX: installed afterwards through winget", log.Has("Opera GX wurde per winget installiert"), log.Text);
        Check("Opera Air: no package - notice, profile restored anyway", log.Has("Opera Air ist nicht installiert und lässt sich nicht automatisch"), log.Text);
        Check("Opera: all three written back", log.Count("Profil wiederhergestellt") == 3
            && File.Exists(Path.Combine(operaTarget, AppCatalog.Opera.Rel, "Opera GX Stable", "Default", "Preferences")), log.Text);

        c.RequestCancel();
        log.Clear();
        Service(operaTarget).RestoreOpera().Wait();
        Service(profile).BackupOpera().Wait();
        c.Reset();
        Check("Opera: cancel copies nothing more", !log.Has("Profil wiederhergestellt") && !log.Has("Profil gesichert"), log.Text);
        Environment.SetEnvironmentVariable("DASI_WINGET_FAKE", null);
    }

    private static void WifiAndPrintersCheck(string baseFolder, CancellationTokenState c, ProcessRunner runner, CapturedLog log)
    {
        Console.WriteLine("\n== Backup service: WiFi (netsh) and printers (PrintBrm) ==");
        // A blank in the path, as on 2026-12-02 ("E:\Neuer Ordner\..."): netsh
        // refused it with "Die Syntax für den Dateinamen ... ist falsch".
        var backup = Path.Combine(baseFolder, "Neuer Ordner", "Netz");
        var d = new BackupService(runner, c, log.Write) { SourcePath = baseFolder, BackupPath = backup };
        var work = BackupService.WlanWorkFolder();

        log.Clear();
        d.ExportWlan().Wait();
        Check("WiFi export: folder created, result reported (without the WLAN service: error with a reason)",
            Directory.Exists(Path.Combine(backup, "WLAN-Profile")) && (log.Has("[FEHLER] WLAN-Export") || log.Has("WLAN-Profile exportiert") || log.Has("keine WLAN-Profile")), log.Text);
        Check("WiFi export: a blank in the backup path is no syntax error, the work folder with the keys is gone",
            !log.Has("Syntax für den Dateinamen") && !log.Has("syntax is incorrect") && !Directory.Exists(work), log.Text);

        log.Clear();
        d.ImportWlan().Wait();
        Check("WiFi import without profiles: 0 imported", log.Has("[ERFOLG] 0 WLAN-Profile importiert"), log.Text);
        File.WriteAllText(Path.Combine(backup, "WLAN-Profile", "WLAN-Test Netz 7590.xml"), "<WLANProfile>kaputt</WLANProfile>");
        log.Clear();
        d.ImportWlan().Wait();
        Check("WiFi import: unusable profile counts as an error, named by its file",
            log.Has("-> [FEHLER] WLAN-Test Netz 7590:") && log.Has("0 importiert, 1 fehlgeschlagen"), log.Text);
        Check("WiFi import: no copy left in the work folder, the backup keeps its file",
            !Directory.Exists(work) && File.Exists(Path.Combine(backup, "WLAN-Profile", "WLAN-Test Netz 7590.xml")), log.Text);

        log.Clear();
        var clock = Stopwatch.StartNew();
        d.ExportPrinters().Wait();
        Console.WriteLine($"         PrintBrm: {clock.Elapsed.TotalSeconds:F0} s");
        Check("printer export: result reported", log.Has("[ERFOLG] Drucker gesichert") || log.Has("[FEHLER] Druckersicherung fehlgeschlagen") || log.Has("PrintBrm.exe wurde nicht gefunden"), log.Text);

        WriteFile(Path.Combine(backup, "Drucker", "Drucker.printerExport"), "keine echte Druckersicherung");
        // What does PrintBrm itself say about an unusable file? (For evaluation in the CI log.)
        var brm = Path.Combine(Environment.SystemDirectory, "spool", "tools", "PrintBrm.exe");
        if (File.Exists(brm))
        {
            var tmp = Path.Combine(Path.GetTempPath(), "WDST_Pruefung.printerExport");
            File.Copy(Path.Combine(backup, "Drucker", "Drucker.printerExport"), tmp, true);
            var p = Process.Start(new ProcessStartInfo(brm, "-R -F WDST_Pruefung.printerExport -O FORCE")
            { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() })!;
            var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            Console.WriteLine($"         PrintBrm -R with an unusable file: exit code {p.ExitCode}, output: {output.Trim().Replace("\r", "").Replace("\n", " / ")}");
            try { File.Delete(tmp); } catch { }
        }
        log.Clear();
        d.ImportPrinters().Wait();
        Check("printer import: unusable backup - detected as an error despite exit code 0",
            log.Has("Druckerwiederherstellung fehlgeschlagen") && log.Has("0x8") && !log.Has("[ERFOLG]"), log.Text);
    }

    /// <summary>
    /// Desktop icons through the service - with a test desktop instead of
    /// Explorer, so missing icons and system icons can be played through as well.
    /// </summary>
    private static void DesktopIconsViaService(string root, CancellationTokenState c, ProcessRunner runner)
    {
        Console.WriteLine("\n== Backup service: desktop icons (test desktop) ==");
        var log = new CapturedLog();
        // The service only works on the desktop of the signed-in user.
        var profile = OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : Path.Combine(root, "dienst", "Besitzer");
        var backup = Path.Combine(root, "dienst", "Symbole");
        var thisPc = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
        var before = DesktopIcons.OpenDesktop;
        try
        {
            var old = new TestDesktop(1920, 1080, true, true,
                new DesktopIcon("Brief.lnk", "Brief", 10, 10),
                new DesktopIcon("Rechnung.pdf", "Rechnung", 10, 110),
                new DesktopIcon("Programm.lnk", "Programm", 10, 210),
                new DesktopIcon(thisPc, "Dieser PC", 110, 10));
            DesktopIcons.OpenDesktop = () => old;
            var d = new BackupService(runner, c, log.Write) { SourcePath = profile, BackupPath = backup };
            d.BackupDesktopIcons().Wait();
            Check("icon positions backed up (4 icons)", log.Has("[ERFOLG] Positionen von 4 Desktop-Symbolen gesichert") && DesktopIcons.Exists(backup), log.Text);
            Check("auto arrange: noted", log.Has("automatisch anordnen\" ist an"), log.Text);
            // Carry on without the taskbar - restoring it restarts Explorer.
            try { Directory.Delete(Taskbar.BackupFolder(backup), true); } catch { }
            // What was on the desktop in the backup comes from the profile.
            WriteFile(Path.Combine(backup, "Benutzerprofil", "Desktop", "Rechnung.pdf"));

            log.Clear();
            var empty = new TestDesktop(1920, 1080, false, false);
            DesktopIcons.OpenDesktop = () => empty;
            d.BackupDesktopIcons().Wait();
            Check("empty desktop: nothing to back up", log.Has("keine Symbole"), log.Text);

            // New computer: smaller desktop, "This PC" off, two icons still missing.
            var fresh = new TestDesktop(1280, 720, false, true, new DesktopIcon("Brief.lnk", "Brief", 500, 500))
            { AddedLater = (1, new DesktopIcon(thisPc, "Dieser PC", 600, 600)) };
            DesktopIcons.OpenDesktop = () => fresh;
            log.Clear();
            d.RestoreDesktopIcons().Wait();
            Check("icons restored: existing ones placed", log.Has("Desktop-Symbolen an ihre gesicherte Stelle gesetzt") && fresh.Log.Contains("setzen Brief.lnk"), log.Text);
            Check("different screen: positions converted", log.Has("im selben Verhältnis umgerechnet"), log.Text);
            Check("missing icon from the profile: notice of its own", log.Has("gibt es auf diesem Desktop nicht: Rechnung"), log.Text);
            Check("missing icon from outside: hint at the public desktop", log.Has("öffentlichen Desktop") && log.Has("Programm"), log.Text);
            Check("auto arrange as when backing up", log.Has("so ist es jetzt auch hier"), log.Text);
            if (OperatingSystem.IsWindows())
                Check("system icon 'Dieser PC' turned on", log.Has("Systemsymbole eingeschaltet wie auf dem alten Desktop: Dieser PC"), log.Text);

            // Nothing matches: error.
            DesktopIcons.OpenDesktop = () => new TestDesktop(800, 600, false, false, new DesktopIcon("Fremd.lnk", "Fremd", 1, 1));
            var foreignOnly = Path.Combine(root, "dienst", "SymboleFremd");
            DesktopIcons.Save(Path.Combine(foreignOnly, DesktopIcons.FolderName), new DesktopLayout
            {
                Computer = "ALT", User = "x", Created = DateTime.Now, Width = 800, Height = 600,
                Icons = { new DesktopIcon("Weg.lnk", "Weg", 5, 5) },
            });
            log.Clear();
            new BackupService(runner, c, log.Write) { SourcePath = profile, BackupPath = foreignOnly }.RestoreDesktopIcons().Wait();
            Check("no icon to match: error", log.Has("[FEHLER] Kein gesichertes Symbol"), log.Text);
            // Only the pinned programs chosen: the icon positions in the backup are left alone.
            log.Clear();
            new BackupService(runner, c, log.Write) { SourcePath = profile, BackupPath = foreignOnly, DesignChoice = new[] { DesignOption.Pins } }.RestoreDesktopIcons().Wait();
            Check("only the pinned programs chosen: the icon positions stay untouched", log.Has("weder Symbolpositionen noch Taskleisten-Symbole")
                && !log.Has("Kein gesichertes Symbol"), log.Text);

            // The desktop cannot be opened.
            DesktopIcons.OpenDesktop = () => throw new InvalidOperationException("Explorer laeuft nicht");
            log.Clear();
            new BackupService(runner, c, log.Write) { SourcePath = profile, BackupPath = foreignOnly }.RestoreDesktopIcons().Wait();
            Check("desktop not reachable when placing: error with a reason", log.Has("Symbolpositionen ließen sich nicht setzen: Explorer laeuft nicht"), log.Text);
            log.Clear();
            new BackupService(runner, c, log.Write) { SourcePath = profile, BackupPath = Path.Combine(root, "dienst", "SymboleNie") }.BackupDesktopIcons().Wait();
            Check("desktop not reachable when reading: error with a reason", log.Has("Desktop-Symbole ließen sich nicht lesen"), log.Text);
        }
        finally
        {
            DesktopIcons.OpenDesktop = before;
        }
    }

    /// <summary>
    /// Design, desktop picture and icons on the real desktop of the signed-in
    /// user - Windows only. Runs at the end, because the wallpaper and Explorer
    /// really get changed.
    /// </summary>
    private static void BackupServiceOnRealDesktop(string root)
    {
        if (!OperatingSystem.IsWindows()) return;
        Console.WriteLine("\n== Backup service on the real desktop: design, desktop screenshot ==");
        var c = new CancellationTokenState();
        var runner = new ProcessRunner(c);
        var log = new CapturedLog();
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var backup = Path.Combine(root, "echt", "Sicherung");
        // Fonts are installed into a folder of the test's own, not into C:\Windows\Fonts.
        var fontTarget = Path.Combine(root, "echt", "Schriften-installiert");
        Directory.CreateDirectory(fontTarget);
        const string fontTestKey = @"Software\DaSiTest\Schriftarten";
        UserFonts.Target TestFonts() => new(fontTarget, Microsoft.Win32.Registry.CurrentUser.CreateSubKey(fontTestKey, writable: true), Load: true);
        var d = new BackupService(runner, c, log.Write) { SourcePath = profile, BackupPath = backup, FontTarget = TestFonts };

        // Desktop picture: capture, open (without an image viewer), error while opening.
        d.CaptureDesktop().Wait();
        Check("desktop screenshot saved through the service", log.Has("[ERFOLG] Desktop-Screenshot gespeichert") && AppCatalog.HasDesktopScreenshot(backup), log.Text);
        var opened = new List<string>();
        d.OpenImage = opened.Add;
        log.Clear();
        d.ShowDesktopScreenshot().Wait();
        Check("open desktop screenshot: every image once", opened.Count >= 1 && log.Has("[ERFOLG] Desktop-Screenshot geöffnet"), log.Text);
        d.OpenImage = _ => throw new InvalidOperationException("keine Bildanzeige");
        log.Clear();
        d.ShowDesktopScreenshot().Wait();
        Check("opening the desktop screenshot fails: error with location", log.Has("konnte nicht geöffnet werden (keine Bildanzeige)"), log.Text);

        // Fonts: those of Windows belong to TrustedInstaller, a copy does not.
        var arial = Path.Combine(UserFonts.WindowsFontsFolder(), "arial.ttf");
        Check("arial.ttf came with Windows (owner TrustedInstaller)", UserFonts.IsWindowsFont(arial));
        var testFont = Path.Combine(root, "echt", "Schriftquelle", "DaSiTest.ttf");
        Directory.CreateDirectory(Path.GetDirectoryName(testFont)!);
        File.Copy(arial, testFont, overwrite: true);
        Check("a copied font did not come with Windows", !UserFonts.IsWindowsFont(testFont));
        Check("owner not readable: counts as Windows' own (not backed up)", UserFonts.IsWindowsFont(Path.Combine(root, "echt", "fehlt.ttf")));
        var allFonts = UserFonts.Installed(Microsoft.Win32.Registry.CurrentUser);
        Check("installed fonts: Arial listed for all users, but not among the own ones",
            allFonts.Any(f => !f.ForUserOnly && string.Equals(f.Path, arial, StringComparison.OrdinalIgnoreCase))
            && !UserFonts.OwnFonts(Microsoft.Win32.Registry.CurrentUser).Any(f => string.Equals(f.Path, arial, StringComparison.OrdinalIgnoreCase)),
            allFonts.Count.ToString());
        try
        {
            using var m = UserFonts.Machine();
            Check("fonts for all users: the fonts folder of Windows and HKLM",
                m.Load && m.Folder == UserFonts.WindowsFontsFolder() && m.Key.Name.StartsWith("HKEY_LOCAL_MACHINE", StringComparison.Ordinal), m.Key.Name);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            Console.WriteLine("         fonts for all users: no administrator rights - skipped");
        }

        // A font "only for me" goes into the backup with the design.
        const string testFontName = "DaSi Testschrift (TrueType)";
        using (var perUser = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(UserFonts.RegistryKeyPath, writable: true))
            perUser.SetValue(testFontName, testFont);

        // Design: back up, set an image from an old backup, reset our own.
        log.Clear();
        var tile = Path.Combine(root, "echt", "SchriftKachel");
        var tileOnly = Path.Combine(root, "echt", "NurSchriften");
        DesignBackup? afterDesign = null, afterFonts = null, onlyFonts = null;
        try
        {
            d.ExportDesign().Wait();
            d.ExportFonts().Wait();
            // The fonts as a tile of their own: after a design of only some parts (the
            // list of the UI) - into a folder of their own, the design stays as it is.
            new BackupService(runner, c, log.Write) { SourcePath = profile, BackupPath = tile, DesignChoice = new[] { DesignOption.Colors } }.ExportDesign().Wait();
            afterDesign = DesignSettings.Load(tile);
            new BackupService(runner, c, log.Write) { SourcePath = profile, BackupPath = tile }.ExportFonts().Wait();
            afterFonts = DesignSettings.Load(tile);
            // And alone, into an empty folder.
            new BackupService(runner, c, log.Write) { SourcePath = profile, BackupPath = tileOnly }.ExportFonts().Wait();
            onlyFonts = DesignSettings.Load(tileOnly);
        }
        finally
        {
            using var perUser = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(UserFonts.RegistryKeyPath, writable: true);
            perUser?.DeleteValue(testFontName, throwOnMissingValue: false);
        }
        Check("design backed up: each part in its folder below Design, no Design.json",
            DesignSettings.Load(backup) is not null && log.Has("[ERFOLG] Design-Einstellungen gesichert")
            && DesignSettings.LoadPart(backup, DesignGroups.Colors)?.Values?.Count > 0 && !File.Exists(DesignSettings.FilePath(backup)), log.Text);
        Check("fonts tile after the design: the fonts in Schriftarten, the design stays as it is",
            afterDesign is { Fonts: null } && afterFonts?.Fonts?.Any(f => f.Name == testFontName) == true && afterFonts.Values.Count == afterDesign.Values.Count
            && File.Exists(Path.Combine(tile, BackupFolders.Fonts, "DaSiTest.ttf")) && !Directory.Exists(DesignSettings.LegacyFontsFolder(tile)), log.Text);
        Check("fonts tile alone: only the folder Schriftarten - the fonts tile enabled for restoring, design not",
            onlyFonts is { Wallpaper: null, Values.Count: 0, Fonts.Count: > 0 } && AppCatalog.ForRestore(BackupItem.Fonts, tileOnly) is null
            && AppCatalog.ForRestore(BackupItem.Design, tileOnly) is not null && !Directory.Exists(Path.Combine(tileOnly, DesignSettings.FolderName)), log.Text);
        Check("own font backed up into Schriftarten",
            DesignSettings.Load(backup)?.Fonts?.Any(f => f.Name == testFontName && f.File == "DaSiTest.ttf") == true
            && File.Exists(Path.Combine(backup, BackupFolders.Fonts, "DaSiTest.ttf"))
            && log.Has("selbst installierte Schriftart(en) gesichert") && log.Has("DaSi Testschrift"), log.Text);
        // Only some parts chosen (the list of the UI): only they go into the backup.
        // Into an older backup: its Design.json and the parts not chosen go - its fonts
        // are another tile and move to their own folder.
        var partial = Path.Combine(root, "echt", "NurFarben");
        DesignSettings.Save(partial, new DesignBackup
        {
            Wallpaper = new WallpaperSetting { Kind = WallpaperSetting.KindImage, Image = "Strand.jpg" },
            Values = new() { new DesignEntry { Group = DesignGroups.Pointer, Key = @"Control Panel\Cursors", Name = "CursorBaseSize", Kind = "DWord", Value = "48" } },
            Fonts = new() { new FontEntry { Name = "Alt (TrueType)", File = "alt.ttf" } },
        });
        File.WriteAllText(Path.Combine(partial, DesignSettings.FolderName, "Strand.jpg"), "x");
        Directory.CreateDirectory(DesignSettings.LegacyFontsFolder(partial));
        File.WriteAllText(Path.Combine(DesignSettings.LegacyFontsFolder(partial), "alt.ttf"), "x");
        DesignSettings.SavePart(partial, DesignGroups.Accent, new DesignPart { Values = new() { new DesignEntry { Group = DesignGroups.Accent, Name = "AccentColor" } } });
        log.Clear();
        new BackupService(runner, c, log.Write) { SourcePath = profile, BackupPath = partial, DesignChoice = new[] { DesignOption.Colors, DesignOption.Icons } }
            .ExportDesign().Wait();
        var onlyColors = DesignSettings.Load(partial);
        Check("choice: only the colors in the backup - no wallpaper, no auto-hide, nothing of the older backup",
            onlyColors is not null && onlyColors.Values.Count > 0 && onlyColors.Values.All(v => v.Group == DesignGroups.Colors)
            && onlyColors.Wallpaper is null && onlyColors.TaskbarAutoHide is null
            && Directory.GetFiles(Path.Combine(partial, DesignSettings.FolderName)).Length == 0
            && !Directory.Exists(DesignSettings.PartFolder(partial, DesignGroups.Accent)) && !Directory.Exists(DesignSettings.PartFolder(partial, BackupFolders.Wallpaper))
            && log.Has("[INFO] Ausgewählt: Farben. Nicht gesichert: Hintergrund, Akzentfarbe"), log.Text);
        Check("the fonts of the older backup: moved to Schriftarten, not lost",
            onlyColors?.Fonts?.Single().File == "alt.ttf" && File.Exists(Path.Combine(partial, BackupFolders.Fonts, "alt.ttf"))
            && !Directory.Exists(DesignSettings.LegacyFontsFolder(partial)), log.Text);

        // Hide the taskbar automatically: switch it and back.
        var hideBefore = DesignRegistry.ReadAutoHide(Microsoft.Win32.Registry.CurrentUser);
        var (hideStored, hideLive) = DesignRegistry.SetAutoHide(Microsoft.Win32.Registry.CurrentUser, !(hideBefore ?? false));
        Console.WriteLine($"         auto-hide before: {hideBefore?.ToString() ?? "unknown"}, stored: {hideStored}, live: {hideLive}");
        Check("auto-hide switched: in the registry (if there is the value) and on the running taskbar (if there is one)",
            (hideBefore is null || (hideStored && DesignRegistry.ReadAutoHide(Microsoft.Win32.Registry.CurrentUser) == !hideBefore))
            && hideLive == ExplorerRestart.TaskbarPresent());
        DesignRegistry.SetAutoHide(Microsoft.Win32.Registry.CurrentUser, hideBefore ?? false);
        Thread.Sleep(1000);

        var old = Path.Combine(root, "echt", "AlteSicherung");
        var imageOld = Path.Combine(old, "Hintergrundbild", "Urlaub.png");
        Directory.CreateDirectory(Path.GetDirectoryName(imageOld)!);
        WallpaperReal.SolidColorPng(imageOld, (0x20, 0x60, 0xA0));
        File.WriteAllText(Path.Combine(old, "Hintergrundbild", "Hintergrundbild-Pfad.txt"), @"C:\Users\Besitzer\Pictures\Urlaub.png");
        File.WriteAllText(Path.Combine(old, "Hintergrundbild", "Hintergrundbild-Profil.txt"), @"C:\Users\Besitzer");
        log.Clear();
        new BackupService(runner, c, log.Write) { SourcePath = profile, BackupPath = old }.ImportDesign().Wait();
        var imageNew = Path.Combine(profile, "Pictures", "Urlaub.png");
        Check("old backup: image transferred into the chosen profile", File.Exists(imageNew) && log.Has("es kommt ins gewählte Profil"), log.Text);
        Check("old backup: wallpaper set", log.Has("[ERFOLG] Hintergrund gesetzt") || log.Has("[WARNUNG] Hintergrund eingetragen"), log.Text);
        Check("old backup: without design settings only the wallpaper", log.Has("enthält keine Design-Einstellungen"), log.Text);

        // A backup with a solid color instead of an image.
        var colored = Path.Combine(root, "echt", "Volltonfarbe");
        var hideNow = DesignRegistry.ReadAutoHide(Microsoft.Win32.Registry.CurrentUser);
        DesignSettings.Save(colored, new DesignBackup
        {
            Computer = "ALT", Created = DateTime.Now,
            Wallpaper = new WallpaperSetting { Kind = "Volltonfarbe", Color = "30 90 150" },
            TaskbarAutoHide = hideNow ?? false,
            Fonts = new() { new FontEntry { Name = "Verloren (TrueType)", File = "verloren.ttf" },
                            new FontEntry { Name = "Algerian (TrueType)", File = "ALGER.TTF" } },
        });
        // A font of Office in a backup of an earlier test version: not installed.
        // An older backup (up to 1.3.5 Beta 3): the fonts in Design\Schriftarten.
        Directory.CreateDirectory(DesignSettings.LegacyFontsFolder(colored));
        File.Copy(testFont, Path.Combine(DesignSettings.LegacyFontsFolder(colored), "ALGER.TTF"), overwrite: true);
        log.Clear();
        new BackupService(runner, c, log.Write) { SourcePath = profile, BackupPath = colored, FontTarget = TestFonts }.ImportDesign().Wait();
        Check("solid color from the backup set", log.Has("Volltonfarbe RGB 30, 90, 150") && Wallpaper.ReadColor(UserWallpaper.Read(Microsoft.Win32.Registry.CurrentUser).Color) == (30, 90, 150), log.Text);
        Check("auto-hide as on the old computer: nothing to change, no message", hideNow is null || !log.Has("Taskleiste automatisch ausblenden"), log.Text);
        Check("the design alone: no fonts - they are a tile of their own", !log.Has("Verloren") && !log.Has("Schriftart(en)"), log.Text);
        // The fonts tile on restore: the fonts of the (older) backup, nothing else.
        log.Clear();
        new BackupService(runner, c, log.Write) { SourcePath = profile, BackupPath = colored, FontTarget = TestFonts }.ImportFonts().Wait();
        Check("fonts tile on restore: only the fonts", log.Has("Verloren (fehlt in der Sicherung)") && !log.Has("Volltonfarbe RGB"), log.Text);
        Check("font listed but missing from the backup: named", log.Has("[FEHLER] 1 Schriftart(en) nicht installiert: Verloren (fehlt in der Sicherung)"), log.Text);
        Check("font of Office in the backup: not installed, said so",
            log.Has("1 Schriftart(en) von Microsoft Office aus der Sicherung werden nicht installiert") && log.Has("Algerian")
            && !File.Exists(Path.Combine(fontTarget, "ALGER.TTF")), log.Text);
        // Only the taskbar chosen: the solid color stays where it is.
        UserWallpaper.SetColor(Microsoft.Win32.Registry.CurrentUser, isOwnUser: true, (12, 34, 56), profile);
        log.Clear();
        new BackupService(runner, c, log.Write) { SourcePath = profile, BackupPath = colored, FontTarget = TestFonts, DesignChoice = new[] { DesignOption.Taskbar } }
            .ImportDesign().Wait();
        Check("choice on restore: only the taskbar - the wallpaper stays, nothing about it in the log",
            log.Has("[INFO] Ausgewählt: Taskleiste. Nicht wiederhergestellt: Hintergrund") && !log.Has("Verloren")
            && !log.Has("Volltonfarbe RGB") && !log.Has("enthält keinen Hintergrund") && !log.Has("enthält keine Design-Einstellungen")
            && Wallpaper.ReadColor(UserWallpaper.Read(Microsoft.Win32.Registry.CurrentUser).Color) == (12, 34, 56), log.Text);

        // If the tool runs under another account: only register it, Windows shows it after sign-in.
        var foreign = UserWallpaper.SetColor(Microsoft.Win32.Registry.CurrentUser, isOwnUser: false, (40, 40, 40), profile);
        Check("other account: registered, without going through Explorer", foreign.Registered && foreign.ExplorerError == "Tool läuft unter einem anderen Konto", foreign.ExplorerError);

        // Black desktop where an image was expected: Verify also looks at the screen.
        UserWallpaper.SetColor(Microsoft.Win32.Registry.CurrentUser, isOwnUser: true, (0, 0, 0), profile);
        Thread.Sleep(1500);
        var black = UserWallpaper.Verify(new WallpaperState(@"C:\Bilder\Urlaub.png", "0 0 0", 0, "10", "0", Array.Empty<string>()), German);
        Console.WriteLine($"         check for a black desktop: {black ?? "(screen not mostly black)"}");
        Check("black desktop instead of the image: detected (or screen not black)", black is null || black.Contains("schwarz statt des Bildes"), black);
        var screen = DesktopScreenshot.CaptureVirtualScreen();
        bool expected = DesktopScreenshot.ColorShare(screen.Bgra, (0, 0, 0), 10) >= 0.5;
        Check("screen mostly black? - like a screenshot of its own", UserWallpaper.IsScreenBlack() == expected, expected.ToString());

        // Apply a theme without a known user (directly through explorer.exe) - and with one that does not exist.
        var current = UserWallpaper.ThemeFilePath(Microsoft.Win32.Registry.CurrentUser, profile);
        if (current is not null && File.Exists(current))
        {
            var copy = Path.Combine(Path.GetDirectoryName(current)!, WindowsDesign.NewFileName());
            File.Copy(current, copy);
            var since = DateTime.Now;
            var (ok, error) = WindowsDesign.Apply(copy, null).GetAwaiter().GetResult();
            Check("design without a known user: directly through explorer.exe", ok, error);
            Thread.Sleep(4000);
            WindowsDesign.CloseSettings(since);
            var (ok2, error2) = WindowsDesign.Apply(copy, @"NIEMAND\gibt-es-nicht").GetAwaiter().GetResult();
            Check("design for an unknown user: rejected, with a reason", !ok2 && !string.IsNullOrWhiteSpace(error2), error2);
        }

        log.Clear();
        d.ImportDesign().Wait();
        Check("own design restored: settings applied", log.Has("[ERFOLG] Design-Einstellungen übernommen"), log.Text);
        log.Clear();
        d.ImportFonts().Wait();
        var installedFont = Path.Combine(fontTarget, "DaSiTest.ttf");
        try
        {
            Check("own fonts restored: the font installed and loaded",
                log.Has("Schriftart(en) für alle Benutzer installiert") && log.Has("DaSi Testschrift") && File.Exists(installedFont)
                && Microsoft.Win32.Registry.CurrentUser.OpenSubKey(fontTestKey)?.GetValue(testFontName) as string == installedFont, log.Text);
            using var again = TestFonts();
            var source = Path.Combine(DesignSettings.FontFiles(backup), "DaSiTest.ttf");
            Check("a font that is already there stays as it is",
                UserFonts.Install(source, new FontEntry { Name = testFontName, File = "DaSiTest.ttf" }, again).Outcome == UserFonts.Outcome.Present);
            var nowhere = new UserFonts.Target(Path.Combine(root, "echt", "gibt-es-nicht"), again.Key, Load: false);
            var (failedOutcome, failedError) = UserFonts.Install(source, new FontEntry { Name = "Nirgends (TrueType)", File = "DaSiTest.ttf" }, nowhere);
            Check("font cannot be copied: failed, with a reason, not listed",
                failedOutcome == UserFonts.Outcome.Failed && !string.IsNullOrWhiteSpace(failedError) && again.Key.GetValue("Nirgends (TrueType)") is null, failedError);
        }
        finally
        {
            // Everything the restore loaded - also fonts the test computer itself has installed.
            foreach (var f in Directory.GetFiles(fontTarget)) UserFonts.Unload(f);
            UserFonts.Announce();
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\DaSiTest", throwOnMissingSubKey: false);
        }
        try { File.Delete(imageNew); } catch { }
    }

    /// <summary>Icons and taskbar on the real desktop - restarts Explorer, so it runs at the very end.</summary>
    private static void IconsOnRealDesktop(string root)
    {
        if (!OperatingSystem.IsWindows()) return;
        Console.WriteLine("\n== Backup service on the real desktop: icons and taskbar ==");
        var c = new CancellationTokenState();
        var log = new CapturedLog();
        var d = new BackupService(new ProcessRunner(c), c, log.Write)
        {
            SourcePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            BackupPath = Path.Combine(root, "echt", "Symbole"),
        };
        // Without the profile the desktop's shortcuts go into the backup with the icons -
        // not its folders and files: a shortcut to a letter in the profile, one to a
        // program in the profile, an Internet shortcut, a note and a folder.
        var realDesktop = BackupService.ProfileDesktop(d.SourcePath);
        Directory.CreateDirectory(realDesktop);
        var note = Path.Combine(realDesktop, "DaSi-Testnotiz.txt");
        var folderOnDesktop = Path.Combine(realDesktop, "DaSiTest-Ordner");
        var letterFolder = Path.Combine(d.SourcePath, "DaSiTest-Briefe");
        var letter = Path.Combine(letterFolder, "Brief.txt");
        var link = Path.Combine(realDesktop, "DaSi-Testbrief.lnk");
        var programLink = Path.Combine(realDesktop, "DaSi-Testprogramm.lnk");
        var webLink = Path.Combine(realDesktop, "DaSi-Testseite.url");
        Directory.CreateDirectory(letterFolder);
        Directory.CreateDirectory(folderOnDesktop);
        File.WriteAllText(Path.Combine(folderOnDesktop, "gross.bin"), "viel");
        File.WriteAllText(note, "Notiz");
        File.WriteAllText(letter, "Brief");
        File.WriteAllText(webLink, "[InternetShortcut]\r\nURL=https://example.test/\r\n");
        Shortcut.Create(link, letter);
        Shortcut.Create(programLink, Path.Combine(letterFolder, "Programm.exe"));
        Console.WriteLine($"         desktop: {realDesktop}");
        // Explorer shows new files on the desktop only after a moment - before that
        // they are not among the icon positions read for the backup.
        // Explorer on a test machine may not notice them by itself - "Refresh" as from
        // the desktop's context menu.
        static void RefreshDesktop()
        {
            var t = new Thread(() => { try { using var view = DesktopIcons.OpenDesktop(); view.Refresh(); } catch { /* no desktop */ } });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
        }
        var shown = false;
        for (var wait = Stopwatch.StartNew(); !shown && wait.Elapsed < TimeSpan.FromSeconds(20); Thread.Sleep(500))
        {
            if (wait.ElapsedMilliseconds % 4000 < 500) RefreshDesktop();
            try
            {
                var icons = DesktopIcons.Read(Environment.MachineName, Environment.UserName).Icons;
                shown = new[] { "DaSi-Testnotiz", "DaSiTest-Ordner", "DaSi-Testbrief", "DaSi-Testprogramm", "DaSi-Testseite" }
                    .All(n => icons.Any(i => i.Name.StartsWith(n, StringComparison.OrdinalIgnoreCase)));
            }
            catch { /* the desktop is not ready yet */ }
        }
        Console.WriteLine($"         test files shown on the desktop: {shown}");

        d.BackupDesktopIcons().Wait();
        Check("real icons: backed up or empty desktop reported",
            log.Has("Desktop-Symbolen gesichert") || log.Has("keine Symbole"), log.Text);
        var savedDesktop = DesktopFiles.BackupFolder(d.BackupPath);
        Check("without the profile: the shortcuts (.lnk, .url) backed up with the icons, with a warning",
            log.Has("[WARNUNG] Das Windows-Benutzerprofil wird nicht gesichert") && log.Has("Verknüpfung(en) vom Desktop gesichert")
            && File.Exists(Path.Combine(savedDesktop, "DaSi-Testbrief.lnk")) && File.Exists(Path.Combine(savedDesktop, "DaSi-Testprogramm.lnk"))
            && File.Exists(Path.Combine(savedDesktop, "DaSi-Testseite.url")), log.Text);
        Check("without the profile: no folders and files - only with the profile, and named",
            !File.Exists(Path.Combine(savedDesktop, "DaSi-Testnotiz.txt")) && !Directory.Exists(Path.Combine(savedDesktop, "DaSiTest-Ordner"))
            && log.Has("Ordner und Dateien auf dem Desktop werden nur mit dem Benutzerprofil gesichert")
            && log.Has("sind nicht in dieser Sicherung") && log.Has("DaSi-Testnotiz.txt") && log.Has("DaSiTest-Ordner"), log.Text);
        var affectedLine = log.Lines.FirstOrDefault(l => l.Contains("Voraussichtlich betroffen")) ?? "";
        Check("without the profile: icons partly not working - the shortcut to data named, not the one to a program",
            log.Has("funktionieren nach der Wiederherstellung aber teilweise nicht") && affectedLine.Contains("DaSi-Testbrief")
            && !affectedLine.Contains("DaSi-Testprogramm"), log.Text);

        // With the profile: no copy - and one from an earlier backup into the same folder goes.
        var withProfile = new BackupService(new ProcessRunner(c), c, log.Write)
        {
            SourcePath = d.SourcePath, BackupPath = Path.Combine(root, "echt", "SymboleMitProfil"), BacksUpProfile = true,
        };
        Directory.CreateDirectory(DesktopFiles.BackupFolder(withProfile.BackupPath));
        log.Clear();
        withProfile.BackupDesktopIcons().Wait();
        Check("with the profile: the desktop files are not copied, no warning",
            !log.Has("wird nicht gesichert") && !log.Has("vom Desktop gesichert") && !Directory.Exists(DesktopFiles.BackupFolder(withProfile.BackupPath)), log.Text);

        // The backup target on the desktop itself: it must not copy itself into itself.
        var onDesktop = new BackupService(new ProcessRunner(c), c, log.Write)
        {
            SourcePath = d.SourcePath, BackupPath = Path.Combine(realDesktop, "DaSiTest-Sicherung"),
        };
        try
        {
            log.Clear();
            onDesktop.BackupDesktopIcons().Wait();
            var copied = DesktopFiles.BackupFolder(onDesktop.BackupPath);
            Check("backup target on the desktop: the shortcuts, not the backup itself (not even named)",
                File.Exists(Path.Combine(copied, "DaSi-Testbrief.lnk")) && !Directory.Exists(Path.Combine(copied, "DaSiTest-Sicherung"))
                && !log.Has("DaSiTest-Sicherung,") && !log.Has("DaSiTest-Sicherung."), log.Text);
        }
        finally
        {
            try { Directory.Delete(onDesktop.BackupPath, recursive: true); } catch { /* the temp cleanup of the test computer */ }
        }

        // As if the backup came from another computer, "ALTER-PC": the backed-up shortcut
        // refers to it for link tracking - and a shortcut from an earlier restore
        // already on the desktop as well.
        var oldLink = Path.Combine(realDesktop, "DaSi-Altverknuepfung.lnk");
        var backedUpPath = Path.Combine(savedDesktop, "DaSi-Testbrief.lnk");
        var backedUpLink = File.ReadAllBytes(backedUpPath);
        var trackedHere = ShortcutFile.TrackedComputer(backedUpLink);
        if (trackedHere is not null)
        {
            var at = backedUpLink.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(trackedHere));
            var renamed = (byte[])backedUpLink.Clone();
            Array.Clear(renamed, at, 16);
            System.Text.Encoding.ASCII.GetBytes("ALTER-PC").CopyTo(renamed, at);
            File.WriteAllBytes(oldLink, renamed);
            File.WriteAllBytes(backedUpPath, renamed);
        }

        // On the "new" computer the note and the shortcut are missing - and the letter it points to.
        File.Delete(note);
        File.Delete(link);
        File.Delete(programLink);
        File.Delete(webLink);
        Directory.Delete(folderOnDesktop, recursive: true);
        Directory.Delete(letterFolder, recursive: true);
        Check("real taskbar: backed up or nothing pinned", log.Has("Taskleiste gesichert") || log.Has("nichts angeheftet"), log.Text);

        // Alter the backup so that everything changes on the real desktop: another
        // grid, auto arrange, one more system icon.
        var folder = Path.Combine(d.BackupPath, DesktopIcons.FolderName);
        var layout = DesktopIcons.Load(DesktopIcons.FilePath(d.BackupPath)) ?? new DesktopLayout
        {
            Computer = Environment.MachineName, User = Environment.UserName, Created = DateTime.Now, Width = 1024, Height = 768,
            Icons = { new DesktopIcon("::{645FF040-5081-101B-9F08-00AA002F954E}", "Papierkorb", 20, 20) },
        };
        DesktopIcons.Save(Path.Combine(root, "echt", "SymboleOriginal", DesktopIcons.FolderName), layout);
        layout.SnapToGrid = !layout.SnapToGrid;
        layout.AutoArrange = true;
        layout.Icons.Add(new DesktopIcon("::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}", "Netzwerk", 120, 20));
        layout.Computer = "ALTER-PC";   // the computer of the backup
        DesktopIcons.Save(folder, layout);

        log.Clear();
        d.RestoreDesktopIcons().Wait();
        Check("real icons and taskbar restored", log.Has("Taskleiste wiederhergestellt") || log.Has("Desktop-Symbolen an ihre gesicherte Stelle gesetzt"), log.Text);
        Check("real desktop: grid switched as in the backup", log.Has("am Raster ausrichten"), log.Text);
        Check("real desktop: auto arrange on again", log.Has("so ist es jetzt auch hier"), log.Text);
        Check("real desktop: system icon 'Netzwerk' turned on", log.Has("Systemsymbole eingeschaltet") && log.Has("Netzwerk"), log.Text);
        Check("shortcuts back on the desktop before the icons are placed",
            File.Exists(link) && File.Exists(programLink) && File.Exists(webLink) && log.Has("Auf den Desktop gelegt") && log.Has("DaSi-Testbrief")
            && log.Text.IndexOf("Auf den Desktop gelegt", StringComparison.Ordinal) < log.Text.IndexOf("an ihre gesicherte Stelle", StringComparison.Ordinal), log.Text);
        // Only if Explorer showed them at backup time - otherwise they are not among the positions.
        if (shown)
            Check("folders and files of the old desktop: not restored, named as belonging to the profile",
                !File.Exists(note) && !Directory.Exists(folderOnDesktop) && log.Has("sind Ordner oder Dateien vom alten Desktop")
                && log.Has("DaSi-Testnotiz") && log.Has("DaSiTest-Ordner"), log.Text);
        else
            Console.WriteLine("         folders and files of the old desktop: Explorer did not show the test files - not checked here (SplitFoldersAndFiles is checked on its own)");
        Check("shortcut to data whose target is missing here: a warning, named", log.Has("zeigen hier ins Leere") && log.Has("DaSi-Testbrief"), log.Text);
        Console.WriteLine($"         computer in the backed-up shortcut: {trackedHere ?? "(none)"}");
        if (trackedHere is not null)
        {
            Check("shortcut already on the desktop that refers to the old computer: reference removed, said so",
                !ShortcutFile.RefersTo(File.ReadAllBytes(oldLink), "ALTER-PC") && log.Has("verwiesen noch auf den alten PC (ALTER-PC)")
                && log.Has("DaSi-Altverknuepfung"), log.Text);
            Check("restored shortcut: no reference to the old computer, target unchanged, said so",
                !ShortcutFile.RefersTo(File.ReadAllBytes(link), "ALTER-PC") && string.Equals(Shortcut.Read(link)?.Target, letter, StringComparison.OrdinalIgnoreCase)
                && log.Has("verweisen nicht mehr auf den alten PC (ALTER-PC)") && !log.Has("nennen den alten PC"),
                $"{Shortcut.Read(link)?.Target} | {log.Text}");
        }
        var programLine = log.Lines.FirstOrDefault(l => l.Contains("auf Programme, die hier (noch) nicht installiert sind")) ?? "";
        var dataLine = log.Lines.FirstOrDefault(l => l.Contains("zeigen hier ins Leere")) ?? "";
        Check("shortcut to a program not installed yet: only a notice, not among the warnings",
            programLine.TrimStart().StartsWith("[INFO]", StringComparison.Ordinal) && programLine.Contains("DaSi-Testprogramm") && !dataLine.Contains("DaSi-Testprogramm"), log.Text);
        if (log.Has("Taskleiste wiederhergestellt"))
        {
            Check("real taskbar: checked after the restart, everything kept", !log.Has("nicht übernommen") && !log.Has("übernimmt die gesicherten"), log.Text);
            Check("real taskbar: checked on the taskbar, all icons there",
                (log.Has("Die Taskleiste zeigt") || log.Has("ließ sich nicht nachsehen")) && !log.Has("zeigt diese angehefteten Symbole nicht"), log.Text);
        }

        // What the taskbar shows: an icon is missing although the program is
        // there - or the taskbar cannot be read.
        if (Taskbar.Load(d.BackupPath) is { Taskband.Count: > 0 } loadedTaskbar
            && Taskbar.Entries(Taskbar.Favorites(loadedTaskbar.Taskband), loadedTaskbar.Shortcuts) is { Count: > 1 } entries
            && entries[0].AppId is { } onlyThis)
        {
            d.TaskbarCheckDelay = TimeSpan.FromSeconds(1);
            d.ReadTaskbarView = () => new HashSet<string> { onlyThis };
            log.Clear();
            d.RestoreDesktopIcons().Wait();
            Check("taskbar does not show an icon: error with name and ID instead of success",
                log.Has("[FEHLER] Die Taskleiste zeigt diese angehefteten Symbole nicht") && !log.Has("[ERFOLG] Taskleiste wiederhergestellt"), log.Text);
            d.ReadTaskbarView = () => null;
            log.Clear();
            d.RestoreDesktopIcons().Wait();
            Check("taskbar not readable: notice, success anyway", log.Has("ließ sich nicht nachsehen") && log.Has("[ERFOLG] Taskleiste wiederhergestellt"), log.Text);
            d.ReadTaskbarView = null;
        }

        // Windows fills the taskbar by itself after the restart (as at one user's):
        // write once more, then an error instead of "success".
        if (Taskbar.Load(d.BackupPath) is { Taskband.Count: > 0 })
        {
            log.Clear();
            d.TaskbarCheckDelay = TimeSpan.FromSeconds(1);
            d.RereadFavorites = () => null;
            d.RestoreDesktopIcons().Wait();
            d.RereadFavorites = null;
            Check("taskbar not kept: written again, then error instead of success",
                log.Has("[WARNUNG] Windows hat die Taskleiste nach dem Neustart selbst neu belegt") && log.Count("Explorer startet kurz neu") == 1
                && log.Has("[FEHLER] Windows übernimmt die gesicherten Taskleisten-Symbole nicht") && !log.Has("[ERFOLG] Taskleiste wiederhergestellt"), log.Text);
        }

        // And back to how it was.
        var isRestore = new BackupService(new ProcessRunner(c), c, log.Write)
        {
            SourcePath = d.SourcePath,
            BackupPath = Path.Combine(root, "echt", "SymboleOriginal"),
        };
        isRestore.RestoreDesktopIcons().Wait();
        foreach (var f in new[] { note, link, programLink, webLink, oldLink })
            try { File.Delete(f); } catch { /* the temp cleanup of the test computer */ }
    }

    /// <summary>
    /// PrintBrm restores most objects and names single ones it could not
    /// restore - built like the output of a real restore (2026-11-29), with
    /// made-up names. Exit code 0 even so.
    /// </summary>
    private static void PrintBrmPartialRestore()
    {
        Console.WriteLine("\n== PrintBrm: single objects not restored ==");
        const string bar = "                                        ";
        var german = string.Join("\r\n",
            "Vorgang: Wiederherstellung",
            "Zielserver: lokaler Computer",
            @"Zieldateipfad: C:\Temp\WDST_Printers.printerExport.",
            "Überschreibungsmodus: neue Einstellungen erzwingen",
            "",
            "DRUCKERWARTESCHLANGEN",
            "Fax-Programm",
            "EMPFANG",
            "OneNote for Windows 10",
            "Kopierer Buero",
            "DRUCKERTREIBER",
            "Fax-Programm Treiber, Windows x64, None",
            "Microsoft Software Printer Driver, Windows x64, None",
            "Testdrucker KX, Windows x64, None",
            "DRUCKERPORTS",
            "10.0.0.20, TCP",
            "10.0.0.21, TCP",
            "",
            bar + "DRUCKERTREIBER WERDEN WIEDERHERGESTELLT...",
            "************ 0% ************" + bar + "Druckertreiber Microsoft Software Printer Driver, Windows x64, 4 wurde wiederhergestellt.",
            "************ 11% ************" + bar + "Fehler beim Wiederherstellen von Druckertreiber Fax-Programm Treiber, Windows x64, 3. Fehler 0x80070bb8",
            "************ 22% ************" + bar + "Druckertreiber Testdrucker KX, Windows x64, 3 wurde wiederhergestellt.",
            "************ 33% ************" + bar + "Druckeranschluss 10.0.0.20, TCP wurde wiederhergestellt.",
            "************ 44% ************" + bar + "Druckeranschluss 10.0.0.21, TCP wurde wiederhergestellt.",
            "************ 55% ************" + bar + "Fehler beim Wiederherstellen von Druckwarteschlange Fax-Programm. Fehler 0x80070705",
            "************ 66% ************" + bar + "Fehler beim Wiederherstellen von Druckwarteschlange OneNote for Windows 10. Fehler 0x80070709",
            "************ 77% ************" + bar + "Druckwarteschlange EMPFANG wurde wiederhergestellt.",
            "************ 88% ************" + bar + "Druckwarteschlange Kopierer Buero wurde wiederhergestellt.",
            "************ 100% ************",
            "Fehler beim Installieren folgender Objekte:",
            "",
            "",
            "DRUCKERWARTESCHLANGEN",
            "Fax-Programm\tFehler 0x80070705",
            "Der Druckertreiber ist unbekannt.",
            "",
            "OneNote for Windows 10\tFehler 0x80070709",
            "Der Druckername ist unzulässig.",
            "",
            "DRUCKERTREIBER",
            "Fax-Programm Treiber, Windows x64, None\tFehler 0x80070BB8",
            "Der angegebene Druckmonitor ist unbekannt.",
            "",
            "",
            "Ausführliche Informationen zu dem Fehler finden Sie im Ereignisprotokoll.",
            "",
            "",
            "Der Vorgang wurde erfolgreich abgeschlossen.");

        var clean = PrintBrmReport.Clean(german);
        Check("output cleaned: no progress bars, no runs of blanks, no double empty lines",
            !clean.Contains("****") && !clean.Contains("     ") && !clean.Contains("\n\n\n")
            && clean.Contains("\nFehler beim Wiederherstellen von Druckertreiber Fax-Programm Treiber, Windows x64, 3. Fehler 0x80070bb8\n"), clean);

        var r = PrintBrmReport.Parse(german);
        Check("listing: printers, drivers and ports with all names",
            r.Listed.Count == 3
            && r.Listed[0] is { Kind: PrintBrmReport.Kind.Printer, Items.Count: 4 }
            && r.Listed[1] is { Kind: PrintBrmReport.Kind.Driver, Items.Count: 3 }
            && r.Listed[2] is { Kind: PrintBrmReport.Kind.Port, Items.Count: 2 }
            && r.Listed[0].Items.Contains("EMPFANG"),
            string.Join(" | ", r.Listed.Select(x => $"{x.Heading}: {string.Join(", ", x.Items)}")));
        Check("summary: three objects with code and reason",
            r.Failed.Count == 3
            && r.Failed[0] is { Kind: PrintBrmReport.Kind.Printer, Name: "Fax-Programm", Code: "0x80070705", Reason: "Der Druckertreiber ist unbekannt." }
            && r.Failed[2] is { Kind: PrintBrmReport.Kind.Driver, Name: "Fax-Programm Treiber, Windows x64, None", Code: "0x80070bb8", Reason: "Der angegebene Druckmonitor ist unbekannt." },
            string.Join(" | ", r.Failed));
        Check("app printer of OneNote for Windows 10 recognized, others not",
            PrintBrmReport.IsAppPrinter(r.Failed[1]) && !PrintBrmReport.IsAppPrinter(r.Failed[0]) && !PrintBrmReport.IsAppPrinter(r.Failed[2]));

        var lines = PrintBrmReport.Describe(r)!;
        var text = string.Join("\n", lines);
        Check("partial: counted per kind instead of 'failed'",
            lines[0] == "[FEHLER] Drucker nur teilweise wiederhergestellt: 2 von 4 Druckern, 2 von 3 Treibern, alle 2 Anschlüsse. Nicht wiederhergestellt:", lines[0]);
        Check("partial: each object with its reason, without the 'None'",
            lines.Contains("    Drucker \"Fax-Programm\": Der Druckertreiber ist unbekannt. (0x80070705)")
            && lines.Contains("    Treiber \"Fax-Programm Treiber, Windows x64\": Der angegebene Druckmonitor ist unbekannt. (0x80070bb8)")
            && !text.Contains("\"OneNote for Windows 10\":"), text);
        Check("partial: remedy for the unknown print monitor, printers come along",
            text.Contains("Abhilfe bei 0x80070bb8") && text.Contains("hängen an diesen Treibern") && !text.Contains("Abhilfe bei 0x80070705"), text);
        Check("partial: OneNote app printer only as a note",
            lines.Count(z => z.StartsWith("[FEHLER]")) == 1 && lines.Any(z => z.StartsWith("[INFO] \"OneNote for Windows 10\" gehört zur alten OneNote-App")), text);

        // Only the OneNote app printer fails: a success.
        var onlyApp = PrintBrmReport.Describe(PrintBrmReport.Parse(string.Join("\n",
            "DRUCKERWARTESCHLANGEN", "Buero", "OneNote for Windows 10", "DRUCKERPORTS", "10.0.0.20, TCP", "",
            "Fehler beim Installieren folgender Objekte:", "", "DRUCKERWARTESCHLANGEN",
            "OneNote for Windows 10\tFehler 0x80070709", "Der Druckername ist unzulässig.")))!;
        Check("only the OneNote app printer: success with a note",
            onlyApp[0] == "[ERFOLG] Drucker wiederhergestellt: 1 von 2 Druckern, 1 Anschluss." && !onlyApp.Any(z => z.StartsWith("[FEHLER]")) && onlyApp.Count == 2,
            string.Join("\n", onlyApp));

        // Only a missing driver for a printer (no print monitor): the other remedy.
        var driverOnly = PrintBrmReport.Describe(PrintBrmReport.Parse(string.Join("\n",
            "DRUCKERWARTESCHLANGEN", "Buero", "", "Fehler beim Installieren folgender Objekte:", "", "DRUCKERWARTESCHLANGEN",
            "Buero\tFehler 0x80070705", "Der Druckertreiber ist unbekannt.")))!;
        Check("only a printer without its driver: remedy 'install the driver'",
            driverOnly[0] == "[FEHLER] Drucker nur teilweise wiederhergestellt: 0 von 1 Drucker. Nicht wiederhergestellt:"
            && driverOnly.Any(z => z.StartsWith("[INFO] Abhilfe bei 0x80070705")), string.Join("\n", driverOnly));

        // English Windows: "LISTING ..." in front of the listing, the summary
        // without it - the headings are matched by their end.
        var before = Localizer.I.Lang;
        try
        {
            Localizer.I.Lang = AppLang.En;
            var english = PrintBrmReport.Describe(PrintBrmReport.Parse(string.Join("\r\n",
                "Operation mode: restore", "", "LISTING PRINT QUEUES", "Fax", "Office", "LISTING PRINTER DRIVERS", "Fax Driver, Windows x64, None",
                "LISTING PRINTER PORTS", "FAX:, Local", "", "Failed to install the following objects:", "", "PRINT QUEUES",
                "Fax\tError 0x80070705", "The printer driver is unknown.", "", "PRINTER DRIVERS",
                "Fax Driver, Windows x64, None\tError 0x80070bb8", "The specified print monitor is unknown.", "",
                "The operation completed successfully.")))!;
            Check("English: counted and described",
                english[0] == "[ERROR] Printers only partly restored: 1 of 2 printers, 0 of 1 driver, 1 port. Not restored:"
                && english.Contains("    printer \"Fax\": The printer driver is unknown. (0x80070705)")
                && english.Any(z => z.StartsWith("[INFO] Remedy for 0x80070bb8")), string.Join("\n", english));
        }
        finally { Localizer.I.Lang = before; }

        // Seen 2026-12-30 on a fresh PC with another Windows build: the drivers
        // of Windows itself fail with 0x800b010a - they are there already. Both
        // printers and the Brother driver came back; that is a success.
        var inbox = string.Join("\r\n",
            "Vorgang: Wiederherstellung", "", "DRUCKERWARTESCHLANGEN", "OneNote (Desktop)", "Brother MFC-L2710DW series", "DRUCKERTREIBER",
            "Universal Print Class Driver, Windows x64, None", "Send to Microsoft OneNote 16 Driver, Windows x64, None",
            "Microsoft IPP Class Driver, Windows x64, None", "Brother MFC-L2710DW series, Windows x64, None",
            "Microsoft enhanced Point and Print compatibility driver, Windows NT x86, None", "DRUCKERPORTS", "BRN3C2AF4FA87D9, TCP", "",
            "DRUCKERTREIBER WERDEN WIEDERHERGESTELLT...",
            "Fehler beim Wiederherstellen von Druckertreiber Universal Print Class Driver, Windows x64, 4. Fehler 0x800b010a",
            "************ 100% ************", "", "Fehler beim Installieren folgender Objekte:", "", "DRUCKERTREIBER",
            "Universal Print Class Driver, Windows x64, None\tFehler 0x800b010a",
            "Eine Zertifikatkette zu einer vertrauenswürdigen Stammzertifizierungsstelle konnte nicht aufgebaut werden.", "",
            "Microsoft IPP Class Driver, Windows x64, None\tFehler 0x800b010a",
            "Eine Zertifikatkette zu einer vertrauenswürdigen Stammzertifizierungsstelle konnte nicht aufgebaut werden.", "",
            "Microsoft enhanced Point and Print compatibility driver, Windows NT x86, None\tFehler 0x800b010a",
            "Eine Zertifikatkette zu einer vertrauenswürdigen Stammzertifizierungsstelle konnte nicht aufgebaut werden.", "",
            "Der Vorgang wurde erfolgreich abgeschlossen.");
        var asked = new List<string>();
        var here = PrintBrmReport.Describe(PrintBrmReport.Parse(inbox), (name, environment) =>
        {
            asked.Add($"{name} | {environment}");
            return name != "Microsoft enhanced Point and Print compatibility driver";
        })!;
        Check("drivers that are here already: no error, counted as back",
            here[0] == "[FEHLER] Drucker nur teilweise wiederhergestellt: alle 2 Drucker, 4 von 5 Treibern, 1 Anschluss. Nicht wiederhergestellt:"
            && here.Contains("    Treiber \"Microsoft enhanced Point and Print compatibility driver, Windows NT x86\": Eine Zertifikatkette zu einer vertrauenswürdigen Stammzertifizierungsstelle konnte nicht aufgebaut werden. (0x800b010a)")
            && !here.Any(z => z.StartsWith("    Treiber \"Universal Print Class Driver")), string.Join("\n", here));
        Check("drivers that are here already: named once as harmless",
            here.Contains("[INFO] 2 Treiber sind auf diesem PC schon vorhanden, meist gehören sie zu Windows selbst - dass PrintBrm sie aus der Sicherung "
                          + "nicht noch einmal einspielen konnte (0x800b010a), schadet nicht: Universal Print Class Driver, Microsoft IPP Class Driver."),
            string.Join("\n", here));
        Check("drivers: asked with name and environment, printers not",
            asked.SequenceEqual(new[] { "Universal Print Class Driver | Windows x64", "Microsoft IPP Class Driver | Windows x64",
                                         "Microsoft enhanced Point and Print compatibility driver | Windows NT x86" }), string.Join(" / ", asked));
        var allHere = PrintBrmReport.Describe(PrintBrmReport.Parse(inbox), (_, _) => true)!;
        Check("all failed drivers are here: a success",
            allHere[0] == "[ERFOLG] Drucker wiederhergestellt: alle 2 Drucker, alle 5 Treiber, 1 Anschluss." && !allHere.Any(z => z.StartsWith("[FEHLER]"))
            && allHere.Any(z => z.StartsWith("[INFO] 3 Treiber sind auf diesem PC schon vorhanden")), string.Join("\n", allHere));
        Check("without the check: as before",
            PrintBrmReport.Describe(PrintBrmReport.Parse(inbox))![0].StartsWith("[FEHLER] Drucker nur teilweise wiederhergestellt: alle 2 Drucker, 2 von 5 Treibern"));
        Check("driver: name and environment taken apart",
            PrintBrmReport.DriverIdentity("Universal Print Class Driver, Windows x64, None") == ("Universal Print Class Driver", "Windows x64")
            && PrintBrmReport.DriverIdentity("Treiber, mit Komma, Windows NT x86, 3") == ("Treiber, mit Komma", "Windows NT x86")
            && PrintBrmReport.DriverIdentity("Buero") is null && PrintBrmReport.DriverIdentity("A, B, C") is null);
        Check("driver on this PC: an invented one is not there",
            !PrintBrmReport.DriverInstalled("DaSi Pruefung gibt es nicht", "Windows x64") && !PrintBrmReport.DriverInstalled("a\\b", "Windows x64"));

        // Without single objects (success, or an unusable file): no report -
        // the restore judges as before.
        Check("nothing failed / whole restore failed: no partial report",
            PrintBrmReport.Describe(PrintBrmReport.Parse("Operation mode: restore\nSuccessfully finished operation.")) is null
            && PrintBrmReport.Describe(PrintBrmReport.Parse("Betriebsmodus: Wiederherstellen\nFolgender Fehler ist aufgetreten: 0x80070002.\nDas System kann die Datei nicht finden.")) is null
            && PrintBrmReport.Describe(PrintBrmReport.Parse(null)) is null && PrintBrmReport.Clean(null) == "");
    }
}
