using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using WindowsDaSiTool.Services;

namespace DaSiTests;

/// <summary>
/// The migration with a real Thunderbird, as it happens in practice:
/// Thunderbird 32 bit on the old PC, 64 bit on the new one. In CI in two
/// steps; in between, the workflow uninstalls the 32-bit version and
/// installs the 64-bit version:
///
///  DASI_ONLY=thunderbird-old: Thunderbird (32 bit) creates its profile, plus
///    two accounts - "Local Folders" inside the profile and an archive
///    outside it (C:\DaSi-Mail\Archiv) - with one mail each. Then the tool
///    backs it up.
///  DASI_ONLY=thunderbird-new: profile folder and archive are gone (new PC).
///    Cross-check (for information only): the backup only copied back -
///    which profile does Thunderbird open? Then with the tool: Thunderbird
///    (64 bit) takes the old profile, and the archive is back.
///
/// The backup lives in DASI_BACKUP.
/// </summary>
internal static partial class Program
{
    private const string Tb32 = @"C:\Program Files (x86)\Mozilla Thunderbird";
    private const string Tb64 = @"C:\Program Files\Mozilla Thunderbird";
    private const string TbArchive = @"C:\DaSi-Mail\Archiv";
    private const string TbMarker = "DaSi-Pruefmail vom alten PC";

