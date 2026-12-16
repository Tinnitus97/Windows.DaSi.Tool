using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindowsDaSiTool.Services;

/// <summary>The file Desktop-Symbole\Taskleiste\Taskleiste.json.</summary>
/// <remarks>
/// The JSON names are the German names of version 1.2.8 and older - backups
/// written by any version stay readable, and older versions read new ones.
/// </remarks>
public sealed class TaskbarBackup
{
    public int Version { get; set; } = 1;
    [JsonPropertyName("Rechner")] public string Computer { get; set; } = "";
    [JsonPropertyName("Erstellt")] public DateTime Created { get; set; }
    /// <summary>The pinned shortcuts (file names), as they were in the folder.</summary>
    [JsonPropertyName("Verknuepfungen")] public List<string> Shortcuts { get; set; } = new();
    /// <summary>The values of the Taskband key - order and references of the icons.</summary>
    public List<DesignEntry> Taskband { get; set; } = new();
}

/// <summary>
/// The icons pinned to the taskbar.
///
/// Windows keeps them in two places: as shortcuts in the profile folder
/// "...\Quick Launch\User Pinned\TaskBar" and - with order and references,
/// also to Store apps without a shortcut - in the registry key
/// "Explorer\Taskband". Both are backed up; on restore Explorer has to
/// restart, because it reads the key only at startup.
///
/// No dependencies, so it can be tested.
/// </summary>
public static class Taskbar
{
    public const string FolderName = "Taskleiste";
    public const string FileName = "Taskleiste.json";

    /// <summary>Below HKEY_CURRENT_USER.</summary>
    public const string TaskbandKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband";

    /// <summary>The folder of the pinned shortcuts, relative to the profile.</summary>
    public const string PinRel = @"AppData\Roaming\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar";

    public static string PinFolder(string profile) => AppCatalog.PathIn(profile, PinRel);

    /// <summary>Angeheftete-Programme in the backup (since 1.3.5 Beta 4).</summary>
    public static string BackupFolder(string backup) => Path.Combine(backup, BackupFolders.PinnedPrograms);

    /// <summary>The place up to 1.3.5 Beta 3: Desktop-Symbole\Taskleiste.</summary>
    public static string LegacyBackupFolder(string backup) => Path.Combine(backup, DesktopIcons.FolderName, FolderName);

    /// <summary>Where the pinned programs of a backup lie: their own folder - or, in an older backup, Desktop-Symbole\Taskleiste.</summary>
    public static string SavedFolder(string backup)
        => File.Exists(Path.Combine(BackupFolder(backup), FileName)) ? BackupFolder(backup) : LegacyBackupFolder(backup);

    public static string FilePath(string backup) => Path.Combine(BackupFolder(backup), FileName);

    /// <summary>The shortcuts in a folder, sorted by name.</summary>
    public static List<string> Shortcuts(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return new List<string>();
            return Directory.GetFiles(folder, "*.lnk")
                .Select(Path.GetFileName).OfType<string>()
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch { return new List<string>(); }
    }

    /// <summary>"Firefox.lnk", "Microsoft Edge.lnk" -> "Firefox, Microsoft Edge".</summary>
    public static string Names(IEnumerable<string> shortcuts)
        => string.Join(", ", shortcuts.Select(Path.GetFileNameWithoutExtension));

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static void Save(string backup, TaskbarBackup s)
    {
        Directory.CreateDirectory(BackupFolder(backup));
        File.WriteAllText(FilePath(backup), JsonSerializer.Serialize(s, Json));
    }

    /// <summary>null if there is no (readable) file or it is empty.</summary>
    public static TaskbarBackup? Load(string backup)
    {
        try
        {
            var d = Path.Combine(SavedFolder(backup), FileName);
            if (!File.Exists(d)) return null;
            var s = JsonSerializer.Deserialize<TaskbarBackup>(File.ReadAllText(d));
            return s is not null && (s.Taskband.Count > 0 || s.Shortcuts.Count > 0) ? s : null;
        }
        catch { return null; }
    }

    public static bool Exists(string backup) => Load(backup) is not null;

    /// <summary>The Favorites value from the backup (binary data), if present.</summary>
    public static byte[]? Favorites(IEnumerable<DesignEntry> taskband)
    {
        var e = taskband.FirstOrDefault(t => t.Name == "Favorites" && t.Kind == "Binary");
        try { return e is null ? null : Convert.FromBase64String(e.Value); }
        catch { return null; }
    }

