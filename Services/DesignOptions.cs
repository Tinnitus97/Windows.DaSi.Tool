using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WindowsDaSiTool.Services;

/// <summary>
/// What "Design &amp; Desktop" can back up and restore - each one can be chosen
/// on its own. The first eight are the design (Design.json), the last four
/// the desktop. Until 1.3.5 Beta 1 these were three boxes in the item: design,
/// icons + taskbar, picture.
/// </summary>
public enum DesignOption
{
    Wallpaper,
    Colors,
    Accent,
    Pointer,
    Taskbar,
    Start,
    FolderOptions,
    Fonts,
    /// <summary>Where the desktop icons are (and the shortcuts without the profile).</summary>
    Icons,
    /// <summary>
    /// The desktop icons and, on top, the shortcuts of the shared desktops
    /// Public (all users) and Default (new accounts) - includes <see cref="Icons"/>.
    /// </summary>
    SharedIcons,
    /// <summary>The programs pinned to the taskbar, with their order.</summary>
    Pins,
    /// <summary>A picture of the desktop.</summary>
    Screenshot,
}

/// <summary>
/// The options to choose from - like the folders under C:\: checking "Design
/// &amp; Desktop" shows the list, "Apply" remembers the choice, and only the
/// chosen options are backed up or restored.
///
/// Wallpaper and fonts are parts of their own in Design.json; the other
/// options are the groups of the registry values (<see cref="DesignGroups"/>).
/// Nothing about the backup changes: a backup of only some options simply
/// lacks the others - every version reads it.
/// </summary>
public static class DesignOptions
{
    /// <summary>The design options (Design.json) in the order of the list.</summary>
    public static readonly IReadOnlyList<DesignOption> All = Enum.GetValues<DesignOption>().Where(o => IsDesign(o) && o != DesignOption.Fonts).ToList();

    // The fonts are a tile of their own in the main window ("Schriftarten
    // sichern") since 1.3.5 Beta 3 - not in the list any more. They still lie
    // in Design.json and Design\Schriftarten, as before; DesignOption.Fonts
    // remains for that (a choice without it leaves the fonts out of the design).

    /// <summary>A group of the list, with a left and a right column.</summary>
    public sealed record Group(string Key, IReadOnlyList<DesignOption> Left, IReadOnlyList<DesignOption> Right)
    {
        /// <summary>Its parts, left column first.</summary>
        public IEnumerable<DesignOption> Options => Left.Concat(Right);
    }

    /// <summary>The list, as it is shown: three groups, each with two columns.</summary>
    public static readonly IReadOnlyList<Group> Groups = new[]
    {
        new Group("Desktop", new[] { DesignOption.Icons, DesignOption.Screenshot }, new[] { DesignOption.SharedIcons, DesignOption.Taskbar }),
        new Group("Theme", new[] { DesignOption.Colors, DesignOption.Accent }, new[] { DesignOption.Wallpaper }),
        new Group("Settings", new[] { DesignOption.Start, DesignOption.Pins }, new[] { DesignOption.Pointer, DesignOption.FolderOptions }),
    };

    /// <summary>The heading of a group.</summary>
    public static string GroupTitle(Group g, Func<string, string, string> tr) => g.Key switch
    {
        "Desktop" => tr("Desktop und Taskleiste", "Desktop and taskbar"),
        "Theme" => tr("Theme", "Theme"),
        _ => tr("Einstellungen", "Settings"),
    };

    /// <summary>A design option - not one of the desktop.</summary>
    public static bool IsDesign(DesignOption o) => o is not (DesignOption.Icons or DesignOption.SharedIcons or DesignOption.Pins or DesignOption.Screenshot);

    /// <summary>Does the choice take the desktop icons - on their own or with Public and Default?</summary>
    public static bool TakesIcons(IReadOnlyCollection<DesignOption>? choice)
        => Takes(choice, DesignOption.Icons) || Takes(choice, DesignOption.SharedIcons);

    /// <summary>
    /// Desktop icons on their own or with Public and Default - only one of the
    /// two can be ticked: the other one of the pair, null for every other part.
    /// </summary>
    public static DesignOption? ExclusiveWith(DesignOption o) => o switch
    {
        DesignOption.Icons => DesignOption.SharedIcons,
        DesignOption.SharedIcons => DesignOption.Icons,
        _ => null,
    };

