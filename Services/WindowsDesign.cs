using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;

namespace WindowsDaSiTool.Services;

/// <summary>
/// Lets Windows apply a theme itself - like double-clicking the .theme file.
///
/// Why not just the registry, Custom.theme and SystemParametersInfo or
/// IDesktopWallpaper: Windows' theme service keeps the current theme in
/// memory and writes it back when Explorer restarts and at sign-out - into
/// the registry and into Custom.theme. One user saw the restored solid
/// color turn black again every time, although the tool had written exactly
/// the same values as the Settings app (proven by comparing the registry
/// before and after). The Settings app changes the theme inside the
/// service; the tool only changed the files. CLInstall learned the same in
/// practice: a theme only sticks if Windows applies it itself.
///
/// And it has to happen AS the account at the screen: the tool runs
/// elevated, possibly under another account (Windows 11 administrator
/// protection: "ADMIN_Anwender", or other credentials in the UAC prompt).
/// As in CLInstall, a short-lived scheduled task for the signed-in user
/// therefore starts explorer.exe with the theme file - without a password,
/// because the user is signed in, and without elevation.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsDesign
{
    /// <summary>The names of the files under ...\Themes in the profile start like this.</summary>
    public const string FilePrefix = "DaSi-Wiederherstellung";

    /// <summary>
    /// A new name for every apply: Windows does not apply a theme file again
    /// that already is the current one (verified on Windows 11) - a second
    /// restore would otherwise have had no effect.
    /// </summary>
    public static string NewFileName() => $"{FilePrefix}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.theme";

    /// <summary>What <see cref="ApplyAndWait"/> resulted in.</summary>
    /// <param name="Started">Could applying be started?</param>
    /// <param name="Applied">Did Windows take it over within the waiting time?</param>
    public sealed record Result(bool Started, bool Applied, string FilePath, string? Error);

    /// <summary>
    /// Writes <paramref name="content"/> as a new theme file into
    /// <paramref name="folder"/>, lets Windows apply it and waits until
    /// <paramref name="applied"/> (given the new file's path) is true (at
    /// most <paramref name="atMost"/>).
    /// Closes the Settings window that opens along the way. If the new file is
    /// the current theme afterwards (<paramref name="isCurrent"/>), earlier
    /// DaSi themes are deleted; otherwise the new file is. The current theme is
    /// never deleted.
    /// </summary>
    public static async Task<Result> ApplyAndWait(string folder, string content, string? user,
                                                         Func<string, bool> applied, Func<string, bool> isCurrent,
                                                         TimeSpan atMost)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, NewFileName());
        ThemeFile.WriteFile(file, content, new System.Text.UnicodeEncoding(false, true));
        var start = DateTime.Now;
        var (ok, error) = await Apply(file, user);
        bool present = false;
        if (ok)
        {
            var clock = Stopwatch.StartNew();
            while (!(present = applied(file)) && clock.Elapsed < atMost) await Task.Delay(500);
            await Task.Delay(1500);
            CloseSettings(start);
        }
        bool current = isCurrent(file);
        CleanUp(folder, current ? file : null, discard: current ? null : file);
        return new Result(ok, present, file, error);
    }

    /// <summary>Delete earlier DaSi themes - except <paramref name="keep"/>; <paramref name="discard"/> in any case.</summary>
    private static void CleanUp(string folder, string? keep, string? discard)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(folder, FilePrefix + "*.theme"))
            {
                bool gone = string.Equals(f, discard, StringComparison.OrdinalIgnoreCase)
                           || (keep is not null && !string.Equals(f, keep, StringComparison.OrdinalIgnoreCase));
                if (gone) try { File.Delete(f); } catch { /* next one */ }
            }
        }
        catch { /* then it stays */ }
    }

    /// <summary>
    /// The script for <see cref="Apply"/> with a user: a short scheduled task in
    /// that user's session opens the theme file. Without settings of its own a
    /// task only starts on mains power ("Nur starten, falls Computer im
    /// Netzbetrieb ausgeführt wird") - on a laptop on battery the design would
    /// stay as it is. So, as in <see cref="UserTask"/>: start on battery too,
    /// and do not stop when the plug is pulled.
    /// </summary>
    internal static string ApplyScript(string file, string user)
        => WingetInstaller.Quiet + string.Join("\n",
            "$ErrorActionPreference = 'Stop'",
            $"$design = {PsLiteral(file)}",
            $"$user = {PsLiteral(user)}",
            "$taskName = 'DaSi-Design-' + [guid]::NewGuid().ToString('N')",
            "$action = New-ScheduledTaskAction -Execute (Join-Path $env:SystemRoot 'explorer.exe') -Argument ('\"' + $design + '\"')",
            "$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited",
            "$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries",
            "Register-ScheduledTask -TaskName $taskName -Action $action -Principal $principal -Settings $settings -Force | Out-Null",
            "try {",
            "  Start-ScheduledTask -TaskName $taskName",
            "  $deadline = (Get-Date).AddSeconds(20)",
            "  do { Start-Sleep -Milliseconds 500 } while ((Get-ScheduledTask -TaskName $taskName).State -eq 'Running' -and (Get-Date) -lt $deadline)",
            "  Write-Output 'DASI-STARTED'",
            "} finally {",
            "  Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue",
            "}");

    /// <summary>
    /// Applies the theme file. With a known user ("DOMAIN\name") through a
    /// scheduled task in that user's session, otherwise directly.
    /// </summary>
    /// <returns>Whether it could be started, and what went wrong.</returns>
    public static async Task<(bool Ok, string? Error)> Apply(string file, string? user, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(user))
        {
            try
            {
                var start = new ProcessStartInfo("explorer.exe", Quote(file)) { UseShellExecute = false };
                using var p = Process.Start(start);
                DebugLog.Started(start, p);
                return (true, null);
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        var script = ApplyScript(file, user);
        var psi = new ProcessStartInfo("powershell.exe",
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + WingetInstaller.Encode(script))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        try
        {
            using var p = Process.Start(psi) ?? throw new InvalidOperationException(Loc.Tr("powershell.exe ließ sich nicht starten.", "powershell.exe could not be started."));
            var clock = DebugLog.Started(psi, p, "-EncodedCommand (Skript:)" + Environment.NewLine + script);
            var output = p.StandardOutput.ReadToEndAsync(ct);
            var err = p.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            try { await p.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { /* gone */ }
                DebugLog.Finished(psi, p, clock, null, "Zeitlimit überschritten - beendet");
                return (false, Loc.Tr("Zeitlimit überschritten", "time limit exceeded"));
            }
            var text = (await output) + (await err);
            DebugLog.Finished(psi, p, clock, DebugLog.Lines(text));
            return text.Contains("DASI-STARTED", StringComparison.Ordinal)
                ? (true, null)
                : (false, FirstLine(text) ?? Loc.Tr($"PowerShell endete mit {p.ExitCode}", $"PowerShell ended with {p.ExitCode}"));
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>
    /// Double-clicking a theme file also opens Settings - close that window
    /// again if it opened since <paramref name="since"/>.
    /// </summary>
    public static void CloseSettings(DateTime since)
    {
        foreach (var p in Process.GetProcessesByName("SystemSettings"))
        {
            try { if (p.StartTime >= since.AddSeconds(-1)) p.Kill(); }
            catch { /* next one */ }
            finally { p.Dispose(); }
        }
    }

    private static string Quote(string s) => "\"" + s + "\"";

    /// <summary>A PowerShell string in single quotes.</summary>
    private static string PsLiteral(string s) => "'" + s.Replace("'", "''") + "'";

    private static string? FirstLine(string text)
        => text.Split('\n').Select(z => z.Trim()).FirstOrDefault(z => z.Length > 0);
}
