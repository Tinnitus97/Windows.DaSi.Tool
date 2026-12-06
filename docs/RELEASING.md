# Veröffentlichen

Ein Stand, ein Etikett, ein `update.json`.

| | |
| --- | --- |
| **Was** | `WindowsDaSiTool.exe` |
| **Nummer** | aus `<Version>` in der `.csproj` |
| **Etikett** | `1.0.6` (auch `v1.0.6` oder `Version-1.0.6`) |
| **Ergebnis** | `WindowsDaSiTool.exe` + `SHA256SUMS.txt` an der Veröffentlichung |

---

## Ein neues Programm veröffentlichen

1. `<Version>` in der `.csproj` und `VersionString` in
   `ViewModels/MainWindowViewModel.cs` auf dieselbe Nummer setzen
   (und `app.manifest`, wenn du es sauber halten willst).
2. `CHANGELOG.md` ergänzen: den Abschnitt `## [Unveröffentlicht]` in
   `## [1.0.6] - JJJJ-MM-TT` umbenennen (gleiche Nummer wie in der `.csproj`).
   **Dieser Abschnitt wird der Text der Veröffentlichung** – samt Download und
   Prüfsumme, darunter die Liste, die GitHub selbst erzeugt (Pull Requests,
   Vergleich mit der Vorversion). `tools/release-notes.py` baut ihn; fehlt der
   Abschnitt, bricht der Workflow gleich am Anfang ab, und schon der normale
   Build (`build.yml`) meldet es. Ausprobieren:
   `python tools/release-notes.py --version 1.0.6 --repo Tinnitus97/Windows.DaSi.Tool --tag 1.0.6`
3. Committen und pushen (GitHub Desktop: *Commit* → *Push origin*).
4. Veröffentlichen — **einer** der drei Wege:

**a) Im Browser, ganz ohne Etikett** (am wenigsten Handgriffe)

> Reiter **Actions** → links *Release* → rechts **Run workflow** →
> Feld *Version number*: `1.0.6` → **Run workflow**

Das Etikett `1.0.6` legt der Workflow selbst an.

**b) In GitHub Desktop**

> Reiter **History** → Rechtsklick auf den obersten Commit → **Create Tag…** →
> `1.0.6` → dann **Push origin**

**c) Auf der Kommandozeile**

```bash
git tag 1.0.6
git push origin 1.0.6
```

Der Workflow prüft in jedem Fall, ob die Nummer zur `.csproj` passt (sonst
bricht er mit einer klaren Meldung ab), baut die EXE, bildet die Prüfsumme,
legt die Veröffentlichung an und schreibt `update.json` fort.

### Zwei Stolperstellen beim Etikett

**Der Name.** Der Workflow liest die Nummer aus dem Namen heraus, deshalb
funktionieren `1.0.6`, `v1.0.6` und `Version-1.0.6` gleichermaßen. Was **nicht**
funktioniert, ist ein Name ganz ohne dreiteilige Nummer (`release`, `neu`,
`v1.2`) — dann findet der Workflow nichts zum Bauen und bricht ab.

**Woran das Etikett hängt.** Ein Etikett zeigt auf **einen bestimmten Commit**,
nicht auf den Zweig. Der Workflow baut genau diesen Commit — und er läuft
überhaupt nur, wenn die Datei `.github/workflows/release.yml` **in diesem
Commit schon vorhanden** ist. Hängst du das Etikett versehentlich an einen
älteren Stand, passiert nichts: keine Veröffentlichung, nicht einmal ein
fehlgeschlagener Lauf im Reiter *Actions*.

> In GitHub Desktop passiert das leicht, weil *Create Tag…* im Reiter
> **History** auf **die gerade markierte Zeile** wirkt — nicht automatisch auf
> die oberste. Nach dem Setzen lohnt der Blick auf die Etikett-Markierung:
> Sie muss am obersten Commit kleben.

---

## Eine Vorabversion (Beta) veröffentlichen

Eine Beta ist zum Testen da – **nicht** für alle eingesetzten Programme.

1. Die Nummer bekommt eine Endung: `1.3.5-beta.1` (auch `-beta.2`, `-rc.1`,
   `-alpha.1`). Dieselbe Nummer in `<Version>` der `.csproj` und in
   `VersionString` in `ViewModels/MainWindowViewModel.cs`; in `app.manifest` nur
   die vier Zahlen (`1.3.5.0`).
