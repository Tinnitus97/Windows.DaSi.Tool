using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WindowsDaSiTool.Services;

/// <summary>
/// The shortcuts on the desktop - for "Desktop icons" when the user
/// profile is NOT backed up.
///
/// The icons part only remembers WHERE each icon sits. The icons themselves
/// are files in the desktop folder of the profile and come back with the
/// profile. Without it only their positions would be in the backup - on the
/// new computer there would be nothing to put in place. Then the shortcuts
/// (.lnk, .url) are copied along into Desktop-Symbole\Desktop. Only they:
/// folders and files on the desktop are data and belong to the profile
/// backup - a desktop can hold gigabytes (one user's: 121 GB in 20,000
/// files). Shortcuts can still point to nothing: to documents of the profile
/// that are not in the backup, or to programs that are not installed yet.
/// </summary>
public static class DesktopFiles
{
    /// <summary>The subfolder in Desktop-Symbole.</summary>
    public const string FolderName = "Desktop";

    /// <summary>Where the desktop files lie in a backup.</summary>
    public static string BackupFolder(string backup) => Path.Combine(backup, DesktopIcons.FolderName, FolderName);

    // ---- The shared desktops: Public and Default ----
    //
    // Next to the user's own desktop Windows shows the one of "Public" - for all
    // users; installers put their shortcuts there. "Default" is the template a
    // new user account is made from. Both are folders next to the profiles
    // (C:\Users\Public\Desktop, C:\Users\Default\Desktop). On request their
    // shortcuts go into the backup as well - like the user's own, only the
    // shortcuts.

    /// <summary>The folder names of the shared profiles - in Windows and in the backup (Desktop-Symbole\Public ...).</summary>
    public const string PublicFolderName = "Public", DefaultFolderName = "Default";

    /// <summary>Public and Default.</summary>
    public static readonly IReadOnlyList<string> SharedNames = new[] { PublicFolderName, DefaultFolderName };

    /// <summary>
    /// The desktop of a shared profile next to <paramref name="profile"/>:
    /// C:\Users\Anwender -> C:\Users\Public\Desktop. Next to the profile, not
    /// on this computer's C: - the profile may lie on another disk.
    /// </summary>
    public static string SharedDesktop(string profile, string name)
        => Path.Combine(Path.GetDirectoryName(profile.TrimEnd('\\', '/')) ?? profile, name, "Desktop");

    /// <summary>Where the shortcuts of a shared desktop lie in a backup: Desktop-Symbole-Alle\Public (since 1.3.5 Beta 4).</summary>
    public static string SharedBackupFolder(string backup, string name) => Path.Combine(backup, BackupFolders.SharedDesktops, name);

    /// <summary>The place up to 1.3.5 Beta 3: Desktop-Symbole\Public.</summary>
    public static string LegacySharedBackupFolder(string backup, string name) => Path.Combine(backup, DesktopIcons.FolderName, name);

    /// <summary>Where they lie in this backup: Desktop-Symbole-Alle - or, in an older backup, Desktop-Symbole.</summary>
    public static string SharedSavedFolder(string backup, string name)
        => Directory.Exists(Path.Combine(backup, BackupFolders.SharedDesktops)) ? SharedBackupFolder(backup, name) : LegacySharedBackupFolder(backup, name);

    /// <summary>"für alle Benutzer (Public)" - for the log.</summary>
    public static string SharedLabel(string name, Func<string, string, string> tr)
        => name == PublicFolderName ? tr("für alle Benutzer (Public)", "for all users (Public)")
                                    : tr("für neue Benutzerkonten (Default)", "for new user accounts (Default)");

    /// <summary>Why the desktop files are (not) in the backup anyway.</summary>
    public enum Coverage
    {
        /// <summary>The profile backup (or that of the cloud folders) contains them.</summary>
        InBackup,
        /// <summary>The user profile is not backed up.</summary>
        ProfileNotBackedUp,
        /// <summary>The profile is backed up, but the desktop lies outside of it or in a folder left out.</summary>
        OutsideBackedUpPart,
    }

    /// <summary>
    /// Are the desktop's files in the backup without being copied along?
    /// </summary>
    /// <param name="desktop">The desktop folder of the profile.</param>
    /// <param name="profile">The profile folder.</param>
    /// <param name="profileInRun">Is the user profile backed up in this run?</param>
    /// <param name="excluded">What the profile backup leaves out (caches, cloud folders ...).</param>
    /// <param name="cloudInRun">Cloud folders backed up in this run.</param>
    /// <param name="alreadyInBackup">Is the desktop already in the backup folder (backed up with the profile earlier)?</param>
    public static Coverage Check(string desktop, string profile, bool profileInRun, IEnumerable<string> excluded,
                                 IEnumerable<string> cloudInRun, bool alreadyInBackup)
    {
        if (alreadyInBackup || cloudInRun.Any(c => ProfileExcludes.IsInside(desktop, c))) return Coverage.InBackup;
        if (!profileInRun) return Coverage.ProfileNotBackedUp;
        return ProfileExcludes.IsInside(desktop, profile) && !excluded.Any(e => ProfileExcludes.IsInside(desktop, e))
            ? Coverage.InBackup
            : Coverage.OutsideBackedUpPart;
    }

