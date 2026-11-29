using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DaSiTesting;
using WindowsDaSiTool.Services;

namespace DaSiTests;

/// <summary>
/// Tests for the services that had none of their own at first: language,
/// system helpers, cancellation and performance mode, process start, update
/// over HTTP and installing winget.
/// </summary>
internal static partial class Program
{
    /// <summary>Collects a service's log lines - like the program's window does.</summary>
    private sealed class CapturedLog
    {
        private readonly List<string> _lines = new();
        public void Write(string z) { lock (_lines) _lines.Add(z); }
        public List<string> Lines { get { lock (_lines) return _lines.ToList(); } }
        public bool Has(string teil) => Lines.Any(z => z.Contains(teil, StringComparison.OrdinalIgnoreCase));
        public int Count(string teil) => Lines.Count(z => z.Contains(teil, StringComparison.OrdinalIgnoreCase));
        public string Text => string.Join(" | ", Lines).Replace("\r", "").Replace("\n", " / ");
        public void Clear() { lock (_lines) _lines.Clear(); }
    }

    private static void LocalizerCheck()
    {
        Console.WriteLine("\n== Language (Localizer) ==");
        var vorher = Localizer.I.Lang;
        int meldungen = 0;
        Action zaehlen = () => meldungen++;
        Localizer.I.LanguageChanged += zaehlen;
        try
        {
            Localizer.I.Lang = AppLang.En;
            Check("English: Tr returns the English text", Loc.Tr("Ja", "Yes") == "Yes" && Localizer.I.Tr("a", "b") == "b");
            Localizer.I.Lang = AppLang.En;   // no change - no event
            Localizer.I.Lang = AppLang.De;
            Check("German: Tr returns the German text", Loc.Tr("Ja", "Yes") == "Ja");
            Check("every real language change is reported exactly once", meldungen == 2, $"{meldungen} messages");
        }
        finally
        {
            Localizer.I.LanguageChanged -= zaehlen;
            Localizer.I.Lang = vorher;
        }
    }

    private static void SystemHelpersCheck(string root)
    {
        Console.WriteLine("\n== System helpers ==");
        var enc = SystemHelpers.ConsoleEncoding;
        Check("console encoding is determined and remembered", enc is not null && ReferenceEquals(enc, SystemHelpers.ConsoleEncoding));
        if (OperatingSystem.IsWindows())
            Check("console encoding is the OEM code page (not the UTF-8 fallback)", enc!.CodePage != 65001, $"CodePage {enc!.CodePage}");

        var appDir = SystemHelpers.GetApplicationDirectory();
        Check("program folder = folder of the running EXE", Directory.Exists(appDir)
            && string.Equals(Path.GetFullPath(appDir).TrimEnd('\\', '/'),
                             Path.GetFullPath(Path.GetDirectoryName(Environment.ProcessPath)!).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase),
            appDir);

        bool hell = SystemHelpers.IsWindowsLightTheme();
        if (OperatingSystem.IsWindows())
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var erwartet = k?.GetValue("AppsUseLightTheme") is int v && v != 0;
            Check("light/dark as in the registry (AppsUseLightTheme)", hell == erwartet, $"{hell} / {erwartet}");
        }
        else Check("without registry: dark", !hell);

        // The test project runs with the invariant culture - which is neither de
        // nor en, so the fallback applies. The UI tests check de/en.
        Check("language: unknown culture -> German", SystemHelpers.GetWindowsLanguage() == "de");

