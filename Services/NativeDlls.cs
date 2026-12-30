using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace WindowsDaSiTool.Services;

/// <summary>
/// Provides the native DLLs that are inside the EXE (Skia, HarfBuzz, ANGLE -
/// Avalonia's graphics).
///
/// WHAT FOR: built with Native AOT, the EXE only contains .NET code. The
/// graphics DLLs would lie next to it as files - but the tool is handed out
/// and updates itself as exactly ONE EXE. Bauart.targets therefore embeds
/// them compressed, and this class puts them into the temp folder before the
/// first window. In every other kind of build nothing is embedded and nothing
/// happens here.
///
/// WHY WITH A CHECKSUM: the tool runs as administrator, but every program of
/// the user may write to the temp folder. A DLL found there is therefore
/// never simply trusted:
///
///   - Its checksum has to match, otherwise it is unpacked again.
///   - It is checked and loaded while the file is locked. Nobody can swap it
///     between checking and loading.
///   - What it loads itself only comes from System32 - not from the folder
///     it lies in.
///   - And the program gets exactly this one. For a library given only by
///     name in a DllImport ("libSkiaSharp"), .NET looks NEXT TO THE EXE
///     FIRST; that it is loaded already only counts after that. A foreign
///     DLL of that name there - on a USB stick, in the Downloads folder -
///     would run its code in this program. For the assemblies Provide names,
///     an own resolver therefore answers these names.
///
/// Taken over from the COMPULAN Skript-Launcher.
/// </summary>
[SupportedOSPlatform("windows")]
public static class NativeDlls
{
    /// <summary>Resources are called "native/[sha256]/[file name]".</summary>
    private const string Prefix = "native";

    /// <summary>Subfolder in the temp folder.</summary>
    private const string FolderName = "WindowsDaSiTool";

    /// <summary>Keeps the files locked while the program runs.</summary>
    private static readonly List<FileStream> Locked = new();

