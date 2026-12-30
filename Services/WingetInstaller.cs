using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WindowsDaSiTool.Services;

/// <summary>
/// Installs winget when it is missing: App Installer as an MSIX bundle and
/// its dependencies (VCLibs, Windows App Runtime) from the latest release of
/// github.com/microsoft/winget-cli - the same way Microsoft describes for
/// computers without the Store.
///
/// Typical cases: a freshly installed Windows whose App Installer is not
/// there yet or too old; LTSC and Server editions without the Store; an App
/// Installer whose winget no longer copes with today's package sources.
/// </summary>
public static class WingetInstaller
{
    /// <summary>"latest/download" always redirects to the latest version.</summary>
    public const string ReleaseBase = "https://github.com/microsoft/winget-cli/releases/latest/download/";
    public const string BundleFile = "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe.msixbundle";
    public const string DependenciesFile = "DesktopAppInstaller_Dependencies.zip";

    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(10);

    /// <summary>Folder in the dependency package for this Windows architecture.</summary>
    public static string ArchFolder(Architecture arch) => arch switch
    {
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "x86",
        _ => "x64",
    };

    /// <summary>
    /// The dependencies for the architecture from the extracted package
    /// ("x64\Microsoft.VCLibs...appx" ...), sorted by name - the VCLibs before
    /// the Windows App Runtime.
    /// </summary>
    public static List<string> Dependencies(string extracted, string arch)
    {
        try
        {
            var folder = Directory.Exists(extracted)
                ? Directory.GetDirectories(extracted).FirstOrDefault(d => string.Equals(Path.GetFileName(d), arch, StringComparison.OrdinalIgnoreCase))
                : null;
            if (folder is null) return new List<string>();
            return Directory.GetFiles(folder)
                .Where(f => f.EndsWith(".appx", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".msix", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch { return new List<string>(); }
    }

    /// <summary>Text in single quotes for PowerShell ("O'Brien" -> 'O''Brien').</summary>
    public static string PsQuote(string s) => "'" + s.Replace("'", "''") + "'";

    /// <summary>
    /// The PowerShell script: first each dependency on its own - if one is
    /// already there in a newer version, that is not an error -, then App
    /// Installer.
    /// </summary>
    public static string InstallScript(string bundle, IReadOnlyList<string> dependencies)
    {
        var list = string.Join(", ", dependencies.Select(PsQuote));
        return string.Join("\n",
            "$ErrorActionPreference = 'Stop'",
            "$ProgressPreference = 'SilentlyContinue'",
            $"foreach ($d in @({list})) {{ try {{ Add-AppxPackage -Path $d }} catch {{ Write-Output ('DASI-DEPENDENCY ' + (Split-Path $d -Leaf) + ': ' + $_.Exception.Message) }} }}",
            $"try {{ Add-AppxPackage -Path {PsQuote(bundle)} -ForceApplicationShutdown; Write-Output 'DASI-INSTALLED' }} catch {{ Write-Output ('DASI-ERROR: ' + $_.Exception.Message); exit 1 }}");
    }

    /// <summary>For "powershell -EncodedCommand": UTF-16LE, Base64 - no quoting problems at all.</summary>
    public static string Encode(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    /// <summary>
    /// The first line of every script: no progress display. With redirected
    /// output PowerShell writes it to the error output as XML ("#&lt; CLIXML
    /// &lt;Objs ...&gt;Module werden für erstmalige Verwendung vorbereitet") -
    /// seen 2026-12-30 in the debug log, and it would end up in an error message.
    /// </summary>
    internal const string Quiet = "$ProgressPreference = 'SilentlyContinue'\n";

    /// <summary>
    /// Downloads App Installer and its dependencies and installs them for the
    /// user the tool runs as. true if the installation worked.
    /// </summary>
    /// <param name="source">Where the files are - default is <see cref="ReleaseBase"/>; the tests pass their own server.</param>
    public static async Task<bool> InstallAsync(Action<string> log, Func<bool> cancelled, CancellationToken ct = default, string source = ReleaseBase)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var folder = Path.Combine(Path.GetTempPath(), "DaSi-winget-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(folder);
            log(Loc.Tr("[INFO] Lade den App-Installer (winget) von GitHub herunter - neueste Fassung von github.com/microsoft/winget-cli ...",
                       "[INFO] Downloading the App Installer (winget) from GitHub - latest release of github.com/microsoft/winget-cli ..."));

            var zip = Path.Combine(folder, DependenciesFile);
            var bundle = Path.Combine(folder, BundleFile);
            using (var client = new HttpClient(DebugLog.Handler()) { Timeout = DownloadTimeout })
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("WindowsDaSiTool");
                if (!await Load(client, source + DependenciesFile, zip, Loc.Tr("Abhängigkeiten", "dependencies"), log, cancelled, ct)) return false;
                if (!await Load(client, source + BundleFile, bundle, "App-Installer", log, cancelled, ct)) return false;
            }

            var extracted = Path.Combine(folder, "dependencies");
            ZipFile.ExtractToDirectory(zip, extracted);
            var arch = ArchFolder(RuntimeInformation.OSArchitecture);
            var deps = Dependencies(extracted, arch);
            log(Loc.Tr($"[INFO] Installiere den App-Installer samt {deps.Count} Abhängigkeiten ({arch}) ...",
                       $"[INFO] Installing the App Installer with {deps.Count} dependencies ({arch}) ..."));

            var (code, output) = await PowerShell(InstallScript(bundle, deps), ct);
            foreach (var line in output.Split('\n').Select(z => z.Trim()).Where(z => z.StartsWith("DASI-DEPENDENCY ")))
                log(Loc.Tr($"[INFO] {line["DASI-DEPENDENCY ".Length..]} (meist schon in neuerer Fassung vorhanden)",
                           $"[INFO] {line["DASI-DEPENDENCY ".Length..]} (usually already present in a newer version)"));
            if (code == 0 && output.Contains("DASI-INSTALLED"))
            {
                log(Loc.Tr("[ERFOLG] App-Installer (winget) installiert.", "[SUCCESS] App Installer (winget) installed."));
                return true;
            }
            var reason = output.Split('\n').Select(z => z.Trim()).LastOrDefault(z => z.StartsWith("DASI-ERROR: "))?["DASI-ERROR: ".Length..]
                        ?? output.Trim();
            log(Loc.Tr($"[WARNUNG] Der App-Installer ließ sich nicht installieren: {reason}",
                       $"[WARNING] The App Installer could not be installed: {reason}"));
            return false;
        }
        catch (Exception ex)
        {
            log(Loc.Tr($"[WARNUNG] winget ließ sich nicht von GitHub nachinstallieren: {ex.Message}",
                       $"[WARNING] winget could not be installed from GitHub: {ex.Message}"));
            return false;
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch { /* temp - does not matter */ }
        }
    }

    private static async Task<bool> Load(HttpClient client, string url, string target, string what,
                                          Action<string> log, Func<bool> cancelled, CancellationToken ct)
    {
        using var answer = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        answer.EnsureSuccessStatusCode();
        var overall = answer.Content.Headers.ContentLength;
        await using var source = await answer.Content.ReadAsStreamAsync(ct);
        await using var file = File.Create(target);
        var buffer = new byte[1 << 16];
        long read = 0;
        int nextMarker = 25;
        int n;
        while ((n = await source.ReadAsync(buffer, ct)) > 0)
        {
            if (cancelled()) return false;
            await file.WriteAsync(buffer.AsMemory(0, n), ct);
            read += n;
            if (overall is > 0 && read * 100 / overall.Value >= nextMarker && nextMarker < 100)
            {
                log(Loc.Tr($"    {what}: {nextMarker} % von {overall.Value / 1048576} MB", $"    {what}: {nextMarker} % of {overall.Value / 1048576} MB"));
                nextMarker += 25;
            }
        }
        log(Loc.Tr($"    {what}: geladen ({read / 1048576} MB)", $"    {what}: downloaded ({read / 1048576} MB)"));
        return true;
    }

    /// <summary>Windows PowerShell 5.1 - Add-AppxPackage is reliably available there (unlike in pwsh 7).</summary>
    private static async Task<(int Code, string Output)> PowerShell(string script, CancellationToken ct)
    {
        script = Quiet + script;
        var psi = new ProcessStartInfo("powershell.exe",
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Encode(script))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(Loc.Tr("powershell.exe ließ sich nicht starten.", "powershell.exe could not be started."));
        // The script itself instead of its Base64 - that says what ran.
        var clock = DebugLog.Started(psi, p, "-EncodedCommand (Skript:)" + Environment.NewLine + script);
        var output = p.StandardOutput.ReadToEndAsync(ct);
        var err = p.StandardError.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(InstallTimeout);
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            DebugLog.Finished(psi, p, clock, null, "Zeitlimit überschritten - beendet");
            return (-1, Loc.Tr("Zeitlimit überschritten", "time limit exceeded"));
        }
        var text = (await output) + "\n" + (await err);
        DebugLog.Finished(psi, p, clock, DebugLog.Lines(text));
        return (p.ExitCode, text);
    }
}
