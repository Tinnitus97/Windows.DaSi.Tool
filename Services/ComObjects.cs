using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace WindowsDaSiTool.Services;

/// <summary>
/// Creating, wrapping and releasing Windows COM objects - for the interfaces
/// the compiler generates the calling code for ([GeneratedComInterface]).
///
/// WHY NOT [ComImport] ANY MORE: that kind of COM is built into the .NET
/// runtime and works through reflection. Native AOT does not have it at all,
/// and trimming could remove unused methods of an interface, so that every
/// method after them moved up a slot (see Bauart.targets). With generated
/// interfaces the slot of every method is fixed when the EXE is built.
///
/// Every object is released explicitly with <see cref="Release"/>, on the
/// thread that got it. The generated wrappers do not track COM apartments;
/// left to the garbage collector, the release of an object from Explorer
/// would happen on the finalizer thread.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class ComObjects
{
    private static readonly StrategyBasedComWrappers Wrappers = new();

    /// <summary>CoCreateInstance: a new object of this class, asked for this interface.</summary>
    public static T Create<T>(Guid clsid, Guid iid) where T : class
    {
        EnsureCom();
        Marshal.ThrowExceptionForHR(CoCreateInstance(clsid, 0, ClsctxServer, iid, out var pointer));
        return Wrap<T>(pointer);
    }

    /// <summary>
    /// Wraps an interface pointer Windows handed out. Takes over its reference:
    /// the wrapper holds its own, the one passed in is released here.
    ///
    /// UniqueInstance: only then does <see cref="Release"/> really release the
    /// object (ComObject.FinalRelease does nothing otherwise), and no wrapper
    /// that was already released can come back from the cache. That is why
    /// the interfaces return objects as pointers and not as interfaces - the
    /// generated code would wrap them without UniqueInstance.
    /// </summary>
    public static T Wrap<T>(nint pointer) where T : class
    {
        if (pointer == 0) throw new InvalidOperationException(Loc.Tr("Windows lieferte kein Objekt.", "Windows returned no object."));
        try { return (T)Wrappers.GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.UniqueInstance); }
        finally { Marshal.Release(pointer); }
    }

    /// <summary>Releases the object now instead of whenever the garbage collector comes by.</summary>
    public static void Release(object? com)
    {
        try { if (com is ComObject o) o.FinalRelease(); }
        catch { /* already gone */ }
    }

    /// <summary>
    /// COM must be initialized on the calling thread. Threads of .NET are in
    /// the MTA already (then S_FALSE, and the count goes straight back down)
    /// or in an STA of their own (RPC_E_CHANGED_MODE) - both are fine. If it
    /// was not initialized yet, it stays so: objects created here may be
    /// released later, and COM must still be there then.
    /// </summary>
    private static void EnsureCom()
    {
        if (CoInitializeEx(0, CoinitMultithreaded) == 1) CoUninitialize();
    }

    private const uint CoinitMultithreaded = 0;   // COINIT_MULTITHREADED
    private const uint ClsctxServer = 0x15;       // CLSCTX_SERVER, as .NET uses it: in-process or in Explorer

    // ole32 is one of the KnownDLLs; System32 is still named so that no file
    // of the same name next to the program can ever be taken instead.
    [LibraryImport("ole32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint pointer);

    [LibraryImport("ole32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CoInitializeEx(nint reserved, uint mode);

    [LibraryImport("ole32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void CoUninitialize();

    /// <summary>
    /// A VARIANT as Windows expects it: type, three reserved words, then the
    /// value (16 bytes on 32 bit, 24 on 64 bit). Only two kinds are used here:
    /// empty (VT_EMPTY) and a 32-bit number (VT_I4).
    ///
    /// Not ComVariant from .NET: the generated code could only use it with the
    /// built-in marshalling switched off for the whole program.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Variant
    {
        private readonly ushort _type;
        private readonly ushort _reserved1, _reserved2, _reserved3;
        private readonly nint _value;
        private readonly nint _value2;

        private Variant(ushort type, nint value) { _type = type; _value = value; }

        /// <summary>VT_I4 - the number sits in the low four bytes of the value.</summary>
        public static Variant Int32(int number) => new(3, number);
    }
}