        var profile = SystemHelpers.GetUserProfiles();
        Check("profile list: no system or service profiles",
            !profile.Any(p => new[] { "Default", "Public", "All Users", "Default User" }.Contains(Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)),
            string.Join(", ", profile));
        if (OperatingSystem.IsWindows())
        {
            var eigenes = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Check("profile list contains the own profile", profile.Contains(eigenes, StringComparer.OrdinalIgnoreCase), string.Join(", ", profile));
            Check("profile list is sorted by name",
                profile.SequenceEqual(profile.OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)));
        }

        bool akku = SystemHelpers.IsOnBattery(out var prozent);
        Check("battery level: -1 (unknown) or 0-100", prozent >= -1 && prozent <= 100, $"{akku}, {prozent} %");
        if (OperatingSystem.IsWindows()) Check("test computer without a battery does not count as running on battery", !akku);

        Check("free space in the temp folder > 0", SystemHelpers.GetFreeSpace(Path.GetTempPath()) > 0);
        Check("free space: empty path -> -1", SystemHelpers.GetFreeSpace("") == -1);
        if (OperatingSystem.IsWindows())
        {
            var frei = "QRSTUVWXYZ".Select(c => c + @":\").FirstOrDefault(l => !DriveInfo.GetDrives().Any(d => string.Equals(d.Name, l, StringComparison.OrdinalIgnoreCase)));
            if (frei is not null) Check($"free space: drive {frei} missing -> -1", SystemHelpers.GetFreeSpace(frei + "x") == -1);
        }

        // Folder size with exclusion and cancellation.
        var baum = Path.Combine(root, "groesse");
        Directory.CreateDirectory(Path.Combine(baum, "a", "tief"));
        Directory.CreateDirectory(Path.Combine(baum, "weg"));
        File.WriteAllBytes(Path.Combine(baum, "eins.bin"), new byte[1000]);
        File.WriteAllBytes(Path.Combine(baum, "a", "zwei.bin"), new byte[234]);
        File.WriteAllBytes(Path.Combine(baum, "a", "tief", "drei.bin"), new byte[66]);
        File.WriteAllBytes(Path.Combine(baum, "weg", "gross.bin"), new byte[50_000]);
        Check("folder size: everything", SystemHelpers.GetDirectorySize(baum) == 51_300, SystemHelpers.GetDirectorySize(baum).ToString());
        Check("folder size: excluded folder does not count",
            SystemHelpers.GetDirectorySize(baum, new[] { Path.Combine(baum, "weg") }) == 1_300);
        Check("folder size: missing folder -> 0", SystemHelpers.GetDirectorySize(Path.Combine(root, "gibt-es-nicht")) == 0);
        using (var abbruch = new CancellationTokenSource())
        {
            abbruch.Cancel();
            bool geworfen = false;
            try { SystemHelpers.GetDirectorySize(baum, ct: abbruch.Token); }
            catch (OperationCanceledException) { geworfen = true; }
            Check("folder size: cancel is obeyed", geworfen);
        }
        if (OperatingSystem.IsWindows())
        {
            // A link to the folder itself must not cause an endless loop.
            var schleife = Path.Combine(baum, "a", "schleife");
            try
            {
                Directory.CreateSymbolicLink(schleife, baum);
                Check("folder size: links are skipped", SystemHelpers.GetDirectorySize(baum) == 51_300);
            }
            catch (Exception ex) { Console.WriteLine($"         (link cannot be created: {ex.Message})"); }
        }

        Check("readable size: -1 -> ?", SystemHelpers.FormatBytes(-1) == "?");
        Check("readable size: 0 B", SystemHelpers.FormatBytes(0) == "0 B");
        Check("readable size: 1536 -> 1.5 KB", SystemHelpers.FormatBytes(1536) == "1.5 KB", SystemHelpers.FormatBytes(1536));
        Check("readable size: 5 GB", SystemHelpers.FormatBytes(5L * 1024 * 1024 * 1024) == "5.0 GB");

        Check("NTFS: empty path -> no", !SystemHelpers.IsNtfsDrive(""));
        if (OperatingSystem.IsWindows())
        {
            Check("NTFS: system drive", SystemHelpers.IsNtfsDrive(Environment.SystemDirectory));
            Check("NTFS: network path counts as suitable", SystemHelpers.IsNtfsDrive(@"\\server\freigabe\ordner"));
            Check("open: a file that does not exist -> false (nothing opens)",
                !SystemHelpers.Open(Path.Combine(root, "gibt-es-nicht.dasi-unbekannt")));
        }
    }

    private static void CancellationAndPerformanceCheck()
    {
        Console.WriteLine("\n== Cancel and performance mode ==");
        var c = new CancellationTokenState();
        Check("cancel: not cancelled at first, fast mode on", !c.IsCancelled && c.FastMode);
        c.RequestCancel();
        Check("cancel: requested", c.IsCancelled);
        c.Reset();
        Check("cancel: reset", !c.IsCancelled);

        // KillAll ends exactly the registered processes.
        Process LongRunner() => OperatingSystem.IsWindows()
            ? Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!
            : Process.Start(new ProcessStartInfo("sleep", "60") { UseShellExecute = false })!;
        using var angemeldet = LongRunner();
        using var abgemeldet = LongRunner();
        c.Register(angemeldet.Id);
        c.Register(abgemeldet.Id);
        c.Unregister(abgemeldet.Id);
        c.KillAll();
        Check("KillAll ends the registered process", angemeldet.WaitForExit(10_000));
        Check("KillAll leaves unregistered processes alone", !abgemeldet.HasExited);
        try { abgemeldet.Kill(true); } catch { }

        var log = new CapturedLog();
        var vorher = Process.GetCurrentProcess().PriorityClass;
        using (var perf = new PerformanceMode(log.Write))
        {
            perf.Enable();
            if (OperatingSystem.IsWindows())
            {
                Check("performance mode: standby suppressed (log)", log.Has("Leistungsmodus aktiv"), log.Text);
                Check("performance mode: priority raised", Process.GetCurrentProcess().PriorityClass == ProcessPriorityClass.AboveNormal);
            }
            perf.Dispose();
            perf.Dispose();   // calling it twice must not do anything twice
        }
        Check("performance mode: priority as before", Process.GetCurrentProcess().PriorityClass == vorher);
        Check("performance mode: ended exactly once", log.Count("Leistungsmodus beendet") == 1, log.Text);
    }

    private static void ProcessesCheck(string root)
    {
        if (!OperatingSystem.IsWindows()) return;
        Console.WriteLine("\n== Starting processes (ProcessRunner) ==");
        var c = new CancellationTokenState();
        var r = new ProcessRunner(c);
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

        var a = r.RunAsync(cmd, "/c echo hallo-aus & echo hallo-fehler 1>&2 & exit 3").GetAwaiter().GetResult();
        Check("output and error output are collected, exit code is right",
            a.Started && a.ExitCode == 3 && a.Output.Contains("hallo-aus") && a.Output.Contains("hallo-fehler"), $"{a.ExitCode}: {a.Output}");

        var wd = Path.Combine(root, "arbeitsordner");
        Directory.CreateDirectory(wd);
        var b = r.RunAsync(cmd, "/c cd", workingDirectory: wd).GetAwaiter().GetResult();
        Check("working folder is set", b.Output.Trim().Equals(wd, StringComparison.OrdinalIgnoreCase), b.Output.Trim());

        var fehlt = r.RunAsync(Path.Combine(root, "gibt-es-nicht.exe"), "").GetAwaiter().GetResult();
        Check("missing program: not started, with a reason", !fehlt.Started && fehlt.ExitCode == -1 && !string.IsNullOrEmpty(fehlt.StartError));

        var uhr = Stopwatch.StartNew();
        var zeit = r.RunAsync("ping.exe", "-n 30 127.0.0.1", timeoutMs: 700).GetAwaiter().GetResult();
        Check("time limit: process is ended and reported", zeit.StartError == "Zeitüberschreitung" && uhr.Elapsed.TotalSeconds < 15,
            $"{zeit.StartError}, {uhr.Elapsed.TotalSeconds:F1} s");
        // The same message in English - it ends up in English log lines.
        Localizer.I.Lang = AppLang.En;
        var zeitEn = r.RunAsync("ping.exe", "-n 30 127.0.0.1", timeoutMs: 700).GetAwaiter().GetResult();
        Localizer.I.Lang = AppLang.De;
        Check("time limit in English: \"Timed out\"", zeitEn.StartError == "Timed out", zeitEn.StartError);

        uhr.Restart();
        var lauf = r.RunAsync("ping.exe", "-n 30 127.0.0.1");
        Thread.Sleep(600);
        c.RequestCancel();
        var abgebrochen = lauf.GetAwaiter().GetResult();
        Check("cancel ends the running process", uhr.Elapsed.TotalSeconds < 15, $"{uhr.Elapsed.TotalSeconds:F1} s");
        c.Reset();

        var viaCmd = r.RunViaCmdAsync(cmd, "/c echo ueber-cmd").GetAwaiter().GetResult();
        Check("through cmd: output comes from the intermediate file", viaCmd.Started && viaCmd.ExitCode == 0 && viaCmd.Output.Contains("ueber-cmd"), viaCmd.Output);
        var viaZeit = r.RunViaCmdAsync("ping.exe", "-n 30 127.0.0.1", timeoutMs: 700).GetAwaiter().GetResult();
        Check("through cmd: time limit", viaZeit.StartError == "Zeitüberschreitung");
        var viaAbbruch = r.RunViaCmdAsync("ping.exe", "-n 30 127.0.0.1");
        Thread.Sleep(600);
        c.RequestCancel();
        uhr.Restart();
        viaAbbruch.GetAwaiter().GetResult();
        Check("through cmd: cancel", uhr.Elapsed.TotalSeconds < 15);
        c.Reset();

        // robocopy: in fast mode only count, otherwise every line goes to the log.
        var quelle = Path.Combine(root, "robo-zaehlen", "quelle");
        Directory.CreateDirectory(quelle);
        for (int i = 0; i < 60; i++) File.WriteAllText(Path.Combine(quelle, $"datei{i:00}.txt"), "x" + i);
        var log = new CapturedLog();
        var zaehler = new List<int>();
        int code = r.RunRobocopyAsync($"\"{quelle}\" \"{Path.Combine(root, "robo-zaehlen", "ziel1")}\" /E /NP /NJH",
                                      log.Write, n => { lock (zaehler) zaehler.Add(n); }).GetAwaiter().GetResult();
        Check("robocopy: exit code < 8", code is > 0 and < 8, code.ToString());
        // robocopy's indented lines are counted - files and folders. This is about
        // progress, not an exact summary.
        Check("robocopy fast: counted, reported every 25, final state with all 60 files",
            zaehler.Count >= 3 && zaehler[0] == 25 && zaehler[1] == 50 && zaehler.Last() >= 60, string.Join(",", zaehler));
        Check("robocopy fast: no file lines in the log", !log.Has("datei07.txt"), log.Text);

        c.FastMode = false;
        log.Clear();
        code = r.RunRobocopyAsync($"\"{quelle}\" \"{Path.Combine(root, "robo-zaehlen", "ziel2")}\" /E /NP",
                                  log.Write, _ => { }).GetAwaiter().GetResult();
        Check("robocopy detailed: file lines in the log", log.Has("datei07.txt"), log.Text.Length > 300 ? log.Text[..300] : log.Text);
        c.FastMode = true;

        c.RequestCancel();
        Check("robocopy after cancel: does not start at all (999)",
            r.RunRobocopyAsync($"\"{quelle}\" \"{Path.Combine(root, "robo-zaehlen", "ziel3")}\"", log.Write).GetAwaiter().GetResult() == 999
            && !Directory.Exists(Path.Combine(root, "robo-zaehlen", "ziel3")));
        c.Reset();
    }

    private static void UpdateOverHttpCheck(string root)
    {
        Console.WriteLine("\n== Update over HTTP (own server) ==");
        using var server = new MiniHttp();
        var exe = new byte[300_000];
        new Random(7).NextBytes(exe);
        var exeDatei = Path.Combine(root, "update-quelle.bin");
        File.WriteAllBytes(exeDatei, exe);
        var sha = UpdateService.ComputeSha256(exeDatei);
        server.Set("update.json", $$"""{ "program": { "version": "9.9.9", "url": "{{server.BaseUrl}}neu.exe", "sha256": "{{sha.ToUpperInvariant()}}" } }""");
        server.Set("kaputt.json", "{ nicht json");
        server.Set("neu.exe", exe);

        var m = UpdateService.FetchAsync(server.BaseUrl + "update.json", CancellationToken.None).GetAwaiter().GetResult();
        Check("query: update.json read", m.Success && m.Program.Version == "9.9.9" && m.Program.Sha256 == sha, m.Error ?? m.Program.Version);
        var m404 = UpdateService.FetchAsync(server.BaseUrl + "fehlt.json", CancellationToken.None).GetAwaiter().GetResult();
        Check("query: 404 -> no success, with a reason", !m404.Success && !string.IsNullOrEmpty(m404.Error));
        var mKaputt = UpdateService.FetchAsync(server.BaseUrl + "kaputt.json", CancellationToken.None).GetAwaiter().GetResult();
        Check("query: unreadable JSON -> no success", !mKaputt.Success);
        bool geworfen = false;
        using (var abbruch = new CancellationTokenSource())
        {
            abbruch.Cancel();
            try { UpdateService.FetchAsync(server.BaseUrl + "update.json", abbruch.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { geworfen = true; }
        }
        Check("query: cancel is passed on", geworfen);

        var ziel = Path.Combine(root, "update-ziel", "neu.exe");
        var d = UpdateService.DownloadAsync(server.BaseUrl + "neu.exe", sha, ziel, CancellationToken.None).GetAwaiter().GetResult();
        Check("download: checksum matches, file complete", d.Success && d.Bytes == exe.Length && File.ReadAllBytes(ziel).AsSpan().SequenceEqual(exe), d.Error);
        var falsch = UpdateService.DownloadAsync(server.BaseUrl + "neu.exe", new string('0', 64), ziel, CancellationToken.None).GetAwaiter().GetResult();
        Check("download: wrong checksum -> rejected and file deleted",
            !falsch.Success && falsch.Error!.Contains("Prüfsumme") && !File.Exists(ziel), falsch.Error);
        Localizer.I.Lang = AppLang.En;
        var falschEn = UpdateService.DownloadAsync(server.BaseUrl + "neu.exe", new string('0', 64), ziel, CancellationToken.None).GetAwaiter().GetResult();
        Localizer.I.Lang = AppLang.De;
        Check("download: wrong checksum reported in English", !falschEn.Success && falschEn.Error!.StartsWith("Checksum does not match"), falschEn.Error);
        var ohne = UpdateService.DownloadAsync(server.BaseUrl + "neu.exe", "", ziel, CancellationToken.None).GetAwaiter().GetResult();
        Check("download: without a checksum it is only downloaded", ohne.Success && File.Exists(ziel));
        var nichtDa = UpdateService.DownloadAsync(server.BaseUrl + "fehlt.exe", sha, ziel, CancellationToken.None).GetAwaiter().GetResult();
        Check("download: 404 -> rejected, nothing left behind", !nichtDa.Success && !File.Exists(ziel));
        geworfen = false;
        using (var abbruch = new CancellationTokenSource())
        {
            abbruch.Cancel();
            try { UpdateService.DownloadAsync(server.BaseUrl + "neu.exe", sha, ziel, abbruch.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { geworfen = true; }
        }
        Check("download: cancel is passed on", geworfen);

        if (OperatingSystem.IsWindows())
        {
            // StartUpdateScript: exactly the way the program calls it.
            var neu = Path.Combine(root, "start-skript", "neu", "WindowsDaSiTool.exe");
            var alt = Path.Combine(root, "start-skript", "alt", "WindowsDaSiTool.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(neu)!);
            Directory.CreateDirectory(Path.GetDirectoryName(alt)!);
            File.Copy(Path.Combine(Environment.SystemDirectory, "hostname.exe"), neu);
            File.WriteAllText(alt, "alte Fassung");
            var skript = UpdateService.WriteUpdateScript(neu, alt);
            UpdateService.StartUpdateScript(skript, neu, alt);
            var bis = DateTime.Now.AddSeconds(40);
            while (DateTime.Now < bis && File.Exists(neu)) Thread.Sleep(250);
            Thread.Sleep(500);
            Check("StartUpdateScript: the script swaps the file",
                !File.Exists(neu) && File.ReadAllBytes(alt).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "hostname.exe"))));
            UpdateService.CleanUp();
        }
    }

    private static void WingetInstallerCheck(string root)
    {
        Console.WriteLine("\n== Installing winget afterwards (own server instead of GitHub) ==");
        var log = new CapturedLog();
        if (!OperatingSystem.IsWindows())
        {
            Check("outside Windows: nothing", !WingetInstaller.InstallAsync(log.Write, () => false).GetAwaiter().GetResult());
            return;
        }
        using var server = new MiniHttp();
        // Dependencies as in the real package: one folder per architecture.
        var zipDatei = Path.Combine(root, "abhaengigkeiten.zip");
        using (var zip = ZipFile.Open(zipDatei, ZipArchiveMode.Create))
            foreach (var arch in new[] { "x64", "arm64", "x86" })
            {
                using var w = new StreamWriter(zip.CreateEntry($"{arch}/Microsoft.VCLibs.140.00_14.0.33519.0_{arch}.appx").Open());
                w.Write("keine echte appx");
            }
        server.Set(WingetInstaller.DependenciesFile, File.ReadAllBytes(zipDatei));
        var bundle = new byte[600_000];
        server.Set(WingetInstaller.BundleFile, bundle);

        // Real download, real PowerShell - only the package is a fake that Windows
        // rejects. Nothing gets installed.
        var ok = WingetInstaller.InstallAsync(log.Write, () => false, default, server.BaseUrl).GetAwaiter().GetResult();
        Check("download of dependencies and App Installer", log.Has("Abhängigkeiten: geladen") && log.Has("App-Installer: geladen"), log.Text);
        Check("download progress is reported", log.Has("25 %"), log.Text);
        Check("dependencies for this architecture found", log.Has("samt 1 Abhängigkeiten"), log.Text);
        Check("unusable package: Windows refuses, warning instead of a crash", !ok && log.Has("[WARNUNG] Der App-Installer ließ sich nicht installieren"), log.Text);

        log.Clear();
        server.Set(WingetInstaller.BundleFile, "weg", 404);
        ok = WingetInstaller.InstallAsync(log.Write, () => false, default, server.BaseUrl).GetAwaiter().GetResult();
        Check("download fails (404): warning, no crash", !ok && log.Has("ließ sich nicht von GitHub nachinstallieren"), log.Text);

        log.Clear();
        ok = WingetInstaller.InstallAsync(log.Write, () => true, default, server.BaseUrl).GetAwaiter().GetResult();
        Check("cancel during the download", !ok && !log.Has("geladen ("), log.Text);
    }
}
