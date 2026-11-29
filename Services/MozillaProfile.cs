using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace WindowsDaSiTool.Services;

/// <summary>
/// Which profile Firefox (and Thunderbird) picks at startup.
///
/// Since Firefox 67, every installation has its own default profile. In
/// profiles.ini (and installs.ini) it is listed under "[Install&lt;hash&gt;]";
/// the hash is computed from the installation folder. One user had the
/// 32-bit Firefox in "C:\Program Files (x86)\Mozilla Firefox" on the old PC
/// (hash E7CF176E110C211B); on the new one winget installed the 64-bit
/// Firefox in "C:\Program Files\Mozilla Firefox" (308046B0AF4A39CB). The
/// restored profile belonged - locked ("Locked=1") - to the old
/// installation, Firefox found none for itself and created an empty
/// "default-release". The data was there, just not in the profile in use.
///
/// Remedy after restoring: register the profile that ran on the old PC as
/// the default for every installation on this PC.
///
/// Apart from finding the installations, free of dependencies, so it can be
/// tested.
/// </summary>
public static class MozillaProfile
{
    /// <summary>What <see cref="Adjust"/> did.</summary>
    /// <param name="Profile">Path of the profile as in profiles.ini (e.g. "Profiles/abcd1234.default"); null: none found.</param>
    /// <param name="Name">Name of the profile (e.g. "default").</param>
    /// <param name="OldKeys">The installations from the backup (hashes).</param>
    /// <param name="Current">The installations on this PC: folder and hash.</param>
    /// <param name="ProfileDir">The profile's folder on disk.</param>
    public sealed record Result(string? Profile, string? Name, IReadOnlyList<string> OldKeys, IReadOnlyList<(string Folder, string Key)> Current,
                                  string? ProfileDir = null)
    {
        /// <summary>Did the profile run on the old PC under one of this PC's installations?</summary>
        public bool AlreadyMatching => Current.Count > 0 && Current.All(n => OldKeys.Contains(n.Key, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The programs with Mozilla profile management: executable and usual installation folder.</summary>
    public static (string Exe, string Folder)? ProgramOf(AppEntry app) => app.Item switch
    {
        BackupItem.Firefox => ("firefox.exe", "Mozilla Firefox"),
        BackupItem.Thunderbird => ("thunderbird.exe", "Mozilla Thunderbird"),
        _ => null,
    };

    // ------------------------------------------------------------ Hash of an installation

    /// <summary>
    /// The hash of an installation as Firefox computes it: CityHash64 (version
    /// 1.0, as shipped in Firefox) over the folder path in UTF-16, hexadecimal
    /// in upper case without leading zeros.
    /// "C:\Program Files\Mozilla Firefox" -> "308046B0AF4A39CB".
    /// </summary>
    public static string InstallHash(string installFolder)
        => CityHash64(Encoding.Unicode.GetBytes(installFolder)).ToString("X");

    private const ulong K0 = 0xc3a5c85c97cb3127UL, K1 = 0xb492b66fbe98f273UL, K2 = 0x9ae16a3b2f90404fUL, K3 = 0xc949d7c7509e6557UL;

    private static ulong F64(byte[] s, int i) => BitConverter.ToUInt64(s, i);
    private static ulong F32(byte[] s, int i) => BitConverter.ToUInt32(s, i);
    private static ulong Rotate(ulong v, int n) => n == 0 ? v : (v >> n) | (v << (64 - n));
    private static ulong ShiftMix(ulong v) => v ^ (v >> 47);

    private static ulong Hash16(ulong u, ulong v)
    {
        const ulong mul = 0x9ddfea08eb382d69UL;
        ulong a = (u ^ v) * mul; a ^= a >> 47;
        ulong b = (v ^ a) * mul; b ^= b >> 47;
        return b * mul;
    }

    private static ulong Hash0To16(byte[] s, int n)
    {
        if (n > 8)
        {
            ulong a = F64(s, 0), b = F64(s, n - 8);
            return Hash16(a, Rotate(b + (ulong)n, n)) ^ b;
        }
        if (n >= 4)
            return Hash16((ulong)n + (F32(s, 0) << 3), F32(s, n - 4));
        if (n > 0)
        {
            uint y = s[0] + ((uint)s[n >> 1] << 8);
            uint z = (uint)n + ((uint)s[n - 1] << 2);
            return ShiftMix((y * K2) ^ (z * K3)) * K2;
        }
        return K2;
    }

    private static ulong Hash17To32(byte[] s, int n)
    {
        ulong a = F64(s, 0) * K1, b = F64(s, 8), c = F64(s, n - 8) * K2, d = F64(s, n - 16) * K0;
        return Hash16(Rotate(a - b, 43) + Rotate(c, 30) + d, a + Rotate(b ^ K3, 20) - c + (ulong)n);
    }

    private static ulong Hash33To64(byte[] s, int n)
    {
        ulong z = F64(s, 24);
        ulong a = F64(s, 0) + ((ulong)n + F64(s, n - 16)) * K0;
        ulong b = Rotate(a + z, 52), c = Rotate(a, 37);
        a += F64(s, 8); c += Rotate(a, 7);
        a += F64(s, 16);
        ulong vf = a + z, vs = b + Rotate(a, 31) + c;
        a = F64(s, 16) + F64(s, n - 32);
        z = F64(s, n - 8);
        b = Rotate(a + z, 52); c = Rotate(a, 37);
        a += F64(s, n - 24); c += Rotate(a, 7);
        a += F64(s, n - 16);
        ulong wf = a + z, ws = b + Rotate(a, 31) + c;
        ulong r = ShiftMix((vf + ws) * K2 + (wf + vs) * K0);
        return ShiftMix(r * K0 + vs) * K2;
    }

    private static (ulong, ulong) WeakHashLen32(ulong w, ulong x, ulong y, ulong z, ulong a, ulong b)
    {
        a += w;
        b = Rotate(b + a + z, 21);
        ulong c = a;
        a += x; a += y;
        b += Rotate(a, 44);
        return (a + z, b + c);
    }

    private static (ulong, ulong) WeakHashLen32(byte[] s, int i, ulong a, ulong b)
        => WeakHashLen32(F64(s, i), F64(s, i + 8), F64(s, i + 16), F64(s, i + 24), a, b);

    internal static ulong CityHash64(byte[] s)
    {
        int n = s.Length;
        if (n <= 16) return Hash0To16(s, n);
        if (n <= 32) return Hash17To32(s, n);
        if (n <= 64) return Hash33To64(s, n);

        ulong x = F64(s, 0), y = F64(s, n - 16) ^ K1, z = F64(s, n - 56) ^ K0;
        var v = WeakHashLen32(s, n - 64, (ulong)n, y);
        var w = WeakHashLen32(s, n - 32, (ulong)n * K1, K0);
        z += ShiftMix(v.Item2) * K1;
        x = Rotate(z + x, 39) * K1;
        y = Rotate(y, 33) * K1;

        int rest = (n - 1) & ~63, i = 0;
        do
        {
            x = Rotate(x + y + v.Item1 + F64(s, i + 16), 37) * K1;
            y = Rotate(y + v.Item2 + F64(s, i + 48), 42) * K1;
            x ^= w.Item2;
            y ^= v.Item1;
            z = Rotate(z ^ w.Item1, 33);
            v = WeakHashLen32(s, i, v.Item2 * K1, x + w.Item1);
            w = WeakHashLen32(s, i + 32, z + w.Item2, y);
            (z, x) = (x, z);
            i += 64; rest -= 64;
        } while (rest != 0);
        return Hash16(Hash16(v.Item1, w.Item1) + ShiftMix(y) * K1 + z, Hash16(v.Item2, w.Item2) + x);
    }

    // ------------------------------------------------------------ profiles.ini

    /// <summary>An INI file the way Firefox writes it - the order is preserved.</summary>
    internal sealed class Ini
    {
        public List<(string Name, List<KeyValuePair<string, string>> Values)> Sections { get; } = new();

        public static Ini Read(string text)
        {
            var ini = new Ini();
            List<KeyValuePair<string, string>>? current = null;
            foreach (var raw in text.Split('\n'))
            {
                var z = raw.Trim();
                if (z.Length == 0 || z.StartsWith(';') || z.StartsWith('#')) continue;
                if (z.StartsWith('[') && z.EndsWith(']'))
                {
                    current = new List<KeyValuePair<string, string>>();
                    ini.Sections.Add((z[1..^1], current));
                    continue;
                }
                var gl = z.IndexOf('=');
                if (current is null || gl <= 0) continue;
                current.Add(new(z[..gl], z[(gl + 1)..]));
            }
            return ini;
        }

        public string? Value(string section, string key)
            => Sections.FirstOrDefault(a => a.Name.Equals(section, StringComparison.OrdinalIgnoreCase)).Values?
                .FirstOrDefault(w => w.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;

        public string Text(string lineEnding)
        {
            var sb = new StringBuilder();
            foreach (var (name, values) in Sections)
            {
                sb.Append('[').Append(name).Append(']').Append(lineEnding);
                foreach (var w in values) sb.Append(w.Key).Append('=').Append(w.Value).Append(lineEnding);
                sb.Append(lineEnding);
            }
            return sb.ToString();
        }
    }

    // [Install308046B0AF4A39CB], [Profile0] - not [General], [BackgroundTasksProfiles] ...
    private static bool IsInstallSection(string section) => Regex.IsMatch(section, "^Install[0-9A-Fa-f]+$");
    private static bool IsProfileSection(string section) => Regex.IsMatch(section, "^Profile[0-9]+$");

    private static string? Value(List<KeyValuePair<string, string>> values, string key)
        => values.FirstOrDefault(w => w.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>The folder of a profile (relative to the data folder or absolute).</summary>
    private static string ProfileFolder(string dataFolder, List<KeyValuePair<string, string>> profile)
    {
        var path = Value(profile, "Path") ?? "";
        return Value(profile, "IsRelative") == "0"
            ? path
            : Path.Combine(new[] { dataFolder }.Concat(path.Split('/', '\\', StringSplitOptions.RemoveEmptyEntries)).ToArray());
    }

    /// <summary>Last used: Firefox writes prefs.js every time it exits.</summary>
    private static DateTime LastUsed(string folder)
    {
        try
        {
            var prefs = Path.Combine(folder, "prefs.js");
            return File.Exists(prefs) ? File.GetLastWriteTimeUtc(prefs) : DateTime.MinValue;
        }
        catch { return DateTime.MinValue; }
    }

    /// <summary>
    /// In the data folder (…\Mozilla\Firefox), registers the profile that ran on
    /// the old PC as the default for this PC's installations.
    ///
    /// Which profile ran: the one of an installation from the backup - the most
    /// recently used one if there are several. Without installation entries
    /// (before Firefox 67) the one with "Default=1", otherwise the most recently
    /// used one.
    ///
    /// The old PC's installation entries are removed, and every installation of
    /// this PC gets the profile - locked, as Firefox registers it itself. In
    /// addition the profile gets "Default=1": if no installation is found on
    /// this PC (or another one is added), Firefox takes this profile at first
    /// start instead of creating a new one.
    /// </summary>
    /// <param name="installations">The installation folders on this PC (spelled as on disk).</param>
    public static Result Adjust(string dataFolder, IEnumerable<string> installations)
    {
        var fresh = installations.Select(o => (Folder: o, Key: InstallHash(o)))
                                .DistinctBy(n => n.Key).ToList();
        var file = Path.Combine(dataFolder, "profiles.ini");
        if (!File.Exists(file)) return new Result(null, null, Array.Empty<string>(), fresh);

        var text = File.ReadAllText(file);
        var lineEnding = text.Contains("\r\n") ? "\r\n" : "\n";
        var ini = Ini.Read(text);
        var profile = ini.Sections.Where(a => IsProfileSection(a.Name)).ToList();
        var installs = ini.Sections.Where(a => IsInstallSection(a.Name)).ToList();
        var oldKeys = installs.Select(a => a.Name["Install".Length..]).ToList();

        // Which profile ran on the old PC?
        var used = installs.Select(a => Value(a.Values, "Default")).OfType<string>()
            .Select(p => profile.FirstOrDefault(pr => string.Equals(Value(pr.Values, "Path"), p, StringComparison.OrdinalIgnoreCase)))
            .Where(pr => pr.Values is not null).ToList();
        if (used.Count == 0)
            used = profile.Where(pr => Value(pr.Values, "Default") == "1").ToList();
        if (used.Count == 0)
            used = profile;
        var chosen = used.Where(pr => Directory.Exists(ProfileFolder(dataFolder, pr.Values)))
                              .OrderByDescending(pr => LastUsed(ProfileFolder(dataFolder, pr.Values)))
                              .FirstOrDefault();
        if (chosen.Values is null) return new Result(null, null, oldKeys, fresh);
        var path = Value(chosen.Values, "Path")!;

        // Profiles: only the selected one is the default.
        foreach (var (_, values) in profile)
        {
            values.RemoveAll(w => w.Key.Equals("Default", StringComparison.OrdinalIgnoreCase));
            if (ReferenceEquals(values, chosen.Values)) values.Add(new("Default", "1"));
        }

        // Installations: remove the old PC's, add this PC's at the front.
        ini.Sections.RemoveAll(a => IsInstallSection(a.Name));
        var entries = fresh.Select(n => ($"Install{n.Key}", new List<KeyValuePair<string, string>> { new("Default", path), new("Locked", "1") })).ToList();
        ini.Sections.InsertRange(0, entries);
        Write(file, ini.Text(lineEnding));

        // installs.ini: the same installations, there just with the hash as the
        // name ("[308046B0AF4A39CB]"). A Firefox that reads profiles.ini without
        // "Version=2" (before Firefox 69) takes them from there.
        var installsIni = Path.Combine(dataFolder, "installs.ini");
        if (entries.Count > 0)
        {
            var installsOnly = new Ini();
            installsOnly.Sections.AddRange(entries.Select(e => (e.Item1["Install".Length..], e.Item2.ToList())));
            Write(installsIni, installsOnly.Text(lineEnding));
        }
        else if (File.Exists(installsIni))
        {
            File.Delete(installsIni);
        }

        return new Result(path, Value(chosen.Values, "Name"), oldKeys, fresh, ProfileFolder(dataFolder, chosen.Values));
    }

    /// <summary>The profile folders profiles.ini names and that exist.</summary>
    public static List<string> ProfileFolders(string dataFolder)
    {
        var file = Path.Combine(dataFolder, "profiles.ini");
        if (!File.Exists(file)) return new List<string>();
        return Ini.Read(File.ReadAllText(file)).Sections.Where(a => IsProfileSection(a.Name))
                  .Select(a => ProfileFolder(dataFolder, a.Values)).Where(Directory.Exists)
                  .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ------------------------------------------------------------ Versions (protection against older versions)

    /// <summary>How far the profile is ahead of the installed version.</summary>
    public enum VersionGap
    {
        /// <summary>Same age or older - Firefox accepts the profile.</summary>
        Fits,
        /// <summary>Same major version, but newer (146.0.1 instead of 146.0) - Firefox accepts it (it only compares the major version).</summary>
        Newer,
        /// <summary>Newer major version (147 instead of 146) - Firefox rejects the profile and creates a new one.</summary>
        MuchNewer,
    }

    /// <summary>
    /// "146.0.1_20261120123456/20261120123456" (compatibility.ini, LastVersion)
    /// or version and BuildID from application.ini -> (version, BuildID).
    /// </summary>
    public static (string Version, string BuildId)? LastVersion(string? lastVersion)
    {
        if (string.IsNullOrWhiteSpace(lastVersion)) return null;
        var part = lastVersion.Split('/')[0];
        var dash = part.IndexOf('_');
        return dash > 0 ? (part[..dash], part[(dash + 1)..]) : (part, "");
    }

    /// <summary>The numbers at the start of each part: "147.0b3" -> 147, 0; "128.5.0esr" -> 128, 5, 0.</summary>
    private static List<long> Numbers(string version)
        => version.Split('.').Select(t => new string(t.TakeWhile(char.IsDigit).ToArray()))
                  .Select(t => long.TryParse(t, out var z) ? z : 0).ToList();

    /// <summary>
    /// Compares the version the profile last ran with against the installed
    /// one - like Firefox at startup: first the version, if equal the BuildID.
    /// </summary>
    public static VersionGap Compare((string Version, string BuildId) profile, (string Version, string BuildId) installed)
    {
        var p = Numbers(profile.Version);
        var i = Numbers(installed.Version);
        for (int n = 0; n < Math.Max(p.Count, i.Count); n++)
        {
            var a = n < p.Count ? p[n] : 0;
            var b = n < i.Count ? i[n] : 0;
            if (a == b) continue;
            if (a < b) return VersionGap.Fits;
            return n == 0 ? VersionGap.MuchNewer : VersionGap.Newer;
        }
        // A pre-release (147.0b3) against the final one (147.0): the final one is newer.
        var pPreview = profile.Version.Any(char.IsLetter) && !profile.Version.EndsWith("esr", StringComparison.OrdinalIgnoreCase);
        var iPreview = installed.Version.Any(char.IsLetter) && !installed.Version.EndsWith("esr", StringComparison.OrdinalIgnoreCase);
        if (pPreview != iPreview) return pPreview ? VersionGap.Fits : VersionGap.Newer;
        return string.CompareOrdinal(profile.BuildId, installed.BuildId) > 0 ? VersionGap.Newer : VersionGap.Fits;
    }

    /// <summary>The version the profile last ran with (compatibility.ini) - null if unknown.</summary>
    public static (string Version, string BuildId)? ProfileVersion(string profileFolder)
    {
        var file = Path.Combine(profileFolder, "compatibility.ini");
        try { return File.Exists(file) ? LastVersion(Ini.Read(File.ReadAllText(file)).Value("Compatibility", "LastVersion")) : null; }
        catch { return null; }
    }

    /// <summary>The installed version (application.ini in the installation folder) - null if unknown.</summary>
    public static (string Version, string BuildId)? InstalledVersion(string installFolder)
    {
        var file = Path.Combine(installFolder, "application.ini");
        try
        {
            if (!File.Exists(file)) return null;
            var ini = Ini.Read(File.ReadAllText(file));
            var version = ini.Value("App", "Version");
            return string.IsNullOrWhiteSpace(version) ? null : (version, ini.Value("App", "BuildID") ?? "");
        }
        catch { return null; }
    }

    // ------------------------------------------------------------ Paths of the old user

    // In prefs.js and extensions.json every backslash is written as "\\" - so
    // four in the pattern: "C:\\Users\\Besitzer\\AppData\\Roaming\\...".
    private static readonly Regex OldUserPath = new(@"(?<![A-Za-z])([A-Za-z]:(?:\\\\[^\\""\r\n]+?)+?)\\\\AppData\\\\(?:Roaming|Local)\\\\", RegexOptions.IgnoreCase);

    /// <summary>
    /// The old PC's user folder ("C:\Users\Besitzer"), read from paths in
    /// prefs.js or extensions.json that point into AppData - null if there are
    /// none.
    /// </summary>
    public static string? OldUserFolder(string profileFolder)
    {
        var finds = new List<string>();
        foreach (var name in new[] { "prefs.js", "extensions.json" })
        {
            var file = Path.Combine(profileFolder, name);
            try
            {
                if (!File.Exists(file)) continue;
                foreach (Match m in OldUserPath.Matches(File.ReadAllText(file)))
                    finds.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            }
            catch { /* next one */ }
        }
        return finds.GroupBy(f => f, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
    }

    /// <summary>
    /// Rewrites the old user's paths in prefs.js to the new one - Thunderbird's
    /// mail folders, the download folder, pages from the profile
    /// (file:///C:/Users/...). Otherwise they point to a folder that does not
    /// exist here.
    /// </summary>
    /// <returns>How many entries were rewritten.</returns>
    public static int RewritePaths(string profileFolder, string old, string fresh)
    {
        var file = Path.Combine(profileFolder, "prefs.js");
        // Windows paths (also from the old PC) - regardless of casing and trailing separator.
        if (!File.Exists(file) || string.Equals(old.TrimEnd('\\', '/'), fresh.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) return 0;
        string Escaped(string path) => path.TrimEnd('\\').Replace(@"\", @"\\");
        string Url(string path) => "file:///" + path.TrimEnd('\\').Replace('\\', '/');
        var replace = new[]
        {
            (Old: Escaped(old), New: Escaped(fresh)),
            (Old: Url(old), New: Url(fresh)),
        };
        int count = 0;
        var lines = File.ReadAllLines(file);
        for (int z = 0; z < lines.Length; z++)
        {
            if (!lines[z].StartsWith("user_pref(", StringComparison.Ordinal)) continue;
            foreach (var (a, n) in replace)
            {
                // Whole folder names only: "C:\Users\Max" not in "C:\Users\Maxi".
                var pattern = Regex.Escape(a) + @"(?=\\\\|/|"")";
                var newLine = Regex.Replace(lines[z], pattern, n.Replace("$", "$$"), RegexOptions.IgnoreCase);
                if (newLine != lines[z]) { lines[z] = newLine; count++; break; }
            }
        }
        if (count > 0) Write(file, string.Join("\n", lines) + "\n");
        return count;
    }

    // ------------------------------------------------------------ Thunderbird: mail outside the profile

    /// <summary>An account whose mail lives outside the profile folder.</summary>
    public sealed record Mailbox(string Server, string Folder);

    private static readonly Regex MailDirectory = new(@"^user_pref\(""mail\.server\.(server\d+)\.directory"",\s*""(.*)""\);", RegexOptions.IgnoreCase);

    /// <summary>
    /// The accounts whose folder (mail.server.serverN.directory) is not inside
    /// the profile folder - moved in Thunderbird under Account Settings >
    /// Server Settings > "Local Directory".
    /// </summary>
    public static List<Mailbox> MailFoldersOutside(string profileFolder)
    {
        var result = new List<Mailbox>();
        var file = Path.Combine(profileFolder, "prefs.js");
        if (!File.Exists(file)) return result;
        var profile = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profileFolder));
        foreach (var line in File.ReadAllLines(file))
        {
            var m = MailDirectory.Match(line);
            if (!m.Success) continue;
            var folder = Regex.Unescape(m.Groups[2].Value);
            if (folder.Length < 3 || folder[1] != ':') continue;
            var normal = folder.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            if (normal.StartsWith(profile + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(new Mailbox(m.Groups[1].Value, folder));
        }
        return result;
    }

    /// <summary>
    /// Registers a new folder for an account (absolute and, if inside the
    /// profile, relative "[ProfD]...") - after its folder was moved.
    /// </summary>
    public static bool MoveMailFolder(string profileFolder, string server, string newFolder)
    {
        var file = Path.Combine(profileFolder, "prefs.js");
        if (!File.Exists(file)) return false;
        var profile = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profileFolder));
        string? relative = newFolder.StartsWith(profile + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? "[ProfD]" + newFolder[(profile.Length + 1)..].Replace('\\', '/') : null;
        var lines = File.ReadAllLines(file).Where(z => !z.StartsWith($"user_pref(\"mail.server.{server}.directory-rel\"", StringComparison.OrdinalIgnoreCase)).ToList();
        var abs = $"user_pref(\"mail.server.{server}.directory\", \"{newFolder.Replace(@"\", @"\\")}\");";
        var i = lines.FindIndex(z => z.StartsWith($"user_pref(\"mail.server.{server}.directory\"", StringComparison.OrdinalIgnoreCase));
        if (i < 0) return false;
        lines[i] = abs;
        if (relative is not null) lines.Insert(i + 1, $"user_pref(\"mail.server.{server}.directory-rel\", \"{relative}\");");
        Write(file, string.Join("\n", lines) + "\n");
        return true;
    }

    private static void Write(string file, string content)
    {
        // Through a temporary file: if writing is interrupted, the old file stays.
        var tmp = file + ".dasi";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        File.Move(tmp, file, overwrite: true);
    }

    /// <summary>Where an installation was according to its hash - as far as it is a usual location.</summary>
    public static string? KnownLocation(string key, string folderName, string profile)
    {
        foreach (var location in UsualLocations(folderName, profile))
            if (InstallHash(location).Equals(key, StringComparison.OrdinalIgnoreCase)) return location;
        return null;
    }

    /// <summary>
    /// The usual installation folders: for all users (64 and 32 bit) and for
    /// the user only (AppData\Local). Fixed drive letters, as on the old PC -
    /// regardless of where this PC puts programs.
    /// </summary>
    internal static IEnumerable<string> UsualLocations(string folderName, string profile)
    {
        yield return $@"C:\Program Files\{folderName}";
        yield return $@"C:\Program Files (x86)\{folderName}";
        yield return Path.Combine(profile, "AppData", "Local", folderName);
    }

    // ------------------------------------------------------------ Installations on this PC

    /// <summary>
    /// The program's installation folders on this PC: the usual locations and
    /// those Windows lists under "App Paths" - each only if the executable is
    /// there. Spelled as on disk, because that is what Firefox computes the
    /// hash from.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static List<string> Installations(string exe, string folderName, string profile)
    {
        var locations = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), folderName),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), folderName),
            Path.Combine(profile, "AppData", "Local", folderName),
        };
        var appPaths = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exe}";
        foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
        {
            try
            {
                using var baseFolder = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, view);
                using var k = baseFolder.OpenSubKey(appPaths);
                if (k?.GetValue("") is string p && Path.GetDirectoryName(p.Trim().Trim('"')) is { Length: > 0 } folder)
                    locations.Add(folder);
            }
            catch { /* next one */ }
        }
        return locations.Where(o => o.Length > 0 && File.Exists(Path.Combine(o, exe)))
                   .Select(RealPath)
                   .Distinct(StringComparer.OrdinalIgnoreCase)
                   .ToList();
    }

    /// <summary>
    /// The path as it is on disk - casing and links resolved. Firefox does the
    /// same before computing the hash.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static string RealPath(string folder)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        using var h = CreateFileW(fullPath, 0, 7 /* read, write, delete */, IntPtr.Zero, 3 /* OPEN_EXISTING */,
                                  0x02000000 /* FILE_FLAG_BACKUP_SEMANTICS: folders as well */, IntPtr.Zero);
        if (h.IsInvalid) return fullPath;
        var sb = new StringBuilder(1024);
        var n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
        if (n == 0 || n >= sb.Capacity) return fullPath;
        var real = sb.ToString();
        if (real.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + real[8..];
        if (real.StartsWith(@"\\?\", StringComparison.Ordinal)) return real[4..];
        return real;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder path, uint len, uint flags);
}
