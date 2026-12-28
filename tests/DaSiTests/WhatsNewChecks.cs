using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WindowsDaSiTool.Services;

namespace DaSiTests;

/// <summary>"What's new" after an update: reading CHANGELOG.md and recognising the update.</summary>
internal static partial class Program
{
    /// <summary>
    /// "What's new" in English: CHANGELOG.en.md has the same number of points
    /// as CHANGELOG.md for every version it has, and from its oldest version
    /// on every one - the next one too.
    /// </summary>
    private static void WhatsNewBilingual()
    {
        Console.WriteLine("== What's new in German and English ==");
        string Plain(NotesLine l) => (l.IsHeading ? "#" : "") + (l.Indented ? "-" : "") + string.Concat(l.Runs.Select(r => r.Text));
        string File(string name)
        {
            using var s = typeof(WhatsNew).Assembly.GetManifestResourceStream(name);
            return s is null ? "" : new StreamReader(s).ReadToEnd();
        }
        // What is unreleased counts here as well - as version 999.0.0.
        static string WithNext(string text)
            => text.Replace("## [Unveröffentlicht]", "## [999.0.0]").Replace("## [Unreleased]", "## [999.0.0]");
        var de = WhatsNew.Parse(WithNext(File(WhatsNew.Resource)));
        var en = WhatsNew.Parse(WithNext(File(WhatsNew.EnglishResource)));
        string Count(VersionNotes e) => $"{e.Version}: {e.Lines.Count}/{de.FirstOrDefault(d => d.Version == e.Version)?.Lines.Count}";
        Check("CHANGELOG.en.md: every version is in German too, with the same number of points",
            en.Count > 0 && en.All(e => de.FirstOrDefault(d => d.Version == e.Version) is { } d && d.Lines.Count == e.Lines.Count),
            string.Join(", ", en.Select(Count)));
        var from = en.Count > 0 ? en[^1].Version : "999.0.0";
        var missing = de.Where(d => d.Lines.Count > 0 && !WhatsNew.IsNewer(from, d.Version) && en.All(e => e.Version != d.Version))
                        .Select(d => d.Version).ToList();
        Check($"CHANGELOG.en.md: from {from} on every version in English too, the next one as well", missing.Count == 0, string.Join(", ", missing));
        Check("CHANGELOG.en.md: no formatting is left as characters",
            !en.Any(v => v.Lines.Any(l => Plain(l).Contains("**") || Plain(l).Contains('`'))));

        var german = WhatsNew.Parse("## [1.5.0] - 2027-01-02\n\n### Neu\n\n- Zuerst\n\n## [1.4.0] - 2026-12-28\n\n### Neu\n\n- Alt\n");
        var english = WhatsNew.Parse("## [1.5.0] - 2027-01-02\n\n### Added\n\n- First\n\n### Internal\n\n- only for us\n\n### Documentation\n\n- nor this\n");
        string List(IEnumerable<VersionNotes> l) => string.Join("|", l.Select(v => v.Version + ":" + string.Join("/", v.Lines.Select(Plain))));
        var mixed = WhatsNew.Translated(german, english);
        Check("English: what exists in English in English - the rest German, Internal and Documentation missing",
            List(mixed) == "1.5.0:#Added/First|1.4.0:#Neu/Alt", List(mixed));

        // The version the program has now: in German from CHANGELOG.md, in
        // English from CHANGELOG.en.md - or German if it is missing there.
        var current = de.First(d => d.Version != "999.0.0" && d.Lines.Count > 0).Version;
        var expectedEn = en.FirstOrDefault(e => e.Version == current) ?? de.First(d => d.Version == current);
        string First(IReadOnlyList<VersionNotes> l) => l.Count == 1 ? Plain(l[0].Lines[0]) : "";
        Check("Since: the version in German and in English",
            First(WhatsNew.Since(null, current, english: false)) == Plain(de.First(d => d.Version == current).Lines[0])
            && First(WhatsNew.Since(null, current, english: true)) == Plain(expectedEn.Lines[0]),
            $"{current}: {First(WhatsNew.Since(null, current, english: false))} / {First(WhatsNew.Since(null, current, english: true))}");
        var language = Localizer.I.Lang;
        try
        {
            Localizer.I.Lang = AppLang.En;
            var setEnglish = First(WhatsNew.Since(null, current));
            Localizer.I.Lang = AppLang.De;
            var setGerman = First(WhatsNew.Since(null, current));
            Check("Since follows the language that is set",
                setEnglish == Plain(expectedEn.Lines[0]) && setGerman == Plain(de.First(d => d.Version == current).Lines[0]),
                setEnglish + " / " + setGerman);
        }
        finally { Localizer.I.Lang = language; }
    }

