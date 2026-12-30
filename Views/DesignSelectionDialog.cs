using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using WindowsDaSiTool.Services;

namespace WindowsDaSiTool.Views;

/// <summary>
/// Selection of what "Design &amp; Desktop" takes along - chosen like the
/// folders under C:\ (<see cref="FolderSelectionDialog"/>). The parts stand in
/// three groups (<see cref="DesignOptions.Groups"/>): "Desktop und Taskleiste",
/// "Theme" and "Einstellungen", each with a left and a right column. The box
/// in front of a group's heading ticks or unticks all of its parts; the arrow
/// before it folds the group away, as in CLInstall's "Anpassen" (the heading
/// still says how many of it are ticked). Under
/// each part: when backing up what belongs to it, when restoring what the
/// backup holds. What the backup does not hold is greyed out.
/// "Übernehmen" (Apply) only pre-selects the choice - the backup or restore
/// only runs with "Ausgewählte Aktionen starten" (Start selected actions) in
/// the main window.
/// Returns the chosen options, or null when cancelled.
/// </summary>
public static class DesignSelectionDialog
{
    /// <summary>
    /// Which groups are folded away (<see cref="DesignOptions.Group.Key"/>) -
    /// remembered while the program is open, for backup and restore alike.
    /// </summary>
    internal static readonly HashSet<string> Collapsed = new();

    /// <param name="preselected">What is ticked - the choice so far or the defaults; empty: all that are available.</param>
    public static async Task<List<DesignOption>?> Show(Window owner, IReadOnlyList<DesignOptions.Entry> entries, bool restore,
                                                         IReadOnlyCollection<DesignOption>? preselected = null)
    {
        // Desktop icons on their own or with Public and Default: only one of the two.
        var before = new HashSet<DesignOption>(DesignOptions.OneOfIcons(preselected ?? Array.Empty<DesignOption>()));
        var tcs = new TaskCompletionSource<List<DesignOption>?>();
        var byOption = entries.GroupBy(e => e.Option).ToDictionary(g => g.Key, g => g.First());

        var lines = new List<Line>();
        var heads = new List<(CheckBox Box, TextBlock Text, DesignOptions.Group Group)>();
        var folds = new List<(string Key, Action<bool> Set)>();
        var foldAll = MakeButton("");
        foldAll.Width = 130;
        var stack = new StackPanel { Spacing = 10 };

        bool AllFolded() => folds.All(f => Collapsed.Contains(f.Key));

        // The arrow in front of a group - the same as in CLInstall. It only folds
        // and unfolds; the choice is left to the box beside it.
        Control HeadRow(CheckBox head, DesignOptions.Group group, Control content)
        {
            var name = DesignOptions.GroupTitle(group, Loc.Tr);
            var arrow = new Avalonia.Controls.Shapes.Path
            {
                Data = Avalonia.Media.Geometry.Parse("M 0,0 L 4.5,4.5 L 9,0"),
                StrokeThickness = 1.6,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = Avalonia.RelativePoint.Center,
            };
            arrow.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, arrow.GetResourceObservable("TextBrush"));
            var fold = new Button
            {
                Content = arrow,
                Tag = group.Key,
                Width = 24,
                Height = 24,
                Padding = new Avalonia.Thickness(0),
                Margin = new Avalonia.Thickness(0, 0, 4, 0),
                Background = Avalonia.Media.Brushes.Transparent,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new Avalonia.CornerRadius(4),
            };

            void Set(bool folded)
            {
                if (folded) Collapsed.Add(group.Key); else Collapsed.Remove(group.Key);
                content.IsVisible = !folded;
                arrow.RenderTransform = folded ? new Avalonia.Media.RotateTransform(-90) : null;
                var tip = folded ? Loc.Tr($"{name} ausklappen", $"Expand {name}") : Loc.Tr($"{name} einklappen", $"Collapse {name}");
                ToolTip.SetTip(fold, tip);
                Avalonia.Automation.AutomationProperties.SetName(fold, tip);
                foldAll.Content = AllFolded() ? Loc.Tr("Alle ausklappen", "Expand all") : Loc.Tr("Alle einklappen", "Collapse all");
            }

            folds.Add((group.Key, Set));
            Set(Collapsed.Contains(group.Key));
            fold.Click += (_, _) => Set(!Collapsed.Contains(group.Key));

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(fold);
            row.Children.Add(head);
            return row;
        }
        foldAll.Click += (_, _) =>
        {
            var folded = !AllFolded();
            foreach (var (_, set) in folds) set(folded);
        };

