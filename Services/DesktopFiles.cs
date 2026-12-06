using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WindowsDaSiTool.Services;

/// <summary>
/// The files, folders and shortcuts on the desktop - for "Desktop icons +
/// taskbar" when the user profile is NOT backed up.
///
/// The icons part only remembers WHERE each icon sits. The icons themselves
/// are files in the desktop folder of the profile and come back with the
/// profile. Without it only their positions would be in the backup - on the
/// new computer there would be nothing to put in place. Then the desktop
/// folder is copied along into Desktop-Symbole\Desktop. Shortcuts among them
/// can still point to nothing: to documents of the profile that are not in
/// the backup, or to programs that are not installed yet.
/// </summary>
public static class DesktopFiles
{
    /// <summary>The subfolder in Desktop-Symbole.</summary>
    public const string FolderName = "Desktop";

    /// <summary>Where the desktop files lie in a backup.</summary>
    public static string BackupFolder(string backup) => Path.Combine(backup, DesktopIcons.FolderName, FolderName);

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

    /// <summary>"Rechnung.pdf.lnk" -> "Rechnung.pdf" - for the log.</summary>
    public static string DisplayName(string name)
        => name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    /// <summary>
    /// Shortcuts whose target lies in the profile but not on the desktop -
    /// documents, pictures, programs installed for the user. Without the
    /// profile backup they are not in the backup.
    /// </summary>
    public static List<string> PointingIntoProfile(IEnumerable<(string Name, string Target)> shortcuts, string profile, string desktop)
        => shortcuts.Where(s => s.Target.Length > 0 && ProfileExcludes.IsInside(s.Target, profile) && !ProfileExcludes.IsInside(s.Target, desktop))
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
