using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WindowsDaSiTool.Services;

/// <summary>
/// The folders of a user profile that can be unticked one by one ("Anpassen …"
/// at "Windows Benutzerprofil"): every folder directly in the profile - without
/// those the backup leaves out anyway (<see cref="ProfileExcludes"/>), without
/// links (robocopy does not follow them, /XJ) and without AppData and the cloud
/// folders, which have boxes of their own. Files directly in the profile always
/// go along.
/// </summary>
public static class ProfileFolders
{
    /// <param name="Name">The folder's name on disk ("Documents").</param>
    /// <param name="Path">Full path.</param>
    public sealed record Entry(string Name, string Path);

    /// <summary>
    /// Windows' own folders first, in the order Explorer shows them, with
    /// their German names - on disk they are called "Documents", "Pictures" …
    /// even on a German Windows.
    /// </summary>
    private static readonly (string Name, string German)[] Known =
    {
        ("Desktop", "Desktop"),
        ("Documents", "Dokumente"),
        ("Downloads", "Downloads"),
        ("Pictures", "Bilder"),
        ("Music", "Musik"),
        ("Videos", "Videos"),
        ("Contacts", "Kontakte"),
        ("Favorites", "Favoriten"),
        ("Links", "Links"),
        ("Saved Games", "Gespeicherte Spiele"),
        ("Searches", "Suchvorgänge"),
        ("3D Objects", "3D-Objekte"),
    };

    /// <summary>The folders of <paramref name="profile"/> - empty if it is not there.</summary>
    public static List<Entry> List(string profile)
    {
        var result = new List<Entry>();
        if (string.IsNullOrWhiteSpace(profile) || !Directory.Exists(profile)) return result;
        var skip = new HashSet<string>(ProfileExcludes.Build(profile), StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var dir in new DirectoryInfo(profile).EnumerateDirectories())
            {
                if (skip.Contains(dir.FullName) || (dir.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                result.Add(new Entry(dir.Name, dir.FullName));
            }
        }
        catch { /* no access - what was read so far */ }
        return result.OrderBy(e => Order(e.Name)).ThenBy(e => Display(e.Name), StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>How Explorer names the folder - "Dokumente" for "Documents" in German.</summary>
    public static string Display(string name)
    {
        foreach (var (known, german) in Known)
            if (string.Equals(known, name, StringComparison.OrdinalIgnoreCase)) return Loc.Tr(german, known);
        return name;
    }

    private static int Order(string name)
    {
        var i = Array.FindIndex(Known, k => string.Equals(k.Name, name, StringComparison.OrdinalIgnoreCase));
        return i < 0 ? Known.Length : i;
    }
}