2. `CHANGELOG.md`: der Abschnitt heißt `## [1.3.5-beta.1] - JJJJ-MM-TT`.
3. Committen, pushen, dann veröffentlichen – Etikett **mit Endung**. Eine Beta darf
   auch von einem anderen Zweig als `main` kommen.

   **a) Im Browser:** Reiter **Actions** → links *Release* → **Run workflow** →
   unter *Use workflow from* den **Zweig der Beta** wählen → *Version number*:
   `1.3.5-beta.1` → **Run workflow**. Das Etikett kommt an den gebauten Commit.

   **b) GitHub Desktop:** Zweig wählen → **History** → Rechtsklick auf den obersten
   Commit → **Create Tag…** → `1.3.5-beta.1` → **Push origin**.

   **c) Kommandozeile:**

   ```bash
   git tag 1.3.5-beta.1
   git push origin 1.3.5-beta.1
   ```

Der Workflow erkennt die Endung und

- markiert die Veröffentlichung als **Vorabversion** (nie *Latest*), Titel
  *Windows DaSi Tool 1.3.5 Beta 1*,
- setzt oben in den Text einen Hinweis, dass es eine Testversion ist,
- lässt **`update.json` unverändert**: Eingesetzte Programme bekommen die Beta
  nicht angeboten, sie wird nur von Hand heruntergeladen.

Die Beta selbst zeigt in der Titelleiste *1.3.5 Beta 1*. Die Update-Prüfung ordnet
sie **vor** der fertigen Version ein: Erscheint später `1.3.5`, meldet die Beta sie
beim Start und tauscht sich auf Wunsch selbst aus. Für die fertige Version die
Endung wieder entfernen (`.csproj`, `VersionString`) und den Abschnitt im
`CHANGELOG.md` in `## [1.3.5] - JJJJ-MM-TT` umbenennen.

---

## Wie das Programm davon erfährt

Es holt sich beim Start **eine** Datei:

```
https://raw.githubusercontent.com/Tinnitus97/Windows.DaSi.Tool/HEAD/update.json
```

Zwei Besonderheiten:

- **`HEAD` statt eines festen Zweignamens.** `HEAD` folgt immer dem
  Standardzweig — heute `main`. Ein fest eingetragener Name wäre eine stille
  Falle: Würde der Standardzweig später umbenannt, liefe die Abfrage ins Leere,
  und zwar in **jeder bereits verteilten EXE**. Die lässt sich dann nicht mehr
  nachbessern — sie holt ihre Nachbesserung ja über genau diese Adresse. Aus
  demselben Grund benutzt der Workflow
  `${{ github.event.repository.default_branch }}` statt `main`.

- **Nicht über `api.github.com`.** Die Schnittstelle erlaubt ohne Anmeldung nur
  60 Abrufe je Stunde und IP-Adresse; in einer Firma sitzen alle Rechner hinter
  derselben Adresse. `raw.githubusercontent.com` wird über ein Auslieferungsnetz
  bereitgestellt und kennt diese Grenze nicht.

Eine abweichende Adresse lässt sich in `Update-Url.txt` **neben der EXE**
hinterlegen — eine Zeile, vollständige `https://…`-Adresse.

---

## Aufbau des Repositories

```
WindowsDaSiTool.csproj        das Programm
Services/  ViewModels/  Views/
Assets/app.ico

tools/write-update-json.py    schreibt update.json fort
tools/release-notes.py        Text der Veröffentlichung aus CHANGELOG.md
tools/coverage.py             meldet Funktionen ohne Prüfung (CI)
tests/DaSiTests/              Prüfungen der Dienste
tests/DaSiGuiTests/           Prüfungen der Oberfläche (ohne Bildschirm)
tests/WingetFake/             antwortet in den Prüfungen wie winget
tests/coverage-exceptions.txt begründete Ausnahmen (derzeit keine)
update.json                   was das Programm abfragt
.github/workflows/            Bauen und Prüfen (build.yml), Veröffentlichen (release.yml)
```

Die `.csproj` liegt im Wurzelverzeichnis und würde von sich aus **jede**
`.cs`-Datei darunter einsammeln — auch die des Testprojekts. Deshalb stehen dort
die Ausschlüsse für `tests/`, `publish/` und `tools/`; ohne sie scheitert der
Build mit `CS0017: Program has more than one entry point defined`.
