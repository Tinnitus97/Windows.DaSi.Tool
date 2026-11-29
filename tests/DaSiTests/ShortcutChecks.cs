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
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Program Files\Mozilla Firefox\firefox.exe",
            @"C:\Program Files (x86)\Alt\alt.exe",
            @"D:\Programme\Eigen\eigen.exe",
            @"C:\Program Files\Microsoft Office\root\Office16\EXCEL.EXE",
        };
        string? AppPath(string file) => file.Equals("EXCEL.EXE", StringComparison.OrdinalIgnoreCase)
            ? @"C:\Program Files\Microsoft Office\root\Office16\EXCEL.EXE" : null;
        string? NewTarget(string target, string p = @"C:\Program Files", string p86 = @"C:\Program Files (x86)")
            => Taskbar.NewTarget(target, present.Contains, AppPath, p, p86);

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
        var names = new[] { "File Explorer.lnk", "microsoft edge.LNK", "Firefox.lnk", "" };
        Check("Favorites: which shortcuts are pinned (also at an odd position, case does not matter)",
            Taskbar.PinnedNames(fav, names).SequenceEqual(new[] { "File Explorer.lnk", "microsoft edge.LNK" }), string.Join(", ", Taskbar.PinnedNames(fav, names)));
        Check("Favorites: nothing saved - no names", Taskbar.PinnedNames(null, names).Count == 0 && Taskbar.PinnedNames(new byte[] { 0 }, names).Count == 0);
        var band = new List<DesignEntry>
        {
            new() { Group = "Taskleiste", Key = Taskbar.TaskbandKey, Name = "FavoritesVersion", Kind = "DWord", Value = "3" },
            new() { Group = "Taskleiste", Key = Taskbar.TaskbandKey, Name = "Favorites", Kind = "Binary", Value = FavoritesServer },
        };
        Check("Favorites read from the backup", Taskbar.Favorites(band)?.Length == fav.Length);
        var entries = Taskbar.Entries(fav, new[] { "File Explorer.lnk", "Microsoft Edge.lnk" });
        Check("Favorites: entries with shortcut and app ID",
            entries.SequenceEqual(new[] { new Taskbar.Entry("File Explorer.lnk", "Microsoft.Windows.Explorer"), new Taskbar.Entry("Microsoft Edge.lnk", "MSEdge") }),
            string.Join(", ", entries));
        Check("Favorites: entries without a known shortcut, truncated, empty",
            Taskbar.Entries(fav, Array.Empty<string>()).Select(e => e.ShortcutFile).All(v => v is null)
            && Taskbar.Entries(fav[..300], Array.Empty<string>()).Count == 0 && Taskbar.Entries(null, Array.Empty<string>()).Count == 0);
        Check("Favorites missing or broken", Taskbar.Favorites(band.Take(1)) is null
            && Taskbar.Favorites(new[] { new DesignEntry { Name = "Favorites", Kind = "Binary", Value = "kein base64!" } }) is null);
    }

    /// <summary>A Favorites value with one BEEF001D block (app ID) per ID - the way Windows writes it.</summary>
    private static byte[] FavoritesWith(params string[] identifiers)
    {
        var b = new List<byte> { 0x00 };
        foreach (var k in identifiers)
        {
            var text = System.Text.Encoding.Unicode.GetBytes(k + "\0");
            var length = 8 + 2 + text.Length + 2;
            b.AddRange(BitConverter.GetBytes((ushort)length));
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
        var replaced = Taskbar.ReplaceAppId(fav, "E7CF176E110C211B", "308046B0AF4A39CB");
        Check("ID replaced, same length", replaced.Length == fav.Length && Taskbar.AppIds(replaced)[0] == "308046B0AF4A39CB" && Taskbar.AppIds(fav)[0] == "E7CF176E110C211B");
        bool rejected = false;
        try { Taskbar.ReplaceAppId(fav, "MSEdge", "Firefox"); } catch (ArgumentException) { rejected = true; }
        Check("ID of a different length: rejected", rejected);

        var mozilla = new Dictionary<string, string> { ["E7CF176E110C211B"] = "308046B0AF4A39CB", ["ABC"] = "308046B0AF4A39CB", ["308046B0AF4A39CB"] = "308046B0AF4A39CB" };
        var folder = new Dictionary<string, string>
        {
            [Taskbar.KnownFolderProgramFilesX86] = @"C:\Program Files (x86)",
            [Taskbar.KnownFolderProgramFilesX64] = @"C:\Program Files",
        };
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Program Files\Neu64\app.exe", @"C:\Program Files (x86)\Alt86\app.exe" };
        string? NewId(string k) => Taskbar.NewAppId(k, mozilla, folder, p => present.Contains(p.Replace('/', '\\')));
        Check("Firefox 32 -> 64 bit", NewId("E7CF176E110C211B") == "308046B0AF4A39CB");
        Check("Firefox: same installation or different length - stays", NewId("308046B0AF4A39CB") is null && NewId("ABC") is null);
        Check("program from x86, 64 bit here", NewId(Taskbar.KnownFolderProgramFilesX86 + @"\Neu64\app.exe") == Taskbar.KnownFolderProgramFilesX64 + @"\Neu64\app.exe");
        Check("program lives here as there - stays", NewId(Taskbar.KnownFolderProgramFilesX86 + @"\Alt86\app.exe") is null);
        Check("program does not exist here - stays", NewId(Taskbar.KnownFolderProgramFilesX86 + @"\Fehlt\app.exe") is null);
        Check("own ID, unknown folder - stays", NewId("Hersteller.Programm.Client.1") is null
            && NewId("{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\SnippingTool.exe") is null && NewId("{kurz}\\x.exe") is null);

        // Programs of Windows itself that Windows 11 no longer has (seen
        // 2026-11-29: the Snipping Tool of Windows 10) - installing does not help.
        Check("part of Windows: Windows folder (also another spelling), WordPad, Internet Explorer",
            Taskbar.IsWindowsComponent(@"C:\WINDOWS\system32\SnippingTool.exe", @"C:\Windows")
            && Taskbar.IsWindowsComponent(@"D:\Win\notepad.exe", @"D:\Win\")
            && Taskbar.IsWindowsComponent(@"C:\Windows\System32\mip.exe", "")
            && Taskbar.IsWindowsComponent(@"C:\Program Files\Windows NT\Accessories\wordpad.exe", @"C:\Windows")
            && Taskbar.IsWindowsComponent(@"C:\Program Files (x86)\Internet Explorer\iexplore.exe", @"C:\Windows"));
        Check("not part of Windows: programs, other folders named like Windows",
            !Taskbar.IsWindowsComponent(@"C:\Program Files (x86)\Tobit InfoCenter\DVWIN32.EXE", @"C:\Windows")
            && !Taskbar.IsWindowsComponent(@"C:\WindowsApps-Kopie\x.exe", @"C:\Windows")
            && !Taskbar.IsWindowsComponent(@"C:\Daten\Windows\x.exe", @"C:\Windows")
            && !Taskbar.IsWindowsComponent("", @"C:\Windows"));

        // The success line counts what the taskbar can show.
        var all = new List<string> { "Datei-Explorer.lnk", "Firefox.lnk", "Snipping Tool.lnk", "Weg.lnk" };
        Check("success line: everything there - as before",
            Taskbar.RestoredMessage(all, new List<string>())
                == "[ERFOLG] Taskleiste wiederhergestellt: 4 Verknüpfungen (Datei-Explorer, Firefox, Snipping Tool, Weg) und die angehefteten Apps in der gesicherten Reihenfolge.");
        var partly = Taskbar.RestoredMessage(all, new List<string> { "snipping tool.lnk", "Weg.lnk" });
        Check("success line: programs missing - visible count instead of 'all 4'",
            partly.StartsWith("[ERFOLG] Taskleiste wiederhergestellt: 2 von 4 Verknüpfungen sichtbar (Datei-Explorer, Firefox), dazu die angehefteten Apps")
            && partly.Contains("Die übrigen 2 sind angeheftet"), partly);
        Check("success line: one missing, none visible, no shortcuts at all",
            Taskbar.RestoredMessage(new List<string> { "Weg.lnk" }, new List<string> { "Weg.lnk" }).Contains("0 von 1 Verknüpfungen sichtbar, dazu")
            && Taskbar.RestoredMessage(all.Take(2).ToList(), new List<string> { "Firefox.lnk" }).Contains("Die übrige ist angeheftet")
            && Taskbar.RestoredMessage(new List<string>(), new List<string>()) == "[ERFOLG] Taskleiste wiederhergestellt: die angehefteten Apps in der gesicherten Reihenfolge.");

        // After the Explorer restart: shortcuts without a program were named
        // before - no second warning for them; pinned apps without a shortcut
        // still get one.
        var c = new CancellationTokenState();
        var log = new CapturedLog();
        var d = new BackupService(new ProcessRunner(c), c, log.Write) { ReadTaskbarView = () => new HashSet<string> { "Microsoft.Windows.Explorer", "308046B0AF4A39CB" } };
        var entries = new List<Taskbar.Entry>
        {
            new("Datei-Explorer.lnk", "Microsoft.Windows.Explorer"), new("Firefox.lnk", "308046B0AF4A39CB"),
            new("Weg.lnk", "Hersteller.Weg"), new("Snipping Tool.lnk", "Microsoft.Windows.SnippingTool"), new(null, "Hersteller.App_8wekyb3d8bbwe!App"),
        };
        var ok = d.CheckTaskbarVisible(entries, new List<string> { "Weg.lnk", "Snipping Tool.lnk" });
        Check("visible check: shortcuts named before not again, only the missing app",
            ok && log.Has("[WARNUNG] Die Taskleiste zeigt diese Symbole nicht - das Programm fehlt hier (noch): Hersteller.App_8wekyb3d8bbwe!App.")
            && !log.Has("Weg,") && !log.Has("Snipping Tool") && log.Has("[INFO] Die Taskleiste zeigt 2 von 5 gesicherten Symbolen."), log.Text);
        log.Clear();
        d.CheckTaskbarVisible(entries.Take(4).ToList(), new List<string> { "Weg.lnk", "Snipping Tool.lnk" });
        Check("visible check: only shortcuts without a program - no warning at all", !log.Has("[WARNUNG]") && log.Has("zeigt 2 von 4"), log.Text);
    }

    /// <summary>With real shortcuts - Windows only (IShellLink).</summary>
    [SupportedOSPlatform("windows")]
    private static void ShortcutsRealCheck(string root)
    {
        Console.WriteLine("\n== Taskbar: adjust shortcuts (real) ==");
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programs86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var newDir = Path.Combine(programs, "DaSiTest-Fuchs");
        var oldFolder = Path.Combine(programs86, "DaSiTest-Fuchs");
        try
        {
            Directory.CreateDirectory(newDir);
            var exe = Path.Combine(newDir, "fuchs.exe");
            File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), exe, true);
            if (Directory.Exists(oldFolder)) Directory.Delete(oldFolder, true);

            var folder = Path.Combine(root, "verknuepfungen");
            Directory.CreateDirectory(folder);
            var oldTarget = Path.Combine(oldFolder, "fuchs.exe");
            // Like Firefox: the app ID is the hash of the installation folder.
            Shortcut.Create(Path.Combine(folder, "Fuchs.lnk"), oldTarget, MozillaProfile.InstallHash(oldFolder));
            Shortcut.Create(Path.Combine(folder, "Weg.lnk"), @"C:\DaSiTest-gibt-es-nicht\weg.exe");
            // A program of Windows that this Windows version does not have (like SnippingTool.exe of Windows 10).
            var ofWindows = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "DaSiTest-Werkzeug.exe");
            Shortcut.Create(Path.Combine(folder, "Werkzeug.lnk"), ofWindows);
            Shortcut.Create(Path.Combine(folder, "Da.lnk"), Path.Combine(Environment.SystemDirectory, "cmd.exe"), "DaSi.Test.Da");

            var read = Shortcut.Read(Path.Combine(folder, "Fuchs.lnk"));
            Check("read shortcut: target, folder, icon, app ID",
                read is not null && read.Target.Equals(oldTarget, StringComparison.OrdinalIgnoreCase)
                && read.WorkingDirectory.Equals(oldFolder, StringComparison.OrdinalIgnoreCase)
                && read.AppId == MozillaProfile.InstallHash(oldFolder), $"{read}");
            Check("no shortcut: nothing to read", Shortcut.Read(Path.Combine(folder, "gibtsnicht.lnk")) is null);
            Check("no shortcut: nothing to adjust", !Shortcut.SetTarget(Path.Combine(folder, "gibtsnicht.lnk"), exe));

            var c = new CancellationTokenState();
            var log = new CapturedLog();
            var d = new BackupService(new ProcessRunner(c), c, log.Write) { SourcePath = root, BackupPath = root };
            var withoutProgram = d.CheckTaskbarTargets(folder, new[] { "Da.lnk", "Fuchs.lnk", "Weg.lnk", "Werkzeug.lnk" });
            Check("missing programs reported back (also the one of Windows)", withoutProgram.SequenceEqual(new[] { "Weg.lnk", "Werkzeug.lnk" }), string.Join(", ", withoutProgram));
            Check("program of Windows: a notice of its own - 'install' would not help",
                log.Has($"[WARNUNG] Taskleiste: Diese angehefteten Windows-Programme gibt es in dieser Windows-Fassung nicht mehr: Werkzeug ({ofWindows})")
                && log.Has("per Rechtsklick > \"An Taskleiste anheften\"") && !log.Has("(noch) nicht: Weg (C:\\DaSiTest-gibt-es-nicht\\weg.exe), Werkzeug"), log.Text);

            var fox = Shortcut.Read(Path.Combine(folder, "Fuchs.lnk"));
            Check("fox: switched to the 64-bit folder, including working folder and icon",
                fox is not null && fox.Target.Equals(exe, StringComparison.OrdinalIgnoreCase)
                && fox.WorkingDirectory.Equals(newDir, StringComparison.OrdinalIgnoreCase)
                && fox.IconPath.Equals(exe, StringComparison.OrdinalIgnoreCase), $"{fox}");
            Check("fox: app ID of the new installation", fox?.AppId == MozillaProfile.InstallHash(MozillaProfile.RealPath(newDir)), fox?.AppId);
            Check("present: unchanged", Shortcut.Read(Path.Combine(folder, "Da.lnk"))?.AppId == "DaSi.Test.Da");
            Check("log: adjusted and missing",
                log.Has("[INFO] Taskleiste: Fuchs zeigte auf") && log.Has("die Verknüpfung ist umgestellt")
                && log.Has("[WARNUNG] Taskleiste: Diese angehefteten Programme gibt es auf diesem PC (noch) nicht: Weg (C:\\DaSiTest-gibt-es-nicht\\weg.exe)")
                && !log.Has("Da ("), log.Text);

            // App IDs in Favorites: 32-bit Firefox -> the Firefox here, a program from
            // "Program Files (x86)" -> is in "Program Files" here.
            var foxId = Taskbar.KnownFolderProgramFilesX86 + @"\DaSiTest-Fuchs\fuchs.exe";
            var fav = FavoritesWith("E7CF176E110C211B", foxId, "Microsoft.Windows.Explorer", "Hersteller.Programm.Client.1");
            var band = new List<DesignEntry>
            {
                new() { Group = "Taskleiste", Key = Taskbar.TaskbandKey, Name = "Favorites", Kind = "Binary", Value = Convert.ToBase64String(fav) },
                new() { Group = "Taskleiste", Key = Taskbar.TaskbandKey, Name = "FavoritesResolve", Kind = "Binary", Value = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes("x E7CF176E110C211B y")) },
                new() { Group = "Taskleiste", Key = Taskbar.TaskbandKey, Name = "FavoritesVersion", Kind = "DWord", Value = "3" },
            };
            d.TestInstallations = new List<string> { @"C:\Program Files\Mozilla Firefox" };
            log.Clear();
            var adjusted = d.AdjustAppIds(band);
            var identifiers = Taskbar.AppIds(Taskbar.Favorites(adjusted));
            Check("IDs: Firefox and program adjusted to this PC, the others stay",
                identifiers.SequenceEqual(new[] { "308046B0AF4A39CB", Taskbar.KnownFolderProgramFilesX64 + @"\DaSiTest-Fuchs\fuchs.exe", "Microsoft.Windows.Explorer", "Hersteller.Programm.Client.1" }),
                string.Join(", ", identifiers));
            Check("IDs: also in FavoritesResolve, the backup itself unchanged",
                System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(adjusted[1].Value)).Contains("308046B0AF4A39CB")
                && Taskbar.AppIds(Taskbar.Favorites(band))[0] == "E7CF176E110C211B" && adjusted[2].Value == "3");
            Check("IDs: in the log", log.Has("[INFO] Taskleiste: Kennungen an die Programme dieses PCs angepasst") && log.Has("E7CF176E110C211B -> 308046B0AF4A39CB"), log.Text);
            log.Clear();
            var without = d.AdjustAppIds(band.Skip(2).ToList());
            Check("IDs: without Favorites nothing to do", without.Count == 1 && !log.Has("Kennungen"), log.Text);
            d.TestInstallations = new List<string>();
            Check("IDs: no Firefox here - the Firefox ID stays",
                Taskbar.AppIds(Taskbar.Favorites(d.AdjustAppIds(band)))[0] == "E7CF176E110C211B");
        }
        finally
        {
            try { Directory.Delete(newDir, true); } catch { }
        }
    }
}
