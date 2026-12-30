using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using WindowsDaSiTool.Services;

namespace WindowsDaSiTool.Views;

/// <summary>
/// "Anpassen …" at "Windows Benutzerprofil": every folder directly in the
/// profile (<see cref="ProfileFolders"/>) with a box, ticked from the start -
/// laid out like the folders under C:\ (<see cref="FolderSelectionDialog"/>),
/// with each folder's size as soon as it is calculated. On restore the folders
/// of the backup.
/// "Übernehmen" (Apply) only pre-selects the choice - the backup or restore
/// only runs with "Ausgewählte Aktionen starten" (Start selected actions).
/// Returns the names of the UNTICKED folders, or null when cancelled.
/// </summary>
public static class ProfileFolderDialog
{
    /// <param name="leftOut">The folders unticked so far (names).</param>
    public static async Task<HashSet<string>?> Show(Window owner, IReadOnlyList<ProfileFolders.Entry> entries, bool restore,
                                                    IReadOnlyCollection<string> leftOut)
    {
        var before = new HashSet<string>(leftOut, StringComparer.OrdinalIgnoreCase);
        var tcs = new TaskCompletionSource<HashSet<string>?>();
        var stop = new CancellationTokenSource();

        var lines = new List<Row>();
        var stack = new StackPanel { Spacing = 3 };
        foreach (var e in entries)
        {
            var size = new TextBlock { Text = "…", Classes = { "dialogText" }, FontSize = 11, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Avalonia.Thickness(12, 0, 0, 0) };
            var display = ProfileFolders.Display(e.Name);
            var name = new TextBlock
            {
                Text = display == e.Name ? e.Name : $"{display}  ({e.Name})",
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
                IsChecked = !before.Contains(e.Name),
                Classes = { "dialogItem" },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Tag = e,
            };
            ToolTip.SetTip(cb, e.Path);
            lines.Add(new Row(cb, e, size));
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
            var chosen = lines.Where(z => z.Cb.IsChecked == true).ToList();
            btnOk.IsEnabled = chosen.Count > 0;
            var known = chosen.Where(z => z.Bytes >= 0).Sum(z => z.Bytes);
            var more = chosen.Any(z => z.Bytes < 0) ? " …" : "";
            sum.Text = chosen.Count == 0 ? Loc.Tr("Nichts gewählt", "Nothing selected")
                : chosen.Count == lines.Count
                    ? Loc.Tr($"Alle {lines.Count}, ca. {SystemHelpers.FormatBytes(known)}{more}", $"All {lines.Count}, ~{SystemHelpers.FormatBytes(known)}{more}")
                    : Loc.Tr($"{chosen.Count} von {lines.Count}, ca. {SystemHelpers.FormatBytes(known)}{more}",
                             $"{chosen.Count} of {lines.Count}, ~{SystemHelpers.FormatBytes(known)}{more}");
        }

        // Sizes in the background, each folder once.
        foreach (var z in lines)
        {
            var line = z;
            _ = Task.Run(() => DriveFolders.SizeOf(line.E.Path, stop.Token)).ContinueWith(t =>
            {
                if (stop.IsCancellationRequested) return;
                Dispatcher.UIThread.Post(() =>
                {
                    line.Bytes = Math.Max(0, t.Result);
                    line.Label.Text = t.Result < 0 ? "?" : SystemHelpers.FormatBytes(t.Result);
                    Summarize();
                });
            }, TaskScheduler.Default);
        }

        foreach (var z in lines) z.Cb.IsCheckedChanged += (_, _) => Summarize();
        btnAll.Click += (_, _) => { foreach (var z in lines) z.Cb.IsChecked = true; };
        btnNone.Click += (_, _) => { foreach (var z in lines) z.Cb.IsChecked = false; };

        var dialog = new Window
        {
            Title = restore ? Loc.Tr("Benutzerprofil wiederherstellen: Ordner", "Restore user profile: folders")
                            : Loc.Tr("Benutzerprofil sichern: Ordner", "Back up user profile: folders"),
            Width = 560,
            Height = 600,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Classes = { "dialog" }
        };

        btnCancel.Click += (_, _) => { tcs.TrySetResult(null); dialog.Close(); };
        btnOk.Click += (_, _) =>
        {
            tcs.TrySetResult(lines.Where(z => z.Cb.IsChecked != true).Select(z => z.E.Name).ToHashSet(StringComparer.OrdinalIgnoreCase));
            dialog.Close();
        };
        dialog.KeyDown += (_, e) => { if (e.Key == Key.Escape) { tcs.TrySetResult(null); dialog.Close(); } };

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
                ? Loc.Tr("Wähle, welche Ordner aus der Sicherung zurückgeschrieben werden. Was abgewählt ist, bleibt auf dem PC, wie es ist. "
                         + "AppData und die Cloud-Ordner haben eigene Haken; Dateien direkt im Profilordner kommen immer mit. "
                         + "\"Übernehmen\" merkt die Auswahl vor; los geht es mit \"Ausgewählte Aktionen starten\".",
                         "Select which folders from the backup are written back. What is unticked stays on the PC as it is. "
                         + "AppData and the cloud folders have boxes of their own; files directly in the profile folder always come along. "
                         + "\"Apply\" selects them; it starts with \"Start selected actions\".")
                : Loc.Tr("Wähle, welche Ordner des Benutzerprofils gesichert werden. Was abgewählt ist, kommt nicht in die Sicherung. "
                         + "AppData und die Cloud-Ordner haben eigene Haken; Dateien direkt im Profilordner kommen immer mit. "
                         + "\"Übernehmen\" merkt die Auswahl vor; gesichert wird mit \"Ausgewählte Aktionen starten\".",
                         "Select which folders of the user profile are backed up. What is unticked does not go into the backup. "
                         + "AppData and the cloud folders have boxes of their own; files directly in the profile folder always come along. "
                         + "\"Apply\" selects them; they are backed up with \"Start selected actions\"."),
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
        dialog.Closed += (_, _) => { stop.Cancel(); tcs.TrySetResult(null); };
        Summarize();

        await dialog.ShowDialog(owner);
        return await tcs.Task;
    }

    private sealed class Row(CheckBox cb, ProfileFolders.Entry e, TextBlock label)
    {
        public CheckBox Cb { get; } = cb;
        public ProfileFolders.Entry E { get; } = e;
        public TextBlock Label { get; } = label;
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