    /// <summary>Both desktop icon parts in a choice: the one with Public and Default stays - it holds the other.</summary>
    public static List<DesignOption> OneOfIcons(IEnumerable<DesignOption> choice)
    {
        var result = choice.Distinct().ToList();
        if (result.Contains(DesignOption.SharedIcons)) result.Remove(DesignOption.Icons);
        return result;
    }

    /// <summary>
    /// Does the choice take the shared desktops? Only if chosen: without a choice
    /// (callers of the time before the list) nothing changes.
    /// </summary>
    public static bool TakesShared(IReadOnlyCollection<DesignOption>? choice) => choice?.Contains(DesignOption.SharedIcons) == true;

    /// <summary>One line in the list.</summary>
    /// <param name="Detail">Backup: what belongs to it. Restore: what the backup holds.</param>
    /// <param name="Available">Restore: is it in the backup? Backup: always.</param>
    /// <param name="Tip">The tooltip of the line - everything it covers.</param>
    public sealed record Entry(DesignOption Option, string Label, string Detail, bool Available, string Tip);

    /// <summary>The group of the registry values - null for wallpaper and fonts.</summary>
    public static string? GroupOf(DesignOption o) => o switch
    {
        DesignOption.Colors => DesignGroups.Colors,
        DesignOption.Accent => DesignGroups.Accent,
        DesignOption.Pointer => DesignGroups.Pointer,
        DesignOption.Taskbar => DesignGroups.Taskbar,
        DesignOption.Start => DesignGroups.Start,
        DesignOption.FolderOptions => DesignGroups.FolderOptions,
        _ => null,
    };

    /// <summary>The name in the list and in the log.</summary>
    public static string Label(DesignOption o, Func<string, string, string> tr) => o switch
    {
        DesignOption.Wallpaper => tr("Hintergrund", "Wallpaper"),
        DesignOption.Colors => tr("Farben", "Colors"),
        DesignOption.Accent => tr("Akzentfarbe", "Accent color"),
        DesignOption.Pointer => tr("Mauszeiger", "Mouse pointer"),
        DesignOption.Taskbar => tr("Taskleiste", "Taskbar"),
        DesignOption.Start => tr("Start", "Start"),
        DesignOption.FolderOptions => tr("Ordneroptionen", "Folder options"),
        DesignOption.Fonts => tr("Schriftarten", "Fonts"),
        DesignOption.Icons => tr("Desktop-Symbole", "Desktop icons"),
        DesignOption.SharedIcons => tr("Desktop-Symbole-Alle", "Desktop icons - all"),
        DesignOption.Pins => tr("Angeheftete Programme", "Pinned programs"),
        _ => tr("Desktop-Foto", "Desktop picture"),
    };

    /// <summary>Short: what belongs to it - next to the name when backing up.</summary>
    public static string Contents(DesignOption o, Func<string, string, string> tr) => o switch
    {
        DesignOption.Wallpaper => tr("Bild oder Volltonfarbe", "image or solid color"),
        DesignOption.Colors => tr("Hell/Dunkel, Transparenz", "light/dark, transparency"),
        DesignOption.Accent => tr("Start, Taskleiste, Titelleisten", "Start, taskbar, title bars"),
        DesignOption.Pointer => tr("Schema, Größe, Zeiger", "scheme, size, pointers"),
        DesignOption.Taskbar => tr("Ausrichtung, Schaltflächen, ausblenden …", "alignment, buttons, auto-hide …"),
        DesignOption.Start => tr("Layout, Zuletzt verwendet …", "layout, recently used …"),
        DesignOption.FolderOptions => tr("Dateiendungen, versteckte Dateien …", "file extensions, hidden files …"),
        DesignOption.Fonts => tr("selbst installierte", "self-installed"),
        DesignOption.Icons => tr("nur der Desktop des Benutzers", "only the user's desktop"),
        DesignOption.SharedIcons => tr("Benutzer, Öffentlich (Public) und Default", "user, public and default"),
        DesignOption.Pins => tr("Taskleiste, mit Reihenfolge", "taskbar, with their order"),
        _ => tr("ein Bild pro Bildschirm", "one picture per screen"),
    };

