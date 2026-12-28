using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using WindowsDaSiTool.Services;

namespace WindowsDaSiTool.Views;

/// <summary>
/// Shows after an update what is new. See <see cref="WhatsNew"/>.
/// Taken over from the COMPULAN Skript-Launcher.
/// </summary>
public static class WhatsNewDialog
{
    public static async Task Show(Window owner, string current, string? previous,
                                  IReadOnlyList<VersionNotes> versions)
    {
        var content = new StackPanel { Spacing = 6, Margin = new Thickness(14, 10) };
        foreach (var notes in versions)
        {
            // With only one version its number is in the heading already.
            if (versions.Count > 1)
                content.Children.Add(new TextBlock
                {
                    Text = $"Version {notes.Version}  ({Date(notes.Date)})",
                    FontSize = 14,
                    FontWeight = FontWeight.Bold,
                    Foreground = ThemeBrush("TextBrush", "#CDD6F4"),
                    Margin = new Thickness(0, content.Children.Count == 0 ? 0 : 14, 0, 0)
                });
            foreach (var line in notes.Lines) content.Children.Add(Line(line));
        }

        var dialog = new Window
        {
            Title = Loc.Tr($"Neu in Version {current}", $"What's new in version {current}"),
            Width = 620,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = ThemeBrush("BaseBrush", "#1E1E2E")
        };

        var ok = new Button
        {
            Content = "OK",
            Width = 110,
            Height = 32,
            Margin = new Thickness(0, 14, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = ThemeBrush("BlueBrush", "#89B4FA"),
            Foreground = ThemeBrush("CrustBrush", "#11111B"),
            CornerRadius = new CornerRadius(5)
        };
        ok.Click += (_, _) => dialog.Close();
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Escape) dialog.Close();
        };

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Children =
            {
                new TextBlock
                {
                    Text = Loc.Tr("Windows DaSi Tool wurde aktualisiert", "Windows DaSi Tool has been updated"),
                    FontSize = 18,
                    FontWeight = FontWeight.Bold,
                    Foreground = ThemeBrush("TextBrush", "#CDD6F4")
                },
                new TextBlock
                {
                    Text = string.IsNullOrEmpty(previous)
                        ? Loc.Tr($"Das ist neu in Version {current}:", $"This is new in version {current}:")
                        : Loc.Tr($"Von {previous} auf {current}. Das ist neu:", $"From {previous} to {current}. This is new:"),
                    FontSize = 12,
                    Foreground = ThemeBrush("SubtextBrush", "#A6ADC8"),
                    Margin = new Thickness(0, 2, 0, 12)
                },
                new Border
                {
                    Background = ThemeBrush("CrustBrush", "#11111B"),
                    BorderBrush = ThemeBrush("Surface1Brush", "#45475A"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Child = new ScrollViewer { MaxHeight = 380, Content = content }
                },
                ok
            }
        };

        dialog.Opened += (_, _) => ok.Focus();
        await dialog.ShowDialog(owner);
    }

    private static Control Line(NotesLine line)
    {
        var text = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = line.IsHeading ? ThemeBrush("BlueBrush", "#89B4FA") : ThemeBrush("TextBrush", "#CDD6F4")
        };
        text.Inlines!.AddRange(line.Runs.Select(s =>
        {
            var run = new Run(s.Text);
            if (s.Bold) run.FontWeight = FontWeight.Bold;
            if (s.Italic) run.FontStyle = FontStyle.Italic;
            if (s.Code) run.FontFamily = new FontFamily("Consolas,Cascadia Mono,monospace");
            return run;
        }));

        if (line.IsHeading)
        {
            text.FontSize = 13;
            text.Margin = new Thickness(0, 6, 0, 0);
            return text;
        }

        var bullet = new TextBlock
        {
            Text = line.Indented ? "–" : "•",
            FontSize = 12,
            Foreground = ThemeBrush("SubtextBrush", "#A6ADC8"),
            Width = 14
        };
        Grid.SetColumn(text, 1);
        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            Margin = new Thickness(line.Indented ? 16 : 0, 0, 0, 0),
            Children = { bullet, text }
        };
    }

    /// <summary>A colour from App.axaml - follows light and dark -, otherwise the given one.</summary>
    private static IBrush ThemeBrush(string key, string fallback)
    {
        var app = Application.Current;
        if (app is not null && app.TryGetResource(key, app.ActualThemeVariant, out var value) && value is IBrush brush)
            return brush;
        return new SolidColorBrush(Color.Parse(fallback));
    }

    /// <summary>"2026-12-28" as "28.12.2026" - or as it stands.</summary>
    private static string Date(string raw)
        => DateTime.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day.ToString(Loc.Tr("dd.MM.yyyy", "yyyy-MM-dd"), CultureInfo.InvariantCulture)
            : raw;
}
