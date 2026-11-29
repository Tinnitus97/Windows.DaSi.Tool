using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace WindowsDaSiTool.Services;

/// <summary>
/// Summarizes robocopy's error messages for one folder - meant for AppData.
///
/// Locked and vanished files are normal there: Discord, Teams, browsers and
/// the like write to their folders all the time. robocopy reports EVERY
/// such file with three lines:
///
///   2026/11/10 20:15:31 ERROR 2 (0x00000002) Copying File C:\...\012884.log
///   The system cannot find the file specified.
///   ERROR: RETRY LIMIT EXCEEDED.
///
/// The last line appears with /R:0 as well - it then only means: the one
/// attempt failed. With thousands of files, the log drowned in these
/// blocks. Instead, they are swallowed and counted here; at the end the log
/// gets one line per error kind and a file next to the backup gets the full
/// list. Messages about files OUTSIDE the folder stay in the log unchanged.
///
/// No dependencies, so the detection can be tested.
/// </summary>
public sealed class RobocopySkips
{
    /// <summary>Name of the list placed next to the backup.</summary>
    public const string ListFileName = "AppData-nicht-gesichert.txt";

    /// <summary>Name of the list after a restore - also next to the backup.</summary>
    public const string RestoreListFileName = "AppData-nicht-wiederhergestellt.txt";

    /// <summary>At most this many paths are kept; the count is always right.</summary>
    public const int MaxPaths = 100_000;

    /// <summary>
    /// Error kinds that come with AppData: deleted or renamed during the backup
    /// (2, 3), locked by a running program (32, 33) or mapped into its memory
    /// (1224 - "a file with a user-mapped section open", e.g. the executable or
    /// database of a running program), not readable by the system - e.g. the
    /// app aliases in "WindowsApps" (1920). Everything else - access denied,
    /// disk full - stays an error.
    /// </summary>
    public static readonly IReadOnlySet<int> Expected = new HashSet<int> { 2, 3, 32, 33, 1224, 1920 };

    // Header line of an error, built the same way in every language:
    // "<date> <time> <ERROR|FEHLER|...> <number> (0x<number in hex>) <operation> <path>".
    // Recognized by the number followed by the same number in hex - not by the word.
    private static readonly Regex Header =
        new(@"\s(\d{1,10}) \(0x([0-9A-Fa-f]{8})\)\s+(.*)$", RegexOptions.CultureInvariant);

    // The path at the end of the header line. robocopy writes Windows paths
    // (drive or UNC); "/..." only so it works the same in the test environment.
    private static readonly Regex PathAtEnd =
        new(@"(?:[A-Za-z]:\\|\\\\|/).*$", RegexOptions.CultureInvariant);

