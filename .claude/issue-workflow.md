# Issue-Workflow: Projektwerte für InvoiceSearch

Ergänzt den globalen Skill `issue-workflow` (`~/.claude/skills/issue-workflow/SKILL.md`). Hier stehen nur Werte und Abweichungen dieses Repos.

## Feste Werte

| Was | Wert |
|---|---|
| Owner | `KaiUweSchmidt` |
| Repo | `KaiUweSchmidt/InvoiceSearch` |
| Board-Name | `InvoiceSearch` |
| Board-Nummer | `9` |
| Projekt-ID | `PVT_kwHOAnvayc4BUs_3` |
| Status-Feld-ID | `PVTSSF_lAHOAnvayc4BUs_3zhCIqPo` |
| Option „Backlog“ | `f75ad846` |
| Option „Ready“ | `08afe404` |
| Option „In progress“ | `47fc9ee4` |
| Option „In review“ | `4cc61d42` |
| Option „Done“ | `98236657` |
| Hauptverzeichnis | `D:\Git\InvoiceSearch` (nur Merges und Releases) |
| Worktree-Pfad | `D:\Git\InvoiceSearch\worktrees\wt-<nummer>` (Ordner in `.gitignore`) |

**Board-Automatiken** (geprüft am 11.12.2026): „Auto-close issue“, „Auto-add to project“, „Auto-add sub-issues to project“, „Item closed“, „Pull request linked to issue“, „Pull request merged“ aktiv. **Repo:** „Automatically delete head branches“ an.

## Modell je Issue

| Label | Wann |
|---|---|
| `model:sonnet` | Build, CI, Abhängigkeiten, Doku, klar umrissene Änderung in einem Bereich (ein Service, ein Fenster), Tests nachziehen |
| `model:opus` | Datenmodell und Schemamigration, Sicherheit (Anhänge, Zugangsdaten), Klassifizierungslogik und Prompt-Design, Ursache erst zu finden, Änderungen über mehrere Schichten |
| `model:fable` | Nur die schwierigste, lange Arbeit; nur dem Nutzer vorschlagen, nicht selbst setzen. |

## Labels

Je Issue eine Art: `bug`, `enhancement` oder `documentation`. Dazu nach Bedarf `security` (Sicherheit) und `ci` (Build, CI, Release).

## Worktree vorbereiten

Nichts. NuGet-Pakete liegen im globalen Cache, `bin/` und `obj/` entstehen beim ersten Build im Worktree.

## Test

```powershell
dotnet build InvoiceSearch.slnx -c Release
dotnet test InvoiceSearch.slnx -c Release --no-build
```

Build ohne Warnungen, alle Tests grün. Die CI (`.github/workflows/ci.yml`) läuft dasselbe auf `windows-latest`.

## Besonderheiten

- Die App greift auf die echte Datenbank unter `%LocalAppData%\InvoiceSearch\` zu, auch aus dem Worktree gestartet. Beim Ausprobieren keine Konten löschen und den Cache nur mit Rücksprache leeren; Schemamigrationen nur additiv testen.
- Für Suche und Neuklassifizierung muss Ollama mit `llama3` laufen (Port 11434).
