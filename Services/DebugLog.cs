using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WindowsDaSiTool.Services;

/// <summary>
/// The debug log: started with the switch -Debug, the program writes down
/// everything it does and everything that happens to it, in a file on the
/// desktop (next to the crash log).
///
/// WHAT FOR: the log in the window says WHAT happens, in sentences for the
/// user. For troubleshooting, what lies in between is missing there: which
/// program ran with which arguments and what it printed, which address was
/// fetched with which answer, which exception was thrown where, which button
/// was pressed when. Exactly that is in here - with the time to the
/// millisecond and the thread it happened on.
///
/// WITHOUT THE SWITCH NOTHING HAPPENS. Every call here first asks
/// <see cref="Active"/> and returns right away otherwise; no file is created
/// and the program behaves as always.
///
/// NO PASSWORDS. Hidden fields are written with their length only
/// (Views/DebugUi), and values such as key=, token= or password= in addresses
/// and command lines are replaced by *** (<see cref="Mask"/>). The WLAN export
/// writes its keys into files, never into a command's output.
///
/// The file stays readable for others while it is written - it can be opened
/// in the editor during the run. Every line is written at once: if the
/// program crashes, nothing up to that point is missing.
///
/// The texts in the file are German, like those of COMPULANInstall's debug
/// log: one format for everything that is sent in for troubleshooting.
/// </summary>
public static class DebugLog
{
    private static readonly object Gate = new();
    private static StreamWriter? _writer;
    private static Stopwatch _clock = new();
    private static string _program = "";

    /// <summary>Is the log being written?</summary>
    public static bool Active => _writer is not null;

    /// <summary>Where the file is - null if nothing is written.</summary>
    public static string? FilePath { get; private set; }

    /// <summary>Appended to the window title: one sees at once that the log is on.</summary>
    public static string TitleSuffix => Active ? " – Debug" : "";

    /// <summary>The argument the program is restarted with after an update - empty without the log.</summary>
    public static string RestartArguments => Active ? "-Debug" : "";

    /// <summary>Does the command line ask for the debug log? -Debug, /Debug or --debug.</summary>
    public static bool Requested(IEnumerable<string> args)
        => args.Any(a => Switches.Contains(a, StringComparer.OrdinalIgnoreCase));

    private static readonly string[] Switches = { "-Debug", "/Debug", "--debug" };

    /// <summary>The first call in Main: with -Debug the log starts here, without nothing happens.</summary>
    /// <param name="program">e.g. "WindowsDaSiTool" - becomes part of the file name.</param>
    public static void FromArguments(string[] args, string program)
    {
        if (Requested(args)) Start(program);
    }

    /// <summary>
    /// Creates the file and writes the header: program, version, Windows,
    /// account, rights, language. <paramref name="folder"/> only for the tests
    /// - otherwise the desktop, as for the crash log.
    /// </summary>
    internal static void Start(string program, string? folder = null)
    {
        lock (Gate)
        {
            if (_writer is not null) return;

            var name = $"{program}_Debug_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.log";
            var path = Path.Combine(folder ?? Desktop(), name);
            try
            {
                var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                _writer = new StreamWriter(stream, new UTF8Encoding(true)) { AutoFlush = true };
            }
            catch
            {
                // No log is better than no program.
                return;
            }

            FilePath = path;
            _program = program;
            _clock = Stopwatch.StartNew();
            lock (Repeats) Repeats.Clear();
            lock (LastValue) { LastValue.Clear(); LastWritten.Clear(); }
        }

        Header(program);
        AppDomain.CurrentDomain.FirstChanceException += OnException;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    /// <summary>The desktop, as for WindowsDaSiTool_Absturz.log - TEMP if there is none.</summary>
    private static string Desktop()
    {
        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            if (desktop.Length > 0 && Directory.Exists(desktop)) return desktop;
        }
        catch { /* TEMP below */ }
        return Path.GetTempPath();
    }

