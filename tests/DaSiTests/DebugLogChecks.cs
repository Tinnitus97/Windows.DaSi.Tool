using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using DaSiTesting;
using WindowsDaSiTool.Services;

namespace DaSiTests;

/// <summary>
/// The debug log (switch -Debug): whether it switches on, what is in it -
/// and above all what is NOT in it (keys in addresses and command lines).
/// </summary>
internal static partial class Program
{
    private static void DebugLogChecks(string root)
    {
        Console.WriteLine();
        Console.WriteLine("== Debug log (-Debug) ==");

        // ------------------------------------------------ Switch
        Check("debug: -Debug, /debug and --DEBUG switch it on",
            DebugLog.Requested(new[] { "-Debug" }) && DebugLog.Requested(new[] { "x", "/debug" })
            && DebugLog.Requested(new[] { "--DEBUG" }));
        Check("debug: without the switch, with -Debugger or just \"Debug\" it stays off",
            !DebugLog.Requested(Array.Empty<string>()) && !DebugLog.Requested(new[] { "-Debugger" })
            && !DebugLog.Requested(new[] { "Debug" }));

        // ------------------------------------------------ Off: nothing happens
        var folder = Path.Combine(root, "debug");
        Directory.CreateDirectory(folder);
        DebugLog.FromArguments(Array.Empty<string>(), "WindowsDaSiTool");
        DebugLog.Write("Test", "must not appear anywhere");
        var handler = new System.Net.Http.HttpClientHandler();
        Check("debug off: no file, no path, no title suffix, no restart argument, the handler stays the same",
            !DebugLog.Active && DebugLog.FilePath is null && DebugLog.TitleSuffix == "" && DebugLog.RestartArguments == ""
            && ReferenceEquals(DebugLog.Handler(handler), handler)
            && DebugLog.Started(new System.Diagnostics.ProcessStartInfo("x"), null) is null
            && Directory.GetFiles(folder).Length == 0);

        // A folder that does not exist: no log - but no crash either.
        DebugLog.Start("WindowsDaSiTool", Path.Combine(folder, "does-not-exist"));
        Check("debug: if the file cannot be created, the program runs on without it", !DebugLog.Active);

        // ------------------------------------------------ On
        DebugLog.Start("WindowsDaSiTool", folder);
        var server = new MiniHttp();
        try
        {
            var path = DebugLog.FilePath;
            Check("debug on: the file is named after program and time",
                DebugLog.Active && path is not null && Path.GetDirectoryName(path) == folder
                && Regex.IsMatch(Path.GetFileName(path), @"^WindowsDaSiTool_Debug_\d{4}-\d\d-\d\d_\d\d-\d\d-\d\d\.log$"),
                path);
            Check("debug on: the window title says so, an update restarts with -Debug",
                DebugLog.TitleSuffix == " – Debug" && DebugLog.RestartArguments == "-Debug");
            DebugLog.Start("Second", folder);
            Check("debug: a second start changes nothing", DebugLog.FilePath == path);

            var head = ReadShared(path!);
            Check("debug: the header names version, command line, Windows, account, rights and the file",
                new[] { "Debug-Protokoll von WindowsDaSiTool", "Fassung:", "Befehlszeile:", "Windows:", "Konto:",
                        "Administratorrechte", "Sprache:", "Protokoll:    " + path }.All(head.Contains), head);
            Check("debug: ... and whether Native AOT runs", head.Contains("mit JIT") || head.Contains("Native AOT"));

            // ------------------------------------------------ Lines
            var line = DebugLog.Line(new DateTime(2026, 12, 30, 9, 8, 7, 654), 12, "Prozess", "first\r\nsecond\n");
            var parts = line.Split(Environment.NewLine);
            Check("debug: an entry has the time to the millisecond, thread and area",
                parts[0] == "2026-12-30 09:08:07.654 [ 12] Prozess    first", line);
            Check("debug: further lines are indented - every new entry starts with a time",
                parts.Length == 3 && parts[1] == new string(' ', 41) + "second" && parts[2] == "", line);

            // ------------------------------------------------ Masking
            Check("debug: keys in addresses are masked",
                DebugLog.Mask("https://x.invalid/a?apikey=secret1&b=1&sig=abc123") == "https://x.invalid/a?apikey=***&b=1&sig=***");
            Check("debug: ... also password, token and session in command lines, with or without quotes",
                DebugLog.Mask("setup.exe PASSWORD=\"a b\" /token=xyz Kennwort=k SessionId=9 PIDKEY=12345")
                    == "setup.exe PASSWORD=*** /token=*** Kennwort=*** SessionId=*** PIDKEY=***");
            Check("debug: ... and the credentials in download addresses from GitHub",
                DebugLog.Mask("https://objects.githubusercontent.com/x?X-Amz-Credential=AKIA%2F1&X-Amz-Date=20261230&X-Amz-Signature=ab12")
                    == "https://objects.githubusercontent.com/x?X-Amz-Credential=***&X-Amz-Date=20261230&X-Amz-Signature=***");
            Check("debug: ... the WLAN export shows key=*** instead of key=clear - harmless, nothing is lost",
                DebugLog.Mask("wlan export profile folder=\"C:\\x\" key=clear") == "wlan export profile folder=\"C:\\x\" key=***");
            Check("debug: ... but not what only looks similar",
                DebugLog.Mask("Signaturpruefung: gueltig, ziel=C:\\x, /MIR") == "Signaturpruefung: gueltig, ziel=C:\\x, /MIR");
            DebugLog.Write("Test", "fetching https://x.invalid/?token=very-secret");

            // ------------------------------------------------ Shortening output
            var output = DebugLog.Output(new[] { "   -", "\\", "  10%\r  50%\r 100%", "", "Done." });
            Check("debug: of a progress bar the last state remains, spinners and empty lines are dropped",
                output.SequenceEqual(new[] { " 100%", "Done." }), string.Join("|", output));
            var longOne = DebugLog.Output(Enumerable.Range(1, 500).Select(i => $"Line {i}").Append(new string('x', 600)));
            Check("debug: long outputs keep start and end",
                longOne.Count == 201 && longOne[0] == "Line 1" && longOne[39] == "Line 40" && longOne[40].Contains("301 Zeilen ausgelassen")
                && longOne[^2] == "Line 500" && longOne[^1].Length == 504 && longOne[^1].EndsWith(" ..."),
                $"{longOne.Count}: {longOne[40]} / {longOne[^2]}");
            Check("debug: an output in one piece is split into lines",
                DebugLog.Lines("a\r\nb\nc").SequenceEqual(new[] { "a", "b", "c" }) && DebugLog.Lines(null).SequenceEqual(new[] { "" }));
            Check("debug: duration in ms, s and min",
                DebugLog.Duration(TimeSpan.FromMilliseconds(42)) == "42 ms"
                && DebugLog.Duration(TimeSpan.FromSeconds(2.5)) == $"{2.5:0.0} s"
                && DebugLog.Duration(TimeSpan.FromSeconds(125)) == "2 min 5 s");

            // ------------------------------------------------ Exceptions
            var jit = DebugLog.Callers(
                "   at System.IO.File.Open(String path)\n   at WindowsDaSiTool.Services.BackupService.Copy(String p) in C:\\src\\B.cs:line 12\n"
                + "   at System.Runtime.CompilerServices.AsyncMethodBuilderCore.Start()\n   at WindowsDaSiTool.Services.BackupService.Copy(String p)\n"
                + "   at WindowsDaSiTool.ViewModels.X.<Run>d__5.MoveNext()\n");
            Check("debug: of a stack trace the program's own frames remain, without path and line, async only once",
                jit.SequenceEqual(new[] { "WindowsDaSiTool.Services.BackupService.Copy(String p)", "WindowsDaSiTool.ViewModels.X.<Run>d__5.MoveNext()" }),
                string.Join(" | ", jit));
            var aot = DebugLog.Callers("   at System.Threading.Thread.Start() + 0x2a\n   at Foo.Bar() + 0x10\n   at <unknown> + 0x1\n"
                + "   at WindowsDaSiTool!<BaseAddress>+0x9406d2\n");
            Check("debug: ... also under Native AOT (\"+ 0x2a\" instead of a line), without unknown frames",
                aot.SequenceEqual(new[] { "Foo.Bar()" }), string.Join(" | ", aot));
            var onlyForeign = DebugLog.Callers("   at System.A()\n   at System.B()\n   at System.C()\n   at System.D()\n");
            Check("debug: ... and without any own frame the first three", onlyForeign.Count == 3 && onlyForeign[0] == "System.A()");

            var win32 = DebugLog.ExceptionText(new Win32Exception(5, "Zugriff verweigert"), new[] { "A.B()" }, 1);
            var com = DebugLog.ExceptionText(new COMException("broken", unchecked((int)0x80070005)), Array.Empty<string>(), 100);
            Check("debug: a Windows exception names its error, a COM exception its HRESULT",
                win32.Contains("Win32Exception: Zugriff verweigert (Windows-Fehler 5)") && win32.Contains("bei A.B()")
                && com.Contains("(0x80070005)") && com.Contains("zum 100. Mal"), win32 + " / " + com);

            for (var i = 0; i < 7; i++)
            {
                try { throw new InvalidDataException("test exception for the debug log"); }
                catch (InvalidDataException) { /* caught, as in the program */ }
            }

            // ------------------------------------------------ State
            DebugLog.State("UiEnabled", "nein");
            DebugLog.State("UiEnabled", "nein");
            DebugLog.State("ProgressText", "10 Dateien", TimeSpan.FromHours(1));
            DebugLog.State("ProgressText", "20 Dateien", TimeSpan.FromHours(1));
            DebugLog.State("ProgressText", "", TimeSpan.FromHours(1));

            // ------------------------------------------------ Processes
            // sh only exists on Windows with Git - cmd.exe always.
            var (exe, arguments) = OperatingSystem.IsWindows()
                ? ("cmd.exe", "/c \"echo Hallo& echo Welt& exit 3\"")
                : ("sh", "-c \"echo Hallo; echo Welt; exit 3\"");
            var runner = new ProcessRunner(new CancellationTokenState());
            var run = runner.RunAsync(exe, arguments).GetAwaiter().GetResult();
            var missing = runner.RunAsync(Path.Combine(root, "gibt-es-nicht.exe"), "/x").GetAwaiter().GetResult();

            // ------------------------------------------------ Network
            // MiniHttp looks pages up with their query - so the address with the key is the page.
            server.Set("update.json?key=secret2", """{ "program": { "version": "1.0.0" } }""");
            UpdateService.FetchAsync(server.BaseUrl + "update.json?key=secret2", CancellationToken.None).GetAwaiter().GetResult();
            // A port nobody listens on: the request fails. (Windows tries again
            // for about two seconds before it gives up - hence any duration.)
            var closed = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            closed.Start();
            var port = ((System.Net.IPEndPoint)closed.LocalEndpoint).Port;
            closed.Stop();
            UpdateService.FetchAsync($"http://127.0.0.1:{port}/update.json", CancellationToken.None).GetAwaiter().GetResult();

            // ------------------------------------------------ Self-update
            var script = File.ReadAllText(UpdateService.WriteUpdateScript(Path.Combine(root, "neu.exe"), Path.Combine(root, "alt.exe"), DebugLog.RestartArguments));
            var plain = File.ReadAllText(UpdateService.WriteUpdateScript(Path.Combine(root, "neu.exe"), Path.Combine(root, "alt.exe")));
            Check("debug: after the self-update the new version starts with -Debug again - both on success and failure",
                script.Split('\n').Count(z => z.Trim() == "start \"\" \"%~2\" -Debug") == 2
                && plain.Split('\n').Count(z => z.Trim() == "start \"\" \"%~2\"") == 2 && !plain.Contains("-Debug"),
                script);

            DebugLog.OnProcessExit(null, EventArgs.Empty);
            DebugLog.Write("Test", "after the end");
            var text = ReadShared(path!);

            Check("debug: the process with command, PID, exit code and output",
                Regex.IsMatch(text, $@"Start \(PID \d+\): ""{Regex.Escape(exe)}"" {Regex.Escape(arguments)}")
                && text.Contains("Rückgabewert 3 (0x00000003)") && text.Contains("| Hallo") && text.Contains("| Welt")
                && run.ExitCode == 3, Excerpt(text, "Prozess"));
            Check("debug: a program that does not start, with the reason",
                text.Contains("Start gescheitert: \"" + Path.Combine(root, "gibt-es-nicht.exe") + "\" /x") && !missing.Started,
                Excerpt(text, "gescheitert"));
            Check("debug: every request with answer, size and type - the key masked",
                text.Contains("GET " + server.BaseUrl + "update.json?key=***") && Regex.IsMatch(text, @"200 OK, \d+ Bytes")
                && !text.Contains("secret2"), Excerpt(text, "Netz"));
            Check("debug: a failed request with its reason",
                Regex.IsMatch(text, $@"HttpRequestException \(.+\) nach \d.* (ms|s|min \d+ s): GET http://127\.0\.0\.1:{port}/update\.json"), Excerpt(text, "Netz"));
            Check("debug: what Write gets directly is masked as well",
                text.Contains("?token=***") && !text.Contains("very-secret"));
            var exceptions = text.Split(Environment.NewLine).Count(z => z.Contains("test exception for the debug log"));
            Check("debug: every exception is in it, also caught ones - with the place",
                exceptions >= 1 && text.Contains("InvalidDataException") && text.Contains("bei DaSiTests.Program.DebugLogChecks"),
                Excerpt(text, "Ausnahme"));
            Check("debug: the same exception at the same place at most five times", exceptions == 5, $"{exceptions} times");
            var states = text.Split(Environment.NewLine).Where(z => z.Contains("Zustand")).ToList();
            Check("debug: the same state once, the running progress throttled - empty always",
                states.Count(z => z.EndsWith("UiEnabled = nein")) == 1 && states.Any(z => z.EndsWith("ProgressText = 10 Dateien"))
                && !states.Any(z => z.EndsWith("ProgressText = 20 Dateien")) && states.Any(z => z.EndsWith("ProgressText = (leer)")),
                string.Join(" | ", states));
            Check("debug: at the end it says how long it ran - after that nothing is written",
                text.Contains("WindowsDaSiTool wird beendet, nach") && !text.Contains("after the end") && !DebugLog.Active);
            Check("debug: nothing written before switching on is in the log", !text.Contains("must not appear anywhere"));
        }
        finally
        {
            server.Dispose();
            DebugLog.Stop();
        }
    }

    /// <summary>Reads the file while it may still be open.</summary>
    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new StreamReader(stream).ReadToEnd();
    }

    private static string Excerpt(string text, string area)
        => string.Join(" | ", text.Split(Environment.NewLine).Where(z => z.Contains(area)).Take(6));
}
