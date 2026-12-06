using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace WindowsDaSiTool.Services;

/// <summary>
/// Works on the file format of a shortcut (.lnk, Microsoft's [MS-SHLLINK])
/// directly - without Windows, so it can be tested anywhere.
///
/// Why: a shortcut remembers the computer it was made on ("distributed link
/// tracking", the TrackerDataBlock with the computer's name). If its target is
/// missing - a program not installed yet on the new computer - Windows asks
/// that old computer over the network where the file went, and wants network
/// credentials for it ("Netzwerkanmeldeinformationen eingeben ... TINNITUS-PC").
/// A shortcut put on a new computer therefore loses that reference and gets
/// link tracking switched off. Windows also searches the target's original
/// place (LinkInfo) - which on a copied shortcut can lead to the old computer
/// too; if the shortcut knows its target from its ID list as well, LinkInfo is
/// ignored from then on. Its target stays as it is: once the program is
/// installed, the shortcut works.
/// </summary>
public static class ShortcutFile
{
    private const int HeaderSize = 0x4C;
    private const int FlagsOffset = 0x14;

    // LinkFlags of the header.
    private const uint HasLinkTargetIdList = 0x00000001, HasLinkInfo = 0x00000002, IsUnicode = 0x00000080;
    private static readonly uint[] StringFlags = { 0x04, 0x08, 0x10, 0x20, 0x40 };   // name, relative path, working dir, arguments, icon
    /// <summary>"ForceNoLinkTrack": Windows does not track the target across computers.</summary>
    public const uint ForceNoLinkTrack = 0x00040000;

    /// <summary>"ForceNoLinkInfo": Windows ignores the original place of the target (LinkInfo).</summary>
    public const uint ForceNoLinkInfo = 0x00000100;

    /// <summary>Signature of the TrackerDataBlock - the one with the computer's name.</summary>
    private const uint TrackerSignature = 0xA0000003;

    /// <summary>
    /// The shortcut without a reference to the computer it was made on: link
    /// tracking off, the TrackerDataBlock removed - everything else as it was.
    /// null if the file is not a shortcut in the known format (then it stays as it is).
    /// </summary>
    public static byte[]? WithoutLinkTracking(byte[] lnk)
    {
        var start = ExtraDataStart(lnk);
        if (start < 0) return null;
        var blocks = ExtraDataBlocks(lnk, start);
        if (blocks is null) return null;

        // Everything up to the ExtraData blocks, with link tracking switched off - and
        // the original place ignored if the ID list names the target as well (without
        // it, LinkInfo may be all the shortcut knows of its target).
        var head = lnk.AsSpan(0, start).ToArray();
        var flags = BitConverter.ToUInt32(lnk, FlagsOffset) | ForceNoLinkTrack;
        if ((flags & HasLinkTargetIdList) != 0) flags |= ForceNoLinkInfo;
        BitConverter.GetBytes(flags).CopyTo(head, FlagsOffset);
        var result = new List<byte>(lnk.Length);
        result.AddRange(head);
        // The blocks without the one naming the computer.
        foreach (var (offset, size, signature) in blocks.Value.Blocks)
            if (signature != TrackerSignature)
                result.AddRange(lnk.AsSpan(offset, size).ToArray());
        // The terminal block (and anything after it) unchanged.
        result.AddRange(lnk.AsSpan(blocks.Value.End).ToArray());
        return result.ToArray();
    }

    /// <summary>The name of the computer the shortcut refers to for link tracking - null if none (or not readable).</summary>
    public static string? TrackedComputer(byte[] lnk)
    {
        var start = ExtraDataStart(lnk);
        if (start < 0 || ExtraDataBlocks(lnk, start) is not { } blocks) return null;
        foreach (var (offset, size, signature) in blocks.Blocks)
        {
            // BlockSize, Signature, Length, Version - then the computer's NetBIOS name, 16 bytes.
            if (signature != TrackerSignature || size < 32) continue;
            var name = Encoding.ASCII.GetString(lnk, offset + 16, 16).TrimEnd('\0');
            return name.Length > 0 ? name : null;
        }
        return null;
    }

