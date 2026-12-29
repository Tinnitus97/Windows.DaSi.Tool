using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace WindowsDaSiTool.Services;

/// <summary>
/// Reads and changes a shortcut (.lnk) through Windows' interface
/// (IShellLink): target, working folder, icon and the app ID
/// (AppUserModelID) the taskbar files the program under.
/// </summary>
[SupportedOSPlatform("windows")]
public static partial class Shortcut
{
    /// <summary>What the shortcut contains. Target is empty for shortcuts to shell objects (File Explorer).</summary>
    public sealed record Content(string Target, string WorkingDirectory, string IconPath, int IconIndex, string? AppId);

    public static Content? Read(string lnk)
    {
        IShellLinkW? link = null;
        try
        {
            link = NewLink();
            ((IPersistFile)link).Load(lnk, 0 /* STGM_READ */);
            var (icon, index) = IconLocation(link);
            return new Content(TargetOf(link), WorkingDirectory(link), icon, index, ReadAppId((IPropertyStore)link));
        }
        catch { return null; }
        finally { ComObjects.Release(link); }
    }

    /// <summary>
    /// Sets a new target. Working folder and icon move along if they pointed to
    /// the old place; so does the app ID if it referred to the old installation
    /// (Firefox and Thunderbird use the hash of their installation folder as
    /// the ID).
    /// </summary>
    public static bool SetTarget(string lnk, string newTarget)
    {
        IShellLinkW? link = null;
        try
        {
            link = NewLink();
            ((IPersistFile)link).Load(lnk, 2 /* STGM_READWRITE */);
            var oldFolder = Path.GetDirectoryName(TargetOf(link)) ?? "";
            var newDir = Path.GetDirectoryName(newTarget) ?? "";

            link.SetPath(newTarget);
            var folder = WorkingDirectory(link);
            if (folder.Length == 0 || ProfileExcludes.SameFolder(folder, oldFolder))
                link.SetWorkingDirectory(newDir);
            var (icon, index) = IconLocation(link);
            if (icon.Length > 0 && !File.Exists(Environment.ExpandEnvironmentVariables(icon)))
                link.SetIconLocation(Path.Combine(newDir, Path.GetFileName(icon)) is var s && File.Exists(s) ? s : newTarget, index);

            var store = (IPropertyStore)link;
            if (ReadAppId(store) is { } id && oldFolder.Length > 0
                && id.Equals(MozillaProfile.InstallHash(oldFolder), StringComparison.OrdinalIgnoreCase))
                SetAppId(store, MozillaProfile.InstallHash(MozillaProfile.RealPath(newDir)));

            ((IPersistFile)link).Save(lnk, true);
            return true;
        }
        catch { return false; }
        finally { ComObjects.Release(link); }
    }

    // ------------------------------------------------------------ Reading text out of the link

    private const int BufferLength = 1024;

    private static unsafe string TargetOf(IShellLinkW link)
    {
        var buffer = new char[BufferLength];
        fixed (char* p = buffer) link.GetPath(p, buffer.Length, 0, 0);
        return Text(buffer);
    }

    private static unsafe string WorkingDirectory(IShellLinkW link)
    {
        var buffer = new char[BufferLength];
        fixed (char* p = buffer) link.GetWorkingDirectory(p, buffer.Length);
        return Text(buffer);
    }

    private static unsafe (string Path, int Index) IconLocation(IShellLinkW link)
    {
        var buffer = new char[BufferLength];
        int index;
        fixed (char* p = buffer) link.GetIconLocation(p, buffer.Length, out index);
        return (Text(buffer), index);
    }

    /// <summary>The text up to the terminating zero Windows wrote.</summary>
    private static string Text(char[] buffer)
    {
        var end = Array.IndexOf(buffer, '\0');
        return new string(buffer, 0, end < 0 ? buffer.Length : end);
    }

    private static IShellLinkW NewLink()
        => ComObjects.Create<IShellLinkW>(new Guid("00021401-0000-0000-C000-000000000046"),   // CLSID_ShellLink
                                          new Guid("000214F9-0000-0000-C000-000000000046"));  // IID_IShellLinkW

    // ------------------------------------------------------------ App ID (System.AppUserModel.ID)

    private static PROPERTYKEY AppIdKey = new() { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
    private const ushort VT_LPWSTR = 31;

    private static string? ReadAppId(IPropertyStore store)
    {
        var regValue = new PROPVARIANT();
        try
        {
            store.GetValue(ref AppIdKey, out regValue);
            return regValue.vt == VT_LPWSTR && regValue.p != IntPtr.Zero ? Marshal.PtrToStringUni(regValue.p) : null;
        }
        catch { return null; }
        finally { PropVariantClear(ref regValue); }
    }

    private static void SetAppId(IPropertyStore store, string id)
    {
        var regValue = new PROPVARIANT { vt = VT_LPWSTR, p = Marshal.StringToCoTaskMemUni(id) };
        try
        {
            store.SetValue(ref AppIdKey, ref regValue);
            store.Commit();
        }
        finally { PropVariantClear(ref regValue); }
    }

    /// <summary>Tests only: create a shortcut.</summary>
    internal static void Create(string lnk, string target, string? appId = null)
    {
        var link = NewLink();
        try
        {
            link.SetPath(target);
            link.SetWorkingDirectory(Path.GetDirectoryName(target) ?? "");
            link.SetIconLocation(target, 0);
            if (appId is not null) SetAppId((IPropertyStore)link, appId);
            ((IPersistFile)link).Save(lnk, true);
        }
        finally { ComObjects.Release(link); }
    }

    [LibraryImport("ole32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int PropVariantClear(ref PROPVARIANT pvar);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct PROPERTYKEY { public Guid fmtid; public uint pid; }

    /// <summary>
    /// PROPVARIANT: type, three reserved words, then the value. 24 bytes on 64
    /// bit (the largest value is a count plus a pointer) - with just 16 bytes,
    /// Windows wrote past the end.
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr p;
        [FieldOffset(16)] public long rest;
    }

    // The interfaces with their methods in the order of the Windows headers -
    // that order IS the table COM calls through. Methods that are not called
    // are placeholders without parameters, only so that everything after them
    // stays in its slot. Do not reorder, do not leave any out.

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    internal partial interface IPropertyStore
    {
        void GetCount();
        void GetAt();
        void GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        void SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
        void Commit();
    }

    /// <summary>IPersistFile, with GetClassID of IPersist before it.</summary>
    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("0000010B-0000-0000-C000-000000000046")]
    internal partial interface IPersistFile
    {
        void GetClassID();
        void IsDirty();
        void Load(string fileName, uint mode);
        void Save(string? fileName, [MarshalAs(UnmanagedType.Bool)] bool remember);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    internal unsafe partial interface IShellLinkW
    {
        void GetPath(char* pszFile, int cch, nint pfd, uint fFlags);
        void GetIDList();
        void SetIDList();
        void GetDescription();
        void SetDescription();
        void GetWorkingDirectory(char* pszDir, int cch);
        void SetWorkingDirectory(string pszDir);
        void GetArguments();
        void SetArguments();
        void GetHotkey();
        void SetHotkey();
        void GetShowCmd();
        void SetShowCmd();
        void GetIconLocation(char* pszIconPath, int cch, out int piIcon);
        void SetIconLocation(string pszIconPath, int iIcon);
        void SetRelativePath();
        void Resolve();
        void SetPath(string pszFile);
    }
}
