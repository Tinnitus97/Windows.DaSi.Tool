using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using WindowsDaSiTool.Services;

namespace DaSiTests;

internal static partial class Program
{
    private static int _passed, _failed;

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok) { _passed++; Console.WriteLine($"  [OK]   {name}"); }
        else { _failed++; Console.WriteLine($"  [FAIL] {name}{(detail is null ? "" : $"  -> {detail}")}"); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr h, int cmd);
    private static void MaximizeForTest(IntPtr h) => ShowWindow(h, 3);   // SW_MAXIMIZE

    // ---- Helpers for reading back the PNG files we wrote ourselves ----

    private sealed record Chunk(string Type, byte[] Data, bool CrcOk);

    private static uint BigEndian(byte[] b, int o) => (uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]);

    private static System.Collections.Generic.List<Chunk> ReadChunks(byte[] png)
    {
        var list = new System.Collections.Generic.List<Chunk>();
        for (int o = 8; o + 12 <= png.Length;)
        {
            int len = (int)BigEndian(png, o);
            var valueType = System.Text.Encoding.ASCII.GetString(png, o + 4, 4);
            var data = png.AsSpan(o + 8, len).ToArray();
            var crc = BigEndian(png, o + 8 + len);
            list.Add(new Chunk(valueType, data, PngWriter.Crc32(png.AsSpan(o + 4, 4 + len)) == crc));
            o += 12 + len;
        }
        return list;
    }

    /// <summary>Reads exactly the format PngWriter writes: RGB, 8 bit, one filter per row.</summary>
    private static byte[] DecodeOwnPng(byte[] png, out int width, out int height)
    {
        var chunks = ReadChunks(png);
        width = (int)BigEndian(chunks[0].Data, 0); height = (int)BigEndian(chunks[0].Data, 4);
        using var zipped = new MemoryStream(chunks.Where(c => c.Type == "IDAT").SelectMany(c => c.Data).ToArray());
        using var zlib = new System.IO.Compression.ZLibStream(zipped, System.IO.Compression.CompressionMode.Decompress);
        using var raw = new MemoryStream(); zlib.CopyTo(raw);
        var data = raw.ToArray();
        int line = width * 3; var rgb = new byte[line * height];
        for (int y = 0; y < height; y++)
        {
            int filter = data[y * (line + 1)];
            for (int x = 0; x < line; x++)
            {
                byte regValue = data[y * (line + 1) + 1 + x];
                byte leftSide = x >= 3 ? rgb[y * line + x - 3] : (byte)0;
                byte above = y > 0 ? rgb[(y - 1) * line + x] : (byte)0;
                rgb[y * line + x] = filter switch
                {
                    0 => regValue,
                    1 => (byte)(regValue + leftSide),
                    2 => (byte)(regValue + above),
                    _ => throw new InvalidDataException($"filter {filter} is not expected here")
                };
            }
        }
        return rgb;
    }

    public static int Main()
    {
        // As in the program (Program.Main): code page 850 etc. for the output of
        // robocopy, netsh and PrintBrm.
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var root = Path.Combine(Path.GetTempPath(), "dasi-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        // DASI_ONLY=wallpaper: only the real wallpaper test - for the Windows 11
        // runner, where that is exactly what matters.
#if WITH_UIA
        // DASI_ONLY=taskbar: only the trial with the real taskbar.
        if (Environment.GetEnvironmentVariable("DASI_ONLY") == "taskbar")
        {
            TaskbarTrial(root);
            Console.WriteLine($"\nResult: {_passed} passed, {_failed} failed.");
            try { Directory.Delete(root, true); } catch { }
            return _failed == 0 ? 0 : 1;
        }
#endif
        // DASI_ONLY=thunderbird-old/-new, firefox-old/-new: migration with a real Thunderbird or Firefox (CI).
        if (Environment.GetEnvironmentVariable("DASI_ONLY") is "thunderbird-old" or "thunderbird-new" or "firefox-old" or "firefox-new" && OperatingSystem.IsWindows())
        {
            switch (Environment.GetEnvironmentVariable("DASI_ONLY"))
            {
                case "thunderbird-old": ThunderbirdOldPc(); break;
                case "thunderbird-new": ThunderbirdNewPc(); break;
                case "firefox-old": FirefoxOldPc(); break;
                default: FirefoxNewPc(); break;
            }
            Console.WriteLine($"\nResult: {_passed} passed, {_failed} failed.");
            try { Directory.Delete(root, true); } catch { }
            return _failed == 0 ? 0 : 1;
        }
        if (Environment.GetEnvironmentVariable("DASI_ONLY") == "wallpaper")
        {
            if (OperatingSystem.IsWindows()) WallpaperRealCheck(root);
            Console.WriteLine($"\nResult: {_passed} passed, {_failed} failed.");
            try { Directory.Delete(root, true); } catch { }
            return _failed == 0 ? 0 : 1;
        }

        WhatsNewChecks();
        NativeDllsChecks(root);
        DebugLogChecks(root);

        Console.WriteLine("== Evaluating update.json ==");
        var json = """
            {
              "schema": 1,
              "program": {
                "version": "1.2.0",
                "released": "2026-08-17",
                "url": "https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/download/v1.2.0/WindowsDaSiTool.exe",
                "sha256": "AA11BB",
                "notes": "https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/v1.2.0"
              },
              "spaeter_mal_was_neues": { "version": "", "url": "" }
            }
            """;

        var m = UpdateService.Parse(json);
        Check("file is read", m.Success, m.Error);
        Check("version is detected", m.Program.Version == "1.2.0", m.Program.Version);
        Check("address points to the EXE",
            m.Program.Url.EndsWith("/WindowsDaSiTool.exe", StringComparison.Ordinal), m.Program.Url);
        Check("checksum is written in lower case", m.Program.Sha256 == "aa11bb", m.Program.Sha256);
        Check("entry is usable", m.Program.IsUsable);
        Check("an unknown section does not get in the way", m.Success);

        Check("unusable file reports failure", !UpdateService.Parse("{kein json").Success);
        Check("missing values give an empty entry",
            UpdateService.Parse("{}") is { Success: true } empty && !empty.Program.IsUsable);

        Console.WriteLine("\n== Version comparison ==");
        Check("newer version is recognized", UpdateService.IsProgramNewer("1.0.5", "1.1.0"));
        Check("the same version is no update", !UpdateService.IsProgramNewer("1.1.0", "1.1.0"));
        Check("an older version is no update", !UpdateService.IsProgramNewer("1.2.0", "1.1.0"));
        Check("four-part number is compared", UpdateService.IsProgramNewer("1.0.5.0", "1.0.5.1"));
        Check("an unreadable value is no update", !UpdateService.IsProgramNewer("1.0.5", "neu"));
        Check("a beta is older than its final version", UpdateService.IsProgramNewer("1.3.5-beta.1", "1.3.5"));
        Check("a final version is not replaced by its beta", !UpdateService.IsProgramNewer("1.3.5", "1.3.5-beta.1"));
        Check("beta 2 follows beta 1, rc follows beta, beta follows alpha",
            UpdateService.IsProgramNewer("1.3.5-beta.1", "1.3.5-beta.2") && UpdateService.IsProgramNewer("1.3.5-beta.2", "1.3.5-rc.1")
            && UpdateService.IsProgramNewer("1.3.5-alpha.1", "1.3.5-beta.1"));
        Check("a beta is newer than the version before", UpdateService.IsProgramNewer("1.3.0", "1.3.5-beta.1")
            && !UpdateService.IsProgramNewer("1.3.5-beta.1", "1.3.0"));
        Check("the same beta is no update", !UpdateService.IsProgramNewer("1.3.5-beta.1", "1.3.5-BETA1"));
        Check("an unknown suffix or a giant round is no update", !UpdateService.IsProgramNewer("1.3.0", "1.3.5-nightly")
            && !UpdateService.IsProgramNewer("1.3.0", "1.3.5-beta.99999999999") && !UpdateService.IsProgramNewer(null, "1.3.5"));
        Check("readable: 1.3.5-beta.1 -> 1.3.5 Beta 1", UpdateService.Readable("1.3.5-beta.1") == "1.3.5 Beta 1"
            && UpdateService.Readable("1.3.5-rc.2") == "1.3.5 RC 2" && UpdateService.Readable("2.0.0-alpha3") == "2.0.0 Alpha 3"
            && UpdateService.Readable("1.3.0") == "1.3.0", UpdateService.Readable("1.3.5-beta.1"));

        Console.WriteLine("\n== Addresses ==");
        Check("default address points to the right repository",
            UpdateService.DefaultManifestUrl.Contains("Tinnitus97/Windows.DaSi.Tool", StringComparison.Ordinal),
            UpdateService.DefaultManifestUrl);
        Check("default address follows the default branch (HEAD)",
            UpdateService.DefaultManifestUrl.Contains("/HEAD/", StringComparison.Ordinal),
            UpdateService.DefaultManifestUrl);
        Check("release page is right",
            UpdateService.ReleasesPageUrl.EndsWith("/releases", StringComparison.Ordinal));
        Check("without an override the default applies",
            UpdateService.ResolveManifestUrl(root) == UpdateService.DefaultManifestUrl);

        File.WriteAllText(Path.Combine(root, "Update-Url.txt"),
            "# eigener Spiegel\nhttps://intern.example.test/dasi/update.json\n");
        Check("the stored address is used",
            UpdateService.ResolveManifestUrl(root) == "https://intern.example.test/dasi/update.json",
            UpdateService.ResolveManifestUrl(root));

        Console.WriteLine("\n== Working folder and checksum ==");
        Check("own working folder under TEMP",
            UpdateService.WorkFolder == Path.Combine(Path.GetTempPath(), "WindowsDaSiTool-Update"),
            UpdateService.WorkFolder);

        var file = Path.Combine(root, "summe.txt");
        File.WriteAllText(file, "abc");
        Check("SHA256 is computed correctly",
            UpdateService.ComputeSha256(file)
                == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            UpdateService.ComputeSha256(file));

        Console.WriteLine("\n== Swap script ==");
        var fresh = Path.Combine(root, "neu", "WindowsDaSiTool.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(fresh)!);
        File.WriteAllText(fresh, "x");
        var target = Path.Combine(root, "WindowsDaSiTool.exe");

        var script = UpdateService.WriteUpdateScript(fresh, target);
        var content = File.ReadAllText(script);
        Check("script was written", File.Exists(script));
        Check("script lives in its own working folder",
            script.StartsWith(UpdateService.WorkFolder, StringComparison.OrdinalIgnoreCase), script);
        // The wait uses the file lock: move is repeated until it works.
        Check("script repeats the swap as long as the file is locked",
            content.Contains("goto replace", StringComparison.Ordinal)
            && content.Contains("ping -n 2", StringComparison.Ordinal));
        Check("script deletes itself and ends in the same line",
            content.Contains("(goto) 2>nul & del \"%~f0\" >nul 2>&1 & exit /b 0", StringComparison.Ordinal));
        Check("script needs neither a for loop nor tasklist (used to always run 60 s)",
            !content.Contains("for /l", StringComparison.OrdinalIgnoreCase)
            && !content.Contains("tasklist", StringComparison.OrdinalIgnoreCase));
        Check("script replaces the file", content.Contains("move /y", StringComparison.Ordinal));
        Check("script restarts afterwards", content.Contains("start \"\"", StringComparison.Ordinal));
        // The error branch used to end with "pause" - in a window that never
        // appeared because of CreateNoWindow. cmd then waited invisibly forever.
        Check("script reports a failure visibly (Notepad instead of pause)",
            content.Contains("errorlevel", StringComparison.Ordinal)
            && content.Contains("notepad.exe", StringComparison.Ordinal)
            && !content.Split('\n').Select(z => z.Trim())
                    .Where(z => !z.StartsWith("rem", StringComparison.OrdinalIgnoreCase))
                    .Any(z => z.Equals("pause", StringComparison.OrdinalIgnoreCase)
                              || z.StartsWith("pause ", StringComparison.OrdinalIgnoreCase)));
        Check("on failure the script starts the previous version again",
            content.Split(":failed")[1].Contains("start \"\" \"%~2\"", StringComparison.Ordinal));

        // The core of the bug: paths with umlauts must not be in the file.
        var umlautNew = Path.Combine(root, "Jürgen Müller", "neu", "WindowsDaSiTool.exe");
        var umlautTarget = Path.Combine(root, "Björn Öztürk", "WindowsDaSiTool.exe");
        var scriptU = UpdateService.WriteUpdateScript(umlautNew, umlautTarget);
        var bytes = File.ReadAllBytes(scriptU);
        Check("script contains only ASCII, even with umlauts in the path",
            bytes.All(b => b < 0x80), $"{bytes.Count(b => b >= 0x80)} non-ASCII bytes");
        Check("script has no BOM",
            !(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF));
        Check("the paths are not in the file, they come as arguments",
            !File.ReadAllText(scriptU).Contains("Müller", StringComparison.Ordinal)
            && File.ReadAllText(scriptU).Contains("%~1", StringComparison.Ordinal)
            && File.ReadAllText(scriptU).Contains("%~2", StringComparison.Ordinal));

        var start = UpdateService.BuildUpdateStart(scriptU, umlautNew, umlautTarget);
        Check("the call passes both paths through unharmed",
            start.Arguments.Contains(umlautNew, StringComparison.Ordinal)
            && start.Arguments.Contains(umlautTarget, StringComparison.Ordinal), start.Arguments);
        Check("the call stays invisible", start.CreateNoWindow && !start.UseShellExecute);

        var note = Path.Combine(UpdateService.WorkFolder, UpdateService.FailureNoteFileName);
        var noteText = File.Exists(note) ? File.ReadAllText(note) : "";
        Check("the explanation for the failure case names both paths",
            noteText.Contains(umlautNew, StringComparison.Ordinal)
            && noteText.Contains(umlautTarget, StringComparison.Ordinal));
        var noteBytes = File.Exists(note) ? File.ReadAllBytes(note) : Array.Empty<byte>();
        Check("the explanation has a BOM so that Notepad shows the umlauts",
            noteBytes.Length >= 3 && noteBytes[0] == 0xEF && noteBytes[1] == 0xBB && noteBytes[2] == 0xBF);

        UpdateService.CleanUp();
        Check("working folder can be cleaned up", !Directory.Exists(UpdateService.WorkFolder));

        // ================================================================
        // Detect cloud providers
        // ================================================================
        Console.WriteLine("\n== Detecting cloud providers ==");

        var profile = Path.Combine(root, "Profil");
        foreach (var d in new[]
                 {
                     "OneDrive",                 // exact name
                     "OneDrive - Muster GmbH",   // company account, prefix pattern
                     "Dropbox",
                     "HiDrive",                  // STRATO
                     "Nextcloud",
                     "Dokumente",                // no cloud
                     "Desktop",                  // no cloud
                     "AppData"                   // no cloud
                 })
        {
            Directory.CreateDirectory(Path.Combine(profile, d));
        }

        var clouds = CloudProviders.Detect(profile);
        var names = clouds.Select(c => Path.GetFileName(c.Path)).OrderBy(n => n).ToArray();

        Check("all five cloud folders found", clouds.Count == 5, string.Join(", ", names));
        Check("OneDrive with a company name is detected",
            names.Contains("OneDrive - Muster GmbH"));
        Check("OneDrive without a suffix is detected", names.Contains("OneDrive"));
        Check("STRATO HiDrive is named as the provider",
            clouds.Any(c => c.Provider == "STRATO HiDrive"));
        Check("ordinary folders stay untouched",
            !names.Contains("Dokumente") && !names.Contains("Desktop") && !names.Contains("AppData"));
        Check("every folder is reported only once",
            names.Length == names.Distinct().Count());

        var summary = CloudProviders.Summarize(clouds);
        Check("summary names every provider once",
            summary.Split(", ").Length == summary.Split(", ").Distinct().Count(), summary);
        Check("summary names OneDrive", summary.Contains("OneDrive", StringComparison.Ordinal), summary);

        Check("a profile that does not exist returns an empty list",
            CloudProviders.Detect(Path.Combine(root, "gibt-es-nicht")).Count == 0);
        Check("an empty path returns an empty list",
            CloudProviders.Detect("").Count == 0);

        Console.WriteLine("\n== Writing cloud folders back: next to the original folder ==");
        Check("OneDrive -> OneDrive_wiederhergestellt",
            CloudProviders.RestoredFolderName("OneDrive") == "OneDrive_wiederhergestellt");
        Check("company account keeps its full name",
            CloudProviders.RestoredFolderName("OneDrive - Muster GmbH") == "OneDrive - Muster GmbH_wiederhergestellt");
        Check("HiDrive -> HiDrive_wiederhergestellt",
            CloudProviders.RestoredFolderName("HiDrive") == "HiDrive_wiederhergestellt");

        // After a restore, original and copy sit side by side.
        var after = Path.Combine(root, "ProfilNachWiederherstellung");
        foreach (var d in new[] { "OneDrive", "OneDrive_wiederhergestellt", "HiDrive_WIEDERHERGESTELLT", "Dropbox_wiederhergestellt", "Dokumente" })
            Directory.CreateDirectory(Path.Combine(after, d));
        var cloudsAfter = CloudProviders.Detect(after).Select(c => Path.GetFileName(c.Path)).ToArray();
        Check("the restored copy does NOT count as a cloud folder",
            !cloudsAfter.Any(CloudProviders.IsRestoredCopy), string.Join(", ", cloudsAfter));
        Check("case of the suffix does not matter",
            !cloudsAfter.Contains("HiDrive_WIEDERHERGESTELLT"));
        Check("the real cloud folder next to it is still detected",
            cloudsAfter.SequenceEqual(new[] { "OneDrive" }), string.Join(", ", cloudsAfter));
        var afterOff = ProfileExcludes.Build(after);
        Check("next backup: the copy is backed up too, only the cloud folder stays out",
            afterOff.Contains(Path.Combine(after, "OneDrive"))
            && !afterOff.Contains(Path.Combine(after, "OneDrive_wiederhergestellt"))
            && !afterOff.Contains(Path.Combine(after, "Dropbox_wiederhergestellt")));

        // ================================================================
        // What the profile backup leaves out
        // ================================================================
        Console.WriteLine("\n== Exclusion list for the user profile ==");

        static bool Has(System.Collections.Generic.List<string> list, string profile, string rel)
            => list.Contains(Path.Combine(profile, rel), StringComparer.OrdinalIgnoreCase);

        var defaultValue = ProfileExcludes.Build(profile);
        Check("default: AppData stays out", Has(defaultValue, profile, "AppData"));
        Check("default: cloud folders stay out",
            Has(defaultValue, profile, "Dropbox") && Has(defaultValue, profile, "OneDrive - Muster GmbH"));
        Check("default: junctions stay out",
            Has(defaultValue, profile, "Anwendungsdaten") && Has(defaultValue, profile, "Eigene Dateien"));

        var withAppData = ProfileExcludes.Build(profile, includeAppData: true);
        Check("AppData on: AppData is no longer excluded",
            !Has(withAppData, profile, "AppData"));
        Check("AppData on: the caches stay out anyway",
            Has(withAppData, profile, @"AppData\Local\Temp")
            && Has(withAppData, profile, @"AppData\Local\Microsoft\Windows\INetCache"));
        Check("AppData on: cloud folders stay out unchanged",
            Has(withAppData, profile, "Dropbox"));

        var withCloud = ProfileExcludes.Build(profile, includeCloud: true);
        Check("cloud on: no cloud folder excluded any more",
            !Has(withCloud, profile, "Dropbox")
            && !Has(withCloud, profile, "OneDrive")
            && !Has(withCloud, profile, "Nextcloud"));
        Check("cloud on: AppData stays out unchanged",
            Has(withCloud, profile, "AppData"));

        var both = ProfileExcludes.Build(profile, includeAppData: true, includeCloud: true);
        Check("both on: neither AppData nor cloud excluded",
            !Has(both, profile, "AppData") && !Has(both, profile, "Dropbox"));
        Check("both on: junctions and caches stay out",
            Has(both, profile, "Anwendungsdaten") && Has(both, profile, @"AppData\Local\Temp"));

        Check("the list contains no duplicates",
            both.Count == both.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        Console.WriteLine("\n== User profile: unticking single folders (\"Anpassen ...\") ==");
        var pf = Path.Combine(root, "ProfilOrdner");
        foreach (var f in new[] { "Videos", "Documents", "Desktop", "Downloads", Path.Combine("AppData", "Roaming"), "Spiele", "Eigene Sachen", "Anwendungsdaten", "OneDrive", "Links" })
            Directory.CreateDirectory(Path.Combine(pf, f));
        File.WriteAllText(Path.Combine(pf, "notiz.txt"), "x");
        var listed = ProfileFolders.List(pf).Select(e => e.Name).ToList();
        Check("profile folders: Windows' own first, in Explorer's order, then the others - without AppData, cloud, junctions and files",
            listed.SequenceEqual(new[] { "Desktop", "Documents", "Downloads", "Videos", "Eigene Sachen", "Spiele" }), string.Join(", ", listed));
        Check("profile folders: full paths", ProfileFolders.List(pf)[1].Path == Path.Combine(pf, "Documents"));
        Check("profile folders: no profile, no list", ProfileFolders.List(Path.Combine(root, "gibt-es-nicht")).Count == 0 && ProfileFolders.List("").Count == 0);
        Check("profile folders: shown as Explorer names them",
            ProfileFolders.Display("Documents") == "Dokumente" && ProfileFolders.Display("saved games") == "Gespeicherte Spiele"
            && ProfileFolders.Display("Pictures") == "Bilder" && ProfileFolders.Display("Eigene Sachen") == "Eigene Sachen");
        Localizer.I.Lang = AppLang.En;
        Check("profile folders: in English as they are called", ProfileFolders.Display("Documents") == "Documents");
        Localizer.I.Lang = AppLang.De;
        var withLeftOut = ProfileExcludes.Build(pf, leftOut: new[] { "Downloads", "Videos" });
        Check("unticked folders: left out, everything else as before",
            Has(withLeftOut, pf, "Downloads") && Has(withLeftOut, pf, "Videos") && !Has(withLeftOut, pf, "Documents")
            && withLeftOut.Count == ProfileExcludes.Build(pf).Count + 2);
        var odd = ProfileExcludes.Build(pf, leftOut: new[] { "..", ".", @"..\Fremd", "a/b", "C:", " Videos", "", "   " });
        Check("unticked folders: nothing that leads outside the profile", odd.Count == ProfileExcludes.Build(pf).Count, string.Join(" | ", odd));
        Check("folder name: plain names only",
            ProfileExcludes.IsFolderName("Downloads") && ProfileExcludes.IsFolderName("Eigene Sachen") && ProfileExcludes.IsFolderName(".vscode")
            && !ProfileExcludes.IsFolderName(null) && !ProfileExcludes.IsFolderName("..") && !ProfileExcludes.IsFolderName(@"a\b")
            && !ProfileExcludes.IsFolderName("Videos ") && !ProfileExcludes.IsFolderName("D:"));
        Check("unticked desktop: its icons are not in the profile backup any more",
            BackupService.DesktopCoverage(pf, "", true, false, false).Coverage == DesktopFiles.Coverage.InBackup
            && BackupService.DesktopCoverage(pf, "", true, false, false, new[] { "Desktop" }).Coverage != DesktopFiles.Coverage.InBackup);

        // ================================================================
        // Is the target inside the source profile? (used to be a plain prefix comparison)
        // ================================================================
        Console.WriteLine("\n== Target inside the source directory ==");
        var sessionUser = Path.Combine(root, "Users");
        var max = Path.Combine(sessionUser, "Max");
        Check("Maximilian is NOT inside Max (the old bug)",
            !ProfileExcludes.IsInside(Path.Combine(sessionUser, "Maximilian", "Backup"), max));
        Check("a subfolder of Max is inside Max",
            ProfileExcludes.IsInside(Path.Combine(max, "Backup", "Benutzerprofil"), max));
        Check("Max itself counts as inside",
            ProfileExcludes.IsInside(max, max));
        Check("a trailing separator does not get in the way",
            ProfileExcludes.IsInside(Path.Combine(max, "x"), max + Path.DirectorySeparatorChar));
        Check("case does not count",
            ProfileExcludes.IsInside(Path.Combine(max, "x").ToUpperInvariant(), max.ToLowerInvariant()));
        Check("a neighboring folder is not inside",
            !ProfileExcludes.IsInside(Path.Combine(sessionUser, "Anna"), max));
        Check("empty values are not inside anything",
            !ProfileExcludes.IsInside("", max) && !ProfileExcludes.IsInside(max, ""));

        // ================================================================
        // When does an action count as failed?
        // ================================================================
        Console.WriteLine("\n== Progress lines stay out of the log file ==");
        Check("robocopy's percentages are progress lines",
            ActionOutcome.IsProgressLine("  0%  ") && ActionOutcome.IsProgressLine("100%") && ActionOutcome.IsProgressLine(" 12.5%")
            && ActionOutcome.IsProgressLine("99,9 % "));
        Check("lines with more than a percentage are kept",
            !ActionOutcome.IsProgressLine("[INFO] 50% erledigt") && !ActionOutcome.IsProgressLine("    Neue Datei 67 C:\\a.txt")
            && !ActionOutcome.IsProgressLine("0%\n100%") && !ActionOutcome.IsProgressLine("1000%") && !ActionOutcome.IsProgressLine("")
            && !ActionOutcome.IsProgressLine(null) && !ActionOutcome.IsProgressLine("%"));

        Console.WriteLine("\n== Error lines in the log ==");
        Check("[FEHLER] at the start of the line counts",
            ActionOutcome.IsErrorLine("[FEHLER] Robocopy Fehlercode: 16"));
        Check("[ERROR] in English mode counts",
            ActionOutcome.IsErrorLine("[ERROR] Robocopy error code: 16"));
        Check("indented package error counts",
            ActionOutcome.IsErrorLine("    -> [FEHLER] Paket wurde im Winget-Katalog nicht gefunden."));
        Check("with a leading line break counts",
            ActionOutcome.IsErrorLine("\r\n[FEHLER] Aktion abgebrochen"));
        Check("robocopy's own line without brackets does NOT count",
            !ActionOutcome.IsErrorLine("2026/11/05 10:00:00 FEHLER 32 (0x00000020) Datei wird kopiert"));
        Check("[WARNUNG] is not a failure",
            !ActionOutcome.IsErrorLine("[WARNUNG] Es konnte kein aktuelles Hintergrundbild gefunden werden"));
        Check("[ERFOLG] is not a failure",
            !ActionOutcome.IsErrorLine("[ERFOLG] Benutzerprofil gesichert."));
        Check("empty line is not a failure",
            !ActionOutcome.IsErrorLine("") && !ActionOutcome.IsErrorLine(null));

        // ================================================================
        // Desktop screenshot: write PNG, compare profile, black image
        // ================================================================
        Console.WriteLine("\n== Own backup folder ==");
        var moment = new DateTime(2026, 11, 10, 8, 5, 0);
        Check("name: DASI_<computer>_DD_MM_YYYY - only the date, with leading zeros",
            BackupTarget.FolderName("DESKTOP-7K4Q2M", moment) == "DASI_DESKTOP-7K4Q2M_10_11_2026",
            BackupTarget.FolderName("DESKTOP-7K4Q2M", moment));
        Check("invalid characters in the computer name become _",
            BackupTarget.FolderName("PC:1/2*?", moment) == "DASI_PC_1_2___10_11_2026",
            BackupTarget.FolderName("PC:1/2*?", moment));
        Check("without a computer name: PC",
            BackupTarget.FolderName("  ", moment) == "DASI_PC_10_11_2026");
        Check("same folder in the morning and in the evening",
            BackupTarget.FolderName("PC", new DateTime(2026, 11, 10, 18, 45, 0)) == BackupTarget.FolderName("PC", moment));

        var drive = Path.Combine(root, "G");
        Directory.CreateDirectory(drive);
        Check("on: folder under the chosen target",
            BackupTarget.Resolve(drive, true, "PC", moment) == Path.Combine(drive, "DASI_PC_10_11_2026"));
        Check("off: directly into the chosen target",
            BackupTarget.Resolve(drive, false, "PC", moment) == drive);
        var alreadyDasi = Path.Combine(drive, "DASI_ALTPC_01_10_2026");
        Check("if the target is already a DASI folder, the backup goes INTO it (no new folder)",
            BackupTarget.Resolve(alreadyDasi, true, "PC", moment) == alreadyDasi,
            BackupTarget.Resolve(alreadyDasi, true, "PC", moment));
        var oldVersion = Path.Combine(drive, "DASI_PC_09_11_2026_18_45");
        Check("a folder of the old version with a time is reused too",
            BackupTarget.Resolve(oldVersion, true, "PC", moment) == oldVersion);
        Check("off: a DASI folder stays as it is as well",
            BackupTarget.Resolve(alreadyDasi, false, "PC", moment) == alreadyDasi);

        // A self-named folder with a backup inside it.
        var ownName = Path.Combine(drive, "Sicherung Max");
        Directory.CreateDirectory(Path.Combine(ownName, "Benutzerprofil", "Documents"));
        Check("folder with a backup inside (without a DASI name): into it as well",
            BackupTarget.Resolve(ownName, true, "PC", moment) == ownName);
        var reportOnly = Path.Combine(drive, "Nur Protokoll");
        Directory.CreateDirectory(reportOnly);
        File.WriteAllText(Path.Combine(reportOnly, "Sicherung-Protokoll_PC_2026-11-10_08-05.txt"), "x");
        Check("a report of the tool is enough as a sign of a backup",
            BackupTarget.IsBackupFolder(reportOnly) && BackupTarget.Resolve(reportOnly, true, "PC", moment) == reportOnly);
        var withoutBackup = Path.Combine(drive, "Leer");
        Directory.CreateDirectory(withoutBackup);
        File.WriteAllText(Path.Combine(withoutBackup, "Notiz.txt"), "x");
        Check("folder without a backup: new DASI folder below it",
            BackupTarget.Resolve(withoutBackup, true, "PC", moment) == Path.Combine(withoutBackup, "DASI_PC_10_11_2026"));

        Check("computer from the folder name", BackupTarget.MachineOf(alreadyDasi) == "ALTPC"
            && BackupTarget.MachineOf(oldVersion) == "PC"
            && BackupTarget.MachineOf(@"G:\DASI_DESKTOP-7K4Q2M_10_11_2026\") == "DESKTOP-7K4Q2M"
            && BackupTarget.MachineOf(@"G:\DASI_PC_MIT_UNTERSTRICH_10_11_2026") == "PC_MIT_UNTERSTRICH",
            BackupTarget.MachineOf(@"G:\DASI_PC_MIT_UNTERSTRICH_10_11_2026"));
        Check("no computer for other names", BackupTarget.MachineOf(ownName) is null && BackupTarget.MachineOf("DASI_x") is null);
        Check("computer name in the folder as in the comparison", BackupTarget.SafeMachineName("PC:1") == "PC_1");

        Check("also with a trailing separator and lower case",
            BackupTarget.IsOwnFolder(@"G:\dasi_pc_10_11_2026\") && BackupTarget.IsOwnFolder("/mnt/g/DASI_PC_x/"));
        Check("drive root is not a DASI folder",
            !BackupTarget.IsOwnFolder(@"G:\") && !BackupTarget.IsOwnFolder(""));
        Check("a folder that merely contains DASI does not count",
            !BackupTarget.IsOwnFolder(@"G:\Backup_DASI_alt"));
        Check("empty target stays empty", BackupTarget.Resolve("", true, "PC", moment) == "");

        Console.WriteLine("\n== Writing PNG ==");
        Check("CRC-32 matches the reference value (\"123456789\" -> CBF43926)",
            PngWriter.Crc32("123456789"u8) == 0xCBF43926u, PngWriter.Crc32("123456789"u8).ToString("X8"));

        // 3 x 2 pixels, Windows order B, G, R, A.
        byte[] small =
        {
            0, 0, 255, 255,    0, 255, 0, 255,    255, 0, 0, 255,      // red, green, blue
            255, 255, 255, 255, 10, 20, 30, 0,    128, 128, 128, 255   // white, (30,20,10), gray
        };
        var png = PngWriter.EncodeBgra(3, 2, small);
        Check("starts with the PNG signature",
            png.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }));
        var chunks = ReadChunks(png);
        Check("chunks in the right order (IHDR, IDAT, IEND)",
            string.Join(",", chunks.Select(c => c.Type)) == "IHDR,IDAT,IEND", string.Join(",", chunks.Select(c => c.Type)));
        Check("every checksum is right", chunks.All(c => c.CrcOk));
        var header = chunks[0].Data;
        Check("header: 3 x 2, 8 bit, RGB",
            BigEndian(header, 0) == 3 && BigEndian(header, 4) == 2 && header[8] == 8 && header[9] == 2);
        var rgb = DecodeOwnPng(png, out var bw, out var bh);
        Check("read back: every pixel is right (channel order swapped, alpha dropped)",
            bw == 3 && bh == 2 && rgb.SequenceEqual(new byte[]
            {
                255, 0, 0,    0, 255, 0,    0, 0, 255,
                255, 255, 255, 30, 20, 10,  128, 128, 128
            }), string.Join(" ", rgb));

        // A larger image with a gradient: checks the filter across many rows.
        int gw = 257, gh = 64;
        var gradient = new byte[gw * gh * 4];
        for (int i = 0; i < gw * gh; i++) { gradient[i * 4] = (byte)i; gradient[i * 4 + 1] = (byte)(i / 7); gradient[i * 4 + 2] = (byte)(255 - i); }
        var rgb2 = DecodeOwnPng(PngWriter.EncodeBgra(gw, gh, gradient), out _, out _);
        bool allEqual = true;
        for (int i = 0; i < gw * gh && allEqual; i++)
            allEqual = rgb2[i * 3] == gradient[i * 4 + 2] && rgb2[i * 3 + 1] == gradient[i * 4 + 1] && rgb2[i * 3 + 2] == gradient[i * 4];
        Check("257 x 64 with a gradient: lossless", allEqual);

        bool tooShort = false;
        try { PngWriter.EncodeBgra(3, 2, new byte[10]); } catch (ArgumentException) { tooShort = true; }
        Check("too few pixels are rejected", tooShort);

        Console.WriteLine("\n== Restoring into another profile (Besitzer -> Anwender) ==");
        {
            const string targetUserProfile = @"C:\Users\Anwender";
            Check("path in the backed-up profile goes into the target profile",
                ProfilePaths.MapIntoProfile(@"C:\Users\Besitzer\AppData\Roaming\Microsoft\Windows\Themes\TranscodedWallpaper", @"C:\Users\Besitzer", targetUserProfile)
                == @"C:\Users\Anwender\AppData\Roaming\Microsoft\Windows\Themes\TranscodedWallpaper");
            Check("older backup without a recorded profile: C:\\Users\\<name> is detected",
                ProfilePaths.MapIntoProfile(@"C:\Users\Besitzer\Pictures\Urlaub.jpg", null, targetUserProfile) == @"C:\Users\Anwender\Pictures\Urlaub.jpg");
            Check("case does not matter",
                ProfilePaths.MapIntoProfile(@"c:\users\besitzer\Pictures\a.jpg", @"C:\Users\Besitzer", targetUserProfile) == @"C:\Users\Anwender\Pictures\a.jpg");
            Check("profile in another location (D:\\Profile\\Besitzer)",
                ProfilePaths.MapIntoProfile(@"D:\Profile\Besitzer\Bilder\a.jpg", @"D:\Profile\Besitzer", targetUserProfile) == @"C:\Users\Anwender\Bilder\a.jpg");
            Check("\"Besitzer2\" is not inside \"Besitzer\" - still ends up in the target profile",
                ProfilePaths.MapIntoProfile(@"C:\Users\Besitzer2\x.jpg", @"C:\Users\Besitzer", targetUserProfile) == @"C:\Users\Anwender\x.jpg");
            Check("outside every profile (C:\\Windows\\Web): no profile path",
                ProfilePaths.MapIntoProfile(@"C:\Windows\Web\Wallpaper\Windows\img0.jpg", @"C:\Users\Besitzer", targetUserProfile) is null);
            Check("empty values: no profile path",
                ProfilePaths.MapIntoProfile(null, null, targetUserProfile) is null && ProfilePaths.MapIntoProfile("", null, targetUserProfile) is null
                && ProfilePaths.MapIntoProfile(@"C:\Users\Besitzer\a", null, "") is null);
            Check("no result ever contains the old user name",
                new[] { @"C:\Users\Besitzer\Pictures\a.jpg", @"C:\Users\Besitzer\AppData\Local\b", @"C:\Users\Besitzer\Desktop\c.lnk" }
                    .All(p => ProfilePaths.MapIntoProfile(p, null, targetUserProfile)?.Contains("Besitzer") == false));

            var backUp = ProfileExcludes.BackupSwitches();
            Check("backup: no /XA any more (it left out hidden and system files without a message)",
                !backUp.Any(s => s.StartsWith("/XA", StringComparison.OrdinalIgnoreCase)), string.Join(" ", backUp));
            Check("backup: registry files deliberately left out with /XF",
                backUp.SkipWhile(s => s != "/XF").Skip(1).Take(ProfileExcludes.RegistryHiveFiles.Length)
                       .SequenceEqual(ProfileExcludes.RegistryHiveFiles));
            Check("backup: reparse points stay out (/XJ), one attempt per file (/R:0)",
                backUp.Contains("/XJ") && backUp.Contains("/R:0") && backUp.Contains("/MIR"));
            var isRestore = ProfileExcludes.RestoreSwitches();
            Check("writing back: /COPY:DAT instead of /COPYALL - the rights come from the target profile",
                isRestore.Contains("/COPY:DAT") && !isRestore.Any(s => s.StartsWith("/COPYALL", StringComparison.OrdinalIgnoreCase)
                                                                 || s.StartsWith("/SEC", StringComparison.OrdinalIgnoreCase)),
                string.Join(" ", isRestore));
            Check("writing back: registry files are never overwritten, also from old backups",
                isRestore.SkipWhile(s => s != "/XF").Skip(1).Take(ProfileExcludes.RegistryHiveFiles.Length)
                       .SequenceEqual(ProfileExcludes.RegistryHiveFiles));
        }

        Console.WriteLine("\n== Links in the profile that point outside ==");
        {
            var lp = Path.Combine(root, "links", "Besitzer");
            var outer = Path.Combine(root, "links", "D-Laufwerk", "Spiele");
            foreach (var d in new[] { Path.Combine(lp, "Documents", "Normal"), Path.Combine(lp, "Pictures"),
                                      Path.Combine(lp, "AppData", "Local"), Path.Combine(lp, "OneDrive"), outer })
                Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(outer, "spielstand.sav"), "x");
            bool leftOk = true;
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(lp, "Documents", "Spiele"), outer);                        // pointing outside
                Directory.CreateSymbolicLink(Path.Combine(lp, "Documents", "Eigene Bilder"), Path.Combine(lp, "Pictures")); // into the profile
                Directory.CreateSymbolicLink(Path.Combine(lp, "AppData", "Local", "Verlauf"), outer);                // in AppData
                Directory.CreateSymbolicLink(Path.Combine(lp, "OneDrive", "Extern"), outer);                          // in an excluded folder
            }
            catch (Exception ex) { leftOk = false; Console.WriteLine($"         (symbolic links not possible here: {ex.Message})"); }
            if (leftOk)
            {
                var found = ProfileLinks.FindOutsideLinks(lp, new[] { Path.Combine(lp, "OneDrive") }, out var cancelled);
                Check("link pointing outside is reported, with its target",
                    found.Count == 1 && found[0].Path.EndsWith("Spiele") && Path.GetFullPath(found[0].Target) == Path.GetFullPath(outer),
                    string.Join(" | ", found.Select(g => $"{g.Path} -> {g.Target}")));
                Check("link into the profile (like \"Eigene Bilder\") is not reported",
                    !found.Any(g => g.Path.EndsWith("Eigene Bilder")));
                // Relative to the profile: on Windows the test folder itself lives in
                // ...\AppData\Local\Temp - the full path would always contain "AppData".
                Check("AppData and left-out folders are not searched",
                    !found.Select(g => Path.GetRelativePath(lp, g.Path))
                             .Any(r => r.StartsWith("AppData", StringComparison.OrdinalIgnoreCase)
                                       || r.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase)),
                    string.Join(" | ", found.Select(g => Path.GetRelativePath(lp, g.Path))));
                Check("not cancelled", !cancelled);
            }
            Check("profile that does not exist: empty list",
                ProfileLinks.FindOutsideLinks(Path.Combine(root, "gibt-es-nicht"), Array.Empty<string>(), out _).Count == 0);
        }

        Console.WriteLine("\n== Opera: all editions ==");
        {
            var os = Path.Combine(root, "opera", "Besitzer", "AppData", "Roaming", "Opera Software");
            void Profile(string folder, string file)
            {
                var p = Path.Combine(os, folder, file);
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllText(p, "{}");
            }
            Profile("Opera Stable", "Local State");
            Profile("Opera GX Stable", "Preferences");
            Profile("Opera Beta", Path.Combine("Default", "Bookmarks"));   // newer editions: profile in "Default"
            Directory.CreateDirectory(Path.Combine(os, "Opera Crash Reports"));  // no profile
            Profile("Fremd", "Local State");                                   // no Opera folder
            var found = AppCatalog.Opera.Variants(os);
            Check("Opera, Opera Beta and Opera GX are found, by display name",
                found.SequenceEqual(new[] { "Opera Stable", "Opera Beta", "Opera GX Stable" }), string.Join(", ", found));
            Check("folders without profile files and other folders not",
                !found.Contains("Opera Crash Reports") && !found.Contains("Fremd"));
            Check("display names without \"Stable\"",
                AppCatalog.Opera.DisplayName("Opera GX Stable") == "Opera GX" && AppCatalog.Opera.DisplayName("Opera Stable") == "Opera"
                && AppCatalog.Opera.DisplayName("Opera Beta") == "Opera Beta");
            Check("winget packages for Opera and Opera GX, none otherwise",
                AppCatalog.Opera.WingetId("Opera Stable") == "Opera.Opera" && AppCatalog.Opera.WingetId("Opera GX Stable") == "Opera.OperaGX"
                && AppCatalog.Opera.WingetId("Opera Developer") is null);
            Check("without folders: no edition", AppCatalog.Opera.Variants(Path.Combine(root, "gibt-es-nicht")).Count == 0);
            Check("catalog path: parts appended one by one",
                AppCatalog.PathIn(Path.Combine(root, "x"), @"AppData\Roaming\Opera Software") == Path.Combine(root, "x", "AppData", "Roaming", "Opera Software"));
        }

        Console.WriteLine("\n== Availability of the items ==");
        {
            // The CI machines have no Wi-Fi - for these tests there is one.
            AppCatalog.HasWifiAdapter = () => true;
            // Backup: profile with Firefox and Opera, without the other programs.
            var pr = Path.Combine(root, "verf", "Besitzer");
            Directory.CreateDirectory(AppCatalog.PathIn(pr, AppCatalog.Firefox.ProfileRel));
            var gx = Path.Combine(AppCatalog.PathIn(pr, AppCatalog.Opera.Rel), "Opera GX Stable");
            Directory.CreateDirectory(gx);
            File.WriteAllText(Path.Combine(gx, "Local State"), "{}");

            Check("backup: Firefox and Opera enabled",
                AppCatalog.ForBackup(BackupItem.Firefox, pr) is null && AppCatalog.ForBackup(BackupItem.Opera, pr) is null);
            var reason = AppCatalog.ForBackup(BackupItem.Chrome, pr);
            Check("backup: Chrome locked, with reason and location",
                reason is { } g1 && g1.De.StartsWith("Chrome ist bei diesem Benutzer nicht eingerichtet") && g1.De.Contains("Chrome"), reason?.De);
            Check("backup: Edge, Brave, Thunderbird locked",
                new[] { BackupItem.Edge, BackupItem.Brave, BackupItem.Thunderbird }.All(p => AppCatalog.ForBackup(p, pr) is not null));
            Check("backup: everything else is never locked",
                new[] { BackupItem.Profile, BackupItem.AppData, BackupItem.Cloud, BackupItem.Winget, BackupItem.Wlan, BackupItem.Printer, BackupItem.Design, BackupItem.DesktopShot }
                    .All(p => AppCatalog.ForBackup(p, pr) is null));
            Check("backup: without an (existing) profile nothing is locked",
                AppCatalog.ForBackup(BackupItem.Chrome, "") is null && AppCatalog.ForBackup(BackupItem.Chrome, Path.Combine(root, "gibt-es-nicht")) is null);

            // Restore: empty backup - everything locked.
            var bkp = Path.Combine(root, "verf", "Sicherung");
            Directory.CreateDirectory(bkp);
            Check("restore: an empty backup locks every item",
                Enum.GetValues<BackupItem>().All(p => AppCatalog.ForRestore(p, bkp) is not null),
                string.Join(", ", Enum.GetValues<BackupItem>().Where(p => AppCatalog.ForRestore(p, bkp) is null)));
            Check("restore: folder without any backup - one shared notice",
                Enum.GetValues<BackupItem>().All(p => AppCatalog.ForRestore(p, bkp)?.De.StartsWith("Der gewählte Ordner enthält keine Sicherung") == true),
                AppCatalog.ForRestore(BackupItem.Wlan, bkp)?.De);
            // Typical case: the folder above the backups is selected.
            Directory.CreateDirectory(Path.Combine(bkp, "..", "Ueber", "DASI_PC_11_11_2026_17_55", "Benutzerprofil"));
            Check("restore: the folder above the backups is not a backup either",
                AppCatalog.ForRestore(BackupItem.Profile, Path.Combine(root, "verf", "Ueber"))?.De.StartsWith("Der gewählte Ordner enthält keine Sicherung") == true);

            // Fill it step by step.
            Directory.CreateDirectory(Path.Combine(bkp, "Benutzerprofil", "Documents"));
            Check("restore: reason names what is missing",
                AppCatalog.ForRestore(BackupItem.Wlan, bkp)?.De == "Die gewählte Sicherung enthält keine WLAN-Profile.",
                AppCatalog.ForRestore(BackupItem.Wlan, bkp)?.De);
            Directory.CreateDirectory(Path.Combine(bkp, "Firefox-Profil"));
            Directory.CreateDirectory(Path.Combine(bkp, "Opera-Profil", "Opera GX Stable"));
            File.WriteAllText(Path.Combine(bkp, "Opera-Profil", "Opera GX Stable", "Local State"), "{}");
            Directory.CreateDirectory(Path.Combine(bkp, "Winget")); File.WriteAllText(Path.Combine(bkp, "Winget", "Export.json"), "{}");
            Directory.CreateDirectory(Path.Combine(bkp, "WLAN-Profile")); File.WriteAllText(Path.Combine(bkp, "WLAN-Profile", "WLAN-Heim.xml"), "<x/>");
            Directory.CreateDirectory(Path.Combine(bkp, "Drucker")); File.WriteAllText(Path.Combine(bkp, "Drucker", "Drucker.printerExport"), "x");
            Directory.CreateDirectory(Path.Combine(bkp, "Hintergrundbild")); File.WriteAllText(Path.Combine(bkp, "Hintergrundbild", "Hintergrundbild-Pfad.txt"), "x");
            Check("Hintergrundbild: the path file alone is no image yet",
                AppCatalog.ForRestore(BackupItem.Design, bkp) is not null);
            File.WriteAllText(Path.Combine(bkp, "Hintergrundbild", "Urlaub.jpg"), "x");
            Directory.CreateDirectory(Path.Combine(bkp, "Desktop-Screenshot")); File.WriteAllText(Path.Combine(bkp, "Desktop-Screenshot", "Bildschirm-1.png"), "x");
            var available = new[] { BackupItem.Profile, BackupItem.Firefox, BackupItem.Opera, BackupItem.Winget, BackupItem.Wlan, BackupItem.Printer, BackupItem.Design, BackupItem.DesktopShot };
            Check("restore: what is in the backup is enabled",
                available.All(p => AppCatalog.ForRestore(p, bkp) is null),
                string.Join(", ", available.Where(p => AppCatalog.ForRestore(p, bkp) is not null)));
            Check("restore: what is missing stays locked (AppData, cloud, Edge, Chrome, Brave, Thunderbird)",
                new[] { BackupItem.AppData, BackupItem.Cloud, BackupItem.Edge, BackupItem.Chrome, BackupItem.Brave, BackupItem.Thunderbird }
                    .All(p => AppCatalog.ForRestore(p, bkp) is not null));
            Directory.CreateDirectory(Path.Combine(bkp, "Benutzerprofil", "AppData"));
            Directory.CreateDirectory(Path.Combine(bkp, "Benutzerprofil", "OneDrive"));
            Check("restore: AppData and cloud enabled as soon as they are in the backup",
                AppCatalog.ForRestore(BackupItem.AppData, bkp) is null && AppCatalog.ForRestore(BackupItem.Cloud, bkp) is null);

            // Without a Wi-Fi adapter.
            AppCatalog.HasWifiAdapter = () => false;
            var withoutWifi = AppCatalog.ForBackup(BackupItem.Wlan, pr);
            Check("without a WiFi adapter: backup locked, with a reason", withoutWifi?.De.StartsWith("Dieser PC hat keinen WLAN-Adapter") == true, withoutWifi?.De);
            Check("without a WiFi adapter: backup locked, even before a profile is chosen",
                AppCatalog.ForBackup(BackupItem.Wlan, "") is not null && AppCatalog.ForBackup(BackupItem.Wlan, null) is not null);
            Check("without a WiFi adapter: the other items stay as they are",
                AppCatalog.ForBackup(BackupItem.Profile, pr) is null && AppCatalog.ForBackup(BackupItem.Firefox, pr) is null
                && AppCatalog.ForRestore(BackupItem.Printer, bkp) is null);
            var restoredWithout = AppCatalog.ForRestore(BackupItem.Wlan, bkp);
            Check("without a WiFi adapter: profiles in the backup cannot be imported",
                restoredWithout?.De.Contains("nicht einspielen") == true, restoredWithout?.De);
            var withoutWifiBackup = Path.Combine(root, "verf", "OhneWlan");
            Directory.CreateDirectory(Path.Combine(withoutWifiBackup, "Benutzerprofil"));
            Check("without a WiFi adapter: if the profiles are missing from the backup, that stays the reason",
                AppCatalog.ForRestore(BackupItem.Wlan, withoutWifiBackup)?.De == "Die gewählte Sicherung enthält keine WLAN-Profile.",
                AppCatalog.ForRestore(BackupItem.Wlan, withoutWifiBackup)?.De);
            AppCatalog.HasWifiAdapter = () => true;
            Check("with a WiFi adapter: backup enabled, restore enabled if profiles are in the backup",
                AppCatalog.ForBackup(BackupItem.Wlan, pr) is null && AppCatalog.ForRestore(BackupItem.Wlan, bkp) is null
                && AppCatalog.ForRestore(BackupItem.Wlan, withoutWifiBackup) is not null);
            Console.WriteLine($"         WiFi adapter on this computer: {(AppCatalog.WifiAdapterPresent() ? "yes" : "no")}");
            Check("restore: without an (existing) backup nothing is locked",
                AppCatalog.ForRestore(BackupItem.Firefox, "") is null
                && AppCatalog.ForRestore(BackupItem.Firefox, Path.Combine(root, "gibt-es-nicht")) is null);
        }

        Console.WriteLine("\n== Desktop icons: matching and converting ==");
        {
            DesktopIcon S(string name, string label, int x, int y) => new(name, label, x, y);
            var saved = new DesktopLayout
            {
                Width = 1920, Height = 1080,
                Icons =
                {
                    S("::{645FF040-5081-101B-9F08-00AA002F954E}", "Papierkorb", 20, 10),
                    S("Präsentation.pptx", "Präsentation", 1800, 900),
                    S("Firefox.lnk", "Firefox", 120, 10),
                    S("Weg.txt", "Weg", 300, 300),
                }
            };
            var now = new List<DesktopIcon>
            {
                S("Firefox.lnk", "Firefox", 5, 5),
                S("::{645FF040-5081-101B-9F08-00AA002F954E}", "Recycle Bin", 5, 105),
                S("Präsentation.pptx", "Präsentation", 5, 205),
                S("Neu.txt", "Neu", 5, 305),
            };
            var plan = DesktopIcons.Plan(saved, now, 1920, 1080);
            Check("same size: positions 1:1, nothing converted", !plan.Scaled
                && plan.Targets.Single(z => z.Saved.Name == "Präsentation.pptx") is { Index: 2, X: 1800, Y: 900 });
            Check("Recycle Bin through its ID - even if it has a different name here (Recycle Bin)",
                plan.Targets.Single(z => z.Saved.DisplayName == "Papierkorb") is { Index: 1, X: 20, Y: 10 });
            Check("what does not exist here is listed as missing", plan.Missing.Select(f => f.Name).SequenceEqual(new[] { "Weg.txt" }));
            Check("new icons stay where they are", plan.Targets.All(z => z.Index != 3));

            var large = DesktopIcons.Plan(saved, now, 3840, 2160);
            Check("desktop twice as large: positions in the same proportion", large.Scaled
                && large.Targets.Single(z => z.Saved.Name == "Präsentation.pptx") is { X: 3600, Y: 1800 });
            var narrow = DesktopIcons.Plan(saved, now, 1280, 720);
            Check("smaller desktop: bottom right stays bottom right, within the picture",
                narrow.Targets.Single(z => z.Saved.Name == "Präsentation.pptx") is { X: 1200, Y: 600 });
            var outside = new DesktopLayout { Icons = { S("Firefox.lnk", "Firefox", 5000, -20) } };
            Check("positions outside are brought into the desktop",
                DesktopIcons.Plan(outside, now, 1920, 1080).Targets.Single() is { X: 1919, Y: 0 });

            // Display name only as a fallback - and never assigned twice.
            var renamed = new DesktopLayout
            {
                Icons = { S("Firefox (alt).lnk", "Firefox", 1, 1), S("Firefox.lnk", "Firefox", 2, 2) }
            };
            var p2 = DesktopIcons.Plan(renamed, now, 1920, 1080);
            Check("unique names first, then display names - an icon never twice",
                p2.Targets.Count == 1 && p2.Targets[0].Saved.Name == "Firefox.lnk" && p2.Missing.Count == 1,
                string.Join(", ", p2.Targets.Select(z => z.Saved.Name)));
            var displayOnly = new DesktopLayout { Icons = { S("Neu (2).txt", "Neu", 7, 7) } };
            Check("without a name match the display name helps",
                DesktopIcons.Plan(displayOnly, now, 1920, 1080).Targets.Single().Index == 3);

            // File: readable, with umlauts, and readable again.
            var folder = Path.Combine(root, "symbole", DesktopIcons.FolderName);
            saved.Computer = "PC"; saved.User = "Anwender"; saved.SnapToGrid = true;
            var iconFile = DesktopIcons.Save(folder, saved);
            Check("file: Desktop-Symbole\\Symbolpositionen.json", iconFile == DesktopIcons.FilePath(Path.Combine(root, "symbole")));
            Check("file: umlauts stay readable", File.ReadAllText(iconFile).Contains("Präsentation.pptx"));
            var read = DesktopIcons.Load(iconFile);
            Check("file: read in again, everything is the same", read is not null && read.Width == 1920 && read.SnapToGrid
                && read.Icons.Count == 4 && read.Icons[1] == saved.Icons[1]);
            File.WriteAllText(Path.Combine(root, "kaputt.json"), "{ kein json");
            Check("file: missing or broken -> null",
                DesktopIcons.Load(Path.Combine(root, "gibt-es-nicht.json")) is null && DesktopIcons.Load(Path.Combine(root, "kaputt.json")) is null);

            // Availability on restore: icon positions alone are enough.
            var iconsOnly = Path.Combine(root, "symbole");
            Check("restore: desktop layout enabled if only icon positions are there",
                AppCatalog.ForRestore(BackupItem.DesktopShot, iconsOnly) is null
                && AppCatalog.HasDesktopIcons(iconsOnly) && !AppCatalog.HasDesktopScreenshot(iconsOnly));
        }

        Console.WriteLine("\n== Desktop icons: sequence (simulated desktop) ==");
        {
            var testDesktop = new TestDesktop(1920, 1080, autoArrange: true, grid: false,
                new DesktopIcon("a.txt", "a", 10, 10), new DesktopIcon("b.txt", "b", 10, 110), new DesktopIcon("", "", 0, 0));
            DesktopIcons.OpenDesktop = () => testDesktop;
            var read = DesktopIcons.Read("PC", "Anwender");
            Check("read: size, switches and icons (without nameless ones)", read.Width == 1920 && read.AutoArrange
                && !read.SnapToGrid && read.Icons.Count == 2 && read.Computer == "PC");

            var iconTarget = new DesktopLayout
            {
                Width = 1920, Height = 1080, AutoArrange = false, SnapToGrid = true,
                Icons = { new("b.txt", "b", 500, 400), new("a.txt", "a", 700, 50), new("c.txt", "c", 900, 900) }
            };
            // "c.txt" only appears at the second look - like a file Explorer just
            // discovered after the restore.
            testDesktop.AddedLater = (2, new DesktopIcon("c.txt", "c", 10, 210));
            var result = DesktopIcons.Restore(iconTarget, TimeSpan.FromSeconds(8));
            Check("restore: all three placed, including the one that appeared late", result.Placed == 3 && result.Missing.Count == 0,
                $"{result.Placed}/{result.Total}, missing {result.Missing.Count}");
            Check("restore: positions are right", testDesktop.PositionOf("b.txt") == (500, 400) && testDesktop.PositionOf("a.txt") == (700, 50)
                && testDesktop.PositionOf("c.txt") == (900, 900));
            Check("restore: \"auto arrange\" off and reported", !testDesktop.AutoArrange && result.AutoArrangeTurnedOff);
            Check("restore: grid as backed up", testDesktop.SnapToGrid && result.GridChanged);
            Check("restore: \"auto arrange\" first OFF, then as backed up again",
                testDesktop.Log.IndexOf("anordnen=False") < testDesktop.Log.IndexOf("setzen b.txt"));

            var withAuto = new DesktopLayout { Width = 1920, Height = 1080, AutoArrange = true, Icons = { new("a.txt", "a", 1, 1) } };
            var result2 = DesktopIcons.Restore(withAuto, TimeSpan.Zero);
            Check("if \"auto arrange\" was on when backing up, it is on again afterwards", testDesktop.AutoArrange && result2.AutoArrangeRestored && !result2.AutoArrangeTurnedOff);

            var isMissing = new DesktopLayout { Width = 1920, Height = 1080, Icons = { new("weg.txt", "weg", 1, 1) } };
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var result3 = DesktopIcons.Restore(isMissing, TimeSpan.FromSeconds(30));
            Check("if something is permanently missing, there is no waiting all the time", result3.Missing.Count == 1 && clock.Elapsed.TotalSeconds < 8,
                $"{clock.Elapsed.TotalSeconds:F1} s");

            DesktopIcons.OpenDesktop = () => throw new InvalidOperationException("No Explorer desktop found");
            bool reported = false;
            try { DesktopIcons.Read("PC", "x"); } catch (InvalidOperationException) { reported = true; }
            Check("without a desktop: the error reaches the caller (not swallowed)", reported);

            // Explorer is (re)starting: no desktop at first, then there is one.
            int tries = 0;
            var regValue = DesktopIcons.WithWaiting(() => ++tries < 3 ? throw new NoDesktopException("not yet") : 42,
                TimeSpan.FromSeconds(5), ex => ex is NoDesktopException, TimeSpan.FromMilliseconds(10));
            Check("desktop appears after a moment: waited instead of giving up", regValue == 42 && tries == 3, tries.ToString());
            tries = 0;
            bool immediately = false;
            try { DesktopIcons.WithWaiting<int>(() => { tries++; throw new InvalidOperationException("other error"); }, TimeSpan.FromSeconds(5), ex => ex is NoDesktopException); }
            catch (InvalidOperationException) { immediately = tries == 1; }
            Check("other error: reported at once, no waiting", immediately, tries.ToString());
            var waitClock = System.Diagnostics.Stopwatch.StartNew();
            bool gaveUp = false;
            try { DesktopIcons.WithWaiting<int>(() => throw new NoDesktopException("never"), TimeSpan.FromMilliseconds(300), ex => ex is NoDesktopException, TimeSpan.FromMilliseconds(20)); }
            catch (NoDesktopException) { gaveUp = true; }
            Check("if the desktop never comes: given up after the time limit", gaveUp && waitClock.Elapsed.TotalSeconds < 3, $"{waitClock.Elapsed.TotalSeconds:F1} s");
            DesktopIcons.OpenDesktop = () => OperatingSystem.IsWindows() ? ExplorerDesktop.Open() : throw new PlatformNotSupportedException();
        }

        Console.WriteLine("\n== Installing winget afterwards: building blocks ==");
        {
            Check("architecture -> folder in the dependency package",
                WingetInstaller.ArchFolder(System.Runtime.InteropServices.Architecture.X64) == "x64"
                && WingetInstaller.ArchFolder(System.Runtime.InteropServices.Architecture.Arm64) == "arm64"
                && WingetInstaller.ArchFolder(System.Runtime.InteropServices.Architecture.X86) == "x86");
            Check("download addresses: latest release on GitHub",
                WingetInstaller.ReleaseBase + WingetInstaller.BundleFile
                    == "https://github.com/microsoft/winget-cli/releases/latest/download/Microsoft.DesktopAppInstaller_8wekyb3d8bbwe.msixbundle"
                && WingetInstaller.DependenciesFile == "DesktopAppInstaller_Dependencies.zip");

            // Layout as in the real package: one folder with .appx per architecture.
            var depsFolder = Path.Combine(root, "winget-deps");
            foreach (var a in new[] { "x64", "x86", "arm64" })
            {
                Directory.CreateDirectory(Path.Combine(depsFolder, a));
                foreach (var n in new[] { "Microsoft.WindowsAppRuntime.1.8_8000.616.304.0", "Microsoft.VCLibs.140.00_14.0.33519.0", "Microsoft.VCLibs.140.00.UWPDesktop_14.0.33728.0" })
                    File.WriteAllText(Path.Combine(depsFolder, a, $"{n}_{a}.appx"), "x");
            }
            File.WriteAllText(Path.Combine(depsFolder, "x64", "liesmich.txt"), "x");
            var deps = WingetInstaller.Dependencies(depsFolder, "x64");
            Check("dependencies: exactly the three .appx for x64, VCLibs first",
                deps.Select(Path.GetFileName).SequenceEqual(new[]
                {
                    "Microsoft.VCLibs.140.00.UWPDesktop_14.0.33728.0_x64.appx",
                    "Microsoft.VCLibs.140.00_14.0.33519.0_x64.appx",
                    "Microsoft.WindowsAppRuntime.1.8_8000.616.304.0_x64.appx",
                }), string.Join(", ", deps.Select(Path.GetFileName)));
            Check("dependencies: missing folder -> none (instead of a crash)",
                WingetInstaller.Dependencies(depsFolder, "arm") is { Count: 0 } && WingetInstaller.Dependencies(Path.Combine(root, "gibt-es-nicht"), "x64") is { Count: 0 });

            Check("PowerShell: apostrophe in the path is doubled",
                WingetInstaller.PsQuote(@"C:\Users\O'Brien\a.appx") == @"'C:\Users\O''Brien\a.appx'");
            var psScript = WingetInstaller.InstallScript(@"C:\Temp\O'B\winget.msixbundle", new[] { @"C:\Temp\a.appx", @"C:\Temp\b c.appx" });
            Check("script: every dependency on its own, errors there not fatal",
                psScript.Contains(@"@('C:\Temp\a.appx', 'C:\Temp\b c.appx')") && psScript.Contains("try { Add-AppxPackage -Path $d } catch"), psScript);
            Check("script: then the bundle, errors there lead to exit 1",
                psScript.Contains(@"Add-AppxPackage -Path 'C:\Temp\O''B\winget.msixbundle' -ForceApplicationShutdown")
                && psScript.IndexOf("foreach") < psScript.IndexOf("msixbundle") && psScript.Contains("exit 1"));
            Check("script: valid without dependencies (empty list)", WingetInstaller.InstallScript("b", Array.Empty<string>()).Contains("@()"));
            var encoded = WingetInstaller.Encode("Write-Output 'Ä'");
            Check("EncodedCommand: UTF-16LE in Base64",
                System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(encoded)) == "Write-Output 'Ä'");
        }

        Console.WriteLine("\n== Desktop screenshot: one image per monitor ==");
        {
            Check("Windows number from the device name", DesktopScreenshot.DisplayNumber(@"\\.\DISPLAY2") == 2
                && DesktopScreenshot.DisplayNumber(@"\\.\DISPLAY12") == 12 && DesktopScreenshot.DisplayNumber("") == 0
                && DesktopScreenshot.DisplayNumber("Monitor") == 0);

            // As at the user's: a 4K primary screen and a smaller one next to it.
            var primaryArea = new MonitorArea(0, 0, 3840, 2160, true, @"\\.\DISPLAY1");
            var beside = new MonitorArea(3840, 0, 1920, 1080, false, @"\\.\DISPLAY2");
            var dual = DesktopScreenshot.PlanImages(new[] { beside, primaryArea });
            Check("two monitors: two images, by Windows number",
                dual.Select(p => p.FileName).SequenceEqual(new[] { "Bildschirm-1-Hauptbildschirm.png", "Bildschirm-2.png" }),
                string.Join(", ", dual.Select(p => p.FileName)));
            Check("every image has exactly the size of its monitor",
                dual[0].Area.Width == 3840 && dual[0].Area.Height == 2160 && dual[1].Area.Width == 1920 && dual[1].Area.Height == 1080);

            var one = DesktopScreenshot.PlanImages(new[] { primaryArea });
            Check("one monitor: Bildschirm-1.png (without a suffix)", one.Single().FileName == "Bildschirm-1.png", one.Single().FileName);

            var primaryRight = DesktopScreenshot.PlanImages(new[]
            {
                new MonitorArea(0, 0, 1920, 1080, true, @"\\.\DISPLAY2"),
                new MonitorArea(-1920, 0, 1920, 1080, false, @"\\.\DISPLAY1"),
            });
            Check("primary screen does not have to be number 1",
                primaryRight.Select(p => p.FileName).SequenceEqual(new[] { "Bildschirm-1.png", "Bildschirm-2-Hauptbildschirm.png" }),
                string.Join(", ", primaryRight.Select(p => p.FileName)));

            var withoutNumbers = DesktopScreenshot.PlanImages(new[]
            {
                new MonitorArea(1920, 0, 1280, 1024, false, ""),
                new MonitorArea(-1280, 0, 1280, 1024, false, "x"),
                new MonitorArea(0, 0, 1920, 1080, true, ""),
            });
            Check("without Windows numbers: primary screen first, then from left to right",
                withoutNumbers[0].Area.Primary && withoutNumbers[1].Area.Left == -1280 && withoutNumbers[2].Area.Left == 1920
                && withoutNumbers[0].FileName == "Bildschirm-1-Hauptbildschirm.png",
                string.Join(", ", withoutNumbers.Select(p => $"{p.FileName}@{p.Area.Left}")));
            var duplicate = DesktopScreenshot.PlanImages(new[]
            {
                new MonitorArea(0, 0, 10, 10, true, @"\\.\DISPLAY1"), new MonitorArea(10, 0, 10, 10, false, @"\\.\DISPLAY1"),
            });
            Check("duplicate number: counted up, no name twice",
                duplicate.Select(p => p.FileName).Distinct().Count() == 2);

            // Cropping: virtual screen 7 x 3 from (-3, 0); primary screen 4 x 3 at
            // (0, 0), a flat 3 x 1 to its left at (-3, 2).
            int vw = 7, vh = 3;
            var pix = new byte[vw * vh * 4];
            for (int i = 0; i < vw * vh; i++) { pix[i * 4] = (byte)i; pix[i * 4 + 1] = (byte)(100 + i); pix[i * 4 + 3] = 255; }
            var rightSide = DesktopScreenshot.Crop(pix, vw, vh, 0 - (-3), 0, 4, 3, out var rw, out var rh);
            Check("section of the primary screen: 4 x 3", rw == 4 && rh == 3 && rightSide.Length == 4 * 3 * 4);
            Check("section of the primary screen: the right pixels",
                rightSide[0] == 3 && rightSide[4 * 4] == 10 && rightSide[(2 * 4 + 3) * 4] == 20 && rightSide[1] == 103);
            var leftSide = DesktopScreenshot.Crop(pix, vw, vh, 0, 2, 3, 1, out var lw, out var lh);
            Check("section of a flat monitor: 3 x 1, without the area above it",
                lw == 3 && lh == 1 && leftSide[0] == 14 && leftSide[4] == 15 && leftSide[8] == 16);
            var border = DesktopScreenshot.Crop(pix, vw, vh, 5, 1, 10, 10, out var borderW, out var borderH);
            Check("what sticks out over the edge is cut off", borderW == 2 && borderH == 2 && border[0] == 12);
            DesktopScreenshot.Crop(pix, vw, vh, 50, 50, 5, 5, out var nw, out var nh);
            Check("completely outside: empty image", nw == 0 && nh == 0);

            // Restore: which images are shown?
            var bo = Path.Combine(root, "bilder-finden");
            Directory.CreateDirectory(bo);
            Check("empty folder: no image", DesktopScreenshot.FindImages(bo).Count == 0
                && DesktopScreenshot.FindImages(Path.Combine(root, "gibt-es-nicht")).Count == 0);
            File.WriteAllText(Path.Combine(bo, "Desktop.png"), "alt");
            Check("older backup: the earlier overall image", DesktopScreenshot.FindImages(bo).Select(Path.GetFileName).SequenceEqual(new[] { "Desktop.png" }));
            foreach (var n in new[] { "Bildschirm-10.png", "Bildschirm-2.png", "Bildschirm-1-Hauptbildschirm.png", "Bildschirm-x.png", "Notiz.png" })
                File.WriteAllText(Path.Combine(bo, n), "");
            Check("new backup: only the monitor images, by number (1, 2, 10)",
                DesktopScreenshot.FindImages(bo).Select(Path.GetFileName)
                    .SequenceEqual(new[] { "Bildschirm-1-Hauptbildschirm.png", "Bildschirm-2.png", "Bildschirm-10.png" }),
                string.Join(", ", DesktopScreenshot.FindImages(bo).Select(Path.GetFileName)));
        }

        Console.WriteLine("\n== Desktop screenshot: profile and black image ==");
        var sep = Path.DirectorySeparatorChar;
        var userProfile = Path.Combine(root, "Users", "Anwender");
        Check("same profile is recognized (case, separators)",
            ProfileExcludes.SameFolder(userProfile, userProfile.ToUpperInvariant() + sep));
        Check("other profile is recognized",
            !ProfileExcludes.SameFolder(userProfile, Path.Combine(root, "Users", "Techniker")));
        Check("subfolder is NOT the same profile",
            !ProfileExcludes.SameFolder(userProfile, Path.Combine(userProfile, "Desktop")));
        Check("Max is not Maximilian",
            !ProfileExcludes.SameFolder(Path.Combine(root, "Users", "Max"), Path.Combine(root, "Users", "Maximilian")));
        Check("an empty value is not a profile", !ProfileExcludes.SameFolder("", userProfile));

        Check("black image is recognized", DesktopScreenshot.IsBlank(new byte[4 * 5000]));
        var almostBlack = new byte[4 * 5000]; almostBlack[2] = 200;    // one red pixel
        Check("a single bright pixel is enough if it lies in the sample",
            !DesktopScreenshot.IsBlank(almostBlack));
        Check("noise just above black still counts as black",
            DesktopScreenshot.IsBlank(Enumerable.Repeat((byte)5, 4 * 100).ToArray()));
        Check("ordinary image is not black", !DesktopScreenshot.IsBlank(small));

        Console.WriteLine("\n== Which windows step aside for the screenshot ==");
        var normal = new DesktopScreenshot.WindowInfo("Chrome_WidgetWin_1", true, false, false, false, false, false, 1600, 900);
        Check("ordinary program window: yes", DesktopScreenshot.ShouldHide(normal));
        Check("already minimized: no (stays as it is)", !DesktopScreenshot.ShouldHide(normal with { Minimized = true }));
        Check("invisible: no", !DesktopScreenshot.ShouldHide(normal with { Visible = false }));
        Check("on another virtual desktop (cloaked): no", !DesktopScreenshot.ShouldHide(normal with { Cloaked = true }));
        Check("dialog with a main window (owned): no - follows the main window",
            !DesktopScreenshot.ShouldHide(normal with { HasOwner = true }));
        Check("tool window (tray menu): no", !DesktopScreenshot.ShouldHide(normal with { ToolWindow = true }));
        Check("tool window with a taskbar entry of its own: yes",
            DesktopScreenshot.ShouldHide(normal with { ToolWindow = true, AppWindow = true }));
        Check("desktop and taskbar: no",
            !DesktopScreenshot.ShouldHide(normal with { ClassName = "Progman" })
            && !DesktopScreenshot.ShouldHide(normal with { ClassName = "Shell_TrayWnd" })
            && !DesktopScreenshot.ShouldHide(normal with { ClassName = "shell_secondarytraywnd" }));
        Check("window without an area: no", !DesktopScreenshot.ShouldHide(normal with { Width = 0 }));

        // ================================================================
        Console.WriteLine("\n== Summarizing robocopy messages from AppData ==");
        static string De(string de, string en) => de;
        static string En(string de, string en) => en;
        {
            var s = new RobocopySkips(@"C:\Users\Anwender\AppData");
            // Exactly the lines from the user's report (German Windows).
            var german = new[]
            {
                @"2026/11/10 20:15:31 FEHLER 2 (0x00000002) Datei wird kopiert C:\Users\Anwender\AppData\Roaming\discord\Local Storage\leveldb\012884.log",
                "Das System kann die angegebene Datei nicht finden.",
                "Fehler: Die maximale Anzahl von Wiederholungsversuchen wurde überschritten.",
            };
            Check("German block: all three lines stay out of the log", german.All(s.Swallow));
            Check("the file is counted, with its path", s.Count == 1 && s.Paths[0].Path.EndsWith(@"leveldb\012884.log"), s.Count.ToString());
            Check("the reason is remembered for error 2", s.ReasonByCode.TryGetValue(2, out var g2) && g2 == "Das System kann die angegebene Datei nicht finden.");

            var english = new[]
            {
                @"2026/11/10 20:15:32 ERROR 32 (0x00000020) Copying File C:\Users\Anwender\AppData\Local\Discord\app.log",
                "The process cannot access the file because it is being used by another process.",
                "ERROR: RETRY LIMIT EXCEEDED.",
            };
            Check("English block: the same", english.All(s.Swallow));

            // With /MT, another thread's file line slips in between.
            Check("header line of another block is swallowed",
                s.Swallow(@"2026/11/10 20:15:33 FEHLER 32 (0x00000020) Datei wird kopiert C:\Users\Anwender\AppData\Roaming\Teams\x.db"));
            Check("indented file line in between stays in the log",
                !s.Swallow("\t    Neue Datei  \t\t  1234\tC:\\Users\\Anwender\\AppData\\Roaming\\y.json"));
            Check("reason and final line after it are swallowed anyway",
                s.Swallow("Der Prozess kann nicht auf die Datei zugreifen, da sie von einem anderen Prozess verwendet wird.")
                && s.Swallow("FEHLER: Die maximale Anzahl von Wiederholungsversuchen wurde überschritten."));
            Check("reason per error kind only once (the first)", s.ReasonByCode[32].StartsWith("The process cannot"), s.ReasonByCode[32]);
            Check("count per error kind", s.Count == 3 && s.CountByCode[2] == 1 && s.CountByCode[32] == 2);
            Check("locked/vanished: all expected", s.AllExpected && s.OtherErrors == 0);

            // Outside AppData: everything stays as it was.
            Check("error in Documents stays in the log",
                !s.Swallow(@"2026/11/10 20:15:34 FEHLER 32 (0x00000020) Datei wird kopiert C:\Users\Anwender\Documents\Brief.docx"));
            Check("together with reason and final line",
                !s.Swallow("Der Prozess kann nicht auf die Datei zugreifen, da sie von einem anderen Prozess verwendet wird.")
                && !s.Swallow("FEHLER: Die maximale Anzahl von Wiederholungsversuchen wurde überschritten."));
            Check("and counts as another error", s.OtherErrors == 1 && s.Count == 3);
            Check("\"AppDataAlt\" is not inside \"AppData\"",
                !s.Swallow(@"2026/11/10 20:15:35 FEHLER 2 (0x00000002) Datei wird kopiert C:\Users\Anwender\AppDataAlt\z.txt"));

            Check("ordinary lines stay in the log",
                !s.Swallow("   ROBOCOPY     ::     Robustes Dateikopieren für Windows")
                && !s.Swallow("Dateien :      1200      1197         0         0         3         0")
                && !s.Swallow("  Quelle : C:\\Users\\Anwender\\"));
            Check("number and hex value have to match",
                !RobocopySkips.TryParseHeader(@"2026/11/10 20:15:36 FEHLER 5 (0x00000020) Datei wird kopiert C:\Users\Anwender\AppData\a", out _, out _));
            Check("header line is recognized in every language",
                RobocopySkips.TryParseHeader(@"2026/11/10 20:15:36 ERREUR 5 (0x00000005) Copie du fichier C:\Users\A\AppData\a b.txt", out var c5, out var p5)
                && c5 == 5 && p5 == @"C:\Users\A\AppData\a b.txt", p5);
            Check("spelling of the folder does not matter",
                new RobocopySkips(@"c:\users\anwender\appdata\").Swallow(@"2026/11/10 20:15:31 FEHLER 2 (0x00000002) Datei wird kopiert C:\Users\Anwender\AppData\x"));

            // Access denied is NOT a normal AppData case.
            s.Swallow(@"2026/11/10 20:15:37 FEHLER 5 (0x00000005) Datei wird kopiert C:\Users\Anwender\AppData\Local\geschuetzt.dat");
            s.Swallow("Zugriff verweigert");
            s.Swallow("FEHLER: Die maximale Anzahl von Wiederholungsversuchen wurde überschritten.");
            Check("access denied makes it a real error", !s.AllExpected);

            var brief = s.Summary("AppData", @"G:\DASI_PC\AppData-nicht-gesichert.txt", De);
            Check("summary: header line with the count", brief.StartsWith("[WARNUNG] AppData: 4 Dateien nicht gesichert"), brief.Split('\n')[0]);
            Check("summary: one line per error kind, the most frequent first",
                brief.Split('\n').Length == 5 && brief.Split('\n')[1].Contains("2 × Fehler 32"), brief);
            Check("summary: names the list", brief.Contains(@"G:\DASI_PC\AppData-nicht-gesichert.txt"));
            Check("summary does not count as a failure", !ActionOutcome.IsErrorLine(brief));
            Check("English: [WARNING]", s.Summary("AppData", null, En).StartsWith("[WARNING] AppData: 4 files not backed up"));

            var list = s.ListText("AppData", new DateTime(2026, 11, 10, 20, 15, 0), De);
            Check("list: every file is in it",
                s.Paths.All(p => list.Contains(p.Path)) && list.Contains(@"leveldb\012884.log"));
            Check("list: by error kind, with reason and count",
                list.Contains("Fehler 32 - The process cannot access the file") && list.Contains("(2 Dateien)"));
            Check("list: date and source", list.Contains("10.11.2026 20:15") && list.Contains(@"C:\Users\Anwender\AppData"));

            // Many files: thousands separator, limit for the remembered paths.
            var many = new RobocopySkips(@"C:\U\AppData");
            for (int i = 0; i < 1234; i++)
            {
                many.Swallow($@"2026/11/10 20:16:00 FEHLER 32 (0x00000020) Datei wird kopiert C:\U\AppData\f{i}.log");
                many.Swallow("Der Prozess kann nicht auf die Datei zugreifen.");
                many.Swallow("FEHLER: Die maximale Anzahl von Wiederholungsversuchen wurde überschritten.");
            }
            Check("1.234 Dateien: German with a period", many.Summary("AppData", null, De).Contains("1.234 Dateien"));
            Check("1,234 files: English with a comma", many.Summary("AppData", null, En).Contains("1,234 files"));
        }

        Console.WriteLine("\n== robocopy when writing back: locked files in the profile ==");
        {
            // The lines from the log of 2026-11-18: robocopy names the path in the
            // BACKUP, the locked file is the one in the profile.
            const string appDataRoot = @"C:\DASI_DESKTOP-6SLTVM2_18_11_2026\Benutzerprofil\AppData";
            var z = new RobocopySkips(appDataRoot, isRestore: true);
            var blocks = new[]
            {
                @"Local\Microsoft\Edge\User Data\GrShaderCache\data_3",
                @"Local\Microsoft\Edge\User Data\Default\EdgeHubAppUsage\EdgeHubAppUsageSQLite.db",
                @"Local\Packages\MicrosoftWindows.Client.CBS_cw5n1h2txyewy\LocalState\EBWebView\Default\Login Data",
            };
            bool allSwallowed = true;
            foreach (var rel in blocks)
            {
                allSwallowed &= z.Swallow($@"2026/11/18 20:44:06 FEHLER 32 (0x00000020) Folgende Datei wird kopiert {appDataRoot}\{rel}");
                allSwallowed &= z.Swallow("Der Prozess kann nicht auf die Datei zugreifen, da sie von einem anderen Prozess verwendet wird.");
                allSwallowed &= z.Swallow("Fehler: Die maximale Anzahl von Wiederholungsversuchen wurde überschritten.");
            }
            Check("writing back: every block stays out of the log", allSwallowed);
            Check("writing back: counted and expected", z.Count == 3 && z.AllExpected && z.OtherErrors == 0 && z.IsRestore);
            var zBrief = z.Summary("AppData", @"C:\DASI_DESKTOP-6SLTVM2_18_11_2026\" + RobocopySkips.RestoreListFileName, De);
            Check("writing back: \"nicht zurückgeschrieben\" instead of \"nicht gesichert\"",
                zBrief.StartsWith("[WARNUNG] AppData: 3 Dateien nicht zurückgeschrieben") && !zBrief.Contains("gesichert"), zBrief.Split('\n')[0]);
            Check("writing back: explains that the existing version stays", zBrief.Contains("vorhandene Fassung"));
            Check("writing back: list of its own", zBrief.Contains("AppData-nicht-wiederhergestellt.txt")
                && RobocopySkips.RestoreListFileName != RobocopySkips.ListFileName);
            Check("writing back: does not count as a failure", !ActionOutcome.IsErrorLine(zBrief));
            Check("writing back in English", z.Summary("AppData", null, En).StartsWith("[WARNING] AppData: 3 files not restored"));
            var zList = z.ListText("AppData", new DateTime(2026, 11, 18, 20, 44, 0), De);
            Check("writing back: list with a heading and all paths",
                zList.Contains("nicht zurückgeschrieben werden konnten") && zList.Contains("Wiederherstellung vom 18.11.2026 20:44")
                && blocks.All(b => zList.Contains(b)), zList.Split('\n')[0]);
            Check("backup keeps the old wording", !new RobocopySkips(appDataRoot).IsRestore
                && new RobocopySkips(appDataRoot).Summary("AppData", null, De).Contains("nicht gesichert"));

            // With /R:1 (restore), robocopy reports a locked file TWICE: first with
            // the announcement of the next attempt, then for good - as seen on the
            // Windows runner.
            var w = new RobocopySkips(@"C:\S\AppData", isRestore: true);
            var twice = new[]
            {
                @"2026/11/18 20:01:39 ERROR 32 (0x00000020) Copying File C:\S\AppData\Roaming\a\000003.log",
                "The process cannot access the file because it is being used by another process.",
                "Waiting 1 seconds... Retrying...",
                @"2026/11/18 20:01:40 ERROR 32 (0x00000020) Copying File C:\S\AppData\Roaming\a\000003.log",
                "The process cannot access the file because it is being used by another process.",
                "ERROR: RETRY LIMIT EXCEEDED.",
            };
            Check("retry: all six lines stay out of the log", twice.All(w.Swallow));
            Check("retry: the file counts once", w.Count == 1 && w.Paths.Count == 1 && w.CountByCode[32] == 1,
                $"{w.Count} / {w.Paths.Count}");
            var works = new RobocopySkips(@"C:\S\AppData", isRestore: true);
            Check("retry succeeds: header, reason and announcement swallowed",
                works.Swallow(@"2026/11/18 20:01:39 FEHLER 32 (0x00000020) Folgende Datei wird kopiert C:\S\AppData\b.db")
                && works.Swallow("Der Prozess kann nicht auf die Datei zugreifen, da sie von einem anderen Prozess verwendet wird.")
                && works.Swallow("Wartezeit: 1 Sekunden... Wiederholung..."));
            Check("retry succeeds: the file does NOT count as skipped",
                works.Count == 0 && works.Paths.Count == 0 && works.CountByCode.Count == 0 && !works.Swallow("\t  Neuer       \t\t  12\tC:\\S\\AppData\\b.db"));

            // Log of 2026-11-18, 21:11: 32 copy threads whose messages interleave -
            // in between, the tool's locked executable on the desktop (outside
            // AppData).
            const string sp = @"C:\DASI_DESKTOP-6SLTVM2_18_11_2026\Benutzerprofil";
            var v = new RobocopySkips(sp + @"\AppData", isRestore: true);
            const string lockedDe = "Der Prozess kann nicht auf die Datei zugreifen, da sie von einem anderen Prozess verwendet wird.";
            var report = new (string Line, bool Swallow)[]
            {
                (@"2026/11/18 21:11:55 FEHLER 32 (0x00000020) Folgende Datei wird kopiert " + sp + @"\AppData\Local\a\data_0", true),
                (@"2026/11/18 21:11:55 FEHLER 1920 (0x00000780) Folgende Datei wird kopiert " + sp + @"\AppData\Local\Microsoft\WindowsApps\winget.exe", true),
                (@"2026/11/18 21:11:55 FEHLER 32 (0x00000020) Folgende Datei wird kopiert " + sp + @"\Desktop\WindowsDaSiTool.exe", false),
                (lockedDe, true),                                          // reason for data_0
                ("Das System kann auf die Datei nicht zugreifen.", true),     // reason for winget.exe
                (lockedDe, false),                                         // reason for the executable - stays visible
                ("Fehler: Die maximale Anzahl von Wiederholungsversuchen wurde überschritten.", true),
                ("Fehler: Die maximale Anzahl von Wiederholungsversuchen wurde überschritten.", true),
                ("Wartezeit: 1 Sekunden... Wiederholung...", false),        // executable, a second attempt follows
                (@"2026/11/18 21:11:56 FEHLER 32 (0x00000020) Folgende Datei wird kopiert " + sp + @"\Desktop\WindowsDaSiTool.exe", false),
                (lockedDe, false),
                ("Fehler: Die maximale Anzahl von Wiederholungsversuchen wurde überschritten.", false),
                (@"2026/11/18 21:11:56 FEHLER 1224 (0x000004C8) Folgende Datei wird kopiert " + sp + @"\AppData\Local\b\c.dll", true),
                ("Der Vorgang ist bei einer Datei mit einem geöffneten Bereich, der einem Benutzer zugeordnet ist, nicht anwendbar.", true),
                ("Fehler: Die maximale Anzahl von Wiederholungsversuchen wurde überschritten.", true),
                ("------------------------------------------------------------------------------", false),
                ("Verzeich.:      3609      3598      3556         0         0        96", false),
            };
            var wrong = report.Where(x => v.Swallow(x.Line) != x.Swallow).Select(x => x.Line).ToList();
            Check("interleaved messages: AppData swallowed, program file and summary visible", wrong.Count == 0, string.Join(" || ", wrong));
            Check("interleaved messages: three files in AppData, the program file counts as another error",
                v.Count == 3 && v.OtherErrors == 2, $"{v.Count} / {v.OtherErrors}");
            Check("interleaved messages: reasons assigned correctly",
                v.ReasonByCode[32] == lockedDe && v.ReasonByCode[1920] == "Das System kann auf die Datei nicht zugreifen."
                && v.ReasonByCode[1224].StartsWith("Der Vorgang ist bei einer Datei"));
            Check("error 1224 (mapped file of a running program) is expected like 32", v.AllExpected
                && RobocopySkips.Expected.Contains(1224));
            Check("access denied stays a real error", !RobocopySkips.Expected.Contains(5));
        }

        Console.WriteLine("\n== Exclusion list: caches and machine-bound state ==");
        {
            var ap = Path.Combine(root, "ausschluss", "Anwender");
            var included = ProfileExcludes.Build(ap, includeAppData: true);
            bool Contains(string rel) => included.Contains(Path.Combine(ap, rel), StringComparer.OrdinalIgnoreCase);
            Check("winget state (App Installer) stays out - cause of 0x8A150009",
                Contains(@"AppData\Local\Packages\Microsoft.DesktopAppInstaller_8wekyb3d8bbwe")
                && Contains(@"AppData\Local\Packages\Microsoft.Winget.Source_8wekyb3d8bbwe"));
            Check("Windows shell (search/widgets) stays out",
                Contains(@"AppData\Local\Packages\MicrosoftWindows.Client.CBS_cw5n1h2txyewy")
                && Contains(@"AppData\Local\Packages\Microsoft.Windows.Search_cw5n1h2txyewy"));
            Check("graphics caches of the browsers stay out",
                Contains(@"AppData\Local\Microsoft\Edge\User Data\GrShaderCache")
                && Contains(@"AppData\Local\Microsoft\Edge\User Data\ShaderCache")
                && Contains(@"AppData\Local\Google\Chrome\User Data\Default\GPUCache")
                && Contains(@"AppData\Local\BraveSoftware\Brave-Browser\User Data\Default\DawnWebGPUCache"));
            Check("as before: cache in the default profile", Contains(@"AppData\Local\Microsoft\Edge\User Data\Default\Cache")
                && Contains(@"AppData\Local\Google\Chrome\User Data\Default\Cache"));
            Check("the browser profiles themselves stay in",
                !Contains(@"AppData\Local\Microsoft\Edge\User Data") && !Contains(@"AppData\Local\Microsoft\Edge\User Data\Default")
                && !Contains(@"AppData\Local\Packages"));
            Check("everything lives in AppData", ProfileExcludes.AppDataExcludes().All(a => a.StartsWith(@"AppData\", StringComparison.Ordinal)));
            Check("app aliases (WindowsApps) stay out - error 1920", Contains(@"AppData\Local\Microsoft\WindowsApps"));

            // The tool runs from the target profile's desktop.
            var targetP = Path.Combine(root, "selbst", "Users", "Anwender123");
            var backupP = Path.Combine(root, "selbst", "DASI", "Benutzerprofil");
            Check("running tool in the target profile: the same place in the backup",
                ProfileExcludes.RunningProgramInBackup(targetP, backupP, Path.Combine(targetP, "Desktop", "WindowsDaSiTool.exe"))
                == Path.Combine(backupP, "Desktop", "WindowsDaSiTool.exe"));
            Check("running tool outside the profile: nothing to leave out",
                ProfileExcludes.RunningProgramInBackup(targetP, backupP, Path.Combine(root, "selbst", "USB", "WindowsDaSiTool.exe")) is null
                && ProfileExcludes.RunningProgramInBackup(targetP, backupP, Path.Combine(root, "selbst", "Users", "Anwender1234", "x.exe")) is null
                && ProfileExcludes.RunningProgramInBackup(targetP, backupP, null) is null);
            Check("no duplicates", included.Count == included.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }

        Console.WriteLine("\n== winget: return values and output ==");
        {
            Check("setup's value: read from winget's output, also in English",
                WingetErrors.InstallerExitCode("a\nInstallation fehlgeschlagen mit Exitcode: 1603\nDas Protokoll ...") == 1603
                && WingetErrors.InstallerExitCode("Installer failed with exit code: 2147942512") == 2147942512
                && WingetErrors.InstallerExitCode("Erfolgreich installiert") is null && WingetErrors.InstallerExitCode(null) is null);
            Check("setup's value: the frequent ones explained, the others not",
                WingetErrors.InstallerExplanation(1603, De)!.Contains("(1603)") && WingetErrors.InstallerExplanation(1618, De)!.Contains("andere Installation")
                && WingetErrors.InstallerExplanation(112, De) == WingetErrors.InstallerExplanation(2147942512, De)
                && WingetErrors.InstallerExplanation(-2147024784, De) == WingetErrors.InstallerExplanation(112, De)
                && WingetErrors.InstallerExplanation(17004, De) is null);
            Check("winget's own values for refusing setups and a full disk explained",
                WingetErrors.Explanation(WingetErrors.DiskFull, De) == WingetErrors.InstallerExplanation(112, De)
                && WingetErrors.Explanation(WingetErrors.InstallCancelled, De)!.Contains("selbst abgebrochen")
                && WingetErrors.RefusesAdministrator(WingetErrors.ProhibitsElevation) && !WingetErrors.RefusesAdministrator(1603));
            var gb = 1024L * 1024 * 1024;
            Check("little space on the Windows drive: named with the failure, otherwise not",
                WingetService.LowSpaceNote("C:\\", 3 * gb).StartsWith(" Auf C:\\ sind nur noch ") && WingetService.LowSpaceNote("C:\\", 3 * gb).EndsWith(" frei.")
                && WingetService.LowSpaceNote("C:\\", 50 * gb) == "" && WingetService.LowSpaceNote("C:\\", null) == ""
                && WingetService.SystemDriveSpace() is { Free: > 0 } here && here.Drive.Length > 0,
                WingetService.LowSpaceNote("C:\\", 3 * gb));
            Check("description: the setup's value explains winget's 'setup failed'",
                WingetService.DescribeResult(new ProcessResult(unchecked((int)0x8A150006), "Installation fehlgeschlagen mit Exitcode: 2147942512", null))
                    == "ExitCode -1978335226 (0x8A150006): Auf dem Laufwerk ist nicht genug Speicherplatz frei. - Installation fehlgeschlagen mit Exitcode: 2147942512"
                && WingetService.DescribeResult(new ProcessResult(unchecked((int)0x8A150006), "Installation fehlgeschlagen mit Exitcode: 17004", null))
                    == "ExitCode -1978335226 (0x8A150006): Installation fehlgeschlagen mit Exitcode: 17004",
                WingetService.DescribeResult(new ProcessResult(unchecked((int)0x8A150006), "Installation fehlgeschlagen mit Exitcode: 2147942512", null)));
            // As the signed-in user without administrator rights: the parts without Windows.
            Check("as the user: cmd runs the program with its output into the file",
                UserTask.CommandLine(@"C:\Users\A\AppData\Local\Microsoft\WindowsApps\winget.exe", "install --id X", @"C:\Users\A\AppData\Local\Temp\DaSi-1.txt")
                == "/d /s /c \"\"C:\\Users\\A\\AppData\\Local\\Microsoft\\WindowsApps\\winget.exe\" install --id X > \"C:\\Users\\A\\AppData\\Local\\Temp\\DaSi-1.txt\" 2>&1\"");
            var userScript = UserTask.Script("DaSi-Benutzer-1", @"PC\O'Neil", "/d /s /c \"x\"", 1800);
            Check("as the user: the task in their session, without administrator rights, also on battery, removed afterwards",
                userScript.StartsWith("$ProgressPreference = 'SilentlyContinue'\n") && userScript.Contains("-UserId 'PC\\O''Neil' -LogonType Interactive -RunLevel Limited")
                && userScript.Contains("-Argument '/d /s /c \"x\"'") && userScript.Contains("-AllowStartIfOnBatteries -DontStopIfGoingOnBatteries")
                && userScript.Contains("(New-TimeSpan -Seconds 1800)") && userScript.Contains("AddSeconds(1800)") && userScript.Contains("Unregister-ScheduledTask -TaskName $taskName")
                && !userScript.Contains('\r'), userScript);
            var designScript = WindowsDesign.ApplyScript(@"C:\Windows\Resources\Themes\DaSi-Design.theme", @"PC\O'Neil");
            Check("design as the signed-in user: the task also starts on battery and keeps running when the plug is pulled",
                designScript.Contains("$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries")
                && designScript.Contains("-Principal $principal -Settings $settings -Force") && designScript.Contains(@"$user = 'PC\O''Neil'")
                && designScript.Contains(@"$design = 'C:\Windows\Resources\Themes\DaSi-Design.theme'")
                && designScript.StartsWith("$ProgressPreference = 'SilentlyContinue'\n") && !designScript.Contains('\r'), designScript);
            var psOk = new ProcessResult(0, "DASI-RESULT:2316632150\r\n", null);
            Check("as the user: the task's exit code (unsigned) with the program's output",
                UserTask.Result(psOk, "Ausgabe") is { Started: true, ExitCode: var signed, Output: "Ausgabe" } && signed == WingetErrors.ProhibitsElevation
                && UserTask.Result(new ProcessResult(0, "DASI-RESULT:0", null), null) is { Started: true, ExitCode: 0, Output: "" });
            Check("as the user: time limit, not started, Windows' error, PowerShell missing",
                UserTask.Result(new ProcessResult(0, "DASI-TIMEOUT", null), "halb") is { Started: false, Output: "halb" } timeout && timeout.StartError!.Contains("Zeitlimit")
                && UserTask.Result(new ProcessResult(0, "DASI-NOTSTARTED", null), null).StartError!.Contains("nicht angelaufen")
                && UserTask.Result(new ProcessResult(1, "\r\nRegister-ScheduledTask : Zuordnungen von Kontennamen ...\r\n+ ...", null), null).StartError
                   == "Register-ScheduledTask : Zuordnungen von Kontennamen ..."
                && UserTask.Result(new ProcessResult(1, "", null), null).StartError == "PowerShell endete mit 1."
                && UserTask.Result(new ProcessResult(-1, "", "nicht gefunden"), null).StartError == "nicht gefunden");
            var noAlias = Path.Combine(Path.GetTempPath(), "dasi-ohne-alias-" + Guid.NewGuid().ToString("N"));
            Check("as the user: winget from their PATH without an alias of their own",
                UserTask.Winget(new InteractiveUser("PC\\A", noAlias)) == "winget.exe" && UserTask.Winget(new InteractiveUser("PC\\A", null)) == "winget.exe");
            Check("0x8A150009 is -1978335223 (value from the log)", WingetErrors.IndexTooNew == -1978335223);
            Check("existing values unchanged", WingetErrors.AlreadyUpToDate == -1978335189
                && WingetErrors.AlreadyInstalled == -1978335135 && WingetErrors.NotFound == -1978335212);
            Check("hex notation as in the winget docs", WingetErrors.Hex(-1978335223) == "0x8A150009", WingetErrors.Hex(-1978335223));
            Check("broken source detected", WingetErrors.SourceBroken(WingetErrors.IndexTooNew)
                && WingetErrors.SourceBroken(WingetErrors.IndexCorrupt) && WingetErrors.SourceBroken(WingetErrors.SourcesCorrupt)
                && WingetErrors.SourceBroken(WingetErrors.SourceDataMissing));
            Check("package errors are not a broken source", !WingetErrors.SourceBroken(0) && !WingetErrors.SourceBroken(WingetErrors.NotFound)
                && !WingetErrors.SourceBroken(WingetErrors.AlreadyInstalled) && !WingetErrors.SourceBroken(1603));
            Check("also detected from the output", WingetErrors.SourceBroken(1, "0x8a150009 : Cannot write to index; it is a higher schema version")
                && !WingetErrors.SourceBroken(1, "Installer failed with exit code: 1603"));
            Check("explanation for 0x8A150009", WingetErrors.Explanation(WingetErrors.IndexTooNew, De)?.Contains("neueren winget-Fassung") == true);
            Check("no explanation for unknown values", WingetErrors.Explanation(1603, De) is null);
            // As on 2026-11-29 with Microsoft.Office.
            var hash = WingetService.DescribeResult(new ProcessResult(WingetErrors.HashMismatch,
                "Downloading https://officecdn.microsoft.com/pr/wsus/setup.exe\nInstaller hash does not match; this cannot be overridden when running as admin", null));
            Check("hash mismatch (0x8A150011): explained, winget's message kept",
                hash.StartsWith("ExitCode -1978335215 (0x8A150011): Der Hersteller hat die Setup-Datei geändert") && hash.Contains("von der Seite des Herstellers")
                && hash.EndsWith("Installer hash does not match; this cannot be overridden when running as admin"), hash);

            // That is how the output arrived: progress spinner and a line full of
            // spaces, overwritten by carriage returns.
            var raw = "   - \r   \\ \r   | \r   / \r" + new string(' ', 120) + "\r"
                      + "An unexpected error occurred while executing the command:\r\n"
                      + "0x8a150009 : Cannot write to index; it is a higher schema version\r\n";
            var message = WingetErrors.LastMessage(raw);
            Check("output: only the message, without spinner and blank lines",
                message == "An unexpected error occurred while executing the command: | 0x8a150009 : Cannot write to index; it is a higher schema version",
                message);
            Check("output: progress bars drop out",
                WingetErrors.LastMessage("Gefunden Firefox [Mozilla.Firefox.de]\n  ██████████████▒▒▒▒▒▒  40.0 MB / 70.1 MB\nInstallation fehlgeschlagen mit Exitcode: 1603\n")
                == "Gefunden Firefox [Mozilla.Firefox.de] | Installation fehlgeschlagen mit Exitcode: 1603");
            Check("output: empty stays empty", WingetErrors.LastMessage("") == "" && WingetErrors.LastMessage(" \r - \r\n") == "");

            var folder = new[]
            {
                @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.9.25200.0_x64__8wekyb3d8bbwe",
                @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.26.430.0_x64__8wekyb3d8bbwe",
                @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.21.10120.0_x64__8wekyb3d8bbwe",
            };
            var sorted = WingetErrors.NewestFirst(folder);
            Check("App Installer: newest version first (1.26 before 1.21 before 1.9)",
                sorted[0].Contains("_1.26.") && sorted[1].Contains("_1.21.") && sorted[2].Contains("_1.9."), string.Join(" ", sorted.Select(Path.GetFileName)));
            Check("App Installer: version from the folder name", WingetErrors.FolderVersion(folder[1]) == new Version(1, 26, 430, 0)
                && WingetErrors.FolderVersion(@"C:\x\Microsoft.DesktopAppInstaller_kaputt") is null);
        }

        Console.WriteLine("\n== Desktop icons: turning system icons on ==");
        {
            const string thisPc = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
            const string user = "::{59031a47-3f72-44a7-89c5-5595fe6b30ee}";
            const string recycleBin = "::{645FF040-5081-101B-9F08-00AA002F954E}";
            Check("ID of a system icon", DesktopIcons.SystemIconId(thisPc) == "{20D04FE0-3AEA-1069-A2D8-08002B30309D}"
                && DesktopIcons.SystemIconId(user) == "{59031A47-3F72-44A7-89C5-5595FE6B30EE}");
            Check("files and unknown IDs are not system icons", DesktopIcons.SystemIconId("Firefox.lnk") is null
                && DesktopIcons.SystemIconId("::{00000000-0000-0000-0000-000000000000}") is null);

            // As in the log: the old desktop had "This PC" and the user folder
            // ("Anwender"), the new one only the Recycle Bin.
            var old = new DesktopLayout
            {
                Width = 1920, Height = 1080,
                Icons = { new(thisPc, "Dieser PC", 10, 10), new(user, "Anwender", 10, 110), new(recycleBin, "Papierkorb", 10, 210), new("Firefox.lnk", "Firefox", 10, 310) }
            };
            var freshDesk = new TestDesktop(1920, 1080, autoArrange: false, grid: true, new DesktopIcon(recycleBin, "Papierkorb", 5, 5));
            Check("missing system icons: exactly the two", DesktopIcons.MissingSystemIcons(old, freshDesk.Icons())
                .SequenceEqual(new[] { "{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "{59031A47-3F72-44A7-89C5-5595FE6B30EE}" }));

            // After switching on, Explorer shows them - here: at the next look.
            List<string>? requested = null;
            DesktopIcons.OpenDesktop = () => freshDesk;
            var resultSystem = DesktopIcons.Restore(old, TimeSpan.FromSeconds(8), k =>
            {
                requested = k.ToList();
                freshDesk.AddedLater = (0, new DesktopIcon(thisPc, "Dieser PC", 100, 100));
                freshDesk.Add(new DesktopIcon(user.ToUpperInvariant(), "Anwender123", 100, 200));
                return true;
            });
            Check("turning on: called with the missing IDs", requested?.Count == 2, string.Join(", ", requested ?? new()));
            Check("turning on: desktop refreshed afterwards", freshDesk.Log.Contains("aktualisieren"));
            Check("turning on: reported", resultSystem.TurnedOn?.Count == 2);
            Check("user folder has a different name here (Anwender123) - matched anyway, through the ID",
                freshDesk.PositionOf(user.ToUpperInvariant()) == (10, 110));
            Check("This PC to its place", freshDesk.PositionOf(thisPc) == (10, 10));
            Check("only Firefox still missing", resultSystem.Missing.Count == 1 && resultSystem.Missing[0].Name == "Firefox.lnk",
                string.Join(", ", resultSystem.Missing.Select(f => f.Name)));

            // Where do the missing icons come from? Firefox.lnk is in the backup's
            // desktop folder, "Finalisierung.lnk" is not - it was on the public
            // desktop.
            var savedDesktop = Path.Combine(root, "herkunft", "Benutzerprofil", "Desktop");
            Directory.CreateDirectory(savedDesktop);
            File.WriteAllText(Path.Combine(savedDesktop, "Firefox.lnk"), "x");
            var missingH = new List<DesktopIcon> { new("Firefox.lnk", "Firefox", 1, 1), new("Finalisierung.lnk", "Finalisierung", 2, 2), new(thisPc, "Dieser PC", 3, 3) };
            var (inProfile, foreign) = DesktopIcons.ByOrigin(missingH, savedDesktop);
            Check("origin: file in the desktop folder of the backup comes with the profile",
                inProfile.Select(f => f.Name).SequenceEqual(new[] { "Firefox.lnk", thisPc }));
            Check("origin: not in the profile (public desktop)", foreign.Count == 1 && foreign[0].Name == "Finalisierung.lnk");
            var (withoutFolder, withoutForeign) = DesktopIcons.ByOrigin(missingH, Path.Combine(root, "herkunft", "gibt-es-nicht"));
            Check("origin: without a profile in the backup everything counts as the profile", withoutFolder.Count == 3 && withoutForeign.Count == 0);

            var again = DesktopIcons.Restore(old, TimeSpan.Zero, k => throw new InvalidOperationException("must not happen"));
            Check("if all system icons are there, nothing is turned on", again.TurnedOn is null);
            var without = new TestDesktop(1920, 1080, false, true);
            DesktopIcons.OpenDesktop = () => without;
            var resultWithout = DesktopIcons.Restore(old, TimeSpan.Zero, k => false);
            Check("if turning on fails, nothing is listed as turned on", resultWithout.TurnedOn is null && resultWithout.Missing.Count == 4);
            DesktopIcons.OpenDesktop = () => OperatingSystem.IsWindows() ? ExplorerDesktop.Open() : throw new PlatformNotSupportedException();
        }

        Console.WriteLine("\n== Checking the browser profile after writing back ==");
        {
            // Like Chrome: "Local State" at the top, two profiles with Preferences & co.
            var backupCh = Path.Combine(root, "abgleich", "Chrome-Profil");
            void WriteFileUnder(string baseFolder, string rel, string content)
            {
                var f = Path.Combine(baseFolder, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(f)!);
                File.WriteAllText(f, content);
            }
            WriteFileUnder(backupCh, "Local State", "{\"profile\":{\"last_used\":\"Profile 1\",\"info_cache\":{}}, \"os_crypt\":{}}");
            WriteFileUnder(backupCh, Path.Combine("Default", "Preferences"), new string('d', 4000));
            WriteFileUnder(backupCh, Path.Combine("Default", "Bookmarks"), new string('b', 900));
            WriteFileUnder(backupCh, Path.Combine("Profile 1", "Preferences"), new string('p', 5000));
            WriteFileUnder(backupCh, Path.Combine("Profile 1", "History"), new string('h', 20000));
            WriteFileUnder(backupCh, Path.Combine("Crowd Deny", "1.0", "manifest.json"), "x");
            Check("profiles detected: Default and Profile 1 (not \"Crowd Deny\")",
                ProfileComparison.Profiles(backupCh).SequenceEqual(new[] { "Default", "Profile 1" }),
                string.Join(", ", ProfileComparison.Profiles(backupCh)));

            // Copied completely.
            var targetUd = Path.Combine(root, "abgleich", "User Data");
            foreach (var f in Directory.GetFiles(backupCh, "*", SearchOption.AllDirectories))
                WriteFileUnder(targetUd, Path.GetRelativePath(backupCh, f), File.ReadAllText(f));
            Check("complete: no difference", ProfileComparison.Differences(backupCh, targetUd).Count == 0,
                string.Join(", ", ProfileComparison.Differences(backupCh, targetUd)));

            // As on 2026-11-19: Chrome was running and, when it exited, wrote a fresh
            // "Local State" and "Preferences" over the restored profile.
            File.WriteAllText(Path.Combine(targetUd, "Local State"), "{\"profile\":{}}");
            File.WriteAllText(Path.Combine(targetUd, "Profile 1", "Preferences"), "{}");
            File.Delete(Path.Combine(targetUd, "Default", "Bookmarks"));
            var differences = ProfileComparison.Differences(backupCh, targetUd);
            Check("overwritten: Local State, Preferences and missing bookmarks are detected",
                differences.Contains("Local State") && differences.Contains(Path.Combine("Profile 1", "Preferences"))
                && differences.Contains(Path.Combine("Default", "Bookmarks")) && differences.Count == 3, string.Join(", ", differences));
            Check("files that were not backed up do not count", !differences.Contains(Path.Combine("Default", "History")));

            // Firefox: profiles.ini and Profiles\xxxx.default-release\prefs.js
            var ff = Path.Combine(root, "abgleich", "Firefox-Profil");
            WriteFileUnder(ff, "profiles.ini", "[Profile0]\nPath=Profiles/abcd.default-release\n");
            WriteFileUnder(ff, Path.Combine("Profiles", "abcd.default-release", "prefs.js"), "user_pref(\"a\", 1);");
            WriteFileUnder(ff, Path.Combine("Profiles", "abcd.default-release", "places.sqlite"), new string('s', 3000));
            Check("Firefox: profile under Profiles detected",
                ProfileComparison.Profiles(ff).SequenceEqual(new[] { Path.Combine("Profiles", "abcd.default-release") }));
            var ffTarget = Path.Combine(root, "abgleich", "Firefox");
            Check("Firefox: empty target - all important files missing",
                ProfileComparison.Differences(ff, ffTarget).Count == 3, string.Join(", ", ProfileComparison.Differences(ff, ffTarget)));
            Check("without a backup: nothing to compare", ProfileComparison.Differences(Path.Combine(root, "abgleich", "fehlt"), ffTarget).Count == 0);
        }

        Console.WriteLine("\n== Wallpaper: solid color ==");
        {
            Check("read the color from the registry", Wallpaper.ReadColor("0 99 177") == ((byte)0, (byte)99, (byte)177)
                && Wallpaper.ReadColor("  255 255 255 ") == ((byte)255, (byte)255, (byte)255));
            Check("invalid colors are rejected", Wallpaper.ReadColor("256 0 0") is null && Wallpaper.ReadColor("0,99,177") is null
                && Wallpaper.ReadColor("") is null && Wallpaper.ReadColor(null) is null && Wallpaper.ReadColor("1 2") is null);
            var blue = ((byte)0, (byte)99, (byte)177);
            Check("color back into registry form", Wallpaper.ColorText(blue) == "0 99 177");
            Check("color as hex", Wallpaper.Hex(blue) == "#0063B1", Wallpaper.Hex(blue));
            Check("COLORREF for SetSysColors (0x00BBGGRR)", Wallpaper.ColorRef(blue) == 0xB16300, Wallpaper.ColorRef(blue).ToString("X6"));

            // What is configured? (BackgroundType: 0 image, 1 solid color, 2 slideshow, 3 Spotlight)
            Check("solid color according to Windows (BackgroundType 1)",
                Wallpaper.Determine(@"C:\Windows\Web\Wallpaper\Windows\img0.jpg", true, 1, "0 99 177") == WallpaperKind.SolidColor);
            Check("solid color: no image path, color set (older Windows without BackgroundType)",
                Wallpaper.Determine("", false, null, "0 99 177") == WallpaperKind.SolidColor);
            Check("image", Wallpaper.Determine(@"C:\Users\A\Pictures\Urlaub.jpg", true, 0, "0 0 0") == WallpaperKind.Image
                && Wallpaper.Determine(@"C:\Users\A\Pictures\Urlaub.jpg", true, null, null) == WallpaperKind.Image);
            Check("slideshow/Spotlight without a current image: changing", Wallpaper.Determine("", false, 2, "0 0 0") == WallpaperKind.Changing
                && Wallpaper.Determine(null, false, 3, null) == WallpaperKind.Changing);
            Check("slideshow with a current image: the image", Wallpaper.Determine(@"C:\x\TranscodedWallpaper", true, 2, null) == WallpaperKind.Image);
            Check("image path without a file: unknown", Wallpaper.Determine(@"C:\weg.jpg", false, 0, "0 0 0") == WallpaperKind.Unknown);

            // Windows' cache is no place for the wallpaper.
            Check("cache: TranscodedWallpaper and CachedFiles detected",
                Wallpaper.IsWindowsCache(@"C:\Users\A\AppData\Roaming\Microsoft\Windows\Themes\TranscodedWallpaper")
                && Wallpaper.IsWindowsCache(@"C:\Users\A\AppData\Roaming\Microsoft\Windows\Themes\CachedFiles\CachedImage_1920_1080_POS4.jpg")
                && Wallpaper.IsWindowsCache(@"D:\DASI_PC_01_01_2026\Design\TranscodedWallpaper"));
            Check("cache: ordinary images and installed themes not",
                !Wallpaper.IsWindowsCache(@"C:\Users\A\Pictures\Urlaub.jpg")
                && !Wallpaper.IsWindowsCache(@"C:\Users\A\AppData\Local\Microsoft\Windows\Themes\Natur\DesktopBackground\img1.jpg")
                && !Wallpaper.IsWindowsCache(@"C:\Windows\Web\Wallpaper\Windows\img0.jpg")
                && !Wallpaper.IsWindowsCache(null) && !Wallpaper.IsWindowsCache(""));
            Check("cache of a profile",
                Wallpaper.Cache(Path.Combine(root, "Anwender"))!.EndsWith(Path.Combine("Themes", "TranscodedWallpaper"))
                && Wallpaper.Cache(null) is null);
            byte[] kJpg = { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10 }, kPng = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A },
                   kBmp = { 0x42, 0x4D, 1, 2 }, kGif = { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61 },
                   kWebp = { 0x52, 0x49, 0x46, 0x46, 1, 2, 3, 4, 0x57, 0x45, 0x42, 0x50 }, kOther = { 1, 2, 3, 4 };
            Check("image type from the first bytes",
                Wallpaper.ImageExtension(kJpg) == ".jpg" && Wallpaper.ImageExtension(kPng) == ".png" && Wallpaper.ImageExtension(kBmp) == ".bmp"
                && Wallpaper.ImageExtension(kGif) == ".gif" && Wallpaper.ImageExtension(kWebp) == ".webp"
                && Wallpaper.ImageExtension(kOther) is null && Wallpaper.ImageExtension(ReadOnlySpan<byte>.Empty) is null);
            Check("name: the cache becomes Hintergrundbild.<extension>",
                Wallpaper.BackupName(@"C:\Users\A\AppData\Roaming\Microsoft\Windows\Themes\TranscodedWallpaper", kJpg) == "Hintergrundbild.jpg"
                && Wallpaper.BackupName(@"C:\Users\A\AppData\Roaming\Microsoft\Windows\Themes\TranscodedWallpaper", kPng) == "Hintergrundbild.png"
                && Wallpaper.BackupName(@"C:\Users\A\AppData\Roaming\Microsoft\Windows\Themes\CachedFiles\CachedImage_1920_1080_POS4.jpg", kJpg) == "Hintergrundbild.jpg"
                && Wallpaper.BackupName(@"D:\DASI\Design\TranscodedWallpaper", kOther) == "Hintergrundbild.jpg");
            Check("name: an ordinary image keeps its name, without an extension it gets the right one",
                Wallpaper.BackupName(@"C:\Users\A\Pictures\Urlaub.jpg", kJpg) == "Urlaub.jpg"
                && Wallpaper.BackupName(@"C:\Users\A\Pictures\Urlaub.jpeg", kPng) == "Urlaub.jpeg"
                && Wallpaper.BackupName(@"C:\x\Bild", kPng) == "Bild.png"
                && Wallpaper.BackupName(@"C:\x\Bild", kOther) == "Bild");

            // Saved and read back.
            var wp = Path.Combine(root, "hintergrund", "Hintergrundbild");
            Directory.CreateDirectory(wp);
            Wallpaper.Save(wp, new WallpaperSetting { Kind = "Volltonfarbe", Color = "0 99 177" });
            var read = Wallpaper.Load(wp);
            Check("Hintergrund.json: solid color read again", Wallpaper.IsSolidColor(read) && read!.Color == "0 99 177");
            Check("image setting is not a solid color",
                !Wallpaper.IsSolidColor(new WallpaperSetting { Kind = "Bild", Color = "0 0 0", Style = "10" }));
            Check("older backup without Hintergrund.json", Wallpaper.Load(Path.Combine(root, "hintergrund", "fehlt")) is null);
            File.WriteAllText(Path.Combine(root, "hintergrund", "kaputt.json"), "{");
            Directory.CreateDirectory(Path.Combine(root, "hintergrund", "kaputt"));
            File.WriteAllText(Path.Combine(root, "hintergrund", "kaputt", WallpaperSetting.FileName), "{ kaputt");
            Check("broken Hintergrund.json: null instead of a crash", Wallpaper.Load(Path.Combine(root, "hintergrund", "kaputt")) is null);

            // Availability: a backup that contains only the color.
            AppCatalog.HasWifiAdapter = () => true;
            var colorOnly = Path.Combine(root, "hintergrund");
            Check("restore: a solid color alone enables the item",
                AppCatalog.ForRestore(BackupItem.Design, colorOnly) is null, AppCatalog.ForRestore(BackupItem.Design, colorOnly)?.De);
            var emptyWp = Path.Combine(root, "hintergrund-leer");
            Directory.CreateDirectory(Path.Combine(emptyWp, "Benutzerprofil"));
            Check("restore: locked without wallpaper and design settings, with a reason",
                AppCatalog.ForRestore(BackupItem.Design, emptyWp)?.De == "Die gewählte Sicherung enthält kein Design (weder Hintergrund noch Design-Einstellungen).",
                AppCatalog.ForRestore(BackupItem.Design, emptyWp)?.De);
        }

        Console.WriteLine("\n== Windows theme file (Custom.theme) ==");
        {
            // This is what it looked like at the user's (shortened): at sign-in,
            // Windows wrote Background=0 0 0 back into the registry.
            const string theme = "; Copyright © Microsoft Corp.\r\n\r\n[Theme]\r\nDisplayName=Benutzerdefiniert\r\nSetLogonBackground=0\r\n\r\n"
                + "[Control Panel\\Cursors]\r\nArrow=%SystemRoot%\\cursors\\aero_arrow.cur\r\nDefaultValue=Windows Default\r\n\r\n"
                + "[Control Panel\\Desktop]\r\nWallpaper=%SystemRoot%\\web\\wallpaper\\Windows\\img0.jpg\r\nTileWallpaper=0\r\nWallpaperStyle=10\r\n\r\n"
                + "[VisualStyles]\r\nPath=%ResourceDir%\\Themes\\Aero\\Aero.msstyles\r\nColorStyle=NormalColor\r\nAutoColorization=0\r\nColorizationColor=0XC40078D4\r\nSystemMode=Light\r\nAppMode=Light\r\n\r\n"
                + "[Slideshow]\r\nInterval=1800000\r\nShuffle=1\r\n\r\n"
                + "[Control Panel\\Colors]\r\nBackground=0 0 0\r\n";
            var color = ThemeFile.ForColor(theme, ((byte)107, (byte)105, (byte)214));
            Check("solid color: Background in [Control Panel\\Colors] replaced", ThemeFile.Read(color, ThemeFile.ColorsSection, "Background") == "107 105 214");
            Check("solid color: image stays (like the Settings app), no slideshow",
                ThemeFile.Read(color, ThemeFile.DesktopSection, "Wallpaper") == @"%SystemRoot%\web\wallpaper\Windows\img0.jpg"
                && !color.Contains("[Slideshow]") && !color.Contains("Interval="));
            Check("solid color: everything else unchanged, line endings CRLF",
                color.Contains("DisplayName=Benutzerdefiniert\r\n") && color.Contains("ColorizationColor=0XC40078D4") && color.Contains("TileWallpaper=0")
                && !color.Replace("\r\n", "").Contains('\n') && color.EndsWith("\r\n"));
            var image = ThemeFile.ForImage(theme, @"C:\Users\Anwender\Pictures\Urlaub.jpg",
                new WallpaperSetting { Style = "6", Tile = "0", Color = "0 99 177" });
            Check("image: path, fit mode and border color entered",
                ThemeFile.Read(image, ThemeFile.DesktopSection, "Wallpaper") == @"C:\Users\Anwender\Pictures\Urlaub.jpg"
                && ThemeFile.Read(image, ThemeFile.DesktopSection, "WallpaperStyle") == "6"
                && ThemeFile.Read(image, ThemeFile.ColorsSection, "Background") == "0 99 177" && !image.Contains("[Slideshow]"));
            Check("WallpaperStyle is not Wallpaper (key compared exactly)",
                ThemeFile.Read(ThemeFile.Set(theme, ThemeFile.DesktopSection, "Wallpaper", "x"), ThemeFile.DesktopSection, "WallpaperStyle") == "10");
            var withoutColors = ThemeFile.ForColor("[Theme]\nDisplayName=x\n", ((byte)1, (byte)2, (byte)3));
            Check("missing sections are created (LF stays LF)",
                ThemeFile.Read(withoutColors, ThemeFile.ColorsSection, "Background") == "1 2 3" && withoutColors.Contains("\n[Control Panel\\Colors]\nBackground=1 2 3\n") && !withoutColors.Contains('\r'), withoutColors);
            var newKey = ThemeFile.Set("[A]\r\nx=1\r\n\r\n[B]\r\ny=2\r\n", "A", "z", "3");
            Check("new key at the end of its section, before the blank line", newKey == "[A]\r\nx=1\r\nz=3\r\n\r\n[B]\r\ny=2\r\n", newKey);
            var own = ThemeFile.ForApplying("[Theme]\r\nDisplayName=@%SystemRoot%\\x.dll,-1\r\nThemeId={1234}\r\nSetLogonBackground=0\r\n\r\n[Control Panel\\Desktop]\r\nWallpaper=a.jpg\r\n", "Design aus der Sicherung (DaSi)");
            Check("for applying: name of its own, without ThemeId, the rest stays",
                ThemeFile.Read(own, "Theme", "DisplayName") == "Design aus der Sicherung (DaSi)" && ThemeFile.Read(own, "Theme", "ThemeId") is null
                && own.Contains("SetLogonBackground=0\r\n") && ThemeFile.Read(own, ThemeFile.DesktopSection, "Wallpaper") == "a.jpg", own);
            var purpleW = ((byte)107, (byte)105, (byte)214);
            var withoutImage = ThemeFile.ForRestore(ThemeFile.Set(theme, ThemeFile.DesktopSection, "Wallpaper", ""), "x", purpleW, null, null, Array.Empty<DesignEntry>());
            var spotlight = ThemeFile.ForRestore(ThemeFile.Set(theme, ThemeFile.DesktopSection, "Wallpaper",
                @"C:\Windows\SystemApps\MicrosoftWindows.Client.CBS_cw5n1h2txyewy\DesktopSpotlight\Assets\Images\image_2.jpg"), "x", purpleW, null, null, Array.Empty<DesignEntry>());
            var withImage = ThemeFile.ForRestore(theme, "x", purpleW, null, null, Array.Empty<DesignEntry>());
            Check("restore, solid color: color in, empty image and Spotlight image replaced by img0, existing image stays",
                ThemeFile.Read(withoutImage, ThemeFile.ColorsSection, "Background") == "107 105 214"
                && ThemeFile.Read(withoutImage, ThemeFile.DesktopSection, "Wallpaper") == ThemeFile.FallbackImage
                && ThemeFile.Read(spotlight, ThemeFile.DesktopSection, "Wallpaper") == ThemeFile.FallbackImage
                && ThemeFile.Read(withImage, ThemeFile.DesktopSection, "Wallpaper") == @"%SystemRoot%\web\wallpaper\Windows\img0.jpg"
                && ThemeFile.Read(withImage, "Theme", "DisplayName") == "x" && !withImage.Contains("[Slideshow]"));
            var imageAgain = ThemeFile.ForRestore(theme, "x", null, @"C:\Users\A\Pictures\Urlaub.jpg", new WallpaperSetting { Style = "6" },
                new[] { new DesignEntry { Group = "Farben", Key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", Name = "SystemUsesLightTheme", Kind = "DWord", Value = "0" } });
            Check("restore, image: path, fit mode and light/dark in",
                ThemeFile.Read(imageAgain, ThemeFile.DesktopSection, "Wallpaper") == @"C:\Users\A\Pictures\Urlaub.jpg"
                && ThemeFile.Read(imageAgain, ThemeFile.DesktopSection, "WallpaperStyle") == "6"
                && ThemeFile.Read(imageAgain, ThemeFile.VisualStylesSection, "SystemMode") == "Dark");
            Check("case of section and key does not matter",
                ThemeFile.Read("[control panel\\COLORS]\r\nbackground = 9 9 9\r\n", ThemeFile.ColorsSection, "Background") == "9 9 9");

            var design = ThemeFile.ForDesign(theme, new[]
            {
                new DesignEntry { Group = "Farben", Key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", Name = "SystemUsesLightTheme", Kind = "DWord", Value = "0" },
                new DesignEntry { Group = "Farben", Key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", Name = "AppsUseLightTheme", Kind = "DWord", Value = "1" },
                new DesignEntry { Group = "Akzentfarbe", Key = @"Software\Microsoft\Windows\DWM", Name = "ColorizationColor", Kind = "DWord", Value = "-1006602028" },
                new DesignEntry { Group = "Akzentfarbe", Key = @"Control Panel\Desktop", Name = "AutoColorization", Kind = "String", Value = "1" },
                new DesignEntry { Group = "Mauszeiger", Key = @"Control Panel\Cursors", Name = "", Kind = "String", Value = "Windows-Voreinstellung (groß)" },
                new DesignEntry { Group = "Mauszeiger", Key = @"Control Panel\Cursors", Name = "Arrow", Kind = "ExpandString", Value = @"%SystemRoot%\cursors\aero_arrow_l.cur" },
                new DesignEntry { Group = "Mauszeiger", Key = @"Control Panel\Cursors", Name = "Hand", Kind = "String", Value = @"C:\x.cur" },
            });
            Check("design: light/dark as SystemMode/AppMode",
                ThemeFile.Read(design, ThemeFile.VisualStylesSection, "SystemMode") == "Dark" && ThemeFile.Read(design, ThemeFile.VisualStylesSection, "AppMode") == "Light");
            Check("design: accent color as 0X value, applied automatically",
                ThemeFile.Read(design, ThemeFile.VisualStylesSection, "ColorizationColor") == "0XC40078D4"
                && ThemeFile.Read(design, ThemeFile.VisualStylesSection, "AutoColorization") == "1");
            Check("design: cursor scheme as DefaultValue, cursors replaced, unknown ones not created",
                ThemeFile.Read(design, ThemeFile.CursorsSection, "DefaultValue") == "Windows-Voreinstellung (groß)"
                && ThemeFile.Read(design, ThemeFile.CursorsSection, "Arrow") == @"%SystemRoot%\cursors\aero_arrow_l.cur"
                && ThemeFile.Read(design, ThemeFile.CursorsSection, "Hand") is null);

            // The encoding is kept: UTF-16 with BOM, UTF-8 with BOM, ASCII; an umlaut in ASCII -> UTF-16.
            var dd = Path.Combine(root, "design-datei");
            Directory.CreateDirectory(dd);
            foreach (var (name, codec) in new (string, System.Text.Encoding)[]
            {
                ("utf16", new System.Text.UnicodeEncoding(false, true)), ("utf8", new System.Text.UTF8Encoding(true)), ("ascii", System.Text.Encoding.ASCII),
            })
            {
                var themeFile = Path.Combine(dd, name + ".theme");
                var themeStart = "[Control Panel\\Colors]\r\nBackground=0 0 0\r\n";
                File.WriteAllBytes(themeFile, codec.GetPreamble().Concat(codec.GetBytes(themeStart)).ToArray());
                var (read, detected) = ThemeFile.ReadFile(themeFile);
                ThemeFile.WriteFile(themeFile, ThemeFile.ForColor(read, ((byte)107, (byte)105, (byte)214)), detected);
                var themeBytes = File.ReadAllBytes(themeFile);
                var bomSame = themeBytes.Take(codec.GetPreamble().Length).SequenceEqual(codec.GetPreamble());
                var (reread, _) = ThemeFile.ReadFile(themeFile);
                Check($"encoding {name}: detected, written back the same, readable",
                    read == themeStart && bomSame && ThemeFile.Read(reread, ThemeFile.ColorsSection, "Background") == "107 105 214"
                    && !File.Exists(themeFile + ".dasi-new"));
            }
            var asciiFile = Path.Combine(dd, "ascii.theme");
            var (asciiText, asciiEncoding) = ThemeFile.ReadFile(asciiFile);
            ThemeFile.WriteFile(asciiFile, ThemeFile.ForImage(asciiText, @"C:\Users\Jürgen\Bilder\Strand.jpg", null), asciiEncoding);
            var asciiBytes = File.ReadAllBytes(asciiFile);
            Check("umlaut in an ASCII file: written as UTF-16 with BOM and readable again",
                asciiBytes[0] == 0xFF && asciiBytes[1] == 0xFE
                && ThemeFile.Read(ThemeFile.ReadFile(asciiFile).Content, ThemeFile.DesktopSection, "Wallpaper") == @"C:\Users\Jürgen\Bilder\Strand.jpg");
        }

        Console.WriteLine("\n== Design: Windows settings ==");
        {
            var designCatalog = DesignSettings.Catalog;
            const string pers = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
            const string dwm = @"Software\Microsoft\Windows\DWM";
            const string adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
            const string cur = @"Control Panel\Cursors";
            bool InCatalog(string s, string n) => designCatalog.Any(k => k.Key == s && k.Name == n);
            Check("catalog: light/dark for Windows and apps, transparency",
                InCatalog(pers, "SystemUsesLightTheme") && InCatalog(pers, "AppsUseLightTheme") && InCatalog(pers, "EnableTransparency"));
            Check("catalog: accent color (palette, DWM, automatic)",
                InCatalog(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette") && InCatalog(dwm, "AccentColor")
                && InCatalog(dwm, "ColorPrevalence") && InCatalog(@"Control Panel\Desktop", "AutoColorization"));
            Check("catalog: cursor scheme, size and cursors", InCatalog(cur, "") && InCatalog(cur, "CursorBaseSize") && InCatalog(cur, "Arrow") && InCatalog(cur, "Hand"));
            Check("catalog: taskbar and Start", InCatalog(adv, "TaskbarAl") && InCatalog(@"Software\Microsoft\Windows\CurrentVersion\Search", "SearchboxTaskbarMode")
                && InCatalog(adv, "Start_Layout"));
            Check("catalog: no protected values (widgets) and no screen positions",
                !InCatalog(adv, "TaskbarDa") && !designCatalog.Any(k => k.Key.Contains("StuckRects")));
            Check("catalog: no duplicates", designCatalog.Select(k => k.Key + "|" + k.Name).Distinct().Count() == designCatalog.Count);
            Check("catalog: only HKEY_CURRENT_USER paths (Software\\..., Control Panel\\...)",
                designCatalog.All(k => k.Key.StartsWith(@"Software\", StringComparison.Ordinal) || k.Key.StartsWith(@"Control Panel\", StringComparison.Ordinal)));

            // A simulated computer: dark, transparency on, accent #0063B1, taskbar on the left.
            var fakeReg = new Dictionary<string, (string Kind, string Data)>
            {
                [pers + "|SystemUsesLightTheme"] = ("DWord", "0"),
                [pers + "|AppsUseLightTheme"] = ("DWord", "0"),
                [pers + "|EnableTransparency"] = ("DWord", "1"),
                [dwm + "|AccentColor"] = ("DWord", unchecked((int)0xFFB16300).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                [@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent|AccentPalette"] = ("Binary", Convert.ToBase64String(new byte[] { 1, 2, 3, 4 })),
                [cur + "|"] = ("String", "Windows-Standard (groß)"),
                [cur + "|Arrow"] = ("ExpandString", @"%SystemRoot%\cursors\aero_arrow_l.cur"),
                [cur + "|Hand"] = ("ExpandString", @"C:\Users\Alt\Zeiger\eigene_hand.cur"),
                [adv + "|TaskbarAl"] = ("DWord", "0"),
            };
            var designValues = DesignSettings.ReadAll((s, n) => fakeReg.TryGetValue(s + "|" + n, out var v) ? v : null);
            Check("read: exactly the existing values", designValues.Count == fakeReg.Count, designValues.Count.ToString());
            Check("read: groups", DesignSettings.Groups(designValues, De) == "Farben, Akzentfarbe, Mauszeiger, Taskleiste", DesignSettings.Groups(designValues, De));
            Check("read: groups in English for the English log", DesignSettings.Groups(designValues, En) == "colors, accent color, mouse pointer, taskbar", DesignSettings.Groups(designValues, En));
            Check("read: a read error does not abort",
                DesignSettings.ReadAll((s, n) => n == "AppsUseLightTheme" ? throw new UnauthorizedAccessException() : fakeReg.TryGetValue(s + "|" + n, out var v) ? v : null).Count == fakeReg.Count - 1);
            var designSummary = DesignSettings.Summary(designValues, De);
            Check("summary for the log",
                designSummary == "Windows dunkel, Apps dunkel, Transparenz an, Akzentfarbe #0063B1, Mauszeiger \"Windows-Standard (groß)\", Taskleiste links", designSummary);
            Check("summary in English", DesignSettings.Summary(designValues, En).StartsWith("Windows dark, apps dark, transparency on"));
            Check("accent color from DWM (0xAABBGGRR)", DesignSettings.AccentHex(unchecked((int)0xFFB16300)) == "#0063B1");
            var withAuto = designValues.Append(new DesignEntry { Key = @"Control Panel\Desktop", Name = "AutoColorization", Kind = "DWord", Value = "1" }).ToList();
            Check("accent color automatic instead of a fixed color", DesignSettings.Summary(withAuto, De).Contains("Akzentfarbe automatisch"));

            // Mouse pointer from a custom scheme whose file is missing here.
            bool PointerPresent(string path) => path.Contains("aero_arrow");
            Check("cursor with an existing file is set", !DesignSettings.PointerMissing(designValues.First(e => e.Name == "Arrow"), PointerPresent));
            Check("cursor without a file is skipped", DesignSettings.PointerMissing(designValues.First(e => e.Name == "Hand"), PointerPresent));
            Check("scheme name and other values are never \"cursor without a file\"",
                !DesignSettings.PointerMissing(designValues.First(e => e.Name == "" && e.Group == "Mauszeiger"), PointerPresent)
                && !DesignSettings.PointerMissing(designValues.First(e => e.Name == "TaskbarAl"), PointerPresent));

            // Save and load.
            var designFolder = Path.Combine(root, "design", "DASI");
            DesignSettings.Save(designFolder, new DesignBackup { Computer = "PC", Created = new DateTime(2026, 11, 21), Values = designValues });
            var designRestored = DesignSettings.Load(designFolder);
            Check("Design.json: values read again, the same", designRestored is not null && designRestored.Values.Count == designValues.Count
                && designRestored.Values.Select(w => w.Key + w.Name + w.Kind + w.Value).SequenceEqual(designValues.Select(w => w.Key + w.Name + w.Kind + w.Value)));
            Check("Design.json: umlauts stay", designRestored!.Values.Any(w => w.Value == "Windows-Standard (groß)"));
            Check("one file: Design\\Design.json", File.Exists(Path.Combine(designFolder, "Design", "Design.json"))
                && !File.Exists(Path.Combine(designFolder, "Design", "Design-Einstellungen.json")));

            // Wallpaper and settings in one file - image with its origin.
            var first = Path.Combine(root, "design", "eins");
            DesignSettings.Save(first, new DesignBackup
            {
                Computer = "PC", Created = new DateTime(2026, 11, 21),
                Wallpaper = new WallpaperSetting { Kind = "Bild", Image = "Urlaub.jpg", ImagePath = @"C:\Users\Alt\Pictures\Urlaub.jpg",
                                                           Profile = @"C:\Users\Alt", Color = "0 0 0", Style = "6", Tile = "0" },
                Values = designValues,
            });
            var firstRestored = DesignSettings.Load(first);
            Check("one file: image read again together with origin and fit mode",
                firstRestored?.Wallpaper is { Kind: "Bild", Image: "Urlaub.jpg", Style: "6" } hb && hb.ImagePath == @"C:\Users\Alt\Pictures\Urlaub.jpg"
                && hb.Profile == @"C:\Users\Alt" && firstRestored.Values.Count == designValues.Count && firstRestored.Version == 2);
            var wallpaperOnly = Path.Combine(root, "design", "nur-hintergrund");
            DesignSettings.Save(wallpaperOnly, new DesignBackup { Wallpaper = new WallpaperSetting { Kind = "Volltonfarbe", Color = "107 105 214" } });
            Check("one file: only the wallpaper (settings not readable) is enough",
                DesignSettings.Exists(wallpaperOnly) && Wallpaper.IsSolidColor(DesignSettings.Load(wallpaperOnly)!.Wallpaper));
            AppCatalog.HasWifiAdapter = () => true;
            Check("one file: item enabled when restoring", AppCatalog.ForRestore(BackupItem.Design, wallpaperOnly) is null);

            // Interim version (backup of 2026-11-21, 20:41): settings in
            // Design\Design-Einstellungen.json, solid color separately in
            // Hintergrundbild\Hintergrund.json - stays restorable.
            var interimFolder = Path.Combine(root, "design", "zwischenfassung");
            Directory.CreateDirectory(Path.Combine(interimFolder, "Design"));
            File.WriteAllText(Path.Combine(interimFolder, "Design", "Design-Einstellungen.json"),
                "{ \"Version\": 1, \"Rechner\": \"PC\", \"Werte\": [ { \"Gruppe\": \"Farben\", \"Schluessel\": \"" + pers.Replace("\\", "\\\\")
                + "\", \"Name\": \"SystemUsesLightTheme\", \"Typ\": \"DWord\", \"Wert\": \"0\" } ] }");
            Directory.CreateDirectory(Path.Combine(interimFolder, "Hintergrundbild"));
            Wallpaper.Save(Path.Combine(interimFolder, "Hintergrundbild"), new WallpaperSetting { Kind = "Volltonfarbe", Color = "107 105 214" });
            var interim = DesignSettings.Load(interimFolder);
            Check("interim version: settings are read, the wallpaper comes from the old folder",
                interim is { Values.Count: 1, Wallpaper: null } && AppCatalog.HasWallpaper(interimFolder)
                && Wallpaper.IsSolidColor(Wallpaper.Load(Path.Combine(interimFolder, "Hintergrundbild"))));
            Check("interim version: item enabled when restoring", AppCatalog.ForRestore(BackupItem.Design, interimFolder) is null);

            // If both files are there, Design.json counts.
            DesignSettings.Save(interimFolder, new DesignBackup { Wallpaper = new WallpaperSetting { Kind = "Volltonfarbe", Color = "1 2 3" } });
            Check("Design.json takes precedence over the file of the interim version", DesignSettings.Load(interimFolder)?.Wallpaper?.Color == "1 2 3");
            Check("without a file: not present", !DesignSettings.Exists(Path.Combine(root, "design", "leer")));

            // Availability: design settings alone (wallpaper slideshow) are enough.
            AppCatalog.HasWifiAdapter = () => true;
            Check("restore: design settings alone enable the item",
                AppCatalog.ForRestore(BackupItem.Design, designFolder) is null, AppCatalog.ForRestore(BackupItem.Design, designFolder)?.De);
            var emptyD = Path.Combine(root, "design", "ohne");
            Directory.CreateDirectory(Path.Combine(emptyD, "Benutzerprofil"));
            Check("restore: reason names wallpaper and design settings",
                AppCatalog.ForRestore(BackupItem.Design, emptyD)?.De == "Die gewählte Sicherung enthält kein Design (weder Hintergrund noch Design-Einstellungen).",
                AppCatalog.ForRestore(BackupItem.Design, emptyD)?.De);

            // Folder options of Explorer and more of the taskbar.
            const string exp = @"Software\Microsoft\Windows\CurrentVersion\Explorer";
            Check("catalog: folder options (extensions, hidden files, open Explorer in, quick access, full path)",
                InCatalog(adv, "HideFileExt") && InCatalog(adv, "Hidden") && InCatalog(adv, "ShowSuperHidden") && InCatalog(adv, "LaunchTo")
                && InCatalog(exp, "ShowFrequent") && InCatalog(exp, "ShowRecent") && InCatalog(exp + @"\CabinetState", "FullPath")
                && designCatalog.Where(k => k.Group == "Ordneroptionen").All(k => k.Key.StartsWith(exp, StringComparison.Ordinal)));
            Check("catalog: not the views of single folders (Bags)", !designCatalog.Any(k => k.Key.Contains("Bags")));
            Check("catalog: more of the taskbar (Copilot, seconds, end task, all tray icons)",
                InCatalog(adv, "ShowCopilotButton") && InCatalog(adv, "ShowSecondsInSystemClock")
                && InCatalog(adv + @"\TaskbarDeveloperSettings", "TaskbarEndTask") && InCatalog(exp, "EnableAutoTray"));
            var withFolders = designValues.Concat(new[]
            {
                new DesignEntry { Group = "Ordneroptionen", Key = adv, Name = "HideFileExt", Kind = "DWord", Value = "0" },
                new DesignEntry { Group = "Ordneroptionen", Key = adv, Name = "Hidden", Kind = "DWord", Value = "1" },
            }).ToList();
            var folderSummary = DesignSettings.Summary(withFolders, De);
            Check("summary: file extensions and hidden files", folderSummary.EndsWith("Taskleiste links, Dateiendungen sichtbar, versteckte Dateien sichtbar"), folderSummary);
            Check("summary: file extensions hidden (English)",
                DesignSettings.Summary(new[] { new DesignEntry { Key = adv, Name = "HideFileExt", Kind = "DWord", Value = "1" } }, En) == "file extensions hidden");
            Check("groups: folder options", DesignSettings.Groups(withFolders, De).EndsWith("Taskleiste, Ordneroptionen") && DesignSettings.Groups(withFolders, En).EndsWith("taskbar, folder options"), DesignSettings.Groups(withFolders, En));
            Check("group names: stored German as in 1.3.0, an unknown one stays as it is",
                DesignGroups.Colors == "Farben" && DesignGroups.Accent == "Akzentfarbe" && DesignGroups.Pointer == "Mauszeiger" && DesignGroups.Taskbar == "Taskleiste"
                && DesignGroups.Start == "Start" && DesignGroups.FolderOptions == "Ordneroptionen" && DesignGroups.Label("Neu", En) == "Neu" && DesignGroups.Label(DesignGroups.Start, En) == "Start"
                && WallpaperSetting.KindImage == "Bild" && WallpaperSetting.KindSolidColor == "Volltonfarbe");

            // Hide the taskbar automatically: bit 0 of byte 8 in StuckRects3\Settings -
            // the rest is position and size on the old screen and stays as it is here.
            var stuck = new byte[48];
            stuck[8] = 0x02; stuck[12] = 3; stuck[40] = 0x80;
            Check("auto-hide: off", DesignSettings.AutoHideOf(stuck) == false);
            var hiddenBar = DesignSettings.WithAutoHide(stuck, true)!;
            Check("auto-hide: switching on changes only that bit",
                DesignSettings.AutoHideOf(hiddenBar) == true && hiddenBar[8] == 0x03 && stuck[8] == 0x02
                && hiddenBar.Where((_, i) => i != 8).SequenceEqual(stuck.Where((_, i) => i != 8)));
            Check("auto-hide: switching off again", DesignSettings.WithAutoHide(hiddenBar, false)!.SequenceEqual(stuck));
            Check("auto-hide: value too short or missing - unknown",
                DesignSettings.AutoHideOf(new byte[8]) is null && DesignSettings.AutoHideOf(null) is null && DesignSettings.WithAutoHide(new byte[3], true) is null);

            // The new entries of Design.json - written only when there.
            var withFonts = Path.Combine(root, "design", "schriften");
            DesignSettings.Save(withFonts, new DesignBackup
            {
                Values = designValues, TaskbarAutoHide = true,
                Fonts = new() { new FontEntry { Name = "Roboto Regular (TrueType)", File = "Roboto-Regular.ttf" } },
            });
            var withFontsJson = File.ReadAllText(Path.Combine(withFonts, "Design", "Design.json"));
            Check("Design.json: auto-hide and fonts read again",
                DesignSettings.Load(withFonts) is { TaskbarAutoHide: true, Fonts: [{ Name: "Roboto Regular (TrueType)", File: "Roboto-Regular.ttf" }] }
                && withFontsJson.Contains("\"TaskleisteAutomatischAusblenden\": true") && withFontsJson.Contains("\"Datei\": \"Roboto-Regular.ttf\""), withFontsJson);
            Check("Design.json: without them no new entries - as written by older versions",
                designRestored.TaskbarAutoHide is null && designRestored.Fonts is null
                && !File.ReadAllText(Path.Combine(designFolder, "Design", "Design.json")).Contains("Ausblenden"));
            var fontsOnly = Path.Combine(root, "design", "nur-schriften");
            DesignSettings.Save(fontsOnly, new DesignBackup { Fonts = new() { new FontEntry { Name = "A (TrueType)", File = "a.ttf" } } });
            Check("fonts alone are a design backup", DesignSettings.Exists(fontsOnly));
        }

        Console.WriteLine("\n== Every part of the design in a folder of its own ==");
        {
            var adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
            var pers = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
            DesignEntry Value(string group, string key, string name, string value) => new() { Group = group, Key = key, Name = name, Kind = "DWord", Value = value };
            DesignPart Part(params DesignEntry[] values) => new() { Computer = "NEU-PC", Created = new DateTime(2026, 12, 16), Values = values.ToList() };

            // The layout since 1.3.5 Beta 4.
            var parts = Path.Combine(root, "teile", "neu");
            DesignSettings.SavePart(parts, DesignGroups.Taskbar, new DesignPart { Values = new() { Value(DesignGroups.Taskbar, adv, "TaskbarAl", "0") }, TaskbarAutoHide = true });
            DesignSettings.SavePart(parts, DesignGroups.Colors, Part(Value(DesignGroups.Colors, pers, "AppsUseLightTheme", "0")));
            var wallpaperPart = DesignSettings.PartFolder(parts, BackupFolders.Wallpaper);
            Directory.CreateDirectory(wallpaperPart);
            Wallpaper.Save(wallpaperPart, new WallpaperSetting { Kind = WallpaperSetting.KindImage, Image = "Berge.jpg", ImagePath = @"C:\Users\A\Pictures\Berge.jpg" });
            DesignSettings.SaveFonts(parts, new DesignPart { Fonts = new() { new FontEntry { Name = "A (TrueType)", File = "a.ttf" } } });
            string Rel(params string[] p) => Path.Combine(p);
            var files = Directory.EnumerateFiles(parts, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(parts, f)).OrderBy(f => f, StringComparer.Ordinal).ToList();
            Check("each part in its folder: Design\\Farben, Design\\Hintergrund, Design\\Taskleiste - the fonts in Schriftarten, no Design.json",
                files.SequenceEqual(new[] { Rel("Design", "Farben", "Farben.json"), Rel("Design", "Hintergrund", "Hintergrund.json"),
                                            Rel("Design", "Taskleiste", "Taskleiste.json"), Rel("Schriftarten", "Schriftarten.json") }),
                string.Join(", ", files));
            var colorsJson = File.ReadAllText(Path.Combine(DesignSettings.PartFolder(parts, DesignGroups.Colors), "Farben.json"));
            var taskbarJson = File.ReadAllText(Path.Combine(DesignSettings.PartFolder(parts, DesignGroups.Taskbar), "Taskleiste.json"));
            Check("a part file holds only what belongs to it - with the names of Design.json",
                colorsJson.Contains("\"Version\": 3") && colorsJson.Contains("\"Rechner\": \"NEU-PC\"") && colorsJson.Contains("\"Gruppe\": \"Farben\"")
                && !colorsJson.Contains("Schriftarten") && !colorsJson.Contains("Ausblenden") && !colorsJson.Contains("Hintergrund")
                && taskbarJson.Contains("\"TaskleisteAutomatischAusblenden\": true"), colorsJson);
            var put = DesignSettings.Load(parts);
            Check("read as one design: values in the order of the list, auto-hide, the image relative to Design, the fonts",
                put is { Computer: "NEU-PC", TaskbarAutoHide: true, Fonts: [{ File: "a.ttf" }] }
                && put.Values.Select(v => v.Name).SequenceEqual(new[] { "AppsUseLightTheme", "TaskbarAl" })
                && put.Wallpaper?.Image == Path.Combine("Hintergrund", "Berge.jpg")
                && DesignSettings.LoadPart(parts, DesignGroups.Colors)?.Values?.Count == 1 && DesignSettings.LoadPart(parts, DesignGroups.Pointer) is null);
            Check("the font files lie in Schriftarten - design and fonts each available",
                DesignSettings.FontFiles(parts) == Path.Combine(parts, "Schriftarten") && DesignSettings.HoldsDesign(parts) && DesignSettings.HoldsFonts(parts)
                && AppCatalog.ForRestore(BackupItem.Design, parts) is null && AppCatalog.ForRestore(BackupItem.Fonts, parts) is null);
            Check("restore list: what the parts hold",
                DesignOptions.InBackup(parts, De).Where(e => e.Available).Select(e => e.Option)
                    .SequenceEqual(new[] { DesignOption.Wallpaper, DesignOption.Colors, DesignOption.Taskbar })
                && DesignOptions.Held(DesignOption.Wallpaper, put, false, De) == "Bild Berge.jpg");
            DesignSettings.RemovePart(parts, DesignGroups.Colors);
            Check("a part removed: its folder gone, the others stay",
                !Directory.Exists(DesignSettings.PartFolder(parts, DesignGroups.Colors)) && DesignSettings.Load(parts)?.Values.Single().Name == "TaskbarAl");
            Directory.CreateDirectory(DesignSettings.PartFolder(parts, DesignGroups.Start));
            File.WriteAllText(Path.Combine(DesignSettings.PartFolder(parts, DesignGroups.Start), "Start.json"), "{ kaputt");
            Check("a broken part file: not read, the rest is", DesignSettings.LoadPart(parts, DesignGroups.Start) is null && DesignSettings.Load(parts)?.Values.Count == 1);
            var onlyEmptyFonts = Path.Combine(root, "teile", "keine-schriften");
            DesignSettings.SaveFonts(onlyEmptyFonts, new DesignPart { Fonts = new() });
            Check("fonts backed up, but there were none: no design, no fonts", DesignSettings.Load(onlyEmptyFonts) is null && !DesignSettings.HoldsFonts(onlyEmptyFonts));

            // Mixed: an older backup (Design.json) with a part backed up anew by this version.
            var mixed = Path.Combine(root, "teile", "gemischt");
            DesignSettings.Save(mixed, new DesignBackup
            {
                Computer = "ALT-PC", Created = new DateTime(2026, 12, 1),
                Wallpaper = new WallpaperSetting { Kind = WallpaperSetting.KindImage, Image = "Strand.jpg" },
                Values = new() { Value(DesignGroups.Colors, pers, "AppsUseLightTheme", "1"), Value(DesignGroups.Pointer, @"Control Panel\Cursors", "CursorBaseSize", "48"),
                                 Value("Neu", adv, "Unbekannt", "1") },
                TaskbarAutoHide = false,
                Fonts = new() { new FontEntry { Name = "Alt (TrueType)", File = "alt.ttf" } },
            });
            DesignSettings.SavePart(mixed, DesignGroups.Colors, Part(Value(DesignGroups.Colors, pers, "AppsUseLightTheme", "0")));
            var mixedRead = DesignSettings.Load(mixed);
            Check("mixed: a part of its own counts, the rest comes from Design.json - also a group of a newer version",
                mixedRead is { Computer: "NEU-PC", TaskbarAutoHide: false, Fonts: [{ File: "alt.ttf" }] }
                && string.Join(", ", mixedRead.Values.Select(v => v.Group + "=" + v.Value)) == "Farben=0, Mauszeiger=48, Neu=1"
                && mixedRead.Wallpaper?.Image == "Strand.jpg" && DesignSettings.FontFiles(mixed) == Path.Combine(mixed, "Design", "Schriftarten"),
                mixedRead is null ? "null" : string.Join(", ", mixedRead.Values.Select(v => v.Group + "=" + v.Value)));

            // Backing up anew into an older backup: Design.json and the files next to it go,
            // its fonts move to their own folder - parts of their own stay as they are.
            Directory.CreateDirectory(DesignSettings.LegacyFontsFolder(mixed));
            File.WriteAllText(Path.Combine(DesignSettings.LegacyFontsFolder(mixed), "alt.ttf"), "font");
            File.WriteAllText(Path.Combine(mixed, "Design", "Strand.jpg"), "image");
            File.WriteAllText(Path.Combine(mixed, "Design", "Design-Einstellungen.json"), "{}");
            DesignSettings.RemoveSingleFile(mixed);
            var cleared = DesignSettings.Load(mixed);
            Check("older backup cleared: no Design.json and no file next to it, the fonts moved to Schriftarten, the own part stays",
                Directory.GetFiles(Path.Combine(mixed, "Design")).Length == 0 && !Directory.Exists(DesignSettings.LegacyFontsFolder(mixed))
                && File.ReadAllText(Path.Combine(mixed, "Schriftarten", "alt.ttf")) == "font" && DesignSettings.FontFiles(mixed) == Path.Combine(mixed, "Schriftarten")
                && cleared is { Wallpaper: null, TaskbarAutoHide: null, Fonts: [{ File: "alt.ttf" }] } && cleared.Values.Single().Value == "0");
            // Fonts of their own already there: those of Design.json do not come back.
            var fontsTwice = Path.Combine(root, "teile", "schriften-doppelt");
            DesignSettings.Save(fontsTwice, new DesignBackup { Fonts = new() { new FontEntry { Name = "Alt (TrueType)", File = "alt.ttf" } } });
            Directory.CreateDirectory(DesignSettings.LegacyFontsFolder(fontsTwice));
            File.WriteAllText(Path.Combine(DesignSettings.LegacyFontsFolder(fontsTwice), "alt.ttf"), "font");
            DesignSettings.SaveFonts(fontsTwice, new DesignPart { Fonts = new() { new FontEntry { Name = "Neu (TrueType)", File = "neu.ttf" } } });
            Check("fonts in mixedRead places: the own folder counts", DesignSettings.Load(fontsTwice)?.Fonts?.Single().File == "neu.ttf");
            DesignSettings.RemoveSingleFile(fontsTwice);
            Check("and the old ones go when backing up anew",
                !Directory.Exists(DesignSettings.LegacyFontsFolder(fontsTwice)) && !File.Exists(DesignSettings.FilePath(fontsTwice))
                && DesignSettings.Load(fontsTwice)?.Fonts?.Single().File == "neu.ttf");
            // The fonts cannot move (a file "Schriftarten" is in the way): a Design.json of only the fonts stays.
            var blocked = Path.Combine(root, "teile", "versperrt");
            DesignSettings.Save(blocked, new DesignBackup
            {
                Values = new() { Value(DesignGroups.Colors, pers, "AppsUseLightTheme", "1") },
                Fonts = new() { new FontEntry { Name = "Alt (TrueType)", File = "alt.ttf" } },
            });
            Directory.CreateDirectory(DesignSettings.LegacyFontsFolder(blocked));
            File.WriteAllText(Path.Combine(DesignSettings.LegacyFontsFolder(blocked), "alt.ttf"), "font");
            File.WriteAllText(Path.Combine(blocked, "Schriftarten"), "im Weg");
            DesignSettings.RemoveSingleFile(blocked);
            var kept = DesignSettings.Load(blocked);
            Check("fonts cannot move: they stay in Design\\Schriftarten, listed in a Design.json of only them - the design goes",
                kept is { Values.Count: 0, Wallpaper: null, Fonts: [{ File: "alt.ttf" }] } && DesignSettings.FontFiles(blocked) == DesignSettings.LegacyFontsFolder(blocked)
                && File.Exists(Path.Combine(DesignSettings.LegacyFontsFolder(blocked), "alt.ttf")));
            DesignSettings.RemoveSingleFile(Path.Combine(root, "teile", "gibt-es-nicht"));
            Check("nothing there: nothing to clear, nothing read", DesignSettings.Load(Path.Combine(root, "teile", "gibt-es-nicht")) is null);
        }

        Console.WriteLine("\n== Design & Desktop: each part on its own ==");
        {
            var all = Enum.GetValues<DesignOption>();
            Check("eleven parts in the list: seven of the design, four of the desktop - the fonts are a tile of their own",
                all.Length == 12 && DesignOptions.All.Count == 7 && !DesignOptions.All.Contains(DesignOption.Fonts) && DesignOptions.IsDesign(DesignOption.Fonts)
                && DesignOptions.All.All(DesignOptions.IsDesign) && !DesignOptions.IsDesign(DesignOption.Icons) && !DesignOptions.IsDesign(DesignOption.SharedIcons)
                && !DesignOptions.IsDesign(DesignOption.Pins) && !DesignOptions.IsDesign(DesignOption.Screenshot));
            var shown = DesignOptions.Groups.SelectMany(g => g.Options).ToList();
            string Column(IEnumerable<DesignOption> os) => string.Join(", ", os.Select(o => DesignOptions.Label(o, De)));
            Check("three groups, each with a left and a right column - every part of the list exactly once",
                shown.Count == 11 && shown.Distinct().Count() == 11 && !shown.Contains(DesignOption.Fonts)
                && string.Join(" | ", DesignOptions.Groups.Select(g => $"{DesignOptions.GroupTitle(g, De)}: {Column(g.Left)} / {Column(g.Right)}"))
                   == "Desktop und Taskleiste: Desktop-Symbole, Taskleiste / Desktop-Symbole-Alle, Desktop-Foto | Theme: Farben, Akzentfarbe / Hintergrund"
                      + " | Einstellungen: Start, Angeheftete Programme / Mauszeiger, Ordneroptionen"
                && DesignOptions.GroupTitle(DesignOptions.Groups[0], En) == "Desktop and taskbar" && DesignOptions.GroupTitle(DesignOptions.Groups[2], En) == "Settings",
                string.Join(" | ", DesignOptions.Groups.Select(g => $"{DesignOptions.GroupTitle(g, De)}: {Column(g.Left)} / {Column(g.Right)}")));
            Check("every part has a name, a short and a long text - in both languages",
                all.All(o => DesignOptions.Label(o, De).Length > 0 && DesignOptions.Label(o, En).Length > 0 && DesignOptions.Label(o, De) != DesignOptions.Label(o, En) | o == DesignOption.Start
                             && DesignOptions.Contents(o, De).Length > 0 && DesignOptions.Contents(o, De) != DesignOptions.Contents(o, En)
                             && DesignOptions.Tip(o, De).Length > 20 && DesignOptions.Tip(o, De) != DesignOptions.Tip(o, En)));
            Check("names of the parts",
                string.Join(", ", all.Select(o => DesignOptions.Label(o, De)))
                == "Hintergrund, Farben, Akzentfarbe, Mauszeiger, Taskleiste, Start, Ordneroptionen, Schriftarten, Desktop-Symbole, "
                   + "Desktop-Symbole-Alle, Angeheftete Programme, Desktop-Foto",
                string.Join(", ", all.Select(o => DesignOptions.Label(o, De))));
            Check("a group of registry values for each design part but wallpaper and fonts",
                DesignOptions.GroupOf(DesignOption.Colors) == DesignGroups.Colors && DesignOptions.GroupOf(DesignOption.Accent) == DesignGroups.Accent
                && DesignOptions.GroupOf(DesignOption.Pointer) == DesignGroups.Pointer && DesignOptions.GroupOf(DesignOption.Taskbar) == DesignGroups.Taskbar
                && DesignOptions.GroupOf(DesignOption.Start) == DesignGroups.Start && DesignOptions.GroupOf(DesignOption.FolderOptions) == DesignGroups.FolderOptions
                && DesignOptions.GroupOf(DesignOption.Wallpaper) is null && DesignOptions.GroupOf(DesignOption.Fonts) is null && DesignOptions.GroupOf(DesignOption.Icons) is null);

            var forBackup = DesignOptions.ForBackup(De).Concat(DesignOptions.DesktopEntries(false, false, false, false, false, De)).ToList();
            Check("backup: all eleven available, with what belongs to them", forBackup.Count == 11 && forBackup.All(e => e.Available)
                && forBackup[0].Detail == "Bild oder Volltonfarbe" && forBackup.First(e => e.Option == DesignOption.Pins).Detail == "Taskleiste, mit Reihenfolge"
                && forBackup.First(e => e.Option == DesignOption.Icons).Detail == "nur der Desktop des Benutzers"
                && forBackup.First(e => e.Option == DesignOption.SharedIcons).Detail == "Benutzer, Öffentlich (Public) und Default", string.Join(" | ", forBackup.Select(e => e.Detail)));

            // Restore: what the backup holds.
            var held = Path.Combine(root, "auswahl", "sicherung");
            var adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
            DesignSettings.Save(held, new DesignBackup
            {
                Wallpaper = new WallpaperSetting { Kind = WallpaperSetting.KindSolidColor, Color = "0 99 177" },
                Values = new()
                {
                    new DesignEntry { Group = DesignGroups.Accent, Key = @"Software\Microsoft\Windows\DWM", Name = "AccentColor", Kind = "DWord", Value = "4289815296" },
                    new DesignEntry { Group = DesignGroups.Start, Key = adv, Name = "Start_Layout", Kind = "DWord", Value = "1" },
                    new DesignEntry { Group = DesignGroups.FolderOptions, Key = adv, Name = "HideFileExt", Kind = "DWord", Value = "0" },
                    new DesignEntry { Group = DesignGroups.FolderOptions, Key = adv, Name = "ShowStatusBar", Kind = "DWord", Value = "1" },
                },
                TaskbarAutoHide = true,
                Fonts = new() { new FontEntry { Name = "A (TrueType)", File = "a.ttf" }, new FontEntry { Name = "B (TrueType)", File = "b.ttf" } },
            });
            var inBackup = DesignOptions.InBackup(held, De);
            string Detail(DesignOption o) => inBackup.First(e => e.Option == o).Detail;
            Check("restore: what the backup holds, without repeating the name",
                Detail(DesignOption.Wallpaper) == "Volltonfarbe #0063B1" && Detail(DesignOption.Accent) == "#0063B1" && Detail(DesignOption.Start) == "1 Wert"
                && Detail(DesignOption.FolderOptions) == "Dateiendungen sichtbar" && Detail(DesignOption.Taskbar) == "automatisch ausblenden"
                && !inBackup.Any(e => e.Option == DesignOption.Fonts)
                && DesignOptions.Held(DesignOption.Fonts, DesignSettings.Load(held), false, De) == "2 Schriftarten", string.Join(" | ", inBackup.Select(e => e.Detail)));
            Check("restore: what is missing is not available and says so",
                !inBackup.First(e => e.Option == DesignOption.Colors).Available && Detail(DesignOption.Pointer) == "nicht in der Sicherung"
                && inBackup.Count(e => e.Available) == 5);
            Check("design and fonts in the backup each on their own",
                DesignSettings.HoldsDesign(held) && DesignSettings.HoldsFonts(held) && AppCatalog.ForRestore(BackupItem.Fonts, held) is null);
            var onlyFonts = Path.Combine(root, "auswahl", "nur-schriften");
            DesignSettings.Save(onlyFonts, new DesignBackup { Fonts = new() { new FontEntry { Name = "A (TrueType)", File = "a.ttf" } } });
            Check("a backup of only fonts: the fonts tile enabled, design not (no design in it)",
                AppCatalog.ForRestore(BackupItem.Fonts, onlyFonts) is null && AppCatalog.ForRestore(BackupItem.Design, onlyFonts)?.De.Contains("kein Design") == true
                && !DesignSettings.HoldsDesign(onlyFonts) && AppCatalog.ForRestore(BackupItem.Fonts, held + "-gibt-es-nicht") is null
                && AppCatalog.ForBackup(BackupItem.Fonts, null) is null);
            var noAutoHide = new DesignBackup { TaskbarAutoHide = false, Fonts = new() { new FontEntry { Name = "A", File = "a" } },
                                                Wallpaper = new WallpaperSetting { Kind = WallpaperSetting.KindImage, Image = "Berge.jpg", ImagePath = @"C:\Users\A\Pictures\Berge.jpg" },
                                                Values = new() { new DesignEntry { Group = DesignGroups.Start, Key = adv, Name = "Start_Layout", Kind = "DWord", Value = "1" },
                                                                 new DesignEntry { Group = DesignGroups.Start, Key = adv, Name = "Start_TrackDocs", Kind = "DWord", Value = "1" } } };
            Check("restore: details in English, an image by its name, a taskbar that is always visible",
                DesignOptions.Held(DesignOption.Taskbar, noAutoHide, false, En) == "always visible" && DesignOptions.Held(DesignOption.Fonts, noAutoHide, false, De) == "1 Schriftart"
                && DesignOptions.Held(DesignOption.Wallpaper, noAutoHide, false, En) == "image Berge.jpg" && DesignOptions.Held(DesignOption.Start, noAutoHide, false, En) == "2 values"
                && DesignOptions.Held(DesignOption.Wallpaper, null, true, De) == "Bild (ältere Sicherung)" && DesignOptions.Held(DesignOption.Wallpaper, null, false, De) is null
                && DesignOptions.Held(DesignOption.Wallpaper, new DesignBackup { Wallpaper = new WallpaperSetting { Kind = WallpaperSetting.KindSolidColor, Color = "kaputt" } }, false, De) == "Bild"
                && DesignOptions.Held(DesignOption.Wallpaper, new DesignBackup { Wallpaper = new WallpaperSetting() }, false, En) == "image");
            var desktopRestore = DesignOptions.DesktopEntries(true, true, true, false, true, En);
            Check("restore: the desktop parts as far as in the backup", desktopRestore.Select(e => (e.Option, e.Available, e.Detail)).SequenceEqual(new[]
                { (DesignOption.Icons, true, "icon positions"), (DesignOption.SharedIcons, true, "icon positions, Public, Default"),
                  (DesignOption.Pins, false, "not in the backup"), (DesignOption.Screenshot, true, "open the picture") }),
                string.Join(" | ", desktopRestore.Select(e => e.Detail)));
            Check("desktop icons on their own or with Public and Default: only one of the two",
                DesignOptions.ExclusiveWith(DesignOption.Icons) == DesignOption.SharedIcons && DesignOptions.ExclusiveWith(DesignOption.SharedIcons) == DesignOption.Icons
                && DesignOptions.ExclusiveWith(DesignOption.Pins) is null
                && DesignOptions.OneOfIcons(new[] { DesignOption.Icons, DesignOption.Colors, DesignOption.SharedIcons, DesignOption.Colors })
                       .SequenceEqual(new[] { DesignOption.Colors, DesignOption.SharedIcons })
                && DesignOptions.OneOfIcons(new[] { DesignOption.Icons, DesignOption.Pins }).SequenceEqual(new[] { DesignOption.Icons, DesignOption.Pins }));
            Check("restore: shared desktops without icon positions", DesignOptions.DesktopEntries(true, false, true, false, false, De)[1].Detail == "Public, Default");
            Check("desktop icons: on their own or with Public and Default - the shared ones only when chosen",
                DesignOptions.TakesIcons(null) && DesignOptions.TakesIcons(new[] { DesignOption.SharedIcons }) && !DesignOptions.TakesIcons(new[] { DesignOption.Pins })
                && !DesignOptions.TakesShared(null) && !DesignOptions.TakesShared(new[] { DesignOption.Icons }) && DesignOptions.TakesShared(new[] { DesignOption.SharedIcons }));
            var someProfile = Path.Combine(root, "Users", "Anwender");
            Check("shared desktops next to the profile, named for the log",
                DesktopFiles.SharedDesktop(someProfile, DesktopFiles.PublicFolderName) == Path.Combine(root, "Users", "Public", "Desktop")
                && DesktopFiles.SharedDesktop(someProfile + Path.DirectorySeparatorChar, DesktopFiles.DefaultFolderName) == Path.Combine(root, "Users", "Default", "Desktop")
                && DesktopFiles.SharedBackupFolder(root, "Public") == Path.Combine(root, "Desktop-Symbole-Alle", "Public")
                && DesktopFiles.LegacySharedBackupFolder(root, "Default") == Path.Combine(root, "Desktop-Symbole", "Default")
                && DesktopFiles.SharedLabel(DesktopFiles.PublicFolderName, En) == "for all users (Public)"
                && DesktopFiles.SharedLabel(DesktopFiles.DefaultFolderName, De) == "für neue Benutzerkonten (Default)");

            // Only the chosen ones.
            var values = new List<DesignEntry>
            {
                new() { Group = DesignGroups.Colors, Name = "a" }, new() { Group = DesignGroups.Taskbar, Name = "b" }, new() { Group = "Neu", Name = "c" },
            };
            var colors = new[] { DesignOption.Colors, DesignOption.Icons };
            Check("no choice: everything, also a group of a newer version", DesignOptions.Keep(values, null).Count == 3
                && DesignOptions.Takes(null, DesignOption.Fonts) && DesignOptions.TakesValues(null));
            Check("a choice: only its groups - an unknown one does not slip past it",
                DesignOptions.Keep(values, colors).Select(v => v.Name).SequenceEqual(new[] { "a" }) && DesignOptions.Takes(colors, DesignOption.Colors)
                && !DesignOptions.Takes(colors, DesignOption.Fonts) && DesignOptions.TakesValues(colors)
                && !DesignOptions.TakesValues(new[] { DesignOption.Wallpaper, DesignOption.Fonts, DesignOption.Pins }));
            Check("names in the order of the list", DesignOptions.Names(new[] { DesignOption.Screenshot, DesignOption.Colors, DesignOption.Wallpaper, DesignOption.Colors }, De)
                == "Hintergrund, Farben, Desktop-Foto");
            Check("log line: what is left out of the design - the desktop parts do not count",
                DesignOptions.ChoiceLine(colors, DesignOptions.All, false, De)!.StartsWith("[INFO] Ausgewählt: Farben. Nicht gesichert: Hintergrund, Akzentfarbe")
                && DesignOptions.ChoiceLine(colors, new[] { DesignOption.Colors, DesignOption.Fonts, DesignOption.Icons }, true, En) == "[INFO] Selected: Colors. Not restored: Fonts."
                && DesignOptions.ChoiceLine(null, DesignOptions.All, false, De) is null
                && DesignOptions.ChoiceLine(colors, new[] { DesignOption.Colors, DesignOption.Pins }, true, De) is null,
                DesignOptions.ChoiceLine(colors, DesignOptions.All, false, De));
            Check("availability: icon positions, shortcuts and pinned programs on their own",
                !AppCatalog.HasIconPositions(held) && !AppCatalog.HasPinnedPrograms(held) && !AppCatalog.HasDesktopIcons(held));
            Directory.CreateDirectory(DesktopFiles.BackupFolder(held));
            Check("availability: the shortcuts alone count as desktop icons", AppCatalog.HasIconPositions(held) && AppCatalog.HasDesktopIcons(held) && !AppCatalog.HasPinnedPrograms(held));
        }

        Console.WriteLine("\n== Fonts the user installed ==");
        {
            var winFonts = Path.Combine(root, "Windows", "Fonts");
            var ownFont = Path.Combine(root, "Users", "Anwender", "AppData", "Local", "Microsoft", "Windows", "Fonts", "Roboto-Regular.ttf");
            Check("font file: a bare name lies in the fonts folder, a full path stays",
                UserFonts.FilePath("arial.ttf", winFonts) == Path.Combine(winFonts, "arial.ttf") && UserFonts.FilePath(ownFont, winFonts) == ownFont);
            var fontList = new List<UserFonts.Font>
            {
                new("Arial (TrueType)", Path.Combine(winFonts, "arial.ttf"), false),          // brought by Windows
                new("Firmenschrift (TrueType)", Path.Combine(winFonts, "Firma.ttf"), false),  // installed for all users
                new("Roboto (TrueType)", Path.Combine(winFonts, "Roboto-Regular.ttf"), false),// same file name as the own one
                new("Roboto Regular (TrueType)", ownFont, true),                               // only for me
                new("Verwaist (TrueType)", Path.Combine(winFonts, "weg.ttf"), false),         // file deleted
            };
            var chosenFonts = UserFonts.Select(fontList, p => p.EndsWith("arial.ttf"), p => !p.EndsWith("weg.ttf"));
            Check("fonts: own ones, not those of Windows, each file once (the user's wins), only existing files",
                chosenFonts.Select(f => f.Name).SequenceEqual(new[] { "Firmenschrift (TrueType)", "Roboto Regular (TrueType)" }),
                string.Join(", ", chosenFonts.Select(f => f.Name)));
            Check("fonts: those only for the user always count as own",
                UserFonts.Select(new[] { new UserFonts.Font("X (TrueType)", ownFont, true) }, _ => true, _ => true).Count == 1);
            Check("font name for the log",
                UserFonts.DisplayName("Roboto Regular (TrueType)") == "Roboto Regular" && UserFonts.DisplayName("Segoe UI Variable (OpenType)") == "Segoe UI Variable"
                && UserFonts.DisplayName("Courier 10,12,15") == "Courier 10,12,15" && UserFonts.DisplayName("(TrueType)") == "(TrueType)");
            Check("Office's fonts: family plus style words, in German and English",
                UserFonts.IsOfficeFont("Agency FB (TrueType)") && UserFonts.IsOfficeFont("Agency FB Fett (TrueType)")
                && UserFonts.IsOfficeFont("Arial Narrow Fett Kursiv (TrueType)") && UserFonts.IsOfficeFont("Berlin Sans FB Demi Fett (TrueType)")
                && UserFonts.IsOfficeFont("Bodoni MT Poster Compressed (TrueType)") && UserFonts.IsOfficeFont("Century Gothic Bold Italic (TrueType)")
                && UserFonts.IsOfficeFont("Lucida Sans Demibold Roman (TrueType)") && UserFonts.IsOfficeFont("Modern No. 20 (TrueType)"));
            Check("not Office's: fonts of the user's own, even with an Office family at the start",
                !UserFonts.IsOfficeFont("Roboto Regular (TrueType)") && !UserFonts.IsOfficeFont("Garamond Premier Pro (OpenType)")
                && !UserFonts.IsOfficeFont("Century Expanded LT Std (OpenType)") && !UserFonts.IsOfficeFont("Arial (TrueType)")
                && !UserFonts.IsOfficeFont("Lucida Sans Unicode (TrueType)") && !UserFonts.IsOfficeFont("Wingdings (TrueType)"));
            Check("font names for the log: at most n, then how many more",
                UserFonts.Names(new[] { "A", "B", "C" }, 2, De) == "A, B und 1 weitere" && UserFonts.Names(new[] { "A", "B", "C" }, 2, En) == "A, B and 1 more"
                && UserFonts.Names(new[] { "A" }, 2, De) == "A");
        }

        Console.WriteLine("\n== Desktop files without the user profile ==");
        {
            var dfProfile = Path.Combine(root, "desktopdateien", "Users", "Anwender");
            var desktop = Path.Combine(dfProfile, "Desktop");
            var oneDrive = Path.Combine(dfProfile, "OneDrive");
            var oneDriveDesktop = Path.Combine(oneDrive, "Desktop");
            var none = Array.Empty<string>();
            Check("desktop files: the profile is backed up - they are in it",
                DesktopFiles.Check(desktop, dfProfile, true, new[] { oneDrive }, none, false) == DesktopFiles.Coverage.InBackup);
            Check("desktop files: the profile is not backed up - copy them",
                DesktopFiles.Check(desktop, dfProfile, false, new[] { oneDrive }, none, false) == DesktopFiles.Coverage.ProfileNotBackedUp);
            Check("desktop files: already in the backup folder (profile backed up there earlier)",
                DesktopFiles.Check(desktop, dfProfile, false, none, none, true) == DesktopFiles.Coverage.InBackup);
            Check("desktop files: desktop in OneDrive, cloud folders left out - copy them",
                DesktopFiles.Check(oneDriveDesktop, dfProfile, true, new[] { oneDrive }, none, false) == DesktopFiles.Coverage.OutsideBackedUpPart);
            Check("desktop files: desktop in OneDrive, cloud folders backed up (with or without the profile) - in it",
                DesktopFiles.Check(oneDriveDesktop, dfProfile, true, none, new[] { oneDrive }, false) == DesktopFiles.Coverage.InBackup
                && DesktopFiles.Check(oneDriveDesktop, dfProfile, false, none, new[] { oneDrive }, false) == DesktopFiles.Coverage.InBackup);
            Check("desktop files: desktop outside the profile - copy them",
                DesktopFiles.Check(Path.Combine(root, "desktopdateien", "D", "Desktop"), dfProfile, true, none, none, false) == DesktopFiles.Coverage.OutsideBackedUpPart);

            Check("desktop folder: %USERPROFILE% is the selected profile (any case)",
                DesktopFiles.Resolve(@"%USERPROFILE%\Desktop", dfProfile) == dfProfile + @"\Desktop"
                && DesktopFiles.Resolve(@"%userprofile%\OneDrive\Desktop", dfProfile) == dfProfile + @"\OneDrive\Desktop");
            var dollar = Path.Combine(root, "desktopdateien", "Users", "Admin$1");
            Check("desktop folder: a $ in the profile name stays", DesktopFiles.Resolve(@"%USERPROFILE%\Desktop", dollar) == dollar + @"\Desktop");
            var elsewhere = Path.Combine(root, "desktopdateien", "D", "Desktop");
            Check("desktop folder: a full path stays", DesktopFiles.Resolve(elsewhere, dfProfile) == elsewhere);
            Check("desktop folder: nothing registered, unknown variable or relative - the usual place",
                DesktopFiles.Resolve(null, dfProfile) == desktop && DesktopFiles.Resolve(" ", dfProfile) == desktop
                && DesktopFiles.Resolve(@"%OneDrive%\Desktop", dfProfile) == desktop && DesktopFiles.Resolve("Desktop", dfProfile) == desktop);

            Directory.CreateDirectory(Path.Combine(desktop, "Ordner"));
            File.WriteAllText(Path.Combine(desktop, "notiz.txt"), "x");
            File.WriteAllText(Path.Combine(desktop, "desktop.ini"), "x");
            var desktopEntries = DesktopFiles.Entries(desktop);
            Check("desktop entries: files and folders, without desktop.ini", desktopEntries.SequenceEqual(new[] { "notiz.txt", "Ordner" }), string.Join(", ", desktopEntries));
            Check("desktop entries: no folder - none", DesktopFiles.Entries(Path.Combine(root, "desktopdateien", "fehlt")).Count == 0);
            Check("desktop name for the log: without .lnk and .url",
                DesktopFiles.DisplayName("Rechnung.pdf.lnk") == "Rechnung.pdf" && DesktopFiles.DisplayName("Mini Metro.url") == "Mini Metro"
                && DesktopFiles.DisplayName("Notiz.txt") == "Notiz.txt");
            Check("desktop files in the backup: Desktop-Symbole\\Desktop",
                DesktopFiles.BackupFolder(Path.Combine(root, "B")) == Path.Combine(root, "B", "Desktop-Symbole", "Desktop"));

            Check("shortcuts: .lnk and Internet shortcuts .url, any case - nothing else",
                DesktopFiles.IsShortcut("Firefox.lnk") && DesktopFiles.IsShortcut("Mini Metro.URL") && !DesktopFiles.IsShortcut("Rechnung.pdf")
                && !DesktopFiles.IsShortcut("lnk"));
            File.WriteAllText(Path.Combine(desktop, "Firefox.lnk"), "x");
            File.WriteAllText(Path.Combine(desktop, "Spiel.url"), "x");
            Directory.CreateDirectory(Path.Combine(desktop, "Ordner.lnk"));   // a folder with such a name is no shortcut
            var (onlyShortcuts, foldersAndFiles) = DesktopFiles.Content(desktop);
            Check("desktop content: the shortcuts apart from folders and files",
                onlyShortcuts.SequenceEqual(new[] { "Firefox.lnk", "Spiel.url" }) && foldersAndFiles.SequenceEqual(new[] { "notiz.txt", "Ordner", "Ordner.lnk" }),
                string.Join(", ", onlyShortcuts) + " | " + string.Join(", ", foldersAndFiles));
            Check("program or data: by the target's kind",
                DesktopFiles.IsProgram(@"C:\Users\A\AppData\Local\Discord\Update.exe") && DesktopFiles.IsProgram("x.CMD") && !DesktopFiles.IsProgram("Rechnung.pdf")
                && !DesktopFiles.IsProgram("Ordner"));
            var (missingData, missingOthers) = DesktopFiles.SplitFoldersAndFiles(new[]
            {
                new DesktopIcon("Rechnung.pdf", "Rechnung", 1, 1), new DesktopIcon("Fotos", "Fotos", 1, 1),
                new DesktopIcon("Firefox.lnk", "Firefox", 1, 1), new DesktopIcon("Spiel.url", "Spiel", 1, 1),
                new DesktopIcon("::{645FF040-5081-101B-9F08-00AA002F954E}", "Papierkorb", 1, 1),
            });
            Check("missing icons: folders and files apart from shortcuts and system icons",
                missingData.Select(i => i.Name).SequenceEqual(new[] { "Rechnung.pdf", "Fotos" }) && missingOthers.Count == 3);

            var shortcuts = new List<(string Name, string Target)>
            {
                ("Rechnung.pdf.lnk", Path.Combine(dfProfile, "Documents", "Rechnung.pdf")),             // in the profile
                ("Discord.lnk", Path.Combine(dfProfile, "AppData", "Local", "Discord", "Update.exe")),   // a program installed for the user
                ("Firefox.lnk", Path.Combine(root, "desktopdateien", "Programme", "firefox.exe")),   // a program
                ("Ordner.lnk", Path.Combine(desktop, "Ordner")),                                     // on the desktop itself
                ("Dieser PC.lnk", ""),                                                               // a shell object
            };
            Check("shortcuts to data in the profile (not on the desktop itself, not programs - also not those in the profile)",
                DesktopFiles.PointingIntoProfile(shortcuts, dfProfile, desktop).SequenceEqual(new[] { "Rechnung.pdf" }),
                string.Join(", ", DesktopFiles.PointingIntoProfile(shortcuts, dfProfile, desktop)));
            var brokenLinks = DesktopFiles.Broken(shortcuts, t => t.EndsWith("Ordner"));
            Check("shortcuts whose target is missing here (a shell object never counts)",
                brokenLinks.SequenceEqual(new[] { "Rechnung.pdf", "Discord", "Firefox" }), string.Join(", ", brokenLinks));
        }

        Console.WriteLine("\n== Shortcut file: no reference to the old computer ==");
        {
            // A shortcut as Windows writes it ([MS-SHLLINK]): header, optional ID list and
            // LinkInfo (the original place, with the network path if the folder was
            // shared), the strings, then the ExtraData blocks - among them the one with
            // the computer for link tracking. Built like the real Spotify shortcut of a
            // test PC, whose C:\Users was shared as \\TINNITUS-PC\Users.
            static byte[] Lnk(uint flags, byte[] middle, params byte[][] blocks)
            {
                var b = new List<byte>();
                b.AddRange(BitConverter.GetBytes(0x4C));
                b.AddRange(new Guid("00021401-0000-0000-C000-000000000046").ToByteArray());
                b.AddRange(BitConverter.GetBytes(flags));
                b.AddRange(new byte[0x4C - 0x18]);
                b.AddRange(middle);
                foreach (var block in blocks) b.AddRange(block);
                return b.ToArray();
            }
            static byte[] Block(uint signature, int size, string? computer = null)
            {
                var block = new byte[size];
                BitConverter.GetBytes(size).CopyTo(block, 0);
                BitConverter.GetBytes(signature).CopyTo(block, 4);
                if (computer is not null) System.Text.Encoding.ASCII.GetBytes(computer).CopyTo(block, 16);
                for (int i = 32; i < size; i++) block[i] = (byte)i;   // the IDs of the tracked file
                return block;
            }
            static byte[] LinkInfo(string? netName)
            {
                var volume = new List<byte>();
                volume.AddRange(BitConverter.GetBytes(0x11)); volume.AddRange(BitConverter.GetBytes(3));
                volume.AddRange(BitConverter.GetBytes(0x1234)); volume.AddRange(BitConverter.GetBytes(0x10)); volume.Add(0);
                var local = System.Text.Encoding.ASCII.GetBytes(@"C:\Users\" + "\0");
                var network = new List<byte>();
                if (netName is not null)
                {
                    var n = System.Text.Encoding.ASCII.GetBytes(netName + "\0");
                    network.AddRange(BitConverter.GetBytes(0x14 + n.Length)); network.AddRange(BitConverter.GetBytes(2));
                    network.AddRange(BitConverter.GetBytes(0x14)); network.AddRange(BitConverter.GetBytes(0)); network.AddRange(BitConverter.GetBytes(0x20000));
                    network.AddRange(n);
                }
                var suffix = System.Text.Encoding.ASCII.GetBytes(@"Anwender\AppData\Roaming\Spotify\Spotify.exe" + "\0");
                int volumeAt = 0x1C, localAt = volumeAt + volume.Count, networkAt = localAt + local.Length, suffixAt = networkAt + network.Count;
                var li = new List<byte>();
                li.AddRange(BitConverter.GetBytes(suffixAt + suffix.Length)); li.AddRange(BitConverter.GetBytes(0x1C));
                li.AddRange(BitConverter.GetBytes(netName is null ? 1 : 3)); li.AddRange(BitConverter.GetBytes(volumeAt));
                li.AddRange(BitConverter.GetBytes(localAt)); li.AddRange(BitConverter.GetBytes(netName is null ? 0 : networkAt));
                li.AddRange(BitConverter.GetBytes(suffixAt));
                li.AddRange(volume); li.AddRange(local); li.AddRange(network); li.AddRange(suffix);
                return li.ToArray();
            }
            var idList = new List<byte>(BitConverter.GetBytes((ushort)4)); idList.AddRange(new byte[] { 1, 2, 3, 4 });
            var name = new List<byte>(BitConverter.GetBytes((ushort)3));
            name.AddRange(System.Text.Encoding.Unicode.GetBytes("abc"));
            var shared = LinkInfo(@"\\TINNITUS-PC\Users");
            var tracker = Block(0xA0000003, 0x60, "TINNITUS-PC");
            var knownFolder = Block(0xA000000B, 0x1C);
            var terminal = new byte[4];
            // ID list | LinkInfo | name | Unicode
            var lnk = Lnk(0x87, idList.Concat(shared).Concat(name).ToArray(), tracker, knownFolder, terminal);

            Check("shortcut: the old computer named for link tracking and in the network path of the original place",
                ShortcutFile.TrackedComputer(lnk) == "TINNITUS-PC" && ShortcutFile.LinkInfoComputer(lnk) == "TINNITUS-PC"
                && ShortcutFile.RefersTo(lnk, "tinnitus-pc") && ShortcutFile.PlacesNaming(lnk, "TINNITUS-PC").SequenceEqual(new[] { "LinkInfo", "TrackerDataBlock" }),
                string.Join(", ", ShortcutFile.PlacesNaming(lnk, "TINNITUS-PC")));
            var clean = ShortcutFile.ForNewComputer(lnk, "TINNITUS-PC")!;
            Check("for the new computer: both references gone, LinkInfo ignored, everything else as it was",
                clean.Length == lnk.Length - shared.Length - 0x60
                && BitConverter.ToUInt32(clean, 0x14) == ((0x87u & ~0x2u) | ShortcutFile.ForceNoLinkInfo | ShortcutFile.ForceNoLinkTrack)
                && !ShortcutFile.RefersTo(clean, "TINNITUS-PC") && ShortcutFile.PlacesNaming(clean, "TINNITUS-PC").Count == 0
                && clean.AsSpan(0x18, 0x4C - 0x18 + idList.Count).SequenceEqual(lnk.AsSpan(0x18, 0x4C - 0x18 + idList.Count))
                && clean.AsSpan(0x4C + idList.Count, name.Count).SequenceEqual(name.ToArray())
                && clean.AsSpan(0x4C + idList.Count + name.Count, 0x1C).SequenceEqual(knownFolder) && clean.AsSpan(clean.Length - 4).SequenceEqual(terminal));
            Check("for the new computer twice: the same", ShortcutFile.ForNewComputer(clean, "TINNITUS-PC")!.SequenceEqual(clean));
            Check("a shortcut not referring to the old computer stays exactly as it is", ShortcutFile.ForNewComputer(lnk, "NAS")!.SequenceEqual(lnk));
            var nas = Lnk(0x87, idList.Concat(LinkInfo(@"\\NAS\Daten")).Concat(name).ToArray(), Block(0xA0000003, 0x60, "NAS"), terminal);
            Check("shortcut to a NAS: its network path stays - Windows needs it for the network drive",
                ShortcutFile.LinkInfoComputer(nas) == "NAS" && ShortcutFile.ForNewComputer(nas, "TINNITUS-PC")!.SequenceEqual(nas));
            // Without an ID list LinkInfo may be all a shortcut knows of its target - it stays.
            var onlyLinkInfo = Lnk(0x86, shared.Concat(name).ToArray(), tracker, terminal);
            var onlyLinkInfoClean = ShortcutFile.ForNewComputer(onlyLinkInfo, "TINNITUS-PC")!;
            Check("without an ID list: LinkInfo stays, only the tracking reference goes",
                ShortcutFile.LinkInfoComputer(onlyLinkInfoClean) == "TINNITUS-PC" && ShortcutFile.TrackedComputer(onlyLinkInfoClean) is null
                && (BitConverter.ToUInt32(onlyLinkInfoClean, 0x14) & ShortcutFile.ForceNoLinkInfo) == 0);
            // Only link tracking, no LinkInfo; and no terminal block at the end.
            var plain = Lnk(0x84, name.ToArray(), knownFolder, tracker);
            var plainClean = ShortcutFile.ForNewComputer(plain, "TINNITUS-PC")!;
            Check("only link tracking, without terminal block: switched off, the block gone",
                plainClean.Length == plain.Length - 0x60 && BitConverter.ToUInt32(plainClean, 0x14) == (0x84u | ShortcutFile.ForceNoLinkTrack)
                && !ShortcutFile.RefersTo(plainClean, "TINNITUS-PC"));

            // Where the old computer is still named - for finding the cause in the log.
            const string unc = @"\\TINNITUS-PC\daten\x";
            var uncPath = new List<byte>(BitConverter.GetBytes((ushort)unc.Length));
            uncPath.AddRange(System.Text.Encoding.Unicode.GetBytes(unc));
            var store = Block(0xA0000009, 0x40);
            System.Text.Encoding.Unicode.GetBytes("tinnitus-pc").CopyTo(store, 13);   // Unicode at an odd place
            var named = Lnk(0x8C, name.Concat(uncPath).ToArray(), store, tracker, terminal);   // name + relative path
            Check("old computer named: in which parts of the file (any case, also Unicode)",
                ShortcutFile.PlacesNaming(named, "TINNITUS-PC").SequenceEqual(new[] { "StringData", "PropertyStoreDataBlock", "TrackerDataBlock" }),
                string.Join(", ", ShortcutFile.PlacesNaming(named, "TINNITUS-PC")));
            Check("old computer named: nothing without a name or for a damaged file, the ID list is a part as well",
                ShortcutFile.PlacesNaming(lnk, " ").Count == 0 && ShortcutFile.PlacesNaming(new byte[10], "TINNITUS-PC").Count == 0
                && ShortcutFile.PlacesNaming(Lnk(0x81, idList.ToArray(), terminal), "x").Count == 0);

            // A whole folder: only shortcuts referring to the old computer are cleaned, their date stays.
            var lnkFolder = Path.Combine(root, "verknuepfungen-alt");
            Directory.CreateDirectory(lnkFolder);
            File.WriteAllBytes(Path.Combine(lnkFolder, "Alt.lnk"), lnk);
            File.WriteAllBytes(Path.Combine(lnkFolder, "Nas.lnk"), nas);
            File.WriteAllBytes(Path.Combine(lnkFolder, "Hier.lnk"), plainClean);
            File.WriteAllText(Path.Combine(lnkFolder, "Notiz.txt"), "TINNITUS-PC");
            var oldDate = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(Path.Combine(lnkFolder, "Alt.lnk"), oldDate);
            var cleanedLinks = ShortcutFile.CleanFolder(lnkFolder, "TINNITUS-PC");
            Check("folder: only the shortcut referring to the old computer cleaned, its date kept",
                cleanedLinks.SequenceEqual(new[] { "Alt.lnk" }) && !ShortcutFile.RefersTo(File.ReadAllBytes(Path.Combine(lnkFolder, "Alt.lnk")), "TINNITUS-PC")
                && File.ReadAllBytes(Path.Combine(lnkFolder, "Nas.lnk")).SequenceEqual(nas)
                && File.GetLastWriteTimeUtc(Path.Combine(lnkFolder, "Alt.lnk")) == oldDate,
                string.Join(", ", cleanedLinks));
            Check("folder that does not exist: nothing cleaned", ShortcutFile.CleanFolder(Path.Combine(root, "gibt-es-nicht"), "X").Count == 0);

            var broken = Lnk(0x84, name.ToArray(), new byte[] { 0xFF, 0, 0, 0, 3, 0, 0, 0xA0 });
            Check("not a shortcut or damaged: left as it is",
                ShortcutFile.ForNewComputer(new byte[10], "X") is null && ShortcutFile.ForNewComputer(System.Text.Encoding.ASCII.GetBytes(new string('x', 200)), "X") is null
                && ShortcutFile.ForNewComputer(broken, "X") is null && ShortcutFile.TrackedComputer(broken) is null && ShortcutFile.LinkInfoComputer(broken) is null
                && !ShortcutFile.RefersTo(new byte[10], "X"));
        }

        Console.WriteLine("\n== Backups of 1.3.0 still read - the names in the files unchanged ==");
        {
            // Exactly as version 1.3.0 writes it (generated with its code, 2026-12-06).
            const string designOf130 = """
                {
                  "Version": 2,
                  "Rechner": "ALT-PC",
                  "Erstellt": "2026-12-06T00:00:00",
                  "Hintergrund": {
                    "Art": "Volltonfarbe",
                    "Farbe": "10 20 30",
                    "Darstellung": null,
                    "Kacheln": null,
                    "Bild": null,
                    "BildPfad": null,
                    "Profil": null
                  },
                  "Werte": [
                    {
                      "Gruppe": "Farben",
                      "Schluessel": "Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize",
                      "Name": "AppsUseLightTheme",
                      "Typ": "DWord",
                      "Wert": "0"
                    },
                    {
                      "Gruppe": "Taskleiste",
                      "Schluessel": "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced",
                      "Name": "TaskbarAl",
                      "Typ": "DWord",
                      "Wert": "0"
                    }
                  ]
                }
                """;
            var old = Path.Combine(root, "kompatibel", "von-1.3.0");
            Directory.CreateDirectory(Path.Combine(old, DesignSettings.FolderName));
            File.WriteAllText(DesignSettings.FilePath(old), designOf130);
            var read130 = DesignSettings.Load(old);
            Check("a Design.json of 1.3.0 is read completely - without the new entries",
                read130 is { Version: 2, Computer: "ALT-PC", Values.Count: 2, TaskbarAutoHide: null, Fonts: null }
                && read130.Wallpaper?.Color == "10 20 30" && read130.Values[1].Name == "TaskbarAl" && read130.Values[1].Key.EndsWith(@"\Advanced"));
            Check("a backup of 1.3.0: design can be restored", AppCatalog.ForRestore(BackupItem.Design, old) is null);

            // Since 1.3.5 Beta 4 every part lies in a folder of its own - older versions
            // do not look there. The entries in the files keep their names all the same.
            var newer = Path.Combine(root, "kompatibel", "neu");
            DesignSettings.SavePart(newer, DesignGroups.Colors, new DesignPart { Computer = "NEU-PC", Created = new DateTime(2026, 12, 6), Values = read130?.Values ?? new() });
            var wallpaperFolder = DesignSettings.PartFolder(newer, BackupFolders.Wallpaper);
            Directory.CreateDirectory(wallpaperFolder);
            if (read130?.Wallpaper is { } w130) Wallpaper.Save(wallpaperFolder, w130);
            var written = File.ReadAllText(Path.Combine(DesignSettings.PartFolder(newer, DesignGroups.Colors), "Farben.json"))
                          + File.ReadAllText(Path.Combine(wallpaperFolder, WallpaperSetting.FileName));
            var namesOf130 = new[] { "Version", "Rechner", "Erstellt", "Art", "Farbe", "Werte", "Gruppe", "Schluessel", "Name", "Typ", "Wert" };
            var lost = namesOf130.Where(n => !written.Contains("\"" + n + "\":")).ToList();
            Check("the new files keep every name of Design.json", lost.Count == 0, string.Join(", ", lost));
            Check("folder and file names of the backup unchanged since 1.3.0",
                BackupFolders.Profile == "Benutzerprofil" && BackupFolders.Wifi == "WLAN-Profile" && BackupFolders.Printers == "Drucker"
                && BackupFolders.PrinterExport == "Drucker.printerExport" && BackupFolders.LegacyWallpaper == "Hintergrundbild"
                && BackupFolders.LegacyWallpaperPathFile == "Hintergrundbild-Pfad.txt" && BackupFolders.LegacyWallpaperProfileFile == "Hintergrundbild-Profil.txt"
                && BackupFolders.BackupReportPrefix == "Sicherung-Protokoll_" && BackupFolders.RestoreReportPrefix == "Wiederherstellung-Protokoll_"
                && DesignSettings.FolderName == "Design" && DesignSettings.FileName == "Design.json"
                && DesktopIcons.FolderName == "Desktop-Symbole" && DesktopIcons.FileName == "Symbolpositionen.json"
                && AppCatalog.Firefox.BackupFolder == "Firefox-Profil" && AppCatalog.Opera.BackupFolder == "Opera-Profil");
            Check("the folders of their own since 1.3.5 Beta 4",
                BackupFolders.Wallpaper == "Hintergrund" && BackupFolders.Fonts == "Schriftarten" && BackupFolders.SharedDesktops == "Desktop-Symbole-Alle"
                && BackupFolders.PinnedPrograms == "Angeheftete-Programme" && Taskbar.FileName == "Taskleiste.json"
                && DesignGroups.Colors == "Farben" && DesignGroups.Accent == "Akzentfarbe" && DesignGroups.Pointer == "Mauszeiger"
                && DesignGroups.Taskbar == "Taskleiste" && DesignGroups.Start == "Start" && DesignGroups.FolderOptions == "Ordneroptionen");
        }

        Console.WriteLine("\n== German names only where they must be ==");
        {
            // The names in a backup stay German for good (BackupFolders). Used as a
            // folder or file name, they appear nowhere else as a bare literal -
            // texts for the user come through Tr in both languages.
            var repo = DaSiTesting.Fakes.Repository();
            var fixedNames = new[]
            {
                BackupFolders.Profile, BackupFolders.Wifi, BackupFolders.Printers, BackupFolders.PrinterExport,
                BackupFolders.LegacyWallpaper, BackupFolders.LegacyWallpaperPathFile, BackupFolders.LegacyWallpaperProfileFile,
                BackupFolders.WallpaperImage, BackupFolders.BackupReportPrefix, BackupFolders.RestoreReportPrefix,
                BackupFolders.SharedDesktops, BackupFolders.PinnedPrograms,
            };
            var asName = new[] { "Path.Combine(", "EnumerateFiles(", ".Add(", "== ", "const string", "return " };
            var offenders = new List<string>();
            var sources = Directory.EnumerateFiles(Path.Combine(repo, "Services"), "*.cs")
                .Concat(Directory.EnumerateFiles(Path.Combine(repo, "ViewModels"), "*.cs"));
            foreach (var source in sources.Where(f => Path.GetFileName(f) != "BackupFolders.cs"))
            {
                var lines = File.ReadAllLines(source);
                for (int i = 0; i < lines.Length; i++)
                {
                    var code = lines[i].TrimStart();
                    if (code.StartsWith("//", StringComparison.Ordinal)) continue;
                    if (fixedNames.Any(n => code.Contains("\"" + n)) && asName.Any(code.Contains))
                        offenders.Add($"{Path.GetFileName(source)}:{i + 1}");
                }
            }
            Check("names of the backup (German for good) only in BackupFolders.cs, nowhere else as a bare folder or file name",
                offenders.Count == 0, string.Join(", ", offenders));
            // The same for the values stored in Design.json: groups and kinds of wallpaper.
            var storedValues = new[] { DesignGroups.Colors, DesignGroups.Accent, DesignGroups.Pointer, DesignGroups.Taskbar,
                                       DesignGroups.FolderOptions, WallpaperSetting.KindImage, WallpaperSetting.KindSolidColor };
            var owners = new Dictionary<string, string[]>
            {
                ["DesignSettings.cs"] = new[] { "const string" },          // DesignGroups
                ["Wallpaper.cs"] = new[] { "const string", "JsonPropertyName" },
                ["Taskbar.cs"] = new[] { "const string FolderName" },    // the folder "Taskleiste" in the backup
            };
            var loose = new List<string>();
            foreach (var source in Directory.EnumerateFiles(Path.Combine(repo, "Services"), "*.cs")
                         .Concat(Directory.EnumerateFiles(Path.Combine(repo, "ViewModels"), "*.cs")))
            {
                var lines = File.ReadAllLines(source);
                for (int i = 0; i < lines.Length; i++)
                {
                    var code = lines[i].TrimStart();
                    // A translated text (Tr, or the translation passed in as tr) is shown, not stored.
                    if (code.StartsWith("//", StringComparison.Ordinal) || code.Contains("Tr(")
                        || System.Text.RegularExpressions.Regex.IsMatch(code, @"\btr\(")) continue;
                    if (!storedValues.Any(v => code.Contains("\"" + v + "\""))) continue;
                    if (owners.TryGetValue(Path.GetFileName(source), out var allowed) && allowed.Any(code.Contains)) continue;
                    loose.Add($"{Path.GetFileName(source)}:{i + 1}");
                }
            }
            Check("stored German values (groups, kinds of wallpaper) only as named constants", loose.Count == 0, string.Join(", ", loose));
            Check("internal action names of the queue are English",
                !File.ReadAllText(Path.Combine(repo, "ViewModels", "MainWindowViewModel.cs")).Contains("-Laufwerk\""));
        }

        Console.WriteLine("\n== Taskbar icons ==");
        {
            var taskbarProfile = Path.Combine(root, "taskleiste", "Users", "Anwender");
            var pin = Taskbar.PinFolder(taskbarProfile);
            Check("folder of the pinned shortcuts in the profile",
                pin == Path.Combine(taskbarProfile, "AppData", "Roaming", "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar"), pin);
            Directory.CreateDirectory(pin);
            foreach (var n in new[] { "Microsoft Edge.lnk", "Datei-Explorer.lnk", "Firefox.lnk" }) File.WriteAllText(Path.Combine(pin, n), "lnk");
            File.WriteAllText(Path.Combine(pin, "desktop.ini"), "x");
            var lnk = Taskbar.Shortcuts(pin);
            Check("only shortcuts, by name", lnk.SequenceEqual(new[] { "Datei-Explorer.lnk", "Firefox.lnk", "Microsoft Edge.lnk" }), string.Join(", ", lnk));
            Check("names for the log", Taskbar.Names(lnk) == "Datei-Explorer, Firefox, Microsoft Edge");
            Check("no folder: no shortcuts", Taskbar.Shortcuts(Path.Combine(root, "taskleiste", "fehlt")).Count == 0);

            var taskbarSaved = Path.Combine(root, "taskleiste", "DASI");
            var band = new List<DesignEntry>
            {
                new() { Group = "Taskleiste", Key = Taskbar.TaskbandKey, Name = "Favorites", Kind = "Binary", Value = Convert.ToBase64String(new byte[] { 0, 1, 2, 255 }) },
                new() { Group = "Taskleiste", Key = Taskbar.TaskbandKey, Name = "FavoritesVersion", Kind = "DWord", Value = "3" },
            };
            Taskbar.Save(taskbarSaved, new TaskbarBackup { Computer = "PC", Created = new DateTime(2026, 11, 21), Shortcuts = lnk, Taskband = band });
            var taskbarRestore = Taskbar.Load(taskbarSaved);
            Check("Taskleiste.json: shortcuts and Taskband read again",
                taskbarRestore is not null && taskbarRestore.Shortcuts.SequenceEqual(lnk)
                && taskbarRestore.Taskband.Select(b => b.Name + b.Kind + b.Value).SequenceEqual(band.Select(b => b.Name + b.Kind + b.Value)));
            Check("lives in a folder of its own: Angeheftete-Programme", File.Exists(Path.Combine(taskbarSaved, "Angeheftete-Programme", "Taskleiste.json"))
                && Taskbar.SavedFolder(taskbarSaved) == Taskbar.BackupFolder(taskbarSaved) && !Directory.Exists(Path.Combine(taskbarSaved, "Desktop-Symbole")));
            // A backup up to 1.3.5 Beta 3: Desktop-Symbole\Taskleiste - still read; the new folder first if both are there.
            var taskbarOlder = Path.Combine(root, "taskleiste", "aelter");
            Directory.CreateDirectory(Taskbar.LegacyBackupFolder(taskbarOlder));
            File.Copy(Taskbar.FilePath(taskbarSaved), Path.Combine(Taskbar.LegacyBackupFolder(taskbarOlder), Taskbar.FileName));
            var olderRead = Taskbar.Load(taskbarOlder);
            Check("a backup up to 1.3.5 Beta 3 (Desktop-Symbole\\Taskleiste): read",
                olderRead is not null && olderRead.Shortcuts.SequenceEqual(lnk) && Taskbar.SavedFolder(taskbarOlder) == Taskbar.LegacyBackupFolder(taskbarOlder)
                && AppCatalog.HasPinnedPrograms(taskbarOlder));
            Taskbar.Save(taskbarOlder, new TaskbarBackup { Computer = "NEU", Shortcuts = new() { "Neu.lnk" } });
            Check("both there: the own folder counts", Taskbar.Load(taskbarOlder)?.Computer == "NEU" && Taskbar.SavedFolder(taskbarOlder) == Taskbar.BackupFolder(taskbarOlder));
            var emptyTaskbar = Path.Combine(root, "taskleiste", "leer");
            Taskbar.Save(emptyTaskbar, new TaskbarBackup());
            Check("empty taskbar does not count as backed up", !Taskbar.Exists(emptyTaskbar) && Taskbar.Load(Path.Combine(root, "taskleiste", "nichts")) is null);

            // Availability: only the taskbar, no icon positions.
            AppCatalog.HasWifiAdapter = () => true;
            Check("only the taskbar: the icons part enabled", AppCatalog.HasDesktopIcons(taskbarSaved) && !DesktopIcons.Exists(taskbarSaved));
            Check("only the taskbar: desktop layout enabled when restoring", AppCatalog.ForRestore(BackupItem.DesktopShot, taskbarSaved) is null);
        }

        // ================================================================
        // REALLY run the swap script - only possible on Windows
        // ================================================================
        if (OperatingSystem.IsWindows())
        {
            Console.WriteLine("\n== Running the swap script for real (umlauts in the path) ==");

            // As in real life: the user name is in the path, and it has umlauts.
            var home = Path.Combine(root, "Jürgen Müller");
            var target2 = Path.Combine(home, "Programme", "WindowsDaSiTool.exe");
            var fresh2 = Path.Combine(home, "Neu", "WindowsDaSiTool.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(target2)!);
            Directory.CreateDirectory(Path.GetDirectoryName(fresh2)!);

            // hostname.exe serves as the "new version": a real EXE that starts and exits right away.
            File.Copy(Path.Combine(Environment.SystemDirectory, "hostname.exe"), fresh2);
            File.WriteAllText(target2, "alte Fassung");
            var expected = File.ReadAllBytes(fresh2);

            var script2 = UpdateService.WriteUpdateScript(fresh2, target2);
            // Exactly the command line the program uses as well.
            var psi = UpdateService.BuildUpdateStart(script2, fresh2, target2);
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (var proc = System.Diagnostics.Process.Start(psi)!)
            {
                proc.StandardInput.Close();   // a "pause" must not hold up the test
                var finished = proc.WaitForExit(60_000);
                var output = proc.StandardOutput.ReadToEnd() + proc.StandardError.ReadToEnd();
                Check("script ends by itself", finished);
                Check("script ends cleanly (exit code 0)",
                    finished && proc.ExitCode == 0,
                    $"exit code {(finished ? proc.ExitCode : -1)}: {output.Trim().Replace("\r\n", " | ")}");
                Check("the new version is at the target afterwards",
                    File.Exists(target2) && File.ReadAllBytes(target2).AsSpan().SequenceEqual(expected),
                    output.Trim().Replace("\r\n", " | "));
            }

            // Second run: the target file is locked, as if by a program that is still
            // running. The script has to wait and swap afterwards.
            Console.WriteLine("\n== Swap script waits as long as the target is locked ==");
            var target3 = Path.Combine(home, "Gesperrt", "WindowsDaSiTool.exe");
            var fresh3 = Path.Combine(home, "Neu3", "WindowsDaSiTool.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(target3)!);
            Directory.CreateDirectory(Path.GetDirectoryName(fresh3)!);
            File.Copy(Path.Combine(Environment.SystemDirectory, "hostname.exe"), fresh3);
            File.WriteAllText(target3, "alte Fassung, noch in Benutzung");

            var script3 = UpdateService.WriteUpdateScript(fresh3, target3);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var lockHandle = new FileStream(target3, FileMode.Open, FileAccess.Read, FileShare.None);
            var psi3 = UpdateService.BuildUpdateStart(script3, fresh3, target3);
            psi3.RedirectStandardInput = true;
            psi3.RedirectStandardOutput = true;
            psi3.RedirectStandardError = true;
            using (var proc = System.Diagnostics.Process.Start(psi3)!)
            {
                proc.StandardInput.Close();
                System.Threading.Thread.Sleep(3000);
                // While locked: the script must neither be finished nor have moved the new
                // version yet.
                Check("while locked, the script is still waiting",
                    !proc.HasExited && File.Exists(fresh3));
                lockHandle.Dispose();   // "program exited"
                var finished = proc.WaitForExit(30_000);
                clock.Stop();
                var output = proc.StandardOutput.ReadToEnd() + proc.StandardError.ReadToEnd();
                Check("script ends by itself after the release", finished, output.Trim());
                Check("it waited as long as it was locked (>= 3 s)",
                    clock.Elapsed.TotalSeconds >= 3, $"{clock.Elapsed.TotalSeconds:F1} s");
                Check("afterwards the new version is at the target",
                    File.ReadAllBytes(target3).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "hostname.exe"))),
                    output.Trim());
                Check("and that without the failure case (no Notepad notice)", proc.ExitCode == 0,
                    $"exit code {proc.ExitCode}: {output.Trim().Replace("\r\n", " | ")}");
            }
            UpdateService.CleanUp();
        }

        // ================================================================
        // REALLY take a desktop screenshot - only possible on Windows
        // ================================================================
        if (OperatingSystem.IsWindows())
        {
            Console.WriteLine("\n== Capturing the screen for real ==");
            ScreenCapture? capture = null;
            try { capture = DesktopScreenshot.CaptureVirtualScreen(); }
            catch (Exception ex) { Check("capture succeeds", false, ex.Message); }
            if (capture is not null)
            {
                Console.WriteLine($"         {capture.Width} x {capture.Height} from ({capture.Left},{capture.Top}), {capture.Monitors} screen(s)");
                Check("capture returns dimensions", capture.Width > 0 && capture.Height > 0);
                Check("buffer matches the dimensions", capture.Bgra.Length == (long)capture.Width * capture.Height * 4);

                foreach (var a in capture.Areas)
                    Console.WriteLine($"         monitor {a.Device}: {a.Width} x {a.Height} from ({a.Left},{a.Top}){(a.Primary ? ", primary screen" : "")}");
                Check("monitors are detected one by one", capture.Areas.Count >= 1 && capture.Areas.Count(a => a.Primary) == 1);
                Check("every monitor lies within the captured image",
                    capture.Areas.All(a => a.Left >= capture.Left && a.Top >= capture.Top
                                            && a.Left + a.Width <= capture.Left + capture.Width
                                            && a.Top + a.Height <= capture.Top + capture.Height));
                var plan = DesktopScreenshot.PlanImages(capture.Areas);
                Check("one image per monitor planned", plan.Count == capture.Areas.Count,
                    string.Join(", ", plan.Select(p => p.FileName)));

                // As in the program: crop per monitor and save as PNG.
                var imageFolder = Path.Combine(root, "Desktop-Screenshot");
                Directory.CreateDirectory(imageFolder);
                bool monitorImagesOk = true;
                foreach (var mon in plan)
                {
                    var part = DesktopScreenshot.Crop(capture.Bgra, capture.Width, capture.Height,
                        mon.Area.Left - capture.Left, mon.Area.Top - capture.Top, mon.Area.Width, mon.Area.Height, out var tw, out var th);
                    var pngFile = Path.Combine(imageFolder, mon.FileName);
                    using (var fs = File.Create(pngFile)) PngWriter.WriteBgra(fs, tw, th, part);
                    var read = DecodeOwnPng(File.ReadAllBytes(pngFile), out var dw, out var dh);
                    bool spotCheck = dw == mon.Area.Width && dh == mon.Area.Height;
                    for (long i = 0; spotCheck && i < (long)dw * dh; i += 997)
                        spotCheck = read[i * 3] == part[i * 4 + 2] && read[i * 3 + 2] == part[i * 4];
                    Console.WriteLine($"         {mon.FileName}: {dw} x {dh}, {new FileInfo(pngFile).Length / 1024} KB");
                    monitorImagesOk &= spotCheck;
                }
                Check("saved as PNG per monitor, in monitor size and lossless", monitorImagesOk);
                Check("when restoring exactly these images are found",
                    DesktopScreenshot.FindImages(imageFolder).Select(Path.GetFileName).SequenceEqual(plan.Select(p => p.FileName)));
            }

            Console.WriteLine("\n== Design settings for real (registry) ==");
            {
                var real = DesignSettings.ReadAll((s, n) => DesignRegistry.Read(Microsoft.Win32.Registry.CurrentUser, s, n));
                Console.WriteLine($"         read: {real.Count} values ({DesignSettings.Groups(real, En)}) - {DesignSettings.Summary(real, De)}");
                Check("real: design settings readable (at least the cursor scheme)", real.Count > 0);
                Check("real: %SystemRoot% in cursor paths stays unexpanded",
                    !real.Any(e => e.Kind == "ExpandString") || real.Where(e => e.Kind == "ExpandString").Any(e => e.Value.Contains('%')));

                // There and back in a test key of our own - all four types.
                const string test = @"Software\DaSiTest\Design";
                var samples = new[]
                {
                    new DesignEntry { Key = test, Name = "Zahl", Kind = "DWord", Value = unchecked((int)0xFFB16300).ToString(System.Globalization.CultureInfo.InvariantCulture) },
                    new DesignEntry { Key = test, Name = "", Kind = "String", Value = "Windows-Standard (groß)" },
                    new DesignEntry { Key = test, Name = "Pfad", Kind = "ExpandString", Value = @"%SystemRoot%\cursors\aero_arrow.cur" },
                    new DesignEntry { Key = test, Name = "Bytes", Kind = "Binary", Value = Convert.ToBase64String(new byte[] { 0, 99, 177, 255 }) },
                };
                try
                {
                    foreach (var pr in samples) DesignRegistry.Write(Microsoft.Win32.Registry.CurrentUser, pr);
                    var reread = samples.Select(pr => DesignRegistry.Read(Microsoft.Win32.Registry.CurrentUser, pr.Key, pr.Name)).ToList();
                    Check("real: all four types there and back unchanged",
                        reread.Zip(samples).All(x => x.First is { } w && w.Kind == x.Second.Kind && w.Data == x.Second.Value),
                        string.Join(" | ", reread.Select(w => w is null ? "null" : $"{w.Value.Kind}={w.Value.Data}")));
                    Check("real: missing value -> null", DesignRegistry.Read(Microsoft.Win32.Registry.CurrentUser, test, "gibt-es-nicht") is null
                        && DesignRegistry.Read(Microsoft.Win32.Registry.CurrentUser, @"Software\DaSiTest\gibt-es-nicht", "x") is null);
                }
                finally
                {
                    try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\DaSiTest", false); } catch { }
                }
            }

            Console.WriteLine("\n== Solid color for real (SetSysColors/GetSysColor) ==");
            {
                var colorBefore = ColorReal.GetSysColor(1);
                var blueColor = ((byte)0, (byte)99, (byte)177);
                var colorSet = ColorReal.SetSysColors(1, new[] { 1 }, new[] { Wallpaper.ColorRef(blueColor) });
                var colorAfter = ColorReal.GetSysColor(1);
                Console.WriteLine($"         colorBefore 0x{colorBefore:X6}, colorSet {colorSet}, colorAfter 0x{colorAfter:X6}");
                Check("real: the desktop color can be set", colorSet);
                Check("real: read back it is the same color (byte order is right)",
                    colorAfter == (uint)Wallpaper.ColorRef(blueColor)
                    && Wallpaper.Hex(((byte)(colorAfter & 0xFF), (byte)((colorAfter >> 8) & 0xFF), (byte)((colorAfter >> 16) & 0xFF))) == "#0063B1",
                    $"0x{colorAfter:X6}");
                ColorReal.SetSysColors(1, new[] { 1 }, new[] { (int)colorBefore });
            }

            Console.WriteLine("\n== Desktop icons for real (Explorer) ==");
            {
                // No desktop without Explorer - start it first on a runner if needed.
                if (System.Diagnostics.Process.GetProcessesByName("explorer").Length == 0)
                {
                    Console.WriteLine("         Explorer is not running - starting it");
                    try { System.Diagnostics.Process.Start("explorer.exe"); } catch (Exception ex) { Console.WriteLine($"         cannot be started: {ex.Message}"); }
                }
                var desktopFolder = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                var testName = "DaSi-Symboltest.txt";
                var testFile = Path.Combine(desktopFolder, testName);
                DesktopLayout? before = null;
                string? reason = null;
                try
                {
                    Directory.CreateDirectory(desktopFolder);
                    File.WriteAllText(testFile, "Pruefung der Symbolpositionen");
                    for (int i = 0; i < 30 && before is null; i++)
                    {
                        try
                        {
                            var l = DesktopIcons.Read("CI", "runner");
                            if (l.Icons.Any(x => x.Name.Equals(testName, StringComparison.OrdinalIgnoreCase))) before = l;
                            else reason = $"test icon not among {l.Icons.Count} icons";
                        }
                        catch (Exception ex) { reason = ex.Message; }
                        if (before is null) System.Threading.Thread.Sleep(1000);
                    }
                    if (before is null)
                    {
                        Console.WriteLine($"         (no Explorer desktop on this runner: {reason} - test skipped)");
                    }
                    else
                    {
                        var iconStart = before.Icons.First(x => x.Name.Equals(testName, StringComparison.OrdinalIgnoreCase));
                        Console.WriteLine($"         desktop {before.Width} x {before.Height}, {before.Icons.Count} icon(s), "
                                          + $"auto arrange = {before.AutoArrange}, grid = {before.SnapToGrid}");
                        Console.WriteLine($"         test icon \"{iconStart.DisplayName}\" at ({iconStart.X},{iconStart.Y})");
                        Check("real: the desktop has a size", before.Width > 0 && before.Height > 0);
                        Check("real: name in the desktop folder with extension, display name readable",
                            iconStart.Name == testName && iconStart.DisplayName.StartsWith("DaSi-Symboltest", StringComparison.OrdinalIgnoreCase), iconStart.DisplayName);

                        // Move: everything as it is, only the test icon somewhere else.
                        var targetX = iconStart.X < before.Width / 2 ? before.Width / 2 : before.Width / 4;
                        var targetY = iconStart.Y < before.Height / 2 ? before.Height / 2 : before.Height / 4;
                        var shifted = new DesktopLayout
                        {
                            Width = before.Width, Height = before.Height, SnapToGrid = before.SnapToGrid,
                            Icons = { iconStart with { X = targetX, Y = targetY } }
                        };
                        var e1 = DesktopIcons.Restore(shifted, TimeSpan.FromSeconds(5));
                        System.Threading.Thread.Sleep(800);
                        var middle = DesktopIcons.Read("CI", "runner").Icons.First(x => x.Name == testName);
                        Console.WriteLine($"         moved to ({middle.X},{middle.Y}), target was ({targetX},{targetY})");
                        Check("real: an icon can be moved", e1.Placed == 1
                            && Math.Abs(middle.X - targetX) < 200 && Math.Abs(middle.Y - targetY) < 200
                            && (Math.Abs(middle.X - iconStart.X) > 50 || Math.Abs(middle.Y - iconStart.Y) > 50));

                        // Back: the arrangement saved earlier - through the file.
                        var fileFolder = Path.Combine(root, "echt-symbole");
                        DesktopIcons.Save(Path.Combine(fileFolder, DesktopIcons.FolderName), before);
                        var isRestore = DesktopIcons.Load(DesktopIcons.FilePath(fileFolder))!;
                        var e2 = DesktopIcons.Restore(isRestore, TimeSpan.FromSeconds(5));
                        System.Threading.Thread.Sleep(800);
                        var iconsAfter = DesktopIcons.Read("CI", "runner");
                        var end = iconsAfter.Icons.First(x => x.Name == testName);
                        Console.WriteLine($"         back at ({end.X},{end.Y}), {e2.Placed} of {e2.Total} placed");
                        Check("real: back at the old place from the backup",
                            Math.Abs(end.X - iconStart.X) <= 2 && Math.Abs(end.Y - iconStart.Y) <= 2, $"({end.X},{end.Y}) instead of ({iconStart.X},{iconStart.Y})");
                        Check("real: switches as before", iconsAfter.AutoArrange == before.AutoArrange
                            && iconsAfter.SnapToGrid == before.SnapToGrid);
                    }
                }
                finally
                {
                    try { File.Delete(testFile); } catch { }
                }
            }

            Console.WriteLine("\n== Installing winget from GitHub (real) ==");
            {
                var report = new List<string>();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var installed = WingetInstaller.InstallAsync(z => { report.Add(z); Console.WriteLine("         " + z); }, () => false)
                                                 .GetAwaiter().GetResult();
                Console.WriteLine($"         duration: {clock.Elapsed.TotalSeconds:F0} s");
                Check("real: App Installer and dependencies downloaded", report.Count(z => z.Contains("geladen (")) == 2,
                    string.Join(" | ", report));
                Check("real: dependencies for this architecture found",
                    report.Any(z => System.Text.RegularExpressions.Regex.IsMatch(z, @"samt [1-9]\d* Abhängigkeiten")));
                Check("real: installation reported", installed, report.LastOrDefault());
                var localDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string? installedVersion = null;
                try
                {
                    var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(localDir, @"Microsoft\WindowsApps\winget.exe"), "--version")
                    { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
                    using var p = System.Diagnostics.Process.Start(psi)!;
                    installedVersion = p.StandardOutput.ReadToEnd().Trim();
                    p.WaitForExit(30000);
                }
                catch (Exception ex) { installedVersion = "cannot be started: " + ex.Message; }
                Console.WriteLine($"         winget afterwards: {installedVersion}");
                Check("real: winget starts afterwards", installedVersion is not null && System.Text.RegularExpressions.Regex.IsMatch(installedVersion, @"^v?\d+\.\d+"), installedVersion);
                Check("real: intermediate files are gone again",
                    !Directory.EnumerateDirectories(Path.GetTempPath(), "DaSi-winget-*").Any());
            }

            var session = DesktopScreenshot.GetInteractiveUser();
            Console.WriteLine($"         signed in: {session?.Name ?? "(unknown)"}, profile: {session?.ProfilePath ?? "(unknown)"}");
            Check("signed-in user is determined (or cleanly null)", true);

            Console.WriteLine("\n== Windows aside and back (real) ==");
            System.Diagnostics.Process? editor = null;
            try { editor = System.Diagnostics.Process.Start("notepad.exe"); } catch (Exception ex) { Console.WriteLine($"         Notepad cannot be started: {ex.Message}"); }
            var hEditor = IntPtr.Zero;
            for (int i = 0; editor is not null && i < 50 && hEditor == IntPtr.Zero; i++)
            {
                System.Threading.Thread.Sleep(200);
                try { editor.Refresh(); hEditor = editor.MainWindowHandle; } catch { }
            }
            if (hEditor == IntPtr.Zero)
            {
                Console.WriteLine("         (no Notepad window on this runner - test skipped)");
            }
            else
            {
                MaximizeForTest(hEditor);
                System.Threading.Thread.Sleep(800);
                Check("before: Notepad maximized", DesktopScreenshot.State(hEditor).Maximized);
                var aside = DesktopScreenshot.HideWindows();
                System.Threading.Thread.Sleep(1200);
                Console.WriteLine($"         set aside: {aside.TopToBottom.Count} windows");
                Check("Notepad is among the windows set aside", aside.TopToBottom.Contains(hEditor));
                Check("during the capture Notepad is minimized", DesktopScreenshot.State(hEditor).Minimized);
                var clockBack = System.Diagnostics.Stopwatch.StartNew();
                DesktopScreenshot.RestoreWindows(aside);
                clockBack.Stop();
                System.Threading.Thread.Sleep(500);
                var stateAfter = DesktopScreenshot.State(hEditor);
                Check("afterwards it is back (not minimized)", !stateAfter.Minimized);
                Check("and maximized again, as before", stateAfter.Maximized);
                Check("bringing back returns quickly", clockBack.Elapsed.TotalSeconds < 12, $"{clockBack.Elapsed.TotalSeconds:F1} s");
            }
            try { editor?.Kill(); } catch { }
        }

        if (OperatingSystem.IsWindows())
        {
            Console.WriteLine("\n== Real robocopy: locked file in AppData ==");
            var roboProfile = Path.Combine(root, "robo", "Anwender");
            var appdata = Path.Combine(roboProfile, "AppData");
            var leveldb = Path.Combine(appdata, "Roaming", "discord", "Local Storage", "leveldb");
            Directory.CreateDirectory(leveldb);
            File.WriteAllText(Path.Combine(leveldb, "000003.log"), "frei");
            File.WriteAllText(Path.Combine(appdata, "einstellungen.json"), "{}");
            var locked = Path.Combine(leveldb, "012884.log");
            File.WriteAllText(locked, "gesperrt");
            var targetRobo = Path.Combine(root, "robo", "Sicherung", "AppData");

            using (var lockHandle = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                // The same switches as the program's AppData backup.
                var psiRobo = new System.Diagnostics.ProcessStartInfo("robocopy.exe",
                    $"\"{appdata}\" \"{targetRobo}\" /MIR /ZB /SL /R:0 /W:0 /MT:32 /XJ /XA:SH /NP /NDL")
                {
                    RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
                };
                var skips = new RobocopySkips(appdata);
                var passedThrough = new System.Collections.Generic.List<string>();
                using var robo = System.Diagnostics.Process.Start(psiRobo)!;
                string? line;
                while ((line = robo.StandardOutput.ReadLine()) is not null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;   // as in the program
                    if (!skips.Swallow(line)) passedThrough.Add(line);
                }
                robo.WaitForExit();
                Console.WriteLine($"         robocopy ended with {robo.ExitCode}, swallowed: {skips.Count} file(s), "
                                  + $"error kind(s): {string.Join(", ", skips.CountByCode.Keys)}");

                Check("robocopy reports the failure (bit 8)", (robo.ExitCode & 8) != 0, robo.ExitCode.ToString());
                Check("exactly the locked file is recorded", skips.Count == 1 && skips.Paths[0].Path.EndsWith("012884.log"),
                      string.Join(" | ", skips.Paths.Select(p => p.Path)));
                Check("as error 32 (locked), so expected", skips.CountByCode.ContainsKey(32) && skips.AllExpected);
                Check("with the reason from robocopy", skips.ReasonByCode.TryGetValue(32, out var reason) && reason.Length > 10, reason);
                foreach (var z in passedThrough.Where(z => z.Contains("012884")))
                    Console.WriteLine($"         left over: [{z.Replace("\t", "\\t")}]");
                // robocopy writes indented file lines ("New File ... 012884.log") for
                // EVERY file before the copy attempt; normally the program only counts
                // them (progress) and does not write them to the log.
                var messages = passedThrough.Where(z => z[0] != ' ' && z[0] != '\t').ToList();
                Check("the log no longer has a message about it",
                      !messages.Any(z => z.Contains("012884.log") || z.Contains("0x00000020")
                                          || z.Contains("RETRY", StringComparison.OrdinalIgnoreCase)
                                          || z.Contains("Wiederholungsversuch", StringComparison.OrdinalIgnoreCase)),
                      string.Join(" | ", messages.Where(z => z.Contains("012884") || z.Contains("0x") || z.Contains("RETRY"))));
                Check("no other error", skips.OtherErrors == 0);
                Check("the free files are backed up",
                      File.Exists(Path.Combine(targetRobo, "einstellungen.json"))
                      && File.Exists(Path.Combine(targetRobo, "Roaming", "discord", "Local Storage", "leveldb", "000003.log")));
            }

            Console.WriteLine("\n== Real robocopy: writing back, file in the profile locked ==");
            {
                // As on 2026-11-18: Edge runs in the background and holds a file in the
                // profile open while AppData is restored.
                var newProfile = Path.Combine(root, "robo", "Neu", "AppData");
                var newLeveldb = Path.Combine(newProfile, "Roaming", "discord", "Local Storage", "leveldb");
                Directory.CreateDirectory(newLeveldb);
                var inProfile = Path.Combine(newLeveldb, "000003.log");
                File.WriteAllText(inProfile, "die Fassung, die im Profil stehen bleibt");
                File.SetLastWriteTimeUtc(inProfile, DateTime.UtcNow.AddDays(-3));

                using var lockTarget = new FileStream(inProfile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                // The same switches as the program's restore.
                var switches = string.Join(" ", ProfileExcludes.RestoreSwitches().Select(s => s.Contains(' ') ? $"\"{s}\"" : s));
                var psiRestore = new System.Diagnostics.ProcessStartInfo("robocopy.exe",
                    $"\"{targetRobo}\" \"{newProfile}\" {switches} /NP /NDL")
                {
                    RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
                };
                var restoreSkips = new RobocopySkips(targetRobo, isRestore: true);
                var restoredThrough = new System.Collections.Generic.List<string>();
                using var roboZ = System.Diagnostics.Process.Start(psiRestore)!;
                string? zz;
                while ((zz = roboZ.StandardOutput.ReadLine()) is not null)
                {
                    if (string.IsNullOrWhiteSpace(zz)) continue;
                    if (!restoreSkips.Swallow(zz)) restoredThrough.Add(zz);
                }
                roboZ.WaitForExit();
                Console.WriteLine($"         robocopy ended with {roboZ.ExitCode}, swallowed: {restoreSkips.Count} file(s), "
                                  + $"error kind(s): {string.Join(", ", restoreSkips.CountByCode.Keys)}");
                Check("writing back for real: robocopy reports the failure (bit 8)", (roboZ.ExitCode & 8) != 0, roboZ.ExitCode.ToString());
                Check("writing back for real: the file is recorded - with the path in the BACKUP",
                      restoreSkips.Count == 1 && restoreSkips.Paths[0].Path.StartsWith(targetRobo, StringComparison.OrdinalIgnoreCase)
                      && restoreSkips.Paths[0].Path.EndsWith("000003.log"),
                      string.Join(" | ", restoreSkips.Paths.Select(x => x.Path)));
                Check("writing back for real: error 32, so expected, no other error",
                      restoreSkips.CountByCode.ContainsKey(32) && restoreSkips.AllExpected && restoreSkips.OtherErrors == 0);
                Check("writing back for real: the log no longer has a message about it",
                      !restoredThrough.Where(x => x[0] != ' ' && x[0] != '\t')
                                   .Any(x => x.Contains("0x00000020") || x.Contains("RETRY", StringComparison.OrdinalIgnoreCase)
                                             || x.Contains("Wiederholungsversuch", StringComparison.OrdinalIgnoreCase)));
                Check("writing back for real: the rest arrived", File.Exists(Path.Combine(newProfile, "einstellungen.json")));
            }

            Console.WriteLine("\n== Real robocopy: the running tool is not overwritten ==");
            {
                // As on 2026-11-18, 21:11: the tool runs from the target profile's
                // desktop, and the backup holds an older version.
                var backupSelf = Path.Combine(root, "selbst-echt", "DASI", "Benutzerprofil");
                var targetSelf = Path.Combine(root, "selbst-echt", "Users", "Anwender123");
                Directory.CreateDirectory(Path.Combine(backupSelf, "Desktop"));
                Directory.CreateDirectory(Path.Combine(targetSelf, "Desktop"));
                File.WriteAllText(Path.Combine(backupSelf, "Desktop", "WindowsDaSiTool.exe"), "alte Fassung aus der Sicherung");
                File.WriteAllText(Path.Combine(backupSelf, "Desktop", "Brief.txt"), "Brief");
                var inProgress = Path.Combine(targetSelf, "Desktop", "WindowsDaSiTool.exe");
                File.WriteAllText(inProgress, "laufende Fassung");
                File.SetLastWriteTimeUtc(inProgress, DateTime.UtcNow.AddDays(-1));

                var selfLeftOut = ProfileExcludes.RunningProgramInBackup(targetSelf, backupSelf, inProgress);
                var switches = string.Join(" ", ProfileExcludes.RestoreSwitches().Select(s => s.Contains(' ') ? $"\"{s}\"" : s));
                var psiSelf = new System.Diagnostics.ProcessStartInfo("robocopy.exe",
                    $"\"{backupSelf}\" \"{targetSelf}\" {switches} /XF \"{selfLeftOut}\" /NP /NDL")
                {
                    RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
                };
                using var roboS = System.Diagnostics.Process.Start(psiSelf)!;
                roboS.StandardOutput.ReadToEnd();
                roboS.WaitForExit();
                Console.WriteLine($"         robocopy ended with {roboS.ExitCode}, left out: {selfLeftOut}");
                Check("running tool for real: robocopy without errors", roboS.ExitCode < 8, roboS.ExitCode.ToString());
                Check("running tool for real: /XF with the full path leaves out exactly this file",
                    File.ReadAllText(inProgress) == "laufende Fassung", File.ReadAllText(inProgress));
                Check("running tool for real: the rest of the desktop arrives", File.Exists(Path.Combine(targetSelf, "Desktop", "Brief.txt")));
            }
        }

        if (OperatingSystem.IsWindows())
        {
            Console.WriteLine("\n== Real robocopy: what the profile backup takes from Documents ==");
            var ownerProfile = Path.Combine(root, "profilwechsel", "Besitzer");
            var docs = Path.Combine(ownerProfile, "Documents");
            void WriteFile(string rel, string content, FileAttributes? attr = null)
            {
                var p = Path.Combine(ownerProfile, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllText(p, content);
                if (attr is { } a) File.SetAttributes(p, a);
            }
            WriteFile(@"Documents\Normal\a.txt", "a");
            // A customized folder (own icon/own view): Windows sets the system
            // attribute for it and puts a hidden desktop.ini inside.
            WriteFile(@"Documents\Angepasst\brief.docx", "b");
            WriteFile(@"Documents\Angepasst\desktop.ini", "[.ShellClassInfo]\r\nIconResource=C:\\Windows\\System32\\imageres.dll,-3\r\n",
                  FileAttributes.Hidden | FileAttributes.System);
            new DirectoryInfo(Path.Combine(docs, "Angepasst")).Attributes |= FileAttributes.System;
            WriteFile(@"Documents\Schreibgeschuetzt\c.txt", "c");
            new DirectoryInfo(Path.Combine(docs, "Schreibgeschuetzt")).Attributes |= FileAttributes.ReadOnly;
            WriteFile(@"Documents\Versteckt\d.txt", "d");
            new DirectoryInfo(Path.Combine(docs, "Versteckt")).Attributes |= FileAttributes.Hidden;
            WriteFile(@"Documents\versteckt.txt", "e", FileAttributes.Hidden);
            WriteFile(@"Documents\system.dat", "f", FileAttributes.System);
            WriteFile(@"Pictures\p.jpg", "p");
            WriteFile("NTUSER.DAT", "hive", FileAttributes.Hidden | FileAttributes.System);
            WriteFile("ntuser.dat.LOG1", "log", FileAttributes.Hidden | FileAttributes.System);
            // A junction like "My Pictures" in Documents - points to Pictures.
            using (var mk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                       $"/c mklink /J \"{Path.Combine(docs, "Eigene Bilder")}\" \"{Path.Combine(ownerProfile, "Pictures")}\"")
                   { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
            { mk!.StandardOutput.ReadToEnd(); mk.WaitForExit(); }
            // And one that points out of the profile ("Dokumente\Spiele" -> "D:\Spiele").
            var outside = Path.Combine(root, "profilwechsel", "D-Laufwerk", "Spiele");
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "spielstand.sav"), "s");
            using (var mk2 = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                       $"/c mklink /J \"{Path.Combine(docs, "Spiele")}\" \"{outside}\"")
                   { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
            { mk2!.StandardOutput.ReadToEnd(); mk2.WaitForExit(); }
            var references = ProfileLinks.FindOutsideLinks(ownerProfile, ProfileExcludes.Build(ownerProfile), out _);
            Console.WriteLine($"         links pointing outside: {string.Join(" | ", references.Select(v => $"{Path.GetFileName(v.Path)} -> {v.Target}"))}");
            Check("real junction pointing outside is reported, with its target",
                references.Count == 1 && references[0].Path.EndsWith("Spiele")
                && string.Equals(references[0].Target.TrimEnd('\\'), outside, StringComparison.OrdinalIgnoreCase));
            Check("junction \"Eigene Bilder\" (into the profile) is not reported",
                !references.Any(v => v.Path.EndsWith("Eigene Bilder")));

            static int Robo(string source, string target, System.Collections.Generic.IEnumerable<string> switches)
            {
                var psi = new System.Diagnostics.ProcessStartInfo("robocopy.exe")
                { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
                psi.ArgumentList.Add(source);
                psi.ArgumentList.Add(target);
                foreach (var s in switches) psi.ArgumentList.Add(s);
                using var p = System.Diagnostics.Process.Start(psi)!;
                p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                return p.ExitCode;
            }
            var oldSwitches = new[] { "/MIR", "/ZB", "/SL", "/R:0", "/W:0", "/MT:32", "/XJ", "/XA:SH" };
            var backupOld = Path.Combine(root, "profilwechsel", "Sicherung-alt");
            var backupNew = Path.Combine(root, "profilwechsel", "Sicherung-neu");
            Console.WriteLine($"         robocopy old: {Robo(ownerProfile, backupOld, oldSwitches)}, new: {Robo(ownerProfile, backupNew, ProfileExcludes.BackupSwitches())}");

            var cases = new (string What, string Rel, bool Expected)[]
            {
                ("ordinary folder", @"Documents\Normal\a.txt", true),
                ("customized folder (system attribute)", @"Documents\Angepasst\brief.docx", true),
                ("desktop.ini of the customized folder", @"Documents\Angepasst\desktop.ini", true),
                ("folder marked read-only", @"Documents\Schreibgeschuetzt\c.txt", true),
                ("hidden folder", @"Documents\Versteckt\d.txt", true),
                ("hidden file", @"Documents\versteckt.txt", true),
                ("system file", @"Documents\system.dat", true),
                ("pictures", @"Pictures\p.jpg", true),
                ("junction \"Eigene Bilder\" (not followed)", @"Documents\Eigene Bilder\p.jpg", false),
                ("link to the outside (reported, not followed)", @"Documents\Spiele\spielstand.sav", false),
                ("Registry NTUSER.DAT", "NTUSER.DAT", false),
                ("Registry ntuser.dat.LOG1", "ntuser.dat.LOG1", false),
            };
            Console.WriteLine("         backed up?                                        old    new");
            foreach (var (what, rel, wanted) in cases)
            {
                bool inOld = File.Exists(Path.Combine(backupOld, rel)), inNew = File.Exists(Path.Combine(backupNew, rel));
                Console.WriteLine($"         {what,-50}{(inOld ? "yes" : "NO"),-7}{(inNew ? "yes" : "NO")}");
                Check($"new switches: {what} {(wanted ? "is" : "is NOT")} backed up", inNew == wanted);
            }

            Console.WriteLine("\n== Real robocopy: writing back to a different user ==");
            // In the backup: a file with its own, non-inherited permissions (as the
            // backup medium may bring them), plus an NTUSER.DAT from an older backup.
            var sample = Path.Combine(backupNew, @"Documents\Normal\a.txt");
            var sec = new FileInfo(sample).GetAccessControl();
            sec.SetAccessRuleProtection(true, false);
            sec.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid, null),
                System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
            new FileInfo(sample).SetAccessControl(sec);
            File.WriteAllText(Path.Combine(backupNew, "NTUSER.DAT"), "fremde Registry");

            var userProfileOld = Path.Combine(root, "profilwechsel", "Anwender-alt");
            var userProfileNew = Path.Combine(root, "profilwechsel", "Anwender-neu");
            foreach (var a in new[] { userProfileOld, userProfileNew })
            {
                Directory.CreateDirectory(a);
                File.WriteAllText(Path.Combine(a, "NTUSER.DAT"), "eigene Registry");
            }
            Robo(backupNew, userProfileOld, new[] { "/E", "/ZB", "/COPYALL", "/R:1", "/W:1", "/MT:32" });
            Robo(backupNew, userProfileNew, ProfileExcludes.RestoreSwitches());

            static (bool Protected, int Own) Rights(string file)
            {
                var s = new FileInfo(file).GetAccessControl();
                return (s.AreAccessRulesProtected,
                        s.GetAccessRules(true, false, typeof(System.Security.Principal.SecurityIdentifier)).Count);
            }
            var rOld = Rights(Path.Combine(userProfileOld, @"Documents\Normal\a.txt"));
            var rNew = Rights(Path.Combine(userProfileNew, @"Documents\Normal\a.txt"));
            Console.WriteLine($"         old (/COPYALL): inheritance off = {rOld.Protected}, own rules = {rOld.Own}");
            Console.WriteLine($"         new (/COPY:DAT): inheritance off = {rNew.Protected}, own rules = {rNew.Own}");
            Check("new switches: the file inherits the rights of the target profile (no foreign rights)",
                !rNew.Protected && rNew.Own == 0, $"protected={rNew.Protected}, own={rNew.Own}");
            Check("new switches: content arrives",
                File.ReadAllText(Path.Combine(userProfileNew, @"Documents\Angepasst\brief.docx")) == "b");
            Check("new switches: the target user's registry stays untouched",
                File.ReadAllText(Path.Combine(userProfileNew, "NTUSER.DAT")) == "eigene Registry");
            Console.WriteLine($"         (old: NTUSER.DAT afterwards \"{File.ReadAllText(Path.Combine(userProfileOld, "NTUSER.DAT"))}\")");
        }

        // The services that had no tests of their own at first.
        LocalizerCheck();
        SystemHelpersCheck(root);
        CancellationAndPerformanceCheck();
        ProcessesCheck(root);
        UpdateOverHttpCheck(root);
        WingetInstallerCheck(root);
        WingetServiceCheck(root);
        BackupServiceCheck(root);
        DriveFoldersCheck(root);
        BackupCompatibilityCheck(root);
        MozillaCheck(root);
        MozillaMaintenanceCheck(root);
        if (OperatingSystem.IsWindows()) FirefoxRealCheck(root);
        NewTargetCheck();
        TaskbandNamesCheck();
        AppIdsCheck();
        if (OperatingSystem.IsWindows()) ShortcutsRealCheck(root);
        BackupServiceOnRealDesktop(root);

        // Last: restart Explorer - as when restoring the taskbar. Runs as the last
        // test, because the desktop is briefly gone afterwards.
        if (OperatingSystem.IsWindows())
        {
            Console.WriteLine("\n== Taskbar for real: read pinned icons, restart Explorer ==");
            var realBand = new List<string>();
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Taskbar.TaskbandKey))
                foreach (var name in k?.GetValueNames() ?? Array.Empty<string>())
                    if (DesignRegistry.Read(Microsoft.Win32.Registry.CurrentUser, Taskbar.TaskbandKey, name) is { } v)
                        realBand.Add($"{name} ({v.Kind})");
            var realPins = Taskbar.Shortcuts(Taskbar.PinFolder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
            Console.WriteLine($"         Taskband: {(realBand.Count == 0 ? "empty" : string.Join(", ", realBand))}");
            Console.WriteLine($"         pinned: {(realPins.Count == 0 ? "nothing" : Taskbar.Names(realPins))}");

            if (!ExplorerRestart.TaskbarPresent())
            {
                Console.WriteLine("         (no taskbar on this runner - restart check skipped)");
            }
            else
            {
                var clockRestart = System.Diagnostics.Stopwatch.StartNew();
                var (restartOk, byItself) = ExplorerRestart.Restart(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
                Console.WriteLine($"         restart: {(restartOk ? "taskbar back" : "taskbar NOT back")}, "
                                  + $"{(byItself ? "by Windows itself" : "started by the tool")}, {clockRestart.Elapsed.TotalSeconds:F1} s");
                Check("real: after the restart the taskbar is back", restartOk);
            }
        }

        IconsOnRealDesktop(root);

        // Wallpaper: set it like the tool does, restart Explorer, check on screen.
        // At the very end, since the desktop changes several times.
        if (OperatingSystem.IsWindows()) WallpaperRealCheck(root);

        Console.WriteLine($"\nResult: {_passed} passed, {_failed} failed.");
        try { Directory.Delete(root, true); } catch { }
        return _failed == 0 ? 0 : 1;
    }

    private static string German(string de, string en) => de;

    /// <summary>
    /// Real wallpaper: set it like the tool does, restart Explorer and check on
    /// screen. Plus the sequence from a user's log (design values, solid color,
    /// Explorer restart for the taskbar) and, for comparison, the Settings
    /// app's interface (IDesktopWallpaper).
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void WallpaperRealCheck(string root)
    {
        Console.WriteLine("\n== Wallpaper for real: set it, restart Explorer, check the screen ==");
        WallpaperReal.WindowsVersion();
        if (!ExplorerRestart.TaskbarPresent())
        {
            Console.WriteLine("         (no taskbar on this runner - skipped)");
            return;
        }
        var wpUser = DesktopScreenshot.GetInteractiveUser();
        using var wpHku = wpUser?.Sid is { } wpSid ? Microsoft.Win32.Registry.Users.OpenSubKey(wpSid, true) : null;
        var wpRoot = wpHku ?? Microsoft.Win32.Registry.CurrentUser;
        bool wpOwnUser = UserWallpaper.IsProcessUser(wpUser?.Sid);
        var wpBefore = UserWallpaper.Read(wpRoot);
        Console.WriteLine($"         hive: {(wpHku is null ? "HKCU" : @"HKU\" + wpUser!.Sid)}, tool runs as this user: {wpOwnUser}");
        Console.WriteLine($"         before: image={wpBefore.Image ?? "-"}, color={wpBefore.Color}, type={wpBefore.BackgroundType?.ToString() ?? "-"}, "
                          + $"style={wpBefore.Style ?? "-"}, virtual desktops with an image of their own: {wpBefore.DesktopImages.Count}");

        var wpFolder = Path.Combine(root, "hintergrund-echt");
        Directory.CreateDirectory(wpFolder);
        var red = ((byte)200, (byte)30, (byte)30);
        var green = ((byte)30, (byte)170, (byte)60);
        var purple = ((byte)107, (byte)105, (byte)214);
        var turquoise = ((byte)0, (byte)150, (byte)160);
        string redImage = Path.Combine(wpFolder, "rot.png"), greenImage = Path.Combine(wpFolder, "gruen.png");
        WallpaperReal.SolidColorPng(redImage, red);
        WallpaperReal.SolidColorPng(greenImage, green);
        var stretch = new WallpaperSetting { Style = "2", Tile = "0" };
        void Restart(string purpose)
        {
            var (ok, _) = ExplorerRestart.Restart(TimeSpan.FromSeconds(25)).GetAwaiter().GetResult();
            Console.WriteLine($"         Explorer restarted ({purpose}): {(ok ? "ok" : "taskbar NOT back")}");
        }

        WallpaperReal.State("initial state", wpRoot, wpUser?.ProfilePath);
        WallpaperReal.LargeWindows("initial state");
        Console.WriteLine($"         [starting state] mostly: {WallpaperReal.MostCommon()}");
        var wpGone = DesktopScreenshot.HideWindows();
        System.Threading.Thread.Sleep(1000);
        WallpaperReal.LargeWindows("Fenster beiseite");
        try
        {
            // 1. An image - as the tool sets it.
            var r1 = UserWallpaper.SetImage(wpRoot, wpOwnUser, redImage, stretch);
            Console.WriteLine($"         image: registered {r1.Registered}, displayed {r1.Displayed}, virtual desktops {r1.VirtualDesktops}");
            Check("real: image registered for the signed-in user", r1.Registered);
            Check("real: Windows shows the image right away", r1.Displayed);
            var a1 = WallpaperReal.IsVisible(red);
            Check("real: the image is on the screen", a1 > 0.5, $"{a1:P0} red");
            Restart("image");
            var a2 = WallpaperReal.IsVisible(red);
            Check("real: after the Explorer restart the image is still there", a2 > 0.5, $"{a2:P0} red");

            // 2. Only in the registry - that is what the signed-in user has when the
            //    tool runs under ANOTHER account. An Explorer restart does not reload
            //    the wallpaper (it belongs to the session) - so the restart for the
            //    taskbar cannot lose it. Only sign-in reads the registry.
            UserWallpaper.WriteImage(wpRoot, greenImage, stretch);
            Restart("only registered");
            System.Threading.Thread.Sleep(3000);
            var a3 = WallpaperReal.Share(red);
            Check("real: an Explorer restart leaves the session's wallpaper in place", a3 > 0.5,
                $"{a3:P0} red, {WallpaperReal.Share(green):P0} green");

            // For information: what sign-in would do (UpdatePerUserSystemParameters
            // reads the registry as at sign-in) - first with the old cache, then with
            // it discarded as for another account.
            WallpaperReal.AsAtSignIn();
            Console.WriteLine($"         as at sign-in, old cache: {WallpaperReal.Share(green):P0} green (registry), {WallpaperReal.Share(red):P0} red (old)");
            UserWallpaper.DiscardCache(wpRoot, wpUser?.ProfilePath);
            WallpaperReal.AsAtSignIn();
            Console.WriteLine($"         as at sign-in, cache discarded: {WallpaperReal.Share(green):P0} green (registry), {WallpaperReal.Share(red):P0} red (old)");

            // 3. Solid color.
            var r4 = UserWallpaper.SetColor(wpRoot, wpOwnUser, purple);
            Console.WriteLine($"         solid color: registered {r4.Registered}, displayed {r4.Displayed}");
            Check("real: solid color registered", r4.Registered);
            var a4 = WallpaperReal.IsVisible(purple);
            Check("real: the solid color is on the screen", a4 > 0.5, $"{a4:P0} purple");
            Console.WriteLine($"         theme file: {r4.Theme?.FilePath ?? "-"}, changed {r4.Theme?.Changed}, {r4.Theme?.Reason ?? "ok"}");
            if (r4.Theme is { FilePath: { } themeFilePath } && File.Exists(themeFilePath)
                && themeFilePath.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase))
            {
                var themeText = ThemeFile.ReadFile(themeFilePath).Content;
                Check("real: the solid color is in the theme file too (Custom.theme)",
                    ThemeFile.Read(themeText, ThemeFile.ColorsSection, "Background") == "107 105 214");
            }
            else
            {
                Check("real: a Windows theme outside the profile stays untouched", r4.Theme is { Changed: false });
            }
            var statePurple = UserWallpaper.Read(wpRoot);
            var k1 = UserWallpaper.Verify(statePurple, German);
            Check("real: the check confirms the solid color that was set", k1 is null, k1);
            var desktopScreenshot = DesktopScreenshot.CaptureDesktopWindow();
            Console.WriteLine($"         desktop window (PrintWindow): {(desktopScreenshot is null ? "cannot be captured" : $"{DesktopScreenshot.ColorShare(desktopScreenshot, purple):P0} purple, mostly {DesktopScreenshot.MostCommonColor(desktopScreenshot)}")}");

            // Verify notices when the desktop shows something else, and Retry fixes it.
            UserWallpaper.SetColor(wpRoot, wpOwnUser, turquoise, wpUser?.ProfilePath);
            WallpaperReal.IsVisible(turquoise);
            var k2 = UserWallpaper.Verify(statePurple, German);
            Console.WriteLine($"         check with a wrong color: {k2 ?? "(nothing noticed)"}");
            Check("real: the check notices a different color", k2 is not null);
            Check("real: the difference in the registry is named",
                UserWallpaper.Difference(statePurple, UserWallpaper.Read(wpRoot), German)?.Contains("Farbe") == true);
            UserWallpaper.Retry(wpRoot, wpOwnUser, statePurple, wpUser?.ProfilePath);
            WallpaperReal.IsVisible(purple);
            var k3 = UserWallpaper.Verify(statePurple, German);
            Check("real: set again - the check is satisfied again", k3 is null, k3);
            var influences = string.Join("; ", UserWallpaper.Influences(wpRoot, true, German));
            Console.WriteLine($"         influences: {(influences.Length > 0 ? influences : "none")}");
            Restart("solid color");
            var a5 = WallpaperReal.IsVisible(purple);
            Check("real: after the Explorer restart the solid color is still there", a5 > 0.5, $"{a5:P0} purple");

            // 4. Only the registered color: the Explorer restart keeps the session's color.
            UserWallpaper.WriteColor(wpRoot, turquoise);
            Restart("color only registered");
            System.Threading.Thread.Sleep(3000);
            var a6 = WallpaperReal.Share(purple);
            Check("real: the session's solid color stays in place on an Explorer restart too", a6 > 0.5,
                $"{a6:P0} purple, {WallpaperReal.Share(turquoise):P0} turquoise");
            WallpaperReal.AsAtSignIn();
            Console.WriteLine($"         as at sign-in: {WallpaperReal.Share(turquoise):P0} turquoise (registry), {WallpaperReal.Share(purple):P0} purple (session)");

            // 5. Sequence as at the user's (log of 2026-11-22): first the design values
            //    (the user's 33), then the solid color #6B69D6, then the Explorer
            //    restart for the taskbar. Starting point: an image.
            Console.WriteLine("   -- sequence as for the user: design values, solid color, Explorer restart --");
            UserWallpaper.SetImage(wpRoot, wpOwnUser, redImage, stretch, wpUser?.ProfilePath);
            WallpaperReal.IsVisible(red);
            var designApply = DesignRegistry.Apply(wpRoot, WallpaperReal.UserTheme(), wpOwnUser);
            Console.WriteLine($"         design values: {designApply.Applied.Count} set, {designApply.MissingFile.Count} without a file, {designApply.NotWritable.Count} not writable");
            var r5 = UserWallpaper.SetColor(wpRoot, wpOwnUser, purple, wpUser?.ProfilePath);
            Console.WriteLine($"         solid color (tool): registered {r5.Registered}, displayed {r5.Displayed}");
            WallpaperReal.ShareOverTime("solid color (tool)", purple, 1, 3, 6);
            Restart("as on the user's PC");
            var v5 = WallpaperReal.ShareOverTime("after the Explorer restart", purple, 1, 4, 8);
            WallpaperReal.State("afterwards", wpRoot, wpUser?.ProfilePath);
            Check("real: solid color still there after design values and Explorer restart (the user's sequence)", v5 > 0.5, $"{v5:P0} purple");

            // 5b. Like 5, but every virtual desktop keeps an EMPTY wallpaper entry
            //     instead of none.
            Console.WriteLine("   -- like 5, virtual desktops with an empty Wallpaper entry --");
            UserWallpaper.SetImage(wpRoot, wpOwnUser, redImage, stretch, wpUser?.ProfilePath);
            WallpaperReal.IsVisible(red);
            UserWallpaper.SetColor(wpRoot, wpOwnUser, purple, wpUser?.ProfilePath);
            using (var vd = wpRoot.OpenSubKey(UserWallpaper.VirtualDesktopsKey, true))
                foreach (var n in vd?.GetSubKeyNames() ?? Array.Empty<string>())
                    using (var d = vd!.OpenSubKey(n, true)) d?.SetValue("Wallpaper", "");
            WallpaperReal.ShareOverTime("solid color, empty entry", purple, 1, 3);
            Restart("empty entry");
            WallpaperReal.ShareOverTime("empty entry, after the Explorer restart", purple, 1, 4, 8);
            WallpaperReal.State("afterwards", wpRoot, wpUser?.ProfilePath);
            using (var vd = wpRoot.OpenSubKey(UserWallpaper.VirtualDesktopsKey, true))
                foreach (var n in vd?.GetSubKeyNames() ?? Array.Empty<string>())
                    using (var d = vd!.OpenSubKey(n, true)) d?.DeleteValue("Wallpaper", false);

            // 5c. Like the tool: Windows applies a theme (scheduled task,
            //     explorer.exe), then the solid color or the image directly. For a
            //     color, an image stays in the theme - Windows 11 read an empty one
            //     as Spotlight.
            var currentTheme = UserWallpaper.ThemeFilePath(wpRoot, wpUser?.ProfilePath);
            Console.WriteLine($"   -- Windows applies the theme (current: {currentTheme ?? "-"}) --");
            if (currentTheme is not null && File.Exists(currentTheme) && wpUser?.ProfilePath is { } profileWd)
            {
                var themesWd = Path.Combine(profileWd, @"AppData\Local\Microsoft\Windows\Themes");
                var fileWd = "";
                bool IsCurrent(string d) => string.Equals(UserWallpaper.ThemeFilePath(wpRoot, profileWd), d, StringComparison.OrdinalIgnoreCase);
                bool Apply(string content, int kind, Func<bool> present)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    UserWallpaper.WriteStyle(wpRoot, kind);
                    var r = WindowsDesign.ApplyAndWait(themesWd, content, wpUser.Name, d => IsCurrent(d) && present(), IsCurrent,
                        TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
                    fileWd = r.FilePath;
                    Console.WriteLine($"         applied: {r.Started} {r.Error}, taken over: {r.Applied} after {clock.Elapsed.TotalSeconds:F1} s ({Path.GetFileName(r.FilePath)})");
                    return r.Applied;
                }

                var greenColor = ((byte)16, (byte)124, (byte)16);
                var templateWd = ThemeFile.ReadFile(currentTheme).Content;
                var themeColor = ThemeFile.ForRestore(templateWd, "DaSi-Pruefung", greenColor, null, null, WallpaperReal.UserTheme());
                Check("real: Windows applies the theme with the solid color (color in the registry)",
                    Apply(themeColor, 1, () => Wallpaper.ReadColor(UserWallpaper.Read(wpRoot).Color) == greenColor));
                var rWd = UserWallpaper.SetColor(wpRoot, wpOwnUser, greenColor, wpUser.ProfilePath);
                Console.WriteLine($"         then the solid color directly: registered {rWd.Registered}, Explorer {(rWd.ExplorerError ?? "ok")}");
                WallpaperReal.State("design + color", wpRoot, wpUser.ProfilePath);
                var v1Wd = WallpaperReal.ShareOverTime("design + color", greenColor, 1, 3);
                Check("real: theme + color - the desktop shows the color (no Spotlight)", v1Wd > 0.5, $"{v1Wd:P0}");
                Check("real: theme + color - Spotlight stays off", !UserWallpaper.Influences(wpRoot, true, German).Any(e => e.Contains("Blickpunkt")));
                Check("real: theme + color - the theme is now the current one",
                    string.Equals(UserWallpaper.ThemeFilePath(wpRoot, wpUser.ProfilePath), fileWd, StringComparison.OrdinalIgnoreCase));
                Restart("design + color");
                var v2Wd = WallpaperReal.ShareOverTime("design + color, after the Explorer restart", greenColor, 1, 4);
                Check("real: theme + color - still there after the Explorer restart", v2Wd > 0.5, $"{v2Wd:P0}");

                var themeImage = ThemeFile.ForRestore(ThemeFile.ReadFile(fileWd).Content, "DaSi-Pruefung", null, redImage, stretch, Array.Empty<DesignEntry>());
                var firstFile = fileWd;
                Check("real: Windows applies the theme with the image (it is the current one)", Apply(themeImage, 0, () => true));
                Check("real: second apply under a new name, the earlier DaSi theme is gone",
                    fileWd != firstFile && File.Exists(fileWd) && !File.Exists(firstFile));
                UserWallpaper.SetImage(wpRoot, wpOwnUser, redImage, stretch, wpUser.ProfilePath);
                var v3Wd = WallpaperReal.ShareOverTime("design + image", red, 1, 3);
                Check("real: theme + image - the desktop shows the image", v3Wd > 0.5, $"{v3Wd:P0}");
                Restart("design + image");
                var v4Wd = WallpaperReal.ShareOverTime("design + image, after the Explorer restart", red, 1, 4);
                Check("real: theme + image - still there after the Explorer restart", v4Wd > 0.5, $"{v4Wd:P0}");
            }
            else
            {
                Console.WriteLine("         (no theme file - skipped)");
            }

            // 6./7. The same through IDesktopWallpaper - the Settings app's interface.
            Console.WriteLine($"   -- IDesktopWallpaper: {UserWallpaper.ExplorerApi.Snapshot() ?? "not reachable"} --");
            foreach (var turnOff in new[] { false, true })
            {
                var what = turnOff ? "color + Enable(false)" : "color + SetWallpaper(\"\")";
                UserWallpaper.SetImage(wpRoot, wpOwnUser, redImage, stretch, wpUser?.ProfilePath);
                WallpaperReal.IsVisible(red);
                try
                {
                    UserWallpaper.WriteColor(wpRoot, turquoise);
                    UserWallpaper.ExplorerApi.SetColor(turquoise, turnOff);
                    WallpaperReal.ShareOverTime($"IDesktopWallpaper {what}", turquoise, 1, 3);
                    Restart(what);
                    WallpaperReal.ShareOverTime($"IDesktopWallpaper {what}, after the Explorer restart", turquoise, 1, 4, 8);
                    WallpaperReal.State("afterwards", wpRoot, wpUser?.ProfilePath);
                }
                catch (Exception ex) { Console.WriteLine($"         IDesktopWallpaper {what}: {ex.GetType().Name}: {ex.Message}"); }
                finally
                {
                    if (turnOff) try { UserWallpaper.ExplorerApi.Enable(); } catch { }
                }
            }
            try
            {
                UserWallpaper.ExplorerApi.SetImage(greenImage, stretch);
                WallpaperReal.ShareOverTime("IDesktopWallpaper image", green, 1, 3);
                Restart("IDesktopWallpaper image");
                WallpaperReal.ShareOverTime("IDesktopWallpaper image, after the Explorer restart", green, 1, 4, 8);
                WallpaperReal.State("afterwards", wpRoot, wpUser?.ProfilePath);
            }
            catch (Exception ex) { Console.WriteLine($"         IDesktopWallpaper image: {ex.GetType().Name}: {ex.Message}"); }
        }
        finally
        {
            try
            {
                if (wpBefore.Image is { } oldImage && File.Exists(oldImage))
                    UserWallpaper.SetImage(wpRoot, wpOwnUser, oldImage,
                        new WallpaperSetting { Style = wpBefore.Style, Tile = wpBefore.Tile });
                else if (Wallpaper.ReadColor(wpBefore.Color) is { } oldColor)
                    UserWallpaper.SetColor(wpRoot, wpOwnUser, oldColor);
            }
            catch { /* runner */ }
            DesktopScreenshot.RestoreWindows(wpGone);
        }
    }
}

/// <summary>A desktop without Explorer - for testing the flow.</summary>
internal sealed class TestDesktop : IDesktopView
{
    private readonly int _b, _h;
    private readonly List<DesktopIcon> _icons;
    private int _calls;
    public (int AfterCall, DesktopIcon Icon)? AddedLater;
    public readonly List<string> Log = new();

    public TestDesktop(int b, int h, bool autoArrange, bool grid, params DesktopIcon[] icons)
    {
        _b = b; _h = h; _icons = icons.ToList();
        _auto = autoArrange; _grid = grid;
    }

    private bool _auto, _grid;
    public (int Width, int Height) Size() => (_b, _h);
    public bool AutoArrange { get => _auto; set { _auto = value; Log.Add($"anordnen={value}"); } }
    public bool SnapToGrid { get => _grid; set { _grid = value; Log.Add($"raster={value}"); } }

    public IReadOnlyList<DesktopIcon> Icons()
    {
        _calls++;
        if (AddedLater is { } d && _calls > d.AfterCall && !_icons.Contains(d.Icon)) _icons.Add(d.Icon);
        return _icons.ToList();
    }

    public void Refresh() => Log.Add("aktualisieren");

    public void Add(DesktopIcon icon) => _icons.Add(icon);

    public void Set(int index, int x, int y)
    {
        Log.Add($"setzen {_icons[index].Name}");
        _icons[index] = _icons[index] with { X = x, Y = y };
    }

    public (int, int) PositionOf(string name) => _icons.First(s => s.Name == name) is var s ? (s.X, s.Y) : (-1, -1);

    public void Dispose() { }
}

/// <summary>For the real wallpaper test: single-color images and what is visible on screen.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class WallpaperReal
{
    public static void SolidColorPng(string path, (byte R, byte G, byte B) f)
    {
        const int n = 64;
        var px = new byte[n * n * 4];
        for (int i = 0; i < n * n; i++)
        {
            px[i * 4] = f.B; px[i * 4 + 1] = f.G; px[i * 4 + 2] = f.R; px[i * 4 + 3] = 255;
        }
        using var s = File.Create(path);
        PngWriter.WriteBgra(s, n, n, px);
    }

    /// <summary>
    /// Which share has (roughly) this color - on screen or in the desktop
    /// window itself, whichever shows more of it. The desktop window counts as
    /// well because on some runners a window that cannot be moved aside covers
    /// the desktop.
    /// </summary>
    public static double Share((byte R, byte G, byte B) f)
    {
        double screen = ShareIn(DesktopScreenshot.CaptureVirtualScreen().Bgra, f);
        var d = DesktopWindow();
        return d is null ? screen : Math.Max(screen, ShareIn(d, f));
    }

    private static double ShareIn(byte[] b, (byte R, byte G, byte B) f)
    {
        int pixel = b.Length / 4, step = Math.Max(1, pixel / 20000), matches = 0, overall = 0;
        for (int i = 0; i < pixel; i += step)
        {
            int o = i * 4;
            overall++;
            if (Math.Abs(b[o] - f.B) <= 24 && Math.Abs(b[o + 1] - f.G) <= 24 && Math.Abs(b[o + 2] - f.R) <= 24) matches++;
        }
        return overall == 0 ? 0 : (double)matches / overall;
    }

    /// <summary>
    /// Re-reads the user settings from the registry, as at sign-in. Not always
    /// effective on newer Windows versions - so for information only.
    /// </summary>
    public static void AsAtSignIn()
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "rundll32.exe", "user32.dll,UpdatePerUserSystemParameters 1, True") { UseShellExecute = false });
            p?.WaitForExit(15000);
        }
        catch (Exception ex) { Console.WriteLine($"         (UpdatePerUserSystemParameters: {ex.Message})"); }
        System.Threading.Thread.Sleep(4000);
    }

    /// <summary>
    /// The desktop window (Progman, with the wallpaper) via PrintWindow - even
    /// when other windows lie on top. null if that does not work or it stays
    /// empty.
    /// </summary>
    public static byte[]? DesktopWindow()
    {
        var h = FindWindowW("Progman", null);
        if (h == IntPtr.Zero || !GetWindowRect(h, out var r)) return null;
        int w = r.Right - r.Left, height = r.Bottom - r.Top;
        if (w <= 0 || height <= 0) return null;
        var screen = GetDC(IntPtr.Zero);
        var dc = CreateCompatibleDC(screen);
        var info = new BITMAPINFO { biSize = 40, biWidth = w, biHeight = -height, biPlanes = 1, biBitCount = 32 };
        var bmp = CreateDIBSection(dc, ref info, 0, out var bits, IntPtr.Zero, 0);
        var old = SelectObject(dc, bmp);
        try
        {
            if (bmp == IntPtr.Zero || !PrintWindow(h, dc, 2 /* PW_RENDERFULLCONTENT */)) return null;
            var px = new byte[(long)w * height * 4];
            Marshal.Copy(bits, px, 0, px.Length);
            return DesktopScreenshot.IsBlank(px) ? null : px;
        }
        finally
        {
            SelectObject(dc, old);
            if (bmp != IntPtr.Zero) DeleteObject(bmp);
            DeleteDC(dc);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    /// <summary>Visible windows that cover at least half of the primary screen - for the log.</summary>
    public static void LargeWindows(string when)
    {
        int sw = GetSystemMetrics(0), sh = GetSystemMetrics(1);
        var list = new List<string>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || !GetWindowRect(h, out var r)) return true;
            long surface = (long)Math.Max(0, Math.Min(r.Right, sw) - Math.Max(r.Left, 0)) * Math.Max(0, Math.Min(r.Bottom, sh) - Math.Max(r.Top, 0));
            if (surface * 2 < (long)sw * sh) return true;
            var k = new System.Text.StringBuilder(256); GetClassNameW(h, k, 256);
            var n = new System.Text.StringBuilder(256); GetWindowTextW(h, n, 256);
            DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int hidden, 4);
            list.Add($"{k} \"{n}\"{(hidden != 0 ? " (verborgen)" : "")}");
            return true;
        }, IntPtr.Zero);
        Console.WriteLine($"         [{when}] large windows ({sw} x {sh}): {(list.Count == 0 ? "none" : string.Join(" | ", list))}");
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public uint biSize; public int biWidth; public int biHeight; public ushort biPlanes; public ushort biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant, bmiColors;
    }
    private delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowW(string? cls, string? title);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr hdc);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr h, System.Text.StringBuilder s, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr h, System.Text.StringBuilder s, int max);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int size);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr o);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);

    /// <summary>Which Windows version - for the log.</summary>
    public static void WindowsVersion()
    {
        string name = "?", installedVersion = "?", build = "?";
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            name = k?.GetValue("ProductName") as string ?? "?";
            installedVersion = k?.GetValue("DisplayVersion") as string ?? "?";
            build = $"{k?.GetValue("CurrentBuild")}.{k?.GetValue("UBR")}";
        }
        catch { }
        Console.WriteLine($"         Windows: {name} {installedVersion}, Build {build}, {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}");
    }

    /// <summary>The design values from a user's backup (Windows 11, dark, accent color #0078D4).</summary>
    public static List<DesignEntry> UserTheme() => new()
    {
            new() { Group = @"Farben", Key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", Name = @"SystemUsesLightTheme", Kind = @"DWord", Value = @"0" },
            new() { Group = @"Farben", Key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", Name = @"AppsUseLightTheme", Kind = @"DWord", Value = @"0" },
            new() { Group = @"Farben", Key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", Name = @"EnableTransparency", Kind = @"DWord", Value = @"1" },
            new() { Group = @"Farben", Key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", Name = @"ColorPrevalence", Kind = @"DWord", Value = @"0" },
            new() { Group = @"Akzentfarbe", Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", Name = @"AccentPalette", Kind = @"Binary", Value = @"mev/AEzC/wAAkfgAAHjUAABnwAAAPpIAABpoAPdjDAA=" },
            new() { Group = @"Akzentfarbe", Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", Name = @"AccentColorMenu", Kind = @"DWord", Value = @"-2852864" },
            new() { Group = @"Akzentfarbe", Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", Name = @"StartColorMenu", Kind = @"DWord", Value = @"-4167936" },
            new() { Group = @"Akzentfarbe", Key = @"Software\Microsoft\Windows\DWM", Name = @"AccentColor", Kind = @"DWord", Value = @"-2852864" },
            new() { Group = @"Akzentfarbe", Key = @"Software\Microsoft\Windows\DWM", Name = @"ColorizationColor", Kind = @"DWord", Value = @"-1006602028" },
            new() { Group = @"Akzentfarbe", Key = @"Software\Microsoft\Windows\DWM", Name = @"ColorizationAfterglow", Kind = @"DWord", Value = @"-1006602028" },
            new() { Group = @"Akzentfarbe", Key = @"Software\Microsoft\Windows\DWM", Name = @"ColorPrevalence", Kind = @"DWord", Value = @"0" },
            new() { Group = @"Mauszeiger", Key = @"Control Panel\Cursors", Name = @"", Kind = @"String", Value = @"Windows-Voreinstellung" },
            new() { Group = @"Mauszeiger", Key = @"Control Panel\Cursors", Name = @"Scheme Source", Kind = @"DWord", Value = @"2" },
            new() { Group = @"Mauszeiger", Key = @"Control Panel\Cursors", Name = @"CursorBaseSize", Kind = @"DWord", Value = @"32" },
            new() { Group = @"Mauszeiger", Key = @"Control Panel\Cursors", Name = @"Arrow", Kind = @"String", Value = @"C:\WINDOWS\cursors\aero_arrow.cur" },
            new() { Group = @"Mauszeiger", Key = @"Control Panel\Cursors", Name = @"Help", Kind = @"String", Value = @"C:\WINDOWS\cursors\aero_helpsel.cur" },
            new() { Group = @"Mauszeiger", Key = @"Control Panel\Cursors", Name = @"AppStarting", Kind = @"String", Value = @"C:\WINDOWS\cursors\aero_working.ani" },
            new() { Group = @"Mauszeiger", Key = @"Control Panel\Cursors", Name = @"Wait", Kind = @"String", Value = @"C:\WINDOWS\cursors\aero_busy.ani" },
            new() { Group = @"Mauszeiger", Key = @"Control Panel\Cursors", Name = @"Crosshair", Kind = @"String", Value = @"" },
            new() { Group = @"Mauszeiger", Key = @"Control Panel\Cursors", Name = @"IBeam", Kind = @"String", Value = @"" },
            new() { Group = @"Mauszeiger", Key = @"Control Panel\Cursors", Name = @"NWPen", Kind = @"String", Value = @"C:\WINDOWS\cursors\aero_pen.cur" },
            new() { Group = @"Mauszeiger", Key = @"Control Panel\Cursors", Name = @"No", Kind = @"String", Value = @"C:\WINDOWS\cursors\aero_unavail.cur" },
            new() { Group = @"Mauszeiger", Key = @"Control Panel\Cursors", Name = @"SizeNS", Kind = @"String", Value = @"C:\WINDOWS\cursors\aero_ns.cur" },
            new() { Group = @"Mauszeiger", Key = @"Control Panel\Cursors", Name = @"SizeWE", Kind = @"String", Value = @"C:\WINDOWS\cursors\aero_ew.cur" },
            new() { Group = @"Mauszeiger", Key = @"Control Panel\Cursors", Name = @"SizeNWSE", Kind = @"String", Value = @"C:\WINDOWS\cursors\aero_nwse.cur" },
            new() { Group = @"Mauszeiger", Key = @"Control Panel\Cursors", Name = @"SizeNESW", Kind = @"String", Value = @"C:\WINDOWS\cursors\aero_nesw.cur" },
            new() { Group = @"Mauszeiger", Key = @"Control Panel\Cursors", Name = @"SizeAll", Kind = @"String", Value = @"C:\WINDOWS\cursors\aero_move.cur" },
            new() { Group = @"Mauszeiger", Key = @"Control Panel\Cursors", Name = @"UpArrow", Kind = @"String", Value = @"C:\WINDOWS\cursors\aero_up.cur" },
            new() { Group = @"Mauszeiger", Key = @"Control Panel\Cursors", Name = @"Hand", Kind = @"String", Value = @"C:\WINDOWS\cursors\aero_link.cur" },
            new() { Group = @"Taskleiste", Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", Name = @"ShowTaskViewButton", Kind = @"DWord", Value = @"0" },
            new() { Group = @"Taskleiste", Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", Name = @"TaskbarSmallIcons", Kind = @"DWord", Value = @"0" },
            new() { Group = @"Taskleiste", Key = @"Software\Microsoft\Windows\CurrentVersion\Search", Name = @"SearchboxTaskbarMode", Kind = @"DWord", Value = @"0" },
            new() { Group = @"Start", Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", Name = @"Start_IrisRecommendations", Kind = @"DWord", Value = @"0" },
    };

    /// <summary>The most common colors on screen and in the desktop window.</summary>
    public static string MostCommon()
    {
        var d = DesktopWindow();
        return $"Bildschirm {MostCommonIn(DesktopScreenshot.CaptureVirtualScreen().Bgra)}; Desktop-Fenster {(d is null ? "-" : MostCommonIn(d))}";
    }

    /// <summary>The two most common colors, e.g. "#6B69D6 83 %, #000000 9 %".</summary>
    private static string MostCommonIn(byte[] b)
    {
        int pixel = b.Length / 4, step = Math.Max(1, pixel / 20000), overall = 0;
        var counter = new Dictionary<int, int>();
        for (int i = 0; i < pixel; i += step)
        {
            int o = i * 4;
            int k = ((b[o + 2] >> 4) << 8) | ((b[o + 1] >> 4) << 4) | (b[o] >> 4);
            counter[k] = counter.GetValueOrDefault(k) + 1;
            overall++;
        }
        return string.Join(", ", counter.OrderByDescending(x => x.Value).Take(2).Select(x =>
            $"#{((x.Key >> 8) & 0xF) * 17:X2}{((x.Key >> 4) & 0xF) * 17:X2}{(x.Key & 0xF) * 17:X2} {(double)x.Value / Math.Max(1, overall):P0}"));
    }

    /// <summary>Share of the color after 1, 3 ... seconds - with the most common colors. Returns the last share.</summary>
    public static double ShareOverTime(string what, (byte R, byte G, byte B) f, params int[] seconds)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double a = 0;
        foreach (var s in seconds)
        {
            var waitTime = TimeSpan.FromSeconds(s) - clock.Elapsed;
            if (waitTime > TimeSpan.Zero) System.Threading.Thread.Sleep(waitTime);
            a = Share(f);
            Console.WriteLine($"         {what}, after {s} s: {a:P0} expected color - mostly {MostCommon()}");
        }
        return a;
    }

    /// <summary>What Windows says about the wallpaper: registry, session, cache, Spotlight, theme file, IDesktopWallpaper.</summary>
    public static void State(string when, Microsoft.Win32.RegistryKey root, string? profile)
    {
        var s = UserWallpaper.Read(root);
        var c = ColorReal.GetSysColor(1);
        Console.WriteLine($"         [{when}] registry: image={s.Image ?? "-"}, color={s.Color}, type={s.BackgroundType?.ToString() ?? "-"}, style={s.Style ?? "-"}; "
                          + $"session color #{c & 0xFF:X2}{(c >> 8) & 0xFF:X2}{(c >> 16) & 0xFF:X2}");
        try
        {
            var z = Wallpaper.Cache(profile);
            var fi = z is null ? null : new FileInfo(z);
            using var d = root.OpenSubKey(UserWallpaper.DesktopKey);
            Console.WriteLine($"         [{when}] TranscodedWallpaper: {(fi is { Exists: true } ? $"{fi.Length} bytes, {fi.LastWriteTime:HH:mm:ss}" : "missing")}, "
                              + $"TranscodedImageCache: {(d?.GetValue("TranscodedImageCache") is byte[] tc ? $"{tc.Length} bytes" : "missing")}");
        }
        catch (Exception ex) { Console.WriteLine($"         [{when}] cache: {ex.Message}"); }
        try
        {
            using var sp = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\DesktopSpotlight\Settings");
            using var th = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes");
            var design = th?.GetValue("CurrentTheme") as string;
            string excerpt = "-";
            if (design is not null && File.Exists(Environment.ExpandEnvironmentVariables(design)))
                excerpt = string.Join(" | ", File.ReadAllLines(Environment.ExpandEnvironmentVariables(design))
                    .Where(z => z.StartsWith("Wallpaper=", StringComparison.OrdinalIgnoreCase)
                             || z.StartsWith("Background=", StringComparison.OrdinalIgnoreCase)
                             || z.StartsWith("MultimonBackgrounds", StringComparison.OrdinalIgnoreCase)));
            Console.WriteLine($"         [{when}] Spotlight EnabledState={sp?.GetValue("EnabledState")?.ToString() ?? "-"}; theme file {design ?? "-"}: {excerpt}");
        }
        catch (Exception ex) { Console.WriteLine($"         [{when}] Spotlight/theme: {ex.Message}"); }
        Console.WriteLine($"         [{when}] IDesktopWallpaper: {UserWallpaper.ExplorerApi.Snapshot() ?? "not reachable"}");
        try
        {
            using var vd = root.OpenSubKey(UserWallpaper.VirtualDesktopsKey);
            var names = vd?.GetSubKeyNames() ?? Array.Empty<string>();
            Console.WriteLine($"         [{when}] virtual desktops: {(names.Length == 0 ? "none" : string.Join(", ", names.Select(n =>
            {
                using var d = vd!.OpenSubKey(n);
                return d?.GetValue("Wallpaper") is string b ? $"Wallpaper=\"{b}\"" : "without Wallpaper";
            })))}");
        }
        catch (Exception ex) { Console.WriteLine($"         [{when}] virtual desktops: {ex.Message}"); }
    }

    /// <summary>Waits up to 15 seconds until the color dominates - the desktop needs a moment after it is set.</summary>
    public static double IsVisible((byte R, byte G, byte B) f)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double a;
        while (true)
        {
            a = Share(f);
            if (a > 0.5 || clock.Elapsed.TotalSeconds > 15) return a;
            System.Threading.Thread.Sleep(1000);
        }
    }
}

internal static class ColorReal
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern uint GetSysColor(int nIndex);

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    public static extern bool SetSysColors(int cElements, int[] lpaElements, int[] lpaRgbValues);
}