    /// <summary>Closes the file. In operation at the program's end, otherwise for the tests.</summary>
    internal static void Stop()
    {
        AppDomain.CurrentDomain.FirstChanceException -= OnException;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        lock (Gate)
        {
            _writer?.Dispose();
            _writer = null;
            FilePath = null;
        }
    }

    internal static void OnProcessExit(object? sender, EventArgs e)
    {
        Write("Ende", $"{_program} wird beendet, nach {Duration(_clock.Elapsed)}.");
        Stop();
    }

    // ================================================================ Writing

    [ThreadStatic] private static bool _inWrite;

    /// <summary>
    /// One entry: time, thread, area, text. Multi-line text is indented, so
    /// that every new entry starts with a time.
    /// </summary>
    /// <param name="area">Where it comes from: Start, Protokoll, Aktion, Prozess, Netz, Klick ...</param>
    public static void Write(string area, string text)
    {
        if (_writer is null || _inWrite) return;
        _inWrite = true;
        try
        {
            var line = Line(DateTime.Now, Environment.CurrentManagedThreadId, area, Mask(text));
            lock (Gate) _writer?.Write(line);
        }
        catch
        {
            // Writing the log must never disturb the program.
        }
        finally
        {
            _inWrite = false;
        }
    }

    /// <summary>What an entry looks like. Separate, so it can be tested.</summary>
    internal static string Line(DateTime time, int thread, string area, string text)
    {
        var head = $"{time:yyyy-MM-dd HH:mm:ss.fff} [{thread,3}] {area,-10} ";
        var lines = text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        var sb = new StringBuilder(head).Append(lines[0].TrimEnd('\r')).Append(Environment.NewLine);
        foreach (var more in lines.Skip(1))
            sb.Append(' ', head.Length).Append(more.TrimEnd('\r')).Append(Environment.NewLine);
        return sb.ToString();
    }

    private static readonly Dictionary<string, DateTime> LastWritten = new();
    private static readonly Dictionary<string, string> LastValue = new();

    /// <summary>
    /// A state of the window (busy, progress line, language). The same value
    /// twice in a row is written once; what changes all the time (the file
    /// counter of a copy) at most once per <paramref name="interval"/>.
    /// </summary>
    public static void State(string name, string value, TimeSpan interval = default)
    {
        if (_writer is null) return;
        lock (LastValue)
        {
            if (LastValue.TryGetValue(name, out var before) && before == value) return;
            var now = DateTime.UtcNow;
            if (interval > TimeSpan.Zero && value.Length > 0
                && LastWritten.TryGetValue(name, out var last) && now - last < interval) return;
            LastValue[name] = value;
            LastWritten[name] = now;
        }
        Write("Zustand", $"{name} = {(value.Length == 0 ? "(leer)" : value)}");
    }

    // ================================================================ Header

