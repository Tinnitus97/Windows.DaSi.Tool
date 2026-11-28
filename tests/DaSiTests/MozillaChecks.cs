using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DaSiTesting;
using WindowsDaSiTool.Services;

namespace DaSiTests;

/// <summary>
/// Firefox/Thunderbird: which profile does the program pick after a restore?
/// Reason: the old PC ran the 32-bit Firefox, on the new one winget
/// installed the 64-bit Firefox - into a different folder. The restored
/// profile belonged to the old installation, and Firefox created an empty
/// "default-release".
/// </summary>
internal static partial class Program
{
    /// <summary>Like Firefox - only with a process name of its own, so no real Firefox is closed.</summary>
    private static readonly AppEntry TestFox =
        new(BackupItem.Firefox, "Testfuchs", @"AppData\Roaming\DaSiTest\Testfuchs", "dasi-testfuchs", "DaSi.Testfuchs", false);

    private const string Fx64 = @"C:\Program Files\Mozilla Firefox";
    private const string Fx32 = @"C:\Program Files (x86)\Mozilla Firefox";

    /// <summary>profiles.ini as a PC with 32-bit Firefox writes it: two profiles, the newer one belongs to the installation.</summary>
    private const string ProfilesIniOld =
        "[InstallE7CF176E110C211B]\r\nDefault=Profiles/neu0abcd.default\r\nLocked=1\r\n\r\n"
        + "[Profile1]\r\nName=default\r\nIsRelative=1\r\nPath=Profiles/neu0abcd.default\r\n\r\n"
        + "[Profile0]\r\nName=uralt\r\nIsRelative=1\r\nPath=Profiles/alt0abcd.default\r\nDefault=1\r\n\r\n"
        + "[General]\r\nStartWithLastProfile=1\r\nVersion=2\r\n\r\n"
        + "[BackgroundTasksProfiles]\r\nMozillaBackgroundTask-E7CF176E110C211B-backgroundupdate=abc.MozillaBackgroundTask\r\n";

    /// <summary>
    /// As at the user's: the default profile belongs - locked - to the 32-bit
    /// installation. A 64-bit Firefox must not take it over.
    /// </summary>
    private const string ProfilesIniLocked =
        "[InstallE7CF176E110C211B]\r\nDefault=Profiles/neu0abcd.default\r\nLocked=1\r\n\r\n"
        + "[Profile1]\r\nName=alt\r\nIsRelative=1\r\nPath=Profiles/alt0abcd.default\r\n\r\n"
        + "[Profile0]\r\nName=default-esr\r\nIsRelative=1\r\nPath=Profiles/neu0abcd.default\r\nDefault=1\r\n\r\n"
        + "[General]\r\nStartWithLastProfile=1\r\nVersion=2\r\n";

    private static string MozillaData(string ordner, string profilesIni, params (string Profile, DateTime Used)[] profile)
    {
        Directory.CreateDirectory(ordner);
        File.WriteAllText(Path.Combine(ordner, "profiles.ini"), profilesIni);
        File.WriteAllText(Path.Combine(ordner, "installs.ini"), "[E7CF176E110C211B]\r\nDefault=Profiles/neu0abcd.default\r\nLocked=1\r\n");
        foreach (var (p, benutzt) in profile)
        {
            var prefs = Path.Combine(ordner, "Profiles", p, "prefs.js");
            WriteFile(prefs, "user_pref(\"browser.startup.homepage\", \"https://dasi.example/\");");
            File.SetLastWriteTimeUtc(prefs, benutzt);
        }
        return ordner;
    }