        CheckBox Item(DesignOptions.Entry e)
        {
            var text = new StackPanel { Spacing = 1 };
            text.Children.Add(new TextBlock { Text = e.Label, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock
            {
                Text = e.Detail, Classes = { "dialogText" }, FontSize = 11, Opacity = 0.7,
                TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
            });
            var cb = new CheckBox
            {
                Content = text,
                IsChecked = e.Available && (before.Count == 0 || before.Contains(e.Option)),
                IsEnabled = e.Available,
                Classes = { "dialogItem" },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = new Avalonia.Thickness(0, 0, 8, 2),
                Tag = e,
            };
            ToolTip.SetTip(cb, e.Tip);
            ToolTip.SetShowOnDisabled(cb, true);
            lines.Add(new Line(cb, e));
            return cb;
        }

        foreach (var group in DesignOptions.Groups)
        {
            var headText = new TextBlock { Text = DesignOptions.GroupTitle(group, Loc.Tr), FontWeight = Avalonia.Media.FontWeight.SemiBold };
            var head = new CheckBox
            {
                Content = headText,
                Classes = { "dialogItem" },
                Tag = group,
            };
            ToolTip.SetTip(head, Loc.Tr("Alle Punkte dieser Gruppe an- oder abwählen", "Tick or untick all parts of this group"));
            heads.Add((head, headText, group));
            // Indented by the arrow (28) and the box (26), as in CLInstall.
            var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Margin = new Avalonia.Thickness(54, 2, 0, 0) };
            var left = new StackPanel { Spacing = 2 };
            var right = new StackPanel { Spacing = 2 };
            Grid.SetColumn(right, 1);
            foreach (var o in group.Left) if (byOption.TryGetValue(o, out var e)) left.Children.Add(Item(e));
            foreach (var o in group.Right) if (byOption.TryGetValue(o, out var e)) right.Children.Add(Item(e));
            columns.Children.Add(left);
            columns.Children.Add(right);
            var block = new StackPanel();
            block.Children.Add(HeadRow(head, group, columns));
            block.Children.Add(columns);
            stack.Children.Add(block);
        }

        var list = new Border
        {
            Classes = { "dialogList" },
            Child = new ScrollViewer
            {
                Content = stack,
                Padding = new Avalonia.Thickness(8),
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
            }
        };

        var sum = new TextBlock { Classes = { "dialogText" }, FontSize = 11, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center, Margin = new Avalonia.Thickness(10, 0, 0, 0) };
        var btnAll = MakeButton(Loc.Tr("Alle", "All"));
        var btnNone = MakeButton(Loc.Tr("Keine", "None"));
        var btnCancel = MakeButton(Loc.Tr("Abbrechen", "Cancel"), "cancel");
        var btnOk = MakeButton(Loc.Tr("Übernehmen", "Apply"), "yes");
        btnOk.Width = 130;
        btnCancel.Width = 100;

        // How many can be ticked at most: of a pair that excludes each other only one counts.
        static int Offered(IEnumerable<Line> some)
        {
            var available = some.Where(z => z.E.Available).ToList();
            return available.Count(z => !(DesignOptions.ExclusiveWith(z.E.Option) is { } other && z.E.Option < other
                                          && available.Any(y => y.E.Option == other)));
        }

        // A group's box: ticked if all of it is, empty if none, in between otherwise.
        var full = new Dictionary<DesignOptions.Group, bool>();
        void Refresh()
        {
            foreach (var (box, headText, group) in heads)
            {
                var mine = lines.Where(z => group.Options.Contains(z.E.Option)).ToList();
                var ticked = mine.Count(z => z.Cb.IsChecked == true);
                var offered = Offered(mine);
                full[group] = offered > 0 && ticked >= offered;
                box.IsEnabled = offered > 0;
                box.IsChecked = full[group] ? true : ticked == 0 ? false : null;
                // What is ticked shows at the heading - also while the group is folded away.
                var name = DesignOptions.GroupTitle(group, Loc.Tr);
                headText.Text = offered == 0 ? name
                    : full[group] ? $"{name} ({offered})"
                    : Loc.Tr($"{name} ({ticked} von {offered})", $"{name} ({ticked} of {offered})");
            }
            var chosen = lines.Count(z => z.Cb.IsChecked == true);
            btnOk.IsEnabled = chosen > 0;
            sum.Text = chosen == 0 ? Loc.Tr("Nichts gewählt", "Nothing selected")
                : Loc.Tr($"{chosen} von {Offered(lines)} gewählt", $"{chosen} of {Offered(lines)} selected");
        }

