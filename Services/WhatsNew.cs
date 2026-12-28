using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace WindowsDaSiTool.Services;

/// <summary>A piece of text with one formatting.</summary>
public sealed record TextRun(string Text, bool Bold, bool Code, bool Italic = false);

/// <summary>One line of the notes: a sub-heading or a bullet point.</summary>
public sealed record NotesLine(bool IsHeading, IReadOnlyList<TextRun> Runs, bool Indented = false);

/// <summary>Everything that is new in one version.</summary>
public sealed record VersionNotes(string Version, string Date, IReadOnlyList<NotesLine> Lines);

/// <summary>
/// "What's new in version ..." - once, at the first start after an update.
///
/// THE TEXT is CHANGELOG.md from the repository, embedded in the EXE. There is
/// no second file someone would have to keep up to date. What only concerns
/// building the program goes under "### Intern" (or "### Dokumentation") and
/// is not shown.
///
/// HOW AN UPDATE IS RECOGNISED. The OLD version starts the swap. Before that it
/// leaves its own number in the update's working folder (temp folder). The new
/// version finds it at its first start.
///
/// Versions up to 1.3.5 do not do that yet. Their update leaves a sign anyway:
/// the working folder was written to seconds ago (see the caller).
///
/// WHY IT DOES NOT COME BACK: the marker is used up BEFORE anything is shown.
/// If it cannot be used up, nothing is shown. And it lives on the PC, not next
/// to the program: on any other PC there is none.
///
/// Taken over from the COMPULAN Skript-Launcher.
/// </summary>
public static class WhatsNew
{
    /// <summary>Name of the embedded resource.</summary>
    public const string Resource = "CHANGELOG.md";

    /// <summary>
    /// The same in English - for the user interface in English. It starts with
    /// the version that brought the window; it never shows anything older.
    /// </summary>
    public const string EnglishResource = "CHANGELOG.en.md";

    /// <summary>Changelog sections that are not shown.</summary>
    private static readonly string[] Hidden = { "Intern", "Internal", "Dokumentation", "Documentation" };

    private const string PreviousFile = "previous.txt";

    /// <summary>
    /// How old the sign of an update without marker may be at most. An ancient
    /// leftover of a failed download is no update.
    /// </summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Which version was presented last - for the detection without marker.
    /// Next to the working folder, not in it.
    /// </summary>
    public static string ShownFile => Path.Combine(Path.GetTempPath(), "WindowsDaSiTool-WhatsNew.txt");

    // ------------------------------------------------------------ Detecting