    private static void MozillaCheck(string root)
    {
        Console.WriteLine("\n== Firefox/Thunderbird: Standardprofil der Installation ==");

        // The hash of an installation - as Firefox computes it. The first three
        // appear like this in profiles.ini of real computers; the others cover
        // every length (CityHash computes differently depending on the length) and
        // are checked against a real Firefox on the Windows runner.
        var erwartet = new (string Path, string Key)[]
        {
            (Fx64, "308046B0AF4A39CB"),
            (Fx32, "E7CF176E110C211B"),
            (@"C:\Program Files\Mozilla Thunderbird", "D78BF5DD33499EC2"),
            ("", "9AE16A3B2F90404F"),
            ("C", "6525C1F6669778F7"),
            (@"C:\F", "AD659CE199305044"),
            (@"C:\FFox", "92E5C30BE11667B2"),
            (@"C:\Firefox-1", "97DC4BE029CCCE39"),
            (@"C:\Users\Anwender\AppData\Local\Mozilla Firefox", "C6B16A5DF0475837"),
            (@"C:\Users\Anwender\AppData\Local\Mozilla Firefox\eine sehr lange Pfadangabe", "284924C2B5A43C77"),
            (@"C:\Users\Anwender\AppData\Local\Mozilla Firefox\eine sehr lange Pfadangabe mit noch mehr Zeichen fuer eine dritte Runde", "464C29FAAA5A2DB8"),
        };
        foreach (var (pfad, schluessel) in erwartet)
            Check($"Schluessel von \"{pfad}\"", MozillaProfile.InstallHash(pfad) == schluessel, MozillaProfile.InstallHash(pfad));
        Check("Programme mit Mozilla-Profilverwaltung", MozillaProfile.ProgramOf(AppCatalog.Firefox) == ("firefox.exe", "Mozilla Firefox")
            && MozillaProfile.ProgramOf(AppCatalog.Thunderbird) == ("thunderbird.exe", "Mozilla Thunderbird") && MozillaProfile.ProgramOf(AppCatalog.Chrome) is null);
        Check("alter Ort aus dem Schluessel: 32-Bit-Firefox", MozillaProfile.KnownLocation("E7CF176E110C211B", "Mozilla Firefox", @"C:\Users\Anwender") == Fx32);
        Check("alter Ort unbekannt", MozillaProfile.KnownLocation("0123456789ABCDEF", "Mozilla Firefox", @"C:\Users\Anwender") is null);

        // The user's case: backup from the 32-bit Firefox, 64 bit here.
        var jetzt = DateTime.UtcNow;
        var daten = MozillaData(Path.Combine(root, "mozilla", "fall"), ProfilesIniOld,
                                 ("neu0abcd.default", jetzt.AddDays(-1)), ("alt0abcd.default", jetzt.AddYears(-3)));
        var erg = MozillaProfile.Adjust(daten, new[] { Fx64 });
        var ini = MozillaProfile.Ini.Read(File.ReadAllText(Path.Combine(daten, "profiles.ini")));
        Check("das Profil der alten Installation gewaehlt", erg.Profile == "Profiles/neu0abcd.default" && erg.Name == "default", erg.Profile);
        Check("Eintrag fuer das 64-Bit-Firefox: Profil, gesperrt",
            ini.Value("Install308046B0AF4A39CB", "Default") == "Profiles/neu0abcd.default" && ini.Value("Install308046B0AF4A39CB", "Locked") == "1");
        Check("Eintrag der alten Installation entfernt", ini.Value("InstallE7CF176E110C211B", "Default") is null);
        Check("Default=1 beim gewaehlten Profil, nicht mehr beim alten",
            ini.Value("Profile1", "Default") == "1" && ini.Value("Profile0", "Default") is null);
        Check("uebrige Abschnitte unveraendert", ini.Value("General", "Version") == "2" && ini.Value("Profile0", "Path") == "Profiles/alt0abcd.default"
            && ini.Value("BackgroundTasksProfiles", "MozillaBackgroundTask-E7CF176E110C211B-backgroundupdate") == "abc.MozillaBackgroundTask");
        Check("Zeilenende bleibt (CRLF)", File.ReadAllText(Path.Combine(daten, "profiles.ini")).Contains("\r\n"));
        var installs = MozillaProfile.Ini.Read(File.ReadAllText(Path.Combine(daten, "installs.ini")));
        Check("installs.ini: dieselbe Installation, nur der Schluessel als Name",
            installs.Sections.Count == 1 && installs.Value("308046B0AF4A39CB", "Default") == "Profiles/neu0abcd.default" && installs.Value("308046B0AF4A39CB", "Locked") == "1");
        Check("alte und neue Installationen im Ergebnis", erg.OldKeys.SequenceEqual(new[] { "E7CF176E110C211B" })
            && erg.Current.Single() == (Fx64, "308046B0AF4A39CB") && !erg.AlreadyMatching);

        // The same installation as on the old PC: nothing new - "as before".
        var gleich = MozillaData(Path.Combine(root, "mozilla", "gleich"), ProfilesIniOld, ("neu0abcd.default", jetzt));
        Check("gleiche Installation: schon passend", MozillaProfile.Adjust(gleich, new[] { Fx32 }).AlreadyMatching);

        // Several installations (64 bit and user-only) - both get the profile.
        var zwei = MozillaData(Path.Combine(root, "mozilla", "zwei"), ProfilesIniOld, ("neu0abcd.default", jetzt));
        var nurBenutzer = @"C:\Users\Anwender\AppData\Local\Mozilla Firefox";
        var ergZwei = MozillaProfile.Adjust(zwei, new[] { Fx64, nurBenutzer, Fx64 });
        var iniZwei = MozillaProfile.Ini.Read(File.ReadAllText(Path.Combine(zwei, "profiles.ini")));
        Check("zwei Installationen: beide eingetragen, doppelte einmal",
            ergZwei.Current.Count == 2 && iniZwei.Value("InstallC6B16A5DF0475837", "Default") == "Profiles/neu0abcd.default"
            && iniZwei.Sections.Count(a => a.Name.StartsWith("Install")) == 2);

        // Several installations on the old PC with different profiles: the most recently used one.
        var mehrere = MozillaData(Path.Combine(root, "mozilla", "mehrere"),
            "[InstallE7CF176E110C211B]\nDefault=Profiles/alt0abcd.default\nLocked=1\n\n[Install308046B0AF4A39CB]\nDefault=Profiles/neu0abcd.default\nLocked=1\n\n"
            + "[Profile0]\nName=a\nIsRelative=1\nPath=Profiles/alt0abcd.default\n\n[Profile1]\nName=b\nIsRelative=1\nPath=Profiles/neu0abcd.default\n\n[General]\nStartWithLastProfile=1\n",
            ("alt0abcd.default", jetzt), ("neu0abcd.default", jetzt.AddDays(-30)));
        Check("mehrere alte Installationen: das zuletzt benutzte Profil",
            MozillaProfile.Adjust(mehrere, new[] { Fx64 }).Profile == "Profiles/alt0abcd.default");
        Check("Zeilenende bleibt (LF)", !File.ReadAllText(Path.Combine(mehrere, "profiles.ini")).Contains('\r'));

        // Before Firefox 67: no installations, Default=1 decides.
        var vor67 = MozillaData(Path.Combine(root, "mozilla", "vor67"),
            "[General]\nStartWithLastProfile=1\n\n[Profile0]\nName=default\nIsRelative=1\nPath=Profiles/alt0abcd.default\nDefault=1\n\n[Profile1]\nName=test\nIsRelative=1\nPath=Profiles/neu0abcd.default\n",
            ("alt0abcd.default", jetzt.AddYears(-1)), ("neu0abcd.default", jetzt));
        Check("vor Firefox 67: das Profil mit Default=1", MozillaProfile.Adjust(vor67, new[] { Fx64 }).Profile == "Profiles/alt0abcd.default");

        // Neither an installation nor Default=1: the most recently used one.
        var ohne = MozillaData(Path.Combine(root, "mozilla", "ohne"),
            "; von Hand bearbeitet\n[Profile0]\nName=a\nIsRelative=1\nPath=Profiles/alt0abcd.default\nunsinn ohne Gleichheitszeichen\n\n[Profile1]\nName=b\nIsRelative=1\nPath=Profiles/neu0abcd.default\n",
            ("alt0abcd.default", jetzt.AddYears(-1)), ("neu0abcd.default", jetzt));
        Check("ohne Standard: das zuletzt benutzte Profil", MozillaProfile.Adjust(ohne, new[] { Fx64 }).Profile == "Profiles/neu0abcd.default");

        // Absolute profile path (IsRelative=0).
        var absolutOrdner = Path.Combine(root, "mozilla", "woanders", "profil");
        WriteFile(Path.Combine(absolutOrdner, "prefs.js"));
        var absolut = MozillaData(Path.Combine(root, "mozilla", "absolut"),
            $"[Profile0]\nName=extern\nIsRelative=0\nPath={absolutOrdner}\nDefault=1\n");
        Check("absoluter Profilpfad", MozillaProfile.Adjust(absolut, new[] { Fx64 }).Profile == absolutOrdner);

        // No Firefox on this PC: register no installation, but make the profile
        // the default - Firefox takes it over at first start.
        var keiner = MozillaData(Path.Combine(root, "mozilla", "keiner"), ProfilesIniOld, ("neu0abcd.default", jetzt));
        var ergKeiner = MozillaProfile.Adjust(keiner, Array.Empty<string>());
        var iniKeiner = MozillaProfile.Ini.Read(File.ReadAllText(Path.Combine(keiner, "profiles.ini")));
        Check("keine Installation: keine Eintraege, installs.ini weg, Profil Standard",
            ergKeiner.Current.Count == 0 && !ergKeiner.AlreadyMatching && !iniKeiner.Sections.Any(a => a.Name.StartsWith("Install"))
            && !File.Exists(Path.Combine(keiner, "installs.ini")) && iniKeiner.Value("Profile1", "Default") == "1");
        File.Delete(Path.Combine(keiner, "profiles.ini"));
        Check("keine profiles.ini: nichts zu tun", MozillaProfile.Adjust(keiner, new[] { Fx64 }).Profile is null);

        // The profile is missing from the data folder: touch nothing.
        var leer = MozillaData(Path.Combine(root, "mozilla", "leer"), ProfilesIniOld);
        var vorher = File.ReadAllText(Path.Combine(leer, "profiles.ini"));
        var ergLeer = MozillaProfile.Adjust(leer, new[] { Fx64 });
        Check("Profilordner fehlt: unveraendert", ergLeer.Profile is null && ergLeer.OldKeys.Count == 1
            && File.ReadAllText(Path.Combine(leer, "profiles.ini")) == vorher);
    }

