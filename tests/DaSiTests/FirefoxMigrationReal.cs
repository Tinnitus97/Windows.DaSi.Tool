using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using WindowsDaSiTool.Services;

namespace DaSiTests;

/// <summary>
/// The migration with a real Firefox, as it happens in practice: Firefox ESR
/// 32 bit on the old PC, the current 64-bit release on the new one. In CI
/// in two steps; in between, the workflow uninstalls Firefox ESR; the
/// current 64-bit release is installed on the Windows runner:
///
///  DASI_ONLY=firefox-old: Firefox ESR (32 bit) creates its profile, plus a
///    setting as a marker. Then the tool backs it up.
///  DASI_ONLY=firefox-new: data folder gone (new PC). Cross-check for
///    information: the backup only copied back - which profile does Firefox
///    open? Then with the tool: Firefox (64 bit) opens the old PC's profile.
///
/// The backup lives in DASI_BACKUP.
/// </summary>
internal static partial class Program
{
    private const string FxEsr32 = @"C:\Program Files (x86)\Mozilla Firefox";
    private const string FxCurrent64 = @"C:\Program Files\Mozilla Firefox";
    private const string FxMarker = "user_pref(\"dasi.umzug.marke\", \"alter PC\");";

    private static string FxData => AppCatalog.PathIn(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), AppCatalog.Firefox.ProfileRel);

    private static List<string> FxProfiles()
    {
        var p = Path.Combine(FxData, "Profiles");
        return Directory.Exists(p) ? Directory.GetDirectories(p).Select(Path.GetFileName).OfType<string>().OrderBy(n => n).ToList() : new List<string>();
    }

    private static string FxCompat(string profile, string key)
    {
        var file = Path.Combine(FxData, "Profiles", profile, "compatibility.ini");
        return File.Exists(file) ? MozillaProfile.Ini.Read(File.ReadAllText(file)).Value("Compatibility", key) ?? "" : "";
    }

    /// <summary>The profiles Firefox 64 bit has opened (64-bit ID in compatibility.ini).</summary>
    private static List<string> Fx64Used()
        => FxProfiles().Where(p => FxCompat(p, "LastOSABI").Contains("x86_64", StringComparison.OrdinalIgnoreCase)).ToList();

    [SupportedOSPlatform("windows")]
    private static void StartFirefoxForMigration(string folder, Func<bool> finished)
    {
        var clock = Stopwatch.StartNew();
        using (var p = Process.Start(new ProcessStartInfo(Path.Combine(folder, "firefox.exe"), "-headless -no-remote about:blank") { UseShellExecute = false }))
        {
            while (clock.Elapsed < TimeSpan.FromSeconds(60) && !AskDone(finished)) System.Threading.Thread.Sleep(500);
            System.Threading.Thread.Sleep(5000);
            try { p?.Kill(true); } catch { }
        }
        KillAllNamed("firefox");
        Console.WriteLine($"         {folder}\\firefox.exe ({MozillaProfile.InstalledVersion(folder)?.Version}): {clock.Elapsed.TotalSeconds:F0} s");
    }

    // ------------------------------------------------------------ old PC

    [SupportedOSPlatform("windows")]
    private static void FirefoxOldPc()
    {
        Console.WriteLine("\n== Firefox real, old PC: ESR 32-bit, create the profile, back it up ==");
        var backup = Environment.GetEnvironmentVariable("DASI_BACKUP") ?? throw new InvalidOperationException("DASI_BACKUP is not set");
        var esr = MozillaProfile.InstalledVersion(FxEsr32);
        Check("old PC: Firefox ESR 32-bit installed", File.Exists(Path.Combine(FxEsr32, "firefox.exe")), $"{FxEsr32}: {esr?.Version}");
        if (!File.Exists(Path.Combine(FxEsr32, "firefox.exe"))) return;
        DeleteFolder(FxData);

        // First start: Firefox ESR creates its profile ("default-esr").
        StartFirefoxForMigration(FxEsr32, () => TbProfileOf(FxData, FxEsr32) is { } p && FxCompat(p, "LastVersion").Length > 0);
        Dump("profiles.ini (ESR 32 Bit)", Path.Combine(FxData, "profiles.ini"));
        var used = TbProfileOf(FxData, FxEsr32);
        Check("old PC: Firefox ESR created its profile, assigned to the 32-bit installation",
            used is not null && Directory.Exists(Path.Combine(FxData, "Profiles", used)), $"profiles: {string.Join(", ", FxProfiles())}");
        if (used is null) return;
        Dump("compatibility.ini (ESR 32 Bit)", Path.Combine(FxData, "Profiles", used, "compatibility.ini"));
        File.AppendAllText(Path.Combine(FxData, "Profiles", used, "prefs.js"), "\n" + FxMarker + "\n");

        var c = new CancellationTokenState();
        var log = new CapturedLog();
        new BackupService(new ProcessRunner(c), c, log.Write)
        {
            SourcePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            BackupPath = backup,
        }.BackupAppProfile(AppCatalog.Firefox).Wait();
        foreach (var z in log.Lines.Where(z => z.Contains("[") && !z.Contains("Beende"))) Console.WriteLine("         service: " + z.Trim());
        Check("old PC: profile backed up", log.Has("[ERFOLG] Firefox Profil gesichert"), log.Text);
    }

    // ------------------------------------------------------------ new PC

    [SupportedOSPlatform("windows")]
    private static void FirefoxNewPc()
    {
        Console.WriteLine("\n== Firefox real, new PC: current release 64-bit, restore ==");
        var backup = Environment.GetEnvironmentVariable("DASI_BACKUP") ?? throw new InvalidOperationException("DASI_BACKUP is not set");
        var current = MozillaProfile.InstalledVersion(FxCurrent64);
        Check("new PC: current Firefox 64-bit present, ESR 32-bit no longer",
            File.Exists(Path.Combine(FxCurrent64, "firefox.exe")) && !File.Exists(Path.Combine(FxEsr32, "firefox.exe")), $"{FxCurrent64}: {current?.Version}");
        if (!File.Exists(Path.Combine(FxCurrent64, "firefox.exe"))) return;
        var saved = Path.Combine(backup, AppCatalog.Firefox.BackupFolder);
        var oldProfile = TbProfileOf(saved, FxEsr32);
        var count = MozillaProfile.ProfileFolders(saved).Count;
        Check("new PC: backup of the old PC present", oldProfile is not null, saved);
        if (oldProfile is null) return;
        Console.WriteLine($"         profile of the old PC: {oldProfile} (of {count} profiles), last run with {FxCompatSummary(saved, oldProfile)}");

        void NewPc()
        {
            KillAllNamed("firefox");
            DeleteFolder(FxData);
            foreach (var old in Directory.Exists(Path.GetDirectoryName(FxData)!) ? Directory.GetDirectories(Path.GetDirectoryName(FxData)!, "Firefox_alt_*") : Array.Empty<string>())
                DeleteFolder(old);
        }

        // 1. Cross-check (for information): the backup only copied back.
        NewPc();
        CopyFolder(saved, FxData);
        StartFirefoxForMigration(FxCurrent64, () => Fx64Used().Count > 0 || FxProfiles().Count > count);
        Dump("profiles.ini nach dem Start (Gegenprobe)", Path.Combine(FxData, "profiles.ini"));
        var crossCheck = Fx64Used();
        Console.WriteLine(crossCheck.Contains(oldProfile)
            ? "         cross-check: Firefox 64-bit opens the profile of the ESR installation even without the adjustment."
            : $"         cross-check: without the adjustment Firefox 64-bit opens {(crossCheck.Count > 0 ? string.Join(", ", crossCheck) : "a new profile")} - the profile of the old PC would stay unused, Firefox would appear empty.");
        Check("cross-check: without the adjustment Firefox does not take the profile of the old PC (the customer's bug)",
            !crossCheck.Contains(oldProfile), $"opened: {string.Join(", ", crossCheck)}; profiles: {string.Join(", ", FxProfiles())}");

        // 2. With the tool.
        NewPc();
        var c = new CancellationTokenState();
        var log = new CapturedLog();
        new BackupService(new ProcessRunner(c), c, log.Write)
        {
            SourcePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            BackupPath = backup,
        }.RestoreAppProfile(AppCatalog.Firefox).Wait();
        foreach (var z in log.Lines.Where(z => z.Contains("[") && !z.Contains("Beende"))) Console.WriteLine("         service: " + z.Trim());
        Check("tool: profile restored, default for Firefox 64-bit, old location detected",
            log.Has("[ERFOLG] Firefox Profil wiederhergestellt") && log.Has($"ist jetzt Standard für {FxCurrent64}") && log.Has($"lief Firefox aus {FxEsr32}"), log.Text);
        Check("tool: no message about the version (ESR is older than the current one)", !log.Has("lief zuletzt mit"), log.Text);
        // Uninstalling ESR removes the shared "App Paths" entry.
        Check("tool: Firefox 64-bit detected as installed - no winget", log.Has("[INFO] Firefox ist bereits installiert.") && !log.Has("via Winget"), log.Text);
        Dump("profiles.ini nach dem Zurueckschreiben", Path.Combine(FxData, "profiles.ini"));

        StartFirefoxForMigration(FxCurrent64, () => Fx64Used().Count > 0 || FxProfiles().Count > count);
        Dump("compatibility.ini nach dem Start", Path.Combine(FxData, "Profiles", oldProfile, "compatibility.ini"));
        var opened = Fx64Used();
        Check($"Firefox {current?.Version} (64-bit) opens the profile of the old PC (ESR 32-bit) - and only that one",
            opened.Count == 1 && opened[0] == oldProfile, $"opened: {string.Join(", ", opened)}, expected {oldProfile}");
        Check("no new, empty profile", FxProfiles().Count == count, string.Join(", ", FxProfiles()));
        Check("marker of the old PC in the opened profile",
            File.ReadAllText(Path.Combine(FxData, "Profiles", oldProfile, "prefs.js")).Contains(FxMarker));
    }

    private static string FxCompatSummary(string dataFolder, string profile)
    {
        var file = Path.Combine(dataFolder, "Profiles", profile, "compatibility.ini");
        return File.Exists(file) ? MozillaProfile.Ini.Read(File.ReadAllText(file)).Value("Compatibility", "LastVersion") + " / "
            + MozillaProfile.Ini.Read(File.ReadAllText(file)).Value("Compatibility", "LastOSABI") : "";
    }
}
