using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WindowsDaSiTool.Services;

/// <summary>
/// Reads what PrintBrm says after a restore: which printers, drivers and
/// ports were in the backup and which of them it could not restore, with
/// the reason.
///
/// Why: PrintBrm exits with 0 even when single objects fail. The tool used
/// to report the whole restore as "failed" then and quoted the first error
/// line - including the progress bar ("****** 9% ******") and cut off after
/// two errors. In reality 8 of 12 printers had come back.
///
/// The output (German Windows, the English one is built the same way):
/// <code>
/// DRUCKERWARTESCHLANGEN          &lt;- listing: everything in the backup
/// Fax
/// Buero
/// DRUCKERTREIBER
/// Fax Driver, Windows x64, None
/// ...
/// ************ 9% ************     Fehler beim Wiederherstellen von ... Fehler 0x80070bb8
/// ...
/// Fehler beim Installieren folgender Objekte:
///
/// DRUCKERWARTESCHLANGEN          &lt;- summary: only what failed
/// Fax&lt;TAB&gt;Fehler 0x80070705
/// Der Druckertreiber ist unbekannt.
/// </code>
/// Only the structure is evaluated - capitalised headings, the tab and the
/// error code - not the wording, so it works in every language.
/// </summary>
public static class PrintBrmReport
{
    /// <summary>What kind of object a section lists.</summary>
    public enum Kind { Printer, Driver, Port, Processor, Other }

    /// <summary>One section of the listing: everything of one kind in the backup.</summary>
    public sealed record Section(string Heading, Kind Kind, IReadOnlyList<string> Items);

    /// <summary>One object PrintBrm could not restore.</summary>
    public sealed record Failure(string Heading, Kind Kind, string Name, string Code, string Reason);

    public sealed record Result(IReadOnlyList<Section> Listed, IReadOnlyList<Failure> Failed);

    // "************ 9% ************" in front of a status line.
    private static readonly Regex Progress = new(@"^\s*\*+\s*\d+\s*%\s*\*+\s*", RegexOptions.Compiled);
    // A summary entry: name, TAB, "Fehler 0x80070705" / "Error 0x80070705".
    private static readonly Regex Entry = new(@"^(?<name>[^\t]+)\t+.*?\b(?<code>0x8[0-9A-Fa-f]{7})\b", RegexOptions.Compiled);
    private static readonly Regex HexCode = new(@"\b0x8[0-9A-Fa-f]{7}\b", RegexOptions.Compiled);

    /// <summary>The output without progress bars and without the long runs of blanks in front of each status line.</summary>
    public static string Clean(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return "";
        var lines = new List<string>();
        foreach (var raw in output.Replace("\r", "").Split('\n'))
        {
            var line = Progress.Replace(raw, "").Trim();
            if (line.Length == 0 && (lines.Count == 0 || lines[^1].Length == 0)) continue;
            lines.Add(line);
        }
        return string.Join("\n", lines).Trim();
    }

    /// <summary>
    /// A heading of PrintBrm: only capital letters (and blanks) and a word
    /// that names a kind, such as "DRUCKERTREIBER" or "PRINTER DRIVERS".
    /// "DRUCKERTREIBER WERDEN WIEDERHERGESTELLT..." is a status line, and a
    /// printer called "EMPFANG" is a name - neither is a heading.
    /// </summary>
    internal static bool IsHeading(string line)
        => line.Length >= 4 && line.All(c => char.IsUpper(c) || c == ' ' || c == '-') && KindOf(line) != Kind.Other;

    internal static Kind KindOf(string heading)
    {
        var h = heading.ToUpperInvariant();
        if (h.Contains("TREIBER") || h.Contains("DRIVER")) return Kind.Driver;
        if (h.Contains("PROZESSOR") || h.Contains("PROCESSOR")) return Kind.Processor;
        if (h.Contains("PORT") || h.Contains("ANSCHL")) return Kind.Port;
        if (h.Contains("WARTESCHLANG") || h.Contains("QUEUE")) return Kind.Printer;
        return Kind.Other;
    }

    public static Result Parse(string? output)
    {
        var lines = Clean(output).Split('\n');
        var firstEntry = Array.FindIndex(lines, l => Entry.IsMatch(l));

        // The listing: every heading before the summary with its lines up to
        // the next empty line. The first time a heading appears counts.
        var listed = new List<Section>();
        var end = firstEntry < 0 ? lines.Length : firstEntry;
        for (int i = 0; i < end; i++)
        {
            if (!IsHeading(lines[i])) continue;
            var items = new List<string>();
            int j = i + 1;
            for (; j < end && lines[j].Length > 0 && !IsHeading(lines[j]); j++) items.Add(lines[j]);
            // Items of the listing are names - a status line with an error
            // code is no item (and a heading right before the summary has none).
            if (items.Count > 0 && !items.Any(HexCode.IsMatch)
                && !listed.Any(s => s.Heading.Equals(lines[i], StringComparison.Ordinal)))
                listed.Add(new Section(lines[i], KindOf(lines[i]), items));
            i = j - 1;
        }

        // The summary: entries with their heading and the explanation in the line after.
        var failed = new List<Failure>();
        if (firstEntry >= 0)
        {
            string heading = "";
            for (int i = firstEntry - 1; i >= 0; i--)
                if (IsHeading(lines[i])) { heading = lines[i]; break; }
            for (int i = firstEntry; i < lines.Length; i++)
            {
                if (IsHeading(lines[i])) { heading = lines[i]; continue; }
                var m = Entry.Match(lines[i]);
                if (!m.Success) continue;
                var reason = i + 1 < lines.Length && !Entry.IsMatch(lines[i + 1]) && !IsHeading(lines[i + 1]) ? lines[i + 1] : "";
                failed.Add(new Failure(heading, KindOf(heading), m.Groups["name"].Value.Trim(), m.Groups["code"].Value.ToLowerInvariant(), reason));
            }
        }
        return new Result(listed, failed);
    }