    /// <summary>Like Thunderbird - a process name of its own, so no real Thunderbird is closed.</summary>
    private static readonly AppEntry TestBird =
        new(BackupItem.Thunderbird, "Testvogel", @"AppData\Roaming\DaSiTest\Testvogel", "dasi-testvogel", "DaSi.Testvogel", false);

    /// <summary>An installation folder with application.ini, the way Firefox creates it.</summary>
    private static string FakeInstallation(string ordner, string version, string buildId)
    {
        Directory.CreateDirectory(ordner);
        File.WriteAllText(Path.Combine(ordner, "application.ini"), $"[App]\r\nVendor=Mozilla\r\nName=Firefox\r\nVersion={version}\r\nBuildID={buildId}\r\n");
        return ordner;
    }

    /// <summary>
    /// What ties a profile to the old PC besides profiles.ini - ideas from
    /// MozBackup: a newer version (Firefox rejects the profile), paths of the
    /// old user in prefs.js, mail outside the profile.
    /// </summary>
    private static void MozillaMaintenanceCheck(string root)
    {
        Console.WriteLine("\n== Firefox/Thunderbird: Fassung, Pfade, Mails ausserhalb ==");
        Check("LastVersion zerlegen", MozillaProfile.LastVersion("146.0.1_20261120123456/20261120123456") == ("146.0.1", "20261120123456")
            && MozillaProfile.LastVersion("146.0") == ("146.0", "") && MozillaProfile.LastVersion(null) is null && MozillaProfile.LastVersion(" ") is null);
        MozillaProfile.VersionGap V(string p, string i, string pb = "1", string ib = "1") => MozillaProfile.Compare((p, pb), (i, ib));
        Check("Fassung: Profil etwas neuer (146.0.1 / 146.0)", V("146.0.1", "146.0") == MozillaProfile.VersionGap.Newer);
        Check("Fassung: Profil aelter oder gleich", V("146.0", "146.0.1") == MozillaProfile.VersionGap.Fits && V("146.0", "146.0") == MozillaProfile.VersionGap.Fits);
        Check("Fassung: neuere Hauptversion", V("147.0", "146.0.1") == MozillaProfile.VersionGap.MuchNewer && V("140.0", "128.5.0esr") == MozillaProfile.VersionGap.MuchNewer);
        Check("Fassung: gleiche Version, neuere BuildID", V("146.0", "146.0", "20261121000000", "20261120000000") == MozillaProfile.VersionGap.Newer
            && V("146.0", "146.0", "20261119000000", "20261120000000") == MozillaProfile.VersionGap.Fits);
        Check("Fassung: Beta gegen fertige Fassung", V("147.0b3", "147.0") == MozillaProfile.VersionGap.Fits && V("147.0", "147.0b3") == MozillaProfile.VersionGap.Newer);
        Check("Fassung: ESR", V("128.5.0esr", "128.6.0esr") == MozillaProfile.VersionGap.Fits && V("128.6.0esr", "128.5.0esr") == MozillaProfile.VersionGap.Newer);

        var inst = FakeInstallation(Path.Combine(root, "mozpflege", "inst"), "146.0", "20261110094521");
        Check("installierte Fassung aus application.ini", MozillaProfile.InstalledVersion(inst) == ("146.0", "20261110094521")
            && MozillaProfile.InstalledVersion(Path.Combine(root, "mozpflege", "fehlt")) is null);
        var profil = Path.Combine(root, "mozpflege", "profil");
        WriteFile(Path.Combine(profil, "compatibility.ini"), "[Compatibility]\r\nLastVersion=146.0.1_20261120123456/20261120123456\r\nLastOSABI=WINNT_x86_64-msvc\r\n");
        Check("Fassung des Profils aus compatibility.ini", MozillaProfile.ProfileVersion(profil) == ("146.0.1", "20261120123456")
            && MozillaProfile.ProfileVersion(inst) is null);

        // Paths of the old user in prefs.js.
        WriteFile(Path.Combine(profil, "prefs.js"),
            "// Mozilla User Preferences\n"
            + "user_pref(\"browser.download.dir\", \"C:\\\\Users\\\\Besitzer\\\\Downloads\");\n"
            + "user_pref(\"browser.cache.disk.parent_directory\", \"C:\\\\Users\\\\Besitzer\\\\AppData\\\\Local\\\\Mozilla\\\\Firefox\\\\Profiles\\\\abc.default\");\n"
            + "user_pref(\"browser.startup.homepage\", \"file:///C:/Users/Besitzer/Documents/Start.html\");\n"
            + "user_pref(\"mail.server.server1.directory\", \"C:\\\\Users\\\\Besitzerin\\\\Mail\");\n"
            + "user_pref(\"browser.startup.page\", 3);\n"
            + "// C:\\\\Users\\\\Besitzer im Kommentar bleibt\n");
        Check("alter Benutzerordner aus prefs.js", MozillaProfile.OldUserFolder(profil) == @"C:\Users\Besitzer", MozillaProfile.OldUserFolder(profil));
        var umgestellt = MozillaProfile.RewritePaths(profil, @"C:\Users\Besitzer", @"C:\Users\Anwender");
        var prefs = File.ReadAllText(Path.Combine(profil, "prefs.js"));
        Check("Pfade umgestellt: Ordner, Cache, file:///", umgestellt == 3
            && prefs.Contains("\"C:\\\\Users\\\\Anwender\\\\Downloads\"") && prefs.Contains("C:\\\\Users\\\\Anwender\\\\AppData\\\\Local")
            && prefs.Contains("file:///C:/Users/Anwender/Documents/Start.html"), prefs);
        Check("Pfade: aehnlicher Name, Kommentar und Zahlen bleiben", prefs.Contains("C:\\\\Users\\\\Besitzerin\\\\Mail")
            && prefs.Contains("// C:\\\\Users\\\\Besitzer im Kommentar") && prefs.Contains("browser.startup.page\", 3"), prefs);
        Check("Pfade: gleicher Ordner oder keine prefs.js - nichts zu tun",
            MozillaProfile.RewritePaths(profil, @"C:\Users\Anwender", @"c:\users\ANWENDER\") == 0 && MozillaProfile.RewritePaths(inst, @"C:\Users\A", @"C:\Users\B") == 0);
        var nurErweiterungen = Path.Combine(root, "mozpflege", "erweiterungen");
        WriteFile(Path.Combine(nurErweiterungen, "extensions.json"), "{\"addons\":[{\"path\":\"C:\\\\Users\\\\Max\\\\AppData\\\\Roaming\\\\Mozilla\\\\Firefox\\\\Profiles\\\\x\\\\extensions\\\\a.xpi\"}]}");
        Check("alter Benutzerordner aus extensions.json; ohne Hinweis keiner",
            MozillaProfile.OldUserFolder(nurErweiterungen) == @"C:\Users\Max" && MozillaProfile.OldUserFolder(inst) is null);

        // Thunderbird: mail outside the profile.
        var tb = Path.Combine(root, "mozpflege", "tb");
        var imProfil = Path.Combine(tb, "ImapMail", "imap.example.com");
        WriteFile(Path.Combine(tb, "prefs.js"),
            $"user_pref(\"mail.server.server1.directory\", \"{imProfil.Replace("\\", "\\\\")}\");\n"
            + "user_pref(\"mail.server.server1.directory-rel\", \"[ProfD]ImapMail/imap.example.com\");\n"
            + "user_pref(\"mail.server.server2.directory\", \"D:\\\\Mail\\\\Local Folders\");\n"
            + "user_pref(\"mail.server.server3.directory\", \"\");\n");
        var aussen = MozillaProfile.MailFoldersOutside(tb);
        Check("Mails ausserhalb: nur das Konto auf D:", aussen.Count == 1 && aussen[0] == new MozillaProfile.Mailbox("server2", @"D:\Mail\Local Folders")
            || !OperatingSystem.IsWindows() && aussen.Any(a => a.Folder == @"D:\Mail\Local Folders"), string.Join(", ", aussen));
        Check("Mails ausserhalb: ohne prefs.js keine", MozillaProfile.MailFoldersOutside(inst).Count == 0);
        var verlegtNach = Path.Combine(tb, "Mail", "Extern-server2");
        Check("Postfach verlegen: absolut und relativ eingetragen", MozillaProfile.MoveMailFolder(tb, "server2", verlegtNach)
            && File.ReadAllText(Path.Combine(tb, "prefs.js")).Contains("mail.server.server2.directory-rel\", \"[ProfD]Mail/Extern-server2\"")
            && File.ReadAllText(Path.Combine(tb, "prefs.js")).Contains(verlegtNach.Replace("\\", "\\\\")), File.ReadAllText(Path.Combine(tb, "prefs.js")));
        Check("Postfach verlegen: unbekanntes Konto, keine prefs.js", !MozillaProfile.MoveMailFolder(tb, "server9", verlegtNach) && !MozillaProfile.MoveMailFolder(inst, "server2", verlegtNach));

        // Profile folder according to profiles.ini.
        var daten = MozillaData(Path.Combine(root, "mozpflege", "daten"), ProfilesIniOld, ("neu0abcd.default", DateTime.UtcNow));
        Check("Profilordner laut profiles.ini (nur vorhandene)", MozillaProfile.ProfileFolders(daten).Count == 1
            && MozillaProfile.ProfileFolders(daten)[0].EndsWith("neu0abcd.default") && MozillaProfile.ProfileFolders(inst).Count == 0);
    }

    /// <summary>Restore Firefox through the service - with the winget fake and fixed installation folders.</summary>
    private static void MozillaServiceCheck(string basis, Func<string, BackupService> dienst, CapturedLog log, string szenario)
    {
        Console.WriteLine("\n== Sicherungsdienst: Firefox-Profil einer anderen Installation ==");
        // "already installed" - otherwise every run would wait to see whether the installer starts the program.
        Fakes.WriteScenario(szenario, Scenario(("install.*.code", WingetErrors.AlreadyInstalled.ToString())));
        var sicherung = dienst(basis).BackupPath;
        var gesichert = Path.Combine(sicherung, TestFox.BackupFolder);
        MozillaData(gesichert, ProfilesIniOld, ("neu0abcd.default", DateTime.UtcNow), ("alt0abcd.default", DateTime.UtcNow.AddYears(-3)));
        var ziel = Path.Combine(basis, "Fuchs-Anwender");

        var d = dienst(ziel);
        d.TestInstallations = new List<string> { Fx64 };
        log.Clear();
        d.RestoreAppProfile(TestFox).Wait();
        var daten = AppCatalog.PathIn(ziel, TestFox.ProfileRel);
        var ini = MozillaProfile.Ini.Read(File.ReadAllText(Path.Combine(daten, "profiles.ini")));
        Check("Dienst: Profil zurueck und Standard des 64-Bit-Firefox",
            log.Has("[ERFOLG] Testfuchs Profil wiederhergestellt") && ini.Value("Install308046B0AF4A39CB", "Default") == "Profiles/neu0abcd.default", log.Text);
        Check("Dienst: Protokoll nennt Profil, neuen und alten Ort",
            log.Has($"[INFO] Testfuchs: Profil \"default\" (Profiles/neu0abcd.default) ist jetzt Standard für {Fx64}. Auf dem alten PC lief Testfuchs aus {Fx32}"), log.Text);
        Check("Sicherung selbst bleibt unveraendert", File.ReadAllText(Path.Combine(gesichert, "profiles.ini")) == ProfilesIniOld);
        // No "App Paths" entry (uninstalling a parallel ESR version removes it,
        // for instance), but the program is in the program folder.
        Check("Dienst: im Programmordner gefunden - kein winget", log.Has("[INFO] Testfuchs ist bereits installiert.") && !log.Has("via Winget"), log.Text);

        d.TestInstallations = new List<string> { Fx32 };
        log.Clear();
        d.RestoreAppProfile(TestFox).Wait();
        Check("Dienst: gleiche Installation wie vorher", log.Has($"ist Standard für {Fx32} - wie auf dem alten PC"), log.Text);

        d.TestInstallations = new List<string>();
        log.Clear();
        d.RestoreAppProfile(TestFox).Wait();
        Check("Dienst: nicht installiert - Profil trotzdem Standard", log.Has("[WARNUNG] Testfuchs ist auf diesem PC nicht installiert. Das Profil \"default\""), log.Text);
        Check("Dienst: nicht installiert - erst winget versucht", log.Has("Versuche, Testfuchs via Winget zu installieren"), log.Text);

        // Without profiles.ini in the backup.
        File.Move(Path.Combine(gesichert, "profiles.ini"), Path.Combine(gesichert, "profiles.bak"));
        log.Clear();
        d.RestoreAppProfile(TestFox).Wait();
        Check("Dienst: ohne profiles.ini - Hinweis", log.Has("[WARNUNG] Testfuchs: In der Sicherung steht kein Profil in profiles.ini"), log.Text);
        File.Move(Path.Combine(gesichert, "profiles.bak"), Path.Combine(gesichert, "profiles.ini"));

        // Writing fails (a folder sits where the temporary file should be).
        Directory.CreateDirectory(Path.Combine(gesichert, "profiles.ini.dasi"));
        d.TestInstallations = new List<string> { Fx64 };
        log.Clear();
        d.RestoreAppProfile(TestFox).Wait();
        Check("Dienst: Eintragen scheitert - Fehler mit Abhilfe", log.Has("[FEHLER] Testfuchs: Das Profil ließ sich nicht als Standard eintragen") && log.Has("-P"), log.Text);
        Directory.Delete(Path.Combine(gesichert, "profiles.ini.dasi"));

        // Paths of the old user and a slightly newer version in the profile.
        var profilDaten = Path.Combine(gesichert, "Profiles", "neu0abcd.default");
        File.AppendAllText(Path.Combine(profilDaten, "prefs.js"),
            "\nuser_pref(\"browser.download.dir\", \"C:\\\\Users\\\\Besitzer\\\\Downloads\");\n"
            + "user_pref(\"browser.cache.disk.parent_directory\", \"C:\\\\Users\\\\Besitzer\\\\AppData\\\\Local\\\\Mozilla\");\n");
        File.WriteAllText(Path.Combine(profilDaten, "compatibility.ini"), "[Compatibility]\r\nLastVersion=146.0.1_20261120123456/20261120123456\r\n");
        var instHier = FakeInstallation(Path.Combine(basis, "Programme", "Testfuchs"), "146.0", "20261110094521");
        d.TestInstallations = new List<string> { instHier };
        log.Clear();
        d.RestoreAppProfile(TestFox).Wait();
        var prefsZiel = File.ReadAllText(Path.Combine(daten, "Profiles", "neu0abcd.default", "prefs.js"));
        Check("Dienst: Pfade des alten Benutzers aufs gewaehlte Profil umgestellt",
            log.Has("[INFO] Testfuchs: 2 Einstellungen in neu0abcd.default\\prefs.js zeigten auf den Benutzerordner des alten PCs (C:\\Users\\Besitzer)")
            && prefsZiel.Contains(ziel.Replace("\\", "\\\\") + "\\\\Downloads"), log.Text);
        Check("Dienst: etwas neuere Fassung, gleiche Hauptversion - kein Eingriff",
            !log.Has("lief zuletzt mit") && File.Exists(Path.Combine(daten, "Profiles", "neu0abcd.default", "compatibility.ini")), log.Text);
        File.WriteAllText(Path.Combine(profilDaten, "compatibility.ini"), "[Compatibility]\r\nLastVersion=147.0_20261201000000/20261201000000\r\n");
        log.Clear();
        d.RestoreAppProfile(TestFox).Wait();
        Check("Dienst: neuere Hauptversion - Fehler mit Abhilfe, Pruefung bleibt",
            log.Has("[FEHLER] Testfuchs: Das Profil lief zuletzt mit 147.0, hier ist erst 146.0 installiert") && log.Has("aktualisieren")
            && File.Exists(Path.Combine(daten, "Profiles", "neu0abcd.default", "compatibility.ini")), log.Text);
        File.WriteAllText(Path.Combine(profilDaten, "compatibility.ini"), "[Compatibility]\r\nLastVersion=145.0_20261001000000/20261001000000\r\n");
        log.Clear();
        d.RestoreAppProfile(TestFox).Wait();
        Check("Dienst: aeltere Fassung im Profil - kein Hinweis", !log.Has("lief zuletzt mit"), log.Text);
        File.Delete(Path.Combine(profilDaten, "compatibility.ini"));

        // Thunderbird: mail outside the profile - back it up and restore it.
        var vogelBesitzer = Path.Combine(basis, "Vogel-Besitzer");
        var vogelDaten = AppCatalog.PathIn(vogelBesitzer, TestBird.ProfileRel);
        var vogelProfil = Path.Combine(vogelDaten, "Profiles", "vogel.default");
        var extern1 = Path.Combine(basis, "Mailablage", "Local Folders");
        WriteFile(Path.Combine(extern1, "Inbox"), "From: a@example.com");
        WriteFile(Path.Combine(extern1, "Inbox.msf"), "index");
        var imBenutzer = Path.Combine(vogelBesitzer, "Documents", "Mail");
        WriteFile(Path.Combine(vogelDaten, "profiles.ini"), "[Profile0]\r\nName=default\r\nIsRelative=1\r\nPath=Profiles/vogel.default\r\nDefault=1\r\n");
        WriteFile(Path.Combine(vogelProfil, "prefs.js"),
            $"user_pref(\"mail.server.server1.directory\", \"{Path.Combine(vogelProfil, "ImapMail", "x").Replace("\\", "\\\\")}\");\n"
            + $"user_pref(\"mail.server.server2.directory\", \"{extern1.Replace("\\", "\\\\")}\");\n"
            + $"user_pref(\"mail.server.server3.directory\", \"{imBenutzer.Replace("\\", "\\\\")}\");\n"
            + "user_pref(\"mail.server.server4.directory\", \"Q:\\\\gibt-es-nicht\\\\Mail\");\n");
        log.Clear();
        dienst(vogelBesitzer).BackupAppProfile(TestBird).Wait();
        var liste = Path.Combine(sicherung, BackupService.ThunderbirdExternalFolder, "Postfaecher.json");
        if (OperatingSystem.IsWindows())
        {
            Check("Thunderbird: Mails ausserhalb des Profils mitgesichert",
                log.Has("[ERFOLG] Testvogel: Mails von server2 außerhalb des Profils gesichert") && File.Exists(liste)
                && File.Exists(Path.Combine(sicherung, BackupService.ThunderbirdExternalFolder, "1_server2", "Inbox")), log.Text);
            Check("Thunderbird: im Benutzerprofil - Hinweis; fehlender Ordner - Warnung",
                log.Has("Die Mails von server3 liegen außerhalb des Thunderbird-Profils, aber im Benutzerprofil")
                && log.Has("[WARNUNG] Testvogel: Der Mailordner von server4 fehlt"), log.Text);

            Directory.Delete(extern1, true);
            log.Clear();
            dienst(Path.Combine(basis, "Vogel-Anwender")).RestoreAppProfile(TestBird).Wait();
            Check("Thunderbird: Mails an ihren Ort zurueckgeschrieben",
                log.Has("[ERFOLG] Testvogel: Mails von server2 an ihren Ort außerhalb des Profils zurückgeschrieben") && File.Exists(Path.Combine(extern1, "Inbox")), log.Text);

            // The drive does not exist here: into the profile folder, prefs.js adjusted.
            File.WriteAllText(liste, File.ReadAllText(liste).Replace(extern1.Replace("\\", "\\\\"), "Q:\\\\gibt-es-nicht\\\\Local Folders"));
            log.Clear();
            var anwender2 = Path.Combine(basis, "Vogel-Anwender2");
            dienst(anwender2).RestoreAppProfile(TestBird).Wait();
            var neuProfil = Path.Combine(AppCatalog.PathIn(anwender2, TestBird.ProfileRel), "Profiles", "vogel.default");
            Check("Thunderbird: Laufwerk fehlt - Mails im Profil, prefs.js angepasst",
                log.Has("das Laufwerk von Q:\\gibt-es-nicht\\Local Folders gibt es hier nicht") && File.Exists(Path.Combine(neuProfil, "Mail", "Extern-server2", "Inbox"))
                && File.ReadAllText(Path.Combine(neuProfil, "prefs.js")).Contains("mail.server.server2.directory-rel\", \"[ProfD]Mail/Extern-server2\""), log.Text);

            File.WriteAllText(liste, "{ kaputt");
            log.Clear();
            dienst(anwender2).RestoreAppProfile(TestBird).Wait();
            Check("Thunderbird: Liste unlesbar - Fehler", log.Has("[FEHLER] Testvogel: Die Liste der Mailordner außerhalb des Profils ist unlesbar"), log.Text);
            File.Delete(liste);
        }

        // Without fixed folders: the real search for Firefox - there is one
        // installed on the Windows runner, usually not elsewhere.
        d.TestInstallations = null;
        log.Clear();
        d.RestoreAppProfile(TestFox).Wait();
        var echt = OperatingSystem.IsWindows() ? MozillaProfile.Installations("firefox.exe", "Mozilla Firefox", ziel) : new List<string>();
        Check($"Dienst: echte Suche ({(echt.Count == 0 ? "kein Firefox" : string.Join(", ", echt))})",
            echt.Count == 0 ? log.Has("[WARNUNG] Testfuchs ist auf diesem PC nicht installiert") : log.Has($"ist jetzt Standard für {string.Join(", ", echt)}"), log.Text);
    }

    /// <summary>
    /// With the real Firefox of the Windows runner: does it pick the backed-up
    /// profile after the restore? And does it compute the hashes the same way
    /// as the tool? CI only - Firefox writes into the user's real profile folder
    /// (the folder is moved aside first and brought back afterwards).
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static void FirefoxRealCheck(string root)
    {
        Console.WriteLine("\n== Firefox echt: Standardprofil nach dem Zurueckschreiben ==");
        var profil = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var installiert = MozillaProfile.Installations("firefox.exe", "Mozilla Firefox", profil);
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || installiert.Count == 0)
        {
            Console.WriteLine($"         (nur in der CI mit installiertem Firefox - hier {(installiert.Count == 0 ? "kein Firefox" : "keine CI")}, uebersprungen)");
            return;
        }
        var firefox = installiert[0];
        Console.WriteLine($"         Firefox: {firefox} (Schluessel {MozillaProfile.InstallHash(firefox)})");
        Check("echt: Installationsordner wie auf der Platte", string.Equals(MozillaProfile.RealPath(firefox.ToUpperInvariant()), firefox, StringComparison.Ordinal),
            MozillaProfile.RealPath(firefox.ToUpperInvariant()));

        var daten = AppCatalog.PathIn(profil, AppCatalog.Firefox.ProfileRel);
        var beiseite = daten + "_dasi_pruefung";
        if (Directory.Exists(daten)) Directory.Move(daten, beiseite);
        var kopien = new List<string>();
        try
        {
            // 1. Restore through the service - backup from a PC with 32-bit Firefox.
            var sicherung = Path.Combine(root, "firefox-echt");
            var gesichert = Path.Combine(sicherung, AppCatalog.Firefox.BackupFolder);
            MozillaData(gesichert, ProfilesIniLocked, ("neu0abcd.default", DateTime.UtcNow), ("alt0abcd.default", DateTime.UtcNow.AddYears(-3)));
            foreach (var p in new[] { "neu0abcd.default", "alt0abcd.default" })
                File.WriteAllText(Path.Combine(gesichert, "Profiles", p, "compatibility.ini"),
                    "[Compatibility]\r\nLastVersion=115.18.0_20241104101315/20241104101315\r\nLastOSABI=WINNT_x86-msvc\r\n");
            var c = new CancellationTokenState();
            var log = new CapturedLog();
            new BackupService(new ProcessRunner(c), c, log.Write) { SourcePath = profil, BackupPath = sicherung }.RestoreAppProfile(AppCatalog.Firefox).Wait();
            Check("echt: Firefox bereits installiert, Profil zurueck, als Standard eingetragen",
                log.Has("Firefox ist bereits installiert") && log.Has("[ERFOLG] Firefox Profil wiederhergestellt") && log.Has("ist jetzt Standard für"), log.Text);
            foreach (var alt in Directory.GetDirectories(Path.GetDirectoryName(daten)!, "Firefox_alt_*")) DeleteFolder(alt);

            StartFirefox(Path.Combine(firefox, "firefox.exe"), () => Version(daten, "neu0abcd.default") != "115.18.0_20241104101315/20241104101315");
            var neuAngelegt = NewProfiles(daten);
            Check($"echt: Profil aus Firefox ESR 115 (32 Bit) - Firefox {MozillaProfile.InstalledVersion(firefox)?.Version} (64 Bit) nimmt es", Version(daten, "neu0abcd.default").Length > 0
                && Version(daten, "neu0abcd.default") != "115.18.0_20241104101315/20241104101315",
                $"compatibility.ini: {Version(daten, "neu0abcd.default")}");
            Check("echt: kein neues, leeres Profil", neuAngelegt.Count == 0, string.Join(", ", neuAngelegt));

            // 2. Cross-check: the same backup without adjustment - as before.
            DeleteFolder(daten);
            CopyFolder(gesichert, daten);
            StartFirefox(Path.Combine(firefox, "firefox.exe"), () => NewProfiles(daten).Count > 0);
            Check("echt, Gegenprobe: ohne Anpassung legt Firefox ein neues Profil an", NewProfiles(daten).Count > 0, "keins angelegt");

            // 3. No installation found: only Default=1 - does Firefox take the profile?
            DeleteFolder(daten);
            CopyFolder(gesichert, daten);
            MozillaProfile.Adjust(daten, Array.Empty<string>());
            StartFirefox(Path.Combine(firefox, "firefox.exe"), () => Version(daten, "neu0abcd.default") != "115.18.0_20241104101315/20241104101315");
            Check("echt: ohne Installationseintrag uebernimmt Firefox das Standardprofil",
                Version(daten, "neu0abcd.default") != "115.18.0_20241104101315/20241104101315" && NewProfiles(daten).Count == 0,
                $"{Version(daten, "neu0abcd.default")}; neu: {string.Join(", ", NewProfiles(daten))}");

            // 3b. The profile last ran with a newer version. Same major version:
            //     Firefox accepts it. Newer major version: Firefox rejects it - the
            //     service reports that as an error.
            if (MozillaProfile.InstalledVersion(firefox) is { } fassung && int.TryParse(fassung.Version.Split('.')[0], out var haupt))
            {
                foreach (var (lastVersion, nimmt) in new[] { ($"{fassung.Version}.99_29991231000000/29991231000000", true), ($"{haupt + 1}.0_29991231000000/29991231000000", false) })
                {
                    File.WriteAllText(Path.Combine(gesichert, "Profiles", "neu0abcd.default", "compatibility.ini"), $"[Compatibility]\r\nLastVersion={lastVersion}\r\n");
                    DeleteFolder(daten);
                    var log2 = new CapturedLog();
                    new BackupService(new ProcessRunner(c), c, log2.Write) { SourcePath = profil, BackupPath = sicherung }.RestoreAppProfile(AppCatalog.Firefox).Wait();
                    foreach (var alt in Directory.GetDirectories(Path.GetDirectoryName(daten)!, "Firefox_alt_*")) DeleteFolder(alt);
                    Check(nimmt ? "echt: gleiche Hauptversion, etwas neuer - kein Hinweis" : "echt: neuere Hauptversion - Fehler mit Abhilfe",
                        nimmt ? !log2.Has("lief zuletzt mit") : log2.Has("lehnt ein Profil einer neueren Hauptversion ab"), log2.Text);
                    StartFirefox(Path.Combine(firefox, "firefox.exe"),
                        () => NewProfiles(daten).Count > 0 || Version(daten, "neu0abcd.default").StartsWith(fassung.Version + "_", StringComparison.Ordinal));
                    var genommen = Version(daten, "neu0abcd.default").StartsWith(fassung.Version + "_", StringComparison.Ordinal) && NewProfiles(daten).Count == 0;
                    Check(nimmt ? $"echt: Firefox {fassung.Version} nimmt ein Profil von {lastVersion.Split('_')[0]}" : $"echt: Firefox {fassung.Version} lehnt ein Profil von {lastVersion.Split('_')[0]} ab",
                        genommen == nimmt, $"{Version(daten, "neu0abcd.default")}; neu: {string.Join(", ", NewProfiles(daten))}");
                }
                File.WriteAllText(Path.Combine(gesichert, "Profiles", "neu0abcd.default", "compatibility.ini"),
                    "[Compatibility]\r\nLastVersion=115.18.0_20241104101315/20241104101315\r\nLastOSABI=WINNT_x86-msvc\r\n");
            }

            // 4. Hashes of every length: start Firefox from other folders (files
            //    hard-linked - no copying) and check which hash it registers under.
            foreach (var ordner in new[] { @"C:\F", @"C:\FFox", @"C:\Firefox-1",
                                           @"C:\DaSi-Pruefung\Firefox mit einem sehr langen Ordnernamen fuer zwei Runden\Mozilla Firefox" })
            {
                if (!HardLink(firefox, ordner)) { Console.WriteLine($"         {ordner}: nicht anzulegen, uebersprungen"); continue; }
                kopien.Add(ordner);
                DeleteFolder(daten);
                var echt = MozillaProfile.RealPath(ordner);
                var schluessel = MozillaProfile.InstallHash(echt);
                StartFirefox(Path.Combine(ordner, "firefox.exe"), () => InstallKeys(daten).Count > 0);
                var firefoxSagt = InstallKeys(daten);
                Check($"echt: Schluessel fuer {ordner} ({ByteLength(echt)} Bytes) wie Firefox", firefoxSagt.Contains(schluessel),
                    $"Tool {schluessel}, Firefox {string.Join(", ", firefoxSagt)}");
            }
        }
        finally
        {
            KillAllNamed("firefox");
            try { DeleteFolder(daten); } catch (Exception ex) { Console.WriteLine("         Aufraeumen: " + ex.Message); }
            if (Directory.Exists(beiseite)) Directory.Move(beiseite, daten);
            foreach (var k in kopien) try { Directory.Delete(k, true); } catch { }
            try { Directory.Delete(@"C:\DaSi-Pruefung", true); } catch { }
        }
    }

    /// <summary>
    /// Kills all processes of this name and waits until none is running. Kill
    /// returns right away - without waiting, Firefox still held parent.lock
    /// while the test was already trying to delete the profile folder.
    /// </summary>
    private static void KillAllNamed(string name)
    {
        var uhr = Stopwatch.StartNew();
        while (uhr.Elapsed < TimeSpan.FromSeconds(30))
        {
            var liste = Process.GetProcessesByName(name);
            if (liste.Length == 0) return;
            foreach (var p in liste) { try { p.Kill(true); p.WaitForExit(5000); } catch { } p.Dispose(); }
            System.Threading.Thread.Sleep(300);
        }
    }

    /// <summary>
    /// Asks "done?" while the program is running. If it is writing a file
    /// (profiles.ini) right now and holds it locked, that means: not yet.
    /// </summary>
    private static bool AskDone(Func<bool> fertig)
    {
        try { return fertig(); }
        catch (IOException) { return false; }
    }

    /// <summary>Deletes a folder if it exists - retrying while a program that just exited still holds files.</summary>
    private static void DeleteFolder(string ordner)
    {
        for (int versuch = 1; ; versuch++)
        {
            try { if (Directory.Exists(ordner)) Directory.Delete(ordner, true); return; }
            catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && versuch < 40)
            { System.Threading.Thread.Sleep(500); }
        }
    }