    /// <summary>
    /// Which of these shortcuts ("Firefox.lnk" ...) Taskband\Favorites names.
    /// The entries refer to the "User Pinned" folder relatively and carry the
    /// long file name in UTF-16 - so after an Explorer restart one can compare
    /// what Windows kept.
    /// </summary>
    public static List<string> PinnedNames(byte[]? favorites, IEnumerable<string> shortcuts)
    {
        if (favorites is null || favorites.Length < 2) return new List<string>();
        // The names are not always at even offsets - try both alignments.
        var texts = new[] { System.Text.Encoding.Unicode.GetString(favorites), System.Text.Encoding.Unicode.GetString(favorites, 1, favorites.Length - 1) };
        return shortcuts.Where(n => n.Length > 0 && texts.Any(t => t.Contains(n, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    // ------------------------------------------------------------ App IDs in Favorites

    /// <summary>Known folders Windows builds the ID of a program without its own ID from.</summary>
    public const string KnownFolderProgramFilesX86 = "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}";
    public const string KnownFolderProgramFilesX64 = "{6D809377-6AF0-444B-8957-A3773F02200E}";
    public const string KnownFolderProgramFiles = "{905E63B6-C1BF-494E-B29C-65B732D3D21A}";

    /// <summary>
    /// The app IDs (AppUserModelID) in Taskband\Favorites - one per entry, in
    /// block BEEF001D. The taskbar uses them to map a pinned icon to an
    /// installed program: "Microsoft.Windows.Explorer", for Firefox the hash of
    /// its folder ("E7CF176E110C211B"), for programs without an ID of their own
    /// the path from a known folder on ("{7C5A40EF-...}\Vendor\program.exe").
    /// </summary>
    public static List<string> AppIds(byte[]? favorites)
    {
        var result = new List<string>();
        if (favorites is null) return result;
        for (int i = 0; i + 12 <= favorites.Length; i++)
        {
            // Block: length (2), version (2), signature 0xBEEF001D (4), 2 bytes, text (UTF-16, null-terminated)
            if (favorites[i + 4] != 0x1D || favorites[i + 5] != 0x00 || favorites[i + 6] != 0xEF || favorites[i + 7] != 0xBE) continue;
            var length = favorites[i] | (favorites[i + 1] << 8);
            if (length < 12 || i + length > favorites.Length) continue;
            var text = System.Text.Encoding.Unicode.GetString(favorites, i + 10, length - 10);
            var end = text.IndexOf('\0');
            if (end > 0) result.Add(text[..end]);
        }
        return result;
    }

    /// <summary>A pinned entry from Favorites: its shortcut (if known) and app ID.</summary>
    public sealed record Entry(string? ShortcutFile, string? AppId);

    /// <summary>
    /// The entries of Taskband\Favorites: each a 0 byte, the length (4 bytes)
    /// and the data; 0xFF at the end. Shortcut: which of the named files the
    /// entry refers to (Store apps have none).
    /// </summary>
    public static List<Entry> Entries(byte[]? favorites, IEnumerable<string> shortcuts)
    {
        var result = new List<Entry>();
        if (favorites is null) return result;
        var names = shortcuts.ToList();
        int pos = 0;
        while (pos + 5 <= favorites.Length && favorites[pos] == 0x00)
        {
            var length = BitConverter.ToUInt32(favorites, pos + 1);
            if (length == 0 || length > favorites.Length - pos - 5) break;
            var data = favorites.AsSpan(pos + 5, (int)length).ToArray();
            result.Add(new Entry(PinnedNames(data, names).FirstOrDefault(), AppIds(data).FirstOrDefault()));
            pos += 5 + (int)length;
        }
        return result;
    }

    /// <summary>
    /// Replaces an app ID with one of the same length - everywhere in the
    /// binary data (UTF-16). Same length, so no length field of the entries has
    /// to be adjusted.
    /// </summary>
    public static byte[] ReplaceAppId(byte[] data, string old, string fresh)
    {
        if (old.Length != fresh.Length) throw new ArgumentException(Loc.Tr("Die Kennungen müssen gleich lang sein.", "The identifiers must be of equal length."));
        var a = System.Text.Encoding.Unicode.GetBytes(old);
        var n = System.Text.Encoding.Unicode.GetBytes(fresh);
        var result = (byte[])data.Clone();
        for (int i = 0; i + a.Length <= result.Length; i++)
            if (result.AsSpan(i, a.Length).SequenceEqual(a)) { n.CopyTo(result, i); i += a.Length - 1; }
        return result;
    }

    /// <summary>
    /// The ID the program runs under on this PC - or null if it stays the same
    /// (or no ID of the same length fits).
    /// </summary>
    /// <param name="mozilla">Firefox/Thunderbird: ID (hash) of the installation on the old PC -> on this one.</param>
    /// <param name="folder">Known folder (e.g. <see cref="KnownFolderProgramFilesX86"/>) -> its path on this PC.</param>
    /// <param name="exists">Is there a file at that path?</param>
    public static string? NewAppId(string identifier, IReadOnlyDictionary<string, string> mozilla,
                                      IReadOnlyDictionary<string, string> folder, Func<string, bool> exists)
    {
        if (mozilla.TryGetValue(identifier, out var m))
            return !m.Equals(identifier, StringComparison.OrdinalIgnoreCase) && m.Length == identifier.Length ? m : null;

        // "{folder}\rest": is the program in another Program Files folder here?
        var separator = identifier.IndexOf('\\');
        if (separator != 38 || !identifier.StartsWith('{')) return null;
        var guid = identifier[..38];
        var rest = identifier[39..];
        if (!folder.Keys.Contains(guid, StringComparer.OrdinalIgnoreCase)) return null;
        var here = folder.First(o => o.Key.Equals(guid, StringComparison.OrdinalIgnoreCase)).Value;
        if (exists(Path.Combine(here, rest))) return null;
        foreach (var (other, path) in folder)
            if (!other.Equals(guid, StringComparison.OrdinalIgnoreCase) && exists(Path.Combine(path, rest)))
                return other + "\\" + rest;
        return null;
    }

    /// <summary>
    /// Where a program is here if it is no longer where the shortcut from the
    /// old PC points: in the other Program Files folder (32 instead of 64 bit or
    /// vice versa - like Firefox, which winget installs here as the 64-bit
    /// edition) or where Windows lists it under "App Paths".
    /// </summary>
    /// <param name="exists">Is there a file at that path?</param>
    /// <param name="appPath">The location according to "App Paths" for a file name (e.g. "firefox.exe").</param>
    /// <param name="programs">This PC's Program Files folder (64 bit).</param>
    /// <param name="programs86">The Program Files folder for 32-bit programs.</param>
    /// <returns>null if the target exists or cannot be found anywhere.</returns>
    /// <summary>
    /// Does the target belong to Windows itself - the Windows folder,
    /// WordPad, Internet Explorer? If such a program is missing here, it does
    /// not come back by installing anything: this Windows version no longer
    /// has it (Windows 11 replaced e.g. SnippingTool.exe in System32 by the
    /// "Snipping Tool" app). Seen on 2026-11-29 after a move from Windows 10.
    /// </summary>
    public static bool IsWindowsComponent(string target, string windowsFolder)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        var t = target.Replace('/', '\\');
        var win = windowsFolder.TrimEnd('\\');
        return (win.Length > 0 && t.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase))
            || System.Text.RegularExpressions.Regex.IsMatch(t, @"^[A-Za-z]:\\Windows\\", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            || t.Contains(@"\Windows NT\Accessories\", StringComparison.OrdinalIgnoreCase)
            || t.EndsWith(@"\Internet Explorer\iexplore.exe", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The success line of a taskbar restore. Shortcuts whose program does not
    /// exist here are pinned, but Windows does not show them - the line used to
    /// say "8 shortcuts" while the taskbar showed 2 of them.
    /// </summary>
    public static string RestoredMessage(IReadOnlyList<string> restored, IReadOnlyCollection<string> withoutProgram)
    {
        var shown = restored.Where(n => !withoutProgram.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        if (restored.Count == 0)
            return Loc.Tr("[ERFOLG] Taskleiste wiederhergestellt: die angehefteten Apps in der gesicherten Reihenfolge.",
                          "[SUCCESS] Taskbar restored: the pinned apps in the saved order.");
        if (shown.Count == restored.Count)
            return Loc.Tr($"[ERFOLG] Taskleiste wiederhergestellt: {restored.Count} Verknüpfungen ({Names(restored)}) und die angehefteten Apps in der gesicherten Reihenfolge.",
                          $"[SUCCESS] Taskbar restored: {restored.Count} shortcuts ({Names(restored)}) and the pinned apps in the saved order.");
        var rest = restored.Count - shown.Count;
        return Loc.Tr($"[ERFOLG] Taskleiste wiederhergestellt: {shown.Count} von {restored.Count} Verknüpfungen sichtbar{(shown.Count > 0 ? $" ({Names(shown)})" : "")}, "
                      + $"dazu die angehefteten Apps in der gesicherten Reihenfolge. {(rest == 1 ? "Die übrige ist" : $"Die übrigen {rest} sind")} angeheftet, "
                      + "Windows zeigt sie aber erst, wenn es das Programm hier gibt (siehe oben).",
                      $"[SUCCESS] Taskbar restored: {shown.Count} of {restored.Count} shortcuts visible{(shown.Count > 0 ? $" ({Names(shown)})" : "")}, "
                      + $"plus the pinned apps in the saved order. {(rest == 1 ? "The other one is" : $"The other {rest} are")} pinned, "
                      + "but Windows only shows them once the program exists here (see above).");
    }

    public static string? NewTarget(string target, Func<string, bool> exists, Func<string, string?> appPath,
                                    string programs, string programs86)
    {
        if (string.IsNullOrWhiteSpace(target) || exists(target)) return null;
        // The part after the Program Files folder ("Mozilla Firefox\firefox.exe") -
        // looked for in every Program Files folder of this PC.
        var roots = new[] { programs86, programs, @"C:\Program Files (x86)", @"C:\Program Files" }
            .Where(w => w.Length > 0).Select(w => w.TrimEnd('\\') + "\\").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var candidates = new List<string>();
        foreach (var w in roots.Where(w => target.StartsWith(w, StringComparison.OrdinalIgnoreCase)))
            foreach (var root in roots)
                candidates.Add(root + target[w.Length..]);
        var file = target[(target.LastIndexOfAny(new[] { '\\', '/' }) + 1)..];
        if (appPath(file) is { Length: > 0 } fromAppPath) candidates.Add(fromAppPath);
        return candidates.FirstOrDefault(k => !k.Equals(target, StringComparison.OrdinalIgnoreCase) && exists(k));
    }
}