    /// <summary>
    /// The printer of the old "OneNote for Windows 10" app. It belongs to the
    /// app (discontinued by Microsoft) and cannot be carried over to another
    /// PC (0x80070709, invalid printer name) - not a failure of the restore.
    /// </summary>
    public static bool IsAppPrinter(Failure f)
        => f.Kind == Kind.Printer && Regex.IsMatch(f.Name, @"^OneNote (for|für) Windows 10$", RegexOptions.IgnoreCase);

    /// <summary>
    /// "Universal Print Class Driver, Windows x64, None" -> its name and its
    /// environment ("Windows x64", "Windows NT x86"). null if it is not built like that.
    /// </summary>
    public static (string Name, string Environment)? DriverIdentity(string name)
    {
        var parts = name.Split(", ");
        if (parts.Length < 3) return null;
        var driver = string.Join(", ", parts[..^2]).Trim();
        var environment = parts[^2].Trim();
        return driver.Length > 0 && environment.StartsWith("Windows", StringComparison.OrdinalIgnoreCase) ? (driver, environment) : null;
    }

    /// <summary>
    /// Is this printer driver installed on this PC? Under
    /// HKLM\SYSTEM\CurrentControlSet\Control\Print\Environments\&lt;environment&gt;\Drivers\Version-3 or -4,
    /// where the spooler keeps them. false outside Windows.
    /// </summary>
    public static bool DriverInstalled(string name, string environment)
    {
        if (!OperatingSystem.IsWindows() || name.Contains('\\') || environment.Contains('\\')) return false;
        try
        {
            using var drivers = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Control\Print\Environments\{environment}\Drivers");
            if (drivers is null) return false;
            foreach (var version in drivers.GetSubKeyNames())
            {
                using var driver = drivers.OpenSubKey(version + "\\" + name);
                if (driver is not null) return true;
            }
        }
        catch { /* no access - then it does not count as present */ }
        return false;
    }

    /// <summary>"Fax Driver, Windows x64, None" -> "Fax Driver, Windows x64" - the "None" says nothing.</summary>
    internal static string DisplayName(string name)
        => Regex.Replace(name, @",\s*None$", "", RegexOptions.IgnoreCase);

    internal static string KindName(Kind kind) => kind switch
    {
        Kind.Printer => Loc.Tr("Drucker", "printer"),
        Kind.Driver => Loc.Tr("Treiber", "driver"),
        Kind.Port => Loc.Tr("Anschluss", "port"),
        Kind.Processor => Loc.Tr("Druckprozessor", "print processor"),
        _ => Loc.Tr("Objekt", "object"),
    };

    /// <summary>"8 von 12 Druckern" / "alle 5 Anschlüsse" / "1 Treiber".</summary>
    internal static string Count(Kind kind, int restored, int total)
    {
        var (dative, plural, single, enPlural, enSingle) = kind switch
        {
            Kind.Printer => ("Druckern", "Drucker", "Drucker", "printers", "printer"),
            Kind.Driver => ("Treibern", "Treiber", "Treiber", "drivers", "driver"),
            Kind.Port => ("Anschlüssen", "Anschlüsse", "Anschluss", "ports", "port"),
            Kind.Processor => ("Druckprozessoren", "Druckprozessoren", "Druckprozessor", "print processors", "print processor"),
            _ => ("Objekten", "Objekte", "Objekt", "objects", "object"),
        };
        if (restored == total)
            return total == 1 ? Loc.Tr($"1 {single}", $"1 {enSingle}") : Loc.Tr($"alle {total} {plural}", $"all {total} {enPlural}");
        return Loc.Tr($"{restored} von {total} {(total == 1 ? single : dative)}", $"{restored} of {total} {(total == 1 ? enSingle : enPlural)}");
    }

