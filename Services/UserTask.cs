using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace WindowsDaSiTool.Services;

/// <summary>
/// Runs a program as the signed-in user without administrator rights:
/// through a short-lived scheduled task in that user's session (logon type
/// "Interactive", run level "Limited"), as <see cref="WindowsDesign.Apply"/>
/// does for the theme.
///
/// For setups that refuse to run as administrator - seen 2026-12-30 with
/// Spotify.Spotify (winget 0x8A150056). The tool itself always runs with
/// administrator rights, and such a program belongs to the signed-in user
/// anyway.
/// </summary>
public static class UserTask
{
    /// <summary>Not run yet (SCHED_S_TASK_HAS_NOT_RUN, 0x41303).</summary>
    private const long NotRunYet = 267011;

    /// <summary>Running (SCHED_S_TASK_RUNNING, 0x41301).</summary>
    private const long StillRunning = 267009;

    /// <summary>How long the task may take to start before it counts as not started.</summary>
    private const int StartSeconds = 30;

    private static readonly Regex Marker = new(@"^DASI-(RESULT:(?<code>\d{1,10})|TIMEOUT|NOTSTARTED)\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    /// <summary>
    /// Runs <paramref name="exe"/> as <paramref name="user"/> and waits at most
    /// <paramref name="atMost"/>. The output comes through a file in the user's
    /// TEMP folder, the exit code from the task. Not started (with the reason in
    /// <see cref="ProcessResult.StartError"/>) if the task could not be set up
    /// or did not start - e.g. because nobody is signed in at the screen.
    /// </summary>
    public static async Task<ProcessResult> RunAsync(ProcessRunner runner, InteractiveUser user, string exe, string arguments, TimeSpan atMost)
    {
        var temp = user.ProfilePath is { Length: > 0 } profile ? Path.Combine(profile, "AppData", "Local", "Temp") : null;
        if (temp is null || !Directory.Exists(temp))
            return new ProcessResult(-1, "", Loc.Tr($"Der TEMP-Ordner von {user.Name} wurde nicht gefunden.", $"The TEMP folder of {user.Name} was not found."));

        var id = Guid.NewGuid().ToString("N");
        var taskName = "DaSi-Benutzer-" + id;
        var outputFile = Path.Combine(temp, $"DaSi-{id}.txt");
        var scriptFile = Path.Combine(Path.GetTempPath(), $"DaSi-{id}.ps1");
        var seconds = Math.Max(StartSeconds, (int)Math.Ceiling(atMost.TotalSeconds));
        var script = Script(taskName, user.Name, CommandLine(exe, arguments, outputFile), seconds);
        try
        {
            // Windows PowerShell 5.1 reads a script without BOM in the ANSI code page.
            File.WriteAllText(scriptFile, script, new UTF8Encoding(true));
            DebugLog.Write("Prozess", $"als {user.Name} ohne Administratorrechte: \"{exe}\" {arguments}{Environment.NewLine}{script}");
            var r = await runner.RunAsync("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{scriptFile}\"",
                                          timeoutMs: (seconds + 60) * 1000);
            var result = Result(r, ReadText(outputFile));
            // Killed (cancel, time limit) or broken off with an error: then the
            // script's own clean-up may not have run.
            if (!Marker.IsMatch(r.Output)) Remove(taskName);
            return result;
        }
        catch (Exception ex) { return new ProcessResult(-1, "", ex.Message); }
        finally
        {
            Delete(scriptFile);
            Delete(outputFile);
        }
    }

    /// <summary>
    /// The task's command line for cmd.exe: the program with its output into
    /// <paramref name="outputFile"/>. cmd returns the program's exit code.
    /// </summary>
    internal static string CommandLine(string exe, string arguments, string outputFile)
        => $"/d /s /c \"\"{exe}\" {arguments} > \"{outputFile}\" 2>&1\"";

    /// <summary>
    /// The PowerShell script: set up the task, start it, wait until it is
    /// done, report its result and remove it again. Its last line is
    /// "DASI-RESULT:&lt;exit code&gt;", "DASI-TIMEOUT" or "DASI-NOTSTARTED".
    /// </summary>
    internal static string Script(string taskName, string user, string commandLine, int seconds) => string.Join("\n",
        WingetInstaller.Quiet.TrimEnd('\n'),
        "$ErrorActionPreference = 'Stop'",
        $"$taskName = {PsLiteral(taskName)}",
        "$action = New-ScheduledTaskAction -Execute (Join-Path $env:SystemRoot 'System32\\cmd.exe') -Argument " + PsLiteral(commandLine),
        $"$principal = New-ScheduledTaskPrincipal -UserId {PsLiteral(user)} -LogonType Interactive -RunLevel Limited",
        // Without this a task does not start on a laptop on battery.
        $"$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Seconds {seconds})",
        "Register-ScheduledTask -TaskName $taskName -Action $action -Principal $principal -Settings $settings -Force | Out-Null",
        "try {",
        "  Start-ScheduledTask -TaskName $taskName",
        $"  $startBy = (Get-Date).AddSeconds({StartSeconds})",
        $"  $deadline = (Get-Date).AddSeconds({seconds})",
        "  $started = $false",
        "  $done = $false",
        "  do {",
        "    Start-Sleep -Milliseconds 500",
        "    $state = [string](Get-ScheduledTask -TaskName $taskName).State",
        "    $result = [long](Get-ScheduledTaskInfo -TaskName $taskName).LastTaskResult",
        $"    if ($state -eq 'Running' -or ($result -ne {NotRunYet} -and $result -ne {StillRunning})) {{ $started = $true }}",
        $"    $done = $started -and $state -ne 'Running' -and $state -ne 'Queued' -and $result -ne {StillRunning}",
        "  } until ($done -or (Get-Date) -gt $deadline -or (-not $started -and (Get-Date) -gt $startBy))",
        "  if ($done) { Write-Output ('DASI-RESULT:' + $result) }",
        "  elseif ($started) { Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue; Write-Output 'DASI-TIMEOUT' }",
        "  else { Write-Output 'DASI-NOTSTARTED' }",
        "} finally {",
        "  Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue",
        "}");

    /// <summary>
    /// What the run gives: the task's exit code with the program's output, or
    /// why it did not run.
    /// </summary>
    /// <param name="powershell">What powershell.exe returned.</param>
    /// <param name="written">The program's output from the file, null if there is none.</param>
    internal static ProcessResult Result(ProcessResult powershell, string? written)
    {
        if (!powershell.Started && !Marker.IsMatch(powershell.Output)) return powershell;
        var m = Marker.Matches(powershell.Output).LastOrDefault();
        if (m?.Groups["code"] is { Success: true } code)
            return new ProcessResult(unchecked((int)long.Parse(code.Value, System.Globalization.CultureInfo.InvariantCulture)), written ?? "", null);
        if (m?.Value.StartsWith("DASI-TIMEOUT", StringComparison.Ordinal) == true)
            return new ProcessResult(-1, written ?? "", Loc.Tr("Zeitlimit überschritten - die Aufgabe wurde beendet.", "Time limit exceeded - the task was ended."));
        if (m is not null)
            return new ProcessResult(-1, "", Loc.Tr("Die Aufgabe ist nicht angelaufen - ist der Benutzer am Bildschirm angemeldet?",
                                                    "The task did not start - is the user signed in at the screen?"));
        var first = powershell.Output.Split('\n').Select(z => z.Trim()).FirstOrDefault(z => z.Length > 0);
        return new ProcessResult(-1, "", first ?? Loc.Tr($"PowerShell endete mit {powershell.ExitCode}.", $"PowerShell ended with {powershell.ExitCode}."));
    }

    /// <summary>
    /// The user's winget: the alias in their WindowsApps folder if it is
    /// there, otherwise "winget.exe" from their PATH.
    /// </summary>
    public static string Winget(InteractiveUser user)
    {
        if (user.ProfilePath is { Length: > 0 } profile)
        {
            var alias = Path.Combine(profile, "AppData", "Local", "Microsoft", "WindowsApps", "winget.exe");
            if (File.Exists(alias)) return alias;
        }
        return "winget.exe";
    }

    /// <summary>Removes the task if it is still there - with schtasks, the cancel must not stop that.</summary>
    private static void Remove(string taskName)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/Delete /TN \"{taskName}\" /F") { UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi);
            var clock = DebugLog.Started(psi, p);
            p?.WaitForExit(15000);
            if (p is not null) DebugLog.Finished(psi, p, clock, null);
        }
        catch { /* then it stays - it does nothing without a trigger */ }
    }

    private static string? ReadText(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch { return null; }
    }

    private static void Delete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* still in use - TEMP */ }
    }

    /// <summary>A PowerShell string in single quotes.</summary>
    private static string PsLiteral(string s) => "'" + s.Replace("'", "''") + "'";
}
