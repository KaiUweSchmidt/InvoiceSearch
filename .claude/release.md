# Release: Projektwerte für InvoiceSearch

Ergänzt den globalen Skill `release` (`~/.claude/skills/release/SKILL.md`). Hier stehen nur Werte und Abweichungen dieses Repos.

| Was | Wert |
|---|---|
| Repo | `KaiUweSchmidt/InvoiceSearch` |
| Branches | `develop` → `main`, Tags `v<x.y.z>` (annotiert, auf `origin/main` nach dem Merge der Release-PR) |
| Release-Skript | `Scripts/Release.ps1` (PowerShell 7), zwei Aufrufe, mergt nie selbst |
| Versionsdatei | `Directory.Build.props` (`Version`, `AssemblyVersion`, `FileVersion`, gilt für alle Projekte) |
| Changelog | `CHANGELOG.md`, nur Deutsch, Stil Keep-a-Changelog (`## <x.y.z> (JJJJ-MM-TT)`, Abschnitt `## Unveröffentlicht` oben), für Anwender geschrieben |
| Deploy | keiner. Das Artefakt `artifacts/InvoiceSearch_<x.y.z>.zip` baut das Skript lokal und hängt es ans GitHub-Release |

## Ablauf mit dem Skript

Abweichend von der allgemeinen Reihenfolge (Version vor dem Tag, Skript ab Schritt 6):

1. Changelog-PR nach `develop` (Skill Schritt 4 und 5): Der freigegebene Text steht unter `## <x.y.z> (Datum)`, `## Unveröffentlicht` bleibt leer darüber. Das Skript bricht ab, wenn der Eintrag fehlt.
2. Im Hauptverzeichnis auf aktuellem, sauberem `develop`: `.\Scripts\Release.ps1 -Version <x.y.z>`. Legt `release/<x.y.z>` von `develop` an, setzt die Version in `Directory.Build.props`, pusht und erstellt die PR nach `main` mit dem Changelog-Abschnitt als Text. **Die PR mergt der Nutzer.**
3. Nach dem Merge: `.\Scripts\Release.ps1 -Version <x.y.z> -Finish`. Prüft, dass auf `origin/main` die Version steht, setzt den Tag auf `origin/main`, baut aus einem Worktree am Tag, legt das GitHub-Release mit dem ZIP an, legt den Branch `sync/<x.y.z>` auf `origin/main` an und erstellt die PR `sync/<x.y.z>` → `develop`. Der Umweg über `sync/` ist nötig, weil GitHub den Quell-Branch einer PR beim Merge löscht und eine PR direkt von `main` `main` löschen würde.
4. **Die PR `sync/<x.y.z>` → `develop` mergt der Nutzer, ohne Squash**, sonst stimmt die Version auf `develop` nicht überein.

## Prüfungen nach dem Release

- `gh release view v<x.y.z> --repo KaiUweSchmidt/InvoiceSearch` zeigt `InvoiceSearch_<x.y.z>.zip`.
- `git show origin/main:Directory.Build.props` und dasselbe auf `origin/develop` nennen dieselbe Version.
- CI auf `main` grün: `gh run list --repo KaiUweSchmidt/InvoiceSearch --branch main --limit 3`.
- ZIP entpacken und `InvoiceSearch.exe` starten (nur auf Wunsch des Nutzers; die App greift auf die echte Datenbank zu, siehe `.claude/issue-workflow.md`).

## Besonderheiten

- Keine Deploy-Workflows, keine Wartungsseite, keine Release-Milestones: Quelle der Änderungen sind die Merge-Commits seit dem letzten Tag.
- Vor dem Release: Build und Tests grün (`dotnet build`/`dotnet test`, siehe `CLAUDE.md`), CI auf `develop` grün.