    // "ERROR: RETRY LIMIT EXCEEDED." or
    // "FEHLER: Die maximale Anzahl von Wiederholungsversuchen wurde ueberschritten."
    private static readonly Regex FinalLine =
        new(@"^\s*(?:ERROR|FEHLER)\s*:", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    // With /R:1 and more, robocopy announces the next attempt instead of the
    // final line: "Waiting 1 seconds... Retrying..." - in every language with
    // the wait time as a number and an ellipsis. Then either a new block for
    // the same file follows - or the file is copied on the second attempt.
    private static readonly Regex Retry =
        new(@"\d.*\.\.\.\s*$", RegexOptions.CultureInvariant);

    /// <summary>A message whose reason or final line is still pending.</summary>
    private sealed class Pending
    {
        /// <summary>The file is inside the folder - the message's lines are swallowed.</summary>
        public bool Inside;
        public int Code;
        /// <summary>Counted for the first time with this message (otherwise null).</summary>
        public string? CountedNow;
        public bool HasReason;
    }

    /// <summary>At most this many messages are kept open at the same time.</summary>
    private const int MaxPending = 64;

    private readonly string _rootDisplay;
    private readonly string _root;
    private readonly bool _restore;
    private readonly Dictionary<int, int> _count = new();
    private readonly Dictionary<int, string> _reason = new();
    private readonly List<(int Code, string Path)> _paths = new();
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    // Messages in the order of their header lines. With /MT:32, 32 threads
    // copy at once, and their messages can interleave: header A, header B,
    // reason A, reason B ... So reason and final lines are assigned to the
    // oldest message still waiting for one.
    private readonly List<Pending> _pending = new();

    /// <param name="root">The folder whose messages are summarized, e.g. "C:\Users\Max\AppData".</param>
    /// <param name="isRestore">
    /// true when restoring into the profile. robocopy names the path in the
    /// SOURCE then as well - so <paramref name="root"/> is the AppData folder in
    /// the backup. What is locked in that case is the file at the target: a
    /// running program holds it open, and the existing version stays there.
    /// </param>
    public RobocopySkips(string root, bool isRestore = false)
    {
        _rootDisplay = root;
        _root = Normal(root);
        _restore = isRestore;
    }

    /// <summary>true when restoring into the profile.</summary>
    public bool IsRestore => _restore;

    /// <summary>Skipped files in the folder.</summary>
    public int Count { get; private set; }

    /// <summary>Error messages about files outside the folder (they stay in the log).</summary>
    public int OtherErrors { get; private set; }

    public IReadOnlyDictionary<int, int> CountByCode => _count;
    public IReadOnlyDictionary<int, string> ReasonByCode => _reason;
    public IReadOnlyList<(int Code, string Path)> Paths => _paths;

    /// <summary>true if every skipped file was only locked or gone.</summary>
    public bool AllExpected => _count.Keys.All(Expected.Contains);

    /// <summary>
    /// Takes one output line of robocopy. true means: it belongs to a message
    /// about a file inside the folder and does NOT go to the log. Expects the
    /// lines in the order robocopy writes them.
    /// </summary>
    public bool Swallow(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return false;

        if (TryParseHeader(line, out var code, out var path))
        {
            var message = new Pending { Inside = path is not null && IsUnder(path, _root), Code = code };
            if (message.Inside)
            {
                // Each file only once - even if robocopy reports it several times.
                if (_seen.Add(path!))
                {
                    Count++;
                    _count[code] = _count.TryGetValue(code, out var n) ? n + 1 : 1;
                    if (_paths.Count < MaxPaths) _paths.Add((code, path!));
                    message.CountedNow = path;
                }
            }
            else
            {
                OtherErrors++;
            }
            _pending.Add(message);
            if (_pending.Count > MaxPending) _pending.RemoveAt(0);
            return message.Inside;
        }

        if (_pending.Count == 0) return false;

        // File lines of other copy threads (/MT) are indented and can slip in
        // between - they do not belong to the message.
        if (line[0] == ' ' || line[0] == '\t') return false;

        // The separator line before the summary: nothing more is added after it.
        if (line.StartsWith("---", StringComparison.Ordinal))
        {
            _pending.Clear();
            return false;
        }

        bool finalLine = FinalLine.IsMatch(line);
        if (finalLine || Retry.IsMatch(line))
        {
            var finished = _pending.FirstOrDefault(o => o.HasReason) ?? _pending[0];
            _pending.Remove(finished);
            // With /R:1 and more: not given up yet - undo the count. If the next
            // attempt fails as well, a new message follows; if it succeeds, the file
            // was copied and does not belong in the list.
            if (!finalLine && finished.Inside) Undo(finished);
            return finished.Inside;
        }

        var withoutReason = _pending.FirstOrDefault(o => !o.HasReason);
        if (withoutReason is null)
        {
            // Something else came instead of the final line - it no longer belongs to
            // the message.
            _pending.Clear();
            return false;
        }
        withoutReason.HasReason = true;
        if (withoutReason.Inside && !_reason.ContainsKey(withoutReason.Code)) _reason[withoutReason.Code] = line.Trim();
        return withoutReason.Inside;
    }

    private void Undo(Pending message)
    {
        if (message.CountedNow is null) return;
        _seen.Remove(message.CountedNow);
        Count--;
        if (_count.TryGetValue(message.Code, out var n))
        {
            if (n <= 1) _count.Remove(message.Code); else _count[message.Code] = n - 1;
        }
        for (int i = _paths.Count - 1; i >= 0; i--)
        {
            if (string.Equals(_paths[i].Path, message.CountedNow, StringComparison.OrdinalIgnoreCase)) { _paths.RemoveAt(i); break; }
        }
    }

    /// <summary>Recognizes the header line of a robocopy error message.</summary>
    public static bool TryParseHeader(string line, out int code, out string? path)
    {
        code = 0;
        path = null;
        if (string.IsNullOrEmpty(line) || line[0] == ' ' || line[0] == '\t') return false;
        var m = Header.Match(line);
        if (!m.Success) return false;
        if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out code)) return false;
        if (!int.TryParse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex) || hex != code)
            return false;
        var p = PathAtEnd.Match(m.Groups[3].Value);
        if (p.Success) path = p.Value.Trim();
        return true;
    }

    /// <summary>
    /// Short version for the log: one line per error kind, most frequent first.
    /// </summary>
    /// <param name="what">What the folder is called in the text, e.g. "AppData".</param>
    /// <param name="listPath">Where the full list is (or null).</param>
    /// <param name="tr">Translation (German, English) - Loc.Tr in the program.</param>
    public string Summary(string what, string? listPath, Func<string, string, string> tr)
    {
        var sb = new StringBuilder();
        if (_restore)
        {
            sb.Append(tr($"[WARNUNG] {what}: {FormatCount(Count, tr)} Dateien nicht zurückgeschrieben",
                         $"[WARNING] {what}: {FormatCount(Count, tr)} files not restored"));
            sb.Append(AllExpected
                ? tr(" - im Profil von laufenden Programmen gesperrt; dort bleibt die vorhandene Fassung stehen. "
                     + "Meist sind es Zwischenspeicher, die sich von selbst neu anlegen.",
                     " - locked in the profile by running programs; the existing version stays in place. "
                     + "Mostly these are caches that are recreated automatically.")
                : ":");
        }
        else
        {
            sb.Append(tr($"[WARNUNG] {what}: {FormatCount(Count, tr)} Dateien nicht gesichert",
                         $"[WARNING] {what}: {FormatCount(Count, tr)} files not backed up"));
            sb.Append(AllExpected
                ? tr(" - von laufenden Programmen gesperrt oder während der Sicherung gelöscht. Bei AppData ist das normal.",
                     " - locked by running programs or deleted during the backup. This is normal for AppData.")
                : ":");
        }
        foreach (var (code, n) in _count.OrderByDescending(x => x.Value).ThenBy(x => x.Key))
        {
            sb.Append('\n').Append("    ").Append(FormatCount(n, tr).PadLeft(7)).Append(" × ")
              .Append(tr("Fehler", "error")).Append(' ').Append(code.ToString(CultureInfo.InvariantCulture));
            if (_reason.TryGetValue(code, out var g)) sb.Append(": ").Append(g);
        }
        if (listPath is not null)
            sb.Append('\n').Append(tr($"    Vollständige Liste: {listPath}", $"    Full list: {listPath}"));
        return sb.ToString();
    }

    /// <summary>Content of the list next to the backup: all paths, by error kind.</summary>
    public string ListText(string what, DateTime when, Func<string, string, string> tr)
    {
        var sb = new StringBuilder();
        if (_restore)
        {
            sb.AppendLine(tr($"Windows DaSi Tool - {what}: Dateien, die nicht zurückgeschrieben werden konnten",
                             $"Windows DaSi Tool - {what}: files that could not be restored"));
            sb.AppendLine(tr($"Wiederherstellung vom {when.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)}, Quelle: {_rootDisplay}",
                             $"Restore of {when.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}, source: {_rootDisplay}"));
            sb.AppendLine();
            sb.AppendLine(tr("Fehler 32/33: Die Datei im Profil war von einem laufenden Programm gesperrt - dort",
                             "Error 32/33: the file in the profile was locked by a running program - the existing"));
            sb.AppendLine(tr("steht weiter die vorhandene Fassung. Fehler 2/3: Die Datei verschwand während des",
                             "version stays in place. Error 2/3: the file vanished while copying. Mostly these"));
            sb.AppendLine(tr("Kopierens. Meist sind es Zwischenspeicher. Wer diese Dateien braucht, schließt die",
                             "are caches. If you need these files, close the programs (including those in the"));
            sb.AppendLine(tr("Programme (auch die im Infobereich) und stellt AppData erneut wieder her.",
                             "notification area) and restore AppData again."));
        }
        else
        {
            sb.AppendLine(tr($"Windows DaSi Tool - {what}: Dateien, die nicht gesichert werden konnten",
                             $"Windows DaSi Tool - {what}: files that could not be backed up"));
            sb.AppendLine(tr($"Sicherung vom {when.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)}, Quelle: {_rootDisplay}",
                             $"Backup of {when.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}, source: {_rootDisplay}"));
            sb.AppendLine();
            sb.AppendLine(tr("Fehler 32/33: von einem laufenden Programm gesperrt. Fehler 2/3: während der Sicherung",
                             "Error 32/33: locked by a running program. Error 2/3: deleted or renamed during the"));
            sb.AppendLine(tr("gelöscht oder umbenannt. Programme wie Discord, Teams oder Browser schreiben ständig",
                             "backup. Programs such as Discord, Teams or browsers write to AppData all the time -"));
            sb.AppendLine(tr("in AppData - wer diese Dateien braucht, schließt die Programme und sichert erneut.",
                             "if you need these files, close the programs and back up again."));
        }

        foreach (var group in _paths.GroupBy(p => p.Code).OrderByDescending(g => _count[g.Key]).ThenBy(g => g.Key))
        {
            sb.AppendLine();
            sb.Append(tr("Fehler ", "Error ")).Append(group.Key.ToString(CultureInfo.InvariantCulture));
            if (_reason.TryGetValue(group.Key, out var g)) sb.Append(" - ").Append(g);
            sb.AppendLine(tr($" ({FormatCount(_count[group.Key], tr)} Dateien)", $" ({FormatCount(_count[group.Key], tr)} files)"));
            foreach (var (_, path) in group) sb.Append("  ").AppendLine(path);
        }
        if (Count > _paths.Count)
        {
            sb.AppendLine();
            sb.AppendLine(tr($"... und {FormatCount(Count - _paths.Count, tr)} weitere (nicht aufgeführt).",
                             $"... and {FormatCount(Count - _paths.Count, tr)} more (not listed)."));
        }
        return sb.ToString();
    }

    /// <summary>"1.234" or "1,234" - without the system's culture data.</summary>
    private static string FormatCount(int n, Func<string, string, string> tr)
    {
        var nf = (NumberFormatInfo)NumberFormatInfo.InvariantInfo.Clone();
        nf.NumberGroupSeparator = tr(".", ",");
        return n.ToString("N0", nf);
    }

    private static string Normal(string p) => (p ?? "").Replace('/', '\\').TrimEnd('\\');

    /// <summary>Is the path inside the folder? "AppDataAlt" is not inside "AppData".</summary>
    private static bool IsUnder(string path, string root)
    {
        if (root.Length == 0) return false;
        var p = Normal(path);
        return p.Equals(root, StringComparison.OrdinalIgnoreCase)
               || p.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
    }
}
