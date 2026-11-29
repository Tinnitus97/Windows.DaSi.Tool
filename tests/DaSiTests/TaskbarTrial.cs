using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using System.Text;
using System.Windows.Automation;
using Microsoft.Win32;
using WindowsDaSiTool.Services;

namespace DaSiTests;

/// <summary>
/// Trial on real Windows: what does Explorer do with restored taskbar
/// icons? Reason: after a restore (backup from another PC) the taskbar was
/// empty, although shortcuts and Taskband values had been restored and the
/// log reported "success".
///
/// Prints the state (Taskband values, shortcuts with their targets, visible
/// taskbar buttons) and plays through: back up, clear, restore - once
/// unchanged, once with a shortcut whose target does not exist. At the end
/// the original state comes back.
/// </summary>
internal static partial class Program
{
    [SupportedOSPlatform("windows")]
    private static void TaskbarTrial(string root)
    {
        Console.WriteLine("\n== Taskbar: trial on real Windows ==");
        using (var nt = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            Console.WriteLine($"         Windows: {nt?.GetValue("ProductName")} {nt?.GetValue("DisplayVersion")}, Build {nt?.GetValue("CurrentBuild")}.{nt?.GetValue("UBR")}");
        if (!ExplorerRestart.TaskbarPresent())
        {
            Console.WriteLine("         (no taskbar on this runner - skipped)");
            return;
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var pinFolder = Taskbar.PinFolder(profile);
        Directory.CreateDirectory(pinFolder);
        var original = ReadTaskband();
        var originalLnk = Path.Combine(root, "tl-original");
        Directory.CreateDirectory(originalLnk);
        foreach (var n in Taskbar.Shortcuts(pinFolder)) File.Copy(Path.Combine(pinFolder, n), Path.Combine(originalLnk, n));

        try
        {
            var buttonsBefore = DumpTaskbar("Ausgangslage", pinFolder, withContent: true);

            // 1. Back up through the service.
            var c = new CancellationTokenState();
            var log = new CapturedLog();
            var backup = Path.Combine(root, "tl-sicherung");
            new BackupService(new ProcessRunner(c), c, log.Write) { SourcePath = profile, BackupPath = backup }.BackupDesktopIcons().Wait();
            foreach (var z in log.Lines.Where(z => z.Contains("Taskleiste", StringComparison.OrdinalIgnoreCase))) Console.WriteLine("         service: " + z.Trim());
            // Keep it for another runner: restore on another PC.
            if (Environment.GetEnvironmentVariable("DASI_TASKBAR_KEEP") is { Length: > 0 } keepFolder && Directory.Exists(backup))
            {
                foreach (var file in Directory.GetFiles(backup, "*", SearchOption.AllDirectories))
                {
                    var target = Path.Combine(keepFolder, Path.GetRelativePath(backup, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target, true);
                }
                Console.WriteLine($"         backup kept: {keepFolder}");
            }

            // 2. Clear and restart Explorer.
            ClearTaskbar(pinFolder);
            DumpTaskbar("geleert", pinFolder, withContent: false);

            // 3. Restore through the service.
            log.Clear();
            new BackupService(new ProcessRunner(c), c, log.Write) { SourcePath = profile, BackupPath = backup }.RestoreDesktopIcons().Wait();
            foreach (var z in log.Lines.Where(z => z.Contains("Taskleiste", StringComparison.OrdinalIgnoreCase) || z.Contains("Explorer"))) Console.WriteLine("         service: " + z.Trim());
            var written = ReadTaskband();
            var buttonsAfter = DumpTaskbar("wiederhergestellt", pinFolder, withContent: false);
            System.Threading.Thread.Sleep(10000);
            var later = ReadTaskband();
            Console.WriteLine($"         Favorites 10 s later: {(SameValue(written, later, "Favorites") ? "unchanged" : "CHANGED BY EXPLORER")}");
            DumpTaskbar("10 s spaeter", pinFolder, withContent: false);
            Console.WriteLine($"         buttons as before: {(buttonsBefore.SequenceEqual(buttonsAfter) ? "yes" : "NO")}");

            // 4. A shortcut whose target does not exist here (like Firefox from
            //    "Program Files (x86)" on a PC with 64-bit Firefox).
            var taskbarBackup = Taskbar.BackupFolder(backup);
            var taskbarJson = Taskbar.Load(backup);
            if (Directory.Exists(taskbarBackup) && taskbarJson is not null)
            {
                string? redirected = null;
                foreach (var lnk in Directory.GetFiles(taskbarBackup, "*.lnk"))
                {
                    var target = LinkTarget(lnk, withArguments: false);
                    if (string.IsNullOrEmpty(target) || !File.Exists(target)) continue;
                    SetLinkTarget(lnk, Path.Combine(@"C:\Program Files (x86)\DaSi-gibt-es-nicht", Path.GetFileName(target)));
                    redirected = Path.GetFileName(lnk);
                    Console.WriteLine($"         {redirected}: target redirected to {LinkTarget(lnk)}");
                    break;
                }
                ClearTaskbar(pinFolder);
                log.Clear();
                new BackupService(new ProcessRunner(c), c, log.Write) { SourcePath = profile, BackupPath = backup }.RestoreDesktopIcons().Wait();
                var written2 = ReadTaskband();
                DumpTaskbar("mit fehlendem Ziel", pinFolder, withContent: false);
                System.Threading.Thread.Sleep(10000);
                Console.WriteLine($"         Favorites 10 s later: {(SameValue(written2, ReadTaskband(), "Favorites") ? "unchanged" : "CHANGED BY EXPLORER")}");
                DumpTaskbar("mit fehlendem Ziel, 10 s spaeter", pinFolder, withContent: false);

                // 4b. The shortcut itself is missing (Taskband points to nothing).
                if (redirected is not null)
                {
                    File.Delete(Path.Combine(taskbarBackup, redirected));
                    ClearTaskbar(pinFolder);
                    log.Clear();
                    new BackupService(new ProcessRunner(c), c, log.Write) { SourcePath = profile, BackupPath = backup }.RestoreDesktopIcons().Wait();
                    foreach (var z in log.Lines.Where(z => z.Contains("Taskleiste", StringComparison.OrdinalIgnoreCase) || z.Contains("fehlen"))) Console.WriteLine("         service: " + z.Trim());
                    var written3 = ReadTaskband();
                    DumpTaskbar("Verknuepfung fehlt", pinFolder, withContent: false);
                    System.Threading.Thread.Sleep(10000);
                    var after3 = ReadTaskband();
                    Console.WriteLine($"         Favorites 10 s later: {(SameValue(written3, after3, "Favorites") ? "unchanged" : "CHANGED BY EXPLORER")}");
                    DumpTaskbar("Verknuepfung fehlt, 10 s spaeter", pinFolder, withContent: true);
                }
            }

            // 6. Does the taskbar match by the app ID (AppUserModelID) in Favorites?
            //    Bend the Edge entry to an unknown ID (same length), then add a
            //    program with that ID.
            var taskbarJson2 = Taskbar.Load(backup);
            if (taskbarJson2 is not null && taskbarJson2.Taskband.Any(e => e.Name == "Favorites"))
            {
                var unknown = Path.Combine(root, "tl-unbekannt");
                foreach (var file in Directory.GetFiles(backup, "*", SearchOption.AllDirectories))
                {
                    var z = Path.Combine(unknown, Path.GetRelativePath(backup, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(z)!);
                    File.Copy(file, z, true);
                }
                var rebuilt = Taskbar.Load(unknown)!;
                foreach (var e in rebuilt.Taskband.Where(e => e.Kind == "Binary"))
                {
                    var b = Convert.FromBase64String(e.Value);
                    var old2 = System.Text.Encoding.Unicode.GetBytes("MSEdge");
                    var fresh2 = System.Text.Encoding.Unicode.GetBytes("DaSiXY");
                    int n2 = 0;
                    for (int i = 0; i + old2.Length <= b.Length; i++)
                        if (b.AsSpan(i, old2.Length).SequenceEqual(old2)) { fresh2.CopyTo(b, i); n2++; }
                    e.Value = Convert.ToBase64String(b);
                    Console.WriteLine($"         {e.Name}: MSEdge -> DaSiXY ({n2}x)");
                }
                Taskbar.Save(unknown, rebuilt);
                // The Edge shortcut itself is missing since step 4b - Edge hangs on the ID alone.
                ClearTaskbar(pinFolder);
                log.Clear();
                new BackupService(new ProcessRunner(c), c, log.Write) { SourcePath = profile, BackupPath = unknown }.RestoreDesktopIcons().Wait();
                foreach (var z in log.Lines.Where(z => z.Contains("Taskleiste", StringComparison.OrdinalIgnoreCase))) Console.WriteLine("         service: " + z.Trim());
                var written6 = ReadTaskband();
                DumpTaskbar("App-Kennung unbekannt", pinFolder, withContent: false);
                System.Threading.Thread.Sleep(10000);
                var after6 = ReadTaskband();
                var fav6 = after6.FirstOrDefault(e => e.Name == "Favorites");
                Console.WriteLine($"         Favorites 10 s later: {(SameValue(written6, after6, "Favorites") ? "unchanged" : "CHANGED BY EXPLORER")}, "
                    + $"names DaSiXY: {(fav6 is not null && System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(fav6.Value)).Contains("DaSiXY"))}");
                DumpTaskbar("App-Kennung unbekannt, 10 s spaeter", pinFolder, withContent: true);

                // A program with that ID in the Start menu.
                var start = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "DaSi Probe.lnk");
                var edge = new[] { @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", @"C:\Program Files\Microsoft\Edge\Application\msedge.exe" }.FirstOrDefault(File.Exists);
                if (edge is not null)
                {
                    Shortcut.Create(start, edge, "DaSiXY");
                    Console.WriteLine($"         Start menu: {start} -> {edge}, ID {Shortcut.Read(start)?.AppId}");
                    System.Threading.Thread.Sleep(5000);
                    DumpTaskbar("Programm mit der Kennung nachgereicht (ohne Neustart)", pinFolder, withContent: false);
                    ExplorerRestart.Restart(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
                    System.Threading.Thread.Sleep(5000);
                    DumpTaskbar("Programm mit der Kennung nachgereicht (nach Explorer-Neustart)", pinFolder, withContent: false);
                    File.Delete(start);
                }
            }

            // 7. Entries in the format of an old Windows 10 (root without the
            //    extension block, 20 instead of 58 bytes) - does Windows take them?
            if (Taskbar.Load(backup) is { } taskbar7 && Taskbar.Favorites(taskbar7.Taskband) is { } fav7)
            {
                var old7 = new List<byte> { };
                int pos = 0, rebuilt7 = 0;
                while (pos + 5 <= fav7.Length && fav7[pos] == 0x00)
                {
                    var length = (int)BitConverter.ToUInt32(fav7, pos + 1);
                    var data = fav7.AsSpan(pos + 5, length).ToArray();
                    if (data.Length > 20 && data[0] == 0x3A && data[1] == 0 && data[2] == 0x1F)
                    {
                        var shortBytes = new List<byte> { 0x14, 0x00 };
                        shortBytes.AddRange(data.AsSpan(2, 18).ToArray());
                        shortBytes.AddRange(data.AsSpan(0x3A).ToArray());
                        data = shortBytes.ToArray();
                        rebuilt7++;
                    }
                    old7.Add(0x00);
                    old7.AddRange(BitConverter.GetBytes((uint)data.Length));
                    old7.AddRange(data);
                    pos += 5 + length;
                }
                old7.AddRange(fav7.AsSpan(pos).ToArray());
                var folder7 = Path.Combine(root, "tl-altes-format");
                foreach (var file in Directory.GetFiles(backup, "*", SearchOption.AllDirectories))
                {
                    var z = Path.Combine(folder7, Path.GetRelativePath(backup, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(z)!);
                    File.Copy(file, z, true);
                }
                taskbar7.Taskband.First(e => e.Name == "Favorites").Value = Convert.ToBase64String(old7.ToArray());
                Taskbar.Save(folder7, taskbar7);
                Console.WriteLine($"   == old format: {rebuilt7} entries rebuilt, {fav7.Length} -> {old7.Count} bytes ==");
                ClearTaskbar(pinFolder);
                log.Clear();
                new BackupService(new ProcessRunner(c), c, log.Write) { SourcePath = profile, BackupPath = folder7 }.RestoreDesktopIcons().Wait();
                foreach (var z in log.Lines.Where(z => z.Contains("Taskleiste", StringComparison.OrdinalIgnoreCase))) Console.WriteLine("         service: " + z.Trim());
                DumpTaskbar("altes Format", pinFolder, withContent: false);
            }

            // 5. The backup of another PC (another runner, another Windows).
            if (Environment.GetEnvironmentVariable("DASI_TASKBAR_FOREIGN") is { Length: > 0 } foreign && Directory.Exists(foreign))
            {
                Console.WriteLine($"   == backup of another PC: {foreign} ==");
                var loadedTaskbar = Taskbar.Load(foreign);
                Console.WriteLine($"         backed up on {loadedTaskbar?.Computer}: {string.Join(", ", loadedTaskbar?.Shortcuts ?? new List<string>())}, Taskband: {string.Join(", ", loadedTaskbar?.Taskband.Select(e => e.Name) ?? Array.Empty<string>())}");
                ClearTaskbar(pinFolder);
                log.Clear();
                new BackupService(new ProcessRunner(c), c, log.Write) { SourcePath = profile, BackupPath = foreign }.RestoreDesktopIcons().Wait();
                foreach (var z in log.Lines.Where(z => z.Contains("Taskleiste", StringComparison.OrdinalIgnoreCase) || z.Contains("Explorer"))) Console.WriteLine("         service: " + z.Trim());
                var writtenForeign = ReadTaskband();
                DumpTaskbar("fremde Sicherung wiederhergestellt", pinFolder, withContent: true);
                System.Threading.Thread.Sleep(10000);
                Console.WriteLine($"         Favorites 10 s later: {(SameValue(writtenForeign, ReadTaskband(), "Favorites") ? "unchanged" : "CHANGED BY EXPLORER")}");
                DumpTaskbar("fremde Sicherung, 10 s spaeter", pinFolder, withContent: true);
                ExplorerRestart.Restart(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
                System.Threading.Thread.Sleep(5000);
                DumpTaskbar("fremde Sicherung, nach noch einem Explorer-Neustart", pinFolder, withContent: false);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("         trial cancelled: " + ex);
        }
        finally
        {
            // Back to the original state.
            try
            {
                foreach (var old in Directory.GetFiles(pinFolder, "*.lnk")) File.Delete(old);
                foreach (var n in Directory.GetFiles(originalLnk)) File.Copy(n, Path.Combine(pinFolder, Path.GetFileName(n)), true);
                using (var k = Registry.CurrentUser.CreateSubKey(Taskbar.TaskbandKey))
                    foreach (var n in k.GetValueNames()) k.DeleteValue(n, false);
                foreach (var e in original) DesignRegistry.Write(Registry.CurrentUser, e);
                ExplorerRestart.Restart(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
                DumpTaskbar("Ausgangslage zurueck", pinFolder, withContent: false);
            }
            catch (Exception ex) { Console.WriteLine("         starting state NOT restored: " + ex.Message); }
        }
    }

    [SupportedOSPlatform("windows")]
    private static List<DesignEntry> ReadTaskband()
    {
        var result = new List<DesignEntry>();
        using var k = Registry.CurrentUser.OpenSubKey(Taskbar.TaskbandKey);
        foreach (var name in k?.GetValueNames() ?? Array.Empty<string>())
            if (DesignRegistry.Read(Registry.CurrentUser, Taskbar.TaskbandKey, name) is { } v)
                result.Add(new DesignEntry { Group = "Taskleiste", Key = Taskbar.TaskbandKey, Name = name, Kind = v.Kind, Value = v.Data });
        return result;
    }

    private static bool SameValue(List<DesignEntry> a, List<DesignEntry> b, string name)
        => a.FirstOrDefault(e => e.Name == name)?.Value == b.FirstOrDefault(e => e.Name == name)?.Value;

    [SupportedOSPlatform("windows")]
    private static void ClearTaskbar(string pinFolder)
    {
        foreach (var old in Directory.GetFiles(pinFolder, "*.lnk")) File.Delete(old);
        using (var k = Registry.CurrentUser.CreateSubKey(Taskbar.TaskbandKey))
            foreach (var n in k.GetValueNames()) k.DeleteValue(n, false);
        var (ok, _) = ExplorerRestart.Restart(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
        Console.WriteLine($"         cleared, Explorer restarted: {ok}");
        System.Threading.Thread.Sleep(3000);
    }

    /// <summary>Prints the state and returns the names of the visible app buttons.</summary>
    [SupportedOSPlatform("windows")]
    private static List<string> DumpTaskbar(string when, string pinFolder, bool withContent)
    {
        Console.WriteLine($"   -- {when} --");
        foreach (var e in ReadTaskband())
        {
            var length = e.Kind == "Binary" ? Convert.FromBase64String(e.Value).Length + " Bytes" : e.Value;
            Console.WriteLine($"         Taskband {e.Name} ({e.Kind}): {length}");
            if (withContent && e.Kind == "Binary")
            {
                var b = Convert.FromBase64String(e.Value);
                Console.WriteLine($"           texts (UTF-16): {string.Join(" | ", ExtractStrings(b, unicode: true))}");
                Console.WriteLine($"           texts (ASCII):  {string.Join(" | ", ExtractStrings(b, unicode: false))}");
                for (int i = 0; i < Math.Min(b.Length, 1024); i += 32)
                    Console.WriteLine($"           {i:X4}: {Convert.ToHexString(b, i, Math.Min(32, b.Length - i))}");
            }
        }
        foreach (var n in Taskbar.Shortcuts(pinFolder))
            Console.WriteLine($"         shortcut {n} -> {LinkTarget(Path.Combine(pinFolder, n))}");
        var appButtons = new List<string>();
        try
        {
            var tray = AutomationElement.FromHandle(FindWindowW("Shell_TrayWnd", null));
            var all = tray.FindAll(TreeScope.Descendants, Condition.TrueCondition);
            Console.WriteLine($"         UIA: {all.Count} elements in the taskbar");
            foreach (AutomationElement el in all)
            {
                var info = el.Current;
                if (info.ControlType != ControlType.Button && info.ControlType != ControlType.ListItem && info.ControlType != ControlType.MenuItem) continue;
                Console.WriteLine($"         {info.ControlType.ProgrammaticName} \"{info.Name}\" [{info.ClassName}] {info.AutomationId}");
                if (info.ClassName.Contains("TaskListButton", StringComparison.OrdinalIgnoreCase)
                    || info.AutomationId.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase))
                    appButtons.Add(info.Name);
            }
        }
        catch (Exception ex) { Console.WriteLine("         UIA: " + ex.Message); }
        TaskbarScreenshot(when);
        appButtons.Sort(StringComparer.OrdinalIgnoreCase);
        Console.WriteLine($"         app buttons: {(appButtons.Count == 0 ? "none" : string.Join(", ", appButtons))}");
        var com = TaskbarView.AppIds();
        Console.WriteLine($"         IDs (TaskbarView): {(com is null ? "not readable" : string.Join(", ", com.OrderBy(k => k, StringComparer.OrdinalIgnoreCase)))}");
        return appButtons;
    }

    /// <summary>Takes a picture of the taskbar and prints it as PNG (Base64) on one line.</summary>
    [SupportedOSPlatform("windows")]
    private static void TaskbarScreenshot(string name)
    {
        try
        {
            var tray = FindWindowW("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero || !GetWindowRect(tray, out var r)) { Console.WriteLine("         (no taskbar for the screenshot)"); return; }
            var image = DesktopScreenshot.CaptureVirtualScreen();
            var part = DesktopScreenshot.Crop(image.Bgra, image.Width, image.Height, r.Left - image.Left, r.Top - image.Top,
                                              r.Right - r.Left, r.Bottom - r.Top, out var w, out var h);
            if (w == 0 || h == 0) { Console.WriteLine("         (taskbar outside the screen)"); return; }
            Console.WriteLine($"DASI-PHOTO {name.Replace(' ', '_')} {Convert.ToBase64String(PngWriter.EncodeBgra(w, h, part))}");
        }
        catch (Exception ex) { Console.WriteLine("         screenshot: " + ex.Message); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    private static IEnumerable<string> ExtractStrings(byte[] b, bool unicode)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        int step = unicode ? 2 : 1;
        for (int i = 0; i + step <= b.Length; i += step)
        {
            char ch = unicode ? (char)(b[i] | (b[i + 1] << 8)) : (char)b[i];
            if (ch >= 0x20 && ch < 0x7F) sb.Append(ch);
            else { if (sb.Length >= 4) result.Add(sb.ToString()); sb.Clear(); }
        }
        if (sb.Length >= 4) result.Add(sb.ToString());
        return result.Distinct().Take(60);
    }

    [SupportedOSPlatform("windows")]
    private static string LinkTarget(string lnk, bool withArguments = true)
    {
        try
        {
            var link = (IShellLinkW)new CShellLink();
            ((IPersistFile)link).Load(lnk, 0);
            var sb = new StringBuilder(1024);
            link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            var args = new StringBuilder(1024);
            link.GetArguments(args, args.Capacity);
            return sb + (withArguments && args.Length > 0 ? " " + args : "");
        }
        catch (Exception ex) { return "(" + ex.Message + ")"; }
    }

    [SupportedOSPlatform("windows")]
    private static void SetLinkTarget(string lnk, string target)
    {
        var link = (IShellLinkW)new CShellLink();
        ((IPersistFile)link).Load(lnk, 2 /* STGM_READWRITE */);
        link.SetPath(target);
        ((IPersistFile)link).Save(lnk, true);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class CShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