        foreach (var z in lines)
        {
            var line = z;
            line.Cb.IsCheckedChanged += (_, _) =>
            {
                // Ticked: the other one of an exclusive pair goes out.
                if (line.Cb.IsChecked == true && DesignOptions.ExclusiveWith(line.E.Option) is { } other)
                    foreach (var y in lines.Where(y => y.E.Option == other)) y.Cb.IsChecked = false;
                Refresh();
            };
        }
        // The box of a group: all of it on - or, if it was complete, all of it off. In the
        // order of the columns - of the two desktop icon parts the one of all of them stays.
        foreach (var (box, _, group) in heads)
        {
            var g = group;
            box.Click += (_, _) =>
            {
                var on = !full[g];
                foreach (var z in lines.Where(z => z.E.Available && g.Options.Contains(z.E.Option))) z.Cb.IsChecked = on;
                Refresh();
            };
        }
        btnAll.Click += (_, _) => { foreach (var z in lines.Where(z => z.E.Available)) z.Cb.IsChecked = true; };
        btnNone.Click += (_, _) => { foreach (var z in lines) z.Cb.IsChecked = false; };

        var dialog = new Window
        {
            Title = restore ? Loc.Tr("Design & Desktop wiederherstellen", "Restore design & desktop")
                            : Loc.Tr("Design & Desktop sichern", "Back up design & desktop"),
            Width = 620,
            Height = 620,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Classes = { "dialog" }
        };

        btnCancel.Click += (_, _) => { tcs.TrySetResult(null); dialog.Close(); };
        btnOk.Click += (_, _) =>
        {
            tcs.TrySetResult(lines.Where(z => z.E.Available && z.Cb.IsChecked == true).Select(z => z.E.Option).ToList());
            dialog.Close();
        };

        var leftSide = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        leftSide.Children.Add(btnAll);
        leftSide.Children.Add(btnNone);
        leftSide.Children.Add(sum);
        var rightSide = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, HorizontalAlignment = HorizontalAlignment.Right };
        rightSide.Children.Add(btnCancel);
        rightSide.Children.Add(btnOk);
        var bottom = new Grid { Margin = new Avalonia.Thickness(0, 15, 0, 0), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(rightSide, 1);
        bottom.Children.Add(leftSide);
        bottom.Children.Add(rightSide);

        var title = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Avalonia.Thickness(0, 0, 0, 5) };
        title.Children.Add(new TextBlock { Text = dialog.Title, Classes = { "dialogTitle" }, VerticalAlignment = VerticalAlignment.Center,
                                           TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
        Grid.SetColumn(foldAll, 1);
        title.Children.Add(foldAll);
        var text = new TextBlock
        {
            Text = restore
                ? Loc.Tr("Wähle, was wiederhergestellt werden soll. Unter jedem Punkt steht, was die Sicherung enthält; was sie nicht enthält, lässt sich nicht wählen. "
                         + "Der Haken an einer Gruppe wählt alle ihre Punkte an oder ab, der Pfeil davor klappt sie zu. \"Übernehmen\" merkt die Auswahl vor; los geht es mit \"Ausgewählte Aktionen starten\".",
                         "Select what to restore. Under each part is what the backup holds; what it does not hold cannot be selected. "
                         + "The box of a group ticks or unticks all its parts, the arrow before it folds it away. \"Apply\" selects it; it starts with \"Start selected actions\".")
                : Loc.Tr("Wähle, was gesichert werden soll. Was nicht gewählt ist, kommt auch nicht in die Sicherung. "
                         + "Der Haken an einer Gruppe wählt alle ihre Punkte an oder ab, der Pfeil davor klappt sie zu. \"Übernehmen\" merkt die Auswahl vor; gesichert wird mit \"Ausgewählte Aktionen starten\".",
                         "Select what to back up. What is not selected does not go into the backup either. "
                         + "The box of a group ticks or unticks all its parts, the arrow before it folds it away. \"Apply\" selects it; it is backed up with \"Start selected actions\"."),
            Classes = { "dialogText" }, FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Avalonia.Thickness(0, 0, 0, 10)
        };

        var root = new Grid { Margin = new Avalonia.Thickness(15), RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };
        Grid.SetRow(text, 1);
        Grid.SetRow(list, 2);
        Grid.SetRow(bottom, 3);
        root.Children.Add(title);
        root.Children.Add(text);
        root.Children.Add(list);
        root.Children.Add(bottom);

        dialog.Content = root;
        dialog.Closed += (_, _) => tcs.TrySetResult(null);
        Refresh();

        await dialog.ShowDialog(owner);
        return await tcs.Task;
    }

    /// <summary>One part in the list: its box and what it stands for.</summary>
    private sealed record Line(CheckBox Cb, DesignOptions.Entry E);

    /// <param name="kind">"yes", "cancel" or nothing (neutral) - see Button.dialog in App.axaml.</param>
    private static Button MakeButton(string content, string? kind = null)
    {
        var b = new Button { Content = content, Width = 70, Height = 30, CornerRadius = new Avalonia.CornerRadius(4), Classes = { "dialog" } };
        if (kind is not null) b.Classes.Add(kind);
        return b;
    }
}
