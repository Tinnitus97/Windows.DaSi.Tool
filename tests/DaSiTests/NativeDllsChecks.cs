using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using WindowsDaSiTool.Services;

namespace DaSiTests;

/// <summary>
/// Services/NativeDlls.cs - the graphics DLLs that Native AOT puts into the
/// EXE. The test program has none embedded; the checks pass their own.
/// </summary>
internal static partial class Program
{
    private static void NativeDllsChecks(string root)
    {
        Console.WriteLine("== Embedded DLLs (Native AOT) ==");
        var content = new byte[300_000];
        new Random(1).NextBytes(content);
        var (packed, sha) = Pack(content);
        var unpacked = 0;
        Stream Source() { unpacked++; return new MemoryStream(packed); }

        var dir = Path.Combine(root, "native");
        var target = Path.Combine(dir, "probe.dll");
        using (var first = NativeDlls.Unpack(Source, sha, target))
        {
            Check("native: the DLL is unpacked", File.ReadAllBytes(target).AsSpan().SequenceEqual(content));
            Check("native: no half-written files next to it", Directory.GetFiles(dir).Length == 1);
            using var second = NativeDlls.Unpack(Source, sha, target);
            Check("native: a second start does not unpack again", unpacked == 1, $"{unpacked}x");
        }

        // Every program of the user may write to the temp folder: a DLL put
        // there must never be loaded.
        File.WriteAllText(target, "planted");
        using (NativeDlls.Unpack(Source, sha, target))
            Check("native: a foreign DLL under the name is replaced",
                unpacked == 2 && File.ReadAllBytes(target).AsSpan().SequenceEqual(content));

        var rejected = false;
        try { NativeDlls.Unpack(Source, new string('0', 64), Path.Combine(dir, "wrong.dll")).Dispose(); }
        catch (InvalidDataException) { rejected = true; }
        Check("native: a wrong checksum is rejected", rejected);

        NativeDlls.Provide(typeof(NativeDlls).Assembly);
        Check("native: without embedded DLLs nothing happens - every name takes the ordinary way",
            NativeDlls.Resolve("libSkiaSharp", typeof(NativeDlls).Assembly, null) == IntPtr.Zero
            && NativeDlls.Resolve("av_libGLESv2.dll", typeof(NativeDlls).Assembly, null) == IntPtr.Zero);

        if (!OperatingSystem.IsWindows()) return;

        // The whole way with a real DLL: a copy of version.dll from System32.
        // The first folder cannot be used (a file is in the way), so the
        // second one is taken.
        var (dll, dllSha) = Pack(File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "version.dll")));
        var blocked = Path.Combine(root, "blocked");
        File.WriteAllText(blocked, "a file, not a folder");
        var usable = Path.Combine(root, "usable");
        NativeDlls.Provide(new[] { new NativeDlls.Embedded("dasi-probe.dll", dllSha, () => new MemoryStream(dll)) },
                           Array.Empty<Assembly>(), "", blocked, usable);
        var module = NativeDlls.Resolve("dasi-probe", typeof(NativeDlls).Assembly, null);
        Check("native: provided and loaded - from the second folder, when the first cannot be used",
            module != IntPtr.Zero && NativeDlls.Resolve("dasi-probe.dll", typeof(NativeDlls).Assembly, null) == module
            && File.Exists(Path.Combine(usable, "WindowsDaSiTool", "native", dllSha[..16], "dasi-probe.dll")));

        // Something that is not a DLL: unpacked, but Windows does not load it.
        // Without error windows switched off, Windows waited here with "Bad
        // Image" for OK - invisible in CI, a window on a desktop.
        var (junk, junkSha) = Pack(content);
        var modeBefore = GetThreadErrorMode();
        string? message = null;
        try
        {
            NativeDlls.Provide(new[] { new NativeDlls.Embedded("dasi-junk.dll", junkSha, () => new MemoryStream(junk)) },
                               Array.Empty<Assembly>(), Path.Combine(root, "junk"));
        }
        catch (InvalidOperationException ex) when (ex.InnerException is DllNotFoundException) { message = ex.Message; }
        Check("native: a DLL Windows cannot load stops the start with a reason",
            message is not null && message.Contains("dasi-junk.dll"), message);
        // 193 = ERROR_BAD_EXE_FORMAT: the error of loading, not of restoring the mode afterwards.
        Check("native: ... with the Windows error of loading (193)", message?.Contains("193") == true, message);
        Check("native: ... and without a Windows window - afterwards the previous error mode applies",
            GetThreadErrorMode() == modeBefore && (NativeDlls.NoErrorWindows & 0x0001) != 0,
            $"before 0x{modeBefore:X}, after 0x{GetThreadErrorMode():X}");
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetThreadErrorMode();

    /// <summary>Brotli-compressed, as Bauart.targets packs it, with the SHA-256 of the content.</summary>
    private static (byte[] Packed, string Sha256) Pack(byte[] content)
    {
        var packed = new MemoryStream();
        using (var packer = new BrotliStream(packed, CompressionLevel.Fastest, leaveOpen: true))
            packer.Write(content);
        return (packed.ToArray(), Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant());
    }
}
