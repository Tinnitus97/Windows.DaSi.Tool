using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DaSiTesting;
using WindowsDaSiTool.Services;

namespace DaSiTests;

/// <summary>
/// WingetService against the winget fake (tests/WingetFake): readiness,
/// repair, export with filter and known list, import with every outcome.
/// </summary>
internal static partial class Program
{
    private static Dictionary<string, string> Scenario(params (string K, string V)[] values)
        => values.ToDictionary(w => w.K, w => w.V);

    private static void WingetServiceCheck(string root)
    {
        // Windows only: winget reports 32-bit return codes (0x8A15...), other
        // systems truncate exit codes to 8 bit.
        if (!OperatingSystem.IsWindows()) return;
        Console.WriteLine("\n== winget (fake instead of the real winget) ==");
        var fake = Fakes.WingetFake();
        if (fake is null)
        {
            Check("winget fake is built (dotnet build tests/WingetFake)", false);
            return;
        }

        var c = new CancellationTokenState();
        var runner = new ProcessRunner(c);
        var log = new CapturedLog();
        WingetService NewService(Func<System.Threading.Tasks.Task<bool>>? installer = null)
            => new(runner, c, log.Write)
            {
                FixedCandidates = new[] { fake }, FakeGitHubInstall = installer ?? (() => System.Threading.Tasks.Task.FromResult(false)),
                // Never the real session: that would install for real as the signed-in user.
                FakeSignedInUser = () => null,
            };

        // ---- Readiness ----
        var folder = Fakes.WingetScenario(root, Scenario());
        var w = NewService();
        var state = w.CheckReadinessAsync().GetAwaiter().GetResult();
        Check("ready: version detected", state.Ready && state.Version == "v1.12.460", $"{state.Problem} {log.Text}");
        Check("ready: launch path in the log", log.Has("Verwende winget v1.12.460") && log.Has("Startmethode: Direct"), log.Text);
        Check("ready: package source queried", Fakes.Calls(folder).Any(a => a.StartsWith("source list")));

        // winget does not start - registration (real) and reinstall (replaced) do not help.
        log.Clear();
        folder = Fakes.WingetScenario(root, Scenario(("version.code", "1"), ("version", "kaputt")));
        int reinstalled = 0;
        w = NewService(() => { reinstalled++; return System.Threading.Tasks.Task.FromResult(false); });
        state = w.CheckReadinessAsync().GetAwaiter().GetResult();
        Check("does not start: not ready, with a notice", !state.Ready && state.Problem!.Contains("nicht starten") && !string.IsNullOrEmpty(state.Hint), state.Problem);
        Check("does not start: both launch paths tried", log.Has("[Direct]") && log.Has("[Cmd]"), log.Text);
        Check("does not start: registration tried", log.Has("Versuche Registrierung"), log.Text);
        Check("does not start: reinstall tried exactly once", reinstalled == 1, reinstalled.ToString());
        state = w.CheckReadinessAsync().GetAwaiter().GetResult();
        Check("reinstall at most once per run", reinstalled == 1 && !state.Ready);

        // Reinstalling repairs winget.
        log.Clear();
        folder = Fakes.WingetScenario(root, Scenario(("version.code", "1")));
        var repairFolder = folder;
        w = NewService(() =>
        {
            Fakes.WriteScenario(repairFolder, Scenario());
            return System.Threading.Tasks.Task.FromResult(true);
        });
        state = w.CheckReadinessAsync().GetAwaiter().GetResult();
        Check("winget starts after the reinstall", state.Ready, $"{state.Problem} {log.Text}");

        // Package source missing - resetting does not help, reinstalling does.
        log.Clear();
        folder = Fakes.WingetScenario(root, Scenario(("source list", "Name Argument\n---- --------\nmsstore https://storeedgefd.dsx.mp.microsoft.com")));
        var sourceFolder = folder;
        w = NewService(() =>
        {
            Fakes.WriteScenario(sourceFolder, Scenario());
            return System.Threading.Tasks.Task.FromResult(true);
        });
        state = w.CheckReadinessAsync().GetAwaiter().GetResult();
        var calls = Fakes.Calls(folder);
        Check("missing source: reset and reload", calls.Any(a => a.StartsWith("source reset")) && calls.Any(a => a.StartsWith("source update")), string.Join(" | ", calls));
        Check("missing source: ready after the reinstall", state.Ready, $"{state.Problem} {log.Text}");

        log.Clear();
        Fakes.WingetScenario(root, Scenario(("source list", "nur msstore")));
        state = NewService().CheckReadinessAsync().GetAwaiter().GetResult();
        Check("missing source persists: hint at 'winget source reset'", !state.Ready && state.Problem!.Contains("nicht eingerichtet") && state.Hint!.Contains("source reset"), state.Problem);

        log.Clear();
        Fakes.WingetScenario(root, Scenario(("source list.code", "5")));
        state = NewService().CheckReadinessAsync().GetAwaiter().GetResult();
        Check("source unreadable: notice of its own", !state.Ready && state.Problem!.Contains("Paketquellen nicht lesen"), state.Problem);

        log.Clear();
        c.RequestCancel();
        state = NewService().CheckReadinessAsync().GetAwaiter().GetResult();
        Check("cancel: check reports 'Abgebrochen'", !state.Ready && state.Problem == "Abgebrochen.", state.Problem);
        c.Reset();

        // Cancel while winget reads its package sources.
        log.Clear();
        Fakes.WingetScenario(root, Scenario(("source list.wait", "8000")));
        var running = NewService().CheckReadinessAsync();
        System.Threading.Thread.Sleep(2000);
        c.RequestCancel();
        state = running.GetAwaiter().GetResult();
        c.Reset();
        Check("cancel during the package source check: 'Abgebrochen'", !state.Ready && state.Problem == "Abgebrochen." && !log.Has("setze sie zurück"), $"{state.Problem} {log.Text}");

        // Without the fake: look for this computer's winget (search path, alias, App Installer folder).
        log.Clear();
        Environment.SetEnvironmentVariable("DASI_WINGET_FAKE", null);
        var real = new WingetService(runner, c, log.Write) { FakeGitHubInstall = () => System.Threading.Tasks.Task.FromResult(false) };
        var realState = real.CheckReadinessAsync().GetAwaiter().GetResult();
        Console.WriteLine($"         winget on this computer: {(realState.Ready ? "ready, " + realState.Version : realState.Problem)}");
        Check("winget on this computer: found and ready - or not ready with a reason",
            (realState.Ready && log.Has("Verwende winget")) || (!realState.Ready && !string.IsNullOrEmpty(realState.Hint)), log.Text);

        // ---- Export ----
        Console.WriteLine("\n== winget export: filter, known list, old list stays on errors ==");
        var backup = Path.Combine(root, "winget-sicherung");
        var raw = Path.Combine(root, "winget-roh.json");
        File.WriteAllText(raw, """
            {
              "$schema": "https://aka.ms/winget-packages.schema.2.0.json",
              "CreationDate": "2026-11-20T10:00:00.000-00:00",
              "Sources": [ {
                "Packages": [
                  { "PackageIdentifier": "Notepad++.Notepad++", "Version": "8.7" },
                  { "PackageIdentifier": "7zip.7zip" },
                  { "PackageIdentifier": "Microsoft.VCRedist.2015+.x64" },
                  { "PackageIdentifier": "Microsoft.Edge" },
                  { "PackageIdentifier": "ARP\\Machine\\X64\\{1234}" },
                  { "PackageIdentifier": "" }
                ],
                "SourceDetails": { "Argument": "https://cdn.winget.microsoft.com/cache", "Identifier": "Microsoft.Winget.Source_8wekyb3d8bbwe", "Name": "winget", "Type": "Microsoft.PreIndexed.Package" }
              } ],
              "WinGetVersion": "1.12.460"
            }
            """);
        folder = Fakes.WingetScenario(root, Scenario(
            ("export.file", raw),
            ("export.output", "Installiertes Paket ist nicht verfügbar: Mozilla Firefox (x64 de)\nInstalled package is not available: Firmensoftware XY\nInstalled package is not available: Microsoft Visual C++ 2015 Redistributable\nInstalled package is not available: Mozilla Thunderbird (de)"),
            ("show.Mozilla.Firefox.de.code", "0")));
        log.Clear();
        c.FastMode = false;
        w = NewService();
        w.ExportAsync(backup).GetAwaiter().GetResult();
        c.FastMode = true;
        var exportPath = Path.Combine(backup, "Winget", "Export.json");
        var packages = WingetService.ReadExportedPackages(backup, out var status);
        var ids = packages.Select(p => p.PackageIdentifier).ToList();
        Check("export: success", log.Has("[ERFOLG] 3 Programme exportiert"), log.Text);
        Check("export: real programs stay, without version number", status == "OK" && ids.Contains("Notepad++.Notepad++") && ids.Contains("7zip.7zip")
            && packages.All(p => p.Version is null), string.Join(", ", ids));
        Check("export: runtime/add-on packages and ARP entries drop out",
            !ids.Any(i => i.StartsWith("Microsoft.") || i.StartsWith("ARP")), string.Join(", ", ids));
        Check("export: Firefox rescued through the known list", ids.Contains("Mozilla.Firefox.de") && log.Has("Mozilla Firefox (x64 de) -> Mozilla.Firefox.de"), log.Text);
        Check("export: companion components are ignored (detailed log)", log.Has("Ignoriert (System-/Begleitkomponente): Microsoft Visual C++"), log.Text);
        Check("export: skipped items are in the detailed log", log.Has("Übersprungen (Zusatz-/Laufzeitpaket): Microsoft.Edge"), log.Text);
        var unassigned = Path.Combine(backup, "Winget", "Nicht-zugeordnete-Programme.txt");
        var list = File.Exists(unassigned) ? File.ReadAllLines(unassigned) : Array.Empty<string>();
        Check("export: unknown programs end up in Nicht-zugeordnete-Programme.txt", list.Contains("Firmensoftware XY") && list.Contains("Mozilla Thunderbird (de)"), string.Join(", ", list));
        Check("export: readable JSON (Notepad++ without \\u002B)", File.ReadAllText(exportPath).Contains("Notepad++"));
        Check("export: no intermediate file left behind", !File.Exists(exportPath + ".new"));

        var before = File.ReadAllText(exportPath);
        void ExportFails(string name, Dictionary<string, string> sz, string expected)
        {
            log.Clear();
            Fakes.WingetScenario(root, sz);
            NewService().ExportAsync(backup).GetAwaiter().GetResult();
            Check($"export fails ({name}): error reported, old list untouched",
                log.Has(expected) && File.ReadAllText(exportPath) == before && !File.Exists(exportPath + ".new"), log.Text);
        }
        ExportFails("no file", Scenario(("export.code", "-1978335212"), ("export.output", "Fehler")), "keine Datei erzeugt");
        var empty = Path.Combine(root, "winget-leer.json");
        File.WriteAllText(empty, """{ "Sources": [] }""");
        ExportFails("no packages", Scenario(("export.file", empty)), "enthält keine Pakete");
        var suffixOnly = Path.Combine(root, "winget-zusatz.json");
        File.WriteAllText(suffixOnly, """{ "Sources": [ { "Packages": [ { "PackageIdentifier": "Microsoft.VCLibs.Desktop.14" } ] } ] }""");
        ExportFails("only add-on packages", Scenario(("export.file", suffixOnly)), "keine Programme übrig");
        var broken = Path.Combine(root, "winget-kaputt.json");
        File.WriteAllText(broken, "{ kein json");
        ExportFails("unreadable", Scenario(("export.file", broken)), "konnte nicht gelesen werden");
        var nullJson = Path.Combine(root, "winget-null.json");
        File.WriteAllText(nullJson, "null");
        ExportFails("empty (null)", Scenario(("export.file", nullJson)), "Export.json ist leer");

        // Cancel after winget has been found - as in the middle of the queue.
        Fakes.WingetScenario(root, Scenario(("export.file", raw)));
        var ready = NewService();
        ready.CheckReadinessAsync().GetAwaiter().GetResult();
        log.Clear();
        c.RequestCancel();
        ready.ExportAsync(backup).GetAwaiter().GetResult();
        c.Reset();
        Check("export: cancel reported, old list stays", log.Has("[ABBRUCH] Winget-Export") && File.ReadAllText(exportPath) == before, log.Text);

        // ---- Import ----
        Console.WriteLine("\n== winget import: every outcome ==");
        log.Clear();
        Fakes.WingetScenario(root, Scenario());
        NewService().ImportAsync(new List<WingetPackage>()).GetAwaiter().GetResult();
        Check("import without a selection: just a notice", log.Has("keine Programme ausgewählt"), log.Text);

        log.Clear();
        folder = Fakes.WingetScenario(root, Scenario(
            ("install.Neu.Paket.code", "0"),
            ("install.Schon.Aktuell.code", WingetErrors.AlreadyUpToDate.ToString()),
            ("install.Schon.Da.code", WingetErrors.AlreadyInstalled.ToString()),
            ("install.Gibt.Esnicht.code", WingetErrors.NotFound.ToString()),
            ("install.Geht.Schief.code", "1603"),
            ("install.Geht.Schief.output", "Installer failed with exit code: 1603")));
        var selection = new[] { "Neu.Paket", "Schon.Aktuell", "Schon.Da", "Gibt.Esnicht", "Geht.Schief", "" }
            .Select(i => new WingetPackage { PackageIdentifier = i }).ToList();
        NewService().ImportAsync(selection).GetAwaiter().GetResult();
        Check("import: 1 installed, 2 skipped, 2 failed",
            log.Has("1 installiert, 2 übersprungen (bereits vorhanden), 2 fehlgeschlagen") && log.Has("[WARNUNG] Winget-Import abgeschlossen"), log.Text);
        Check("import: other error with code and last message", log.Has("ExitCode 1603") && log.Has("Installer failed with exit code: 1603"), log.Text);
        Check("import: empty ID is skipped", Fakes.Calls(folder).Count(a => a.StartsWith("install")) == 5);

        log.Clear();
        Fakes.WingetScenario(root, Scenario(("install.*.code", "0")));
        NewService().ImportAsync(new[] { new WingetPackage { PackageIdentifier = "A.B" } }).GetAwaiter().GetResult();
        Check("import without errors: summary with [ERFOLG]", log.Has("[ERFOLG] Winget-Import abgeschlossen: 1 installiert"), log.Text);

        // Firefox ESR comes from the old PC - the current release is installed here, once.
        Check("target package: Firefox ESR -> current release (with and without language)",
            WingetService.TargetPackage("Mozilla.Firefox.ESR.de") == "Mozilla.Firefox.de" && WingetService.TargetPackage("Mozilla.Firefox.ESR") == "Mozilla.Firefox"
            && WingetService.TargetPackage("mozilla.firefox.esr.en-US") == "Mozilla.Firefox.en-US");
        Check("target package: everything else stays", WingetService.TargetPackage("Mozilla.Firefox.de") == "Mozilla.Firefox.de"
            && WingetService.TargetPackage("Mozilla.Thunderbird.de") == "Mozilla.Thunderbird.de" && WingetService.TargetPackage("Mozilla.Firefox.ESR.Beta") == "Mozilla.Firefox.ESR.Beta");
        log.Clear();
        folder = Fakes.WingetScenario(root, Scenario(("install.*.code", "0")));
        NewService().ImportAsync(new[] { "Mozilla.Firefox.ESR.de", "Mozilla.Firefox.de", "Anderes.Paket" }
            .Select(i => new WingetPackage { PackageIdentifier = i, Version = "115.18.0" }).ToList()).GetAwaiter().GetResult();
        var installed = Fakes.Calls(folder).Where(a => a.StartsWith("install")).ToList();
        Check("import: Firefox ESR is installed as the current release, only once",
            installed.Count == 2 && installed.Any(a => a.Contains("Mozilla.Firefox.de")) && !installed.Any(a => a.Contains("ESR"))
            && log.Has("[INFO] Mozilla.Firefox.ESR.de -> Mozilla.Firefox.de: Firefox kommt auf diesem PC in der aktuellen Fassung statt ESR"), string.Join(" | ", installed) + " / " + log.Text);

        // winget does not start for a single package (seen 2026-11-29: the alias
        // in WindowsApps refused access for a moment). A copy of the fake whose
        // exe is briefly gone stands in for it.
        Console.WriteLine("\n== winget import: winget does not start for one package ==");
        var copy = Path.Combine(root, "winget-copy");
        Directory.CreateDirectory(copy);
        foreach (var f in Directory.GetFiles(Path.GetDirectoryName(fake)!)) File.Copy(f, Path.Combine(copy, Path.GetFileName(f)), true);
        var copyExe = Path.Combine(copy, Path.GetFileName(fake));
        folder = Fakes.WingetScenario(root, Scenario(("install.*.code", "0")));
        var flaky = new WingetService(runner, c, log.Write)
        {
            FixedCandidates = new[] { copyExe }, FakeGitHubInstall = () => System.Threading.Tasks.Task.FromResult(false),
            StartRetryDelay = TimeSpan.FromSeconds(2),
        };
        flaky.CheckReadinessAsync().GetAwaiter().GetResult();
        log.Clear();
        File.Move(copyExe, copyExe + ".away");
        var back = System.Threading.Tasks.Task.Run(async () => { await System.Threading.Tasks.Task.Delay(500); File.Move(copyExe + ".away", copyExe); });
        var retried = flaky.InstallAsync("Kurz.Weg").GetAwaiter().GetResult();
        back.GetAwaiter().GetResult();
        Check("start error: tried again after a short wait, then installed",
            retried.Started && retried.ExitCode == 0 && log.Has("winget ließ sich nicht starten") && log.Has("neuer Versuch in 2 s")
            && Fakes.Calls(folder).Count(a => a.StartsWith("install")) == 1, log.Text);

        log.Clear();
        File.Move(copyExe, copyExe + ".away");
        try
        {
            flaky.ImportAsync(new[] { new WingetPackage { PackageIdentifier = "Bleibt.Weg" } }).GetAwaiter().GetResult();
            Check("start error twice: counts as failed, only one more attempt",
                log.Has("[FEHLER] winget konnte nicht gestartet werden") && log.Has("0 installiert, 0 übersprungen (bereits vorhanden), 1 fehlgeschlagen")
                && log.Text.Split('\n').Count(z => z.Contains("neuer Versuch")) == 1, log.Text);
        }
        finally { File.Move(copyExe + ".away", copyExe); }

        // Package source broken (0x8A150009): repair, reinstall, then give up.
        log.Clear();
        var brokenCode = unchecked((int)0x8A150009).ToString();
        folder = Fakes.WingetScenario(root, Scenario(("install.*.code", brokenCode)));
        reinstalled = 0;
        w = NewService(() => { reinstalled++; return System.Threading.Tasks.Task.FromResult(true); });
        w.ImportAsync(new[] { "Eins.Paket", "Zwei.Paket", "Drei.Paket" }.Select(i => new WingetPackage { PackageIdentifier = i }).ToList()).GetAwaiter().GetResult();
        calls = Fakes.Calls(folder);
        Check("broken source: reset and try again", calls.Count(a => a.StartsWith("source reset")) >= 1 && calls.Count(a => a.StartsWith("install")) >= 3, string.Join(" | ", calls));
        Check("broken source: App Installer reinstalled once", reinstalled == 1, reinstalled.ToString());
        Check("broken source: the remaining packages are not tried any more",
            log.Has("die übrigen 2 Programme werden nicht versucht") && !calls.Any(a => a.Contains("Zwei.Paket")), log.Text);
        Check("broken source: remedy in the log", log.Has("winget source reset --force"), log.Text);

        folder = Fakes.WingetScenario(root, Scenario(("install.*.code", "0")));
        ready = NewService();
        ready.CheckReadinessAsync().GetAwaiter().GetResult();
        log.Clear();
        c.RequestCancel();
        ready.ImportAsync(new[] { new WingetPackage { PackageIdentifier = "A.B" } }).GetAwaiter().GetResult();
        c.Reset();
        Check("import: cancel before the first package, nothing installed",
            log.Has("[ABBRUCH] Winget-Import") && !Fakes.Calls(folder).Any(a => a.StartsWith("install")), log.Text);

        // Without a startable winget: the import fails before the first package.
        log.Clear();
        Fakes.WingetScenario(root, Scenario(("version.code", "1")));
        NewService().ImportAsync(new[] { new WingetPackage { PackageIdentifier = "A.B" } }).GetAwaiter().GetResult();
        Check("import without winget: error, no summary", log.Has("[FEHLER] winget konnte mit keiner Methode gestartet werden") && !log.Has("Winget-Import abgeschlossen"), log.Text);
        log.Clear();
        NewService().ExportAsync(Path.Combine(root, "winget-ohne")).GetAwaiter().GetResult();
        Check("export without winget: no list", !File.Exists(Path.Combine(root, "winget-ohne", "Winget", "Export.json")));

        Check("description: code, hex and last message",
            WingetService.DescribeResult(new ProcessResult(1603, "zeile eins\nInstaller failed", null)).Contains("ExitCode 1603 (0x00000643)"));

        // Seen 2026-12-30 on a fresh PC: setups that refuse administrator rights,
        // and Visual Studio failing with a full disk - without the log saying so.
        Console.WriteLine("\n== winget import: setups for the signed-in user, full disk ==");
        log.Clear();
        var cancelled = WingetErrors.InstallCancelled.ToString();
        folder = Fakes.WingetScenario(root, Scenario(
            ("install.Microsoft.VisualStudioCode.code", cancelled),
            ("install.Microsoft.VisualStudioCode.output", "Sie haben die Installation abgebrochen.\nInstallation fehlgeschlagen mit Exitcode: 5"),
            ("install.Microsoft.VisualStudioCode.machine.code", "0"),
            ("install.Spotify.Spotify.code", WingetErrors.ProhibitsElevation.ToString()),
            ("install.Spotify.Spotify.output", "Das Installationsprogramm kann nicht in einem Administratorkontext ausgeführt werden."),
            ("install.Spotify.Spotify.machine.code", WingetErrors.NoApplicableInstaller.ToString()),
            ("install.Microsoft.VisualStudio.Community.code", unchecked((int)0x8A150006).ToString()),
            ("install.Microsoft.VisualStudio.Community.output", "Paketinstallation wird gestartet...\nInstallation fehlgeschlagen mit Exitcode: 2147942512"),
            ("install.Ganz.Anders.code", "1")));
        NewService().ImportAsync(new[] { "Microsoft.VisualStudioCode", "Spotify.Spotify", "Microsoft.VisualStudio.Community", "Ganz.Anders" }
            .Select(i => new WingetPackage { PackageIdentifier = i }).ToList()).GetAwaiter().GetResult();
        calls = Fakes.Calls(folder);
        Check("refuses administrator: tried again with the setup for all users - VS Code then installs",
            calls.Count(a => a.Contains("Microsoft.VisualStudioCode")) == 2 && calls.Any(a => a.Contains("Microsoft.VisualStudioCode") && a.EndsWith("--scope machine"))
            && log.Has("neuer Versuch mit dem Setup für alle Benutzer") && log.Has("1 installiert, 0 übersprungen (bereits vorhanden), 3 fehlgeschlagen"),
            string.Join(" | ", calls) + " / " + log.Text);
        Check("refuses administrator, no setup for all users, nobody signed in: the first answer with what to do",
            log.Has("Ein Setup für alle Benutzer gibt es für dieses Programm nicht.") && log.Has("welcher Benutzer angemeldet ist, ließ sich nicht feststellen")
            && log.Has("(0x8A150056): Das Setup dieses Programms läuft nicht mit Administratorrechten") && log.Has("ohne Administratorrechte installieren"), log.Text);
        Check("setup's own value: a full disk is named as such",
            log.Has("(0x8A150006): Auf dem Laufwerk ist nicht genug Speicherplatz frei. - Paketinstallation wird gestartet..."), log.Text);
        Check("other failures are not tried a second time",
            calls.Count(a => a.Contains("Ganz.Anders")) == 1 && calls.Count(a => a.Contains("Spotify.Spotify")) == 2
            && calls.Count(a => a.Contains("Microsoft.VisualStudio.Community")) == 1, string.Join(" | ", calls));

        // With someone signed in: Spotify as that user, without administrator rights.
        var profile = Path.Combine(root, "profil-anwender");
        Directory.CreateDirectory(profile);
        var signedIn = new InteractiveUser(@"PC\Anwender", profile);
        var asUser = new List<string>();
        WingetService AsUser(ProcessResult answer)
        {
            var w = NewService();
            w.FakeSignedInUser = () => signedIn;
            w.FakeRunAsUser = (user, exe, args) => { asUser.Add($"{user.Name} | {exe} | {args}"); return System.Threading.Tasks.Task.FromResult(answer); };
            return w;
        }
        log.Clear();
        folder = Fakes.WingetScenario(root, Scenario(
            ("install.Spotify.Spotify.code", WingetErrors.ProhibitsElevation.ToString()),
            ("install.Spotify.Spotify.machine.code", WingetErrors.NoApplicableInstaller.ToString())));
        AsUser(new ProcessResult(0, "Erfolgreich installiert", null))
            .ImportAsync(new[] { new WingetPackage { PackageIdentifier = "Spotify.Spotify" } }).GetAwaiter().GetResult();
        Check("refuses administrator, someone signed in: installed as that user without administrator rights",
            asUser.SequenceEqual(new[] { @"PC\Anwender | winget.exe | install --exact --id Spotify.Spotify --source winget --silent --accept-package-agreements --accept-source-agreements --disable-interactivity" })
            && log.Has(@"Neuer Versuch ohne Administratorrechte, als angemeldeter Benutzer PC\Anwender") && log.Has(@"Für PC\Anwender installiert, ohne Administratorrechte.")
            && log.Has("[ERFOLG] Winget-Import abgeschlossen: 1 installiert, 0 übersprungen (bereits vorhanden), 0 fehlgeschlagen")
            && Fakes.Calls(folder).Count(a => a.Contains("Spotify.Spotify")) == 2,
            string.Join(" / ", asUser) + " / " + log.Text);

        // The user's own winget alias, if there is one.
        var alias = Path.Combine(profile, "AppData", "Local", "Microsoft", "WindowsApps", "winget.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(alias)!);
        File.WriteAllText(alias, "");
        asUser.Clear();
        log.Clear();
        AsUser(new ProcessResult(-1, "", "Die Aufgabe ist nicht angelaufen"))
            .ImportAsync(new[] { new WingetPackage { PackageIdentifier = "Spotify.Spotify" } }).GetAwaiter().GetResult();
        Check("as the signed-in user: with their own winget alias",
            asUser.Count == 1 && asUser[0].StartsWith(@"PC\Anwender | " + alias + " | install --exact --id Spotify.Spotify"), string.Join(" / ", asUser));
        Check("as the signed-in user, but it does not run: the reason, then the first answer",
            log.Has("Ohne Administratorrechte ging es nicht: Die Aufgabe ist nicht angelaufen") && log.Has("(0x8A150056): Das Setup dieses Programms")
            && log.Has("0 installiert, 0 übersprungen (bereits vorhanden), 1 fehlgeschlagen"), log.Text);

        log.Clear();
        AsUser(new ProcessResult(WingetErrors.AlreadyInstalled, "Bereits installiert", null))
            .ImportAsync(new[] { new WingetPackage { PackageIdentifier = "Spotify.Spotify" } }).GetAwaiter().GetResult();
        Check("as the signed-in user: its own answer counts (already there -> skipped)",
            log.Has("0 installiert, 1 übersprungen (bereits vorhanden), 0 fehlgeschlagen") && !log.Has("installiert, ohne Administratorrechte"), log.Text);

        // For real: a scheduled task in the session of whoever is signed in.
        UserTaskForReal(root, runner);

        // ReadExportedPackages: every state.
        var reader = Path.Combine(root, "winget-lesen");
        Directory.CreateDirectory(reader);
        WingetService.ReadExportedPackages(reader, out status);
        Check("read list: no file -> NotFound", status == "NotFound");
        File.WriteAllText(Path.Combine(reader, "Export.json"), "{ kaputt");
        WingetService.ReadExportedPackages(reader, out status);
        Check("read list: old location directly in the folder, unreadable -> ParseError", status == "ParseError");
        File.WriteAllText(Path.Combine(reader, "Export.json"), """{ "Sources": [ { "Packages": [ { "PackageIdentifier": " " } ] } ] }""");
        WingetService.ReadExportedPackages(reader, out status);
        Check("read list: only empty IDs -> Empty", status == "Empty");

        Environment.SetEnvironmentVariable("DASI_WINGET_FAKE", null);
        _ = JsonSerializer.Serialize(new WingetExport(), DaSiJson.Default.WingetExport);   // A model without content can be serialized
    }

    /// <summary>
    /// The scheduled task as the signed-in user, for real (Windows only, with
    /// administrator rights). Only harmless programs: whoami.
    /// </summary>
    private static void UserTaskForReal(string root, ProcessRunner runner)
    {
        Console.WriteLine("\n== Running as the signed-in user without administrator rights (scheduled task) ==");
        var noTemp = UserTask.RunAsync(runner, new InteractiveUser(@"PC\Anwender", Path.Combine(root, "profil-fehlt")), "whoami.exe", "", TimeSpan.FromSeconds(30))
            .GetAwaiter().GetResult();
        Check("user without a TEMP folder: not started, with a reason", !noTemp.Started && noTemp.StartError!.Contains("TEMP-Ordner"), noTemp.StartError);

        var nobodyProfile = Path.Combine(root, "profil-niemand");
        Directory.CreateDirectory(Path.Combine(nobodyProfile, "AppData", "Local", "Temp"));
        var nobody = UserTask.RunAsync(runner, new InteractiveUser(@"NIEMAND\gibt-es-nicht", nobodyProfile), "whoami.exe", "", TimeSpan.FromSeconds(30))
            .GetAwaiter().GetResult();
        Check("unknown user: not started, with Windows' reason, nothing left behind",
            !nobody.Started && !string.IsNullOrWhiteSpace(nobody.StartError) && !nobody.StartError!.Contains("DASI-")
            && Directory.GetFiles(Path.Combine(nobodyProfile, "AppData", "Local", "Temp")).Length == 0, nobody.StartError);

        var me = DesktopScreenshot.GetInteractiveUser();
        if (me?.ProfilePath is null || !ExplorerRestart.TaskbarPresent())
        {
            Console.WriteLine("         (nobody signed in at the screen of this runner - skipped)");
            return;
        }
        var temp = Path.Combine(me.ProfilePath, "AppData", "Local", "Temp");
        var before = Directory.Exists(temp) ? Directory.GetFiles(temp, "DaSi-*.txt").ToHashSet() : new HashSet<string>();
        var who = UserTask.RunAsync(runner, me, "whoami.exe", "/user /fo csv /nh", TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Console.WriteLine($"         {me.Name}: {who.ExitCode} {who.StartError} {who.Output.Trim()}");
        var name = me.Name.Contains('\\') ? me.Name[(me.Name.IndexOf('\\') + 1)..] : me.Name;
        Check("signed-in user: runs in their session, with exit code and output",
            who.Started && who.ExitCode == 0 && who.Output.Contains(name, StringComparison.OrdinalIgnoreCase)
            && (me.Sid is null || who.Output.Contains(me.Sid)), $"{who.ExitCode} {who.StartError} {who.Output}");
        var bad = UserTask.RunAsync(runner, me, "whoami.exe", "/dasi-gibt-es-nicht", TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check("signed-in user: the program's exit code comes through", bad.Started && bad.ExitCode != 0 && bad.Output.Trim().Length > 0,
            $"{bad.ExitCode} {bad.StartError} {bad.Output}");
        var query = runner.RunAsync("schtasks.exe", "/Query /FO CSV /NH").GetAwaiter().GetResult();
        var after = Directory.Exists(temp) ? Directory.GetFiles(temp, "DaSi-*.txt").Where(f => !before.Contains(f)).ToList() : new List<string>();
        Check("signed-in user: no task and no output file left behind",
            !query.Output.Contains("DaSi-Benutzer-") && after.Count == 0, string.Join(", ", after));
    }
}