    /// <summary>Long: everything it covers - the tooltip of the line.</summary>
    public static string Tip(DesignOption o, Func<string, string, string> tr) => o switch
    {
        DesignOption.Wallpaper => tr("Das Hintergrundbild samt Darstellung (Füllen, Anpassen …) oder die Volltonfarbe.",
                                     "The wallpaper image with its layout (fill, fit …) or the solid color."),
        DesignOption.Colors => tr("Hell/Dunkel für Windows und für Apps, Transparenzeffekte, Akzentfarbe auf Start und Taskleiste anzeigen.",
                                  "Light/dark for Windows and for apps, transparency effects, show the accent color on Start and taskbar."),
        DesignOption.Accent => tr("Die Akzentfarbe für Start, Taskleiste und Titelleisten - oder \"automatisch aus dem Hintergrund\".",
                                  "The accent color for Start, taskbar and title bars - or \"automatic from the wallpaper\"."),
        DesignOption.Pointer => tr("Das Zeigerschema, die Zeigergröße und die einzelnen Zeiger. Zeiger aus einem eigenen Schema, die es auf dem neuen Rechner nicht gibt, bleiben dort Standard.",
                                   "The pointer scheme, the pointer size and the individual pointers. Pointers of a custom scheme that do not exist on the new computer stay at the default there."),
        DesignOption.Taskbar => tr("Ausrichtung, Suche, Aufgabenansicht, Copilot, Gruppieren, kleine Symbole, mehrere Bildschirme, Zähler und Blinken, \"Desktop anzeigen\" in der Ecke, Sekunden in der Uhr, \"Task beenden\", alle Symbole im Infobereich und automatisch ausblenden. Die angehefteten Programme gehören zu \"Desktop-Symbole + Taskleiste\".",
                                   "Alignment, search, task view, Copilot, grouping, small icons, multiple displays, badges and flashing, \"show desktop\" in the corner, seconds in the clock, \"end task\", all icons in the notification area and auto-hide. The pinned programs belong to \"Desktop icons + taskbar\"."),
        DesignOption.Start => tr("Layout (mehr Anheftungen oder mehr Empfehlungen), zuletzt hinzugefügte Apps, zuletzt geöffnete Dateien, Empfehlungen.",
                                 "Layout (more pins or more recommendations), recently added apps, recently opened files, recommendations."),
        DesignOption.FolderOptions => tr("Ordneroptionen des Explorers: Dateiendungen, versteckte und geschützte Systemdateien, \"Explorer öffnen mit\", Navigationsbereich, Kontrollkästchen, Schnellzugriff, Statusleiste, Vorschau, voller Pfad in der Titelleiste und weitere. Nicht die Ansicht einzelner Ordner.",
                                         "Explorer folder options: file extensions, hidden and protected system files, \"open Explorer to\", navigation pane, check boxes, Quick access, status bar, preview, full path in the title bar and more. Not the view of single folders."),
        DesignOption.Fonts => tr("Die Schriftarten, die jemand selbst installiert hat - nicht die von Windows und nicht die von Microsoft Office (die kommen mit Office wieder).",
                                 "The fonts someone installed themselves - not those of Windows and not those of Microsoft Office (they come back with Office)."),
        DesignOption.Icons => tr("Nur der Desktop des Benutzers: Merkt sich, welches Desktop-Symbol wo liegt (wie DesktopOK), samt Systemsymbolen wie \"Dieser PC\". "
                                 + "Die Symbole selbst sind Dateien im Benutzerprofil - wird es nicht mitgesichert, kommen die Verknüpfungen vom Desktop mit. "
                                 + "Ordner und Dateien auf dem Desktop nur mit dem Benutzerprofil.",
                                 "Only the user's desktop: remembers where each desktop icon is (like DesktopOK), including system icons such as \"This PC\". "
                                 + "The icons themselves are files in the user profile - if it is not backed up, the shortcuts from the desktop come along. "
                                 + "Folders and files on the desktop only with the user profile."),
        DesignOption.SharedIcons => tr("Alle Desktop-Symbole: die des Benutzers wie bei \"Desktop-Symbole\" und dazu die Verknüpfungen der gemeinsamen Desktops. Den öffentlichen Desktop \"Public\" (C:\\Users\\Public\\Desktop) zeigt Windows "
                                       + "jedem Benutzer, Installationsprogramme legen ihre Symbole meist dort ab. \"Default\" (C:\\Users\\Default\\Desktop) ist die Vorlage für neue Benutzerkonten. "
                                       + "Nur die Verknüpfungen, keine Ordner und Dateien. Beim Wiederherstellen kommen fehlende dazu, vorhandene bleiben unangetastet.",
                                       "All desktop icons: the user's ones as with \"Desktop icons\" and on top the shortcuts of the shared desktops. Windows shows the public desktop \"Public\" (C:\\Users\\Public\\Desktop) "
                                       + "to every user, installers mostly put their icons there. \"Default\" (C:\\Users\\Default\\Desktop) is the template for new user accounts. "
                                       + "Only the shortcuts, no folders and files. When restoring, missing ones are added, existing ones stay untouched."),
        DesignOption.Pins => tr("Die an die Taskleiste angehefteten Programme samt Reihenfolge. Programme, die auf dem neuen Rechner woanders liegen, werden angepasst. "
                                + "Beim Wiederherstellen startet der Explorer kurz neu.",
                                "The programs pinned to the taskbar, with their order. Programs that live somewhere else on the new computer are adjusted. "
                                + "When restoring, Explorer restarts briefly."),
        _ => tr("Ein Foto des Desktops, ein Bild pro Bildschirm - zum Nachschlagen, wie er aussah. Beim Wiederherstellen öffnet es sich, die Symbole dann von Hand anordnen.",
                "A picture of the desktop, one per screen - to look up how it looked. When restoring it opens; then arrange the icons by hand."),
    };

