using System;
using System.Collections;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Logging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using WindowsDaSiTool.Services;

namespace WindowsDaSiTool.Views;

/// <summary>
/// The UI in the debug log: every click, every selection, every input, every
/// window that opens and closes, special keys and what Avalonia itself warns
/// about (a binding that leads nowhere).
///
/// ONCE FOR ALL WINDOWS. Instead of a handler on every button, this class
/// registers with Avalonia for all buttons, lists, fields and windows (class
/// handlers) - also for the dialogs that only come into being later (folder
/// selection, winget list, design options).
///
/// What is typed into a hidden field stands there with its length only. Of
/// the keys only Enter, Escape, Delete, F1 to F12 and what is pressed with
/// Ctrl or Alt - no letters.
/// </summary>
public static class DebugUi
{
    private static bool _enabled;

    /// <summary>Without the debug log nothing happens. Called more than once, the first call counts.</summary>
    public static void Enable()
    {
        if (!DebugLog.Active || _enabled) return;
        _enabled = true;

        Button.ClickEvent.AddClassHandler<Button>((button, e) =>
        {
            if (ReferenceEquals(e.Source, button)) DebugLog.Write("Klick", Click(button));
        }, handledEventsToo: true);

        SelectingItemsControl.SelectionChangedEvent.AddClassHandler<SelectingItemsControl>((list, e) =>
        {
            if (ReferenceEquals(e.Source, list) && Selection(list, e.AddedItems, e.RemovedItems) is { } text)
                DebugLog.Write("Auswahl", text);
        }, handledEventsToo: true);

        InputElement.LostFocusEvent.AddClassHandler<TextBox>((field, _) =>
        {
            if (Input(field) is { } text) DebugLog.Write("Eingabe", text);
        }, handledEventsToo: true);

        // When "Opened" comes, the window still has the size Windows gives a
        // new window - its own size (Width, Height, SizeToContent) only comes
        // with the first layout pass. Seen: "geöffnet, 1632 x 834" for a
        // dialog of 420 x 444. So the line once that pass is done.
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
            Dispatcher.UIThread.Post(() => DebugLog.Write("Fenster", WindowText(window, "geöffnet")), DispatcherPriority.Background));
        Window.WindowClosedEvent.AddClassHandler<Window>((window, _) =>
            DebugLog.Write("Fenster", WindowText(window, "geschlossen")));

