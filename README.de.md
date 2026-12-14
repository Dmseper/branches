# Branches

[English](README.md) · [Русский](README.ru.md) · **Deutsch** · [Español](README.es.md) · [简体中文](README.zh-CN.md)

Branches ist ein Git-Client für den Desktop. Öffne einen Projektordner mit einem oder mehreren Repositorys, verfolge Änderungen im Commit-Graphen und prüfe den Code im selben Fenster.

**[Download für Windows, macOS und Linux](https://github.com/Dmseper/branches/releases)**

![Branch-Baum, Verlauf und fünf Dateien des ausgewählten Commits in Northstar Shop](docs/screenshots/readme/de/main.png)

## Eine Änderung finden

Füge ein Repository oder seinen übergeordneten Ordner hinzu. Den gemeinsamen Verlauf kannst du nach Repository, Branch, Autor, Datum oder Dateipfad filtern.

Im Beispielprojekt Northstar Shop liegt `main` zwei Commits vor `origin/main`. Wähle den obersten Commit und öffne rechts im Dateibaum `ProductFilter.cs`. Bei einem Merge kannst du den Eltern-Commit für den Vergleich wählen.

Beim Projektwechsel ruft Branches per Fetch die Änderungen von den konfigurierten Remotes ab. Die Zahl neben **Update** zeigt die eingehenden Commits für die aktuellen Branches an. Mit **Update** übernimmst du die Änderungen in die Arbeitskopien.

## Projektdateien verwalten

Erstelle unter **Dateien** mit **+** eine Datei oder einen Ordner. Mit `F2` benennst du den ausgewählten Eintrag um. Mit `Delete` verschiebst du ihn nach Bestätigung in den Papierkorb. Unter Linux ist dafür `gio` erforderlich. Auch von Git ignorierte Dateien wie `.env` und `.env.*` erscheinen im Baum und in der Suche.

Ziehe einen Eintrag auf einen Ordner oder verwende `Ctrl+X` und `Ctrl+V`, um ihn im Projekt zu verschieben. Prüfe beide Pfade vor der Bestätigung. Zum Kopieren halte beim Ziehen `Ctrl` gedrückt (unter macOS `Option`).

## Notizen und Review

Der neue Filter prüft beide Preisgrenzen. Was passiert, wenn der Mindestpreis über dem Höchstpreis liegt? Markiere die Zeilen 13–14 und füge sie den Notizen hinzu. Pfad, Revision und Zeilennummern bleiben beim Ausschnitt erhalten. Kopiere die Liste als Markdown oder speichere sie für das Review.

![Zwei Versionen von ProductFilter.cs mit einer Notiz zur Preisspanne](docs/screenshots/readme/de/diff.png)

Vergleiche Versionen nebeneinander oder in einer Spalte, blende Leerzeichen ein oder zeige die ganze Datei an. Auch Bilder lassen sich vergleichen. Änderungen an der Arbeitskopie werden nach einer kurzen Pause automatisch gespeichert.

Starte unter **Notizen und Review** mit **+** eine Liste. Schreibe eine Projektnotiz und ergänze sie um Code oder über **Text hinzufügen** um weiteren Text. Jeder Projektordner zeigt die fünf zuletzt bearbeiteten Listen. **Mehr anzeigen** öffnet den Rest. Ältere Listen ohne Projekt kannst du über das Listenmenü zuordnen.

![Zwei Projektordner und eine Liste mit Code und einer Textnotiz](docs/screenshots/readme/de/notes.png)

## Einen Commit vorbereiten

Öffne mit `Ctrl+K` die Commit-Ansicht. Wähle Dateien oder einzelne Änderungsblöcke aus. Hier gehören die Versandkostenkorrektur und ihr Test zusammen. `shipping.md` bleibt in der Arbeitskopie. Erstelle den Commit lokal oder übertrage ihn direkt per Push.

![Drei Dateien für die Versandkostenkorrektur ausgewählt, shipping.md bleibt außen vor](docs/screenshots/readme/de/commit.png)

Für einen Aufgabenwechsel kannst du Änderungen mit Stash oder Shelf zurücklegen. Bei Umbenennungen verwende Stash für alle Änderungen oder Shelf. Löse Konflikte im Drei-Wege-Editor. Bei einem projektweiten Update siehst du das Ergebnis für jedes Repository.

## Installation

Installiere Git und prüfe, ob `git --version` funktioniert. Die Pakete enthalten .NET. Richte vor Fetch oder Push den Serverzugriff in Git ein. Für WSL-Repositorys muss Git in der Distribution installiert sein.

| Plattform | Paket und erster Start |
| --- | --- |
| Windows x64 | Starte `Branches-win-x64-setup.exe` oder entpacke `Branches-win-x64-portable.zip` und öffne `Branches.exe`. |
| Linux x64 | Entpacke `Branches-linux-x64.tar.gz` und starte `Branches/Branches.App`. Für das AppImage führe `chmod +x Branches-x86_64.AppImage` aus und öffne die Datei. |
| macOS | Wähle `Branches-macos-arm64.zip` für Apple Silicon oder `Branches-macos-x64.zip` für Intel. Beachte die [Hinweise zum ersten Start](packaging/macos/README-macOS.txt). |

Debian und Ubuntu benötigen `libice6` und `libsm6`. Mit `Branches/install.sh` aus dem entpackten Archiv legst du einen Eintrag im Anwendungsmenü an.

## Tastenkürzel

| Suchen | Aktualisieren | Push | Terminal |
| --- | --- | --- | --- |
| `Ctrl+F` | `Ctrl+T` | `Ctrl+Shift+K` | `Alt+F12` |

Unter macOS ersetzt `Cmd` die Taste `Ctrl`. Die Kürzel lassen sich in `settings.json` unter `KeyBindings` ändern.

## Aus dem Quellcode bauen

Du brauchst Git und das [.NET 10 SDK](global.json). Unter Linux und WSL ist zusätzlich ein C-Compiler mit Unterstützung für statisches Linken erforderlich.

```sh
dotnet restore Branches.sln
dotnet run --project src/Branches.App/Branches.App.csproj
dotnet test Branches.sln --filter 'TestTier!=UiAudit'
```

[Tests](docs/testing.md) · [Anwendungsübersicht (Russisch)](docs/application-map.md) · [Screenshots, Pakete und Diagnose](docs/maintenance.md)
