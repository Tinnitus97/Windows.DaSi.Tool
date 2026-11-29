using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using WindowsDaSiTool.Services;

namespace DaSiTests;

/// <summary>
/// Pinned shortcuts from the old PC whose program is somewhere else here or
/// missing. Reason: on the old PC, Firefox.lnk pointed to
/// "C:\Program Files (x86)\Mozilla Firefox", on the new one winget installed
/// the 64-bit Firefox to "C:\Program Files\Mozilla Firefox"; plus programs
/// that only get installed by hand later.
/// </summary>
internal static partial class Program
{
    private static void NewTargetCheck()
    {
        Console.WriteLine("\n== Taskbar: programs that live somewhere else here ==");
        var da = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Program Files\Mozilla Firefox\firefox.exe",
            @"C:\Program Files (x86)\Alt\alt.exe",
            @"D:\Programme\Eigen\eigen.exe",
            @"C:\Program Files\Microsoft Office\root\Office16\EXCEL.EXE",
        };
        string? AppPath(string datei) => datei.Equals("EXCEL.EXE", StringComparison.OrdinalIgnoreCase)
            ? @"C:\Program Files\Microsoft Office\root\Office16\EXCEL.EXE" : null;
        string? NewTarget(string ziel, string p = @"C:\Program Files", string p86 = @"C:\Program Files (x86)")
            => Taskbar.NewTarget(ziel, da.Contains, AppPath, p, p86);

