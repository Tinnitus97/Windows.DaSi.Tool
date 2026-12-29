using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace WindowsDaSiTool.Services;

/// <summary>A desktop icon and its position.</summary>
/// <param name="Name">Unique name in the desktop folder, e.g. "Rechnung.pdf" or
/// "::{645FF040-5081-101B-9F08-00AA002F954E}" (Recycle Bin) - independent of the language.</param>
/// <param name="DisplayName">The label below the icon, e.g. "Papierkorb" - for the log and as a
/// fallback when matching.</param>
/// <param name="X">Position in desktop pixels (top left corner = 0,0).</param>
/// <remarks>"Anzeige" is the JSON name of version 1.2.8 and older (see <see cref="DesktopLayout"/>).</remarks>
public sealed record DesktopIcon(string Name, [property: JsonPropertyName("Anzeige")] string DisplayName, int X, int Y);

/// <summary>The backed-up arrangement of the desktop.</summary>
/// <remarks>
/// The JSON names are the German names of version 1.2.8 and older - backups
/// written by any version stay readable, and older versions read new ones.
/// </remarks>
public sealed class DesktopLayout
{
    public int Version { get; set; } = 1;
    [JsonPropertyName("Rechner")] public string Computer { get; set; } = "";
    [JsonPropertyName("Benutzer")] public string User { get; set; } = "";
    [JsonPropertyName("Erstellt")] public DateTime Created { get; set; }
    /// <summary>Size of the desktop area across all monitors, in pixels.</summary>
    [JsonPropertyName("Breite")] public int Width { get; set; }
    [JsonPropertyName("Hoehe")] public int Height { get; set; }
    /// <summary>"Auto arrange icons" was on.</summary>
    [JsonPropertyName("AutomatischAnordnen")] public bool AutoArrange { get; set; }
    /// <summary>"Align icons to grid" was on.</summary>
    [JsonPropertyName("AmRasterAusrichten")] public bool SnapToGrid { get; set; }
    [JsonPropertyName("Symbole")] public List<DesktopIcon> Icons { get; set; } = new();
}

/// <summary>An icon from the backup and where it goes on this desktop.</summary>
/// <param name="Index">Position of the icon in the current desktop's list.</param>
public sealed record IconTarget(DesktopIcon Saved, int Index, int X, int Y);

/// <summary>Which backed-up icon goes where - and which ones do not exist here.</summary>
public sealed record IconPlan(List<IconTarget> Targets, List<DesktopIcon> Missing, bool Scaled);

/// <summary>What happened while restoring.</summary>
/// <param name="TurnedOn">System icons ("This PC" ...) that had to be turned on first.</param>
public sealed record IconResult(int Placed, int Total, List<DesktopIcon> Missing, bool Scaled,
                                  int WidthNow, int HeightNow, bool AutoArrangeTurnedOff,
                                  bool GridChanged, bool AutoArrangeRestored,
                                  IReadOnlyList<string>? TurnedOn = null);

/// <summary>
/// The desktop as Explorer currently shows it. On Windows
/// <see cref="ExplorerDesktop"/>; replaceable, so the flow can be tested
/// without Explorer.
/// </summary>
public interface IDesktopView : IDisposable
{
    (int Width, int Height) Size();
    bool AutoArrange { get; set; }
    bool SnapToGrid { get; set; }
    /// <summary>All icons with their positions. The order is what <see cref="Set"/> refers to.</summary>
    IReadOnlyList<DesktopIcon> Icons();
    /// <summary>Moves the icon with this index (from the last <see cref="Icons"/>) to a position.</summary>
    void Set(int index, int x, int y);
    /// <summary>Makes Explorer reload the desktop (like F5).</summary>
    void Refresh();
}

/// <summary>
/// Backs up the positions of the desktop icons and restores them later -
/// like the program DesktopOK.
///
/// Reading and setting go through the interface Explorer itself offers for
/// its desktop (IFolderView), not by peeking into its memory. Icons are
/// matched by their name in the desktop folder ("Rechnung.pdf", for the
/// Recycle Bin its ID) - which does not depend on the language or on
/// whether Windows shows file extensions.
/// </summary>
public static class DesktopIcons
{
    /// <summary>Subfolder in the backup target.</summary>
    public const string FolderName = "Desktop-Symbole";

