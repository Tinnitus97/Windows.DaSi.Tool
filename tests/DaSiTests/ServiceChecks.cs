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
        public bool Has(string part) => Lines.Any(z => z.Contains(part, StringComparison.OrdinalIgnoreCase));
        public int Count(string part) => Lines.Count(z => z.Contains(part, StringComparison.OrdinalIgnoreCase));
        public string Text => string.Join(" | ", Lines).Replace("\r", "").Replace("\n", " / ");
        public void Clear() { lock (_lines) _lines.Clear(); }
    }

    private static void LocalizerCheck()
    {
        Console.WriteLine("\n== Language (Localizer) ==");
        var before = Localizer.I.Lang;
        int messages = 0;
        Action counting = () => messages++;
        Localizer.I.LanguageChanged += counting;
        try
        {
            Localizer.I.Lang = AppLang.En;
            Check("English: Tr returns the English text", Loc.Tr("Ja", "Yes") == "Yes" && Localizer.I.Tr("a", "b") == "b");
            Localizer.I.Lang = AppLang.En;   // no change - no event
            Localizer.I.Lang = AppLang.De;
            Check("German: Tr returns the German text", Loc.Tr("Ja", "Yes") == "Ja");
            Check("every real language change is reported exactly once", messages == 2, $"{messages} messages");
        }
        finally
        {
            Localizer.I.LanguageChanged -= counting;
            Localizer.I.Lang = before;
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

        bool light = SystemHelpers.IsWindowsLightTheme();
        if (OperatingSystem.IsWindows())
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var expected = k?.GetValue("AppsUseLightTheme") is int v && v != 0;
            Check("light/dark as in the registry (AppsUseLightTheme)", light == expected, $"{light} / {expected}");
        }
        else Check("without registry: dark", !light);

        // The test project runs with the invariant culture - which is neither de
        // nor en, so the fallback applies. The UI tests check de/en.
        Check("language: unknown culture -> German", SystemHelpers.GetWindowsLanguage() == "de");

        var profile = SystemHelpers.GetUserProfiles();
        Check("profile list: no system or service profiles",
            !profile.Any(p => new[] { "Default", "Public", "All Users", "Default User" }.Contains(Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)),
            string.Join(", ", profile));
        if (OperatingSystem.IsWindows())
        {
            var own = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Check("profile list contains the own profile", profile.Contains(own, StringComparer.OrdinalIgnoreCase), string.Join(", ", profile));
            Check("profile list is sorted by name",
                profile.SequenceEqual(profile.OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)));
        }

        bool batteryLevel = SystemHelpers.IsOnBattery(out var percent);
        Check("battery level: -1 (unknown) or 0-100", percent >= -1 && percent <= 100, $"{batteryLevel}, {percent} %");
        if (OperatingSystem.IsWindows()) Check("test computer without a battery does not count as running on battery", !batteryLevel);

        Check("free space in the temp folder > 0", SystemHelpers.GetFreeSpace(Path.GetTempPath()) > 0);
        Check("free space: empty path -> -1", SystemHelpers.GetFreeSpace("") == -1);
        if (OperatingSystem.IsWindows())
        {
            var available = "QRSTUVWXYZ".Select(c => c + @":\").FirstOrDefault(l => !DriveInfo.GetDrives().Any(d => string.Equals(d.Name, l, StringComparison.OrdinalIgnoreCase)));
            if (available is not null) Check($"free space: drive {available} missing -> -1", SystemHelpers.GetFreeSpace(available + "x") == -1);
        }

        // Folder size with exclusion and cancellation.
        var tree = Path.Combine(root, "groesse");
        Directory.CreateDirectory(Path.Combine(tree, "a", "tief"));
        Directory.CreateDirectory(Path.Combine(tree, "weg"));
        File.WriteAllBytes(Path.Combine(tree, "eins.bin"), new byte[1000]);
        File.WriteAllBytes(Path.Combine(tree, "a", "zwei.bin"), new byte[234]);
        File.WriteAllBytes(Path.Combine(tree, "a", "tief", "drei.bin"), new byte[66]);
        File.WriteAllBytes(Path.Combine(tree, "weg", "gross.bin"), new byte[50_000]);
        Check("folder size: everything", SystemHelpers.GetDirectorySize(tree) == 51_300, SystemHelpers.GetDirectorySize(tree).ToString());
        Check("folder size: excluded folder does not count",
            SystemHelpers.GetDirectorySize(tree, new[] { Path.Combine(tree, "weg") }) == 1_300);
        Check("folder size: missing folder -> 0", SystemHelpers.GetDirectorySize(Path.Combine(root, "gibt-es-nicht")) == 0);
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            bool thrown = false;
            try { SystemHelpers.GetDirectorySize(tree, ct: cancellation.Token); }
            catch (OperationCanceledException) { thrown = true; }
            Check("folder size: cancel is obeyed", thrown);
        }
        if (OperatingSystem.IsWindows())
        {
            // A link to the folder itself must not cause an endless loop.
            var loop = Path.Combine(tree, "a", "schleife");
            try
            {
                Directory.CreateSymbolicLink(loop, tree);
                Check("folder size: links are skipped", SystemHelpers.GetDirectorySize(tree) == 51_300);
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
        using var signedIn = LongRunner();
        using var unregistered = LongRunner();
        c.Register(signedIn.Id);
        c.Register(unregistered.Id);
        c.Unregister(unregistered.Id);
        c.KillAll();
        Check("KillAll ends the registered process", signedIn.WaitForExit(10_000));
        Check("KillAll leaves unregistered processes alone", !unregistered.HasExited);
        try { unregistered.Kill(true); } catch { }

        var log = new CapturedLog();
        var before = Process.GetCurrentProcess().PriorityClass;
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
        Check("performance mode: priority as before", Process.GetCurrentProcess().PriorityClass == before);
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

        var isMissing = r.RunAsync(Path.Combine(root, "gibt-es-nicht.exe"), "").GetAwaiter().GetResult();
        Check("missing program: not started, with a reason", !isMissing.Started && isMissing.ExitCode == -1 && !string.IsNullOrEmpty(isMissing.StartError));

        var clock = Stopwatch.StartNew();
        var timeout = r.RunAsync("ping.exe", "-n 30 127.0.0.1", timeoutMs: 700).GetAwaiter().GetResult();
        Check("time limit: process is ended and reported", timeout.StartError == "Zeitüberschreitung" && clock.Elapsed.TotalSeconds < 15,
            $"{timeout.StartError}, {clock.Elapsed.TotalSeconds:F1} s");
        // The same message in English - it ends up in English log lines.
        Localizer.I.Lang = AppLang.En;
        var timeoutEn = r.RunAsync("ping.exe", "-n 30 127.0.0.1", timeoutMs: 700).GetAwaiter().GetResult();
        Localizer.I.Lang = AppLang.De;
        Check("time limit in English: \"Timed out\"", timeoutEn.StartError == "Timed out", timeoutEn.StartError);

        clock.Restart();
        var run = r.RunAsync("ping.exe", "-n 30 127.0.0.1");
        Thread.Sleep(600);
        c.RequestCancel();
        var cancelled = run.GetAwaiter().GetResult();
        Check("cancel ends the running process", clock.Elapsed.TotalSeconds < 15, $"{clock.Elapsed.TotalSeconds:F1} s");
        c.Reset();

        var viaCmd = r.RunViaCmdAsync(cmd, "/c echo ueber-cmd").GetAwaiter().GetResult();
        Check("through cmd: output comes from the intermediate file", viaCmd.Started && viaCmd.ExitCode == 0 && viaCmd.Output.Contains("ueber-cmd"), viaCmd.Output);
        var viaTimeout = r.RunViaCmdAsync("ping.exe", "-n 30 127.0.0.1", timeoutMs: 700).GetAwaiter().GetResult();
        Check("through cmd: time limit", viaTimeout.StartError == "Zeitüberschreitung");
        var viaCancel = r.RunViaCmdAsync("ping.exe", "-n 30 127.0.0.1");
        Thread.Sleep(600);
        c.RequestCancel();
        clock.Restart();
        viaCancel.GetAwaiter().GetResult();
        Check("through cmd: cancel", clock.Elapsed.TotalSeconds < 15);
        c.Reset();

        // robocopy: in fast mode only count, otherwise every line goes to the log.
        var source = Path.Combine(root, "robo-zaehlen", "quelle");
        Directory.CreateDirectory(source);
        for (int i = 0; i < 60; i++) File.WriteAllText(Path.Combine(source, $"datei{i:00}.txt"), "x" + i);
        var log = new CapturedLog();
        var counter = new List<int>();
        int code = r.RunRobocopyAsync($"\"{source}\" \"{Path.Combine(root, "robo-zaehlen", "ziel1")}\" /E /NP /NJH",
                                      log.Write, n => { lock (counter) counter.Add(n); }).GetAwaiter().GetResult();
        Check("robocopy: exit code < 8", code is > 0 and < 8, code.ToString());
        // robocopy's indented lines are counted - files and folders. This is about
        // progress, not an exact summary.
        Check("robocopy fast: counted, reported every 25, final state with all 60 files",
            counter.Count >= 3 && counter[0] == 25 && counter[1] == 50 && counter.Last() >= 60, string.Join(",", counter));
        Check("robocopy fast: no file lines in the log", !log.Has("datei07.txt"), log.Text);

        c.FastMode = false;
        log.Clear();
        code = r.RunRobocopyAsync($"\"{source}\" \"{Path.Combine(root, "robo-zaehlen", "ziel2")}\" /E /NP",
                                  log.Write, _ => { }).GetAwaiter().GetResult();
        Check("robocopy detailed: file lines in the log", log.Has("datei07.txt"), log.Text.Length > 300 ? log.Text[..300] : log.Text);
        c.FastMode = true;

        c.RequestCancel();
        Check("robocopy after cancel: does not start at all (999)",
            r.RunRobocopyAsync($"\"{source}\" \"{Path.Combine(root, "robo-zaehlen", "ziel3")}\"", log.Write).GetAwaiter().GetResult() == 999
            && !Directory.Exists(Path.Combine(root, "robo-zaehlen", "ziel3")));
        c.Reset();
    }

    private static void UpdateOverHttpCheck(string root)
    {
        Console.WriteLine("\n== Update over HTTP (own server) ==");
        using var server = new MiniHttp();
        var exe = new byte[300_000];
        new Random(7).NextBytes(exe);
        var exeFile = Path.Combine(root, "update-quelle.bin");
        File.WriteAllBytes(exeFile, exe);
        var sha = UpdateService.ComputeSha256(exeFile);
        server.Set("update.json", $$"""{ "program": { "version": "9.9.9", "url": "{{server.BaseUrl}}neu.exe", "sha256": "{{sha.ToUpperInvariant()}}" } }""");
        server.Set("kaputt.json", "{ nicht json");
        server.Set("neu.exe", exe);

        var m = UpdateService.FetchAsync(server.BaseUrl + "update.json", CancellationToken.None).GetAwaiter().GetResult();
        Check("query: update.json read", m.Success && m.Program.Version == "9.9.9" && m.Program.Sha256 == sha, m.Error ?? m.Program.Version);
        var m404 = UpdateService.FetchAsync(server.BaseUrl + "fehlt.json", CancellationToken.None).GetAwaiter().GetResult();
        Check("query: 404 -> no success, with a reason", !m404.Success && !string.IsNullOrEmpty(m404.Error));
        var mBroken = UpdateService.FetchAsync(server.BaseUrl + "kaputt.json", CancellationToken.None).GetAwaiter().GetResult();
        Check("query: unreadable JSON -> no success", !mBroken.Success);
        bool thrown = false;
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            try { UpdateService.FetchAsync(server.BaseUrl + "update.json", cancellation.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { thrown = true; }
        }
        Check("query: cancel is passed on", thrown);

        var target = Path.Combine(root, "update-ziel", "neu.exe");
        var d = UpdateService.DownloadAsync(server.BaseUrl + "neu.exe", sha, target, CancellationToken.None).GetAwaiter().GetResult();
        Check("download: checksum matches, file complete", d.Success && d.Bytes == exe.Length && File.ReadAllBytes(target).AsSpan().SequenceEqual(exe), d.Error);
        var wrong = UpdateService.DownloadAsync(server.BaseUrl + "neu.exe", new string('0', 64), target, CancellationToken.None).GetAwaiter().GetResult();
        Check("download: wrong checksum -> rejected and file deleted",
            !wrong.Success && wrong.Error!.Contains("Prüfsumme") && !File.Exists(target), wrong.Error);
        Localizer.I.Lang = AppLang.En;
        var wrongEn = UpdateService.DownloadAsync(server.BaseUrl + "neu.exe", new string('0', 64), target, CancellationToken.None).GetAwaiter().GetResult();
        Localizer.I.Lang = AppLang.De;
        Check("download: wrong checksum reported in English", !wrongEn.Success && wrongEn.Error!.StartsWith("Checksum does not match"), wrongEn.Error);
        var without = UpdateService.DownloadAsync(server.BaseUrl + "neu.exe", "", target, CancellationToken.None).GetAwaiter().GetResult();
        Check("download: without a checksum nothing is downloaded", !without.Success && !File.Exists(target)
              && without.Error!.Contains("sha256"), without.Error);
        var absent = UpdateService.DownloadAsync(server.BaseUrl + "fehlt.exe", sha, target, CancellationToken.None).GetAwaiter().GetResult();
        Check("download: 404 -> rejected, nothing left behind", !absent.Success && !File.Exists(target));
        thrown = false;
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            try { UpdateService.DownloadAsync(server.BaseUrl + "neu.exe", sha, target, cancellation.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { thrown = true; }
        }
        Check("download: cancel is passed on", thrown);

        if (OperatingSystem.IsWindows())
        {
            // StartUpdateScript: exactly the way the program calls it.
            var fresh = Path.Combine(root, "start-skript", "neu", "WindowsDaSiTool.exe");
            var old = Path.Combine(root, "start-skript", "alt", "WindowsDaSiTool.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(fresh)!);
            Directory.CreateDirectory(Path.GetDirectoryName(old)!);
            File.Copy(Path.Combine(Environment.SystemDirectory, "hostname.exe"), fresh);
            File.WriteAllText(old, "alte Fassung");
            var script = UpdateService.WriteUpdateScript(fresh, old);
            UpdateService.StartUpdateScript(script, fresh, old);
            var to = DateTime.Now.AddSeconds(40);
            while (DateTime.Now < to && File.Exists(fresh)) Thread.Sleep(250);
            Thread.Sleep(500);
            Check("StartUpdateScript: the script swaps the file",
                !File.Exists(fresh) && File.ReadAllBytes(old).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "hostname.exe"))));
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
        var zipFile = Path.Combine(root, "dependencies.zip");
        using (var zip = ZipFile.Open(zipFile, ZipArchiveMode.Create))
            foreach (var arch in new[] { "x64", "arm64", "x86" })
            {
                using var w = new StreamWriter(zip.CreateEntry($"{arch}/Microsoft.VCLibs.140.00_14.0.33519.0_{arch}.appx").Open());
                w.Write("keine echte appx");
            }
        server.Set(WingetInstaller.DependenciesFile, File.ReadAllBytes(zipFile));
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
