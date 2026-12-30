using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace WindowsDaSiTool.Services;

/// <summary>
/// What winget means by its return codes, and how to make its output
/// readable. No dependencies, so it can be tested.
///
/// winget's documentation (returnCodes.md) lists the values as HRESULT,
/// e.g. 0x8A150009; as a process exit code they arrive signed
/// (-1978335223).
/// </summary>
public static class WingetErrors
{
    public const int Ok = 0;

    /// <summary>0x8A150009: "Cannot write to index; it is a higher schema version".</summary>
    public const int IndexTooNew = unchecked((int)0x8A150009);

    /// <summary>0x8A15000A: the index is corrupt.</summary>
    public const int IndexCorrupt = unchecked((int)0x8A15000A);

    /// <summary>0x8A15000B: the configured sources are corrupt.</summary>
    public const int SourcesCorrupt = unchecked((int)0x8A15000B);

    /// <summary>0x8A15000F: data required by the source is missing.</summary>
    public const int SourceDataMissing = unchecked((int)0x8A15000F);

    /// <summary>
    /// 0x8A150011: the downloaded installer does not match the hash in the
    /// catalog - "this cannot be overridden when running as admin".
    /// </summary>
    public const int HashMismatch = unchecked((int)0x8A150011);

    /// <summary>0x8A150014: no package matches the query.</summary>
    public const int NotFound = unchecked((int)0x8A150014);

    /// <summary>0x8A15002B: no applicable update - already the newest version.</summary>
    public const int AlreadyUpToDate = unchecked((int)0x8A15002B);

    /// <summary>0x8A150061: the package is already installed.</summary>
    public const int AlreadyInstalled = unchecked((int)0x8A150061);

    /// <summary>0x8A150010: no setup of the package fits - e.g. none for all users.</summary>
    public const int NoApplicableInstaller = unchecked((int)0x8A150010);

    /// <summary>
    /// 0x8A150056: the setup refuses to run as administrator (seen with
    /// Spotify.Spotify). The tool always runs as administrator.
    /// </summary>
    public const int ProhibitsElevation = unchecked((int)0x8A150056);

    /// <summary>0x8A150105: the setup reports a full disk.</summary>
    public const int DiskFull = unchecked((int)0x8A150105);

    /// <summary>
    /// 0x8A15010C: the setup reports that it was cancelled - without anyone
    /// cancelling. Seen with Microsoft.VisualStudioCode: its setup for the
    /// signed-in user stops itself when it runs as administrator.
    /// </summary>
    public const int InstallCancelled = unchecked((int)0x8A15010C);

    /// <summary>
    /// The setup would only install for the signed-in user and refuses to run
    /// as administrator. Many packages have a setup for all users as well -
    /// worth one more try with "--scope machine".
    /// </summary>
    public static bool RefusesAdministrator(int code) => code is ProhibitsElevation or InstallCancelled;

    /// <summary>
    /// true if it is not the package's fault but winget's own: its package
    /// source or the source's database is broken or comes from a newer winget
    /// version. Then EVERY further package fails the same way - repair first,
    /// then carry on.
    /// </summary>
    public static bool SourceBroken(int code)
        => code is IndexTooNew or IndexCorrupt or SourcesCorrupt or SourceDataMissing;