    /// <summary>The design part of the list when backing up: every option, with what belongs to it.</summary>
    public static List<Entry> ForBackup(Func<string, string, string> tr)
        => All.Select(o => new Entry(o, Label(o, tr), Contents(o, tr), true, Tip(o, tr))).ToList();

    /// <summary>The desktop part of the list - when restoring only what the backup holds.</summary>
    public static List<Entry> DesktopEntries(bool restore, bool hasIcons, bool hasShared, bool hasPins, bool hasScreenshot, Func<string, string, string> tr)
    {
        var missing = tr("nicht in der Sicherung", "not in the backup");
        Entry Line(DesignOption o, bool held, string inBackup)
            => new(o, Label(o, tr), !restore ? Contents(o, tr) : held ? inBackup : missing, !restore || held, Tip(o, tr));
        return new List<Entry>
        {
            Line(DesignOption.Icons, hasIcons, tr("Lage der Symbole", "icon positions")),
            // Restore: the icons along with it, as far as the backup holds them.
            Line(DesignOption.SharedIcons, hasShared, hasIcons ? tr("Lage der Symbole, Public, Default", "icon positions, Public, Default")
                                                               : tr("Public, Default", "Public, Default")),
            Line(DesignOption.Pins, hasPins, tr("Taskleiste", "taskbar")),
            Line(DesignOption.Screenshot, hasScreenshot, tr("Foto öffnen", "open the picture")),
        };
    }

    /// <summary>
    /// The list when restoring: every option, with what the backup holds -
    /// what it does not hold is not available.
    /// </summary>
    public static List<Entry> InBackup(string backup, Func<string, string, string> tr)
    {
        var design = DesignSettings.Load(backup);
        var legacyWallpaper = AppCatalog.HasWallpaper(backup);
        var missing = tr("nicht in der Sicherung", "not in the backup");
        var result = new List<Entry>();
        foreach (var o in All)
        {
            var held = Held(o, design, legacyWallpaper, tr);
            result.Add(new Entry(o, Label(o, tr), held ?? missing, held is not null, Tip(o, tr)));
        }
        return result;
    }

