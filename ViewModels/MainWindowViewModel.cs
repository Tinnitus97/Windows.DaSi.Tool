using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WindowsDaSiTool.Services;
using WindowsDaSiTool.Views;

namespace WindowsDaSiTool.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    // ---- Constants ----
    // A pre-release carries its suffix ("1.3.5-beta.1"), the same as <Version>
    // in the project file; the update check orders it before the final version.
    private const string VersionString = "1.4.0";

    /// <summary>The number as people read it: "1.3.5 Beta 1".</summary>
    private static string ShownVersion => UpdateService.Readable(VersionString);

    private readonly CancellationTokenState _cancel = new();
    private readonly ProcessRunner _runner;
    private readonly BackupService _backup;
    private readonly WingetService _winget;

    private readonly object _logLock = new();
    private readonly System.Text.StringBuilder _logBuffer = new();
    private bool _logUntouched = true;   // true as long as only the welcome text is in the log

    /// <summary>
    /// The complete log of the current run - for the log file in the backup
    /// folder. The display truncates after 40,000 characters; here everything
    /// is kept (up to the limit). The file used to contain only the summary -
    /// too little for troubleshooting after a restore.
    /// </summary>
    private System.Text.StringBuilder? _runLog;
    internal const int RunLogLimit = 20_000_000;

    private static string InitialLogText()
        => Tr("Warte auf Eingabe...\r\nBitte wähle zuerst die benötigten Pfade.\r\n",
              "Waiting for input...\r\nPlease select the required paths first.\r\n");

    public string WindowTitle => $"Windows DaSi Tool {ShownVersion}" + DebugLog.TitleSuffix;

    // ---- Bound state ----
    [ObservableProperty] private string _logText = "";
    [ObservableProperty] private bool _uiEnabled = true;

    // The extra options for the user profile depend on it as well and must be
    // locked while an action is running.
    partial void OnUiEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(UserOptionsEnabled));
        OnPropertyChanged(nameof(OwnFolderToggleEnabled));
        // Re-evaluate after a run: a backup created folders, a restore installed
        // programs.
        if (value) CheckAvailability(); else NotifyItemsChanged();
    }

    /// <summary>
    /// Is an action from the queue running right now? Deliberately separate
    /// from <see cref="UiEnabled"/>: the UI is locked for other reasons as well
    /// - e.g. during the self-update. Only this property may decide whether
    /// closing asks about a hard abort. Otherwise the window would ask about an
    /// abort although nothing is running.
    /// </summary>
    [ObservableProperty] private bool _isActionRunning;
    [ObservableProperty] private string _sourcePath = "";
    [ObservableProperty] private string _backupPath = "";

    // ---- Quick selection of the user profile ----
    public System.Collections.ObjectModel.ObservableCollection<string> UserProfiles { get; } = new();

    [ObservableProperty] private string? _selectedProfile;

    partial void OnSelectedProfileChanged(string? value)
    {
        if (!string.IsNullOrEmpty(value)) SourcePath = value;
    }

    // Keeps the quick selection in sync with a manually chosen path.
    partial void OnSourcePathChanged(string value)
    {
        if (!string.IsNullOrEmpty(value) && UserProfiles.Contains(value) && SelectedProfile != value)
            SelectedProfile = value;
        CheckAvailability();
        ScheduleAutoStorageCheck();
    }

    // ---- Storage monitoring ----
    [ObservableProperty] private string _storageInfo = "";

    // The storage line in both languages. On a language change only the other
    // version is shown - the line used to stay in the old language until the
    // next recalculation.
    private string _storageInfoDe = "", _storageInfoEn = "";

    private void SetStorageInfo(string de, string en)
    {
        _storageInfoDe = de;
        _storageInfoEn = en;
        StorageInfo = Tr(de, en);
    }

    [ObservableProperty] private bool _storageInfoVisible;
    // Traffic light: 0 = neutral/gray, 1 = green (fits), 2 = yellow (tight), 3 = red (not enough)
    [ObservableProperty] private int _storageStatus;
    [ObservableProperty] private bool _storageChecking;

    // ---- Progress display ----
    [ObservableProperty] private bool _progressVisible;
    [ObservableProperty] private string _progressText = "";
    private string _currentActionText = "";

    public string BtnCheckStorage => Tr("Speicher prüfen", "Check storage");

    // Color of the status line matching the traffic light.
    public Avalonia.Media.IBrush StorageBrush => StorageStatus switch
    {
        1 => new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#40C057")), // green
        2 => new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#F1A100")), // yellow/orange
        3 => new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#E03131")), // red
        _ => new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#9AA0A6")), // gray
    };

    partial void OnStorageStatusChanged(int value) => OnPropertyChanged(nameof(StorageBrush));

    // Automatic size calculation (can be switched off).
    [ObservableProperty] private bool _autoStorageCheck = true;
    public string AutoStorageLabel => AutoStorageCheck
        ? Tr("Auto-Berechnung: AN", "Auto-calc: ON")
        : Tr("Auto-Berechnung: AUS", "Auto-calc: OFF");

    partial void OnAutoStorageCheckChanged(bool value)
    {
        OnPropertyChanged(nameof(AutoStorageLabel));
        if (value) ScheduleAutoStorageCheck();
    }

    [RelayCommand]
    private void ToggleAutoStorage() => AutoStorageCheck = !AutoStorageCheck;

    // ---- Own backup folder (can be switched off, default: on) ----
    // When backing up, a folder per computer and day is created below the
    // chosen target: G:\ -> G:\DASI_<computer>_DD_MM_YYYY. If the selection
    // already is a backup (or today's folder already exists), it is updated.
    // The switch has no effect on restore - an existing backup is chosen
    // there.
    [ObservableProperty] private bool _ownBackupFolder = true;

    public string OwnFolderLabel => OwnBackupFolder
        ? Tr("Eigener Ordner: AN", "Own folder: ON")
        : Tr("Eigener Ordner: AUS", "Own folder: OFF");

    /// <summary>Tells where the next backup goes - based on the real folder.</summary>
    public string OwnFolderTip
    {
        get
        {
            var baseFolder = string.IsNullOrWhiteSpace(_targetBase) ? @"G:\" : _targetBase;
            var sample = !IsRestoreMode && OwnBackupFolder && !string.IsNullOrWhiteSpace(BackupPath)
                ? BackupPath
                : BackupTarget.Resolve(baseFolder, true, Environment.MachineName, DateTime.Now);
            if (OwnBackupFolder && BackupTarget.IsBackupFolder(sample))
                return Tr($"Gesichert wird in die vorhandene Sicherung - sie wird aktualisiert:\n{sample}\n\nAbschalten, um direkt in das gewählte Ziel zu sichern.",
                          $"The backup goes into the existing backup and updates it:\n{sample}\n\nTurn off to back up directly into the chosen target.");
            return OwnBackupFolder
                ? Tr($"Beim Sichern wird ein Ordner je Rechner und Tag angelegt:\n{sample}\n\nGibt es ihn schon, wird die Sicherung darin aktualisiert. Abschalten, um direkt in das gewählte Ziel zu sichern.",
                     $"When backing up, a folder per computer and day is created:\n{sample}\n\nIf it already exists, the backup in it is updated. Turn off to back up directly into the chosen target.")
                : Tr($"Gesichert wird direkt in das gewählte Ziel.\n\nEinschalten, um je Sicherung einen eigenen Ordner anzulegen, z. B.:\n{sample}",
                     $"The backup goes directly into the chosen target.\n\nTurn on to create a separate folder per backup, e.g.:\n{sample}");
        }
    }

    public bool OwnFolderToggleEnabled => UiEnabled && !IsRestoreMode;

    partial void OnOwnBackupFolderChanged(bool value)
    {
        OnPropertyChanged(nameof(OwnFolderLabel));
        OnPropertyChanged(nameof(OwnFolderTip));
        ShowTarget();
    }

    /// <summary>
    /// What the user picked as the target, e.g. "G:\". When backing up with
    /// an own folder, the field already shows the final folder derived from it
    /// ("G:\DASI_Computer_DD_MM_YYYY") - exactly where the backup goes. The
    /// selection is remembered so that switching off and changing the mode can
    /// go back to what was picked.
    /// </summary>
    private string _targetBase = "";

    private void SetTarget(string baseFolder)
    {
        _targetBase = baseFolder;
        ShowTarget();
    }

    private void ShowTarget()
    {
        if (string.IsNullOrWhiteSpace(_targetBase)) return;
        BackupPath = !IsRestoreMode && OwnBackupFolder
            ? BackupTarget.Resolve(_targetBase, true, Environment.MachineName, DateTime.Now)
            : _targetBase;
    }

    [RelayCommand]
    private void ToggleOwnFolder() => OwnBackupFolder = !OwnBackupFolder;

    /// <summary>
    /// Target of the current run. When backing up with an own folder, this is
    /// the newly created DASI folder, otherwise the chosen target. The winget
    /// export and the log file must go there - not into the chosen target
    /// above it.
    /// </summary>
    private string _runTarget = "";

    private System.Threading.CancellationTokenSource? _autoStorageCts;

    /// <summary>
    /// Triggers the automatic calculation with a delay (debounce), so the whole
    /// folder tree is not walked right away on every click. Shows no popup -
    /// only the colored info line.
    /// </summary>
    private void ScheduleAutoStorageCheck()
    {
        if (!AutoStorageCheck) return;
        if (string.IsNullOrWhiteSpace(BackupPath)) return;

        _autoStorageCts?.Cancel();
        var cts = new System.Threading.CancellationTokenSource();
        _autoStorageCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                // Wait briefly until the selection has "settled". A new click in
                // between cancels the wait - without an exception for each click.
                await Task.Delay(900, cts.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (cts.Token.IsCancellationRequested) return;
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    if (!cts.Token.IsCancellationRequested)
                        await RunStorageCheck(showPopup: false);
                });
            }
            catch (TaskCanceledException) { /* a new trigger came in between */ }
        });
    }

    partial void OnBackupPathChanged(string value)
    {
        OnPropertyChanged(nameof(OwnFolderTip));
        // Another backup, other folders and design in it: the selection no longer applies.
        if (IsRestoreMode && SelDrive) SelDrive = false;
        if (IsRestoreMode && SelDesignDesktop) SelDesignDesktop = false;
        CheckAvailability();
        // Show the free space on the target drive right away (lightweight).
        if (string.IsNullOrWhiteSpace(value))
        {
            StorageInfoVisible = false;
            SetStorageInfo("", "");
            StorageStatus = 0;
            return;
        }
        var free = SystemHelpers.GetFreeSpace(value);
        if (free < 0)
        {
            SetStorageInfo("Freier Speicher am Ziel: nicht ermittelbar",
                           "Free space on target: unavailable");
            StorageStatus = 0;
        }
        else
        {
            SetStorageInfo($"Frei am Ziel: {SystemHelpers.FormatBytes(free)}  -  für Größenschätzung 'Speicher prüfen'",
                           $"Free on target: {SystemHelpers.FormatBytes(free)}  -  use 'Check storage' for a size estimate");
            StorageStatus = 0;
        }
        StorageInfoVisible = true;
        ScheduleAutoStorageCheck();
    }

    [ObservableProperty] private bool _detailedLogging;
    /// <summary>The label of the log switch - in the current language.</summary>
    public string LoggingLabel => DetailedLogging ? Tr("Log: an", "Log: on") : Tr("Log: aus", "Log: off");

    [ObservableProperty] private bool _updateAvailable;
    // The offered version; the notice text is built from it in the current
    // language on every read, so it follows a language change as well.
    private string? _offeredVersion;
    public string UpdateBannerText => _offeredVersion is null ? "" : Tr(
        $"\uD83D\uDD04 Neue Version {_offeredVersion} verfügbar  (installiert: {ShownVersion})",
        $"\uD83D\uDD04 New version {_offeredVersion} available  (installed: {ShownVersion})");

    // ---- Language ----
    // IsEnglish drives the switch; true = English.
    [ObservableProperty] private bool _isEnglish;

    // Selection in the language drop-down: 0 = German, 1 = English.
    public System.Collections.Generic.List<string> Languages { get; } = new() { "Deutsch", "English" };

    [ObservableProperty] private int _selectedLanguageIndex;

    partial void OnSelectedLanguageIndexChanged(int value)
    {
        IsEnglish = value == 1;
    }

    partial void OnIsEnglishChanged(bool value)
    {
        Localizer.I.Lang = value ? AppLang.En : AppLang.De;
        if (SelectedLanguageIndex != (value ? 1 : 0)) SelectedLanguageIndex = value ? 1 : 0;
        // Have all localized labels re-evaluated.
        OnPropertyChanged(string.Empty);
        // Update the dynamic labels as well.
        StorageInfo = Tr(_storageInfoDe, _storageInfoEn);

        // Switch the welcome text along as long as the log has no real lines yet.
        lock (_logLock)
        {
            if (_logUntouched)
            {
                _logBuffer.Clear();
                _logBuffer.Append(InitialLogText());
                var snapshot = _logBuffer.ToString();
                Dispatcher.UIThread.Post(() => LogText = snapshot);
            }
        }
    }

    private static string Tr(string de, string en) => Loc.Tr(de, en);

    // ---- Localized UI labels ----
    public string SectionOptions   => Tr("Optionen & Verzeichnisse", "Options & directories");
    public string LabelUserProfile => Tr("Benutzerprofil:", "User profile:");
    public string LabelQuickSelect => Tr("Schnellauswahl:", "Quick select:");
    public string QuickSelectHint  => Tr("– Profil wählen –", "– select profile –");
    public string LabelBackupTarget=> Tr("Backup-Ziel/Quelle:", "Backup target/source:");
    public string AppSubtitle      => Tr("Backup & Wiederherstellung von Benutzerprofilen",
                                         "Backup & restore of user profiles");
    public string BtnClearPaths    => Tr("Pfade leeren", "Clear paths");
    public string BtnExecute       => Tr("Ausgewählte Aktionen starten", "Start selected actions");
    public string LogTitle         => Tr("Aktivitäts-Protokoll", "Activity log");
    public string BtnClearLog      => Tr("Log leeren", "Clear log");
    public string BannerHint       => Tr("Wird geprüft, heruntergeladen und ersetzt - erst nach Rückfrage.",
                                         "Checked, downloaded and replaced - only after confirmation.");
    public string BtnUpdateNow     => Tr("Jetzt aktualisieren", "Update now");
    public string BtnUpdateNotes   => Tr("Was ist neu?", "What's new?");

    public string TgUserProfile    => Tr("Windows Benutzerprofil", "Windows user profile");
    // As with the other special items, the label follows the mode - the boxes
    // work in both directions, and "back up" would simply be wrong on restore.
    // Deliberately without "with": both work without the profile as well -
    // then on their own.
    public string TgUserAppData => IsRestoreMode
        ? Tr("AppData wiederherstellen", "Restore AppData")
        : Tr("AppData sichern", "Back up AppData");
    public string TgUserCloud => IsRestoreMode
        ? Tr("Cloud-Anbieter wiederherstellen", "Restore cloud providers")
        : Tr("Cloud-Anbieter sichern", "Back up cloud providers");
    public string TgFirefox        => Tr("Firefox-Profil", "Firefox profile");
    public string TgEdge           => Tr("Edge-Profil", "Edge profile");
    public string TgChrome         => Tr("Chrome-Profil", "Chrome profile");
    public string TgBrave          => Tr("Brave-Profil", "Brave profile");
    // One item for all Opera editions (Opera, GX, Beta ...) - the tooltip
    // lists which ones were found.
    public string TgOpera          => Tr("Opera-Profil (auch GX)", "Opera profile (incl. GX)");
    public string TgThunderbird    => Tr("Thunderbird-Profil", "Thunderbird profile");

    // Labels of the switch
    public string TabBackup        => Tr("Sichern", "Backup");
    public string TabRestore       => Tr("Wiederherstellen", "Restore");

    // ---- Selection of actions (applies to the currently selected mode) ----
    [ObservableProperty] private bool _selUser;
    [ObservableProperty] private bool _selFirefox;
    [ObservableProperty] private bool _selEdge;
    [ObservableProperty] private bool _selChrome;
    [ObservableProperty] private bool _selBrave;
    [ObservableProperty] private bool _selOpera;
    [ObservableProperty] private bool _selThunderbird;
    [ObservableProperty] private bool _selWinget;
    [ObservableProperty] private bool _selWlan;
    [ObservableProperty] private bool _selPrinter;
    /// <summary>Design &amp; Desktop - formerly two items (Design, Desktop layout), now one with three parts.</summary>
    [ObservableProperty] private bool _selDesignDesktop;
    /// <summary>Folders under C:\ - which ones is picked from a list when the box is checked.</summary>
    [ObservableProperty] private bool _selDrive;
    /// <summary>The fonts someone installed themselves - until 1.3.5 Beta 2 part of the design.</summary>
    [ObservableProperty] private bool _selFonts;

    // ---- Extra options for the user profile ----
    //
    // Both are deliberately OFF by default. They multiply the amount of data
    // and the run time; whoever needs them should switch them on deliberately -
    // not leave them on by accident.
    [ObservableProperty] private bool _selUserAppData;
    [ObservableProperty] private bool _selUserCloud;

    /// <summary>
    /// The two extra options can only be used if the user profile is selected
    /// at all - otherwise they would have no effect.
    /// </summary>
    // AppData and cloud work without the profile as well - they used to be
    // tied to it and locked without the profile box.
    public bool UserOptionsEnabled => UiEnabled;

    // When a size-relevant selection changes, trigger the automatic calculation.
    partial void OnSelUserChanged(bool value)
    {
        OnPropertyChanged(nameof(UserButtonVisible));
        ScheduleAutoStorageCheck();
    }

    // ---- Windows user profile: untick single folders ----
    //
    // "Anpassen …" next to the box, as in CLInstall: every folder directly in
    // the profile, ticked from the start. What is unticked is neither backed
    // up nor written back; the button then reads "Angepasst …". The choice
    // lasts while the program is open and only for the direction it was made
    // for.
    private HashSet<string> _profileLeftOut = new(StringComparer.OrdinalIgnoreCase);
    private bool _profilePicking;

    /// <summary>The unticked folders of the profile (names such as "Downloads").</summary>
    public IReadOnlyCollection<string> ProfileLeftOut => _profileLeftOut;
    public string UserButtonText => _profileLeftOut.Count > 0 ? Tr("Angepasst …", "Customized …") : Tr("Anpassen …", "Customize …");
    public bool UserButtonVisible => SelUser;
    public string UserButtonTip => _profileLeftOut.Count > 0
        ? Tr($"Abgewählt: {string.Join(", ", _profileLeftOut.Select(ProfileFolders.Display))}. Ändern über diesen Knopf.",
             $"Unticked: {string.Join(", ", _profileLeftOut.Select(ProfileFolders.Display))}. Change with this button.")
        : IsRestoreMode
            ? Tr("Einzelne Ordner aus der Sicherung abwählen, etwa Downloads oder Videos.", "Untick single folders of the backup, such as Downloads or Videos.")
            : Tr("Einzelne Ordner des Profils abwählen, etwa Downloads oder Videos.", "Untick single folders of the profile, such as Downloads or Videos.");

    private void NotifyProfileFolders()
    {
        OnPropertyChanged(nameof(UserButtonText));
        OnPropertyChanged(nameof(UserButtonTip));
        OnPropertyChanged(nameof(ProfileLeftOut));
    }

    /// <summary>
    /// Shows the profile's folders - on restore those in the backup - and
    /// remembers which are unticked. Cancelled: the choice so far stays.
    /// </summary>
    [RelayCommand]
    private async Task ChangeProfileFolders()
    {
        if (_profilePicking) return;
        _profilePicking = true;
        try
        {
            // Nothing chosen above yet: say so in a window - the click asked for one. Without
            // this the restore looked for "Benutzerprofil" next to the EXE.
            var chosen = IsRestoreMode ? BackupPath : SourcePath;
            if (string.IsNullOrWhiteSpace(chosen))
            {
                await ShowInfo(Tr("Benutzerprofil anpassen", "Customize user profile"), IsRestoreMode
                    ? Tr("Bitte wähle zuerst oben unter \"Backup-Ziel/Quelle\" die Sicherung. Dann zeigt \"Anpassen …\" die Ordner des gesicherten Profils.",
                         "Please choose the backup under \"Backup target/source\" at the top first. Then \"Customize …\" shows the folders of the backed-up profile.")
                    : Tr("Bitte wähle zuerst oben das Benutzerprofil. Dann zeigt \"Anpassen …\" seine Ordner zum Abwählen.",
                         "Please choose the user profile at the top first. Then \"Customize …\" shows its folders to untick."));
                return;
            }
            var folder = IsRestoreMode ? Path.Combine(chosen, BackupFolders.Profile) : chosen;
            var entries = await Task.Run(() => ProfileFolders.List(folder));
            if (entries.Count == 0)
            {
                var there = Directory.Exists(folder);
                await ShowInfo(Tr("Benutzerprofil anpassen", "Customize user profile"),
                    !there && IsRestoreMode ? Tr($"In der Sicherung \"{chosen}\" liegt kein Benutzerprofil.", $"The backup \"{chosen}\" holds no user profile.")
                    : !there ? Tr($"Das Benutzerprofil \"{folder}\" wurde nicht gefunden.", $"The user profile \"{folder}\" was not found.")
                    : Tr($"In \"{folder}\" gibt es keine Ordner zum Abwählen.", $"There are no folders to untick in \"{folder}\"."));
                return;
            }
            HashSet<string>? picked = null;
            if (PickProfileFolders is not null) picked = await PickProfileFolders(entries, IsRestoreMode, _profileLeftOut);
            else if (GetMainWindow() is { } win) picked = await ProfileFolderDialog.Show(win, entries, IsRestoreMode, _profileLeftOut);
            if (picked is null) return;
            // Only folders that are in the list: a name from another profile means nothing here.
            _profileLeftOut = picked.Where(n => entries.Any(e => string.Equals(e.Name, n, StringComparison.OrdinalIgnoreCase)))
                                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var names = string.Join(", ", entries.Where(e => _profileLeftOut.Contains(e.Name)).Select(e => ProfileFolders.Display(e.Name)));
            Log(_profileLeftOut.Count == 0
                ? Tr("[INFO] Benutzerprofil: alle Ordner gewählt.", "[INFO] User profile: all folders selected.")
                : IsRestoreMode
                    ? Tr($"[INFO] Vorgemerkt - Benutzerprofil ohne: {names}. Diese Ordner werden nicht zurückgeschrieben.",
                         $"[INFO] Selected - user profile without: {names}. These folders are not written back.")
                    : Tr($"[INFO] Vorgemerkt - Benutzerprofil ohne: {names}. Diese Ordner werden nicht gesichert.",
                         $"[INFO] Selected - user profile without: {names}. These folders are not backed up."));
        }
        finally
        {
            _profilePicking = false;
            NotifyProfileFolders();
            ScheduleAutoStorageCheck();
        }
    }

    partial void OnSelUserAppDataChanged(bool value) => ScheduleAutoStorageCheck();
    partial void OnSelUserCloudChanged(bool value) => ScheduleAutoStorageCheck();

    partial void OnSelFirefoxChanged(bool value) => ScheduleAutoStorageCheck();
    partial void OnSelEdgeChanged(bool value) => ScheduleAutoStorageCheck();
    partial void OnSelChromeChanged(bool value) => ScheduleAutoStorageCheck();
    partial void OnSelBraveChanged(bool value) => ScheduleAutoStorageCheck();
    partial void OnSelOperaChanged(bool value) => ScheduleAutoStorageCheck();
    partial void OnSelThunderbirdChanged(bool value) => ScheduleAutoStorageCheck();
    partial void OnSelWlanChanged(bool value) => ScheduleAutoStorageCheck();
    partial void OnSelPrinterChanged(bool value) => ScheduleAutoStorageCheck();
    partial void OnSelFontsChanged(bool value) => ScheduleAutoStorageCheck();
    // ---- Folders under C:\: pre-select the choice ----
    //
    // Like checking any other item, this one only pre-selects: checking the
    // box shows the list, "Übernehmen" (Apply) remembers the folders, and the
    // backup or restore only runs with "Ausgewählte Aktionen starten" (Start
    // selected actions). The button in the item ("Anpassen …", as in CLInstall)
    // changes the choice; the tooltip names the folders.
    private List<DriveFolders.Entry> _driveFoldersChosen = new();
    private bool _drivePicking;

    /// <summary>The pre-selected folders.</summary>
    public IReadOnlyList<DriveFolders.Entry> ChosenDriveFolders => _driveFoldersChosen;
    public string DriveButtonText => Tr("Anpassen …", "Customize …");
    public bool DriveButtonVisible => SelDrive && _driveFoldersChosen.Count > 0;

    partial void OnSelDriveChanged(bool value)
    {
        if (value && _driveFoldersChosen.Count == 0 && !_drivePicking)
            // Only after the click: if the box is unchecked again by then, no list.
            Dispatcher.UIThread.Post(async () => { if (SelDrive && _driveFoldersChosen.Count == 0) await ChooseDriveFolders(); });
        else if (!value) _driveFoldersChosen = new();
        NotifyDriveFolders();
        ScheduleAutoStorageCheck();
    }

    private void NotifyDriveFolders()
    {
        OnPropertyChanged(nameof(DriveButtonText));
        OnPropertyChanged(nameof(DriveButtonVisible));
        OnPropertyChanged(nameof(ChosenDriveFolders));
        OnPropertyChanged(nameof(TipDrive));
    }

    [RelayCommand]
    private async Task ChangeDriveFolders() => await ChooseDriveFolders();

    /// <summary>
    /// Shows the list and remembers the choice. Cancelled: the previous choice
    /// stays - if there was none, the box is unchecked again. Nothing chosen:
    /// box unchecked.
    /// </summary>
    private async Task ChooseDriveFolders()
    {
        if (_drivePicking) return;
        _drivePicking = true;
        try
        {
            var entries = IsRestoreMode ? DriveFolders.InBackup(BackupPath)
                                          : DriveFolders.ListFolders(DriveFolders.Root, BackupPath);
            var before = _driveFoldersChosen.Select(e => e.Name).ToList();
            List<DriveFolders.Entry>? picked = null;
            if (PickDriveFolders is not null) picked = await PickDriveFolders(entries, IsRestoreMode, before);
            else if (GetMainWindow() is { } win) picked = await FolderSelectionDialog.Show(win, entries, IsRestoreMode, before);
            if (picked is null)
            {
                if (_driveFoldersChosen.Count == 0) SelDrive = false;
                return;
            }
            _driveFoldersChosen = picked;
            if (picked.Count == 0) { SelDrive = false; return; }
            SelDrive = true;
            var names = string.Join(", ", picked.Select(e => e.Name));
            Log(IsRestoreMode
                ? Tr($"[INFO] Vorgemerkt - Ordner nach {DriveFolders.Root}: {names}. Zurückgeschrieben wird mit \"Ausgewählte Aktionen starten\".",
                     $"[INFO] Selected - folders to {DriveFolders.Root}: {names}. They are written back with \"Start selected actions\".")
                : Tr($"[INFO] Vorgemerkt - Ordner unter {DriveFolders.Root}: {names}. Gesichert wird mit \"Ausgewählte Aktionen starten\".",
                     $"[INFO] Selected - folders under {DriveFolders.Root}: {names}. They are backed up with \"Start selected actions\"."));
        }
        finally
        {
            _drivePicking = false;
            NotifyDriveFolders();
            ScheduleAutoStorageCheck();
        }
    }

    // ---- Design & Desktop: pre-select the choice, like the folders under C:\\ ----
    //
    // Checking the item shows the list - each part on its own: the design
    // (wallpaper, colors ... fonts), the desktop icons (also with the shared
    // desktops Public and Default), the pinned programs and the desktop picture. "Übernehmen" (Apply) remembers them, and only the
    // chosen ones run with "Ausgewählte Aktionen starten". The button in the
    // item shows the count and changes the choice. Until 1.3.5 Beta 1 the item
    // had three boxes of its own for this (design, icons + taskbar, picture).
    private List<DesignOption>? _designChosen;
    private bool _designPicking;

    /// <summary>The pre-selected options - empty as long as none are chosen.</summary>
    public IReadOnlyList<DesignOption> ChosenDesignOptions => _designChosen ?? new List<DesignOption>();
    /// <summary>
    /// "Anpassen …" like the button at the user profile and in CLInstall; the
    /// tooltip names what is pre-selected.
    /// </summary>
    public string DesignButtonText => Tr("Anpassen …", "Customize …");
    public bool DesignButtonVisible => SelDesignDesktop && ChosenDesignOptions.Count > 0;

    /// <summary>What the run does with the item - derived from the choice: the design action, ...</summary>
    public bool PartDesign => SelDesignDesktop && ChosenDesignOptions.Any(DesignOptions.IsDesign);
    /// <summary>... the action for desktop icons and pinned programs (either or both), ...</summary>
    public bool PartIcons => SelDesignDesktop && ChosenDesignOptions.Any(o => o is DesignOption.Icons or DesignOption.SharedIcons or DesignOption.Pins);
    /// <summary>... the desktop picture.</summary>
    public bool PartScreenshot => SelDesignDesktop && ChosenDesignOptions.Contains(DesignOption.Screenshot);

    /// <summary>The desktop icons themselves - only they need the profile (see ConfirmDesktopWithoutProfileAsync).</summary>
    private bool DesktopIconsChosen => SelDesignDesktop && DesignOptions.TakesIcons(ChosenDesignOptions);

    /// <summary>The name of the icons part - for the question about the profile.</summary>
    private static string IconsLabel => DesignOptions.Label(DesignOption.Icons, Tr);

    // On restore: only what is in the backup (see CheckAvailability).
    private bool _hasScreenshot = true, _hasIcons = true, _hasShared = true, _hasPins = true;

    /// <summary>The list: backup - everything; restore - what the backup holds is available.</summary>
    private List<DesignOptions.Entry> DesignEntries()
    {
        var list = IsRestoreMode ? DesignOptions.InBackup(BackupPath, Tr) : DesignOptions.ForBackup(Tr);
        list.AddRange(DesignOptions.DesktopEntries(IsRestoreMode, _hasIcons, _hasShared, _hasPins, _hasScreenshot, Tr));
        return list;
    }

    /// <summary>
    /// What the list ticks the first time. Backup: everything but the picture
    /// and the shared desktops (Public, Default), those only on request.
    /// Restore: everything the backup holds; the picture only if there are
    /// neither icon positions nor pinned programs (then one arranges by it by
    /// hand).
    /// </summary>
    private List<DesignOption> DesignDefaults()
        => DesignOptions.OneOfIcons(DesignEntries().Where(e => e.Available
                                      && (e.Option != DesignOption.Screenshot || (IsRestoreMode && !_hasIcons && !_hasPins))
                                      && (e.Option != DesignOption.SharedIcons || IsRestoreMode))
                          .Select(e => e.Option));

    private void NotifyDesignOptions()
    {
        foreach (var n in new[]
                 {
                     nameof(DesignButtonText), nameof(DesignButtonVisible), nameof(ChosenDesignOptions), nameof(TipDesignDesktop),
                     nameof(PartDesign), nameof(PartIcons), nameof(PartScreenshot),
                 })
            OnPropertyChanged(n);
    }

    [RelayCommand]
    private async Task ChangeDesignOptions() => await ChooseDesignOptions();

    /// <summary>
    /// Shows the list and remembers the choice. Cancelled: the previous choice
    /// stays - if there was none, the item is unchecked again. Nothing chosen:
    /// item unchecked.
    /// </summary>
    private async Task ChooseDesignOptions()
    {
        if (_designPicking) return;
        _designPicking = true;
        try
        {
            var entries = DesignEntries();
            var before = ChosenDesignOptions.Count > 0 ? ChosenDesignOptions.ToList() : DesignDefaults();
            List<DesignOption>? picked = null;
            if (PickDesignOptions is not null) picked = await PickDesignOptions(entries, IsRestoreMode, before);
            else if (GetMainWindow() is { } win) picked = await DesignSelectionDialog.Show(win, entries, IsRestoreMode, before);
            if (picked is null)
            {
                if (ChosenDesignOptions.Count == 0) SelDesignDesktop = false;
                return;
            }
            // Only what can be chosen here.
            var offered = entries.Where(e => e.Available).Select(e => e.Option).ToHashSet();
            // Desktop icons on their own or with Public and Default: only one of the two.
            picked = DesignOptions.OneOfIcons(picked.Where(offered.Contains)).OrderBy(o => o).ToList();
            if (picked.Count == 0)
            {
                _designChosen = null;
                SelDesignDesktop = false;
                return;
            }
            _designChosen = picked;
            SelDesignDesktop = true;
            var names = DesignOptions.Names(picked, Tr);
            Log(IsRestoreMode
                ? Tr($"[INFO] Vorgemerkt - Design & Desktop: {names}. Wiederhergestellt wird mit \"Ausgewählte Aktionen starten\".",
                     $"[INFO] Selected - design & desktop: {names}. They are restored with \"Start selected actions\".")
                : Tr($"[INFO] Vorgemerkt - Design & Desktop: {names}. Gesichert wird mit \"Ausgewählte Aktionen starten\".",
                     $"[INFO] Selected - design & desktop: {names}. They are backed up with \"Start selected actions\"."));
        }
        finally
        {
            _designPicking = false;
            NotifyDesignOptions();
            ScheduleAutoStorageCheck();
        }
    }

    partial void OnSelDesignDesktopChanged(bool value)
    {
        if (value && ChosenDesignOptions.Count == 0 && !_designPicking)
            // Only after the click: if the box is unchecked again by then, no list.
            Dispatcher.UIThread.Post(async () => { if (SelDesignDesktop && ChosenDesignOptions.Count == 0) await ChooseDesignOptions(); });
        else if (!value) _designChosen = null;
        NotifyDesignOptions();
        ScheduleAutoStorageCheck();
    }

    // ---- Availability of the items ----
    //
    // Backup: program backups are locked if the program is not set up for the
    // selected user. Restore: every item the selected backup does not contain
    // is locked. The reason is in the tooltip of the locked item. The rules
    // live in AppCatalog.
    private readonly System.Collections.Generic.Dictionary<BackupItem, (string De, string En)?> _blocked = new();
    private string? _operaFinds;

    private bool IsAvailable(BackupItem p) => !_blocked.TryGetValue(p, out var g) || g is null;
    private string? Reason(BackupItem p) => _blocked.TryGetValue(p, out var g) && g is { } x ? Tr(x.De, x.En) : null;

    public bool EnUser        => UiEnabled && IsAvailable(BackupItem.Profile);
    public bool EnAppData     => UserOptionsEnabled && IsAvailable(BackupItem.AppData);
    public bool EnCloud       => UserOptionsEnabled && IsAvailable(BackupItem.Cloud);
    public bool EnFirefox     => UiEnabled && IsAvailable(BackupItem.Firefox);
    public bool EnEdge        => UiEnabled && IsAvailable(BackupItem.Edge);
    public bool EnChrome      => UiEnabled && IsAvailable(BackupItem.Chrome);
    public bool EnBrave       => UiEnabled && IsAvailable(BackupItem.Brave);
    public bool EnOpera       => UiEnabled && IsAvailable(BackupItem.Opera);
    public bool EnThunderbird => UiEnabled && IsAvailable(BackupItem.Thunderbird);
    public bool EnWinget      => UiEnabled && IsAvailable(BackupItem.Winget);
    public bool EnWlan        => UiEnabled && IsAvailable(BackupItem.Wlan);
    public bool EnPrinter     => UiEnabled && IsAvailable(BackupItem.Printer);
    public bool EnDesignDesktop => UiEnabled && (IsAvailable(BackupItem.Design) || IsAvailable(BackupItem.DesktopShot));
    public bool EnDrive    => UiEnabled && IsAvailable(BackupItem.Drive);
    public bool EnFonts    => UiEnabled && IsAvailable(BackupItem.Fonts);

    public string? TipUser        => Reason(BackupItem.Profile);
    public string? TipAppData     => Reason(BackupItem.AppData);
    public string? TipCloud       => Reason(BackupItem.Cloud);
    public string? TipFirefox     => Reason(BackupItem.Firefox);
    public string? TipEdge        => Reason(BackupItem.Edge);
    public string? TipChrome      => Reason(BackupItem.Chrome);
    public string? TipBrave       => Reason(BackupItem.Brave);
    public string? TipThunderbird => Reason(BackupItem.Thunderbird);
    public string? TipWinget      => Reason(BackupItem.Winget);
    public string? TipWlan        => Reason(BackupItem.Wlan);
    public string? TipPrinter     => Reason(BackupItem.Printer);
    // Also when available: what happens when checking it, or what is
    // pre-selected.
    public string? TipDrive    => Reason(BackupItem.Drive)
        ?? (_driveFoldersChosen.Count > 0
            ? Tr($"Vorgemerkt: {string.Join(", ", _driveFoldersChosen.Select(e => e.Name))}. Ändern über den Knopf rechts.",
                 $"Selected: {string.Join(", ", _driveFoldersChosen.Select(e => e.Name))}. Change with the button on the right.")
            : IsRestoreMode
            ? Tr($"Beim Anhaken erscheint die Liste der gesicherten Ordner zum Vormerken. Zurückgeschrieben nach {DriveFolders.Root} wird mit \"Ausgewählte Aktionen starten\"; was dort schon liegt, wird ergänzt.",
                 $"When ticked, the list of the backed-up folders appears for selection. They are written back to {DriveFolders.Root} with \"Start selected actions\"; anything already there is added to.")
            : Tr($"Beim Anhaken erscheint die Liste der Ordner unter {DriveFolders.Root} (etwa Daten, Scans) zum Vormerken. Gesichert wird mit \"Ausgewählte Aktionen starten\". Die Windows-Ordner (Windows, Programme, Benutzer …) sind in der Liste ausgeblendet.",
                 $"When ticked, the list of the folders under {DriveFolders.Root} (such as data or scans) appears for selection. They are backed up with \"Start selected actions\". The Windows folders (Windows, Program Files, Users …) are hidden in the list."));
    // Also when available: everything that belongs to it.
    // Also when available: what belongs to it - on restore, how many are in the backup.
    public string? TipFonts => Reason(BackupItem.Fonts)
        ?? (IsRestoreMode && DesignOptions.Held(DesignOption.Fonts, DesignSettings.Load(BackupPath), false, Tr) is { } held
            ? Tr($"In der Sicherung: {held}. Sie werden für alle Benutzer installiert, schon vorhandene bleiben unangetastet.",
                 $"In the backup: {held}. They are installed for all users, fonts already there stay untouched.")
            : DesignOptions.Tip(DesignOption.Fonts, Tr));
    // Also when available: what is pre-selected, or everything that belongs to it.
    public string? TipDesignDesktop => !IsAvailable(BackupItem.Design) && !IsAvailable(BackupItem.DesktopShot)
        ? Tr("Die gewählte Sicherung enthält weder Design noch Desktop-Symbole oder Screenshot.", "The selected backup contains neither design nor desktop icons or a screenshot.")
        : ChosenDesignOptions.Count > 0
            ? Tr($"Vorgemerkt: {DesignOptions.Names(ChosenDesignOptions, Tr)}. Ändern über den Knopf rechts.",
                 $"Selected: {DesignOptions.Names(ChosenDesignOptions, Tr)}. Change with the button on the right.")
            : Tr("Wie der Arbeitsplatz aussieht: Design (Hintergrund, Farben, Akzentfarbe, Mauszeiger, Taskleiste, Start, Ordneroptionen), die Lage der Desktop-Symbole, die angehefteten Taskleisten-Symbole und auf Wunsch ein Foto des Desktops. "
                 + "Beim Anhaken erscheint die Liste zum Auswählen; los geht es mit \"Ausgewählte Aktionen starten\".",
                 "How the workspace looks: design (wallpaper, colors, accent color, pointer, taskbar, Start, folder options), where the desktop icons are, the icons pinned to the taskbar and, if wanted, a picture of the desktop. "
                 + "When ticked, the list appears for selection; it starts with \"Start selected actions\".");
    // For Opera also when available: which editions were found.
    public string? TipOpera => Reason(BackupItem.Opera)
        ?? (_operaFinds is null ? null : Tr($"Gefunden: {_operaFinds}", $"Found: {_operaFinds}"));

    /// <summary>Re-evaluates all items and unchecks the locked ones.</summary>
    private void CheckAvailability()
    {
        var backup = IsRestoreMode ? AppCatalog.ForRestore(BackupPath) : null;
        foreach (var p in Enum.GetValues<BackupItem>())
            _blocked[p] = backup is not null ? backup[p] : AppCatalog.ForBackup(p, SourcePath);

        // Which Opera editions exist where we are reading right now?
        var operaLocation = IsRestoreMode
            ? (string.IsNullOrWhiteSpace(BackupPath) ? null : Path.Combine(BackupPath, AppCatalog.Opera.BackupFolder))
            : (string.IsNullOrWhiteSpace(SourcePath) ? null : AppCatalog.PathIn(SourcePath, AppCatalog.Opera.Rel));
        var finds = operaLocation is null ? new System.Collections.Generic.List<string>() : AppCatalog.Opera.Variants(operaLocation);
        _operaFinds = finds.Count == 0 ? null : string.Join(", ", finds.Select(AppCatalog.Opera.DisplayName));

        // Design & Desktop: which desktop parts are in the backup? When backing up,
        // all of them exist. The list offers only these (see DesignEntries).
        _hasScreenshot = _hasIcons = _hasShared = _hasPins = true;
        if (IsRestoreMode && !string.IsNullOrWhiteSpace(BackupPath) && Directory.Exists(BackupPath))
        {
            _hasScreenshot = AppCatalog.HasDesktopScreenshot(BackupPath);
            _hasIcons = AppCatalog.HasIconPositions(BackupPath);
            _hasShared = AppCatalog.HasSharedDesktops(BackupPath);
            _hasPins = AppCatalog.HasPinnedPrograms(BackupPath);
        }

        // What is locked cannot stay selected.
        if (!IsAvailable(BackupItem.Profile)) SelUser = false;
        if (!IsAvailable(BackupItem.AppData)) SelUserAppData = false;
        if (!IsAvailable(BackupItem.Cloud)) SelUserCloud = false;
        if (!IsAvailable(BackupItem.Firefox)) SelFirefox = false;
        if (!IsAvailable(BackupItem.Edge)) SelEdge = false;
        if (!IsAvailable(BackupItem.Chrome)) SelChrome = false;
        if (!IsAvailable(BackupItem.Brave)) SelBrave = false;
        if (!IsAvailable(BackupItem.Opera)) SelOpera = false;
        if (!IsAvailable(BackupItem.Thunderbird)) SelThunderbird = false;
        if (!IsAvailable(BackupItem.Winget)) SelWinget = false;
        if (!IsAvailable(BackupItem.Wlan)) SelWlan = false;
        if (!IsAvailable(BackupItem.Printer)) SelPrinter = false;
        if (!IsAvailable(BackupItem.Design) && !IsAvailable(BackupItem.DesktopShot)) SelDesignDesktop = false;
        if (!IsAvailable(BackupItem.Drive)) SelDrive = false;
        if (!IsAvailable(BackupItem.Fonts)) SelFonts = false;

        NotifyItemsChanged();
    }

    private void NotifyItemsChanged()
    {
        foreach (var n in new[]
                 {
                     nameof(EnUser), nameof(EnAppData), nameof(EnCloud), nameof(EnFirefox), nameof(EnEdge),
                     nameof(EnChrome), nameof(EnBrave), nameof(EnOpera), nameof(EnThunderbird), nameof(EnWinget),
                     nameof(EnWlan), nameof(EnPrinter), nameof(EnDesignDesktop), nameof(EnDrive), nameof(EnFonts),
                     nameof(TipUser), nameof(TipAppData), nameof(TipCloud), nameof(TipFirefox), nameof(TipEdge),
                     nameof(TipChrome), nameof(TipBrave), nameof(TipOpera), nameof(TipThunderbird), nameof(TipWinget),
                     nameof(TipWlan), nameof(TipPrinter), nameof(TipDesignDesktop), nameof(TipDrive), nameof(TipFonts),
                 })
            OnPropertyChanged(n);
    }

    // ---- Mode: false = backup, true = restore ----
    [ObservableProperty] private bool _isRestoreMode;

    public bool IsBackupMode
    {
        get => !IsRestoreMode;
        set { if (value) IsRestoreMode = false; }
    }

    partial void OnIsRestoreModeChanged(bool value)
    {
        OnPropertyChanged(nameof(IsBackupMode));
        // Update labels that depend on the mode.
        OnPropertyChanged(nameof(TgUserAppData));
        OnPropertyChanged(nameof(TgUserCloud));
        OnPropertyChanged(nameof(TgWinget));
        OnPropertyChanged(nameof(TgWlan));
        OnPropertyChanged(nameof(TgPrinter));
        OnPropertyChanged(nameof(TgDesignDesktop));
        OnPropertyChanged(nameof(TgDrive));
        OnPropertyChanged(nameof(TgFonts));
        // The choice only applies to the direction it was made for.
        SelDrive = false;
        SelDesignDesktop = false;
        _profileLeftOut = new(StringComparer.OrdinalIgnoreCase);
        NotifyProfileFolders();
        OnPropertyChanged(nameof(OwnFolderToggleEnabled));
        ShowTarget();
        CheckAvailability();
        ScheduleAutoStorageCheck();
    }

    // Mode-dependent labels for the special items.
    public string TgWinget => IsRestoreMode
        ? Tr("Programme installieren (Winget)", "Install programs (winget)")
        : Tr("Programme exportieren (Winget)", "Export programs (winget)");
    public string TgWlan => IsRestoreMode
        ? Tr("WLAN Profile importieren", "Import WiFi profiles")
        : Tr("WLAN Profile exportieren", "Export WiFi profiles");
    public string TgPrinter => IsRestoreMode
        ? Tr("Drucker & Treiber wiederherstellen", "Restore printers & drivers")
        : Tr("Drucker & Treiber sichern", "Back up printers & drivers");
    public string TgFonts => IsRestoreMode
        ? Tr("Schriftarten wiederherstellen", "Restore fonts")
        : Tr("Schriftarten sichern", "Back up fonts");
    public string TgDrive => IsRestoreMode
        ? Tr($"Ordner unter {DriveFolders.Root} wiederherstellen", $"Restore folders under {DriveFolders.Root}")
        : Tr($"Ordner unter {DriveFolders.Root} sichern", $"Back up folders under {DriveFolders.Root}");
    public string TgDesignDesktop => IsRestoreMode
        ? Tr("Design & Desktop wiederherstellen", "Restore design & desktop")
        : Tr("Design & Desktop sichern", "Back up design & desktop");

    // ---- Hooks for the tests (tests/DaSiGuiTests) ----

    /// <summary>Replaces the selection of the profile's folders - null: the selection window.</summary>
    internal Func<IReadOnlyList<ProfileFolders.Entry>, bool, IReadOnlyCollection<string>, Task<HashSet<string>?>>? PickProfileFolders { get; set; }

    /// <summary>Replaces the selection of folders under C:\ - null: the selection window.</summary>
    internal Func<IReadOnlyList<DriveFolders.Entry>, bool, IReadOnlyCollection<string>, Task<List<DriveFolders.Entry>?>>? PickDriveFolders { get; set; }

    /// <summary>Replaces the selection of the design options - null: the selection window.</summary>
    internal Func<IReadOnlyList<DesignOptions.Entry>, bool, IReadOnlyCollection<DesignOption>, Task<List<DesignOption>?>>? PickDesignOptions { get; set; }

    /// <summary>Replaces the system's folder dialog - null: the real one.</summary>
    internal Func<string, Task<string?>>? FolderDialog { get; set; }

    /// <summary>Opens an address in the browser.</summary>
    internal Func<string, bool> OpenUrl { get; set; } = SystemHelpers.Open;

    /// <summary>The services behind the UI - for the winget fake and the image viewer.</summary>
    internal WingetService Winget => _winget;
    internal BackupService Backup => _backup;

    public MainWindowViewModel()
    {
        _runner = new ProcessRunner(_cancel);
        _backup = new BackupService(_runner, _cancel, Log);
        // Mirror file progress from the backup into the display.
        _backup.OnFilesProgress = count =>
        {
            var baseText = _currentActionText;
            Dispatcher.UIThread.Post(() =>
                ProgressText = string.IsNullOrEmpty(baseText)
                    ? Tr($"{count} Dateien kopiert...", $"{count} files copied...")
                    : Tr($"{baseText}  -  {count} Dateien", $"{baseText}  -  {count} files"));
        };
        _winget = new WingetService(_runner, _cancel, Log);
        _backup.Winget = _winget;

        if (DebugLog.Active) PropertyChanged += (_, e) => RecordState(e.PropertyName);

        // Take the language from the Windows display language (fallback: German).
        // Sets Localizer directly, so the welcome text matches right away.
        var lang = SystemHelpers.GetWindowsLanguage();
        _isEnglish = lang == "en";
        _selectedLanguageIndex = _isEnglish ? 1 : 0;
        Localizer.I.Lang = _isEnglish ? AppLang.En : AppLang.De;

        // Take light/dark mode from Windows.
        _isLightTheme = SystemHelpers.IsWindowsLightTheme();
        var app = Avalonia.Application.Current;
        if (app is not null)
            app.RequestedThemeVariant = _isLightTheme
                ? Avalonia.Styling.ThemeVariant.Light
                : Avalonia.Styling.ThemeVariant.Dark;

        // Show the welcome text in the (now set) language.
        _logBuffer.Append(InitialLogText());
        LogText = _logBuffer.ToString();

        // Load user profiles for the quick selection.
        foreach (var p in SystemHelpers.GetUserProfiles()) UserProfiles.Add(p);

        _ = CheckForUpdatesAsync();
    }

    // ---- Toggle labels ----
    partial void OnDetailedLoggingChanged(bool value)
    {
        OnPropertyChanged(nameof(LoggingLabel));
        // When switching ON, point out the performance impact: both in the log and
        // as a message on screen.
        if (value)
        {
            var msg = Tr("Detailliertes Log ist aktiv. Das erzeugt sehr viele Zeilen und kann die Geschwindigkeit spürbar verringern.",
                         "Detailed logging is on. It produces a lot of output and can noticeably slow things down.");
            Log(Tr("[HINWEIS] ", "[NOTE] ") + msg);
            // Trigger the dialog without blocking (the handler is synchronous).
            Dispatcher.UIThread.Post(async () =>
                await ShowInfo(Tr("Hinweis", "Notice"), msg));
        }
    }

    /// <summary>
    /// Error lines of the action currently running.
    ///
    /// Why via the log: the services do not throw on failure, they write
    /// "[FEHLER] ..." and return normally. So the queue used to count only
    /// exceptions as errors - a failed robocopy (code 16), a missing backup
    /// folder or a winget that would not start ended up as [OK] in the summary
    /// AND in the log file in the backup target. Precisely the file that proves
    /// a backup ran then reported success.
    ///
    /// In this program the log is the one channel through which every service
    /// reports errors - every place uses "[FEHLER]" or "[ERROR]" for it. Lines
    /// from robocopy's own output ("FEHLER 5 (0x00000005) ...") carry no square
    /// brackets and do not count; if robocopy really fails, the service reports
    /// the exit code itself anyway.
    /// </summary>
    private int _actionErrors;

    /// <summary>
    /// For the debug log: what the window shows at the moment - busy or free,
    /// the progress line, the paths, language and theme. The progress line
    /// (file counter of a copy) at most once per second.
    /// </summary>
    internal void RecordState(string? name)
    {
        var (value, interval) = name switch
        {
            nameof(UiEnabled)             => (UiEnabled ? "ja" : "nein", TimeSpan.Zero),
            nameof(IsActionRunning)       => (IsActionRunning ? "ja" : "nein", TimeSpan.Zero),
            nameof(ProgressText)          => (ProgressText, TimeSpan.FromSeconds(1)),
            nameof(IsRestoreMode)         => (IsRestoreMode ? "Wiederherstellen" : "Sichern", TimeSpan.Zero),
            nameof(SourcePath)            => (SourcePath, TimeSpan.Zero),
            nameof(BackupPath)            => (BackupPath, TimeSpan.Zero),
            nameof(SelectedProfile)       => (SelectedProfile ?? "", TimeSpan.Zero),
            nameof(StorageInfo)           => (StorageInfo, TimeSpan.Zero),
            nameof(DetailedLogging)       => (DetailedLogging ? "an" : "aus", TimeSpan.Zero),
            nameof(UpdateAvailable)       => (UpdateAvailable ? "ja" : "nein", TimeSpan.Zero),
            // -1 while the selection changes - then only the number.
            nameof(SelectedLanguageIndex) => (SelectedLanguageIndex >= 0 && SelectedLanguageIndex < Languages.Count
                                                  ? Languages[SelectedLanguageIndex] : SelectedLanguageIndex.ToString(), TimeSpan.Zero),
            nameof(IsLightTheme)          => (IsLightTheme ? "hell" : "dunkel", TimeSpan.Zero),
            _                             => ((string?)null, TimeSpan.Zero)
        };
        if (value is not null) DebugLog.State(name!, value, interval);
    }

    private void Log(string text)
    {
        if (ActionOutcome.IsErrorLine(text)) System.Threading.Interlocked.Increment(ref _actionErrors);
        // The same line into the debug log - a percentage only as a state, at most once a second.
        if (ActionOutcome.IsProgressLine(text)) DebugLog.State("Fortschritt", text.Trim(), TimeSpan.FromSeconds(1));
        else DebugLog.Write("Protokoll", text.Trim('\r', '\n'));

        string snapshot;
        lock (_logLock)
        {
            _logUntouched = false;   // from now on the history is kept
            _logBuffer.Append(text).Append("\r\n");
            // Progress lines only in the window, not in the log file.
            if (_runLog is not null && _runLog.Length < RunLogLimit && !ActionOutcome.IsProgressLine(text))
            {
                _runLog.Append(text).Append("\r\n");
                if (_runLog.Length >= RunLogLimit)
                    _runLog.Append(Tr("... [PROTOKOLL HIER ABGESCHNITTEN] ...\r\n", "... [LOG CUT OFF HERE] ...\r\n"));
            }
            if (_logBuffer.Length > 40000)
            {
                var keep = _logBuffer.ToString(_logBuffer.Length - 30000, 30000);
                _logBuffer.Clear();
                _logBuffer.Append(Tr("... [LOG GEKUERZT] ...\r\n", "... [LOG TRUNCATED] ...\r\n")).Append(keep);
            }
            snapshot = _logBuffer.ToString();
        }
        Dispatcher.UIThread.Post(() => LogText = snapshot);
    }

    // ---------------------------------------------------------------- Commands

    [RelayCommand]
    private async Task CheckStorage() => await RunStorageCheck(showPopup: true);

    // Collects the relative profile paths of the selected browser/mail items.
    private System.Collections.Generic.List<string> SelectedProfileRelPaths()
    {
        var list = new System.Collections.Generic.List<string>();
        if (SelFirefox)     list.Add(AppCatalog.Firefox.ProfileRel);
        if (SelEdge)        list.Add(AppCatalog.Edge.ProfileRel);
        if (SelChrome)      list.Add(AppCatalog.Chrome.ProfileRel);
        if (SelBrave)       list.Add(AppCatalog.Brave.ProfileRel);
        if (SelOpera)       list.Add(AppCatalog.Opera.Rel);
        if (SelThunderbird) list.Add(AppCatalog.Thunderbird.ProfileRel);
        return list;
    }

    // Collects the names of the backup subfolders/files of the selected items
    // - for the size calculation in restore mode.
    private System.Collections.Generic.List<string> SelectedBackupSubdirs()
    {
        var list = new System.Collections.Generic.List<string>();
        if (SelUser)        list.Add(BackupFolders.Profile);
        if (SelFirefox)     list.Add(AppCatalog.Firefox.BackupFolder);
        if (SelEdge)        list.Add(AppCatalog.Edge.BackupFolder);
        if (SelChrome)      list.Add(AppCatalog.Chrome.BackupFolder);
        if (SelBrave)       list.Add(AppCatalog.Brave.BackupFolder);
        if (SelOpera)       list.Add(AppCatalog.Opera.BackupFolder);
        if (SelThunderbird) list.Add(AppCatalog.Thunderbird.BackupFolder);
        if (SelWlan)        list.Add(BackupFolders.Wifi);
        if (SelPrinter)     list.Add(BackupFolders.Printers);
        // Design\Schriftarten: the fonts' place up to 1.3.5 Beta 3 - inside Design.
        if (SelDesignDesktop && PartDesign) { list.Add(BackupFolders.LegacyWallpaper); list.Add(DesignSettings.FolderName); }
        else if (SelFonts) list.Add(Path.Combine(DesignSettings.FolderName, UserFonts.FolderName));
        if (SelFonts) list.Add(BackupFolders.Fonts);
        // With the desktop's files, if they were backed up without the profile -
        // and the folders of their own since 1.3.5 Beta 4.
        if (SelDesignDesktop && PartIcons) { list.Add(DesktopIcons.FolderName); list.Add(BackupFolders.SharedDesktops); list.Add(BackupFolders.PinnedPrograms); }
        // The winget list is just a small text file; negligible.
        return list;
    }

    /// <summary>
    /// Cancellation for the size calculation currently running, and whether it
    /// has to run again afterwards with the selection changed in the meantime.
    ///
    /// A second call during a running calculation used to simply return. If
    /// AppData was checked during the seconds a large profile takes, it was
    /// never included - the display showed the size WITHOUT AppData, and the
    /// space needed was underestimated. The two extra options in particular
    /// change the size the most.
    /// </summary>
    private System.Threading.CancellationTokenSource? _storageWalkCts;
    private bool _storageRecheck;
    private bool _storageRecheckPopup;

    private async Task RunStorageCheck(bool showPopup)
    {
        if (StorageChecking)
        {
            _storageRecheck = true;
            _storageRecheckPopup |= showPopup;
            _storageWalkCts?.Cancel();
            return;
        }
        if (string.IsNullOrWhiteSpace(BackupPath))
        {
            SetStorageInfo("Bitte zuerst ein Backup-Ziel/-Quelle festlegen.",
                           "Please set a backup target/source first.");
            StorageStatus = 2;
            StorageInfoVisible = true;
            return;
        }

        StorageChecking = true;
        StorageStatus = 0;
        SetStorageInfo("Berechne Datenmenge...", "Calculating data size...");
        StorageInfoVisible = true;

        var walkCts = new System.Threading.CancellationTokenSource();
        _storageWalkCts = walkCts;
        var ct = walkCts.Token;

        try
        {
            var backupPath = BackupPath;
            var sourcePath = SourcePath;
            bool restore = IsRestoreMode;
            bool selUser = SelUser;
            bool selAppData = SelUserAppData;
            bool selCloud = SelUserCloud;
            var leftOut = _profileLeftOut.ToList();
            var relPaths = SelectedProfileRelPaths();
            var restoreSubdirs = SelectedBackupSubdirs(); // restore only
            // Folders under C:\: for a backup the folders themselves, for a restore their copy in the backup.
            var drive = SelDrive ? _driveFoldersChosen.Select(e => e.Path).ToList() : new List<string>();

            var (dataSize, free) = await Task.Run(() =>
            {
                long size = 0;
                if (restore)
                {
                    // Restore: sum up only the SELECTED backup subfolders (not the whole
                    // backup folder).
                    foreach (var sub in restoreSubdirs)
                    {
                        var full = System.IO.Path.Combine(backupPath, sub);
                        // For the user profile, the same excludes as for the restore itself:
                        // unchecked, AppData and the cloud folders stay out - then they do not
                        // count here either.
                        if (sub == BackupFolders.Profile && System.IO.Directory.Exists(full))
                            size += SystemHelpers.GetDirectorySize(full,
                                        ProfileExcludes.Build(full, selAppData, selCloud, leftOut), ct);
                        else if (System.IO.Directory.Exists(full))
                            size += SystemHelpers.GetDirectorySize(full, ct: ct);
                        else if (System.IO.File.Exists(full))
                        {
                            try { size += new System.IO.FileInfo(full).Length; } catch { }
                        }
                    }
                    // Without the profile: AppData and cloud folders from the backup on their own.
                    if (!selUser)
                    {
                        var profileBackup = System.IO.Path.Combine(backupPath, BackupFolders.Profile);
                        var appData = System.IO.Path.Combine(profileBackup, "AppData");
                        if (selAppData && System.IO.Directory.Exists(appData))
                            size += SystemHelpers.GetDirectorySize(appData, ct: ct);
                        if (selCloud)
                            foreach (var cloud in CloudProviders.Detect(profileBackup))
                                size += SystemHelpers.GetDirectorySize(cloud.Path, ct: ct);
                    }
                    foreach (var folder in drive)
                        if (System.IO.Directory.Exists(folder)) size += SystemHelpers.GetDirectorySize(folder, ct: ct);
                    var restoreTarget = string.IsNullOrWhiteSpace(sourcePath) ? backupPath : sourcePath;
                    return (size, SystemHelpers.GetFreeSpace(restoreTarget));
                }
                else
                {
                    // Backup: sum of ALL selected sources.
                    if (selUser && !string.IsNullOrWhiteSpace(sourcePath))
                        size += SystemHelpers.GetDirectorySize(sourcePath,
                                    BackupService.GetProfileExcludes(sourcePath, selAppData, selCloud, leftOut), ct);

                    // Without the profile: AppData (without caches) and cloud folders on their own.
                    if (!selUser && !string.IsNullOrWhiteSpace(sourcePath))
                    {
                        var appData = System.IO.Path.Combine(sourcePath, "AppData");
                        if (selAppData && System.IO.Directory.Exists(appData))
                            size += SystemHelpers.GetDirectorySize(appData,
                                        ProfileExcludes.Build(sourcePath, includeAppData: true, includeCloud: true), ct);
                        if (selCloud)
                            foreach (var cloud in CloudProviders.Detect(sourcePath))
                                size += SystemHelpers.GetDirectorySize(cloud.Path, ct: ct);
                    }

                    // Add the browser/mail profiles one by one.
                    if (!string.IsNullOrWhiteSpace(sourcePath))
                    {
                        foreach (var rel in relPaths)
                        {
                            var full = System.IO.Path.Combine(sourcePath, rel);
                            if (System.IO.Directory.Exists(full))
                                size += SystemHelpers.GetDirectorySize(full, ct: ct);
                        }
                    }
                    foreach (var folder in drive)
                        if (System.IO.Directory.Exists(folder)) size += SystemHelpers.GetDirectorySize(folder, ct: ct);
                    return (size, SystemHelpers.GetFreeSpace(backupPath));
                }
            }, ct);

            var margin = (long)(dataSize * 0.10); // 10% safety margin
            var needed = dataSize + margin;

            var sizeStr = SystemHelpers.FormatBytes(dataSize);
            var freeStr = SystemHelpers.FormatBytes(free);
            string? popupMsg = null;

            if (free < 0)
            {
                SetStorageInfo($"Datenmenge: ca. {sizeStr}  |  Freier Platz: nicht ermittelbar",
                               $"Data size: ~{sizeStr}  |  Free space: unavailable");
                StorageStatus = 2;
            }
            else if (free < needed)
            {
                var missing = SystemHelpers.FormatBytes(needed - free);
                SetStorageInfo($"WARNUNG: Datenmenge ca. {sizeStr}, aber nur {freeStr} frei. Es fehlen ca. {missing} (inkl. 10% Reserve).",
                               $"WARNING: Data size ~{sizeStr}, but only {freeStr} free. About {missing} short (incl. 10% margin).");
                StorageStatus = 3;
                Log(Tr($"[WARNUNG] Speicher reicht möglicherweise nicht: ca. {sizeStr} Daten, {freeStr} frei.",
                       $"[WARNING] Storage may be insufficient: ~{sizeStr} data, {freeStr} free."));
                popupMsg = Tr($"Der Speicher am Ziel reicht möglicherweise nicht aus.\n\nBenötigt (inkl. 10% Reserve): ca. {SystemHelpers.FormatBytes(needed)}\nFrei: {freeStr}\nEs fehlen ca. {missing}.",
                              $"The target may not have enough free space.\n\nNeeded (incl. 10% margin): ~{SystemHelpers.FormatBytes(needed)}\nFree: {freeStr}\nAbout {missing} short.");
            }
            else if (free < needed * 1.5)
            {
                SetStorageInfo($"Datenmenge ca. {sizeStr}, {freeStr} frei - passt, aber knapp.",
                               $"Data size ~{sizeStr}, {freeStr} free - fits, but tight.");
                StorageStatus = 2;
                popupMsg = Tr($"Der Speicher am Ziel reicht, ist aber knapp.\n\nDatenmenge: ca. {sizeStr}\nFrei: {freeStr}",
                              $"The target has enough space, but it is tight.\n\nData size: ~{sizeStr}\nFree: {freeStr}");
            }
            else
            {
                var afterStr = SystemHelpers.FormatBytes(free - dataSize);
                SetStorageInfo($"Datenmenge ca. {sizeStr}, {freeStr} frei. Danach noch ca. {afterStr} frei.",
                               $"Data size ~{sizeStr}, {freeStr} free. About {afterStr} left afterwards.");
                StorageStatus = 1;
            }
            StorageInfoVisible = true;

            // Popup for yellow/red - but only when asked for (manual check), so the
            // automatic calculation does not keep opening windows.
            if (showPopup && popupMsg != null)
                await ShowInfo(Tr("Speicherplatz", "Storage"), popupMsg);
        }
        catch (OperationCanceledException)
        {
            // The selection changed - the recalculation follows in finally.
        }
        catch (Exception ex)
        {
            SetStorageInfo($"Größenberechnung fehlgeschlagen: {ex.Message}",
                           $"Size calculation failed: {ex.Message}");
            StorageStatus = 2;
        }
        finally
        {
            StorageChecking = false;
            if (ReferenceEquals(_storageWalkCts, walkCts)) _storageWalkCts = null;
            walkCts.Dispose();
        }

        if (_storageRecheck)
        {
            var popup = _storageRecheckPopup;
            _storageRecheck = false;
            _storageRecheckPopup = false;
            await RunStorageCheck(popup);
        }
    }

    [RelayCommand]
    private void ClearLog()
    {
        lock (_logLock)
        {
            _logBuffer.Clear();
            _logUntouched = true;
            DebugLog.Write("Protokoll", "(Protokoll im Fenster geleert)");
            var snapshot = "";
            Dispatcher.UIThread.Post(() => LogText = snapshot);
        }
    }

    // ---- Light/dark mode ----
    [ObservableProperty] private bool _isLightTheme;

    public string ThemeIcon => IsLightTheme ? "\u2600" : "\u263D"; // sun / moon

    [RelayCommand]
    private void ToggleTheme()
    {
        IsLightTheme = !IsLightTheme;
    }

    partial void OnIsLightThemeChanged(bool value)
    {
        OnPropertyChanged(nameof(ThemeIcon));
        var app = Avalonia.Application.Current;
        if (app is not null)
            app.RequestedThemeVariant = value
                ? Avalonia.Styling.ThemeVariant.Light
                : Avalonia.Styling.ThemeVariant.Dark;
    }

    [RelayCommand]
    private void ToggleLogging() => DetailedLogging = !DetailedLogging;

    [RelayCommand]
    private void ClearPaths()
    {
        SourcePath = "";
        _targetBase = "";
        BackupPath = "";
        Log(Tr(">> Pfade wurden geleert.", ">> Paths cleared."));
    }

    [RelayCommand]
    private async Task SelectSource()
    {
        var folder = await PickFolder(Tr("Quell-Benutzerprofil auswählen (z.B. C:\\Users\\Name)",
                                         "Select source user profile (e.g. C:\\Users\\Name)"));
        if (folder != null) SourcePath = folder;
    }

    [RelayCommand]
    private async Task SelectBackup()
    {
        var folder = await PickFolder(Tr("Backup Basis-Verzeichnis auswählen", "Select backup base directory"));
        if (folder == null) return;
        if (SystemHelpers.IsNtfsDrive(folder)) SetTarget(folder);
        else await ShowInfo(Tr("Fehler", "Error"),
            Tr("Das ausgewählte Laufwerk ist NICHT mit NTFS formatiert!\nRobocopy benötigt zwingend NTFS.",
               "The selected drive is NOT formatted as NTFS!\nRobocopy strictly requires NTFS."));
    }

    /// <summary>
    /// Warns before cloud folders are backed up or restored.
    ///
    /// The reason is not just the amount of data. Cloud folders often contain
    /// placeholder files that the provider only downloads on access - robocopy
    /// triggers that and pulls the entire online content onto the disk.
    /// Restoring takes the same path backwards: the client considers the files
    /// changed and uploads everything again, which causes conflicts in shared
    /// folders.
    /// </summary>
    /// <summary>
    /// "Desktop icons + taskbar" while the desktop's files are not backed up
    /// with the profile - the profile is not ticked, or the desktop lies in a
    /// cloud folder left out. The backup then copies them along, but some
    /// icons will not work after the restore. Said before the start, like
    /// battery mode: in a window and in the log.
    /// </summary>
    private async Task<bool> ConfirmDesktopWithoutProfileAsync()
    {
        var (source, backup, profile, appData, cloud) = (SourcePath, BackupPath, SelUser, SelUserAppData, SelUserCloud);
        var leftOut = _profileLeftOut.ToList();
        var (coverage, desktop) = await Task.Run(() => BackupService.DesktopCoverage(source, backup, profile, appData, cloud, leftOut));
        if (coverage == DesktopFiles.Coverage.InBackup) return true;

        bool noProfile = coverage == DesktopFiles.Coverage.ProfileNotBackedUp;
        Log(noProfile
            ? Tr("[HINWEIS] Das Windows-Benutzerprofil wird nicht gesichert - von den Desktop-Symbolen werden nur die Verknüpfungen mitgesichert, "
                 + "Ordner und Dateien auf dem Desktop nicht. Nach der Wiederherstellung funktionieren die Symbole teilweise nicht.",
                 "[NOTE] The Windows user profile is not backed up - of the desktop icons only the shortcuts are backed up, "
                 + "not the folders and files on the desktop. After the restore some icons will not work.")
            : Tr($"[HINWEIS] Der Desktop ({desktop}) liegt außerhalb des gesicherten Teils des Benutzerprofils - seine Verknüpfungen werden mit den Desktop-Symbolen gesichert, "
                 + "Ordner und Dateien darauf nicht.",
                 $"[NOTE] The desktop ({desktop}) lies outside the backed-up part of the user profile - its shortcuts are backed up with the desktop icons, "
                 + "not the folders and files on it."));
        var goOn = await ShowYesNo(
            noProfile ? Tr("Benutzerprofil wird nicht gesichert", "User profile is not backed up") : Tr("Desktop wird nicht mitgesichert", "Desktop is not included"),
            noProfile
                ? Tr($"\"{IconsLabel}\" ist ausgewählt, \"{TgUserProfile}\" aber nicht.\n\n"
                     + "Die Desktop-Symbole selbst sind Dateien und Verknüpfungen im Benutzerprofil. Ohne das Profil wären nur ihre Positionen "
                     + "in der Sicherung - das Tool sichert deshalb die Verknüpfungen vom Desktop mit.\n\n"
                     + "Ordner und Dateien auf dem Desktop (Dokumente, Bilder, Videos ...) werden NICHT gesichert - das macht nur die "
                     + $"Sicherung mit \"{TgUserProfile}\". Sie fehlen danach auf dem Desktop.\n\n"
                     + "Nach der Wiederherstellung funktionieren die Symbole außerdem teilweise nicht: Verknüpfungen auf Dokumente, Bilder, Downloads "
                     + "usw. im Benutzerprofil zeigen ins Leere, weil diese Daten nicht gesichert werden. Verknüpfungen auf Programme gehen wieder, "
                     + "sobald das Programm installiert ist.\n\nTrotzdem fortfahren?",
                     $"\"{IconsLabel}\" is selected, but \"{TgUserProfile}\" is not.\n\n"
                     + "The desktop icons themselves are files and shortcuts in the user profile. Without the profile only their positions would be "
                     + "in the backup - so the tool backs up the shortcuts from the desktop as well.\n\n"
                     + "Folders and files on the desktop (documents, pictures, videos ...) are NOT backed up - only the backup with "
                     + $"\"{TgUserProfile}\" does that. They will be missing from the desktop afterwards.\n\n"
                     + "After the restore, moreover, some icons will not work: shortcuts to documents, pictures, downloads etc. in the user profile "
                     + "point to nothing, because that data is not backed up. Shortcuts to programs work again once the program is installed.\n\n"
                     + "Continue anyway?")
                : Tr($"Der Desktop liegt außerhalb des gesicherten Teils des Benutzerprofils:\n{desktop}\n\n"
                     + "Das ist etwa so, wenn er in OneDrive liegt und die Cloud-Ordner nicht mitgesichert werden. "
                     + $"\"{IconsLabel}\" sichert die Verknüpfungen vom Desktop deshalb mit - Ordner und Dateien darauf nicht, "
                     + "die kommen nur mit dem Benutzerprofil bzw. den Cloud-Ordnern mit.\n\n"
                     + "Verknüpfungen auf Daten, die nicht gesichert werden, funktionieren nach der Wiederherstellung nicht.\n\nTrotzdem fortfahren?",
                     $"The desktop lies outside the backed-up part of the user profile:\n{desktop}\n\n"
                     + "This is the case, for instance, if it is in OneDrive and the cloud folders are not backed up. "
                     + $"\"{IconsLabel}\" therefore backs up the shortcuts from the desktop - not the folders and files on it, "
                     + "those only come along with the user profile or the cloud folders.\n\n"
                     + "Shortcuts to data that is not backed up will not work after the restore.\n\nContinue anyway?"));
        if (!goOn)
            Log(noProfile
                ? Tr($"[INFO] Start abgebrochen - bitte \"{TgUserProfile}\" mit anhaken oder \"{IconsLabel}\" abwählen.",
                     $"[INFO] Start cancelled - please tick \"{TgUserProfile}\" as well or untick \"{IconsLabel}\".")
                : Tr("[INFO] Start abgebrochen.", "[INFO] Start cancelled."));
        return goOn;
    }

    private async Task<bool> ConfirmCloudAsync()
    {
        // On restore, what matters is what is IN THE BACKUP - that is what gets
        // written back. This used to search the target profile; on a fresh
        // computer it has no cloud folders yet, and the prompt said "none
        // detected" while OneDrive was about to be restored.
        var location = IsRestoreMode ? Path.Combine(BackupPath, BackupFolders.Profile) : SourcePath;
        var found = CloudProviders.Detect(location);
        var list = found.Count > 0
            ? CloudProviders.Summarize(found)
            : Tr("keine erkannt", "none detected");

        // The real folder name makes it easier to see what is about to happen.
        var sampleName = found.Count > 0 ? Path.GetFileName(found[0].Path) : "OneDrive";
        var sample = CloudProviders.RestoredFolderName(sampleName);

        var question = IsRestoreMode
            ? Tr($"Cloud-Anbieter in der Sicherung: {list}\n\n"
                 + "Die Cloud-Ordner werden NICHT in die laufenden Cloud-Ordner zurückgeschrieben, sondern "
                 + $"daneben: \"{sampleName}\" landet in \"{sample}\". So lädt der Cloud-Client nichts "
                 + "doppelt hoch, und in geteilten Ordnern entstehen keine Konflikte. Was noch fehlt, lässt "
                 + "sich danach in Ruhe vergleichen und von Hand übernehmen.\n\n"
                 + "Das Zurückschreiben dauert entsprechend lange. Oft reicht es, den Cloud-Client auf dem "
                 + "neuen Rechner neu anzumelden - er holt die Daten dann selbst.\n\nTrotzdem fortfahren?",
                 $"Cloud providers in the backup: {list}\n\n"
                 + "The cloud folders are NOT restored into the live cloud folders but next to them: "
                 + $"\"{sampleName}\" goes to \"{sample}\". This way the cloud client does not upload "
                 + "anything twice and shared folders do not get conflicts. Anything still missing can be "
                 + "compared and copied over by hand afterwards.\n\n"
                 + "Restoring takes correspondingly long. Often it is enough to sign in to the cloud client "
                 + "on the new machine - it then fetches the data itself.\n\nContinue anyway?")
            : Tr($"Erkannte Cloud-Anbieter: {list}\n\n"
                 + "Das Mitsichern dauert sehr lange. Dateien, die nur online liegen, werden dabei "
                 + "vollständig heruntergeladen - das Backup kann dadurch um ein Vielfaches größer "
                 + "werden, als die Anzeige im Explorer vermuten lässt.\n\n"
                 + "Beim späteren Zurückschreiben landen sie neben den Cloud-Ordnern "
                 + $"(\"{sampleName}\" -> \"{sample}\"), damit der Cloud-Client nichts doppelt "
                 + "hochlädt.\n\nTrotzdem mitsichern?",
                 $"Detected cloud providers: {list}\n\n"
                 + "Including them takes a very long time. Files that exist only online are downloaded "
                 + "in full - the backup can therefore become many times larger than Explorer suggests.\n\n"
                 + "When restored later, they go next to the cloud folders "
                 + $"(\"{sampleName}\" -> \"{sample}\"), so the cloud client does not upload "
                 + "anything twice.\n\nInclude them anyway?");

        var goOn = await ShowYesNo(Tr("Cloud-Ordner", "Cloud folders"), question);
        if (!goOn)
            Log(Tr("[INFO] Start abgebrochen - Cloud-Ordner wurden nicht bestätigt.",
                   "[INFO] Start cancelled - cloud folders were not confirmed."));
        return goOn;
    }

    /// <summary>
    /// Warns before AppData is restored. Backing up AppData is harmless - it
    /// only becomes dangerous the other way round: it holds machine-bound data
    /// (licenses, device IDs, sessions) and files of running programs.
    /// </summary>
    private async Task<bool> ConfirmAppDataRestoreAsync()
    {
        var goOn = await ShowYesNo(
            Tr("AppData wiederherstellen", "Restore AppData"),
            Tr("AppData wird zurückgeschrieben.\n\n"
               + "ACHTUNG: In AppData liegen Einstellungen, die an den Rechner gebunden sind - "
               + "Lizenzen, Gerätekennungen und angemeldete Sitzungen. Auf einem anderen Rechner "
               + "oder über eine neuere Programmfassung geschrieben, können einzelne Programme "
               + "danach nicht mehr starten oder eine Neuanmeldung verlangen.\n\n"
               + "Schließe vorher alle Programme. Dateien, die gerade benutzt werden, werden "
               + "übersprungen.\n\nAppData wirklich wiederherstellen?",
               "AppData will be restored.\n\n"
               + "CAUTION: AppData holds settings tied to the machine - licences, device identifiers "
               + "and signed-in sessions. Written on a different machine, or over a newer version of a "
               + "program, individual programs may fail to start afterwards or ask you to sign in "
               + "again.\n\n"
               + "Close all programs first. Files that are in use will be skipped.\n\n"
               + "Really restore AppData?"));

        if (!goOn)
            Log(Tr("[INFO] Start abgebrochen - AppData-Wiederherstellung wurde nicht bestätigt.",
                   "[INFO] Start cancelled - AppData restore was not confirmed."));
        return goOn;
    }

    /// <summary>
    /// Checks before export or import whether winget is ready.
    ///
    /// If it is not, the answer depends on what else is queued: if winget is
    /// alone in the queue, that is the end. If there are other tasks, the user
    /// may continue without the winget step - a broken winget should not
    /// prevent the profile backup.
    /// </summary>
    /// <returns>true if it may continue.</returns>
    private async Task<bool> EnsureWingetReadyAsync(List<string> tasks)
    {
        _cancel.Reset();
        ProgressVisible = true;
        ProgressText = Tr("Prüfe, ob winget einsatzbereit ist...", "Checking whether winget is ready...");
        UiEnabled = false;
        try
        {
            var state = await _winget.CheckReadinessAsync();
            if (state.Ready) return true;

            Log(Tr($"[FEHLER] winget ist nicht einsatzbereit: {state.Problem}",
                   $"[ERROR] winget is not ready: {state.Problem}"));

            var others = tasks.Count(t => t is not ("Export-Winget" or "Import-Winget"));
            if (others == 0)
            {
                await ShowInfo(Tr("winget nicht einsatzbereit", "winget not ready"),
                               state.Problem + "\n\n" + state.Hint);
                return false;
            }

            var without = await ShowYesNo(
                Tr("winget nicht einsatzbereit", "winget not ready"),
                state.Problem + "\n\n" + state.Hint + "\n\n" +
                Tr((others == 1 ? "Die übrige Aktion ist davon nicht betroffen."
                                : $"Die übrigen {others} Aktionen sind davon nicht betroffen.")
                   + "\n\nOhne den winget-Schritt fortfahren?",
                   (others == 1 ? "The remaining action is not affected."
                                : $"The remaining {others} actions are not affected.")
                   + "\n\nContinue without the winget step?"));

            if (!without)
            {
                Log(Tr("[INFO] Start abgebrochen.", "[INFO] Start cancelled."));
                return false;
            }

            tasks.RemoveAll(t => t is "Export-Winget" or "Import-Winget");
            Log(Tr("[INFO] Der winget-Schritt wurde übersprungen, die übrigen Aktionen laufen weiter.",
                   "[INFO] The winget step was skipped, the remaining actions continue."));
            return true;
        }
        finally
        {
            ProgressVisible = false;
            ProgressText = "";
            UiEnabled = true;
        }
    }

    [RelayCommand]
    private async Task Execute()
    {
        // Design & Desktop ticked, but its list not answered yet: ask now - which
        // actions run follows from the choice.
        if (SelDesignDesktop && ChosenDesignOptions.Count == 0) await ChooseDesignOptions();
        var tasks = BuildTaskList();
        if (tasks.Count == 0)
        {
            await ShowInfo(Tr("Hinweis", "Notice"), Tr("Bitte wähle mindestens eine Aktion aus.", "Please select at least one action."));
            return;
        }
        if (string.IsNullOrEmpty(SourcePath) || string.IsNullOrEmpty(BackupPath))
        {
            await ShowInfo(Tr("Fehler", "Error"), Tr("Bitte lege zuerst das Quell- und Zielverzeichnis fest.", "Please set the source and target directory first."));
            return;
        }
        // A profile that does not exist is NOT created. Otherwise a restore would
        // create a folder under C:\Users that no user owns - Windows creates a new
        // user's real profile only at the first sign-in, and next to it.
        if (!Directory.Exists(SourcePath))
        {
            await ShowInfo(Tr("Fehler", "Error"), IsRestoreMode
                ? Tr($"Das Zielprofil \"{SourcePath}\" gibt es auf diesem Rechner nicht.\n\n"
                     + "Bitte das Profil des Benutzers wählen, in das zurückgeschrieben werden soll (z. B. C:\\Users\\Anwender). "
                     + "Ein neuer Benutzer muss sich dafür einmal angemeldet haben - erst dann legt Windows sein Profil an.",
                     $"The target profile \"{SourcePath}\" does not exist on this computer.\n\n"
                     + "Please select the profile of the user to restore into (e.g. C:\\Users\\User). "
                     + "A new user must have signed in once - only then does Windows create the profile.")
                : Tr($"Das Benutzerprofil \"{SourcePath}\" gibt es nicht.", $"The user profile \"{SourcePath}\" does not exist."));
            return;
        }
        if (IsRestoreMode && !Directory.Exists(BackupPath))
        {
            await ShowInfo(Tr("Fehler", "Error"),
                Tr($"Den Sicherungsordner \"{BackupPath}\" gibt es nicht.", $"The backup folder \"{BackupPath}\" does not exist."));
            return;
        }

        // Check for battery mode: warn and ask on notebooks without a charger.
        if (SystemHelpers.IsOnBattery(out var battery))
        {
            var pct = battery >= 0 ? $" ({battery}%)" : "";
            // Also write the warning to the log (it stays there).
            Log(Tr($"[HINWEIS] Notebook läuft im Akkubetrieb{pct}. Bitte zur Sicherheit das Ladegerät anschließen.",
                   $"[NOTE] The notebook is running on battery{pct}. Please connect the charger to be safe."));
            var proceed = await ShowYesNo(
                Tr("Akkubetrieb", "Running on battery"),
                Tr($"Das Notebook läuft im Akkubetrieb{pct}.\n\nBei längeren Backups sollte das Ladegerät angeschlossen werden, damit der Vorgang nicht durch einen leeren Akku unterbrochen wird.\n\nTrotzdem fortfahren?",
                   $"The notebook is running on battery{pct}.\n\nFor longer backups you should connect the charger so the process is not interrupted by an empty battery.\n\nContinue anyway?"));
            if (!proceed)
            {
                Log(Tr("[INFO] Start abgebrochen - bitte Ladegerät anschließen.",
                       "[INFO] Start cancelled - please connect the charger."));
                return;
            }
        }

        // ---- Confirmation prompts for the extra options of the user profile ----
        if (SelUserCloud && !await ConfirmCloudAsync()) return;
        if (SelUserAppData && IsRestoreMode && !await ConfirmAppDataRestoreAsync()) return;
        if (!IsRestoreMode && DesktopIconsChosen && !await ConfirmDesktopWithoutProfileAsync()) return;

        // ---- winget: check first, then work ----
        //
        // Deliberately BEFORE the package selection and before the first copy: a
        // winget that is not ready should show up while the user can still decide
        // something - not after twenty minutes of profile copying.
        if (tasks.Contains("Export-Winget") || tasks.Contains("Import-Winget"))
        {
            if (!await EnsureWingetReadyAsync(tasks)) return;
        }

        // Winget import: ask for the selection NOW, on the UI thread
        List<WingetPackage>? wingetSelection = null;
        if (tasks.Contains("Import-Winget"))
        {
            var pkgs = WingetService.ReadExportedPackages(BackupPath, out var status);
            switch (status)
            {
                case "NotFound":   await ShowInfo(Tr("Fehler", "Error"), Tr("Winget Exportdatei nicht gefunden.", "Winget export file not found.")); return;
                case "ParseError": await ShowInfo(Tr("Fehler", "Error"), Tr("Die Exportdatei konnte nicht als JSON verarbeitet werden.", "The export file could not be parsed as JSON.")); return;
                case "Empty":      await ShowInfo(Tr("Fehler", "Error"), Tr("Die Exportdatei enthält keine gültigen Programme.", "The export file contains no valid programs.")); return;
            }
            var win = GetMainWindow();
            if (win != null)
            {
                wingetSelection = await WingetSelectionDialog.Show(win, pkgs);
                if (wingetSelection == null) return; // Cancelled
            }
        }

        // Folders under C:\: pre-selected when the item was checked. If the choice
        // is missing (item checked without a list), ask once more now.
        _driveFoldersThisRun = null;
        if (tasks.Contains("Backup-DriveFolders") || tasks.Contains("Restore-DriveFolders"))
        {
            if (_driveFoldersChosen.Count == 0) await ChooseDriveFolders();
            if (_driveFoldersChosen.Count == 0)
            {
                Log(Tr($"[INFO] Start abgebrochen - keine Ordner unter {DriveFolders.Root} gewählt.",
                       $"[INFO] Start cancelled - no folders under {DriveFolders.Root} selected."));
                return;
            }
            _driveFoldersThisRun = _driveFoldersChosen.ToList();
            Log(Tr($"[INFO] Ordner unter {DriveFolders.Root}: {string.Join(", ", _driveFoldersThisRun.Select(e => e.Name))}",
                   $"[INFO] Folders under {DriveFolders.Root}: {string.Join(", ", _driveFoldersThisRun.Select(e => e.Name))}"));
        }

        // Design & Desktop: exactly the parts pre-selected in the list - for the
        // design and for the desktop icons and pinned programs alike.
        _backup.DesignChoice = SelDesignDesktop ? ChosenDesignOptions.ToList() : null;
        if (_backup.DesignChoice is { Count: > 0 } designChoice)
            Log(Tr($"[INFO] Design & Desktop: {DesignOptions.Names(designChoice, Tr)}",
                   $"[INFO] Design & desktop: {DesignOptions.Names(designChoice, Tr)}"));

        _cancel.Reset();
        _cancel.FastMode = !DetailedLogging;
        _backup.SourcePath = SourcePath;
        // With the profile, AppData and cloud run as part of the profile backup;
        // without it as actions of their own (see BuildTaskList).
        _backup.IncludeAppData = SelUserAppData;
        _backup.IncludeCloud = SelUserCloud;
        _backup.ProfileLeftOut = _profileLeftOut.ToList();
        // Without the profile the desktop icons part backs up the desktop's files as well.
        _backup.BacksUpProfile = !IsRestoreMode && SelUser;

        // The backup goes exactly where the field points - with an own folder it
        // already says "G:\DASI_...". It is only created now.
        _runTarget = BackupPath;
        if (!IsRestoreMode && Directory.Exists(_runTarget) && BackupTarget.IsBackupFolder(_runTarget))
        {
            // Into an existing backup: it is updated (the profile mirrored with
            // /MIR). If it evidently comes from another computer, that computer's
            // state would be lost - ask first.
            var fromComputer = BackupTarget.MachineOf(_runTarget);
            if (fromComputer is not null
                && !string.Equals(fromComputer, BackupTarget.SafeMachineName(Environment.MachineName), StringComparison.OrdinalIgnoreCase)
                && !await ShowYesNo(Tr("Sicherung eines anderen Rechners", "Backup of another computer"),
                    Tr($"Der gewählte Ordner enthält die Sicherung des Rechners \"{fromComputer}\":\n{_runTarget}\n\n"
                       + "Wird hineingesichert, wird sie mit diesem Rechner abgeglichen - was es hier nicht gibt, wird dort gelöscht.\n\nTrotzdem in diesen Ordner sichern?",
                       $"The selected folder contains the backup of the computer \"{fromComputer}\":\n{_runTarget}\n\n"
                       + "Backing up into it syncs it with this computer - anything that does not exist here is deleted there.\n\nBack up into this folder anyway?")))
            {
                Log(Tr("[INFO] Start abgebrochen - bitte ein anderes Ziel wählen.",
                       "[INFO] Start cancelled - please choose another target."));
                return;
            }
            Log(Tr($"[INFO] Vorhandene Sicherung wird aktualisiert: {_runTarget}",
                   $"[INFO] Updating the existing backup: {_runTarget}"));
        }
        if (!IsRestoreMode && !Directory.Exists(_runTarget))
        {
            try
            {
                Directory.CreateDirectory(_runTarget);
            }
            catch (Exception ex)
            {
                await ShowInfo(Tr("Fehler", "Error"),
                    Tr($"Der Sicherungsordner konnte nicht angelegt werden:\n{_runTarget}\n\n{ex.Message}",
                       $"The backup folder could not be created:\n{_runTarget}\n\n{ex.Message}"));
                return;
            }
            Log(Tr($"[INFO] Sicherungsordner angelegt: {_runTarget}",
                   $"[INFO] Backup folder created: {_runTarget}"));
        }
        _backup.BackupPath = _runTarget;

        UiEnabled = false;
        IsActionRunning = true;
        Log("\r\n=========================================");
        Log(Tr("Starte Abarbeitung der Warteschlange...", "Starting to process the queue..."));

        // Request performance mode: no standby, higher priority.
        // Guaranteed to be fully reset in finally.
        var perf = new PerformanceMode(Log);
        perf.Enable();

        try
        {
            await Task.Run(() => RunQueue(tasks, wingetSelection));
        }
        finally
        {
            perf.Dispose();
            Log("\r\n=========================================");
            if (_cancel.IsCancelled) Log(Tr("Tool sicher beendet.", "Tool stopped safely."));
            else { Log(Tr("Alle ausgewählten Aktionen abgeschlossen!", "All selected actions completed!")); }
            IsActionRunning = false;
            UiEnabled = true;
        }
    }

    // ---------------------------------------------------------------- Queue

    private List<string> BuildTaskList()
    {
        var t = new List<string>();

        if (IsRestoreMode)
        {
            if (SelUser)        t.Add("Restore-User");
            else
            {
                // Without the profile: AppData and cloud on their own.
                if (SelUserAppData) t.Add("Restore-AppData");
                if (SelUserCloud)   t.Add("Restore-Cloud");
            }
            if (SelFirefox)     t.Add("Restore-Firefox");
            if (SelEdge)        t.Add("Restore-Edge");
            if (SelChrome)      t.Add("Restore-Chrome");
            if (SelBrave)       t.Add("Restore-Brave");
            if (SelOpera)       t.Add("Restore-Opera");
            if (SelThunderbird) t.Add("Restore-Thunderbird");
            if (SelWinget)      t.Add("Import-Winget");
            if (SelWlan)        t.Add("Import-Wlan");
            if (SelPrinter)     t.Add("Import-Printer");
            if (SelDrive)    t.Add("Restore-DriveFolders");
            // Icons and taskbar BEFORE the design: Explorer is restarted for the
            // taskbar. On Windows 11, an Explorer that was killed restores its last
            // saved wallpaper at startup - set before that, the restored color was
            // gone right away and after a Windows restart (even one chosen in
            // Settings).
            if (SelDesignDesktop && PartIcons) t.Add("Restore-DesktopIcons");
            if (SelDesignDesktop && PartDesign)  t.Add("Import-Design");
            if (SelFonts)       t.Add("Import-Fonts");
            // Last: the picture should be open when everything else is done and it is
            // time to arrange the icons.
            if (SelDesignDesktop && PartScreenshot) t.Add("Show-DesktopShot");
        }
        else
        {
            // First: the picture shows the desktop as it was BEFORE the backup, and
            // hiding the windows briefly right after clicking "Start" does not come
            // across as a disturbance.
            // The picture before the icons: it should show the desktop before
            // anything touches it.
            if (SelDesignDesktop && PartScreenshot) t.Add("Capture-DesktopShot");
            if (SelDesignDesktop && PartIcons)    t.Add("Backup-DesktopIcons");
            if (SelUser)        t.Add("Backup-User");
            else
            {
                // Without the profile: AppData and cloud on their own.
                if (SelUserAppData) t.Add("Backup-AppData");
                if (SelUserCloud)   t.Add("Backup-Cloud");
            }
            if (SelFirefox)     t.Add("Backup-Firefox");
            if (SelEdge)        t.Add("Backup-Edge");
            if (SelChrome)      t.Add("Backup-Chrome");
            if (SelBrave)       t.Add("Backup-Brave");
            if (SelOpera)       t.Add("Backup-Opera");
            if (SelThunderbird) t.Add("Backup-Thunderbird");
            if (SelWinget)      t.Add("Export-Winget");
            if (SelWlan)        t.Add("Export-Wlan");
            if (SelPrinter)     t.Add("Export-Printer");
            if (SelDrive)    t.Add("Backup-DriveFolders");
            if (SelDesignDesktop && PartDesign) t.Add("Export-Design");
            // After the design: that one writes Design.json anew, the fonts are added to it.
            if (SelFonts)       t.Add("Export-Fonts");
        }
        return t;
    }

    /// <summary>The folders under C:\ chosen for this run.</summary>
    private List<DriveFolders.Entry>? _driveFoldersThisRun;

    private async Task RunQueue(List<string> tasks, List<WingetPackage>? wingetSelection)
    {
        int total = tasks.Count;
        int index = 0;
        ProgressVisible = true;

        // For the backup log: start, results per action, all lines.
        lock (_logLock) _runLog = new System.Text.StringBuilder();
        var startTime = DateTime.Now;
        var results = new List<(string action, bool ok)>();
        var swTotal = System.Diagnostics.Stopwatch.StartNew();

        foreach (var choice in tasks)
        {
            if (_cancel.IsCancelled) { Log(Tr("\r\n[ABBRUCH] Vorgang durch Benutzer abgebrochen!", "\r\n[CANCELLED] Operation cancelled by user!")); break; }
            index++;
            _currentActionText = Tr($"Aktion {index} von {total}: {FriendlyAction(choice, withParts: false)}",
                                    $"Action {index} of {total}: {FriendlyAction(choice, withParts: false)}");
            ProgressText = _currentActionText;
            System.Threading.Interlocked.Exchange(ref _actionErrors, 0);
            // The name in the current language - the internal key of the queue is English.
            Log(Tr($"\r\n--- Führe Aktion aus: {FriendlyAction(choice)} ---", $"\r\n--- Running action: {FriendlyAction(choice)} ---"));
            DebugLog.Write("Aktion", $"Beginn {index} von {total}: {choice}");
            var actionClock = System.Diagnostics.Stopwatch.StartNew();

            bool ok = true;
            try
            {
                switch (choice)
                {
                    case "Backup-User":        await _backup.BackupUserProfile(); break;
                    case "Backup-AppData":     await _backup.BackupAppDataOnly(); break;
                    case "Backup-Cloud":       await _backup.BackupCloudOnly(); break;
                    case "Backup-Firefox":     await _backup.BackupAppProfile(AppCatalog.Firefox); break;
                    case "Backup-Edge":        await _backup.BackupAppProfile(AppCatalog.Edge); break;
                    case "Backup-Chrome":      await _backup.BackupAppProfile(AppCatalog.Chrome); break;
                    case "Backup-Brave":       await _backup.BackupAppProfile(AppCatalog.Brave); break;
                    case "Backup-Opera":       await _backup.BackupOpera(); break;
                    case "Backup-Thunderbird": await _backup.BackupAppProfile(AppCatalog.Thunderbird); break;
                    case "Export-Winget":      await _winget.ExportAsync(_runTarget); break;
                    case "Export-Wlan":        await _backup.ExportWlan(); break;
                    case "Export-Printer":     await _backup.ExportPrinters(); break;
                    case "Export-Design":      await _backup.ExportDesign(); break;
                    case "Export-Fonts":       await _backup.ExportFonts(); break;
                    case "Backup-DriveFolders": await _backup.BackupDriveFolders((_driveFoldersThisRun ?? new()).Select(e => e.Path).ToList()); break;
                    case "Capture-DesktopShot":
                        await _backup.CaptureDesktop();
                        await BringMainWindowToFront();
                        break;
                    case "Backup-DesktopIcons": await _backup.BackupDesktopIcons(); break;

                    case "Restore-User":        await _backup.RestoreUserProfile(); break;
                    case "Restore-AppData":     await _backup.RestoreAppDataOnly(); break;
                    case "Restore-Cloud":       await _backup.RestoreCloudOnly(); break;
                    case "Restore-Firefox":     await _backup.RestoreAppProfile(AppCatalog.Firefox); break;
                    case "Restore-Edge":        await _backup.RestoreAppProfile(AppCatalog.Edge); break;
                    case "Restore-Chrome":      await _backup.RestoreAppProfile(AppCatalog.Chrome); break;
                    case "Restore-Brave":       await _backup.RestoreAppProfile(AppCatalog.Brave); break;
                    case "Restore-Opera":       await _backup.RestoreOpera(); break;
                    case "Restore-Thunderbird": await _backup.RestoreAppProfile(AppCatalog.Thunderbird); break;
                    case "Import-Winget":       await _winget.ImportAsync(wingetSelection ?? new List<WingetPackage>()); break;
                    case "Import-Wlan":         await _backup.ImportWlan(); break;
                    case "Import-Printer":      await _backup.ImportPrinters(); break;
                    case "Import-Design":       await _backup.ImportDesign(); break;
                    case "Import-Fonts":        await _backup.ImportFonts(); break;
                    case "Restore-DriveFolders": await _backup.RestoreDriveFolders((_driveFoldersThisRun ?? new()).Select(e => e.Name).ToList()); break;
                    case "Show-DesktopShot":    await _backup.ShowDesktopScreenshot(); break;
                    case "Restore-DesktopIcons": await _backup.RestoreDesktopIcons(); break;
                }
            }
            catch (Exception ex)
            {
                // An error in ONE action must not end the app.
                ok = false;
                Log(Tr($"[FEHLER] Aktion '{FriendlyAction(choice)}' abgebrochen: {ex.Message}", $"[ERROR] Action '{FriendlyAction(choice)}' aborted: {ex.Message}"));
                Program.WriteCrashLog($"RunQueue/{choice}", ex);
            }

            // Successful means: no exception, no error line, no cancellation.
            if (System.Threading.Volatile.Read(ref _actionErrors) > 0 || _cancel.IsCancelled) ok = false;
            DebugLog.Write("Aktion", $"Ende nach {DebugLog.Duration(actionClock.Elapsed)}: {choice} - "
                                     + (ok ? "erfolgreich" : $"nicht erfolgreich ({System.Threading.Volatile.Read(ref _actionErrors)} Fehlerzeilen"
                                                             + (_cancel.IsCancelled ? ", abgebrochen" : "") + ")"));

            results.Add((choice, ok));
            await Task.Delay(1000);
        }
        swTotal.Stop();

        // Hide the progress display after the queue.
        _currentActionText = "";
        ProgressText = "";
        ProgressVisible = false;

        // Write the summary to the log and the log file.
        WriteRunSummaryAndReport(startTime, swTotal.Elapsed, results);
        lock (_logLock) _runLog = null;
    }

    /// <summary>
    /// Writes a short summary to the log and puts a log file into the backup
    /// target (Sicherung-Protokoll_&lt;computer&gt;_YYYY-MM-DD_HH-MM.txt, see <see cref="BackupFolders"/>).
    /// </summary>
    private void WriteRunSummaryAndReport(DateTime start, TimeSpan duration,
                                         List<(string action, bool ok)> results)
    {
        if (results.Count == 0) return;

        int okCount = results.Count(r => r.ok);
        int failCount = results.Count - okCount;
        bool restore = IsRestoreMode;

        var durStr = duration.TotalMinutes >= 1
            ? $"{(int)duration.TotalMinutes} min {duration.Seconds} s"
            : $"{duration.Seconds} s";

        // Short summary to the log.
        Log(Tr($"\r\n[BILANZ] {okCount} von {results.Count} erfolgreich, {failCount} Fehler. Dauer: {durStr}.",
               $"\r\n[SUMMARY] {okCount} of {results.Count} succeeded, {failCount} errors. Duration: {durStr}."));

        // Write the log file (only if a valid target exists).
        try
        {
            if (string.IsNullOrWhiteSpace(_runTarget) || !Directory.Exists(_runTarget)) return;

            var modeStr = restore ? Tr("Wiederherstellung", "Restore") : Tr("Sicherung", "Backup");
            // Put the computer name into the file name (remove invalid characters).
            var pcName = Environment.MachineName;
            foreach (var ch in Path.GetInvalidFileNameChars())
                pcName = pcName.Replace(ch, '_');
            // The name stays German in both languages - the tool recognizes a backup folder by it (BackupFolders).
            var fileName = $"{(restore ? BackupFolders.RestoreReportPrefix : BackupFolders.BackupReportPrefix)}{pcName}_{start:yyyy-MM-dd_HH-mm}.txt";
            var path = Path.Combine(_runTarget, fileName);

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Windows DaSi Tool - " + Tr("Protokoll", "Report"));
            sb.AppendLine("========================================");
            sb.AppendLine($"{Tr("Modus", "Mode")}: {modeStr}");
            sb.AppendLine($"{Tr("Computer", "Computer")}: {Environment.MachineName}");
            sb.AppendLine($"{Tr("Datum", "Date")}: {start:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"{Tr("Dauer", "Duration")}: {durStr}");
            sb.AppendLine($"{Tr("Benutzerprofil", "User profile")}: {SourcePath}");
            sb.AppendLine($"{Tr("Backup-Ziel/-Quelle", "Backup target/source")}: {_runTarget}");
            sb.AppendLine($"{Tr("Version", "Version")}: {ShownVersion}");
            sb.AppendLine("----------------------------------------");
            sb.AppendLine($"{Tr("Ergebnis", "Result")}: {okCount}/{results.Count} {Tr("erfolgreich", "succeeded")}, {failCount} {Tr("Fehler", "errors")}");
            sb.AppendLine("----------------------------------------");
            foreach (var (action, ok) in results)
            {
                sb.AppendLine($"{ResultMark(ok)} {FriendlyAction(action)}");
            }
            sb.AppendLine("========================================");
            string? sequence;
            lock (_logLock) sequence = _runLog?.ToString();
            if (!string.IsNullOrEmpty(sequence))
            {
                sb.AppendLine();
                sb.AppendLine(Tr("Ablauf", "Details"));
                sb.AppendLine("========================================");
                sb.Append(sequence.TrimStart('\r', '\n'));
            }

            File.WriteAllText(path, sb.ToString(), new System.Text.UTF8Encoding(true));
            Log(Tr($"[INFO] Protokoll gespeichert: {fileName}", $"[INFO] Report saved: {fileName}"));
        }
        catch (Exception ex)
        {
            Log(Tr($"[WARNUNG] Protokoll konnte nicht gespeichert werden: {ex.Message}",
                   $"[WARNING] Report could not be saved: {ex.Message}"));
        }
    }

    /// <summary>
    /// The mark in front of each action in the log file. A failed action used
    /// to be "[FEHLER]" in the English report as well.
    /// </summary>
    internal static string ResultMark(bool ok) => ok ? "[OK]   " : Loc.Tr("[FEHLER]", "[ERROR] ");

    /// <summary>
    /// Translates an internal action name into readable text. Design and desktop
    /// name the parts chosen in the list (for the log) - or not (for the
    /// progress line, where the space is short).
    /// </summary>
    private string FriendlyAction(string choice, bool withParts = true)
    {
        // Chosen in the list - nothing chosen means all (as the service does).
        string Parts(IEnumerable<DesignOption> all, IEnumerable<DesignOption> unchosen)
        {
            var parts = ChosenDesignOptions.Where(all.Contains).ToList();
            return DesignOptions.Names(parts.Count > 0 ? parts : unchosen, Tr);
        }
        var desktopParts = new[] { DesignOption.Icons, DesignOption.SharedIcons, DesignOption.Pins };
        return choice switch
        {
            "Backup-User" or "Restore-User"               => Tr("Windows Benutzerprofil", "Windows user profile"),
            "Backup-AppData" or "Restore-AppData"         => Tr("AppData", "AppData"),
            "Backup-Cloud" or "Restore-Cloud"             => Tr("Cloud-Ordner", "Cloud folders"),
            "Backup-Firefox" or "Restore-Firefox"         => Tr("Firefox-Profil", "Firefox profile"),
            "Backup-Edge" or "Restore-Edge"               => Tr("Edge-Profil", "Edge profile"),
            "Backup-Chrome" or "Restore-Chrome"           => Tr("Chrome-Profil", "Chrome profile"),
            "Backup-Brave" or "Restore-Brave"             => Tr("Brave-Profil", "Brave profile"),
            "Backup-Opera" or "Restore-Opera"             => Tr("Opera-Profil", "Opera profile"),
            "Backup-Thunderbird" or "Restore-Thunderbird" => Tr("Thunderbird-Profil", "Thunderbird profile"),
            "Export-Winget" or "Import-Winget"            => Tr("Programme (Winget)", "Programs (winget)"),
            "Export-Wlan" or "Import-Wlan"                => Tr("WLAN-Profile", "WiFi profiles"),
            "Export-Printer" or "Import-Printer"          => Tr("Drucker & Treiber", "Printers & drivers"),
            "Export-Design" or "Import-Design"            => withParts ? $"Design ({Parts(DesignOptions.All, DesignOptions.All)})" : "Design",
            "Export-Fonts" or "Import-Fonts"              => Tr("Schriftarten", "Fonts"),
            "Capture-DesktopShot" or "Show-DesktopShot"   => Tr("Desktop-Foto", "Desktop picture"),
            "Backup-DesktopIcons" or "Restore-DesktopIcons" => withParts
                ? $"Desktop ({Parts(desktopParts, new[] { DesignOption.Icons, DesignOption.Pins })})"
                : "Desktop",
            "Backup-DriveFolders" or "Restore-DriveFolders" => Tr($"Ordner unter {DriveFolders.Root}", $"Folders under {DriveFolders.Root}"),
            _ => choice
        };
    }

    // ---------------------------------------------------------------- Update

    /// <summary>
    /// The release found by the last check. Remembered on purpose: the check
    /// runs at startup, the click often comes minutes later.
    /// </summary>
    private UpdateManifest? _manifest;

    /// <summary>
    /// Fetches update.json and shows the bar if there is a newer version.
    /// Nothing is downloaded here yet.
    /// </summary>
    private async Task CheckForUpdatesAsync()
    {
        var url = UpdateService.ResolveManifestUrl(SystemHelpers.GetApplicationDirectory());
        var manifest = await UpdateService.FetchAsync(url, System.Threading.CancellationToken.None);
        _manifest = manifest;

        if (!manifest.Success || !manifest.Program.IsUsable) return;
        if (!UpdateService.IsProgramNewer(VersionString, manifest.Program.Version)) return;

        Dispatcher.UIThread.Post(() =>
        {
            _offeredVersion = manifest.Program.Version;
            OnPropertyChanged(nameof(UpdateBannerText));
            UpdateAvailable = true;
        });
    }

    /// <summary>
    /// Downloads the new EXE, compares its SHA256 checksum with the one from
    /// update.json and swaps it in.
    ///
    /// On Windows a running EXE cannot overwrite itself. So a small script does
    /// it: it waits for this process to end, replaces the file and starts the
    /// new version.
    /// </summary>
    [RelayCommand]
    private async Task UpdateProgram()
    {
        if (_manifest is null || !_manifest.Program.IsUsable) return;

        var win = GetMainWindow();
        var entry = _manifest.Program;

        var current = Environment.ProcessPath;
        if (string.IsNullOrEmpty(current))
        {
            Log(Tr("[FEHLER] Der eigene Programmpfad ließ sich nicht ermitteln.",
                   "[ERROR] Could not determine own program path."));
            return;
        }

        if (win is not null)
        {
            var question = Tr(
                $"Version {entry.Version} herunterladen und die laufende Fassung {ShownVersion} ersetzen?\n\n" +
                $"Datei: {current}\n\n" +
                "Das Programm wird dabei beendet und danach neu gestartet.",
                $"Download version {entry.Version} and replace the running {ShownVersion}?\n\n" +
                $"File: {current}\n\n" +
                "The program will close and restart afterwards.");

            if (!await MessageBox.ShowYesNo(win, Tr("Programm aktualisieren", "Update program"), question))
            {
                Log(Tr("Abgebrochen.", "Cancelled."));
                return;
            }
        }

        try
        {
            UiEnabled = false;
            Log(Tr($"Lade Version {entry.Version}...", $"Downloading version {entry.Version}..."));

            var target = Path.Combine(UpdateService.WorkFolder, UpdateService.DownloadName);
            var outcome = await UpdateService.DownloadAsync(
                entry.Url, entry.Sha256, target, System.Threading.CancellationToken.None);

            if (!outcome.Success)
            {
                Log(Tr($"[FEHLER] Download fehlgeschlagen: {outcome.Error}",
                       $"[ERROR] Download failed: {outcome.Error}"));
                if (win is not null)
                    await MessageBox.ShowInfo(win, Tr("Download fehlgeschlagen", "Download failed"),
                                              outcome.Error ?? "");
                return;
            }

            Log(Tr($"Geladen ({outcome.Bytes / 1024 / 1024} MB), Prüfsumme stimmt. Wird ersetzt...",
                   $"Downloaded ({outcome.Bytes / 1024 / 1024} MB), checksum matches. Replacing..."));

            // By this the new version recognises at its first start that it
            // was just installed - and shows once what is new.
            WhatsNew.RememberPrevious(VersionString);

            // With the debug log on, the new version starts with -Debug as well.
            var script = UpdateService.WriteUpdateScript(target, current, DebugLog.RestartArguments);
            UpdateService.StartUpdateScript(script, target, current);

            GetMainWindow()?.Close();
        }
        catch (Exception ex)
        {
            Log(Tr($"[FEHLER] {ex.Message}", $"[ERROR] {ex.Message}"));
        }
        finally
        {
            UiEnabled = true;
        }
    }

    /// <summary>
    /// Shows once at the first start after an update what is new. Versions up
    /// to 1.3.5 leave no marker yet: their update is recognised by the working
    /// folder they wrote to seconds ago - unless the swap failed and left its
    /// note there.
    /// </summary>
    public async Task ShowWhatsNewAfterUpdate()
    {
        try
        {
            if (!WhatsNew.JustUpdated(VersionString, out var previous,
                    () => WhatsNew.SwappedWithoutMarker(UpdateService.WorkFolder)))
                return;

            Log(previous is null
                ? Tr($"Aktualisiert auf Version {ShownVersion}.", $"Updated to version {ShownVersion}.")
                : Tr($"Aktualisiert von Version {UpdateService.Readable(previous)} auf {ShownVersion}.",
                     $"Updated from version {UpdateService.Readable(previous)} to {ShownVersion}."));

            var notes = WhatsNew.Since(previous, VersionString);
            if (notes.Count > 0 && GetMainWindow() is { } window)
                await WhatsNewDialog.Show(window, ShownVersion, previous is null ? null : UpdateService.Readable(previous), notes);
        }
        catch (Exception ex)
        {
            // An extra - it must never hold up the program.
            Program.WriteCrashLog("ShowWhatsNewAfterUpdate", ex);
        }
    }

    /// <summary>Opens the overview of the releases in the browser.</summary>
    [RelayCommand]
    private void OpenUpdateNotes()
    {
        var url = string.IsNullOrWhiteSpace(_manifest?.Program.Notes)
            ? UpdateService.ReleasesPageUrl
            : _manifest!.Program.Notes;

        OpenUrl(url);
    }

    public void RequestCancelAndKill()
    {
        _cancel.RequestCancel();
        _cancel.KillAll();
    }

    // ---------------------------------------------------------------- UI helpers

    private static Window? GetMainWindow()
        => (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    /// <summary>
    /// Reliably brings the main window back to the front after the desktop
    /// picture. The screenshot restores the windows itself - but if the user
    /// clicks something in the meantime, the tool would otherwise stay
    /// minimized and the running backup would no longer be visible.
    /// </summary>
    private static async Task BringMainWindowToFront()
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var w = GetMainWindow();
            if (w is null) return;
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
        });
    }

    private async Task<string?> PickFolder(string title)
    {
        if (FolderDialog is not null) return await FolderDialog(title);
        var win = GetMainWindow();
        if (win?.StorageProvider is not { } sp) return null;

        try
        {
            // Pass a start folder that is guaranteed to exist. This matters because
            // Avalonia otherwise builds the list of recently visited places and can
            // crash with "Directory must exist" on a path in it that no longer exists
            // (removed USB stick, disconnected network drive). A valid start folder
            // avoids that reliably.
            Avalonia.Platform.Storage.IStorageFolder? startFolder = null;
            foreach (var candidate in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Path.GetPathRoot(Environment.SystemDirectory), // e.g. "C:\"
            })
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                try
                {
                    if (Directory.Exists(candidate))
                    {
                        startFolder = await sp.TryGetFolderFromPathAsync(new Uri(candidate));
                        if (startFolder != null) break;
                    }
                }
                catch { /* try the next candidate */ }
            }

            var result = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
                SuggestedStartLocation = startFolder
            });

            if (result.Count > 0 && result[0].TryGetLocalPath() is { } p) return p;
        }
        catch (Exception ex)
        {
            // Crash protection: should the dialog fail anyway, do not crash.
            Program.WriteCrashLog("PickFolder", ex);
            // The path fields are read-only on purpose (the dialog checks the target
            // for NTFS). This used to say "enter the path manually" - an instruction
            // that could not be followed.
            var msg = Tr("Der Ordner-Dialog konnte nicht geöffnet werden. Bitte erneut versuchen. "
                         + "Bleibt der Fehler, steht die Ursache in WindowsDaSiTool_Absturz.log auf dem Desktop.",
                         "The folder dialog could not be opened. Please try again. "
                         + "If the error persists, the cause is in WindowsDaSiTool_Absturz.log on the desktop.");
            Log(Tr("[WARNUNG] ", "[WARNING] ") + msg);
            await ShowInfo(Tr("Ordner-Dialog", "Folder dialog"), msg);
        }
        return null;
    }

    private async Task ShowInfo(string title, string message)
    {
        var win = GetMainWindow();
        if (win != null) await MessageBox.ShowInfo(win, title, message);
    }

    private async Task<bool> ShowYesNo(string title, string message)
    {
        var win = GetMainWindow();
        if (win == null) return true; // do not block without a window
        return await MessageBox.ShowYesNo(win, title, message);
    }
}