    private static void Header(string program)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Debug-Protokoll von {program}");
        sb.AppendLine($"Fassung:      {Version()}");
        sb.AppendLine($"Programm:     {Environment.ProcessPath}");
        sb.AppendLine($"Befehlszeile: {Environment.CommandLine}");
        sb.AppendLine($"Arbeitsordner: {Environment.CurrentDirectory}");
        sb.AppendLine($"Windows:      {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture}), {WindowsVersion()}");
        sb.AppendLine($"Prozess:      {RuntimeInformation.ProcessArchitecture}, PID {Environment.ProcessId}, "
                      + $"{(RuntimeFeature.IsDynamicCodeSupported ? "mit JIT" : "Native AOT")}, {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"Rechner:      {Environment.MachineName}, {Environment.ProcessorCount} Kerne, "
                      + $"{GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024)} MB Speicher");
        sb.AppendLine($"Konto:        {Environment.UserDomainName}\\{Environment.UserName}, "
                      + (Elevated() ? "mit Administratorrechten" : "ohne Administratorrechte"));
        sb.AppendLine($"Sprache:      {System.Globalization.CultureInfo.CurrentUICulture.Name} "
                      + $"(Formate {System.Globalization.CultureInfo.CurrentCulture.Name}), "
                      + $"Zeitzone {TimeZoneInfo.Local.Id}, UTC {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Temp-Ordner:  {Path.GetTempPath()}");
        sb.Append($"Protokoll:    {FilePath}");
        Write("Start", sb.ToString());
    }

    private static string Version()
    {
        var assembly = typeof(DebugLog).Assembly;
        return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
               ?? assembly.GetName().Version?.ToString() ?? "?";
    }

    /// <summary>"Windows 11 Pro 24H2, Build 26100.2894" - from the registry, a dash elsewhere.</summary>
    private static string WindowsVersion()
    {
        if (!OperatingSystem.IsWindows()) return "-";
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            return $"{key?.GetValue("ProductName")} {key?.GetValue("DisplayVersion")}, "
                   + $"Build {key?.GetValue("CurrentBuild")}.{key?.GetValue("UBR")}";
        }
        catch (Exception ex) { return ex.Message; }
    }

    private static bool Elevated()
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return false;
            using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(me)
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    internal static string Duration(TimeSpan duration)
        => duration.TotalSeconds < 1 ? $"{duration.TotalMilliseconds:0} ms"
         : duration.TotalMinutes < 1 ? $"{duration.TotalSeconds:0.0} s"
         : $"{(int)duration.TotalMinutes} min {duration.Seconds} s";

    // ================================================================ Exceptions

    private static readonly Dictionary<string, int> Repeats = new();

    /// <summary>
    /// Exceptions already written. Every await rethrows the same exception -
    /// in the log it stands once, at the place where it came from.
    /// </summary>
    private static readonly ConditionalWeakTable<Exception, object> Seen = new();

    /// <summary>
    /// EVERY exception, also those the program catches and handles correctly -
    /// they show where it took a detour. With the place it was thrown from.
    ///
    /// The same exception at the same place is written in full five times,
    /// after that only every hundredth time with its count - a loop over a
    /// thousand locked files must not fill the log.
    /// </summary>
    private static void OnException(object? sender, FirstChanceExceptionEventArgs e)
    {
        if (_writer is null || _inWrite || !Seen.TryAdd(e.Exception, Gate)) return;
        _inWrite = true;
        string text;
        try
        {
            var place = Callers(new StackTrace(1, false).ToString());
            var key = e.Exception.GetType().FullName + "|" + e.Exception.Message + "|" + place.FirstOrDefault();
            int count;
            lock (Repeats)
            {
                Repeats.TryGetValue(key, out count);
                Repeats[key] = ++count;
            }
            if (count > 5 && count % 100 != 0) return;
            text = ExceptionText(e.Exception, place, count);
        }
        catch { return; }
        finally { _inWrite = false; }

        Write("Ausnahme", text);
    }

    internal static string ExceptionText(Exception ex, IReadOnlyList<string> place, int count)
    {
        var sb = new StringBuilder($"{ex.GetType().FullName}: {ex.Message}");
        if (ex is ExternalException { ErrorCode: var code } and not System.ComponentModel.Win32Exception)
            sb.Append($" (0x{code:X8})");
        else if (ex is System.ComponentModel.Win32Exception w)
            sb.Append($" (Windows-Fehler {w.NativeErrorCode})");
        if (count > 5) sb.Append($" - zum {count}. Mal, dazwischen nicht mehr mitgeschrieben");
        foreach (var frame in place) sb.AppendLine().Append("    bei ").Append(frame);
        return sb.ToString();
    }

    /// <summary>
    /// The callers from the text of a stack trace: the next eight from the
    /// program itself, without the frames of .NET, Avalonia and this class. If
    /// there is none, the first three as they are.
    ///
    /// FROM THE TEXT, not from StackFrame.GetMethod: that needs reflection,
    /// which Native AOT does not bring along. The text it does deliver - with
    /// "+ 0x2a" instead of a line number.
    /// </summary>
    internal static IReadOnlyList<string> Callers(string stackTrace)
    {
        var all = new List<string>();
        foreach (var raw in stackTrace.Split('\n'))
        {
            var text = raw.Trim();
            if (text.StartsWith("at ", StringComparison.Ordinal)) text = text[3..];
            foreach (var cut in new[] { " + 0x", " in ", " at offset" })
                if (text.IndexOf(cut, StringComparison.Ordinal) is > 0 and var end) text = text[..end];
            // Without a name: "<unknown>" and under Native AOT "WindowsDaSiTool!<BaseAddress>+0x9406d2".
            if (text.Length > 0 && !text.StartsWith("<", StringComparison.Ordinal)
                && !text.Contains("!<BaseAddress>", StringComparison.Ordinal)) all.Add(text);
        }

        // An async method shows up twice (continuation and call, .NET in between).
        var own = new List<string>();
        foreach (var text in all.Where(t => !Foreign.Any(f => t.StartsWith(f, StringComparison.Ordinal))))
            if (own.Count == 0 || own[^1] != text)
                if (own.Count < 8) own.Add(text);
        return own.Count > 0 ? own : all.Take(3).ToList();
    }

    private static readonly string[] Foreign =
    {
        "System.", "Microsoft.", "Internal.", "Avalonia.", "CommunityToolkit.", "WindowsDaSiTool.Services.DebugLog"
    };

    // ================================================================ Processes

    /// <summary>
    /// Notes the start of a program: file, arguments, working folder.
    /// <paramref name="display"/> replaces the arguments where they say nothing
    /// (PowerShell gets its script as Base64). Returns the clock for
    /// <see cref="Finished"/>.
    /// </summary>
    public static Stopwatch? Started(ProcessStartInfo info, Process? process, string? display = null)
    {
        if (_writer is null) return null;
        var pid = process is null ? "" : $" (PID {Pid(process)})";
        var sb = new StringBuilder($"Start{pid}: \"{info.FileName}\" {display ?? info.Arguments}".TrimEnd());
        if (info.WorkingDirectory.Length > 0) sb.Append($"{Environment.NewLine}Arbeitsordner: {info.WorkingDirectory}");
        if (info.UseShellExecute) sb.Append($"{Environment.NewLine}über die Shell gestartet, ohne auf das Ende zu warten");
        Write("Prozess", sb.ToString());
        return Stopwatch.StartNew();
    }

    /// <summary>A program that could not be started at all.</summary>
    public static void NotStarted(ProcessStartInfo info, string reason)
    {
        if (_writer is null) return;
        Write("Prozess", $"Start gescheitert: \"{info.FileName}\" {info.Arguments}".TrimEnd() + $"{Environment.NewLine}{reason}");
    }

    /// <summary>
    /// Notes the end: exit code, duration and - shortened - the output.
    /// <paramref name="note"/> instead of the output where it went elsewhere
    /// (robocopy writes into the window's log).
    /// </summary>
    public static void Finished(ProcessStartInfo info, Process process, Stopwatch? clock, IEnumerable<string>? output,
                                string? note = null)
    {
        if (_writer is null) return;
        string code;
        try { code = $"{process.ExitCode} (0x{process.ExitCode:X8})"; }
        catch (InvalidOperationException) { code = "unbekannt (läuft noch oder wurde beendet)"; }
        var sb = new StringBuilder($"Ende (PID {Pid(process)}) {Path.GetFileName(info.FileName)}: Rückgabewert {code}");
        if (clock is not null) sb.Append($" nach {Duration(clock.Elapsed)}");
        if (note is not null) sb.Append(", ").Append(note);
        else
        {
            var lines = Output(output ?? Array.Empty<string>());
            if (lines.Count == 0) sb.Append(", keine Ausgabe");
            else sb.Append(':').Append(Environment.NewLine).Append(string.Join(Environment.NewLine, lines.Select(z => "| " + z)));
        }
        Write("Prozess", sb.ToString());
    }

    private static string Pid(Process process)
    {
        try { return process.Id.ToString(); }
        catch (InvalidOperationException) { return "?"; }
    }

    /// <summary>Splits an output into lines - for those who read it in one piece.</summary>
    public static IEnumerable<string> Lines(string? output)
        => (output ?? "").Replace("\r\n", "\n").Split('\n');

    /// <summary>
    /// The output in a readable form: of a line with carriage returns (the
    /// progress bars of winget) only the last state remains, spinners and empty
    /// lines are dropped. With more than 200 lines the first 40 and the last 160
    /// remain.
    /// </summary>
    internal static IReadOnlyList<string> Output(IEnumerable<string> raw)
    {
        var lines = new List<string>();
        foreach (var line in raw)
        {
            var last = line.Split('\r').Select(s => s.TrimEnd()).LastOrDefault(s => s.Trim().Length > 0) ?? "";
            if (last.Trim().Length == 0 || last.Trim() is "-" or "\\" or "|" or "/") continue;
            lines.Add(last.Length > 500 ? last[..500] + " ..." : last);
        }
        if (lines.Count <= 200) return lines;
        return lines.Take(40)
                    .Append($"... {lines.Count - 200} Zeilen ausgelassen ...")
                    .Concat(lines.Skip(lines.Count - 160))
                    .ToList();
    }

    // ================================================================ Network

    /// <summary>
    /// The handler for an HttpClient: with the debug log one that writes down
    /// every request, without it the same one as "new HttpClient()" uses.
    /// </summary>
    public static HttpMessageHandler Handler(HttpMessageHandler? inner = null)
    {
        inner ??= new HttpClientHandler();
        return _writer is null ? inner : new Recorder(inner);
    }

    /// <summary>Writes down every request: address, answer, size, duration, redirect.</summary>
    private sealed class Recorder(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var clock = Stopwatch.StartNew();
            var address = request.RequestUri?.ToString() ?? "?";
            Write("Netz", $"{request.Method} {address}");
            try
            {
                var answer = await base.SendAsync(request, ct);
                // The address last: what Mask replaces runs to the end of the value.
                var sb = new StringBuilder($"{(int)answer.StatusCode} {answer.ReasonPhrase}");
                if (answer.Content.Headers.ContentLength is { } length) sb.Append($", {length:N0} Bytes");
                if (answer.Content.Headers.ContentType is { } type) sb.Append($", {type.MediaType}");
                sb.Append($" nach {Duration(clock.Elapsed)}: {request.Method} {address}");
                if (answer.RequestMessage?.RequestUri is { } target && target.ToString() != address)
                    sb.Append($"{Environment.NewLine}umgeleitet nach {target}");
                if (answer.Headers.Location is { } next) sb.Append($"{Environment.NewLine}Location: {next}");
                Write("Netz", sb.ToString());
                return answer;
            }
            catch (Exception ex)
            {
                Write("Netz", $"{ex.GetType().Name} ({ex.Message}) nach {Duration(clock.Elapsed)}: {request.Method} {address}");
                throw;
            }
        }
    }

    // ================================================================ Masking

    // Only with "=", not with ":" - otherwise "Signaturpruefung: gueltig"
    // would turn into "Signaturpruefung: ***". "credential": downloads from
    // GitHub carry X-Amz-Credential and X-Amz-Signature in the address.
    private static readonly Regex Secret = new(
        @"(?<name>(?<![\w.-])[\w.-]*(?:key|token|passw\w*|pwd|kennwort|secret|sig|signature|credential\w*|auth\w*|session\w*))=(?<value>""[^""]*""|[^\s&""]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Replaces the values of key=, token=, password=, sig= and the like with
    /// ***. What is called that does not belong in a file that travels by mail.
    /// </summary>
    public static string Mask(string text)
        => !text.Contains('=') ? text : Secret.Replace(text, m => m.Groups["name"].Value + "=***");
}