    /// <summary>
    /// Removes the reference to ANOTHER computer from the shortcuts directly in
    /// <paramref name="folder"/> - also from those already there, e.g. put there
    /// by an earlier restore or with the user profile. Shortcuts that refer to
    /// this computer stay as they are. Their date stays as well.
    /// </summary>
    /// <returns>The shortcuts cleaned (file names) and the computers they referred to.</returns>
    public static (List<string> Cleaned, List<string> Computers) CleanFolder(string folder, string thisComputer)
    {
        var cleaned = new List<string>();
        var computers = new List<string>();
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(folder, "*.lnk").ToList(); }
        catch { return (cleaned, computers); }
        foreach (var file in files)
        {
            try
            {
                var bytes = File.ReadAllBytes(file);
                var computer = TrackedComputer(bytes);
                if (computer is null || computer.Equals(thisComputer, StringComparison.OrdinalIgnoreCase)) continue;
                if (WithoutLinkTracking(bytes) is not { } clean) continue;
                var written = File.GetLastWriteTimeUtc(file);
                File.WriteAllBytes(file, clean);
                File.SetLastWriteTimeUtc(file, written);
                cleaned.Add(Path.GetFileName(file));
                if (!computers.Contains(computer, StringComparer.OrdinalIgnoreCase)) computers.Add(computer);
            }
            catch { /* locked or not writable - that one stays */ }
        }
        return (cleaned, computers);
    }

    /// <summary>
    /// Where a computer's name still appears in the shortcut (as text, any case,
    /// also as Unicode) - for the log, to find what else refers to the old
    /// computer. Empty if nowhere or if the file is not a shortcut.
    /// </summary>
    public static List<string> PlacesNaming(byte[] lnk, string computer)
    {
        var places = new List<string>();
        if (string.IsNullOrWhiteSpace(computer)) return places;
        var start = ExtraDataStart(lnk);
        if (start < 0 || ExtraDataBlocks(lnk, start) is not { } blocks) return places;
        var flags = BitConverter.ToUInt32(lnk, FlagsOffset);

        // The parts in the order of the file.
        var parts = new List<(string Name, int Offset, int Length)> { ("Header", 0, HeaderSize) };
        int pos = HeaderSize;
        if ((flags & HasLinkTargetIdList) != 0) { int n = 2 + BitConverter.ToUInt16(lnk, pos); parts.Add(("IDList", pos, n)); pos += n; }
        if ((flags & HasLinkInfo) != 0) { int n = (int)BitConverter.ToUInt32(lnk, pos); parts.Add(("LinkInfo", pos, n)); pos += n; }
        if (start > pos) parts.Add(("StringData", pos, start - pos));
        foreach (var (offset, size, signature) in blocks.Blocks)
            parts.Add((BlockName(signature), offset, size));

        foreach (var (name, offset, length) in parts)
        {
            var ascii = Encoding.Latin1.GetString(lnk, offset, length);
            var unicodeEven = Encoding.Unicode.GetString(lnk, offset, length & ~1);
            var unicodeOdd = length > 1 ? Encoding.Unicode.GetString(lnk, offset + 1, (length - 1) & ~1) : "";
            if (ascii.Contains(computer, StringComparison.OrdinalIgnoreCase) || unicodeEven.Contains(computer, StringComparison.OrdinalIgnoreCase)
                || unicodeOdd.Contains(computer, StringComparison.OrdinalIgnoreCase))
                places.Add(name);
        }
        return places;
    }

    /// <summary>The ExtraData blocks by their name in [MS-SHLLINK].</summary>
    private static string BlockName(uint signature) => signature switch
    {
        0xA0000001 => "EnvironmentVariableDataBlock",
        0xA0000002 => "ConsoleDataBlock",
        0xA0000003 => "TrackerDataBlock",
        0xA0000004 => "ConsoleFEDataBlock",
        0xA0000005 => "SpecialFolderDataBlock",
        0xA0000006 => "DarwinDataBlock",
        0xA0000007 => "IconEnvironmentDataBlock",
        0xA0000008 => "ShimDataBlock",
        0xA0000009 => "PropertyStoreDataBlock",
        0xA000000B => "KnownFolderDataBlock",
        0xA000000C => "VistaAndAboveIDListDataBlock",
        _ => $"0x{signature:X8}",
    };

    /// <summary>Is link tracking switched off - and no computer named any more?</summary>
    public static bool IsLinkTrackingOff(byte[] lnk)
        => ExtraDataStart(lnk) >= 0 && (BitConverter.ToUInt32(lnk, FlagsOffset) & ForceNoLinkTrack) != 0 && TrackedComputer(lnk) is null;

    /// <summary>Where the ExtraData blocks begin - after header, ID list, LinkInfo and the strings; -1 if the file is not a shortcut.</summary>
    private static int ExtraDataStart(byte[] lnk)
    {
        if (lnk.Length < HeaderSize + 4 || BitConverter.ToUInt32(lnk, 0) != HeaderSize) return -1;
        var flags = BitConverter.ToUInt32(lnk, FlagsOffset);
        long pos = HeaderSize;
        if ((flags & HasLinkTargetIdList) != 0)
        {
            if (pos + 2 > lnk.Length) return -1;
            pos += 2 + BitConverter.ToUInt16(lnk, (int)pos);
        }
        if ((flags & HasLinkInfo) != 0)
        {
            if (pos + 4 > lnk.Length) return -1;
            pos += BitConverter.ToUInt32(lnk, (int)pos);
        }
        int charSize = (flags & IsUnicode) != 0 ? 2 : 1;
        foreach (var flag in StringFlags)
        {
            if ((flags & flag) == 0) continue;
            if (pos + 2 > lnk.Length) return -1;
            pos += 2 + BitConverter.ToUInt16(lnk, (int)pos) * charSize;
        }
        return pos <= lnk.Length ? (int)pos : -1;
    }

    /// <summary>The ExtraData blocks (offset, size, signature) and where the terminal block begins; null if they do not add up.</summary>
    private static (List<(int Offset, int Size, uint Signature)> Blocks, int End)? ExtraDataBlocks(byte[] lnk, int start)
    {
        var blocks = new List<(int, int, uint)>();
        long pos = start;
        while (true)
        {
            // No terminal block at all is allowed - then the file just ends.
            if (pos + 4 > lnk.Length) return pos == lnk.Length ? (blocks, (int)pos) : null;
            var size = BitConverter.ToUInt32(lnk, (int)pos);
            if (size < 4) return (blocks, (int)pos);
            if (size < 8 || pos + size > lnk.Length) return null;
            blocks.Add(((int)pos, (int)size, BitConverter.ToUInt32(lnk, (int)pos + 4)));
            pos += size;
        }
    }
}
