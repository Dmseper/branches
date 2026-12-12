# Branches

[English](README.md) · [Русский](README.ru.md) · **Deutsch** · [Español](README.es.md) · [简体中文](README.zh-CN.md)

**Ein Git-Desktop-Client für Branches, Verlauf und Änderungen.**

Branches vereint einen Branch-Baum, einen Commit-Graphen, die Diff-Ansicht und die Vorbereitung von Commits in einer Oberfläche. Die Anwendung unterstützt einzelne Repositorys und Projekte mit mehreren Repositorys, die Integration in IDEs sowie ein integriertes Terminal.

Windows · macOS · Linux &nbsp; | &nbsp; C# · .NET 10 · Avalonia

[Herunterladen](https://github.com/Dmseper/branches/releases) · [Installation](#installation) · [Funktionen](#funktionen) · [Entwicklung](#entwicklung)

Alle Screenshots zeigen die englische Benutzeroberfläche und verwenden fiktive Daten.

![Branches: Branch-Baum, Verlaufsgraph und Dateien des ausgewählten Commits im Demoprojekt Northstar Shop](docs/screenshots/readme/main.png)

*Verlauf des fiktiven Projekts Northstar Shop: lokale und entfernte Branches, Merges, ein Release-Tag und Details zum ausgewählten Commit. Alle Namen, Adressen und Daten auf den Screenshots sind frei erfunden; die Aufnahmen stammen aus der Benutzeroberfläche der Anwendung.*

## Funktionen

### Branches und Synchronisierung

- Lokale und entfernte Branches, Tags und HEAD in einem gemeinsamen Baum. Gruppierung nach `/`, Suche, Favoriten und Anzeige des Upstreams.
- Branches erstellen, wechseln, umbenennen und löschen; einen lokalen Tracking-Branch aus einem entfernten Branch erstellen.
- Fetch, Pull, Push und Update: Merge oder Rebase, automatische Sicherung lokaler Änderungen per Autostash, Upstream-Konfiguration und Abbruch von Netzwerkoperationen.
- Merge, Squash-Merge, Rebase, Vergleich von Branches und Vergleich mit der Arbeitskopie.
- Anzeigen für vorausliegende und zurückliegende Commits `↑N ↓M` sowie Markierungen für gelöschte Upstream-Branches und Branches, die in einem anderen Worktree verwendet werden.
- Schnelle Branch-Auswahl mit Suche nach Branches, Aktionen und Repositorys.

### Verlauf und Änderungsansicht

- Commit-Graph mit Markierungen für Branches, Tags und HEAD; Filter nach Branch, Text, Autor, Datum und Pfaden sowie Sprung zu einer Revision.
- Geänderte Dateien als Baum oder Liste; Auswahl des Eltern-Commits bei Merge-Commits und zusammengefasste Änderungen mehrerer Commits.
- Diff nebeneinander oder als einheitliche Ansicht: Syntaxhervorhebung und Hervorhebung geänderter Wörter, Anzeige und Ignorieren von Leerraum sowie Ansicht der vollständigen Datei.
- Dateiverlauf, Ansicht einer Datei in der ausgewählten Revision und Öffnen in der IDE an der gewünschten Zeile. Ansichtsfenster lassen sich wiederverwenden oder separat öffnen.
- Cherry-Pick, Revert, Reset, Erstellen von Branches und Tags aus einem Commit, Patch-Export und Öffnen des Commits in GitHub, GitLab, Bitbucket oder Azure DevOps.
- Verlauf bearbeiten: Undo Commit, Commit-Nachricht ändern, Fixup, Squash, Drop und interaktiver Rebase.

![Diff-Ansicht der Datei ProductFilter.cs: Preis- und Verfügbarkeitsfilter werden in zwei Spalten hinzugefügt](docs/screenshots/readme/diff.png)

*Vergleich zweier Versionen einer Datei: entfernte und hinzugefügte Zeilen, Zeilennummern und hervorgehobene Änderungen.*

### Commits, Stash und Konflikte

- Commit-Bereich mit Auswahl von Dateien und einzelnen Diff-Blöcken, Amend, zuletzt verwendeten Nachrichten und der Aktion Commit and Push.
- Änderungen verwerfen, ausgewählte unversionierte Dateien nach Bestätigung löschen und Einträge zu `.gitignore` hinzufügen.
- Alle oder ausgewählte Änderungen im Stash speichern: Apply, Pop, Drop und Erstellen eines Branches aus einem Stash.
- Lokale Shelf-Ablage zum Speichern von Patches und Übertragen von Änderungen zwischen Branches.
- Hinweisleiste für unvollständige Merge-, Rebase-, Cherry-Pick- oder Revert-Vorgänge mit Konfliktliste und Aktionen zum Fortsetzen, Überspringen und Abbrechen.
- Drei-Wege-Merge-Editor mit „Ihre Änderungen“, „Ergebnis“ und „Deren Änderungen“, Übernahme einer oder beider Seiten und manueller Bearbeitung des Ergebnisses.

![Commit-Bereich: Auswahl geänderter Dateien und Commit-Nachricht zur Berechnung der Versandkosten](docs/screenshots/readme/commit.png)

*Vorbereitung eines Commits: geänderte und neue Dateien, Auswahlkästchen, Nachricht und die Aktionen Commit / Commit and Push.*

### Projekte und Arbeitsumgebung

- Mehrere Repositorys in einem Projekt: Suche in Unterordnern, Berücksichtigung von `.idea/vcs.xml`, gemeinsamer Verlauf und Filterung nach Repository.
- Gemeinsame Branch-Operationen sowie Update, Fetch und Push für die Repositorys eines Projekts mit Ergebnisbericht für jedes Repository.
- Integration mit IDEs der IntelliJ-Familie, VS Code, Cursor, Visual Studio, Notepad++ und benutzerdefinierten Befehlen. Einstellungen sind global und für einzelne Repositorys verfügbar.
- Arbeit mit WSL-Repositorys über Git innerhalb der Distribution; Öffnen in VS Code über WSL Remote.
- Neue Tabs im integrierten Terminal starten im Stammordner des ausgewählten Projekts. Über den Pfeil neben `+` lässt sich ein untergeordnetes Repository auswählen. Tabs zeigen Shell und Ordnername, zum Beispiel `bash-robert`. Zum Schließen eines geteilten Bereichs den Bereich auswählen und auf `×` neben den Schaltflächen zum Teilen klicken. Repositorys lassen sich auch im Systemterminal oder Dateimanager öffnen.
- Code im Commit-Diff, im Diff der Arbeitskopie oder in der Dateiansicht auswählen und zu den Notizen hinzufügen. Die Listen enthalten Dateipfade und Zeilennummern. Sie lassen sich umbenennen, archivieren und löschen sowie als Markdown kopieren oder speichern.
- Dateibereich mit bedarfsgeladenem Projektbaum (Ordner zuerst, dann nach Namen), sortierter Dateinamensuche und Umschalter für ignorierte Dateien. Doppelklick oder Enter öffnet die Datei, Ctrl/Cmd+F fokussiert die Suche. Die Vorschau-Schaltfläche oder das Dateikontextmenü öffnet ein separates Fenster. Ctrl/Cmd+C kopiert den markierten Text. Textdateien der Arbeitskopie lassen sich direkt im Dateifenster oder im Diff bearbeiten. Der Diff wird während der Eingabe aktualisiert und Änderungen werden nach einer Pause von 200 ms gespeichert.
- Dunkles Design, sechs Akzentfarben, kompakte Darstellung und konfigurierbare Animationen.
- Benutzeroberfläche auf Russisch, Englisch, Deutsch, Spanisch und Chinesisch; anpassbare Tastenkombinationen.
- Unter Windows: Infobereich-Symbol, Wiederherstellung des Fensters beim erneuten Start und minimierter Start über `Branches.exe --tray`.

Force Checkout, Hard Reset, das erzwungene Löschen von Branches und Force Push erfordern eine gesonderte Bestätigung. Für Force Push wird `--force-with-lease` verwendet. Führt die Wiederherstellung der Änderungen nach einem Autostash zu einem Konflikt, bleibt der Stash erhalten und die Anwendung meldet das Problem.

## Installation

Fertige Pakete stehen unter [GitHub Releases](https://github.com/Dmseper/branches/releases) bereit. Für Downloads aus einem privaten Repository ist Zugriff auf dieses Repository erforderlich. Die Pakete enthalten die .NET-Runtime; eine separate .NET-Installation ist zum Ausführen nicht nötig.

Für lokale Repositorys muss **Git im `PATH`** verfügbar sein. Für WSL-Pfade wie `\\wsl.localhost\Ubuntu\…` werden WSL und Git innerhalb der entsprechenden Distribution benötigt. Richten Sie den Zugriff auf entfernte Repositorys vorab in Git ein: Die Anwendung zeigt keine interaktiven Passwortabfragen an.

| Plattform | Paket | Start |
| --- | --- | --- |
| Windows x64 | `Branches-win-x64-setup.exe` | Installationsprogramm mit Verknüpfungen und Autostart-Konfiguration |
| Windows x64, portabel | `Branches-win-x64-portable.zip` | Entpacken und `Branches.exe` starten |
| Linux x64 | `Branches-linux-x64.tar.gz` | Entpacken und `Branches/Branches.App` starten |
| Linux x64, AppImage | `Branches-x86_64.AppImage` | Datei ausführbar machen und starten |
| macOS, Apple Silicon | `Branches-macos-arm64.zip` | `Branches.app` entpacken und nach „Programme“ verschieben |
| macOS, Intel | `Branches-macos-x64.zip` | `Branches.app` entpacken und nach „Programme“ verschieben |

**Windows.** Standardmäßig erfolgt die Installation ohne Administratorrechte für den aktuellen Benutzer unter `%LOCALAPPDATA%\Programs\Branches`. Die Installation für alle Benutzer kann gesondert ausgewählt werden. Wenn die entsprechende Einstellung aktiviert ist, wird die Anwendung beim Schließen des Fensters in den Infobereich minimiert; über „Beenden“ im Menü des Symbols lässt sie sich vollständig schließen.

**Linux.** Die X11-Bibliotheken `libice6` und `libsm6` werden benötigt; unter Debian/Ubuntu: `sudo apt install libice6 libsm6`. Das Skript `Branches/install.sh` aus dem Archiv fügt die Anwendung zum Menü hinzu. Führen Sie für AppImage `chmod +x Branches-x86_64.AppImage` aus. Installieren Sie für die chinesische Oberfläche Schriftarten mit chinesischen Schriftzeichen, beispielsweise `fonts-noto-cjk`.

**macOS.** Die Anwendung ist nicht mit einem Apple Developer ID-Zertifikat signiert. Hinweise zum ersten Start und zur lokalen Signierung finden Sie in der [README für macOS](packaging/macos/README-macOS.txt), die auch im Archiv enthalten ist.

## Erste Schritte

1. Fügen Sie den Ordner eines Git-Repositorys oder einen übergeordneten Ordner mit mehreren Repositorys hinzu.
2. Wählen Sie einen Branch im Baum aus, um den Verlauf zu filtern. Wählen Sie einen Commit aus, um seine Dateien und Details anzuzeigen.
3. Öffnen Sie eine geänderte Datei, um das Diff anzusehen, oder wechseln Sie in den Commit-Bereich, um eigene Änderungen vorzubereiten.
4. Führen Sie Fetch, Update oder Push über die Aktionsleiste oder das Branch-Menü aus.

### Wichtige Tastenkombinationen

| Aktion | Windows / Linux |
| --- | --- |
| Projektdateien und Ordner suchen | `Ctrl+F` |
| Status aktualisieren | `F5` |
| Update: Änderungen abrufen und anwenden | `Ctrl+T` |
| Commit-Bereich öffnen | `Ctrl+K` |
| Aktuellen Branch pushen | `Ctrl+Shift+K` |
| Schnelle Branch-Auswahl | <code>Ctrl+Shift+&#96;</code> |
| Branch erstellen | `Ctrl+Shift+N` |
| Terminal ein- oder ausblenden | `Alt+F12` |
| Neuen Terminal-Tab öffnen | `Ctrl+Shift+T` |
| Aktiven Terminalbereich schließen | `Ctrl+Shift+W` |
| Nächste / vorherige Änderung im Diff | `F7` / `Shift+F7` |

Unter macOS wird bei Befehlen mit `Ctrl` stattdessen `Cmd` verwendet. Die Tastenkombinationen lassen sich im Abschnitt `KeyBindings` der Datei `settings.json` anpassen; die Datei kann über die Anwendungseinstellungen geöffnet werden. Eine leere Zeichenfolge deaktiviert den Befehl. Fehler und doppelt belegte Tastenkombinationen werden in den Einstellungen angezeigt.

## Entwicklung

Git und das **.NET 10 SDK** werden benötigt. Die SDK-Version ist in [global.json](global.json) festgelegt.
Native Linux-Builds, auch unter WSL, benötigen zudem einen C-Compiler (`cc`), der den Git-Prozesswächter statisch linken kann.

```sh
dotnet restore Branches.sln
dotnet run --project src/Branches.App/Branches.App.csproj
dotnet test Branches.sln
```

Wenn das SDK lokal unter `.dotnet-sdk` installiert ist, verwenden Sie die entsprechende ausführbare Datei anstelle von `dotnet` (beispielsweise `.\.dotnet-sdk\dotnet.exe` unter Windows).

### README-Screenshots aktualisieren

Die Demo-Szenarien befinden sich in [ReadmeScreenshotTests.cs](tests/Branches.Tests/Screenshots/ReadmeScreenshotTests.cs). Sie rendern Anwendungsfenster mit Avalonia Headless und verwenden festgelegte fiktive Namen, Verläufe und Dateiinhalte.

Linux / macOS:

```sh
BRANCHES_SCREENSHOT_DIR="$PWD/docs/screenshots" dotnet test tests/Branches.Tests/Branches.Tests.csproj --filter FullyQualifiedName~ReadmeScreenshotTests
```

PowerShell:

```powershell
$env:BRANCHES_SCREENSHOT_DIR = Join-Path $PWD 'docs/screenshots'
dotnet test tests/Branches.Tests/Branches.Tests.csproj --filter FullyQualifiedName~ReadmeScreenshotTests
Remove-Item Env:BRANCHES_SCREENSHOT_DIR
```

Die Aufnahmen werden unter `docs/screenshots/readme/` gespeichert. Ohne `BRANCHES_SCREENSHOT_DIR` erstellt das Szenario keine Dateien.

### Pakete erstellen

Das Skript wird in PowerShell 7 ausgeführt; zum Packen der Archive wird Python 3 benötigt.

```powershell
./scripts/publish.ps1                     # alle Zielplattformen
./scripts/publish.ps1 -Runtime linux-x64   # eine Plattform
```

Die Pakete werden unter `artifacts/` gespeichert. Die Builds enthalten die Runtime und verwenden ReadyToRun. Für das Windows-Installationsprogramm wird Inno Setup 6 benötigt; der Pfad zu `ISCC.exe` kann über die Variable `ISCC` angegeben werden. Das AppImage wird separat mit dem Skript `scripts/package-appimage.sh` erstellt, sofern `appimagetool` verfügbar ist. In CI werden das Installationsprogramm und das AppImage automatisch erstellt; die macOS-Pakete erhalten auf dem macOS-Runner eine Ad-hoc-Signatur.

### Übersetzungen der Benutzeroberfläche

Die Wörterbücher der Benutzeroberfläche befinden sich unter `src/Branches.App/Localization/Locales/`: `ru`, `en`, `de`, `es`, `zh`. Verwendet werden die Schlüssel `L.T(...)`, `L.Plural(...)` und `{l:T ...}` im Markup.

Neue Texte werden mit identischen Schlüsseln und Platzhaltern in alle fünf Wörterbücher aufgenommen. Pluralformen verwenden die Suffixe `_one`, `_few`, `_many`, `_other`. `TranslationTableTests` prüft die Vollständigkeit der Wörterbücher, die Platzhalter und das Fehlen russischer Texte direkt im Code.

### Dokumentation

Die englische `README.md` ist das Hauptdokument. `README.ru.md`, `README.de.md`, `README.es.md` und `README.zh-CN.md` sind vollständige Übersetzungen. Wenn sich Funktionen oder Anweisungen zur Installation oder zum Build ändern, aktualisieren Sie alle fünf Dokumente. Die gemeinsam verwendeten Screenshots mit englischer Oberfläche befinden sich unter `docs/screenshots/readme`.

### Lasttests

Der Generator erstellt ein separates Test-Repository. Beispiel für PowerShell mit 100 000 Commits und 1 000 Branches:

```powershell
python scripts/make-perf-repo.py "$env:TEMP/branches-perf/repo" 100000 1000
$env:BRANCHES_PERF_REPO = "$env:TEMP/branches-perf/repo"
dotnet test Branches.sln --filter PerformanceTests --logger 'console;verbosity=detailed'
```

Ohne `BRANCHES_PERF_REPO` werden die Lasttests nicht ausgeführt. Zum Starten der Linux-Tests unter Windows steht `wsl -d Ubuntu -- bash scripts/test-linux.sh` zur Verfügung; innerhalb von WSL wird das .NET 10 SDK benötigt.

## Version veröffentlichen

1. Ändern Sie `Version` in `src/Branches.App/Branches.App.csproj`.
2. Committen Sie die Änderungen und pushen Sie sie nach `main`.
3. Erstellen und pushen Sie einen Tag, der mit der Anwendungsversion übereinstimmt:

```sh
git tag -a v1.0.0 -m "Branches 1.0.0"
git push origin v1.0.0
```

Ersetzen Sie `1.0.0` durch die zu veröffentlichende Version. [GitHub Actions](.github/workflows/ci.yml) prüft die Übereinstimmung von Tag und Version, führt Tests unter Windows, Linux und macOS aus, erstellt sechs Pakete und veröffentlicht das Release mit Änderungsbeschreibung und `SHA256SUMS.txt`. Schlagen die Tests oder einer der Builds fehl, wird das Release nicht veröffentlicht.

Tags mit einem Suffix, beispielsweise `v1.1.0-beta.1`, erzeugen ein Prerelease; das Suffix muss auch in `Version` enthalten sein. Ein Push nach `main` und Pull Requests starten die Prüfungen ohne Veröffentlichung eines Releases. Ein manueller Start ist unter Actions → CI → Run workflow möglich.

## Einstellungen und Diagnose

Die Einstellungen werden in `Branches/settings.json` gespeichert, das Fehlerprotokoll in `Branches/log.txt`, jeweils innerhalb des Systemverzeichnisses `LocalApplicationData`:

Unter Windows ist dies `%LOCALAPPDATA%\Branches`, unter Linux normalerweise `~/.local/share/Branches` (oder das über `XDG_DATA_HOME` festgelegte Verzeichnis). Die Einstellungsdatei lässt sich über das Einstellungsfenster der Anwendung öffnen.

Weitere Informationen: [Designsystem](docs/design/design-system.md).