    private static void WhatsNewChecks()
    {
        Console.WriteLine("== What's new after an update ==");

        const string text = "# Changelog\n\nHead - does not count\n- neither\n\n## [Unveröffentlicht]\n\n### Neu\n\n- not there yet\n\n"
            + "## [1.5.0] - 2027-01-02\n\n> **Note:** a quote\n\n### Neu\n\n- **Bold with `Code`** and\n  a continuation line, see [here](https://x/y).\n"
            + "  - *Sub* point\n- Second, 5 * 3\n\n### Intern\n\n- only for us\n\n### Behoben\n\n- Bug\n\n"
            + "## [1.4.1-beta.1] - 2027-01-01\n\n### Neu\n\n- beta only\n\n## [1.4.1] - 2027-01-01\n\n### Intern\n\n- nothing for users\n\n"
            + "## [1.4.0] - 2026-12-28\n\n### Neu\n\n- Old\n";
        var all = WhatsNew.Parse(text.Replace("\n", "\r\n"));
        string Plain(NotesLine l) => (l.IsHeading ? "#" : "") + (l.Indented ? "-" : "") + string.Concat(l.Runs.Select(r => r.Text));
        Check("versions read, unreleased and betas not",
            string.Join(",", all.Select(v => v.Version)) == "1.5.0,1.4.1,1.4.0", string.Join(",", all.Select(v => v.Version)));
        Check("sections and points, continuation joined, sub-point, internal missing",
            string.Join("|", all[0].Lines.Select(Plain)) == "#Neu|Bold with Code and a continuation line, see here.|-Sub point|Second, 5 * 3|#Behoben|Bug",
            string.Join("|", all[0].Lines.Select(Plain)));
        Check("bold, code and italic are recognised",
            all[0].Lines[1].Runs[0] == new TextRun("Bold with ", true, false)
            && all[0].Lines[1].Runs[1] == new TextRun("Code", true, true)
            && all[0].Lines[2].Runs[0] == new TextRun("Sub", false, false, true));
        string Pick(string? from, string to) => string.Join(",", WhatsNew.Select(all, from, to).Select(v => v.Version));
        Check("without previous version only the current one", Pick(null, "1.4.0") == "1.4.0");
        Check("with previous version everything in between, purely internal not",
            Pick("1.3.5", "1.5.0") == "1.5.0,1.4.0" && Pick("1.4.0", "1.5.0") == "1.5.0");
        Check("a beta counts by its number", Pick("1.3.5", "1.4.0-beta.2") == "1.4.0" && WhatsNew.NumberPart("1.4.0-beta.2") == "1.4.0");

        // The real changelog: the newest version must have something to say.
        using (var stream = typeof(WhatsNew).Assembly.GetManifestResourceStream(WhatsNew.Resource)!)
        {
            var real = WhatsNew.Parse(new StreamReader(stream).ReadToEnd());
            Check("CHANGELOG.md: newest version has visible points",
                real.Count > 0 && real[0].Lines.Any(l => !l.IsHeading), real.FirstOrDefault()?.Version);
            Check("CHANGELOG.md: no formatting is left as characters",
                !real.Any(v => v.Lines.Any(l => Plain(l).Contains("**") || Plain(l).Contains('`'))));
        }
        WhatsNewBilingual();

        var dir = Path.Combine(Path.GetTempPath(), "DaSiTests-" + Guid.NewGuid().ToString("N"));
        var shown = Path.Combine(dir, "shown.txt");
        var work = Path.Combine(dir, "update");
        try
        {
            Directory.CreateDirectory(dir);
            Check("no update, nothing", !WhatsNew.JustUpdated("1.3.6", out _, () => WhatsNew.SwappedWithoutMarker(work), work, shown));

            // What a version up to 1.3.5 leaves behind - and what looks similar.
            var note = Path.Combine(work, UpdateService.FailureNoteFileName);
            var script = Path.Combine(work, UpdateService.SwapScriptName);
            var download = Path.Combine(work, UpdateService.DownloadName);
            Directory.CreateDirectory(work);
            Check("failed download (fresh, but empty folder): no update", !WhatsNew.SwappedWithoutMarker(work));
            File.WriteAllText(note, "x");
            File.WriteAllText(script, "x");
            File.WriteAllText(download, "x");
            Check("failed swap (script and EXE still there): no update", !WhatsNew.SwappedWithoutMarker(work));
            File.Delete(script);
            Check("EXE not moved away: no update", !WhatsNew.SwappedWithoutMarker(work));
            File.Delete(download);
            Check("only the note left: swapped", WhatsNew.SwappedWithoutMarker(work));

            // Update from a version that writes no marker yet (up to 1.3.5).
            Check("update from 1.3.5 is recognised",
                WhatsNew.JustUpdated("1.3.6", out var p1, () => WhatsNew.SwappedWithoutMarker(work), work, shown) && p1 is null);
            Check("not at the second start", !WhatsNew.JustUpdated("1.3.6", out _, () => WhatsNew.SwappedWithoutMarker(work), work, shown));

            WhatsNew.RememberPrevious("1.3.6", work);
            Check("cancelled update: the old version shows nothing", !WhatsNew.JustUpdated("1.3.6", out _, null, work, shown));
            WhatsNew.RememberPrevious("1.3.6", work);
            Check("next update names the previous version",
                WhatsNew.JustUpdated("1.4.0", out var p2, null, work, shown) && p2 == "1.3.6");
            Check("that too only once", !WhatsNew.JustUpdated("1.4.0", out _, null, work, shown)
                                        && !WhatsNew.JustUpdated("1.4.0", out _, () => WhatsNew.SwappedWithoutMarker(work), work, shown));

            Directory.SetLastWriteTimeUtc(work, DateTime.UtcNow.AddDays(-3));
            Check("an old leftover of an update is no update", !WhatsNew.FreshFolder(work) && !WhatsNew.SwappedWithoutMarker(work));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
