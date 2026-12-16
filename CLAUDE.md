# InvoiceSearch — Claude-Anweisungen

WPF-Desktop-App, die IMAP-Postfächer nach Rechnungsanhängen durchsucht und sie mit einem lokalen LLM (Ollama) klassifiziert. Funktionen, Bedienung und Datenablage stehen im [README](README.md).

## Abweichungen von den globalen Vorgaben

- Code-Kommentare und XML-Doku auf Englisch (wie im Bestand).
- UI-Texte auf Deutsch.

## Stack und Komponenten

| Komponente | Technik |
|---|---|
| App | .NET 10, WPF, Code-behind (kein MVVM) |
| E-Mail | MailKit (IMAP) |
| PDF-Text | PdfPig |
| Klassifizierung | Ollama REST (`http://localhost:11434`, Modell `llama3`), siehe `Services/ClassificationService.cs` |
| Datenbank | SQLite unter `%LocalAppData%\InvoiceSearch\accounts.db` |
| Paketversionen | zentral in `Directory.Packages.props`, nie in den `.csproj` |

## Architekturregeln

- Datenzugriff nur über die Repositories in `InvoiceSearch/Data/`. Sie haben einen Konstruktor mit offener `SqliteConnection` für Tests (In-Memory-SQLite).
- Suche, Neuklassifizierung und Export laufen in den UI-freien `*Workflow`-Klassen; Fenster und Kommandozeile nutzen denselben Code und halten dabei `RunLock`.
- Schemaänderungen müssen bestehende `accounts.db` migrieren; Nutzerdaten gehen nicht verloren.
- Passwörter nur DPAPI-verschlüsselt (`CredentialProtector`), nie im Klartext speichern oder loggen.
- Anhänge und Mailinhalte kommen von beliebigen Absendern: Dateinamen und Text sind nicht vertrauenswürdig.

## Entwicklung und Tests

```powershell
dotnet build InvoiceSearch.slnx
dotnet test InvoiceSearch.slnx
dotnet run --project InvoiceSearch
```

Vor dem Commit müssen Build (ohne Warnungen) und alle Tests grün sein. Die App selbst braucht für Suche und Neuklassifizierung ein laufendes Ollama mit `llama3`; die Tests nicht.

Testnamen nach dem Muster `WhenConditionThenExpectedResult` (xUnit).

## Verzeichnisse

```
InvoiceSearch/          App (Data/, Models/, Services/, Fenster und Dialoge im Root)
InvoiceSearch.Cli/      Konsolen-EXE für Läufe ohne Oberfläche (nur Einstieg, Logik in InvoiceSearch/CommandLine/)
InvoiceSearch.Tests/    xUnit-Tests, gleiche Ordnerstruktur
Scripts/Release.ps1     Release-Skript (zwei Schritte, siehe .claude/release.md)
Scripts/Check-Encoding.ps1  Prüfung UTF-8 ohne BOM (läuft in der CI)
CHANGELOG.md           Änderungen je Version (Deutsch)
worktrees/              Worktrees je Issue (ignoriert)
out/                    Prüfdateien für Testpläne (ignoriert)
```
