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

    private static string MozillaData(string folder, string profilesIni, params (string Profile, DateTime Used)[] profile)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "profiles.ini"), profilesIni);
        File.WriteAllText(Path.Combine(folder, "installs.ini"), "[E7CF176E110C211B]\r\nDefault=Profiles/neu0abcd.default\r\nLocked=1\r\n");
        foreach (var (p, used) in profile)
        {
            var prefs = Path.Combine(folder, "Profiles", p, "prefs.js");
            WriteFile(prefs, "user_pref(\"browser.startup.homepage\", \"https://dasi.example/\");");
            File.SetLastWriteTimeUtc(prefs, used);
        }
        return folder;
    }

    private static void MozillaCheck(string root)
    {
        Console.WriteLine("\n== Firefox/Thunderbird: default profile of the installation ==");

        // The hash of an installation - as Firefox computes it. The first three
        // appear like this in profiles.ini of real computers; the others cover
        // every length (CityHash computes differently depending on the length) and
        // are checked against a real Firefox on the Windows runner.
        var expected = new (string Path, string Key)[]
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
        foreach (var (path, key) in expected)
            Check($"key of \"{path}\"", MozillaProfile.InstallHash(path) == key, MozillaProfile.InstallHash(path));
        Check("programs with Mozilla profile management", MozillaProfile.ProgramOf(AppCatalog.Firefox) == ("firefox.exe", "Mozilla Firefox")
            && MozillaProfile.ProgramOf(AppCatalog.Thunderbird) == ("thunderbird.exe", "Mozilla Thunderbird") && MozillaProfile.ProgramOf(AppCatalog.Chrome) is null);
        Check("old location from the key: 32-bit Firefox", MozillaProfile.KnownLocation("E7CF176E110C211B", "Mozilla Firefox", @"C:\Users\Anwender") == Fx32);
        Check("old location unknown", MozillaProfile.KnownLocation("0123456789ABCDEF", "Mozilla Firefox", @"C:\Users\Anwender") is null);

        // The user's case: backup from the 32-bit Firefox, 64 bit here.
        var now = DateTime.UtcNow;
        var data = MozillaData(Path.Combine(root, "mozilla", "fall"), ProfilesIniOld,
                                 ("neu0abcd.default", now.AddDays(-1)), ("alt0abcd.default", now.AddYears(-3)));
        var result = MozillaProfile.Adjust(data, new[] { Fx64 });
        var ini = MozillaProfile.Ini.Read(File.ReadAllText(Path.Combine(data, "profiles.ini")));
        Check("the profile of the old installation chosen", result.Profile == "Profiles/neu0abcd.default" && result.Name == "default", result.Profile);
        Check("entry for the 64-bit Firefox: profile, locked",
            ini.Value("Install308046B0AF4A39CB", "Default") == "Profiles/neu0abcd.default" && ini.Value("Install308046B0AF4A39CB", "Locked") == "1");
        Check("entry of the old installation removed", ini.Value("InstallE7CF176E110C211B", "Default") is null);
        Check("Default=1 on the chosen profile, no longer on the old one",
            ini.Value("Profile1", "Default") == "1" && ini.Value("Profile0", "Default") is null);
        Check("other sections unchanged", ini.Value("General", "Version") == "2" && ini.Value("Profile0", "Path") == "Profiles/alt0abcd.default"
            && ini.Value("BackgroundTasksProfiles", "MozillaBackgroundTask-E7CF176E110C211B-backgroundupdate") == "abc.MozillaBackgroundTask");
        Check("line ending stays (CRLF)", File.ReadAllText(Path.Combine(data, "profiles.ini")).Contains("\r\n"));
        var installs = MozillaProfile.Ini.Read(File.ReadAllText(Path.Combine(data, "installs.ini")));
        Check("installs.ini: the same installation, only the key as the name",
            installs.Sections.Count == 1 && installs.Value("308046B0AF4A39CB", "Default") == "Profiles/neu0abcd.default" && installs.Value("308046B0AF4A39CB", "Locked") == "1");
        Check("old and new installations in the result", result.OldKeys.SequenceEqual(new[] { "E7CF176E110C211B" })
            && result.Current.Single() == (Fx64, "308046B0AF4A39CB") && !result.AlreadyMatching);

        // The same installation as on the old PC: nothing new - "as before".
        var same = MozillaData(Path.Combine(root, "mozilla", "gleich"), ProfilesIniOld, ("neu0abcd.default", now));
        Check("same installation: already matching", MozillaProfile.Adjust(same, new[] { Fx32 }).AlreadyMatching);

        // Several installations (64 bit and user-only) - both get the profile.
        var dual = MozillaData(Path.Combine(root, "mozilla", "zwei"), ProfilesIniOld, ("neu0abcd.default", now));
        var userOnly = @"C:\Users\Anwender\AppData\Local\Mozilla Firefox";
        var resultTwo = MozillaProfile.Adjust(dual, new[] { Fx64, userOnly, Fx64 });
        var iniTwo = MozillaProfile.Ini.Read(File.ReadAllText(Path.Combine(dual, "profiles.ini")));
        Check("two installations: both registered, duplicates once",
            resultTwo.Current.Count == 2 && iniTwo.Value("InstallC6B16A5DF0475837", "Default") == "Profiles/neu0abcd.default"
            && iniTwo.Sections.Count(a => a.Name.StartsWith("Install")) == 2);

        // Several installations on the old PC with different profiles: the most recently used one.
        var several = MozillaData(Path.Combine(root, "mozilla", "mehrere"),
            "[InstallE7CF176E110C211B]\nDefault=Profiles/alt0abcd.default\nLocked=1\n\n[Install308046B0AF4A39CB]\nDefault=Profiles/neu0abcd.default\nLocked=1\n\n"
            + "[Profile0]\nName=a\nIsRelative=1\nPath=Profiles/alt0abcd.default\n\n[Profile1]\nName=b\nIsRelative=1\nPath=Profiles/neu0abcd.default\n\n[General]\nStartWithLastProfile=1\n",
            ("alt0abcd.default", now), ("neu0abcd.default", now.AddDays(-30)));
        Check("several old installations: the profile used last",
            MozillaProfile.Adjust(several, new[] { Fx64 }).Profile == "Profiles/alt0abcd.default");
        Check("line ending stays (LF)", !File.ReadAllText(Path.Combine(several, "profiles.ini")).Contains('\r'));

        // Before Firefox 67: no installations, Default=1 decides.
        var before67 = MozillaData(Path.Combine(root, "mozilla", "vor67"),
            "[General]\nStartWithLastProfile=1\n\n[Profile0]\nName=default\nIsRelative=1\nPath=Profiles/alt0abcd.default\nDefault=1\n\n[Profile1]\nName=test\nIsRelative=1\nPath=Profiles/neu0abcd.default\n",
            ("alt0abcd.default", now.AddYears(-1)), ("neu0abcd.default", now));
        Check("before Firefox 67: the profile with Default=1", MozillaProfile.Adjust(before67, new[] { Fx64 }).Profile == "Profiles/alt0abcd.default");

        // Neither an installation nor Default=1: the most recently used one.
        var without = MozillaData(Path.Combine(root, "mozilla", "ohne"),
            "; von Hand bearbeitet\n[Profile0]\nName=a\nIsRelative=1\nPath=Profiles/alt0abcd.default\nunsinn ohne Gleichheitszeichen\n\n[Profile1]\nName=b\nIsRelative=1\nPath=Profiles/neu0abcd.default\n",
            ("alt0abcd.default", now.AddYears(-1)), ("neu0abcd.default", now));
        Check("without a default: the profile used last", MozillaProfile.Adjust(without, new[] { Fx64 }).Profile == "Profiles/neu0abcd.default");

        // Absolute profile path (IsRelative=0).
        var absoluteFolder = Path.Combine(root, "mozilla", "woanders", "profil");
        WriteFile(Path.Combine(absoluteFolder, "prefs.js"));
        var absolute = MozillaData(Path.Combine(root, "mozilla", "absolut"),
            $"[Profile0]\nName=extern\nIsRelative=0\nPath={absoluteFolder}\nDefault=1\n");
        Check("absolute profile path", MozillaProfile.Adjust(absolute, new[] { Fx64 }).Profile == absoluteFolder);

        // No Firefox on this PC: register no installation, but make the profile
        // the default - Firefox takes it over at first start.
        var noneAtAll = MozillaData(Path.Combine(root, "mozilla", "keiner"), ProfilesIniOld, ("neu0abcd.default", now));
        var resultNone = MozillaProfile.Adjust(noneAtAll, Array.Empty<string>());
        var iniNone = MozillaProfile.Ini.Read(File.ReadAllText(Path.Combine(noneAtAll, "profiles.ini")));
        Check("no installation: no entries, installs.ini gone, profile default",
            resultNone.Current.Count == 0 && !resultNone.AlreadyMatching && !iniNone.Sections.Any(a => a.Name.StartsWith("Install"))
            && !File.Exists(Path.Combine(noneAtAll, "installs.ini")) && iniNone.Value("Profile1", "Default") == "1");
        File.Delete(Path.Combine(noneAtAll, "profiles.ini"));
        Check("no profiles.ini: nothing to do", MozillaProfile.Adjust(noneAtAll, new[] { Fx64 }).Profile is null);

        // The profile is missing from the data folder: touch nothing.
        var empty = MozillaData(Path.Combine(root, "mozilla", "leer"), ProfilesIniOld);
        var before = File.ReadAllText(Path.Combine(empty, "profiles.ini"));
        var resultEmpty = MozillaProfile.Adjust(empty, new[] { Fx64 });
        Check("profile folder missing: unchanged", resultEmpty.Profile is null && resultEmpty.OldKeys.Count == 1
            && File.ReadAllText(Path.Combine(empty, "profiles.ini")) == before);
    }

    /// <summary>Like Thunderbird - a process name of its own, so no real Thunderbird is closed.</summary>
    private static readonly AppEntry TestBird =
        new(BackupItem.Thunderbird, "Testvogel", @"AppData\Roaming\DaSiTest\Testvogel", "dasi-testvogel", "DaSi.Testvogel", false);

    /// <summary>An installation folder with application.ini, the way Firefox creates it.</summary>
    private static string FakeInstallation(string folder, string version, string buildId)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "application.ini"), $"[App]\r\nVendor=Mozilla\r\nName=Firefox\r\nVersion={version}\r\nBuildID={buildId}\r\n");
        return folder;
    }

    /// <summary>
    /// What ties a profile to the old PC besides profiles.ini - ideas from
    /// MozBackup: a newer version (Firefox rejects the profile), paths of the
    /// old user in prefs.js, mail outside the profile.
    /// </summary>
    private static void MozillaMaintenanceCheck(string root)
    {
        Console.WriteLine("\n== Firefox/Thunderbird: version, paths, mail outside ==");
        Check("split LastVersion", MozillaProfile.LastVersion("146.0.1_20261120123456/20261120123456") == ("146.0.1", "20261120123456")
            && MozillaProfile.LastVersion("146.0") == ("146.0", "") && MozillaProfile.LastVersion(null) is null && MozillaProfile.LastVersion(" ") is null);
        MozillaProfile.VersionGap V(string p, string i, string pb = "1", string ib = "1") => MozillaProfile.Compare((p, pb), (i, ib));
        Check("version: profile slightly newer (146.0.1 / 146.0)", V("146.0.1", "146.0") == MozillaProfile.VersionGap.Newer);
        Check("version: profile older or the same", V("146.0", "146.0.1") == MozillaProfile.VersionGap.Fits && V("146.0", "146.0") == MozillaProfile.VersionGap.Fits);
        Check("version: newer major version", V("147.0", "146.0.1") == MozillaProfile.VersionGap.MuchNewer && V("140.0", "128.5.0esr") == MozillaProfile.VersionGap.MuchNewer);
        Check("version: same version, newer BuildID", V("146.0", "146.0", "20261121000000", "20261120000000") == MozillaProfile.VersionGap.Newer
            && V("146.0", "146.0", "20261119000000", "20261120000000") == MozillaProfile.VersionGap.Fits);
        Check("version: beta against release", V("147.0b3", "147.0") == MozillaProfile.VersionGap.Fits && V("147.0", "147.0b3") == MozillaProfile.VersionGap.Newer);
        Check("version: ESR", V("128.5.0esr", "128.6.0esr") == MozillaProfile.VersionGap.Fits && V("128.6.0esr", "128.5.0esr") == MozillaProfile.VersionGap.Newer);

        var inst = FakeInstallation(Path.Combine(root, "mozpflege", "inst"), "146.0", "20261110094521");
        Check("installed version from application.ini", MozillaProfile.InstalledVersion(inst) == ("146.0", "20261110094521")
            && MozillaProfile.InstalledVersion(Path.Combine(root, "mozpflege", "fehlt")) is null);
        var profile = Path.Combine(root, "mozpflege", "profil");
        WriteFile(Path.Combine(profile, "compatibility.ini"), "[Compatibility]\r\nLastVersion=146.0.1_20261120123456/20261120123456\r\nLastOSABI=WINNT_x86_64-msvc\r\n");
        Check("version of the profile from compatibility.ini", MozillaProfile.ProfileVersion(profile) == ("146.0.1", "20261120123456")
            && MozillaProfile.ProfileVersion(inst) is null);

        // Paths of the old user in prefs.js.
        WriteFile(Path.Combine(profile, "prefs.js"),
            "// Mozilla User Preferences\n"
            + "user_pref(\"browser.download.dir\", \"C:\\\\Users\\\\Besitzer\\\\Downloads\");\n"
            + "user_pref(\"browser.cache.disk.parent_directory\", \"C:\\\\Users\\\\Besitzer\\\\AppData\\\\Local\\\\Mozilla\\\\Firefox\\\\Profiles\\\\abc.default\");\n"
            + "user_pref(\"browser.startup.homepage\", \"file:///C:/Users/Besitzer/Documents/Start.html\");\n"
            + "user_pref(\"mail.server.server1.directory\", \"C:\\\\Users\\\\Besitzerin\\\\Mail\");\n"
            + "user_pref(\"browser.startup.page\", 3);\n"
            + "// C:\\\\Users\\\\Besitzer im Kommentar bleibt\n");
        Check("old user folder from prefs.js", MozillaProfile.OldUserFolder(profile) == @"C:\Users\Besitzer", MozillaProfile.OldUserFolder(profile));
        var switched = MozillaProfile.RewritePaths(profile, @"C:\Users\Besitzer", @"C:\Users\Anwender");
        var prefs = File.ReadAllText(Path.Combine(profile, "prefs.js"));
        Check("paths adjusted: folder, cache, file:///", switched == 3
            && prefs.Contains("\"C:\\\\Users\\\\Anwender\\\\Downloads\"") && prefs.Contains("C:\\\\Users\\\\Anwender\\\\AppData\\\\Local")
            && prefs.Contains("file:///C:/Users/Anwender/Documents/Start.html"), prefs);
        Check("paths: similar name, comment and numbers stay", prefs.Contains("C:\\\\Users\\\\Besitzerin\\\\Mail")
            && prefs.Contains("// C:\\\\Users\\\\Besitzer im Kommentar") && prefs.Contains("browser.startup.page\", 3"), prefs);
        Check("paths: same folder or no prefs.js - nothing to do",
            MozillaProfile.RewritePaths(profile, @"C:\Users\Anwender", @"c:\users\ANWENDER\") == 0 && MozillaProfile.RewritePaths(inst, @"C:\Users\A", @"C:\Users\B") == 0);
        var extensionsOnly = Path.Combine(root, "mozpflege", "erweiterungen");
        WriteFile(Path.Combine(extensionsOnly, "extensions.json"), "{\"addons\":[{\"path\":\"C:\\\\Users\\\\Max\\\\AppData\\\\Roaming\\\\Mozilla\\\\Firefox\\\\Profiles\\\\x\\\\extensions\\\\a.xpi\"}]}");
        Check("old user folder from extensions.json; without a hint none",
            MozillaProfile.OldUserFolder(extensionsOnly) == @"C:\Users\Max" && MozillaProfile.OldUserFolder(inst) is null);

        // Thunderbird: mail outside the profile.
        var tb = Path.Combine(root, "mozpflege", "tb");
        var inProfile = Path.Combine(tb, "ImapMail", "imap.example.com");
        WriteFile(Path.Combine(tb, "prefs.js"),
            $"user_pref(\"mail.server.server1.directory\", \"{inProfile.Replace("\\", "\\\\")}\");\n"
            + "user_pref(\"mail.server.server1.directory-rel\", \"[ProfD]ImapMail/imap.example.com\");\n"
            + "user_pref(\"mail.server.server2.directory\", \"D:\\\\Mail\\\\Local Folders\");\n"
            + "user_pref(\"mail.server.server3.directory\", \"\");\n");
        var outer = MozillaProfile.MailFoldersOutside(tb);
        Check("mail outside: only the account on D:", outer.Count == 1 && outer[0] == new MozillaProfile.Mailbox("server2", @"D:\Mail\Local Folders")
            || !OperatingSystem.IsWindows() && outer.Any(a => a.Folder == @"D:\Mail\Local Folders"), string.Join(", ", outer));
        Check("mail outside: none without prefs.js", MozillaProfile.MailFoldersOutside(inst).Count == 0);
        var movedTo = Path.Combine(tb, "Mail", "Extern-server2");
        Check("move mailbox: registered absolute and relative", MozillaProfile.MoveMailFolder(tb, "server2", movedTo)
            && File.ReadAllText(Path.Combine(tb, "prefs.js")).Contains("mail.server.server2.directory-rel\", \"[ProfD]Mail/Extern-server2\"")
            && File.ReadAllText(Path.Combine(tb, "prefs.js")).Contains(movedTo.Replace("\\", "\\\\")), File.ReadAllText(Path.Combine(tb, "prefs.js")));
        Check("move mailbox: unknown account, no prefs.js", !MozillaProfile.MoveMailFolder(tb, "server9", movedTo) && !MozillaProfile.MoveMailFolder(inst, "server2", movedTo));

        // Profile folder according to profiles.ini.
        var data = MozillaData(Path.Combine(root, "mozpflege", "daten"), ProfilesIniOld, ("neu0abcd.default", DateTime.UtcNow));
        Check("profile folders according to profiles.ini (only existing ones)", MozillaProfile.ProfileFolders(data).Count == 1
            && MozillaProfile.ProfileFolders(data)[0].EndsWith("neu0abcd.default") && MozillaProfile.ProfileFolders(inst).Count == 0);
    }

    /// <summary>Restore Firefox through the service - with the winget fake and fixed installation folders.</summary>
    private static void MozillaServiceCheck(string baseFolder, Func<string, BackupService> service, CapturedLog log, string scenario)
    {
        Console.WriteLine("\n== Backup service: Firefox profile of another installation ==");
        // "already installed" - otherwise every run would wait to see whether the installer starts the program.
        Fakes.WriteScenario(scenario, Scenario(("install.*.code", WingetErrors.AlreadyInstalled.ToString())));
        var backup = service(baseFolder).BackupPath;
        var saved = Path.Combine(backup, TestFox.BackupFolder);
        MozillaData(saved, ProfilesIniOld, ("neu0abcd.default", DateTime.UtcNow), ("alt0abcd.default", DateTime.UtcNow.AddYears(-3)));
        var target = Path.Combine(baseFolder, "Fuchs-Anwender");

        var d = service(target);
        d.TestInstallations = new List<string> { Fx64 };
        log.Clear();
        d.RestoreAppProfile(TestFox).Wait();
        var data = AppCatalog.PathIn(target, TestFox.ProfileRel);
        var ini = MozillaProfile.Ini.Read(File.ReadAllText(Path.Combine(data, "profiles.ini")));
        Check("service: profile restored and default of the 64-bit Firefox",
            log.Has("[ERFOLG] Testfuchs Profil wiederhergestellt") && ini.Value("Install308046B0AF4A39CB", "Default") == "Profiles/neu0abcd.default", log.Text);
        Check("service: log names the profile, the new and the old location",
            log.Has($"[INFO] Testfuchs: Profil \"default\" (Profiles/neu0abcd.default) ist jetzt Standard für {Fx64}. Auf dem alten PC lief Testfuchs aus {Fx32}"), log.Text);
        Check("the backup itself stays unchanged", File.ReadAllText(Path.Combine(saved, "profiles.ini")) == ProfilesIniOld);
        // No "App Paths" entry (uninstalling a parallel ESR version removes it,
        // for instance), but the program is in the program folder.
        Check("service: found in the program folder - no winget", log.Has("[INFO] Testfuchs ist bereits installiert.") && !log.Has("via Winget"), log.Text);

        d.TestInstallations = new List<string> { Fx32 };
        log.Clear();
        d.RestoreAppProfile(TestFox).Wait();
        Check("service: same installation as before", log.Has($"ist Standard für {Fx32} - wie auf dem alten PC"), log.Text);

        d.TestInstallations = new List<string>();
        log.Clear();
        d.RestoreAppProfile(TestFox).Wait();
        Check("service: not installed - profile default anyway", log.Has("[WARNUNG] Testfuchs ist auf diesem PC nicht installiert. Das Profil \"default\""), log.Text);
        Check("service: not installed - winget tried first", log.Has("Versuche, Testfuchs via Winget zu installieren"), log.Text);

        // Without profiles.ini in the backup.
        File.Move(Path.Combine(saved, "profiles.ini"), Path.Combine(saved, "profiles.bak"));
        log.Clear();
        d.RestoreAppProfile(TestFox).Wait();
        Check("service: without profiles.ini - notice", log.Has("[WARNUNG] Testfuchs: In der Sicherung steht kein Profil in profiles.ini"), log.Text);
        File.Move(Path.Combine(saved, "profiles.bak"), Path.Combine(saved, "profiles.ini"));

        // Writing fails (a folder sits where the temporary file should be).
        Directory.CreateDirectory(Path.Combine(saved, "profiles.ini.dasi"));
        d.TestInstallations = new List<string> { Fx64 };
        log.Clear();
        d.RestoreAppProfile(TestFox).Wait();
        Check("service: registering fails - error with a remedy", log.Has("[FEHLER] Testfuchs: Das Profil ließ sich nicht als Standard eintragen") && log.Has("-P"), log.Text);
        Directory.Delete(Path.Combine(saved, "profiles.ini.dasi"));

        // Paths of the old user and a slightly newer version in the profile.
        var profileData = Path.Combine(saved, "Profiles", "neu0abcd.default");
        File.AppendAllText(Path.Combine(profileData, "prefs.js"),
            "\nuser_pref(\"browser.download.dir\", \"C:\\\\Users\\\\Besitzer\\\\Downloads\");\n"
            + "user_pref(\"browser.cache.disk.parent_directory\", \"C:\\\\Users\\\\Besitzer\\\\AppData\\\\Local\\\\Mozilla\");\n");
        File.WriteAllText(Path.Combine(profileData, "compatibility.ini"), "[Compatibility]\r\nLastVersion=146.0.1_20261120123456/20261120123456\r\n");
        var instHere = FakeInstallation(Path.Combine(baseFolder, "Programme", "Testfuchs"), "146.0", "20261110094521");
        d.TestInstallations = new List<string> { instHere };
        log.Clear();
        d.RestoreAppProfile(TestFox).Wait();
        var prefsTarget = File.ReadAllText(Path.Combine(data, "Profiles", "neu0abcd.default", "prefs.js"));
        Check("service: paths of the old user switched to the chosen profile",
            log.Has("[INFO] Testfuchs: 2 Einstellungen in neu0abcd.default\\prefs.js zeigten auf den Benutzerordner des alten PCs (C:\\Users\\Besitzer)")
            && prefsTarget.Contains(target.Replace("\\", "\\\\") + "\\\\Downloads"), log.Text);
        Check("service: slightly newer version, same major version - no intervention",
            !log.Has("lief zuletzt mit") && File.Exists(Path.Combine(data, "Profiles", "neu0abcd.default", "compatibility.ini")), log.Text);
        File.WriteAllText(Path.Combine(profileData, "compatibility.ini"), "[Compatibility]\r\nLastVersion=147.0_20261201000000/20261201000000\r\n");
        log.Clear();
        d.RestoreAppProfile(TestFox).Wait();
        Check("service: newer major version - error with a remedy, check stays",
            log.Has("[FEHLER] Testfuchs: Das Profil lief zuletzt mit 147.0, hier ist erst 146.0 installiert") && log.Has("aktualisieren")
            && File.Exists(Path.Combine(data, "Profiles", "neu0abcd.default", "compatibility.ini")), log.Text);
        File.WriteAllText(Path.Combine(profileData, "compatibility.ini"), "[Compatibility]\r\nLastVersion=145.0_20261001000000/20261001000000\r\n");
        log.Clear();
        d.RestoreAppProfile(TestFox).Wait();
        Check("service: older version in the profile - no notice", !log.Has("lief zuletzt mit"), log.Text);
        File.Delete(Path.Combine(profileData, "compatibility.ini"));

        // Thunderbird: mail outside the profile - back it up and restore it.
        var birdOwner = Path.Combine(baseFolder, "Vogel-Besitzer");
        var birdData = AppCatalog.PathIn(birdOwner, TestBird.ProfileRel);
        var birdProfile = Path.Combine(birdData, "Profiles", "vogel.default");
        var extern1 = Path.Combine(baseFolder, "Mailablage", "Local Folders");
        WriteFile(Path.Combine(extern1, "Inbox"), "From: a@example.com");
        WriteFile(Path.Combine(extern1, "Inbox.msf"), "index");
        var inUser = Path.Combine(birdOwner, "Documents", "Mail");
        WriteFile(Path.Combine(birdData, "profiles.ini"), "[Profile0]\r\nName=default\r\nIsRelative=1\r\nPath=Profiles/vogel.default\r\nDefault=1\r\n");
        WriteFile(Path.Combine(birdProfile, "prefs.js"),
            $"user_pref(\"mail.server.server1.directory\", \"{Path.Combine(birdProfile, "ImapMail", "x").Replace("\\", "\\\\")}\");\n"
            + $"user_pref(\"mail.server.server2.directory\", \"{extern1.Replace("\\", "\\\\")}\");\n"
            + $"user_pref(\"mail.server.server3.directory\", \"{inUser.Replace("\\", "\\\\")}\");\n"
            + "user_pref(\"mail.server.server4.directory\", \"Q:\\\\gibt-es-nicht\\\\Mail\");\n");
        log.Clear();
        service(birdOwner).BackupAppProfile(TestBird).Wait();
        var list = Path.Combine(backup, BackupService.ThunderbirdExternalFolder, "Postfaecher.json");
        if (OperatingSystem.IsWindows())
        {
            Check("Thunderbird: mail outside the profile backed up too",
                log.Has("[ERFOLG] Testvogel: Mails von server2 außerhalb des Profils gesichert") && File.Exists(list)
                && File.Exists(Path.Combine(backup, BackupService.ThunderbirdExternalFolder, "1_server2", "Inbox")), log.Text);
            Check("Thunderbird: in the user profile - notice; missing folder - warning",
                log.Has("Die Mails von server3 liegen außerhalb des Thunderbird-Profils, aber im Benutzerprofil")
                && log.Has("[WARNUNG] Testvogel: Der Mailordner von server4 fehlt"), log.Text);

            Directory.Delete(extern1, true);
            log.Clear();
            service(Path.Combine(baseFolder, "Vogel-Anwender")).RestoreAppProfile(TestBird).Wait();
            Check("Thunderbird: mail written back to its location",
                log.Has("[ERFOLG] Testvogel: Mails von server2 an ihren Ort außerhalb des Profils zurückgeschrieben") && File.Exists(Path.Combine(extern1, "Inbox")), log.Text);

            // The drive does not exist here: into the profile folder, prefs.js adjusted.
            File.WriteAllText(list, File.ReadAllText(list).Replace(extern1.Replace("\\", "\\\\"), "Q:\\\\gibt-es-nicht\\\\Local Folders"));
            log.Clear();
            var userProfile2 = Path.Combine(baseFolder, "Vogel-Anwender2");
            service(userProfile2).RestoreAppProfile(TestBird).Wait();
            var newProfile = Path.Combine(AppCatalog.PathIn(userProfile2, TestBird.ProfileRel), "Profiles", "vogel.default");
            Check("Thunderbird: drive missing - mail in the profile, prefs.js adjusted",
                log.Has("das Laufwerk von Q:\\gibt-es-nicht\\Local Folders gibt es hier nicht") && File.Exists(Path.Combine(newProfile, "Mail", "Extern-server2", "Inbox"))
                && File.ReadAllText(Path.Combine(newProfile, "prefs.js")).Contains("mail.server.server2.directory-rel\", \"[ProfD]Mail/Extern-server2\""), log.Text);

            File.WriteAllText(list, "{ kaputt");
            log.Clear();
            service(userProfile2).RestoreAppProfile(TestBird).Wait();
            Check("Thunderbird: list unreadable - error", log.Has("[FEHLER] Testvogel: Die Liste der Mailordner außerhalb des Profils ist unlesbar"), log.Text);
            File.Delete(list);
        }

        // Without fixed folders: the real search for Firefox - there is one
        // installed on the Windows runner, usually not elsewhere.
        d.TestInstallations = null;
        log.Clear();
        d.RestoreAppProfile(TestFox).Wait();
        var real = OperatingSystem.IsWindows() ? MozillaProfile.Installations("firefox.exe", "Mozilla Firefox", target) : new List<string>();
        Check($"service: real search ({(real.Count == 0 ? "no Firefox" : string.Join(", ", real))})",
            real.Count == 0 ? log.Has("[WARNUNG] Testfuchs ist auf diesem PC nicht installiert") : log.Has($"ist jetzt Standard für {string.Join(", ", real)}"), log.Text);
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
        Console.WriteLine("\n== Firefox real: default profile after writing back ==");
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var installed = MozillaProfile.Installations("firefox.exe", "Mozilla Firefox", profile);
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || installed.Count == 0)
        {
            Console.WriteLine($"         (only in CI with an installed Firefox - here {(installed.Count == 0 ? "no Firefox" : "not CI")}, skipped)");
            return;
        }
        var firefox = installed[0];
        Console.WriteLine($"         Firefox: {firefox} (key {MozillaProfile.InstallHash(firefox)})");
        Check("real: installation folder as on disk", string.Equals(MozillaProfile.RealPath(firefox.ToUpperInvariant()), firefox, StringComparison.Ordinal),
            MozillaProfile.RealPath(firefox.ToUpperInvariant()));

        var data = AppCatalog.PathIn(profile, AppCatalog.Firefox.ProfileRel);
        var aside = data + "_dasi_pruefung";
        if (Directory.Exists(data)) Directory.Move(data, aside);
        var copies = new List<string>();
        try
        {
            // 1. Restore through the service - backup from a PC with 32-bit Firefox.
            var backup = Path.Combine(root, "firefox-echt");
            var saved = Path.Combine(backup, AppCatalog.Firefox.BackupFolder);
            MozillaData(saved, ProfilesIniLocked, ("neu0abcd.default", DateTime.UtcNow), ("alt0abcd.default", DateTime.UtcNow.AddYears(-3)));
            foreach (var p in new[] { "neu0abcd.default", "alt0abcd.default" })
                File.WriteAllText(Path.Combine(saved, "Profiles", p, "compatibility.ini"),
                    "[Compatibility]\r\nLastVersion=115.18.0_20241104101315/20241104101315\r\nLastOSABI=WINNT_x86-msvc\r\n");
            var c = new CancellationTokenState();
            var log = new CapturedLog();
            new BackupService(new ProcessRunner(c), c, log.Write) { SourcePath = profile, BackupPath = backup }.RestoreAppProfile(AppCatalog.Firefox).Wait();
            Check("real: Firefox already installed, profile restored, registered as default",
                log.Has("Firefox ist bereits installiert") && log.Has("[ERFOLG] Firefox Profil wiederhergestellt") && log.Has("ist jetzt Standard für"), log.Text);
            foreach (var old in Directory.GetDirectories(Path.GetDirectoryName(data)!, "Firefox_alt_*")) DeleteFolder(old);

            StartFirefox(Path.Combine(firefox, "firefox.exe"), () => Version(data, "neu0abcd.default") != "115.18.0_20241104101315/20241104101315");
            var freshlyCreated = NewProfiles(data);
            Check($"real: profile from Firefox ESR 115 (32 bit) - Firefox {MozillaProfile.InstalledVersion(firefox)?.Version} (64 bit) takes it", Version(data, "neu0abcd.default").Length > 0
                && Version(data, "neu0abcd.default") != "115.18.0_20241104101315/20241104101315",
                $"compatibility.ini: {Version(data, "neu0abcd.default")}");
            Check("real: no new, empty profile", freshlyCreated.Count == 0, string.Join(", ", freshlyCreated));

            // 2. Cross-check: the same backup without adjustment - as before.
            DeleteFolder(data);
            CopyFolder(saved, data);
            StartFirefox(Path.Combine(firefox, "firefox.exe"), () => NewProfiles(data).Count > 0);
            Check("real, cross-check: without the adjustment Firefox creates a new profile", NewProfiles(data).Count > 0, "none created");

            // 3. No installation found: only Default=1 - does Firefox take the profile?
            DeleteFolder(data);
            CopyFolder(saved, data);
            MozillaProfile.Adjust(data, Array.Empty<string>());
            StartFirefox(Path.Combine(firefox, "firefox.exe"), () => Version(data, "neu0abcd.default") != "115.18.0_20241104101315/20241104101315");
            Check("real: without an installation entry Firefox takes the default profile",
                Version(data, "neu0abcd.default") != "115.18.0_20241104101315/20241104101315" && NewProfiles(data).Count == 0,
                $"{Version(data, "neu0abcd.default")}; new: {string.Join(", ", NewProfiles(data))}");

            // 3b. The profile last ran with a newer version. Same major version:
            //     Firefox accepts it. Newer major version: Firefox rejects it - the
            //     service reports that as an error.
            if (MozillaProfile.InstalledVersion(firefox) is { } installedVersion && int.TryParse(installedVersion.Version.Split('.')[0], out var major))
            {
                foreach (var (lastVersion, takes) in new[] { ($"{installedVersion.Version}.99_29991231000000/29991231000000", true), ($"{major + 1}.0_29991231000000/29991231000000", false) })
                {
                    File.WriteAllText(Path.Combine(saved, "Profiles", "neu0abcd.default", "compatibility.ini"), $"[Compatibility]\r\nLastVersion={lastVersion}\r\n");
                    DeleteFolder(data);
                    var log2 = new CapturedLog();
                    new BackupService(new ProcessRunner(c), c, log2.Write) { SourcePath = profile, BackupPath = backup }.RestoreAppProfile(AppCatalog.Firefox).Wait();
                    foreach (var old in Directory.GetDirectories(Path.GetDirectoryName(data)!, "Firefox_alt_*")) DeleteFolder(old);
                    Check(takes ? "real: same major version, slightly newer - no notice" : "real: newer major version - error with a remedy",
                        takes ? !log2.Has("lief zuletzt mit") : log2.Has("lehnt ein Profil einer neueren Hauptversion ab"), log2.Text);
                    StartFirefox(Path.Combine(firefox, "firefox.exe"),
                        () => NewProfiles(data).Count > 0 || Version(data, "neu0abcd.default").StartsWith(installedVersion.Version + "_", StringComparison.Ordinal));
                    var taken = Version(data, "neu0abcd.default").StartsWith(installedVersion.Version + "_", StringComparison.Ordinal) && NewProfiles(data).Count == 0;
                    Check(takes ? $"real: Firefox {installedVersion.Version} takes a profile of {lastVersion.Split('_')[0]}" : $"real: Firefox {installedVersion.Version} rejects a profile of {lastVersion.Split('_')[0]}",
                        taken == takes, $"{Version(data, "neu0abcd.default")}; new: {string.Join(", ", NewProfiles(data))}");
                }
                File.WriteAllText(Path.Combine(saved, "Profiles", "neu0abcd.default", "compatibility.ini"),
                    "[Compatibility]\r\nLastVersion=115.18.0_20241104101315/20241104101315\r\nLastOSABI=WINNT_x86-msvc\r\n");
            }

            // 4. Hashes of every length: start Firefox from other folders (files
            //    hard-linked - no copying) and check which hash it registers under.
            foreach (var folder in new[] { @"C:\F", @"C:\FFox", @"C:\Firefox-1",
                                           @"C:\DaSi-Pruefung\Firefox mit einem sehr langen Ordnernamen fuer zwei Runden\Mozilla Firefox" })
            {
                if (!HardLink(firefox, folder)) { Console.WriteLine($"         {folder}: cannot be created, skipped"); continue; }
                copies.Add(folder);
                DeleteFolder(data);
                var real = MozillaProfile.RealPath(folder);
                var key = MozillaProfile.InstallHash(real);
                StartFirefox(Path.Combine(folder, "firefox.exe"), () => InstallKeys(data).Count > 0);
                var firefoxSays = InstallKeys(data);
                Check($"real: key for {folder} ({ByteLength(real)} bytes) as Firefox has it", firefoxSays.Contains(key),
                    $"Tool {key}, Firefox {string.Join(", ", firefoxSays)}");
            }
        }
        finally
        {
            KillAllNamed("firefox");
            try { DeleteFolder(data); } catch (Exception ex) { Console.WriteLine("         cleaning up: " + ex.Message); }
            if (Directory.Exists(aside)) Directory.Move(aside, data);
            foreach (var k in copies) try { Directory.Delete(k, true); } catch { }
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
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(30))
        {
            var list = Process.GetProcessesByName(name);
            if (list.Length == 0) return;
            foreach (var p in list) { try { p.Kill(true); p.WaitForExit(5000); } catch { } p.Dispose(); }
            System.Threading.Thread.Sleep(300);
        }
    }

    /// <summary>
    /// Asks "done?" while the program is running. If it is writing a file
    /// (profiles.ini) right now and holds it locked, that means: not yet.
    /// </summary>
    private static bool AskDone(Func<bool> finished)
    {
        try { return finished(); }
        catch (IOException) { return false; }
    }

    /// <summary>Deletes a folder if it exists - retrying while a program that just exited still holds files.</summary>
    private static void DeleteFolder(string folder)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); return; }
            catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < 40)
            { System.Threading.Thread.Sleep(500); }
        }
    }

    private static int ByteLength(string s) => s.Length * 2;

    private static void CopyFolder(string source, string target)
    {
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var fresh = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(fresh)!);
            File.Copy(file, fresh, true);
        }
    }

    private static string Version(string data, string profile)
    {
        var file = Path.Combine(data, "Profiles", profile, "compatibility.ini");
        try { return File.Exists(file) ? MozillaProfile.Ini.Read(File.ReadAllText(file)).Value("Compatibility", "LastVersion") ?? "" : ""; }
        catch { return ""; }
    }

    /// <summary>Profiles Firefox created itself (default-release ...).</summary>
    private static List<string> NewProfiles(string data)
    {
        var p = Path.Combine(data, "Profiles");
        return Directory.Exists(p)
            ? Directory.GetDirectories(p).Select(Path.GetFileName).OfType<string>()
                       .Where(n => n != "neu0abcd.default" && n != "alt0abcd.default").ToList()
            : new List<string>();
    }

    private static List<string> InstallKeys(string data)
    {
        try
        {
            var file = Path.Combine(data, "profiles.ini");
            return File.Exists(file)
                ? MozillaProfile.Ini.Read(File.ReadAllText(file)).Sections.Select(a => a.Name)
                    .Where(n => n.StartsWith("Install")).Select(n => n["Install".Length..]).ToList()
                : new List<string>();
        }
        catch { return new List<string>(); }
    }

    /// <summary>Starts Firefox without a window, waits until the condition holds (at most 45 s), and closes it.</summary>
    [SupportedOSPlatform("windows")]
    private static void StartFirefox(string exe, Func<bool> finished)
    {
        var clock = Stopwatch.StartNew();
        using (var p = Process.Start(new ProcessStartInfo(exe, "-headless -no-remote about:blank") { UseShellExecute = false }))
        {
            while (clock.Elapsed < TimeSpan.FromSeconds(45) && !AskDone(finished)) System.Threading.Thread.Sleep(500);
            // One more moment: let profiles.ini and compatibility.ini finish writing.
            System.Threading.Thread.Sleep(3000);
            try { p?.Kill(true); } catch { }
        }
        KillAllNamed("firefox");
        Console.WriteLine($"         {exe}: {clock.Elapsed.TotalSeconds:F0} s");
    }

    /// <summary>Recreates the folder, every file hard-linked to the original.</summary>
    [SupportedOSPlatform("windows")]
    private static bool HardLink(string source, string target)
    {
        try
        {
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var fresh = Path.Combine(target, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(fresh)!);
                if (!CreateHardLinkW(fresh, file, IntPtr.Zero)) File.Copy(file, fresh);
            }
            return true;
        }
        catch (Exception ex) { Console.WriteLine($"         {target}: {ex.Message}"); return false; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(string fresh, string present, IntPtr security);
}
