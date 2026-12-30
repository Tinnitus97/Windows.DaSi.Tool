using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace WindowsDaSiTool.Services;

/// <summary>
/// Reads and writes the values of <see cref="DesignSettings"/> in the
/// registry - below a root key passed in, so it can be the key of the
/// signed-in user (HKEY_USERS\&lt;SID&gt;) instead of the account the tool
/// runs under.
/// </summary>
[SupportedOSPlatform("windows")]
public static class DesignRegistry
{
    /// <summary>(type, value) or null if the value does not exist or its type is not supported.</summary>
    public static (string Kind, string Data)? Read(RegistryKey root, string key, string name)
    {
        using var k = root.OpenSubKey(key);
        if (k is null) return null;
        // %SystemRoot% etc. are kept as they are - they are expanded only when used.
        // The value first: GetValueKind throws for a missing one, and many of
        // the design values are not set on a PC.
        var v = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (v is null) return null;
        RegistryValueKind kind;
        try { kind = k.GetValueKind(name); }
        catch { return null; }
        return (kind, v) switch
        {
            (RegistryValueKind.DWord, int i) => ("DWord", i.ToString(CultureInfo.InvariantCulture)),
            (RegistryValueKind.String, string s) => ("String", s),
            (RegistryValueKind.ExpandString, string s) => ("ExpandString", s),
            (RegistryValueKind.Binary, byte[] b) => ("Binary", Convert.ToBase64String(b)),
            _ => null,
        };
    }

    /// <summary>What applying the values resulted in.</summary>
    public sealed record Result(List<DesignEntry> Applied, List<string> MissingFile, List<string> NotWritable)
    {
        public bool CursorsApplied => Applied.Any(e => e.Group == DesignGroups.Pointer);
    }

    /// <summary>
    /// Writes the backed-up values and notifies Windows and the running
    /// programs. Pointers whose file does not exist here are skipped.
    /// </summary>
    /// <param name="isOwnUser">Does the tool run as the user of <paramref name="root"/>?
    /// Windows loads the mouse pointers from the PROCESS's registry - otherwise only from the next sign-in on.</param>
    public static Result Apply(RegistryKey root, IEnumerable<DesignEntry> values, bool isOwnUser)
    {
        var r = new Result(new List<DesignEntry>(), new List<string>(), new List<string>());
        foreach (var e in values)
        {
            if (DesignSettings.PointerMissing(e, p => File.Exists(Environment.ExpandEnvironmentVariables(p))))
            {
                r.MissingFile.Add(e.Name);
                continue;
            }
            try { Write(root, e); r.Applied.Add(e); }
            catch { r.NotWritable.Add(e.Name.Length == 0 ? e.Key : e.Name); }
        }
        if (r.CursorsApplied && isOwnUser)
            SystemParametersInfo(SPI_SETCURSORS, 0, null, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
        foreach (var area in new[] { "ImmersiveColorSet", "WindowsThemeElement", "TraySettings" })
            SendMessageTimeoutW(HWND_BROADCAST, WM_SETTINGCHANGE, UIntPtr.Zero, area, SMTO_ABORTIFHUNG, 2000, out _);
        return r;
    }

    private const uint SPI_SETCURSORS = 0x0057, SPIF_UPDATEINIFILE = 0x01, SPIF_SENDCHANGE = 0x02;
    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);
    private const uint WM_SETTINGCHANGE = 0x001A, SMTO_ABORTIFHUNG = 0x0002;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint uAction, uint uParam, string? lpvParam, uint fuWinIni);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, UIntPtr wParam, string lParam,
                                                     uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);

    /// <summary>"Hide the taskbar automatically" of the user of <paramref name="root"/>; null if unknown.</summary>
    public static bool? ReadAutoHide(RegistryKey root)
        => Read(root, DesignSettings.TaskbarStateKey, DesignSettings.TaskbarStateName) is ("Binary", var data)
            ? DesignSettings.AutoHideOf(Convert.FromBase64String(data))
            : null;

    /// <summary>
    /// Switches "hide the taskbar automatically": in the registry for the next
    /// sign-in - only that one bit, the rest of the value is this screen's
    /// position and size - and on the running taskbar, which then keeps it.
    /// Explorer holds the state in memory and writes it back itself, so the
    /// registry alone would not be enough while it runs.
    /// </summary>
    /// <returns>Stored: written to the registry. Live: the running taskbar was told.</returns>
    public static (bool Stored, bool Live) SetAutoHide(RegistryKey root, bool on)
    {
        bool stored = false;
        try
        {
            if (Read(root, DesignSettings.TaskbarStateKey, DesignSettings.TaskbarStateName) is ("Binary", var data)
                && DesignSettings.WithAutoHide(Convert.FromBase64String(data), on) is { } changed)
            {
                using var k = root.OpenSubKey(DesignSettings.TaskbarStateKey, writable: true);
                if (k is not null)
                {
                    k.SetValue(DesignSettings.TaskbarStateName, changed, RegistryValueKind.Binary);
                    stored = true;
                }
            }
        }
        catch { /* then only the running taskbar */ }
        return (stored, SetAutoHideLive(on));
    }

    /// <summary>
    /// Tells the running taskbar (ABM_SETSTATE) - it belongs to the signed-in
    /// user even if the tool runs under another account. False without a taskbar.
    /// </summary>
    private static bool SetAutoHideLive(bool on)
    {
        var tray = FindWindowW("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) return false;
        var data = new APPBARDATA { cbSize = (uint)Marshal.SizeOf<APPBARDATA>(), hWnd = tray };
        var state = (long)SHAppBarMessage(ABM_GETSTATE, ref data);
        data.lParam = new IntPtr(on ? state | ABS_AUTOHIDE : state & ~ABS_AUTOHIDE);
        SHAppBarMessage(ABM_SETSTATE, ref data);
        return true;
    }

    private const uint ABM_GETSTATE = 0x04, ABM_SETSTATE = 0x0A;
    private const long ABS_AUTOHIDE = 0x01;

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("shell32.dll")]
    private static extern UIntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string lpClassName, string? lpWindowName);

    /// <summary>Writes one backed-up value back. Throws if that is not possible.</summary>
    public static void Write(RegistryKey root, DesignEntry e)
    {
        using var k = root.CreateSubKey(e.Key, writable: true)
                      ?? throw new InvalidOperationException(Loc.Tr($"Schlüssel nicht anlegbar: {e.Key}", $"Key cannot be created: {e.Key}"));
        switch (e.Kind)
        {
            case "DWord":
                k.SetValue(e.Name, int.Parse(e.Value, NumberStyles.Integer, CultureInfo.InvariantCulture), RegistryValueKind.DWord);
                break;
            case "String":
                k.SetValue(e.Name, e.Value, RegistryValueKind.String);
                break;
            case "ExpandString":
                k.SetValue(e.Name, e.Value, RegistryValueKind.ExpandString);
                break;
            case "Binary":
                k.SetValue(e.Name, Convert.FromBase64String(e.Value), RegistryValueKind.Binary);
                break;
            default:
                throw new InvalidOperationException(Loc.Tr($"Unbekannter Typ: {e.Kind}", $"Unknown type: {e.Kind}"));
        }
    }
}