        Check("32-bit target, 64 bit here (Firefox)", NewTarget(@"C:\Program Files (x86)\Mozilla Firefox\firefox.exe") == @"C:\Program Files\Mozilla Firefox\firefox.exe");
        Check("64-bit target, 32 bit here", NewTarget(@"C:\Program Files\Alt\alt.exe") == @"C:\Program Files (x86)\Alt\alt.exe");
        Check("different location according to App Paths (Excel 2013 -> Office 16)",
            NewTarget(@"C:\Program Files (x86)\Microsoft Office\Office15\EXCEL.EXE") == @"C:\Program Files\Microsoft Office\root\Office16\EXCEL.EXE");
        Check("this PC's own program folder", NewTarget(@"C:\Program Files (x86)\Eigen\eigen.exe", @"D:\Programme", @"D:\Programme (x86)") == @"D:\Programme\Eigen\eigen.exe");
        Check("target exists: nothing to do", NewTarget(@"C:\Program Files\Mozilla Firefox\firefox.exe") is null);
        Check("program missing entirely", NewTarget(@"C:\Program Files (x86)\Telefonie\client.exe") is null && NewTarget(@"C:\Tools\gibtsnicht.exe") is null);
        Check("empty target (shell object)", NewTarget("") is null);
    }

    /// <summary>Taskband\Favorites of a Windows Server 2025 (CI runner): File Explorer and Edge pinned.</summary>
    private const string FavoritesServer =
        "AKQBAAA6AB+AyCc0HxBcEEKqAy7kUofWaCYAAQAmAO++EgAAAPFMLqUPfd0BP+Hwqw993QFYu/KrD33dARQAVgAxAAAAAAB5XXKYEQBUYXNrQmFyAEAACQAEAO++eV1ymHldcpguAAAAy3oEAAAABAAAAAAAAAAAAAAAAAAAABNmVABUAGEAcwBrAEIAYQByAAAAFgASATIAlwEAAIFYDjggAEZJTEVFWH4xLkxOSwAAfAAJAAQA7755XXKYeV1ymC4AAADMegQAAAAEAAAAAAAAAAAAUgAAAAAAwB/6AEYAaQBsAGUAIABFAHgAcABsAG8AcgBlAHIALgBsAG4AawAAAEAAcwBoAGUAbABsADMAMgAuAGQAbABsACwALQAyADIAMAA2ADcAAAAcABIAAAArAO++CG3/qw993QEcAEIAAAAdAO++AgBNAGkAYwByAG8AcwBvAGYAdAAuAFcAaQBuAGQAbwB3AHMALgBFAHgAcABsAG8AcgBlAHIAAAAcACYAAAAeAO++AgBTAHkAcwB0AGUAbQBQAGkAbgBuAGUAZAAAABwAAAAAVgEAADoAH4DIJzQfEFwQQqoDLuRSh9ZoJgABACYA774SAAAA8UwupQ993QE/4fCrD33dAVi78qsPfd0BFABWADEAAAAAAHldcpgRAFRhc2tCYXIAQAAJAAQA7755XXKYeV1ymC4AAADLegQAAAAEAAAAAAAAAAAAAAAAAAAAX0hKAFQAYQBzAGsAQgBhAHIAAAAWAMQAMgDZCQAAcV3PAiAATUlDUk9TfjEuTE5LAABWAAkABADvvnldcph5XXKYLgAAANF6BAAAAAQAAAAAAAAAAAAAAAAAAABm6AcBTQBpAGMAcgBvAHMAbwBmAHQAIABFAGQAZwBlAC4AbABuAGsAAAAcABIAAAArAO++/QELrA993QEcABoAAAAdAO++AgBNAFMARQBkAGcAZQAAABwAJgAAAB4A774CAFMAeQBzAHQAZQBtAFAAaQBuAG4AZQBkAAAAHAAAAP8=";

    private static void TaskbandNamesCheck()
    {
        Console.WriteLine("\n== Taskbar: pinned shortcuts in Taskband\\Favorites ==");
        var fav = Convert.FromBase64String(FavoritesServer);
        var namen = new[] { "File Explorer.lnk", "microsoft edge.LNK", "Firefox.lnk", "" };
        Check("Favorites: which shortcuts are pinned (also at an odd position, case does not matter)",
            Taskbar.PinnedNames(fav, namen).SequenceEqual(new[] { "File Explorer.lnk", "microsoft edge.LNK" }), string.Join(", ", Taskbar.PinnedNames(fav, namen)));
        Check("Favorites: nothing saved - no names", Taskbar.PinnedNames(null, namen).Count == 0 && Taskbar.PinnedNames(new byte[] { 0 }, namen).Count == 0);
        var band = new List<DesignEntry>
        {
            new() { Group = "Taskleiste", Key = Taskbar.TaskbandKey, Name = "FavoritesVersion", Kind = "DWord", Value = "3" },
            new() { Group = "Taskleiste", Key = Taskbar.TaskbandKey, Name = "Favorites", Kind = "Binary", Value = FavoritesServer },
        };
        Check("Favorites read from the backup", Taskbar.Favorites(band)?.Length == fav.Length);
        var eintraege = Taskbar.Entries(fav, new[] { "File Explorer.lnk", "Microsoft Edge.lnk" });
        Check("Favorites: entries with shortcut and app ID",
            eintraege.SequenceEqual(new[] { new Taskbar.Entry("File Explorer.lnk", "Microsoft.Windows.Explorer"), new Taskbar.Entry("Microsoft Edge.lnk", "MSEdge") }),
            string.Join(", ", eintraege));
        Check("Favorites: entries without a known shortcut, truncated, empty",
            Taskbar.Entries(fav, Array.Empty<string>()).Select(e => e.ShortcutFile).All(v => v is null)
            && Taskbar.Entries(fav[..300], Array.Empty<string>()).Count == 0 && Taskbar.Entries(null, Array.Empty<string>()).Count == 0);
        Check("Favorites missing or broken", Taskbar.Favorites(band.Take(1)) is null
            && Taskbar.Favorites(new[] { new DesignEntry { Name = "Favorites", Kind = "Binary", Value = "kein base64!" } }) is null);
    }

    /// <summary>A Favorites value with one BEEF001D block (app ID) per ID - the way Windows writes it.</summary>
    private static byte[] FavoritesWith(params string[] kennungen)
    {
        var b = new List<byte> { 0x00 };
        foreach (var k in kennungen)
        {
            var text = System.Text.Encoding.Unicode.GetBytes(k + "\0");
            var laenge = 8 + 2 + text.Length + 2;
            b.AddRange(BitConverter.GetBytes((ushort)laenge));
            b.AddRange(new byte[] { 0x00, 0x00, 0x1D, 0x00, 0xEF, 0xBE, 0x02, 0x00 });
            b.AddRange(text);
            b.AddRange(new byte[] { 0x1C, 0x00 });
        }
        b.Add(0xFF);
        return b.ToArray();
    }

    private static void AppIdsCheck()
    {
        Console.WriteLine("\n== Taskbar: app IDs in Taskband\\Favorites ==");
        Check("IDs of a Windows Server 2025", Taskbar.AppIds(Convert.FromBase64String(FavoritesServer))
            .SequenceEqual(new[] { "Microsoft.Windows.Explorer", "MSEdge" }), string.Join(", ", Taskbar.AppIds(Convert.FromBase64String(FavoritesServer))));
        var fav = FavoritesWith("E7CF176E110C211B", Taskbar.KnownFolderProgramFilesX86 + @"\Hersteller\app.exe");
        Check("IDs of a Windows 10 PC (Firefox 32 bit, program in x86)",
            Taskbar.AppIds(fav).SequenceEqual(new[] { "E7CF176E110C211B", Taskbar.KnownFolderProgramFilesX86 + @"\Hersteller\app.exe" }));
        Check("IDs: nothing saved", Taskbar.AppIds(null).Count == 0 && Taskbar.AppIds(new byte[] { 0x20, 0, 0x1D, 0, 0xEF, 0xBE, 0, 0, 0, 0, 0, 0 }).Count == 0);
        var ersetzt = Taskbar.ReplaceAppId(fav, "E7CF176E110C211B", "308046B0AF4A39CB");
        Check("ID replaced, same length", ersetzt.Length == fav.Length && Taskbar.AppIds(ersetzt)[0] == "308046B0AF4A39CB" && Taskbar.AppIds(fav)[0] == "E7CF176E110C211B");
        bool abgelehnt = false;
        try { Taskbar.ReplaceAppId(fav, "MSEdge", "Firefox"); } catch (ArgumentException) { abgelehnt = true; }
        Check("ID of a different length: rejected", abgelehnt);

        var mozilla = new Dictionary<string, string> { ["E7CF176E110C211B"] = "308046B0AF4A39CB", ["ABC"] = "308046B0AF4A39CB", ["308046B0AF4A39CB"] = "308046B0AF4A39CB" };
        var ordner = new Dictionary<string, string>
        {
            [Taskbar.KnownFolderProgramFilesX86] = @"C:\Program Files (x86)",
            [Taskbar.KnownFolderProgramFilesX64] = @"C:\Program Files",
        };
        var da = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Program Files\Neu64\app.exe", @"C:\Program Files (x86)\Alt86\app.exe" };
        string? NewId(string k) => Taskbar.NewAppId(k, mozilla, ordner, p => da.Contains(p.Replace('/', '\\')));
        Check("Firefox 32 -> 64 bit", NewId("E7CF176E110C211B") == "308046B0AF4A39CB");
        Check("Firefox: same installation or different length - stays", NewId("308046B0AF4A39CB") is null && NewId("ABC") is null);
        Check("program from x86, 64 bit here", NewId(Taskbar.KnownFolderProgramFilesX86 + @"\Neu64\app.exe") == Taskbar.KnownFolderProgramFilesX64 + @"\Neu64\app.exe");
        Check("program lives here as there - stays", NewId(Taskbar.KnownFolderProgramFilesX86 + @"\Alt86\app.exe") is null);
        Check("program does not exist here - stays", NewId(Taskbar.KnownFolderProgramFilesX86 + @"\Fehlt\app.exe") is null);
        Check("own ID, unknown folder - stays", NewId("Hersteller.Programm.Client.1") is null
            && NewId("{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\SnippingTool.exe") is null && NewId("{kurz}\\x.exe") is null);
    }

    /// <summary>With real shortcuts - Windows only (IShellLink).</summary>
    [SupportedOSPlatform("windows")]
    private static void ShortcutsRealCheck(string root)
    {
        Console.WriteLine("\n== Taskbar: adjust shortcuts (real) ==");
        var programme = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programme86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var neuOrdner = Path.Combine(programme, "DaSiTest-Fuchs");
        var altOrdner = Path.Combine(programme86, "DaSiTest-Fuchs");
        try
        {
            Directory.CreateDirectory(neuOrdner);
            var exe = Path.Combine(neuOrdner, "fuchs.exe");
            File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), exe, true);
            if (Directory.Exists(altOrdner)) Directory.Delete(altOrdner, true);

            var ordner = Path.Combine(root, "verknuepfungen");
            Directory.CreateDirectory(ordner);
            var altesZiel = Path.Combine(altOrdner, "fuchs.exe");
            // Like Firefox: the app ID is the hash of the installation folder.
            Shortcut.Create(Path.Combine(ordner, "Fuchs.lnk"), altesZiel, MozillaProfile.InstallHash(altOrdner));
            Shortcut.Create(Path.Combine(ordner, "Weg.lnk"), @"C:\DaSiTest-gibt-es-nicht\weg.exe");
            Shortcut.Create(Path.Combine(ordner, "Da.lnk"), Path.Combine(Environment.SystemDirectory, "cmd.exe"), "DaSi.Test.Da");

            var gelesen = Shortcut.Read(Path.Combine(ordner, "Fuchs.lnk"));
            Check("read shortcut: target, folder, icon, app ID",
                gelesen is not null && gelesen.Target.Equals(altesZiel, StringComparison.OrdinalIgnoreCase)
                && gelesen.WorkingDirectory.Equals(altOrdner, StringComparison.OrdinalIgnoreCase)
                && gelesen.AppId == MozillaProfile.InstallHash(altOrdner), $"{gelesen}");
            Check("no shortcut: nothing to read", Shortcut.Read(Path.Combine(ordner, "gibtsnicht.lnk")) is null);
            Check("no shortcut: nothing to adjust", !Shortcut.SetTarget(Path.Combine(ordner, "gibtsnicht.lnk"), exe));

            var c = new CancellationTokenState();
            var log = new CapturedLog();
            var d = new BackupService(new ProcessRunner(c), c, log.Write) { SourcePath = root, BackupPath = root };
            var ohneProgramm = d.CheckTaskbarTargets(ordner, new[] { "Da.lnk", "Fuchs.lnk", "Weg.lnk" });
            Check("missing program reported back", ohneProgramm.SequenceEqual(new[] { "Weg.lnk" }), string.Join(", ", ohneProgramm));

            var fuchs = Shortcut.Read(Path.Combine(ordner, "Fuchs.lnk"));
            Check("fox: switched to the 64-bit folder, including working folder and icon",
                fuchs is not null && fuchs.Target.Equals(exe, StringComparison.OrdinalIgnoreCase)
                && fuchs.WorkingDirectory.Equals(neuOrdner, StringComparison.OrdinalIgnoreCase)
                && fuchs.IconPath.Equals(exe, StringComparison.OrdinalIgnoreCase), $"{fuchs}");
            Check("fox: app ID of the new installation", fuchs?.AppId == MozillaProfile.InstallHash(MozillaProfile.RealPath(neuOrdner)), fuchs?.AppId);
            Check("present: unchanged", Shortcut.Read(Path.Combine(ordner, "Da.lnk"))?.AppId == "DaSi.Test.Da");
            Check("log: adjusted and missing",
                log.Has("[INFO] Taskleiste: Fuchs zeigte auf") && log.Has("die Verknüpfung ist umgestellt")
                && log.Has("[WARNUNG] Taskleiste: Diese angehefteten Programme gibt es auf diesem PC (noch) nicht: Weg (C:\\DaSiTest-gibt-es-nicht\\weg.exe)")
                && !log.Has("Da ("), log.Text);

            // App IDs in Favorites: 32-bit Firefox -> the Firefox here, a program from
            // "Program Files (x86)" -> is in "Program Files" here.
            var kennungFuchs = Taskbar.KnownFolderProgramFilesX86 + @"\DaSiTest-Fuchs\fuchs.exe";
            var fav = FavoritesWith("E7CF176E110C211B", kennungFuchs, "Microsoft.Windows.Explorer", "Hersteller.Programm.Client.1");
            var band = new List<DesignEntry>
            {
                new() { Group = "Taskleiste", Key = Taskbar.TaskbandKey, Name = "Favorites", Kind = "Binary", Value = Convert.ToBase64String(fav) },
                new() { Group = "Taskleiste", Key = Taskbar.TaskbandKey, Name = "FavoritesResolve", Kind = "Binary", Value = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes("x E7CF176E110C211B y")) },
                new() { Group = "Taskleiste", Key = Taskbar.TaskbandKey, Name = "FavoritesVersion", Kind = "DWord", Value = "3" },
            };
            d.TestInstallations = new List<string> { @"C:\Program Files\Mozilla Firefox" };
            log.Clear();
            var angepasst = d.AdjustAppIds(band);
            var kennungen = Taskbar.AppIds(Taskbar.Favorites(angepasst));
            Check("IDs: Firefox and program adjusted to this PC, the others stay",
                kennungen.SequenceEqual(new[] { "308046B0AF4A39CB", Taskbar.KnownFolderProgramFilesX64 + @"\DaSiTest-Fuchs\fuchs.exe", "Microsoft.Windows.Explorer", "Hersteller.Programm.Client.1" }),
                string.Join(", ", kennungen));
            Check("IDs: also in FavoritesResolve, the backup itself unchanged",
                System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(angepasst[1].Value)).Contains("308046B0AF4A39CB")
                && Taskbar.AppIds(Taskbar.Favorites(band))[0] == "E7CF176E110C211B" && angepasst[2].Value == "3");
            Check("IDs: in the log", log.Has("[INFO] Taskleiste: Kennungen an die Programme dieses PCs angepasst") && log.Has("E7CF176E110C211B -> 308046B0AF4A39CB"), log.Text);
            log.Clear();
            var ohne = d.AdjustAppIds(band.Skip(2).ToList());
            Check("IDs: without Favorites nothing to do", ohne.Count == 1 && !log.Has("Kennungen"), log.Text);
            d.TestInstallations = new List<string>();
            Check("IDs: no Firefox here - the Firefox ID stays",
                Taskbar.AppIds(Taskbar.Favorites(d.AdjustAppIds(band)))[0] == "E7CF176E110C211B");
        }
        finally
        {
            try { Directory.Delete(neuOrdner, true); } catch { }
        }
    }
}