    private static int ByteLength(string s) => s.Length * 2;

    private static void CopyFolder(string quelle, string ziel)
    {
        foreach (var datei in Directory.GetFiles(quelle, "*", SearchOption.AllDirectories))
        {
            var neu = Path.Combine(ziel, Path.GetRelativePath(quelle, datei));
            Directory.CreateDirectory(Path.GetDirectoryName(neu)!);
            File.Copy(datei, neu, true);
        }
    }

    private static string Version(string daten, string profil)
    {
        var datei = Path.Combine(daten, "Profiles", profil, "compatibility.ini");
        try { return File.Exists(datei) ? MozillaProfile.Ini.Read(File.ReadAllText(datei)).Value("Compatibility", "LastVersion") ?? "" : ""; }
        catch { return ""; }
    }

    /// <summary>Profiles Firefox created itself (default-release ...).</summary>
    private static List<string> NewProfiles(string daten)
    {
        var p = Path.Combine(daten, "Profiles");
        return Directory.Exists(p)
            ? Directory.GetDirectories(p).Select(Path.GetFileName).OfType<string>()
                       .Where(n => n != "neu0abcd.default" && n != "alt0abcd.default").ToList()
            : new List<string>();
    }

    private static List<string> InstallKeys(string daten)
    {
        try
        {
            var datei = Path.Combine(daten, "profiles.ini");
            return File.Exists(datei)
                ? MozillaProfile.Ini.Read(File.ReadAllText(datei)).Sections.Select(a => a.Name)
                    .Where(n => n.StartsWith("Install")).Select(n => n["Install".Length..]).ToList()
                : new List<string>();
        }
        catch { return new List<string>(); }
    }

