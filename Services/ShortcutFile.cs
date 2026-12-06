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
/// Why: a shortcut can refer to the computer it was made on, in two places.
/// The TrackerDataBlock names that computer for "distributed link tracking".
/// And LinkInfo, the original place of the target, holds the network path too
/// if the folder was shared there - C:\Users shared as \\TINNITUS-PC\Users, for
/// instance. If the target is missing on the new computer (a program not
/// installed yet), Windows looks for it on the old computer over the network
/// and asks for network credentials ("Netzwerkanmeldeinformationen eingeben
/// ... TINNITUS-PC"). Found with a real shortcut of Spotify, installed below
/// AppData.
///
/// A shortcut put on a new computer therefore loses both references - only
/// those to the OLD computer: a shortcut to a NAS or another server keeps its
/// network path, Windows needs it to reconnect a network drive. Its target
/// stays as it is: once the program is installed, the shortcut works.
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

    /// <summary>The parts of a shortcut file: where LinkInfo is, where the ExtraData blocks are.</summary>
    private sealed record Layout(uint Flags, int LinkInfoOffset, int LinkInfoSize, int ExtraDataStart,
                                 List<(int Offset, int Size, uint Signature)> Blocks, int End);

    /// <summary>
    /// The shortcut for the new computer: without the references to
    /// <paramref name="oldComputer"/> - the TrackerDataBlock naming it (link
    /// tracking switched off) and the original place if it is a network path on
    /// it (only if the ID list names the target as well; without it, LinkInfo may
    /// be all the shortcut knows of its target). Everything else as it was; a
    /// shortcut not referring to the old computer comes back unchanged. null if
    /// the file is not a shortcut in the known format (then it stays as it is).
    /// </summary>
    public static byte[]? ForNewComputer(byte[] lnk, string oldComputer)
    {
        if (Parse(lnk) is not { } p) return null;
        bool trackerOld = SameComputer(TrackedComputer(lnk, p), oldComputer);
        bool linkInfoOld = (p.Flags & HasLinkTargetIdList) != 0 && SameComputer(LinkInfoComputer(lnk, p), oldComputer);
        if (!trackerOld && !linkInfoOld) return (byte[])lnk.Clone();

        var flags = p.Flags;
        if (trackerOld) flags |= ForceNoLinkTrack;
        if (linkInfoOld) flags = (flags & ~HasLinkInfo) | ForceNoLinkInfo;

        var result = new List<byte>(lnk.Length);
        var header = lnk.AsSpan(0, HeaderSize).ToArray();
        BitConverter.GetBytes(flags).CopyTo(header, FlagsOffset);
        result.AddRange(header);
        // ID list, LinkInfo (unless it goes) and the strings.
        if (linkInfoOld)
        {
            result.AddRange(lnk.AsSpan(HeaderSize, p.LinkInfoOffset - HeaderSize).ToArray());
            result.AddRange(lnk.AsSpan(p.LinkInfoOffset + p.LinkInfoSize, p.ExtraDataStart - p.LinkInfoOffset - p.LinkInfoSize).ToArray());
        }
        else
            result.AddRange(lnk.AsSpan(HeaderSize, p.ExtraDataStart - HeaderSize).ToArray());
        // The blocks - without the one naming the old computer.
        foreach (var (offset, size, signature) in p.Blocks)
            if (!(trackerOld && signature == TrackerSignature))
                result.AddRange(lnk.AsSpan(offset, size).ToArray());
        // The terminal block (and anything after it) unchanged.
        result.AddRange(lnk.AsSpan(p.End).ToArray());
        return result.ToArray();
    }

    /// <summary>Does the shortcut refer to this computer - for link tracking or with a network path on it?</summary>
    public static bool RefersTo(byte[] lnk, string computer)
        => Parse(lnk) is { } p && (SameComputer(TrackedComputer(lnk, p), computer) || SameComputer(LinkInfoComputer(lnk, p), computer));

    /// <summary>The name of the computer the shortcut refers to for link tracking - null if none (or not readable).</summary>
    public static string? TrackedComputer(byte[] lnk) => Parse(lnk) is { } p ? TrackedComputer(lnk, p) : null;

    /// <summary>The computer of the network path in the original place ("\\TINNITUS-PC\Users" -> "TINNITUS-PC") - null if none.</summary>
    public static string? LinkInfoComputer(byte[] lnk) => Parse(lnk) is { } p ? LinkInfoComputer(lnk, p) : null;

    /// <summary>
    /// Removes the references to <paramref name="oldComputer"/> from the
    /// shortcuts directly in <paramref name="folder"/> - also from those already
    /// there, e.g. put there by an earlier restore or with the user profile.
    /// Their date stays.
    /// </summary>
    /// <returns>The shortcuts cleaned (file names).</returns>
    public static List<string> CleanFolder(string folder, string oldComputer)
    {
        var cleaned = new List<string>();
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(folder, "*.lnk").ToList(); }
        catch { return cleaned; }
        foreach (var file in files)
        {
            try
            {
                var bytes = File.ReadAllBytes(file);
                if (!RefersTo(bytes, oldComputer) || ForNewComputer(bytes, oldComputer) is not { } clean || clean.SequenceEqual(bytes)) continue;
                var written = File.GetLastWriteTimeUtc(file);
                File.WriteAllBytes(file, clean);
                File.SetLastWriteTimeUtc(file, written);
                cleaned.Add(Path.GetFileName(file));
            }
            catch { /* locked or not writable - that one stays */ }
        }
        return cleaned;
    }

    /// <summary>
    /// Where a computer's name still appears in the shortcut (as text, any case,
    /// also as Unicode) - for the log, to find what else refers to the old
    /// computer. Empty if nowhere or if the file is not a shortcut.
    /// </summary>
    public static List<string> PlacesNaming(byte[] lnk, string computer)
    {
        var places = new List<string>();
        if (string.IsNullOrWhiteSpace(computer) || Parse(lnk) is not { } p) return places;

        // The parts in the order of the file.
        var parts = new List<(string Name, int Offset, int Length)> { ("Header", 0, HeaderSize) };
        int afterIdList = p.LinkInfoOffset >= 0 ? p.LinkInfoOffset : StringDataStart(lnk, p);
        if (afterIdList > HeaderSize) parts.Add(("IDList", HeaderSize, afterIdList - HeaderSize));
        if (p.LinkInfoOffset >= 0) parts.Add(("LinkInfo", p.LinkInfoOffset, p.LinkInfoSize));
        int strings = StringDataStart(lnk, p);
        if (p.ExtraDataStart > strings) parts.Add(("StringData", strings, p.ExtraDataStart - strings));
        foreach (var (offset, size, signature) in p.Blocks)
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

    // ------------------------------------------------------------ Reading the format

    private static bool SameComputer(string? a, string? b)
        => !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Header, ID list, LinkInfo, strings and ExtraData blocks - null if they do not add up.</summary>
    private static Layout? Parse(byte[] lnk)
    {
        if (lnk.Length < HeaderSize + 4 || BitConverter.ToUInt32(lnk, 0) != HeaderSize) return null;
        var flags = BitConverter.ToUInt32(lnk, FlagsOffset);
        long pos = HeaderSize;
        if ((flags & HasLinkTargetIdList) != 0)
        {
            if (pos + 2 > lnk.Length) return null;
            pos += 2 + BitConverter.ToUInt16(lnk, (int)pos);
        }
        int linkInfoOffset = -1, linkInfoSize = 0;
        if ((flags & HasLinkInfo) != 0)
        {
            if (pos + 4 > lnk.Length) return null;
            linkInfoOffset = (int)pos;
            linkInfoSize = (int)BitConverter.ToUInt32(lnk, (int)pos);
            if (linkInfoSize < 4) return null;
            pos += linkInfoSize;
        }
        int charSize = (flags & IsUnicode) != 0 ? 2 : 1;
        foreach (var flag in StringFlags)
        {
            if ((flags & flag) == 0) continue;
            if (pos + 2 > lnk.Length) return null;
            pos += 2 + BitConverter.ToUInt16(lnk, (int)pos) * charSize;
        }
        if (pos > lnk.Length) return null;

        var blocks = new List<(int, int, uint)>();
        int start = (int)pos;
        while (true)
        {
            // No terminal block at all is allowed - then the file just ends.
            if (pos + 4 > lnk.Length)
                return pos == lnk.Length ? new Layout(flags, linkInfoOffset, linkInfoSize, start, blocks, (int)pos) : null;
            var size = BitConverter.ToUInt32(lnk, (int)pos);
            if (size < 4) return new Layout(flags, linkInfoOffset, linkInfoSize, start, blocks, (int)pos);
            if (size < 8 || pos + size > lnk.Length) return null;
            blocks.Add(((int)pos, (int)size, BitConverter.ToUInt32(lnk, (int)pos + 4)));
            pos += size;
        }
    }

    private static int StringDataStart(byte[] lnk, Layout p)
    {
        if (p.LinkInfoOffset >= 0) return p.LinkInfoOffset + p.LinkInfoSize;
        return (p.Flags & HasLinkTargetIdList) != 0 ? HeaderSize + 2 + BitConverter.ToUInt16(lnk, HeaderSize) : HeaderSize;
    }

    private static string? TrackedComputer(byte[] lnk, Layout p)
    {
        foreach (var (offset, size, signature) in p.Blocks)
        {
            // BlockSize, Signature, Length, Version - then the computer's NetBIOS name, 16 bytes.
            if (signature != TrackerSignature || size < 32) continue;
            var name = Encoding.ASCII.GetString(lnk, offset + 16, 16).Split('\0')[0];
            return name.Length > 0 ? name : null;
        }
        return null;
    }

    /// <summary>The computer of LinkInfo's network path (CommonNetworkRelativeLink, NetName "\\computer\share").</summary>
    private static string? LinkInfoComputer(byte[] lnk, Layout p)
    {
        // LinkInfoSize, LinkInfoHeaderSize, LinkInfoFlags, VolumeIDOffset, LocalBasePathOffset,
        // CommonNetworkRelativeLinkOffset, CommonPathSuffixOffset.
        int li = p.LinkInfoOffset;
        if (li < 0 || p.LinkInfoSize < 28) return null;
        var linkInfoFlags = BitConverter.ToUInt32(lnk, li + 8);
        if ((linkInfoFlags & 0x2) == 0) return null;   // CommonNetworkRelativeLinkAndPathSuffix
        int network = li + (int)BitConverter.ToUInt32(lnk, li + 20);
        if (network + 12 > li + p.LinkInfoSize) return null;
        int netName = network + (int)BitConverter.ToUInt32(lnk, network + 8);
        if (netName >= li + p.LinkInfoSize) return null;
        int end = Array.IndexOf(lnk, (byte)0, netName, li + p.LinkInfoSize - netName);
        if (end < 0) return null;
        var path = Encoding.Latin1.GetString(lnk, netName, end - netName);
        if (!path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        var computer = path[2..].Split('\\')[0];
        return computer.Length > 0 ? computer : null;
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
}