    private static string TbData => AppCatalog.PathIn(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), AppCatalog.Thunderbird.ProfileRel);

    private static string Mbox(string subject)
        => $"From - Mon Nov 25 10:00:00 2026\r\nFrom: alt@example.com\r\nTo: neu@example.com\r\nSubject: {subject}\r\nDate: Mon, 25 Nov 2026 10:00:00 +0100\r\n\r\n{TbMarker}\r\n\r\n";

    /// <summary>The profile folders under Profiles.</summary>
    private static List<string> TbProfiles()
    {
        var p = Path.Combine(TbData, "Profiles");
        return Directory.Exists(p) ? Directory.GetDirectories(p).Select(Path.GetFileName).OfType<string>().OrderBy(n => n).ToList() : new List<string>();
    }

    /// <summary>The profile profiles.ini assigns to an installation ("xxxx.default-release").</summary>
    private static string? TbProfileOf(string dataFolder, string installation)
    {
        var ini = Path.Combine(dataFolder, "profiles.ini");
        if (!File.Exists(ini)) return null;
        var path = MozillaProfile.Ini.Read(File.ReadAllText(ini)).Value("Install" + MozillaProfile.InstallHash(installation), "Default");
        return path is null ? null : Path.GetFileName(path.Replace('/', '\\'));
    }

    private static string TbVersion(string profile)
        => MozillaProfile.Ini.Read(File.Exists(Path.Combine(TbData, "Profiles", profile, "compatibility.ini"))
            ? File.ReadAllText(Path.Combine(TbData, "Profiles", profile, "compatibility.ini")) : "").Value("Compatibility", "LastVersion") ?? "";

    private static string TbAbi(string profile)
        => MozillaProfile.Ini.Read(File.Exists(Path.Combine(TbData, "Profiles", profile, "compatibility.ini"))
            ? File.ReadAllText(Path.Combine(TbData, "Profiles", profile, "compatibility.ini")) : "").Value("Compatibility", "LastOSABI") ?? "";

    /// <summary>
    /// Which profile Thunderbird 64 bit opened: the one whose compatibility.ini
    /// now carries the 64-bit ID (before, it had the 32-bit ID or nothing). The
    /// version alone does not tell - 32 and 64 bit carry the same one.
    /// </summary>
    private static List<string> Tb64Used()
        => TbProfiles().Where(p => TbAbi(p).Contains("x86_64", StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Starts Thunderbird without a window, waits until the condition holds (at most 60 s), and closes it.</summary>
    [SupportedOSPlatform("windows")]
    private static void StartThunderbird(string folder, Func<bool> finished)
    {
        var clock = Stopwatch.StartNew();
        using (var p = Process.Start(new ProcessStartInfo(Path.Combine(folder, "thunderbird.exe"), "-headless -no-remote") { UseShellExecute = false }))
        {
            while (clock.Elapsed < TimeSpan.FromSeconds(60) && !AskDone(finished)) System.Threading.Thread.Sleep(500);
            // One more moment: load the accounts, let profiles.ini and compatibility.ini finish writing.
            System.Threading.Thread.Sleep(8000);
            try { p?.Kill(true); } catch { }
        }
        KillAllNamed("thunderbird");
        Console.WriteLine($"         {folder}\\thunderbird.exe ({MozillaProfile.InstalledVersion(folder)?.Version}): {clock.Elapsed.TotalSeconds:F0} s");
    }

    private static void Dump(string title, string file)
    {
        Console.WriteLine($"   -- {title} --");
        if (!File.Exists(file)) { Console.WriteLine("         (missing)"); return; }
        foreach (var z in File.ReadAllLines(file)) Console.WriteLine("         " + z);
    }

    private static void DumpFolder(string title, string folder)
    {
        Console.WriteLine($"   -- {title}: {folder} --");
        if (!Directory.Exists(folder)) { Console.WriteLine("         (missing)"); return; }
        foreach (var d in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
            Console.WriteLine($"         {Path.GetRelativePath(folder, d)} ({new FileInfo(d).Length} bytes)");
    }

    // ------------------------------------------------------------ old PC

    [SupportedOSPlatform("windows")]
    private static void ThunderbirdOldPc()
    {
        Console.WriteLine("\n== Thunderbird real, old PC: 32-bit, create the profile, back it up ==");
        var backup = Environment.GetEnvironmentVariable("DASI_BACKUP") ?? throw new InvalidOperationException("DASI_BACKUP is not set");
        Check("old PC: Thunderbird 32-bit installed", File.Exists(Path.Combine(Tb32, "thunderbird.exe")), Tb32);
        if (!File.Exists(Path.Combine(Tb32, "thunderbird.exe"))) return;
        DeleteFolder(TbData);

        // First start: Thunderbird creates its profile.
        StartThunderbird(Tb32, () => TbProfileOf(TbData, Tb32) is { } p && TbVersion(p).Length > 0);
        Dump("profiles.ini (32 Bit)", Path.Combine(TbData, "profiles.ini"));
        var used = TbProfileOf(TbData, Tb32);
        Check("old PC: Thunderbird created a profile, assigned to the 32-bit installation",
            used is not null && Directory.Exists(Path.Combine(TbData, "Profiles", used)), $"profiles: {string.Join(", ", TbProfiles())}");
        if (used is null) return;
        var profile = Path.Combine(TbData, "Profiles", used);
        Dump("compatibility.ini (32 Bit)", Path.Combine(profile, "compatibility.ini"));

        // Two accounts: Local Folders inside the profile, an archive outside it.
        var localDir = Path.Combine(profile, "Mail", "Local Folders");
        Directory.CreateDirectory(localDir);
        File.WriteAllText(Path.Combine(localDir, "Inbox"), Mbox("Lokale Ordner"));
        Directory.CreateDirectory(TbArchive);
        File.WriteAllText(Path.Combine(TbArchive, "Inbox"), Mbox("Archiv ausserhalb des Profils"));
        string Js(string path) => path.Replace(@"\", @"\\");
        File.AppendAllText(Path.Combine(profile, "prefs.js"),
            "\nuser_pref(\"mail.accountmanager.accounts\", \"account1,account2\");\n"
            + "user_pref(\"mail.accountmanager.localfoldersserver\", \"server1\");\n"
            + "user_pref(\"mail.account.account1.server\", \"server1\");\n"
            + "user_pref(\"mail.account.account2.server\", \"server2\");\n"
            + "user_pref(\"mail.server.server1.type\", \"none\");\n"
            + "user_pref(\"mail.server.server1.hostname\", \"Local Folders\");\n"
            + "user_pref(\"mail.server.server1.name\", \"Lokale Ordner\");\n"
            + "user_pref(\"mail.server.server1.userName\", \"nobody\");\n"
            + $"user_pref(\"mail.server.server1.directory\", \"{Js(localDir)}\");\n"
            + "user_pref(\"mail.server.server1.directory-rel\", \"[ProfD]Mail/Local Folders\");\n"
            + "user_pref(\"mail.server.server2.type\", \"none\");\n"
            + "user_pref(\"mail.server.server2.hostname\", \"Archiv\");\n"
            + "user_pref(\"mail.server.server2.name\", \"DaSi-Archiv\");\n"
            + "user_pref(\"mail.server.server2.userName\", \"nobody\");\n"
            + $"user_pref(\"mail.server.server2.directory\", \"{Js(TbArchive)}\");\n");

        // Thunderbird loads the accounts once (as in everyday use), then the backup runs.
        StartThunderbird(Tb32, () => false);
        DumpFolder("Archiv nach dem Start", TbArchive);

        var c = new CancellationTokenState();
        var log = new CapturedLog();
        new BackupService(new ProcessRunner(c), c, log.Write)
        {
            SourcePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            BackupPath = backup,
        }.BackupAppProfile(AppCatalog.Thunderbird).Wait();
        foreach (var z in log.Lines.Where(z => z.Contains("[") && !z.Contains("Beende"))) Console.WriteLine("         service: " + z.Trim());
        Check("old PC: profile backed up", log.Has("[ERFOLG] Thunderbird Profil gesichert"), log.Text);
        Check("old PC: archive outside the profile backed up too", log.Has("[ERFOLG] Thunderbird: Mails von server2 außerhalb des Profils gesichert")
            && File.Exists(Path.Combine(backup, BackupService.ThunderbirdExternalFolder, "1_server2", "Inbox")), log.Text);
    }

    // ------------------------------------------------------------ new PC

    [SupportedOSPlatform("windows")]
    private static void ThunderbirdNewPc()
    {
        Console.WriteLine("\n== Thunderbird real, new PC: 64-bit, restore ==");
        var backup = Environment.GetEnvironmentVariable("DASI_BACKUP") ?? throw new InvalidOperationException("DASI_BACKUP is not set");
        Check("new PC: Thunderbird 64-bit installed, 32-bit no longer",
            File.Exists(Path.Combine(Tb64, "thunderbird.exe")) && !File.Exists(Path.Combine(Tb32, "thunderbird.exe")));
        if (!File.Exists(Path.Combine(Tb64, "thunderbird.exe"))) return;
        var saved = Path.Combine(backup, AppCatalog.Thunderbird.BackupFolder);
        var oldProfile = TbProfileOf(saved, Tb32);
        var count = MozillaProfile.ProfileFolders(saved).Count;
        Check("new PC: backup of the old PC present", oldProfile is not null, saved);
        if (oldProfile is null) return;
        Console.WriteLine($"         profile of the old PC: {oldProfile} (of {count} profiles)");

        void NewPc()
        {
            KillAllNamed("thunderbird");
            DeleteFolder(TbData);
            DeleteFolder(Path.GetDirectoryName(TbArchive)!);
            foreach (var old in Directory.Exists(Path.GetDirectoryName(TbData)!) ? Directory.GetDirectories(Path.GetDirectoryName(TbData)!, "Thunderbird_alt_*") : Array.Empty<string>())
                DeleteFolder(old);
        }

        // 1. Cross-check: the backup only copied back.
        NewPc();
        CopyFolder(saved, TbData);
        StartThunderbird(Tb64, () => Tb64Used().Count > 0);
        Dump("profiles.ini nach dem Start (Gegenprobe)", Path.Combine(TbData, "profiles.ini"));
        var crossCheck = Tb64Used();
        Console.WriteLine($"         profiles: {string.Join(", ", TbProfiles())}; opened by Thunderbird 64-bit: {string.Join(", ", crossCheck)}");
        // For information only: unlike Firefox, Thunderbird (161, CI) takes over
        // another installation's profile even without adjustment - it registers an
        // entry of its own pointing to the same profile.
        Console.WriteLine(crossCheck.Contains(oldProfile)
            ? "         cross-check: Thunderbird 64-bit takes over the profile of the 32-bit installation even without the adjustment."
            : $"         cross-check: without the adjustment Thunderbird 64-bit opens a different profile ({string.Join(", ", crossCheck)}) - the old one would have appeared empty.");

        // 2. With the tool.
        NewPc();
        var c = new CancellationTokenState();
        var log = new CapturedLog();
        new BackupService(new ProcessRunner(c), c, log.Write)
        {
            SourcePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            BackupPath = backup,
        }.RestoreAppProfile(AppCatalog.Thunderbird).Wait();
        foreach (var z in log.Lines.Where(z => z.Contains("[") && !z.Contains("Beende"))) Console.WriteLine("         service: " + z.Trim());
        Check("tool: profile restored, default for Thunderbird 64-bit, old location detected",
            log.Has("[ERFOLG] Thunderbird Profil wiederhergestellt") && log.Has($"ist jetzt Standard für {Tb64}") && log.Has($"lief Thunderbird aus {Tb32}"), log.Text);
        Check("tool: archive outside the profile restored to its location",
            log.Has("[ERFOLG] Thunderbird: Mails von server2 an ihren Ort außerhalb des Profils zurückgeschrieben")
            && File.Exists(Path.Combine(TbArchive, "Inbox")) && File.ReadAllText(Path.Combine(TbArchive, "Inbox")).Contains(TbMarker), log.Text);
        Dump("profiles.ini nach dem Zurueckschreiben", Path.Combine(TbData, "profiles.ini"));

        var before = TbAbi(oldProfile);
        Check("before the start: the profile last ran with 32 bit", before.Contains("x86-msvc", StringComparison.OrdinalIgnoreCase), before);
        StartThunderbird(Tb64, () => Tb64Used().Count > 0);
        Dump("compatibility.ini nach dem Start", Path.Combine(TbData, "Profiles", oldProfile, "compatibility.ini"));
        var opened = Tb64Used();
        Check("Thunderbird 64-bit opens the profile of the old PC (32-bit) - and only that one",
            opened.Count == 1 && opened[0] == oldProfile, $"opened: {string.Join(", ", opened)}, expected {oldProfile}; ABI before {before}, now {TbAbi(oldProfile)}");
        Check("no new, empty profile", TbProfiles().Count == count, string.Join(", ", TbProfiles()));
        var prefs = File.ReadAllText(Path.Combine(TbData, "Profiles", oldProfile, "prefs.js"));
        Check("accounts and mail still there: Local Folders, archive",
            prefs.Contains("\"mail.server.server2.directory\", \"C:\\\\DaSi-Mail\\\\Archiv\"")
            && File.ReadAllText(Path.Combine(TbData, "Profiles", oldProfile, "Mail", "Local Folders", "Inbox")).Contains(TbMarker)
            && File.ReadAllText(Path.Combine(TbArchive, "Inbox")).Contains(TbMarker));
        DumpFolder("Archiv nach dem Start (64 Bit)", TbArchive);
    }
}