    /// <summary>Starts Firefox without a window, waits until the condition holds (at most 45 s), and closes it.</summary>
    [SupportedOSPlatform("windows")]
    private static void StartFirefox(string exe, Func<bool> fertig)
    {
        var uhr = Stopwatch.StartNew();
        using (var p = Process.Start(new ProcessStartInfo(exe, "-headless -no-remote about:blank") { UseShellExecute = false }))
        {
            while (uhr.Elapsed < TimeSpan.FromSeconds(45) && !AskDone(fertig)) System.Threading.Thread.Sleep(500);
            // One more moment: let profiles.ini and compatibility.ini finish writing.
            System.Threading.Thread.Sleep(3000);
            try { p?.Kill(true); } catch { }
        }
        KillAllNamed("firefox");
        Console.WriteLine($"         {exe}: {uhr.Elapsed.TotalSeconds:F0} s");
    }

    /// <summary>Recreates the folder, every file hard-linked to the original.</summary>
    [SupportedOSPlatform("windows")]
    private static bool HardLink(string quelle, string ziel)
    {
        try
        {
            foreach (var datei in Directory.GetFiles(quelle, "*", SearchOption.AllDirectories))
            {
                var neu = Path.Combine(ziel, Path.GetRelativePath(quelle, datei));
                Directory.CreateDirectory(Path.GetDirectoryName(neu)!);
                if (!CreateHardLinkW(neu, datei, IntPtr.Zero)) File.Copy(datei, neu);
            }
            return true;
        }
        catch (Exception ex) { Console.WriteLine($"         {ziel}: {ex.Message}"); return false; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(string neu, string vorhanden, IntPtr security);
}
