# Changelog

The English version of `CHANGELOG.md`. It is built into the EXE: when the tool
is set to English, the "What's new" window after an update shows this text. It
starts with the version that brought the window - it never shows anything
older. The text of a GitHub release still comes from `CHANGELOG.md`.

Every new version needs its section here as well, with the same number of
points as in `CHANGELOG.md` - the tests fail otherwise. Anything that only
concerns the build goes under `### Internal` and is not shown.

---

## [1.3.6] - 2026-12-29

### Changed

- **Starts faster, and the EXE is smaller.** The Windows DaSi Tool is now
  delivered trimmed and precompiled: unused code is left out, the rest is
  compiled to machine code in advance. Measured on the COMPULAN
  Skript-Launcher, which is built the same way: 0.8 instead of 1.8 s until the
  window appears. It is still one EXE without installation.

### Added

- **What's new?** On the first start after an update, the tool shows once
  what has changed - all of it since the last version you had, if versions
  were skipped. The note does not appear on other PCs or on later starts.
- If the tool is set to English, the notes appear in English.

### Security

- **Program update only with a checksum.** If the SHA256 checksum was missing
  from `update.json`, the new EXE was installed unchecked - and the log still
  said "checksum matches". Now nothing is downloaded without a checksum.

### Internal

- `Bauart.targets`: `-p:Bauart=selfcontained` (trimmed and precompiled).
  Native AOT as with the launcher is not possible - it does not support the
  shell COM interfaces (`[ComImport]`).
- Only .NET and Avalonia are trimmed (`TrimMode=partial`); our own code and
  the COM interfaces of .NET (`TrimRoots.xml`) stay complete. Otherwise unused
  methods would be dropped from the COM interfaces, their table would shift,
  and shortcuts, desktop icons, wallpaper and taskbar would call the wrong
  method of Windows. `tests/ComInterfaces.ps1` compares every COM interface
  trimmed and untrimmed in `build.yml`.
- JSON via generated code (`Services/DaSiJson.cs`) instead of reflection,
  with the same settings as before; backups stay readable in both directions.
- `tests/Starttest.ps1` starts the finished EXE; `build.yml` (via `build.ps1`)
  and `release.yml` run it.
- `Services/WhatsNew.cs`, `Views/WhatsNewDialog.cs`: the notes from the
  embedded `CHANGELOG.md`. The update from 1.3.5 (still without a marker) is
  recognised by the trace in the work folder: only the failure note is left,
  swap script and new EXE are gone. A failed download or swap does not count.
- The English notes are in `CHANGELOG.en.md` (embedded with
  `WithCulture="false"`, otherwise the `.en` would put it into a satellite
  DLL). The tests require every version from the first English one on in both
  files with the same number of points, `release.yml` both sections.
- `tests/Starttest.ps1` also starts the EXE with a foreign `libSkiaSharp.dll`
  next to it: it must not be loaded. This already passes; the check keeps it
  that way.

---