    /// <summary>What the backup holds of the option, short - null if nothing.</summary>
    internal static string? Held(DesignOption o, DesignBackup? design, bool legacyWallpaper, Func<string, string, string> tr)
    {
        switch (o)
        {
            case DesignOption.Wallpaper:
                if (design?.Wallpaper is { } h)
                {
                    // As the restore reads it: a solid color only with a readable color.
                    if (Wallpaper.IsSolidColor(h) && Wallpaper.ReadColor(h.Color) is { } c)
                        return tr($"Volltonfarbe #{c.R:X2}{c.G:X2}{c.B:X2}", $"solid color #{c.R:X2}{c.G:X2}{c.B:X2}");
                    var name = Path.GetFileName((h.ImagePath ?? h.Image ?? "").Replace('\\', '/'));
                    return name.Length > 0 ? tr($"Bild {name}", $"image {name}") : tr("Bild", "image");
                }
                return legacyWallpaper ? tr("Bild (ältere Sicherung)", "image (older backup)") : null;
            case DesignOption.Fonts:
                return design?.Fonts is { Count: > 0 } fonts
                    ? fonts.Count == 1 ? tr("1 Schriftart", "1 font") : tr($"{fonts.Count} Schriftarten", $"{fonts.Count} fonts")
                    : null;
            default:
                var group = GroupOf(o)!;
                var values = (design?.Values ?? new List<DesignEntry>()).Where(v => v.Group == group).ToList();
                var autoHide = o == DesignOption.Taskbar ? design?.TaskbarAutoHide : null;
                if (values.Count == 0 && autoHide is null) return null;
                var parts = new List<string>();
                // Without the option's name in front - it stands on the left already:
                // "Akzentfarbe #0063B1" -> "#0063B1".
                var label = Label(o, tr) + " ";
                var brief = string.Join(", ", DesignSettings.Summary(values, tr).Split(", ", StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => p.StartsWith(label, StringComparison.OrdinalIgnoreCase) ? p[label.Length..] : p));
                if (brief.Length > 0) parts.Add(brief);
                else if (values.Count > 0) parts.Add(values.Count == 1 ? tr("1 Wert", "1 value") : tr($"{values.Count} Werte", $"{values.Count} values"));
                if (autoHide == true) parts.Add(tr("automatisch ausblenden", "auto-hide"));
                return parts.Count > 0 ? string.Join(", ", parts) : tr("immer sichtbar", "always visible");
        }
    }

    /// <summary>Does the choice take the option? null: no choice made - everything.</summary>
    public static bool Takes(IReadOnlyCollection<DesignOption>? choice, DesignOption o)
        => choice is null || choice.Contains(o);

    /// <summary>Does the choice take any of the registry values?</summary>
    public static bool TakesValues(IReadOnlyCollection<DesignOption>? choice)
        => All.Any(o => GroupOf(o) is not null && Takes(choice, o));

    /// <summary>
    /// The values of the chosen options. A group no option knows (written by a
    /// newer version) only comes along without a choice - otherwise it would
    /// slip past what was chosen.
    /// </summary>
    public static List<DesignEntry> Keep(IEnumerable<DesignEntry> values, IReadOnlyCollection<DesignOption>? choice)
    {
        if (choice is null) return values.ToList();
        var groups = new HashSet<string>(choice.Select(GroupOf).OfType<string>());
        return values.Where(v => groups.Contains(v.Group)).ToList();
    }

    /// <summary>"Hintergrund, Farben, Taskleiste" - in the order of the list.</summary>
    public static string Names(IEnumerable<DesignOption> options, Func<string, string, string> tr)
        => string.Join(", ", options.Distinct().OrderBy(o => o).Select(o => Label(o, tr)));

    /// <summary>
    /// For the log at the start of the design action: which design options were
    /// chosen and which not - null if all of them (of what there is) were chosen.
    /// </summary>
    /// <param name="offered">What could be chosen - on restore only what the backup holds.</param>
    public static string? ChoiceLine(IReadOnlyCollection<DesignOption>? choice, IEnumerable<DesignOption> offered, bool restore,
                                     Func<string, string, string> tr)
    {
        if (choice is null) return null;
        var taken = choice.Where(IsDesign).ToList();
        var left = offered.Where(o => IsDesign(o) && !choice.Contains(o)).ToList();
        if (left.Count == 0) return null;
        return restore
            ? tr($"[INFO] Ausgewählt: {Names(taken, tr)}. Nicht wiederhergestellt: {Names(left, tr)}.",
                 $"[INFO] Selected: {Names(taken, tr)}. Not restored: {Names(left, tr)}.")
            : tr($"[INFO] Ausgewählt: {Names(taken, tr)}. Nicht gesichert: {Names(left, tr)}.",
                 $"[INFO] Selected: {Names(taken, tr)}. Not backed up: {Names(left, tr)}.");
    }
}