    /// <summary>
    /// The log lines for a restore in which PrintBrm names single objects that
    /// failed. null if the output names none - then the caller judges as before.
    /// </summary>
    /// <param name="driverPresent">
    /// Is a driver (name, environment) on this PC already? Then it does not
    /// matter that PrintBrm could not bring it back. Seen 2026-12-30: the
    /// drivers of Windows itself ("Microsoft IPP Class Driver", "Universal Print
    /// Class Driver" ...) failed with 0x800b010a on another Windows build - and
    /// the restore said "[FEHLER]", although both printers worked.
    /// </param>
    public static IReadOnlyList<string>? Describe(Result r, Func<string, string, bool>? driverPresent = null)
    {
        if (r.Failed.Count == 0) return null;
        var lines = new List<string>();
        bool Present(Failure f) => f.Kind == Kind.Driver && driverPresent is not null
                                   && DriverIdentity(f.Name) is { } d && driverPresent(d.Name, d.Environment);
        var present = r.Failed.Where(Present).ToList();
        var real = r.Failed.Where(f => !IsAppPrinter(f) && !present.Contains(f)).ToList();
        var app = r.Failed.Where(IsAppPrinter).ToList();

        // Per kind of the listing: how many came back - a driver that is here
        // already counts as there.
        var counts = r.Listed
            .Where(s => s.Kind != Kind.Other)
            .Select(s => Count(s.Kind, s.Items.Count - r.Failed.Count(f => !present.Contains(f)
                                                                           && (f.Heading == s.Heading || s.Heading.EndsWith(" " + f.Heading, StringComparison.Ordinal))), s.Items.Count))
            .ToList();
        var balance = counts.Count > 0 ? ": " + string.Join(", ", counts) : "";

        if (real.Count == 0)
            lines.Add(Loc.Tr($"[ERFOLG] Drucker wiederhergestellt{balance}.", $"[SUCCESS] Printers restored{balance}."));
        else
        {
            lines.Add(Loc.Tr($"[FEHLER] Drucker nur teilweise wiederhergestellt{balance}. Nicht wiederhergestellt:",
                             $"[ERROR] Printers only partly restored{balance}. Not restored:"));
            foreach (var f in real.OrderBy(f => f.Kind))
                lines.Add($"    {KindName(f.Kind)} \"{DisplayName(f.Name)}\": {(f.Reason.Length > 0 ? f.Reason + " " : "")}({f.Code})");
        }

        // What helps - by error code.
        bool monitor = real.Any(f => f.Code == "0x80070bb8");
        bool driver = real.Any(f => f.Code == "0x80070705");
        if (monitor)
            lines.Add(Loc.Tr("[INFO] Abhilfe bei 0x80070bb8 (Druckmonitor unbekannt): Der Treiber gehört zu einem Programm mit eigenem Druckanschluss, "
                             + "z. B. einer Fax- oder Mail-Software. Dieses Programm zuerst installieren, dann \"Drucker\" noch einmal wiederherstellen"
                             + (driver ? " - die Drucker mit 0x80070705 hängen an diesen Treibern und kommen dann mit." : "."),
                             "[INFO] Remedy for 0x80070bb8 (print monitor unknown): the driver belongs to a program with its own printer port, "
                             + "e.g. fax or mail software. Install that program first, then restore \"Printers\" once more"
                             + (driver ? " - the printers with 0x80070705 depend on these drivers and come back with them." : ".")));
        else if (driver)
            lines.Add(Loc.Tr("[INFO] Abhilfe bei 0x80070705 (Druckertreiber unbekannt): Der Treiber des Druckers fehlt hier. Den Treiber installieren "
                             + "(z. B. vom Hersteller), dann \"Drucker\" noch einmal wiederherstellen.",
                             "[INFO] Remedy for 0x80070705 (printer driver unknown): the printer's driver is missing here. Install the driver "
                             + "(e.g. from the manufacturer), then restore \"Printers\" once more."));
        if (present.Count > 0)
        {
            var names = string.Join(", ", present.Select(f => DriverIdentity(f.Name)!.Value.Name).Distinct());
            var codes = string.Join(", ", present.Select(f => f.Code).Distinct());
            lines.Add(Loc.Tr($"[INFO] {(present.Count == 1 ? "1 Treiber ist" : $"{present.Count} Treiber sind")} auf diesem PC schon vorhanden, meist gehören sie zu Windows selbst - "
                             + $"dass PrintBrm {(present.Count == 1 ? "ihn" : "sie")} aus der Sicherung nicht noch einmal einspielen konnte ({codes}), schadet nicht: {names}.",
                             $"[INFO] {(present.Count == 1 ? "1 driver is" : $"{present.Count} drivers are")} already on this PC, mostly they belong to Windows itself - "
                             + $"that PrintBrm could not bring {(present.Count == 1 ? "it" : "them")} back from the backup ({codes}) does no harm: {names}."));
        }
        foreach (var f in app)
            lines.Add(Loc.Tr($"[INFO] \"{f.Name}\" gehört zur alten OneNote-App für Windows 10 und lässt sich nicht übertragen. "
                             + "Das aktuelle OneNote richtet seinen Drucker selbst ein.",
                             $"[INFO] \"{f.Name}\" belongs to the old OneNote app for Windows 10 and cannot be carried over. "
                             + "The current OneNote sets up its own printer."));
        return lines;
    }
}