    /// <summary>
    /// The system icons from "Desktop icon settings" with their IDs - that is
    /// their name in the desktop folder ("::{...}"), independent of language
    /// and user name. The user folder, for instance, carries the user's name:
    /// "Anwender" on the old, "Anwender123" on the new computer.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, (string De, string En)> SystemIcons =
        new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            ["{20D04FE0-3AEA-1069-A2D8-08002B30309D}"] = ("Dieser PC", "This PC"),
            ["{59031A47-3F72-44A7-89C5-5595FE6B30EE}"] = ("Benutzerordner", "User's files"),
            ["{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}"] = ("Netzwerk", "Network"),
            ["{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}"] = ("Systemsteuerung", "Control Panel"),
            ["{645FF040-5081-101B-9F08-00AA002F954E}"] = ("Papierkorb", "Recycle Bin"),
        };

    /// <summary>"::{20D04FE0-...}" -> "{20D04FE0-...}" if it is a system icon; otherwise null.</summary>
    public static string? SystemIconId(string name)
    {
        if (string.IsNullOrEmpty(name) || !name.StartsWith("::", StringComparison.Ordinal)) return null;
        var identifier = name[2..];
        return SystemIcons.ContainsKey(identifier) ? identifier.ToUpperInvariant() : null;
    }

    /// <summary>
    /// Splits missing icons by whether they come from the user profile: if
    /// their file is in the backup's desktop folder (or it is a system icon),
    /// it comes back with the profile. The others lived elsewhere - usually on
    /// the public desktop for all users, where programs put their shortcut when
    /// they are installed. Those appear only together with the program.
    ///
    /// Without a desktop folder in the backup (only icon positions backed up)
    /// this cannot be told - then they all count as profile icons.
    /// </summary>
    public static (List<DesktopIcon> InProfile, List<DesktopIcon> Foreign) ByOrigin(
        IReadOnlyList<DesktopIcon> missing, string backupDesktop)
    {
        if (!Directory.Exists(backupDesktop)) return (missing.ToList(), new List<DesktopIcon>());
        var inProfile = new List<DesktopIcon>();
        var foreign = new List<DesktopIcon>();
        foreach (var f in missing)
        {
            bool isThere = f.Name.StartsWith("::", StringComparison.Ordinal);
            if (!isThere && f.Name.Length > 0 && f.Name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && f.Name.IndexOf('\\') < 0)
            {
                var path = Path.Combine(backupDesktop, f.Name);
                isThere = File.Exists(path) || Directory.Exists(path);
            }
            (isThere ? inProfile : foreign).Add(f);
        }
        return (inProfile, foreign);
    }

    /// <summary>
    /// The system icons that were on the desktop at backup time but are missing
    /// here - on a freshly set up computer, "This PC" and the user folder are
    /// usually turned off.
    /// </summary>
    public static List<string> MissingSystemIcons(DesktopLayout saved, IReadOnlyList<DesktopIcon> now)
    {
        var present = new HashSet<string>(now.Select(j => SystemIconId(j.Name)).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        return saved.Icons.Select(s => SystemIconId(s.Name)).OfType<string>()
                        .Where(k => !present.Contains(k))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
    }
    public const string FileName = "Symbolpositionen.json";

    /// <summary>How the desktop is opened - on Windows, the Explorer desktop.</summary>
    public static Func<IDesktopView> OpenDesktop { get; set; } = () =>
        OperatingSystem.IsWindows()
            ? ExplorerDesktop.Open()
            : throw new PlatformNotSupportedException(Loc.Tr("Desktop-Symbole gibt es nur unter Windows.", "Desktop icons exist only on Windows."));

    /// <summary>
    /// Tries again as long as <paramref name="retryOn"/> considers the error
    /// temporary - for at most <paramref name="atMost"/>.
    /// </summary>
    internal static T WithWaiting<T>(Func<T> attempt, TimeSpan atMost, Func<Exception, bool> retryOn, TimeSpan? pause = null)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try { return attempt(); }
            catch (Exception ex) when (retryOn(ex) && clock.Elapsed < atMost)
            {
                Thread.Sleep(pause ?? TimeSpan.FromMilliseconds(500));
            }
        }
    }

    public static string FilePath(string backup) => Path.Combine(backup, FolderName, FileName);

    public static bool Exists(string backup)
    {
        try { return File.Exists(FilePath(backup)); } catch { return false; }
    }

    // ------------------------------------------------------------ File

    // Written with DaSiJson.Readable: indented, umlauts readable
    // ("Präsentation.pptx" instead of "Pr\u00E4sentation.pptx").
    public static string Save(string folder, DesktopLayout layout)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, FileName);
        File.WriteAllText(file, JsonSerializer.Serialize(layout, DaSiJson.Readable.DesktopLayout));
        return file;
    }

    /// <summary>Reads a backed-up arrangement - null if there is no (readable) one.</summary>
    public static DesktopLayout? Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var layout = JsonSerializer.Deserialize(File.ReadAllText(file), DaSiJson.Readable.DesktopLayout);
            return layout is { Icons: not null } ? layout : null;
        }
        catch { return null; }
    }

    // ------------------------------------------------------------ Matching

    /// <summary>
    /// Matches each backed-up icon to one on this desktop and converts its
    /// position.
    ///
    /// First by the name in the desktop folder, then - for shortcuts that may
    /// have a different name here - by the displayed name. Each icon is
    /// assigned at most once.
    ///
    /// If the desktop has a different size here (another monitor, another
    /// resolution), the positions are scaled in proportion: what was top left
    /// is top left again, what was at the right edge is at the right edge
    /// again.
    /// </summary>
    public static IconPlan Plan(DesktopLayout saved, IReadOnlyList<DesktopIcon> now, int width, int height)
    {
        bool scale = saved.Width > 0 && saved.Height > 0 && width > 0 && height > 0
                         && (saved.Width != width || saved.Height != height);
        var assigned = new bool[now.Count];
        var assignment = new List<IconTarget>();
        var missing = new List<DesktopIcon>();

        int Find(Func<DesktopIcon, bool> fits)
        {
            for (int i = 0; i < now.Count; i++)
                if (!assigned[i] && fits(now[i])) return i;
            return -1;
        }

        // First all by the unique name, then the rest by the displayed one -
        // otherwise a display name could snatch the real partner of a later icon.
        var openCount = new List<DesktopIcon>();
        var matches = new Dictionary<DesktopIcon, int>(ReferenceEqualityComparer.Instance);
        foreach (var s in saved.Icons)
        {
            int i = Find(j => string.Equals(j.Name, s.Name, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) { assigned[i] = true; matches[s] = i; } else openCount.Add(s);
        }
        foreach (var s in openCount)
        {
            int i = string.IsNullOrWhiteSpace(s.DisplayName) ? -1
                : Find(j => string.Equals(j.DisplayName, s.DisplayName, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) { assigned[i] = true; matches[s] = i; }
        }

        foreach (var s in saved.Icons)
        {
            if (!matches.TryGetValue(s, out var i)) { missing.Add(s); continue; }
            int x = s.X, y = s.Y;
            if (scale)
            {
                x = (int)Math.Round(s.X * (double)width / saved.Width);
                y = (int)Math.Round(s.Y * (double)height / saved.Height);
            }
            if (width > 0) x = Math.Clamp(x, 0, width - 1);
            if (height > 0) y = Math.Clamp(y, 0, height - 1);
            assignment.Add(new IconTarget(s, i, x, y));
        }
        return new IconPlan(assignment, missing, scale);
    }

    // ------------------------------------------------------------ Flow

    /// <summary>Reads the current arrangement of the desktop.</summary>
    public static DesktopLayout Read(string computer, string user) => OnOwnThread(() =>
    {
        using var desktop = OpenDesktop();
        var (b, h) = desktop.Size();
        return new DesktopLayout
        {
            Computer = computer,
            User = user,
            Created = DateTime.Now,
            Width = b,
            Height = h,
            AutoArrange = desktop.AutoArrange,
            SnapToGrid = desktop.SnapToGrid,
            Icons = desktop.Icons().Where(s => s.Name.Length > 0).ToList(),
        };
    });

    /// <summary>
    /// Moves the backed-up icons to their positions.
    ///
    /// If icons are still missing, it waits up to <paramref name="waitTime"/> for
    /// them: right after the profile is restored, Explorer needs a moment until
    /// the new files show up on the desktop.
    /// </summary>
    /// <param name="turnOn">
    /// Turns on system icons that were backed up but are missing here (IDs
    /// "{...}"); true if that worked. null: turn nothing on.
    /// </param>
    public static IconResult Restore(DesktopLayout saved, TimeSpan waitTime,
                                                Func<IReadOnlyList<string>, bool>? turnOn = null) => OnOwnThread(() =>
    {
        using var desktop = OpenDesktop();
        var (b, h) = desktop.Size();

        // Turn on the system icons first - Explorer shows them after a moment, and
        // the waiting loop below picks them up.
        IReadOnlyList<string>? turnedOn = null;
        var missingSystem = MissingSystemIcons(saved, desktop.Icons());
        if (missingSystem.Count > 0 && turnOn is not null)
        {
            try
            {
                if (turnOn(missingSystem))
                {
                    turnedOn = missingSystem;
                    desktop.Refresh();
                }
            }
            catch { /* then they stay off - they are reported as missing */ }
        }

        var plan = Plan(saved, desktop.Icons(), b, h);

        var clock = Stopwatch.StartNew();
        int withoutProgress = 0;
        while (plan.Missing.Count > 0 && clock.Elapsed < waitTime && withoutProgress < 4)
        {
            Thread.Sleep(1000);
            var fresh = Plan(saved, desktop.Icons(), b, h);
            withoutProgress = fresh.Missing.Count < plan.Missing.Count ? 0 : withoutProgress + 1;
            plan = fresh;
        }

        // With "Auto arrange", Windows puts every icon straight back into its slot
        // in the row - positions would have no effect.
        bool autoArrangeOff = false;
        if (desktop.AutoArrange) { desktop.AutoArrange = false; autoArrangeOff = true; }
        // Grid as at backup time: otherwise freely placed icons would snap to the
        // grid, or aligned ones would sit slightly off.
        bool grid = false;
        if (desktop.SnapToGrid != saved.SnapToGrid)
        {
            desktop.SnapToGrid = saved.SnapToGrid;
            grid = true;
        }

        int placed = 0;
        foreach (var z in plan.Targets)
        {
            try { desktop.Set(z.Index, z.X, z.Y); placed++; }
            catch { /* a single icon - carry on with the others */ }
        }

        // If "Auto arrange" was on at backup time, Windows arranges the icons
        // itself - so switch it back on here.
        bool backOn = false;
        if (saved.AutoArrange) { desktop.AutoArrange = true; backOn = true; }

        return new IconResult(placed, saved.Icons.Count, plan.Missing, plan.Scaled, b, h,
                                autoArrangeOff && !backOn, grid, backOn, turnedOn);
    });

    /// <summary>
    /// Explorer's COM objects belong on an STA thread, and the measurements
    /// should be real pixels (not scaled to 100 %).
    /// </summary>
    private static T OnOwnThread<T>(Func<T> work)
    {
        T? outcome = default;
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (OperatingSystem.IsWindows()) ExplorerDesktop.PerMonitorDpi();
                outcome = work();
            }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
        }) { IsBackground = true, Name = "DesktopIcons" };
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
        return outcome!;
    }
}

