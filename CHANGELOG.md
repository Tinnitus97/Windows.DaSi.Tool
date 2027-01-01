# Changelog

Alle nennenswerten Änderungen an diesem Projekt werden hier dokumentiert.

Das Format orientiert sich an [Keep a Changelog](https://keepachangelog.com/de/1.1.0/),
die Versionierung folgt [Semantic Versioning](https://semver.org/lang/de/).

Diese Datei steckt in der EXE: Beim ersten Start nach einem Update zeigt das
Tool, was neu ist – auf Englisch aus `CHANGELOG.en.md`. Jede neue Version
braucht dort ihren Abschnitt mit gleich vielen Punkten, sonst schlagen die
Prüfungen fehl. Was nur den Bau betrifft, gehört unter `### Intern`.

---

## [1.4.0] - 2027-01-01

### Geändert

- **Startet noch schneller, und die EXE ist kleiner.** Das Windows DaSi Tool
  wird jetzt wie der COMPULAN Skript-Launcher mit Native AOT gebaut: Alles ist
  vorab in Maschinencode übersetzt, beim Start muss nichts mehr übersetzt
  werden. Dort gemessen: 0,4 statt 0,8 s bis zum fertigen Fenster. Es bleibt
  bei einer EXE ohne Installation.
- **Design & Desktop: Gruppen lassen sich einklappen, wie in CLInstall.** Der
  Pfeil vor einer Gruppe klappt sie zu, „Alle einklappen“ oben rechts alle auf
  einmal. Die Überschrift zählt weiter mit, etwa „Desktop und Taskleiste (2 von
  3)“, und solange das Tool offen ist, bleibt zu, was zugeklappt war. Auch die
  Knöpfe in den Kacheln „Ordner unter C:\“ und „Design & Desktop“ heißen jetzt
  „Anpassen …“ wie in CLInstall; was vorgemerkt ist, steht im Tooltip.

### Hinzugefügt

- **Windows Benutzerprofil: einzelne Ordner abwählen.** Ist das Profil
  angehakt, steht daneben „Anpassen …“, derselbe Knopf wie in CLInstall. Er
  zeigt die Ordner des Profils mit ihrer Größe, etwa Dokumente, Downloads oder
  Videos. Was abgewählt ist, wird nicht gesichert und beim Wiederherstellen nicht
  zurückgeschrieben; dann stehen die Ordner der Sicherung in der Liste. AppData
  und die Cloud-Ordner behalten ihre eigenen Haken, Dateien direkt im
  Profilordner kommen immer mit.

- **Debug-Protokoll für die Fehlersuche: `WindowsDaSiTool.exe -Debug`.** Mit
  dem Schalter schreibt das Tool alles mit, was es tut und was ihm passiert, in
  eine Datei auf dem Desktop (`WindowsDaSiTool_Debug_<Datum>_<Uhrzeit>.log`):
  jeden Klick, jede Auswahl und Eingabe, jedes Fenster und jede Rückfrage samt
  Antwort, jede Aktion mit Dauer und Ergebnis, jedes gestartete Programm
  (robocopy, netsh, winget, PowerShell) mit Befehl, Rückgabewert und Ausgabe,
  jeden Abruf aus dem Netz und jede Ausnahme mit der Stelle, an der sie
  entstand. Der Fenstertitel endet dann auf „– Debug“, und nach einem Update
  startet die neue Fassung wieder mit dem Schalter. Schlüssel und Kennwörter in
  Adressen und Befehlen sind durch Sterne ersetzt. Ohne den Schalter ändert sich
  nichts.

### Behoben

- **Drucker: kein „[FEHLER]“ mehr wegen Treibern, die Windows schon mitbringt.**
  Stammt die Sicherung von einem anderen Windows-Stand, lehnt PrintBrm die
  Windows-eigenen Treiber („Microsoft IPP Class Driver“, „Universal Print Class
  Driver“ …) mit 0x800b010a ab. Sie sind auf dem neuen PC aber schon da, die
  Drucker funktionieren. Solche Treiber zählen jetzt als vorhanden und stehen
  nur noch als Hinweis im Protokoll.
- **Programme, deren Setup nicht mit Administratorrechten läuft, kommen
  mit.** Zuerst versucht winget das Setup für alle Benutzer. So kommt Visual
  Studio Code wieder mit („Sie haben die Installation abgebrochen“, obwohl
  niemand abgebrochen hatte). Gibt es keins, wie bei Spotify, installiert das
  Tool das Programm ohne Administratorrechte für den angemeldeten Benutzer,
  über eine kurze Aufgabe in der Aufgabenplanung.
- **Klarere Winget-Fehler.** Lässt sich ein Programm auf keinem dieser Wege
  installieren, steht im Protokoll, wie es danach von Hand geht. Meldet das Setup
  selbst einen Fehler, wird dessen Wert erklärt, etwa „nicht genug
  Speicherplatz“ bei Visual Studio statt nur einer langen Zahl. Und ist das
  Windows-Laufwerk fast voll, steht der freie Platz gleich dabei.
- **Browser und andere Programme beenden ohne Fehlerflut.** Jeder Prozess
  wird einzeln beendet. Verweigerte einer den Zugriff (gesehen bei Edge),
  blieben die übrigen bisher bis zur nächsten Runde offen.
- **Design auch auf dem Laptop im Akkubetrieb zurückschreiben.** Das Design
  setzt das Tool über eine kurze Aufgabe in der Aufgabenplanung beim
  angemeldeten Benutzer. Ohne eigene Einstellung startet Windows solche
  Aufgaben nur im Netzbetrieb, am Akku blieb das alte Design. Jetzt startet die
  Aufgabe auch am Akku und läuft weiter, wenn der Stecker gezogen wird.

### Intern

- Grafik-DLLs werden wie bei .NET selbst ohne Fehlerfenster von Windows
  geladen. Ließe sich eine nicht laden, wartete sonst erst ein Fenster
  „Ungültiges Bild“ auf OK; jetzt kommt gleich die eigene Meldung.
- Verknüpfungen, Desktop-Symbole, Hintergrundbild und Taskleiste sprechen die
  Windows-Shell jetzt über vom Compiler erzeugte COM-Schnittstellen an
  (`[GeneratedComInterface]`, `Services/ComObjects.cs`) statt über das in .NET
  eingebaute COM (`[ComImport]`). Erst damit geht Native AOT. Das eingebaute
  COM ist abgeschaltet; `TrimRoots.xml` und `tests/ComInterfaces.ps1` entfallen,
  die Oberflächenprüfung meldet jedes neue `[ComImport]`.
- `Bauart.targets`: `-p:Bauart=aot`, `build.ps1` baut damit, sobald die
  C++-Werkzeuge von Visual Studio da sind (sonst wie bisher gekürzt und
  vorübersetzt, jetzt vollständig gekürzt). Skia, HarfBuzz und ANGLE stecken
  gepackt in der EXE; `Services/NativeDlls.cs` legt sie beim Start mit
  Prüfsumme in den Temp-Ordner und lädt nur genau diese.

## [1.3.6] - 2026-12-29

### Geändert

- **Startet schneller, und die EXE ist kleiner.** Das Windows DaSi Tool wird
  jetzt gekürzt und vorübersetzt ausgeliefert: Ungenutzter Code fällt weg, der
  Rest ist vorab in Maschinencode übersetzt. Am COMPULAN Skript-Launcher, der
  genauso gebaut ist, gemessen: 0,8 statt 1,8 s bis zum Fenster. Es bleibt bei
  einer EXE ohne Installation.

### Hinzugefügt

- **Was ist neu?** Beim ersten Start nach einem Update zeigt das Tool einmal,
  was sich geändert hat – bei übersprungenen Versionen alles seither. An
  anderen PCs und bei späteren Starts kommt der Hinweis nicht.
- Ist das Tool auf Englisch eingestellt, erscheinen die Neuerungen auf
  Englisch.

### Sicherheit

- **Programm-Update nur mit Prüfsumme.** Fehlte in der `update.json` die
  SHA256-Summe, wurde die neue EXE ungeprüft eingespielt – und im Protokoll
  stand trotzdem „Prüfsumme stimmt“. Jetzt wird ohne Summe nichts geladen.

### Intern

- `Bauart.targets`: `-p:Bauart=selfcontained` (gekürzt und vorübersetzt).
  Native AOT wie beim Launcher geht nicht – die Shell-COM-Schnittstellen
  (`[ComImport]`) unterstützt es nicht.
- Gekürzt wird nur .NET und Avalonia (`TrimMode=partial`); der eigene Code und
  die COM-Schnittstellen von .NET (`TrimRoots.xml`) bleiben ganz. Sonst
  entfielen ungenutzte Methoden aus den COM-Schnittstellen, deren Tabelle
  verrutschte, und Verknüpfungen, Desktop-Symbole, Hintergrundbild und
  Taskleiste riefen die falsche Methode von Windows auf.
  `tests/ComInterfaces.ps1` vergleicht in `build.yml` jede COM-Schnittstelle
  gekürzt und ungekürzt.
- JSON über erzeugten Code (`Services/DaSiJson.cs`) statt über Reflection,
  mit denselben Einstellungen wie bisher; Sicherungen bleiben in beide
  Richtungen lesbar.
- `tests/Starttest.ps1` startet die fertige EXE; `build.yml` (über
  `build.ps1`) und `release.yml` rufen ihn auf.
- `Services/WhatsNew.cs`, `Views/WhatsNewDialog.cs`: die Neuerungen aus dem
  eingebetteten `CHANGELOG.md`.
  Das Update von 1.3.5 (noch ohne Merker) wird an der Spur im Arbeitsordner
  erkannt: Nur die Fehlernotiz ist übrig, Tauschskript und neue EXE sind weg.
  Ein gescheiterter Download oder Tausch zählt nicht.
- Die englischen Neuerungen stehen in `CHANGELOG.en.md` (eingebettet mit
  `WithCulture="false"`, sonst landete es wegen des `.en` in einer
  Satelliten-DLL). Die Prüfungen verlangen jede Version ab der ersten
  englischen in beiden Dateien mit gleich vielen Punkten, `release.yml` beide
  Abschnitte.
- `tests/Starttest.ps1` startet die EXE auch mit einer fremden
  `libSkiaSharp.dll` daneben: Sie darf nicht geladen werden. Das besteht schon
  so; die Prüfung hält es fest.

---

## [1.3.5] - 2026-12-22

Die fertige Fassung der Betas 1 bis 4 – hier alles, was sich gegenüber
[1.3.0](https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.3.0) ändert. Die
Einzelheiten jeder Beta stehen in ihren Abschnitten weiter unten.

> **Sicherungen:** Die 1.3.5 stellt Sicherungen aller älteren Versionen weiter wieder her. In einer neuen Sicherung liegt jeder Teil von *Design & Desktop* in einem eigenen Ordner – ältere Versionen finden Design, Schriftarten, angeheftete Programme und Desktop-Symbole-Alle darin nicht mehr. Eine Sicherung der 1.3.5 also mit der 1.3.5 (oder neuer) wiederherstellen.

### Hinzugefügt

- **Design & Desktop: jeder Teil einzeln wählbar – wie bei „Ordner unter C:\“.** Beim
  Anhaken der Kachel erscheint eine Liste mit zehn Punkten in drei Gruppen mit je zwei
  Spalten:
  - *Desktop und Taskleiste:* Desktop-Symbole, Taskleiste – Desktop-Symbole-Alle,
    Desktop-Foto
  - *Theme:* Farben, Akzentfarbe – Hintergrund
  - *Einstellungen:* Start, Angeheftete Programme – Mauszeiger, Ordneroptionen

  Der Haken vor einer Gruppe wählt alle ihre Punkte an oder ab. Unter jedem Punkt steht
  beim Sichern, was dazugehört, beim Wiederherstellen, was die Sicherung davon enthält
  („dunkel“, „#0063B1“); was sie nicht enthält, ist ausgegraut. „Übernehmen“ merkt die
  Auswahl vor, der Knopf in der Kachel zeigt die Anzahl („9 …“). Vorgewählt ist beim
  Sichern alles außer dem Desktop-Foto und Desktop-Symbole-Alle, beim Wiederherstellen,
  was in der Sicherung liegt. Was nicht gewählt ist, kommt nicht in die Sicherung und wird
  nicht wiederhergestellt; das Protokoll nennt es. *Desktop-Symbole* und *Angeheftete
  Programme* laufen getrennt: Nur die angehefteten Programme wiederherzustellen lässt die
  Symbole in Ruhe, nur die Symbole startet den Explorer nicht neu.
- **Ordneroptionen des Explorers:** Dateiendungen, versteckte und geschützte
  Systemdateien, „Explorer öffnen mit“, Navigationsbereich, Kontrollkästchen,
  Schnellzugriff, Statusleiste, Vorschau, voller Pfad in der Titelleiste und weitere –
  nicht die Ansicht einzelner Ordner. Neu geöffnete Explorer-Fenster übernehmen sie
  sofort, vollständig nach dem nächsten Anmelden.
- **Mehr von der Taskleiste:** Copilot-Schaltfläche, Zähler und Blinken auf
  Taskleisten-Symbolen, „Desktop anzeigen“ in der Ecke, Sekunden in der Uhr, „Task
  beenden“ per Rechtsklick, alle Symbole im Infobereich und *automatisch ausblenden* (auf
  der laufenden Taskleiste sofort).
- **Schriftarten – eine eigene Kachel.** Gesichert werden die selbst installierten
  Schriftarten: die „nur für mich“ installierten und die für alle Benutzer, die nicht von
  Windows stammen (deren Dateien gehören TrustedInstaller). Zurück kommen sie für alle
  Benutzer, schon vorhandene bleiben unangetastet. Die Schriftarten von Microsoft Office
  bleiben draußen, sie kommen mit Office wieder.
- **Desktop-Symbole ohne Benutzerprofil: die Verknüpfungen selbst kommen mit.** Wird das
  Profil nicht gesichert, sichert das Tool die Verknüpfungen auf dem Desktop (`.lnk`,
  `.url`) mit, Ordner und Dateien dort nicht – die nennt das Protokoll. Schon beim Start
  fragt ein Fenster nach, was danach nicht funktioniert. Beim Wiederherstellen kommen
  fehlende Verknüpfungen vor dem Anordnen zurück, vorhandene bleiben.
- **Desktop-Symbole-Alle:** dazu die Verknüpfungen der gemeinsamen Desktops *Public*
  (`C:\Users\Public\Desktop`, dort legen Installationsprogramme ihre Symbole meist ab) und
  *Default* (Vorlage für neue Benutzerkonten). Von *Desktop-Symbole* und
  *Desktop-Symbole-Alle* lässt sich immer nur einer anhaken.

### Geändert

- **Jeder Teil in einem eigenen Ordner der Sicherung:** `Design\Hintergrund`,
  `Design\Farben`, `Design\Akzentfarbe`, `Design\Mauszeiger`, `Design\Taskleiste`,
  `Design\Start`, `Design\Ordneroptionen`, `Schriftarten`, `Desktop-Symbole-Alle` und
  `Angeheftete-Programme` – vorher stand das ganze Design in `Design\Design.json`. Fehlt
  ein neuer Ordner, liest das Tool den Teil aus dem alten Aufbau. Wer in einen alten
  Sicherungsordner sichert, bekommt die gesicherten Teile im neuen Aufbau.
- **Hauptfenster ohne Rollbalken**, auch mit der grünen Speicherzeile und während eines
  Laufs: Der Fortschritt steht dann an der Stelle des Start-Knopfs.
- **Design & Desktop ist so groß wie jede andere Kachel.** Die drei Haken der 1.3.0
  (*Design*, *Symbole + Taskleiste*, *Screenshot*) sind in der Liste aufgegangen.
- **Die Überschriften im Protokoll nennen die gewählten Teile**, etwa „Design
  (Hintergrund, Farben, Akzentfarbe …)“.
- **Die Update-Prüfung kennt Vorabversionen:** Eine Beta gilt als älter als die fertige
  Version und bietet sie beim Start an.
- **Avalonia 12.2.2** (vorher 12.1.6) für die Oberfläche – mit den Pull Requests #24 und
  #25 von Dependabot.

### Behoben

- **Verknüpfungen fragten nach Anmeldedaten für den alten PC.** Windows hatte in
  Verknüpfungen auf Programme unter AppData (Spotify, Discord) einen Netzwerkpfad zum alten
  Rechner gespeichert, wenn dort `C:\Users` freigegeben war. Das Tool entfernt den Verweis
  auf den alten PC – bei zurückgelegten Verknüpfungen und bei denen, die schon auf dem
  Desktop liegen. Verweise auf andere Rechner wie ein NAS bleiben.
- **WLAN-Export mit Leerzeichen im Sicherungspfad** brach mit einem Syntaxfehler von netsh
  ab. Jetzt exportiert netsh in einen eigenen Arbeitsordner, der danach sofort gelöscht
  wird.
- **Englische Oberfläche:** die letzten deutschen Reste übersetzt; das Protokoll nennt jede
  Aktion in der eingestellten Sprache.

### Intern

- Vorabversionen (Betas) lassen sich veröffentlichen, ohne dass eingesetzte Programme sie
  als Update angeboten bekommen (`docs/RELEASING.md`).
- Deutsche Namen im Quelltext nur noch, wo sie nötig sind: Die Ordner- und Dateinamen der
  Sicherung bleiben deutsch (`Services/BackupFolders.cs`), jeder angezeigte Text kommt in
  beiden Sprachen.
- Neue Prüfungen, unter anderem: Sicherungen von 1.2.8, 1.3.0 und der Betas werden
  gelesen, die Auswahlliste von Design & Desktop am echten Fenster, Sichern und
  Wiederherstellen einzelner Teile am echten Windows.

---

## [1.3.5-beta.4] - 2026-12-16

Alles aus [1.3.5 Beta 3](https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.3.5-beta.3), dazu:

### Geändert

- **Jeder Teil von Design & Desktop in einem eigenen Ordner.** Bisher stand das ganze
  Design in einer Datei (`Design\Design.json`), die Schriftarten lagen in
  `Design\Schriftarten`, die angehefteten Programme und die gemeinsamen Desktops in
  `Desktop-Symbole`. Jetzt hat jeder Teil seinen Ordner:
  `Design\Hintergrund` (`Hintergrund.json`, bei einem Bild die Datei daneben),
  `Design\Farben`, `Design\Akzentfarbe`, `Design\Mauszeiger`, `Design\Taskleiste`,
  `Design\Start` und `Design\Ordneroptionen` (je eine Datei mit dem Namen des Ordners),
  `Schriftarten` (`Schriftarten.json` und die Schriftdateien), `Desktop-Symbole-Alle`
  (`Public`, `Default`) und `Angeheftete-Programme` (`Taskleiste.json` und die
  Verknüpfungen). Die Einträge in den Dateien heißen wie bisher.

- **Ältere Sicherungen bleiben lesbar.** Fehlt ein neuer Ordner, nimmt das Tool den Teil
  aus dem alten Aufbau – `Design.json`, `Design\Schriftarten`,
  `Desktop-Symbole\Taskleiste`, `Desktop-Symbole\Public` und `Default` und das noch
  ältere `Hintergrundbild`. Wer in einen alten Sicherungsordner sichert, bekommt die
  gesicherten Teile im neuen Aufbau; der alte verschwindet dabei, die Schriftarten einer
  alten `Design.json` wandern nach `Schriftarten`. **Ältere Versionen des Tools (bis
  1.3.5 Beta 3) finden Design, Schriftarten, angeheftete Programme und
  Desktop-Symbole-Alle in einer neuen Sicherung nicht mehr** – zum Wiederherstellen
  diese oder eine neuere Version nehmen.

- *Design & Desktop* sichert und stellt keine Schriftarten mehr mit her – das macht nur
  noch die Kachel *Schriftarten*.

- Die Überschriften im Protokoll nennen die gewählten Teile, etwa
  „Design (Hintergrund, Farben, Akzentfarbe …)“ und „Desktop (Desktop-Symbole-Alle,
  Angeheftete Programme)“ – vorher eine feste, unvollständige Liste („Design (Hintergrund,
  Farben, Mauszeiger, Taskleiste, Ordneroptionen)“, „Desktop-Symbole und Taskleiste“).

### Behoben

- Beim Wiederherstellen einer älteren Sicherung ohne Design-Einstellungen meldete das
  Protokoll „nur der Hintergrund wird wiederhergestellt“, auch wenn der Hintergrund gar
  nicht gewählt war. Jetzt nur noch, wenn er wirklich wiederhergestellt wird.

---

## [1.3.5-beta.3] - 2026-12-16

Alles aus [1.3.5 Beta 2](https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.3.5-beta.2), dazu:

### Hinzugefügt

- **Schriftarten: eine eigene Kachel im Hauptfenster.** *Schriftarten sichern* bzw.
  *Schriftarten wiederherstellen* steht neben *Design & Desktop* – vorher ein Punkt in der
  Liste von *Design & Desktop*. Die Schriftarten liegen wie bisher in
  `Design\Schriftarten` und stehen in `Design.json`: Läuft das Design mit, kommt die
  Kachel danach und ergänzt dessen `Design.json`; allein legt sie eine `Design.json` nur
  mit den Schriftarten an. Beim Wiederherstellen ist die Kachel nur frei, wenn die
  Sicherung Schriftarten enthält, der Tooltip nennt, wie viele. Jede Version liest das
  wie bisher. Eine Sicherung nur mit Schriftarten gibt *Design & Desktop* nicht frei –
  darin ist kein Design.

- **Desktop-Symbole auch aus den Ordnern Public und Default.** Neuer Punkt in der Liste von
  *Design & Desktop*: **Desktop-Symbole-Alle** – wie
  *Desktop-Symbole*, dazu die Verknüpfungen der gemeinsamen Desktops. *Public*
  (`C:\Users\Public\Desktop`) zeigt Windows jedem Benutzer, Installationsprogramme legen
  ihre Symbole meist dort ab; *Default* (`C:\Users\Default\Desktop`) ist die Vorlage für
  neue Benutzerkonten. Gesichert werden nur die Verknüpfungen (`.lnk`, `.url`) nach
  `Desktop-Symbole\Public` und `Desktop-Symbole\Default`, Ordner und Dateien dort nennt
  das Protokoll. Gesucht wird neben dem gewählten Profil (`C:\Users\Anwender` →
  `C:\Users\Public\Desktop`) – auch wenn das Profil auf einer anderen Platte liegt.
  Beim Wiederherstellen kommen fehlende Verknüpfungen dorthin zurück, bevor die Symbole
  an ihre Stelle gesetzt werden; vorhandene bleiben unangetastet, Verweise auf den alten
  PC werden entfernt wie beim eigenen Desktop. Von den beiden Punkten *Desktop-Symbole*
  und *Desktop-Symbole-Alle* lässt sich immer nur einer anhaken:
  Wer den einen anhakt, nimmt den anderen heraus, „Alle“ nimmt den mit Public und
  Default, und die Zählung („10 von 11 gewählt“) rechnet das Paar einmal. Beim Sichern
  ist der neue Punkt nicht vorgewählt, beim Wiederherstellen statt *Desktop-Symbole*,
  wenn die Sicherung die Ordner enthält. Ohne diesen Punkt ändert sich nichts – auch
  nicht für Sicherungen älterer Versionen.

### Geändert

- **Liste von Design & Desktop neu geordnet: drei Gruppen mit je zwei Spalten.**
  *Desktop und Taskleiste* (links Desktop-Symbole, Taskleiste – rechts
  Desktop-Symbole-Alle, Desktop-Foto), *Theme* (Farben, Akzentfarbe – Hintergrund) und
  *Einstellungen* (Start, Angeheftete Programme – Mauszeiger, Ordneroptionen). Jede Gruppe
  hat einen Haken, der alle ihre Punkte an- oder abwählt; ist nur ein Teil gewählt, zeigt
  er das an, ein Klick wählt dann die ganze Gruppe. Was zu einem Punkt gehört bzw. was die
  Sicherung davon enthält, steht jetzt klein darunter: bei *Desktop-Symbole* „nur der
  Desktop des Benutzers“, bei *Desktop-Symbole-Alle* „Benutzer, Öffentlich (Public) und
  Default“.
- **Design & Desktop ist so groß wie jede andere Kachel.** Bisher ging sie über beide
  Spalten. Der Knopf daneben zeigt nur noch die Anzahl („9 …“), sonst bräche
  „Design & Desktop wiederherstellen“ um; welche Punkte vorgemerkt sind, nennt der
  Tooltip.

---

## [1.3.5-beta.2] - 2026-12-12

Alles aus [1.3.5 Beta 1](https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.3.5-beta.1), dazu:

### Hinzugefügt

- **Design & Desktop: jeder Teil einzeln wählbar – wie bei „Ordner unter C:\“.** Die drei
  Haken in der Kachel (*Design & Schriften*, *Desktop-Symbole + Taskleiste*,
  *Desktop-Foto*) sind aufgelöst. Beim Anhaken von *Design & Desktop* erscheint eine
  Liste mit elf Einzelpunkten: Hintergrund, Farben, Akzentfarbe, Mauszeiger, Taskleiste,
  Start, Ordneroptionen, Schriftarten, Desktop-Symbole, Angeheftete Programme und
  Desktop-Foto. Rechts neben jedem Punkt steht beim Sichern, was dazugehört, beim
  Wiederherstellen, was die Sicherung davon enthält („dunkel“, „#0063B1“, „2
  Schriftarten“, „nicht in der Sicherung“); der Tooltip erklärt den Punkt ausführlich.
  „Übernehmen“ merkt die Auswahl nur vor, gestartet wird mit *Ausgewählte Aktionen
  starten*. Der Knopf in der Kachel zeigt die Anzahl („10 Optionen …“) und ändert die
  Auswahl, der Tooltip der Kachel nennt sie. Vorgewählt ist beim Sichern alles außer dem
  Foto, beim Wiederherstellen, was die Sicherung enthält (das Foto nur ohne
  Symbolpositionen und angeheftete Programme). Abbrechen ohne frühere Auswahl nimmt den
  Haken wieder heraus; die Auswahl gilt nur für die Richtung und die Sicherung, für die
  sie getroffen wurde.
  - Was nicht gewählt ist, kommt nicht in die Sicherung und wird nicht wiederhergestellt.
    Das Protokoll nennt zu Beginn der Aktion, was ausgelassen wird („Ausgewählt: Farben.
    Nicht gesichert: Hintergrund, Akzentfarbe …“). Ein Ordner `Design\Schriftarten` aus
    einer früheren Sicherung in denselben Ordner fällt weg, wenn die Schriftarten nicht
    gewählt sind.
  - *Desktop-Symbole* und *Angeheftete Programme* laufen jetzt auch getrennt: Nur die
    angehefteten Programme wiederherzustellen lässt die Symbole in Ruhe, nur die Symbole
    startet den Explorer nicht neu. Die Frage „Benutzerprofil wird nicht gesichert“ kommt
    nur noch, wenn die Desktop-Symbole gewählt sind – die angehefteten Programme brauchen
    das Profil nicht.
  - Am Aufbau der Sicherung ändert sich nichts: Eine Sicherung mit nur einigen Teilen ist
    eine gewöhnliche Sicherung, der die anderen fehlen – jede Version liest sie.

### Geändert

- **Avalonia 12.2.1** (Beta 1: 12.2.0) für die Oberfläche und `Avalonia.Headless` in den
  GUI-Prüfungen – der Pull Request von Dependabot (#24), in den Beta-Zweig übernommen.
  Allein auf `main` war er rot: Er hob nur die Projektdatei des Programms an. Die neue
  Codeprüfung von Avalonia 12.2 (AVA2003) meldete dort eine Typumwandlung ohne Prüfung in
  den GUI-Prüfungen, `Avalonia.Headless` blieb auf 12.1.6, und der Abdeckungsbericht
  scheiterte am erzeugten Code von 12.2. Alle drei Korrekturen stecken schon in diesem
  Zweig.

### Intern

- **Prüfungen für die Auswahl von Design & Desktop.** Die Dienste: Namen und Texte aller
  elf Punkte in beiden Sprachen, was die Liste beim Sichern und aus einer Sicherung
  anbietet, dass nur die Werte der gewählten Gruppen mitgehen (eine unbekannte Gruppe
  einer neueren Version nur ohne Auswahl), die Zeile im Protokoll. Unter Windows am
  echten Rechner: nur die Farben sichern, nur die Schriftarten wiederherstellen (der
  Hintergrund bleibt), nur die angehefteten Programme. Die Oberfläche: das echte
  Auswahlfenster mit Abbrechen, Keine, Alle, Ändern über den Knopf, Schließen mit dem X,
  Englisch, Wiederherstellen mit gesperrten Punkten und eine andere Sicherung, die die
  Auswahl verwirft. Die Quelltext-Prüfung auf deutsche gespeicherte Werte nimmt
  übersetzte Texte (`tr(…)`) jetzt wie `Tr(…)` aus.

---

## [1.3.5-beta.1] - 2026-12-06

### Hinzugefügt

- **Design sichert jetzt auch Ordneroptionen, mehr von der Taskleiste und selbst
  installierte Schriftarten.**
  - *Ordneroptionen* des Explorers: Dateiendungen, versteckte und geschützte
    Systemdateien, „Explorer öffnen mit“, Navigationsbereich, Kontrollkästchen,
    Schnellzugriff (häufige Ordner, zuletzt verwendete Dateien), Statusleiste,
    Vorschau, voller Pfad in der Titelleiste und weitere. Die Ansicht einzelner Ordner
    gehört nicht dazu – sie hängt an diesem Rechner. Die Optionen gelten für neu
    geöffnete Explorer-Fenster, vollständig nach dem nächsten Anmelden.
  - *Taskleiste*: zusätzlich Copilot-Schaltfläche, Zähler und Blinken auf
    Taskleisten-Symbolen, „Desktop anzeigen“ in der Ecke, Sekunden in der Uhr,
    „Task beenden“ per Rechtsklick und alle Symbole im Infobereich zeigen. Dazu
    *automatisch ausblenden*: Windows speichert das als ein Bit in einem Wert, der auch
    Lage und Größe der Taskleiste auf dem alten Bildschirm enthält – übernommen wird
    nur dieses Bit, auf der laufenden Taskleiste sofort.
  - *Schriftarten*: die „nur für mich“ installierten und die für alle Benutzer, die
    nicht von Windows stammen. Woran das Tool das erkennt: Die Dateien von Windows
    (auch aus Sprachpaketen und optionalen Features) gehören TrustedInstaller, jede
    später installierte Schriftart dem, der sie installiert hat – dem Benutzer oder
    dem Setup eines Programms. Sie liegen in `Design\Schriftarten` und werden für alle
    Benutzer installiert, sofort nutzbar. Eine schon vorhandene Schriftart bleibt
    unangetastet, sie kann neuer sein als die gesicherte. Die Schriftarten von
    **Microsoft Office** (Agency FB, Algerian, Bauhaus 93 … – auf einem Test-PC 200
    Stück) sichert das Tool nicht: Sie kommen mit Office wieder, und Windows kann sie
    sonst nicht von selbst installierten unterscheiden. Erkannt werden sie an Office'
    Schriftfamilien samt Schnitt („Fett“, „Kursiv“, „Bold“ …); eine eigene Schrift mit
    ähnlichem Namen wie „Garamond Premier Pro“ bleibt dabei.
  - `Design.json` bekommt dafür zwei neue Einträge (`TaskleisteAutomatischAusblenden`,
    `Schriftarten`); ältere Fassungen des Tools lesen die Datei weiterhin und lassen
    die neuen Einträge aus.
- **Desktop-Symbole ohne Benutzerprofil: die Verknüpfungen selbst kommen mit.** Der Punkt
  merkte sich bisher nur, *wo* jedes Symbol liegt. Die Symbole selbst sind Dateien und
  Verknüpfungen im Desktop-Ordner und kamen nur mit dem Benutzerprofil zurück – ohne
  Profil gab es auf dem neuen Rechner nichts anzuordnen. Jetzt prüft das Tool, ob der
  Desktop in diesem Lauf mitgesichert wird (Profil angehakt, Desktop nicht in einem
  ausgelassenen Cloud-Ordner). Wenn nicht, steht das im Protokoll, und die Verknüpfungen
  (`.lnk`, `.url`) werden nach `Desktop-Symbole\Desktop` gesichert. **Ordner und Dateien**
  auf dem Desktop nicht – die sichert nur die Profilsicherung (ein Test-Desktop hatte
  121 GB in 20.000 Dateien); das Protokoll nennt sie. Eine Warnung sagt, dass ein Teil
  der Symbole nach der Wiederherstellung nicht funktionieren kann, weil die Daten aus dem
  Benutzerprofil fehlen, und nennt die Verknüpfungen auf Daten im Profil – nicht die auf
  Programme, auch nicht auf nur für den Benutzer installierte wie Discord oder Spotify.
  Zeigt keine Verknüpfung auf Daten im Profil, ist das nur ein Hinweis, keine Warnung.
  Beim Wiederherstellen kommen fehlende Verknüpfungen vor dem Anordnen auf den Desktop,
  vorhandene bleiben unangetastet. Verknüpfungen auf noch nicht installierte Programme
  nennt ein Hinweis, Verknüpfungen auf fehlende Daten eine Warnung; Ordner oder Dateien
  vom alten Desktop, die nicht in der Sicherung sind, werden eigens genannt. Die
  Verknüpfungen auf dem Desktop verweisen danach nicht mehr auf den alten PC. Fehlte ihr
  Ziel (Programm noch nicht installiert), fragte Windows beim Doppelklick den alten PC im
  Netzwerk und wollte Anmeldedaten („Netzwerkanmeldeinformationen eingeben …
  TINNITUS-PC“). Eine echte Verknüpfung von Spotify zeigte den Grund: Neben dem lokalen
  Pfad hatte Windows den Netzwerkpfad `\\TINNITUS-PC\Users` gespeichert, weil `C:\Users`
  dort freigegeben war – daher nur Programme unter AppData (Spotify, Discord), nicht die
  unter `C:\Program Files`. Das Tool entfernt den Verweis auf den alten PC (den PC der
  Sicherung) – den Netzwerkpfad, wenn die Verknüpfung ihr Ziel auch anders kennt, und den
  Eintrag für die Verknüpfungsverfolgung. Verweise auf andere Rechner wie ein NAS bleiben,
  Windows braucht sie für Netzlaufwerke. Das gilt für die zurückgelegten Verknüpfungen
  und für die, die schon auf dem Desktop liegen (frühere Wiederherstellung, mit dem
  Benutzerprofil gekommen). Das Ziel bleibt, nach der Installation des Programms
  funktioniert die Verknüpfung. Nennt eine Verknüpfung den alten PC danach noch
  irgendwo, sagt das Protokoll, in welchem Teil der Datei – zur Fehlersuche. Schon beim
  Start fragt ein Fenster
  nach – wie beim Akkubetrieb: Was passiert, was danach nicht funktioniert, „Trotzdem
  fortfahren?“. Mit „Nein“ startet nichts, und das Protokoll sagt, was zu tun ist.

### Behoben

- **WLAN-Export scheiterte bei einem Leerzeichen im Sicherungspfad.** Lag die Sicherung
  etwa unter `E:\Neuer Ordner\…`, brach netsh mit „Die Syntax für den Dateinamen,
  Verzeichnisnamen oder die Datenträgerbezeichnung ist falsch“ ab – obwohl der Pfad in
  Anführungszeichen stand. Von Hand in einen Ordner ohne Leerzeichen klappte derselbe
  Befehl. Jetzt exportiert netsh in einen eigenen Arbeitsordner ohne Leerzeichen unter
  `C:\Windows\Temp`, das Tool kopiert die Profile danach in die Sicherung. Beim Import
  ebenso: netsh liest eine Kopie mit schlichtem Namen statt der Datei im Sicherungspfad.
  Der Arbeitsordner wird danach sofort gelöscht, denn die Profile enthalten die
  WLAN-Schlüssel im Klartext.
- **Englische Oberfläche: letzte deutsche Reste.** Zwei Warnungen (Ordner-Dialog lässt sich
  nicht öffnen; eine Richtlinie gibt den Hintergrund vor) begannen auch auf Englisch mit
  „[WARNUNG]“, und das Protokoll zeigte „Running action Backup-Laufwerk“. Jetzt „[WARNING]“
  und englische Aktionsnamen (`Backup-DriveFolders`, `Restore-DriveFolders`).
- **Protokoll in der eingestellten Sprache.** Die Zeile zu jeder Aktion zeigte den internen
  Schlüssel („--- Führe Aktion Backup-User aus ---“), jetzt den Namen in der eingestellten
  Sprache („--- Führe Aktion aus: Windows Benutzerprofil ---“ bzw. „--- Running action:
  Windows user profile ---“). Die Gruppen der Design-Einstellungen erschienen auch im
  englischen Protokoll deutsch („12 values: Farben, Akzentfarbe …“) – jetzt „colors,
  accent color …“. In `Design.json` bleiben sie deutsch gespeichert, wie bisher.

### Geändert

- **Update-Prüfung kennt Vorabversionen.** Eine Beta trägt ihre Endung in der Nummer
  (`1.3.5-beta.1`, in der Titelleiste *1.3.5 Beta 1*) und gilt als älter als die fertige
  Version: Sobald 1.3.5 erscheint, bietet die Beta sie beim Start an. Vorher konnte der
  Vergleich eine solche Nummer gar nicht lesen – eine Beta hätte nie ein Update bekommen.
  Bereits eingesetzte Programme bekommen eine Beta nicht angeboten.
- **Hauptfenster ohne Rollbalken, auch mit grüner Speicherzeile und Fortschritt:** Bei
  1200x720 brauchte die linke Spalte einen Rollbalken, sobald die Speicherzeile erschien
  (16 px zu hoch), und während eines Laufs noch mehr (67 px). Das Fenster bleibt gleich
  groß. Stattdessen steht der Fortschritt während des Laufs an der Stelle des Start-Knopfs
  (der dann ohnehin gesperrt ist), genauso hoch wie der Knopf. Abstände und Speicherzeile
  sind etwas knapper. Eine GUI-Prüfung stellt das für Sichern und Wiederherstellen, auf
  Deutsch und Englisch, mit langer Warnzeile und Fortschritt sicher.
- **Genauere Namen in der Kachel „Design & Desktop“:** *Design & Schriften* (vorher
  *Design*), *Desktop-Symbole + Taskleiste* (vorher *Symbole + Taskleiste*) und
  *Desktop-Foto* (vorher *Screenshot*). Die drei Punkte stehen jetzt fest in zwei
  Zeilen, bündig mit der rechten Spalte – wie *AppData* und *Cloud-Anbieter* beim
  Benutzerprofil – und springen beim Wechsel zwischen Sichern und Wiederherstellen
  nicht mehr.
- **Avalonia 12.2.0** (vorher 12.1.6) für die Oberfläche, auch `Avalonia.Headless` in den
  GUI-Prüfungen. Die neue Codeprüfung von Avalonia (AVA2003) fand dort eine Typumwandlung
  ohne Prüfung – jetzt mit Prüfung. Die Abdeckungsmessung der GUI-Prüfungen lässt den aus
  den `.axaml`-Dateien erzeugten Code aus: Avalonia 12.2 gibt einer Hilfsklasse darin einen
  Namen mit Steuerzeichen, an dem der XML-Bericht von coverlet scheiterte.

### Intern

- **Vorabversionen veröffentlichen.** Ein Etikett wie `1.3.5-beta.1` (gleich `<Version>`
  in der `.csproj`) erzeugt eine Veröffentlichung, die als *Vorabversion* markiert ist,
  mit einem Hinweis im Text. `update.json` bleibt dabei unverändert – die eingesetzten
  Programme bekommen die Beta nicht angeboten. Beschrieben in `docs/RELEASING.md`.
  Über *Run workflow* (ohne Etikett) setzt der Workflow das Etikett jetzt an den
  gebauten Commit – vorher immer an den Standardzweig, auch wenn ein anderer Zweig
  gewählt war.
- **Deutsche Namen im Quelltext nur noch, wo sie nötig sind.** Die Ordner- und Dateinamen
  einer Sicherung (`Benutzerprofil`, `WLAN-Profile`, `Drucker`, `Hintergrundbild`, die
  Protokolldateien …) bleiben deutsch – sonst ließen sich ältere Sicherungen nicht mehr
  lesen. Sie stehen jetzt gesammelt in `Services/BackupFolders.cs` statt als lose Literale
  in ViewModel und Diensten. Alles andere ist englisch; jeder angezeigte Text kommt über
  `Tr(deutsch, englisch)` in beiden Sprachen. Zwei neue Prüfungen sichern das ab: Die
  Sicherungsnamen tauchen außerhalb von `BackupFolders.cs` nicht mehr als Ordner- oder
  Dateiname auf, und nach Deutsch → Englisch → Deutsch steht jede Beschriftung wieder
  genau auf Deutsch da. Die Beschriftung „Log: an/aus“ wird jetzt immer in der aktuellen
  Sprache berechnet statt mit einem deutschen Startwert. Ebenso als benannte Konstanten
  mit englischem Namen: die gespeicherten Gruppen der Design-Werte (`DesignGroups`, mit
  Übersetzung fürs Protokoll) und die Arten des Hintergrunds („Bild“, „Volltonfarbe“).
- **Abwärtskompatibilität mit 1.3.0 geprüft und abgesichert.** Der Code von 1.3.0 liest
  eine Sicherung dieser Version vollständig (Design, Desktop-Symbole, Profil, Erkennung
  als Sicherung) und umgekehrt. Eine `Design.json`, wie 1.3.0 sie schreibt, liegt jetzt
  als feste Vorlage in den Prüfungen; dazu prüfen sie, dass eine neue `Design.json` jeden
  Schlüssel behält, den 1.3.0 liest, und dass sich kein Ordner- oder Dateiname der
  Sicherung geändert hat.

---

## [1.3.0] - 2026-11-29

Diese Version wertet echte Protokolle eines Umzugs von Windows 10 auf Windows 11 aus:
Drucker, winget und Taskleiste sagen jetzt genau, was geklappt hat, was fehlt und was
hilft – statt pauschal „fehlgeschlagen“ oder „wiederhergestellt“. Mit englischer
Oberfläche sind Protokoll, Fehlermeldungen und Protokolldatei durchgehend englisch.
Unter der Haube ist der Quelltext komplett englisch benannt und kommentiert.
**Sicherungen bleiben dabei in beide Richtungen kompatibel:** Was 1.2.8 gesichert hat,
stellt 1.3.0 wieder her, und umgekehrt.

### Behoben

- **Drucker: Teilerfolg statt „fehlgeschlagen“.** PrintBrm meldet einzelne Drucker
  oder Treiber, die es nicht zurückschreiben kann, und endet trotzdem mit 0. Das Tool
  meldete dann die ganze Wiederherstellung als „fehlgeschlagen“ – mit Fortschrittsbalken
  in der Zeile und nach zwei Fehlern abgeschnitten, obwohl 8 von 12 Druckern zurück
  waren. Jetzt steht da, wie viele Drucker, Treiber und Anschlüsse zurück sind, welche
  fehlen und warum, und was hilft: Bei 0x80070bb8 (Druckmonitor unbekannt) gehört der
  Treiber zu einem Programm mit eigenem Druckanschluss (Fax- oder Mail-Software), das
  zuerst installiert sein muss. Der Drucker der alten App „OneNote for Windows 10“
  lässt sich grundsätzlich nicht übertragen und erscheint nur noch als Hinweis. Die
  PrintBrm-Ausgabe im Protokoll ist ohne Fortschrittsbalken.
- **winget: ein Programm nicht gleich als Fehler, wenn winget kurz nicht startet.**
  Mitten in einem Import ließ sich winget für ein Programm nicht starten („Das System
  kann auf die Datei nicht zugreifen“), das nächste ging wieder – vermutlich
  aktualisierte sich der App-Installer gerade im Hintergrund. Jetzt wartet das Tool
  kurz und versucht es noch einmal.
- **winget: Prüfsummenfehler erklärt.** Bei 0x8A150011 („Installer hash does not
  match“, z. B. bei Microsoft.Office) steht jetzt dabei, was los ist: Der Hersteller hat
  die Setup-Datei geändert, der winget-Katalog kennt noch die alte Prüfsumme. Später
  noch einmal versuchen oder von der Seite des Herstellers installieren.
- **Taskleiste: ehrlichere Meldungen.** Fehlende Programme wurden zweimal gewarnt (vor
  und nach dem Neustart des Explorers), danach hieß es „8 Verknüpfungen
  wiederhergestellt“, obwohl die Taskleiste 2 davon zeigte. Jetzt kommt die Warnung
  einmal, und die Erfolgsmeldung nennt, wie viele sichtbar sind. Angeheftete
  Windows-Programme, die es unter Windows 11 nicht mehr gibt – etwa das alte
  `SnippingTool.exe` –, bekommen einen eigenen Hinweis: Eine Installation hilft da
  nicht, die neue App muss von Hand angeheftet werden.
- **Protokolldatei ohne Fortschrittszeilen.** Die Prozentzeilen von robocopy („0%“,
  „100%“) waren fast die Hälfte der Protokolldatei. Im Fenster erscheinen sie weiter,
  in der Datei nicht mehr.
- „1 virtueller Desktop“ bzw. „3 virtuelle Desktops hatten“ statt „3 virtuelle(r)
  Desktop(s) hatte(n)“.
- **Englische Oberfläche: „[FEHLER]“ in der Protokolldatei.** In der Übersicht oben in
  der Protokolldatei stand vor einer fehlgeschlagenen Aktion auch auf Englisch
  „[FEHLER]“ – jetzt „[ERROR]“.
- **Desktop-Symbole direkt nach einem Neustart des Explorers.** War die Taskleiste
  schon wieder da, der Desktop aber noch nicht (nach der Anmeldung oder direkt nach
  dem Neustart für die Taskleiste), brach das Lesen der Symbole sofort mit „Kein
  Explorer-Desktop gefunden“ ab. Jetzt wartet das Tool bis zu 20 Sekunden auf den
  Desktop.
- **Englische Oberfläche: „[HINWEIS]“ im Protokoll.** Beim Einschalten des
  detaillierten Logs stand die Zeile auch auf Englisch mit „[HINWEIS]“ davor – jetzt
  „[NOTE]“.
- **Englische Oberfläche: Fehlerdetails auf Deutsch.** Scheiterte etwas, stand der
  Grund auch in einer englischen Protokollzeile auf Deutsch – etwa „Zeitüberschreitung“,
  „Prüfsumme stimmt nicht“, „Kein Explorer-Desktop gefunden“ oder „Tool läuft unter
  einem anderen Konto“. Alle diese Texte gibt es jetzt in beiden Sprachen, ebenso die
  Feldnamen im Absturzbericht. Das Austauschskript der Selbstaktualisierung ist intern
  englisch kommentiert.

### Intern

- Alle Funktionen tragen englische Namen, alle Kommentare im Quelltext sind englisch.
  Am Verhalten ändert das nichts: Abgesehen von den Namen ist der Code Zeichen für
  Zeichen derselbe, Texte der Oberfläche eingeschlossen.
- Dateien mit deutschem Namen heißen jetzt englisch, samt dem Typ darin – etwa
  `Services/Taskbar.cs`, `Views/FolderSelectionDialog.cs`, `tests/WingetFake/`,
  `tools/coverage.py`, `docs/RELEASING.md`. Unverändert bleiben die Ordner- und
  Dateinamen in einer Sicherung (`Benutzerprofil`, `C-Ordner`, `Design.json`,
  `Taskleiste.json` …) – ältere Sicherungen lassen sich weiter wiederherstellen.
- Auch die übrigen deutschen Bezeichner sind englisch: Typen wie `DesignEntry`,
  `WallpaperSetting` oder `BackupItem`, Eigenschaften, Felder, Konstanten, Enum-Werte,
  Tupel-Feldnamen, Parameter und lokale Variablen und der Namespace der Prüfhilfen
  (`DaSiTesting`). Was eine Sicherung
  als JSON speichert, behält per `[JsonPropertyName]` seine bisherigen Namen
  (`Rechner`, `Erstellt`, `Symbole`, `Anzeige` …). Eine neue Prüfung liest dazu
  Sicherungsdateien von 1.2.8 und verlangt, dass sie Zeichen für Zeichen gleich
  zurückgeschrieben werden. Sicherungen bleiben so in beide Richtungen lesbar: alte
  mit der neuen Version, neue mit älteren Versionen.
- Die Entwicklerwerkzeuge melden sich auf Englisch: `build.ps1`, `tools/coverage.py`
  (Schalter jetzt `--strict`), `tools/write-update-json.py` (`--file`, `--date`) und
  die Workflows samt Job-Namen (`build`, `firefox-real` …). Der Workflow zum
  Veröffentlichen heißt in GitHub jetzt *Release*, sein Eingabefeld *Version number*.
  Die Umschalter der echten Tests heißen `DASI_ONLY` und `DASI_BACKUP`.
- Die Prüfprogramme melden sich auf Englisch: alle Beschriftungen, Abschnitte und
  Konsolenzeilen, am Ende `Result: … passed, 0 failed.` Erwartete Meldungen des
  Programms prüfen sie weiterhin im Wortlaut, deutsch wie englisch.
- Auch interne Namen, die niemand zu sehen bekommt, sind englisch: das Austauschskript
  der Selbstaktualisierung (`swap.cmd`), die Kennwörter in den erzeugten
  PowerShell-Skripten (`DASI-INSTALLED` …) und die Endungen von Zwischendateien.
- **Ausführlichere Veröffentlichungen.** Auf der Seite einer Veröffentlichung steht
  jetzt der ganze Abschnitt aus diesem CHANGELOG, dazu der Download mit Prüfsumme;
  bisher war dort nur der Titel des Pull Requests zu sehen. `tools/release-notes.py`
  baut den Text, der Release-Workflow bricht ab, wenn der Abschnitt fehlt.

---

## [1.2.8] - 2026-11-27

### Neu

- **Ordner unter C:\\ sichern.** Eigene Ordner direkt auf dem Systemlaufwerk
  (`C:\Daten`, `C:\Scans`, der Export einer Branchensoftware …) gehören jetzt mit in
  die Sicherung. Beim Anhaken der Kachel erscheint eine Auswahlliste wie bei Winget,
  mit der Größe jedes Ordners und der Summe der Wahl. **Übernehmen** merkt die Ordner
  nur vor; gesichert bzw. zurückgeschrieben wird erst mit *Ausgewählte Aktionen
  starten*. Ein Knopf in der Kachel zeigt die Zahl (*2 Ordner …*) und öffnet die Liste
  zum Ändern; die Speicherprüfung rechnet die Ordner mit. Der Haken **Windows-Standardordner
  ausblenden** steht von Anfang an: `Windows`, `Program Files`, `ProgramData`,
  `Users`, `PerfLogs`, `Recovery`, `$Recycle.Bin`, `XboxGames` & Co. erscheinen erst ohne ihn.
  Verknüpfungen und der Ordner der Sicherung selbst erscheinen nie. Gesichert wird
  nach `C-Ordner\<Name>`; beim Wiederherstellen wird ein vorhandener Ordner ergänzt,
  neuere Dateien dort bleiben. Die Oberfläche ist dadurch nicht größer geworden.

### Behoben

- **Firefox nach der Wiederherstellung mit leerem Profil.** Das Profil war
  vollständig zurückgeschrieben, Firefox legte trotzdem ein neues, leeres
  „default-release“ an; erst nach Löschen von Hand mit `firefox -P` waren die Daten
  da. Ursache: Seit Firefox 67 hat jede Installation ihr eigenes Standardprofil, in
  `profiles.ini` unter `[Install<Schlüssel>]` – der Schlüssel ist aus dem
  Installationsordner berechnet. Auf dem alten PC lief das 32-Bit-Firefox aus
  `C:\Program Files (x86)\Mozilla Firefox` (Schlüssel `E7CF176E110C211B`), winget
  installierte auf dem neuen das 64-Bit-Firefox nach `C:\Program Files\Mozilla Firefox`
  (`308046B0AF4A39CB`). Das zurückgeschriebene Profil gehörte gesperrt der alten
  Installation. Jetzt trägt das Tool nach dem Zurückschreiben das Profil, das auf dem
  alten PC lief, als Standard jeder Firefox-Installation dieses PCs ein
  (`profiles.ini` und `installs.ini`), dazu als allgemeinen Standard: Findet sich
  keine Installation, übernimmt Firefox es beim ersten Start. Das Protokoll nennt
  Profil, neuen und alten Ordner. Gilt ebenso für Thunderbird. Geprüft mit dem echten
  Firefox des Windows-Läufers – samt Gegenprobe: ohne die Anpassung legt er wie beim
  Anwender ein neues Profil an.
- **Firefox/Thunderbird lehnen ein Profil einer neueren Hauptversion ab** und legen
  ein neues, leeres an („Sie haben eine ältere Version gestartet“) – etwa wenn hier ESR
  statt der normalen Fassung liegt oder winget die neue Hauptversion erst Tage nach dem
  Update auf dem alten PC liefert. Das Tool vergleicht jetzt die Fassung aus
  `compatibility.ini` mit der installierten (`application.ini`) und meldet diesen Fall
  als Fehler mit der Abhilfe, das Programm zu aktualisieren. Innerhalb derselben
  Hauptversion (146.0.1 gegen 146.0) nimmt Firefox das Profil – in der CI mit dem
  echten Firefox geprüft.
- **Firefox ESR auf dem alten PC: hier die aktuelle Fassung.** Der Winget-Import
  installierte bisher, was auf dem alten PC lief – also Firefox ESR, womöglich neben
  der aktuellen Fassung, die die Firefox-Wiederherstellung schon installiert hatte:
  zwei Firefox mit zwei Profilen. Jetzt wird aus `Mozilla.Firefox.ESR(.de)` beim
  Import `Mozilla.Firefox(.de)`, und zwar nur einmal; das Protokoll sagt es. Der
  übliche Umzug – ESR und/oder 32 Bit auf dem alten, die aktuelle 64-Bit-Fassung auf
  dem neuen PC – ist damit durchgängig geprüft, in der CI mit echten Installationen:
  Firefox ESR (32 Bit) installieren, Profil anlegen lassen, sichern, ESR
  deinstallieren, mit dem aktuellen Firefox (64 Bit) wiederherstellen – er öffnet das
  Profil vom alten PC, legt kein leeres an. Gegenprobe: ohne die Anpassung legt er
  wie beim Anwender „default-release“ an.
- **Firefox unnötig per winget neu installiert.** Ob ein Programm installiert ist,
  las das Tool nur aus „App Paths“. Diesen Eintrag teilen sich parallele
  Installationen: Deinstalliert man Firefox ESR (32 Bit) neben der aktuellen Fassung,
  verschwindet er – Firefox 64 Bit ist aber noch da. Für Firefox und Thunderbird sieht
  das Tool jetzt zusätzlich in den Programmordnern nach.
- **Pfade des alten Benutzers in `prefs.js`.** Hieß der Benutzer auf dem alten PC
  anders, zeigten Download-, Cache- und Mailordner sowie Startseiten aus dem Profil
  (`file:///C:/Users/…`) ins Leere. Sie werden jetzt auf das gewählte Profil
  umgestellt – nur ganze Ordnernamen, Kommentare bleiben.
- **Thunderbird: Mails außerhalb des Profils fehlten in der Sicherung.** Liegt der
  Ordner eines Kontos woanders (Konten-Einstellungen › Server-Einstellungen ›
  Lokaler Ordner, etwa `D:\Mail`), sichert das Tool ihn jetzt mit
  (`Thunderbird-Extern`) und schreibt ihn an seinen Ort zurück; gibt es das
  Laufwerk dort nicht, in den Profilordner, samt Anpassung in `prefs.js`. Liegt er im
  Benutzerprofil, sagt das Protokoll, dass ihn der Punkt Benutzerprofil sichert.
  In der CI mit echtem Thunderbird geprüft: Thunderbird 32 Bit mit zwei Konten (eins
  mit Mailordner unter `C:\DaSi-Mail`) sichern, 32 Bit deinstallieren, 64 Bit
  installieren, wiederherstellen – Thunderbird 64 Bit öffnet das alte Profil, lädt
  beide Konten, die Mails sind da. (Anders als Firefox übernimmt Thunderbird das
  Profil einer anderen Installation übrigens auch von selbst.)
  MozBackup macht das ebenso; sein Quelltext war die Anregung für diese Punkte.
- **Taskleiste leer, Protokoll meldete Erfolg** (Windows 10 22H2 → Windows 11).
  Das Tool hatte nach dem Zurückschreiben nicht nachgesehen, was Windows daraus
  macht. Jeder angeheftete Eintrag in `Taskband\Favorites` trägt eine App-Kennung
  (AppUserModelID), über die die Taskleiste ihn einem Programm zuordnet. In der
  Sicherung des Anwenders trug Firefox die Kennung des 32-Bit-Firefox
  (`E7CF176E110C211B`), winget hatte das 64-Bit-Firefox installiert
  (`308046B0AF4A39CB`); die übrigen Einträge gehörten zu Programmen, die noch nicht
  installiert waren, und zum alten Snipping Tool, das es unter Windows 11 so nicht
  mehr gibt. Windows Server 2025 zeigt solche Einträge trotzdem an (geprüft); ob
  Windows 11 sie ausblendet, sagt künftig das Protokoll. Jetzt:
  - **Kennungen anpassen:** Firefox und Thunderbird bekommen die Kennung ihrer
    Installation auf diesem PC, Programme ohne eigene Kennung
    (`{Program Files (x86)}\…\programm.exe`) die des Programme-Ordners, in dem sie
    hier liegen. Ersetzt werden nur gleich lange Kennungen, die Einträge bleiben
    sonst unangetastet.
  - **Verknüpfungen umstellen:** Zeigt eine angeheftete Verknüpfung auf ein
    Programm, das hier woanders liegt – 64 statt 32 Bit wie Firefox, oder ein
    anderer Ort laut Windows (`App Paths`, etwa Excel) –, stellt das Tool sie um,
    samt Symbol, Arbeitsordner und App-Kennung. Programme, die es hier (noch) nicht
    gibt, nennt das Protokoll.
  - **Nachsehen:** Nach dem Neustart des Explorers prüft das Tool, ob Windows die
    Einträge behalten hat (sonst ein zweiter Versuch), und liest über UI Automation,
    welche Programme die Taskleiste tatsächlich zeigt – sprachunabhängig über ihre
    App-Kennung. Fehlt das Symbol eines Programms, das hier installiert ist, steht
    ein Fehler mit Abhilfe im Protokoll statt „[ERFOLG]“; fehlt das Programm selbst
    noch, ein Hinweis, den Punkt nach der Installation erneut auszuführen.

### Geändert

- **Design und Desktop-Layout sind eine Kachel: „Design & Desktop“.** Statt zwei
  Kacheln eine über die volle Breite, rechts darin die Teile **Design**,
  **Symbole + Taskleiste** und **Screenshot**. Beim Sichern sind Design und Symbole
  vorgewählt; Symbole und Screenshot gehen jetzt auch zusammen (bisher entweder –
  oder). Kachel und Teile hängen zusammen: Wer einen Teil anhakt, hakt die Kachel mit
  an; wer den letzten abhakt, hakt sie ab; die Kachel selbst angehakt wählt die
  Vorgabe. Beim Wiederherstellen ist vorgewählt, was die Sicherung enthält. Die Ordner
  in der Sicherung sind dieselben – Sicherungen älterer Versionen lassen sich
  wiederherstellen wie bisher.
- **Die Protokolldatei enthält den ganzen Ablauf.** In
  `Sicherung-Protokoll_…`/`Wiederherstellung-Protokoll_…` stand bisher nur die Bilanz
  (welche Aktion OK oder FEHLER war). Jetzt folgt darunter das vollständige Protokoll
  des Durchgangs – für die Fehlersuche nach einer Wiederherstellung.

---

## [1.2.7] - 2026-11-22

### Neu

- **Taskleisten-Symbole.** Die Option *Symbolpositionen* der Kachel *Desktop-Layout*
  heißt jetzt **Symbole + Taskleiste**. Sie sichert zusätzlich die an die Taskleiste
  angehefteten Symbole: die Verknüpfungen aus `User Pinned\TaskBar` und ihre
  Reihenfolge samt angehefteter Store-Apps (Registry-Schlüssel `Taskband`). Abgelegt
  wird das unter `Desktop-Symbole\Taskleiste\`. Beim Wiederherstellen heftet das Tool
  sie wieder an und startet dafür den Explorer kurz neu, denn er liest die Taskleiste
  nur beim Start. Erst danach setzt es die Desktop-Symbole an ihre Stelle. Windows
  startet die Shell normalerweise selbst wieder. Tut es das nicht, startet das Tool sie.

- **„Design sichern / wiederherstellen“ statt „Hintergrundbild“.** Der Punkt sichert
  weiterhin den Hintergrund (Bild oder Volltonfarbe). Dazu kommen die
  Design-Einstellungen von Windows (*Personalisierung*). Alles liegt in **einem**
  Ordner `Design`: `Design.json` mit Hintergrund und Einstellungen, bei einem Bild
  die Bilddatei daneben. Sicherungen im alten Format (Ordner `Hintergrundbild`)
  lassen sich weiter wiederherstellen. Eine Sicherung im neuen Format können
  Fassungen bis 1.2.6 nicht mehr zurückschreiben. Gesichert werden:
  - *Hell/Dunkel* für Windows und für Apps, *Transparenzeffekte*;
  - *Akzentfarbe*: die Farbe selbst, „automatisch aus dem Hintergrund“ und ob sie
    auf Start, Taskleiste und Titelleisten erscheint;
  - *Mauszeiger*: Schema, Größe und die einzelnen Zeiger. Zeiger aus einem eigenen
    Schema, deren Datei es auf dem neuen Rechner nicht gibt, werden ausgelassen;
  - *Taskleiste*: Ausrichtung, Suche, Taskansicht, Gruppieren, mehrere Bildschirme;
  - *Start*: Layout, zuletzt geöffnete Elemente und Empfehlungen.

  Gesichert wird eine feste Liste, nicht der ganze Registry-Zweig. Daneben liegen
  rechnergebundene Werte (Bildschirmpositionen, Kennungen), und manche Werte schützt
  Windows inzwischen (Widgets-Knopf). Gelesen und gesetzt wird beim angemeldeten
  Benutzer, auch wenn das Tool unter einem anderen Admin-Konto läuft. Ist ein
  anderes Profil gewählt als das des angemeldeten Benutzers, bleibt das Design mit
  einer Fehlermeldung außen vor. Hell/Dunkel und Transparenz gelten sofort, die Akzentfarbe auf
  Titelleisten und Taskleiste teils erst nach dem nächsten Anmelden. Das Protokoll
  fasst zusammen, was gesichert bzw. übernommen wurde, etwa „Windows dunkel, Apps
  dunkel, Transparenz an, Akzentfarbe #0063B1, Taskleiste links“. Ältere Sicherungen
  mit nur dem Hintergrund lassen sich weiter wiederherstellen.

- **Volltonfarbe als Hintergrund.** Ist unter *Personalisierung > Hintergrund*
  statt eines Bildes eine Volltonfarbe eingestellt, sichert das Tool jetzt die Farbe.
  Bisher meldete es nur „kein aktuelles Hintergrundbild gefunden“. Beim
  Wiederherstellen setzt es die Farbe wieder, sofort sichtbar und dauerhaft, und die
  Einstellungen-App zeigt wieder „Volltonfarbe“. Im Protokoll steht die Farbe als
  RGB-Wert und Hexcode, etwa `RGB 0, 99, 177 (#0063B1)`.
- **Hintergrundbild samt Darstellung.** Zum Bild werden jetzt auch *Füllen*,
  *Anpassen*, *Strecken*, *Kacheln* usw. und die Randfarbe gesichert und
  wiederhergestellt. Bei einer Diashow oder Windows-Blickpunkt ohne festes Bild sagt
  das Protokoll das jetzt ausdrücklich.

- **WLAN-Profile nur, wenn der PC WLAN hat.** Ohne WLAN-Adapter (oder mit
  deaktiviertem) ist der Punkt jetzt ausgegraut, wie die übrigen Kacheln, die nichts
  zu tun hätten. Der Tooltip nennt den Grund. Beim Wiederherstellen ist er nur frei,
  wenn die Sicherung WLAN-Profile enthält und dieser PC einen Adapter hat, in den sie
  sich einspielen lassen. Bisher scheiterte `netsh wlan` erst während des Laufs.

### Behoben

- **„Log: aus“ in englischer Umgebung.** Startete das Tool auf einem englischen
  Windows, stand auf dem Knopf für das ausführliche Protokoll „Log: aus“ statt
  „Log: off“ – bis die Sprache einmal gewechselt wurde. Aufgefallen beim
  Aufnehmen der README-Bilder.

- **Drucker wiederherstellen meldete Erfolg, obwohl PrintBrm scheiterte.**
  PrintBrm endet auch bei manchem Fehlschlag mit dem Rückgabewert 0 – etwa bei
  einer unbrauchbaren Sicherungsdatei („The following error occurred:
  0x80070057. The parameter is incorrect.“). Das Tool schrieb dann „[ERFOLG]
  Drucker wiederhergestellt“ ins Protokoll und in die Bilanz. Jetzt zählt auch
  der Fehlercode in der Ausgabe von PrintBrm; das Protokoll nennt ihn samt
  Erklärung. Aufgefallen durch die neue Prüfung des Sicherungsdienstes.

- **Hintergrund nach einem Neustart wieder schwarz bzw. weg.** Nach dem
  Wiederherstellen war der Hintergrund zu sehen. Nach einem Neustart von Windows
  bzw. der nächsten Anmeldung war er schwarz bzw. wieder der alte. Der
  Explorer-Neustart für die Taskleiste ist es nicht: Er liest den Hintergrund
  nicht neu ein, das ist unter Windows geprüft. Ursachen und Abhilfe:
  - **Hauptursache: der Designdienst von Windows.** Er hält das aktuelle Design im
    Speicher und schreibt es beim Neustart des Explorers und beim Abmelden zurück,
    in die Registry und in `Custom.theme`. In einer Windows-11-VM schrieb das Tool
    genau dieselben Werte wie die Einstellungen-App, belegt per Vergleich der
    Registry vorher und nachher. Trotzdem war die Farbe nach dem Explorer-Neustart
    wieder `0 0 0`: Die Einstellungen-App ändert das Design im Dienst, das Tool
    änderte nur die Dateien. Jetzt lässt das Tool **Windows selbst das Design
    anwenden**, wie bei einem Doppelklick auf eine `.theme`-Datei:
    - Aus der aktuellen Design-Datei baut es `DaSi-Wiederherstellung-<Zeitpunkt>.theme`
      mit Hintergrund, Hell/Dunkel, Akzentfarbe und Mauszeigern aus der Sicherung.
      Sie ist danach unter *Personalisierung > Designs* auswählbar. Jede Anwendung
      bekommt einen eigenen Namen, denn ein schon aktives Design wendet Windows nicht
      noch einmal an. Frühere DaSi-Designs räumt das Tool danach weg.
    - Angewendet wird sie als der angemeldete Benutzer: Eine kurzlebige geplante
      Aufgabe startet `explorer.exe` mit der Datei, wie in CLInstall. Das gilt auch,
      wenn das Tool unter einem anderen Konto läuft (Administratorschutz „ADMIN_…“
      oder fremde Anmeldedaten).
    - Bei einer Volltonfarbe bleibt in der Datei ein Bild eingetragen, wie bei der
      Einstellungen-App. Ein leeres oder ein Blickpunkt-Bild deutet Windows 11 als
      Windows-Blickpunkt. Danach schaltet das Tool auf die Farbe um, über dieselbe
      Schnittstelle wie die Einstellungen-App (`IDesktopWallpaper`).
    - Erst danach trägt es die übrigen Einstellungen ein. Hätten Hell/Dunkel vorher
      schon in der Registry gestanden, sähe Windows keinen Wechsel und sagte den
      Fenstern nicht Bescheid.
    - Klappt das Anwenden nicht, setzt das Tool alles wie bisher direkt und sagt im
      Protokoll, dass der alte Hintergrund nach einem Neustart zurückkommen kann.
  - **Explorer-Neustart vor dem Design.** In einer Windows-11-VM (Canary) holt ein
    hart beendeter Explorer beim Start den zuletzt von ihm gespeicherten
    Hintergrund zurück. Das gilt auch für eine über die Einstellungen gewählte
    Farbe. Das Tool beendet den Explorer für die Taskleiste. Beim Wiederherstellen
    kommen *Symbole + Taskleiste* deshalb jetzt vor dem Design dran, danach wird der
    Explorer nicht mehr neu gestartet. Setzt ein Explorer-Neustart den Hintergrund
    trotzdem zurück, wendet das Tool das Design erneut über Windows an, auch ohne
    Design-Wiederherstellung im selben Lauf.
  - **Die Design-Datei von Windows.** Windows führt das aktuelle
    Design zusätzlich in einer Datei, meist `…\AppData\Local\Microsoft\Windows\Themes\Custom.theme`.
    Beim Anmelden übernimmt es Werte daraus wieder in die Registry. In einer
    Windows-11-VM stand dort `Background=0 0 0`: Die wiederhergestellte Volltonfarbe
    war vor dem Neustart da, danach wieder schwarz. Eine über die Einstellungen
    gewählte Farbe blieb erhalten, denn die Einstellungen-App schreibt auch in diese
    Datei. Jetzt trägt das Tool dort ebenfalls ein, was es setzt:
    - beim Hintergrund das Bild samt Darstellung bzw. die Volltonfarbe (das Bild
      bleibt dabei stehen, wie bei der Einstellungen-App), und eine Diashow fällt weg;
    - bei den Design-Einstellungen Hell/Dunkel, Akzentfarbe, „automatisch“ und die
      Mauszeiger, soweit die Datei sie führt.

    Die Kodierung der Datei (meist UTF-16) bleibt erhalten, geschrieben wird über
    eine Zwischendatei. Angefasst wird nur eine Datei im Profil des Benutzers, nie
    ein Windows-Design unter `C:\Windows`.
  - Das Tool trug den Hintergrund in die Registry des Kontos ein, **unter dem es
    läuft**. Gibt jemand bei der Admin-Abfrage die Daten eines anderen Kontos ein,
    ist das nicht der angemeldete Benutzer. Sofort zu sehen war der Hintergrund
    trotzdem, dauerhaft aber nicht. Jetzt schreibt das Tool Bild, Darstellung, Farbe
    und Art direkt beim angemeldeten Benutzer, wie schon die Design-Einstellungen.
    Den Windows-Aufruf nutzt es nur noch für die sofortige Anzeige. Dazu verwirft es
    Windows' Kopie des alten Hintergrunds in diesem Profil, damit Windows bei der
    nächsten Anmeldung das neue Bild einliest. Danach prüft es,
    ob der Hintergrund wirklich eingetragen ist. Ist er es nicht, meldet das
    Protokoll einen Fehler statt „gesetzt“. Läuft das Tool unter einem anderen Konto,
    steht das als Hinweis im Protokoll. Auch das Sichern liest jetzt beim
    angemeldeten Benutzer und nicht beim Admin-Konto.
  - Windows 11 kann sich für jeden virtuellen Desktop einen eigenen Hintergrund
    merken. Solche Einträge gleicht das Tool jetzt an, damit kein alter Hintergrund
    zurückkommt.
  - Zeigte der alte Rechner ein Bild aus Windows' Zwischenspeicher
    (`Themes\TranscodedWallpaper`, `CachedFiles`), schrieb das Tool es dorthin zurück
    und trug es als Hintergrund ein. Diese Dateien überschreibt bzw. löscht Windows
    selbst. Jetzt wird so ein Bild als `Hintergrundbild.jpg` (passende Endung)
    gesichert und unter *Bilder* abgelegt. Ältere Sicherungen werden beim
    Wiederherstellen genauso behandelt. Ist das eingetragene Bild gelöscht, zeigt
    Windows es aber noch, wird jetzt das gezeigte Bild gesichert.
  - Mauszeiger übernimmt Windows beim fremden Konto erst nach der nächsten Anmeldung.
    Bisher lud es dabei die Zeiger des Admin-Kontos.
  - **Kontrolle danach.** Ein paar Sekunden nach dem Setzen und noch einmal nach dem
    Explorer-Neustart für die Taskleiste sieht das Tool nach, ob Registry und
    Desktop noch zeigen, was gesetzt wurde. Dafür bildet es das Desktop-Fenster
    selbst ab, auch unter anderen Fenstern. Hat Windows den Hintergrund geändert,
    steht im Protokoll, was anders ist und was es sein könnte: eine Richtlinie,
    Windows-Blickpunkt oder eine Diashow. Dann setzt das Tool ihn einmal neu. Eine
    Richtlinie, die den Hintergrund festlegt, meldet es schon vorher als Warnung.
    Unter Windows 11 25H2 und Windows Server geprüft: Hier blieben Volltonfarbe
    und Bild auch nach dem Explorer-Neustart stehen.

- **Chrome war nach der Wiederherstellung leer**, obwohl die Sicherung vollständig
  war. Von Hand bei geschlossenem Chrome in den Profilordner kopiert, war alles da.
  Wahrscheinliche Ursache: Chrome lief während des Kopierens. Der Installer startet
  Chrome nach der Installation manchmal von selbst, ein paar Sekunden später. Dann
  legt Chrome ein frisches Profil an und schreibt beim Beenden „Local State“ und
  „Preferences“ über die zurückgeschriebenen. Für alle Browser und Thunderbird gilt
  jetzt:
  - Nach einer frischen Installation wird kurz abgewartet, ob der Installer das
    Programm startet. Danach wird es beendet, und das Tool **wartet, bis es wirklich
    weg ist**, statt pauschal zwei Sekunden.
  - Startet es während des Kopierens trotzdem, wird es beendet und das Profil
    **noch einmal** zurückgeschrieben.
  - Danach prüft das Tool, ob die Dateien, an denen das Profil hängt (`Local State`,
    `Preferences`, `Bookmarks`, `History`, bei Firefox `profiles.ini`, `prefs.js` …),
    so im Ziel stehen wie in der Sicherung. Das Protokoll nennt die
    wiederhergestellten Profile (`Default, Profile 1`) – oder als Fehler die
    abweichenden Dateien.
  - Lässt sich der Browser nicht beenden, wird das Profil nicht zurückgeschrieben,
    sondern eine Meldung samt Abhilfe ausgegeben.
  - Chrome, das nur für den Benutzer installiert ist, gilt als installiert. Bisher
    wurde dann zusätzlich eine zweite Chrome-Installation für alle Benutzer angestoßen.
- **Profil mit AppData zurückschreiben endete weiter mit „Robocopy Fehlercode: 11“.**
  Das Protokoll mit 1.2.6 zeigte vier Gründe:
  - **Das Tool selbst lief vom Desktop des Zielprofils.** In der Sicherung lag eine
    ältere `WindowsDaSiTool.exe` an derselben Stelle. Sie wird jetzt ausgelassen,
    statt am Ende als Fehler 32 zu scheitern.
  - **30 App-Aliase in `AppData\Local\Microsoft\WindowsApps`** (Fehler 1920). Das
    sind Verweise, die Windows für installierte Apps anlegt, keine Dateien. Sie
    bleiben jetzt beim Sichern und beim Zurückschreiben draußen.
  - **Fehler 1224**: eine Datei, die ein laufendes Programm in den Speicher
    eingeblendet hat. Gilt jetzt wie Fehler 32 als „gesperrt“.
  - **Verschränkte Meldungen.** robocopy kopiert mit 32 Threads gleichzeitig, und
    deren Meldungen schieben sich ineinander. Zeilen landeten dadurch im Protokoll
    statt in der Zusammenfassung. Sie werden jetzt der richtigen Datei zugeordnet.
- **Fehlende Desktop-Symbole: Hinweis auf die Herkunft.** Verknüpfungen, die nicht
  im Desktop-Ordner des gesicherten Profils lagen, stammen meist vom öffentlichen
  Desktop für alle Benutzer und erscheinen erst mit ihrem Programm. Das Protokoll
  nennt sie getrennt und rät, *Desktop-Layout wiederherstellen* danach noch einmal
  auszuführen.

### Geändert

- **Prüfungen nur noch unter Windows.** Das Programm läuft ausschließlich unter
  Windows; der zusätzliche Linux-Lauf in `build.yml` prüfte nur dasselbe noch
  einmal und ist entfallen. Alle Prüfungen laufen weiterhin bei jedem Push auf
  dem Windows-Läufer – dort auch die, die echtes Windows brauchen. Das
  Prüfprojekt zielt deshalb auf `net10.0-windows`; die Warnungen CA1416
  („nur unter Windows unterstützt“) sind damit weg, und jede Warnung gilt in
  den Prüfprojekten als Fehler.
- **Jede Funktion hat eine Prüfung.** Neu geprüft werden der Sicherungsdienst
  (jede Aktion der Warteschlange an einem Testprofil mit echtem robocopy, netsh
  und PrintBrm; Design, Desktop-Foto, Symbole und Taskleiste am echten
  Desktop), winget (Bereitschaft, Reparatur, Export, Import – gegen eine
  Attrappe, die antwortet wie winget), Prozessstart, Systemhelfer,
  Leistungsmodus, Update und das Nachinstallieren von winget über einen eigenen
  Webserver. Dazu kommt die Oberfläche (`tests/DaSiGuiTests`): das echte
  Hauptfenster ohne Bildschirm, bedient mit Mausklicks – Pfade, Moduswechsel,
  gesperrte Kacheln, jede Rückfrage, die Warteschlange, Update-Streifen,
  Winget-Auswahl, Schließen mit laufender Aktion – und ein echter Start der
  EXE. Die CI misst mit coverlet, welche Funktionen die Prüfungen ausführen;
  `tools/abdeckung.py` meldet jede, die keine Prüfung erreicht.
- **Toter Code entfernt:** ein „Beenden“-Befehl ohne Knopf, ein zweiter
  Sprachumschalter neben der Auswahlliste, drei nicht angezeigte Beschriftungen
  und eine nicht benutzte Eigenschaft im Sicherungsdienst.

---

## [1.2.6] - 2026-11-18

### Behoben

- **Nach dem Wiederherstellen mit AppData scheiterte jede winget-Installation**
  mit `0x8A150009` („Cannot write to index; it is a higher schema version“) –
  Firefox und alle zehn Programme des Winget-Imports. Ursache: Die
  Profil-Wiederherstellung kopierte den Zustand des App-Installers aus AppData mit,
  samt der Datenbanken einer neueren winget-Fassung vom alten Rechner. Damit kommt
  das ältere winget eines frisch eingerichteten Rechners nicht zurecht. Dieser
  rechnergebundene Zustand bleibt jetzt in beide Richtungen draußen, auch beim
  Zurückschreiben älterer Sicherungen, die ihn noch enthalten. Das gilt ebenso für
  den der Windows-Shell (Suche, Widgets).
- **winget repariert sich, wenn seine Paketquelle kaputt ist.** Scheitert eine
  Installation nicht am Paket, sondern an winget selbst (`0x8A150009`, beschädigter
  Index, beschädigte Quellen), setzt das Tool die Quellen zurück und versucht es
  erneut. Hilft das nicht, aktualisiert es den App-Installer von GitHub. Bleibt
  winget unbrauchbar, bricht der Import mit einer Meldung samt Abhilfe ab, statt
  dieselbe Meldung für jedes Programm zu wiederholen.
- **Die Fehlermeldung von winget ist lesbar.** Statt `ExitCode -1978335223. -` und
  einer Zeile voller Leerzeichen steht jetzt der Wert, wie ihn die winget-Doku nennt
  (`0x8A150009`), dazu eine Erklärung und die eigentliche Meldung. Der
  Fortschrittskreisel und die Balken fallen weg.
- **Browser werden über denselben winget-Weg nachinstalliert** wie beim
  Winget-Import, mit derselben Reparatur. Bisher lief dafür einfach „winget“ aus
  dem Suchpfad. Liegen mehrere App-Installer-Fassungen auf dem Rechner, nimmt das
  Tool die neueste: Sortiert wurde bisher als Text, und „1.9“ stand vor „1.26“.
- **Profil mit AppData zurückschreiben endete mit „Robocopy Fehlercode: 11“.**
  Edge lief im Hintergrund, seine Dateien und die der Windows-Suche waren gesperrt,
  und jede davon stand mit drei Zeilen im Protokoll, 126 Stück. Jetzt werden vor dem
  Zurückschreiben von AppData die Browser und Mailprogramme geschlossen (wie bei den
  einzelnen Browser-Kacheln). Die Grafik-Zwischenspeicher der Browser bleiben
  draußen. Was trotzdem gesperrt ist, fasst das Tool zusammen wie beim Sichern: eine
  Zeile je Fehlerart, die vollständige Liste als
  `AppData-nicht-wiederhergestellt.txt` im Sicherungsordner. Die Aktion gilt dann als
  gelungen.
- **„Dieser PC“ und der Benutzerordner fehlten auf dem neuen Desktop.** Beide sind
  Systemsymbole, die auf einem frisch eingerichteten Rechner ausgeschaltet sind. Lagen
  sie beim Sichern auf dem Desktop, schaltet das Tool sie jetzt ein, wie unter
  *Desktopsymboleinstellungen*, und setzt sie an ihre Stelle. Zugeordnet wird über
  ihre Kennung: Der Benutzerordner heißt nach dem Benutzer und auf dem neuen Rechner
  oft anders („Anwender“ → „Anwender123“).

### Geändert

- **Gebaut wird immer mit der neuesten LTS-Version von .NET** – nicht mit der
  neuesten Version überhaupt. Die Workflows holen sich ihr SDK über die gemeinsame
  Aktion `.github/actions/dotnet-lts` aus der Versionsliste von Microsoft, ohne
  feste Nummer. Derzeit ist das .NET 10; das neuere .NET 11 ist eine STS-Version
  mit kurzem Support und wird übersprungen. Die wöchentliche Prüfung
  (`dotnet-version.yml`) misst ebenfalls an der neuesten LTS-Version statt an der
  neuesten stabilen und wird erst rot, wenn eine neue LTS-Version erscheint
  (voraussichtlich .NET 12 im November 2027) und die Projektdateien nachgezogen
  werden müssen.

---

## [1.2.5] - 2026-11-11

### Behoben

- **Wiederherstellen zu einem anderen Benutzer legte ein fremdes Profil an.**
  Gesichert „Besitzer“, zurück zu „Anwender“: Das Hintergrundbild wurde unter
  seinem alten Pfad abgelegt. Dabei entstand `C:\Users\Besitzer`, ein Profil, das
  es auf dem neuen Rechner nicht gibt. Jetzt kommt es an dieselbe Stelle im
  gewählten Profil (`C:\Users\Anwender\…`). Beim Sichern wird dafür das Profil mit
  vermerkt, ältere Sicherungen werden am Pfad `C:\Users\<Name>\…` erkannt.
- **Zielprofil, das es nicht gibt, wurde angelegt.** Vor dem Start prüft das Tool
  jetzt, ob das gewählte Profil existiert, und bricht sonst mit einem Hinweis ab.
- **Zurückgeschriebene Dateien bekamen fremde Zugriffsrechte.** Statt `/COPYALL`
  jetzt `/COPY:DAT`: Die Dateien erben die Rechte des Zielprofils. Die
  Registry-Dateien des Zielbenutzers (`NTUSER.DAT` …) werden nie überschrieben, auch
  nicht aus älteren Sicherungen.
- **Profilsicherung ließ versteckte und Systemdateien ohne Meldung aus.** Der
  Schalter `/XA:SH` war für die Registry-Dateien gedacht, traf aber jede versteckte
  oder Systemdatei, etwa die `desktop.ini` angepasster Ordner. Jetzt werden nur die
  Registry-Dateien gezielt ausgelassen.
- **Dialoge blieben im hellen Modus dunkel.** Meldungen, Rückfragen und die
  Winget-Auswahl hatten fest eingetragene dunkle Farben. Jetzt nutzen sie dieselben
  Theme-Farben wie das Hauptfenster und folgen Hell/Dunkel. Die Knöpfe zeigen dabei
  auch beim Überfahren mit der Maus die passenden Farben.
- **Gesperrte Unterpunkte sahen aus wie freie.** *AppData* und *Cloud-Anbieter* in der
  Profilkachel wurden bei gesperrter Oberfläche nicht blasser dargestellt. Jetzt
  sind sie wie die Kacheln deutlich ausgegraut.

### Geändert

- **Avalonia 12.1.6** (bisher 12.1.5): Avalonia, Avalonia.Desktop,
  Avalonia.Fonts.Inter und Avalonia.Themes.Fluent.
- **Sicherungsordner nur mit Datum:** `DASI_<Rechner>_TT_MM_JJJJ` statt mit Uhrzeit.
- **Eine vorhandene Sicherung wird aktualisiert.** Ist das gewählte Ziel schon eine
  Sicherung (ein `DASI_…`-Ordner oder ein Ordner mit Sicherungsinhalt), geht die
  Sicherung dort hinein, statt daneben einen neuen Ordner anzulegen. Ebenso bei
  einer zweiten Sicherung am selben Tag. Stammt der Ordner erkennbar von einem
  anderen Rechner, fragt das Tool vorher nach.
- **„Desktop-Screenshot“ heißt jetzt „Desktop-Layout“** und steht über die volle
  Breite unter den anderen Kacheln, mit der Auswahl *Screenshot* oder
  *Symbolpositionen*.

### Hinzugefügt

- **winget hilft sich selbst.** Ist winget nicht registriert, registriert das Tool
  den App-Installer wie bisher. Neu: Fehlt winget ganz oder ist es zu alt, lädt das
  Tool den App-Installer (MSIX-Bundle samt Abhängigkeiten) aus dem neuesten Release
  von github.com/microsoft/winget-cli und installiert ihn. Antwortet die Paketquelle
  nicht, setzt es die Quellen zurück (`winget source reset --force`) und lädt sie neu.
  Erst wenn nichts davon hilft, erscheint der Hinweis.
- **Symbolpositionen sichern und zurücksetzen (wie DesktopOK).** Das Tool merkt sich,
  welches Desktop-Symbol wo liegt, und setzt beim Wiederherstellen jedes wieder an
  seine Stelle. Zugeordnet wird über den Namen im Desktop-Ordner, unabhängig von der
  Sprache. Bei anderer Desktop-Größe werden die Stellen im selben Verhältnis
  umgerechnet. *Automatisch anordnen* wird dafür ausgeschaltet, das Raster wie beim
  Sichern eingestellt. Fehlende Symbole nennt das Protokoll. Gespeichert wird
  `Desktop-Symbole\Symbolpositionen.json`.
- **Opera-Sicherung, jede Fassung.** Neue Kachel *Opera-Profil (auch GX)* direkt nach
  den anderen Browsern. Gesichert wird jede Fassung, die beim Benutzer eingerichtet
  ist (Opera, Opera GX, Beta, Developer, Air …). Erkannt wird jede an ihren
  Profildateien, nicht an einer festen Liste. Jede liegt in einem eigenen
  Unterordner von `Opera-Profil` und kommt beim Wiederherstellen an ihren Platz
  zurück. Ein vorhandenes Profil wird dabei beiseitegelegt, nicht gelöscht. Fehlt
  Opera oder Opera GX, wird es per Winget nachinstalliert.
- **Nicht verfügbare Punkte sind ausgegraut.** Beim Sichern sind die
  Programmsicherungen gesperrt, wenn das Programm beim gewählten Benutzer nicht
  eingerichtet ist. Beim Wiederherstellen ist jeder Punkt gesperrt, den die gewählte
  Sicherung nicht enthält. Der Tooltip nennt den Grund. Ist der Ordner über den
  Sicherungen gewählt statt einer Sicherung, sagt er das. Gesperrte Punkte verlieren
  ihren Haken.
- **Warnung bei Verknüpfungen aus dem Profil hinaus.** Ist ein Ordner in Wahrheit
  eine Verknüpfung auf einen Ort außerhalb des Profils (z. B. `Dokumente\Spiele` →
  `D:\Spiele`), wird ihr Inhalt nicht mitgesichert. Das steht jetzt vor dem Kopieren
  als Warnung im Protokoll. Bisher fehlte so ein Ordner ohne jeden Hinweis.

---

## [1.2.1] - 2026-11-11

### Behoben

- **Startete nicht unter Windows 10.** Version 1.2.0 war mit .NET 11 gebaut und
  ließ sich auf Windows-10-Rechnern nicht starten. Das Tool läuft wieder auf
  **.NET 10 (LTS)**. Die EXE bringt ihre Laufzeit weiterhin selbst mit, auf dem
  Zielrechner muss nichts installiert werden.

### Geändert

- **.NET-Version festgelegt.** `global.json` legt das SDK auf .NET 10 fest
  (`rollForward: latestFeature`, also neueste 10er-Fassung, nie 11). Zielframework,
  Workflows und `build.ps1` folgen. Die wöchentliche Prüfung respektiert die
  Festlegung: Ein neueres .NET meldet sie nur als Hinweis. Ein halbes Jahr vor dem
  Supportende von .NET 10 warnt sie, danach schlägt sie fehl.

---

## [1.2.0] - 2026-11-10

### Hinzugefügt

- **Desktop-Screenshot.** Beim Sichern fotografiert das Tool den Desktop samt
  Symbolen, **ein Bild pro Monitor** (`Bildschirm-1.png`, `Bildschirm-2.png` …).
  Jedes Bild hat genau die Größe und volle Auflösung seines Monitors, auch bei
  Skalierung. Alle Monitore werden im selben Moment aufgenommen, die Nummern folgen
  Windows, und bei mehreren Monitoren trägt das Bild des Hauptbildschirms das im Namen.
  Für die Aufnahme werden alle Programmfenster kurz beiseitegelegt und danach genau so
  zurückgeholt, wie sie waren: in derselben Reihenfolge, maximierte wieder maximiert,
  das aktive Fenster wieder vorn. Beim Wiederherstellen öffnet derselbe Punkt jedes
  Bild in einem eigenen Fenster, damit sich die Symbole von Hand wieder anordnen
  lassen. Ist ein anderer Benutzer angemeldet als der des gesicherten Profils, wird
  kein Foto gemacht, denn es zeigte den falschen Desktop.
- **Eigener Ordner je Sicherung** (abschaltbar, Vorgabe: an). Als Ziel genügt das
  Laufwerk: Nach der Auswahl von `G:\` zeigt das Feld sofort
  `G:\DASI_<Rechnername>_TT_MM_JJJJ_HH_MM`, und genau dorthin wird gesichert.
  Mehrere Rechner und Stände liegen so nebeneinander, statt sich zu überschreiben.
  Profil, winget-Liste, Desktop-Foto und Protokolldatei landen alle in diesem
  Ordner. Ist das Gewählte schon ein `DASI_…`-Ordner, kommt der neue daneben — in
  eine bestehende Sicherung wird nie hineingeschrieben. Beim Wiederherstellen ist der
  Schalter gesperrt.

### Geändert

- **AppData und Cloud-Ordner gehen auch ohne das Benutzerprofil.** Bisher waren die
  beiden Haken an das Profil gekoppelt und ohne es gesperrt. Jetzt lassen sie sich
  einzeln sichern und wiederherstellen; sie heißen deshalb *AppData sichern* und
  *Cloud-Anbieter sichern* (bzw. *… wiederherstellen*). Abgelegt wird an derselben
  Stelle wie bei einer Profilsicherung.
- **Cloud-Ordner werden neben das Original zurückgeschrieben.** Mit dem Haken
  *Cloud-Anbieter wiederherstellen* landet zum Beispiel `OneDrive` jetzt in
  `OneDrive_wiederhergestellt` (ebenso `HiDrive_wiederhergestellt`,
  `Dropbox_wiederhergestellt` …) statt im laufenden Cloud-Ordner. Dort hielte der
  Cloud-Client jede Datei für geändert und lüde sie erneut hoch, in geteilten Ordnern
  mit Dubletten und Konflikten. Solche Kopien gelten bei späteren Sicherungen als
  gewöhnliche Ordner und werden mitgesichert.
- **Auf .NET 11 umgestellt.** Die EXE bringt ihre Laufzeit weiterhin selbst mit;
  auf dem Zielrechner muss nichts installiert werden. Zum Selbstbauen wird jetzt
  das .NET 11 SDK gebraucht (`build.ps1` prüft das und nennt den Download).

### Behoben

- **AppData-Sicherung: Protokoll ging in Meldungen unter, Bilanz zeigte Fehler.**
  Gesperrte oder während der Sicherung gelöschte Dateien (Discord, Teams, Browser …)
  meldete robocopy einzeln mit je drei Zeilen. Dazu kam „maximale Anzahl von
  Wiederholungsversuchen überschritten“, obwohl jede Datei ohnehin nur einen Versuch
  bekommt. Schon eine solche Datei ließ die ganze Aktion als Fehler zählen. Jetzt
  steht im Protokoll eine Zeile je Fehlerart (z. B. `1.000 × Fehler 32: … von einem
  anderen Prozess verwendet`). Die vollständige Liste liegt als
  `AppData-nicht-gesichert.txt` im Sicherungsordner, und die Aktion gilt als gelungen.
  *Zugriff verweigert*, ein volles Ziel und Fehler außerhalb von AppData bleiben
  Fehler und stehen wie bisher im Protokoll.
- **`build.ps1` scheiterte auf manchen Rechnern schon beim Restore** mit
  `MSB4236 … "Microsoft.NET.SDK.WorkloadAutoImportPropsLocator" wurde nicht gefunden`,
  weil die .NET-Installation dort ihre Workloads nicht auflösen kann. Das Skript
  erkennt genau diesen Fehler und baut ohne Workload-Auflösung weiter. Das Projekt
  braucht keine Workloads, die EXE ist bytegenau dieselbe. Die Einstellung gilt nur
  für diesen Lauf.

---

## [1.1.0] - 2026-11-05

### Hinzugefügt

- **Winget-Bereitschaftsprüfung.** Vor jedem Export und jedem Import wird
  geprüft, ob winget startet *und* seine Paketquelle antwortet. Fehlt eines
  von beidem, sagt das Tool vorher Bescheid und nennt den Weg zur Behebung —
  statt mitten in der Warteschlange abzubrechen. Stehen andere Aktionen an,
  lässt sich der winget-Schritt überspringen, ohne den Rest zu verlieren.
- **AppData optional mitsichern** (Vorgabe: aus). Zwischenspeicher wie
  `Temp`, `INetCache` und die Browser-Caches bleiben dabei ausgenommen. Vor
  dem *Wiederherstellen* kommt eine Rückfrage mit Warnung, weil in AppData
  maschinengebundene Angaben liegen.
- **Cloud-Anbieter optional mitsichern** (Vorgabe: aus), mit Warnung zu
  Laufzeit und möglichen Konflikten — in beide Richtungen.
- **Cloud-Ordner werden selbst erkannt**: OneDrive (auch mit angehängtem
  Firmennamen), Dropbox, Google Drive, iCloud, STRATO HiDrive, Nextcloud,
  ownCloud, MagentaCLOUD, pCloud, MEGA, Box, Tresorit, Seafile, Proton
  Drive, Jottacloud und Sync.com.

### Geändert

- **Avalonia 12.1.5** (bisher 12.1.3) — Avalonia, Avalonia.Desktop,
  Avalonia.Fonts.Inter und Avalonia.Themes.Fluent; dazu
  `Tmds.DBus.Protocol` 0.95.2 (bisher 0.95.1).
- Die Kacheln füllen den verfügbaren Platz der linken Spalte aus. Das
  Benutzerprofil steht über die volle Breite und trägt seine beiden
  Zusatzoptionen untereinander bei sich, bündig mit der rechten
  Kachelspalte. Alles ist beim Start ohne Rollbalken sichtbar — auch dann,
  wenn die Zeile der Speicherprüfung eingeblendet wird.
- Beide Zusatzoptionen wirken auch beim Wiederherstellen: Ohne Haken bleibt
  AppData bzw. der Cloud-Ordner aus dem Rückschreiben heraus, selbst wenn die
  Sicherung ihn enthält.

### Behoben

- **Selbstaktualisierung bei Umlaut im Benutzernamen.** Das Austauschskript
  lag unter `C:\Users\<Name>` und enthielt die Pfade als UTF-8 mit BOM;
  cmd liest Batchdateien aber in der OEM-Codepage. Aus jedem Umlaut wurde
  Zeichensalat, der Austausch scheiterte — in einem Fenster, das nie
  erschien, mit einem `pause`, das ewig wartete. Jetzt: Pfade als
  Argumente, reines ASCII, im Fehlerfall eine Erklärung im Editor und die
  bisherige Fassung startet wieder. Außerdem wartete jedes Update rund
  60 Sekunden, weil die Warteschleife nie vorzeitig ausstieg; jetzt dient
  die Dateisperre als Signal. Unter echtem Windows geprüft.
- **Bilanz und Protokolldatei meldeten Fehlschläge als Erfolg.** Gezählt
  wurden nur Abstürze, nicht die `[FEHLER]`-Zeilen der Aktionen.
- Ein Backup-Ziel wie `C:\Users\Maximilian\Backup` galt beim Profil `Max`
  als „im Quellverzeichnis“ und wurde verweigert.
- Ließ sich ein Browserprofil beim Wiederherstellen nicht beiseitelegen,
  wurde es rekursiv gelöscht. Jetzt bleibt es unverändert, mit Meldung.
- Der Winget-Export löschte die alte Programmliste, bevor feststand, ob
  eine neue entsteht. Die Liste ist jetzt außerdem lesbar (`Notepad++`
  statt `Notepad\u002B\u002B`), und die Import-Bilanz trägt `[WARNUNG]`
  statt `[ERFOLG]`, sobald ein Programm scheitert.
- Die Speicherprüfung verwarf Neuberechnungen, die während einer laufenden
  Berechnung angestoßen wurden, und schätzte beim Wiederherstellen AppData
  und Cloud-Ordner mit ein, obwohl sie ausgespart werden.
- Speicherzeile und Update-Hinweis wechseln die Sprache jetzt sofort mit.
- WLAN-Export/-Import und die Einzelinstallation per winget meldeten
  Erfolg, auch wenn das Werkzeug dahinter scheiterte.
- Das Hintergrundbild wurde aus der ersten statt der passenden Datei
  wiederhergestellt.

---

## [1.0.8] - 2026-10-11

### Geändert

- **Avalonia 12.1.3** (bisher 12.1.2) — Avalonia, Avalonia.Desktop,
  Avalonia.Fonts.Inter und Avalonia.Themes.Fluent.
- Pakete und GitHub Actions halten sich über Dependabot selbst auf Stand;
  alle Workflows auf denselben, neuesten Stand gezogen.

---

## [1.0.7] - 2026-08-17

### Behoben

- **Beim Beenden erschien „Es läuft gerade eine Aktion!", obwohl nichts lief.**
  Das Fenster hat vor dem Schließen `UiEnabled` befragt — also den Schalter, der
  die Oberfläche sperrt. Gesperrt wird sie aber auch während des Selbstupdates.
  Nach „Jetzt aktualisieren" schließt sich das Programm selbst, damit das
  Austauschskript die EXE ersetzen kann; genau dabei kam die Rückfrage nach
  einem harten Abbruch. Ein „Nein" hielt das Fenster offen, während das Skript
  schon auf das Ende des Vorgangs wartete — das Update lief ins Nichts.

  Es gibt jetzt eine eigene Eigenschaft `IsActionRunning`, die ausschließlich
  während der Warteschlange gesetzt ist. Nur sie entscheidet über die Rückfrage.

---

## [1.0.6] - 2026-08-17

### Hinzugefügt

- **Selbstaktualisierung über GitHub.** Beim Start holt das Programm eine
  einzige Datei:

  ```
  https://raw.githubusercontent.com/Tinnitus97/Windows.DaSi.Tool/HEAD/update.json
  ```

  Gibt es eine neuere Fassung, erscheint der gewohnte gelbe Streifen — jetzt
  aber mit zwei Schaltflächen: **Was ist neu?** öffnet die Veröffentlichung im
  Browser, **Jetzt aktualisieren** erledigt den Rest.

- **Programm aktualisieren.** Lädt die neue EXE, prüft ihre **SHA256-Summe**
  gegen die Angabe in `update.json` und tauscht sie aus. Stimmt die Summe
  nicht, wird die Datei verworfen und nichts ersetzt.

  Weil eine laufende EXE sich unter Windows nicht selbst überschreiben kann,
  erledigt das ein kleines Skript, das auf das Ende des Vorgangs wartet, die
  Datei ersetzt und danach neu startet. Es liegt in einem eigenen Ordner
  (`%TEMP%\WindowsDaSiTool-Update`). Schlägt das Ersetzen fehl — fehlende
  Schreibrechte, oder das Programm läuft an einem anderen Arbeitsplatz aus
  demselben Ordner —, bleibt ein Fenster mit dem Grund und dem Pfad zur neuen
  Fassung stehen.

- **Heruntergeladen und ersetzt wird nichts ohne Rückfrage.** Der Dialog nennt
  Versionsnummer und Zielpfad.

- **Veröffentlichung über GitHub Actions.** `release.yml` baut die EXE, bildet
  die Prüfsumme, hängt beides an eine Veröffentlichung und schreibt
  `update.json` fort. Auslösen wahlweise über ein Etikett (`v1.0.6`) oder per
  Knopfdruck unter *Actions → Veröffentlichen → Run workflow*. `build.yml`
  prüft bei jedem Push, ob der Quelltext noch übersetzt und die Prüfungen
  durchlaufen.

### Geändert

- **Der Update-Check läuft nicht mehr über das alte Repository**
  `backup_my_windows_Updater/newversion.txt`. Diese Datei enthielt nur eine
  nackte Versionsnummer — es gab keine Adresse zum Herunterladen und keine
  Prüfsumme, der Streifen konnte deshalb nur die Projektseite öffnen.
- Der Klick auf die Streifenfläche öffnet nichts mehr von selbst; beide
  Schaltflächen sagen ausdrücklich, was sie tun.

### Entfernt

- `SystemHelpers.CheckForUpdate` — durch `UpdateService` ersetzt.

### Behoben

- `SystemHelpers.GetApplicationDirectory` fehlte in diesem Projekt (es gab die
  Methode nur in den Schwesterprogrammen) — der Build brach mit `CS0117` ab.
  Jetzt vorhanden, mit derselben Behandlung für SingleFile-EXEs: `ProcessPath`
  statt `AppContext.BaseDirectory`, weil letzteres bei einer gepackten EXE ins
  Entpackverzeichnis unter `%TEMP%` zeigt.

---

## [1.0.5] - 2026-08-02

### Hinzugefügt

- **Drucker und Treiber**: Sicherung und Wiederherstellung von Druckwarteschlangen,
  Treibern, Ports und Einstellungen über das Windows-Werkzeug PrintBRM.
- **Leistungsmodus**: Während eines Backups wird der Standby unterdrückt und
  die Priorität angehoben. Alle Änderungen werden nach Abschluss vollständig
  zurückgesetzt und verändern keine globalen Energieplan-Einstellungen.
- **Akku-Warnung**: Läuft ein Notebook im Akkubetrieb, erscheint vor dem Start
  eine Rückfrage mit der Empfehlung, das Ladegerät anzuschließen. Die Warnung
  wird zusätzlich ins Protokoll geschrieben.
- **Log leeren**: Neuer Knopf neben dem Protokoll-Titel.
- **Leistungshinweis**: Beim Einschalten des detaillierten Logs erscheint ein
  Hinweis auf die mögliche Geschwindigkeitseinbuße - als Meldung und im Log.
- **Speicherübersicht**: Zeigt den freien Platz am Backup-Ziel an und schätzt die Datenmenge ALLER ausgewählten Punkte (Benutzerprofil, Browser, Mail). Eine Ampel warnt farblich und per Popup, wenn der Platz (inkl. 10% Reserve) knapp wird oder nicht reicht. Die Berechnung läuft optional automatisch (abschaltbar).
- **Hintergrundbild**: Sichert das aktuelle Desktop-Hintergrundbild und stellt
  es wieder her. Liegt das Bild schon am Originalpfad, wird es nur gesetzt statt
  kopiert; sonst wird es an den Originalpfad zurückgelegt und als Hintergrund gesetzt.
- **Höhere Robocopy-Priorität**: Der Kopiervorgang selbst wird höher
  priorisiert (wirksam vor allem bei vielen kleinen Dateien).

### Geändert

- **Echte Umlaute**: Die deutsche Oberfläche verwendet jetzt durchgängig
  echte Umlaute (ae/oe/ue/ss wurden ersetzt).
- **Dynamische Konsolen-Codepage**: Die Kodierung für die Ausgabe von robocopy
  und PrintBRM wird jetzt automatisch aus der OEM-Codepage des Systems ermittelt
  (statt fest 850), mit 850 als Rückfallwert.
- **Log-Beschriftung**: "Logging: Minimal / AUS" heißt jetzt "Log: aus" bzw.
  "Log: an".
- **Fenstergröße**: Auf 1200x740 angepasst, damit alle Auswahlpunkte samt
  Start-Knopf sichtbar sind.
- **Avalonia 12.1.1**: Aktualisierung auf die neueste Version.
- **Ordner-Dialog**: Startet in einem garantiert existierenden Ordner, um einen
  Absturz beim Aufbau der Liste zuletzt besuchter Orte zu vermeiden.

### Behoben

- **Absturz beim Ordner-Auswählen**: Der Dialog konnte mit "Directory must exist"
  abstürzen, wenn die Verlaufsliste einen nicht mehr existierenden Pfad enthielt
  (abgezogener USB-Stick, getrenntes Netzlaufwerk). Der Aufruf ist jetzt
  abgesichert und startet in einem gültigen Ordner.
- **Drucker-Sicherung (0x8007007b)**: PrintBRM scheiterte an der Pfadübergabe.
  Läuft jetzt über einen Temp-Ordner mit bloßem Dateinamen.
- **Sonderzeichen**: Umlaute in der PrintBRM- und Robocopy-Ausgabe werden korrekt
  dargestellt.

### Entfernt

- **System.Text.Encoding.CodePages**: Ab .NET 10 im Framework enthalten, die
  separate Abhängigkeit entfällt (Warnung NU1510).
- Native Debug-Symbole (`.pdb`) werden nicht mehr mit ausgeliefert; die EXE wird
  zusätzlich komprimiert.

---

## [1.0.0] - 2026-07-23

Erste stabile Version. Vollständige Neuentwicklung des ursprünglichen
PowerShell/WPF-Skripts als native C#-Anwendung mit Avalonia.

### Hinzugefügt

- **Native Anwendung**: Komplette Portierung von PowerShell/WPF nach C# mit
  Avalonia. Ausgeliefert als eigenständige EXE ohne Installation.
- **Umschaltbarer Modus**: Sichern und Wiederherstellen sind zu einem Bereich
  mit Segment-Umschalter zusammengefasst. Die Beschriftungen passen sich dem
  gewählten Modus an (z.B. "Programme exportieren" / "Programme installieren").
- **Schnellauswahl für Benutzerprofile**: Dropdown mit allen echten Profilen
  unter `C:\Users`. System- und Dienstprofile werden herausgefiltert.
- **Zweisprachigkeit (Deutsch / Englisch)**: Die gesamte Oberfläche inklusive
  Aktivitäts-Protokoll und Dialoge lässt sich live umschalten. Die Sprache
  wird beim Start aus der Windows-Anzeigesprache übernommen (Fallback: Deutsch).
- **Hell- und Dunkelmodus**: Umschaltbar über ein Sonne-/Mond-Symbol. Beim Start
  wird der in Windows eingestellte Modus übernommen.
- **Intelligentes Auto-Scrolling im Protokoll**: Das Log folgt automatisch neuen
  Zeilen. Scrollt man manuell nach oben, pausiert das Nachspringen; unten
  angekommen läuft es automatisch weiter.
- **Winget-Integration**: Nativer Export der installierten Programme über
  `winget export`, mit Auswahldialog beim Wiederherstellen. Zusatz- und
  Laufzeitpakete werden automatisch herausgefiltert.
- **WLAN-Profile**: Export und Import der gespeicherten Netzwerkprofile.
- **Drucker und Treiber**: Sicherung und Wiederherstellung von Druckwarteschlangen,
  Treibern, Ports und Einstellungen über das Windows-Werkzeug PrintBRM.
- **Browser- und Mailprofile**: Sicherung und Wiederherstellung von Firefox,
  Edge, Chrome, Brave und Thunderbird.
- **Leistungsmodus**: Während eines Backups wird der Standby unterdrückt
  und die Prozesspriorität angehoben. Beides wird nach Abschluss vollständig
  zurückgesetzt und verändert keine globalen Energieplan-Einstellungen.
- **Absturzprotokoll**: Unerwartete Fehler werden in
  `%USERPROFILE%\Desktop\WindowsDaSiTool_Absturz.log` festgehalten.

### Geändert

- **.NET 10**: Umstellung von .NET 8 auf die aktuelle LTS-Version
  (Support bis November 2028).
- **Avalonia 12.1.0**: Aktualisierung auf die neueste Version des UI-Frameworks.
- **Alle NuGet-Pakete aktualisiert**: CommunityToolkit.Mvvm auf 8.4.2,
  Tmds.DBus.Protocol auf 0.94.2.
- **Ordner-Dialog** startet jetzt bei "Dieser PC" statt in einem festen Ordner.
- **Oberfläche überarbeitet**: Gruppierung in abgesetzte Karten, einheitliche
  Feldhöhen, kompaktere Fenstergröße (1200x700) für kleinere Auflösungen.
- **Kleinere EXE**: Die eingebettete Laufzeit wird komprimiert
  (`EnableCompressionInSingleFile`).

### Behoben

- **Absturz beim Ordner-Auswählen**: Der Windows-Ordner-Dialog konnte mit
  "Directory must exist" abstürzen. Der Aufruf ist jetzt abgesichert und
  beendet die Anwendung im Fehlerfall nicht mehr.
- **Codepage 850**: Umlaute in der Robocopy-Ausgabe werden korrekt dargestellt.
- **Fenster wuchs mit langem Protokoll**: Die Fenstergröße bleibt jetzt stabil,
  das Protokoll scrollt intern.
- **Winget im erhöhten Kontext**: Robuste Auflösung von `winget.exe` inklusive
  Selbstregistrierung des App-Installer-Pakets, falls nötig.
- **Lokalisierte Programmnamen** (z.B. "Mozilla Firefox (x64 de)") werden beim
  Winget-Export korrekt zugeordnet.

### Sicherheit

- `Tmds.DBus.Protocol` auf 0.94.2 angehoben. Behebt CVE-2026-39959 (HIGH), die
  über eine transitive Abhängigkeit hereinkam.
- `System.Text.Encoding.CodePages` entfernt: Ab .NET 10 im Framework enthalten,
  die separate Abhängigkeit entfällt.
- Native Debug-Symbole (`.pdb`) werden nicht mehr mit ausgeliefert.

---

[1.3.5]: https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.3.5
[1.3.5-beta.4]: https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.3.5-beta.4
[1.3.5-beta.3]: https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.3.5-beta.3
[1.3.5-beta.2]: https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.3.5-beta.2
[1.3.5-beta.1]: https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.3.5-beta.1
[1.3.0]: https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.3.0
[1.2.8]: https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.2.8
[1.2.7]: https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.2.7
[1.2.6]: https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.2.6
[1.2.5]: https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.2.5
[1.2.1]: https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.2.1
[1.2.0]: https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.2.0
[1.1.0]: https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.1.0
[1.0.8]: https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.0.8
[1.0.7]: https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.0.7
[1.0.6]: https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/1.0.6
[1.0.5]: https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/v1.0.5
[1.0.0]: https://github.com/Tinnitus97/Windows.DaSi.Tool/releases/tag/v1.0.0