    /// <summary>Also recognizable from the output - in case an exit code is missing or wrong.</summary>
    public static bool SourceBroken(int code, string? output)
    {
        if (SourceBroken(code)) return true;
        if (string.IsNullOrEmpty(output)) return false;
        return output.Contains("0x8a150009", StringComparison.OrdinalIgnoreCase)
               || output.Contains("0x8a15000a", StringComparison.OrdinalIgnoreCase)
               || output.Contains("0x8a15000b", StringComparison.OrdinalIgnoreCase)
               || output.Contains("0x8a15000f", StringComparison.OrdinalIgnoreCase)
               || output.Contains("higher schema version", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>"0x8A150009" - the form used in the documentation and in search engines.</summary>
    public static string Hex(int code) => "0x" + code.ToString("X8", CultureInfo.InvariantCulture);

    /// <summary>
    /// One sentence on what the value means - only for values the user can act
    /// on. Otherwise null.
    /// </summary>
    public static string? Explanation(int code, Func<string, string, string> tr) => code switch
    {
        IndexTooNew => tr("Die Paketdatenbank von winget stammt von einer neueren winget-Fassung als der installierten.",
                         "winget's package database comes from a newer winget version than the installed one."),
        IndexCorrupt => tr("Die Paketdatenbank von winget ist beschädigt.",
                               "winget's package database is corrupt."),
        SourcesCorrupt => tr("Die eingerichteten Paketquellen von winget sind beschädigt.",
                                 "winget's configured package sources are corrupt."),
        SourceDataMissing => tr("Der Paketquelle von winget fehlen Daten.",
                               "winget's package source is missing data."),
        // Happens e.g. with Microsoft.Office: the manufacturer replaces the
        // setup file under the same address, the catalog still has the old
        // hash. As administrator winget does not allow overriding it.
        HashMismatch => tr("Der Hersteller hat die Setup-Datei geändert, der winget-Katalog kennt noch die alte Prüfsumme - "
                           + "winget installiert sie deshalb nicht. Später noch einmal versuchen (der Katalog wird meist "
                           + "nach einigen Tagen angepasst) oder das Programm von der Seite des Herstellers installieren.",
                           "The manufacturer changed the setup file, the winget catalog still has the old hash - "
                           + "so winget does not install it. Try again later (the catalog is usually updated within "
                           + "a few days) or install the program from the manufacturer's website."),
        ProhibitsElevation => tr("Das Setup dieses Programms läuft nicht mit Administratorrechten, das Windows DaSi Tool aber schon. "
                                 + "Das Programm danach ohne Administratorrechte installieren - mit winget in einer normalen "
                                 + "Eingabeaufforderung oder von der Seite des Herstellers.",
                                 "This program's setup does not run with administrator rights, but the Windows DaSi Tool does. "
                                 + "Install the program afterwards without administrator rights - with winget in a normal "
                                 + "command prompt or from the manufacturer's website."),
        InstallCancelled => tr("Das Setup hat sich selbst abgebrochen - oft, weil es nur für den angemeldeten Benutzer installiert "
                               + "und nicht mit Administratorrechten laufen will.",
                               "The setup cancelled itself - often because it only installs for the signed-in user "
                               + "and does not want to run with administrator rights."),
        DiskFull => tr("Auf dem Laufwerk ist nicht genug Speicherplatz frei.", "There is not enough free space on the drive."),
        _ => null,
    };

    // "Installation fehlgeschlagen mit Exitcode: 1603" / "Installer failed with exit code: 1603".
    private static readonly Regex InstallerCode = new(@"exit\s?code:?\s*(-?\d{1,10})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The return value of the setup itself, as winget quotes it - winget's own
    /// value is then only "the setup failed" (0x8A150006). null if there is none.
    /// </summary>
    public static long? InstallerExitCode(string? output)
    {
        if (string.IsNullOrEmpty(output)) return null;
        var found = InstallerCode.Matches(output);
        return found.Count > 0 && long.TryParse(found[^1].Groups[1].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var code)
            ? code : null;
    }

    /// <summary>
    /// What a setup's return value means - only the frequent ones that say
    /// something. Seen 2026-12-30: Visual Studio with 2147942512, which is
    /// 0x80070070 "disk full", nothing in the log said so.
    /// </summary>
    public static string? InstallerExplanation(long code, Func<string, string, string> tr) => code switch
    {
        112 or 0x80070070 or -2147024784 => tr("Auf dem Laufwerk ist nicht genug Speicherplatz frei.", "There is not enough free space on the drive."),
        1603 => tr("Windows Installer meldet einen schweren Fehler bei der Installation (1603). Die Einzelheiten stehen im Installationsprotokoll, das winget nennt.",
                   "Windows Installer reports a fatal error during the installation (1603). The details are in the installation log winget names."),
        1618 => tr("Es läuft gerade eine andere Installation (1618). Später noch einmal versuchen.",
                   "Another installation is in progress (1618). Try again later."),
        _ => null,
    };

    // ------------------------------------------------------------ Make the output readable

    // winget's progress spinner: single characters overwritten with "\r" or
    // backspace.
    private static readonly Regex SpinnerOnly = new(@"^[\s\-\\|/]*$", RegexOptions.CultureInvariant);

    // Progress bars: "██████▒▒▒  1.2 MB / 3.4 MB" or percentages.
    private static readonly Regex ProgressBar = new(@"[█▒▓░]{3,}", RegexOptions.CultureInvariant);

    /// <summary>
    /// The last <paramref name="lines"/> meaningful lines of the output, joined
    /// with " | ".
    ///
    /// The raw output contains the progress spinner ("-", "\", "|", "/") and
    /// progress bars that a console overwrites with carriage returns.
    /// Unfiltered, the log showed only "-" and a line full of spaces instead of
    /// the actual message.
    /// </summary>
    public static string LastMessage(string? output, int lines = 2)
    {
        if (string.IsNullOrEmpty(output)) return "";
        var clean = new List<string>();
        foreach (var raw in output.Split('\n'))
        {
            // What follows the last carriage return is what a console would show in
            // the end.
            var parts = raw.Split('\r').Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
            var line = parts.Count > 0 ? parts[^1] : "";
            // Backspaces are dropped, other control characters (tab) become spaces.
            line = new string(line.Where(c => c != '\b').Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
            if (line.Length == 0 || SpinnerOnly.IsMatch(line) || ProgressBar.IsMatch(line)) continue;
            clean.Add(line);
        }
        return string.Join(" | ", clean.TakeLast(Math.Max(1, lines)));
    }

    // ------------------------------------------------------------ Which winget.exe?

    // "Microsoft.DesktopAppInstaller_1.26.430.0_x64__8wekyb3d8bbwe"
    private static readonly Regex PackageFolder =
        new(@"^Microsoft\.DesktopAppInstaller_(\d+(?:\.\d+){1,3})_", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>The version in the name of an App Installer folder, otherwise null.</summary>
    public static Version? FolderVersion(string folder)
    {
        // Last part of the path - done by hand, so "\\" counts as a separator in
        // the Linux test environment as well.
        var name = folder.TrimEnd('\\', '/');
        var cut = name.LastIndexOfAny(new[] { '\\', '/' });
        if (cut >= 0) name = name[(cut + 1)..];
        var m = PackageFolder.Match(name);
        return m.Success && Version.TryParse(m.Groups[1].Value, out var v) ? v : null;
    }

    /// <summary>
    /// App Installer folders from WindowsApps, newest version first.
    ///
    /// They used to be sorted by name - as text, "1.9" is greater than "1.26",
    /// and an ancient App Installer came before the current one. It no longer
    /// works with today's package sources.
    /// </summary>
    public static List<string> NewestFirst(IEnumerable<string> folder)
        => folder.OrderByDescending(o => FolderVersion(o) ?? new Version(0, 0))
                 .ThenByDescending(o => o, StringComparer.OrdinalIgnoreCase)
                 .ToList();
}
