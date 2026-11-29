using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using WindowsDaSiTool.Services;

namespace WindowsDaSiTool.Views;

/// <summary>
/// Selection of the folders under C:\ - laid out like the winget selection.
/// At the top the box "Windows-Standardordner ausblenden" (hide Windows
/// default folders, checked from the start): Windows, Program Files, Users
/// &amp; co. only show up once it is unchecked. Next to each folder its size
/// appears as soon as it is calculated.
/// "Übernehmen" (Apply) only pre-selects the choice - the backup only runs
/// with "Ausgewählte Aktionen starten" (Start selected actions) in the main
/// window.
/// Returns the chosen folders, or null when cancelled.
/// </summary>
public static class FolderSelectionDialog
{
    /// <param name="preselected">The folders already pre-selected (names) - empty: the default.</param>
    public static async Task<List<DriveFolders.Entry>?> Show(Window owner, IReadOnlyList<DriveFolders.Entry> entries, bool restore,
                                                                  IReadOnlyCollection<string>? preselected = null)
    {
        var before = new HashSet<string>(preselected ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var tcs = new TaskCompletionSource<List<DriveFolders.Entry>?>();
        var stop = new CancellationTokenSource();
        var driveRoot = DriveFolders.Root;

        var lines = new List<Row>();
        var stack = new StackPanel { Spacing = 3 };
        foreach (var e in entries)
        {
            var size = new TextBlock { Text = "", Classes = { "dialogText" }, FontSize = 11, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Avalonia.Thickness(12, 0, 0, 0) };
            var name = new TextBlock
            {
                Text = e.Windows ? e.Name + Loc.Tr("  (Windows)", "  (Windows)") : e.Name,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
            };
            var content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            Grid.SetColumn(size, 1);
            content.Children.Add(name);
            content.Children.Add(size);
            var cb = new CheckBox
            {
                Content = content,
                // Already pre-selected: checked again. Otherwise on restore everything
                // backed up is pre-selected, on backup nothing: the user decides what goes
                // along.
                IsChecked = before.Count > 0 ? before.Contains(e.Name) : restore && !e.Windows,
                Classes = { "dialogItem" },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Tag = e,
            };
            ToolTip.SetTip(cb, restore ? $"{driveRoot}{e.Name}" : e.Path);
            lines.Add(new Row(cb, e, size));
            stack.Children.Add(cb);
        }
        var empty = new TextBlock
        {
            Text = Loc.Tr($"Unter {driveRoot} gibt es außer den Windows-Ordnern keine Ordner.", $"Apart from the Windows folders there are no folders under {driveRoot}."),
            Classes = { "dialogText" }, FontSize = 12, Opacity = 0.7, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        };
        stack.Children.Add(empty);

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

        var hideBox = new CheckBox
        {
            Content = Loc.Tr("Windows-Standardordner ausblenden (Windows, Programme, Benutzer …)",
                             "Hide the standard Windows folders (Windows, Program Files, Users …)"),
            // If a Windows folder is already pre-selected, it stays visible.
            IsChecked = !entries.Any(e => e.Windows && before.Contains(e.Name)),
            Classes = { "dialogItem" },
            Margin = new Avalonia.Thickness(0, 0, 0, 8),
        };
        ToolTip.SetTip(hideBox, string.Join(", ", DriveFolders.WindowsFolders.OrderBy(n => n)) + Loc.Tr(" und alles mit $ am Anfang", " and everything starting with $"));

        var sum = new TextBlock { Classes = { "dialogText" }, FontSize = 11, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center, Margin = new Avalonia.Thickness(10, 0, 0, 0) };

        var btnAll = MakeButton(Loc.Tr("Alle", "All"));
        var btnNone = MakeButton(Loc.Tr("Keine", "None"));
        var btnCancel = MakeButton(Loc.Tr("Abbrechen", "Cancel"), "cancel");
        var btnOk = MakeButton(Loc.Tr("Übernehmen", "Apply"), "yes");
        btnOk.Width = 130;
        btnCancel.Width = 100;

        IEnumerable<Row> Visible() => lines.Where(z => z.Cb.IsVisible);

        void Summarize()
        {
            var chosen = lines.Where(z => z.Cb.IsChecked == true).ToList();
            btnOk.IsEnabled = chosen.Count > 0;
            var known = chosen.Where(z => z.Bytes >= 0).Sum(z => z.Bytes);
            sum.Text = chosen.Count == 0 ? Loc.Tr("Nichts gewählt", "Nothing selected")
                : Loc.Tr($"{chosen.Count} gewählt, ca. {SystemHelpers.FormatBytes(known)}{(chosen.Any(z => z.Bytes < 0) ? " …" : "")}",
                         $"{chosen.Count} selected, ~{SystemHelpers.FormatBytes(known)}{(chosen.Any(z => z.Bytes < 0) ? " …" : "")}");
        }

        // Sizes in the background - only for the visible folders, each once.
        void FetchSizes()
        {
            foreach (var z in Visible().Where(z => !z.SizeStarted))
            {
                z.SizeStarted = true;
                z.Label.Text = "…";
                var line = z;
                _ = Task.Run(() => DriveFolders.SizeOf(line.E.Path, stop.Token)).ContinueWith(t =>
                {
                    if (stop.IsCancellationRequested || t.Result < 0) return;
                    Dispatcher.UIThread.Post(() =>
                    {
                        line.Bytes = t.Result;
                        line.Label.Text = SystemHelpers.FormatBytes(t.Result);
                        Summarize();
                    });
                }, TaskScheduler.Default);
            }
        }

        void Filter()
        {
            bool hidden = hideBox.IsChecked == true;
            foreach (var z in lines)
            {
                z.Cb.IsVisible = !(hidden && z.E.Windows);
                // Hidden entries must not run along unnoticed.
                if (!z.Cb.IsVisible) z.Cb.IsChecked = false;
            }
            empty.IsVisible = !Visible().Any();
            FetchSizes();
            Summarize();
        }

        foreach (var z in lines) z.Cb.IsCheckedChanged += (_, _) => Summarize();
        hideBox.IsCheckedChanged += (_, _) => Filter();
        btnAll.Click += (_, _) => { foreach (var z in Visible()) z.Cb.IsChecked = true; };
        btnNone.Click += (_, _) => { foreach (var z in lines) z.Cb.IsChecked = false; };

        var dialog = new Window
        {
            Title = restore ? Loc.Tr($"Ordner nach {driveRoot} wiederherstellen", $"Restore folders to {driveRoot}")
                                     : Loc.Tr($"Ordner unter {driveRoot} sichern", $"Back up folders under {driveRoot}"),
            Width = 560,
            Height = 600,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Classes = { "dialog" }
        };

        btnCancel.Click += (_, _) => { tcs.TrySetResult(null); dialog.Close(); };
        btnOk.Click += (_, _) =>
        {
            tcs.TrySetResult(lines.Where(z => z.Cb.IsVisible && z.Cb.IsChecked == true).Select(z => z.E).ToList());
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
                ? Loc.Tr($"Wähle die Ordner, die nach {driveRoot} zurückgeschrieben werden sollen. Gibt es einen schon, wird er ergänzt - neuere Dateien dort bleiben. "
                         + "\"Übernehmen\" merkt sie vor; los geht es mit \"Ausgewählte Aktionen starten\".",
                         $"Select the folders to write back to {driveRoot}. If one already exists, it is added to - newer files there are kept. "
                         + "\"Apply\" selects them; it starts with \"Start selected actions\".")
                : Loc.Tr($"Wähle die Ordner unter {driveRoot}, die gesichert werden sollen. \"Übernehmen\" merkt sie vor; gesichert wird mit \"Ausgewählte Aktionen starten\".",
                         $"Select the folders under {driveRoot} to back up. \"Apply\" selects them; they are backed up with \"Start selected actions\"."),
            Classes = { "dialogText" }, FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Avalonia.Thickness(0, 0, 0, 10)
        };

        var root = new Grid { Margin = new Avalonia.Thickness(15), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto") };
        Grid.SetRow(text, 1);
        Grid.SetRow(hideBox, 2);
        Grid.SetRow(list, 3);
        Grid.SetRow(bottom, 4);
        root.Children.Add(title);
        root.Children.Add(text);
        root.Children.Add(hideBox);
        root.Children.Add(list);
        root.Children.Add(bottom);

        dialog.Content = root;
        dialog.Closed += (_, _) => { stop.Cancel(); tcs.TrySetResult(null); };
        Filter();

        await dialog.ShowDialog(owner);
        return await tcs.Task;
    }

    private sealed class Row(CheckBox cb, DriveFolders.Entry e, TextBlock label)
    {
        public CheckBox Cb { get; } = cb;
        public DriveFolders.Entry E { get; } = e;
        public TextBlock Label { get; } = label;
        public bool SizeStarted { get; set; }
        /// <summary>-1 as long as the size is not known yet.</summary>
        public long Bytes { get; set; } = -1;
    }

    /// <param name="kind">"yes", "cancel" or nothing (neutral) - see Button.dialog in App.axaml.</param>
    private static Button MakeButton(string content, string? kind = null)
    {
        var b = new Button { Content = content, Width = 70, Height = 30, CornerRadius = new Avalonia.CornerRadius(4), Classes = { "dialog" } };
        if (kind is not null) b.Classes.Add(kind);
        return b;
    }
}
