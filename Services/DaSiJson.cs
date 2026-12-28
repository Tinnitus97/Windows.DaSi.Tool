using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindowsDaSiTool.Services;

/// <summary>
/// Reads and writes the program's JSON files with code the compiler
/// generates, not via reflection. The published EXE is trimmed (see
/// Bauart.targets): reflection would find the properties there no longer -
/// a backup would be written empty, a restore would read nothing.
///
/// The settings are the ones each file has always been written with, so older
/// and newer versions read the same files.
/// </summary>
[JsonSerializable(typeof(DesignPart))]
[JsonSerializable(typeof(DesignBackup))]
[JsonSerializable(typeof(DesktopLayout))]
[JsonSerializable(typeof(TaskbarBackup))]
[JsonSerializable(typeof(WallpaperSetting))]
[JsonSerializable(typeof(WingetExport))]
[JsonSerializable(typeof(BackupService.ExternalMailBackup))]
internal sealed partial class DaSiJson : JsonSerializerContext
{
    /// <summary>Indented - design, taskbar, wallpaper, mail folders.</summary>
    public static DaSiJson Indented { get; } = new(new JsonSerializerOptions { WriteIndented = true });

    /// <summary>Indented, umlauts readable - the desktop icon layout.</summary>
    public static DaSiJson Readable { get; } = new(new JsonSerializerOptions
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    /// <summary>The winget list: indented, readable, without empty fields.</summary>
    public static DaSiJson Winget { get; } = new(new JsonSerializerOptions
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
}
