using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WindowsDaSiTool.Services;

/// <summary>
/// Backup, restore and update actions of the tool - one method per item
/// of the UI, each one reporting what it did to the log.
/// </summary>
public sealed class BackupService
{
    private readonly ProcessRunner _runner;
    private readonly CancellationTokenState _cancel;
    private readonly Action<string> _log;

    /// <summary>Optional progress callback: number of files reported.</summary>
    public Action<int>? OnFilesProgress { get; set; }

    public string SourcePath { get; set; } = "";
    public string BackupPath { get; set; } = "";

    /// <summary>
    /// Installs programs (Firefox, Chrome ...) while restoring their profiles -
    /// through the same winget launch path and the same repair as the winget
    /// import. Without it: "winget" from the search path.
    /// </summary>
    public WingetService? Winget { get; set; }

    private static readonly string[] ChromiumCacheExcludes =
    {
        "Cache", "Code Cache", "GPUCache", "GrShaderCache", "ShaderCache",
        "Service Worker", "Crashpad", "Application Cache", "Media Cache",
        "DawnGraphiteCache", "DawnWebGPUCache"
    };

    public BackupService(ProcessRunner runner, CancellationTokenState cancel, Action<string> log)
    {
        _runner = runner;
        _cancel = cancel;
        _log = log;
    }

    // ------------------------------------------------------------ User profile

    /// <summary>
    /// Back up the AppData folder as well? Default: no.
    /// </summary>
    public bool IncludeAppData { get; set; }

    /// <summary>
    /// Back up the detected cloud folders as well? Default: no.
    /// </summary>
    public bool IncludeCloud { get; set; }

    /// <summary>
    /// Is the user profile backed up in this run? Set by the UI. Without it the
    /// desktop icons part copies the desktop's files along - otherwise only
    /// their positions would be in the backup (<see cref="DesktopFiles"/>).
    /// </summary>
    public bool BacksUpProfile { get; set; }

    /// <summary>
    /// The design options of this run (<see cref="DesignOptions"/>) - chosen in
    /// the UI like the folders under C:\. null: all of them, as before the
    /// choice existed.
    /// </summary>
    public IReadOnlyCollection<DesignOption>? DesignChoice { get; set; }

    private bool Takes(DesignOption o) => DesignOptions.Takes(DesignChoice, o);

    /// <summary>
    /// Builds the list of folders excluded from the profile backup (fully
    /// qualified paths). Used by the backup itself and by the storage estimate,
    /// so both agree.
    ///
    /// The decision itself lives in <see cref="ProfileExcludes"/> - free of
    /// dependencies there and therefore testable.
    /// </summary>
    public static List<string> GetProfileExcludes(string userDir, bool includeAppData = false, bool includeCloud = false,
                                                  IEnumerable<string>? leftOut = null)
        => ProfileExcludes.Build(userDir, includeAppData, includeCloud, leftOut);

    /// <summary>
    /// Folders directly in the profile that were unticked under "Anpassen ..."
    /// (names) - they are neither backed up nor written back.
    /// </summary>
    public IReadOnlyCollection<string> ProfileLeftOut { get; set; } = Array.Empty<string>();

    /// <summary>"[INFO] Abgewählt ...: Downloads, Videos." - only those that are there.</summary>
    private void LogLeftOut(string folder, bool restore)
    {
        var there = ProfileLeftOut.Where(n => ProfileExcludes.IsFolderName(n) && Directory.Exists(Path.Combine(folder, n)))
                                  .Select(ProfileFolders.Display).ToList();
        if (there.Count == 0) return;
        var names = string.Join(", ", there);
        _log(restore
            ? Loc.Tr($"[INFO] Abgewählt, wird nicht zurückgeschrieben: {names}.", $"[INFO] Unticked, not written back: {names}.")
            : Loc.Tr($"[INFO] Abgewählt, wird nicht gesichert: {names}.", $"[INFO] Unticked, not backed up: {names}."));
    }

    public async Task BackupUserProfile()
    {
        var userDir = SourcePath;
        var backupTargetDir = Path.Combine(BackupPath, BackupFolders.Profile);

        // This used to be a plain prefix comparison: profile "C:\Users\Max" and
        // target "C:\Users\Maximilian\Backup" counted as "target inside the
        // source folder", and the backup was refused.
        if (ProfileExcludes.IsInside(backupTargetDir, userDir))
        {
            _log(Loc.Tr("[FEHLER] Ziel liegt im Quellverzeichnis. Abbruch.", "[ERROR] Target is inside the source directory. Aborting."));
            return;
        }

        var excluded = GetProfileExcludes(userDir, IncludeAppData, IncludeCloud, ProfileLeftOut);
        LogLeftOut(userDir, restore: false);

        var args = ProfileBackupArgs(userDir, backupTargetDir);
        foreach (var ex in excluded) if (Directory.Exists(ex)) { args.Add("/XD"); args.Add(Quote(ex)); }

        // Record in the log what is included - otherwise nobody can tell later
        // why a backup became so large.
        if (IncludeAppData)
            _log(Loc.Tr("[INFO] AppData wird mitgesichert (Zwischenspeicher bleiben ausgenommen).",
                        "[INFO] AppData is included (caches remain excluded)."));
        if (IncludeCloud)
        {
            var clouds = CloudProviders.Detect(userDir);
            _log(clouds.Count > 0
                ? Loc.Tr($"[INFO] Cloud-Ordner werden mitgesichert: {CloudProviders.Summarize(clouds)}.",
                         $"[INFO] Cloud folders are included: {CloudProviders.Summarize(clouds)}.")
                : Loc.Tr("[INFO] Cloud-Ordner sollen mitgesichert werden - es wurde aber keiner gefunden.",
                         "[INFO] Cloud folders should be included - but none were found."));
        }

        // robocopy does not follow folders that actually point to a place outside
        // the profile ("Dokumente\Spiele" -> "D:\Spiele") (/XJ). Their content
        // would otherwise be missing from the backup without a word anywhere.
        var (references, cancelled) = await Task.Run(() =>
        {
            var l = ProfileLinks.FindOutsideLinks(userDir, excluded, out var t);
            return (l, t);
        });
        foreach (var v in references)
        {
            var rel = Path.GetRelativePath(userDir, v.Path);
            _log(Loc.Tr($"[WARNUNG] \"{rel}\" ist eine Verknüpfung auf \"{v.Target}\" außerhalb des Profils. Ihr Inhalt wird NICHT mitgesichert - bei Bedarf diesen Ordner selbst sichern.",
                        $"[WARNING] \"{rel}\" is a link to \"{v.Target}\" outside the profile. Its content is NOT backed up - back up that folder separately if needed."));
        }
        if (cancelled)
            _log(Loc.Tr($"[INFO] Die Suche nach Verknüpfungen wurde nach {ProfileLinks.MaxFolders:N0} Ordnern beendet.",
                        $"[INFO] The search for links stopped after {ProfileLinks.MaxFolders:N0} folders."));

        _log(Loc.Tr("[INFO] Starte Backup Benutzerprofil...", "[INFO] Starting user profile backup..."));
        var skips = IncludeAppData ? new RobocopySkips(Path.Combine(userDir, "AppData")) : null;
        var code = await _runner.RunRobocopyAsync(string.Join(" ", args), _log, OnFilesProgress, skips);
        if (_cancel.IsCancelled) return;
        var skippedOnly = skips != null && ReportAppDataSkips(skips, code);
        if (code < 8)
            _log(Loc.Tr("[ERFOLG] Benutzerprofil gesichert.", "[SUCCESS] User profile backed up."));
        else if (skippedOnly)
            _log(Loc.Tr("[ERFOLG] Benutzerprofil gesichert - bis auf die oben genannten gesperrten bzw. verschwundenen Dateien in AppData.",
                        "[SUCCESS] User profile backed up - except for the locked or vanished files in AppData listed above."));
        else
            _log(Loc.Tr($"[FEHLER] Robocopy Fehlercode: {code}", $"[ERROR] Robocopy error code: {code}"));
    }

    /// <summary>
    /// Final step of a backup that includes AppData: summary to the log, the
    /// full list next to the backup (root of the backup folder, NOT inside
    /// "Benutzerprofil" - it would otherwise end up in the profile on restore).
    ///
    /// Returns true if robocopy did report a failure (code 8), but only for
    /// locked or vanished files in AppData. The backup then contains everything
    /// that could be backed up.
    /// </summary>
    private bool ReportAppDataSkips(RobocopySkips skips, int code)
    {
        // Restoring writes its own list - the one from the backup stays.
        var list = Path.Combine(BackupPath, skips.IsRestore ? RobocopySkips.RestoreListFileName : RobocopySkips.ListFileName);
        if (skips.Count == 0)
        {
            // A list from earlier (same folder, "own folder" off) would now be wrong.
            try { if (File.Exists(list)) File.Delete(list); } catch { /* then it stays */ }
            return false;
        }

        string? written = list;
        try
        {
            File.WriteAllText(list, skips.ListText("AppData", DateTime.Now, Loc.Tr), new System.Text.UTF8Encoding(true));
        }
        catch (Exception ex)
        {
            written = null;
            _log(skips.IsRestore
                ? Loc.Tr($"[WARNUNG] Die Liste der nicht zurückgeschriebenen AppData-Dateien ließ sich nicht schreiben: {ex.Message}",
                         $"[WARNING] The list of AppData files not restored could not be written: {ex.Message}")
                : Loc.Tr($"[WARNUNG] Die Liste der nicht gesicherten AppData-Dateien ließ sich nicht schreiben: {ex.Message}",
                         $"[WARNING] The list of AppData files not backed up could not be written: {ex.Message}"));
        }
        _log(skips.Summary("AppData", written, Loc.Tr));

        // Bit 16 = robocopy itself failed; then nothing was "just skipped".
        return skips.AllExpected && skips.OtherErrors == 0 && (code & 16) == 0;
    }

    public async Task RestoreUserProfile()
    {
        var destDir = SourcePath;
        var backupSourceDir = Path.Combine(BackupPath, BackupFolders.Profile);
        if (!Directory.Exists(backupSourceDir)) { _log(Loc.Tr("[FEHLER] Backup-Ordner nicht gefunden.", "[ERROR] Backup folder not found.")); return; }

        _log(Loc.Tr("[INFO] Starte Restore Benutzerprofil...", "[INFO] Starting user profile restore..."));
        var args = ProfileRestoreArgs(backupSourceDir, destDir);

        // The same two switches apply here - otherwise they would have no effect
        // on restore: robocopy copies the whole backup folder with /E. If the
        // backup contained AppData, it would land on disk without these excludes
        // even when the box is explicitly NOT checked - and the confirmation
        // before it would be an empty gesture.
        //
        // Excludes are relative to the BACKUP FOLDER, not to the profile: /XD
        // compares against the source.
        //
        // Cloud folders are ALWAYS left out of this run - even when checked.
        // When checked, they follow one by one afterwards, but not to their old
        // place.
        foreach (var ex in GetProfileExcludes(backupSourceDir, IncludeAppData, includeCloud: false, ProfileLeftOut))
            if (Directory.Exists(ex)) { args.Add("/XD"); args.Add(Quote(ex)); }
        LogLeftOut(backupSourceDir, restore: true);

        RobocopySkips? skips = null;
        // If the tool runs from inside the target profile (usually from the
        // desktop), its own file is not overwritten - it is locked, and the
        // backup usually holds an older version.
        var self = ProfileExcludes.RunningProgramInBackup(destDir, backupSourceDir, Environment.ProcessPath);
        if (self is not null && File.Exists(self))
        {
            args.Add("/XF"); args.Add(Quote(self));
            _log(Loc.Tr($"[INFO] Das laufende Windows DaSi Tool wird nicht durch die Fassung aus der Sicherung ersetzt: {Path.GetRelativePath(backupSourceDir, self)}",
                        $"[INFO] The running Windows DaSi Tool is not replaced by the copy from the backup: {Path.GetRelativePath(backupSourceDir, self)}"));
        }

        if (IncludeAppData)
        {
            _log(Loc.Tr("[INFO] AppData wird mit wiederhergestellt.", "[INFO] AppData is included in the restore."));
            await CloseAppDataProgramsAsync();
            // Summarize locked files in AppData - robocopy names the path in the
            // backup, not in the profile.
            skips = new RobocopySkips(Path.Combine(backupSourceDir, "AppData"), isRestore: true);
        }

        var code = await _runner.RunRobocopyAsync(string.Join(" ", args), _log, OnFilesProgress, skips);
        if (_cancel.IsCancelled) return;
        var skippedOnly = skips != null && ReportAppDataSkips(skips, code);
        if (code < 8)
            _log(Loc.Tr("[ERFOLG] Benutzerprofil wiederhergestellt.", "[SUCCESS] User profile restored."));
        else if (skippedOnly)
            _log(Loc.Tr("[ERFOLG] Benutzerprofil wiederhergestellt - bis auf die oben genannten gesperrten Dateien in AppData.",
                        "[SUCCESS] User profile restored - except for the locked files in AppData listed above."));
        else
            _log(Loc.Tr($"[FEHLER] Robocopy Fehlercode: {code}", $"[ERROR] Robocopy error code: {code}"));

        if (IncludeCloud) await RestoreCloudFolders(backupSourceDir, destDir);
    }

    /// <summary>
    /// Restores the cloud folders from the backup - each one NEXT TO its old
    /// place: "OneDrive" goes to "OneDrive_wiederhergestellt". The reason is
    /// explained at <see cref="CloudProviders.RestoredFolderName"/>.
    /// </summary>
    private async Task RestoreCloudFolders(string backupSourceDir, string destDir)
    {
        var folder = CloudProviders.Detect(backupSourceDir);
        if (folder.Count == 0)
        {
            _log(Loc.Tr("[INFO] Die Sicherung enthält keine Cloud-Ordner.", "[INFO] The backup contains no cloud folders."));
            return;
        }

        foreach (var cloud in folder)
        {
            if (_cancel.IsCancelled) return;
            var name = Path.GetFileName(cloud.Path);
            var target = Path.Combine(destDir, CloudProviders.RestoredFolderName(name));

            _log(Loc.Tr($"[INFO] {cloud.Provider}: \"{name}\" wird nach \"{target}\" zurückgeschrieben - nicht in den laufenden Cloud-Ordner, damit der Cloud-Client nichts doppelt hochlädt.",
                        $"[INFO] {cloud.Provider}: \"{name}\" is restored to \"{target}\" - not into the live cloud folder, so the cloud client does not upload anything twice."));
            if (Directory.Exists(target))
                _log(Loc.Tr("[INFO] Der Ordner besteht schon (frühere Wiederherstellung) und wird ergänzt.",
                            "[INFO] The folder already exists (earlier restore) and is updated."));

            var args = ProfileRestoreArgs(cloud.Path, target);

            var code = await _runner.RunRobocopyAsync(string.Join(" ", args), _log, OnFilesProgress);
            if (_cancel.IsCancelled) return;
            _log(code < 8
                ? Loc.Tr($"[ERFOLG] {cloud.Provider} wiederhergestellt nach: {target}", $"[SUCCESS] {cloud.Provider} restored to: {target}")
                : Loc.Tr($"[FEHLER] {cloud.Provider}: Robocopy Fehlercode {code}", $"[ERROR] {cloud.Provider}: Robocopy error code {code}"));
        }
    }

    // ------------------------------------------------------------ AppData / cloud without the profile
    //
    // AppData and cloud folders can also be backed up on their own, without
    // the rest of the profile. They land in THE SAME place as with the profile
    // backup (Benutzerprofil\AppData, Benutzerprofil\<cloud folder>) - so any
    // later restore finds them, no matter how they were backed up.

    /// <summary>Common robocopy switches for backing up from the profile.</summary>
    private List<string> ProfileBackupArgs(string source, string target)
    {
        var args = new List<string> { Quote(source), Quote(target) };
        args.AddRange(ProfileExcludes.BackupSwitches());
        if (_cancel.FastMode) args.AddRange(new[] { "/NP", "/NDL" });
        return args;
    }

    /// <summary>Common robocopy switches for restoring into the profile.</summary>
    private List<string> ProfileRestoreArgs(string source, string target)
    {
        var args = new List<string> { Quote(source), Quote(target) };
        args.AddRange(ProfileExcludes.RestoreSwitches());
        if (_cancel.FastMode) args.AddRange(new[] { "/NP", "/NDL" });
        return args;
    }

    /// <summary>Backs up only AppData - the caches stay out as always.</summary>
    public async Task BackupAppDataOnly()
    {
        var source = Path.Combine(SourcePath, "AppData");
        if (!Directory.Exists(source))
        {
            _log(Loc.Tr($"[FEHLER] AppData nicht gefunden: {source}", $"[ERROR] AppData not found: {source}"));
            return;
        }
        var target = Path.Combine(BackupPath, BackupFolders.Profile, "AppData");
        if (ProfileExcludes.IsInside(target, source))
        {
            _log(Loc.Tr("[FEHLER] Ziel liegt im Quellverzeichnis. Abbruch.", "[ERROR] Target is inside the source directory. Aborting."));
            return;
        }

        var args = ProfileBackupArgs(source, target);
        // The same list as for the profile backup, only the part inside AppData.
        foreach (var ex in ProfileExcludes.Build(SourcePath, includeAppData: true, includeCloud: true))
            if (ProfileExcludes.IsInside(ex, source) && Directory.Exists(ex)) { args.Add("/XD"); args.Add(Quote(ex)); }

        _log(Loc.Tr("[INFO] Sichere AppData (ohne den Rest des Profils, Zwischenspeicher bleiben ausgenommen)...",
                    "[INFO] Backing up AppData (without the rest of the profile, caches remain excluded)..."));
        var skips = new RobocopySkips(source);
        var code = await _runner.RunRobocopyAsync(string.Join(" ", args), _log, OnFilesProgress, skips);
        if (_cancel.IsCancelled) return;
        var skippedOnly = ReportAppDataSkips(skips, code);
        if (code < 8)
            _log(Loc.Tr("[ERFOLG] AppData gesichert.", "[SUCCESS] AppData backed up."));
        else if (skippedOnly)
            _log(Loc.Tr("[ERFOLG] AppData gesichert - bis auf die oben genannten gesperrten bzw. verschwundenen Dateien.",
                        "[SUCCESS] AppData backed up - except for the locked or vanished files listed above."));
        else
            _log(Loc.Tr($"[FEHLER] AppData: Robocopy Fehlercode {code}", $"[ERROR] AppData: Robocopy error code {code}"));
    }

    /// <summary>Backs up only the detected cloud folders, each on its own.</summary>
    public async Task BackupCloudOnly()
    {
        var folder = CloudProviders.Detect(SourcePath);
        if (folder.Count == 0)
        {
            _log(Loc.Tr("[WARNUNG] Im Profil wurde kein Cloud-Ordner gefunden - nichts zu sichern.",
                        "[WARNING] No cloud folder was found in the profile - nothing to back up."));
            return;
        }
        _log(Loc.Tr($"[INFO] Sichere Cloud-Ordner (ohne den Rest des Profils): {CloudProviders.Summarize(folder)}",
                    $"[INFO] Backing up cloud folders (without the rest of the profile): {CloudProviders.Summarize(folder)}"));

        foreach (var cloud in folder)
        {
            if (_cancel.IsCancelled) return;
            var name = Path.GetFileName(cloud.Path);
            var target = Path.Combine(BackupPath, BackupFolders.Profile, name);
            if (ProfileExcludes.IsInside(target, cloud.Path))
            {
                _log(Loc.Tr($"[FEHLER] {cloud.Provider}: Ziel liegt im Cloud-Ordner selbst. Übersprungen.",
                            $"[ERROR] {cloud.Provider}: target is inside the cloud folder itself. Skipped."));
                continue;
            }
            var code = await _runner.RunRobocopyAsync(string.Join(" ", ProfileBackupArgs(cloud.Path, target)), _log, OnFilesProgress);
            if (_cancel.IsCancelled) return;
            _log(code < 8
                ? Loc.Tr($"[ERFOLG] {cloud.Provider} gesichert: \"{name}\"", $"[SUCCESS] {cloud.Provider} backed up: \"{name}\"")
                : Loc.Tr($"[FEHLER] {cloud.Provider}: Robocopy Fehlercode {code}", $"[ERROR] {cloud.Provider}: Robocopy error code {code}"));
        }
    }

    /// <summary>Restores only AppData - from the backup, however it was created.</summary>
    public async Task RestoreAppDataOnly()
    {
        var source = Path.Combine(BackupPath, BackupFolders.Profile, "AppData");
        if (!Directory.Exists(source))
        {
            _log(Loc.Tr($"[FEHLER] In der Sicherung liegt kein AppData: {source}", $"[ERROR] The backup contains no AppData: {source}"));
            return;
        }
        var target = Path.Combine(SourcePath, "AppData");
        _log(Loc.Tr("[INFO] Schreibe AppData zurück (ohne den Rest des Profils)...",
                    "[INFO] Restoring AppData (without the rest of the profile)..."));
        await CloseAppDataProgramsAsync();

        var args = ProfileRestoreArgs(source, target);
        // The same excludes as for the profile: caches and the machine-bound
        // state of winget and the Windows shell - even if an older backup still
        // contains them.
        foreach (var ex in ProfileExcludes.Build(Path.Combine(BackupPath, BackupFolders.Profile), includeAppData: true, includeCloud: true))
            if (ProfileExcludes.IsInside(ex, source) && Directory.Exists(ex)) { args.Add("/XD"); args.Add(Quote(ex)); }

        var skips = new RobocopySkips(source, isRestore: true);
        var code = await _runner.RunRobocopyAsync(string.Join(" ", args), _log, OnFilesProgress, skips);
        if (_cancel.IsCancelled) return;
        var skippedOnly = ReportAppDataSkips(skips, code);
        if (code < 8)
            _log(Loc.Tr("[ERFOLG] AppData wiederhergestellt.", "[SUCCESS] AppData restored."));
        else if (skippedOnly)
            _log(Loc.Tr("[ERFOLG] AppData wiederhergestellt - bis auf die oben genannten gesperrten Dateien.",
                        "[SUCCESS] AppData restored - except for the locked files listed above."));
        else
            _log(Loc.Tr($"[FEHLER] AppData: Robocopy Fehlercode {code}", $"[ERROR] AppData: Robocopy error code {code}"));
    }

    /// <summary>
    /// Before restoring AppData, closes the browsers and mail programs from
    /// the catalog that are running.
    ///
    /// After sign-in, Edge usually keeps running invisibly in the background
    /// ("startup boost"). Its files are locked then: part of the profile came
    /// from the backup, the rest stayed the old one - and every locked file
    /// took three lines in the log. The single browser items have always
    /// worked this way.
    /// </summary>
    private async Task CloseAppDataProgramsAsync()
    {
        if (!OperatingSystem.IsWindows()) return;
        var programs = AppCatalog.Programs.Select(a => (a.Name, a.ProcessName))
                                  .Append(("Opera", AppCatalog.Opera.ProcessName));
        var closed = new List<(string Name, string Process)>();
        foreach (var (name, process) in programs)
        {
            bool running;
            try
            {
                var list = System.Diagnostics.Process.GetProcessesByName(process);
                running = list.Length > 0;
                foreach (var pr in list) pr.Dispose();
            }
            catch { continue; }
            if (!running) continue;
            closed.Add((name, process));
        }
        if (closed.Count == 0) return;
        _log(Loc.Tr($"[INFO] Vor dem Zurückschreiben von AppData geschlossen: {string.Join(", ", closed.Select(g => g.Name))} - sonst wären ihre Dateien gesperrt.",
                    $"[INFO] Closed before restoring AppData: {string.Join(", ", closed.Select(g => g.Name))} - otherwise their files would be locked."));
        await KillAndWait(TimeSpan.FromSeconds(20), closed.Select(g => g.Process).ToArray());
    }