    /// <summary>
    /// The desktop folder from the registry value "User Shell Folders\Desktop"
    /// - "%USERPROFILE%\Desktop", or somewhere else if Windows moved it (into
    /// OneDrive, for instance). %USERPROFILE% is the selected profile, not the
    /// account the tool runs under. Anything else that cannot be resolved for
    /// that user: the usual place.
    /// </summary>
    public static string Resolve(string? registered, string profile)
    {
        var usual = Path.Combine(profile, "Desktop");
        if (string.IsNullOrWhiteSpace(registered)) return usual;
        var path = Regex.Replace(registered.Trim(), "%USERPROFILE%", profile.TrimEnd('\\', '/').Replace("$", "$$"), RegexOptions.IgnoreCase);
        return path.Contains('%') || !Path.IsPathRooted(path) ? usual : path;
    }

    /// <summary>The desktop folder of the user of <paramref name="userRoot"/>, whose profile is <paramref name="profile"/>.</summary>
    [SupportedOSPlatform("windows")]
    public static string Of(RegistryKey userRoot, string profile)
    {
        string? registered = null;
        try
        {
            using var k = userRoot.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
            registered = k?.GetValue("Desktop", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        catch { /* then the usual place */ }
        return Resolve(registered, profile);
    }

    /// <summary>What lies directly on the desktop (files and folders) - without desktop.ini.</summary>
    public static List<string> Entries(string folder)
    {
        // Asked often for folders that are not there (Default without
        // shortcuts) - without the exception that would cost each time.
        if (!Directory.Exists(folder)) return new List<string>();
        try
        {
            return Directory.EnumerateFileSystemEntries(folder)
                .Select(Path.GetFileName).OfType<string>()
                .Where(n => !n.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch
        {
            return new List<string>();
        }
    }

    /// <summary>A shortcut is an icon of its own: .lnk, and Internet shortcuts (.url), e.g. a Steam game.</summary>
    public static bool IsShortcut(string name)
        => name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".url", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// What lies directly on the desktop, split: the shortcuts - backed up with
    /// the icons - and the folders and files, which only the profile backup takes.
    /// </summary>
    public static (List<string> Shortcuts, List<string> FoldersAndFiles) Content(string folder)
    {
        var entries = Entries(folder);
        var shortcuts = entries.Where(n => IsShortcut(n) && File.Exists(Path.Combine(folder, n))).ToList();
        var isShortcut = new HashSet<string>(shortcuts, StringComparer.OrdinalIgnoreCase);
        return (shortcuts, entries.Where(n => !isShortcut.Contains(n)).ToList());
    }

    /// <summary>
    /// Is the target a program? A program installed only for the user (Discord,
    /// Spotify ... in AppData) comes back with its installation - unlike data.
    /// </summary>
    public static bool IsProgram(string target)
        => Path.GetExtension(target).ToLowerInvariant() is ".exe" or ".com" or ".bat" or ".cmd" or ".msc" or ".cpl";

    /// <summary>
    /// Of the icons missing on the desktop: the folders and files - neither a
    /// shortcut nor a system icon. Backed up with the icons only, they are not
    /// in the backup; they belong to the profile backup.
    /// </summary>
    public static (List<DesktopIcon> FoldersAndFiles, List<DesktopIcon> Others) SplitFoldersAndFiles(IEnumerable<DesktopIcon> icons)
    {
        var data = new List<DesktopIcon>();
        var rest = new List<DesktopIcon>();
        foreach (var i in icons)
            (i.Name.StartsWith("::", StringComparison.Ordinal) || IsShortcut(i.Name) ? rest : data).Add(i);
        return (data, rest);
    }

    /// <summary>"Rechnung.pdf.lnk" -> "Rechnung.pdf", "Mini Metro.url" -> "Mini Metro" - for the log.</summary>
    public static string DisplayName(string name)
        => IsShortcut(name) ? name[..^4] : name;

    /// <summary>
    /// Shortcuts to data in the profile - documents, pictures ... outside the
    /// desktop. Without the profile backup the data is not in the backup. Not
    /// programs installed only for the user: they come back with the program.
    /// </summary>
    public static List<string> PointingIntoProfile(IEnumerable<(string Name, string Target)> shortcuts, string profile, string desktop)
        => shortcuts.Where(s => s.Target.Length > 0 && !IsProgram(s.Target)
                                && ProfileExcludes.IsInside(s.Target, profile) && !ProfileExcludes.IsInside(s.Target, desktop))
                    .Select(s => DisplayName(s.Name))
                    .ToList();

    /// <summary>Shortcuts whose target does not exist here.</summary>
    public static List<string> Broken(IEnumerable<(string Name, string Target)> shortcuts, Func<string, bool> exists)
        => shortcuts.Where(s => s.Target.Length > 0 && !exists(s.Target)).Select(s => DisplayName(s.Name)).ToList();

    /// <summary>The shortcuts directly on the desktop with their target (empty for shell objects).</summary>
    [SupportedOSPlatform("windows")]
    public static List<(string Name, string Target)> Shortcuts(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder, "*.lnk")
                .Select(f => (Path.GetFileName(f), Shortcut.Read(f)?.Target ?? ""))
                .OrderBy(s => s.Item1, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch
        {
            return new List<(string, string)>();
        }
    }
}
