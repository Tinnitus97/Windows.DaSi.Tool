<div align="center">

<img src="docs/images/logo.png" alt="Windows DaSi Tool" width="120">

# Windows DaSi Tool

**Datensicherung und Wiederherstellung von Windows-Benutzerprofilen — portabel, schnell, ohne Installation.**

[![Version](https://img.shields.io/badge/Version-1.4.0-blue)](https://github.com/Tinnitus97/Windows.DaSi.Tool/releases)
[![Platform](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)](https://github.com/Tinnitus97/Windows.DaSi.Tool)
[![.NET](https://img.shields.io/badge/.NET-10%20LTS-512BD4)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![License](https://img.shields.io/badge/Lizenz-MIT-green)](LICENSE)

</div>

---

Entwickelt für IT-Administratoren und Power-User. Das Tool vereint die Robustheit
von **Robocopy** mit einer modernen, zweisprachigen Oberfläche und sichert in einem
Durchgang Benutzerprofile, Browserdaten, installierte Programme, WLAN-Zugänge,
Drucker, eigene Ordner unter `C:\`, das Design (Hintergrund, Hell/Dunkel, Akzentfarbe, Ordneroptionen …) und die selbst
installierten Schriftarten — und stellt sie auf dem neuen Rechner wieder her. Auch die Desktop-Symbole kommen wieder an
ihre Stelle.

<div align="center">
<img src="docs/images/main-window.png" alt="Hauptfenster des Windows DaSi Tool nach einer Sicherung" width="850">
</div>

---

## Was das Tool sichert

| Bereich | Inhalt |
| --- | --- |
| **Windows-Benutzerprofil** | Dokumente, Bilder, Desktop, Downloads und alles Weitere im Profil, auch versteckte und Systemdateien. Zwischenspeicher, Temp-Ordner, die Registry-Dateien (`NTUSER.DAT`) und Windows-Altlasten (Verknüpfungspunkte wie *Anwendungsdaten*) bleiben draußen. Zeigt ein Ordner als Verknüpfung aus dem Profil hinaus (z. B. `Dokumente\Spiele` → `D:\Spiele`), steht das als Warnung im Protokoll. **AppData** und **Cloud-Ordner** wahlweise, auch einzeln ohne den Rest des Profils — Vorgabe: aus. Einzelne Ordner wie *Downloads* oder *Videos* lassen sich über **Anpassen …** abwählen |
| **Browser-Profile** | Firefox, Edge, Chrome, Brave und Opera — inklusive Lesezeichen, Verlauf und Einstellungen. Bei Opera jede Fassung, die beim Benutzer eingerichtet ist: Opera, Opera GX, Beta, Developer, Air … Vor dem Zurückschreiben wird der Browser beendet, bis er wirklich weg ist. Danach prüft das Tool, ob das Profil vollständig im Ziel steht, und nennt die wiederhergestellten Profile |
| **E-Mail** | Thunderbird-Profil mit Konten und lokalen Ordnern |
| **Programme** | Export der installierten Software als Winget-Paketliste, Wiederherstellung mit Auswahldialog. Programme ohne Winget-Paket landen in einer eigenen Liste |
| **Netzwerk** | Export und Import gespeicherter WLAN-Profile inklusive Zugangsdaten |
| **Drucker** | Warteschlangen, Treiber, Ports und Einstellungen über PrintBRM in einer Datei |
| **Ordner unter C:\\** | Eigene Ordner direkt auf dem Systemlaufwerk (etwa `C:\Daten`, `C:\Scans`), beim Anhaken der Kachel aus einer Liste vorgemerkt – die Ordner von Windows (Windows, Programme, Benutzer …) sind darin ausgeblendet |
| **Design & Desktop** – Design | Der **Hintergrund**: das Bild samt Darstellung (*Füllen*, *Anpassen* …), an derselben Stelle im gewählten Profil, auch wenn der Benutzer dort anders heißt – oder eine **Volltonfarbe**. Dazu die **Design-Einstellungen** von Windows: *Hell/Dunkel* für Windows und Apps, *Akzentfarbe* (auch „automatisch“ und auf Start, Taskleiste und Titelleisten), *Transparenz*, *Mauszeiger* (Schema und Größe), *Taskleiste* (Ausrichtung, Suche, Taskansicht, Gruppieren, Copilot, Infobereich, Sekunden in der Uhr, „Task beenden“, automatisch ausblenden), *Start* und die *Ordneroptionen* des Explorers (Dateiendungen, versteckte und geschützte Dateien, Explorer öffnen mit, Navigationsbereich, Kontrollkästchen, Schnellzugriff, Statusleiste, Vorschau …; nicht die Ansicht einzelner Ordner). Gelesen und gesetzt wird beim angemeldeten Benutzer, auch wenn das Tool per Admin-Abfrage unter einem anderen Konto läuft, damit der Hintergrund nach einem Neustart bleibt; Hell/Dunkel gilt sofort, die Akzentfarbe auf Titelleisten teils erst nach dem nächsten Anmelden. Jeder Teil liegt in einem eigenen Ordner unter `Design` der Sicherung (`Design\Hintergrund` mit dem Bild, `Design\Farben`, `Design\Akzentfarbe` …, siehe [Aufbau der Sicherung](#aufbau-der-sicherung)) |
| **Design & Desktop** – Desktop | Die Positionen der Desktop-Symbole (wie DesktopOK, beim Wiederherstellen automatisch zurückgesetzt) – ohne Profilsicherung samt ihren Verknüpfungen, auf Wunsch auch die der gemeinsamen Desktops *Public* und *Default* –, die an die Taskleiste angehefteten Programme und auf Wunsch ein Foto des Desktops, ein Bild pro Monitor. Jeder Teil von *Design & Desktop* ist einzeln wählbar – beim Anhaken erscheint die Liste, wie bei *Ordner unter C:\* |
| **Schriftarten** | Eine eigene Kachel: die **selbst installierten Schriftarten** – die „nur für mich“ installierten und die für alle Benutzer, die nicht von Windows stammen (Windows-eigene Dateien gehören TrustedInstaller) – ohne die von Microsoft Office, die mit Office wiederkommen; zurück kommen sie für alle Benutzer, schon vorhandene bleiben unangetastet. Sie liegen im eigenen Ordner `Schriftarten` der Sicherung, aufgeführt in `Schriftarten.json` |

> **WLAN-Schlüssel liegen im Klartext in der Sicherung.** Damit sie auf einem anderen
> Rechner funktionieren, exportiert das Tool sie mit `key=clear` — verschlüsselt wären
> sie an den alten Rechner gebunden. Das Backup-Ziel deshalb wie ein
> Passwortverzeichnis behandeln.

---

## Highlights

### Ein Bereich, zwei Richtungen

Sichern und Wiederherstellen teilen sich eine Ansicht. Der Umschalter oben wechselt
die Richtung, die Beschriftungen passen sich automatisch an — aus *Programme
exportieren* wird *Programme installieren*, aus *Design & Desktop sichern* wird
*Design & Desktop wiederherstellen*. Die Auswahl bleibt beim Umschalten erhalten, soweit
die neue Richtung sie zulässt (siehe nächster Abschnitt). Nur was in einer Liste
vorgemerkt wurde – *Ordner unter C:\*, *Design & Desktop* und die abgewählten Ordner des
Benutzerprofils –, gilt allein für die Richtung, in der es gewählt wurde.

<div align="center">
<img src="docs/images/mode-switch.png" alt="Die Auswahl im Modus Sichern und im Modus Wiederherstellen, nicht verfügbare Punkte ausgegraut" width="640">
</div>

### Nur wählbar, was es auch gibt

Punkte, die nichts zu tun hätten, sind **ausgegraut** und lassen sich nicht ankreuzen:

- **Sichern:** Eine Programmsicherung (Firefox, Edge, Chrome, Brave, Opera,
  Thunderbird) ist gesperrt, wenn das Programm beim gewählten Benutzer nicht
  eingerichtet ist, also kein Profil hat. Oben im Bild: Brave. *WLAN-Profile* sind
  gesperrt, wenn der PC keinen WLAN-Adapter hat (oder er deaktiviert ist).
- **Wiederherstellen:** Jeder Punkt ist gesperrt, den die gewählte Sicherung nicht
  enthält. Unten im Bild: Gesichert wurden Profil samt AppData, Firefox, Edge,
  Opera, die Programmliste und die Symbolpositionen des Desktops. Alles andere ist
  grau, auch *Ordner unter C:\* und *Schriftarten*. In der Liste von *Design & Desktop*
  lässt sich nur *Desktop-Symbole* wählen („1 …“), alles andere steht dort mit „nicht in
  der Sicherung“. Die oben vorgemerkten Ordner unter `C:\` gelten nur fürs
  Sichern und sind beim Umschalten verworfen. *WLAN-Profile* sind nur frei, wenn die
  Sicherung welche enthält und dieser PC einen WLAN-Adapter hat, in den sie sich
  einspielen lassen.

Fährt man mit der Maus über einen grauen Punkt, nennt der Tooltip den Grund, etwa
*Chrome ist bei diesem Benutzer nicht eingerichtet - kein Profil unter …* oder *Die
gewählte Sicherung enthält kein Chrome-Profil.* Ist statt einer Sicherung der Ordner
darüber gewählt (`D:\DaSi` statt `D:\DaSi\DASI_…`), sagt der Tooltip genau das. Wird ein
Punkt durch einen Wechsel von Benutzer, Sicherung oder Modus gesperrt, verliert er
auch seinen Haken. Solange noch kein vorhandenes Profil bzw. kein vorhandener Ordner
gewählt ist, bleibt alles frei (bis auf *WLAN-Profile* ohne WLAN-Adapter).

### Opera in jeder Fassung

Opera gibt es als Opera, Opera GX, Beta, Developer, Air … Jede Fassung legt ihr Profil
in einen eigenen Ordner unter `AppData\Roaming\Opera Software`. Das Tool erkennt
jede davon an ihren Profildateien, auch eine künftige Fassung. In der Sicherung liegt
jede in einem eigenen Unterordner von `Opera-Profil`, beim Wiederherstellen kommt
jede an ihren Platz zurück. Welche Fassungen gefunden wurden, zeigt der Tooltip der
Opera-Kachel. Fehlt eine Fassung auf dem neuen Rechner, installiert das Tool Opera
und Opera GX per Winget nach. Für die übrigen steht ein Hinweis im Protokoll, das
Profil wird trotzdem zurückgeschrieben.

### AppData und Cloud-Ordner: bewusst entscheiden

Beide gehören zum Benutzerprofil, werden aber **nur auf ausdrücklichen Wunsch**
mitgenommen — die Haken sitzen direkt in der Profilkachel. Sie gehen auch **ohne** das
Profil: Dann sichert bzw. stellt das Tool nur AppData bzw. nur die Cloud-Ordner wieder
her. Abgelegt werden sie an derselben Stelle wie bei einer Profilsicherung
(`Benutzerprofil\AppData`, `Benutzerprofil\OneDrive` …), sodass jede spätere
Wiederherstellung sie findet.

- **AppData** enthält Programmeinstellungen, aber auch maschinengebundene Lizenzen,
  Gerätekennungen und Anmeldesitzungen. Vor dem *Zurückschreiben* fragt das Tool
  deshalb nach. Zwischenspeicher wie `Temp`, `INetCache` und die Browser-Caches
  bleiben auch mit Haken draußen.
  Programme wie Discord, Teams oder Browser schreiben ständig in AppData, viele
  Dateien sind deshalb gesperrt oder verschwinden während der Sicherung. Jede Datei
  bekommt genau einen Versuch. Statt drei Protokollzeilen je Datei steht am Ende
  eine kurze Zusammenfassung je Fehlerart im Protokoll. Die vollständige Liste liegt
  als `AppData-nicht-gesichert.txt` im Sicherungsordner. Sind nur solche gesperrten
  oder verschwundenen Dateien betroffen, gilt die Sicherung als gelungen. Echte
  Fehler wie *Zugriff verweigert* oder ein volles Ziellaufwerk bleiben Fehler.
  Beim **Zurückschreiben** gilt dasselbe: Vorher schließt das Tool die Browser und
  Mailprogramme. Was im Profil trotzdem gesperrt ist, behält seine vorhandene Fassung
  und steht in `AppData-nicht-wiederhergestellt.txt`. Läuft das Tool selbst vom
  Desktop des Zielprofils, überschreibt es seine eigene Programmdatei nicht mit der
  Fassung aus der Sicherung.
  Nie mitgenommen wird der **rechnergebundene Zustand** von Windows-Bestandteilen:
  der des App-Installers (winget), der Windows-Shell (Suche, Widgets) und die
  App-Aliase in `WindowsApps`. Die
  Datenbanken eines neueren winget legen das ältere auf einem frisch eingerichteten
  Rechner sonst lahm (`0x8A150009`). Das gilt auch beim Zurückschreiben älterer
  Sicherungen, die ihn noch enthalten.
- **Cloud-Ordner** erkennt das Tool selbst: OneDrive (auch mit angehängtem
  Firmennamen wie *OneDrive - Muster GmbH*), Dropbox, Google Drive, iCloud, STRATO
  HiDrive, Nextcloud, ownCloud, MagentaCLOUD, pCloud, MEGA, Box, Tresorit, Seafile,
  Proton Drive, Jottacloud und Sync.com. Wer sie mitsichern will, bekommt vorher die
  gefundenen Anbieter genannt und eine Warnung: Dateien, die nur online liegen, werden
  dabei vollständig heruntergeladen.

Beide Schalter wirken in beide Richtungen: Ohne Haken wird AppData bzw. ein
Cloud-Ordner auch dann nicht zurückgeschrieben, wenn die Sicherung ihn enthält.

**Cloud-Ordner landen beim Zurückschreiben neben dem Original**, nicht darin:

| In der Sicherung | Wird zurückgeschrieben nach |
| --- | --- |
| `C:\Users\<Name>\OneDrive` | `C:\Users\<Name>\OneDrive_wiederhergestellt` |
| `C:\Users\<Name>\OneDrive - Muster GmbH` | `C:\Users\<Name>\OneDrive - Muster GmbH_wiederhergestellt` |
| `C:\Users\<Name>\HiDrive` | `C:\Users\<Name>\HiDrive_wiederhergestellt` |

Im echten Cloud-Ordner arbeitet der Cloud-Client: Er hielte jede zurückgeschriebene
Datei für geändert und lüde sie erneut hoch, in geteilten Ordnern entstünden
Dubletten und Konflikte. Daneben abgelegt lässt sich in Ruhe vergleichen und von
Hand übernehmen, was noch fehlt. Bei einer späteren Sicherung gilt eine solche
`…_wiederhergestellt`-Kopie als gewöhnlicher Ordner und wird mitgesichert — sie wird
ja nicht synchronisiert.

<div align="center">
<img src="docs/images/cloud-prompt.png" alt="Rückfrage mit den erkannten Cloud-Anbietern" width="440">
</div>

### Einzelne Ordner des Profils abwählen

Ist **Windows Benutzerprofil** angehakt, steht daneben **Anpassen …** (derselbe Knopf wie
in CLInstall). Er öffnet die Ordner des Profils mit ihrer Größe – Desktop, Dokumente,
Downloads, Bilder, Musik, Videos und alle eigenen Ordner, in der Reihenfolge des Explorers.
Was abgewählt ist, wird nicht gesichert; beim Wiederherstellen zeigt die Liste die Ordner
der Sicherung, und was abgewählt ist, bleibt auf dem PC, wie es ist. Danach heißt der Knopf
**Angepasst …**, der Tooltip nennt die abgewählten Ordner, und das Protokoll vermerkt sie
beim Lauf. AppData und die Cloud-Ordner stehen nicht in der Liste, sie haben ihre eigenen
Haken; Dateien direkt im Profilordner kommen immer mit. Wird der Desktop abgewählt, sichert
*Design & Desktop* die Verknüpfungen der Desktop-Symbole selbst mit.

<div align="center">
<img src="docs/images/profile-folders.png" alt="Die Ordner des Benutzerprofils mit ihren Größen, Downloads und Gespeicherte Spiele abgewählt" width="460">
</div>

### Auf einen anderen Rechner, zu einem anderen Benutzer

Gesichert wird zum Beispiel der Benutzer *Besitzer*, auf dem neuen Rechner heißt er
*Anwender*. Zurückgeschrieben wird immer in das Profil, das im Feld
*Benutzerprofil* gewählt ist, also nach `C:\Users\Anwender`:

- Ein Profil, das es dort nicht gibt, legt das Tool nicht an, sondern bricht mit
  einem Hinweis ab. Ein neuer Benutzer muss sich vorher einmal angemeldet haben,
  erst dann legt Windows sein Profil an.
- Pfade aus der Sicherung (etwa der des Hintergrundbilds) werden ins gewählte
  Profil übertragen: `C:\Users\Besitzer\Pictures\…` wird zu `C:\Users\Anwender\Pictures\…`.
- Die zurückgeschriebenen Dateien erben die Zugriffsrechte des Zielprofils. Sie
  gehören damit dem neuen Benutzer, nicht dem alten.
- Die Registry-Dateien des Zielbenutzers (`NTUSER.DAT` …) werden nie überschrieben.
- **Firefox und Thunderbird** führen für jede Installation ein eigenes Standardprofil,
  gebunden an ihren Ordner. Lief Firefox auf dem alten Rechner als 32-Bit-Fassung
  (`C:\Program Files (x86)\Mozilla Firefox`), installiert winget auf dem neuen aber die
  64-Bit-Fassung (`C:\Program Files\Mozilla Firefox`), legte Firefox ein neues, leeres
  Profil an. Das Tool trägt das zurückgeschriebene Profil deshalb als Standard jeder
  Installation auf diesem Rechner ein und nennt im Protokoll Profil und Ordner.
  Lief auf dem alten Rechner Firefox ESR, kommt hier die aktuelle Fassung – auch
  beim Winget-Import, damit nicht zwei Firefox nebeneinander liegen; sie übernimmt
  das Profil aus ESR.
  Lief das Profil zuletzt mit einer neueren Hauptversion als der hier installierten
  (ESR statt der normalen Fassung …), meldet es, dass Firefox zu aktualisieren ist –
  sonst legte Firefox ebenfalls ein leeres Profil an.
  Pfade des alten Benutzers in `prefs.js` (Download-, Mailordner …) stellt es auf das
  neue Profil um. Mails von Thunderbird-Konten außerhalb des Profils (etwa `D:\Mail`)
  sichert es mit und schreibt sie an ihren Ort zurück.

### Ordner unter `C:\` – eigene Daten auf dem Systemlaufwerk

Oft liegen Daten nicht im Benutzerprofil, sondern direkt unter `C:\` – `C:\Daten`,
`C:\Scans`, der Export einer Branchensoftware. Hakt man **Ordner unter C:\ sichern**
an, öffnet sich eine Auswahlliste wie die Winget-Auswahl. **Übernehmen** merkt die
Ordner nur vor – gesichert wird wie bei jeder anderen Kachel erst mit
*Ausgewählte Aktionen starten*. Rechts in der Kachel öffnet **Anpassen …** die Liste wieder
zum Ändern; welche Ordner vorgemerkt sind, steht im Tooltip.
Wechselt man die Richtung (Sichern/Wiederherstellen) oder die Sicherung, ist die Wahl
verworfen.

- Neben jedem Ordner steht seine Größe, unten die Summe der Wahl; auch die
  Speicherprüfung rechnet die vorgemerkten Ordner mit. Vorgewählt ist beim Sichern
  nichts – was mit soll, entscheidet man selbst.
- **Windows-Standardordner ausblenden** steht von Anfang an: Was jede Windows-Installation
  dort anlegt (`Windows`, `Program Files`, `ProgramData`, `Users`, `PerfLogs`,
  `Recovery`, `$Recycle.Bin`, `System Volume Information`, dazu `XboxGames` der
  Xbox-App …), taucht erst auf, wenn der
  Haken weg ist. Blendet man sie wieder aus, fallen sie auch aus der Wahl.
- Verknüpfungen (Junctions wie `Documents and Settings`) erscheinen nie, ebenso der
  Ordner, in dem die Sicherung selbst liegt.
- Gesichert wird nach `C-Ordner\<Name>`. Beim **Wiederherstellen** zeigt die Liste, was
  in der Sicherung liegt (alles vorgewählt), und schreibt es nach `C:\<Name>` zurück.
  Gibt es den Ordner dort schon, wird er ergänzt: Eigenes bleibt, und ist eine Datei
  dort neuer als in der Sicherung, bleibt sie ebenfalls.

<div align="center">
<img src="docs/images/folder-selection.png" alt="Auswahlliste der Ordner unter C:\ mit Größen, Windows-Standardordner ausgeblendet" width="460">
</div>

### Design & Desktop: Wo lag was?

Nach einer Neuinstallation ist der Desktop leer, und kaum jemand weiß noch, wo seine
Verknüpfungen lagen. Die Kachel **Design & Desktop** fasst alles zusammen, was zum
Aussehen des Arbeitsplatzes gehört – und jeder Teil davon ist einzeln wählbar, so wie bei
*Ordner unter C:\*: Beim Anhaken erscheint eine Liste mit zehn Punkten in drei Gruppen, jede
mit einer linken und einer rechten Spalte:

| Gruppe | Links | Rechts |
| --- | --- | --- |
| **Desktop und Taskleiste** | Desktop-Symbole, Taskleiste | Desktop-Symbole-Alle, Desktop-Foto |
| **Theme** | Farben, Akzentfarbe | Hintergrund |
| **Einstellungen** | Start, Angeheftete Programme | Mauszeiger, Ordneroptionen |

<div align="center">
<img src="docs/images/design-selection.png" alt="Die Liste von Design & Desktop beim Sichern: drei Gruppen mit je zwei Spalten und einem Pfeil zum Einklappen, neun von zehn Punkten gewählt" width="460">
</div>

Der Haken vor einer Gruppe wählt alle ihre Punkte an oder ab; ist nur ein Teil gewählt,
zeigt er das an, und ein Klick wählt die ganze Gruppe. Der Pfeil davor klappt die Gruppe
zu wie in CLInstall, **Alle einklappen** oben rechts alle auf einmal; die Überschrift zählt
weiter mit („Desktop und Taskleiste (2 von 3)“). Unter jedem Punkt steht beim
Sichern, was dazugehört, beim Wiederherstellen, was die Sicherung davon enthält (etwa
„dunkel“, „#0063B1“); was sie nicht enthält, ist ausgegraut. „Übernehmen“ merkt die Auswahl
nur vor; los geht es mit *Ausgewählte Aktionen starten*. **Anpassen …** in der Kachel öffnet
die Liste wieder; was vorgemerkt ist, steht im Tooltip. Die **Schriftarten** sind eine eigene Kachel daneben. Beim Sichern ist alles
außer dem Foto und *Desktop-Symbole-Alle* vorgewählt; was nicht gewählt ist, kommt auch
nicht in die Sicherung. Beim Wiederherstellen ist vorgewählt, was in der Sicherung liegt –
das Foto nur, wenn es weder Symbolpositionen noch angeheftete Programme gibt (dann ordnet
man nach ihm). Bis 1.3.0 hatte die Kachel dafür drei eigene Haken (*Design*,
*Symbole + Taskleiste*, *Screenshot*).

**Desktop-Symbole** (wie *DesktopOK*), nur der Desktop des Benutzers: Das Tool merkt sich,
welches Symbol wo liegt, und setzt beim Wiederherstellen jedes wieder an seine Stelle —
automatisch.
**Desktop-Symbole-Alle**: alle Desktop-Symbole – die des Benutzers wie bei
*Desktop-Symbole*, dazu die Verknüpfungen der gemeinsamen Desktops. **Public** (`C:\Users\Public\Desktop`) zeigt
Windows jedem Benutzer – Installationsprogramme legen ihre Symbole meist dort ab.
**Default** (`C:\Users\Default\Desktop`) ist die Vorlage für neue Benutzerkonten. Gesichert
werden nur die Verknüpfungen (`.lnk`, `.url`) nach `Desktop-Symbole-Alle\Public` und
`Desktop-Symbole-Alle\Default`; Ordner und Dateien dort nennt das Protokoll. Beim
Wiederherstellen kommen fehlende Verknüpfungen in dieselben Ordner neben dem gewählten
Profil, vorhandene bleiben unangetastet, Verweise auf den alten PC werden entfernt. Von
*Desktop-Symbole* und *Desktop-Symbole-Alle* lässt sich immer nur einer anhaken – der
zweite enthält den ersten.
**Angeheftete Programme**: Das Tool sichert die **an die Taskleiste angehefteten
Symbole** samt Reihenfolge und heftet sie wieder an (der Explorer startet dafür kurz neu).

- **Ohne Benutzerprofil:** Die Symbole selbst sind Dateien und Verknüpfungen im
  Desktop-Ordner des Profils und kommen normalerweise mit dem Profil zurück. Wird das
  Profil nicht mitgesichert (oder liegt der Desktop außerhalb des gesicherten Teils,
  etwa in OneDrive ohne *Cloud-Anbieter*), wären nur ihre Positionen in der Sicherung.
  Dann sichert der Punkt die **Verknüpfungen** vom Desktop mit (`.lnk` und
  Internetverknüpfungen `.url`, nach `Desktop-Symbole\Desktop`). **Ordner und Dateien**
  auf dem Desktop (Dokumente, Bilder, Videos …) sichert nur die Profilsicherung – ein
  Desktop kann viele Gigabyte enthalten; das Protokoll nennt, was deshalb nicht in der
  Sicherung ist. Das sagt das Tool schon beim Start – in einem Fenster wie beim
  Akkubetrieb („Trotzdem fortfahren?“) und im Protokoll. Dazu eine Warnung, dass ein Teil
  der Symbole nach der Wiederherstellung womöglich nicht funktioniert: Verknüpfungen auf
  Dokumente, Bilder & Co. im Profil zeigen ins Leere, weil diese Daten nicht gesichert
  wurden – das Protokoll nennt die betroffenen. Verknüpfungen auf Programme, auch auf
  nur für den Benutzer installierte wie Discord oder Spotify, gehen wieder, sobald das
  Programm installiert ist. Beim Wiederherstellen kommen fehlende Verknüpfungen vor dem
  Anordnen auf den Desktop, vorhandene bleiben unangetastet. Verknüpfungen, deren Ziel
  hier fehlt, und Ordner oder Dateien vom alten Desktop, die nicht in der Sicherung
  sind, nennt das Protokoll.

- Gelesen und gesetzt wird über die Schnittstelle, die der Explorer für seinen
  Desktop selbst anbietet. Zugeordnet wird über den Namen im Desktop-Ordner
  (`Rechnung.pdf`, beim Papierkorb seine Kennung), also unabhängig von der Sprache:
  Der „Papierkorb“ findet auch den „Recycle Bin“.
- Ist der Desktop auf dem neuen Rechner anders groß (anderer Monitor, andere
  Auflösung), werden die Stellen im selben Verhältnis umgerechnet. Was am rechten
  Rand lag, liegt wieder am rechten Rand.
- *Symbole automatisch anordnen* wird dafür ausgeschaltet — sonst reihte Windows die
  Symbole sofort wieder neu. *Am Raster ausrichten* wird so eingestellt, wie es beim
  Sichern war. War beim Sichern *automatisch anordnen* an, ist es danach wieder an.
- Systemsymbole wie *Dieser PC* oder der Benutzerordner sind auf einem frisch
  eingerichteten Rechner meist ausgeschaltet. Lagen sie beim Sichern auf dem Desktop,
  schaltet das Tool sie ein (wie unter *Desktopsymboleinstellungen*) und setzt sie an
  ihre Stelle, auch wenn der Benutzerordner hier anders heißt.
- Symbole, die es auf dem neuen Desktop (noch) nicht gibt, nennt das Protokoll. Am
  besten läuft der Punkt deshalb zusammen mit Benutzerprofil und Programmen — er
  kommt in der Warteschlange ohnehin zuletzt. Verknüpfungen, die nicht aus dem
  Profil stammen (meist vom öffentlichen Desktop für alle Benutzer), nennt es
  getrennt: Sie erscheinen erst mit ihrem Programm – oder gleich mit
  *Desktop-Symbole-Alle*, das sie mitsichert. Danach den Punkt einfach noch einmal
  ausführen.
- **Angeheftete Programme:** Gesichert werden die angehefteten Verknüpfungen (Ordner
  `User Pinned\TaskBar` im Profil) und ihre Reihenfolge samt angehefteter Store-Apps
  (Registry-Schlüssel `Taskband`). Der Explorer liest beides nur beim Start. Beim
  Wiederherstellen startet er deshalb kurz neu, offene Explorer-Fenster schließen sich
  dabei. Erst danach kommen die Desktop-Symbole an ihre Stelle. Symbole von Programmen,
  die auf dem neuen Rechner noch fehlen, werden erst mit dem Programm sichtbar. Der
  Punkt läuft deshalb nach dem Winget-Import.
- Die Taskleiste ordnet ein angeheftetes Symbol über seine App-Kennung einem
  Programm zu. Liegt ein Programm hier woanders als auf dem alten Rechner (64 statt
  32 Bit wie Firefox, ein anderer Ort laut Windows), passt das Tool Kennung und
  Verknüpfung an. Programme, die es noch gar nicht gibt, nennt das Protokoll – nach
  ihrer Installation den Punkt erneut ausführen.
- Nach dem Neustart des Explorers sieht das Tool nach: ob Windows die Einträge
  behalten hat (sonst ein zweiter Versuch) und welche Symbole die Taskleiste
  tatsächlich zeigt. Fehlt eins, obwohl das Programm installiert ist, steht das als
  Fehler im Protokoll – nicht als Erfolg.
- Gespeichert wird `Desktop-Symbole\Symbolpositionen.json`, für die angehefteten Programme
  `Angeheftete-Programme\` (`Taskleiste.json` und die Verknüpfungen) im Backup-Ziel.

**Desktop-Foto**: Das Tool fotografiert den Desktop, und zwar **ein Bild pro Monitor**:
alle im selben Moment, jedes in Größe und voller Auflösung seines Monitors, auch bei
skalierten Bildschirmen. Damit die Symbole frei liegen, legt es dafür für einen Moment
alle Programmfenster beiseite und holt sie danach **genau so zurück, wie sie waren**:
in derselben Reihenfolge, maximierte wieder maximiert, das zuletzt aktive Fenster
wieder vorn. Die Bilder landen im Ordner `Desktop-Screenshot`:

| Monitore | Bilder |
| --- | --- |
| einer | `Bildschirm-1.png` |
| mehrere | `Bildschirm-1-Hauptbildschirm.png`, `Bildschirm-2.png` … |

Die Nummern folgen Windows (`\\.\DISPLAY2` → `Bildschirm-2.png`) und stimmen meist mit
denen unter *Einstellungen → Anzeige → Identifizieren* überein. Beim
**Wiederherstellen** öffnet das Tool jedes Bild in einem eigenen Fenster — zum
Nachsehen und Anordnen von Hand.

Beim Wiederherstellen ist nur wählbar, was in der Sicherung liegt: Enthält sie nur
Symbole und angeheftete Programme, lässt sich *Desktop-Foto* in der Liste nicht wählen und umgekehrt. Sicherungen
früherer Versionen (getrennte Kacheln *Design* und *Desktop-Layout*) lassen sich
weiter wiederherstellen.

> Beides betrifft den Desktop, der gerade zu sehen ist. Ist ein anderer Benutzer
> angemeldet als der, dessen Profil gewählt ist — etwa der Techniker —, tut das Tool
> nichts und sagt das im Protokoll: Es erwischte den falschen Desktop.

#### Aufbau der Sicherung

Seit 1.3.5 liegt jeder Teil von *Design & Desktop* und die Schriftarten in einem eigenen
Ordner:

| Ordner | Inhalt |
|---|---|
| `Design\Hintergrund` | `Hintergrund.json`, bei einem Bild die Datei daneben |
| `Design\Farben`, `Design\Akzentfarbe`, `Design\Mauszeiger`, `Design\Taskleiste`, `Design\Start`, `Design\Ordneroptionen` | je eine Datei mit dem Namen des Ordners (`Farben.json` …); in `Taskleiste.json` auch „automatisch ausblenden“ |
| `Schriftarten` | `Schriftarten.json` und die Schriftdateien |
| `Desktop-Symbole` | `Symbolpositionen.json`, dazu `Desktop\` mit den Verknüpfungen, wenn das Profil nicht mitgesichert wird |
| `Desktop-Symbole-Alle` | `Public\` und `Default\` mit den Verknüpfungen der gemeinsamen Desktops |
| `Angeheftete-Programme` | `Taskleiste.json` (Reihenfolge, angeheftete Apps) und die Verknüpfungen |
| `Desktop-Screenshot` | ein Bild pro Bildschirm |

Sicherungen älterer Versionen liest das Tool weiter: `Design\Design.json` (alles Design in
einer Datei, die Schriftarten in `Design\Schriftarten`), `Desktop-Symbole\Taskleiste`,
`Desktop-Symbole\Public` und `Desktop-Symbole\Default` sowie das noch ältere
`Hintergrundbild`. Fehlt ein neuer Ordner, nimmt es den Teil aus dem alten Aufbau. Wer in
einen alten Sicherungsordner sichert, bekommt die gesicherten Teile im neuen Aufbau; die
Schriftarten einer alten `Design.json` wandern dabei nach `Schriftarten`. Ältere Versionen
des Tools (1.3.0 und früher, auch die ersten drei Betas der 1.3.5) finden Design,
Schriftarten, angeheftete Programme und *Desktop-Symbole-Alle* in einer neuen Sicherung
nicht mehr – zum Wiederherstellen die 1.3.5 oder neuer nehmen.

### Speicherprüfung mit Ampel

Noch vor dem Start schätzt das Tool die Datenmenge — mit genau denselben
Ausschlüssen wie beim Kopieren — und vergleicht sie mit dem freien Platz am Ziel,
inklusive 10 % Reserve:

| Anzeige | Bedeutung |
| --- | --- |
| 🟢 grün | passt, mit Angabe, wie viel danach frei bleibt |
| 🟡 gelb | passt, aber knapp |
| 🔴 rot | reicht nicht — mit Angabe, wie viel fehlt |

Bei eingeschalteter *Auto-Berechnung* rechnet das Tool nach jeder Änderung der
Auswahl neu. Eine laufende Berechnung wird dabei abgebrochen und mit dem neuen Stand
wiederholt.

### Winget: erst prüfen, dann arbeiten

Vor jedem Export und jedem Import prüft das Tool, ob winget **startet** *und* ob
seine **Paketquelle antwortet** — „vorhanden“ heißt noch nicht „funktionsfähig“.
Fehlt etwas, **hilft es sich zuerst selbst**:

1. **Nicht registriert** (typisch für ein frisch angelegtes Benutzerkonto): Es
   registriert den App-Installer für diesen Benutzer
   (`Add-AppxPackage -RegisterByFamilyName …`).
2. **Nicht installiert** — oder so alt, dass winget mit den heutigen Paketquellen nicht
   mehr zurechtkommt: Es lädt den App-Installer als MSIX-Bundle samt Abhängigkeiten
   (VCLibs, Windows App Runtime) aus dem neuesten Release von
   [github.com/microsoft/winget-cli](https://github.com/microsoft/winget-cli/releases)
   und installiert ihn. Das sind rund 300 MB, ein Microsoft Store ist nicht nötig;
   es klappt auch auf LTSC- und Server-Ausgaben.
3. **Paketquelle antwortet nicht:** Es setzt die Quellen zurück
   (`winget source reset --force`) und lädt sie neu.

Auch **mitten im Import** greift die Reparatur: Scheitert ein Programm nicht am Paket,
sondern an winget selbst (etwa `0x8A150009`, „higher schema version“), setzt das Tool
die Quellen zurück und versucht es erneut. Hilft das nicht, aktualisiert es den
App-Installer von GitHub. Bleibt winget unbrauchbar, bricht der Import mit einer
Meldung samt Abhilfe ab, statt jedes weitere Programm einzeln scheitern zu lassen.
Browser, die beim Wiederherstellen ihres Profils fehlen, installiert es auf demselben
Weg nach.

Erst wenn das alles nicht hilft, kommt eine Meldung, und zwar vor der ersten Kopie und
nicht nach zwanzig Minuten Profilsicherung. Jeder Versuch steht im Protokoll. Stehen
weitere Aktionen an, lässt sich der winget-Schritt überspringen, ohne den Rest zu
verlieren.

<div align="center">
<img src="docs/images/winget-check.png" alt="Hinweis, dass winget nicht einsatzbereit ist, mit Lösungsweg" width="440">
</div>

Beim **Export** wird die Liste um Zusatz- und Laufzeitpakete bereinigt (etwa die
Visual-C++-Laufzeiten); Programme, die es bei Winget nicht gibt — Firmensoftware,
Eigenentwicklungen —, landen in `Winget\Nicht-zugeordnete-Programme.txt`. Eine
vorhandene Liste wird erst ersetzt, wenn die neue vollständig ist.

Beim **Wiederherstellen** wird gezielt ausgewählt, was installiert werden soll:

<div align="center">
<img src="docs/images/winget-selection.png" alt="Auswahldialog für die Winget-Wiederherstellung" width="460">
</div>

Manche Setups laufen nicht mit Administratorrechten, das Tool aber immer. Dann geht
es so weiter:

1. **Setup für alle Benutzer:** Hat das Paket eins, versucht winget es damit noch
   einmal (`--scope machine`). So kommt etwa Visual Studio Code mit.
2. **Als angemeldeter Benutzer:** Gibt es keins (Spotify), installiert das Tool das
   Programm ohne Administratorrechte für den Benutzer, der am Bildschirm angemeldet
   ist. Das geschieht über eine kurze Aufgabe in der Aufgabenplanung, die danach
   gleich wieder entfernt wird.
3. Geht auch das nicht, steht im Protokoll, wie sich das Programm danach von Hand
   installieren lässt.

### Ein eigener Ordner je Sicherung

Als Ziel genügt das Laufwerk: Wer `G:\` wählt, sieht im Feld sofort einen eigenen
Ordner mit Rechnername und Datum —

```
G:\DASI_DESKTOP-7K4Q2M_10_11_2026
```

So liegen mehrere Rechner sauber nebeneinander, statt sich im Wurzelverzeichnis
gegenseitig zu überschreiben. Gesichert wird genau dorthin, wo das Feld zeigt;
angelegt wird der Ordner beim Start. Der Schalter **Eigener Ordner** (Vorgabe: an)
lässt sich abschalten — dann zeigt das Feld wieder `G:\`, und die Sicherung geht
direkt dorthin.

**Eine vorhandene Sicherung wird aktualisiert**, statt daneben einen weiteren Ordner
anzulegen: Ist das Gewählte selbst schon eine Sicherung (ein `DASI_…`-Ordner oder ein
Ordner mit Sicherungsinhalt), geht die neue Sicherung genau dort hinein. Ebenso bei
einer zweiten Sicherung am selben Tag — der Ordnername ist derselbe. Das Profil wird
dabei abgeglichen: Was es auf dem Rechner nicht mehr gibt, verschwindet auch aus der
Sicherung. Stammt der Ordner erkennbar von einem **anderen Rechner**
(`DASI_ALTPC_…`), fragt das Tool vorher nach. Beim **Wiederherstellen** wirkt der
Schalter nicht; dort zeigt das Feld genau den gewählten Ordner.

### Schnellauswahl der Benutzerprofile

Alle echten Profile unter `C:\Users` stehen im Dropdown bereit. System- und
Dienstprofile werden automatisch herausgefiltert, sodass nur relevante Konten
erscheinen.

### Zweisprachig und mit Hell-/Dunkelmodus

Die gesamte Oberfläche inklusive Aktivitätsprotokoll lässt sich zwischen
**Deutsch** und **Englisch** umschalten. Sprache und Farbschema werden beim Start
aus den Windows-Einstellungen übernommen und lassen sich jederzeit über das
Sonne-/Mond-Symbol und das Sprach-Dropdown ändern. Das Farbschema gilt auch für
alle Dialoge, etwa Rückfragen und die Winget-Auswahl.

<div align="center">
<img src="docs/images/light-english.png" alt="Hauptfenster im hellen Design auf Englisch, nach einer Wiederherstellung" width="850">
</div>

### Nachvollziehbares Protokoll und ehrliche Bilanz

Jeder Schritt wird in Echtzeit protokolliert. Das Protokoll scrollt automatisch mit,
hält aber an, sobald man zum Nachlesen nach oben scrollt. Mit **Log: an** erscheint
zusätzlich die vollständige Robocopy-Ausgabe Datei für Datei.

Am Ende steht eine Bilanz — *4 von 4 erfolgreich, 0 Fehler* —, und dieselbe Übersicht
landet als Datei im Backup-Ziel: `Sicherung-Protokoll_<Rechner>_<Datum>.txt` bzw.
`Wiederherstellung-Protokoll_…`. Darunter steht der ganze Ablauf des Durchgangs, so
lässt sich auch später noch nachlesen, was bei welcher Aktion geschah. Eine Aktion
zählt nur dann als erfolgreich, wenn sie ohne einen einzigen Fehler durchlief.

### Debug-Protokoll für die Fehlersuche

Für die Fehlersuche lässt sich das Tool mit dem Schalter `-Debug` starten (auch
`/Debug` oder `--debug`), etwa über eine Verknüpfung oder die Eingabeaufforderung:

```cmd
WindowsDaSiTool.exe -Debug
```

Dann schreibt es alles mit, was es tut und was ihm passiert – in eine Datei auf dem
Desktop, neben dem Absturzbericht: `WindowsDaSiTool_Debug_<Datum>_<Uhrzeit>.log`.
Darin steht mit Zeit auf die Millisekunde:

| Bereich | Was mitgeschrieben wird |
| --- | --- |
| `Start` | Fassung, Befehlszeile, Windows-Fassung, Konto und Rechte, Sprache, Ort der Datei |
| `Klick`, `Auswahl`, `Eingabe`, `Taste` | jeder Klick mit Aufschrift und Zustand, jede Auswahl, jede Eingabe beim Verlassen des Felds, Enter/Escape/F-Tasten – nie Buchstaben |
| `Fenster`, `Dialog` | jedes Fenster, das auf- und zugeht, jede Rückfrage samt Antwort |
| `Protokoll`, `Zustand` | jede Zeile des Protokolls im Fenster, beschäftigt oder frei, Pfade, Sprache, Fortschritt |
| `Aktion` | Beginn und Ende jeder Aktion der Warteschlange mit Dauer und Ergebnis |
| `Prozess` | jedes gestartete Programm (robocopy, netsh, PrintBrm, winget, PowerShell) mit Befehl, PID, Rückgabewert, Dauer und Ausgabe |
| `Netz` | jeder Abruf (Update-Prüfung, Download) mit Antwort, Größe und Dauer |
| `Ausnahme`, `Absturz` | jede Ausnahme, auch die abgefangenen, mit der Stelle im Programm |

Der Fenstertitel endet dann auf „– Debug“, und nach einem Update startet die neue
Fassung wieder mit dem Schalter. Werte wie `key=`, `token=` oder `password=` in Adressen
und Befehlen stehen als `***` darin. Ohne den Schalter entsteht keine Datei, und das
Tool verhält sich wie immer.

### Für lange Sicherungen gerüstet

- Läuft ein Notebook im **Akkubetrieb**, warnt das Tool vor dem Start und fragt nach.
- Während des Laufs geht der Rechner **nicht in den Standby**, und das Tool arbeitet
  mit erhöhter Priorität. Beides wird danach vollständig zurückgesetzt — an den
  Energieeinstellungen von Windows ändert sich nichts.
- Browser und Thunderbird werden vor dem Kopieren **automatisch geschlossen**, damit
  keine Datei mitten im Schreiben gesichert wird.

---

## Selbstaktualisierung

Beim Start holt das Programm **eine** Datei:

```
https://raw.githubusercontent.com/Tinnitus97/Windows.DaSi.Tool/HEAD/update.json
```

Gibt es eine neuere Fassung, erscheint über dem Protokoll ein gelber Streifen
mit zwei Schaltflächen — **Was ist neu?** und **Jetzt aktualisieren**. Gibt es
nichts, bleibt er unsichtbar.

**Heruntergeladen und ersetzt wird nichts ohne Rückfrage.** Vor dem Austausch
wird die **SHA256-Summe** der geladenen Datei mit der Angabe aus `update.json`
verglichen; stimmt sie nicht, wird die Datei verworfen.

Eine laufende EXE kann sich unter Windows nicht selbst überschreiben. Deshalb
schreibt das Programm ein kleines Skript nach `%TEMP%\WindowsDaSiTool-Update`,
das die Datei ersetzt, sobald sich das Programm beendet hat, und die neue Fassung
startet. Schlägt das fehl — fehlende Schreibrechte, oder das Programm läuft anderswo
aus demselben Ordner —, öffnet sich eine Erklärung mit beiden Pfaden im Editor, und
die bisherige Fassung startet wieder. Umlaute im Benutzernamen (`C:\Users\Jürgen`)
sind kein Hindernis.

> **Umstieg von 1.0.x auf 1.1.0:** Diesen einen Austausch erledigt noch das
> Austauschskript der alten Fassung. Das Programm braucht dabei rund eine Minute, bis
> es neu startet. Bei einem **Umlaut im Benutzernamen** scheitert das alte Skript —
> dort die neue EXE einmal von Hand aus den
> [Releases](https://github.com/Tinnitus97/Windows.DaSi.Tool/releases) holen. Ab 1.1.0
> ist beides behoben.

**Vorabversionen (Betas)** bekommen eingesetzte Programme nicht angeboten: Sie stehen in den
[Releases](https://github.com/Tinnitus97/Windows.DaSi.Tool/releases) als *Pre-release* und
werden von Hand geholt, `update.json` bleibt dabei auf der letzten fertigen Version. Eine
Beta trägt ihre Endung in der Nummer (Titelleiste: *1.3.5 Beta 4*) und gilt als älter als die
fertige Version – sobald die erscheint, meldet die Beta sie beim Start.

Für ein internes Spiegelverzeichnis lässt sich in `Update-Url.txt` **neben der
EXE** eine abweichende Adresse hinterlegen — eine Zeile, vollständige
`https://…`-Adresse.

> Warum nicht `api.github.com`? Die Schnittstelle erlaubt ohne Anmeldung nur 60
> Abrufe je Stunde und IP-Adresse — in einer Firma sitzen alle Rechner hinter
> derselben Adresse. `raw.githubusercontent.com` kennt diese Grenze nicht.

Wie eine neue Fassung veröffentlicht wird — im Browser, in GitHub Desktop oder
auf der Kommandozeile — steht in **[docs/RELEASING.md](docs/RELEASING.md)**.

---

## Systemanforderungen

| Anforderung | Details |
| --- | --- |
| **Betriebssystem** | Windows 10 oder Windows 11 (64 Bit) |
| **Berechtigungen** | Administratorrechte — die UAC-Abfrage erfolgt automatisch beim Start |
| **Dateisystem** | Das Backup-Ziel muss auf einem **NTFS**-Laufwerk liegen (Robocopy-Voraussetzung) |
| **.NET** | Nicht erforderlich — die Laufzeit ist in der EXE enthalten |
| **Winget** | Nur für *Programme exportieren/installieren*: der *App-Installer* (unter Windows 11 vorinstalliert). Fehlt er, installiert das Tool ihn selbst von GitHub nach — dafür braucht es eine Internetverbindung |

---

## Nutzung

1. Aktuelle `WindowsDaSiTool.exe` aus dem [Releases-Bereich](https://github.com/Tinnitus97/Windows.DaSi.Tool/releases) herunterladen.
2. EXE starten und die UAC-Abfrage mit **Ja** bestätigen.
3. Über die **Schnellauswahl** das Benutzerprofil wählen (oder per `...` manuell suchen).
4. Das **Backup-Ziel** festlegen — ein Ordner auf einem NTFS-Laufwerk. Mit *Eigener
   Ordner: AN* genügt das Laufwerk (`G:\`) — das Feld zeigt dann sofort `G:\DASI_…`.
   Eine vorhandene Sicherung als Ziel wird aktualisiert.
   Zum Wiederherstellen den gewünschten `DASI_…`-Ordner wählen.
5. Modus **Sichern** oder **Wiederherstellen** wählen und die gewünschten Punkte ankreuzen.
   *AppData* und *Cloud-Anbieter* nur bei Bedarf dazunehmen. Ausgegraute Punkte gibt es
   beim Benutzer bzw. in der Sicherung nicht — der Tooltip nennt den Grund.
   **Anpassen …** neben einer Kachel wählt beim Benutzerprofil einzelne Ordner ab und ändert
   bei *Ordner unter C:\* und *Design & Desktop* die vorgemerkte Auswahl.
6. Auf die **Speicherzeile** achten: Grün heißt, der Platz reicht.
7. **Ausgewählte Aktionen starten** — während des Laufs steht an der Stelle des
   Knopfs die aktuelle Aktion mit Fortschrittsbalken, die Einzelheiten erscheinen im
   Protokoll, die Bilanz am Ende zusätzlich als Datei im Backup-Ziel.

> **Hinweis zu Passwörtern:** Gespeicherte Browser-Passwörter sind im Profil-Backup
> verschlüsselt enthalten und funktionieren nach der Wiederherstellung auf demselben
> Rechner und Benutzerkonto wieder. Für einen Wechsel auf einen anderen Rechner nutze
> den Export-Dialog des jeweiligen Browsers (z. B. `edge://settings/passwords`).

---

## Technische Details

| | |
| --- | --- |
| **Sprache** | C# |
| **UI-Framework** | [Avalonia](https://avaloniaui.net/) 12.2.2 |
| **Zielplattform** | .NET 10 (LTS), `win-x64`, festgelegt in `global.json`. Die veröffentlichte EXE ist mit Native AOT gebaut, ohne die C++-Werkzeuge von Visual Studio baut `build.ps1` sie gekürzt und vorübersetzt (siehe [Selbst bauen](#selbst-bauen)) |
| **Dateioperationen** | Robocopy mit Spiegelung, Ausschlusslisten und Multithreading |
| **Prozess-Handling** | Browser und Thunderbird werden vor dem Backup automatisch geschlossen, um Dateikonflikte zu vermeiden |
| **Fehlerbehandlung** | Unerwartete Fehler landen in `%USERPROFILE%\Desktop\WindowsDaSiTool_Absturz.log` |
| **Fehlersuche** | Mit `-Debug` gestartet, schreibt das Tool alles mit (`Services/DebugLog.cs`, `Views/DebugUi.cs`) – siehe [Debug-Protokoll](#debug-protokoll-für-die-fehlersuche) |
| **Prüfungen** | `tests/DaSiTests` prüft die Dienste: jede Aktion der Warteschlange an einem Testprofil, mit echtem robocopy, netsh und PrintBrm, dazu Design, Desktop-Foto, Symbole und Taskleiste am echten Desktop sowie das Austauschskript der Selbstaktualisierung. `tests/DaSiGuiTests` prüft die Oberfläche: das echte Hauptfenster ohne Bildschirm (Avalonia.Headless), bedient mit Mausklicks – Rückfragen, Warteschlange, Update-Streifen, Dialoge. winget ersetzt eine Attrappe (`tests/WingetFake`), installiert wird nichts. Läuft bei jedem Push unter Windows; `tools/coverage.py` meldet jede Funktion, die keine Prüfung ausführt |

### Selbst bauen

Voraussetzung ist das [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

> **Warum .NET 10 und nicht das neuere .NET 11?** Mit .NET 11 gebaut (Version
> 1.2.0) startete das Tool auf Windows-10-Rechnern nicht. Das Projekt ist deshalb
> in `global.json` auf .NET 10 (LTS) festgelegt. Ein daneben installiertes
> .NET 11 SDK stört nicht, `dotnet` nimmt hier trotzdem das 10er-SDK. Allgemein gilt:
> Gebaut wird immer mit der **neuesten LTS-Version** von .NET, nie mit einer
> neueren STS-Version. Die Workflows holen sich ihr SDK dafür über
> `.github/actions/dotnet-lts` aus der Versionsliste von Microsoft, und die
> wöchentliche Prüfung meldet sich, sobald eine neue LTS-Version erscheint und die
> Projektdateien nachgezogen werden müssen.

```powershell
git clone https://github.com/Tinnitus97/Windows.DaSi.Tool.git
cd Windows.DaSi.Tool
.\build.ps1
```

Die fertige EXE liegt anschließend im Ordner `publish`.

| Parameter | Wirkung |
| --- | --- |
| `.\build.ps1` | Native AOT, wenn die C++-Werkzeuge von Visual Studio da sind, sonst gekürzt und vorübersetzt (`Bauart.targets`) — beides läuft ohne installiertes .NET |
| `.\build.ps1 -Mode aot` | Native AOT oder Abbruch, ohne stillen Rückfall |
| `.\build.ps1 -Mode selfcontained` | Ohne C++-Werkzeuge: EXE mit eingepacktem .NET, gekürzt und vorübersetzt |
| `.\build.ps1 -Mode framework` | Deutlich kleinere EXE, setzt .NET 10 Desktop Runtime voraus |
| `.\build.ps1 -Sign` | Signiert die EXE, um SmartScreen-Warnungen zu reduzieren |

**Native AOT** übersetzt alles vorab in Maschinencode: kleinste EXE, schnellster Start. Am
Skript-Launcher, der genauso aufgebaut ist, gemessen: 0,4 s bis zum fertigen Fenster
(gekürzt und vorübersetzt 0,8 s, vorher 1,8 s). Zum **Bauen** braucht es die C++-Werkzeuge von
Visual Studio („Desktopentwicklung mit C++“), zum Ausführen nichts. Ohne sie baut `build.ps1`
gekürzt und vorübersetzt und sagt, wie sie dazukommen.

Damit das geht, laufen Verknüpfungen, Desktop-Symbole, Hintergrund und Taskleiste über vom
Compiler erzeugte COM-Schnittstellen (`[GeneratedComInterface]`, `Services/ComObjects.cs`), und
JSON läuft über erzeugten Code (`Services/DaSiJson.cs`) statt über Reflection. Das in .NET
eingebaute COM ist in jeder Bauart abgeschaltet – ein `[ComImport]` fiele sofort auf, nicht erst in
der fertigen EXE. Skia, HarfBuzz und ANGLE (die Grafik von Avalonia) stecken gepackt in der EXE;
`Services/NativeDlls.cs` legt sie beim Start mit Prüfsumme in den Temp-Ordner. `tests\Starttest.ps1`
startet die fertige EXE einmal und prüft, ob das Fenster erscheint und keine Grafik-DLL von
woanders geladen wurde; `build.yml` und `release.yml` rufen ihn auf.

> **Fehler `MSB4236 … "Microsoft.NET.SDK.WorkloadAutoImportPropsLocator" wurde nicht gefunden`?**
> Dann kann die .NET-Installation des Rechners ihre Workloads nicht auflösen.
> `build.ps1` erkennt das und baut ohne Workload-Auflösung weiter. Das Projekt
> braucht keine Workloads, die EXE ist bytegenau dieselbe. Wer `dotnet` direkt
> aufruft (etwa für die Prüfungen unten), setzt vorher in derselben PowerShell
> `$env:MSBuildEnableWorkloadResolver = 'false'`. Dauerhaft beheben lässt es sich
> durch Reparieren oder Neuinstallieren des .NET SDK.

Die Prüfungen (unter Windows, als Administrator – sie stellen Hintergrund,
Taskleiste und Desktop-Symbole wirklich um und wieder zurück):

```powershell
dotnet run --project tests/DaSiTests -c Release     # Dienste
dotnet run --project tests/DaSiGuiTests -c Release  # Oberfläche
```

Mit Abdeckungsbericht wie in der CI (`dotnet tool restore` holt coverlet):

```powershell
dotnet tool restore
dotnet build tests/DaSiGuiTests -c Release -p:DebugType=portable -p:DebugSymbols=true
dotnet coverlet tests/DaSiGuiTests/bin/Release/net10.0-windows/DaSiGuiTests.dll `
  --target tests/DaSiGuiTests/bin/Release/net10.0-windows/DaSiGuiTests.exe `
  --include "[WindowsDaSiTool]*" --format cobertura --output coverage/gui.xml
python tools/coverage.py coverage/gui.xml
```

---

## Hinweis zu SmartScreen

Die EXE ist nicht mit einem kostenpflichtigen Zertifikat signiert. Windows zeigt
beim ersten Start daher möglicherweise eine SmartScreen-Warnung. Über
**Weitere Informationen → Trotzdem ausführen** lässt sie sich starten. Wer die
Warnung vermeiden möchte, kann das Projekt selbst bauen und mit einem eigenen
Zertifikat signieren.

---

## Changelog

Alle Änderungen sind in der [CHANGELOG.md](CHANGELOG.md) dokumentiert.

---

## Lizenz

Dieses Projekt steht unter der [MIT-Lizenz](LICENSE).