    /// <summary>Restores only the cloud folders - as always, next to the original.</summary>
    public async Task RestoreCloudOnly()
    {
        var backup = Path.Combine(BackupPath, BackupFolders.Profile);
        if (!Directory.Exists(backup))
        {
            _log(Loc.Tr("[FEHLER] Backup-Ordner nicht gefunden.", "[ERROR] Backup folder not found."));
            return;
        }
        await RestoreCloudFolders(backup, SourcePath);
    }

    // ------------------------------------------------------------ Browser profiles

    /// <summary>Backs up the profile of a catalog program (Firefox, Edge, Chrome, Brave, Thunderbird).</summary>
    public async Task BackupAppProfile(AppEntry app)
    {
        var source = AppCatalog.PathIn(SourcePath, app.ProfileRel);
        if (!Directory.Exists(source)) { _log(Loc.Tr($"[FEHLER] Pfad nicht gefunden: {source}", $"[ERROR] Path not found: {source}")); return; }

        if (!await CloseProgram(app.Name, false, app.ProcessName))
            _log(Loc.Tr($"[WARNUNG] {app.Name} läuft noch - gesichert wird trotzdem, einzelne Dateien können aber unvollständig sein.",
                        $"[WARNING] {app.Name} is still running - backing up anyway, but individual files may be incomplete."));

        await MirrorAppProfile(app.Name, source, Path.Combine(BackupPath, app.BackupFolder), app.Chromium ? ChromiumCacheExcludes : null);
        if (app.Item == BackupItem.Thunderbird && !_cancel.IsCancelled) await BackupThunderbirdExternal(app.Name, source);
    }

    /// <summary>Restores the profile of a catalog program - installing the program first if needed.</summary>
    public async Task RestoreAppProfile(AppEntry app)
    {
        var mozilla = MozillaProfile.ProgramOf(app);
        var freshInstall = await InstallApp(app.Name, app.ProcessName + ".exe", app.WingetId,
            mozilla is { } m ? () => MozillaInstallationsHere(m.Exe, m.Folder).Count > 0 : null);

        var source = Path.Combine(BackupPath, app.BackupFolder);
        if (!Directory.Exists(source)) { _log(Loc.Tr($"[FEHLER] {app.Name} Backup nicht gefunden.", $"[ERROR] {app.Name} backup not found.")); return; }

        if (!await CloseProgram(app.Name, freshInstall, app.ProcessName))
        {
            _log(Loc.Tr($"[FEHLER] {app.Name} läuft noch und ließ sich nicht beenden - das Profil wird NICHT zurückgeschrieben, sonst überschriebe {app.Name} es beim Beenden wieder. "
                        + $"Bitte {app.Name} vollständig schließen (auch im Infobereich) und den Punkt erneut ausführen.",
                        $"[ERROR] {app.Name} is still running and could not be closed - the profile is NOT restored, {app.Name} would overwrite it again on exit. "
                        + $"Please close {app.Name} completely (including the notification area) and run this item again."));
            return;
        }

        var target = AppCatalog.PathIn(SourcePath, app.ProfileRel);
        if (await RestoreAppDir(app.Name, source, target, app.ProcessName) && MozillaProfile.ProgramOf(app) is { } moz)
        {
            RewriteMozillaPaths(app.Name, target);
            if (app.Item == BackupItem.Thunderbird) await RestoreThunderbirdExternal(app.Name, target);
            SetMozillaDefaultProfile(app.Name, target, moz.Exe, moz.Folder);
        }
    }

    // ------------------------------------------------------------ Firefox/Thunderbird: what ties a profile to the PC

    /// <summary>
    /// Rewrites the old user's paths in prefs.js (mail folders, download
    /// folder, pages from the profile) to the selected profile - like
    /// MozBackup, which adjusts the mail folders in prefs.js on restore.
    /// </summary>
    private void RewriteMozillaPaths(string name, string dataFolder)
    {
        foreach (var profile in MozillaProfile.ProfileFolders(dataFolder))
        {
            try
            {
                var old = MozillaProfile.OldUserFolder(profile);
                if (old is null || ProfileExcludes.SameFolder(old, SourcePath)) continue;
                var n = MozillaProfile.RewritePaths(profile, old, SourcePath);
                if (n > 0)
                    _log(Loc.Tr($"[INFO] {name}: {n} Einstellungen in {Path.GetFileName(profile)}\\prefs.js zeigten auf den Benutzerordner des alten PCs ({old}) - umgestellt auf {SourcePath}.",
                                $"[INFO] {name}: {n} settings in {Path.GetFileName(profile)}\\prefs.js pointed to the old PC's user folder ({old}) - changed to {SourcePath}."));
            }
            catch (Exception ex)
            {
                _log(Loc.Tr($"[WARNUNG] {name}: Pfade in {Path.GetFileName(profile)}\\prefs.js ließen sich nicht umstellen ({ex.Message}).",
                            $"[WARNING] {name}: paths in {Path.GetFileName(profile)}\\prefs.js could not be changed ({ex.Message})."));
            }
        }
    }

    /// <summary>
    /// Will Firefox/Thunderbird reject the profile because it last ran with a
    /// newer major version? Then they create a new, empty profile ("You have
    /// launched an older version"). Typical causes: ESR is installed here
    /// instead of the regular edition, or winget delivers the new major version
    /// only days after the update on the old PC. Firefox only compares the
    /// major version (146.0.1 against 146.0 is fine - verified in CI with the
    /// real Firefox). Resetting does not help: the data may already be in a
    /// newer format, e.g. Firefox recreated the bookmarks. So: report it, with
    /// a remedy.
    /// </summary>
    private void CheckMozillaVersion(string name, string profileFolder, IEnumerable<string> installations)
    {
        if (MozillaProfile.ProfileVersion(profileFolder) is not { } profile) return;
        var here = installations.Select(MozillaProfile.InstalledVersion).OfType<(string Version, string BuildId)>().ToList();
        if (here.Count == 0 || here.Any(i => MozillaProfile.Compare(profile, i) != MozillaProfile.VersionGap.MuchNewer)) return;
        var editions = string.Join(", ", here.Select(i => i.Version));
        _log(Loc.Tr($"[FEHLER] {name}: Das Profil lief zuletzt mit {profile.Version}, hier ist erst {editions} installiert. {name} lehnt ein Profil einer neueren Hauptversion ab und legt ein neues, leeres an. "
                    + $"Bitte {name} aktualisieren (Hilfe > Über {name}, oder winget upgrade) - danach nimmt es das Profil.",
                    $"[ERROR] {name}: the profile last ran with {profile.Version}, only {editions} is installed here. {name} refuses a profile of a newer major version and creates a new, empty one. "
                    + $"Please update {name} (Help > About {name}, or winget upgrade) - then it takes the profile."));
    }

    /// <summary>Thunderbird accounts whose mail lives outside the profile: in the backup and on restore.</summary>
    public const string ThunderbirdExternalFolder = "Thunderbird-Extern";

    /// <remarks>
    /// The JSON names are the German names of version 1.2.8 and older - backups
    /// written by any version stay readable, and older versions read new ones.
    /// </remarks>
    internal sealed class ExternalMailBackup
    {
        [JsonPropertyName("Benutzerordner")] public string UserFolder { get; set; } = "";
        [JsonPropertyName("Postfaecher")] public List<ExternalMailbox> Mailboxes { get; set; } = new();
    }

    /// <summary>The list of mail folders outside the profile, in the backup folder <see cref="ThunderbirdExternalFolder"/>.</summary>
    internal const string ExternalMailFile = "Postfaecher.json";

    /// <summary>Writes the list the way every version so far wrote it - older and newer versions read the same file.</summary>
    internal static string SerializeExternalMail(ExternalMailBackup list)
        => System.Text.Json.JsonSerializer.Serialize(list, DaSiJson.Indented.ExternalMailBackup);

    internal static ExternalMailBackup? DeserializeExternalMail(string json)
        => System.Text.Json.JsonSerializer.Deserialize(json, DaSiJson.Default.ExternalMailBackup);

    internal sealed class ExternalMailbox
    {
        /// <summary>Profile folder relative to the data folder ("Profiles\\abcd.default").</summary>
        [JsonPropertyName("Profil")] public string Profile { get; set; } = "";
        public string Server { get; set; } = "";
        [JsonPropertyName("Ordner")] public string Folder { get; set; } = "";
        /// <summary>Subfolder in Thunderbird-Extern.</summary>
        [JsonPropertyName("Sicherung")] public string BackupSubfolder { get; set; } = "";
    }

    /// <summary>
    /// Backs up the mail of accounts whose folder Thunderbird keeps outside
    /// the profile (Account Settings > Server Settings > Local Directory, e.g.
    /// D:\\Mail). Such mail used to be missing from the backup - MozBackup
    /// includes it. If it lives inside the user profile, the user profile item
    /// already backs it up.
    /// </summary>
    private async Task BackupThunderbirdExternal(string name, string dataFolder)
    {
        var list = new ExternalMailBackup { UserFolder = SourcePath };
        var keepFolder = Path.Combine(BackupPath, ThunderbirdExternalFolder);
        foreach (var profile in MozillaProfile.ProfileFolders(dataFolder))
        {
            foreach (var p in MozillaProfile.MailFoldersOutside(profile))
            {
                if (_cancel.IsCancelled) return;
                if (ProfileExcludes.IsInside(p.Folder, SourcePath))
                {
                    _log(Loc.Tr($"[INFO] {name}: Die Mails von {p.Server} liegen außerhalb des Thunderbird-Profils, aber im Benutzerprofil ({p.Folder}) - sie kommen mit dem Punkt \"Windows Benutzerprofil\" in die Sicherung.",
                                $"[INFO] {name}: the mail of {p.Server} is outside the Thunderbird profile but inside the user profile ({p.Folder}) - it is backed up with \"Windows user profile\"."));
                    continue;
                }
                if (!Directory.Exists(p.Folder))
                {
                    _log(Loc.Tr($"[WARNUNG] {name}: Der Mailordner von {p.Server} fehlt: {p.Folder}",
                                $"[WARNING] {name}: the mail folder of {p.Server} is missing: {p.Folder}"));
                    continue;
                }
                var subfolder = $"{list.Mailboxes.Count + 1}_{p.Server}";
                var args = new List<string> { Quote(p.Folder), Quote(Path.Combine(keepFolder, subfolder)), "/MIR", "/R:1", "/W:1", "/MT:32" };
                if (_cancel.FastMode) args.AddRange(new[] { "/NP", "/NDL" });
                var code = await _runner.RunRobocopyAsync(string.Join(" ", args), _log, OnFilesProgress);
                if (code >= 8)
                {
                    _log(Loc.Tr($"[FEHLER] {name}: Die Mails von {p.Server} ({p.Folder}) ließen sich nicht sichern: ExitCode {code}",
                                $"[ERROR] {name}: the mail of {p.Server} ({p.Folder}) could not be backed up: ExitCode {code}"));
                    continue;
                }
                list.Mailboxes.Add(new ExternalMailbox { Profile = Path.GetRelativePath(dataFolder, profile), Server = p.Server, Folder = p.Folder, BackupSubfolder = subfolder });
                _log(Loc.Tr($"[ERFOLG] {name}: Mails von {p.Server} außerhalb des Profils gesichert ({p.Folder}).",
                            $"[SUCCESS] {name}: mail of {p.Server} outside the profile backed up ({p.Folder})."));
            }
        }
        if (list.Mailboxes.Count > 0)
        {
            Directory.CreateDirectory(keepFolder);
            File.WriteAllText(Path.Combine(keepFolder, ExternalMailFile), SerializeExternalMail(list));
        }
    }