/// <summary>
/// Explorer's desktop, accessed as in Raymond Chen's example "Manipulating
/// the positions of desktop icons": ShellWindows returns the desktop window,
/// its browser the active view, and the view is an IFolderView - with
/// GetItemPosition and SelectAndPositionItems.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class ExplorerDesktop : IDesktopView
{
    /// <summary>
    /// Opens Explorer's desktop. While Explorer is (re)starting - after sign-in
    /// or right after the restart for the taskbar - the taskbar is often there
    /// already, but the desktop only seconds later. Wait that long instead of
    /// giving up with "no Explorer desktop".
    /// </summary>
    public static ExplorerDesktop Open(TimeSpan? atMost = null)
        => DesktopIcons.WithWaiting(() => new ExplorerDesktop(), atMost ?? TimeSpan.FromSeconds(20), ex => ex is NoDesktopException);

    private readonly IFolderView2 _view;
    private readonly IShellFolder _folder;
    private readonly IntPtr _window;
    private readonly List<IntPtr> _pidls = new();

    public ExplorerDesktop()
    {
        IShellWindows? shellWindows = null;
        IComServiceProvider? provider = null;
        IShellBrowser? browser = null;
        IFolderView2? view = null;
        try
        {
            shellWindows = ComObjects.Create<IShellWindows>(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"),   // CLSID_ShellWindows
                                                            new Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"));  // IID_IShellWindows
            var location = ComObjects.Variant.Int32(0);   // CSIDL_DESKTOP
            var root = default(ComObjects.Variant);       // VT_EMPTY
            int hr = shellWindows.FindWindowSW(ref location, ref root, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH, out var dispatch);
            if (hr != 0 || dispatch == 0)
            {
                if (dispatch != 0) Marshal.Release(dispatch);
                throw new NoDesktopException(Loc.Tr($"Kein Explorer-Desktop gefunden (0x{hr:X8}) - läuft der Explorer?", $"No Explorer desktop found (0x{hr:X8}) - is Explorer running?"));
            }
            provider = ComObjects.Wrap<IComServiceProvider>(dispatch);

            var sid = SID_STopLevelBrowser;
            var iidBrowser = IID_IShellBrowser;
            // Registered, but without a view yet: "not there yet" as well.
            int hrService = provider.QueryService(ref sid, ref iidBrowser, out var browserPointer);
            if (hrService < 0 || browserPointer == 0) throw new NoDesktopException(Loc.Tr($"Der Explorer-Desktop ist noch nicht bereit (QueryService 0x{hrService:X8}).", $"The Explorer desktop is not ready yet (QueryService 0x{hrService:X8})."));
            browser = ComObjects.Wrap<IShellBrowser>(browserPointer);
            int hrView = browser.QueryActiveShellView(out var viewPointer);
            if (hrView < 0 || viewPointer == 0) throw new NoDesktopException(Loc.Tr($"Der Explorer-Desktop ist noch nicht bereit (QueryActiveShellView 0x{hrView:X8}).", $"The Explorer desktop is not ready yet (QueryActiveShellView 0x{hrView:X8})."));

            view = ComObjects.Wrap<IFolderView2>(viewPointer);
            ThrowIfFailed(((IShellView)view).GetWindow(out _window), "GetWindow");
            var iidFolder = IID_IShellFolder;
            ThrowIfFailed(view.GetFolder(ref iidFolder, out var folderPointer), "GetFolder");
            _folder = ComObjects.Wrap<IShellFolder>(folderPointer);
            _view = view;
            view = null;   // belongs to this object now - released in Dispose
        }
        finally
        {
            ComObjects.Release(view);
            ComObjects.Release(browser);
            ComObjects.Release(provider);
            ComObjects.Release(shellWindows);
        }
    }

    public (int Width, int Height) Size()
        => GetClientRect(_window, out var r) ? (r.Right - r.Left, r.Bottom - r.Top) : (0, 0);

    public bool AutoArrange
    {
        get => (Flags() & FWF_AUTOARRANGE) != 0;
        set => ThrowIfFailed(_view.SetCurrentFolderFlags(FWF_AUTOARRANGE, value ? FWF_AUTOARRANGE : 0), "SetCurrentFolderFlags");
    }

    public bool SnapToGrid
    {
        get => (Flags() & FWF_SNAPTOGRID) != 0;
        set => ThrowIfFailed(_view.SetCurrentFolderFlags(FWF_SNAPTOGRID, value ? FWF_SNAPTOGRID : 0), "SetCurrentFolderFlags");
    }

    private uint Flags()
    {
        ThrowIfFailed(_view.GetCurrentFolderFlags(out var f), "GetCurrentFolderFlags");
        return f;
    }

    public IReadOnlyList<DesktopIcon> Icons()
    {
        FreePidls();
        ThrowIfFailed(_view.ItemCount(SVGIO_ALLVIEW, out var count), "ItemCount");
        var list = new List<DesktopIcon>(count);
        for (int i = 0; i < count; i++)
        {
            if (_view.Item(i, out var pidl) != 0 || pidl == IntPtr.Zero) { _pidls.Add(IntPtr.Zero); list.Add(new DesktopIcon("", "", 0, 0)); continue; }
            _pidls.Add(pidl);
            _view.GetItemPosition(pidl, out var pt);
            list.Add(new DesktopIcon(Name(pidl, SHGDN_INFOLDER | SHGDN_FORPARSING), Name(pidl, SHGDN_NORMAL), pt.X, pt.Y));
        }
        return list;
    }

    /// <summary>
    /// "Refresh" from the desktop's context menu: command 0x7103 sent to the
    /// view. Only then does Explorer show freshly enabled system icons.
    /// </summary>
    public void Refresh()
    {
        const uint WM_COMMAND = 0x0111;
        PostMessageW(_window, WM_COMMAND, (IntPtr)0x7103, IntPtr.Zero);
    }

    public void Set(int index, int x, int y)
    {
        var pidl = _pidls[index];
        if (pidl == IntPtr.Zero) throw new InvalidOperationException(Loc.Tr("Symbol ohne Kennung.", "Icon without an identifier."));
        var point = new POINT { X = x, Y = y };
        ThrowIfFailed(_view.SelectAndPositionItems(1, in pidl, in point, SVSI_POSITIONITEM), "SelectAndPositionItems");
    }

    private string Name(IntPtr pidl, uint kind)
    {
        var strret = Marshal.AllocCoTaskMem(1024);
        try
        {
            for (int i = 0; i < 1024; i += 8) Marshal.WriteInt64(strret, i, 0);
            if (_folder.GetDisplayNameOf(pidl, kind, strret) != 0) return "";
            if (StrRetToStrW(strret, pidl, out var text) != 0 || text == IntPtr.Zero) return "";
            try { return Marshal.PtrToStringUni(text) ?? ""; }
            finally { Marshal.FreeCoTaskMem(text); }
        }
        finally { Marshal.FreeCoTaskMem(strret); }
    }

    private void FreePidls()
    {
        foreach (var p in _pidls) if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
        _pidls.Clear();
    }

    public void Dispose()
    {
        FreePidls();
        ComObjects.Release(_folder);
        ComObjects.Release(_view);
    }

    private static void ThrowIfFailed(int hr, string what)
    {
        if (hr < 0) throw new COMException(Loc.Tr($"{what} fehlgeschlagen (0x{hr:X8}).", $"{what} failed (0x{hr:X8})."), hr);
    }

    /// <summary>The calling thread works in real pixels (per monitor).</summary>
    internal static void PerMonitorDpi()
    {
        try { SetThreadDpiAwarenessContext(new IntPtr(-4)); } catch { /* older Windows version */ }
    }

    // ------------------------------------------------------------ Windows interfaces

    private const int SWC_DESKTOP = 8;
    private const int SWFO_NEEDDISPATCH = 1;
    private const uint SVGIO_ALLVIEW = 0x2;
    private const uint SVSI_POSITIONITEM = 0x80;
    private const uint FWF_AUTOARRANGE = 0x1;
    private const uint FWF_SNAPTOGRID = 0x4;
    private const uint SHGDN_NORMAL = 0x0;
    private const uint SHGDN_INFOLDER = 0x1;
    private const uint SHGDN_FORPARSING = 0x8000;
    private static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");

    [StructLayout(LayoutKind.Sequential)] internal struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("shlwapi.dll")] private static extern int StrRetToStrW(IntPtr pstr, IntPtr pidl, out IntPtr ppsz);

    private static readonly Guid IID_IShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    private static readonly Guid IID_IShellFolder = new("000214E6-0000-0000-C000-000000000046");

    // The interfaces with their methods in the order of the Windows headers -
    // that order IS the table COM calls through. Placeholders (_n) keep the
    // slots; only the spelled-out methods are called. Objects come back as
    // pointers and are wrapped by ComObjects.Wrap (see there why).

    /// <summary>IShellWindows - a dual interface: the four IDispatch methods follow IUnknown.</summary>
    [GeneratedComInterface]
    [Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85")]
    internal partial interface IShellWindows
    {
        void _d1(); void _d2(); void _d3(); void _d4();
        void _get_Count(); void _Item(); void _NewEnum(); void _Register();
        void _RegisterPending(); void _Revoke(); void _OnNavigate(); void _OnActivated();
        [PreserveSig]
        int FindWindowSW(ref ComObjects.Variant pvarLoc, ref ComObjects.Variant pvarLocRoot, int swClass, out int phwnd,
                         int swfwOptions, out nint ppdispOut);
    }

    /// <summary>IServiceProvider of COM (not the one of .NET).</summary>
    [GeneratedComInterface]
    [Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
    internal partial interface IComServiceProvider
    {
        [PreserveSig]
        int QueryService(ref Guid guidService, ref Guid riid, out nint ppvObject);
    }

    /// <summary>IShellBrowser, with the two methods of IOleWindow before it.</summary>
    [GeneratedComInterface]
    [Guid("000214E2-0000-0000-C000-000000000046")]
    internal partial interface IShellBrowser
    {
        void _GetWindow(); void _ContextSensitiveHelp(); void _InsertMenusSB(); void _SetMenuSB();
        void _RemoveMenusSB(); void _SetStatusTextSB(); void _EnableModelessSB(); void _TranslateAcceleratorSB();
        void _BrowseObject(); void _GetViewStateStream(); void _GetControlWindow(); void _SendControlMsg();
        [PreserveSig] int QueryActiveShellView(out nint ppshv);
    }

    /// <summary>IShellView - only GetWindow of IOleWindow, its first method.</summary>
    [GeneratedComInterface]
    [Guid("000214E3-0000-0000-C000-000000000046")]
    internal partial interface IShellView
    {
        [PreserveSig] int GetWindow(out IntPtr phwnd);
    }

    [GeneratedComInterface]
    [Guid("000214E6-0000-0000-C000-000000000046")]
    internal partial interface IShellFolder
    {
        void _ParseDisplayName(); void _EnumObjects(); void _BindToObject(); void _BindToStorage();
        void _CompareIDs(); void _CreateViewObject(); void _GetAttributesOf(); void _GetUIObjectOf();
        [PreserveSig] int GetDisplayNameOf(IntPtr pidl, uint uFlags, IntPtr pName);
    }

    /// <summary>IFolderView2 - with all methods of IFolderView before it.</summary>
    [GeneratedComInterface]
    [Guid("1AF3A467-214F-4298-908E-06B03E0B39F9")]
    internal partial interface IFolderView2
    {
        // IFolderView
        [PreserveSig] int GetCurrentViewMode(out uint pViewMode);
        [PreserveSig] int SetCurrentViewMode(uint viewMode);
        [PreserveSig] int GetFolder(ref Guid riid, out nint ppv);
        [PreserveSig] int Item(int iItemIndex, out IntPtr ppidl);
        [PreserveSig] int ItemCount(uint uFlags, out int pcItems);
        [PreserveSig] int Items(uint uFlags, ref Guid riid, out nint ppv);
        [PreserveSig] int GetSelectionMarkedItem(out int piItem);
        [PreserveSig] int GetFocusedItem(out int piItem);
        [PreserveSig] int GetItemPosition(IntPtr pidl, out POINT ppt);
        [PreserveSig] int GetSpacing(ref POINT ppt);
        [PreserveSig] int GetDefaultSpacing(out POINT ppt);
        [PreserveSig] int GetAutoArrange();
        [PreserveSig] int SelectItem(int iItem, uint dwFlags);
        // Arrays of one: a reference to the single element is the array.
        [PreserveSig] int SelectAndPositionItems(uint cidl, in IntPtr apidl, in POINT apt, uint dwFlags);
        // IFolderView2
        void _SetGroupBy(); void _GetGroupBy(); void _SetViewProperty(); void _GetViewProperty();
        void _SetTileViewProperties(); void _SetExtendedTileViewProperties(); void _SetText();
        [PreserveSig] int SetCurrentFolderFlags(uint dwMask, uint dwFlags);
        [PreserveSig] int GetCurrentFolderFlags(out uint pdwFlags);
    }
}

/// <summary>The Explorer desktop is not there (yet) - if Explorer is running, it will be soon.</summary>
public sealed class NoDesktopException(string message) : InvalidOperationException(message);
