using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using WindowsDaSiTool.Services;

namespace WindowsDaSiTool.Views;

/// <summary>
/// Selection of what "Design &amp; Desktop" takes along - laid out like the
/// selection of the folders under C:\ (<see cref="FolderSelectionDialog"/>):
/// every part on its own line - wallpaper, colors ... fonts, desktop icons,
/// pinned programs, desktop picture. Next to each part: when backing up what
/// belongs to it, when restoring what the backup holds. What the backup does
/// not hold cannot be ticked.
/// "Übernehmen" (Apply) only pre-selects the choice - the backup or restore
/// only runs with "Ausgewählte Aktionen starten" (Start selected actions) in
/// the main window.
/// Returns the chosen options, or null when cancelled.
/// </summary>
public static class DesignSelectionDialog
{
    /// <param name="preselected">What is ticked - the choice so far or the defaults; empty: all that are available.</param>
    public static async Task<List<DesignOption>?> Show(Window owner, IReadOnlyList<DesignOptions.Entry> entries, bool restore,
                                                         IReadOnlyCollection<DesignOption>? preselected = null)
    {
        // Desktop icons on their own or with Public and Default: only one of the two.
        var before = new HashSet<DesignOption>(DesignOptions.OneOfIcons(preselected ?? Array.Empty<DesignOption>()));
        var tcs = new TaskCompletionSource<List<DesignOption>?>();

        var lines = new List<(CheckBox Cb, DesignOptions.Entry E)>();
        var stack = new StackPanel { Spacing = 3 };
        foreach (var e in entries)
        {
            var detail = new TextBlock
            {
                Text = e.Detail, Classes = { "dialogText" }, FontSize = 11, Opacity = 0.7,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Avalonia.Thickness(12, 0, 0, 0),
                TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis, MaxWidth = 300,
            };
            var name = new TextBlock { Text = e.Label, VerticalAlignment = VerticalAlignment.Center };
            var content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            Grid.SetColumn(detail, 1);
            detail.HorizontalAlignment = HorizontalAlignment.Right;
            content.Children.Add(name);
            content.Children.Add(detail);
            var cb = new CheckBox
            {
                Content = content,
                IsChecked = e.Available && (before.Count == 0 || before.Contains(e.Option)),
                IsEnabled = e.Available,
                Classes = { "dialogItem" },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Tag = e,
            };
            ToolTip.SetTip(cb, e.Tip);
            ToolTip.SetShowOnDisabled(cb, true);
            lines.Add((cb, e));
            stack.Children.Add(cb);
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

        void Summarize()
        {
            var chosen = lines.Count(z => z.Cb.IsChecked == true);
            // Of a pair that excludes each other only one counts.
            var offered = lines.Count(z => z.E.Available
                                           && !(DesignOptions.ExclusiveWith(z.E.Option) is { } other && z.E.Option < other
                                                && lines.Any(y => y.E.Option == other && y.E.Available)));
            btnOk.IsEnabled = chosen > 0;
            sum.Text = chosen == 0 ? Loc.Tr("Nichts gewählt", "Nothing selected")
                : Loc.Tr($"{chosen} von {offered} gewählt", $"{chosen} of {offered} selected");
        }

        foreach (var z in lines)
        {
            var line = z;
            line.Cb.IsCheckedChanged += (_, _) =>
            {
                // Ticked: the other one of an exclusive pair goes out.
                if (line.Cb.IsChecked == true && DesignOptions.ExclusiveWith(line.E.Option) is { } other)
                    foreach (var y in lines.Where(y => y.E.Option == other)) y.Cb.IsChecked = false;
                Summarize();
            };
        }
        // In the order of the list - of the desktop icons the one with Public and Default stays.
        btnAll.Click += (_, _) => { foreach (var z in lines.Where(z => z.E.Available)) z.Cb.IsChecked = true; };
        btnNone.Click += (_, _) => { foreach (var z in lines) z.Cb.IsChecked = false; };

        var dialog = new Window
        {
            Title = restore ? Loc.Tr("Design & Desktop wiederherstellen", "Restore design & desktop")
                            : Loc.Tr("Design & Desktop sichern", "Back up design & desktop"),
            Width = 560,
            Height = 600,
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

        var title = new TextBlock { Text = dialog.Title, Classes = { "dialogTitle" }, Margin = new Avalonia.Thickness(0, 0, 0, 5) };
        var text = new TextBlock
        {
            Text = restore
                ? Loc.Tr("Wähle, was wiederhergestellt werden soll. Rechts steht, was die Sicherung enthält; was sie nicht enthält, lässt sich nicht wählen. "
                         + "\"Übernehmen\" merkt die Auswahl vor; los geht es mit \"Ausgewählte Aktionen starten\".",
                         "Select what to restore. On the right is what the backup holds; what it does not hold cannot be selected. "
                         + "\"Apply\" selects it; it starts with \"Start selected actions\".")
                : Loc.Tr("Wähle, was gesichert werden soll. Was nicht gewählt ist, kommt auch nicht in die Sicherung. "
                         + "\"Übernehmen\" merkt die Auswahl vor; gesichert wird mit \"Ausgewählte Aktionen starten\".",
                         "Select what to back up. What is not selected does not go into the backup either. "
                         + "\"Apply\" selects it; it is backed up with \"Start selected actions\"."),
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
        Summarize();

        await dialog.ShowDialog(owner);
        return await tcs.Task;
    }

    /// <param name="kind">"yes", "cancel" or nothing (neutral) - see Button.dialog in App.axaml.</param>
    private static Button MakeButton(string content, string? kind = null)
    {
        var b = new Button { Content = content, Width = 70, Height = 30, CornerRadius = new Avalonia.CornerRadius(4), Classes = { "dialog" } };
        if (kind is not null) b.Classes.Add(kind);
        return b;
    }
}