    /// <summary>
    /// Restores the mail of accounts outside the profile: to its old place
    /// (inside the old PC's user folder: into the selected profile's), or - if
    /// that drive does not exist here - into the profile folder; prefs.js is
    /// then adjusted.
    /// </summary>
    private async Task RestoreThunderbirdExternal(string name, string dataFolder)
    {
        var file = Path.Combine(BackupPath, ThunderbirdExternalFolder, ExternalMailFile);
        if (!File.Exists(file)) return;
        ExternalMailBackup? list;
        try { list = DeserializeExternalMail(File.ReadAllText(file)); }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] {name}: Die Liste der Mailordner außerhalb des Profils ist unlesbar ({ex.Message}).",
                        $"[ERROR] {name}: the list of mail folders outside the profile is unreadable ({ex.Message})."));
            return;
        }
        foreach (var p in list?.Mailboxes ?? new List<ExternalMailbox>())
        {
            if (_cancel.IsCancelled) return;
            var profile = Path.Combine(dataFolder, p.Profile);
            var target = p.Folder;
            var root = Path.GetPathRoot(target);
            bool moved = string.IsNullOrEmpty(root) || !Directory.Exists(root);
            if (moved) target = Path.Combine(profile, "Mail", "Extern-" + p.Server);
            var args = new List<string> { Quote(Path.Combine(BackupPath, ThunderbirdExternalFolder, p.BackupSubfolder)), Quote(target), "/E", "/R:1", "/W:1", "/MT:32" };
            if (_cancel.FastMode) args.AddRange(new[] { "/NP", "/NDL" });
            var code = await _runner.RunRobocopyAsync(string.Join(" ", args), _log, OnFilesProgress);
            if (code >= 8)
            {
                _log(Loc.Tr($"[FEHLER] {name}: Die Mails von {p.Server} ließen sich nicht nach {target} zurückschreiben: ExitCode {code}",
                            $"[ERROR] {name}: the mail of {p.Server} could not be restored to {target}: ExitCode {code}"));
                continue;
            }
            if (moved && !MozillaProfile.MoveMailFolder(profile, p.Server, target))
            {
                _log(Loc.Tr($"[FEHLER] {name}: Die Mails von {p.Server} liegen jetzt unter {target}, prefs.js ließ sich aber nicht anpassen.",
                            $"[ERROR] {name}: the mail of {p.Server} is now at {target}, but prefs.js could not be updated."));
                continue;
            }
            _log(moved
                ? Loc.Tr($"[ERFOLG] {name}: Mails von {p.Server} zurückgeschrieben - das Laufwerk von {p.Folder} gibt es hier nicht, sie liegen jetzt im Profil ({target}).",
                         $"[SUCCESS] {name}: mail of {p.Server} restored - the drive of {p.Folder} does not exist here, it is now inside the profile ({target}).")
                : Loc.Tr($"[ERFOLG] {name}: Mails von {p.Server} an ihren Ort außerhalb des Profils zurückgeschrieben ({target}).",
                         $"[SUCCESS] {name}: mail of {p.Server} restored to its place outside the profile ({target})."));
        }
    }

    /// <summary>
    /// Firefox/Thunderbird: register the restored profile as the default of
    /// this installation. Otherwise a Firefox installed in a different folder
    /// than on the old PC (64 instead of 32 bit, for everyone instead of just
    /// the user) picks a new, empty profile.
    /// </summary>
    private void SetMozillaDefaultProfile(string name, string dataFolder, string exe, string folderName)
    {
        var installations = MozillaInstallationsHere(exe, folderName);
        MozillaProfile.Result result;
        try { result = MozillaProfile.Adjust(dataFolder, installations); }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] {name}: Das Profil ließ sich nicht als Standard eintragen ({ex.Message}). {name} legt beim ersten Start womöglich ein neues, leeres Profil an - dann mit \"{exe} -P\" das zurückgeschriebene wählen.",
                        $"[ERROR] {name}: the profile could not be set as default ({ex.Message}). {name} may create a new, empty profile on first start - then pick the restored one with \"{exe} -P\"."));
            return;
        }
        if (result.Profile is null)
        {
            _log(Loc.Tr($"[WARNUNG] {name}: In der Sicherung steht kein Profil in profiles.ini - {name} wählt selbst.",
                        $"[WARNING] {name}: the backup lists no profile in profiles.ini - {name} chooses by itself."));
            return;
        }

        var profileName = string.IsNullOrEmpty(result.Name) ? result.Profile : $"\"{result.Name}\" ({result.Profile})";
        var old = result.OldKeys.Select(k => MozillaProfile.KnownLocation(k, folderName, SourcePath) ?? k).ToList();
        if (result.Current.Count == 0)
        {
            _log(Loc.Tr($"[WARNUNG] {name} ist auf diesem PC nicht installiert. Das Profil {profileName} ist als Standard eingetragen - {name} übernimmt es beim ersten Start nach der Installation.",
                        $"[WARNING] {name} is not installed on this PC. The profile {profileName} is set as default - {name} takes it over on the first start after installation."));
            return;
        }
        var here = string.Join(", ", result.Current.Select(n => n.Folder));
        if (result.AlreadyMatching)
            _log(Loc.Tr($"[INFO] {name}: Profil {profileName} ist Standard für {here} - wie auf dem alten PC.",
                        $"[INFO] {name}: profile {profileName} is the default for {here} - as on the old PC."));
        else
            _log(Loc.Tr($"[INFO] {name}: Profil {profileName} ist jetzt Standard für {here}. Auf dem alten PC lief {name} aus {(old.Count > 0 ? string.Join(", ", old) : "einem unbekannten Ordner")} - ohne diese Anpassung legte {name} beim ersten Start ein neues, leeres Profil an.",
                        $"[INFO] {name}: profile {profileName} is now the default for {here}. On the old PC {name} ran from {(old.Count > 0 ? string.Join(", ", old) : "an unknown folder")} - without this adjustment {name} would have created a new, empty profile on first start."));
        if (result.ProfileDir is not null) CheckMozillaVersion(name, result.ProfileDir, result.Current.Select(n => n.Folder));
    }

    /// <summary>Tests only: installation folders instead of the real search.</summary>
    internal List<string>? TestInstallations { get; set; }

    /// <summary>The installation folders of Firefox/Thunderbird on this PC (fixed in the tests).</summary>
    private List<string> MozillaInstallationsHere(string exe, string folderName)
        => TestInstallations ?? (OperatingSystem.IsWindows() ? MozillaProfile.Installations(exe, folderName, SourcePath) : new List<string>());

    // ------------------------------------------------------------ Opera (all editions)

    /// <summary>
    /// Backs up every Opera edition of the user (Opera, Opera GX, Beta ...) into
    /// its own subfolder of "Opera-Profil".
    /// </summary>
    public async Task BackupOpera()
    {
        var root = AppCatalog.PathIn(SourcePath, AppCatalog.Opera.Rel);
        var variants = AppCatalog.Opera.Variants(root);
        if (variants.Count == 0)
        {
            _log(Loc.Tr($"[FEHLER] Kein Opera-Profil gefunden unter: {root}", $"[ERROR] No Opera profile found under: {root}"));
            return;
        }
        var names = string.Join(", ", variants.Select(AppCatalog.Opera.DisplayName));
        _log(Loc.Tr($"[INFO] Gefundene Opera-Fassungen: {names}", $"[INFO] Opera editions found: {names}"));

        // All editions run as opera.exe - closing it once is enough.
        if (!await CloseProgram("Opera", false, OperaProcesses))
            _log(Loc.Tr("[WARNUNG] Opera läuft noch - gesichert wird trotzdem, einzelne Dateien können aber unvollständig sein.",
                        "[WARNING] Opera is still running - backing up anyway, but individual files may be incomplete."));

        foreach (var v in variants)
        {
            if (_cancel.IsCancelled) return;
            await MirrorAppProfile(AppCatalog.Opera.DisplayName(v), Path.Combine(root, v),
                                   Path.Combine(BackupPath, AppCatalog.Opera.BackupFolder, v), ChromiumCacheExcludes);
        }
    }

    /// <summary>Restores every backed-up Opera edition, each to its own place.</summary>
    public async Task RestoreOpera()
    {
        var source = Path.Combine(BackupPath, AppCatalog.Opera.BackupFolder);
        var variants = AppCatalog.Opera.Variants(source);
        if (variants.Count == 0)
        {
            _log(Loc.Tr("[FEHLER] Opera Backup nicht gefunden.", "[ERROR] Opera backup not found."));
            return;
        }
        var target = AppCatalog.PathIn(SourcePath, AppCatalog.Opera.Rel);
        foreach (var v in variants)
        {
            if (_cancel.IsCancelled) return;
            var name = AppCatalog.Opera.DisplayName(v);
            var freshInstall = await InstallOpera(v);
            if (!await CloseProgram(name, freshInstall, OperaProcesses))
            {
                _log(Loc.Tr($"[FEHLER] {name} läuft noch und ließ sich nicht beenden - das Profil wird NICHT zurückgeschrieben. Bitte Opera vollständig schließen und den Punkt erneut ausführen.",
                            $"[ERROR] {name} is still running and could not be closed - the profile is NOT restored. Please close Opera completely and run this item again."));
                continue;
            }
            await RestoreAppDir(name, Path.Combine(source, v), Path.Combine(target, v), OperaProcesses);
        }
    }

    /// <summary>Opera itself and its helpers that keep files in the profile open.</summary>
    private static readonly string[] OperaProcesses = { AppCatalog.Opera.ProcessName, "opera_autoupdate", "browser_assistant" };

    /// <summary>
    /// Is this Opera edition installed? Opera usually installs for the user
    /// only (AppData\Local\Programs\&lt;edition&gt;), less often for everyone
    /// (Program Files). Otherwise via winget - if the package is known.
    /// </summary>
    /// <returns>true if the edition was installed just now.</returns>
    private async Task<bool> InstallOpera(string variant)
    {
        if (_cancel.IsCancelled) return false;
        var name = AppCatalog.Opera.DisplayName(variant);
        var locations = new[]
        {
            Path.Combine(SourcePath, "AppData", "Local", "Programs", name, "opera.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), name, "opera.exe"),
        };
        if (locations.Any(File.Exists))
        {
            _log(Loc.Tr($"[INFO] {name} ist bereits installiert.", $"[INFO] {name} is already installed."));
            return false;
        }
        var id = AppCatalog.Opera.WingetId(variant);
        if (id is null)
        {
            _log(Loc.Tr($"[WARNUNG] {name} ist nicht installiert und lässt sich nicht automatisch nachinstallieren. Bitte von Hand installieren - das Profil wird trotzdem zurückgeschrieben.",
                        $"[WARNING] {name} is not installed and cannot be installed automatically. Please install it manually - the profile is restored anyway."));
            return false;
        }
        return await InstallViaWinget(name, id);
    }

    // ------------------------------------------------------------ Program profiles: shared flow

    /// <summary>Mirrors a program profile into the backup.</summary>
    private async Task MirrorAppProfile(string name, string source, string target, string[]? excludeDirs)
    {
        var args = new List<string> { Quote(source), Quote(target), "/MIR", "/R:1", "/W:1", "/MT:32" };
        if (_cancel.FastMode) args.AddRange(new[] { "/NP", "/NDL" });
        foreach (var ex in excludeDirs ?? Array.Empty<string>()) { args.Add("/XD"); args.Add(Quote(ex)); }

        var code = await _runner.RunRobocopyAsync(string.Join(" ", args), _log, OnFilesProgress);
        if (_cancel.IsCancelled) return;
        _log(code < 8 ? Loc.Tr($"[ERFOLG] {name} Profil gesichert.", $"[SUCCESS] {name} profile backed up.")
                      : Loc.Tr($"[FEHLER] {name}: ExitCode {code}", $"[ERROR] {name}: ExitCode {code}"));
    }

    /// <summary>
    /// Restores a program profile. An existing profile is moved aside first
    /// ("..._alt_&lt;time&gt;"), not deleted.
    /// </summary>
    /// <param name="processes">
    /// The program's processes. If one of them is running again after copying,
    /// it is closed and the profile copied once more - otherwise it would
    /// overwrite the restored profile when it exits.
    /// </param>
    /// <returns>true if the profile is completely in place.</returns>
    private async Task<bool> RestoreAppDir(string name, string source, string target, params string[] processes)
    {
        if (Directory.Exists(target))
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var oldDir = $"{target}_alt_{stamp}";
            try
            {
                Directory.Move(target, oldDir);
                _log(Loc.Tr($"[INFO] Bisheriges {name}-Profil gesichert nach: {oldDir}", $"[INFO] Previous {name} profile moved to: {oldDir}"));
            }
            catch (Exception ex)
            {
                // The existing profile used to be DELETED recursively here. That fails for
                // the same reason as moving it - a file that is still locked - but only
                // after part of it is already gone. What remained was a half-deleted
                // profile, and if the restore failed afterwards, there was none at all.
                // Aborting is the only answer here that cannot break anything.
                _log(Loc.Tr($"[FEHLER] Das bisherige {name}-Profil ließ sich nicht beiseitelegen ({ex.Message}). "
                            + $"Wiederherstellung abgebrochen - am bestehenden Profil wurde nichts verändert. "
                            + $"Bitte {name} vollständig schließen und erneut versuchen.",
                            $"[ERROR] The existing {name} profile could not be moved aside ({ex.Message}). "
                            + $"Restore aborted - the existing profile was left untouched. "
                            + $"Please close {name} completely and try again."));
                return false;
            }
        }
        var parent = Path.GetDirectoryName(target);
        if (parent != null && !Directory.Exists(parent)) Directory.CreateDirectory(parent);

        var args = new List<string> { Quote(source), Quote(target), "/MIR", "/R:1", "/W:1", "/MT:32" };
        if (_cancel.FastMode) args.AddRange(new[] { "/NP", "/NDL" });

        var code = await _runner.RunRobocopyAsync(string.Join(" ", args), _log, OnFilesProgress);
        if (_cancel.IsCancelled) return false;

        // If the program started while copying (installer, autostart, user), it
        // holds a fresh profile of its own open.
        if (processes.Length > 0 && OperatingSystem.IsWindows() && IsRunning(processes))
        {
            _log(Loc.Tr($"[WARNUNG] {name} wurde während des Kopierens gestartet - wird beendet, und das Profil wird noch einmal zurückgeschrieben.",
                        $"[WARNING] {name} was started while copying - it is closed and the profile is restored once more."));
            if (await KillAndWait(TimeSpan.FromSeconds(20), processes))
            {
                code = await _runner.RunRobocopyAsync(string.Join(" ", args), _log, OnFilesProgress);
                if (_cancel.IsCancelled) return false;
            }
        }

        if (code >= 8)
        {
            _log(Loc.Tr($"[FEHLER] {name}: ExitCode {code}", $"[ERROR] {name}: ExitCode {code}"));
            return false;
        }

        // Are the files the profile depends on exactly as backed up?
        var differing = ProfileComparison.Differences(source, target);
        if (differing.Count > 0)
        {
            _log(Loc.Tr($"[FEHLER] {name}: Das Profil steht nicht vollständig im Ziel - abweichend: {string.Join(", ", differing.Take(8))}{(differing.Count > 8 ? ", ..." : "")}. "
                        + $"Meist lief {name} dabei. Bitte {name} vollständig schließen (auch im Infobereich) und den Punkt erneut ausführen.",
                        $"[ERROR] {name}: the profile is not complete in the target - differing: {string.Join(", ", differing.Take(8))}{(differing.Count > 8 ? ", ..." : "")}. "
                        + $"Usually {name} was running meanwhile. Please close {name} completely (including the notification area) and run this item again."));
            return false;
        }

        var profile = ProfileComparison.Profiles(target);
        _log(profile.Count > 0
            ? Loc.Tr($"[ERFOLG] {name} Profil wiederhergestellt ({string.Join(", ", profile)}).", $"[SUCCESS] {name} profile restored ({string.Join(", ", profile)}).")
            : Loc.Tr($"[ERFOLG] {name} Profil wiederhergestellt.", $"[SUCCESS] {name} profile restored."));
        return true;
    }

    // ------------------------------------------------------------ Folders under C:\

    /// <summary>
    /// Backs up the selected folders under C:\ to "C-Ordner\&lt;name&gt;" -
    /// mirrored like the program profiles. robocopy does not follow junctions
    /// (/XJ); if the backup target lies inside one of the folders, it is left
    /// out.
    /// </summary>
    public async Task BackupDriveFolders(IReadOnlyList<string> folder)
    {
        if (folder.Count == 0)
        {
            _log(Loc.Tr("[INFO] Keine Ordner gewählt - nichts zu sichern.", "[INFO] No folders selected - nothing to back up."));
            return;
        }
        var target = Path.Combine(BackupPath, DriveFolders.BackupFolder);
        Directory.CreateDirectory(target);
        int error = 0;
        foreach (var source in folder)
        {
            if (_cancel.IsCancelled) return;
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
            if (!Directory.Exists(source))
            {
                _log(Loc.Tr($"[WARNUNG] {source} gibt es nicht (mehr) - übersprungen.", $"[WARNING] {source} does not exist (any more) - skipped."));
                continue;
            }
            var args = new List<string> { Quote(source), Quote(Path.Combine(target, name)), "/MIR", "/XJ", "/R:1", "/W:1", "/MT:32" };
            if (_cancel.FastMode) args.AddRange(new[] { "/NP", "/NDL" });
            if (DriveFolders.Contains(source, BackupPath)) { args.Add("/XD"); args.Add(Quote(BackupPath)); }

            _log(Loc.Tr($"[INFO] Sichere {source} ...", $"[INFO] Backing up {source} ..."));
            var code = await _runner.RunRobocopyAsync(string.Join(" ", args), _log, OnFilesProgress);
            if (_cancel.IsCancelled) return;
            if (code < 8) _log(Loc.Tr($"[ERFOLG] {source} gesichert.", $"[SUCCESS] {source} backed up."));
            else { error++; _log(Loc.Tr($"[FEHLER] {source}: ExitCode {code}", $"[ERROR] {source}: ExitCode {code}")); }
        }
        if (error == 0 && folder.Count > 1)
            _log(Loc.Tr($"[ERFOLG] {folder.Count} Ordner von {DriveFolders.Root} gesichert.", $"[SUCCESS] {folder.Count} folders from {DriveFolders.Root} backed up."));
    }

    /// <summary>
    /// Restores the selected folders to C:\&lt;name&gt;. Only adds (/E, not
    /// /MIR): whatever is already there stays - and if a file there is newer
    /// than in the backup, it stays as well (/XO).
    /// </summary>
    public async Task RestoreDriveFolders(IReadOnlyList<string> names)
    {
        var source = Path.Combine(BackupPath, DriveFolders.BackupFolder);
        if (!Directory.Exists(source))
        {
            _log(Loc.Tr($"[FEHLER] Keine Ordner von {DriveFolders.Root} in der Sicherung gefunden.", $"[ERROR] No folders from {DriveFolders.Root} found in the backup."));
            return;
        }
        if (names.Count == 0)
        {
            _log(Loc.Tr("[INFO] Keine Ordner gewählt - nichts wiederherzustellen.", "[INFO] No folders selected - nothing to restore."));
            return;
        }
        foreach (var name in names)
        {
            if (_cancel.IsCancelled) return;
            var from = Path.Combine(source, name);
            var dest = Path.Combine(DriveFolders.Root, name);
            if (!Directory.Exists(from))
            {
                _log(Loc.Tr($"[WARNUNG] {name} liegt nicht in der Sicherung - übersprungen.", $"[WARNING] {name} is not in the backup - skipped."));
                continue;
            }
            _log(Directory.Exists(dest)
                ? Loc.Tr($"[INFO] {dest} gibt es schon - wird ergänzt; neuere Dateien dort bleiben.", $"[INFO] {dest} already exists - it is added to; newer files there are kept.")
                : Loc.Tr($"[INFO] Stelle {dest} wieder her ...", $"[INFO] Restoring {dest} ..."));
            var args = new List<string> { Quote(from), Quote(dest), "/E", "/XO", "/R:1", "/W:1", "/MT:32" };
            if (_cancel.FastMode) args.AddRange(new[] { "/NP", "/NDL" });
            var code = await _runner.RunRobocopyAsync(string.Join(" ", args), _log, OnFilesProgress);
            if (_cancel.IsCancelled) return;
            _log(code < 8 ? Loc.Tr($"[ERFOLG] {dest} wiederhergestellt.", $"[SUCCESS] {dest} restored.")
                          : Loc.Tr($"[FEHLER] {dest}: ExitCode {code}", $"[ERROR] {dest}: ExitCode {code}"));
        }
    }

    // ------------------------------------------------------------ Wi-Fi

    /// <summary>
    /// The folder netsh writes to and reads from - without blanks.
    ///
    /// Seen on 2026-12-02: with the backup in "E:\Neuer Ordner\..." netsh
    /// refused the export with "Die Syntax für den Dateinamen, Verzeichnisnamen
    /// oder die Datenträgerbezeichnung ist falsch" (error 123), although the path
    /// was quoted. The same command into a folder without blanks worked. PrintBrm
    /// reacts the same way (0x8007007B) and goes through the temp folder too.
    /// The Windows folder never contains blanks; the user's temp folder can
    /// ("C:\Users\Max Muster\...").
    /// </summary>
    internal static string WlanWorkFolder()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var windowsTemp = windows.Length > 0 ? Path.Combine(windows, "Temp") : "";
        var baseFolder = windowsTemp.Length > 0 && Directory.Exists(windowsTemp) && !windowsTemp.Contains(' ') ? windowsTemp : Path.GetTempPath();
        return Path.Combine(baseFolder, "DaSi-WLAN");
    }

    /// <summary>
    /// An empty work folder for netsh. The profiles in it carry the keys in
    /// clear text - so it is emptied before and removed after each use.
    /// </summary>
    private static string FreshWlanWorkFolder()
    {
        var folder = WlanWorkFolder();
        RemoveWlanWorkFolder(folder);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static void RemoveWlanWorkFolder(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); } catch { /* ignore */ }
    }

    public async Task ExportWlan()
    {
        var destDir = Path.Combine(BackupPath, BackupFolders.Wifi);
        Directory.CreateDirectory(destDir);
        _log(Loc.Tr("[INFO] Exportiere WLAN Profile...", "[INFO] Exporting WiFi profiles..."));

        // netsh writes into a work folder without blanks, the tool copies the
        // files into the backup afterwards (see WlanWorkFolder).
        var work = FreshWlanWorkFolder();
        try
        {
            var r = await _runner.RunAsync("netsh", $"wlan export profile folder=\"{work}\" key=clear",
                                           SystemHelpers.ConsoleEncoding);

            // This used to say "[ERFOLG]" every time - even if netsh did not run at
            // all or refused. Typical on a PC without a Wi-Fi adapter: "The Wireless
            // AutoConfig Service (wlansvc) is not running."
            if (!r.Started)
            {
                _log(Loc.Tr($"[FEHLER] netsh konnte nicht gestartet werden: {r.StartError}",
                            $"[ERROR] netsh could not be started: {r.StartError}"));
                return;
            }
            if (r.ExitCode != 0)
            {
                _log(Loc.Tr($"[FEHLER] WLAN-Export fehlgeschlagen (ExitCode {r.ExitCode}): {r.Output.Trim()}",
                            $"[ERROR] WiFi export failed (ExitCode {r.ExitCode}): {r.Output.Trim()}"));
                return;
            }
            var files = Directory.GetFiles(work, "*.xml");
            foreach (var f in files) File.Copy(f, Path.Combine(destDir, Path.GetFileName(f)), overwrite: true);
            _log(files.Length > 0
                ? Loc.Tr($"[ERFOLG] {files.Length} WLAN-Profile exportiert. Sie enthalten die Schlüssel im Klartext - den Sicherungsordner entsprechend schützen.",
                         $"[SUCCESS] {files.Length} WiFi profiles exported. They contain the keys in clear text - protect the backup folder accordingly.")
                : Loc.Tr("[WARNUNG] Auf diesem Rechner sind keine WLAN-Profile gespeichert.",
                         "[WARNING] No WiFi profiles are stored on this computer."));
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] WLAN-Profile konnten nicht in die Sicherung kopiert werden: {ex.Message}",
                        $"[ERROR] The WiFi profiles could not be copied into the backup: {ex.Message}"));
        }
        finally { RemoveWlanWorkFolder(work); }
    }

    public async Task ImportWlan()
    {
        var srcDir = Path.Combine(BackupPath, BackupFolders.Wifi);
        if (!Directory.Exists(srcDir)) { _log(Loc.Tr("[FEHLER] WLAN Ordner nicht gefunden.", "[ERROR] WiFi folder not found.")); return; }
        _log(Loc.Tr("[INFO] Importiere WLAN Profile...", "[INFO] Importing WiFi profiles..."));
        int ok = 0, error = 0;

        // Like the export: netsh reads a copy with a plain name from a folder
        // without blanks - not the backup's path and not the file name, which
        // carries the network name ("WLAN-FRITZ!Box 7590 XY.xml"). The profile's
        // name is inside the file, the file name does not matter to netsh.
        var work = FreshWlanWorkFolder();
        try
        {
            int number = 0;
            foreach (var xml in Directory.GetFiles(srcDir, "*.xml"))
            {
                var copy = Path.Combine(work, $"{++number}.xml");
                ProcessResult r;
                try
                {
                    File.Copy(xml, copy, overwrite: true);
                    r = await _runner.RunAsync("netsh", $"wlan add profile filename=\"{copy}\"", SystemHelpers.ConsoleEncoding);
                }
                catch (Exception ex) { r = new ProcessResult(-1, "", ex.Message); }
                finally { try { File.Delete(copy); } catch { /* ignore */ } }
                if (r.Started && r.ExitCode == 0) { ok++; continue; }
                error++;
                _log(Loc.Tr($"    -> [FEHLER] {Path.GetFileNameWithoutExtension(xml)}: {(r.StartError ?? r.Output).Trim()}",
                            $"    -> [ERROR] {Path.GetFileNameWithoutExtension(xml)}: {(r.StartError ?? r.Output).Trim()}"));
            }
        }
        finally { RemoveWlanWorkFolder(work); }
        _log(error == 0
            ? Loc.Tr($"[ERFOLG] {ok} WLAN-Profile importiert.", $"[SUCCESS] {ok} WiFi profiles imported.")
            : Loc.Tr($"[FEHLER] WLAN-Import: {ok} importiert, {error} fehlgeschlagen.",
                     $"[ERROR] WiFi import: {ok} imported, {error} failed."));
    }

    // ------------------------------------------------------------ Printers

    /// <summary>
    /// Finds the path to PrintBrm.exe (Print Backup Recovery Migration). It is
    /// Microsoft's official printer migration tool and saves queues, drivers,
    /// ports and settings into ONE file.
    /// </summary>
    private static string? FindPrintBrm()
    {
        try
        {
            var path = Path.Combine(Environment.SystemDirectory, "spool", "tools", "PrintBrm.exe");
            if (File.Exists(path)) return path;
        }
        catch { /* ignore */ }
        return null;
    }

    /// <summary>
    /// The error PrintBrm names in its output - null if none.
    ///
    /// PrintBrm exits with code 0 even when it fails, e.g. on an unusable
    /// backup file: "The following error occurred: 0x80070057. / The parameter
    /// is incorrect." (verified on Windows). The error code (HRESULT 0x8...)
    /// gives it away - in every language.
    /// </summary>
    internal static string? PrintBrmError(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return null;
        var lines = output.Split('\n').Select(z => z.Trim()).Where(z => z.Length > 0).ToList();
        var i = lines.FindIndex(z => System.Text.RegularExpressions.Regex.IsMatch(z, @"\b0x8[0-9A-Fa-f]{7}\b"));
        // The line with the code and the explanation after it.
        return i < 0 ? null : string.Join(" ", lines.Skip(i).Take(2));
    }

    public async Task ExportPrinters()
    {
        var brm = FindPrintBrm();
        if (brm is null)
        {
            _log(Loc.Tr("[FEHLER] PrintBrm.exe wurde nicht gefunden. Druckersicherung nicht möglich.",
                        "[ERROR] PrintBrm.exe was not found. Printer backup is not possible."));
            return;
        }

        var destDir = Path.Combine(BackupPath, BackupFolders.Printers);
        Directory.CreateDirectory(destDir);
        var finalFile = Path.Combine(destDir, BackupFolders.PrinterExport);

        // PrintBrm does not reliably cope with paths containing special characters
        // (e.g. '#') or with network/removable drives (error 0x8007007b). So back
        // up to a short temp path first and copy to the target afterwards.
        var tmpDir = Path.GetTempPath();
        var tmpName = "WDST_Printers.printerExport";
        var tmpFile = Path.Combine(tmpDir, tmpName);
        try { if (File.Exists(tmpFile)) File.Delete(tmpFile); } catch { /* ignore */ }

        _log(Loc.Tr("[INFO] Sichere Drucker, Treiber und Ports (das kann einen Moment dauern)...",
                    "[INFO] Backing up printers, drivers and ports (this may take a moment)..."));

        // PrintBrm is extremely picky about the path argument (error 0x8007007b).
        // What works reliably: run it with the temp folder as working directory
        // and pass only the BARE file name without a path to -F.
        var r = await _runner.RunAsync(brm, $"-B -F {tmpName}",
                                       SystemHelpers.ConsoleEncoding, 600000, tmpDir);

        if (!r.Started)
        {
            _log(Loc.Tr($"[FEHLER] PrintBrm konnte nicht gestartet werden: {r.StartError}",
                        $"[ERROR] PrintBrm could not be started: {r.StartError}"));
            return;
        }

        // Success is judged by the temp file existing (PrintBrm does not always
        // return a clean exit code).
        if (File.Exists(tmpFile) && new FileInfo(tmpFile).Length > 0)
        {
            try
            {
                try { if (File.Exists(finalFile)) File.Delete(finalFile); } catch { /* ignore */ }
                File.Move(tmpFile, finalFile);
                var mb = Math.Round(new FileInfo(finalFile).Length / 1048576.0, 1);
                _log(Loc.Tr($"[ERFOLG] Drucker gesichert nach: {finalFile} ({mb} MB)",
                            $"[SUCCESS] Printers backed up to: {finalFile} ({mb} MB)"));
            }
            catch (Exception ex)
            {
                _log(Loc.Tr($"[FEHLER] Konnte die Sicherung nicht ans Ziel kopieren: {ex.Message}",
                            $"[ERROR] Could not copy the backup to the target: {ex.Message}"));
            }
        }
        else
        {
            _log(Loc.Tr("[FEHLER] Druckersicherung fehlgeschlagen - es wurde keine Datei erzeugt.",
                        "[ERROR] Printer backup failed - no file was created."));
            if (!string.IsNullOrWhiteSpace(r.Output))
                _log(Loc.Tr("[INFO] PrintBrm-Ausgabe: ", "[INFO] PrintBrm output: ") + PrintBrmReport.Clean(r.Output));
            _log(Loc.Tr("[INFO] Mögliche Ursache: Der Druckwarteschlangen-Dienst (Spooler) läuft nicht.",
                        "[INFO] Possible cause: the Print Spooler service is not running."));
        }
    }

    public async Task ImportPrinters()
    {
        var brm = FindPrintBrm();
        if (brm is null)
        {
            _log(Loc.Tr("[FEHLER] PrintBrm.exe wurde nicht gefunden. Wiederherstellung nicht möglich.",
                        "[ERROR] PrintBrm.exe was not found. Restore is not possible."));
            return;
        }

        var file = Path.Combine(BackupPath, BackupFolders.Printers, BackupFolders.PrinterExport);
        if (!File.Exists(file))
        {
            _log(Loc.Tr("[FEHLER] Keine Druckersicherung gefunden.", "[ERROR] No printer backup found."));
            return;
        }

        _log(Loc.Tr("[INFO] Stelle Drucker, Treiber und Ports wieder her (das kann einen Moment dauern)...",
                    "[INFO] Restoring printers, drivers and ports (this may take a moment)..."));

        // PrintBrm copes badly with paths containing special characters: copy to temp first.
        var tmpDir = Path.GetTempPath();
        var tmpName = "WDST_Printers.printerExport";
        var tmpFile = Path.Combine(tmpDir, tmpName);
        try
        {
            if (File.Exists(tmpFile)) File.Delete(tmpFile);
            File.Copy(file, tmpFile);
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] Konnte die Sicherung nicht vorbereiten: {ex.Message}",
                        $"[ERROR] Could not prepare the backup: {ex.Message}"));
            return;
        }

        // -R = restore, -O FORCE = overwrite. In the temp folder with the bare file name.
        var r = await _runner.RunAsync(brm, $"-R -F {tmpName} -O FORCE",
                                       SystemHelpers.ConsoleEncoding, 900000, tmpDir);

        try { if (File.Exists(tmpFile)) File.Delete(tmpFile); } catch { /* ignore */ }

        if (!r.Started)
        {
            _log(Loc.Tr($"[FEHLER] PrintBrm konnte nicht gestartet werden: {r.StartError}",
                        $"[ERROR] PrintBrm could not be started: {r.StartError}"));
            return;
        }

        var output = PrintBrmReport.Clean(r.Output);
        var networkHint = Loc.Tr("[INFO] Hinweis: Netzwerkdrucker sind nur erreichbar, wenn der Druckserver verfügbar ist.",
                                 "[INFO] Note: network printers are only reachable if the print server is available.");

        // Single objects that failed: PrintBrm still exits with 0. Report how
        // many came back and what is missing why - not "failed" for all.
        var report = PrintBrmReport.Describe(PrintBrmReport.Parse(output), PrintBrmReport.DriverInstalled);
        if (report is not null)
        {
            foreach (var line in report) _log(line);
            _log(networkHint);
            _log(Loc.Tr("[INFO] PrintBrm-Ausgabe: ", "[INFO] PrintBrm output: ") + output);
            return;
        }

        // PrintBrm exits with 0 on some failures as well - e.g. with an unusable
        // backup file. This used to say "[ERFOLG]" then.
        var error = PrintBrmError(output);
        if (r.ExitCode == 0 && error is null)
        {
            _log(Loc.Tr("[ERFOLG] Drucker wiederhergestellt.", "[SUCCESS] Printers restored."));
            _log(networkHint);
        }
        else
        {
            _log(Loc.Tr($"[FEHLER] Druckerwiederherstellung fehlgeschlagen (ExitCode: {r.ExitCode}{(error is null ? "" : ", " + error)}).",
                        $"[ERROR] Printer restore failed (ExitCode: {r.ExitCode}{(error is null ? "" : ", " + error)})."));
            if (output.Length > 0)
                _log(Loc.Tr("[INFO] PrintBrm-Ausgabe: ", "[INFO] PrintBrm output: ") + output);
        }
    }

    // ------------------------------------------------------------ Wallpaper

    // Old format (up to 1.2.6): the image's original path and the backed-up
    // profile next to it - see BackupFolders.
    private const string WallpaperPathFile = BackupFolders.LegacyWallpaperPathFile;
    private const string WallpaperProfileFile = BackupFolders.LegacyWallpaperProfileFile;

    /// <summary>
    /// Backs up the wallpaper into its folder (Design\Hintergrund): an image
    /// (the file next to Hintergrund.json) or a solid color. null if there is nothing fixed to back up
    /// (slideshow, Spotlight, image gone) - the log says so.
    /// </summary>
    private async Task<WallpaperSetting?> BackupWallpaper(string folder, DesignTarget target)
    {
        var state = UserWallpaper.Read(target.Root);
        var src = state.Image;
        string? colorText = state.Color, style = state.Style, tiles = state.Tile;
        var kind = Wallpaper.Determine(src, src is not null && File.Exists(src), state.BackgroundType, colorText);

        // The registered image was deleted, but Windows still shows it - from its
        // cache. Then back that up.
        if (kind == WallpaperKind.Unknown && src is not null && !File.Exists(src)
            && Wallpaper.Cache(SourcePath) is { } interimFolder && File.Exists(interimFolder))
        {
            _log(Loc.Tr($"[INFO] Das eingetragene Hintergrundbild gibt es nicht mehr ({src}) - gesichert wird das Bild, das Windows gerade zeigt.",
                        $"[INFO] The configured wallpaper no longer exists ({src}) - the image Windows currently shows is backed up."));
            src = interimFolder;
            kind = WallpaperKind.Image;
        }

        // Solid color: there is no image - the color is backed up.
        if (kind == WallpaperKind.SolidColor && Wallpaper.ReadColor(colorText) is { } color)
        {
            _log(Loc.Tr($"[ERFOLG] Volltonfarbe als Hintergrund gesichert: RGB {color.R}, {color.G}, {color.B} ({Wallpaper.Hex(color)}).",
                        $"[SUCCESS] Solid color background backed up: RGB {color.R}, {color.G}, {color.B} ({Wallpaper.Hex(color)})."));
            return new WallpaperSetting { Kind = WallpaperSetting.KindSolidColor, Color = Wallpaper.ColorText(color) };
        }
        if (kind == WallpaperKind.Changing)
        {
            _log(Loc.Tr("[WARNUNG] Als Hintergrund läuft eine Diashow oder Windows-Blickpunkt - wechselnde Bilder, es gibt kein festes Bild zu sichern.",
                        "[WARNING] The background is a slideshow or Windows Spotlight - changing images, there is no fixed image to back up."));
            return null;
        }
        if (kind != WallpaperKind.Image || src is null)
        {
            _log(Loc.Tr(src is null
                            ? "[WARNUNG] Es konnte kein aktuelles Hintergrundbild und keine Hintergrundfarbe gefunden werden."
                            : $"[WARNUNG] Das eingestellte Hintergrundbild gibt es nicht mehr: {src}",
                        src is null
                            ? "[WARNING] Neither a current wallpaper nor a background color could be found."
                            : $"[WARNING] The configured wallpaper no longer exists: {src}"));
            return null;
        }

        // The image under its original name next to Hintergrund.json - Windows'
        // cache ("TranscodedWallpaper", without extension) as "Hintergrundbild.jpg".
        var fileName = Wallpaper.BackupName(src, ReadHeader(src));
        if (Wallpaper.IsWindowsCache(src))
            _log(Loc.Tr($"[INFO] Der Hintergrund liegt nur in Windows' Zwischenspeicher ({src}) - gesichert als {fileName}.",
                        $"[INFO] The wallpaper only exists in Windows' cache ({src}) - backed up as {fileName}."));
        if (string.Equals(fileName, WallpaperSetting.FileName, StringComparison.OrdinalIgnoreCase))
            fileName = BackupFolders.WallpaperImage + "-" + fileName;
        try
        {
            Directory.CreateDirectory(folder);
            await Task.Run(() => File.Copy(src, Path.Combine(folder, fileName), overwrite: true));
            _log(Loc.Tr($"[ERFOLG] Hintergrundbild gesichert. Originalpfad: {src}",
                        $"[SUCCESS] Wallpaper backed up. Original path: {src}"));
            // Plus fit mode and color: with "Fit" or "Center" the color shows at the
            // edges.
            return new WallpaperSetting
            {
                Kind = WallpaperSetting.KindImage,
                Image = fileName,
                ImagePath = src,
                Profile = SourcePath,
                Color = Wallpaper.ReadColor(colorText) is { } border ? Wallpaper.ColorText(border) : null,
                Style = style,
                Tile = tiles,
            };
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] Hintergrundbild konnte nicht gesichert werden: {ex.Message}",
                        $"[ERROR] Wallpaper could not be backed up: {ex.Message}"));
            return null;
        }
    }

    /// <summary>
    /// Reads the wallpaper from a backup in the old format: folder
    /// "Hintergrundbild" with the image, Hintergrundbild-Pfad.txt,
    /// Hintergrundbild-Profil.txt and possibly Hintergrund.json (solid color,
    /// fit mode). It is applied the same way as the new format - through the
    /// Windows theme.
    /// </summary>
    /// <returns>The setting (kind, color, fit mode, original path, profile) and the backed-up image - (null, null) if nothing usable is there.</returns>
    private async Task<(WallpaperSetting? Setting, string? Image)> ReadLegacyBackup()
    {
        var srcDir = Path.Combine(BackupPath, BackupFolders.LegacyWallpaper);
        var pathFile = Path.Combine(srcDir, WallpaperPathFile);

        if (!Directory.Exists(srcDir))
        {
            _log(Loc.Tr("[FEHLER] Keine Hintergrundbild-Sicherung gefunden.",
                        "[ERROR] No wallpaper backup found."));
            return (null, null);
        }

        // Solid color instead of an image?
        var setting = Wallpaper.Load(srcDir);
        if (Wallpaper.IsSolidColor(setting)) return (setting, null);

        // Read the original path and the backed-up profile (if present).
        string? originalPath = null, originalProfile = null;
        try { if (File.Exists(pathFile)) originalPath = (await File.ReadAllTextAsync(pathFile)).Trim(); }
        catch { /* ignore */ }
        try
        {
            var profileFile = Path.Combine(srcDir, WallpaperProfileFile);
            if (File.Exists(profileFile)) originalProfile = (await File.ReadAllTextAsync(profileFile)).Trim();
        }
        catch { /* older backup - then the rule for C:\Users\<name> applies */ }

        // Find the backed-up image in the backup folder. It is stored under its
        // original name - after several backups with changing wallpapers, several
        // images sit side by side. This spot used to take "the first file", i.e.
        // any one of them. Now it takes the image whose name matches the
        // remembered original path, otherwise the most recently backed-up one.
        string? backupImage = null;
        try
        {
            var images = Directory.EnumerateFiles(srcDir)
                .Where(f => !f.EndsWith(WallpaperPathFile, StringComparison.OrdinalIgnoreCase)
                            && !f.EndsWith(WallpaperProfileFile, StringComparison.OrdinalIgnoreCase)
                            && !f.EndsWith(WallpaperSetting.FileName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var originalName = string.IsNullOrWhiteSpace(originalPath) ? null : Path.GetFileName(originalPath);
            backupImage = images.FirstOrDefault(f => originalName is not null
                              && string.Equals(Path.GetFileName(f), originalName, StringComparison.OrdinalIgnoreCase))
                          ?? images.OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        }
        catch { /* ignore */ }

        if (backupImage is null)
        {
            _log(Loc.Tr("[FEHLER] In der Sicherung wurde kein Bild gefunden.",
                        "[ERROR] No image was found in the backup."));
            return (null, null);
        }

        var e = setting ?? new WallpaperSetting();
        e.Kind = WallpaperSetting.KindImage;
        e.ImagePath = originalPath;
        e.Profile = originalProfile;
        return (e, backupImage);
    }

    /// <summary>Sets it as the wallpaper - registry, session, theme file - including fit mode and edge color.</summary>
    private void SetImageDirectly(DesignTarget target, string path, WallpaperSetting? setting)
    {
        try
        {
            var r = UserWallpaper.SetImage(target.Root, target.IsOwnUser, path, setting, SourcePath);
            WallpaperResult(target, r, Loc.Tr("Hintergrundbild", "Wallpaper"));
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] Hintergrundbild konnte nicht gesetzt werden: {ex.Message}",
                        $"[ERROR] Wallpaper could not be set: {ex.Message}"));
        }
    }

    /// <summary>
    /// Puts the image from the backup into the selected profile. Returns the
    /// path - null if copying failed (the log says so).
    /// </summary>
    private async Task<string?> ProvideWallpaperImage(string backupImage, string? originalPath, string? originalProfile)
    {
        // Determine the target path - ALWAYS inside the selected target profile.
        //
        // The stored original path used to be used as is. On a computer with a
        // different user name (backed up: Besitzer, restored to: Anwender) that
        // created a folder "C:\Users\Besitzer" - a profile that does not exist
        // there. And without a stored path, the image went into the "Bilder"
        // folder of whoever runs the tool, not of the target profile.
        //
        // If it was in Windows' cache (Themes\TranscodedWallpaper, CachedFiles):
        // NOT back there. Windows manages those files itself - registered as the
        // wallpaper, it overwrites or deletes them, and after the next restart the
        // desktop is black.
        string targetPath;
        bool cache = Wallpaper.IsWindowsCache(originalPath);
        var inTargetProfile = cache ? null : ProfilePaths.MapIntoProfile(originalPath, originalProfile, SourcePath);
        if (inTargetProfile is not null)
        {
            targetPath = inTargetProfile;
        }
        else if (!cache && !string.IsNullOrWhiteSpace(originalPath) && File.Exists(originalPath)
                 && FilesAreEqual(backupImage, originalPath))
        {
            // A Windows wallpaper outside any profile (C:\Windows\Web\...) that is
            // already here exactly like that: just set it, copy nothing.
            targetPath = originalPath;
        }
        else
        {
            targetPath = Path.Combine(SourcePath, "Pictures", Wallpaper.BackupName(backupImage, ReadHeader(backupImage)));
        }
        if (!string.IsNullOrWhiteSpace(originalPath)
            && !string.Equals(originalPath, targetPath, StringComparison.OrdinalIgnoreCase))
            _log(Loc.Tr($"[INFO] Gesichert war das Bild unter {originalPath} - es kommt ins gewählte Profil: {targetPath}",
                        $"[INFO] The image was backed up from {originalPath} - it goes into the selected profile: {targetPath}"));

        try
        {
            // If the image is already at the target path: do NOT copy, just set it.
            bool alreadyThere = File.Exists(targetPath) &&
                                FilesAreEqual(backupImage, targetPath);

            if (alreadyThere)
            {
                _log(Loc.Tr($"[INFO] Bild liegt bereits am Zielpfad, es wird nur als Hintergrund gesetzt: {targetPath}",
                            $"[INFO] Image is already at the target path, it will only be set as wallpaper: {targetPath}"));
            }
            else
            {
                var dir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                await Task.Run(() => File.Copy(backupImage, targetPath, overwrite: true));
                _log(Loc.Tr($"[INFO] Hintergrundbild wiederhergestellt nach: {targetPath}",
                            $"[INFO] Wallpaper restored to: {targetPath}"));
            }
            return targetPath;
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] Hintergrundbild konnte nicht wiederhergestellt werden: {ex.Message}",
                        $"[ERROR] Wallpaper could not be restored: {ex.Message}"));
            return null;
        }
    }


    /// <summary>
    /// Sets a solid color as the wallpaper - like Settings > Personalization >
    /// Background > Solid color: remove the image, set the color for the
    /// running session and permanently for the signed-in user.
    /// </summary>
    private void SetSolidColor(DesignTarget target, (byte R, byte G, byte B) color)
    {
        try
        {
            var r = UserWallpaper.SetColor(target.Root, target.IsOwnUser, color, SourcePath);
            WallpaperResult(target, r, Loc.Tr($"Volltonfarbe RGB {color.R}, {color.G}, {color.B} ({Wallpaper.Hex(color)})",
                                                $"Solid color RGB {color.R}, {color.G}, {color.B} ({Wallpaper.Hex(color)})"));
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] Die Volltonfarbe konnte nicht gesetzt werden: {ex.Message}",
                        $"[ERROR] The solid color could not be set: {ex.Message}"));
        }
    }

    /// <summary>What setting the wallpaper resulted in - for the log.</summary>
    private void WallpaperResult(DesignTarget target, WallpaperApplied r, string what)
    {
        if (r.VirtualDesktops > 0)
            _log(r.VirtualDesktops == 1
                ? Loc.Tr("[INFO] 1 virtueller Desktop hatte einen eigenen Hintergrund - angeglichen.",
                         "[INFO] 1 virtual desktop had its own background - adjusted.")
                : Loc.Tr($"[INFO] {r.VirtualDesktops} virtuelle Desktops hatten einen eigenen Hintergrund - angeglichen.",
                         $"[INFO] {r.VirtualDesktops} virtual desktops had their own background - adjusted."));
        LogThemeFile(r.Theme);
        _log(r.ExplorerError is null
            ? Loc.Tr("[INFO] Gesetzt über den Explorer (IDesktopWallpaper), wie die Einstellungen-App.", "[INFO] Set via Explorer (IDesktopWallpaper), like the Settings app.")
            : Loc.Tr($"[INFO] Gesetzt über SystemParametersInfo - der Weg über den Explorer ging nicht: {r.ExplorerError}",
                     $"[INFO] Set via SystemParametersInfo - the Explorer route failed: {r.ExplorerError}"));
        var forUserText = target.IsOwnUser || target.Name is null ? "" : Loc.Tr($" (eingetragen für {target.Name})", $" (set for {target.Name})");
        if (r.Registered && r.Displayed)
            _log(Loc.Tr($"[ERFOLG] Hintergrund gesetzt: {what}{forUserText}.", $"[SUCCESS] Background set: {what}{forUserText}."));
        else if (r.Registered)
            _log(Loc.Tr($"[WARNUNG] Hintergrund eingetragen: {what}{forUserText} - Windows zeigt ihn erst nach der nächsten Anmeldung.",
                        $"[WARNING] Background configured: {what}{forUserText} - Windows only shows it after the next sign-in."));
        else
            _log(Loc.Tr($"[FEHLER] Der Hintergrund ließ sich nicht dauerhaft eintragen ({what}) - nach einem Neustart wäre er wieder weg.",
                        $"[ERROR] The background could not be saved permanently ({what}) - it would be gone after a restart."));
    }

    /// <summary>What happened to Windows' theme file - for the log.</summary>
    private void LogThemeFile(ThemeFileResult? d)
    {
        if (d is null) return;
        var name = d.FilePath is null ? "" : Path.GetFileName(d.FilePath);
        if (d.Changed)
            _log(Loc.Tr($"[INFO] Auch in der Design-Datei von Windows eingetragen ({name}) - sonst setzt Windows beim nächsten Anmelden den alten Stand zurück.",
                        $"[INFO] Also written to the Windows theme file ({name}) - otherwise Windows restores the old state at the next sign-in."));
        else if (d.Reason is not null)
            _log(Loc.Tr($"[INFO] Design-Datei von Windows nicht angepasst ({(d.FilePath ?? "-")}): {d.Reason}.",
                        $"[INFO] Windows theme file not adjusted ({(d.FilePath ?? "-")}): {d.Reason}."));
    }

    /// <summary>The first bytes of a file - to tell the image type. Empty if it cannot be read.</summary>
    private static byte[] ReadHeader(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            var header = new byte[16];
            int n = f.Read(header, 0, header.Length);
            return header[..n];
        }
        catch { return Array.Empty<byte>(); }
    }

    // ------------------------------------------------------------ Design

    /// <summary>
    /// "Back up design": the wallpaper (image or solid color) and Windows'
    /// design settings - light/dark, accent color, transparency, mouse
    /// pointer, taskbar, Start, folder options. Every part in a folder of its
    /// own below "Design" (since 1.3.5 Beta 4): Design\Hintergrund (Hintergrund.json,
    /// for an image the file next to it), Design\Farben\Farben.json ... The fonts
    /// are a tile of their own (<see cref="ExportFonts"/>).
    /// </summary>
    public async Task ExportDesign()
    {
        using var target = DesignKey(writable: false);
        if (target is null) return;
        if (DesignOptions.ChoiceLine(DesignChoice, DesignOptions.All, restore: false, Loc.Tr) is { } chosen) _log(chosen);
        // Only what was chosen. What is left out is not in the backup either -
        // not even from an earlier backup into the same folder. Design.json of
        // an older backup goes first, its fonts move to their own folder.
        DesignSettings.RemoveSingleFile(BackupPath);
        var wallpaperFolder = DesignSettings.PartFolder(BackupPath, BackupFolders.Wallpaper);
        DesignSettings.RemovePart(BackupPath, BackupFolders.Wallpaper);
        var wallpaper = Takes(DesignOption.Wallpaper) ? await BackupWallpaper(wallpaperFolder, target) : null;
        if (_cancel.IsCancelled) return;
        var values = (DesignOptions.TakesValues(DesignChoice) ? ReadDesignSettings(target) : null) ?? new List<DesignEntry>();
        var autoHide = Takes(DesignOption.Taskbar) ? ReadTaskbarAutoHide(target) : null;
        try
        {
            if (wallpaper is not null)
            {
                Directory.CreateDirectory(wallpaperFolder);
                Wallpaper.Save(wallpaperFolder, wallpaper);
            }
            foreach (var group in DesignOptions.All.Select(DesignOptions.GroupOf).OfType<string>())
            {
                var mine = values.Where(v => v.Group == group).ToList();
                var hide = group == DesignGroups.Taskbar ? autoHide : null;
                if (mine.Count == 0 && hide is null)
                {
                    DesignSettings.RemovePart(BackupPath, group);
                    continue;
                }
                DesignSettings.SavePart(BackupPath, group, new DesignPart
                {
                    Computer = Environment.MachineName,
                    Created = DateTime.Now,
                    Values = mine,
                    TaskbarAutoHide = hide,
                });
            }
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] Das Design konnte nicht in die Sicherung geschrieben werden: {ex.Message}",
                        $"[ERROR] The design could not be written to the backup: {ex.Message}"));
        }
    }

    /// <summary>
    /// "Schriftarten sichern" - a tile of its own since 1.3.5 Beta 3: the fonts
    /// someone installed themselves into the folder "Schriftarten" (since
    /// 1.3.5 Beta 4 - before, Design\Schriftarten), listed in Schriftarten.json.
    /// </summary>
    public Task ExportFonts()
    {
        using var target = DesignKey(writable: false, fonts: true);
        if (target is null) return Task.CompletedTask;
        var fonts = BackupFonts(DesignSettings.FontsFolder(BackupPath), target);
        try
        {
            // Written even without fonts: then an older backup's fonts do not come back.
            DesignSettings.SaveFonts(BackupPath, new DesignPart
            {
                Computer = Environment.MachineName,
                Created = DateTime.Now,
                Fonts = fonts ?? new List<FontEntry>(),
            });
            DesignSettings.RemoveLegacyFonts(BackupPath);
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] Die Liste der Schriftarten konnte nicht geschrieben werden: {ex.Message}",
                        $"[ERROR] The list of fonts could not be written: {ex.Message}"));
        }
        return Task.CompletedTask;
    }

    /// <summary>"Schriftarten wiederherstellen": installs the backed-up fonts for all users.</summary>
    public Task ImportFonts()
    {
        if (DesignSettings.Load(BackupPath)?.Fonts is { Count: > 0 } fonts) RestoreFonts(fonts);
        else _log(Loc.Tr("[FEHLER] Die Sicherung enthält keine Schriftarten.", "[ERROR] The backup contains no fonts."));
        return Task.CompletedTask;
    }

    /// <summary>"Hide the taskbar automatically" - null if it cannot be read.</summary>
    private bool? ReadTaskbarAutoHide(DesignTarget target)
    {
        try
        {
            var on = DesignRegistry.ReadAutoHide(target.Root);
            if (on == true)
                _log(Loc.Tr("[INFO] Die Taskleiste wird automatisch ausgeblendet - auch das ist gesichert.",
                            "[INFO] The taskbar hides automatically - this is backed up too."));
            return on;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Copies the fonts someone installed themselves into <paramref name="fontFolder"/> -
    /// not those of Windows (<see cref="UserFonts"/>). null if there are none
    /// or they cannot be read.
    /// </summary>
    private List<FontEntry>? BackupFonts(string fontFolder, DesignTarget target)
    {
        try
        {
            // A new backup into an old folder: fonts removed since must not stay in it.
            if (Directory.Exists(fontFolder)) Directory.Delete(fontFolder, recursive: true);
            var own = UserFonts.OwnFonts(target.Root);
            // Office's fonts come back with Office - not backed up.
            var office = own.Where(f => UserFonts.IsOfficeFont(f.Name)).Select(f => UserFonts.DisplayName(f.Name)).ToList();
            own = own.Where(f => !UserFonts.IsOfficeFont(f.Name)).ToList();
            if (office.Count > 0)
                _log(Loc.Tr($"[INFO] {office.Count} Schriftart(en) von Microsoft Office werden nicht gesichert - sie kommen mit der Installation von Office wieder: {UserFonts.Names(office, 8, Loc.Tr)}.",
                            $"[INFO] {office.Count} font(s) of Microsoft Office are not backed up - they come back with the installation of Office: {UserFonts.Names(office, 8, Loc.Tr)}."));
            if (own.Count == 0)
            {
                _log(Loc.Tr("[INFO] Keine selbst installierten Schriftarten gefunden - die von Windows werden nicht gesichert.",
                            "[INFO] No self-installed fonts found - those of Windows are not backed up."));
                return null;
            }
            Directory.CreateDirectory(fontFolder);
            var saved = new List<FontEntry>();
            var failed = new List<string>();
            foreach (var f in own)
            {
                if (_cancel.IsCancelled) return null;
                var file = Path.GetFileName(f.Path);
                try
                {
                    File.Copy(f.Path, Path.Combine(fontFolder, file), overwrite: true);
                    saved.Add(new FontEntry { Name = f.Name, File = file });
                }
                catch (Exception ex)
                {
                    failed.Add($"{UserFonts.DisplayName(f.Name)} ({ex.Message})");
                }
            }
            if (saved.Count > 0)
            {
                var names = saved.Select(f => UserFonts.DisplayName(f.Name)).ToList();
                _log(Loc.Tr($"[ERFOLG] {saved.Count} selbst installierte Schriftart(en) gesichert: {UserFonts.Names(names, 15, Loc.Tr)}.",
                            $"[SUCCESS] {saved.Count} self-installed font(s) backed up: {UserFonts.Names(names, 15, Loc.Tr)}."));
            }
            if (failed.Count > 0)
                _log(Loc.Tr($"[WARNUNG] {failed.Count} Schriftart(en) ließen sich nicht kopieren: {string.Join(", ", failed)}.",
                            $"[WARNING] {failed.Count} font(s) could not be copied: {string.Join(", ", failed)}."));
            return saved.Count > 0 ? saved : null;
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] Die Schriftarten konnten nicht gesichert werden: {ex.Message}",
                        $"[ERROR] The fonts could not be backed up: {ex.Message}"));
            return null;
        }
    }

    /// <summary>
    /// "Restore design": first the settings (light/dark, accent color ...),
    /// then the wallpaper - if "accent color automatic" is on, Windows then
    /// derives it from the wallpaper, as on the old computer. Backups in the
    /// old format (folder "Hintergrundbild") are still read.
    /// </summary>
    public async Task ImportDesign()
    {
        var design = DesignSettings.Load(BackupPath);
        using var target = DesignKey(writable: true);
        if (target is null) return;
        if (_cancel.IsCancelled) return;
        var held = DesignOptions.InBackup(BackupPath, Loc.Tr).Where(e => e.Available).Select(e => e.Option);
        if (DesignOptions.ChoiceLine(DesignChoice, held, restore: true, Loc.Tr) is { } chosen) _log(chosen);
        var withWallpaper = Takes(DesignOption.Wallpaper);

        // If a policy dictates the wallpaper, the policy wins - say so up front.
        if (OperatingSystem.IsWindows() && withWallpaper)
            foreach (var e in UserWallpaper.Influences(target.Root, withChange: false, Loc.Tr))
                _log(Loc.Tr("[WARNUNG] ", "[WARNING] ") + e + ".");

        // 1. Prepare the wallpaper: a color or an image (copied into the profile) -
        //    from Design\Hintergrund, Design.json (up to 1.3.5 Beta 3) or from a
        //    backup in the old format (folder "Hintergrundbild", up to version 1.2.6).
        var h = withWallpaper ? design?.Wallpaper : null;
        string? saved = h?.Image is null ? null : Path.Combine(BackupPath, DesignSettings.FolderName, h.Image);
        if (h is null && withWallpaper && AppCatalog.HasWallpaper(BackupPath))
            (h, saved) = await ReadLegacyBackup();
        (byte R, byte G, byte B)? color = Wallpaper.IsSolidColor(h) ? Wallpaper.ReadColor(h!.Color) : null;
        string? image = null;
        if (h is not null && color is null)
        {
            if (saved is null || !File.Exists(saved))
            {
                _log(Loc.Tr($"[FEHLER] Das Hintergrundbild fehlt in der Sicherung: {saved ?? "(kein Name)"}",
                            $"[ERROR] The wallpaper is missing from the backup: {saved ?? "(no name)"}"));
            }
            else
            {
                image = await ProvideWallpaperImage(saved, h.ImagePath, h.Profile);
            }
        }
        var values = DesignOptions.Keep(design?.Values ?? new List<DesignEntry>(), DesignChoice);

        // 2. Let Windows apply the theme itself - like double-clicking a .theme
        //    file. Otherwise the theme service writes its old theme back when
        //    Explorer restarts or the user signs out.
        if (OperatingSystem.IsWindows() && (color is not null || image is not null || values.Count > 0))
            await ApplyDesignViaWindows(target, color, image, h, values);
        if (_cancel.IsCancelled) return;

        // 3. Write the design settings explicitly - only NOW: if light/dark were
        //    already set before, Windows would see no change while applying and
        //    would not notify the taskbar and windows (found in CLInstall).
        //    Taskbar and Start are not part of the theme file.
        if (values.Count > 0) ApplyDesignSettings(values, target);
        else if ((design?.Values.Count ?? 0) == 0 && DesignOptions.TakesValues(DesignChoice) && h is not null)
            _log(Loc.Tr("[INFO] Die Sicherung enthält keine Design-Einstellungen (ältere Fassung des Tools) - nur der Hintergrund wird wiederhergestellt.",
                        "[INFO] The backup contains no design settings (older version of the tool) - only the wallpaper is restored."));
        if (Takes(DesignOption.Taskbar) && design?.TaskbarAutoHide is bool autoHide) ApplyTaskbarAutoHide(autoHide, target);
        if (_cancel.IsCancelled) return;

        // 4. The wallpaper - a solid color only here: the theme registers it, but
        //    the file's image is still what is shown.
        bool placed = false;
        if (color is { } f)
        {
            SetSolidColor(target, f);
            placed = true;
        }
        else if (image is not null)
        {
            SetImageDirectly(target, image, h);
            placed = true;
        }
        else if (h is null && withWallpaper && !AppCatalog.HasWallpaper(BackupPath))
        {
            _log(Loc.Tr("[INFO] Die Sicherung enthält keinen Hintergrund.", "[INFO] The backup contains no wallpaper."));
        }

        // Check a few seconds later whether Windows keeps it.
        if (placed && OperatingSystem.IsWindows() && !_cancel.IsCancelled)
            await VerifyWallpaper(target, UserWallpaper.Read(target.Root),
                                           Loc.Tr("Kontrolle nach dem Setzen", "Check after setting"));
    }

    /// <summary>The theme Windows applied in this run - for applying it again.</summary>
    private string? _appliedTheme;

    /// <summary>
    /// Builds a theme file from the user's current one with the values from the
    /// backup and lets Windows apply it as the signed-in user
    /// (<see cref="WindowsDesign"/>).
    /// </summary>
    private async Task ApplyDesignViaWindows(DesignTarget target, (byte R, byte G, byte B)? color, string? image,
                                                WallpaperSetting? h, List<DesignEntry> values)
    {
        if (!OperatingSystem.IsWindows()) return;
        string? template = null;
        try
        {
            if (UserWallpaper.ThemeFilePath(target.Root, SourcePath) is { } current && File.Exists(current))
                template = ThemeFile.ReadFile(current).Content;
        }
        catch { /* then without it */ }
        if (template is null)
        {
            _log(Loc.Tr("[INFO] Kein aktuelles Windows-Design lesbar - Hintergrund und Einstellungen werden direkt eingetragen.",
                        "[INFO] No current Windows theme readable - background and settings are written directly."));
            return;
        }

        var content = ThemeFile.ForRestore(template, Loc.Tr("Design aus der Sicherung (DaSi)", "Theme from the backup (DaSi)"),
                                                       color, image, h, values);
        _log(Loc.Tr("[INFO] Windows wendet das Design aus der Sicherung an - wie ein Doppelklick auf die Design-Datei ...",
                    "[INFO] Windows applies the theme from the backup - like double-clicking the theme file ..."));
        if (await ApplyDesignAndWait(target, content, color, image) is { } file)
        {
            _appliedTheme = content;
            _log(Loc.Tr($"[ERFOLG] Windows hat das Design angewendet ({Path.GetFileName(file)}, unter Personalisierung > Designs auswählbar).",
                        $"[SUCCESS] Windows applied the theme ({Path.GetFileName(file)}, selectable under Personalization > Themes)."));
        }
        else
        {
            _log(Loc.Tr("[WARNUNG] Windows hat das Design nicht (rechtzeitig) übernommen - Hintergrund und Einstellungen werden direkt eingetragen. Nach einem Neustart kann der alte Hintergrund zurückkommen.",
                        "[WARNING] Windows did not apply the theme (in time) - background and settings are written directly. The old background may return after a restart."));
        }
    }

    /// <summary>
    /// Lets Windows apply the theme (a new file under ...\Themes in the
    /// profile) and waits up to 20 s until it is taken over: the file is the
    /// current theme, and for a solid color the color is also in the registry.
    /// The caller sets an image directly afterwards anyway - if Windows already
    /// knows it, applying changes nothing about it.
    /// </summary>
    /// <returns>The applied file - null if Windows did not take it over.</returns>
    private async Task<string?> ApplyDesignAndWait(DesignTarget target, string content, (byte R, byte G, byte B)? color, string? image)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var folder = Path.Combine(SourcePath, @"AppData\Local\Microsoft\Windows\Themes");
        bool IsCurrent(string file)
            => string.Equals(UserWallpaper.ThemeFilePath(target.Root, SourcePath), file, StringComparison.OrdinalIgnoreCase);
        bool IsApplied(string file)
            => IsCurrent(file) && (color is not { } c || Wallpaper.ReadColor(UserWallpaper.Read(target.Root).Color) == c);
        try
        {
            // The kind first: if it says "solid color", Windows takes only the color
            // from the theme, not the image.
            if (color is not null) UserWallpaper.WriteStyle(target.Root, 1);
            else if (image is not null) UserWallpaper.WriteStyle(target.Root, 0);
            var r = await WindowsDesign.ApplyAndWait(folder, content, DesktopScreenshot.GetInteractiveUser()?.Name, IsApplied, IsCurrent,
                                                          TimeSpan.FromSeconds(20));
            if (!r.Started)
                _log(Loc.Tr($"[WARNUNG] Windows ließ das Design nicht anwenden: {r.Error}", $"[WARNING] Windows did not apply the theme: {r.Error}"));
            return r.Applied ? r.FilePath : null;
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[WARNUNG] Die Design-Datei ließ sich nicht anlegen oder anwenden: {ex.Message}",
                        $"[WARNING] The theme file could not be created or applied: {ex.Message}"));
            return null;
        }
    }

    /// <summary>
    /// Waits a moment and checks whether the registry and the desktop still
    /// show what was set. If not: log what differs and what might cause it,
    /// and set it once more.
    /// </summary>
    private async Task VerifyWallpaper(DesignTarget target, WallpaperState wanted, string when)
    {
        if (!OperatingSystem.IsWindows()) return;
        await Task.Delay(4000);
        var problem = UserWallpaper.Difference(wanted, UserWallpaper.Read(target.Root), Loc.Tr)
                      ?? UserWallpaper.Verify(wanted, Loc.Tr);
        if (problem is null)
        {
            _log(Loc.Tr($"[INFO] {when}: Der Desktop zeigt den gesetzten Hintergrund.", $"[INFO] {when}: The desktop shows the background that was set."));
            return;
        }
        _log(Loc.Tr($"[WARNUNG] {when}: {problem}. Der Hintergrund wird erneut gesetzt.", $"[WARNING] {when}: {problem}. Setting the background again."));
        foreach (var e in UserWallpaper.Influences(target.Root, withChange: true, Loc.Tr))
            _log(Loc.Tr($"[INFO] Möglicher Grund: {e}.", $"[INFO] Possible reason: {e}."));
        try
        {
            // First through the Windows theme again - the one from this run, otherwise
            // the current one with the target wallpaper - then directly (for a solid
            // color the theme still shows its image). Without the theme, Explorer
            // would keep its old state and write it back at the next restart.
            var expectedColor = wanted.Image is null ? Wallpaper.ReadColor(wanted.Color) : null;
            var content = _appliedTheme;
            if (content is null && UserWallpaper.ThemeFilePath(target.Root, SourcePath) is { } current && File.Exists(current))
                content = ThemeFile.ReadFile(current).Content;
            if (content is not null)
            {
                content = ThemeFile.ForRestore(content, Loc.Tr("Design aus der Sicherung (DaSi)", "Theme from the backup (DaSi)"),
                                                           expectedColor, wanted.Image,
                                                           new WallpaperSetting { Style = wanted.Style, Tile = wanted.Tile },
                                                           Array.Empty<DesignEntry>());
                if (wanted.Image is null && expectedColor is null) content = null;
            }
            if (content is not null)
                await ApplyDesignAndWait(target, content, expectedColor, wanted.Image);
            UserWallpaper.Retry(target.Root, target.IsOwnUser, wanted, SourcePath);
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] Der Hintergrund ließ sich nicht erneut setzen: {ex.Message}", $"[ERROR] The background could not be set again: {ex.Message}"));
            return;
        }
        await Task.Delay(3000);
        var again = UserWallpaper.Difference(wanted, UserWallpaper.Read(target.Root), Loc.Tr)
                      ?? UserWallpaper.Verify(wanted, Loc.Tr);
        _log(again is null
            ? Loc.Tr("[ERFOLG] Hintergrund erneut gesetzt - jetzt zeigt der Desktop ihn.", "[SUCCESS] Background set again - the desktop now shows it.")
            : Loc.Tr($"[WARNUNG] Windows ändert den Hintergrund weiterhin: {again}. Bitte unter Einstellungen > Personalisierung > Hintergrund nachsehen.",
                     $"[WARNING] Windows keeps changing the background: {again}. Please check Settings > Personalization > Background."));
    }

    /// <summary>Where the wallpaper and the design settings belong.</summary>
    /// <param name="Root">HKEY_USERS\&lt;SID&gt; of the signed-in user, otherwise HKEY_CURRENT_USER.</param>
    /// <param name="IsOwnUser">Does the tool run as exactly this user? Otherwise Windows calls that write to the
    /// process's registry only affect the running session.</param>
    /// <param name="Name">The signed-in user, if known.</param>
    private sealed record DesignTarget(RegistryKey Root, bool OwnsRoot, bool IsOwnUser, string? Name) : IDisposable
    {
        public void Dispose() { if (OwnsRoot) Root.Dispose(); }
    }

    /// <summary>
    /// The registry key for the wallpaper and the design settings: the one of
    /// the SIGNED-IN user (HKEY_USERS\&lt;SID&gt;) - the tool runs with admin
    /// rights, possibly under a different account. If the signed-in user does
    /// not own the selected profile, null: otherwise someone else's wallpaper
    /// and settings would be read or changed.
    /// </summary>
    /// <param name="fonts">For the fonts: the message names them instead of the design.</param>
    private DesignTarget? DesignKey(bool writable, bool fonts = false)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var signedIn = DesktopScreenshot.GetInteractiveUser();
        if (signedIn?.ProfilePath is { } ownProfile && !ProfileExcludes.SameFolder(ownProfile, SourcePath))
        {
            _log(fonts
                ? Loc.Tr($"[FEHLER] Schriftarten: Angemeldet ist {signedIn.Name} ({ownProfile}), gewählt ist aber {SourcePath}. "
                         + "Die nur für einen Benutzer installierten Schriftarten stehen in seiner Registry - bitte als dieser Benutzer anmelden und das Tool dort starten.",
                         $"[ERROR] Fonts: {signedIn.Name} ({ownProfile}) is signed in, but {SourcePath} is selected. "
                         + "Fonts installed for one user only are listed in that user's registry - please sign in as that user and run the tool there.")
                : Loc.Tr($"[FEHLER] Design: Angemeldet ist {signedIn.Name} ({ownProfile}), gewählt ist aber {SourcePath}. "
                         + "Hintergrund, Hell/Dunkel, Akzentfarbe & Co. gehören dem angemeldeten Benutzer - bitte als dieser Benutzer anmelden und das Tool dort starten.",
                         $"[ERROR] Design: {signedIn.Name} ({ownProfile}) is signed in, but {SourcePath} is selected. "
                         + "Background, light/dark mode, accent color etc. belong to the signed-in user - please sign in as that user and run the tool there."));
            return null;
        }
        var (root, ownsKey) = UserKey(writable);
        bool isOwnUser = !ownsKey || UserWallpaper.IsProcessUser(signedIn?.Sid);
        if (!isOwnUser && signedIn is not null)
            _log(Loc.Tr($"[INFO] Das Tool läuft unter dem Konto {Environment.UserName}, angemeldet ist {signedIn.Name} - Hintergrund und Design werden bei {signedIn.Name} gelesen bzw. eingetragen.",
                        $"[INFO] The tool runs under the account {Environment.UserName}, {signedIn.Name} is signed in - background and design are read from / written to {signedIn.Name}."));
        return new DesignTarget(root, ownsKey, isOwnUser, signedIn?.Name);
    }

    /// <summary>
    /// HKEY_USERS\&lt;SID&gt; of the signed-in user - otherwise HKEY_CURRENT_USER.
    /// Whether it belongs to the selected profile is checked by the caller.
    /// </summary>
    private static (RegistryKey Root, bool Owns) UserKey(bool writable)
    {
        if (OperatingSystem.IsWindows() && DesktopScreenshot.GetInteractiveUser()?.Sid is { } sid)
        {
            try
            {
                var k = Registry.Users.OpenSubKey(sid, writable);
                if (k is not null) return (k, true);
            }
            catch { /* then HKEY_CURRENT_USER */ }
        }
        return (Registry.CurrentUser, false);
    }

    /// <summary>Reads the design settings; null if they are not read (other user, error).</summary>
    private List<DesignEntry>? ReadDesignSettings(DesignTarget target)
    {
        try
        {
            var values = DesignOptions.Keep(DesignSettings.ReadAll((s, n) => DesignRegistry.Read(target.Root, s, n)), DesignChoice);
            if (values.Count == 0)
            {
                _log(Loc.Tr("[WARNUNG] Es wurden keine Design-Einstellungen gefunden.", "[WARNING] No design settings were found."));
                return values;
            }
            var brief = DesignSettings.Summary(values, Loc.Tr);
            _log(Loc.Tr($"[ERFOLG] Design-Einstellungen gesichert ({values.Count} Werte: {DesignSettings.Groups(values, Loc.Tr)}){(brief.Length > 0 ? " - " + brief : "")}.",
                        $"[SUCCESS] Design settings backed up ({values.Count} values: {DesignSettings.Groups(values, Loc.Tr)}){(brief.Length > 0 ? " - " + brief : "")}."));
            return values;
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] Die Design-Einstellungen konnten nicht gelesen werden: {ex.Message}",
                        $"[ERROR] The design settings could not be read: {ex.Message}"));
            return null;
        }
    }

    private void ApplyDesignSettings(List<DesignEntry> values, DesignTarget target)
    {
        try
        {
            // Write and notify Windows. Windows loads the mouse pointers from the
            // PROCESS's registry - if the tool runs under another account, they only
            // take effect at the next sign-in.
            var outcome = DesignRegistry.Apply(target.Root, values, target.IsOwnUser);
            var (placed, withoutFile, notWritable) = (outcome.Applied, outcome.MissingFile, outcome.NotWritable);
            bool cursor = outcome.CursorsApplied;
            // Light/dark, accent color and pointers also go into the theme file -
            // Windows reads it at sign-in.
            if (OperatingSystem.IsWindows())
                LogThemeFile(UserWallpaper.AlignThemeFile(target.Root, SourcePath, t => ThemeFile.ForDesign(t, placed)));

            var brief = DesignSettings.Summary(placed, Loc.Tr);
            _log(Loc.Tr($"[ERFOLG] Design-Einstellungen übernommen ({placed.Count} Werte: {DesignSettings.Groups(placed, Loc.Tr)}){(brief.Length > 0 ? " - " + brief : "")}.",
                        $"[SUCCESS] Design settings applied ({placed.Count} values: {DesignSettings.Groups(placed, Loc.Tr)}){(brief.Length > 0 ? " - " + brief : "")}."));
            if (withoutFile.Count > 0)
                _log(Loc.Tr($"[INFO] {withoutFile.Count} Mauszeiger aus einem eigenen Schema gibt es auf diesem Rechner nicht - dort bleibt der Standardzeiger: {string.Join(", ", withoutFile)}.",
                            $"[INFO] {withoutFile.Count} pointers from a custom scheme do not exist on this machine - the default pointer remains: {string.Join(", ", withoutFile)}."));
            if (notWritable.Count > 0)
                _log(Loc.Tr($"[WARNUNG] {notWritable.Count} Werte ließen sich nicht setzen: {string.Join(", ", notWritable)}.",
                            $"[WARNING] {notWritable.Count} values could not be set: {string.Join(", ", notWritable)}."));
            _log(Loc.Tr("[INFO] Hell/Dunkel und Transparenz gelten sofort. Die Akzentfarbe auf Titelleisten und Taskleiste übernimmt Windows teils erst nach dem nächsten Anmelden.",
                        "[INFO] Light/dark mode and transparency apply right away. Windows partly applies the accent color on title bars and the taskbar only after the next sign-in."));
            if (placed.Any(e => e.Group == DesignGroups.FolderOptions))
                _log(Loc.Tr("[INFO] Die Ordneroptionen gelten für neu geöffnete Explorer-Fenster, vollständig nach dem nächsten Anmelden.",
                            "[INFO] The folder options apply to newly opened Explorer windows, fully after the next sign-in."));
            if (cursor && !target.IsOwnUser)
                _log(Loc.Tr("[INFO] Die Mauszeiger übernimmt Windows erst nach der nächsten Anmeldung - das Tool läuft unter einem anderen Konto.",
                            "[INFO] Windows only applies the mouse pointers after the next sign-in - the tool runs under another account."));
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] Die Design-Einstellungen konnten nicht übernommen werden: {ex.Message}",
                        $"[ERROR] The design settings could not be applied: {ex.Message}"));
        }
    }

    /// <summary>"Hide the taskbar automatically" as on the old computer - only if it differs.</summary>
    private void ApplyTaskbarAutoHide(bool on, DesignTarget target)
    {
        try
        {
            if (DesignRegistry.ReadAutoHide(target.Root) == on) return;
            var (stored, live) = DesignRegistry.SetAutoHide(target.Root, on);
            var what = on ? Loc.Tr("eingeschaltet", "switched on") : Loc.Tr("ausgeschaltet", "switched off");
            if (stored || live)
                _log(Loc.Tr($"[ERFOLG] Taskleiste automatisch ausblenden: {what}{(live ? "" : " (gilt ab der nächsten Anmeldung)")}.",
                            $"[SUCCESS] Automatically hide the taskbar: {what}{(live ? "" : " (applies from the next sign-in)")}."));
            else
                _log(Loc.Tr("[WARNUNG] \"Taskleiste automatisch ausblenden\" ließ sich nicht setzen - bitte in den Taskleisten-Einstellungen von Hand einstellen.",
                            "[WARNING] \"Automatically hide the taskbar\" could not be set - please set it by hand in the taskbar settings."));
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[WARNUNG] \"Taskleiste automatisch ausblenden\" ließ sich nicht setzen: {ex.Message}",
                        $"[WARNING] \"Automatically hide the taskbar\" could not be set: {ex.Message}"));
        }
    }

    /// <summary>Where restored fonts are installed - for all users; tests use a folder of their own.</summary>
    internal Func<UserFonts.Target> FontTarget { get; set; } = UserFonts.Machine;

    /// <summary>Installs the backed-up fonts for all users. Fonts that are already there stay as they are.</summary>
    private void RestoreFonts(List<FontEntry> fonts)
    {
        var folder = DesignSettings.FontFiles(BackupPath);
        var installed = new List<string>();
        var present = new List<string>();
        var failed = new List<string>();
        var office = new List<string>();
        try
        {
            using var target = FontTarget();
            foreach (var f in fonts)
            {
                if (_cancel.IsCancelled) break;
                var name = UserFonts.DisplayName(f.Name);
                // In a backup of an earlier test version - Office brings its fonts itself.
                if (UserFonts.IsOfficeFont(f.Name)) { office.Add(name); continue; }
                var source = Path.Combine(folder, Path.GetFileName(f.File));
                if (f.Name.Trim().Length == 0 || !File.Exists(source))
                {
                    failed.Add(Loc.Tr($"{name} (fehlt in der Sicherung)", $"{name} (missing from the backup)"));
                    continue;
                }
                var (outcome, error) = UserFonts.Install(source, f, target);
                (outcome switch { UserFonts.Outcome.Installed => installed, UserFonts.Outcome.Present => present, _ => failed })
                    .Add(outcome == UserFonts.Outcome.Failed ? $"{name} ({error})" : name);
            }
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] Die Schriftarten konnten nicht installiert werden: {ex.Message}",
                        $"[ERROR] The fonts could not be installed: {ex.Message}"));
            return;
        }
        if (installed.Count > 0)
        {
            UserFonts.Announce();
            _log(Loc.Tr($"[ERFOLG] {installed.Count} Schriftart(en) für alle Benutzer installiert: {UserFonts.Names(installed, 15, Loc.Tr)}.",
                        $"[SUCCESS] {installed.Count} font(s) installed for all users: {UserFonts.Names(installed, 15, Loc.Tr)}."));
        }
        if (office.Count > 0)
            _log(Loc.Tr($"[INFO] {office.Count} Schriftart(en) von Microsoft Office aus der Sicherung werden nicht installiert - sie kommen mit Office: {UserFonts.Names(office, 8, Loc.Tr)}.",
                        $"[INFO] {office.Count} font(s) of Microsoft Office from the backup are not installed - they come with Office: {UserFonts.Names(office, 8, Loc.Tr)}."));
        if (present.Count > 0)
            _log(Loc.Tr($"[INFO] {present.Count} Schriftart(en) waren schon vorhanden und bleiben, wie sie sind: {UserFonts.Names(present, 15, Loc.Tr)}.",
                        $"[INFO] {present.Count} font(s) were already there and stay as they are: {UserFonts.Names(present, 15, Loc.Tr)}."));
        if (failed.Count > 0)
            _log(Loc.Tr($"[FEHLER] {failed.Count} Schriftart(en) nicht installiert: {string.Join(", ", failed)}.",
                        $"[ERROR] {failed.Count} font(s) not installed: {string.Join(", ", failed)}."));
    }

    // ------------------------------------------------------------ Desktop screenshot

    /// <summary>
    /// Takes a picture of the desktop including its icons, so after a fresh
    /// install the user can look up what was where.
    /// </summary>
    public async Task CaptureDesktop()
    {
        // Whose desktop is visible? Often someone else's profile is backed up
        // while the technician is signed in - the picture would then show the
        // wrong desktop, and that would only come out on restore.
        var signedIn = DesktopScreenshot.GetInteractiveUser();
        if (signedIn?.ProfilePath is { } ownProfile && !ProfileExcludes.SameFolder(ownProfile, SourcePath))
        {
            _log(Loc.Tr($"[FEHLER] Kein Desktop-Screenshot: Zu sehen ist der Desktop von {signedIn.Name} ({ownProfile}), "
                        + $"gesichert wird aber {SourcePath}. Das Foto zeigte den falschen Desktop - bitte als dieser Benutzer anmelden und das Tool dort starten.",
                        $"[ERROR] No desktop screenshot: the visible desktop belongs to {signedIn.Name} ({ownProfile}), "
                        + $"but {SourcePath} is being backed up. The picture would show the wrong desktop - please sign in as that user and run the tool there."));
            return;
        }
        if (signedIn is null)
            _log(Loc.Tr("[INFO] Der angemeldete Benutzer ließ sich nicht ermitteln - aufgenommen wird der Desktop, der gerade zu sehen ist.",
                        "[INFO] The signed-in user could not be determined - the desktop currently on screen is captured."));

        // Move the windows out of the way - and remember exactly which ones, in
        // which order, and which was active. Only then do they all come back
        // exactly as they were.
        DesktopScreenshot.HiddenWindows? aside = null;
        try
        {
            aside = DesktopScreenshot.HideWindows();
            _log(Loc.Tr($"[INFO] {aside.TopToBottom.Count} Fenster werden für einen Moment beiseitegelegt, damit die Desktop-Symbole frei liegen...",
                        $"[INFO] {aside.TopToBottom.Count} windows are moved aside for a moment so the desktop icons are visible..."));
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[WARNUNG] Die Fenster ließen sich nicht ausblenden ({ex.Message}) - offene Fenster verdecken auf dem Foto evtl. Symbole.",
                        $"[WARNING] The windows could not be hidden ({ex.Message}) - open windows may cover icons in the picture."));
        }

        ScreenCapture image;
        try
        {
            // Windows minimizes with a short animation.
            await Task.Delay(aside is null ? 300 : 1200);
            image = await Task.Run(DesktopScreenshot.CaptureVirtualScreen);
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] Der Bildschirm ließ sich nicht aufnehmen: {ex.Message}",
                        $"[ERROR] The screen could not be captured: {ex.Message}"));
            return;
        }
        finally
        {
            // Always bring them back - even if the capture fails.
            if (aside is not null)
            {
                try
                {
                    await Task.Run(() => DesktopScreenshot.RestoreWindows(aside));
                    _log(Loc.Tr($"[INFO] {aside.TopToBottom.Count} Fenster wieder an ihrem Platz, in der alten Reihenfolge.",
                                $"[INFO] {aside.TopToBottom.Count} windows back in place, in their previous order."));
                }
                catch (Exception ex)
                {
                    _log(Loc.Tr($"[WARNUNG] Nicht alle Fenster ließen sich zurückholen ({ex.Message}) - sie liegen minimiert in der Taskleiste.",
                                $"[WARNING] Not all windows could be brought back ({ex.Message}) - they are minimized in the taskbar."));
                }
            }
        }

        if (DesktopScreenshot.IsBlank(image.Bgra))
            _log(Loc.Tr("[WARNUNG] Das Foto ist schwarz - war der Bildschirm gesperrt oder eine UAC-Abfrage offen? Es wird trotzdem gespeichert.",
                        "[WARNING] The picture is black - was the screen locked or a UAC prompt open? It is saved anyway."));

        var folder = Path.Combine(BackupPath, DesktopScreenshot.FolderName);
        var plan = DesktopScreenshot.PlanImages(image.Areas);
        var stored = new List<string>();
        string? fresh = null;
        try
        {
            Directory.CreateDirectory(folder);
            foreach (var m in plan)
            {
                var target = Path.Combine(folder, m.FileName);
                // Write completely to a temporary file first, then move it into place -
                // an abort while writing leaves no half image behind.
                fresh = target + ".new";
                var path = fresh;
                await Task.Run(() =>
                {
                    var part = DesktopScreenshot.Crop(image.Bgra, image.Width, image.Height,
                        m.Area.Left - image.Left, m.Area.Top - image.Top, m.Area.Width, m.Area.Height,
                        out var w, out var h);
                    using (var file = File.Create(path)) PngWriter.WriteBgra(file, w, h, part);
                    File.Move(path, target, overwrite: true);
                });
                fresh = null;
                stored.Add(Loc.Tr(
                    $"    {m.FileName} ({m.Area.Width} × {m.Area.Height} Pixel{(m.Area.Primary && plan.Count > 1 ? ", Hauptbildschirm" : "")})",
                    $"    {m.FileName} ({m.Area.Width} × {m.Area.Height} pixels{(m.Area.Primary && plan.Count > 1 ? ", main screen" : "")})"));
            }

            // Images of an earlier backup into the same folder ("own folder" off) are
            // removed - only now that the new ones are safely written. Otherwise an
            // old image would remain if there are fewer monitors now.
            var newNames = plan.Select(m => m.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var old in DesktopScreenshot.FindImages(folder)
                         .Append(Path.Combine(folder, DesktopScreenshot.LegacyFileName)))
            {
                if (newNames.Contains(Path.GetFileName(old))) continue;
                try { if (File.Exists(old)) File.Delete(old); } catch { /* then it stays */ }
            }
        }
        catch (Exception ex)
        {
            try { if (fresh != null && File.Exists(fresh)) File.Delete(fresh); } catch { /* does not matter */ }
            _log(Loc.Tr($"[FEHLER] Desktop-Screenshot konnte nicht gespeichert werden: {ex.Message}",
                        $"[ERROR] Desktop screenshot could not be saved: {ex.Message}"));
            return;
        }

        var header = plan.Count == 1
            ? Loc.Tr($"[ERFOLG] Desktop-Screenshot gespeichert in {folder}:", $"[SUCCESS] Desktop screenshot saved in {folder}:")
            : Loc.Tr($"[ERFOLG] Desktop-Screenshot gespeichert, ein Bild pro Bildschirm ({plan.Count}) in {folder}:",
                     $"[SUCCESS] Desktop screenshot saved, one picture per screen ({plan.Count}) in {folder}:");
        _log(header + "\n" + string.Join("\n", stored));
    }

    /// <summary>
    /// Opens an image for the user. Replaceable for the tests - no image
    /// viewer should pop up there.
    /// </summary>
    internal Action<string> OpenImage { get; set; } = file =>
    {
        // Through explorer.exe instead of directly: the tool runs with
        // administrator rights, and the Photos app does not start elevated.
        // explorer.exe hands the file to the user's running Explorer, which
        // opens it with normal rights.
        var start = new System.Diagnostics.ProcessStartInfo("explorer.exe", Quote(file)) { UseShellExecute = false };
        using var p = System.Diagnostics.Process.Start(start);
        DebugLog.Started(start, p);
    };

    /// <summary>
    /// Opens the backed-up desktop picture, so the icons can be rearranged by
    /// hand. Restoring the arrangement automatically from the picture is not
    /// reliable: Explorer overwrites it with its own state at the next sign-out.
    /// </summary>
    public Task ShowDesktopScreenshot()
    {
        var folder = Path.Combine(BackupPath, DesktopScreenshot.FolderName);
        var images = DesktopScreenshot.FindImages(folder);
        if (images.Count == 0)
        {
            _log(Loc.Tr($"[FEHLER] In der Sicherung liegt kein Desktop-Screenshot: {folder}",
                        $"[ERROR] The backup contains no desktop screenshot: {folder}"));
            return Task.CompletedTask;
        }

        // Each image in its own window - so each one can be dragged to "its"
        // monitor and the icons arranged next to it.
        int openCount = 0;
        foreach (var file in images)
        {
            try
            {
                OpenImage(file);
                openCount++;
            }
            catch (Exception ex)
            {
                _log(Loc.Tr($"[FEHLER] Desktop-Screenshot konnte nicht geöffnet werden ({ex.Message}). Er liegt hier: {file}",
                            $"[ERROR] Desktop screenshot could not be opened ({ex.Message}). It is located here: {file}"));
            }
        }
        if (openCount > 0)
            _log(Loc.Tr($"[ERFOLG] Desktop-Screenshot geöffnet ({openCount} {(openCount == 1 ? "Bild" : "Bilder")}): {folder} - daran lassen sich die Symbole wieder anordnen.",
                        $"[SUCCESS] Desktop screenshot opened ({openCount} {(openCount == 1 ? "picture" : "pictures")}): {folder} - use it to arrange the icons again."));
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------ Desktop icons (like DesktopOK)

    // ------------------------------------------------------------ Taskbar icons

    /// <summary>
    /// Backs up the icons pinned to the taskbar: the shortcuts from
    /// "User Pinned\TaskBar" and the Taskband registry key (order, also pinned
    /// Store apps without a shortcut).
    /// </summary>
    private void BackupTaskbar()
    {
        var pinFolder = Taskbar.PinFolder(SourcePath);
        var shortcuts = Taskbar.Shortcuts(pinFolder);
        var taskband = new List<DesignEntry>();
        if (OperatingSystem.IsWindows())
        {
            var (root, ownsKey) = UserKey(writable: false);
            try
            {
                using var k = root.OpenSubKey(Taskbar.TaskbandKey);
                foreach (var name in k?.GetValueNames() ?? Array.Empty<string>())
                    if (DesignRegistry.Read(root, Taskbar.TaskbandKey, name) is { } v)
                        taskband.Add(new DesignEntry { Group = DesignGroups.Taskbar, Key = Taskbar.TaskbandKey, Name = name, Kind = v.Kind, Value = v.Data });
            }
            catch (Exception ex)
            {
                _log(Loc.Tr($"[WARNUNG] Die Reihenfolge der Taskleiste ließ sich nicht lesen: {ex.Message}",
                            $"[WARNING] The taskbar order could not be read: {ex.Message}"));
            }
            finally { if (ownsKey) root.Dispose(); }
        }
        if (shortcuts.Count == 0 && taskband.Count == 0)
        {
            _log(Loc.Tr("[WARNUNG] An die Taskleiste ist nichts angeheftet - es gibt keine Taskleisten-Symbole zu sichern.",
                        "[WARNING] Nothing is pinned to the taskbar - there are no taskbar icons to back up."));
            return;
        }

        try
        {
            var target = Taskbar.BackupFolder(BackupPath);
            Directory.CreateDirectory(target);
            // Backed up into the same folder again: earlier shortcuts are removed.
            foreach (var old in Directory.GetFiles(target, "*.lnk")) File.Delete(old);
            foreach (var n in shortcuts) File.Copy(Path.Combine(pinFolder, n), Path.Combine(target, n), overwrite: true);
            Taskbar.Save(BackupPath, new TaskbarBackup
            {
                Computer = Environment.MachineName,
                Created = DateTime.Now,
                Shortcuts = shortcuts,
                Taskband = taskband,
            });
            // The place up to 1.3.5 Beta 3 (Desktop-Symbole\Taskleiste) goes - one copy is enough.
            try { if (Directory.Exists(Taskbar.LegacyBackupFolder(BackupPath))) Directory.Delete(Taskbar.LegacyBackupFolder(BackupPath), recursive: true); }
            catch { /* then it stays - the new folder is read first */ }
            _log(shortcuts.Count > 0
                ? Loc.Tr($"[ERFOLG] Taskleiste gesichert: {shortcuts.Count} angeheftete Verknüpfungen ({Taskbar.Names(shortcuts)}) samt Reihenfolge und angehefteten Apps.",
                         $"[SUCCESS] Taskbar backed up: {shortcuts.Count} pinned shortcuts ({Taskbar.Names(shortcuts)}) including order and pinned apps.")
                : Loc.Tr("[ERFOLG] Taskleiste gesichert: Reihenfolge und angeheftete Apps.",
                         "[SUCCESS] Taskbar backed up: order and pinned apps."));
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] Die Taskleisten-Symbole konnten nicht gesichert werden: {ex.Message}",
                        $"[ERROR] The taskbar icons could not be backed up: {ex.Message}"));
        }
    }

    /// <summary>
    /// Pins the backed-up icons to the taskbar again: restore the shortcuts,
    /// write Taskband, restart Explorer.
    /// </summary>
    /// <returns>true if Explorer was restarted for it.</returns>
    private async Task<bool> RestoreTaskbar(TaskbarBackup s)
    {
        var source = Taskbar.SavedFolder(BackupPath);
        var target = Taskbar.PinFolder(SourcePath);
        var isRestore = new List<string>();
        var missing = new List<string>();
        try
        {
            Directory.CreateDirectory(target);
            foreach (var n in s.Shortcuts)
            {
                var q = Path.Combine(source, n);
                if (File.Exists(q)) { File.Copy(q, Path.Combine(target, n), overwrite: true); isRestore.Add(n); }
                else missing.Add(n);
            }
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] Die Taskleisten-Verknüpfungen konnten nicht zurückgeschrieben werden: {ex.Message}",
                        $"[ERROR] The taskbar shortcuts could not be restored: {ex.Message}"));
            return false;
        }
        var withoutProgram = OperatingSystem.IsWindows() ? CheckTaskbarTargets(target, isRestore) : new List<string>();

        if (!OperatingSystem.IsWindows() || s.Taskband.Count == 0)
        {
            _log(Loc.Tr($"[WARNUNG] Die Sicherung enthält nur die Verknüpfungen der Taskleiste, nicht ihre Reihenfolge - angeheftet werden sie dadurch nicht: {Taskbar.Names(isRestore)}",
                        $"[WARNING] The backup only contains the taskbar shortcuts, not their order - this does not pin them: {Taskbar.Names(isRestore)}"));
            return false;
        }

        // Write, restart Explorer (it reads the pinned icons only at startup) and
        // check whether Windows kept them. If it filled the taskbar on its own, a
        // second time - and then report honestly. This used to say "[ERFOLG]"
        // without checking; for one user the taskbar was empty afterwards.
        var taskband = OperatingSystem.IsWindows() ? AdjustAppIds(s.Taskband) : s.Taskband;
        // Windows only shows icons of programs that do not exist here yet once
        // the program is installed - they do not count in the check.
        var expected = Taskbar.PinnedNames(Taskbar.Favorites(taskband), isRestore.Except(withoutProgram));
        List<string> notApplied = new();
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            var (root, ownsKey) = UserKey(writable: true);
            try
            {
                foreach (var e in taskband) DesignRegistry.Write(root, e);
            }
            catch (Exception ex)
            {
                _log(Loc.Tr($"[FEHLER] Die Reihenfolge der Taskleiste ließ sich nicht schreiben: {ex.Message}",
                            $"[ERROR] The taskbar order could not be written: {ex.Message}"));
                return false;
            }
            finally { if (ownsKey) root.Dispose(); }

            if (attempt == 1)
                _log(Loc.Tr("[INFO] Der Explorer startet kurz neu, damit die Taskleiste die gesicherten Symbole übernimmt - offene Explorer-Fenster schließen sich dabei.",
                            "[INFO] Explorer restarts briefly so the taskbar picks up the saved icons - open Explorer windows close in the process."));
            var (ok, byItself) = await ExplorerRestart.Restart(TimeSpan.FromSeconds(20));
            if (!ok)
            {
                _log(Loc.Tr("[WARNUNG] Der Explorer kam nicht zurück. Die Taskleiste zeigt die Symbole nach dem nächsten Anmelden. Notfalls im Task-Manager \"Neuen Task ausführen\" > explorer.exe.",
                            "[WARNING] Explorer did not come back. The taskbar shows the icons after the next sign-in. If needed: Task Manager > \"Run new task\" > explorer.exe."));
                return true;
            }
            if (!byItself && attempt == 1)
                _log(Loc.Tr("[INFO] Windows hat den Explorer nicht selbst neu gestartet - das Tool hat ihn gestartet.",
                            "[INFO] Windows did not restart Explorer by itself - the tool started it."));

            await Task.Delay(TaskbarCheckDelay);
            var now = RereadFavorites is { } reread ? reread() : ReadFavorites();
            notApplied = expected.Except(Taskbar.PinnedNames(now, expected), StringComparer.OrdinalIgnoreCase).ToList();
            if (notApplied.Count == 0 || _cancel.IsCancelled) break;
            if (attempt == 1)
                _log(Loc.Tr($"[WARNUNG] Windows hat die Taskleiste nach dem Neustart selbst neu belegt - nicht übernommen: {Taskbar.Names(notApplied)}. Das Tool schreibt sie noch einmal.",
                            $"[WARNING] Windows re-populated the taskbar by itself after the restart - not taken over: {Taskbar.Names(notApplied)}. The tool writes them once more."));
        }
        if (notApplied.Count > 0)
        {
            _log(Loc.Tr($"[FEHLER] Windows übernimmt die gesicherten Taskleisten-Symbole nicht: {Taskbar.Names(notApplied)}. "
                        + "Die Verknüpfungen liegen im Ordner \"User Pinned\\TaskBar\" des Profils. Abhilfe: abmelden, wieder anmelden und \"Design & Desktop wiederherstellen\" mit \"Angeheftete Programme\" erneut ausführen - "
                        + "oder die Programme von Hand anheften.",
                        $"[ERROR] Windows does not take over the saved taskbar icons: {Taskbar.Names(notApplied)}. "
                        + "The shortcuts are in the profile's \"User Pinned\\TaskBar\" folder. Remedy: sign out, sign in again and run \"Restore design & desktop\" with \"Pinned programs\" again - "
                        + "or pin the programs by hand."));
            return true;
        }

        // Does Windows actually show the entries? No registry value says so - the
        // check looks at the taskbar itself, via the app IDs.
        if (!CheckTaskbarVisible(Taskbar.Entries(Taskbar.Favorites(taskband), isRestore), withoutProgram)) return true;
        _log(Taskbar.RestoredMessage(isRestore, withoutProgram));
        if (missing.Count > 0)
            _log(Loc.Tr($"[WARNUNG] {missing.Count} Verknüpfungen fehlen in der Sicherung: {Taskbar.Names(missing)}",
                        $"[WARNING] {missing.Count} shortcuts are missing from the backup: {Taskbar.Names(missing)}"));
        return true;
    }

    /// <summary>Tests only: the app IDs the taskbar shows (null: not readable).</summary>
    internal Func<HashSet<string>?>? ReadTaskbarView { get; set; }

    /// <summary>
    /// Compares the pinned entries with what the taskbar shows. If the icon of
    /// a program installed here is missing, that is an error; if the program
    /// itself is still missing, a hint.
    /// </summary>
    /// <returns>false if an error was reported.</returns>
    internal bool CheckTaskbarVisible(List<Taskbar.Entry> entries, List<string> withoutProgram)
    {
        var visible = ReadTaskbarView is { } viewReader ? viewReader() : OperatingSystem.IsWindows() ? TaskbarView.AppIds() : null;
        var withId = entries.Where(e => e.AppId is not null).ToList();
        if (withId.Count == 0) return true;
        if (visible is null)
        {
            _log(Loc.Tr("[INFO] Ob die Taskleiste die Symbole zeigt, ließ sich nicht nachsehen - bitte einen Blick darauf werfen.",
                        "[INFO] Whether the taskbar shows the icons could not be checked - please have a look."));
            return true;
        }
        static string Name(Taskbar.Entry e) => e.ShortcutFile is { } v ? Path.GetFileNameWithoutExtension(v) : e.AppId!;
        var invisible = withId.Where(e => !visible.Contains(e.AppId!)).ToList();
        var missingProgram = invisible.Where(e => e.ShortcutFile is null || withoutProgram.Contains(e.ShortcutFile, StringComparer.OrdinalIgnoreCase)).ToList();
        var anyway = invisible.Except(missingProgram).ToList();
        // Shortcuts whose program is missing were already named before the
        // Explorer restart - the same list used to come a second time here.
        // Only pinned apps without a shortcut are new.
        var apps = missingProgram.Where(e => e.ShortcutFile is null).ToList();
        if (apps.Count > 0)
            _log(Loc.Tr($"[WARNUNG] Die Taskleiste zeigt diese Symbole nicht - das Programm fehlt hier (noch): {string.Join(", ", apps.Select(Name))}. Nach der Installation den Punkt erneut ausführen.",
                        $"[WARNING] The taskbar does not show these icons - the program is missing here (yet): {string.Join(", ", apps.Select(Name))}. Run this item again after installing."));
        if (anyway.Count > 0)
        {
            _log(Loc.Tr($"[FEHLER] Die Taskleiste zeigt diese angehefteten Symbole nicht, obwohl das Programm da ist: {string.Join(", ", anyway.Select(e => $"{Name(e)} ({e.AppId})"))}. "
                        + "Abhilfe: im Startmenü per Rechtsklick > \"An Taskleiste anheften\".",
                        $"[ERROR] The taskbar does not show these pinned icons although the program is present: {string.Join(", ", anyway.Select(e => $"{Name(e)} ({e.AppId})"))}. "
                        + "Remedy: in the Start menu, right-click > \"Pin to taskbar\"."));
            return false;
        }
        _log(Loc.Tr($"[INFO] Die Taskleiste zeigt {withId.Count - invisible.Count} von {withId.Count} gesicherten Symbolen.",
                    $"[INFO] The taskbar shows {withId.Count - invisible.Count} of {withId.Count} saved icons."));
        return true;
    }

    /// <summary>How long to wait after the Explorer restart before checking.</summary>
    internal TimeSpan TaskbarCheckDelay { get; set; } = TimeSpan.FromSeconds(8);

    /// <summary>Tests only: what Windows has in Taskband\Favorites after the restart.</summary>
    internal Func<byte[]?>? RereadFavorites { get; set; }

    private byte[]? ReadFavorites()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var (root, ownsKey) = UserKey(writable: false);
        try
        {
            var v = DesignRegistry.Read(root, Taskbar.TaskbandKey, "Favorites");
            return v is { Kind: "Binary" } b ? Convert.FromBase64String(b.Data) : null;
        }
        catch { return null; }
        finally { if (ownsKey) root.Dispose(); }
    }

    /// <summary>
    /// Do the restored taskbar shortcuts point to programs that exist here? If
    /// one is just somewhere else (32 instead of 64 bit, another location
    /// according to "App Paths"), the shortcut is redirected. If it is missing,
    /// the log names it - usually programs that still need to be installed.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    /// <returns>The shortcuts (file names) whose program does not exist here.</returns>
    internal List<string> CheckTaskbarTargets(string folder, IEnumerable<string> shortcuts)
    {
        var missing = new List<string>();
        var ofWindows = new List<string>();
        var missingFiles = new List<string>();
        var windowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programs86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        foreach (var n in shortcuts)
        {
            var lnk = Path.Combine(folder, n);
            var content = Shortcut.Read(lnk);
            // Shell objects (File Explorer) and targets that exist: nothing to do.
            if (content is null || content.Target.Length == 0 || File.Exists(content.Target) || Directory.Exists(content.Target)) continue;
            var name = Path.GetFileNameWithoutExtension(n);
            var fresh = Taskbar.NewTarget(content.Target, File.Exists, LookUpAppPath, programs, programs86);
            if (fresh is not null && Shortcut.SetTarget(lnk, fresh))
                _log(Loc.Tr($"[INFO] Taskleiste: {name} zeigte auf {content.Target} - hier liegt das Programm unter {fresh}, die Verknüpfung ist umgestellt.",
                            $"[INFO] Taskbar: {name} pointed to {content.Target} - here the program is at {fresh}, the shortcut has been updated."));
            else
            {
                (Taskbar.IsWindowsComponent(content.Target, windowsFolder) ? ofWindows : missing).Add($"{name} ({content.Target})");
                missingFiles.Add(n);
            }
        }
        if (ofWindows.Count > 0)
            _log(Loc.Tr($"[WARNUNG] Taskleiste: Diese angehefteten Windows-Programme gibt es in dieser Windows-Fassung nicht mehr: {string.Join(", ", ofWindows)}. "
                        + "Windows hat sie meist durch eine App ersetzt (das Snipping Tool z. B. durch die gleichnamige App) - die App im Startmenü suchen und per Rechtsklick > \"An Taskleiste anheften\".",
                        $"[WARNING] Taskbar: these pinned Windows programs no longer exist in this Windows version: {string.Join(", ", ofWindows)}. "
                        + "Windows mostly replaced them with an app (the Snipping Tool e.g. with the app of the same name) - find the app in the Start menu and right-click > \"Pin to taskbar\"."));
        if (missing.Count > 0)
            _log(Loc.Tr($"[WARNUNG] Taskleiste: Diese angehefteten Programme gibt es auf diesem PC (noch) nicht: {string.Join(", ", missing)}. "
                        + "Nach ihrer Installation \"Design & Desktop wiederherstellen\" mit \"Angeheftete Programme\" erneut ausführen.",
                        $"[WARNING] Taskbar: these pinned programs do not exist on this PC (yet): {string.Join(", ", missing)}. "
                        + "After installing them, run \"Restore design & desktop\" with \"Pinned programs\" again."));
        return missingFiles;
    }

    /// <summary>
    /// Adjusts the app IDs in Taskband\Favorites to the programs of this PC.
    /// The taskbar uses the ID to map a pinned icon to an installed program;
    /// if it finds none, it does not show the icon. For one user (Windows 10 ->
    /// 11), Firefox carried the ID of the 32-bit Firefox ("E7CF176E110C211B"),
    /// while winget had installed the 64-bit Firefox ("308046B0AF4A39CB"). Only
    /// IDs of equal length are replaced.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal List<DesignEntry> AdjustAppIds(List<DesignEntry> taskband)
    {
        var identifiers = Taskbar.AppIds(Taskbar.Favorites(taskband)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (identifiers.Count == 0) return taskband;

        // Firefox/Thunderbird: ID = hash of the installation folder.
        var mozilla = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in new[] { AppCatalog.Firefox, AppCatalog.Thunderbird })
        {
            var (exe, folderName) = MozillaProfile.ProgramOf(app)!.Value;
            var here = MozillaInstallationsHere(exe, folderName);
            if (here.Count == 0) continue;
            var keyHere = here.Select(MozillaProfile.InstallHash).ToList();
            foreach (var location in MozillaProfile.UsualLocations(folderName, SourcePath))
            {
                var old = MozillaProfile.InstallHash(location);
                if (!keyHere.Contains(old, StringComparer.OrdinalIgnoreCase)) mozilla.TryAdd(old, keyHere[0]);
            }
        }
        // Programs without an ID of their own: path from the Program Files folder on.
        var folder = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [Taskbar.KnownFolderProgramFilesX86] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            [Taskbar.KnownFolderProgramFilesX64] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            [Taskbar.KnownFolderProgramFiles] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        };

        var outcome = taskband.Select(e => new DesignEntry { Group = e.Group, Key = e.Key, Name = e.Name, Kind = e.Kind, Value = e.Value }).ToList();
        var replaced = new List<string>();
        foreach (var k in identifiers)
        {
            if (Taskbar.NewAppId(k, mozilla, folder, File.Exists) is not { } fresh) continue;
            foreach (var e in outcome.Where(e => e.Kind == "Binary" && e.Name.StartsWith("Favorites", StringComparison.Ordinal)))
            {
                try { e.Value = Convert.ToBase64String(Taskbar.ReplaceAppId(Convert.FromBase64String(e.Value), k, fresh)); }
                catch { /* unreadable value - stays */ }
            }
            replaced.Add($"{k} -> {fresh}");
        }
        if (replaced.Count > 0)
            _log(Loc.Tr($"[INFO] Taskleiste: Kennungen an die Programme dieses PCs angepasst, damit Windows die angehefteten Symbole zuordnet: {string.Join(", ", replaced)}.",
                        $"[INFO] Taskbar: app IDs adjusted to the programs on this PC so Windows matches the pinned icons: {string.Join(", ", replaced)}."));
        return outcome;
    }

    /// <summary>A program's location according to "App Paths" (for all users, 64 and 32 bit).</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string? LookUpAppPath(string file)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseFolder = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var k = baseFolder.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{file}");
                if (k?.GetValue("") is string p && p.Trim().Trim('"') is { Length: > 0 } path)
                    return Environment.ExpandEnvironmentVariables(path);
            }
            catch { /* next one */ }
        }
        return null;
    }

    /// <summary>
    /// Explorer shows the desktop of the signed-in user. If the selected
    /// profile belongs to someone else, the wrong desktop would be read or
    /// changed - better to do nothing at all then.
    /// </summary>
    private bool DesktopBelongsToProfile(string whatDe, string whatEn)
    {
        var signedIn = DesktopScreenshot.GetInteractiveUser();
        if (signedIn?.ProfilePath is { } ownProfile && !ProfileExcludes.SameFolder(ownProfile, SourcePath))
        {
            _log(Loc.Tr($"[FEHLER] {whatDe}: Zu sehen ist der Desktop von {signedIn.Name} ({ownProfile}), gewählt ist aber {SourcePath}. "
                        + "Bitte als dieser Benutzer anmelden und das Tool dort starten.",
                        $"[ERROR] {whatEn}: the visible desktop belongs to {signedIn.Name} ({ownProfile}), but {SourcePath} is selected. "
                        + "Please sign in as that user and run the tool there."));
            return false;
        }
        if (signedIn is null)
            _log(Loc.Tr("[INFO] Der angemeldete Benutzer ließ sich nicht ermitteln - verwendet wird der Desktop, der gerade zu sehen ist.",
                        "[INFO] The signed-in user could not be determined - the desktop currently on screen is used."));
        return true;
    }

    /// <summary>
    /// Desktop icons and pinned programs - as far as chosen (<see cref="DesignChoice"/>):
    /// remembers which desktop icon sits where and backs up the icons pinned to
    /// the taskbar.
    /// </summary>
    public async Task BackupDesktopIcons()
    {
        bool icons = DesignOptions.TakesIcons(DesignChoice), pins = Takes(DesignOption.Pins);
        // The shared desktops are plain folders - whoever is signed in.
        if (DesignOptions.TakesShared(DesignChoice)) BackupSharedDesktops();
        if (!DesktopBelongsToProfile(icons ? "Keine Symbolpositionen gesichert" : "Taskleiste nicht gesichert",
                                     icons ? "No icon positions backed up" : "Taskbar not backed up")) return;
        if (icons)
        {
            await BackupIconPositions();
            if (_cancel.IsCancelled) return;
            BackupDesktopFiles();
            if (_cancel.IsCancelled) return;
        }
        if (pins) BackupTaskbar();
    }

    /// <summary>
    /// The desktop folder of the selected profile - also where Windows moved it
    /// (into OneDrive, for instance). Read from the signed-in user if the
    /// profile is theirs, otherwise the usual place.
    /// </summary>
    internal static string ProfileDesktop(string profile)
    {
        if (!OperatingSystem.IsWindows()) return Path.Combine(profile, "Desktop");
        var signedIn = DesktopScreenshot.GetInteractiveUser();
        if (signedIn?.ProfilePath is { } own && !ProfileExcludes.SameFolder(own, profile)) return Path.Combine(profile, "Desktop");
        var (root, owns) = UserKey(writable: false);
        try { return DesktopFiles.Of(root, profile); }
        finally { if (owns) root.Dispose(); }
    }

    /// <summary>
    /// Without the profile backup the desktop's shortcuts are not in the backup
    /// - only their positions. Then copy them along into Desktop-Symbole\Desktop.
    /// Only the shortcuts: folders and files on the desktop are data and belong
    /// to the profile backup (a desktop can hold gigabytes). Says what is left
    /// out and what may not work after the restore. See <see cref="DesktopFiles"/>.
    /// </summary>
    /// <summary>
    /// Are the desktop's files in the backup anyway (<see cref="DesktopFiles.Check"/>)?
    /// Shared by the question before the start and the backup itself, so both agree.
    /// </summary>
    internal static (DesktopFiles.Coverage Coverage, string Desktop) DesktopCoverage(string profile, string backup, bool profileInRun,
                                                                                    bool includeAppData, bool includeCloud,
                                                                                    IEnumerable<string>? leftOut = null)
    {
        var desktop = ProfileDesktop(profile);
        var relative = ProfileExcludes.IsInside(desktop, profile) ? Path.GetRelativePath(profile, desktop) : null;
        var coverage = DesktopFiles.Check(desktop, profile, profileInRun,
            GetProfileExcludes(profile, includeAppData, includeCloud, leftOut),
            includeCloud ? CloudProviders.Detect(profile).Select(c => c.Path) : Enumerable.Empty<string>(),
            relative is not null && backup.Length > 0 && Directory.Exists(Path.Combine(backup, BackupFolders.Profile, relative)));
        return (coverage, desktop);
    }

    private void BackupDesktopFiles()
    {
        var target = DesktopFiles.BackupFolder(BackupPath);
        var (coverage, desktop) = DesktopCoverage(SourcePath, BackupPath, BacksUpProfile, IncludeAppData, IncludeCloud, ProfileLeftOut);
        // A fresh copy each time: from an earlier backup into the same folder nothing
        // stays - with the profile, it has them now.
        try { if (Directory.Exists(target)) Directory.Delete(target, recursive: true); } catch { /* then it stays */ }
        if (coverage == DesktopFiles.Coverage.InBackup) return;

        var (shortcuts, others) = DesktopFiles.Content(desktop);
        // The backup target may lie on the desktop itself - not worth naming.
        others = others.Where(n => !ProfileExcludes.SameFolder(Path.Combine(desktop, n), BackupPath)).ToList();
        if (shortcuts.Count == 0 && others.Count == 0) return;

        bool noProfile = coverage == DesktopFiles.Coverage.ProfileNotBackedUp;
        var where = $"{DesktopIcons.FolderName}\\{DesktopFiles.FolderName}";
        _log(noProfile
            ? Loc.Tr($"[WARNUNG] Das Windows-Benutzerprofil wird nicht gesichert - von den Desktop-Symbolen wären damit nur die Positionen in der Sicherung, nicht die Verknüpfungen selbst. "
                     + $"Die Verknüpfungen werden deshalb mitgesichert ({where}). Ordner und Dateien auf dem Desktop werden nur mit dem Benutzerprofil gesichert.",
                     $"[WARNING] The Windows user profile is not backed up - of the desktop icons only their positions would be in the backup, not the shortcuts themselves. "
                     + $"The shortcuts are therefore backed up as well ({where}). Folders and files on the desktop are only backed up with the user profile.")
            : Loc.Tr($"[WARNUNG] Der Desktop ({desktop}) liegt außerhalb des gesicherten Teils des Benutzerprofils - seine Verknüpfungen werden deshalb mit den Symbolen gesichert ({where}). "
                     + "Ordner und Dateien auf dem Desktop werden nur mit dem Benutzerprofil bzw. den Cloud-Ordnern gesichert.",
                     $"[WARNING] The desktop ({desktop}) lies outside the backed-up part of the user profile - its shortcuts are therefore backed up with the icons ({where}). "
                     + "Folders and files on the desktop are only backed up with the user profile or the cloud folders."));

        var copied = new List<string>();
        var failed = new List<string>();
        foreach (var name in shortcuts)
        {
            if (_cancel.IsCancelled) return;
            try
            {
                Directory.CreateDirectory(target);
                File.Copy(Path.Combine(desktop, name), Path.Combine(target, name), overwrite: true);
                copied.Add(name);
            }
            catch (Exception ex)
            {
                failed.Add($"{DesktopFiles.DisplayName(name)} ({ex.Message})");
            }
        }
        if (copied.Count > 0)
            _log(Loc.Tr($"[ERFOLG] {copied.Count} Verknüpfung(en) vom Desktop gesichert.", $"[SUCCESS] {copied.Count} shortcut(s) from the desktop backed up."));
        if (failed.Count > 0)
            _log(Loc.Tr($"[WARNUNG] {failed.Count} Verknüpfung(en) ließen sich nicht kopieren: {string.Join(", ", failed)}.",
                        $"[WARNING] {failed.Count} shortcut(s) could not be copied: {string.Join(", ", failed)}."));
        if (others.Count > 0)
            _log(Loc.Tr($"[INFO] {others.Count} Ordner und Dateien auf dem Desktop sind nicht in dieser Sicherung - sie werden nur mit dem Benutzerprofil gesichert: {UserFonts.Names(others, 15, Loc.Tr)}.",
                        $"[INFO] {others.Count} folders and files on the desktop are not in this backup - they are only backed up with the user profile: {UserFonts.Names(others, 15, Loc.Tr)}."));

        if (noProfile && copied.Count > 0)
        {
            var intoProfile = OperatingSystem.IsWindows()
                ? DesktopFiles.PointingIntoProfile(DesktopFiles.Shortcuts(desktop), SourcePath, desktop)
                : new List<string>();
            // A warning only if there is something to warn about: shortcuts to programs
            // work again once the program is installed.
            if (intoProfile.Count > 0)
                _log(Loc.Tr("[WARNUNG] Die Desktop-Symbole werden gesichert, funktionieren nach der Wiederherstellung aber teilweise nicht: "
                            + "Verknüpfungen auf Daten im Benutzerprofil (Dokumente, Bilder, Downloads ...) zeigen ins Leere, weil das Benutzerprofil nicht gesichert wurde. "
                            + $"Voraussichtlich betroffen: {UserFonts.Names(intoProfile, 15, Loc.Tr)}.",
                            "[WARNING] The desktop icons are backed up but will partly not work after the restore: "
                            + "shortcuts to data in the user profile (documents, pictures, downloads ...) point to nothing, because the user profile was not backed up. "
                            + $"Probably affected: {UserFonts.Names(intoProfile, 15, Loc.Tr)}."));
            else
                _log(Loc.Tr("[INFO] Keine der gesicherten Verknüpfungen zeigt auf Daten im Benutzerprofil. Verknüpfungen auf Programme gehen nach der Wiederherstellung wieder, sobald das Programm installiert ist.",
                            "[INFO] None of the backed-up shortcuts points to data in the user profile. Shortcuts to programs work again after the restore once the program is installed."));
        }
    }

    /// <summary>
    /// Puts the backed-up shortcuts on the desktop - only those not there yet;
    /// what is there stays untouched. Then names the shortcuts whose target is
    /// missing here.
    /// </summary>
    private void RestoreDesktopFiles(string? oldComputer)
    {
        var source = DesktopFiles.BackupFolder(BackupPath);
        if (!Directory.Exists(source)) return;
        var desktop = ProfileDesktop(SourcePath);
        // Only shortcuts - folders and files belong to the profile restore.
        var saved = DesktopFiles.Content(source).Shortcuts;
        if (saved.Count == 0) return;
        var missing = saved.Where(n => !File.Exists(Path.Combine(desktop, n)) && !Directory.Exists(Path.Combine(desktop, n))).ToList();
        _log(Loc.Tr($"[INFO] Die Sicherung enthält die Verknüpfungen des Desktops (mit den Symbolen gesichert, nicht mit dem Benutzerprofil): "
                    + $"{missing.Count} kommen auf den Desktop, {saved.Count - missing.Count} sind schon da und bleiben unangetastet.",
                    $"[INFO] The backup contains the desktop's shortcuts (backed up with the icons, not with the user profile): "
                    + $"{missing.Count} go onto the desktop, {saved.Count - missing.Count} are already there and stay untouched."));
        if (missing.Count == 0) return;

        var (put, failed, referencesRemoved) = PutShortcuts(source, desktop, missing, oldComputer);
        if (_cancel.IsCancelled) return;
        if (put.Count > 0)
            _log(Loc.Tr($"[ERFOLG] Auf den Desktop gelegt: {UserFonts.Names(put.Select(DesktopFiles.DisplayName).ToList(), 15, Loc.Tr)}.",
                        $"[SUCCESS] Put on the desktop: {UserFonts.Names(put.Select(DesktopFiles.DisplayName).ToList(), 15, Loc.Tr)}."));
        if (referencesRemoved > 0)
            _log(Loc.Tr($"[INFO] {referencesRemoved} Verknüpfung(en) verweisen nicht mehr auf den alten PC ({oldComputer}) - "
                        + "bei fehlendem Ziel fragt Windows dort nicht mehr nach Anmeldedaten.",
                        $"[INFO] {referencesRemoved} shortcut(s) no longer refer to the old computer ({oldComputer}) - "
                        + "with the target missing, Windows no longer asks it for network credentials."));
        if (failed.Count > 0)
            _log(Loc.Tr($"[FEHLER] {failed.Count} Verknüpfung(en) ließen sich nicht auf den Desktop legen: {string.Join(", ", failed)}.",
                        $"[ERROR] {failed.Count} shortcut(s) could not be put on the desktop: {string.Join(", ", failed)}."));

        if (!OperatingSystem.IsWindows()) return;
        var copied = new HashSet<string>(put, StringComparer.OrdinalIgnoreCase);
        var restored = DesktopFiles.Shortcuts(desktop).Where(s => copied.Contains(s.Name)).ToList();
        bool Exists(string t) => File.Exists(t) || Directory.Exists(t);
        // A program that is not installed yet comes back with its installation - only missing data is lost.
        var programs = DesktopFiles.Broken(restored.Where(s => DesktopFiles.IsProgram(s.Target)), Exists);
        var data = DesktopFiles.Broken(restored.Where(s => !DesktopFiles.IsProgram(s.Target)), Exists);
        if (programs.Count > 0)
            _log(Loc.Tr($"[INFO] {programs.Count} Verknüpfung(en) auf Programme, die hier (noch) nicht installiert sind: {UserFonts.Names(programs, 15, Loc.Tr)}. "
                        + "Sie funktionieren, sobald das Programm installiert ist.",
                        $"[INFO] {programs.Count} shortcut(s) to programs not installed here (yet): {UserFonts.Names(programs, 15, Loc.Tr)}. "
                        + "They work once the program is installed."));
        if (data.Count > 0)
            _log(Loc.Tr($"[WARNUNG] {data.Count} Verknüpfung(en) auf dem Desktop zeigen hier ins Leere - ihr Ziel fehlt, die Daten aus dem Benutzerprofil "
                        + $"sind nicht in dieser Sicherung: {UserFonts.Names(data, 15, Loc.Tr)}.",
                        $"[WARNING] {data.Count} shortcut(s) on the desktop point to nothing here - their target is missing, the data from the user profile "
                        + $"is not in this backup: {UserFonts.Names(data, 15, Loc.Tr)}."));
    }

    /// <summary>
    /// Copies the shortcuts <paramref name="names"/> from the backup into a
    /// desktop folder - never over an existing one. Without the reference to
    /// the old computer: with it, Windows would ask that computer for network
    /// credentials when the target is missing (<see cref="ShortcutFile"/>).
    /// </summary>
    private (List<string> Put, List<string> Failed, int ReferencesRemoved) PutShortcuts(string source, string target, IEnumerable<string> names,
                                                                                         string? oldComputer)
    {
        var put = new List<string>();
        var failed = new List<string>();
        // The computer of the backup - only references to it are removed (ShortcutFile).
        bool cleanUp = !string.IsNullOrWhiteSpace(oldComputer) && !oldComputer.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);
        int referencesRemoved = 0;
        foreach (var name in names)
        {
            if (_cancel.IsCancelled) break;
            try
            {
                var bytes = File.ReadAllBytes(Path.Combine(source, name));
                if (name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                    && cleanUp && ShortcutFile.RefersTo(bytes, oldComputer!) && ShortcutFile.ForNewComputer(bytes, oldComputer!) is { } clean)
                {
                    bytes = clean;
                    referencesRemoved++;
                }
                // CreateNew: never overwrites - a shortcut that appeared meanwhile stays.
                using (var file = new FileStream(Path.Combine(target, name), FileMode.CreateNew, FileAccess.Write))
                    file.Write(bytes);
                put.Add(name);
            }
            catch (Exception ex) { failed.Add($"{DesktopFiles.DisplayName(name)} ({ex.Message})"); }
        }
        return (put, failed, referencesRemoved);
    }

    /// <summary>
    /// "Desktop-Symbole-Alle": the shortcuts of the shared desktops into
    /// Desktop-Symbole-Alle\Public and \Default (<see cref="DesktopFiles.SharedDesktop"/>).
    /// Only the shortcuts - what else lies there is named.
    /// </summary>
    private void BackupSharedDesktops()
    {
        foreach (var name in DesktopFiles.SharedNames)
        {
            if (_cancel.IsCancelled) return;
            var target = DesktopFiles.SharedBackupFolder(BackupPath, name);
            var label = DesktopFiles.SharedLabel(name, Loc.Tr);
            // A fresh copy each time: shortcuts removed since must not stay in the backup -
            // neither in the place up to 1.3.5 Beta 3 (Desktop-Symbole\Public).
            foreach (var stale in new[] { target, DesktopFiles.LegacySharedBackupFolder(BackupPath, name) })
                try { if (Directory.Exists(stale)) Directory.Delete(stale, recursive: true); } catch { /* then it stays */ }
            var desktop = DesktopFiles.SharedDesktop(SourcePath, name);
            if (!Directory.Exists(desktop))
            {
                _log(Loc.Tr($"[INFO] Den Desktop {label} gibt es hier nicht: {desktop}", $"[INFO] The desktop {label} does not exist here: {desktop}"));
                continue;
            }
            var (shortcuts, others) = DesktopFiles.Content(desktop);
            others = others.Where(n => !ProfileExcludes.SameFolder(Path.Combine(desktop, n), BackupPath)).ToList();
            if (shortcuts.Count == 0)
                _log(Loc.Tr($"[INFO] Auf dem Desktop {label} liegen keine Verknüpfungen.", $"[INFO] There are no shortcuts on the desktop {label}."));
            var saved = new List<string>();
            var failed = new List<string>();
            foreach (var s in shortcuts)
            {
                try
                {
                    Directory.CreateDirectory(target);
                    File.Copy(Path.Combine(desktop, s), Path.Combine(target, s), overwrite: true);
                    saved.Add(DesktopFiles.DisplayName(s));
                }
                catch (Exception ex) { failed.Add($"{DesktopFiles.DisplayName(s)} ({ex.Message})"); }
            }
            if (saved.Count > 0)
                _log(Loc.Tr($"[ERFOLG] {saved.Count} Verknüpfung(en) vom Desktop {label} gesichert: {UserFonts.Names(saved, 15, Loc.Tr)}.",
                            $"[SUCCESS] {saved.Count} shortcut(s) from the desktop {label} backed up: {UserFonts.Names(saved, 15, Loc.Tr)}."));
            if (failed.Count > 0)
                _log(Loc.Tr($"[WARNUNG] {failed.Count} Verknüpfung(en) vom Desktop {label} ließen sich nicht kopieren: {string.Join(", ", failed)}.",
                            $"[WARNING] {failed.Count} shortcut(s) from the desktop {label} could not be copied: {string.Join(", ", failed)}."));
            if (others.Count > 0)
                _log(Loc.Tr($"[INFO] Ordner und Dateien auf dem Desktop {label} werden nicht gesichert - nur die Verknüpfungen: {UserFonts.Names(others, 15, Loc.Tr)}.",
                            $"[INFO] Folders and files on the desktop {label} are not backed up - only the shortcuts: {UserFonts.Names(others, 15, Loc.Tr)}."));
        }
    }

    /// <summary>
    /// Puts the backed-up shortcuts of the shared desktops back - next to the
    /// selected profile, only those not there yet.
    /// </summary>
    private void RestoreSharedDesktops(string? oldComputer)
    {
        foreach (var name in DesktopFiles.SharedNames)
        {
            if (_cancel.IsCancelled) return;
            var source = DesktopFiles.SharedSavedFolder(BackupPath, name);
            var saved = DesktopFiles.Content(source).Shortcuts;
            if (saved.Count == 0) continue;
            var label = DesktopFiles.SharedLabel(name, Loc.Tr);
            var desktop = DesktopFiles.SharedDesktop(SourcePath, name);
            try { Directory.CreateDirectory(desktop); }
            catch (Exception ex)
            {
                _log(Loc.Tr($"[FEHLER] Der Desktop {label} ließ sich nicht anlegen ({desktop}): {ex.Message}",
                            $"[ERROR] The desktop {label} could not be created ({desktop}): {ex.Message}"));
                continue;
            }
            var missing = saved.Where(n => !File.Exists(Path.Combine(desktop, n)) && !Directory.Exists(Path.Combine(desktop, n))).ToList();
            var (put, failed, referencesRemoved) = PutShortcuts(source, desktop, missing, oldComputer);
            _log(Loc.Tr($"[ERFOLG] Desktop {label}: {put.Count} Verknüpfung(en) dazugelegt, {saved.Count - missing.Count} waren schon da und bleiben unangetastet"
                        + (put.Count > 0 ? $": {UserFonts.Names(put.Select(DesktopFiles.DisplayName).ToList(), 15, Loc.Tr)}." : "."),
                        $"[SUCCESS] Desktop {label}: {put.Count} shortcut(s) added, {saved.Count - missing.Count} were there already and stay untouched"
                        + (put.Count > 0 ? $": {UserFonts.Names(put.Select(DesktopFiles.DisplayName).ToList(), 15, Loc.Tr)}." : ".")));
            if (referencesRemoved > 0)
                _log(Loc.Tr($"[INFO] {referencesRemoved} davon verweisen nicht mehr auf den alten PC ({oldComputer}).",
                            $"[INFO] {referencesRemoved} of them no longer refer to the old computer ({oldComputer})."));
            if (failed.Count > 0)
                _log(Loc.Tr($"[FEHLER] {failed.Count} Verknüpfung(en) ließen sich nicht auf den Desktop {label} legen: {string.Join(", ", failed)}.",
                            $"[ERROR] {failed.Count} shortcut(s) could not be put on the desktop {label}: {string.Join(", ", failed)}."));
        }
    }

    /// <summary>
    /// Shortcuts on the desktop that still refer to the old computer (the one of
    /// the backup) - from an earlier restore or with the user profile: Windows
    /// would ask that computer for network credentials on a double-click if the
    /// target is missing. The references are removed (<see cref="ShortcutFile"/>).
    /// </summary>
    private void CleanDesktopShortcuts(string? oldComputer)
    {
        if (string.IsNullOrWhiteSpace(oldComputer) || oldComputer.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)) return;
        var desktop = ProfileDesktop(SourcePath);
        var cleaned = ShortcutFile.CleanFolder(desktop, oldComputer);
        if (cleaned.Count > 0)
        {
            var names = UserFonts.Names(cleaned.Select(DesktopFiles.DisplayName).ToList(), 15, Loc.Tr);
            _log(Loc.Tr($"[INFO] {cleaned.Count} Verknüpfung(en) auf dem Desktop verwiesen noch auf den alten PC ({oldComputer}) - "
                        + $"bei fehlendem Ziel hätte Windows dort nach Anmeldedaten gefragt. Verweis entfernt: {names}.",
                        $"[INFO] {cleaned.Count} shortcut(s) on the desktop still referred to the old computer ({oldComputer}) - "
                        + $"with the target missing, Windows would have asked it for network credentials. Reference removed: {names}."));
        }

        // For finding the cause: does a shortcut still name the old computer somewhere else?
        var named = new List<string>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(desktop, "*.lnk"))
            {
                try
                {
                    var places = ShortcutFile.PlacesNaming(File.ReadAllBytes(file), oldComputer);
                    if (places.Count > 0) named.Add($"{DesktopFiles.DisplayName(Path.GetFileName(file))} ({string.Join(", ", places)})");
                }
                catch { /* not readable - not named */ }
            }
        }
        catch { return; }
        if (named.Count > 0)
            _log(Loc.Tr($"[WARNUNG] {named.Count} Verknüpfung(en) auf dem Desktop nennen den alten PC ({oldComputer}) noch an anderer Stelle - "
                        + $"Windows fragt dort womöglich weiter nach Anmeldedaten. Zur Fehlersuche, Teil der Datei in Klammern: {string.Join("; ", named)}.",
                        $"[WARNING] {named.Count} shortcut(s) on the desktop still name the old computer ({oldComputer}) elsewhere - "
                        + $"Windows may keep asking it for network credentials. For finding the cause, part of the file in brackets: {string.Join("; ", named)}."));
    }

    private async Task BackupIconPositions()
    {

        DesktopLayout layout;
        try
        {
            var user = Path.GetFileName(SourcePath.TrimEnd('\\', '/'));
            layout = await Task.Run(() => DesktopIcons.Read(Environment.MachineName, user));
        }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] Die Desktop-Symbole ließen sich nicht lesen: {ex.Message}",
                        $"[ERROR] The desktop icons could not be read: {ex.Message}"));
            return;
        }
        if (layout.Icons.Count == 0)
        {
            _log(Loc.Tr("[WARNUNG] Auf dem Desktop liegen keine Symbole - es gibt keine Positionen zu sichern.",
                        "[WARNING] There are no icons on the desktop - there are no positions to back up."));
            return;
        }

        string file;
        try { file = DesktopIcons.Save(Path.Combine(BackupPath, DesktopIcons.FolderName), layout); }
        catch (Exception ex)
        {
            _log(Loc.Tr($"[FEHLER] Symbolpositionen konnten nicht gespeichert werden: {ex.Message}",
                        $"[ERROR] Icon positions could not be saved: {ex.Message}"));
            return;
        }
        if (layout.AutoArrange)
            _log(Loc.Tr("[INFO] \"Symbole automatisch anordnen\" ist an - Windows reiht die Symbole selbst. Das wird mit vermerkt.",
                        "[INFO] \"Auto arrange icons\" is on - Windows lines up the icons itself. This is noted as well."));
        _log(Loc.Tr($"[ERFOLG] Positionen von {layout.Icons.Count} Desktop-Symbolen gesichert (Desktop {layout.Width} x {layout.Height}): {file}",
                    $"[SUCCESS] Positions of {layout.Icons.Count} desktop icons backed up (desktop {layout.Width} x {layout.Height}): {file}"));
    }

    /// <summary>
    /// Puts every backed-up desktop icon back in its place. Runs last - after
    /// profile, programs and wallpaper, so the icons exist by then.
    /// </summary>
    public async Task RestoreDesktopIcons()
    {
        // As far as chosen: the icons (positions, shortcuts) and the pinned programs.
        bool icons = DesignOptions.TakesIcons(DesignChoice), pins = Takes(DesignOption.Pins), shared = DesignOptions.TakesShared(DesignChoice);
        var file = DesktopIcons.FilePath(BackupPath);
        var layout = icons ? DesktopIcons.Load(file) : null;
        var taskbar = pins ? Taskbar.Load(BackupPath) : null;
        // The shared desktops first - plain folders, whoever is signed in - so their
        // icons exist when the positions are applied.
        if (shared) RestoreSharedDesktops(layout?.Computer);
        if (layout is null && taskbar is null && !(icons && Directory.Exists(DesktopFiles.BackupFolder(BackupPath))))
        {
            if (shared && AppCatalog.HasSharedDesktops(BackupPath)) return;
            _log(Loc.Tr($"[FEHLER] In der Sicherung liegen weder Symbolpositionen noch Taskleisten-Symbole: {file}",
                        $"[ERROR] The backup contains neither icon positions nor taskbar icons: {file}"));
            return;
        }
        if (!DesktopBelongsToProfile(icons ? "Symbolpositionen nicht gesetzt" : "Taskleiste nicht wiederhergestellt",
                                     icons ? "Icon positions not applied" : "Taskbar not restored")) return;

        // The desktop files first (backed up without the profile) - the icons need to exist before they are put in place.
        if (icons)
        {
            RestoreDesktopFiles(layout?.Computer);
            if (_cancel.IsCancelled) return;
            CleanDesktopShortcuts(layout?.Computer);
        }

        // The taskbar first: Explorer restarts for it - only then the desktop
        // icons go to their places, otherwise the restart might rearrange them.
        WallpaperState? wpBefore = null;
        if (taskbar is not null && OperatingSystem.IsWindows())
        {
            var (w, e) = UserKey(writable: false);
            try { wpBefore = UserWallpaper.Read(w); } finally { if (e) w.Dispose(); }
        }
        var restartedFresh = taskbar is not null && await RestoreTaskbar(taskbar);
        if (_cancel.IsCancelled) return;

        // On some Windows versions the Explorer restart resets the wallpaper -
        // check and set it again if needed.
        if (restartedFresh && wpBefore is not null && OperatingSystem.IsWindows())
        {
            var signedIn = DesktopScreenshot.GetInteractiveUser();
            var (w, e) = UserKey(writable: true);
            using var target = new DesignTarget(w, e, !e || UserWallpaper.IsProcessUser(signedIn?.Sid), signedIn?.Name);
            await VerifyWallpaper(target, wpBefore, Loc.Tr("Hintergrund nach dem Explorer-Neustart", "Background after the Explorer restart"));
        }
        if (!icons) return;
        if (layout is null)
        {
            _log(Loc.Tr("[INFO] Die Sicherung enthält keine Positionen von Desktop-Symbolen.", "[INFO] The backup contains no desktop icon positions."));
            return;
        }

        _log(Loc.Tr($"[INFO] Setze {layout.Icons.Count} Desktop-Symbole an ihre gesicherte Stelle (gesichert am {layout.Created:dd.MM.yyyy} auf {layout.Computer})...",
                    $"[INFO] Moving {layout.Icons.Count} desktop icons to their saved positions (saved on {layout.Created:yyyy-MM-dd} on {layout.Computer})..."));
        IconResult result;
        var sid = OperatingSystem.IsWindows() ? DesktopScreenshot.GetInteractiveUser()?.Sid : null;
        // After an Explorer restart, the desktop and its icons appear only bit by
        // bit: wait longer and retry opening the desktop.
        var waitTime = TimeSpan.FromSeconds(restartedFresh ? 25 : 10);
        IconResult? outcome = null;
        Exception? last = null;
        for (int attempt = 0; attempt < (restartedFresh ? 10 : 1) && outcome is null; attempt++)
        {
            try { outcome = await Task.Run(() => DesktopIcons.Restore(layout, waitTime, k => EnableSystemIcons(k, sid))); }
            catch (Exception ex) { last = ex; if (restartedFresh) await Task.Delay(1500); }
        }
        if (outcome is null)
        {
            _log(Loc.Tr($"[FEHLER] Die Symbolpositionen ließen sich nicht setzen: {last?.Message}",
                        $"[ERROR] The icon positions could not be applied: {last?.Message}"));
            return;
        }
        result = outcome;

        if (result.TurnedOn is { Count: > 0 } on)
        {
            var names = string.Join(", ", on.Select(k => DesktopIcons.SystemIcons.TryGetValue(k, out var n) ? Loc.Tr(n.De, n.En) : k));
            _log(Loc.Tr($"[INFO] Systemsymbole eingeschaltet wie auf dem alten Desktop: {names}.",
                        $"[INFO] System icons switched on as on the old desktop: {names}."));
        }
        if (result.AutoArrangeTurnedOff)
            _log(Loc.Tr("[INFO] \"Symbole automatisch anordnen\" war an und ist jetzt aus - sonst reihte Windows die Symbole sofort wieder neu.",
                        "[INFO] \"Auto arrange icons\" was on and is now off - otherwise Windows would line the icons up again right away."));
        if (result.AutoArrangeRestored)
            _log(Loc.Tr("[INFO] Beim Sichern war \"Symbole automatisch anordnen\" an - so ist es jetzt auch hier.",
                        "[INFO] \"Auto arrange icons\" was on when backing up - it is now on here as well."));
        if (result.GridChanged)
            _log(Loc.Tr($"[INFO] \"Symbole am Raster ausrichten\" wie beim Sichern: {(layout.SnapToGrid ? "an" : "aus")}.",
                        $"[INFO] \"Align icons to grid\" as when backing up: {(layout.SnapToGrid ? "on" : "off")}."));
        if (result.Scaled)
            _log(Loc.Tr($"[INFO] Der Desktop ist hier {result.WidthNow} x {result.HeightNow} groß statt {layout.Width} x {layout.Height} - die Positionen wurden im selben Verhältnis umgerechnet.",
                        $"[INFO] The desktop here is {result.WidthNow} x {result.HeightNow} instead of {layout.Width} x {layout.Height} - the positions were scaled accordingly."));
        if (result.Missing.Count > 0)
        {
            static string Names(List<DesktopIcon> l) =>
                string.Join(", ", l.Take(10).Select(f => string.IsNullOrWhiteSpace(f.DisplayName) ? f.Name : f.DisplayName))
                + (l.Count > 10 ? ", ..." : "");
            // Where the desktop's files are in the backup: with the profile - or with the icons.
            var backedUpDesktop = Path.Combine(BackupPath, BackupFolders.Profile, "Desktop");
            bool withIcons = !Directory.Exists(backedUpDesktop) && Directory.Exists(DesktopFiles.BackupFolder(BackupPath));
            if (withIcons) backedUpDesktop = DesktopFiles.BackupFolder(BackupPath);
            var (inProfile, foreign) = DesktopIcons.ByOrigin(result.Missing, backedUpDesktop);
            // Backed up with the icons, the backup holds only the shortcuts: the folders
            // and files of the old desktop are not in it - they belong to the profile.
            var foldersAndFiles = new List<DesktopIcon>();
            if (withIcons) (foldersAndFiles, foreign) = DesktopFiles.SplitFoldersAndFiles(foreign);
            if (foldersAndFiles.Count > 0)
                _log(Loc.Tr($"[WARNUNG] {foldersAndFiles.Count} von {result.Total} Symbolen sind Ordner oder Dateien vom alten Desktop: {Names(foldersAndFiles)}. "
                            + "Sie werden nur mit dem Benutzerprofil gesichert und sind nicht in dieser Sicherung - sie wurden ausgelassen.",
                            $"[WARNING] {foldersAndFiles.Count} of {result.Total} icons are folders or files of the old desktop: {Names(foldersAndFiles)}. "
                            + "They are only backed up with the user profile and are not in this backup - they were skipped."));
            if (inProfile.Count > 0)
                _log(Loc.Tr($"[WARNUNG] {inProfile.Count} von {result.Total} Symbolen gibt es auf diesem Desktop nicht: {Names(inProfile)}. "
                            + "Sie wurden ausgelassen - am besten zusammen mit dem Benutzerprofil und den Programmen wiederherstellen.",
                            $"[WARNING] {inProfile.Count} of {result.Total} icons do not exist on this desktop: {Names(inProfile)}. "
                            + "They were skipped - best restore them together with the user profile and the programs."));
            // Not from the profile: programs create these shortcuts when they are
            // installed - usually on the public desktop.
            if (foreign.Count > 0)
                _log(Loc.Tr($"[WARNUNG] {foreign.Count} von {result.Total} Symbolen fehlen hier und stammen nicht aus dem Benutzerprofil: {Names(foreign)}. "
                            + "Solche Verknüpfungen liegen meist auf dem öffentlichen Desktop (für alle Benutzer) und erscheinen, sobald ihr Programm installiert ist. "
                            + "Danach \"Design & Desktop wiederherstellen\" mit \"Desktop-Symbole\" noch einmal ausführen, dann kommen auch sie an ihre Stelle.",
                            $"[WARNING] {foreign.Count} of {result.Total} icons are missing here and do not come from the user profile: {Names(foreign)}. "
                            + "Such shortcuts usually live on the public desktop (for all users) and appear once their program is installed. "
                            + "Then run \"Restore design & desktop\" with \"Desktop icons\" again to put them in place as well."));
        }
        _log(result.Placed > 0
            ? Loc.Tr($"[ERFOLG] {result.Placed} von {result.Total} Desktop-Symbolen an ihre gesicherte Stelle gesetzt.",
                     $"[SUCCESS] {result.Placed} of {result.Total} desktop icons moved to their saved positions.")
            : Loc.Tr("[FEHLER] Kein gesichertes Symbol ließ sich auf diesem Desktop zuordnen.",
                     "[ERROR] None of the saved icons could be matched on this desktop."));
    }

    /// <summary>
    /// Turns on desktop system icons - the same setting as "Desktop icon
    /// settings" (0 = visible). It is written to the key of the SIGNED-IN user:
    /// the tool runs with administrator rights, possibly under another account
    /// - whose HKEY_CURRENT_USER would be the wrong one.
    /// </summary>
    private static bool EnableSystemIcons(IReadOnlyList<string> identifiers, string? sid)
    {
        if (!OperatingSystem.IsWindows() || identifiers.Count == 0) return false;
        const string path = @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel";
        RegistryKey? branch = null;
        try
        {
            if (sid is not null) branch = Registry.Users.OpenSubKey(sid, writable: true);
            using var key = (branch ?? Registry.CurrentUser).CreateSubKey(path, writable: true);
            foreach (var k in identifiers) key.SetValue(k, 0, RegistryValueKind.DWord);
        }
        catch { return false; }
        finally { branch?.Dispose(); }

        // Notify Explorer - just like the settings page does.
        SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_FLUSH, IntPtr.Zero, IntPtr.Zero);
        return true;
    }

    private const int SHCNE_ASSOCCHANGED = 0x08000000;
    private const uint SHCNF_FLUSH = 0x1000;

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    /// <summary>Compares two files by content (size, then bytes).</summary>
    private static bool FilesAreEqual(string a, string b)
    {
        try
        {
            var fa = new FileInfo(a);
            var fb = new FileInfo(b);
            if (fa.Length != fb.Length) return false;
            using var sa = fa.OpenRead();
            using var sb = fb.OpenRead();
            int ba, bb;
            do { ba = sa.ReadByte(); bb = sb.ReadByte(); if (ba != bb) return false; }
            while (ba != -1);
            return true;
        }
        catch { return false; }
    }

    // ------------------------------------------------------------ App install/update

    /// <returns>true if the program was installed just now.</returns>
    /// <param name="alsoPresent">Additional check in case "App Paths" knows nothing - e.g. the program folders.</param>
    private async Task<bool> InstallApp(string appName, string exeName, string? wingetId, Func<bool>? alsoPresent = null)
    {
        if (_cancel.IsCancelled) return false;
        _log(Loc.Tr($"[INFO] Prüfe, ob {appName} installiert ist...", $"[INFO] Checking whether {appName} is installed..."));
        // Installed for all users (HKLM) or - like Chrome without admin rights -
        // for the user only (HKCU).
        var appPathKey = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exeName}";
        bool present;
        using (var lm = Registry.LocalMachine.OpenSubKey(appPathKey))
        using (var cu = Registry.CurrentUser.OpenSubKey(appPathKey))
            present = lm != null || cu != null;
        // Parallel installations share "App Paths": if a PC had Firefox ESR
        // (32 bit) and the current release (64 bit), uninstalling one removes the
        // entry - the other one is still there. Without this check, winget would
        // needlessly install it once more.
        if (!present && alsoPresent is not null) { try { present = alsoPresent(); } catch { /* then winget */ } }
        if (present) { _log(Loc.Tr($"[INFO] {appName} ist bereits installiert.", $"[INFO] {appName} is already installed.")); return false; }

        // Edge is part of Windows; there is no package for it.
        if (wingetId is null) return false;
        return await InstallViaWinget(appName, wingetId);
    }

    /// <summary>
    /// Closes a program before its profile is copied - and waits until it has
    /// really exited. If it was installed just now, it waits a moment first:
    /// some installers (Chrome) start the browser on their own a few seconds
    /// after installing. Running while the profile is copied, it would create
    /// a fresh, empty profile.
    /// </summary>
    /// <returns>false if it could not be closed.</returns>
    private async Task<bool> CloseProgram(string name, bool freshlyInstalled, params string[] processes)
    {
        if (!OperatingSystem.IsWindows()) return true;
        if (freshlyInstalled)
        {
            _log(Loc.Tr($"[INFO] {name} wurde gerade installiert - manche Installer starten das Programm danach von selbst. Kurz abwarten ...",
                        $"[INFO] {name} has just been installed - some installers start the program afterwards. Waiting briefly ..."));
            for (int i = 0; i < 12 && !IsRunning(processes) && !_cancel.IsCancelled; i++) await Task.Delay(1000);
        }
        _log(Loc.Tr($"[INFO] Beende {name}...", $"[INFO] Closing {name}..."));
        return await KillAndWait(TimeSpan.FromSeconds(20), processes);
    }

    /// <summary>Is one of these processes running?</summary>
    private static bool IsRunning(params string[] processes)
    {
        foreach (var name in processes)
        {
            try
            {
                var list = System.Diagnostics.Process.GetProcessesByName(name);
                var n = list.Length;
                foreach (var pr in list) pr.Dispose();
                if (n > 0) return true;
            }
            catch { /* next one */ }
        }
        return false;
    }

    /// <summary>
    /// Kills the processes and waits until none is running - and it stays that
    /// way for a second (browsers start helper processes again).
    /// </summary>
    private async Task<bool> KillAndWait(TimeSpan atMost, params string[] processes)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            foreach (var name in processes) KillProcess(name);
            await Task.Delay(700);
            if (!IsRunning(processes))
            {
                await Task.Delay(1000);
                if (!IsRunning(processes)) return true;
            }
            if (clock.Elapsed > atMost || _cancel.IsCancelled) return !IsRunning(processes);
        }
    }

    /// <returns>true if winget installed the program just now.</returns>
    private async Task<bool> InstallViaWinget(string appName, string wingetId)
    {
        _log(Loc.Tr($"[INFO] Versuche, {appName} via Winget zu installieren...", $"[INFO] Trying to install {appName} via winget..."));
        // This used to always run "winget" from the search path - bypassing the
        // check and the repair of the winget import. If winget failed on its
        // package source, the install failed here silently with a number.
        var r = Winget is not null
            ? await Winget.InstallAsync(wingetId)
            : await _runner.RunAsync("winget", $"install --id {wingetId} -e --accept-package-agreements --accept-source-agreements");

        // This used to always say "installation finished" - even if winget did
        // not start at all. Deliberately a WARNING, not an ERROR: the profile
        // itself is restored anyway, and that is what this action is about. The
        // user just needs to know that the program is still missing.
        if (!r.Started)
            _log(Loc.Tr($"[WARNUNG] winget konnte nicht gestartet werden ({r.StartError}). {appName} bitte von Hand installieren - das Profil wird trotzdem zurückgeschrieben.",
                        $"[WARNING] winget could not be started ({r.StartError}). Please install {appName} manually - the profile is restored anyway."));
        else if (r.ExitCode is WingetErrors.AlreadyInstalled or WingetErrors.AlreadyUpToDate)
            _log(Loc.Tr($"[INFO] {appName} ist bereits installiert.", $"[INFO] {appName} is already installed."));
        else if (r.ExitCode != 0)
            _log(Loc.Tr($"[WARNUNG] {appName} ließ sich per winget nicht installieren ({WingetService.DescribeResult(r)}). Bitte von Hand installieren - das Profil wird trotzdem zurückgeschrieben.",
                        $"[WARNING] {appName} could not be installed via winget ({WingetService.DescribeResult(r)}). Please install it manually - the profile is restored anyway."));
        else
        {
            _log(Loc.Tr($"[INFO] {appName} wurde per winget installiert.", $"[INFO] {appName} was installed via winget."));
            return true;
        }
        return false;
    }

    // ------------------------------------------------------------ Helpers

    /// <summary>
    /// Ends every process of that name together with its child processes.
    /// Each one on its own: one that refuses (access denied, seen with Edge)
    /// used to end the loop, so the others ran on until the next round. And
    /// the first Kill(true) ends the other browser processes as well - killing
    /// them again made .NET search the whole process list for each of them
    /// (over 3,000 exceptions for Edge with 17 processes).
    /// </summary>
    private static void KillProcess(string processName)
    {
        System.Diagnostics.Process[] processes;
        try { processes = System.Diagnostics.Process.GetProcessesByName(processName); }
        catch { return; }
        foreach (var p in processes)
        {
            using (p)
            {
                try { if (!p.HasExited) p.Kill(true); }
                catch { /* access denied or just gone - the next one */ }
            }
        }
    }

    private static string Quote(string s) => $"\"{s.TrimEnd('\\')}\"";
}
