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

    private static string FxCompat(string profil, string schluessel)
    {
        var datei = Path.Combine(FxData, "Profiles", profil, "compatibility.ini");
        return File.Exists(datei) ? MozillaProfile.Ini.Read(File.ReadAllText(datei)).Value("Compatibility", schluessel) ?? "" : "";
    }

    /// <summary>The profiles Firefox 64 bit has opened (64-bit ID in compatibility.ini).</summary>
    private static List<string> Fx64Used()
        => FxProfiles().Where(p => FxCompat(p, "LastOSABI").Contains("x86_64", StringComparison.OrdinalIgnoreCase)).ToList();

    [SupportedOSPlatform("windows")]
    private static void StartFirefoxForMigration(string ordner, Func<bool> fertig)
    {
        var uhr = Stopwatch.StartNew();
        using (var p = Process.Start(new ProcessStartInfo(Path.Combine(ordner, "firefox.exe"), "-headless -no-remote about:blank") { UseShellExecute = false }))
        {
            while (uhr.Elapsed < TimeSpan.FromSeconds(60) && !AskDone(fertig)) System.Threading.Thread.Sleep(500);
            System.Threading.Thread.Sleep(5000);
            try { p?.Kill(true); } catch { }
        }
        KillAllNamed("firefox");
        Console.WriteLine($"         {ordner}\\firefox.exe ({MozillaProfile.InstalledVersion(ordner)?.Version}): {uhr.Elapsed.TotalSeconds:F0} s");
    }

    // ------------------------------------------------------------ old PC

    [SupportedOSPlatform("windows")]
    private static void FirefoxOldPc()
    {
        Console.WriteLine("\n== Firefox real, old PC: ESR 32-bit, create the profile, back it up ==");
        var sicherung = Environment.GetEnvironmentVariable("DASI_BACKUP") ?? throw new InvalidOperationException("DASI_BACKUP is not set");
        var esr = MozillaProfile.InstalledVersion(FxEsr32);
        Check("old PC: Firefox ESR 32-bit installed", File.Exists(Path.Combine(FxEsr32, "firefox.exe")), $"{FxEsr32}: {esr?.Version}");
        if (!File.Exists(Path.Combine(FxEsr32, "firefox.exe"))) return;
        DeleteFolder(FxData);

        // First start: Firefox ESR creates its profile ("default-esr").
        StartFirefoxForMigration(FxEsr32, () => TbProfileOf(FxData, FxEsr32) is { } p && FxCompat(p, "LastVersion").Length > 0);
        Dump("profiles.ini (ESR 32 Bit)", Path.Combine(FxData, "profiles.ini"));
        var benutzt = TbProfileOf(FxData, FxEsr32);
        Check("old PC: Firefox ESR created its profile, assigned to the 32-bit installation",
            benutzt is not null && Directory.Exists(Path.Combine(FxData, "Profiles", benutzt)), $"profiles: {string.Join(", ", FxProfiles())}");
        if (benutzt is null) return;
        Dump("compatibility.ini (ESR 32 Bit)", Path.Combine(FxData, "Profiles", benutzt, "compatibility.ini"));
        File.AppendAllText(Path.Combine(FxData, "Profiles", benutzt, "prefs.js"), "\n" + FxMarker + "\n");

        var c = new CancellationTokenState();
        var log = new CapturedLog();
        new BackupService(new ProcessRunner(c), c, log.Write)
        {
            SourcePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            BackupPath = sicherung,
        }.BackupAppProfile(AppCatalog.Firefox).Wait();
        foreach (var z in log.Lines.Where(z => z.Contains("[") && !z.Contains("Beende"))) Console.WriteLine("         service: " + z.Trim());
        Check("old PC: profile backed up", log.Has("[ERFOLG] Firefox Profil gesichert"), log.Text);
    }

    // ------------------------------------------------------------ new PC

    [SupportedOSPlatform("windows")]
    private static void FirefoxNewPc()
    {
        Console.WriteLine("\n== Firefox real, new PC: current release 64-bit, restore ==");
        var sicherung = Environment.GetEnvironmentVariable("DASI_BACKUP") ?? throw new InvalidOperationException("DASI_BACKUP is not set");
        var aktuell = MozillaProfile.InstalledVersion(FxCurrent64);
        Check("new PC: current Firefox 64-bit present, ESR 32-bit no longer",
            File.Exists(Path.Combine(FxCurrent64, "firefox.exe")) && !File.Exists(Path.Combine(FxEsr32, "firefox.exe")), $"{FxCurrent64}: {aktuell?.Version}");
        if (!File.Exists(Path.Combine(FxCurrent64, "firefox.exe"))) return;
        var gesichert = Path.Combine(sicherung, AppCatalog.Firefox.BackupFolder);
        var altesProfil = TbProfileOf(gesichert, FxEsr32);
        var anzahl = MozillaProfile.ProfileFolders(gesichert).Count;
        Check("new PC: backup of the old PC present", altesProfil is not null, gesichert);
        if (altesProfil is null) return;
        Console.WriteLine($"         profile of the old PC: {altesProfil} (of {anzahl} profiles), last run with {FxCompatSummary(gesichert, altesProfil)}");

        void NewPc()
        {
            KillAllNamed("firefox");
            DeleteFolder(FxData);
            foreach (var alt in Directory.Exists(Path.GetDirectoryName(FxData)!) ? Directory.GetDirectories(Path.GetDirectoryName(FxData)!, "Firefox_alt_*") : Array.Empty<string>())
                DeleteFolder(alt);
        }

        // 1. Cross-check (for information): the backup only copied back.
        NewPc();
        CopyFolder(gesichert, FxData);
        StartFirefoxForMigration(FxCurrent64, () => Fx64Used().Count > 0 || FxProfiles().Count > anzahl);
        Dump("profiles.ini nach dem Start (Gegenprobe)", Path.Combine(FxData, "profiles.ini"));
        var gegenprobe = Fx64Used();
        Console.WriteLine(gegenprobe.Contains(altesProfil)
            ? "         cross-check: Firefox 64-bit opens the profile of the ESR installation even without the adjustment."
            : $"         cross-check: without the adjustment Firefox 64-bit opens {(gegenprobe.Count > 0 ? string.Join(", ", gegenprobe) : "a new profile")} - the profile of the old PC would stay unused, Firefox would appear empty.");
        Check("cross-check: without the adjustment Firefox does not take the profile of the old PC (the customer's bug)",
            !gegenprobe.Contains(altesProfil), $"opened: {string.Join(", ", gegenprobe)}; profiles: {string.Join(", ", FxProfiles())}");

        // 2. With the tool.
        NewPc();
        var c = new CancellationTokenState();
        var log = new CapturedLog();
        new BackupService(new ProcessRunner(c), c, log.Write)
        {
            SourcePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            BackupPath = sicherung,
        }.RestoreAppProfile(AppCatalog.Firefox).Wait();
        foreach (var z in log.Lines.Where(z => z.Contains("[") && !z.Contains("Beende"))) Console.WriteLine("         service: " + z.Trim());
        Check("tool: profile restored, default for Firefox 64-bit, old location detected",
            log.Has("[ERFOLG] Firefox Profil wiederhergestellt") && log.Has($"ist jetzt Standard für {FxCurrent64}") && log.Has($"lief Firefox aus {FxEsr32}"), log.Text);
        Check("tool: no message about the version (ESR is older than the current one)", !log.Has("lief zuletzt mit"), log.Text);
        // Uninstalling ESR removes the shared "App Paths" entry.
        Check("tool: Firefox 64-bit detected as installed - no winget", log.Has("[INFO] Firefox ist bereits installiert.") && !log.Has("via Winget"), log.Text);
        Dump("profiles.ini nach dem Zurueckschreiben", Path.Combine(FxData, "profiles.ini"));

        StartFirefoxForMigration(FxCurrent64, () => Fx64Used().Count > 0 || FxProfiles().Count > anzahl);
        Dump("compatibility.ini nach dem Start", Path.Combine(FxData, "Profiles", altesProfil, "compatibility.ini"));
        var geoeffnet = Fx64Used();
        Check($"Firefox {aktuell?.Version} (64-bit) opens the profile of the old PC (ESR 32-bit) - and only that one",
            geoeffnet.Count == 1 && geoeffnet[0] == altesProfil, $"opened: {string.Join(", ", geoeffnet)}, expected {altesProfil}");
        Check("no new, empty profile", FxProfiles().Count == anzahl, string.Join(", ", FxProfiles()));
        Check("marker of the old PC in the opened profile",
            File.ReadAllText(Path.Combine(FxData, "Profiles", altesProfil, "prefs.js")).Contains(FxMarker));
    }

    private static string FxCompatSummary(string datenOrdner, string profil)
    {
        var datei = Path.Combine(datenOrdner, "Profiles", profil, "compatibility.ini");
        return File.Exists(datei) ? MozillaProfile.Ini.Read(File.ReadAllText(datei)).Value("Compatibility", "LastVersion") + " / "
            + MozillaProfile.Ini.Read(File.ReadAllText(datei)).Value("Compatibility", "LastOSABI") : "";
    }
}