    /// <summary>Before the update: which version is running now.</summary>
    public static void RememberPrevious(string version, string? folder = null)
    {
        try
        {
            folder ??= UpdateService.WorkFolder;
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, PreviousFile), version);
        }
        catch { /* then without notes - the update matters more */ }
    }

    /// <summary>
    /// true exactly once after an update. <paramref name="previous"/> is the
    /// version before, or null if the old one did not leave it.
    /// <paramref name="withoutMarker"/> recognises the update of a version that
    /// writes no marker yet (null: not at all).
    /// </summary>
    public static bool JustUpdated(string current, out string? previous, Func<bool>? withoutMarker = null,
                                   string? folder = null, string? shown = null)
    {
        previous = null;
        try
        {
            folder ??= UpdateService.WorkFolder;
            shown ??= ShownFile;

            var marker = Path.Combine(folder, PreviousFile);
            if (File.Exists(marker))
            {
                var old = File.ReadAllText(marker).Trim();
                File.Delete(marker);

                // The same number: the update was cancelled or failed, the old
                // version is still running.
                if (!IsNewer(current, old)) return false;

                Note(shown, current);
                previous = old;
                return true;
            }

            if (withoutMarker is null) return false;
            if (File.Exists(shown) && File.ReadAllText(shown).Trim() == current) return false;
            if (!withoutMarker()) return false;

            Note(shown, current);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Does the folder exist and was it written to minutes ago?</summary>
    public static bool FreshFolder(string folder)
        => Directory.Exists(folder) && DateTime.UtcNow - Directory.GetLastWriteTimeUtc(folder) <= Fresh;

    /// <summary>
    /// For <c>withoutMarker</c>: did a version up to 1.3.5 swap itself out
    /// minutes ago? It leaves no marker, but a trace in its working folder:
    /// the swap script always writes the failure note next to itself, and
    /// after a successful move only the note is left - the new EXE has been
    /// moved away, and the script has deleted itself. A failed swap leaves
    /// script and EXE behind; a download that failed (wrong checksum) writes
    /// no note at all. A fresh folder alone is therefore not enough.
    /// </summary>
    public static bool SwappedWithoutMarker(string folder)
        => FreshFolder(folder)
           && File.Exists(Path.Combine(folder, UpdateService.FailureNoteFileName))
           && !File.Exists(Path.Combine(folder, UpdateService.SwapScriptName))
           && !File.Exists(Path.Combine(folder, UpdateService.DownloadName));

    private static void Note(string file, string version)
    {
        try { File.WriteAllText(file, version); } catch { /* the marker is used up already */ }
    }

    /// <summary>"1.2.0+abc", "v1.2.0" and "1.2.0-beta.1" -> "1.2.0".</summary>
    public static string NumberPart(string version)
    {
        var text = version.Trim().TrimStart('v', 'V');
        var end = 0;
        while (end < text.Length && (char.IsAsciiDigit(text[end]) || text[end] == '.')) end++;
        return text[..end].TrimEnd('.');
    }

    /// <summary>true if <paramref name="a"/> is a higher number than <paramref name="b"/>.</summary>
    public static bool IsNewer(string? a, string? b)
        => a is not null && b is not null
           && Version.TryParse(NumberPart(a), out var va)
           && Version.TryParse(NumberPart(b), out var vb)
           && va > vb;

    // ------------------------------------------------------------ Reading

    /// <summary>
    /// What is new since <paramref name="previous"/>, newest first - in the
    /// language of the user interface. Without a known previous version only
    /// the notes of the current one.
    /// </summary>
    public static IReadOnlyList<VersionNotes> Since(string? previous, string current)
        => Since(previous, current, Localizer.I.Lang == AppLang.En);

    /// <summary>
    /// As above, with the language given. The versions are picked from the
    /// German changelog. In English each of them comes from CHANGELOG.en.md
    /// where it is there; older ones only exist in German and appear that way.
    /// </summary>
    public static IReadOnlyList<VersionNotes> Since(string? previous, string current, bool english)
    {
        try
        {
            var german = Select(Parse(Text(Resource)), previous, current);
            return english ? Translated(german, Parse(Text(EnglishResource))) : german;
        }
        catch
        {
            return Array.Empty<VersionNotes>();
        }
    }

    /// <summary>
    /// Each version in English that <paramref name="english"/> has with visible
    /// points; the others stay German.
    /// </summary>
    public static IReadOnlyList<VersionNotes> Translated(IReadOnlyList<VersionNotes> german, IEnumerable<VersionNotes> english)
    {
        var en = new Dictionary<string, VersionNotes>();
        foreach (var v in english)
            if (v.Lines.Count > 0) en.TryAdd(v.Version, v);
        return german.Select(v => en.TryGetValue(v.Version, out var e) ? e : v).ToList();
    }

    /// <summary>The text of an embedded file - empty if it is missing.</summary>
    private static string Text(string resource)
    {
        using var stream = typeof(WhatsNew).Assembly.GetManifestResourceStream(resource);
        if (stream is null) return "";
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static IReadOnlyList<VersionNotes> Select(IEnumerable<VersionNotes> all, string? previous, string current)
    {
        var now = NumberPart(current);
        return all.Where(v => v.Lines.Count > 0
                           && (string.IsNullOrWhiteSpace(previous)
                               ? v.Version == now
                               : IsNewer(v.Version, previous) && !IsNewer(v.Version, now)))
                  .ToList();
    }

    /// <summary>
    /// Reads the changelog. Understood is exactly what occurs in it:
    /// "## [1.2.3] - date", "### Section", "- point" with indented continuation
    /// lines and "  - sub-points", plus bold, italic, `code` and links.
    /// Pre-releases ("## [1.3.5-beta.4]") are skipped - their points are
    /// repeated under the final version.
    /// </summary>
    public static IReadOnlyList<VersionNotes> Parse(string markdown)
    {
        var versions = new List<VersionNotes>();
        List<NotesLine>? lines = null;   // null = no version, e.g. "[Unveröffentlicht]"
        string? section = null;          // taken over only with its first point
        var hidden = false;
        StringBuilder? point = null;
        var subPoint = false;

        void PointDone()
        {
            if (point is null) return;
            if (section is not null)
            {
                lines!.Add(new NotesLine(true, new[] { new TextRun(section, true, false) }));
                section = null;
            }
            lines!.Add(new NotesLine(false, Split(point.ToString()), subPoint));
            point = null;
        }

        foreach (var raw in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();

            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                PointDone();
                (lines, section, hidden) = (null, null, false);

                var open = line.IndexOf('[');
                var close = line.IndexOf(']');
                if (open < 0 || close < open) continue;
                var number = line[(open + 1)..close];
                if (NumberPart(number) != number || number.Length == 0) continue;

                lines = new List<NotesLine>();
                versions.Add(new VersionNotes(number, line[(close + 1)..].Trim(' ', '-', '–', '—'), lines));
            }
            else if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                PointDone();
                section = line[4..].Trim();
                hidden = Array.Exists(Hidden, h => string.Equals(h, section, StringComparison.OrdinalIgnoreCase));
            }
            else if (lines is null || hidden)
            {
                // head of the file, unreleased, internal
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                PointDone();
                point = new StringBuilder(line[2..].Trim());
                subPoint = false;
            }
            else if (point is not null && line.StartsWith("  ", StringComparison.Ordinal)
                     && line.TrimStart().StartsWith("- ", StringComparison.Ordinal))
            {
                PointDone();
                point = new StringBuilder(line.TrimStart()[2..].Trim());
                subPoint = true;
            }
            else if (point is not null && line.StartsWith("  ", StringComparison.Ordinal) && line.Trim().Length > 0)
            {
                point.Append(' ').Append(line.Trim());
            }
            else
            {
                PointDone();
            }
        }

        PointDone();
        return versions;
    }

    private static List<TextRun> Split(string text)
    {
        var runs = new List<TextRun>();
        var part = new StringBuilder();
        var bold = false;
        var italic = false;
        var code = false;

        void Done()
        {
            if (part.Length > 0) runs.Add(new TextRun(part.ToString(), bold, code, italic));
            part.Clear();
        }

        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '`')
            {
                Done();
                code = !code;
            }
            else if (!code && text[i] == '*' && i + 1 < text.Length && text[i + 1] == '*')
            {
                Done();
                bold = !bold;
                i++;
            }
            else if (!code && text[i] == '*')
            {
                // A single star is formatting only when it sticks to a word:
                // "*so*" yes, "5 * 3" no.
                var opens = !italic && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]);
                var closes = italic && i > 0 && !char.IsWhiteSpace(text[i - 1]);
                if (opens || closes)
                {
                    Done();
                    italic = !italic;
                }
                else
                {
                    part.Append('*');
                }
            }
            else if (!code && text[i] == '[' && text.IndexOf("](", i, StringComparison.Ordinal) is var middle and > 0
                     && text.IndexOf(')', middle) is var end and > 0)
            {
                part.Append(text, i + 1, middle - i - 1);   // of a link only the caption
                i = end;
            }
            else
            {
                part.Append(text[i]);
            }
        }

        Done();
        return runs;
    }
}