        InputElement.KeyDownEvent.AddClassHandler<Window>((window, e) =>
        {
            if (KeyText(e.Key, e.KeyModifiers) is { } key)
                DebugLog.Write("Taste", $"{key} in {Name(e.Source as Control)}");
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        Dispatcher.UIThread.UnhandledException += (_, e) =>
            DebugLog.Write("Absturz", $"Unbehandelt im UI-Faden: {e.Exception}");

        Logger.Sink = new Forwarder(Logger.Sink);
    }

    // ================================================================ Texts

    /// <summary>"Start" (Button) in the window "Windows DaSi Tool" - with row and tick.</summary>
    internal static string Click(Button button)
    {
        var text = Name(button);
        if (button is ToggleButton { IsChecked: var tick })
            text += tick switch { true => ", jetzt an", false => ", jetzt aus", _ => ", jetzt unbestimmt" };
        return text;
    }

    internal static string? Selection(SelectingItemsControl list, IList added, IList removed)
    {
        if (added.Count == 0 && removed.Count == 0) return null;
        var text = Name(list);
        if (added.Count > 0) text += ": gewählt " + string.Join(", ", added.Cast<object?>().Take(10).Select(e => Item(list, e)));
        if (removed.Count > 0) text += (added.Count > 0 ? ";" : ":") + " abgewählt " + string.Join(", ", removed.Cast<object?>().Take(10).Select(e => Item(list, e)));
        return text;
    }

    /// <summary>An empty hidden field is not written - "0 Zeichen" would say nothing.</summary>
    internal static string? Input(TextBox field)
    {
        var content = field.Text ?? "";
        if (field.PasswordChar != default && content.Length == 0) return null;
        var value = field.PasswordChar != default
            ? $"(verdeckt, {content.Length} Zeichen)"
            : $"\"{Short(content, 300)}\"";
        return $"{Name(field)}: {value}";
    }

    internal static string WindowText(Window window, string what)
    {
        // ClientSize instead of Bounds: at opening nothing is arranged yet, and
        // Bounds is still 0 x 0 then.
        var text = $"\"{window.Title}\" {what}, {window.ClientSize.Width:0} x {window.ClientSize.Height:0}";
        if (window.Owner is Window above) text += $", über \"{above.Title}\"";
        return text;
    }

    /// <summary>Only keys that trigger something - never what someone writes.</summary>
    internal static string? KeyText(Key key, KeyModifiers with)
    {
        var control = (with & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0;
        var special = key is Avalonia.Input.Key.Enter or Avalonia.Input.Key.Escape or Avalonia.Input.Key.Delete
                          or (>= Avalonia.Input.Key.F1 and <= Avalonia.Input.Key.F12);
        if (!control && !special) return null;
        if (key is Avalonia.Input.Key.LeftCtrl or Avalonia.Input.Key.RightCtrl or Avalonia.Input.Key.LeftAlt
                or Avalonia.Input.Key.RightAlt or Avalonia.Input.Key.LeftShift or Avalonia.Input.Key.RightShift
                or Avalonia.Input.Key.LWin or Avalonia.Input.Key.RWin) return null;
        // Enter and Return are the same value - ToString says "Return".
        var name = key == Avalonia.Input.Key.Enter ? "Enter" : key.ToString();
        return with == KeyModifiers.None ? name : $"{with}+{name}";
    }

    /// <summary>
    /// What a control is called: its caption (or its tooltip), its type and
    /// name, the row it stands in and the window.
    /// </summary>
    internal static string Name(Control? element)
    {
        if (element is null) return "(nichts)";

        var caption = element switch
        {
            ContentControl { Content: string s } => s,
            ContentControl { Content: Control content } => Texts(content),
            ContentControl { Content: not null } and not Window => Row(element),
            TextBox { PlaceholderText: string hint } => hint,
            _ => ""
        };
        var tip = ToolTip.GetTip(element) as string;
        if (string.IsNullOrWhiteSpace(caption)) caption = tip ?? "";
        else if (!string.IsNullOrWhiteSpace(tip) && tip != caption) caption += " - " + tip;

        // Without a caption (the language selection, say) only the type, no empty "".
        var kind = $"({element.GetType().Name}{(string.IsNullOrEmpty(element.Name) ? "" : " " + element.Name)})";
        var text = string.IsNullOrWhiteSpace(caption) ? kind : $"\"{Short(caption, 120)}\" {kind}";

        var top = TopLevel.GetTopLevel(element);
        if (element.DataContext is { } data && !ReferenceEquals(data, top?.DataContext) && Row(element) is { Length: > 0 } row)
            text += $" in der Zeile \"{Short(row, 120)}\"";
        if (top is Window w) text += $" im Fenster \"{w.Title}\"";
        return text;
    }

    /// <summary>
    /// The row of a list an element stands in - as it is shown on screen: the
    /// first texts of the outermost element with the same data. Without a
    /// ToString in every model, without reflection.
    /// </summary>
    private static string Row(Control element)
    {
        var row = element;
        for (var up = element.GetVisualParent(); up is Control c && ReferenceEquals(c.DataContext, element.DataContext); up = c.GetVisualParent())
            row = c;
        return Texts(row, 3);
    }

    /// <summary>The visible texts of an element, at most <paramref name="most"/>.</summary>
    private static string Texts(Control content, int most = 10)
        => string.Join(" · ", new[] { content }.Concat(content.GetVisualDescendants().OfType<Control>())
                                               .OfType<TextBlock>()
                                               .Where(t => t.IsVisible)
                                               .Select(t => t.Text?.Trim())
                                               .Where(t => !string.IsNullOrEmpty(t))
                                               .Distinct()
                                               .Take(most));

    /// <summary>An entry of a list: its text, otherwise what its row shows.</summary>
    private static string Item(SelectingItemsControl list, object? item)
        => item switch
        {
            null => "(nichts)",
            string s => $"\"{s}\"",
            ContentControl { Content: string s } => $"\"{s}\"",
            _ when list.ContainerFromItem(item) is Control row && Texts(row, 3) is { Length: > 0 } texts => $"\"{Short(texts, 120)}\"",
            _ => $"\"{Short(item.ToString() ?? "", 120)}\""
        };

    private static string Short(string text, int length)
    {
        text = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length <= length ? text : text[..length] + " ...";
    }

    // ================================================================ Avalonia itself

    /// <summary>
    /// What Avalonia reports from "warning" upwards goes into the log; the
    /// previous receiver (LogToTrace) keeps getting what it got.
    /// </summary>
    internal sealed class Forwarder(ILogSink? next) : ILogSink
    {
        public bool IsEnabled(LogEventLevel level, string area)
            => level >= LogEventLevel.Warning || next?.IsEnabled(level, area) == true;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate)
            => Log(level, area, source, messageTemplate, Array.Empty<object?>());

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            if (level >= LogEventLevel.Warning)
                DebugLog.Write("Avalonia", $"{level} {area}: {Fill(messageTemplate, propertyValues)}"
                                            + (source is null ? "" : $" ({source.GetType().Name})"));
            if (next?.IsEnabled(level, area) == true) next.Log(level, area, source, messageTemplate, propertyValues);
        }
    }

    /// <summary>"Error in {Property}: {Message}" with the values in their places.</summary>
    internal static string Fill(string template, object?[] values)
    {
        var i = 0;
        var text = Regex.Replace(template, @"\{[^{}]+\}", m => i < values.Length ? values[i++]?.ToString() ?? "null" : m.Value);
        return i < values.Length ? text + " " + string.Join(", ", values.Skip(i)) : text;
    }
}
