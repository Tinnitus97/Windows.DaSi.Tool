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
        var liste = new System.Collections.Generic.List<Chunk>();
        for (int o = 8; o + 12 <= png.Length;)
        {
            int len = (int)BigEndian(png, o);
            var typ = System.Text.Encoding.ASCII.GetString(png, o + 4, 4);
            var daten = png.AsSpan(o + 8, len).ToArray();
            var crc = BigEndian(png, o + 8 + len);
            liste.Add(new Chunk(typ, daten, PngWriter.Crc32(png.AsSpan(o + 4, 4 + len)) == crc));
            o += 12 + len;
        }
        return liste;
    }

    /// <summary>Reads exactly the format PngWriter writes: RGB, 8 bit, one filter per row.</summary>
    private static byte[] DecodeOwnPng(byte[] png, out int width, out int height)
    {
        var chunks = ReadChunks(png);
        width = (int)BigEndian(chunks[0].Data, 0); height = (int)BigEndian(chunks[0].Data, 4);
        using var gepackt = new MemoryStream(chunks.Where(c => c.Type == "IDAT").SelectMany(c => c.Data).ToArray());
        using var zlib = new System.IO.Compression.ZLibStream(gepackt, System.IO.Compression.CompressionMode.Decompress);
        using var roh = new MemoryStream(); zlib.CopyTo(roh);
        var daten = roh.ToArray();
        int zeile = width * 3; var rgb = new byte[zeile * height];
        for (int y = 0; y < height; y++)
        {
            int filter = daten[y * (zeile + 1)];
            for (int x = 0; x < zeile; x++)
            {
                byte wert = daten[y * (zeile + 1) + 1 + x];
                byte links = x >= 3 ? rgb[y * zeile + x - 3] : (byte)0;
                byte oben = y > 0 ? rgb[(y - 1) * zeile + x] : (byte)0;
                rgb[y * zeile + x] = filter switch
                {
                    0 => wert,
                    1 => (byte)(wert + links),
                    2 => (byte)(wert + oben),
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
            UpdateService.Parse("{}") is { Success: true } leer && !leer.Program.IsUsable);

        Console.WriteLine("\n== Version comparison ==");
        Check("newer version is recognized", UpdateService.IsProgramNewer("1.0.5", "1.1.0"));
        Check("the same version is no update", !UpdateService.IsProgramNewer("1.1.0", "1.1.0"));
        Check("an older version is no update", !UpdateService.IsProgramNewer("1.2.0", "1.1.0"));
        Check("four-part number is compared", UpdateService.IsProgramNewer("1.0.5.0", "1.0.5.1"));
        Check("an unreadable value is no update", !UpdateService.IsProgramNewer("1.0.5", "neu"));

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

        var datei = Path.Combine(root, "summe.txt");
        File.WriteAllText(datei, "abc");
        Check("SHA256 is computed correctly",
            UpdateService.ComputeSha256(datei)
                == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            UpdateService.ComputeSha256(datei));

        Console.WriteLine("\n== Swap script ==");
        var neu = Path.Combine(root, "neu", "WindowsDaSiTool.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(neu)!);
        File.WriteAllText(neu, "x");
        var ziel = Path.Combine(root, "WindowsDaSiTool.exe");

        var skript = UpdateService.WriteUpdateScript(neu, ziel);
        var inhalt = File.ReadAllText(skript);
        Check("script was written", File.Exists(skript));
        Check("script lives in its own working folder",
            skript.StartsWith(UpdateService.WorkFolder, StringComparison.OrdinalIgnoreCase), skript);
        // The wait uses the file lock: move is repeated until it works.
        Check("script repeats the swap as long as the file is locked",
            inhalt.Contains("goto replace", StringComparison.Ordinal)
            && inhalt.Contains("ping -n 2", StringComparison.Ordinal));
        Check("script deletes itself and ends in the same line",
            inhalt.Contains("(goto) 2>nul & del \"%~f0\" >nul 2>&1 & exit /b 0", StringComparison.Ordinal));
        Check("script needs neither a for loop nor tasklist (used to always run 60 s)",
            !inhalt.Contains("for /l", StringComparison.OrdinalIgnoreCase)
            && !inhalt.Contains("tasklist", StringComparison.OrdinalIgnoreCase));
        Check("script replaces the file", inhalt.Contains("move /y", StringComparison.Ordinal));
        Check("script restarts afterwards", inhalt.Contains("start \"\"", StringComparison.Ordinal));
        // The error branch used to end with "pause" - in a window that never
        // appeared because of CreateNoWindow. cmd then waited invisibly forever.
        Check("script reports a failure visibly (Notepad instead of pause)",
            inhalt.Contains("errorlevel", StringComparison.Ordinal)
            && inhalt.Contains("notepad.exe", StringComparison.Ordinal)
            && !inhalt.Split('\n').Select(z => z.Trim())
                    .Where(z => !z.StartsWith("rem", StringComparison.OrdinalIgnoreCase))
                    .Any(z => z.Equals("pause", StringComparison.OrdinalIgnoreCase)
                              || z.StartsWith("pause ", StringComparison.OrdinalIgnoreCase)));
        Check("on failure the script starts the previous version again",
            inhalt.Split(":failed")[1].Contains("start \"\" \"%~2\"", StringComparison.Ordinal));

        // The core of the bug: paths with umlauts must not be in the file.
        var umlautNeu = Path.Combine(root, "Jürgen Müller", "neu", "WindowsDaSiTool.exe");
        var umlautZiel = Path.Combine(root, "Björn Öztürk", "WindowsDaSiTool.exe");
        var skriptU = UpdateService.WriteUpdateScript(umlautNeu, umlautZiel);
        var bytes = File.ReadAllBytes(skriptU);
        Check("script contains only ASCII, even with umlauts in the path",
            bytes.All(b => b < 0x80), $"{bytes.Count(b => b >= 0x80)} non-ASCII bytes");
        Check("script has no BOM",
            !(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF));
        Check("the paths are not in the file, they come as arguments",
            !File.ReadAllText(skriptU).Contains("Müller", StringComparison.Ordinal)
            && File.ReadAllText(skriptU).Contains("%~1", StringComparison.Ordinal)
            && File.ReadAllText(skriptU).Contains("%~2", StringComparison.Ordinal));

        var start = UpdateService.BuildUpdateStart(skriptU, umlautNeu, umlautZiel);
        Check("the call passes both paths through unharmed",
            start.Arguments.Contains(umlautNeu, StringComparison.Ordinal)
            && start.Arguments.Contains(umlautZiel, StringComparison.Ordinal), start.Arguments);
        Check("the call stays invisible", start.CreateNoWindow && !start.UseShellExecute);

        var notiz = Path.Combine(UpdateService.WorkFolder, UpdateService.FailureNoteFileName);
        var notizText = File.Exists(notiz) ? File.ReadAllText(notiz) : "";
        Check("the explanation for the failure case names both paths",
            notizText.Contains(umlautNeu, StringComparison.Ordinal)
            && notizText.Contains(umlautZiel, StringComparison.Ordinal));
        var notizBytes = File.Exists(notiz) ? File.ReadAllBytes(notiz) : Array.Empty<byte>();
        Check("the explanation has a BOM so that Notepad shows the umlauts",
            notizBytes.Length >= 3 && notizBytes[0] == 0xEF && notizBytes[1] == 0xBB && notizBytes[2] == 0xBF);

        UpdateService.CleanUp();
        Check("working folder can be cleaned up", !Directory.Exists(UpdateService.WorkFolder));

        // ================================================================
        // Detect cloud providers
        // ================================================================
        Console.WriteLine("\n== Detecting cloud providers ==");

        var profil = Path.Combine(root, "Profil");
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
            Directory.CreateDirectory(Path.Combine(profil, d));
        }

        var clouds = CloudProviders.Detect(profil);
        var namen = clouds.Select(c => Path.GetFileName(c.Path)).OrderBy(n => n).ToArray();

        Check("all five cloud folders found", clouds.Count == 5, string.Join(", ", namen));
        Check("OneDrive with a company name is detected",
            namen.Contains("OneDrive - Muster GmbH"));
        Check("OneDrive without a suffix is detected", namen.Contains("OneDrive"));
        Check("STRATO HiDrive is named as the provider",
            clouds.Any(c => c.Provider == "STRATO HiDrive"));
        Check("ordinary folders stay untouched",
            !namen.Contains("Dokumente") && !namen.Contains("Desktop") && !namen.Contains("AppData"));
        Check("every folder is reported only once",
            namen.Length == namen.Distinct().Count());

        var zusammen = CloudProviders.Summarize(clouds);
        Check("summary names every provider once",
            zusammen.Split(", ").Length == zusammen.Split(", ").Distinct().Count(), zusammen);
        Check("summary names OneDrive", zusammen.Contains("OneDrive", StringComparison.Ordinal), zusammen);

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
        var nachher = Path.Combine(root, "ProfilNachWiederherstellung");
        foreach (var d in new[] { "OneDrive", "OneDrive_wiederhergestellt", "HiDrive_WIEDERHERGESTELLT", "Dropbox_wiederhergestellt", "Dokumente" })
            Directory.CreateDirectory(Path.Combine(nachher, d));
        var nachherClouds = CloudProviders.Detect(nachher).Select(c => Path.GetFileName(c.Path)).ToArray();
        Check("the restored copy does NOT count as a cloud folder",
            !nachherClouds.Any(CloudProviders.IsRestoredCopy), string.Join(", ", nachherClouds));
        Check("case of the suffix does not matter",
            !nachherClouds.Contains("HiDrive_WIEDERHERGESTELLT"));
        Check("the real cloud folder next to it is still detected",
            nachherClouds.SequenceEqual(new[] { "OneDrive" }), string.Join(", ", nachherClouds));
        var nachherAus = ProfileExcludes.Build(nachher);
        Check("next backup: the copy is backed up too, only the cloud folder stays out",
            nachherAus.Contains(Path.Combine(nachher, "OneDrive"))
            && !nachherAus.Contains(Path.Combine(nachher, "OneDrive_wiederhergestellt"))
            && !nachherAus.Contains(Path.Combine(nachher, "Dropbox_wiederhergestellt")));

        // ================================================================
        // What the profile backup leaves out
        // ================================================================
        Console.WriteLine("\n== Exclusion list for the user profile ==");

        static bool Has(System.Collections.Generic.List<string> liste, string profil, string rel)
            => liste.Contains(Path.Combine(profil, rel), StringComparer.OrdinalIgnoreCase);

        var vorgabe = ProfileExcludes.Build(profil);
        Check("default: AppData stays out", Has(vorgabe, profil, "AppData"));
        Check("default: cloud folders stay out",
            Has(vorgabe, profil, "Dropbox") && Has(vorgabe, profil, "OneDrive - Muster GmbH"));
        Check("default: junctions stay out",
            Has(vorgabe, profil, "Anwendungsdaten") && Has(vorgabe, profil, "Eigene Dateien"));

        var mitAppData = ProfileExcludes.Build(profil, includeAppData: true);
        Check("AppData on: AppData is no longer excluded",
            !Has(mitAppData, profil, "AppData"));
        Check("AppData on: the caches stay out anyway",
            Has(mitAppData, profil, @"AppData\Local\Temp")
            && Has(mitAppData, profil, @"AppData\Local\Microsoft\Windows\INetCache"));
        Check("AppData on: cloud folders stay out unchanged",
            Has(mitAppData, profil, "Dropbox"));

        var mitCloud = ProfileExcludes.Build(profil, includeCloud: true);
        Check("cloud on: no cloud folder excluded any more",
            !Has(mitCloud, profil, "Dropbox")
            && !Has(mitCloud, profil, "OneDrive")
            && !Has(mitCloud, profil, "Nextcloud"));
        Check("cloud on: AppData stays out unchanged",
            Has(mitCloud, profil, "AppData"));

        var beides = ProfileExcludes.Build(profil, includeAppData: true, includeCloud: true);
        Check("both on: neither AppData nor cloud excluded",
            !Has(beides, profil, "AppData") && !Has(beides, profil, "Dropbox"));
        Check("both on: junctions and caches stay out",
            Has(beides, profil, "Anwendungsdaten") && Has(beides, profil, @"AppData\Local\Temp"));

        Check("the list contains no duplicates",
            beides.Count == beides.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        // ================================================================
        // Is the target inside the source profile? (used to be a plain prefix comparison)
        // ================================================================
        Console.WriteLine("\n== Target inside the source directory ==");
        var nutzer = Path.Combine(root, "Users");
        var max = Path.Combine(nutzer, "Max");
        Check("Maximilian is NOT inside Max (the old bug)",
            !ProfileExcludes.IsInside(Path.Combine(nutzer, "Maximilian", "Backup"), max));
        Check("a subfolder of Max is inside Max",
            ProfileExcludes.IsInside(Path.Combine(max, "Backup", "Benutzerprofil"), max));
        Check("Max itself counts as inside",
            ProfileExcludes.IsInside(max, max));
        Check("a trailing separator does not get in the way",
            ProfileExcludes.IsInside(Path.Combine(max, "x"), max + Path.DirectorySeparatorChar));
        Check("case does not count",
            ProfileExcludes.IsInside(Path.Combine(max, "x").ToUpperInvariant(), max.ToLowerInvariant()));
        Check("a neighboring folder is not inside",
            !ProfileExcludes.IsInside(Path.Combine(nutzer, "Anna"), max));
        Check("empty values are not inside anything",
            !ProfileExcludes.IsInside("", max) && !ProfileExcludes.IsInside(max, ""));

        // ================================================================
        // When does an action count as failed?
        // ================================================================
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
        var zeitpunkt = new DateTime(2026, 11, 10, 8, 5, 0);
        Check("name: DASI_<computer>_DD_MM_YYYY - only the date, with leading zeros",
            BackupTarget.FolderName("DESKTOP-7K4Q2M", zeitpunkt) == "DASI_DESKTOP-7K4Q2M_10_11_2026",
            BackupTarget.FolderName("DESKTOP-7K4Q2M", zeitpunkt));
        Check("invalid characters in the computer name become _",
            BackupTarget.FolderName("PC:1/2*?", zeitpunkt) == "DASI_PC_1_2___10_11_2026",
            BackupTarget.FolderName("PC:1/2*?", zeitpunkt));
        Check("without a computer name: PC",
            BackupTarget.FolderName("  ", zeitpunkt) == "DASI_PC_10_11_2026");
        Check("same folder in the morning and in the evening",
            BackupTarget.FolderName("PC", new DateTime(2026, 11, 10, 18, 45, 0)) == BackupTarget.FolderName("PC", zeitpunkt));

        var laufwerk = Path.Combine(root, "G");
        Directory.CreateDirectory(laufwerk);
        Check("on: folder under the chosen target",
            BackupTarget.Resolve(laufwerk, true, "PC", zeitpunkt) == Path.Combine(laufwerk, "DASI_PC_10_11_2026"));
        Check("off: directly into the chosen target",
            BackupTarget.Resolve(laufwerk, false, "PC", zeitpunkt) == laufwerk);
        var schonDasi = Path.Combine(laufwerk, "DASI_ALTPC_01_10_2026");
        Check("if the target is already a DASI folder, the backup goes INTO it (no new folder)",
            BackupTarget.Resolve(schonDasi, true, "PC", zeitpunkt) == schonDasi,
            BackupTarget.Resolve(schonDasi, true, "PC", zeitpunkt));
        var alteFassung = Path.Combine(laufwerk, "DASI_PC_09_11_2026_18_45");
        Check("a folder of the old version with a time is reused too",
            BackupTarget.Resolve(alteFassung, true, "PC", zeitpunkt) == alteFassung);
        Check("off: a DASI folder stays as it is as well",
            BackupTarget.Resolve(schonDasi, false, "PC", zeitpunkt) == schonDasi);

        // A self-named folder with a backup inside it.
        var eigenerName = Path.Combine(laufwerk, "Sicherung Max");
        Directory.CreateDirectory(Path.Combine(eigenerName, "Benutzerprofil", "Documents"));
        Check("folder with a backup inside (without a DASI name): into it as well",
            BackupTarget.Resolve(eigenerName, true, "PC", zeitpunkt) == eigenerName);
        var nurProtokoll = Path.Combine(laufwerk, "Nur Protokoll");
        Directory.CreateDirectory(nurProtokoll);
        File.WriteAllText(Path.Combine(nurProtokoll, "Sicherung-Protokoll_PC_2026-11-10_08-05.txt"), "x");
        Check("a report of the tool is enough as a sign of a backup",
            BackupTarget.IsBackupFolder(nurProtokoll) && BackupTarget.Resolve(nurProtokoll, true, "PC", zeitpunkt) == nurProtokoll);
        var ohneSicherung = Path.Combine(laufwerk, "Leer");
        Directory.CreateDirectory(ohneSicherung);
        File.WriteAllText(Path.Combine(ohneSicherung, "Notiz.txt"), "x");
        Check("folder without a backup: new DASI folder below it",
            BackupTarget.Resolve(ohneSicherung, true, "PC", zeitpunkt) == Path.Combine(ohneSicherung, "DASI_PC_10_11_2026"));

        Check("computer from the folder name", BackupTarget.MachineOf(schonDasi) == "ALTPC"
            && BackupTarget.MachineOf(alteFassung) == "PC"
            && BackupTarget.MachineOf(@"G:\DASI_DESKTOP-7K4Q2M_10_11_2026\") == "DESKTOP-7K4Q2M"
            && BackupTarget.MachineOf(@"G:\DASI_PC_MIT_UNTERSTRICH_10_11_2026") == "PC_MIT_UNTERSTRICH",
            BackupTarget.MachineOf(@"G:\DASI_PC_MIT_UNTERSTRICH_10_11_2026"));
        Check("no computer for other names", BackupTarget.MachineOf(eigenerName) is null && BackupTarget.MachineOf("DASI_x") is null);
        Check("computer name in the folder as in the comparison", BackupTarget.SafeMachineName("PC:1") == "PC_1");

        Check("also with a trailing separator and lower case",
            BackupTarget.IsOwnFolder(@"G:\dasi_pc_10_11_2026\") && BackupTarget.IsOwnFolder("/mnt/g/DASI_PC_x/"));
        Check("drive root is not a DASI folder",
            !BackupTarget.IsOwnFolder(@"G:\") && !BackupTarget.IsOwnFolder(""));
        Check("a folder that merely contains DASI does not count",
            !BackupTarget.IsOwnFolder(@"G:\Backup_DASI_alt"));
        Check("empty target stays empty", BackupTarget.Resolve("", true, "PC", zeitpunkt) == "");

        Console.WriteLine("\n== Writing PNG ==");
        Check("CRC-32 matches the reference value (\"123456789\" -> CBF43926)",
            PngWriter.Crc32("123456789"u8) == 0xCBF43926u, PngWriter.Crc32("123456789"u8).ToString("X8"));

        // 3 x 2 pixels, Windows order B, G, R, A.
        byte[] klein =
        {
            0, 0, 255, 255,    0, 255, 0, 255,    255, 0, 0, 255,      // red, green, blue
            255, 255, 255, 255, 10, 20, 30, 0,    128, 128, 128, 255   // white, (30,20,10), gray
        };
        var png = PngWriter.EncodeBgra(3, 2, klein);
        Check("starts with the PNG signature",
            png.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }));
        var chunks = ReadChunks(png);
        Check("chunks in the right order (IHDR, IDAT, IEND)",
            string.Join(",", chunks.Select(c => c.Type)) == "IHDR,IDAT,IEND", string.Join(",", chunks.Select(c => c.Type)));
        Check("every checksum is right", chunks.All(c => c.CrcOk));
        var kopf = chunks[0].Data;
        Check("header: 3 x 2, 8 bit, RGB",
            BigEndian(kopf, 0) == 3 && BigEndian(kopf, 4) == 2 && kopf[8] == 8 && kopf[9] == 2);
        var rgb = DecodeOwnPng(png, out var bw, out var bh);
        Check("read back: every pixel is right (channel order swapped, alpha dropped)",
            bw == 3 && bh == 2 && rgb.SequenceEqual(new byte[]
            {
                255, 0, 0,    0, 255, 0,    0, 0, 255,
                255, 255, 255, 30, 20, 10,  128, 128, 128
            }), string.Join(" ", rgb));

        // A larger image with a gradient: checks the filter across many rows.
        int gw = 257, gh = 64;
        var verlauf = new byte[gw * gh * 4];
        for (int i = 0; i < gw * gh; i++) { verlauf[i * 4] = (byte)i; verlauf[i * 4 + 1] = (byte)(i / 7); verlauf[i * 4 + 2] = (byte)(255 - i); }
        var rgb2 = DecodeOwnPng(PngWriter.EncodeBgra(gw, gh, verlauf), out _, out _);
        bool alleGleich = true;
        for (int i = 0; i < gw * gh && alleGleich; i++)
            alleGleich = rgb2[i * 3] == verlauf[i * 4 + 2] && rgb2[i * 3 + 1] == verlauf[i * 4 + 1] && rgb2[i * 3 + 2] == verlauf[i * 4];
        Check("257 x 64 with a gradient: lossless", alleGleich);

        bool zuKurz = false;
        try { PngWriter.EncodeBgra(3, 2, new byte[10]); } catch (ArgumentException) { zuKurz = true; }
        Check("too few pixels are rejected", zuKurz);

        Console.WriteLine("\n== Restoring into another profile (Besitzer -> Anwender) ==");
        {
            const string zielAnwender = @"C:\Users\Anwender";
            Check("path in the backed-up profile goes into the target profile",
                ProfilePaths.MapIntoProfile(@"C:\Users\Besitzer\AppData\Roaming\Microsoft\Windows\Themes\TranscodedWallpaper", @"C:\Users\Besitzer", zielAnwender)
                == @"C:\Users\Anwender\AppData\Roaming\Microsoft\Windows\Themes\TranscodedWallpaper");
            Check("older backup without a recorded profile: C:\\Users\\<name> is detected",
                ProfilePaths.MapIntoProfile(@"C:\Users\Besitzer\Pictures\Urlaub.jpg", null, zielAnwender) == @"C:\Users\Anwender\Pictures\Urlaub.jpg");
            Check("case does not matter",
                ProfilePaths.MapIntoProfile(@"c:\users\besitzer\Pictures\a.jpg", @"C:\Users\Besitzer", zielAnwender) == @"C:\Users\Anwender\Pictures\a.jpg");
            Check("profile in another location (D:\\Profile\\Besitzer)",
                ProfilePaths.MapIntoProfile(@"D:\Profile\Besitzer\Bilder\a.jpg", @"D:\Profile\Besitzer", zielAnwender) == @"C:\Users\Anwender\Bilder\a.jpg");
            Check("\"Besitzer2\" is not inside \"Besitzer\" - still ends up in the target profile",
                ProfilePaths.MapIntoProfile(@"C:\Users\Besitzer2\x.jpg", @"C:\Users\Besitzer", zielAnwender) == @"C:\Users\Anwender\x.jpg");
            Check("outside every profile (C:\\Windows\\Web): no profile path",
                ProfilePaths.MapIntoProfile(@"C:\Windows\Web\Wallpaper\Windows\img0.jpg", @"C:\Users\Besitzer", zielAnwender) is null);
            Check("empty values: no profile path",
                ProfilePaths.MapIntoProfile(null, null, zielAnwender) is null && ProfilePaths.MapIntoProfile("", null, zielAnwender) is null
                && ProfilePaths.MapIntoProfile(@"C:\Users\Besitzer\a", null, "") is null);
            Check("no result ever contains the old user name",
                new[] { @"C:\Users\Besitzer\Pictures\a.jpg", @"C:\Users\Besitzer\AppData\Local\b", @"C:\Users\Besitzer\Desktop\c.lnk" }
                    .All(p => ProfilePaths.MapIntoProfile(p, null, zielAnwender)?.Contains("Besitzer") == false));

            var sichern = ProfileExcludes.BackupSwitches();
            Check("backup: no /XA any more (it left out hidden and system files without a message)",
                !sichern.Any(s => s.StartsWith("/XA", StringComparison.OrdinalIgnoreCase)), string.Join(" ", sichern));
            Check("backup: registry files deliberately left out with /XF",
                sichern.SkipWhile(s => s != "/XF").Skip(1).Take(ProfileExcludes.RegistryHiveFiles.Length)
                       .SequenceEqual(ProfileExcludes.RegistryHiveFiles));
            Check("backup: reparse points stay out (/XJ), one attempt per file (/R:0)",
                sichern.Contains("/XJ") && sichern.Contains("/R:0") && sichern.Contains("/MIR"));
            var zurueck = ProfileExcludes.RestoreSwitches();
            Check("writing back: /COPY:DAT instead of /COPYALL - the rights come from the target profile",
                zurueck.Contains("/COPY:DAT") && !zurueck.Any(s => s.StartsWith("/COPYALL", StringComparison.OrdinalIgnoreCase)
                                                                 || s.StartsWith("/SEC", StringComparison.OrdinalIgnoreCase)),
                string.Join(" ", zurueck));
            Check("writing back: registry files are never overwritten, also from old backups",
                zurueck.SkipWhile(s => s != "/XF").Skip(1).Take(ProfileExcludes.RegistryHiveFiles.Length)
                       .SequenceEqual(ProfileExcludes.RegistryHiveFiles));
        }

        Console.WriteLine("\n== Links in the profile that point outside ==");
        {
            var lp = Path.Combine(root, "links", "Besitzer");
            var aussen = Path.Combine(root, "links", "D-Laufwerk", "Spiele");
            foreach (var d in new[] { Path.Combine(lp, "Documents", "Normal"), Path.Combine(lp, "Pictures"),
                                      Path.Combine(lp, "AppData", "Local"), Path.Combine(lp, "OneDrive"), aussen })
                Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(aussen, "spielstand.sav"), "x");
            bool linksOk = true;
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(lp, "Documents", "Spiele"), aussen);                        // pointing outside
                Directory.CreateSymbolicLink(Path.Combine(lp, "Documents", "Eigene Bilder"), Path.Combine(lp, "Pictures")); // into the profile
                Directory.CreateSymbolicLink(Path.Combine(lp, "AppData", "Local", "Verlauf"), aussen);                // in AppData
                Directory.CreateSymbolicLink(Path.Combine(lp, "OneDrive", "Extern"), aussen);                          // in an excluded folder
            }
            catch (Exception ex) { linksOk = false; Console.WriteLine($"         (symbolic links not possible here: {ex.Message})"); }
            if (linksOk)
            {
                var gefunden = ProfileLinks.FindOutsideLinks(lp, new[] { Path.Combine(lp, "OneDrive") }, out var abgebrochen);
                Check("link pointing outside is reported, with its target",
                    gefunden.Count == 1 && gefunden[0].Path.EndsWith("Spiele") && Path.GetFullPath(gefunden[0].Target) == Path.GetFullPath(aussen),
                    string.Join(" | ", gefunden.Select(g => $"{g.Path} -> {g.Target}")));
                Check("link into the profile (like \"Eigene Bilder\") is not reported",
                    !gefunden.Any(g => g.Path.EndsWith("Eigene Bilder")));
                // Relative to the profile: on Windows the test folder itself lives in
                // ...\AppData\Local\Temp - the full path would always contain "AppData".
                Check("AppData and left-out folders are not searched",
                    !gefunden.Select(g => Path.GetRelativePath(lp, g.Path))
                             .Any(r => r.StartsWith("AppData", StringComparison.OrdinalIgnoreCase)
                                       || r.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase)),
                    string.Join(" | ", gefunden.Select(g => Path.GetRelativePath(lp, g.Path))));
                Check("not cancelled", !abgebrochen);
            }
            Check("profile that does not exist: empty list",
                ProfileLinks.FindOutsideLinks(Path.Combine(root, "gibt-es-nicht"), Array.Empty<string>(), out _).Count == 0);
        }

        Console.WriteLine("\n== Opera: all editions ==");
        {
            var os = Path.Combine(root, "opera", "Besitzer", "AppData", "Roaming", "Opera Software");
            void Profile(string ordner, string datei)
            {
                var p = Path.Combine(os, ordner, datei);
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllText(p, "{}");
            }
            Profile("Opera Stable", "Local State");
            Profile("Opera GX Stable", "Preferences");
            Profile("Opera Beta", Path.Combine("Default", "Bookmarks"));   // newer editions: profile in "Default"
            Directory.CreateDirectory(Path.Combine(os, "Opera Crash Reports"));  // no profile
            Profile("Fremd", "Local State");                                   // no Opera folder
            var gefunden = AppCatalog.Opera.Variants(os);
            Check("Opera, Opera Beta and Opera GX are found, by display name",
                gefunden.SequenceEqual(new[] { "Opera Stable", "Opera Beta", "Opera GX Stable" }), string.Join(", ", gefunden));
            Check("folders without profile files and other folders not",
                !gefunden.Contains("Opera Crash Reports") && !gefunden.Contains("Fremd"));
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
            var grund = AppCatalog.ForBackup(BackupItem.Chrome, pr);
            Check("backup: Chrome locked, with reason and location",
                grund is { } g1 && g1.De.StartsWith("Chrome ist bei diesem Benutzer nicht eingerichtet") && g1.De.Contains("Chrome"), grund?.De);
            Check("backup: Edge, Brave, Thunderbird locked",
                new[] { BackupItem.Edge, BackupItem.Brave, BackupItem.Thunderbird }.All(p => AppCatalog.ForBackup(p, pr) is not null));
            Check("backup: everything else is never locked",
                new[] { BackupItem.Profile, BackupItem.AppData, BackupItem.Cloud, BackupItem.Winget, BackupItem.Wlan, BackupItem.Printer, BackupItem.Design, BackupItem.DesktopShot }
                    .All(p => AppCatalog.ForBackup(p, pr) is null));
            Check("backup: without an (existing) profile nothing is locked",
                AppCatalog.ForBackup(BackupItem.Chrome, "") is null && AppCatalog.ForBackup(BackupItem.Chrome, Path.Combine(root, "gibt-es-nicht")) is null);

            // Restore: empty backup - everything locked.
            var si = Path.Combine(root, "verf", "Sicherung");
            Directory.CreateDirectory(si);
            Check("restore: an empty backup locks every item",
                Enum.GetValues<BackupItem>().All(p => AppCatalog.ForRestore(p, si) is not null),
                string.Join(", ", Enum.GetValues<BackupItem>().Where(p => AppCatalog.ForRestore(p, si) is null)));
            Check("restore: folder without any backup - one shared notice",
                Enum.GetValues<BackupItem>().All(p => AppCatalog.ForRestore(p, si)?.De.StartsWith("Der gewählte Ordner enthält keine Sicherung") == true),
                AppCatalog.ForRestore(BackupItem.Wlan, si)?.De);
            // Typical case: the folder above the backups is selected.
            Directory.CreateDirectory(Path.Combine(si, "..", "Ueber", "DASI_PC_11_11_2026_17_55", "Benutzerprofil"));
            Check("restore: the folder above the backups is not a backup either",
                AppCatalog.ForRestore(BackupItem.Profile, Path.Combine(root, "verf", "Ueber"))?.De.StartsWith("Der gewählte Ordner enthält keine Sicherung") == true);

            // Fill it step by step.
            Directory.CreateDirectory(Path.Combine(si, "Benutzerprofil", "Documents"));
            Check("restore: reason names what is missing",
                AppCatalog.ForRestore(BackupItem.Wlan, si)?.De == "Die gewählte Sicherung enthält keine WLAN-Profile.",
                AppCatalog.ForRestore(BackupItem.Wlan, si)?.De);
            Directory.CreateDirectory(Path.Combine(si, "Firefox-Profil"));
            Directory.CreateDirectory(Path.Combine(si, "Opera-Profil", "Opera GX Stable"));
            File.WriteAllText(Path.Combine(si, "Opera-Profil", "Opera GX Stable", "Local State"), "{}");
            Directory.CreateDirectory(Path.Combine(si, "Winget")); File.WriteAllText(Path.Combine(si, "Winget", "Export.json"), "{}");
            Directory.CreateDirectory(Path.Combine(si, "WLAN-Profile")); File.WriteAllText(Path.Combine(si, "WLAN-Profile", "WLAN-Heim.xml"), "<x/>");
            Directory.CreateDirectory(Path.Combine(si, "Drucker")); File.WriteAllText(Path.Combine(si, "Drucker", "Drucker.printerExport"), "x");
            Directory.CreateDirectory(Path.Combine(si, "Hintergrundbild")); File.WriteAllText(Path.Combine(si, "Hintergrundbild", "Hintergrundbild-Pfad.txt"), "x");
            Check("Hintergrundbild: the path file alone is no image yet",
                AppCatalog.ForRestore(BackupItem.Design, si) is not null);
            File.WriteAllText(Path.Combine(si, "Hintergrundbild", "Urlaub.jpg"), "x");
            Directory.CreateDirectory(Path.Combine(si, "Desktop-Screenshot")); File.WriteAllText(Path.Combine(si, "Desktop-Screenshot", "Bildschirm-1.png"), "x");
            var frei = new[] { BackupItem.Profile, BackupItem.Firefox, BackupItem.Opera, BackupItem.Winget, BackupItem.Wlan, BackupItem.Printer, BackupItem.Design, BackupItem.DesktopShot };
            Check("restore: what is in the backup is enabled",
                frei.All(p => AppCatalog.ForRestore(p, si) is null),
                string.Join(", ", frei.Where(p => AppCatalog.ForRestore(p, si) is not null)));
            Check("restore: what is missing stays locked (AppData, cloud, Edge, Chrome, Brave, Thunderbird)",
                new[] { BackupItem.AppData, BackupItem.Cloud, BackupItem.Edge, BackupItem.Chrome, BackupItem.Brave, BackupItem.Thunderbird }
                    .All(p => AppCatalog.ForRestore(p, si) is not null));
            Directory.CreateDirectory(Path.Combine(si, "Benutzerprofil", "AppData"));
            Directory.CreateDirectory(Path.Combine(si, "Benutzerprofil", "OneDrive"));
            Check("restore: AppData and cloud enabled as soon as they are in the backup",
                AppCatalog.ForRestore(BackupItem.AppData, si) is null && AppCatalog.ForRestore(BackupItem.Cloud, si) is null);

            // Without a Wi-Fi adapter.
            AppCatalog.HasWifiAdapter = () => false;
            var ohneWlan = AppCatalog.ForBackup(BackupItem.Wlan, pr);
            Check("without a WiFi adapter: backup locked, with a reason", ohneWlan?.De.StartsWith("Dieser PC hat keinen WLAN-Adapter") == true, ohneWlan?.De);
            Check("without a WiFi adapter: backup locked, even before a profile is chosen",
                AppCatalog.ForBackup(BackupItem.Wlan, "") is not null && AppCatalog.ForBackup(BackupItem.Wlan, null) is not null);
            Check("without a WiFi adapter: the other items stay as they are",
                AppCatalog.ForBackup(BackupItem.Profile, pr) is null && AppCatalog.ForBackup(BackupItem.Firefox, pr) is null
                && AppCatalog.ForRestore(BackupItem.Printer, si) is null);
            var zurueckOhne = AppCatalog.ForRestore(BackupItem.Wlan, si);
            Check("without a WiFi adapter: profiles in the backup cannot be imported",
                zurueckOhne?.De.Contains("nicht einspielen") == true, zurueckOhne?.De);
            var ohneWlanSich = Path.Combine(root, "verf", "OhneWlan");
            Directory.CreateDirectory(Path.Combine(ohneWlanSich, "Benutzerprofil"));
            Check("without a WiFi adapter: if the profiles are missing from the backup, that stays the reason",
                AppCatalog.ForRestore(BackupItem.Wlan, ohneWlanSich)?.De == "Die gewählte Sicherung enthält keine WLAN-Profile.",
                AppCatalog.ForRestore(BackupItem.Wlan, ohneWlanSich)?.De);
            AppCatalog.HasWifiAdapter = () => true;
            Check("with a WiFi adapter: backup enabled, restore enabled if profiles are in the backup",
                AppCatalog.ForBackup(BackupItem.Wlan, pr) is null && AppCatalog.ForRestore(BackupItem.Wlan, si) is null
                && AppCatalog.ForRestore(BackupItem.Wlan, ohneWlanSich) is not null);
            Console.WriteLine($"         WiFi adapter on this computer: {(AppCatalog.WifiAdapterPresent() ? "yes" : "no")}");
            Check("restore: without an (existing) backup nothing is locked",
                AppCatalog.ForRestore(BackupItem.Firefox, "") is null
                && AppCatalog.ForRestore(BackupItem.Firefox, Path.Combine(root, "gibt-es-nicht")) is null);
        }

        Console.WriteLine("\n== Desktop icons: matching and converting ==");
        {
            DesktopIcon S(string name, string anzeige, int x, int y) => new(name, anzeige, x, y);
            var gesichert = new DesktopLayout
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
            var jetzt = new List<DesktopIcon>
            {
                S("Firefox.lnk", "Firefox", 5, 5),
                S("::{645FF040-5081-101B-9F08-00AA002F954E}", "Recycle Bin", 5, 105),
                S("Präsentation.pptx", "Präsentation", 5, 205),
                S("Neu.txt", "Neu", 5, 305),
            };
            var plan = DesktopIcons.Plan(gesichert, jetzt, 1920, 1080);
            Check("same size: positions 1:1, nothing converted", !plan.Scaled
                && plan.Targets.Single(z => z.Saved.Name == "Präsentation.pptx") is { Index: 2, X: 1800, Y: 900 });
            Check("Recycle Bin through its ID - even if it has a different name here (Recycle Bin)",
                plan.Targets.Single(z => z.Saved.DisplayName == "Papierkorb") is { Index: 1, X: 20, Y: 10 });
            Check("what does not exist here is listed as missing", plan.Missing.Select(f => f.Name).SequenceEqual(new[] { "Weg.txt" }));
            Check("new icons stay where they are", plan.Targets.All(z => z.Index != 3));

            var gross = DesktopIcons.Plan(gesichert, jetzt, 3840, 2160);
            Check("desktop twice as large: positions in the same proportion", gross.Scaled
                && gross.Targets.Single(z => z.Saved.Name == "Präsentation.pptx") is { X: 3600, Y: 1800 });
            var schmal = DesktopIcons.Plan(gesichert, jetzt, 1280, 720);
            Check("smaller desktop: bottom right stays bottom right, within the picture",
                schmal.Targets.Single(z => z.Saved.Name == "Präsentation.pptx") is { X: 1200, Y: 600 });
            var draussen = new DesktopLayout { Icons = { S("Firefox.lnk", "Firefox", 5000, -20) } };
            Check("positions outside are brought into the desktop",
                DesktopIcons.Plan(draussen, jetzt, 1920, 1080).Targets.Single() is { X: 1919, Y: 0 });

            // Display name only as a fallback - and never assigned twice.
            var umbenannt = new DesktopLayout
            {
                Icons = { S("Firefox (alt).lnk", "Firefox", 1, 1), S("Firefox.lnk", "Firefox", 2, 2) }
            };
            var p2 = DesktopIcons.Plan(umbenannt, jetzt, 1920, 1080);
            Check("unique names first, then display names - an icon never twice",
                p2.Targets.Count == 1 && p2.Targets[0].Saved.Name == "Firefox.lnk" && p2.Missing.Count == 1,
                string.Join(", ", p2.Targets.Select(z => z.Saved.Name)));
            var nurAnzeige = new DesktopLayout { Icons = { S("Neu (2).txt", "Neu", 7, 7) } };
            Check("without a name match the display name helps",
                DesktopIcons.Plan(nurAnzeige, jetzt, 1920, 1080).Targets.Single().Index == 3);

            // File: readable, with umlauts, and readable again.
            var ordner = Path.Combine(root, "symbole", DesktopIcons.FolderName);
            gesichert.Computer = "PC"; gesichert.User = "Anwender"; gesichert.SnapToGrid = true;
            var symDatei = DesktopIcons.Save(ordner, gesichert);
            Check("file: Desktop-Symbole\\Symbolpositionen.json", symDatei == DesktopIcons.FilePath(Path.Combine(root, "symbole")));
            Check("file: umlauts stay readable", File.ReadAllText(symDatei).Contains("Präsentation.pptx"));
            var gelesen = DesktopIcons.Load(symDatei);
            Check("file: read in again, everything is the same", gelesen is not null && gelesen.Width == 1920 && gelesen.SnapToGrid
                && gelesen.Icons.Count == 4 && gelesen.Icons[1] == gesichert.Icons[1]);
            File.WriteAllText(Path.Combine(root, "kaputt.json"), "{ kein json");
            Check("file: missing or broken -> null",
                DesktopIcons.Load(Path.Combine(root, "gibt-es-nicht.json")) is null && DesktopIcons.Load(Path.Combine(root, "kaputt.json")) is null);

            // Availability on restore: icon positions alone are enough.
            var nurSymbole = Path.Combine(root, "symbole");
            Check("restore: desktop layout enabled if only icon positions are there",
                AppCatalog.ForRestore(BackupItem.DesktopShot, nurSymbole) is null
                && AppCatalog.HasDesktopIcons(nurSymbole) && !AppCatalog.HasDesktopScreenshot(nurSymbole));
        }

        Console.WriteLine("\n== Desktop icons: sequence (simulated desktop) ==");
        {
            var testDesktop = new TestDesktop(1920, 1080, autoAnordnen: true, raster: false,
                new DesktopIcon("a.txt", "a", 10, 10), new DesktopIcon("b.txt", "b", 10, 110), new DesktopIcon("", "", 0, 0));
            DesktopIcons.OpenDesktop = () => testDesktop;
            var gelesen = DesktopIcons.Read("PC", "Anwender");
            Check("read: size, switches and icons (without nameless ones)", gelesen.Width == 1920 && gelesen.AutoArrange
                && !gelesen.SnapToGrid && gelesen.Icons.Count == 2 && gelesen.Computer == "PC");

            var symZiel = new DesktopLayout
            {
                Width = 1920, Height = 1080, AutoArrange = false, SnapToGrid = true,
                Icons = { new("b.txt", "b", 500, 400), new("a.txt", "a", 700, 50), new("c.txt", "c", 900, 900) }
            };
            // "c.txt" only appears at the second look - like a file Explorer just
            // discovered after the restore.
            testDesktop.AddedLater = (2, new DesktopIcon("c.txt", "c", 10, 210));
            var erg = DesktopIcons.Restore(symZiel, TimeSpan.FromSeconds(8));
            Check("restore: all three placed, including the one that appeared late", erg.Placed == 3 && erg.Missing.Count == 0,
                $"{erg.Placed}/{erg.Total}, missing {erg.Missing.Count}");
            Check("restore: positions are right", testDesktop.PositionOf("b.txt") == (500, 400) && testDesktop.PositionOf("a.txt") == (700, 50)
                && testDesktop.PositionOf("c.txt") == (900, 900));
            Check("restore: \"auto arrange\" off and reported", !testDesktop.AutoArrange && erg.AutoArrangeTurnedOff);
            Check("restore: grid as backed up", testDesktop.SnapToGrid && erg.GridChanged);
            Check("restore: \"auto arrange\" first OFF, then as backed up again",
                testDesktop.Log.IndexOf("anordnen=False") < testDesktop.Log.IndexOf("setzen b.txt"));

            var mitAuto = new DesktopLayout { Width = 1920, Height = 1080, AutoArrange = true, Icons = { new("a.txt", "a", 1, 1) } };
            var erg2 = DesktopIcons.Restore(mitAuto, TimeSpan.Zero);
            Check("if \"auto arrange\" was on when backing up, it is on again afterwards", testDesktop.AutoArrange && erg2.AutoArrangeRestored && !erg2.AutoArrangeTurnedOff);

            var fehlt = new DesktopLayout { Width = 1920, Height = 1080, Icons = { new("weg.txt", "weg", 1, 1) } };
            var uhr = System.Diagnostics.Stopwatch.StartNew();
            var erg3 = DesktopIcons.Restore(fehlt, TimeSpan.FromSeconds(30));
            Check("if something is permanently missing, there is no waiting all the time", erg3.Missing.Count == 1 && uhr.Elapsed.TotalSeconds < 8,
                $"{uhr.Elapsed.TotalSeconds:F1} s");

            DesktopIcons.OpenDesktop = () => throw new InvalidOperationException("No Explorer desktop found");
            bool gemeldet = false;
            try { DesktopIcons.Read("PC", "x"); } catch (InvalidOperationException) { gemeldet = true; }
            Check("without a desktop: the error reaches the caller (not swallowed)", gemeldet);

            // Explorer is (re)starting: no desktop at first, then there is one.
            int versuche = 0;
            var wert = DesktopIcons.WithWaiting(() => ++versuche < 3 ? throw new NoDesktopException("not yet") : 42,
                TimeSpan.FromSeconds(5), ex => ex is NoDesktopException, TimeSpan.FromMilliseconds(10));
            Check("desktop appears after a moment: waited instead of giving up", wert == 42 && versuche == 3, versuche.ToString());
            versuche = 0;
            bool sofort = false;
            try { DesktopIcons.WithWaiting<int>(() => { versuche++; throw new InvalidOperationException("other error"); }, TimeSpan.FromSeconds(5), ex => ex is NoDesktopException); }
            catch (InvalidOperationException) { sofort = versuche == 1; }
            Check("other error: reported at once, no waiting", sofort, versuche.ToString());
            var warteUhr = System.Diagnostics.Stopwatch.StartNew();
            bool aufgegeben = false;
            try { DesktopIcons.WithWaiting<int>(() => throw new NoDesktopException("never"), TimeSpan.FromMilliseconds(300), ex => ex is NoDesktopException, TimeSpan.FromMilliseconds(20)); }
            catch (NoDesktopException) { aufgegeben = true; }
            Check("if the desktop never comes: given up after the time limit", aufgegeben && warteUhr.Elapsed.TotalSeconds < 3, $"{warteUhr.Elapsed.TotalSeconds:F1} s");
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
            var ent = Path.Combine(root, "winget-deps");
            foreach (var a in new[] { "x64", "x86", "arm64" })
            {
                Directory.CreateDirectory(Path.Combine(ent, a));
                foreach (var n in new[] { "Microsoft.WindowsAppRuntime.1.8_8000.616.304.0", "Microsoft.VCLibs.140.00_14.0.33519.0", "Microsoft.VCLibs.140.00.UWPDesktop_14.0.33728.0" })
                    File.WriteAllText(Path.Combine(ent, a, $"{n}_{a}.appx"), "x");
            }
            File.WriteAllText(Path.Combine(ent, "x64", "liesmich.txt"), "x");
            var deps = WingetInstaller.Dependencies(ent, "x64");
            Check("dependencies: exactly the three .appx for x64, VCLibs first",
                deps.Select(Path.GetFileName).SequenceEqual(new[]
                {
                    "Microsoft.VCLibs.140.00.UWPDesktop_14.0.33728.0_x64.appx",
                    "Microsoft.VCLibs.140.00_14.0.33519.0_x64.appx",
                    "Microsoft.WindowsAppRuntime.1.8_8000.616.304.0_x64.appx",
                }), string.Join(", ", deps.Select(Path.GetFileName)));
            Check("dependencies: missing folder -> none (instead of a crash)",
                WingetInstaller.Dependencies(ent, "arm") is { Count: 0 } && WingetInstaller.Dependencies(Path.Combine(root, "gibt-es-nicht"), "x64") is { Count: 0 });

            Check("PowerShell: apostrophe in the path is doubled",
                WingetInstaller.PsQuote(@"C:\Users\O'Brien\a.appx") == @"'C:\Users\O''Brien\a.appx'");
            var psSkript = WingetInstaller.InstallScript(@"C:\Temp\O'B\winget.msixbundle", new[] { @"C:\Temp\a.appx", @"C:\Temp\b c.appx" });
            Check("script: every dependency on its own, errors there not fatal",
                psSkript.Contains(@"@('C:\Temp\a.appx', 'C:\Temp\b c.appx')") && psSkript.Contains("try { Add-AppxPackage -Path $d } catch"), psSkript);
            Check("script: then the bundle, errors there lead to exit 1",
                psSkript.Contains(@"Add-AppxPackage -Path 'C:\Temp\O''B\winget.msixbundle' -ForceApplicationShutdown")
                && psSkript.IndexOf("foreach") < psSkript.IndexOf("msixbundle") && psSkript.Contains("exit 1"));
            Check("script: valid without dependencies (empty list)", WingetInstaller.InstallScript("b", Array.Empty<string>()).Contains("@()"));
            var kodiert = WingetInstaller.Encode("Write-Output 'Ä'");
            Check("EncodedCommand: UTF-16LE in Base64",
                System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(kodiert)) == "Write-Output 'Ä'");
        }

        Console.WriteLine("\n== Desktop screenshot: one image per monitor ==");
        {
            Check("Windows number from the device name", DesktopScreenshot.DisplayNumber(@"\\.\DISPLAY2") == 2
                && DesktopScreenshot.DisplayNumber(@"\\.\DISPLAY12") == 12 && DesktopScreenshot.DisplayNumber("") == 0
                && DesktopScreenshot.DisplayNumber("Monitor") == 0);

            // As at the user's: a 4K primary screen and a smaller one next to it.
            var haupt = new MonitorArea(0, 0, 3840, 2160, true, @"\\.\DISPLAY1");
            var neben = new MonitorArea(3840, 0, 1920, 1080, false, @"\\.\DISPLAY2");
            var zwei = DesktopScreenshot.PlanImages(new[] { neben, haupt });
            Check("two monitors: two images, by Windows number",
                zwei.Select(p => p.FileName).SequenceEqual(new[] { "Bildschirm-1-Hauptbildschirm.png", "Bildschirm-2.png" }),
                string.Join(", ", zwei.Select(p => p.FileName)));
            Check("every image has exactly the size of its monitor",
                zwei[0].Area.Width == 3840 && zwei[0].Area.Height == 2160 && zwei[1].Area.Width == 1920 && zwei[1].Area.Height == 1080);

            var einer = DesktopScreenshot.PlanImages(new[] { haupt });
            Check("one monitor: Bildschirm-1.png (without a suffix)", einer.Single().FileName == "Bildschirm-1.png", einer.Single().FileName);

            var hauptRechts = DesktopScreenshot.PlanImages(new[]
            {
                new MonitorArea(0, 0, 1920, 1080, true, @"\\.\DISPLAY2"),
                new MonitorArea(-1920, 0, 1920, 1080, false, @"\\.\DISPLAY1"),
            });
            Check("primary screen does not have to be number 1",
                hauptRechts.Select(p => p.FileName).SequenceEqual(new[] { "Bildschirm-1.png", "Bildschirm-2-Hauptbildschirm.png" }),
                string.Join(", ", hauptRechts.Select(p => p.FileName)));

            var ohneNummern = DesktopScreenshot.PlanImages(new[]
            {
                new MonitorArea(1920, 0, 1280, 1024, false, ""),
                new MonitorArea(-1280, 0, 1280, 1024, false, "x"),
                new MonitorArea(0, 0, 1920, 1080, true, ""),
            });
            Check("without Windows numbers: primary screen first, then from left to right",
                ohneNummern[0].Area.Primary && ohneNummern[1].Area.Left == -1280 && ohneNummern[2].Area.Left == 1920
                && ohneNummern[0].FileName == "Bildschirm-1-Hauptbildschirm.png",
                string.Join(", ", ohneNummern.Select(p => $"{p.FileName}@{p.Area.Left}")));
            var doppelt = DesktopScreenshot.PlanImages(new[]
            {
                new MonitorArea(0, 0, 10, 10, true, @"\\.\DISPLAY1"), new MonitorArea(10, 0, 10, 10, false, @"\\.\DISPLAY1"),
            });
            Check("duplicate number: counted up, no name twice",
                doppelt.Select(p => p.FileName).Distinct().Count() == 2);

            // Cropping: virtual screen 7 x 3 from (-3, 0); primary screen 4 x 3 at
            // (0, 0), a flat 3 x 1 to its left at (-3, 2).
            int vw = 7, vh = 3;
            var pix = new byte[vw * vh * 4];
            for (int i = 0; i < vw * vh; i++) { pix[i * 4] = (byte)i; pix[i * 4 + 1] = (byte)(100 + i); pix[i * 4 + 3] = 255; }
            var rechts = DesktopScreenshot.Crop(pix, vw, vh, 0 - (-3), 0, 4, 3, out var rw, out var rh);
            Check("section of the primary screen: 4 x 3", rw == 4 && rh == 3 && rechts.Length == 4 * 3 * 4);
            Check("section of the primary screen: the right pixels",
                rechts[0] == 3 && rechts[4 * 4] == 10 && rechts[(2 * 4 + 3) * 4] == 20 && rechts[1] == 103);
            var links = DesktopScreenshot.Crop(pix, vw, vh, 0, 2, 3, 1, out var lw, out var lh);
            Check("section of a flat monitor: 3 x 1, without the area above it",
                lw == 3 && lh == 1 && links[0] == 14 && links[4] == 15 && links[8] == 16);
            var rand = DesktopScreenshot.Crop(pix, vw, vh, 5, 1, 10, 10, out var randW, out var randH);
            Check("what sticks out over the edge is cut off", randW == 2 && randH == 2 && rand[0] == 12);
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
        var anwender = Path.Combine(root, "Users", "Anwender");
        Check("same profile is recognized (case, separators)",
            ProfileExcludes.SameFolder(anwender, anwender.ToUpperInvariant() + sep));
        Check("other profile is recognized",
            !ProfileExcludes.SameFolder(anwender, Path.Combine(root, "Users", "Techniker")));
        Check("subfolder is NOT the same profile",
            !ProfileExcludes.SameFolder(anwender, Path.Combine(anwender, "Desktop")));
        Check("Max is not Maximilian",
            !ProfileExcludes.SameFolder(Path.Combine(root, "Users", "Max"), Path.Combine(root, "Users", "Maximilian")));
        Check("an empty value is not a profile", !ProfileExcludes.SameFolder("", anwender));

        Check("black image is recognized", DesktopScreenshot.IsBlank(new byte[4 * 5000]));
        var fastSchwarz = new byte[4 * 5000]; fastSchwarz[2] = 200;    // one red pixel
        Check("a single bright pixel is enough if it lies in the sample",
            !DesktopScreenshot.IsBlank(fastSchwarz));
        Check("noise just above black still counts as black",
            DesktopScreenshot.IsBlank(Enumerable.Repeat((byte)5, 4 * 100).ToArray()));
        Check("ordinary image is not black", !DesktopScreenshot.IsBlank(klein));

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
            var deutsch = new[]
            {
                @"2026/11/10 20:15:31 FEHLER 2 (0x00000002) Datei wird kopiert C:\Users\Anwender\AppData\Roaming\discord\Local Storage\leveldb\012884.log",
                "Das System kann die angegebene Datei nicht finden.",
                "Fehler: Die maximale Anzahl von Wiederholungsversuchen wurde überschritten.",
            };
            Check("German block: all three lines stay out of the log", deutsch.All(s.Swallow));
            Check("the file is counted, with its path", s.Count == 1 && s.Paths[0].Path.EndsWith(@"leveldb\012884.log"), s.Count.ToString());
            Check("the reason is remembered for error 2", s.ReasonByCode.TryGetValue(2, out var g2) && g2 == "Das System kann die angegebene Datei nicht finden.");

            var englisch = new[]
            {
                @"2026/11/10 20:15:32 ERROR 32 (0x00000020) Copying File C:\Users\Anwender\AppData\Local\Discord\app.log",
                "The process cannot access the file because it is being used by another process.",
                "ERROR: RETRY LIMIT EXCEEDED.",
            };
            Check("English block: the same", englisch.All(s.Swallow));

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

            var kurz = s.Summary("AppData", @"G:\DASI_PC\AppData-nicht-gesichert.txt", De);
            Check("summary: header line with the count", kurz.StartsWith("[WARNUNG] AppData: 4 Dateien nicht gesichert"), kurz.Split('\n')[0]);
            Check("summary: one line per error kind, the most frequent first",
                kurz.Split('\n').Length == 5 && kurz.Split('\n')[1].Contains("2 × Fehler 32"), kurz);
            Check("summary: names the list", kurz.Contains(@"G:\DASI_PC\AppData-nicht-gesichert.txt"));
            Check("summary does not count as a failure", !ActionOutcome.IsErrorLine(kurz));
            Check("English: [WARNING]", s.Summary("AppData", null, En).StartsWith("[WARNING] AppData: 4 files not backed up"));

            var liste = s.ListText("AppData", new DateTime(2026, 11, 10, 20, 15, 0), De);
            Check("list: every file is in it",
                s.Paths.All(p => liste.Contains(p.Path)) && liste.Contains(@"leveldb\012884.log"));
            Check("list: by error kind, with reason and count",
                liste.Contains("Fehler 32 - The process cannot access the file") && liste.Contains("(2 Dateien)"));
            Check("list: date and source", liste.Contains("10.11.2026 20:15") && liste.Contains(@"C:\Users\Anwender\AppData"));

            // Many files: thousands separator, limit for the remembered paths.
            var viele = new RobocopySkips(@"C:\U\AppData");
            for (int i = 0; i < 1234; i++)
            {
                viele.Swallow($@"2026/11/10 20:16:00 FEHLER 32 (0x00000020) Datei wird kopiert C:\U\AppData\f{i}.log");
                viele.Swallow("Der Prozess kann nicht auf die Datei zugreifen.");
                viele.Swallow("FEHLER: Die maximale Anzahl von Wiederholungsversuchen wurde überschritten.");
            }
            Check("1.234 Dateien: German with a period", viele.Summary("AppData", null, De).Contains("1.234 Dateien"));
            Check("1,234 files: English with a comma", viele.Summary("AppData", null, En).Contains("1,234 files"));
        }

        Console.WriteLine("\n== robocopy when writing back: locked files in the profile ==");
        {
            // The lines from the log of 2026-11-18: robocopy names the path in the
            // BACKUP, the locked file is the one in the profile.
            const string wurzel = @"C:\DASI_DESKTOP-6SLTVM2_18_11_2026\Benutzerprofil\AppData";
            var z = new RobocopySkips(wurzel, zurueck: true);
            var bloecke = new[]
            {
                @"Local\Microsoft\Edge\User Data\GrShaderCache\data_3",
                @"Local\Microsoft\Edge\User Data\Default\EdgeHubAppUsage\EdgeHubAppUsageSQLite.db",
                @"Local\Packages\MicrosoftWindows.Client.CBS_cw5n1h2txyewy\LocalState\EBWebView\Default\Login Data",
            };
            bool alleGeschluckt = true;
            foreach (var rel in bloecke)
            {
                alleGeschluckt &= z.Swallow($@"2026/11/18 20:44:06 FEHLER 32 (0x00000020) Folgende Datei wird kopiert {wurzel}\{rel}");
                alleGeschluckt &= z.Swallow("Der Prozess kann nicht auf die Datei zugreifen, da sie von einem anderen Prozess verwendet wird.");
                alleGeschluckt &= z.Swallow("Fehler: Die maximale Anzahl von Wiederholungsversuchen wurde überschritten.");
            }
            Check("writing back: every block stays out of the log", alleGeschluckt);
            Check("writing back: counted and expected", z.Count == 3 && z.AllExpected && z.OtherErrors == 0 && z.IsRestore);
            var zKurz = z.Summary("AppData", @"C:\DASI_DESKTOP-6SLTVM2_18_11_2026\" + RobocopySkips.RestoreListFileName, De);
            Check("writing back: \"nicht zurückgeschrieben\" instead of \"nicht gesichert\"",
                zKurz.StartsWith("[WARNUNG] AppData: 3 Dateien nicht zurückgeschrieben") && !zKurz.Contains("gesichert"), zKurz.Split('\n')[0]);
            Check("writing back: explains that the existing version stays", zKurz.Contains("vorhandene Fassung"));
            Check("writing back: list of its own", zKurz.Contains("AppData-nicht-wiederhergestellt.txt")
                && RobocopySkips.RestoreListFileName != RobocopySkips.ListFileName);
            Check("writing back: does not count as a failure", !ActionOutcome.IsErrorLine(zKurz));
            Check("writing back in English", z.Summary("AppData", null, En).StartsWith("[WARNING] AppData: 3 files not restored"));
            var zListe = z.ListText("AppData", new DateTime(2026, 11, 18, 20, 44, 0), De);
            Check("writing back: list with a heading and all paths",
                zListe.Contains("nicht zurückgeschrieben werden konnten") && zListe.Contains("Wiederherstellung vom 18.11.2026 20:44")
                && bloecke.All(b => zListe.Contains(b)), zListe.Split('\n')[0]);
            Check("backup keeps the old wording", !new RobocopySkips(wurzel).IsRestore
                && new RobocopySkips(wurzel).Summary("AppData", null, De).Contains("nicht gesichert"));

            // With /R:1 (restore), robocopy reports a locked file TWICE: first with
            // the announcement of the next attempt, then for good - as seen on the
            // Windows runner.
            var w = new RobocopySkips(@"C:\S\AppData", zurueck: true);
            var zweimal = new[]
            {
                @"2026/11/18 20:01:39 ERROR 32 (0x00000020) Copying File C:\S\AppData\Roaming\a\000003.log",
                "The process cannot access the file because it is being used by another process.",
                "Waiting 1 seconds... Retrying...",
                @"2026/11/18 20:01:40 ERROR 32 (0x00000020) Copying File C:\S\AppData\Roaming\a\000003.log",
                "The process cannot access the file because it is being used by another process.",
                "ERROR: RETRY LIMIT EXCEEDED.",
            };
            Check("retry: all six lines stay out of the log", zweimal.All(w.Swallow));
            Check("retry: the file counts once", w.Count == 1 && w.Paths.Count == 1 && w.CountByCode[32] == 1,
                $"{w.Count} / {w.Paths.Count}");
            var klappt = new RobocopySkips(@"C:\S\AppData", zurueck: true);
            Check("retry succeeds: header, reason and announcement swallowed",
                klappt.Swallow(@"2026/11/18 20:01:39 FEHLER 32 (0x00000020) Folgende Datei wird kopiert C:\S\AppData\b.db")
                && klappt.Swallow("Der Prozess kann nicht auf die Datei zugreifen, da sie von einem anderen Prozess verwendet wird.")
                && klappt.Swallow("Wartezeit: 1 Sekunden... Wiederholung..."));
            Check("retry succeeds: the file does NOT count as skipped",
                klappt.Count == 0 && klappt.Paths.Count == 0 && klappt.CountByCode.Count == 0 && !klappt.Swallow("\t  Neuer       \t\t  12\tC:\\S\\AppData\\b.db"));

            // Log of 2026-11-18, 21:11: 32 copy threads whose messages interleave -
            // in between, the tool's locked executable on the desktop (outside
            // AppData).
            const string sp = @"C:\DASI_DESKTOP-6SLTVM2_18_11_2026\Benutzerprofil";
            var v = new RobocopySkips(sp + @"\AppData", zurueck: true);
            const string gesperrtDe = "Der Prozess kann nicht auf die Datei zugreifen, da sie von einem anderen Prozess verwendet wird.";
            var protokoll = new (string Line, bool Swallow)[]
            {
                (@"2026/11/18 21:11:55 FEHLER 32 (0x00000020) Folgende Datei wird kopiert " + sp + @"\AppData\Local\a\data_0", true),
                (@"2026/11/18 21:11:55 FEHLER 1920 (0x00000780) Folgende Datei wird kopiert " + sp + @"\AppData\Local\Microsoft\WindowsApps\winget.exe", true),
                (@"2026/11/18 21:11:55 FEHLER 32 (0x00000020) Folgende Datei wird kopiert " + sp + @"\Desktop\WindowsDaSiTool.exe", false),
                (gesperrtDe, true),                                          // reason for data_0
                ("Das System kann auf die Datei nicht zugreifen.", true),     // reason for winget.exe
                (gesperrtDe, false),                                         // reason for the executable - stays visible
                ("Fehler: Die maximale Anzahl von Wiederholungsversuchen wurde überschritten.", true),
                ("Fehler: Die maximale Anzahl von Wiederholungsversuchen wurde überschritten.", true),
                ("Wartezeit: 1 Sekunden... Wiederholung...", false),        // executable, a second attempt follows
                (@"2026/11/18 21:11:56 FEHLER 32 (0x00000020) Folgende Datei wird kopiert " + sp + @"\Desktop\WindowsDaSiTool.exe", false),
                (gesperrtDe, false),
                ("Fehler: Die maximale Anzahl von Wiederholungsversuchen wurde überschritten.", false),
                (@"2026/11/18 21:11:56 FEHLER 1224 (0x000004C8) Folgende Datei wird kopiert " + sp + @"\AppData\Local\b\c.dll", true),
                ("Der Vorgang ist bei einer Datei mit einem geöffneten Bereich, der einem Benutzer zugeordnet ist, nicht anwendbar.", true),
                ("Fehler: Die maximale Anzahl von Wiederholungsversuchen wurde überschritten.", true),
                ("------------------------------------------------------------------------------", false),
                ("Verzeich.:      3609      3598      3556         0         0        96", false),
            };
            var falsch = protokoll.Where(x => v.Swallow(x.Line) != x.Swallow).Select(x => x.Line).ToList();
            Check("interleaved messages: AppData swallowed, program file and summary visible", falsch.Count == 0, string.Join(" || ", falsch));
            Check("interleaved messages: three files in AppData, the program file counts as another error",
                v.Count == 3 && v.OtherErrors == 2, $"{v.Count} / {v.OtherErrors}");
            Check("interleaved messages: reasons assigned correctly",
                v.ReasonByCode[32] == gesperrtDe && v.ReasonByCode[1920] == "Das System kann auf die Datei nicht zugreifen."
                && v.ReasonByCode[1224].StartsWith("Der Vorgang ist bei einer Datei"));
            Check("error 1224 (mapped file of a running program) is expected like 32", v.AllExpected
                && RobocopySkips.Expected.Contains(1224));
            Check("access denied stays a real error", !RobocopySkips.Expected.Contains(5));
        }

        Console.WriteLine("\n== Exclusion list: caches and machine-bound state ==");
        {
            var ap = Path.Combine(root, "ausschluss", "Anwender");
            var mit = ProfileExcludes.Build(ap, includeAppData: true);
            bool Contains(string rel) => mit.Contains(Path.Combine(ap, rel), StringComparer.OrdinalIgnoreCase);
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
            var zielP = Path.Combine(root, "selbst", "Users", "Anwender123");
            var sichP = Path.Combine(root, "selbst", "DASI", "Benutzerprofil");
            Check("running tool in the target profile: the same place in the backup",
                ProfileExcludes.RunningProgramInBackup(zielP, sichP, Path.Combine(zielP, "Desktop", "WindowsDaSiTool.exe"))
                == Path.Combine(sichP, "Desktop", "WindowsDaSiTool.exe"));
            Check("running tool outside the profile: nothing to leave out",
                ProfileExcludes.RunningProgramInBackup(zielP, sichP, Path.Combine(root, "selbst", "USB", "WindowsDaSiTool.exe")) is null
                && ProfileExcludes.RunningProgramInBackup(zielP, sichP, Path.Combine(root, "selbst", "Users", "Anwender1234", "x.exe")) is null
                && ProfileExcludes.RunningProgramInBackup(zielP, sichP, null) is null);
            Check("no duplicates", mit.Count == mit.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }

        Console.WriteLine("\n== winget: return values and output ==");
        {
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

            // That is how the output arrived: progress spinner and a line full of
            // spaces, overwritten by carriage returns.
            var roh = "   - \r   \\ \r   | \r   / \r" + new string(' ', 120) + "\r"
                      + "An unexpected error occurred while executing the command:\r\n"
                      + "0x8a150009 : Cannot write to index; it is a higher schema version\r\n";
            var meldung = WingetErrors.LastMessage(roh);
            Check("output: only the message, without spinner and blank lines",
                meldung == "An unexpected error occurred while executing the command: | 0x8a150009 : Cannot write to index; it is a higher schema version",
                meldung);
            Check("output: progress bars drop out",
                WingetErrors.LastMessage("Gefunden Firefox [Mozilla.Firefox.de]\n  ██████████████▒▒▒▒▒▒  40.0 MB / 70.1 MB\nInstallation fehlgeschlagen mit Exitcode: 1603\n")
                == "Gefunden Firefox [Mozilla.Firefox.de] | Installation fehlgeschlagen mit Exitcode: 1603");
            Check("output: empty stays empty", WingetErrors.LastMessage("") == "" && WingetErrors.LastMessage(" \r - \r\n") == "");

            var ordner = new[]
            {
                @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.9.25200.0_x64__8wekyb3d8bbwe",
                @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.26.430.0_x64__8wekyb3d8bbwe",
                @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.21.10120.0_x64__8wekyb3d8bbwe",
            };
            var sortiert = WingetErrors.NewestFirst(ordner);
            Check("App Installer: newest version first (1.26 before 1.21 before 1.9)",
                sortiert[0].Contains("_1.26.") && sortiert[1].Contains("_1.21.") && sortiert[2].Contains("_1.9."), string.Join(" ", sortiert.Select(Path.GetFileName)));
            Check("App Installer: version from the folder name", WingetErrors.FolderVersion(ordner[1]) == new Version(1, 26, 430, 0)
                && WingetErrors.FolderVersion(@"C:\x\Microsoft.DesktopAppInstaller_kaputt") is null);
        }

        Console.WriteLine("\n== Desktop icons: turning system icons on ==");
        {
            const string dieserPc = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
            const string benutzer = "::{59031a47-3f72-44a7-89c5-5595fe6b30ee}";
            const string papierkorb = "::{645FF040-5081-101B-9F08-00AA002F954E}";
            Check("ID of a system icon", DesktopIcons.SystemIconId(dieserPc) == "{20D04FE0-3AEA-1069-A2D8-08002B30309D}"
                && DesktopIcons.SystemIconId(benutzer) == "{59031A47-3F72-44A7-89C5-5595FE6B30EE}");
            Check("files and unknown IDs are not system icons", DesktopIcons.SystemIconId("Firefox.lnk") is null
                && DesktopIcons.SystemIconId("::{00000000-0000-0000-0000-000000000000}") is null);

            // As in the log: the old desktop had "This PC" and the user folder
            // ("Anwender"), the new one only the Recycle Bin.
            var alt = new DesktopLayout
            {
                Width = 1920, Height = 1080,
                Icons = { new(dieserPc, "Dieser PC", 10, 10), new(benutzer, "Anwender", 10, 110), new(papierkorb, "Papierkorb", 10, 210), new("Firefox.lnk", "Firefox", 10, 310) }
            };
            var neuDesk = new TestDesktop(1920, 1080, autoAnordnen: false, raster: true, new DesktopIcon(papierkorb, "Papierkorb", 5, 5));
            Check("missing system icons: exactly the two", DesktopIcons.MissingSystemIcons(alt, neuDesk.Icons())
                .SequenceEqual(new[] { "{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "{59031A47-3F72-44A7-89C5-5595FE6B30EE}" }));

            // After switching on, Explorer shows them - here: at the next look.
            List<string>? angefragt = null;
            DesktopIcons.OpenDesktop = () => neuDesk;
            var ergSys = DesktopIcons.Restore(alt, TimeSpan.FromSeconds(8), k =>
            {
                angefragt = k.ToList();
                neuDesk.AddedLater = (0, new DesktopIcon(dieserPc, "Dieser PC", 100, 100));
                neuDesk.Add(new DesktopIcon(benutzer.ToUpperInvariant(), "Anwender123", 100, 200));
                return true;
            });
            Check("turning on: called with the missing IDs", angefragt?.Count == 2, string.Join(", ", angefragt ?? new()));
            Check("turning on: desktop refreshed afterwards", neuDesk.Log.Contains("aktualisieren"));
            Check("turning on: reported", ergSys.TurnedOn?.Count == 2);
            Check("user folder has a different name here (Anwender123) - matched anyway, through the ID",
                neuDesk.PositionOf(benutzer.ToUpperInvariant()) == (10, 110));
            Check("This PC to its place", neuDesk.PositionOf(dieserPc) == (10, 10));
            Check("only Firefox still missing", ergSys.Missing.Count == 1 && ergSys.Missing[0].Name == "Firefox.lnk",
                string.Join(", ", ergSys.Missing.Select(f => f.Name)));

            // Where do the missing icons come from? Firefox.lnk is in the backup's
            // desktop folder, "Finalisierung.lnk" is not - it was on the public
            // desktop.
            var sichDesktop = Path.Combine(root, "herkunft", "Benutzerprofil", "Desktop");
            Directory.CreateDirectory(sichDesktop);
            File.WriteAllText(Path.Combine(sichDesktop, "Firefox.lnk"), "x");
            var fehlendeH = new List<DesktopIcon> { new("Firefox.lnk", "Firefox", 1, 1), new("Finalisierung.lnk", "Finalisierung", 2, 2), new(dieserPc, "Dieser PC", 3, 3) };
            var (imProfil, fremd) = DesktopIcons.ByOrigin(fehlendeH, sichDesktop);
            Check("origin: file in the desktop folder of the backup comes with the profile",
                imProfil.Select(f => f.Name).SequenceEqual(new[] { "Firefox.lnk", dieserPc }));
            Check("origin: not in the profile (public desktop)", fremd.Count == 1 && fremd[0].Name == "Finalisierung.lnk");
            var (ohneOrdner, ohneFremd) = DesktopIcons.ByOrigin(fehlendeH, Path.Combine(root, "herkunft", "gibt-es-nicht"));
            Check("origin: without a profile in the backup everything counts as the profile", ohneOrdner.Count == 3 && ohneFremd.Count == 0);

            var nochmal = DesktopIcons.Restore(alt, TimeSpan.Zero, k => throw new InvalidOperationException("must not happen"));
            Check("if all system icons are there, nothing is turned on", nochmal.TurnedOn is null);
            var ohne = new TestDesktop(1920, 1080, false, true);
            DesktopIcons.OpenDesktop = () => ohne;
            var ergOhne = DesktopIcons.Restore(alt, TimeSpan.Zero, k => false);
            Check("if turning on fails, nothing is listed as turned on", ergOhne.TurnedOn is null && ergOhne.Missing.Count == 4);
            DesktopIcons.OpenDesktop = () => OperatingSystem.IsWindows() ? ExplorerDesktop.Open() : throw new PlatformNotSupportedException();
        }

        Console.WriteLine("\n== Checking the browser profile after writing back ==");
        {
            // Like Chrome: "Local State" at the top, two profiles with Preferences & co.
            var sicherungCh = Path.Combine(root, "abgleich", "Chrome-Profil");
            void WriteFileUnder(string basis, string rel, string inhalt)
            {
                var f = Path.Combine(basis, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(f)!);
                File.WriteAllText(f, inhalt);
            }
            WriteFileUnder(sicherungCh, "Local State", "{\"profile\":{\"last_used\":\"Profile 1\",\"info_cache\":{}}, \"os_crypt\":{}}");
            WriteFileUnder(sicherungCh, Path.Combine("Default", "Preferences"), new string('d', 4000));
            WriteFileUnder(sicherungCh, Path.Combine("Default", "Bookmarks"), new string('b', 900));
            WriteFileUnder(sicherungCh, Path.Combine("Profile 1", "Preferences"), new string('p', 5000));
            WriteFileUnder(sicherungCh, Path.Combine("Profile 1", "History"), new string('h', 20000));
            WriteFileUnder(sicherungCh, Path.Combine("Crowd Deny", "1.0", "manifest.json"), "x");
            Check("profiles detected: Default and Profile 1 (not \"Crowd Deny\")",
                ProfileComparison.Profiles(sicherungCh).SequenceEqual(new[] { "Default", "Profile 1" }),
                string.Join(", ", ProfileComparison.Profiles(sicherungCh)));

            // Copied completely.
            var zielUd = Path.Combine(root, "abgleich", "User Data");
            foreach (var f in Directory.GetFiles(sicherungCh, "*", SearchOption.AllDirectories))
                WriteFileUnder(zielUd, Path.GetRelativePath(sicherungCh, f), File.ReadAllText(f));
            Check("complete: no difference", ProfileComparison.Differences(sicherungCh, zielUd).Count == 0,
                string.Join(", ", ProfileComparison.Differences(sicherungCh, zielUd)));

            // As on 2026-11-19: Chrome was running and, when it exited, wrote a fresh
            // "Local State" and "Preferences" over the restored profile.
            File.WriteAllText(Path.Combine(zielUd, "Local State"), "{\"profile\":{}}");
            File.WriteAllText(Path.Combine(zielUd, "Profile 1", "Preferences"), "{}");
            File.Delete(Path.Combine(zielUd, "Default", "Bookmarks"));
            var abw = ProfileComparison.Differences(sicherungCh, zielUd);
            Check("overwritten: Local State, Preferences and missing bookmarks are detected",
                abw.Contains("Local State") && abw.Contains(Path.Combine("Profile 1", "Preferences"))
                && abw.Contains(Path.Combine("Default", "Bookmarks")) && abw.Count == 3, string.Join(", ", abw));
            Check("files that were not backed up do not count", !abw.Contains(Path.Combine("Default", "History")));

            // Firefox: profiles.ini and Profiles\xxxx.default-release\prefs.js
            var ff = Path.Combine(root, "abgleich", "Firefox-Profil");
            WriteFileUnder(ff, "profiles.ini", "[Profile0]\nPath=Profiles/abcd.default-release\n");
            WriteFileUnder(ff, Path.Combine("Profiles", "abcd.default-release", "prefs.js"), "user_pref(\"a\", 1);");
            WriteFileUnder(ff, Path.Combine("Profiles", "abcd.default-release", "places.sqlite"), new string('s', 3000));
            Check("Firefox: profile under Profiles detected",
                ProfileComparison.Profiles(ff).SequenceEqual(new[] { Path.Combine("Profiles", "abcd.default-release") }));
            var ffZiel = Path.Combine(root, "abgleich", "Firefox");
            Check("Firefox: empty target - all important files missing",
                ProfileComparison.Differences(ff, ffZiel).Count == 3, string.Join(", ", ProfileComparison.Differences(ff, ffZiel)));
            Check("without a backup: nothing to compare", ProfileComparison.Differences(Path.Combine(root, "abgleich", "fehlt"), ffZiel).Count == 0);
        }

        Console.WriteLine("\n== Wallpaper: solid color ==");
        {
            Check("read the color from the registry", Wallpaper.ReadColor("0 99 177") == ((byte)0, (byte)99, (byte)177)
                && Wallpaper.ReadColor("  255 255 255 ") == ((byte)255, (byte)255, (byte)255));
            Check("invalid colors are rejected", Wallpaper.ReadColor("256 0 0") is null && Wallpaper.ReadColor("0,99,177") is null
                && Wallpaper.ReadColor("") is null && Wallpaper.ReadColor(null) is null && Wallpaper.ReadColor("1 2") is null);
            var blau = ((byte)0, (byte)99, (byte)177);
            Check("color back into registry form", Wallpaper.ColorText(blau) == "0 99 177");
            Check("color as hex", Wallpaper.Hex(blau) == "#0063B1", Wallpaper.Hex(blau));
            Check("COLORREF for SetSysColors (0x00BBGGRR)", Wallpaper.ColorRef(blau) == 0xB16300, Wallpaper.ColorRef(blau).ToString("X6"));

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
                   kWebp = { 0x52, 0x49, 0x46, 0x46, 1, 2, 3, 4, 0x57, 0x45, 0x42, 0x50 }, kSonst = { 1, 2, 3, 4 };
            Check("image type from the first bytes",
                Wallpaper.ImageExtension(kJpg) == ".jpg" && Wallpaper.ImageExtension(kPng) == ".png" && Wallpaper.ImageExtension(kBmp) == ".bmp"
                && Wallpaper.ImageExtension(kGif) == ".gif" && Wallpaper.ImageExtension(kWebp) == ".webp"
                && Wallpaper.ImageExtension(kSonst) is null && Wallpaper.ImageExtension(ReadOnlySpan<byte>.Empty) is null);
            Check("name: the cache becomes Hintergrundbild.<extension>",
                Wallpaper.BackupName(@"C:\Users\A\AppData\Roaming\Microsoft\Windows\Themes\TranscodedWallpaper", kJpg) == "Hintergrundbild.jpg"
                && Wallpaper.BackupName(@"C:\Users\A\AppData\Roaming\Microsoft\Windows\Themes\TranscodedWallpaper", kPng) == "Hintergrundbild.png"
                && Wallpaper.BackupName(@"C:\Users\A\AppData\Roaming\Microsoft\Windows\Themes\CachedFiles\CachedImage_1920_1080_POS4.jpg", kJpg) == "Hintergrundbild.jpg"
                && Wallpaper.BackupName(@"D:\DASI\Design\TranscodedWallpaper", kSonst) == "Hintergrundbild.jpg");
            Check("name: an ordinary image keeps its name, without an extension it gets the right one",
                Wallpaper.BackupName(@"C:\Users\A\Pictures\Urlaub.jpg", kJpg) == "Urlaub.jpg"
                && Wallpaper.BackupName(@"C:\Users\A\Pictures\Urlaub.jpeg", kPng) == "Urlaub.jpeg"
                && Wallpaper.BackupName(@"C:\x\Bild", kPng) == "Bild.png"
                && Wallpaper.BackupName(@"C:\x\Bild", kSonst) == "Bild");

            // Saved and read back.
            var hg = Path.Combine(root, "hintergrund", "Hintergrundbild");
            Directory.CreateDirectory(hg);
            Wallpaper.Save(hg, new WallpaperSetting { Kind = "Volltonfarbe", Color = "0 99 177" });
            var gelesen = Wallpaper.Load(hg);
            Check("Hintergrund.json: solid color read again", Wallpaper.IsSolidColor(gelesen) && gelesen!.Color == "0 99 177");
            Check("image setting is not a solid color",
                !Wallpaper.IsSolidColor(new WallpaperSetting { Kind = "Bild", Color = "0 0 0", Style = "10" }));
            Check("older backup without Hintergrund.json", Wallpaper.Load(Path.Combine(root, "hintergrund", "fehlt")) is null);
            File.WriteAllText(Path.Combine(root, "hintergrund", "kaputt.json"), "{");
            Directory.CreateDirectory(Path.Combine(root, "hintergrund", "kaputt"));
            File.WriteAllText(Path.Combine(root, "hintergrund", "kaputt", WallpaperSetting.FileName), "{ kaputt");
            Check("broken Hintergrund.json: null instead of a crash", Wallpaper.Load(Path.Combine(root, "hintergrund", "kaputt")) is null);

            // Availability: a backup that contains only the color.
            AppCatalog.HasWifiAdapter = () => true;
            var nurFarbe = Path.Combine(root, "hintergrund");
            Check("restore: a solid color alone enables the item",
                AppCatalog.ForRestore(BackupItem.Design, nurFarbe) is null, AppCatalog.ForRestore(BackupItem.Design, nurFarbe)?.De);
            var leerHg = Path.Combine(root, "hintergrund-leer");
            Directory.CreateDirectory(Path.Combine(leerHg, "Benutzerprofil"));
            Check("restore: locked without wallpaper and design settings, with a reason",
                AppCatalog.ForRestore(BackupItem.Design, leerHg)?.De == "Die gewählte Sicherung enthält kein Design (weder Hintergrund noch Design-Einstellungen).",
                AppCatalog.ForRestore(BackupItem.Design, leerHg)?.De);
        }

        Console.WriteLine("\n== Windows theme file (Custom.theme) ==");
        {
            // This is what it looked like at the user's (shortened): at sign-in,
            // Windows wrote Background=0 0 0 back into the registry.
            const string thema = "; Copyright © Microsoft Corp.\r\n\r\n[Theme]\r\nDisplayName=Benutzerdefiniert\r\nSetLogonBackground=0\r\n\r\n"
                + "[Control Panel\\Cursors]\r\nArrow=%SystemRoot%\\cursors\\aero_arrow.cur\r\nDefaultValue=Windows Default\r\n\r\n"
                + "[Control Panel\\Desktop]\r\nWallpaper=%SystemRoot%\\web\\wallpaper\\Windows\\img0.jpg\r\nTileWallpaper=0\r\nWallpaperStyle=10\r\n\r\n"
                + "[VisualStyles]\r\nPath=%ResourceDir%\\Themes\\Aero\\Aero.msstyles\r\nColorStyle=NormalColor\r\nAutoColorization=0\r\nColorizationColor=0XC40078D4\r\nSystemMode=Light\r\nAppMode=Light\r\n\r\n"
                + "[Slideshow]\r\nInterval=1800000\r\nShuffle=1\r\n\r\n"
                + "[Control Panel\\Colors]\r\nBackground=0 0 0\r\n";
            var farbe = ThemeFile.ForColor(thema, ((byte)107, (byte)105, (byte)214));
            Check("solid color: Background in [Control Panel\\Colors] replaced", ThemeFile.Read(farbe, ThemeFile.ColorsSection, "Background") == "107 105 214");
            Check("solid color: image stays (like the Settings app), no slideshow",
                ThemeFile.Read(farbe, ThemeFile.DesktopSection, "Wallpaper") == @"%SystemRoot%\web\wallpaper\Windows\img0.jpg"
                && !farbe.Contains("[Slideshow]") && !farbe.Contains("Interval="));
            Check("solid color: everything else unchanged, line endings CRLF",
                farbe.Contains("DisplayName=Benutzerdefiniert\r\n") && farbe.Contains("ColorizationColor=0XC40078D4") && farbe.Contains("TileWallpaper=0")
                && !farbe.Replace("\r\n", "").Contains('\n') && farbe.EndsWith("\r\n"));
            var bild = ThemeFile.ForImage(thema, @"C:\Users\Anwender\Pictures\Urlaub.jpg",
                new WallpaperSetting { Style = "6", Tile = "0", Color = "0 99 177" });
            Check("image: path, fit mode and border color entered",
                ThemeFile.Read(bild, ThemeFile.DesktopSection, "Wallpaper") == @"C:\Users\Anwender\Pictures\Urlaub.jpg"
                && ThemeFile.Read(bild, ThemeFile.DesktopSection, "WallpaperStyle") == "6"
                && ThemeFile.Read(bild, ThemeFile.ColorsSection, "Background") == "0 99 177" && !bild.Contains("[Slideshow]"));
            Check("WallpaperStyle is not Wallpaper (key compared exactly)",
                ThemeFile.Read(ThemeFile.Set(thema, ThemeFile.DesktopSection, "Wallpaper", "x"), ThemeFile.DesktopSection, "WallpaperStyle") == "10");
            var ohneFarben = ThemeFile.ForColor("[Theme]\nDisplayName=x\n", ((byte)1, (byte)2, (byte)3));
            Check("missing sections are created (LF stays LF)",
                ThemeFile.Read(ohneFarben, ThemeFile.ColorsSection, "Background") == "1 2 3" && ohneFarben.Contains("\n[Control Panel\\Colors]\nBackground=1 2 3\n") && !ohneFarben.Contains('\r'), ohneFarben);
            var neuerSchluessel = ThemeFile.Set("[A]\r\nx=1\r\n\r\n[B]\r\ny=2\r\n", "A", "z", "3");
            Check("new key at the end of its section, before the blank line", neuerSchluessel == "[A]\r\nx=1\r\nz=3\r\n\r\n[B]\r\ny=2\r\n", neuerSchluessel);
            var eigenes = ThemeFile.ForApplying("[Theme]\r\nDisplayName=@%SystemRoot%\\x.dll,-1\r\nThemeId={1234}\r\nSetLogonBackground=0\r\n\r\n[Control Panel\\Desktop]\r\nWallpaper=a.jpg\r\n", "Design aus der Sicherung (DaSi)");
            Check("for applying: name of its own, without ThemeId, the rest stays",
                ThemeFile.Read(eigenes, "Theme", "DisplayName") == "Design aus der Sicherung (DaSi)" && ThemeFile.Read(eigenes, "Theme", "ThemeId") is null
                && eigenes.Contains("SetLogonBackground=0\r\n") && ThemeFile.Read(eigenes, ThemeFile.DesktopSection, "Wallpaper") == "a.jpg", eigenes);
            var lilaW = ((byte)107, (byte)105, (byte)214);
            var ohneBild = ThemeFile.ForRestore(ThemeFile.Set(thema, ThemeFile.DesktopSection, "Wallpaper", ""), "x", lilaW, null, null, Array.Empty<DesignEntry>());
            var blick = ThemeFile.ForRestore(ThemeFile.Set(thema, ThemeFile.DesktopSection, "Wallpaper",
                @"C:\Windows\SystemApps\MicrosoftWindows.Client.CBS_cw5n1h2txyewy\DesktopSpotlight\Assets\Images\image_2.jpg"), "x", lilaW, null, null, Array.Empty<DesignEntry>());
            var mitBild = ThemeFile.ForRestore(thema, "x", lilaW, null, null, Array.Empty<DesignEntry>());
            Check("restore, solid color: color in, empty image and Spotlight image replaced by img0, existing image stays",
                ThemeFile.Read(ohneBild, ThemeFile.ColorsSection, "Background") == "107 105 214"
                && ThemeFile.Read(ohneBild, ThemeFile.DesktopSection, "Wallpaper") == ThemeFile.FallbackImage
                && ThemeFile.Read(blick, ThemeFile.DesktopSection, "Wallpaper") == ThemeFile.FallbackImage
                && ThemeFile.Read(mitBild, ThemeFile.DesktopSection, "Wallpaper") == @"%SystemRoot%\web\wallpaper\Windows\img0.jpg"
                && ThemeFile.Read(mitBild, "Theme", "DisplayName") == "x" && !mitBild.Contains("[Slideshow]"));
            var wiederBild = ThemeFile.ForRestore(thema, "x", null, @"C:\Users\A\Pictures\Urlaub.jpg", new WallpaperSetting { Style = "6" },
                new[] { new DesignEntry { Group = "Farben", Key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", Name = "SystemUsesLightTheme", Kind = "DWord", Value = "0" } });
            Check("restore, image: path, fit mode and light/dark in",
                ThemeFile.Read(wiederBild, ThemeFile.DesktopSection, "Wallpaper") == @"C:\Users\A\Pictures\Urlaub.jpg"
                && ThemeFile.Read(wiederBild, ThemeFile.DesktopSection, "WallpaperStyle") == "6"
                && ThemeFile.Read(wiederBild, ThemeFile.VisualStylesSection, "SystemMode") == "Dark");
            Check("case of section and key does not matter",
                ThemeFile.Read("[control panel\\COLORS]\r\nbackground = 9 9 9\r\n", ThemeFile.ColorsSection, "Background") == "9 9 9");

            var design = ThemeFile.ForDesign(thema, new[]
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
            foreach (var (name, kod) in new (string, System.Text.Encoding)[]
            {
                ("utf16", new System.Text.UnicodeEncoding(false, true)), ("utf8", new System.Text.UTF8Encoding(true)), ("ascii", System.Text.Encoding.ASCII),
            })
            {
                var thDatei = Path.Combine(dd, name + ".theme");
                var thStart = "[Control Panel\\Colors]\r\nBackground=0 0 0\r\n";
                File.WriteAllBytes(thDatei, kod.GetPreamble().Concat(kod.GetBytes(thStart)).ToArray());
                var (gelesen, erkannt) = ThemeFile.ReadFile(thDatei);
                ThemeFile.WriteFile(thDatei, ThemeFile.ForColor(gelesen, ((byte)107, (byte)105, (byte)214)), erkannt);
                var thBytes = File.ReadAllBytes(thDatei);
                var bomGleich = thBytes.Take(kod.GetPreamble().Length).SequenceEqual(kod.GetPreamble());
                var (wieder, _) = ThemeFile.ReadFile(thDatei);
                Check($"encoding {name}: detected, written back the same, readable",
                    gelesen == thStart && bomGleich && ThemeFile.Read(wieder, ThemeFile.ColorsSection, "Background") == "107 105 214"
                    && !File.Exists(thDatei + ".dasi-neu"));
            }
            var asciiDatei = Path.Combine(dd, "ascii.theme");
            var (asciiText, asciiKod) = ThemeFile.ReadFile(asciiDatei);
            ThemeFile.WriteFile(asciiDatei, ThemeFile.ForImage(asciiText, @"C:\Users\Jürgen\Bilder\Strand.jpg", null), asciiKod);
            var asciiBytes = File.ReadAllBytes(asciiDatei);
            Check("umlaut in an ASCII file: written as UTF-16 with BOM and readable again",
                asciiBytes[0] == 0xFF && asciiBytes[1] == 0xFE
                && ThemeFile.Read(ThemeFile.ReadFile(asciiDatei).Content, ThemeFile.DesktopSection, "Wallpaper") == @"C:\Users\Jürgen\Bilder\Strand.jpg");
        }

        Console.WriteLine("\n== Design: Windows settings ==");
        {
            var designKat = DesignSettings.Catalog;
            const string pers = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
            const string dwm = @"Software\Microsoft\Windows\DWM";
            const string adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
            const string cur = @"Control Panel\Cursors";
            bool InCatalog(string s, string n) => designKat.Any(k => k.Key == s && k.Name == n);
            Check("catalog: light/dark for Windows and apps, transparency",
                InCatalog(pers, "SystemUsesLightTheme") && InCatalog(pers, "AppsUseLightTheme") && InCatalog(pers, "EnableTransparency"));
            Check("catalog: accent color (palette, DWM, automatic)",
                InCatalog(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette") && InCatalog(dwm, "AccentColor")
                && InCatalog(dwm, "ColorPrevalence") && InCatalog(@"Control Panel\Desktop", "AutoColorization"));
            Check("catalog: cursor scheme, size and cursors", InCatalog(cur, "") && InCatalog(cur, "CursorBaseSize") && InCatalog(cur, "Arrow") && InCatalog(cur, "Hand"));
            Check("catalog: taskbar and Start", InCatalog(adv, "TaskbarAl") && InCatalog(@"Software\Microsoft\Windows\CurrentVersion\Search", "SearchboxTaskbarMode")
                && InCatalog(adv, "Start_Layout"));
            Check("catalog: no protected values (widgets) and no screen positions",
                !InCatalog(adv, "TaskbarDa") && !designKat.Any(k => k.Key.Contains("StuckRects")));
            Check("catalog: no duplicates", designKat.Select(k => k.Key + "|" + k.Name).Distinct().Count() == designKat.Count);
            Check("catalog: only HKEY_CURRENT_USER paths (Software\\..., Control Panel\\...)",
                designKat.All(k => k.Key.StartsWith(@"Software\", StringComparison.Ordinal) || k.Key.StartsWith(@"Control Panel\", StringComparison.Ordinal)));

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
            var designWerte = DesignSettings.ReadAll((s, n) => fakeReg.TryGetValue(s + "|" + n, out var v) ? v : null);
            Check("read: exactly the existing values", designWerte.Count == fakeReg.Count, designWerte.Count.ToString());
            Check("read: groups", DesignSettings.Groups(designWerte) == "Farben, Akzentfarbe, Mauszeiger, Taskleiste", DesignSettings.Groups(designWerte));
            Check("read: a read error does not abort",
                DesignSettings.ReadAll((s, n) => n == "AppsUseLightTheme" ? throw new UnauthorizedAccessException() : fakeReg.TryGetValue(s + "|" + n, out var v) ? v : null).Count == fakeReg.Count - 1);
            var designKurz = DesignSettings.Summary(designWerte, De);
            Check("summary for the log",
                designKurz == "Windows dunkel, Apps dunkel, Transparenz an, Akzentfarbe #0063B1, Mauszeiger \"Windows-Standard (groß)\", Taskleiste links", designKurz);
            Check("summary in English", DesignSettings.Summary(designWerte, En).StartsWith("Windows dark, apps dark, transparency on"));
            Check("accent color from DWM (0xAABBGGRR)", DesignSettings.AccentHex(unchecked((int)0xFFB16300)) == "#0063B1");
            var mitAuto = designWerte.Append(new DesignEntry { Key = @"Control Panel\Desktop", Name = "AutoColorization", Kind = "DWord", Value = "1" }).ToList();
            Check("accent color automatic instead of a fixed color", DesignSettings.Summary(mitAuto, De).Contains("Akzentfarbe automatisch"));

            // Mouse pointer from a custom scheme whose file is missing here.
            bool PointerPresent(string pfad) => pfad.Contains("aero_arrow");
            Check("cursor with an existing file is set", !DesignSettings.PointerMissing(designWerte.First(e => e.Name == "Arrow"), PointerPresent));
            Check("cursor without a file is skipped", DesignSettings.PointerMissing(designWerte.First(e => e.Name == "Hand"), PointerPresent));
            Check("scheme name and other values are never \"cursor without a file\"",
                !DesignSettings.PointerMissing(designWerte.First(e => e.Name == "" && e.Group == "Mauszeiger"), PointerPresent)
                && !DesignSettings.PointerMissing(designWerte.First(e => e.Name == "TaskbarAl"), PointerPresent));

            // Save and load.
            var designOrdner = Path.Combine(root, "design", "DASI");
            DesignSettings.Save(designOrdner, new DesignBackup { Computer = "PC", Created = new DateTime(2026, 11, 21), Values = designWerte });
            var designZurueck = DesignSettings.Load(designOrdner);
            Check("Design.json: values read again, the same", designZurueck is not null && designZurueck.Values.Count == designWerte.Count
                && designZurueck.Values.Select(w => w.Key + w.Name + w.Kind + w.Value).SequenceEqual(designWerte.Select(w => w.Key + w.Name + w.Kind + w.Value)));
            Check("Design.json: umlauts stay", designZurueck!.Values.Any(w => w.Value == "Windows-Standard (groß)"));
            Check("one file: Design\\Design.json", File.Exists(Path.Combine(designOrdner, "Design", "Design.json"))
                && !File.Exists(Path.Combine(designOrdner, "Design", "Design-Einstellungen.json")));

            // Wallpaper and settings in one file - image with its origin.
            var eins = Path.Combine(root, "design", "eins");
            DesignSettings.Save(eins, new DesignBackup
            {
                Computer = "PC", Created = new DateTime(2026, 11, 21),
                Wallpaper = new WallpaperSetting { Kind = "Bild", Image = "Urlaub.jpg", ImagePath = @"C:\Users\Alt\Pictures\Urlaub.jpg",
                                                           Profile = @"C:\Users\Alt", Color = "0 0 0", Style = "6", Tile = "0" },
                Values = designWerte,
            });
            var einsZurueck = DesignSettings.Load(eins);
            Check("one file: image read again together with origin and fit mode",
                einsZurueck?.Wallpaper is { Kind: "Bild", Image: "Urlaub.jpg", Style: "6" } hb && hb.ImagePath == @"C:\Users\Alt\Pictures\Urlaub.jpg"
                && hb.Profile == @"C:\Users\Alt" && einsZurueck.Values.Count == designWerte.Count && einsZurueck.Version == 2);
            var nurHg = Path.Combine(root, "design", "nur-hintergrund");
            DesignSettings.Save(nurHg, new DesignBackup { Wallpaper = new WallpaperSetting { Kind = "Volltonfarbe", Color = "107 105 214" } });
            Check("one file: only the wallpaper (settings not readable) is enough",
                DesignSettings.Exists(nurHg) && Wallpaper.IsSolidColor(DesignSettings.Load(nurHg)!.Wallpaper));
            AppCatalog.HasWifiAdapter = () => true;
            Check("one file: item enabled when restoring", AppCatalog.ForRestore(BackupItem.Design, nurHg) is null);

            // Interim version (backup of 2026-11-21, 20:41): settings in
            // Design\Design-Einstellungen.json, solid color separately in
            // Hintergrundbild\Hintergrund.json - stays restorable.
            var zwischen = Path.Combine(root, "design", "zwischenfassung");
            Directory.CreateDirectory(Path.Combine(zwischen, "Design"));
            File.WriteAllText(Path.Combine(zwischen, "Design", "Design-Einstellungen.json"),
                "{ \"Version\": 1, \"Rechner\": \"PC\", \"Werte\": [ { \"Gruppe\": \"Farben\", \"Schluessel\": \"" + pers.Replace("\\", "\\\\")
                + "\", \"Name\": \"SystemUsesLightTheme\", \"Typ\": \"DWord\", \"Wert\": \"0\" } ] }");
            Directory.CreateDirectory(Path.Combine(zwischen, "Hintergrundbild"));
            Wallpaper.Save(Path.Combine(zwischen, "Hintergrundbild"), new WallpaperSetting { Kind = "Volltonfarbe", Color = "107 105 214" });
            var zw = DesignSettings.Load(zwischen);
            Check("interim version: settings are read, the wallpaper comes from the old folder",
                zw is { Values.Count: 1, Wallpaper: null } && AppCatalog.HasWallpaper(zwischen)
                && Wallpaper.IsSolidColor(Wallpaper.Load(Path.Combine(zwischen, "Hintergrundbild"))));
            Check("interim version: item enabled when restoring", AppCatalog.ForRestore(BackupItem.Design, zwischen) is null);

            // If both files are there, Design.json counts.
            DesignSettings.Save(zwischen, new DesignBackup { Wallpaper = new WallpaperSetting { Kind = "Volltonfarbe", Color = "1 2 3" } });
            Check("Design.json takes precedence over the file of the interim version", DesignSettings.Load(zwischen)?.Wallpaper?.Color == "1 2 3");
            Check("without a file: not present", !DesignSettings.Exists(Path.Combine(root, "design", "leer")));

            // Availability: design settings alone (wallpaper slideshow) are enough.
            AppCatalog.HasWifiAdapter = () => true;
            Check("restore: design settings alone enable the item",
                AppCatalog.ForRestore(BackupItem.Design, designOrdner) is null, AppCatalog.ForRestore(BackupItem.Design, designOrdner)?.De);
            var leerD = Path.Combine(root, "design", "ohne");
            Directory.CreateDirectory(Path.Combine(leerD, "Benutzerprofil"));
            Check("restore: reason names wallpaper and design settings",
                AppCatalog.ForRestore(BackupItem.Design, leerD)?.De == "Die gewählte Sicherung enthält kein Design (weder Hintergrund noch Design-Einstellungen).",
                AppCatalog.ForRestore(BackupItem.Design, leerD)?.De);
        }

        Console.WriteLine("\n== Taskbar icons ==");
        {
            var tlProfil = Path.Combine(root, "taskleiste", "Users", "Anwender");
            var pin = Taskbar.PinFolder(tlProfil);
            Check("folder of the pinned shortcuts in the profile",
                pin == Path.Combine(tlProfil, "AppData", "Roaming", "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar"), pin);
            Directory.CreateDirectory(pin);
            foreach (var n in new[] { "Microsoft Edge.lnk", "Datei-Explorer.lnk", "Firefox.lnk" }) File.WriteAllText(Path.Combine(pin, n), "lnk");
            File.WriteAllText(Path.Combine(pin, "desktop.ini"), "x");
            var lnk = Taskbar.Shortcuts(pin);
            Check("only shortcuts, by name", lnk.SequenceEqual(new[] { "Datei-Explorer.lnk", "Firefox.lnk", "Microsoft Edge.lnk" }), string.Join(", ", lnk));
            Check("names for the log", Taskbar.Names(lnk) == "Datei-Explorer, Firefox, Microsoft Edge");
            Check("no folder: no shortcuts", Taskbar.Shortcuts(Path.Combine(root, "taskleiste", "fehlt")).Count == 0);

            var tlSich = Path.Combine(root, "taskleiste", "DASI");
            var band = new List<DesignEntry>
            {
                new() { Group = "Taskleiste", Key = Taskbar.TaskbandKey, Name = "Favorites", Kind = "Binary", Value = Convert.ToBase64String(new byte[] { 0, 1, 2, 255 }) },
                new() { Group = "Taskleiste", Key = Taskbar.TaskbandKey, Name = "FavoritesVersion", Kind = "DWord", Value = "3" },
            };
            Taskbar.Save(tlSich, new TaskbarBackup { Computer = "PC", Created = new DateTime(2026, 11, 21), Shortcuts = lnk, Taskband = band });
            var tlZurueck = Taskbar.Load(tlSich);
            Check("Taskleiste.json: shortcuts and Taskband read again",
                tlZurueck is not null && tlZurueck.Shortcuts.SequenceEqual(lnk)
                && tlZurueck.Taskband.Select(b => b.Name + b.Kind + b.Value).SequenceEqual(band.Select(b => b.Name + b.Kind + b.Value)));
            Check("lives under Desktop-Symbole\\Taskleiste", File.Exists(Path.Combine(tlSich, "Desktop-Symbole", "Taskleiste", "Taskleiste.json")));
            var leerTl = Path.Combine(root, "taskleiste", "leer");
            Taskbar.Save(leerTl, new TaskbarBackup());
            Check("empty taskbar does not count as backed up", !Taskbar.Exists(leerTl) && Taskbar.Load(Path.Combine(root, "taskleiste", "nichts")) is null);

            // Availability: only the taskbar, no icon positions.
            AppCatalog.HasWifiAdapter = () => true;
            Check("only the taskbar: the icons part enabled", AppCatalog.HasDesktopIcons(tlSich) && !DesktopIcons.Exists(tlSich));
            Check("only the taskbar: desktop layout enabled when restoring", AppCatalog.ForRestore(BackupItem.DesktopShot, tlSich) is null);
        }

        // ================================================================
        // REALLY run the swap script - only possible on Windows
        // ================================================================
        if (OperatingSystem.IsWindows())
        {
            Console.WriteLine("\n== Running the swap script for real (umlauts in the path) ==");

            // As in real life: the user name is in the path, and it has umlauts.
            var heim = Path.Combine(root, "Jürgen Müller");
            var ziel2 = Path.Combine(heim, "Programme", "WindowsDaSiTool.exe");
            var neu2 = Path.Combine(heim, "Neu", "WindowsDaSiTool.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(ziel2)!);
            Directory.CreateDirectory(Path.GetDirectoryName(neu2)!);

            // hostname.exe serves as the "new version": a real EXE that starts and exits right away.
            File.Copy(Path.Combine(Environment.SystemDirectory, "hostname.exe"), neu2);
            File.WriteAllText(ziel2, "alte Fassung");
            var erwartet = File.ReadAllBytes(neu2);

            var skript2 = UpdateService.WriteUpdateScript(neu2, ziel2);
            // Exactly the command line the program uses as well.
            var psi = UpdateService.BuildUpdateStart(skript2, neu2, ziel2);
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (var proc = System.Diagnostics.Process.Start(psi)!)
            {
                proc.StandardInput.Close();   // a "pause" must not hold up the test
                var fertig = proc.WaitForExit(60_000);
                var ausgabe = proc.StandardOutput.ReadToEnd() + proc.StandardError.ReadToEnd();
                Check("script ends by itself", fertig);
                Check("script ends cleanly (exit code 0)",
                    fertig && proc.ExitCode == 0,
                    $"exit code {(fertig ? proc.ExitCode : -1)}: {ausgabe.Trim().Replace("\r\n", " | ")}");
                Check("the new version is at the target afterwards",
                    File.Exists(ziel2) && File.ReadAllBytes(ziel2).AsSpan().SequenceEqual(erwartet),
                    ausgabe.Trim().Replace("\r\n", " | "));
            }

            // Second run: the target file is locked, as if by a program that is still
            // running. The script has to wait and swap afterwards.
            Console.WriteLine("\n== Swap script waits as long as the target is locked ==");
            var ziel3 = Path.Combine(heim, "Gesperrt", "WindowsDaSiTool.exe");
            var neu3 = Path.Combine(heim, "Neu3", "WindowsDaSiTool.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(ziel3)!);
            Directory.CreateDirectory(Path.GetDirectoryName(neu3)!);
            File.Copy(Path.Combine(Environment.SystemDirectory, "hostname.exe"), neu3);
            File.WriteAllText(ziel3, "alte Fassung, noch in Benutzung");

            var skript3 = UpdateService.WriteUpdateScript(neu3, ziel3);
            var uhr = System.Diagnostics.Stopwatch.StartNew();
            var sperre = new FileStream(ziel3, FileMode.Open, FileAccess.Read, FileShare.None);
            var psi3 = UpdateService.BuildUpdateStart(skript3, neu3, ziel3);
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
                    !proc.HasExited && File.Exists(neu3));
                sperre.Dispose();   // "program exited"
                var fertig = proc.WaitForExit(30_000);
                uhr.Stop();
                var ausgabe = proc.StandardOutput.ReadToEnd() + proc.StandardError.ReadToEnd();
                Check("script ends by itself after the release", fertig, ausgabe.Trim());
                Check("it waited as long as it was locked (>= 3 s)",
                    uhr.Elapsed.TotalSeconds >= 3, $"{uhr.Elapsed.TotalSeconds:F1} s");
                Check("afterwards the new version is at the target",
                    File.ReadAllBytes(ziel3).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "hostname.exe"))),
                    ausgabe.Trim());
                Check("and that without the failure case (no Notepad notice)", proc.ExitCode == 0,
                    $"exit code {proc.ExitCode}: {ausgabe.Trim().Replace("\r\n", " | ")}");
            }
            UpdateService.CleanUp();
        }

        // ================================================================
        // REALLY take a desktop screenshot - only possible on Windows
        // ================================================================
        if (OperatingSystem.IsWindows())
        {
            Console.WriteLine("\n== Capturing the screen for real ==");
            ScreenCapture? aufnahme = null;
            try { aufnahme = DesktopScreenshot.CaptureVirtualScreen(); }
            catch (Exception ex) { Check("capture succeeds", false, ex.Message); }
            if (aufnahme is not null)
            {
                Console.WriteLine($"         {aufnahme.Width} x {aufnahme.Height} from ({aufnahme.Left},{aufnahme.Top}), {aufnahme.Monitors} screen(s)");
                Check("capture returns dimensions", aufnahme.Width > 0 && aufnahme.Height > 0);
                Check("buffer matches the dimensions", aufnahme.Bgra.Length == (long)aufnahme.Width * aufnahme.Height * 4);

                foreach (var a in aufnahme.Areas)
                    Console.WriteLine($"         monitor {a.Device}: {a.Width} x {a.Height} from ({a.Left},{a.Top}){(a.Primary ? ", primary screen" : "")}");
                Check("monitors are detected one by one", aufnahme.Areas.Count >= 1 && aufnahme.Areas.Count(a => a.Primary) == 1);
                Check("every monitor lies within the captured image",
                    aufnahme.Areas.All(a => a.Left >= aufnahme.Left && a.Top >= aufnahme.Top
                                            && a.Left + a.Width <= aufnahme.Left + aufnahme.Width
                                            && a.Top + a.Height <= aufnahme.Top + aufnahme.Height));
                var plan = DesktopScreenshot.PlanImages(aufnahme.Areas);
                Check("one image per monitor planned", plan.Count == aufnahme.Areas.Count,
                    string.Join(", ", plan.Select(p => p.FileName)));

                // As in the program: crop per monitor and save as PNG.
                var bildOrdner = Path.Combine(root, "Desktop-Screenshot");
                Directory.CreateDirectory(bildOrdner);
                bool monitorBilderOk = true;
                foreach (var mon in plan)
                {
                    var teil = DesktopScreenshot.Crop(aufnahme.Bgra, aufnahme.Width, aufnahme.Height,
                        mon.Area.Left - aufnahme.Left, mon.Area.Top - aufnahme.Top, mon.Area.Width, mon.Area.Height, out var tw, out var th);
                    var pngDatei = Path.Combine(bildOrdner, mon.FileName);
                    using (var fs = File.Create(pngDatei)) PngWriter.WriteBgra(fs, tw, th, teil);
                    var gelesen = DecodeOwnPng(File.ReadAllBytes(pngDatei), out var dw, out var dh);
                    bool stichprobe = dw == mon.Area.Width && dh == mon.Area.Height;
                    for (long i = 0; stichprobe && i < (long)dw * dh; i += 997)
                        stichprobe = gelesen[i * 3] == teil[i * 4 + 2] && gelesen[i * 3 + 2] == teil[i * 4];
                    Console.WriteLine($"         {mon.FileName}: {dw} x {dh}, {new FileInfo(pngDatei).Length / 1024} KB");
                    monitorBilderOk &= stichprobe;
                }
                Check("saved as PNG per monitor, in monitor size and lossless", monitorBilderOk);
                Check("when restoring exactly these images are found",
                    DesktopScreenshot.FindImages(bildOrdner).Select(Path.GetFileName).SequenceEqual(plan.Select(p => p.FileName)));
            }

            Console.WriteLine("\n== Design settings for real (registry) ==");
            {
                var echt = DesignSettings.ReadAll((s, n) => DesignRegistry.Read(Microsoft.Win32.Registry.CurrentUser, s, n));
                Console.WriteLine($"         read: {echt.Count} values ({DesignSettings.Groups(echt)}) - {DesignSettings.Summary(echt, De)}");
                Check("real: design settings readable (at least the cursor scheme)", echt.Count > 0);
                Check("real: %SystemRoot% in cursor paths stays unexpanded",
                    !echt.Any(e => e.Kind == "ExpandString") || echt.Where(e => e.Kind == "ExpandString").Any(e => e.Value.Contains('%')));

                // There and back in a test key of our own - all four types.
                const string test = @"Software\DaSiTest\Design";
                var proben = new[]
                {
                    new DesignEntry { Key = test, Name = "Zahl", Kind = "DWord", Value = unchecked((int)0xFFB16300).ToString(System.Globalization.CultureInfo.InvariantCulture) },
                    new DesignEntry { Key = test, Name = "", Kind = "String", Value = "Windows-Standard (groß)" },
                    new DesignEntry { Key = test, Name = "Pfad", Kind = "ExpandString", Value = @"%SystemRoot%\cursors\aero_arrow.cur" },
                    new DesignEntry { Key = test, Name = "Bytes", Kind = "Binary", Value = Convert.ToBase64String(new byte[] { 0, 99, 177, 255 }) },
                };
                try
                {
                    foreach (var pr in proben) DesignRegistry.Write(Microsoft.Win32.Registry.CurrentUser, pr);
                    var wieder = proben.Select(pr => DesignRegistry.Read(Microsoft.Win32.Registry.CurrentUser, pr.Key, pr.Name)).ToList();
                    Check("real: all four types there and back unchanged",
                        wieder.Zip(proben).All(x => x.First is { } w && w.Kind == x.Second.Kind && w.Data == x.Second.Value),
                        string.Join(" | ", wieder.Select(w => w is null ? "null" : $"{w.Value.Kind}={w.Value.Data}")));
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
                var farbeVorher = ColorReal.GetSysColor(1);
                var farbeBlau = ((byte)0, (byte)99, (byte)177);
                var farbeGesetzt = ColorReal.SetSysColors(1, new[] { 1 }, new[] { Wallpaper.ColorRef(farbeBlau) });
                var farbeNachher = ColorReal.GetSysColor(1);
                Console.WriteLine($"         colorBefore 0x{farbeVorher:X6}, colorSet {farbeGesetzt}, colorAfter 0x{farbeNachher:X6}");
                Check("real: the desktop color can be set", farbeGesetzt);
                Check("real: read back it is the same color (byte order is right)",
                    farbeNachher == (uint)Wallpaper.ColorRef(farbeBlau)
                    && Wallpaper.Hex(((byte)(farbeNachher & 0xFF), (byte)((farbeNachher >> 8) & 0xFF), (byte)((farbeNachher >> 16) & 0xFF))) == "#0063B1",
                    $"0x{farbeNachher:X6}");
                ColorReal.SetSysColors(1, new[] { 1 }, new[] { (int)farbeVorher });
            }

            Console.WriteLine("\n== Desktop icons for real (Explorer) ==");
            {
                // No desktop without Explorer - start it first on a runner if needed.
                if (System.Diagnostics.Process.GetProcessesByName("explorer").Length == 0)
                {
                    Console.WriteLine("         Explorer is not running - starting it");
                    try { System.Diagnostics.Process.Start("explorer.exe"); } catch (Exception ex) { Console.WriteLine($"         cannot be started: {ex.Message}"); }
                }
                var desktopOrdner = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                var testName = "DaSi-Symboltest.txt";
                var testDatei = Path.Combine(desktopOrdner, testName);
                DesktopLayout? vorher = null;
                string? grund = null;
                try
                {
                    Directory.CreateDirectory(desktopOrdner);
                    File.WriteAllText(testDatei, "Pruefung der Symbolpositionen");
                    for (int i = 0; i < 30 && vorher is null; i++)
                    {
                        try
                        {
                            var l = DesktopIcons.Read("CI", "runner");
                            if (l.Icons.Any(x => x.Name.Equals(testName, StringComparison.OrdinalIgnoreCase))) vorher = l;
                            else grund = $"Testsymbol nicht unter {l.Icons.Count} Symbolen";
                        }
                        catch (Exception ex) { grund = ex.Message; }
                        if (vorher is null) System.Threading.Thread.Sleep(1000);
                    }
                    if (vorher is null)
                    {
                        Console.WriteLine($"         (no Explorer desktop on this runner: {grund} - test skipped)");
                    }
                    else
                    {
                        var symStart = vorher.Icons.First(x => x.Name.Equals(testName, StringComparison.OrdinalIgnoreCase));
                        Console.WriteLine($"         desktop {vorher.Width} x {vorher.Height}, {vorher.Icons.Count} icon(s), "
                                          + $"auto arrange = {vorher.AutoArrange}, grid = {vorher.SnapToGrid}");
                        Console.WriteLine($"         test icon \"{symStart.DisplayName}\" at ({symStart.X},{symStart.Y})");
                        Check("real: the desktop has a size", vorher.Width > 0 && vorher.Height > 0);
                        Check("real: name in the desktop folder with extension, display name readable",
                            symStart.Name == testName && symStart.DisplayName.StartsWith("DaSi-Symboltest", StringComparison.OrdinalIgnoreCase), symStart.DisplayName);

                        // Move: everything as it is, only the test icon somewhere else.
                        var zielX = symStart.X < vorher.Width / 2 ? vorher.Width / 2 : vorher.Width / 4;
                        var zielY = symStart.Y < vorher.Height / 2 ? vorher.Height / 2 : vorher.Height / 4;
                        var verschoben = new DesktopLayout
                        {
                            Width = vorher.Width, Height = vorher.Height, SnapToGrid = vorher.SnapToGrid,
                            Icons = { symStart with { X = zielX, Y = zielY } }
                        };
                        var e1 = DesktopIcons.Restore(verschoben, TimeSpan.FromSeconds(5));
                        System.Threading.Thread.Sleep(800);
                        var mitte = DesktopIcons.Read("CI", "runner").Icons.First(x => x.Name == testName);
                        Console.WriteLine($"         moved to ({mitte.X},{mitte.Y}), target was ({zielX},{zielY})");
                        Check("real: an icon can be moved", e1.Placed == 1
                            && Math.Abs(mitte.X - zielX) < 200 && Math.Abs(mitte.Y - zielY) < 200
                            && (Math.Abs(mitte.X - symStart.X) > 50 || Math.Abs(mitte.Y - symStart.Y) > 50));

                        // Back: the arrangement saved earlier - through the file.
                        var dateiOrdner = Path.Combine(root, "echt-symbole");
                        DesktopIcons.Save(Path.Combine(dateiOrdner, DesktopIcons.FolderName), vorher);
                        var zurueck = DesktopIcons.Load(DesktopIcons.FilePath(dateiOrdner))!;
                        var e2 = DesktopIcons.Restore(zurueck, TimeSpan.FromSeconds(5));
                        System.Threading.Thread.Sleep(800);
                        var symNachher = DesktopIcons.Read("CI", "runner");
                        var ende = symNachher.Icons.First(x => x.Name == testName);
                        Console.WriteLine($"         back at ({ende.X},{ende.Y}), {e2.Placed} of {e2.Total} placed");
                        Check("real: back at the old place from the backup",
                            Math.Abs(ende.X - symStart.X) <= 2 && Math.Abs(ende.Y - symStart.Y) <= 2, $"({ende.X},{ende.Y}) instead of ({symStart.X},{symStart.Y})");
                        Check("real: switches as before", symNachher.AutoArrange == vorher.AutoArrange
                            && symNachher.SnapToGrid == vorher.SnapToGrid);
                    }
                }
                finally
                {
                    try { File.Delete(testDatei); } catch { }
                }
            }

            Console.WriteLine("\n== Installing winget from GitHub (real) ==");
            {
                var protokoll = new List<string>();
                var uhr = System.Diagnostics.Stopwatch.StartNew();
                var installiert = WingetInstaller.InstallAsync(z => { protokoll.Add(z); Console.WriteLine("         " + z); }, () => false)
                                                 .GetAwaiter().GetResult();
                Console.WriteLine($"         duration: {uhr.Elapsed.TotalSeconds:F0} s");
                Check("real: App Installer and dependencies downloaded", protokoll.Count(z => z.Contains("geladen (")) == 2,
                    string.Join(" | ", protokoll));
                Check("real: dependencies for this architecture found",
                    protokoll.Any(z => System.Text.RegularExpressions.Regex.IsMatch(z, @"samt [1-9]\d* Abhängigkeiten")));
                Check("real: installation reported", installiert, protokoll.LastOrDefault());
                var lokal = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string? fassung = null;
                try
                {
                    var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(lokal, @"Microsoft\WindowsApps\winget.exe"), "--version")
                    { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
                    using var p = System.Diagnostics.Process.Start(psi)!;
                    fassung = p.StandardOutput.ReadToEnd().Trim();
                    p.WaitForExit(30000);
                }
                catch (Exception ex) { fassung = "nicht startbar: " + ex.Message; }
                Console.WriteLine($"         winget afterwards: {fassung}");
                Check("real: winget starts afterwards", fassung is not null && System.Text.RegularExpressions.Regex.IsMatch(fassung, @"^v?\d+\.\d+"), fassung);
                Check("real: intermediate files are gone again",
                    !Directory.EnumerateDirectories(Path.GetTempPath(), "DaSi-winget-*").Any());
            }

            var sitzung = DesktopScreenshot.GetInteractiveUser();
            Console.WriteLine($"         signed in: {sitzung?.Name ?? "(unknown)"}, profile: {sitzung?.ProfilePath ?? "(unknown)"}");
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
                var beiseite = DesktopScreenshot.HideWindows();
                System.Threading.Thread.Sleep(1200);
                Console.WriteLine($"         set aside: {beiseite.TopToBottom.Count} windows");
                Check("Notepad is among the windows set aside", beiseite.TopToBottom.Contains(hEditor));
                Check("during the capture Notepad is minimized", DesktopScreenshot.State(hEditor).Minimized);
                var uhrZurueck = System.Diagnostics.Stopwatch.StartNew();
                DesktopScreenshot.RestoreWindows(beiseite);
                uhrZurueck.Stop();
                System.Threading.Thread.Sleep(500);
                var zustandNachher = DesktopScreenshot.State(hEditor);
                Check("afterwards it is back (not minimized)", !zustandNachher.Minimized);
                Check("and maximized again, as before", zustandNachher.Maximized);
                Check("bringing back returns quickly", uhrZurueck.Elapsed.TotalSeconds < 12, $"{uhrZurueck.Elapsed.TotalSeconds:F1} s");
            }
            try { editor?.Kill(); } catch { }
        }

        if (OperatingSystem.IsWindows())
        {
            Console.WriteLine("\n== Real robocopy: locked file in AppData ==");
            var roboProfil = Path.Combine(root, "robo", "Anwender");
            var appdata = Path.Combine(roboProfil, "AppData");
            var leveldb = Path.Combine(appdata, "Roaming", "discord", "Local Storage", "leveldb");
            Directory.CreateDirectory(leveldb);
            File.WriteAllText(Path.Combine(leveldb, "000003.log"), "frei");
            File.WriteAllText(Path.Combine(appdata, "einstellungen.json"), "{}");
            var gesperrt = Path.Combine(leveldb, "012884.log");
            File.WriteAllText(gesperrt, "gesperrt");
            var zielRobo = Path.Combine(root, "robo", "Sicherung", "AppData");

            using (var sperre = new FileStream(gesperrt, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                // The same switches as the program's AppData backup.
                var psiRobo = new System.Diagnostics.ProcessStartInfo("robocopy.exe",
                    $"\"{appdata}\" \"{zielRobo}\" /MIR /ZB /SL /R:0 /W:0 /MT:32 /XJ /XA:SH /NP /NDL")
                {
                    RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
                };
                var skips = new RobocopySkips(appdata);
                var durch = new System.Collections.Generic.List<string>();
                using var robo = System.Diagnostics.Process.Start(psiRobo)!;
                string? zeile;
                while ((zeile = robo.StandardOutput.ReadLine()) is not null)
                {
                    if (string.IsNullOrWhiteSpace(zeile)) continue;   // as in the program
                    if (!skips.Swallow(zeile)) durch.Add(zeile);
                }
                robo.WaitForExit();
                Console.WriteLine($"         robocopy ended with {robo.ExitCode}, swallowed: {skips.Count} file(s), "
                                  + $"error kind(s): {string.Join(", ", skips.CountByCode.Keys)}");

                Check("robocopy reports the failure (bit 8)", (robo.ExitCode & 8) != 0, robo.ExitCode.ToString());
                Check("exactly the locked file is recorded", skips.Count == 1 && skips.Paths[0].Path.EndsWith("012884.log"),
                      string.Join(" | ", skips.Paths.Select(p => p.Path)));
                Check("as error 32 (locked), so expected", skips.CountByCode.ContainsKey(32) && skips.AllExpected);
                Check("with the reason from robocopy", skips.ReasonByCode.TryGetValue(32, out var grund) && grund.Length > 10, grund);
                foreach (var z in durch.Where(z => z.Contains("012884")))
                    Console.WriteLine($"         left over: [{z.Replace("\t", "\\t")}]");
                // robocopy writes indented file lines ("New File ... 012884.log") for
                // EVERY file before the copy attempt; normally the program only counts
                // them (progress) and does not write them to the log.
                var meldungen = durch.Where(z => z[0] != ' ' && z[0] != '\t').ToList();
                Check("the log no longer has a message about it",
                      !meldungen.Any(z => z.Contains("012884.log") || z.Contains("0x00000020")
                                          || z.Contains("RETRY", StringComparison.OrdinalIgnoreCase)
                                          || z.Contains("Wiederholungsversuch", StringComparison.OrdinalIgnoreCase)),
                      string.Join(" | ", meldungen.Where(z => z.Contains("012884") || z.Contains("0x") || z.Contains("RETRY"))));
                Check("no other error", skips.OtherErrors == 0);
                Check("the free files are backed up",
                      File.Exists(Path.Combine(zielRobo, "einstellungen.json"))
                      && File.Exists(Path.Combine(zielRobo, "Roaming", "discord", "Local Storage", "leveldb", "000003.log")));
            }

            Console.WriteLine("\n== Real robocopy: writing back, file in the profile locked ==");
            {
                // As on 2026-11-18: Edge runs in the background and holds a file in the
                // profile open while AppData is restored.
                var neuProfil = Path.Combine(root, "robo", "Neu", "AppData");
                var neuLeveldb = Path.Combine(neuProfil, "Roaming", "discord", "Local Storage", "leveldb");
                Directory.CreateDirectory(neuLeveldb);
                var imProfil = Path.Combine(neuLeveldb, "000003.log");
                File.WriteAllText(imProfil, "die Fassung, die im Profil stehen bleibt");
                File.SetLastWriteTimeUtc(imProfil, DateTime.UtcNow.AddDays(-3));

                using var sperreZiel = new FileStream(imProfil, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                // The same switches as the program's restore.
                var schalter = string.Join(" ", ProfileExcludes.RestoreSwitches().Select(s => s.Contains(' ') ? $"\"{s}\"" : s));
                var psiZurueck = new System.Diagnostics.ProcessStartInfo("robocopy.exe",
                    $"\"{zielRobo}\" \"{neuProfil}\" {schalter} /NP /NDL")
                {
                    RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
                };
                var zurueckSkips = new RobocopySkips(zielRobo, zurueck: true);
                var zurueckDurch = new System.Collections.Generic.List<string>();
                using var roboZ = System.Diagnostics.Process.Start(psiZurueck)!;
                string? zz;
                while ((zz = roboZ.StandardOutput.ReadLine()) is not null)
                {
                    if (string.IsNullOrWhiteSpace(zz)) continue;
                    if (!zurueckSkips.Swallow(zz)) zurueckDurch.Add(zz);
                }
                roboZ.WaitForExit();
                Console.WriteLine($"         robocopy ended with {roboZ.ExitCode}, swallowed: {zurueckSkips.Count} file(s), "
                                  + $"error kind(s): {string.Join(", ", zurueckSkips.CountByCode.Keys)}");
                Check("writing back for real: robocopy reports the failure (bit 8)", (roboZ.ExitCode & 8) != 0, roboZ.ExitCode.ToString());
                Check("writing back for real: the file is recorded - with the path in the BACKUP",
                      zurueckSkips.Count == 1 && zurueckSkips.Paths[0].Path.StartsWith(zielRobo, StringComparison.OrdinalIgnoreCase)
                      && zurueckSkips.Paths[0].Path.EndsWith("000003.log"),
                      string.Join(" | ", zurueckSkips.Paths.Select(x => x.Path)));
                Check("writing back for real: error 32, so expected, no other error",
                      zurueckSkips.CountByCode.ContainsKey(32) && zurueckSkips.AllExpected && zurueckSkips.OtherErrors == 0);
                Check("writing back for real: the log no longer has a message about it",
                      !zurueckDurch.Where(x => x[0] != ' ' && x[0] != '\t')
                                   .Any(x => x.Contains("0x00000020") || x.Contains("RETRY", StringComparison.OrdinalIgnoreCase)
                                             || x.Contains("Wiederholungsversuch", StringComparison.OrdinalIgnoreCase)));
                Check("writing back for real: the rest arrived", File.Exists(Path.Combine(neuProfil, "einstellungen.json")));
            }

            Console.WriteLine("\n== Real robocopy: the running tool is not overwritten ==");
            {
                // As on 2026-11-18, 21:11: the tool runs from the target profile's
                // desktop, and the backup holds an older version.
                var sichSelbst = Path.Combine(root, "selbst-echt", "DASI", "Benutzerprofil");
                var zielSelbst = Path.Combine(root, "selbst-echt", "Users", "Anwender123");
                Directory.CreateDirectory(Path.Combine(sichSelbst, "Desktop"));
                Directory.CreateDirectory(Path.Combine(zielSelbst, "Desktop"));
                File.WriteAllText(Path.Combine(sichSelbst, "Desktop", "WindowsDaSiTool.exe"), "alte Fassung aus der Sicherung");
                File.WriteAllText(Path.Combine(sichSelbst, "Desktop", "Brief.txt"), "Brief");
                var laufend = Path.Combine(zielSelbst, "Desktop", "WindowsDaSiTool.exe");
                File.WriteAllText(laufend, "laufende Fassung");
                File.SetLastWriteTimeUtc(laufend, DateTime.UtcNow.AddDays(-1));

                var ausSelbst = ProfileExcludes.RunningProgramInBackup(zielSelbst, sichSelbst, laufend);
                var schalter = string.Join(" ", ProfileExcludes.RestoreSwitches().Select(s => s.Contains(' ') ? $"\"{s}\"" : s));
                var psiSelbst = new System.Diagnostics.ProcessStartInfo("robocopy.exe",
                    $"\"{sichSelbst}\" \"{zielSelbst}\" {schalter} /XF \"{ausSelbst}\" /NP /NDL")
                {
                    RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
                };
                using var roboS = System.Diagnostics.Process.Start(psiSelbst)!;
                roboS.StandardOutput.ReadToEnd();
                roboS.WaitForExit();
                Console.WriteLine($"         robocopy ended with {roboS.ExitCode}, left out: {ausSelbst}");
                Check("running tool for real: robocopy without errors", roboS.ExitCode < 8, roboS.ExitCode.ToString());
                Check("running tool for real: /XF with the full path leaves out exactly this file",
                    File.ReadAllText(laufend) == "laufende Fassung", File.ReadAllText(laufend));
                Check("running tool for real: the rest of the desktop arrives", File.Exists(Path.Combine(zielSelbst, "Desktop", "Brief.txt")));
            }
        }

        if (OperatingSystem.IsWindows())
        {
            Console.WriteLine("\n== Real robocopy: what the profile backup takes from Documents ==");
            var besitzer = Path.Combine(root, "profilwechsel", "Besitzer");
            var doks = Path.Combine(besitzer, "Documents");
            void WriteFile(string rel, string inhalt, FileAttributes? attr = null)
            {
                var p = Path.Combine(besitzer, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllText(p, inhalt);
                if (attr is { } a) File.SetAttributes(p, a);
            }
            WriteFile(@"Documents\Normal\a.txt", "a");
            // A customized folder (own icon/own view): Windows sets the system
            // attribute for it and puts a hidden desktop.ini inside.
            WriteFile(@"Documents\Angepasst\brief.docx", "b");
            WriteFile(@"Documents\Angepasst\desktop.ini", "[.ShellClassInfo]\r\nIconResource=C:\\Windows\\System32\\imageres.dll,-3\r\n",
                  FileAttributes.Hidden | FileAttributes.System);
            new DirectoryInfo(Path.Combine(doks, "Angepasst")).Attributes |= FileAttributes.System;
            WriteFile(@"Documents\Schreibgeschuetzt\c.txt", "c");
            new DirectoryInfo(Path.Combine(doks, "Schreibgeschuetzt")).Attributes |= FileAttributes.ReadOnly;
            WriteFile(@"Documents\Versteckt\d.txt", "d");
            new DirectoryInfo(Path.Combine(doks, "Versteckt")).Attributes |= FileAttributes.Hidden;
            WriteFile(@"Documents\versteckt.txt", "e", FileAttributes.Hidden);
            WriteFile(@"Documents\system.dat", "f", FileAttributes.System);
            WriteFile(@"Pictures\p.jpg", "p");
            WriteFile("NTUSER.DAT", "hive", FileAttributes.Hidden | FileAttributes.System);
            WriteFile("ntuser.dat.LOG1", "log", FileAttributes.Hidden | FileAttributes.System);
            // A junction like "My Pictures" in Documents - points to Pictures.
            using (var mk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                       $"/c mklink /J \"{Path.Combine(doks, "Eigene Bilder")}\" \"{Path.Combine(besitzer, "Pictures")}\"")
                   { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
            { mk!.StandardOutput.ReadToEnd(); mk.WaitForExit(); }
            // And one that points out of the profile ("Dokumente\Spiele" -> "D:\Spiele").
            var draussen = Path.Combine(root, "profilwechsel", "D-Laufwerk", "Spiele");
            Directory.CreateDirectory(draussen);
            File.WriteAllText(Path.Combine(draussen, "spielstand.sav"), "s");
            using (var mk2 = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                       $"/c mklink /J \"{Path.Combine(doks, "Spiele")}\" \"{draussen}\"")
                   { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
            { mk2!.StandardOutput.ReadToEnd(); mk2.WaitForExit(); }
            var verweise = ProfileLinks.FindOutsideLinks(besitzer, ProfileExcludes.Build(besitzer), out _);
            Console.WriteLine($"         links pointing outside: {string.Join(" | ", verweise.Select(v => $"{Path.GetFileName(v.Path)} -> {v.Target}"))}");
            Check("real junction pointing outside is reported, with its target",
                verweise.Count == 1 && verweise[0].Path.EndsWith("Spiele")
                && string.Equals(verweise[0].Target.TrimEnd('\\'), draussen, StringComparison.OrdinalIgnoreCase));
            Check("junction \"Eigene Bilder\" (into the profile) is not reported",
                !verweise.Any(v => v.Path.EndsWith("Eigene Bilder")));

            static int Robo(string quelle, string ziel, System.Collections.Generic.IEnumerable<string> schalter)
            {
                var psi = new System.Diagnostics.ProcessStartInfo("robocopy.exe")
                { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
                psi.ArgumentList.Add(quelle);
                psi.ArgumentList.Add(ziel);
                foreach (var s in schalter) psi.ArgumentList.Add(s);
                using var p = System.Diagnostics.Process.Start(psi)!;
                p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                return p.ExitCode;
            }
            var altSchalter = new[] { "/MIR", "/ZB", "/SL", "/R:0", "/W:0", "/MT:32", "/XJ", "/XA:SH" };
            var sicherungAlt = Path.Combine(root, "profilwechsel", "Sicherung-alt");
            var sicherungNeu = Path.Combine(root, "profilwechsel", "Sicherung-neu");
            Console.WriteLine($"         robocopy old: {Robo(besitzer, sicherungAlt, altSchalter)}, new: {Robo(besitzer, sicherungNeu, ProfileExcludes.BackupSwitches())}");

            var faelle = new (string What, string Rel, bool Expected)[]
            {
                ("gewoehnlicher Ordner", @"Documents\Normal\a.txt", true),
                ("angepasster Ordner (System-Attribut)", @"Documents\Angepasst\brief.docx", true),
                ("desktop.ini des angepassten Ordners", @"Documents\Angepasst\desktop.ini", true),
                ("schreibgeschuetzt markierter Ordner", @"Documents\Schreibgeschuetzt\c.txt", true),
                ("versteckter Ordner", @"Documents\Versteckt\d.txt", true),
                ("versteckte Datei", @"Documents\versteckt.txt", true),
                ("Systemdatei", @"Documents\system.dat", true),
                ("Bilder", @"Pictures\p.jpg", true),
                ("Verknuepfungspunkt \"Eigene Bilder\" (nicht verfolgen)", @"Documents\Eigene Bilder\p.jpg", false),
                ("Verknuepfung nach draussen (gemeldet, nicht verfolgt)", @"Documents\Spiele\spielstand.sav", false),
                ("Registry NTUSER.DAT", "NTUSER.DAT", false),
                ("Registry ntuser.dat.LOG1", "ntuser.dat.LOG1", false),
            };
            Console.WriteLine("         backed up?                                        old    new");
            foreach (var (was, rel, soll) in faelle)
            {
                bool imAlten = File.Exists(Path.Combine(sicherungAlt, rel)), imNeuen = File.Exists(Path.Combine(sicherungNeu, rel));
                Console.WriteLine($"         {was,-50}{(imAlten ? "yes" : "NO"),-7}{(imNeuen ? "yes" : "NO")}");
                Check($"new switches: {was} {(soll ? "is" : "is NOT")} backed up", imNeuen == soll);
            }

            Console.WriteLine("\n== Real robocopy: writing back to a different user ==");
            // In the backup: a file with its own, non-inherited permissions (as the
            // backup medium may bring them), plus an NTUSER.DAT from an older backup.
            var probe = Path.Combine(sicherungNeu, @"Documents\Normal\a.txt");
            var sec = new FileInfo(probe).GetAccessControl();
            sec.SetAccessRuleProtection(true, false);
            sec.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid, null),
                System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
            new FileInfo(probe).SetAccessControl(sec);
            File.WriteAllText(Path.Combine(sicherungNeu, "NTUSER.DAT"), "fremde Registry");

            var anwenderAlt = Path.Combine(root, "profilwechsel", "Anwender-alt");
            var anwenderNeu = Path.Combine(root, "profilwechsel", "Anwender-neu");
            foreach (var a in new[] { anwenderAlt, anwenderNeu })
            {
                Directory.CreateDirectory(a);
                File.WriteAllText(Path.Combine(a, "NTUSER.DAT"), "eigene Registry");
            }
            Robo(sicherungNeu, anwenderAlt, new[] { "/E", "/ZB", "/COPYALL", "/R:1", "/W:1", "/MT:32" });
            Robo(sicherungNeu, anwenderNeu, ProfileExcludes.RestoreSwitches());

            static (bool Protected, int Own) Rights(string datei)
            {
                var s = new FileInfo(datei).GetAccessControl();
                return (s.AreAccessRulesProtected,
                        s.GetAccessRules(true, false, typeof(System.Security.Principal.SecurityIdentifier)).Count);
            }
            var rAlt = Rights(Path.Combine(anwenderAlt, @"Documents\Normal\a.txt"));
            var rNeu = Rights(Path.Combine(anwenderNeu, @"Documents\Normal\a.txt"));
            Console.WriteLine($"         old (/COPYALL): inheritance off = {rAlt.Protected}, own rules = {rAlt.Own}");
            Console.WriteLine($"         new (/COPY:DAT): inheritance off = {rNeu.Protected}, own rules = {rNeu.Own}");
            Check("new switches: the file inherits the rights of the target profile (no foreign rights)",
                !rNeu.Protected && rNeu.Own == 0, $"protected={rNeu.Protected}, own={rNeu.Own}");
            Check("new switches: content arrives",
                File.ReadAllText(Path.Combine(anwenderNeu, @"Documents\Angepasst\brief.docx")) == "b");
            Check("new switches: the target user's registry stays untouched",
                File.ReadAllText(Path.Combine(anwenderNeu, "NTUSER.DAT")) == "eigene Registry");
            Console.WriteLine($"         (old: NTUSER.DAT afterwards \"{File.ReadAllText(Path.Combine(anwenderAlt, "NTUSER.DAT"))}\")");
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
            var echtBand = new List<string>();
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Taskbar.TaskbandKey))
                foreach (var name in k?.GetValueNames() ?? Array.Empty<string>())
                    if (DesignRegistry.Read(Microsoft.Win32.Registry.CurrentUser, Taskbar.TaskbandKey, name) is { } v)
                        echtBand.Add($"{name} ({v.Kind})");
            var echtPins = Taskbar.Shortcuts(Taskbar.PinFolder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
            Console.WriteLine($"         Taskband: {(echtBand.Count == 0 ? "empty" : string.Join(", ", echtBand))}");
            Console.WriteLine($"         pinned: {(echtPins.Count == 0 ? "nothing" : Taskbar.Names(echtPins))}");

            if (!ExplorerRestart.TaskbarPresent())
            {
                Console.WriteLine("         (no taskbar on this runner - restart check skipped)");
            }
            else
            {
                var uhrNeu = System.Diagnostics.Stopwatch.StartNew();
                var (neuOk, vonSelbst) = ExplorerRestart.Restart(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
                Console.WriteLine($"         restart: {(neuOk ? "taskbar back" : "taskbar NOT back")}, "
                                  + $"{(vonSelbst ? "by Windows itself" : "started by the tool")}, {uhrNeu.Elapsed.TotalSeconds:F1} s");
                Check("real: after the restart the taskbar is back", neuOk);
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
        var hgNutzer = DesktopScreenshot.GetInteractiveUser();
        using var hgHku = hgNutzer?.Sid is { } hgSid ? Microsoft.Win32.Registry.Users.OpenSubKey(hgSid, true) : null;
        var hgWurzel = hgHku ?? Microsoft.Win32.Registry.CurrentUser;
        bool hgEigen = UserWallpaper.IsProcessUser(hgNutzer?.Sid);
        var hgVorher = UserWallpaper.Read(hgWurzel);
        Console.WriteLine($"         hive: {(hgHku is null ? "HKCU" : @"HKU\" + hgNutzer!.Sid)}, tool runs as this user: {hgEigen}");
        Console.WriteLine($"         before: image={hgVorher.Image ?? "-"}, color={hgVorher.Color}, type={hgVorher.BackgroundType?.ToString() ?? "-"}, "
                          + $"style={hgVorher.Style ?? "-"}, virtual desktops with an image of their own: {hgVorher.DesktopImages.Count}");

        var hgOrdner = Path.Combine(root, "hintergrund-echt");
        Directory.CreateDirectory(hgOrdner);
        var rot = ((byte)200, (byte)30, (byte)30);
        var gruen = ((byte)30, (byte)170, (byte)60);
        var lila = ((byte)107, (byte)105, (byte)214);
        var tuerkis = ((byte)0, (byte)150, (byte)160);
        string rotBild = Path.Combine(hgOrdner, "rot.png"), gruenBild = Path.Combine(hgOrdner, "gruen.png");
        WallpaperReal.SolidColorPng(rotBild, rot);
        WallpaperReal.SolidColorPng(gruenBild, gruen);
        var strecken = new WallpaperSetting { Style = "2", Tile = "0" };
        void Restart(string wozu)
        {
            var (ok, _) = ExplorerRestart.Restart(TimeSpan.FromSeconds(25)).GetAwaiter().GetResult();
            Console.WriteLine($"         Explorer restarted ({wozu}): {(ok ? "ok" : "taskbar NOT back")}");
        }

        WallpaperReal.State("Ausgangslage", hgWurzel, hgNutzer?.ProfilePath);
        WallpaperReal.LargeWindows("Ausgangslage");
        Console.WriteLine($"         [starting state] mostly: {WallpaperReal.MostCommon()}");
        var hgWeg = DesktopScreenshot.HideWindows();
        System.Threading.Thread.Sleep(1000);
        WallpaperReal.LargeWindows("Fenster beiseite");
        try
        {
            // 1. An image - as the tool sets it.
            var r1 = UserWallpaper.SetImage(hgWurzel, hgEigen, rotBild, strecken);
            Console.WriteLine($"         image: registered {r1.Registered}, displayed {r1.Displayed}, virtual desktops {r1.VirtualDesktops}");
            Check("real: image registered for the signed-in user", r1.Registered);
            Check("real: Windows shows the image right away", r1.Displayed);
            var a1 = WallpaperReal.IsVisible(rot);
            Check("real: the image is on the screen", a1 > 0.5, $"{a1:P0} red");
            Restart("Bild");
            var a2 = WallpaperReal.IsVisible(rot);
            Check("real: after the Explorer restart the image is still there", a2 > 0.5, $"{a2:P0} red");

            // 2. Only in the registry - that is what the signed-in user has when the
            //    tool runs under ANOTHER account. An Explorer restart does not reload
            //    the wallpaper (it belongs to the session) - so the restart for the
            //    taskbar cannot lose it. Only sign-in reads the registry.
            UserWallpaper.WriteImage(hgWurzel, gruenBild, strecken);
            Restart("nur eingetragen");
            System.Threading.Thread.Sleep(3000);
            var a3 = WallpaperReal.Share(rot);
            Check("real: an Explorer restart leaves the session's wallpaper in place", a3 > 0.5,
                $"{a3:P0} red, {WallpaperReal.Share(gruen):P0} green");

            // For information: what sign-in would do (UpdatePerUserSystemParameters
            // reads the registry as at sign-in) - first with the old cache, then with
            // it discarded as for another account.
            WallpaperReal.AsAtSignIn();
            Console.WriteLine($"         as at sign-in, old cache: {WallpaperReal.Share(gruen):P0} green (registry), {WallpaperReal.Share(rot):P0} red (old)");
            UserWallpaper.DiscardCache(hgWurzel, hgNutzer?.ProfilePath);
            WallpaperReal.AsAtSignIn();
            Console.WriteLine($"         as at sign-in, cache discarded: {WallpaperReal.Share(gruen):P0} green (registry), {WallpaperReal.Share(rot):P0} red (old)");

            // 3. Solid color.
            var r4 = UserWallpaper.SetColor(hgWurzel, hgEigen, lila);
            Console.WriteLine($"         solid color: registered {r4.Registered}, displayed {r4.Displayed}");
            Check("real: solid color registered", r4.Registered);
            var a4 = WallpaperReal.IsVisible(lila);
            Check("real: the solid color is on the screen", a4 > 0.5, $"{a4:P0} purple");
            Console.WriteLine($"         theme file: {r4.Theme?.FilePath ?? "-"}, changed {r4.Theme?.Changed}, {r4.Theme?.Reason ?? "ok"}");
            if (r4.Theme is { FilePath: { } themaDatei } && File.Exists(themaDatei)
                && themaDatei.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase))
            {
                var themaText = ThemeFile.ReadFile(themaDatei).Content;
                Check("real: the solid color is in the theme file too (Custom.theme)",
                    ThemeFile.Read(themaText, ThemeFile.ColorsSection, "Background") == "107 105 214");
            }
            else
            {
                Check("real: a Windows theme outside the profile stays untouched", r4.Theme is { Changed: false });
            }
            var standLila = UserWallpaper.Read(hgWurzel);
            var k1 = UserWallpaper.Verify(standLila, German);
            Check("real: the check confirms the solid color that was set", k1 is null, k1);
            var desktopFoto = DesktopScreenshot.CaptureDesktopWindow();
            Console.WriteLine($"         desktop window (PrintWindow): {(desktopFoto is null ? "cannot be captured" : $"{DesktopScreenshot.ColorShare(desktopFoto, lila):P0} purple, mostly {DesktopScreenshot.MostCommonColor(desktopFoto)}")}");

            // Verify notices when the desktop shows something else, and Retry fixes it.
            UserWallpaper.SetColor(hgWurzel, hgEigen, tuerkis, hgNutzer?.ProfilePath);
            WallpaperReal.IsVisible(tuerkis);
            var k2 = UserWallpaper.Verify(standLila, German);
            Console.WriteLine($"         check with a wrong color: {k2 ?? "(nothing noticed)"}");
            Check("real: the check notices a different color", k2 is not null);
            Check("real: the difference in the registry is named",
                UserWallpaper.Difference(standLila, UserWallpaper.Read(hgWurzel), German)?.Contains("Farbe") == true);
            UserWallpaper.Retry(hgWurzel, hgEigen, standLila, hgNutzer?.ProfilePath);
            WallpaperReal.IsVisible(lila);
            var k3 = UserWallpaper.Verify(standLila, German);
            Check("real: set again - the check is satisfied again", k3 is null, k3);
            var einfluesse = string.Join("; ", UserWallpaper.Influences(hgWurzel, true, German));
            Console.WriteLine($"         influences: {(einfluesse.Length > 0 ? einfluesse : "none")}");
            Restart("Volltonfarbe");
            var a5 = WallpaperReal.IsVisible(lila);
            Check("real: after the Explorer restart the solid color is still there", a5 > 0.5, $"{a5:P0} purple");

            // 4. Only the registered color: the Explorer restart keeps the session's color.
            UserWallpaper.WriteColor(hgWurzel, tuerkis);
            Restart("Farbe nur eingetragen");
            System.Threading.Thread.Sleep(3000);
            var a6 = WallpaperReal.Share(lila);
            Check("real: the session's solid color stays in place on an Explorer restart too", a6 > 0.5,
                $"{a6:P0} purple, {WallpaperReal.Share(tuerkis):P0} turquoise");
            WallpaperReal.AsAtSignIn();
            Console.WriteLine($"         as at sign-in: {WallpaperReal.Share(tuerkis):P0} turquoise (registry), {WallpaperReal.Share(lila):P0} purple (session)");

            // 5. Sequence as at the user's (log of 2026-11-22): first the design values
            //    (the user's 33), then the solid color #6B69D6, then the Explorer
            //    restart for the taskbar. Starting point: an image.
            Console.WriteLine("   -- sequence as for the user: design values, solid color, Explorer restart --");
            UserWallpaper.SetImage(hgWurzel, hgEigen, rotBild, strecken, hgNutzer?.ProfilePath);
            WallpaperReal.IsVisible(rot);
            var ue = DesignRegistry.Apply(hgWurzel, WallpaperReal.UserTheme(), hgEigen);
            Console.WriteLine($"         design values: {ue.Applied.Count} set, {ue.MissingFile.Count} without a file, {ue.NotWritable.Count} not writable");
            var r5 = UserWallpaper.SetColor(hgWurzel, hgEigen, lila, hgNutzer?.ProfilePath);
            Console.WriteLine($"         solid color (tool): registered {r5.Registered}, displayed {r5.Displayed}");
            WallpaperReal.ShareOverTime("Volltonfarbe (Tool)", lila, 1, 3, 6);
            Restart("wie beim Anwender");
            var v5 = WallpaperReal.ShareOverTime("nach dem Explorer-Neustart", lila, 1, 4, 8);
            WallpaperReal.State("danach", hgWurzel, hgNutzer?.ProfilePath);
            Check("real: solid color still there after design values and Explorer restart (the user's sequence)", v5 > 0.5, $"{v5:P0} purple");

            // 5b. Like 5, but every virtual desktop keeps an EMPTY wallpaper entry
            //     instead of none.
            Console.WriteLine("   -- like 5, virtual desktops with an empty Wallpaper entry --");
            UserWallpaper.SetImage(hgWurzel, hgEigen, rotBild, strecken, hgNutzer?.ProfilePath);
            WallpaperReal.IsVisible(rot);
            UserWallpaper.SetColor(hgWurzel, hgEigen, lila, hgNutzer?.ProfilePath);
            using (var vd = hgWurzel.OpenSubKey(UserWallpaper.VirtualDesktopsKey, true))
                foreach (var n in vd?.GetSubKeyNames() ?? Array.Empty<string>())
                    using (var d = vd!.OpenSubKey(n, true)) d?.SetValue("Wallpaper", "");
            WallpaperReal.ShareOverTime("Volltonfarbe, leerer Eintrag", lila, 1, 3);
            Restart("leerer Eintrag");
            WallpaperReal.ShareOverTime("leerer Eintrag, nach dem Explorer-Neustart", lila, 1, 4, 8);
            WallpaperReal.State("danach", hgWurzel, hgNutzer?.ProfilePath);
            using (var vd = hgWurzel.OpenSubKey(UserWallpaper.VirtualDesktopsKey, true))
                foreach (var n in vd?.GetSubKeyNames() ?? Array.Empty<string>())
                    using (var d = vd!.OpenSubKey(n, true)) d?.DeleteValue("Wallpaper", false);

            // 5c. Like the tool: Windows applies a theme (scheduled task,
            //     explorer.exe), then the solid color or the image directly. For a
            //     color, an image stays in the theme - Windows 11 read an empty one
            //     as Spotlight.
            var aktuellesDesign = UserWallpaper.ThemeFilePath(hgWurzel, hgNutzer?.ProfilePath);
            Console.WriteLine($"   -- Windows applies the theme (current: {aktuellesDesign ?? "-"}) --");
            if (aktuellesDesign is not null && File.Exists(aktuellesDesign) && hgNutzer?.ProfilePath is { } profilWd)
            {
                var themesWd = Path.Combine(profilWd, @"AppData\Local\Microsoft\Windows\Themes");
                var dateiWd = "";
                bool IsCurrent(string d) => string.Equals(UserWallpaper.ThemeFilePath(hgWurzel, profilWd), d, StringComparison.OrdinalIgnoreCase);
                bool Apply(string inhalt, int art, Func<bool> da)
                {
                    var uhr = System.Diagnostics.Stopwatch.StartNew();
                    UserWallpaper.WriteStyle(hgWurzel, art);
                    var r = WindowsDesign.ApplyAndWait(themesWd, inhalt, hgNutzer.Name, d => IsCurrent(d) && da(), IsCurrent,
                        TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
                    dateiWd = r.FilePath;
                    Console.WriteLine($"         applied: {r.Started} {r.Error}, taken over: {r.Applied} after {uhr.Elapsed.TotalSeconds:F1} s ({Path.GetFileName(r.FilePath)})");
                    return r.Applied;
                }

                var gruenFarbe = ((byte)16, (byte)124, (byte)16);
                var vorlageWd = ThemeFile.ReadFile(aktuellesDesign).Content;
                var themaFarbe = ThemeFile.ForRestore(vorlageWd, "DaSi-Pruefung", gruenFarbe, null, null, WallpaperReal.UserTheme());
                Check("real: Windows applies the theme with the solid color (color in the registry)",
                    Apply(themaFarbe, 1, () => Wallpaper.ReadColor(UserWallpaper.Read(hgWurzel).Color) == gruenFarbe));
                var rWd = UserWallpaper.SetColor(hgWurzel, hgEigen, gruenFarbe, hgNutzer.ProfilePath);
                Console.WriteLine($"         then the solid color directly: registered {rWd.Registered}, Explorer {(rWd.ExplorerError ?? "ok")}");
                WallpaperReal.State("Design + Farbe", hgWurzel, hgNutzer.ProfilePath);
                var v1Wd = WallpaperReal.ShareOverTime("Design + Farbe", gruenFarbe, 1, 3);
                Check("real: theme + color - the desktop shows the color (no Spotlight)", v1Wd > 0.5, $"{v1Wd:P0}");
                Check("real: theme + color - Spotlight stays off", !UserWallpaper.Influences(hgWurzel, true, German).Any(e => e.Contains("Blickpunkt")));
                Check("real: theme + color - the theme is now the current one",
                    string.Equals(UserWallpaper.ThemeFilePath(hgWurzel, hgNutzer.ProfilePath), dateiWd, StringComparison.OrdinalIgnoreCase));
                Restart("Design + Farbe");
                var v2Wd = WallpaperReal.ShareOverTime("Design + Farbe, nach dem Explorer-Neustart", gruenFarbe, 1, 4);
                Check("real: theme + color - still there after the Explorer restart", v2Wd > 0.5, $"{v2Wd:P0}");

                var themaBild = ThemeFile.ForRestore(ThemeFile.ReadFile(dateiWd).Content, "DaSi-Pruefung", null, rotBild, strecken, Array.Empty<DesignEntry>());
                var ersteDatei = dateiWd;
                Check("real: Windows applies the theme with the image (it is the current one)", Apply(themaBild, 0, () => true));
                Check("real: second apply under a new name, the earlier DaSi theme is gone",
                    dateiWd != ersteDatei && File.Exists(dateiWd) && !File.Exists(ersteDatei));
                UserWallpaper.SetImage(hgWurzel, hgEigen, rotBild, strecken, hgNutzer.ProfilePath);
                var v3Wd = WallpaperReal.ShareOverTime("Design + Bild", rot, 1, 3);
                Check("real: theme + image - the desktop shows the image", v3Wd > 0.5, $"{v3Wd:P0}");
                Restart("Design + Bild");
                var v4Wd = WallpaperReal.ShareOverTime("Design + Bild, nach dem Explorer-Neustart", rot, 1, 4);
                Check("real: theme + image - still there after the Explorer restart", v4Wd > 0.5, $"{v4Wd:P0}");
            }
            else
            {
                Console.WriteLine("         (no theme file - skipped)");
            }

            // 6./7. The same through IDesktopWallpaper - the Settings app's interface.
            Console.WriteLine($"   -- IDesktopWallpaper: {UserWallpaper.ExplorerApi.Snapshot() ?? "not reachable"} --");
            foreach (var abschalten in new[] { false, true })
            {
                var was = abschalten ? "Farbe + Enable(false)" : "Farbe + SetWallpaper(\"\")";
                UserWallpaper.SetImage(hgWurzel, hgEigen, rotBild, strecken, hgNutzer?.ProfilePath);
                WallpaperReal.IsVisible(rot);
                try
                {
                    UserWallpaper.WriteColor(hgWurzel, tuerkis);
                    UserWallpaper.ExplorerApi.SetColor(tuerkis, abschalten);
                    WallpaperReal.ShareOverTime($"IDesktopWallpaper {was}", tuerkis, 1, 3);
                    Restart(was);
                    WallpaperReal.ShareOverTime($"IDesktopWallpaper {was}, nach dem Explorer-Neustart", tuerkis, 1, 4, 8);
                    WallpaperReal.State("danach", hgWurzel, hgNutzer?.ProfilePath);
                }
                catch (Exception ex) { Console.WriteLine($"         IDesktopWallpaper {was}: {ex.GetType().Name}: {ex.Message}"); }
                finally
                {
                    if (abschalten) try { UserWallpaper.ExplorerApi.Enable(); } catch { }
                }
            }
            try
            {
                UserWallpaper.ExplorerApi.SetImage(gruenBild, strecken);
                WallpaperReal.ShareOverTime("IDesktopWallpaper Bild", gruen, 1, 3);
                Restart("IDesktopWallpaper Bild");
                WallpaperReal.ShareOverTime("IDesktopWallpaper Bild, nach dem Explorer-Neustart", gruen, 1, 4, 8);
                WallpaperReal.State("danach", hgWurzel, hgNutzer?.ProfilePath);
            }
            catch (Exception ex) { Console.WriteLine($"         IDesktopWallpaper image: {ex.GetType().Name}: {ex.Message}"); }
        }
        finally
        {
            try
            {
                if (hgVorher.Image is { } altBild && File.Exists(altBild))
                    UserWallpaper.SetImage(hgWurzel, hgEigen, altBild,
                        new WallpaperSetting { Style = hgVorher.Style, Tile = hgVorher.Tile });
                else if (Wallpaper.ReadColor(hgVorher.Color) is { } altFarbe)
                    UserWallpaper.SetColor(hgWurzel, hgEigen, altFarbe);
            }
            catch { /* runner */ }
            DesktopScreenshot.RestoreWindows(hgWeg);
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

    public TestDesktop(int b, int h, bool autoAnordnen, bool raster, params DesktopIcon[] symbole)
    {
        _b = b; _h = h; _icons = symbole.ToList();
        _auto = autoAnordnen; _grid = raster;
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

    public void Add(DesktopIcon symbol) => _icons.Add(symbol);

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
    public static void SolidColorPng(string pfad, (byte R, byte G, byte B) f)
    {
        const int n = 64;
        var px = new byte[n * n * 4];
        for (int i = 0; i < n * n; i++)
        {
            px[i * 4] = f.B; px[i * 4 + 1] = f.G; px[i * 4 + 2] = f.R; px[i * 4 + 3] = 255;
        }
        using var s = File.Create(pfad);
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
        double schirm = ShareIn(DesktopScreenshot.CaptureVirtualScreen().Bgra, f);
        var d = DesktopWindow();
        return d is null ? schirm : Math.Max(schirm, ShareIn(d, f));
    }

    private static double ShareIn(byte[] b, (byte R, byte G, byte B) f)
    {
        int pixel = b.Length / 4, schritt = Math.Max(1, pixel / 20000), treffer = 0, gesamt = 0;
        for (int i = 0; i < pixel; i += schritt)
        {
            int o = i * 4;
            gesamt++;
            if (Math.Abs(b[o] - f.B) <= 24 && Math.Abs(b[o + 1] - f.G) <= 24 && Math.Abs(b[o + 2] - f.R) <= 24) treffer++;
        }
        return gesamt == 0 ? 0 : (double)treffer / gesamt;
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
        int w = r.Right - r.Left, hoehe = r.Bottom - r.Top;
        if (w <= 0 || hoehe <= 0) return null;
        var schirm = GetDC(IntPtr.Zero);
        var dc = CreateCompatibleDC(schirm);
        var info = new BITMAPINFO { biSize = 40, biWidth = w, biHeight = -hoehe, biPlanes = 1, biBitCount = 32 };
        var bmp = CreateDIBSection(dc, ref info, 0, out var bits, IntPtr.Zero, 0);
        var alt = SelectObject(dc, bmp);
        try
        {
            if (bmp == IntPtr.Zero || !PrintWindow(h, dc, 2 /* PW_RENDERFULLCONTENT */)) return null;
            var px = new byte[(long)w * hoehe * 4];
            Marshal.Copy(bits, px, 0, px.Length);
            return DesktopScreenshot.IsBlank(px) ? null : px;
        }
        finally
        {
            SelectObject(dc, alt);
            if (bmp != IntPtr.Zero) DeleteObject(bmp);
            DeleteDC(dc);
            ReleaseDC(IntPtr.Zero, schirm);
        }
    }

    /// <summary>Visible windows that cover at least half of the primary screen - for the log.</summary>
    public static void LargeWindows(string wann)
    {
        int sw = GetSystemMetrics(0), sh = GetSystemMetrics(1);
        var liste = new List<string>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || !GetWindowRect(h, out var r)) return true;
            long flaeche = (long)Math.Max(0, Math.Min(r.Right, sw) - Math.Max(r.Left, 0)) * Math.Max(0, Math.Min(r.Bottom, sh) - Math.Max(r.Top, 0));
            if (flaeche * 2 < (long)sw * sh) return true;
            var k = new System.Text.StringBuilder(256); GetClassNameW(h, k, 256);
            var n = new System.Text.StringBuilder(256); GetWindowTextW(h, n, 256);
            DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int versteckt, 4);
            liste.Add($"{k} \"{n}\"{(versteckt != 0 ? " (verborgen)" : "")}");
            return true;
        }, IntPtr.Zero);
        Console.WriteLine($"         [{wann}] large windows ({sw} x {sh}): {(liste.Count == 0 ? "none" : string.Join(" | ", liste))}");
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
        string name = "?", fassung = "?", build = "?";
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            name = k?.GetValue("ProductName") as string ?? "?";
            fassung = k?.GetValue("DisplayVersion") as string ?? "?";
            build = $"{k?.GetValue("CurrentBuild")}.{k?.GetValue("UBR")}";
        }
        catch { }
        Console.WriteLine($"         Windows: {name} {fassung}, Build {build}, {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}");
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
        int pixel = b.Length / 4, schritt = Math.Max(1, pixel / 20000), gesamt = 0;
        var zaehler = new Dictionary<int, int>();
        for (int i = 0; i < pixel; i += schritt)
        {
            int o = i * 4;
            int k = ((b[o + 2] >> 4) << 8) | ((b[o + 1] >> 4) << 4) | (b[o] >> 4);
            zaehler[k] = zaehler.GetValueOrDefault(k) + 1;
            gesamt++;
        }
        return string.Join(", ", zaehler.OrderByDescending(x => x.Value).Take(2).Select(x =>
            $"#{((x.Key >> 8) & 0xF) * 17:X2}{((x.Key >> 4) & 0xF) * 17:X2}{(x.Key & 0xF) * 17:X2} {(double)x.Value / Math.Max(1, gesamt):P0}"));
    }

    /// <summary>Share of the color after 1, 3 ... seconds - with the most common colors. Returns the last share.</summary>
    public static double ShareOverTime(string was, (byte R, byte G, byte B) f, params int[] sekunden)
    {
        var uhr = System.Diagnostics.Stopwatch.StartNew();
        double a = 0;
        foreach (var s in sekunden)
        {
            var warten = TimeSpan.FromSeconds(s) - uhr.Elapsed;
            if (warten > TimeSpan.Zero) System.Threading.Thread.Sleep(warten);
            a = Share(f);
            Console.WriteLine($"         {was}, after {s} s: {a:P0} expected color - mostly {MostCommon()}");
        }
        return a;
    }

    /// <summary>What Windows says about the wallpaper: registry, session, cache, Spotlight, theme file, IDesktopWallpaper.</summary>
    public static void State(string wann, Microsoft.Win32.RegistryKey wurzel, string? profil)
    {
        var s = UserWallpaper.Read(wurzel);
        var c = ColorReal.GetSysColor(1);
        Console.WriteLine($"         [{wann}] registry: image={s.Image ?? "-"}, color={s.Color}, type={s.BackgroundType?.ToString() ?? "-"}, style={s.Style ?? "-"}; "
                          + $"session color #{c & 0xFF:X2}{(c >> 8) & 0xFF:X2}{(c >> 16) & 0xFF:X2}");
        try
        {
            var z = Wallpaper.Cache(profil);
            var fi = z is null ? null : new FileInfo(z);
            using var d = wurzel.OpenSubKey(UserWallpaper.DesktopKey);
            Console.WriteLine($"         [{wann}] TranscodedWallpaper: {(fi is { Exists: true } ? $"{fi.Length} bytes, {fi.LastWriteTime:HH:mm:ss}" : "missing")}, "
                              + $"TranscodedImageCache: {(d?.GetValue("TranscodedImageCache") is byte[] tc ? $"{tc.Length} bytes" : "missing")}");
        }
        catch (Exception ex) { Console.WriteLine($"         [{wann}] cache: {ex.Message}"); }
        try
        {
            using var sp = wurzel.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\DesktopSpotlight\Settings");
            using var th = wurzel.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes");
            var design = th?.GetValue("CurrentTheme") as string;
            string auszug = "-";
            if (design is not null && File.Exists(Environment.ExpandEnvironmentVariables(design)))
                auszug = string.Join(" | ", File.ReadAllLines(Environment.ExpandEnvironmentVariables(design))
                    .Where(z => z.StartsWith("Wallpaper=", StringComparison.OrdinalIgnoreCase)
                             || z.StartsWith("Background=", StringComparison.OrdinalIgnoreCase)
                             || z.StartsWith("MultimonBackgrounds", StringComparison.OrdinalIgnoreCase)));
            Console.WriteLine($"         [{wann}] Spotlight EnabledState={sp?.GetValue("EnabledState")?.ToString() ?? "-"}; theme file {design ?? "-"}: {auszug}");
        }
        catch (Exception ex) { Console.WriteLine($"         [{wann}] Spotlight/theme: {ex.Message}"); }
        Console.WriteLine($"         [{wann}] IDesktopWallpaper: {UserWallpaper.ExplorerApi.Snapshot() ?? "not reachable"}");
        try
        {
            using var vd = wurzel.OpenSubKey(UserWallpaper.VirtualDesktopsKey);
            var namen = vd?.GetSubKeyNames() ?? Array.Empty<string>();
            Console.WriteLine($"         [{wann}] virtual desktops: {(namen.Length == 0 ? "none" : string.Join(", ", namen.Select(n =>
            {
                using var d = vd!.OpenSubKey(n);
                return d?.GetValue("Wallpaper") is string b ? $"Wallpaper=\"{b}\"" : "without Wallpaper";
            })))}");
        }
        catch (Exception ex) { Console.WriteLine($"         [{wann}] virtual desktops: {ex.Message}"); }
    }

    /// <summary>Waits up to 15 seconds until the color dominates - the desktop needs a moment after it is set.</summary>
    public static double IsVisible((byte R, byte G, byte B) f)
    {
        var uhr = System.Diagnostics.Stopwatch.StartNew();
        double a;
        while (true)
        {
            a = Share(f);
            if (a > 0.5 || uhr.Elapsed.TotalSeconds > 15) return a;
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
