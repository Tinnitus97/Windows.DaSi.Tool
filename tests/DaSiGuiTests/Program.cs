using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DaSiTesting;
using WindowsDaSiTool.Services;
using WindowsDaSiTool.ViewModels;
using WindowsDaSiTool.Views;

namespace DaSiGuiTests;

/// <summary>
/// Tests the UI: the real main window with its ViewModel, without a screen
/// (Avalonia.Headless). Clicks are mouse clicks - at the spot where the
/// button is. A covered or disabled button shows up that way.
///
/// What happens behind the buttons runs for real: robocopy, the backup of a
/// test profile, the update from our own web server. Only the system's
/// folder dialog, the browser and winget (a fake) are replaced.
/// </summary>
internal static class Program
{
    private static int _passed, _failed;
    private static readonly List<string> Failures = new();

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok) { _passed++; Console.WriteLine($"  [OK]   {name}"); }
        else
        {
            _failed++;
            Failures.Add(name);
            Console.WriteLine($"  [FAIL] {name}{(detail is null ? "" : $"  -> {detail}")}");
        }
    }

    private static AppBuilder BuildAvaloniaApp()
        => WindowsDaSiTool.Program.BuildAvaloniaApp()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    public static int Main()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var root = Path.Combine(Path.GetTempPath(), "dasi-gui-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);

        // Point the update check at our own server (Update-Url.txt next to the EXE).
        using var server = new MiniHttp();
        var urlFile = Path.Combine(SystemHelpers.GetApplicationDirectory(), UpdateService.UrlOverrideFileName);
        File.WriteAllText(urlFile, "# Pruefung\n" + server.BaseUrl + "update.json\n");
        server.Set("update.json", $$"""{ "program": { "version": "9.9.9", "url": "{{server.BaseUrl}}neu.exe", "sha256": "{{new string('a', 64)}}", "notes": "https://example.test/notes" } }""");
        server.Set("neu.exe", new byte[50_000]);

        int outcome = 1;
        try
        {
            var lifetime = new ClassicDesktopStyleApplicationLifetime();
            BuildAvaloniaApp().SetupWithLifetime(lifetime);
            var cts = new CancellationTokenSource();
            Dispatcher.UIThread.Post(async () =>
            {
                try { await RunAll(lifetime, root, server); }
                catch (Exception ex) { Check("test ran through without an exception", false, ex.ToString()); }
                finally { cts.Cancel(); }
            });
            Dispatcher.UIThread.MainLoop(cts.Token);
            ProgramStartCheck();
            NoBuiltInComCheck();
        }
        finally
        {
            try { File.Delete(urlFile); } catch { }
            Environment.SetEnvironmentVariable("DASI_WINGET_FAKE", null);
            try { Directory.Delete(root, true); } catch { }
        }
        Console.WriteLine($"\nResult: {_passed} passed, {_failed} failed.");
        foreach (var f in Failures) Console.WriteLine("  failed: " + f);
        outcome = _failed == 0 ? 0 : 1;
        return outcome;
    }

    // ------------------------------------------------------------ Helpers

    private static void Render()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// Saves what a window shows as a PNG - only when DASI_SHOTS names a folder,
    /// to look at a layout by eye.
    /// </summary>
    private static void Shot(TopLevel top, string name, double scale = 1)
    {
        var dir = Environment.GetEnvironmentVariable("DASI_SHOTS");
        if (string.IsNullOrEmpty(dir)) return;
        top.SetRenderScaling(scale);
        Render();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using (var frame = top.CaptureRenderedFrame())
        using (var file = File.Create(Path.Combine(dir, name + ".png")))
        {
#pragma warning disable CS0618
            frame?.Save(file);
#pragma warning restore CS0618
        }
        top.SetRenderScaling(1);
        Render();
    }

    private static async Task<bool> WaitFor(Func<bool> condition, int ms = 15_000)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > ms) return false;
            await Task.Delay(30);
            Render();
        }
        return true;
    }

    private static string Text(object? content) => content switch
    {
        string s => s,
        TextBlock t => t.Text ?? "",
        _ => content?.ToString() ?? "",
    };

    private static IEnumerable<T> All<T>(Visual v) where T : Visual => v.GetVisualDescendants().OfType<T>();

    private static Button FindButton(Visual v, string label)
        => All<Button>(v).Where(b => b.IsEffectivelyVisible).FirstOrDefault(b => Text(b.Content) == label)
           ?? throw new InvalidOperationException($"button \"{label}\" not found: "
                                                  + string.Join(" | ", All<Button>(v).Select(b => Text(b.Content))));

    private static T Element<T>(Visual v, string label) where T : ContentControl
        => All<T>(v).FirstOrDefault(b => Text(b.Content) == label)
           ?? throw new InvalidOperationException($"{typeof(T).Name} \"{label}\" not found.");

    /// <summary>Clicks the middle of the control with the mouse - like a human.</summary>
    private static void Click(Control c)
    {
        Render();
        var top = TopLevel.GetTopLevel(c) ?? throw new InvalidOperationException("no window");
        var p = c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), top)
                ?? throw new InvalidOperationException("position unknown");
        top.MouseMove(p);
        top.MouseDown(p, MouseButton.Left);
        top.MouseUp(p, MouseButton.Left);
        Render();
    }

    private static async Task<Window> Dialog(Window owner, int ms = 20_000)
    {
        await WaitFor(() => owner.OwnedWindows.Count > 0, ms);
        Render();
        return owner.OwnedWindows.LastOrDefault() ?? throw new TimeoutException("No dialog appeared.");
    }

    private static string DialogText(Window d) => string.Join("\n", All<TextBlock>(d).Select(TextOf));

    /// <summary>
    /// The text of a TextBlock - also when it is made of inlines (bold, code),
    /// as in "what's new"; then Text itself is empty.
    /// </summary>
    private static string? TextOf(TextBlock t)
        => t.Inlines is { Count: > 0 } inlines
            ? string.Concat(inlines.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text))
            : t.Text;

    /// <summary>Waits for the dialog, checks its text and clicks the answer.</summary>
    private static async Task<string> Answer(Window owner, string answer, string? expected = null, string? checkName = null)
    {
        Window d;
        try { d = await Dialog(owner); }
        catch (TimeoutException)
        {
            Check(checkName ?? $"dialog appears ({expected})", false, "no dialog");
            return "";
        }
        var text = d.Title + "\n" + DialogText(d);
        if (expected is not null) Check(checkName ?? $"dialog: {expected}", text.Contains(expected), text);
        Click(FindButton(d, answer));
        await WaitFor(() => !owner.OwnedWindows.Contains(d));
        return text;
    }

    private static async Task<bool> Finished(MainWindowViewModel vm, int ms = 300_000)
    {
        await Task.Delay(100);
        return await WaitFor(() => !vm.ExecuteCommand.IsRunning, ms);
    }

    private static void WriteFile(string path, string content = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    // ------------------------------------------------------------ Flow

    private static async Task RunAll(ClassicDesktopStyleApplicationLifetime life, string root, MiniHttp server)
    {
        Console.WriteLine("== Start: window, title, greeting ==");
        life.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var w = (MainWindow)life.MainWindow!;
        var vm = (MainWindowViewModel)w.DataContext!;
        var openedUrls = new List<string>();
        vm.OpenUrl = u => { openedUrls.Add(u); return true; };
        var images = new List<string>();
        vm.Backup.OpenImage = images.Add;
        // The list of Design & Desktop: take what it ticks first - the real window
        // is tested in DesignDesktopInUi.
        vm.PickDesignOptions = TakeDefaults;
        // Same starting point for every run: German, dark.
        vm.IsEnglish = false;
        if (vm.IsLightTheme) vm.ToggleThemeCommand.Execute(null);
        w.Show();
        Render();
        Check("main window appears with the version number", w.IsVisible && w.Title == vm.WindowTitle && vm.WindowTitle.StartsWith("Windows DaSi Tool "), w.Title);
        Check("greeting text in the log", vm.LogText.Contains("Warte auf Eingabe"), vm.LogText);
        var leftSide = w.FindControl<ScrollViewer>("LeftScroll")!;
        Check("left column without a scroll bar (1200 x 720)", leftSide.Extent.Height <= leftSide.Viewport.Height + 1, $"{leftSide.Extent.Height} > {leftSide.Viewport.Height}");
        NoScrollWithExtras(w, vm, leftSide);
        var ownButtons = All<Button>(w).Where(b => b.GetType() == typeof(Button) && b.TemplatedParent is null).ToList();
        Check("every button has a command", ownButtons.Count >= 12 && ownButtons.All(b => b.Command is not null),
            string.Join(", ", ownButtons.Where(b => b.Command is null).Select(b => Text(b.Content))));

        Console.WriteLine("\n== Update banner (own server) ==");
        Check("newer version: banner appears", await WaitFor(() => vm.UpdateAvailable) && vm.UpdateBannerText.Contains("9.9.9"), vm.UpdateBannerText);
        Click(FindButton(w, "Was ist neu?"));
        Check("'Was ist neu?' opens the page from update.json", openedUrls.LastOrDefault() == "https://example.test/notes", string.Join(", ", openedUrls));
        Click(FindButton(w, "Jetzt aktualisieren"));
        await Answer(w, "Nein", "Version 9.9.9 herunterladen", "update: a question first");
        Check("update declined: nothing downloaded", await WaitFor(() => vm.LogText.Contains("Abgebrochen.")) && !server.Requests.ContainsKey("neu.exe"), vm.LogText);
        Click(FindButton(w, "Jetzt aktualisieren"));
        await Answer(w, "Ja", "herunterladen");
        await Answer(w, "OK", "Prüfsumme stimmt nicht", "wrong checksum: download is rejected");
        Check("after the failure the program stays usable", await WaitFor(() => vm.UiEnabled) && w.IsVisible);
        await WhatsNewAfterUpdate(w, vm);

        await LanguageAndTheme(w, vm);
        await PathsAndStorage(w, vm, root);
        await ModeSwitch(w, vm, root);
        await Queue(w, vm, root);
        await WingetInUi(w, vm, root);
        await DriveFoldersInUi(w, vm, root);
        await DesignDesktopInUi(w, vm, root);
        await ProfileFoldersInUi(w, vm, root);
        await Dialogs(w);
        MoreFeatures(root);
        await Closing(w, vm);
        await DebugInUi(root, server);
    }

    /// <summary>
    /// The debug log of the UI (switch -Debug): with it every click, every
    /// selection, every input, every window, every dialog and every request
    /// is in the file - for a fresh window, as at a start with -Debug.
    /// </summary>
    private static async Task DebugInUi(string root, MiniHttp server)
    {
        Console.WriteLine("\n== Debug log of the UI (-Debug) ==");
        var folder = Path.Combine(root, "debug");
        Directory.CreateDirectory(folder);
        DebugLog.Start("WindowsDaSiTool", folder);
        var path = DebugLog.FilePath;
        try
        {
            DebugUi.Enable();
            var vm = new MainWindowViewModel();
            vm.OpenUrl = _ => true;
            vm.IsEnglish = false;
            var w = new MainWindow { DataContext = vm };
            // The dialogs belong to the main window of the application.
            if (Application.Current?.ApplicationLifetime is ClassicDesktopStyleApplicationLifetime life) life.MainWindow = w;
            w.Show();
            Render();
            Check("debug: the window title says the log is on", w.Title == vm.WindowTitle && w.Title!.EndsWith(" – Debug"), w.Title);
            await WaitFor(() => vm.UpdateAvailable);

            // ------------------------------------------------ clicks with the mouse
            var box = All<CheckBox>(w).First(c => c.IsEffectivelyVisible && c.IsEffectivelyEnabled && c.Classes.Contains("card"));
            var boxText = Text(box.Content);
            Click(box);
            var tickedOn = box.IsChecked == true;
            Click(box);
            Click(All<Button>(w).First(b => b.Command == vm.ExecuteCommand));
            await Answer(w, "OK", "mindestens eine Aktion", "debug: start without a selection asks first");

            // ------------------------------------------------ selection, input, log, key
            var language = All<ComboBox>(w).First(c => c.ItemCount == vm.Languages.Count);
            language.SelectedIndex = 1;
            Render();
            language.SelectedIndex = 0;
            Render();
            var source = All<TextBox>(w).First(t => t.Classes.Contains("path"));
            source.Focus();
            source.Text = Path.Combine(root, "Quelle-Debug");
            language.Focus();
            Render();
            Click(All<Button>(w).First(b => b.Command == vm.ClearLogCommand));
            w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Render();

            // Avalonia's own messages: warnings and errors into the file, the rest
            // only to whoever received them before.
            Avalonia.Logging.Logger.TryGet(Avalonia.Logging.LogEventLevel.Warning, Avalonia.Logging.LogArea.Layout)
                ?.Log(w, "Test warning {Value} in {Place}", "one", "debug check", "too many");
            Avalonia.Logging.Logger.Sink?.Log(Avalonia.Logging.LogEventLevel.Error, Avalonia.Logging.LogArea.Control, null, "Test message without values");
            Avalonia.Logging.Logger.Sink?.Log(Avalonia.Logging.LogEventLevel.Verbose, Avalonia.Logging.LogArea.Control, null, "quiet message");
            Check("debug: Avalonia's own messages go on to the previous receiver",
                Avalonia.Logging.Logger.Sink is DebugUi.Forwarder
                && Avalonia.Logging.Logger.Sink.IsEnabled(Avalonia.Logging.LogEventLevel.Warning, Avalonia.Logging.LogArea.Control)
                && !Avalonia.Logging.Logger.Sink.IsEnabled(Avalonia.Logging.LogEventLevel.Verbose, Avalonia.Logging.LogArea.Control));
            Check("debug: placeholders get their values, the rest stands behind",
                DebugUi.Fill("a {X} b {Y} c {Z}", new object?[] { 1, null }) == "a 1 b null c {Z}"
                && DebugUi.Fill("a {X}", new object?[] { 1, 2 }) == "a 1 2");
            Check("debug: keys without Ctrl, Alt or special meaning stay out",
                DebugUi.KeyText(Key.B, KeyModifiers.Shift) is null && DebugUi.KeyText(Key.LeftCtrl, KeyModifiers.Control) is null
                && DebugUi.KeyText(Key.Enter, KeyModifiers.None) == "Enter"
                && DebugUi.KeyText(Key.S, KeyModifiers.Control | KeyModifiers.Shift) == "Control, Shift+S");
            Check("debug: an empty password field is not in it, a filled one only with its length",
                DebugUi.Input(new TextBox { PasswordChar = '*' }) is null
                && DebugUi.Input(new TextBox { PasswordChar = '*', Text = "abc" }) is { } hidden && hidden.EndsWith("(verdeckt, 3 Zeichen)") && !hidden.Contains("abc")
                && DebugUi.Input(new TextBox()) is { } empty && empty.EndsWith(": \"\""));
            w.Close();
            await WaitFor(() => !w.IsVisible);

            DebugLog.OnProcessExit(null, EventArgs.Empty);
            var text = File.ReadAllText(path!);
            Check("debug: a click on a box with its caption, state and window",
                tickedOn && text.Contains($"Klick      \"{boxText}") && text.Contains("(CheckBox) im Fenster \"Windows DaSi Tool")
                && text.Contains(", jetzt an") && text.Contains(", jetzt aus"), Excerpt(text, "Klick"));
            Check("debug: the start button and the dialog with its question and answer",
                text.Contains("Dialog     Hinweis: Bitte wähle mindestens eine Aktion aus.") && text.Contains("Dialog     Hinweis: OK"),
                Excerpt(text, "Dialog"));
            var dialogSizes = text.Split(Environment.NewLine).Where(z => z.Contains("Fenster    \"Hinweis\"")).Select(z => System.Text.RegularExpressions.Regex.Match(z, @"\d+ x \d+").Value).ToList();
            Check("debug: a window opens with its own size, not with the one Windows gives a new window",
                dialogSizes.Count == 2 && dialogSizes[0].Length > 0 && dialogSizes[0] == dialogSizes[1], string.Join(" | ", dialogSizes));
            Check("debug: windows open and close - the dialog over the main window",
                text.Contains("Fenster    \"Windows DaSi Tool") && text.Contains("geöffnet") && text.Contains("geschlossen")
                && text.Contains("\"Hinweis\" geöffnet") && text.Contains("über \"Windows DaSi Tool"), Excerpt(text, "Fenster"));
            Check("debug: a selection with what was chosen, the language as a state",
                text.Contains("Auswahl") && text.Contains("gewählt \"English\"") && text.Contains("Zustand    SelectedLanguageIndex = English"),
                Excerpt(text, "Auswahl") + " / " + Excerpt(text, "SelectedLanguageIndex"));
            Check("debug: an input when leaving the field, the path as a state",
                text.Contains("Eingabe") && text.Contains("Quelle-Debug") && text.Contains("Zustand    SourcePath = "), Excerpt(text, "Eingabe"));
            Check("debug: the log of the window, also when it is cleared",
                text.Contains("Protokoll  (Protokoll im Fenster geleert)"), Excerpt(text, "Protokoll "));
            Check("debug: the update check with address and answer",
                text.Contains("Netz       GET " + server.BaseUrl + "update.json") && text.Contains("200 OK"), Excerpt(text, "Netz"));
            Check("debug: special keys, never letters", text.Contains("Taste      Escape in"), Excerpt(text, "Taste"));
            Check("debug: at the end how long it ran", text.Contains("WindowsDaSiTool wird beendet, nach"));
            var avalonia = text.Split(Environment.NewLine).Where(z => z.Contains("] Avalonia ")).ToList();
            Check("debug: Avalonia's warnings and errors with their values - without the quiet ones, and nothing else",
                avalonia.Count == 2
                && avalonia[0].EndsWith("Avalonia   Warning Layout: Test warning one in debug check too many (MainWindow)")
                && avalonia[1].EndsWith("Avalonia   Error Control: Test message without values")
                && !text.Contains("quiet message"), string.Join(" | ", avalonia));
        }
        finally
        {
            DebugLog.Stop();
        }
    }

    private static string Excerpt(string text, string area)
        => string.Join(" | ", text.Split(Environment.NewLine).Where(z => z.Contains(area)).Take(6));

    /// <summary>
    /// The window is not enlarged for what appears later: the storage line
    /// (after the paths, long as a warning) and the progress during a run.
    /// Neither may force a scroll bar - in both modes and languages. The
    /// progress takes the place of the start button, at the same height.
    /// </summary>
    private static void NoScrollWithExtras(MainWindow w, MainWindowViewModel vm, ScrollViewer leftSide)
    {
        var start = All<Button>(w).First(b => b.Command == vm.ExecuteCommand);
        var progress = w.FindControl<Border>("RunProgress")!;
        var failures = new List<string>();
        foreach (var restore in new[] { false, true })
            foreach (var english in new[] { false, true })
            {
                vm.IsRestoreMode = restore;
                vm.IsEnglish = english;
                vm.StorageInfo = "WARNUNG: Datenmenge ca. 999,99 GB, aber nur 12,34 GB frei. Es fehlen ca. 1.087,64 GB (inkl. 10% Reserve).";
                vm.StorageInfoVisible = true;
                vm.ProgressText = "Benutzerprofil wird gesichert ... 123.456 Dateien, 99,9 GB - Dokumente\\Ein sehr langer Ordnername";
                vm.ProgressVisible = true;
                Render();
                if (leftSide.Extent.Height > leftSide.Viewport.Height + 1)
                    failures.Add($"{(restore ? "restore" : "backup")}/{(english ? "en" : "de")}: {leftSide.Extent.Height} > {leftSide.Viewport.Height}");
                if (start.IsVisible || !progress.IsVisible)
                    failures.Add($"{(restore ? "restore" : "backup")}/{(english ? "en" : "de")}: progress not in place of the button");
            }
        Check("storage line + progress: still no scroll bar (both modes, both languages)", failures.Count == 0, string.Join("; ", failures));
        Check("progress exactly as high as the start button", Math.Abs(progress.Bounds.Height - start.Height) < 0.5, $"{progress.Bounds.Height} vs {start.Height}");
        vm.ProgressVisible = false;
        vm.StorageInfoVisible = false;
        vm.StorageInfo = "";
        vm.ProgressText = "";
        vm.IsRestoreMode = false;
        vm.IsEnglish = false;
        Render();
        Check("after the run the start button is back", start.IsVisible && !progress.IsVisible);
    }

    private static async Task LanguageAndTheme(MainWindow w, MainWindowViewModel vm)
    {
        Console.WriteLine("\n== Language and light/dark ==");
        Click(FindButton(w, "Log leeren"));
        Check("log cleared", await WaitFor(() => vm.LogText == ""), vm.LogText);
        var language = All<ComboBox>(w).First(c => c.ItemsSource == vm.Languages);
        language.SelectedIndex = 1;
        Render();
        Check("English: labels change", All<Button>(w).Any(b => Text(b.Content) == "Start selected actions")
            && All<CheckBox>(w).Any(c => Text(c.Content) == "Windows user profile"));
        Check("English: the greeting changes too, as long as the log is empty",
            await WaitFor(() => vm.LogText.Contains("Waiting for input")), vm.LogText);
        Check("English: failed action marked [ERROR] in the log file, not [FEHLER]",
            MainWindowViewModel.ResultMark(false) == "[ERROR] " && MainWindowViewModel.ResultMark(true) == "[OK]   ");
        language.SelectedIndex = 0;
        Render();
        Check("back to German", !vm.IsEnglish && All<Button>(w).Any(b => Text(b.Content) == "Ausgewählte Aktionen starten"));
        Check("German: failed action marked [FEHLER]", MainWindowViewModel.ResultMark(false) == "[FEHLER]");

        var theme = All<Button>(w).First(b => Text(b.Content) is "☀" or "☽");
        var before = Application.Current!.RequestedThemeVariant;
        Click(theme);
        Check("light/dark switched", Application.Current.RequestedThemeVariant != before && Text(theme.Content) == vm.ThemeIcon);
        Click(theme);
        Check("and back again", Application.Current.RequestedThemeVariant == before);

        // Every label exists in both languages.
        var props = typeof(MainWindowViewModel).GetProperties().Where(p => p.PropertyType == typeof(string) && p.GetIndexParameters().Length == 0).ToList();
        var de = props.ToDictionary(p => p.Name, p => (string?)p.GetValue(vm));
        vm.IsEnglish = true;
        var en = props.ToDictionary(p => p.Name, p => (string?)p.GetValue(vm));
        vm.IsEnglish = false;
        // And back: German -> English -> German gives exactly the German texts again.
        var deAgain = props.ToDictionary(p => p.Name, p => (string?)p.GetValue(vm));
        var notBack = props.Where(p => de[p.Name] != deAgain[p.Name] && p.Name is not "LogText").Select(p => $"{p.Name}: {deAgain[p.Name]}").ToList();
        Check("every label back in German after English - the translation works both ways", notBack.Count == 0, string.Join(" | ", notBack));
        var same = props.Where(p => de[p.Name] == en[p.Name] && !string.IsNullOrEmpty(de[p.Name])
                                      && p.Name is not ("WindowTitle" or "SourcePath" or "BackupPath" or "LogText" or "ThemeIcon" or "UpdateBannerText"
                                                        or "ProgressText" or "StorageInfo"))
                          .Select(p => p.Name).ToList();
        Check("every label is translated", same.Count == 0, string.Join(", ", same));

        Click(FindButton(w, "Log: aus"));
        await Answer(w, "OK", "Detailliertes Log ist aktiv", "detailed log: notice about the speed");
        Check("detailed log on", vm.DetailedLogging && vm.LoggingLabel == "Log: an" && vm.LogText.Contains("[HINWEIS]"));
        Click(FindButton(w, "Log: an"));
        Check("detailed log off again", !vm.DetailedLogging);
        // The same in English: label, notice and log line.
        vm.IsEnglish = true;
        Click(FindButton(w, "Log: off"));
        await Answer(w, "OK", "Detailed logging is on", "detailed log in English: notice");
        Check("detailed log in English: label and [NOTE] line", vm.LoggingLabel == "Log: on" && vm.LogText.Contains("[NOTE] Detailed logging is on"));
        Click(FindButton(w, "Log: on"));
        vm.IsEnglish = false;

        foreach (var s in new[] { 0, 1, 2, 3 })
        {
            vm.StorageStatus = s;
            Check($"traffic light color for level {s}", vm.StorageBrush is Avalonia.Media.ISolidColorBrush);
        }
        vm.StorageStatus = 0;
    }

    private static async Task PathsAndStorage(MainWindow w, MainWindowViewModel vm, string root)
    {
        Console.WriteLine("\n== Choosing paths, own folder, storage ==");
        var profile = Path.Combine(root, "Besitzer");
        WriteFile(Path.Combine(profile, "Documents", "brief.txt"), new string('b', 5000));
        WriteFile(Path.Combine(profile, "OneDrive", "Vertrag.docx"), "cloud");
        WriteFile(Path.Combine(profile, @"AppData\Roaming\Werkzeug\a.ini"), "a=1");
        var target = Path.Combine(root, "Ziel");
        Directory.CreateDirectory(target);

        // Without the hook: the real folder dialog - without a screen it returns nothing.
        var pathButtons = All<Button>(w).Where(b => Text(b.Content) == "…").ToList();
        Click(pathButtons[0]);
        Check("folder dialog without a choice: path stays empty", await WaitFor(() => !vm.SelectSourceCommand.IsRunning) && vm.SourcePath == "");

        var title = new List<string>();
        vm.FolderDialog = t => { title.Add(t); return Task.FromResult<string?>(title.Count == 1 ? profile : target); };
        Click(pathButtons[0]);
        Check("source chosen", await WaitFor(() => vm.SourcePath == profile) && title[0].Contains("Quell-Benutzerprofil"), vm.SourcePath);
        Click(pathButtons[1]);
        if (SystemHelpers.IsNtfsDrive(target))
        {
            var today = BackupTarget.Resolve(target, true, Environment.MachineName, DateTime.Now);
            Check("target chosen: field shows the own backup folder right away", await WaitFor(() => vm.BackupPath == today), vm.BackupPath);
            Check("tooltip names the folder", vm.OwnFolderTip.Contains(today));
            Click(FindButton(w, "Eigener Ordner: AN"));
            Check("own folder off: directly into the target", vm.BackupPath == target && vm.OwnFolderTip.Contains("direkt in das gewählte Ziel"));
            Click(FindButton(w, "Eigener Ordner: AUS"));
            Check("own folder on again", vm.BackupPath == today);
        }
        else
        {
            await Answer(w, "OK", "NICHT mit NTFS formatiert", "target without NTFS: rejected");
            vm.BackupPath = target;
        }

        // Check storage: by hand (with a notice window only when tight/red) and automatically.
        vm.SelUser = true;
        Click(FindButton(w, "Speicher prüfen"));
        Check("storage: data size calculated", await WaitFor(() => !vm.StorageChecking && vm.StorageInfo.Contains("Datenmenge")), vm.StorageInfo);
        Check("storage: enough (green)", vm.StorageStatus == 1, vm.StorageStatus.ToString());
        Click(FindButton(w, "Auto-Berechnung: AN"));
        Check("auto calculation off", !vm.AutoStorageCheck && vm.AutoStorageLabel == "Auto-Berechnung: AUS");
        Click(FindButton(w, "Auto-Berechnung: AUS"));
        vm.SelUserAppData = true;
        vm.SelUserCloud = true;
        vm.SelFirefox = true;
        Check("auto calculation after a selection", await WaitFor(() => !vm.StorageChecking && vm.StorageInfo.Contains("Datenmenge")), vm.StorageInfo);
        vm.SelUser = false;
        vm.SelFirefox = false;
        await WaitFor(() => !vm.StorageChecking);
        Click(FindButton(w, "Speicher prüfen"));
        Check("storage without a profile: AppData and cloud individually", await WaitFor(() => !vm.StorageChecking && vm.StorageInfo.Contains("Datenmenge")), vm.StorageInfo);
        vm.SelUserAppData = vm.SelUserCloud = false;

        // Quick selection: a profile from it sets the path.
        if (vm.UserProfiles.Count > 0)
        {
            var fast = All<ComboBox>(w).First(c => c.ItemsSource == vm.UserProfiles);
            fast.SelectedIndex = 0;
            Check("quick select sets the profile", vm.SourcePath == vm.UserProfiles[0]);
            vm.SourcePath = vm.UserProfiles[0];
            Check("path from the list: quick select follows", vm.SelectedProfile == vm.UserProfiles[0]);
        }

        Click(FindButton(w, "Pfade leeren"));
        Check("paths cleared", vm.SourcePath == "" && vm.BackupPath == "" && vm.LogText.Contains("Pfade wurden geleert"));
        Click(FindButton(w, "Speicher prüfen"));
        Check("storage without a target: notice", await WaitFor(() => vm.StorageInfo.Contains("Bitte zuerst ein Backup-Ziel")), vm.StorageInfo);
        vm.FolderDialog = null;
    }

    private static async Task ModeSwitch(MainWindow w, MainWindowViewModel vm, string root)
    {
        Console.WriteLine("\n== Backup / restore: labels and locked tiles ==");
        // A backup that contains only a Firefox profile and a desktop picture.
        var backup = Path.Combine(root, "NurFirefox");
        WriteFile(Path.Combine(backup, "Firefox-Profil", "profiles.ini"), "[Profile0]");
        WriteFile(Path.Combine(backup, DesktopScreenshot.FolderName, DesktopScreenshot.FilePrefix + "1.png"), "png");
        vm.SourcePath = Path.Combine(root, "Besitzer");
        vm.BackupPath = backup;

        Click(Element<RadioButton>(w, "Wiederherstellen"));
        Check("restore mode", vm.IsRestoreMode && !vm.IsBackupMode);
        Check("labels follow the mode", vm.TgWinget == "Programme installieren (Winget)" && vm.TgDesignDesktop == "Design & Desktop wiederherstellen"
            && vm.TgDrive.EndsWith("wiederherstellen")
            && vm.TgUserAppData == "AppData wiederherstellen" && All<CheckBox>(w).Any(c => Text(c.Content) == "WLAN Profile importieren"));
        Check("own folder has no effect when restoring", !vm.OwnFolderToggleEnabled && !FindButton(w, "Eigener Ordner: AN").IsEffectivelyEnabled);
        var chrome = Element<CheckBox>(w, "Chrome-Profil");
        Check("not in the backup: tile locked, reason in the tooltip", !chrome.IsEffectivelyEnabled && (vm.TipChrome ?? "").Length > 0, vm.TipChrome);
        Check("in the backup: tile enabled", Element<CheckBox>(w, "Firefox-Profil").IsEffectivelyEnabled);
        Check("tile off: nothing of it runs", vm.EnDesignDesktop && !vm.SelDesignDesktop && !vm.PartScreenshot && !vm.PartIcons && !vm.PartDesign
            && !vm.DesignButtonVisible, $"{vm.PartDesign} {vm.PartIcons} {vm.PartScreenshot}");
        Click(Element<CheckBox>(w, "Design & Desktop wiederherstellen"));
        Check("tile ticked: default - only the picture (nothing more is backed up)",
            await WaitFor(() => vm.DesignButtonVisible) && vm.SelDesignDesktop && vm.PartScreenshot && !vm.PartIcons && !vm.PartDesign
            && vm.ChosenDesignOptions.SequenceEqual(new[] { DesignOption.Screenshot }) && vm.DesignButtonText == "Anpassen …", vm.DesignButtonText);
        Check("only a picture backed up: only it can be chosen in the list, the rest says why",
            _designList.Count == 11 && _designList.Single(e => e.Available).Option == DesignOption.Screenshot
            && _designList.First(e => e.Option == DesignOption.Icons).Detail == "nicht in der Sicherung"
            && _designList.First(e => e.Option == DesignOption.Screenshot).Tip.Contains("öffnet es sich"),
            string.Join(" | ", _designList.Select(e => e.Detail)));
        Check("tooltip names what is pre-selected", (vm.TipDesignDesktop ?? "").Contains("Vorgemerkt: Desktop-Foto"), vm.TipDesignDesktop);
        Click(Element<CheckBox>(w, "Design & Desktop wiederherstellen"));
        Check("tile unticked: the choice is gone", !vm.SelDesignDesktop && vm.ChosenDesignOptions.Count == 0 && !vm.PartScreenshot && !vm.DesignButtonVisible);
        Check("folders under C:\\ not in the backup: locked, with a reason", !vm.EnDrive && (vm.TipDrive ?? "").Contains("keine Ordner von"), vm.TipDrive);
        Check("fonts not in the backup: tile locked, with a reason", !vm.EnFonts && vm.TgFonts == "Schriftarten wiederherstellen"
            && (vm.TipFonts ?? "").Contains("keine Schriftarten"), vm.TipFonts);
        Click(Element<CheckBox>(w, "Firefox-Profil"));
        Check("enabled tile can be ticked", vm.SelFirefox);
        vm.SelFirefox = false;

        Click(Element<RadioButton>(w, "Sichern"));
        Check("back to backup", !vm.IsRestoreMode && vm.TgWinget == "Programme exportieren (Winget)"
            && vm.TgDesignDesktop == "Design & Desktop sichern" && vm.TgDrive.EndsWith("sichern"));
        Check("fonts: a tile of their own, the tooltip says which", vm.EnFonts && vm.TgFonts == "Schriftarten sichern"
            && (vm.TipFonts ?? "").Contains("selbst installiert") && All<CheckBox>(w).Any(cb => Text(cb.Content) == "Schriftarten sichern"), vm.TipFonts);
        Check("the tile says what belongs to it and that a list comes",
            (vm.TipDesignDesktop ?? "").Contains("Mauszeiger") && vm.TipDesignDesktop!.Contains("Taskleisten-Symbole")
            && vm.TipDesignDesktop.Contains("Beim Anhaken erscheint die Liste"), vm.TipDesignDesktop);
        Check("the three former boxes are gone", !All<CheckBox>(w).Any(cb => Text(cb.Content) is "Design & Schriften" or "Desktop-Foto" or "Desktop-Symbole + Taskleiste"));
        Click(Element<CheckBox>(w, "Design & Desktop sichern"));
        Check("backup: everything but the picture pre-selected", await WaitFor(() => vm.DesignButtonVisible) && vm.PartDesign && vm.PartIcons && !vm.PartScreenshot
            && vm.ChosenDesignOptions.Count == 9 && vm.DesignButtonText == "Anpassen …", vm.DesignButtonText);
        Check("backup: all eleven in the list - the fonts are a tile of their own", _designList.Count == 11 && _designList.All(e => e.Available)
            && !_designList.Any(e => e.Option == DesignOption.Fonts));
        Click(Element<RadioButton>(w, "Wiederherstellen"));
        Check("direction changed: choice discarded", !vm.SelDesignDesktop && vm.ChosenDesignOptions.Count == 0);
        Click(Element<RadioButton>(w, "Sichern"));
        await ChooseDesign(vm, DesignOption.Pins);
        Check("only the pinned programs: the desktop action without the design", vm.PartIcons && !vm.PartDesign && !vm.PartScreenshot && vm.ChosenDesignOptions.Count == 1);
        await ChooseDesign(vm, DesignOption.Colors, DesignOption.Screenshot, DesignOption.Fonts);
        Check("colors and picture: design and picture, not the icons - fonts are not in the list any more",
            vm.PartDesign && vm.PartScreenshot && !vm.PartIcons && vm.ChosenDesignOptions.Count == 2 && !vm.ChosenDesignOptions.Contains(DesignOption.Fonts));
        vm.PickDesignOptions = (_, _, _) => Task.FromResult<List<DesignOption>?>(new List<DesignOption>());
        await vm.ChangeDesignOptionsCommand.ExecuteAsync(null);
        Check("nothing chosen: tile unticked", !vm.SelDesignDesktop && vm.ChosenDesignOptions.Count == 0);
        vm.PickDesignOptions = (_, _, _) => Task.FromResult<List<DesignOption>?>(null);
        vm.SelDesignDesktop = true;
        Check("list cancelled without a choice: tile unticked", await WaitFor(() => !vm.SelDesignDesktop));
        vm.PickDesignOptions = TakeDefaults;
        vm.SelDesignDesktop = false;
        Check("folders under C:\\: tooltip says what comes at the start", (vm.TipDrive ?? "").Contains("Liste") || !vm.EnDrive, vm.TipDrive);
        vm.IsBackupMode = true;
        Check("setting IsBackupMode changes nothing about backing up", !vm.IsRestoreMode);

        // Every selection on and off once - each one triggers the size calculation.
        var selection = typeof(MainWindowViewModel).GetProperties().Where(p => p.Name.StartsWith("Sel") && p.PropertyType == typeof(bool)).ToList();
        foreach (var p in selection) { p.SetValue(vm, true); p.SetValue(vm, false); }
        Check("every tile can be ticked and unticked", selection.Count >= 14 && selection.All(p => (bool)p.GetValue(vm)! == false), selection.Count.ToString());
    }

    private static async Task Queue(MainWindow w, MainWindowViewModel vm, string root)
    {
        Console.WriteLine("\n== Starting: questions and queue ==");
        var start = FindButton(w, "Ausgewählte Aktionen starten");
        var profile = Path.Combine(root, "Besitzer");
        foreach (var p in typeof(MainWindowViewModel).GetProperties().Where(p => p.Name.StartsWith("Sel") && p.PropertyType == typeof(bool)))
            p.SetValue(vm, false);
        vm.SourcePath = "";
        vm.BackupPath = "";

        Click(start);
        await Answer(w, "OK", "mindestens eine Aktion", "without a selection: notice");
        vm.SelUser = true;
        Click(start);
        await Answer(w, "OK", "Quell- und Zielverzeichnis", "without paths: notice");
        vm.SourcePath = Path.Combine(root, "GibtEsNicht");
        vm.BackupPath = Path.Combine(root, "Ziel");
        vm.SelUser = true;
        Click(start);
        await Answer(w, "OK", "gibt es nicht", "profile missing: notice");

        // Cloud: confirmation prompt, declined.
        vm.SourcePath = profile;
        var target = Path.Combine(root, "Ziel", "Lauf1");
        vm.BackupPath = target;
        vm.SelUser = true;
        vm.SelUserCloud = true;
        Click(start);
        await Answer(w, "Nein", "Erkannte Cloud-Anbieter: OneDrive", "cloud: question names the provider");
        Check("cloud declined: nothing started", await Finished(vm) && vm.LogText.Contains("Cloud-Ordner wurden nicht bestätigt") && !Directory.Exists(target));

        // Desktop icons without the profile: a question first - as in battery mode.
        vm.SelUser = false;
        vm.SelUserCloud = false;
        await ChooseDesign(vm, DesignOption.Icons);
        Click(start);
        var desktopQuestion = await Answer(w, "Nein", "Benutzerprofil wird nicht gesichert", "icons without the profile: a question first, as in battery mode");
        Check("the question says what happens and what will not work",
            desktopQuestion.Contains("sichert deshalb die Verknüpfungen vom Desktop mit") && desktopQuestion.Contains("Ordner und Dateien auf dem Desktop")
            && desktopQuestion.Contains("NICHT gesichert") && desktopQuestion.Contains("teilweise nicht")
            && desktopQuestion.Contains("Trotzdem fortfahren?"), desktopQuestion);
        Check("declined: nothing started, both in the log",
            await Finished(vm) && vm.LogText.Contains("[HINWEIS] Das Windows-Benutzerprofil wird nicht gesichert")
            && vm.LogText.Contains("Start abgebrochen - bitte \"Windows Benutzerprofil\" mit anhaken") && !Directory.Exists(target), vm.LogText);
        vm.SelUser = true;

        // Now for real: profile with cloud, desktop picture, design - the folder is created.
        vm.SelUserCloud = true;
        vm.SelUserAppData = true;
        // Design & Desktop: design and picture - not the icons (restoring them
        // would restart Explorer).
        await ChooseDesign(vm, DesignOptions.All.Append(DesignOption.Screenshot).ToArray());
        // The fonts: a tile of their own.
        vm.SelFonts = true;
        Click(start);
        await Answer(w, "Ja", "Erkannte Cloud-Anbieter");
        Check("run finished", await Finished(vm), vm.LogText);
        Check("the fonts run as an action of their own, after the design",
            vm.LogText.IndexOf("--- Führe Aktion aus: Schriftarten ---", StringComparison.Ordinal) > vm.LogText.IndexOf("--- Führe Aktion aus: Design", StringComparison.Ordinal)
            && vm.LogText.Contains("--- Führe Aktion aus: Design"), vm.LogText);
        Check("the design action names the parts chosen",
            vm.LogText.Contains("--- Führe Aktion aus: Design (Hintergrund, Farben, Akzentfarbe, Mauszeiger, Taskleiste, Start, Ordneroptionen) ---"), vm.LogText);
        vm.SelFonts = false;
        Check("the run got exactly the parts chosen in the list", vm.Backup.DesignChoice is { } runChoice && runChoice.Count == 8
            && runChoice.Contains(DesignOption.Screenshot) && !runChoice.Contains(DesignOption.Icons) && !runChoice.Contains(DesignOption.Pins)
            && vm.LogText.Contains("[INFO] Design & Desktop: Hintergrund, Farben"), vm.LogText);
        Check("backup folder created and reported", Directory.Exists(target) && vm.LogText.Contains("Sicherungsordner angelegt"), vm.LogText);
        Check("profile backed up together with the cloud", !OperatingSystem.IsWindows() || File.Exists(Path.Combine(target, "Benutzerprofil", "OneDrive", "Vertrag.docx")));
        Check("summary in the log", vm.LogText.Contains("[BILANZ]") && vm.LogText.Contains("Alle ausgewählten Aktionen abgeschlossen"), vm.LogText);
        var report = Directory.GetFiles(target, "Sicherung-Protokoll_*.txt").FirstOrDefault();
        Check("report file in the target, every action with its result", report is not null && File.ReadAllText(report).Contains("Windows Benutzerprofil")
            && File.ReadAllText(report).Contains("Desktop-Foto"), report);
        var reportText = report is null ? "" : File.ReadAllText(report);
        Check("report file: also the whole run, with the summary", reportText.Contains("Ablauf" + Environment.NewLine + "=====")
            && reportText.Contains("--- Führe Aktion aus: Windows Benutzerprofil ---") && reportText.Contains("[BILANZ]"), reportText);
        Check("UI enabled again after the run", vm.UiEnabled && !vm.IsActionRunning && !vm.ProgressVisible);

        // Into an existing backup of another computer: confirmation prompt.
        var foreign = Path.Combine(root, "Ziel", "DASI_ANDERER-PC_01_01_2026");
        Directory.CreateDirectory(foreign);
        foreach (var p in typeof(MainWindowViewModel).GetProperties().Where(p => p.Name.StartsWith("Sel") && p.PropertyType == typeof(bool)))
            p.SetValue(vm, false);
        vm.BackupPath = foreign;
        vm.SelUser = true;
        Click(start);
        await Answer(w, "Nein", "ANDERER-PC", "other computer's backup: question");
        Check("other computer's backup declined", await Finished(vm) && vm.LogText.Contains("bitte ein anderes Ziel"));
        Click(start);
        await Answer(w, "Ja", "ANDERER-PC");
        Check("other computer's backup confirmed: is updated", await Finished(vm) && vm.LogText.Contains("Vorhandene Sicherung wird aktualisiert"));

        if (OperatingSystem.IsWindows())
        {
            // A target that cannot be created.
            var available = "QRSTUVWXYZ".Select(c => c + @":\").First(l => !DriveInfo.GetDrives().Any(d => string.Equals(d.Name, l, StringComparison.OrdinalIgnoreCase)));
            vm.BackupPath = available + "Sicherung";
            Click(start);
            await Answer(w, "OK", "konnte nicht angelegt werden", "target cannot be created: notice");
        }

        // Restore: missing backup, AppData prompt, then for real.
        Click(Element<RadioButton>(w, "Wiederherstellen"));
        vm.BackupPath = Path.Combine(root, "GibtEsNicht");
        vm.SelUser = true;
        Click(start);
        await Answer(w, "OK", "Den Sicherungsordner", "backup missing: notice");
        var userProfile = Path.Combine(root, "Anwender");
        Directory.CreateDirectory(userProfile);
        vm.SourcePath = userProfile;
        vm.BackupPath = target;
        vm.SelUser = false;
        vm.SelUserAppData = true;
        vm.SelUserCloud = true;
        Click(start);
        await Answer(w, "Ja", OperatingSystem.IsWindows() ? "Cloud-Anbieter in der Sicherung: OneDrive" : "Cloud-Anbieter in der Sicherung",
                        "restore: cloud question names what is in the backup");
        await Answer(w, "Nein", "AppData wird zurückgeschrieben", "AppData restore: warning");
        Check("AppData declined: nothing started", await Finished(vm) && vm.LogText.Contains("AppData-Wiederherstellung wurde nicht bestätigt"));
        vm.SelUser = true;
        vm.SelDesignDesktop = true;
        Check("restore: screenshot preselected if there is one; icons not (none in the backup)",
            // Without anything of it in the backup (Linux: no design, no picture) the list is empty and the tick goes again.
            await WaitFor(() => vm.ChosenDesignOptions.Count > 0 || !vm.SelDesignDesktop) && vm.PartScreenshot == AppCatalog.HasDesktopScreenshot(target) && !vm.PartIcons,
            $"{vm.PartIcons} {vm.PartScreenshot}");
        Click(start);
        await Answer(w, "Ja", "Cloud-Anbieter");
        await Answer(w, "Ja", "AppData");
        Check("restore finished", await Finished(vm), vm.LogText);
        Check("profile restored, cloud next to it", !OperatingSystem.IsWindows() || File.Exists(Path.Combine(userProfile, "Documents", "brief.txt"))
            && Directory.Exists(Path.Combine(userProfile, "OneDrive_wiederhergestellt")), vm.LogText);
        Check("report file of the restore", Directory.GetFiles(target, "Wiederherstellung-Protokoll_*.txt").Length == 1);

        // Without the profile: AppData and cloud on their own - in both directions.
        vm.SelUser = false;
        vm.SelDesignDesktop = false;
        vm.SelUserAppData = true;
        vm.SelUserCloud = false;
        Click(start);
        await Answer(w, "Ja", "AppData");
        Check("only AppData restored", await Finished(vm) && vm.LogText.Contains("--- Führe Aktion aus: AppData ---"), vm.LogText);
        Click(Element<RadioButton>(w, "Sichern"));
        vm.SourcePath = profile;
        vm.BackupPath = Path.Combine(root, "Ziel", "Teile");
        vm.SelUserAppData = true;
        vm.SelUserCloud = true;
        Click(start);
        await Answer(w, "Ja", "Cloud");
        Check("only AppData and cloud backed up", await Finished(vm) && vm.LogText.Contains("--- Führe Aktion aus: AppData ---") && vm.LogText.Contains("--- Führe Aktion aus: Cloud-Ordner ---"), vm.LogText);
        vm.SelUserAppData = vm.SelUserCloud = false;
    }

    private static async Task WingetInUi(MainWindow w, MainWindowViewModel vm, string root)
    {
        Console.WriteLine("\n== winget in the UI (fake) ==");
        var fake = Fakes.WingetFake();
        if (fake is null || !OperatingSystem.IsWindows())
        {
            Console.WriteLine("         (only on Windows with the fake built)");
            return;
        }
        var start = FindButton(w, "Ausgewählte Aktionen starten");
        vm.Winget.FixedCandidates = new[] { fake };
        vm.Winget.FakeGitHubInstall = () => Task.FromResult(false);
        var backup = Path.Combine(root, "Ziel", "Winget");
        var raw = Path.Combine(root, "export.json");
        File.WriteAllText(raw, """{ "Sources": [ { "Packages": [ { "PackageIdentifier": "Notepad++.Notepad++" }, { "PackageIdentifier": "7zip.7zip" } ] } ] }""");

        // winget broken, but something else selected as well: continue without winget.
        Fakes.WingetScenario(root, new Dictionary<string, string> { ["version.code"] = "1" });
        vm.SourcePath = Path.Combine(root, "Besitzer");
        vm.BackupPath = backup;
        vm.SelWinget = true;
        vm.SelUser = true;
        Click(start);
        await Answer(w, "Ja", "Ohne den winget-Schritt fortfahren?", "winget broken, other action: continue without winget");
        Check("continue without winget: profile backed up, winget skipped", await Finished(vm) && vm.LogText.Contains("winget-Schritt wurde übersprungen")
            && !vm.LogText.Contains("Aktion Export-Winget"), vm.LogText);
        vm.SelUser = false;
        Click(start);
        await Answer(w, "OK", "winget nicht einsatzbereit", "winget alone and broken: stop");
        Check("winget alone and broken: nothing started", await Finished(vm));
        vm.SelUser = true;
        Click(start);
        await Answer(w, "Nein", "Ohne den winget-Schritt fortfahren?");
        Check("continue without winget? No: nothing started", await Finished(vm) && vm.LogText.Contains("[INFO] Start abgebrochen."));
        vm.SelUser = false;

        // winget healthy: export through the fake.
        Fakes.WingetScenario(root, new Dictionary<string, string> { ["export.file"] = raw });
        Click(start);
        Check("export through the UI", await Finished(vm) && File.Exists(Path.Combine(backup, "Winget", "Export.json")), vm.LogText);

        // Import: list missing, broken, empty - then the selection.
        Click(Element<RadioButton>(w, "Wiederherstellen"));
        vm.SelWinget = true;
        var empty = Path.Combine(root, "Ziel", "WingetLeer");
        Directory.CreateDirectory(Path.Combine(empty, "Winget"));
        vm.BackupPath = empty;
        vm.SelWinget = true;
        Click(start);
        await Answer(w, "OK", "Exportdatei nicht gefunden", "import without a list");
        File.WriteAllText(Path.Combine(empty, "Winget", "Export.json"), "{ kaputt");
        vm.SelWinget = true;
        Click(start);
        await Answer(w, "OK", "nicht als JSON", "import with a broken list");
        File.WriteAllText(Path.Combine(empty, "Winget", "Export.json"), """{ "Sources": [] }""");
        vm.SelWinget = true;
        Click(start);
        await Answer(w, "OK", "keine gültigen Programme", "import with an empty list");

        vm.BackupPath = backup;
        vm.SelWinget = true;
        Click(start);
        var selection = await Dialog(w);
        Check("selection shows every program, all ticked", All<CheckBox>(selection).Count() == 2 && All<CheckBox>(selection).All(c => c.IsChecked == true));
        Click(FindButton(selection, "Keine"));
        Check("'Keine' unticks everything", All<CheckBox>(selection).All(c => c.IsChecked == false));
        Click(FindButton(selection, "Alle"));
        Click(FindButton(selection, "Abbrechen"));
        Check("selection cancelled: nothing installed", await Finished(vm) && !vm.LogText.Contains("Installiere Notepad"));
        Click(start);
        selection = await Dialog(w);
        Click(All<CheckBox>(selection).First(c => Text(c.Content) == "7zip.7zip"));
        Click(FindButton(selection, "Installieren"));
        Check("import: only the selection installed", await Finished(vm) && vm.LogText.Contains("Installiere Notepad++.Notepad++") && !vm.LogText.Contains("Installiere 7zip"), vm.LogText);
        Click(Element<RadioButton>(w, "Sichern"));
        vm.SelWinget = false;
        Environment.SetEnvironmentVariable("DASI_WINGET_FAKE", null);
    }

    /// <summary>
    /// Folders under C:\ - on a fake drive in the temp folder, with the real
    /// selection window: hide, choose, back up, cancel, restore.
    /// </summary>
    private static async Task DriveFoldersInUi(MainWindow w, MainWindowViewModel vm, string root)
    {
        Console.WriteLine("\n== Folders under C:\\ (selection window) ==");
        var c = Path.Combine(root, "LaufwerkC");
        foreach (var n in new[] { "Windows", "Users", "Program Files", "$Recycle.Bin" }) Directory.CreateDirectory(Path.Combine(c, n));
        WriteFile(Path.Combine(c, "Daten", "Kunden", "liste.txt"), new string('d', 2048));
        WriteFile(Path.Combine(c, "Scans", "scan.pdf"), "s");
        var target = Path.Combine(c, "DaSi", "Lauf");
        var before = DriveFolders.Root;
        var start = FindButton(w, "Ausgewählte Aktionen starten");
        try
        {
            DriveFolders.Root = c + Path.DirectorySeparatorChar;
            // There and back: re-reads the labels with the new drive.
            Click(Element<RadioButton>(w, "Wiederherstellen"));
            Click(Element<RadioButton>(w, "Sichern"));
            foreach (var p in typeof(MainWindowViewModel).GetProperties().Where(p => p.Name.StartsWith("Sel") && p.PropertyType == typeof(bool)))
                p.SetValue(vm, false);
            vm.SourcePath = Path.Combine(root, "Besitzer");
            vm.BackupPath = target;
            Check("tile enabled, label names the drive", vm.EnDrive && vm.TgDrive == $"Ordner unter {DriveFolders.Root} sichern", vm.TgDrive);
            var tile = All<CheckBox>(w).First(cb => Text(cb.Content) == vm.TgDrive);
            Check("tooltip: list when ticking, backed up at the start", (vm.TipDrive ?? "").Contains("Beim Anhaken") && vm.TipDrive!.Contains("Ausgewählte Aktionen starten"), vm.TipDrive);

            // Checking the box opens the list. Cancel: box unchecked again.
            Click(tile);
            var d = await Dialog(w);
            CheckBox Row(string name) => All<CheckBox>(d).First(cb => cb.Tag is DriveFolders.Entry e && e.Name == name);
            var visible = All<CheckBox>(d).Where(cb => cb.IsVisible && cb.Tag is DriveFolders.Entry).Select(cb => ((DriveFolders.Entry)cb.Tag!).Name).ToList();
            Check("ticking opens the list: own folders visible, Windows folders and backup target not", string.Join(",", visible) == "Daten,Scans"
                && !All<CheckBox>(d).Any(cb => cb.Tag is DriveFolders.Entry e && e.Name == "DaSi"), string.Join(",", visible));
            Check("list: nothing preselected, apply only after a choice", All<CheckBox>(d).Where(cb => cb.Tag is DriveFolders.Entry).All(cb => cb.IsChecked != true)
                && !FindButton(d, "Übernehmen").IsEffectivelyEnabled);
            Check("list: size appears", await WaitFor(() => DialogText(d).Contains("2 KB") || DialogText(d).Contains("2.0 KB") || DialogText(d).Contains("2,0 KB")), DialogText(d));
            Check("list says: only mark now, started in the main window", DialogText(d).Contains("merkt sie vor"), DialogText(d));
            Click(FindButton(d, "Abbrechen"));
            Check("cancelled: tick removed, nothing marked", await WaitFor(() => !vm.SelDrive) && vm.ChosenDriveFolders.Count == 0 && !vm.DriveButtonVisible);

            // Show Windows folders, choose one, hide them again: it drops out.
            Click(tile);
            d = await Dialog(w);
            var hideBox = All<CheckBox>(d).First(cb => Text(cb.Content).StartsWith("Windows-Standardordner ausblenden"));
            Check("tick 'Windows-Standardordner ausblenden' is set", hideBox.IsChecked == true);
            Click(hideBox);
            Check("without the tick: Windows folders visible", Row("Windows").IsVisible && Row("Users").IsVisible && Row("$Recycle.Bin").IsVisible);
            Click(Row("Windows"));
            Click(hideBox);
            Check("hidden again: Windows folders deselected", !Row("Windows").IsVisible && Row("Windows").IsChecked != true);
            Click(FindButton(d, "Alle"));
            Check("'Alle' selects only what is visible", Row("Daten").IsChecked == true && Row("Scans").IsChecked == true && Row("Users").IsChecked != true);
            Click(FindButton(d, "Keine"));
            Click(Row("Daten"));
            Check("total names the selection", DialogText(d).Contains("1 gewählt"), DialogText(d));
            Click(FindButton(d, "Übernehmen"));
            Check("applied: marked, button 'Anpassen …', nothing backed up yet",
                await WaitFor(() => vm.DriveButtonVisible) && vm.SelDrive && vm.DriveButtonText == "Anpassen …" && vm.ChosenDriveFolders.Count == 1 && vm.LogText.Contains("Vorgemerkt")
                && !vm.LogText.Contains("--- Führe Aktion aus: Ordner unter") && !Directory.Exists(target) && (vm.TipDrive ?? "").Contains("Vorgemerkt: Daten"), vm.LogText);

            // Change through the button: pre-selected folders are checked.
            Click(All<Button>(w).First(b => b.Command == vm.ChangeDriveFoldersCommand));
            d = await Dialog(w);
            Check("change: marked folders ticked", Row("Daten").IsChecked == true && Row("Scans").IsChecked != true);
            Click(Row("Scans"));
            Click(FindButton(d, "Übernehmen"));
            Check("change: now two", await WaitFor(() => vm.ChosenDriveFolders.Count == 2) && vm.ChosenDriveFolders.Select(e => e.Name).SequenceEqual(new[] { "Daten", "Scans" }), vm.DriveButtonText);
            Click(All<Button>(w).First(b => b.Command == vm.ChangeDriveFoldersCommand));
            d = await Dialog(w);
            Click(FindButton(d, "Abbrechen"));
            Check("change cancelled: selection stays", await WaitFor(() => w.OwnedWindows.Count == 0) && vm.SelDrive && vm.ChosenDriveFolders.Count == 2);

            // Only now: Start - without another list.
            Click(start);
            await Task.Delay(300);
            Render();
            Check("start does not ask again", w.OwnedWindows.Count == 0);
            Check("run with the marked folders", await Finished(vm) && vm.LogText.Contains(": Daten, Scans") && vm.LogText.Contains("--- Führe Aktion aus: Ordner unter"), vm.LogText);
            Check("data in the backup (Windows)", !OperatingSystem.IsWindows() || File.Exists(Path.Combine(target, DriveFolders.BackupFolder, "Daten", "Kunden", "liste.txt")), vm.LogText);
            var report = Directory.GetFiles(target, "Sicherung-Protokoll_*.txt").FirstOrDefault();
            Check("report file names the action", report is not null && File.ReadAllText(report).Contains("Ordner unter"), report);
            Check("after the run the selection stays marked", vm.SelDrive && vm.ChosenDriveFolders.Count == 2);

            // Restore: onto an empty new drive.
            if (!OperatingSystem.IsWindows()) WriteFile(Path.Combine(target, DriveFolders.BackupFolder, "Daten", "Kunden", "liste.txt"), "d");
            var fresh = Path.Combine(root, "LaufwerkNeu");
            Directory.CreateDirectory(fresh);
            DriveFolders.Root = fresh + Path.DirectorySeparatorChar;
            Click(Element<RadioButton>(w, "Wiederherstellen"));
            Check("direction changed: selection discarded", !vm.SelDrive && vm.ChosenDriveFolders.Count == 0);
            vm.BackupPath = target;
            Check("restore: tile enabled", vm.EnDrive && vm.TgDrive.EndsWith("wiederherstellen"), vm.TipDrive);
            Click(All<CheckBox>(w).First(cb => Text(cb.Content) == vm.TgDrive));
            d = await Dialog(w);
            Check("restore: backed-up folders preselected", d.Title?.Contains("wiederherstellen") == true && Row("Daten").IsChecked == true && FindButton(d, "Übernehmen").IsEffectivelyEnabled, d.Title);
            Click(FindButton(d, "Übernehmen"));
            Check("restore: marked", await WaitFor(() => vm.DriveButtonVisible) && vm.LogText.Contains("Vorgemerkt - Ordner nach"), vm.LogText);
            Click(start);
            Check("restore ran", await Finished(vm) && vm.LogText.Contains("--- Führe Aktion aus: Ordner unter"), vm.LogText);
            Check("data on the new drive (Windows)", !OperatingSystem.IsWindows() || File.Exists(Path.Combine(fresh, "Daten", "Kunden", "liste.txt")), vm.LogText);
            vm.BackupPath = Path.Combine(root, "Ziel", "Lauf1");
            Check("different backup chosen: selection discarded", !vm.SelDrive && vm.ChosenDriveFolders.Count == 0);
            vm.BackupPath = target;

            // Without a window: an empty choice, a cancel.
            vm.PickDriveFolders = (_, _, _) => Task.FromResult<List<DriveFolders.Entry>?>(new List<DriveFolders.Entry>());
            vm.SelDrive = true;
            Check("empty selection: tick removed", await WaitFor(() => !vm.SelDrive));
            vm.PickDriveFolders = (_, _, _) => Task.FromResult<List<DriveFolders.Entry>?>(null);
            vm.SelDrive = true;
            Check("selection cancelled: tick removed", await WaitFor(() => !vm.SelDrive));
        }
        finally
        {
            vm.PickDriveFolders = null;
            vm.SelDrive = false;
            DriveFolders.Root = before;
            Click(Element<RadioButton>(w, "Sichern"));
        }
    }

    /// <summary>What the list of Design &amp; Desktop offered last (see TakeDefaults).</summary>
    private static List<DesignOptions.Entry> _designList = new();

    /// <summary>Stands in for the list: takes what it would tick first.</summary>
    private static Task<List<DesignOption>?> TakeDefaults(IReadOnlyList<DesignOptions.Entry> entries, bool restore, IReadOnlyCollection<DesignOption> before)
    {
        _designList = entries.ToList();
        return Task.FromResult<List<DesignOption>?>(before.ToList());
    }

    /// <summary>Design &amp; Desktop with exactly these parts - as if chosen in the list.</summary>
    private static async Task ChooseDesign(MainWindowViewModel vm, params DesignOption[] options)
    {
        var hook = vm.PickDesignOptions;
        vm.PickDesignOptions = (_, _, _) => Task.FromResult<List<DesignOption>?>(options.ToList());
        try
        {
            if (vm.SelDesignDesktop) await vm.ChangeDesignOptionsCommand.ExecuteAsync(null);
            else
            {
                vm.SelDesignDesktop = true;
                await WaitFor(() => vm.ChosenDesignOptions.Count > 0);
            }
        }
        finally { vm.PickDesignOptions = hook; }
    }

    /// <summary>
    /// The arrows in the design list, as in CLInstall's "Anpassen": a group
    /// folds away, its heading still counts, and the list remembers it.
    /// </summary>
    private static async Task<Window> DesignFolding(MainWindow w, Window d, Func<DesignOption, CheckBox> row, Func<string, CheckBox> head)
    {
        Button Fold(string key) => All<Button>(d).First(b => b.Tag as string == key);
        string HeadText(string key) => Text(head(key).Content);
        Shot(d, "design-selection", 2);
        Check("headings count what is ticked", HeadText("Desktop") == "Desktop und Taskleiste (2 von 3)" && HeadText("Theme") == "Theme (3)"
            && HeadText("Settings") == "Einstellungen (4)", $"{HeadText("Desktop")} | {HeadText("Theme")} | {HeadText("Settings")}");
        Check("an arrow in front of every group, all open, button at the top right",
            new[] { "Desktop", "Theme", "Settings" }.All(k => Fold(k).Content is Avalonia.Controls.Shapes.Path && Fold(k).IsEffectivelyVisible)
            && FindButton(d, "Alle einklappen").TranslatePoint(new Point(0, 0), d)!.Value.X > d.Bounds.Width / 2
            && row(DesignOption.Colors).IsEffectivelyVisible, Text(FindButton(d, "Alle einklappen").Content));
        Check("arrow left of the box of its group",
            Fold("Theme").TranslatePoint(new Point(0, 0), d)!.Value.X < head("Theme").TranslatePoint(new Point(0, 0), d)!.Value.X
            && Math.Abs(Fold("Theme").TranslatePoint(new Point(0, Fold("Theme").Bounds.Height / 2), d)!.Value.Y
                        - head("Theme").TranslatePoint(new Point(0, head("Theme").Bounds.Height / 2), d)!.Value.Y) < 2);
        Click(Fold("Theme"));
        Check("arrow folds the group away: parts hidden, still ticked, heading still counts",
            !row(DesignOption.Colors).IsEffectivelyVisible && row(DesignOption.Colors).IsChecked == true && row(DesignOption.Start).IsEffectivelyVisible
            && HeadText("Theme") == "Theme (3)" && Fold("Theme").RenderTransform is not null
            && ToolTip.GetTip(Fold("Theme")) as string == "Theme ausklappen" && DialogText(d).Contains("9 von 10 gewählt"), DialogText(d));
        Shot(d, "design-folded");
        Click(head("Theme"));
        Check("folded group: its box still works", row(DesignOption.Colors).IsChecked != true && HeadText("Theme") == "Theme (0 von 3)", HeadText("Theme"));
        Click(head("Theme"));
        Click(FindButton(d, "Alle einklappen"));
        Check("fold all: every part hidden, button turns to 'Alle ausklappen'",
            !row(DesignOption.Start).IsEffectivelyVisible && !row(DesignOption.Taskbar).IsEffectivelyVisible && !row(DesignOption.Colors).IsEffectivelyVisible
            && All<Button>(d).Any(b => Text(b.Content) == "Alle ausklappen"));
        d.Close();
        await WaitFor(() => w.OwnedWindows.Count == 0);
        Click(Element<CheckBox>(w, "Design & Desktop sichern"));
        d = await Dialog(w);
        var colors = All<CheckBox>(d).First(cb => cb.Tag is DesignOptions.Entry e && e.Option == DesignOption.Colors);
        Check("opened again: still folded", !colors.IsEffectivelyVisible && All<Button>(d).Any(b => Text(b.Content) == "Alle ausklappen"));
        Click(FindButton(d, "Alle ausklappen"));
        Check("unfold all: everything visible again", colors.IsEffectivelyVisible && All<Button>(d).Any(b => Text(b.Content) == "Alle einklappen")
            && DesignSelectionDialog.Collapsed.Count == 0);
        Click(FindButton(d, "Abbrechen"));
        await WaitFor(() => w.OwnedWindows.Count == 0);
        Click(Element<CheckBox>(w, "Design & Desktop sichern"));
        return await Dialog(w);
    }

    /// <summary>"Anpassen ..." at the user profile: untick single folders, as in CLInstall.</summary>
    private static async Task ProfileFoldersInUi(MainWindow w, MainWindowViewModel vm, string root)
    {
        Console.WriteLine("\n== User profile: \"Anpassen ...\" (folder list) ==");
        var hook = vm.PickProfileFolders;
        vm.PickProfileFolders = null;
        var profile = Path.Combine(root, "ProfilAnpassen");
        WriteFile(Path.Combine(profile, "Documents", "brief.txt"), new string('b', 3000));
        WriteFile(Path.Combine(profile, "Downloads", "setup.exe"), new string('s', 5000));
        WriteFile(Path.Combine(profile, "Desktop", "notiz.txt"));
        WriteFile(Path.Combine(profile, "Spiele", "stand.sav"));
        WriteFile(Path.Combine(profile, "AppData", "Roaming", "x.ini"));
        try
        {
            Click(Element<RadioButton>(w, "Wiederherstellen"));
            Click(Element<RadioButton>(w, "Sichern"));
            vm.SelUser = false;
            vm.SourcePath = profile;
            vm.BackupPath = Path.Combine(root, "ZielAnpassen");
            Render();
            var button = All<Button>(w).First(b => b.Command == vm.ChangeProfileFoldersCommand);
            Check("without the tick: no button", !vm.UserButtonVisible && !button.IsEffectivelyVisible);
            vm.SelUser = true;
            Render();
            var tile = Element<CheckBox>(w, vm.TgUserProfile);
            Check("ticked: 'Anpassen …' in the tile, right of the box, on its line",
                button.IsEffectivelyVisible && Text(button.Content) == "Anpassen …"
                && button.TranslatePoint(new Point(0, 0), w)!.Value.X > tile.TranslatePoint(new Point(0, 0), w)!.Value.X + 100
                && Math.Abs(button.TranslatePoint(new Point(0, button.Bounds.Height / 2), w)!.Value.Y
                            - tile.TranslatePoint(new Point(0, tile.Bounds.Height / 2), w)!.Value.Y) < 3,
                $"{button.Bounds} / {tile.Bounds}");
            Check("the button of CLInstall: 23 high, 10.5 pt, padding 8, at least 88 wide",
                button.Bounds.Height == 23 && button.FontSize == 10.5 && button.Padding == new Thickness(8, 0) && button.Bounds.Width >= 88
                && button.Classes.Contains("customize"), $"{button.Bounds} {button.FontSize} {button.Padding}");
            var left = w.FindControl<ScrollViewer>("LeftScroll")!;
            Check("left column still without a scroll bar", left.Extent.Height <= left.Viewport.Height + 1, $"{left.Extent.Height} > {left.Viewport.Height}");
            Check("tooltip says what it is for", (ToolTip.GetTip(button) as string ?? "").Contains("Einzelne Ordner des Profils abwählen"));
            Shot(w, "main");

            Click(button);
            var d = await Dialog(w);
            CheckBox Row(string name) => All<CheckBox>(d).First(cb => cb.Tag is ProfileFolders.Entry e && e.Name == name);
            var names = All<CheckBox>(d).Where(cb => cb.Tag is ProfileFolders.Entry).Select(cb => ((ProfileFolders.Entry)cb.Tag!).Name).ToList();
            Check("list: the folders of the profile, without AppData, all ticked, German names",
                names.SequenceEqual(new[] { "Desktop", "Documents", "Downloads", "Spiele" }) && names.All(n => Row(n).IsChecked == true)
                && d.Title == "Benutzerprofil sichern: Ordner" && DialogText(d).Contains("Dokumente  (Documents)"), string.Join(", ", names));
            Check("sizes are filled in", await WaitFor(() => DialogText(d).Contains("Alle 4, ca. ") && !DialogText(d).Contains(" …")), DialogText(d));
            Check("text: what the other boxes are for", DialogText(d).Contains("AppData"), DialogText(d));
            Click(Row("Downloads"));
            Click(Row("Spiele"));
            Shot(d, "profile-dialog");
            Check("two unticked: counted", DialogText(d).Contains("2 von 4"), DialogText(d));
            Click(FindButton(d, "Abbrechen"));
            Check("cancelled: nothing changes", await WaitFor(() => w.OwnedWindows.Count == 0) && vm.ProfileLeftOut.Count == 0 && vm.UserButtonText == "Anpassen …");

            Click(button);
            d = await Dialog(w);
            Click(FindButton(d, "Keine"));
            Check("none: apply only after a choice", !FindButton(d, "Übernehmen").IsEffectivelyEnabled && DialogText(d).Contains("Nichts gewählt"));
            Click(FindButton(d, "Alle"));
            Click(Row("Downloads"));
            Click(Row("Spiele"));
            Click(FindButton(d, "Übernehmen"));
            Check("applied: marked, button says 'Angepasst …', noted in the log",
                await WaitFor(() => vm.UserButtonText == "Angepasst …") && vm.ProfileLeftOut.OrderBy(n => n).SequenceEqual(new[] { "Downloads", "Spiele" })
                && vm.LogText.Contains("Vorgemerkt - Benutzerprofil ohne: Downloads, Spiele. Diese Ordner werden nicht gesichert.")
                && (ToolTip.GetTip(button) as string ?? "").Contains("Abgewählt: "), vm.LogText);

            Click(button);
            d = await Dialog(w);
            Check("opened again: the unticked ones are unticked", Row("Downloads").IsChecked != true && Row("Spiele").IsChecked != true && Row("Documents").IsChecked == true);
            d.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Check("Escape: closed, selection stays", await WaitFor(() => w.OwnedWindows.Count == 0) && vm.ProfileLeftOut.Count == 2);

            vm.IsEnglish = true;
            Check("English: the button too", vm.UserButtonText == "Customized …" && Text(button.Content) == "Customized …", Text(button.Content));
            vm.IsEnglish = false;

            // Only names of the list count; the run gets what is marked.
            vm.PickProfileFolders = (_, _, _) => Task.FromResult<HashSet<string>?>(new HashSet<string> { "Videos", "downloads" });
            await vm.ChangeProfileFoldersCommand.ExecuteAsync(null);
            Check("a name that is not in the list is dropped", vm.ProfileLeftOut.SequenceEqual(new[] { "downloads" }), string.Join(", ", vm.ProfileLeftOut));
            vm.PickProfileFolders = (_, _, _) => Task.FromResult<HashSet<string>?>(new HashSet<string>());
            await vm.ChangeProfileFoldersCommand.ExecuteAsync(null);
            Check("all chosen again: 'Anpassen …'", vm.UserButtonText == "Anpassen …" && vm.LogText.Contains("Benutzerprofil: alle Ordner gewählt."));

            vm.PickProfileFolders = (_, _, _) => Task.FromResult<HashSet<string>?>(new HashSet<string> { "Downloads" });
            await vm.ChangeProfileFoldersCommand.ExecuteAsync(null);
            Click(Element<RadioButton>(w, "Wiederherstellen"));
            Check("other direction: the choice is reset", vm.ProfileLeftOut.Count == 0 && vm.UserButtonText == "Anpassen …");

            // Restore: the folders in the backup, not on the PC.
            var backup = Path.Combine(root, "SicherungAnpassen");
            WriteFile(Path.Combine(backup, "Benutzerprofil", "Pictures", "urlaub.jpg"));
            WriteFile(Path.Combine(backup, "Benutzerprofil", "Music", "lied.mp3"));
            vm.BackupPath = backup;
            vm.SelUser = true;
            IReadOnlyList<ProfileFolders.Entry>? offered = null;
            bool? restoring = null;
            vm.PickProfileFolders = (e, r, _) => { offered = e; restoring = r; return Task.FromResult<HashSet<string>?>(new HashSet<string> { "Music" }); };
            await vm.ChangeProfileFoldersCommand.ExecuteAsync(null);
            Check("restore: the folders of the backup are offered",
                restoring == true && offered!.Select(e => e.Name).SequenceEqual(new[] { "Pictures", "Music" })
                && vm.LogText.Contains("Vorgemerkt - Benutzerprofil ohne: Musik. Diese Ordner werden nicht zurückgeschrieben."), vm.LogText);
            // Nothing to show: a window that says why, not an empty list.
            async Task Explains(string expected, string name)
            {
                var run = vm.ChangeProfileFoldersCommand.ExecuteAsync(null);
                await Answer(w, "OK", expected, name);
                await run;
            }
            var empty = Path.Combine(root, "LeereSicherung");
            Directory.CreateDirectory(Path.Combine(empty, "Benutzerprofil"));
            vm.BackupPath = empty;
            await Explains("gibt es keine Ordner zum Abwählen", "restore, profile without folders: says so in a window");
            vm.BackupPath = Path.Combine(root, "OhneProfil");
            Directory.CreateDirectory(vm.BackupPath);
            await Explains("liegt kein Benutzerprofil", "restore, backup without a profile: says so");
            vm.BackupPath = "";
            await Explains("Bitte wähle zuerst oben unter \"Backup-Ziel/Quelle\" die Sicherung", "restore without a backup chosen: asks for it - not \"\" in the log");
            Click(Element<RadioButton>(w, "Sichern"));
            vm.SelUser = true;
            vm.SourcePath = "";
            Render();
            Click(All<Button>(w).First(b => b.Command == vm.ChangeProfileFoldersCommand));
            await Answer(w, "OK", "Bitte wähle zuerst oben das Benutzerprofil", "backup without a profile chosen: the button asks for it");
            vm.SourcePath = Path.Combine(root, "GibtEsNicht");
            await Explains("wurde nicht gefunden", "backup, profile that does not exist: says so");
            Check("nothing to show: no line with an empty path in the log", !vm.LogText.Contains("In \"\""), vm.LogText);
        }
        finally
        {
            vm.PickProfileFolders = hook;
            vm.SelUser = false;
            Click(Element<RadioButton>(w, "Sichern"));
        }
    }

    private static async Task DesignDesktopInUi(MainWindow w, MainWindowViewModel vm, string root)
    {
        Console.WriteLine("\n== Design & Desktop (selection window) ==");
        var hook = vm.PickDesignOptions;
        vm.PickDesignOptions = null;
        try
        {
            Click(Element<RadioButton>(w, "Sichern"));
            vm.SelDesignDesktop = false;
            var tile = Element<CheckBox>(w, "Design & Desktop sichern");

            // Checking the box opens the list. Cancel: box unchecked again.
            Click(tile);
            var d = await Dialog(w);
            CheckBox Row(DesignOption o) => All<CheckBox>(d).First(cb => cb.Tag is DesignOptions.Entry e && e.Option == o);
            var rows = All<CheckBox>(d).Where(cb => cb.Tag is DesignOptions.Entry).ToList();
            CheckBox Head(string key) => All<CheckBox>(d).First(cb => cb.Tag is DesignOptions.Group g && g.Key == key);
            Check("ticking opens the list: eleven parts, everything but the picture and all desktop icons ticked",
                rows.Count == 11 && rows.Count(cb => cb.IsChecked == true) == 9 && Row(DesignOption.Screenshot).IsChecked != true
                && Row(DesignOption.SharedIcons).IsChecked != true && !DialogText(d).Contains("Schriftarten")
                && DialogText(d).Contains("Desktop-Symbole-Alle") && DialogText(d).Contains("Benutzer, Öffentlich (Public) und Default")
                && d.Title == "Design & Desktop sichern" && DialogText(d).Contains("9 von 10 gewählt"), DialogText(d));
            Check("three groups with their headings: partly, fully, fully ticked",
                DialogText(d).Contains("Desktop und Taskleiste") && DialogText(d).Contains("Theme") && DialogText(d).Contains("Einstellungen")
                && Head("Desktop").IsChecked is null && Head("Theme").IsChecked == true && Head("Settings").IsChecked == true);
            d = await DesignFolding(w, d, Row, Head);
            Check("two columns: the right one beside the left one",
                Row(DesignOption.SharedIcons).TranslatePoint(new Point(0, 0), d)!.Value.X > Row(DesignOption.Icons).TranslatePoint(new Point(0, 0), d)!.Value.X + 100
                && Math.Abs(Row(DesignOption.SharedIcons).TranslatePoint(new Point(0, 0), d)!.Value.Y - Row(DesignOption.Icons).TranslatePoint(new Point(0, 0), d)!.Value.Y) < 1);
            Click(Row(DesignOption.SharedIcons));
            Check("all desktop icons ticked: the plain desktop icons go out",
                Row(DesignOption.SharedIcons).IsChecked == true && Row(DesignOption.Icons).IsChecked != true && DialogText(d).Contains("9 von 10 gewählt"), DialogText(d));
            Click(Row(DesignOption.Icons));
            Check("and the other way round", Row(DesignOption.Icons).IsChecked == true && Row(DesignOption.SharedIcons).IsChecked != true);
            Check("list: what belongs to each part, the long text in the tooltip",
                DialogText(d).Contains("Dateiendungen, versteckte Dateien") && DialogText(d).Contains("Taskleiste, mit Reihenfolge")
                && (ToolTip.GetTip(Row(DesignOption.Pins)) as string ?? "").Contains("Explorer kurz neu"), DialogText(d));
            Check("list says: only mark now, started in the main window", DialogText(d).Contains("merkt die Auswahl vor"), DialogText(d));
            Click(FindButton(d, "Abbrechen"));
            Check("cancelled: tick removed, nothing marked", await WaitFor(() => !vm.SelDesignDesktop) && vm.ChosenDesignOptions.Count == 0 && !vm.DesignButtonVisible);

            Click(tile);
            d = await Dialog(w);
            Click(FindButton(d, "Keine"));
            Check("none: apply only after a choice", !FindButton(d, "Übernehmen").IsEffectivelyEnabled && DialogText(d).Contains("Nichts gewählt"), DialogText(d));
            Check("none: every group box empty", Head("Desktop").IsChecked == false && Head("Theme").IsChecked == false && Head("Settings").IsChecked == false);
            Click(FindButton(d, "Alle"));
            Check("all: ten - of the desktop icons only all of them",
                DialogText(d).Contains("10 von 10 gewählt") && Row(DesignOption.SharedIcons).IsChecked == true && Row(DesignOption.Icons).IsChecked != true
                && Head("Desktop").IsChecked == true, DialogText(d));
            Click(FindButton(d, "Keine"));

            // The box of a group: all of its parts on, again all off; partly ticked -> all on.
            Click(Head("Theme"));
            Check("group box: all of the group on, the others untouched",
                Row(DesignOption.Colors).IsChecked == true && Row(DesignOption.Accent).IsChecked == true && Row(DesignOption.Wallpaper).IsChecked == true
                && Row(DesignOption.Start).IsChecked != true && Head("Theme").IsChecked == true && DialogText(d).Contains("3 von 10 gewählt"), DialogText(d));
            Click(Head("Theme"));
            Check("group box again: all of the group off", Row(DesignOption.Colors).IsChecked != true && Row(DesignOption.Wallpaper).IsChecked != true
                && Head("Theme").IsChecked == false && DialogText(d).Contains("Nichts gewählt"));
            Click(Row(DesignOption.Accent));
            Check("one part of a group: its box partly ticked", Head("Theme").IsChecked is null);
            Click(Head("Theme"));
            Check("partly ticked group box: all on", Row(DesignOption.Colors).IsChecked == true && Row(DesignOption.Accent).IsChecked == true
                && Row(DesignOption.Wallpaper).IsChecked == true && Head("Theme").IsChecked == true);
            Click(Head("Desktop"));
            Check("group box of the desktop: of the desktop icons only all of them",
                Row(DesignOption.SharedIcons).IsChecked == true && Row(DesignOption.Icons).IsChecked != true && Row(DesignOption.Screenshot).IsChecked == true
                && Row(DesignOption.Taskbar).IsChecked == true && Head("Desktop").IsChecked == true);
            Click(FindButton(d, "Keine"));
            Click(Row(DesignOption.FolderOptions));
            Click(Row(DesignOption.Pins));
            Click(FindButton(d, "Übernehmen"));
            Check("applied: marked, button 'Anpassen …', nothing backed up yet",
                await WaitFor(() => vm.DesignButtonVisible) && vm.SelDesignDesktop && vm.DesignButtonText == "Anpassen …"
                && vm.ChosenDesignOptions.SequenceEqual(new[] { DesignOption.FolderOptions, DesignOption.Pins })
                && vm.LogText.Contains("Vorgemerkt - Design & Desktop: Ordneroptionen, Angeheftete Programme")
                && (vm.TipDesignDesktop ?? "").Contains("Vorgemerkt: Ordneroptionen, Angeheftete Programme"), vm.LogText);

            Shot(w, "design-tile");
            // Change through the button: the marked parts are ticked.
            Click(All<Button>(w).First(b => b.Command == vm.ChangeDesignOptionsCommand));
            d = await Dialog(w);
            Check("change: marked parts ticked", Row(DesignOption.FolderOptions).IsChecked == true && Row(DesignOption.Pins).IsChecked == true
                && Row(DesignOption.Wallpaper).IsChecked != true);
            Click(Row(DesignOption.Wallpaper));
            Click(FindButton(d, "Übernehmen"));
            Check("change: now three", await WaitFor(() => vm.ChosenDesignOptions.Count == 3) && vm.PartDesign && vm.PartIcons && !vm.PartScreenshot, vm.DesignButtonText);
            Click(All<Button>(w).First(b => b.Command == vm.ChangeDesignOptionsCommand));
            d = await Dialog(w);
            d.Close();
            Check("closed with the X: selection stays", await WaitFor(() => w.OwnedWindows.Count == 0) && vm.SelDesignDesktop && vm.ChosenDesignOptions.Count == 3);
            vm.IsEnglish = true;
            Check("English: button and tooltip", vm.DesignButtonText == "Customize …" && (vm.TipDesignDesktop ?? "").Contains("Selected: Wallpaper, Folder options, Pinned programs")
                && vm.TgFonts == "Back up fonts",
                vm.TipDesignDesktop);
            vm.IsEnglish = false;

            // Restore: what the backup holds; the rest cannot be ticked.
            var backup = Path.Combine(root, "NurDesign");
            DesignSettings.Save(backup, new DesignBackup
            {
                Values = { new DesignEntry { Group = DesignGroups.FolderOptions, Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced",
                                             Name = "HideFileExt", Kind = "DWord", Value = "0" } },
                Fonts = new() { new FontEntry { Name = "Roboto (TrueType)", File = "Roboto.ttf" } },
            });
            Click(Element<RadioButton>(w, "Wiederherstellen"));
            vm.BackupPath = backup;
            Click(Element<CheckBox>(w, "Design & Desktop wiederherstellen"));
            d = await Dialog(w);
            Check("restore: only what the backup holds can be ticked, with what it holds",
                d.Title == "Design & Desktop wiederherstellen" && Row(DesignOption.FolderOptions).IsChecked == true && Row(DesignOption.FolderOptions).IsEffectivelyEnabled
                && !Row(DesignOption.Wallpaper).IsEffectivelyEnabled && DialogText(d).Contains("Dateiendungen sichtbar")
                && DialogText(d).Contains("nicht in der Sicherung") && DialogText(d).Contains("1 von 1 gewählt")
                && Head("Settings").IsChecked == true && !Head("Theme").IsEffectivelyEnabled && !Head("Desktop").IsEffectivelyEnabled, DialogText(d));
            Click(FindButton(d, "Alle"));
            Check("restore: 'Alle' only ticks what is there", Row(DesignOption.Wallpaper).IsChecked != true);
            Click(FindButton(d, "Übernehmen"));
            Check("restore: marked", await WaitFor(() => vm.DesignButtonVisible)
                && vm.LogText.Contains("Vorgemerkt - Design & Desktop: Ordneroptionen. Wiederhergestellt wird"), vm.LogText);
            // "Anpassen …" beside the longest label: the label takes two lines, but nothing is
            // cut off, the tile is as high as the others and the column needs no scroll bar.
            Render();
            var designTile = Element<CheckBox>(w, "Design & Desktop wiederherstellen");
            var designHost = designTile.FindAncestorOfType<Border>()!;
            var fontsHost = Element<CheckBox>(w, "Schriftarten wiederherstellen").FindAncestorOfType<Border>()!;
            var designButton = All<Button>(w).First(b => b.Command == vm.ChangeDesignOptionsCommand);
            var column = w.FindControl<ScrollViewer>("LeftScroll")!;
            Shot(w, "restore-tile");
            Check("restore: 'Anpassen …' beside 'Design & Desktop wiederherstellen' - nothing cut off, tiles alike, no scroll bar",
                designButton.IsEffectivelyVisible && Text(designButton.Content) == "Anpassen …"
                && designTile.Bounds.Height <= designHost.Bounds.Height - 2
                && Math.Abs(designHost.Bounds.Height - fontsHost.Bounds.Height) < 1
                && column.Extent.Height <= column.Viewport.Height + 1,
                $"{designTile.Bounds} / {designHost.Bounds} / {fontsHost.Bounds} / {column.Extent.Height} > {column.Viewport.Height}");
            Check("fonts tile on restore: enabled, says what is in the backup",
                vm.EnFonts && vm.TgFonts == "Schriftarten wiederherstellen" && (vm.TipFonts ?? "").Contains("In der Sicherung: 1 Schriftart"), vm.TipFonts);
            vm.BackupPath = Path.Combine(root, "Ziel", "Lauf1");
            Check("another backup: selection discarded", !vm.SelDesignDesktop && vm.ChosenDesignOptions.Count == 0);
        }
        finally
        {
            vm.PickDesignOptions = hook;
            vm.SelDesignDesktop = false;
            Click(Element<RadioButton>(w, "Sichern"));
        }
    }

    private static async Task Dialogs(MainWindow w)
    {
        Console.WriteLine("\n== Dialogs: closed with the window X ==");
        var question = MessageBox.ShowYesNo(w, "Titel", "Frage?");
        var d = await Dialog(w);
        d.Close();
        Check("yes/no closed with X: counts as no", await question == false);
        var info = MessageBox.ShowInfo(w, "Titel", "Info");
        d = await Dialog(w);
        d.Close();
        await info;
        Check("notice closed with X", w.OwnedWindows.Count == 0);
        var selection = WingetSelectionDialog.Show(w, new[] { new WingetPackage { PackageIdentifier = "" } });
        d = await Dialog(w);
        Check("package without an ID: 'Unbekanntes Paket'", All<CheckBox>(d).Any(c => Text(c.Content) == "Unbekanntes Paket"));
        d.Close();
        Check("winget selection closed with X: cancel", await selection is null);
        var folder = FolderSelectionDialog.Show(w, new[] { new DriveFolders.Entry("Windows", Path.GetTempPath(), true) }, false);
        d = await Dialog(w);
        Check("folder selection: only Windows folders - notice instead of an empty list", DialogText(d).Contains("außer den Windows-Ordnern keine Ordner"), DialogText(d));
        d.Close();
        Check("folder selection closed with X: cancel", await folder is null);
    }

    private static void MoreFeatures(string root)
    {
        Console.WriteLine("\n== Language of Windows, second window, crash report ==");
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("en-US");
            Check("Windows English -> English", SystemHelpers.GetWindowsLanguage() == "en");
            var english = new MainWindowViewModel();
            Check("new window in an English environment starts in English", english.IsEnglish && english.SelectedLanguageIndex == 1 && english.LogText.Contains("Waiting for input"));
            Check("English from the start: the log button too", english.LoggingLabel == "Log: off", english.LoggingLabel);
            english.IsEnglish = false;
            CultureInfo.CurrentUICulture = new CultureInfo("de-DE");
            Check("Windows German -> German", SystemHelpers.GetWindowsLanguage() == "de");
            CultureInfo.CurrentUICulture = new CultureInfo("fr-FR");
            Check("other language -> German", SystemHelpers.GetWindowsLanguage() == "de");
        }
        finally { CultureInfo.CurrentUICulture = before; }

        // Crash report: ends up on the desktop (or in the temp folder).
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        if (string.IsNullOrEmpty(desktop) || !Directory.Exists(desktop)) { Console.WriteLine("         (no desktop folder)"); return; }
        var report = Path.Combine(desktop, "WindowsDaSiTool_Absturz.log");
        var lengthBefore = File.Exists(report) ? new FileInfo(report).Length : -1;
        try
        {
            WindowsDaSiTool.Program.WriteCrashLog("Check", new InvalidOperationException("aussen", new ArgumentException("innen")));
            var text = File.Exists(report) ? File.ReadAllText(report) : "";
            Check("crash report with source, message and inner exception",
                text.Contains("Quelle:  Check") && text.Contains("aussen") && text.Contains("InnerException") && text.Contains("innen"), report);
            WindowsDaSiTool.Program.WriteCrashLog("without exception", null);
            Check("crash report also without an exception", File.ReadAllText(report).Contains("(unbekannt)"));
            // In English: the same report with English field names.
            Localizer.I.Lang = AppLang.En;
            WindowsDaSiTool.Program.WriteCrashLog("Pruefung-EN", new InvalidOperationException("outer"));
            Localizer.I.Lang = AppLang.De;
            Check("crash report in English", File.ReadAllText(report).Contains("Source:  Pruefung-EN") && File.ReadAllText(report).Contains("Message: outer"));
        }
        finally
        {
            try
            {
                if (lengthBefore < 0) File.Delete(report);
                else using (var f = new FileStream(report, FileMode.Open)) f.SetLength(lengthBefore);
            }
            catch { }
        }
    }

    private static async Task Closing(MainWindow w, MainWindowViewModel vm)
    {
        Console.WriteLine("\n== Closing: question only while something runs ==");
        vm.IsActionRunning = true;
        w.Close();
        await Answer(w, "Nein", "Es läuft gerade eine Aktion", "running action: question before closing");
        Check("no: window stays open", w.IsVisible);
        w.Close();
        await Answer(w, "Ja", "hart abgebrochen");
        Check("yes: window closed", await WaitFor(() => !w.IsVisible));

        // Without a running action: closes without asking. (A type check, no
        // plain cast - Avalonia 12.2 reports that as AVA2003.)
        if (Application.Current?.ApplicationLifetime is not ClassicDesktopStyleApplicationLifetime life)
        {
            Check("the application runs with the desktop lifetime", false, Application.Current?.ApplicationLifetime?.GetType().Name);
            return;
        }
        var w2 = new MainWindow { DataContext = new MainWindowViewModel() };
        life.MainWindow = w2;
        w2.Show();
        Render();
        w2.Close();
        Check("without a running action: closes without a question", await WaitFor(() => !w2.IsVisible) && w2.OwnedWindows.Count == 0);
    }

    /// <summary>
    /// The first start after an update: what is new appears once - with both
    /// versions, in the log as well - and at the next start no more.
    /// </summary>
    private static async Task WhatsNewAfterUpdate(MainWindow w, MainWindowViewModel vm)
    {
        Console.WriteLine("\n== What's new after the update ==");
        var shownBefore = File.Exists(WhatsNew.ShownFile) ? File.ReadAllText(WhatsNew.ShownFile) : null;
        // Our own number from the project file - so the check stays right for
        // the next version without anyone touching it.
        var current = typeof(MainWindowViewModel).Assembly.GetName().Version!.ToString(3);
        try
        {
            // Just before, the download with the wrong checksum wrote to the
            // working folder - that alone is no update.
            var normal = vm.ShowWhatsNewAfterUpdate();
            Check("a normal start shows nothing", await WaitFor(() => normal.IsCompleted) && w.OwnedWindows.Count == 0);

            // As the old version does right before the swap.
            // From 1.2.8: every version since, each under its number and date.
            WhatsNew.RememberPrevious("1.2.8");
            var showing = vm.ShowWhatsNewAfterUpdate();
            var text = await Answer(w, "OK", "Windows DaSi Tool wurde aktualisiert", "after the update: what is new appears");
            Check("... from which version to which", text.Contains($"Von 1.2.8 auf {current}"), text);
            Check("... every version since, with its date", text.Contains("Version 1.3.5  (22.12.2026)") && text.Contains("Version 1.3.0  (29.11.2026)")
                                                         && !text.Contains("Version 1.2.8") && !text.Contains("beta"), text);
            var german = WhatsNew.Since("1.2.8", current, english: false);
            Check("... and their content from CHANGELOG.md",
                german.Count >= 2 && german.All(v => v.Lines.All(l => text.Contains(string.Concat(l.Runs.Select(r => r.Text))))),
                string.Concat(german[0].Lines[1].Runs.Select(r => r.Text)));
            Check("OK closes it", await WaitFor(() => showing.IsCompleted) && w.OwnedWindows.Count == 0);
            Check("the log names the update", vm.LogText.Contains($"Aktualisiert von Version 1.2.8 auf {current}"), vm.LogText);

            var again = vm.ShowWhatsNewAfterUpdate();
            Check("at the next start: nothing more", await WaitFor(() => again.IsCompleted) && w.OwnedWindows.Count == 0);

            // The same update with the interface in English: the window in
            // English, the date international, the text from CHANGELOG.en.md -
            // German where a version is not there.
            var language = Localizer.I.Lang;
            try
            {
                Localizer.I.Lang = AppLang.En;
                WhatsNew.RememberPrevious("1.2.8");
                var english = vm.ShowWhatsNewAfterUpdate();
                var textEn = await Answer(w, "OK", "Windows DaSi Tool has been updated", "English: the window is in English");
                var expected = WhatsNew.Since("1.2.8", current, english: true);
                var firstSection = string.Concat(expected[0].Lines[0].Runs.Select(r => r.Text));
                Check("English: from which version to which", textEn.Contains($"From 1.2.8 to {current}. This is new:"), textEn);
                Check("English: every version with an international date",
                    textEn.Contains("Version 1.3.5  (2026-12-22)") && textEn.Contains("Version 1.3.0  (2026-11-29)"), textEn);
                Check("English: the text comes from CHANGELOG.en.md, otherwise German",
                    expected.Count >= 2 && textEn.Contains(firstSection), firstSection);
                Check("English: OK closes it", await WaitFor(() => english.IsCompleted) && w.OwnedWindows.Count == 0);
                Check("English: the log names the update in English", vm.LogText.Contains($"Updated from version 1.2.8 to {current}"), vm.LogText);
            }
            finally { Localizer.I.Lang = language; }
        }
        finally
        {
            try
            {
                if (shownBefore is null) File.Delete(WhatsNew.ShownFile);
                else File.WriteAllText(WhatsNew.ShownFile, shownBefore);
            }
            catch { }
        }
    }

    /// <summary>
    /// Start the program itself - the way a user does - and close it again.
    /// Windows only (a desktop is available there).
    /// </summary>
    /// <summary>
    /// Native AOT has no built-in COM (Bauart.targets): a [ComImport]
    /// interface or class in the program would compile and only fail when
    /// called - in the published EXE.
    /// </summary>
    private static void NoBuiltInComCheck()
    {
        Console.WriteLine("\n== COM only through generated interfaces ==");
        var imported = typeof(WindowsDaSiTool.App).Assembly.GetTypes().Where(t => t.IsImport).Select(t => t.FullName).ToList();
        Check("no [ComImport] in the program - Native AOT would fail on it", imported.Count == 0, string.Join(", ", imported));
    }

    private static void ProgramStartCheck()
    {
        if (!OperatingSystem.IsWindows()) return;
        Console.WriteLine("\n== Starting and closing the program itself ==");
        var exe = Path.Combine(AppContext.BaseDirectory, "WindowsDaSiTool.exe");
        if (!File.Exists(exe)) { Check("WindowsDaSiTool.exe is next to the test", false, exe); return; }
        using var p = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory })!;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < 60 && !p.HasExited)
        {
            p.Refresh();
            if (p.MainWindowHandle != IntPtr.Zero) break;
            Thread.Sleep(250);
        }
        Check("program starts and shows its window", !p.HasExited && p.MainWindowHandle != IntPtr.Zero, $"{clock.Elapsed.TotalSeconds:F1} s");
        Thread.Sleep(1500);
        p.CloseMainWindow();
        var exited = p.WaitForExit(30_000);
        if (!exited) try { p.Kill(true); } catch { }
        Check("program closes cleanly", exited && p.ExitCode == 0, exited ? $"ExitCode {p.ExitCode}" : "hangs");

        // With -Debug, as someone does for troubleshooting: the window says so,
        // and afterwards the log lies on the desktop (TEMP if there is none) -
        // from the header to the end. The test removes only the file it caused.
        var places = new[] { Environment.GetFolderPath(Environment.SpecialFolder.Desktop), Path.GetTempPath() }
                     .Where(f => f.Length > 0 && Directory.Exists(f)).Distinct().ToList();
        List<string> DebugLogs() => places.SelectMany(f => Directory.GetFiles(f, "WindowsDaSiTool_Debug_*.log")).ToList();
        var before = DebugLogs().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fresh = new List<string>();
        try
        {
            using var d = Process.Start(new ProcessStartInfo(exe, "-Debug") { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory })!;
            clock.Restart();
            var title = "";
            while (clock.Elapsed.TotalSeconds < 60 && !d.HasExited)
            {
                d.Refresh();
                title = d.MainWindowTitle;
                if (d.MainWindowHandle != IntPtr.Zero && title.Length > 0) break;
                Thread.Sleep(250);
            }
            Check("with -Debug: the window title ends in \"– Debug\"", !d.HasExited && title.EndsWith(" – Debug"), title);
            Thread.Sleep(1500);
            d.CloseMainWindow();
            var closed = d.WaitForExit(30_000);
            if (!closed) try { d.Kill(true); } catch { }
            Check("with -Debug: the program closes cleanly as well", closed && d.ExitCode == 0, closed ? $"ExitCode {d.ExitCode}" : "hangs");

            fresh = DebugLogs().Where(f => !before.Contains(f)).ToList();
            var text = fresh.Count == 1 ? File.ReadAllText(fresh[0]) : "";
            Check("with -Debug: exactly one log on the desktop, from the header to the end",
                fresh.Count == 1 && text.Contains("Debug-Protokoll von WindowsDaSiTool") && text.Contains("Befehlszeile:")
                && text.Contains("-Debug") && text.Contains("Fenster") && text.Contains("geöffnet")
                && text.Contains("WindowsDaSiTool wird beendet, nach"),
                fresh.Count == 1 ? string.Join(" | ", text.Split(Environment.NewLine).Take(25)) : string.Join(", ", fresh));
        }
        finally
        {
            foreach (var file in fresh) try { File.Delete(file); } catch { }
        }
    }
}