    /// <summary>The loaded DLLs, by file name without ".dll".</summary>
    private static readonly Dictionary<string, IntPtr> Loaded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Unpacks and loads. Has to run before the first Avalonia call.
    /// <paramref name="redirect"/>: the assemblies whose DllImports point to
    /// these DLLs (SkiaSharp, HarfBuzzSharp, Avalonia.HarfBuzz, Avalonia.Win32).
    /// Their imports get exactly the DLL checked here - never one that lies
    /// next to the EXE.
    /// </summary>
    public static void Provide(params Assembly[] redirect)
    {
        var asm = typeof(NativeDlls).Assembly;
        var dlls = asm.GetManifestResourceNames()
            .Select(resource => (Resource: resource, Parts: resource.Split('/')))
            .Where(d => d.Parts.Length == 3 && d.Parts[0] == Prefix)
            .Select(d => new Embedded(d.Parts[2], d.Parts[1], () => asm.GetManifestResourceStream(d.Resource)!))
            .ToArray();
        Provide(dlls, redirect, Path.GetTempPath(), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    }

    /// <summary>One embedded DLL: its name, the SHA-256 of the unpacked file, the compressed content.</summary>
    internal sealed record Embedded(string Name, string Sha256, Func<Stream> Compressed);

    /// <summary>
    /// The actual work, with everything passed in - so the tests can run it
    /// without DLLs inside the test program. <paramref name="baseFolders"/>:
    /// tried one after the other; the temp folder can be full, redirected or
    /// locked - then the folder for program data.
    /// </summary>
    internal static void Provide(IReadOnlyList<Embedded> dlls, Assembly[] redirect, params string[] baseFolders)
    {
        if (dlls.Count == 0) return;

        Exception? reason = null;
        foreach (var root in baseFolders)
        {
            if (string.IsNullOrEmpty(root)) continue;

            var open = new FileStream?[dlls.Count];
            try
            {
                Parallel.For(0, dlls.Count, i =>
                {
                    var dll = dlls[i];
                    var folder = Path.Combine(root, FolderName, Prefix, dll.Sha256[..16]);
                    open[i] = Unpack(dll.Compressed, dll.Sha256, Path.Combine(folder, dll.Name));
                });

                foreach (var file in open) Loaded[Path.GetFileNameWithoutExtension(file!.Name)] = Load(file.Name);
                Locked.AddRange(open!);
                foreach (var assembly in redirect) NativeLibrary.SetDllImportResolver(assembly, Resolve);
                DebugLog.Write("Start", "Grafik-DLLs bereit: " + string.Join(", ", open.Select(f => f!.Name)));
                return;
            }
            catch (Exception ex)
            {
                foreach (var file in open) file?.Dispose();
                reason = ex is AggregateException { InnerException: { } inner } ? inner : ex;
            }
        }

        throw new InvalidOperationException(
            Loc.Tr($"Die Grafik-DLLs ließen sich nicht bereitstellen: {reason?.Message}",
                   $"The graphics DLLs could not be provided: {reason?.Message}"), reason);
    }

    /// <summary>
    /// Makes sure that exactly the file with the checksum
    /// <paramref name="sha256"/> lies at <paramref name="target"/>. It comes
    /// back opened: as long as the caller holds it, nobody can change or
    /// delete it.
    /// </summary>
    public static FileStream Unpack(Func<Stream> compressed, string sha256, string target)
    {
        if (OpenIfRight(target, sha256) is { } present) return present;

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        // First under another name, then renamed: a half-written file never
        // lies under the right name.
        var interim = $"{target}.{Guid.NewGuid():N}";
        try
        {
            using (var input = new BrotliStream(compressed(), CompressionMode.Decompress))
            using (var output = File.Create(interim))
                input.CopyTo(output, 1 << 20);

            try { File.Move(interim, target, overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A second start was faster and holds the file already.
                // Whether it is the right one, the next line checks.
            }
        }
        finally
        {
            try { File.Delete(interim); } catch { /* stays in the temp folder */ }
        }

        return OpenIfRight(target, sha256)
               ?? throw new InvalidDataException(Loc.Tr($"{target} hat nicht die erwartete Prüfsumme.",
                                                         $"{target} does not have the expected checksum."));
    }

    private static FileStream? OpenIfRight(string path, string sha256)
    {
        FileStream? file = null;
        try
        {
            if (!File.Exists(path)) return null;

            // FileShare.Read: others may read and load, not write.
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            if (Convert.ToHexString(SHA256.HashData(file)).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                return file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not readable is the same as not there.
        }

        file?.Dispose();
        return null;
    }

    /// <summary>
    /// The DllImport resolver: one of the provided DLLs, asked for with or
    /// without ".dll". Every other name takes the ordinary way.
    /// </summary>
    public static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
        => Loaded.TryGetValue(Path.GetFileNameWithoutExtension(name), out var module) ? module : IntPtr.Zero;

    private static IntPtr Load(string path)
    {
        const uint onlySystem32 = 0x00000800; // LOAD_LIBRARY_SEARCH_SYSTEM32
        // As NativeLibrary.Load does: for a broken file Windows would otherwise
        // show its own "Bad Image" window and wait for OK before the message
        // below appears. Afterwards the previous mode applies again.
        SetThreadErrorMode(NoErrorWindows, out var previous);
        IntPtr module;
        int error;
        try
        {
            module = LoadLibraryExW(path, IntPtr.Zero, onlySystem32);
            error = Marshal.GetLastPInvokeError();
        }
        finally { SetThreadErrorMode(previous, out _); }
        if (module == IntPtr.Zero)
            throw new DllNotFoundException(
                Loc.Tr($"{Path.GetFileName(path)} ließ sich nicht laden (Windows-Fehler {error}).",
                       $"{Path.GetFileName(path)} could not be loaded (Windows error {error})."));
        return module;
    }

    /// <summary>SEM_FAILCRITICALERRORS | SEM_NOOPENFILEERRORBOX - the way .NET itself loads.</summary>
    internal const uint NoErrorWindows = 0x0001 | 0x8000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern IntPtr LoadLibraryExW(string path, IntPtr reserved, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int SetThreadErrorMode(uint newMode, out uint oldMode);
}
