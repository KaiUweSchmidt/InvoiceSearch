# InvoiceSearch

Eine Windows-Desktop-Anwendung (WPF) zur automatischen Erkennung und Verwaltung von Rechnungen in E-Mail-Postfächern. Die App durchsucht IMAP-Konten und Outlook-Profile nach PDF- und Textanhängen, extrahiert deren Text und klassifiziert sie mithilfe eines lokalen KI-Modells (Ollama/Llama 3) als Rechnung oder Nicht-Rechnung.

## Features

### E-Mail-Anbindung (IMAP)
- Verbindung zu beliebig vielen E-Mail-Konten über IMAP/SSL (MailKit)
- Inkrementelles Laden neuer E-Mails – je Ordner holt die Suche nur Nachrichten mit einer UID oberhalb der zuletzt verarbeiteten vom Server; bereits verarbeitete Nachrichten werden nicht erneut geladen
- Je Konto wählbare Ordner (Standard: `INBOX`), auch Unterordner wie Archiv oder Regelordner; der Suchstand wird je Ordner geführt
- Automatische Erkennung von UidValidity-Änderungen mit Cache-Invalidierung (nur für den betroffenen Ordner)
- Unterstützung für PDF-, TXT-, CSV-, HTML- und XML-Anhänge; Textanhänge werden mit dem Zeichensatz aus dem MIME-Teil gelesen; fehlt er, erkennt die App ihn (Byte-Order-Mark, sonst UTF-8, wenn gültig, sonst Windows-1252)
- Mehrere gleichnamige Anhänge einer E-Mail werden einzeln gespeichert, ab dem zweiten mit Nummer (`Rechnung (2).pdf`)
- Eine E-Mail gilt erst als verarbeitet, wenn alle ihre Anhänge geprüft sind. Ist Ollama nicht erreichbar oder antwortet nicht rechtzeitig, bricht die Suche mit einer Fehlermeldung ab; die noch nicht geprüften E-Mails werden bei der nächsten Suche erneut verarbeitet
- Lässt sich ein Konto nicht durchsuchen (Anmeldung abgelehnt, Server oder Outlook nicht erreichbar), überspringt die Suche es, durchsucht die übrigen Konten und nennt am Ende Konto und Grund; die fehlenden E-Mails holt die nächste Suche nach
- Einzelne defekte Anhänge (z. B. beschädigte PDF) oder unbrauchbare Antworten des Modells brechen die Suche nicht ab; die Statuszeile meldet am Ende, wie viele Anhänge nicht geprüft werden konnten
- PDFs ohne Textebene (z. B. Scans) werden nicht klassifiziert, sondern gezählt und in der Statuszeile als „PDF(s) ohne Text übersprungen“ gemeldet; eine Texterkennung (OCR) gibt es nicht
- **Größengrenzen:** Ein Anhang über **50 MB** (dekodiert) wird weder geöffnet noch gespeichert, sondern als nicht prüfbar mit Absender, Betreff und Namen im Cache abgelegt; die Statuszeile meldet ihn. Öffnen und Export gehen dann nicht, den Anhang findest du über die E-Mail. Die Streams eines PDFs (Querverweis-Streams, Seiteninhalt, Schriften, eingebettete Dateien) dürfen zusammen höchstens **256 MB** entpackt ergeben; ein präpariertes PDF, das aus wenigen KB Gigabytes entpackt („Zip-Bombe“), gilt so ebenfalls als nicht prüfbar. Gilt für IMAP und Outlook gleichermaßen

### Outlook-Profil als Quelle
- Ein vorhandenes Profil des klassischen Outlook (Outlook 2013 bis Microsoft 365) wird als **ein** Eintrag in der Kontenliste angelegt. Bei jeder Suche werden alle Konten und Datendateien des Profils durchsucht (Exchange/Microsoft 365, IMAP, POP3, PST); ein später in Outlook ergänztes Konto ist automatisch dabei. Öffentliche Exchange-Ordner bleiben außen vor
- Durchsucht werden alle Mailordner rekursiv außer den Standardordnern Gelöschte Elemente, Junk-E-Mail, Entwürfe, Postausgang, Gesendete Elemente und Synchronisierungsprobleme. Diese erkennt die App über Outlook selbst, nicht über den Namen; ein gewöhnlicher Ordner, der nur so heißt, wird durchsucht
- Im Kontodialog lädt *Ordner laden* die Ordner aller Konten des Profils; abgewählte Ordner werden gespeichert und übersprungen, neue Ordner sind automatisch dabei
- Zugriff nur lesend über das Outlook-Objektmodell (COM): Nichts wird verschoben, geändert oder als gelesen markiert. Läuft Outlook nicht, startet die App es im Hintergrund; läuft es mit einem anderen Profil, meldet sie das. Das neue Outlook (ohne COM) wird nicht unterstützt
- Jede Mail mit Anhang bekommt beim ersten Sehen eine fortlaufende Nummer je Ordner; eine erneute Suche verarbeitet nur neue Mails. Eine in Outlook verschobene oder kopierte Mail (gleiche Internet-Message-ID) wird nicht erneut klassifiziert; ihre Dokumente ziehen samt Einordnung, Ausschluss und Exportdatum in den neuen Ordner um. Neuklassifizierung, Öffnen und Export laufen über den Cache und brauchen Outlook nicht
- Der Absender wird als Anzeigename gelesen, nicht als Adresse, damit Outlook keine Sicherheitsabfrage zeigt. Den Zeichensatz von Textanhängen erkennt die App selbst, Outlook liefert keinen

### KI-gestützte Rechnungserkennung
- Lokale Klassifizierung über [Ollama](https://ollama.com/) mit dem Llama 3-Modell – keine Cloud-Anbindung nötig
- Erkennung von Rechnungsbetrag, Rechnungsdatum, Rechnungsersteller und Rechnungsnummer. Die Nummer übernimmt die App nur bereinigt (ohne Steuerzeichen, höchstens 64 Zeichen); unbrauchbare Antworten des Modells wie „unbekannt“ bleiben leer
- **Prüfung der Modellantwort am Dokumenttext:** Betrag, Rechnungsersteller und Rechnungsnummer, die das Modell liefert, müssen im Dokument stehen. Fehlt einer davon, bleibt der Wert stehen, ist in der Übersicht aber fett mit ⚠ markiert; der Tooltip bittet um Prüfung im Anhang. Der Abgleich ist bewusst großzügig, damit richtige Werte nicht als unsicher gelten:
  - Rechnungsnummer: Groß-/Kleinschreibung, Leerzeichen und Satzzeichen zählen nicht (`RE-2026/07` passt zu `re 2026 07`)
  - Rechnungsersteller: Jedes Wort des Namens muss vorkommen, Reihenfolge egal. Ignoriert werden Groß-/Kleinschreibung, Satzzeichen, Leerzeichen, Akzente (ä = ae, ß = ss), einzelne Buchstaben und Rechtsformen wie GmbH, AG, KG, Co., e.V., Ltd., Inc. (`Muster Software` passt zu `MUSTER SOFTWARE GmbH`)
  - Betrag: deutsche und englische Schreibweise, mit oder ohne Tausendertrennzeichen
  - E-Rechnungen werden nicht geprüft, ihre Werte stammen direkt aus dem XML. Bereits gespeicherte Dokumente prüft *Neu klassifizieren*
- **Prüfung des Rechnungsdatums:** Steht ein Datum wie `09/11/2026` im Dokument, kann das Modell Tag und Monat vertauschen. Die App bestimmt die Lesart aus dem Dokumenttext (eindeutige Daten wie `31/10/2026`, Punkt als Trenner, deutscher Text) und korrigiert das Datum, wenn es dort nur vertauscht steht. Gibt der Text die Lesart nicht her (englischer Text mit nur mehrdeutigen Daten), entscheidet der Eingang der Mail: Liegt das Datum des Modells mehr als 7 Tage danach, die vertauschte Lesart aus dem Text aber am oder vor dem Eingangstag, gilt die vertauschte. US-Rechnungen mit eindeutigem Datum (z. B. `10/31/2026`) bleiben unverändert. Ein Rechnungsdatum, das mehr als 7 Tage nach dem Eingang liegt, ist in der Übersicht fett mit ⚠ markiert
- **Textlänge für das Modell:** Ans Modell gehen höchstens **12.000 Zeichen** des Dokumenttexts, ausgerichtet am Kontextfenster von Llama 3 (8.192 Token, das die App bei Ollama ausdrücklich anfordert). Bei längeren Texten bleiben Anfang (9.000 Zeichen: Aussteller, Nummer, Datum) und Ende (3.000 Zeichen: Summenzeile) erhalten, der Mittelteil wird im Prompt als ausgelassen markiert. Gespeichert wird der volle Text; Klassifikationsregeln und die Prüfung von Betrag, Datum, Rechnungsersteller und Rechnungsnummer nutzen ihn ebenfalls vollständig
- Umfangreiche Ausschlussliste (Gehaltsabrechnungen, Versicherungsbescheide, Angebote, Kontoauszüge u. v. m.)
- Benutzerdefinierte Klassifikationsregeln zur Feinsteuerung der Erkennung (siehe [Klassifikationsregeln](#klassifikationsregeln))

### E-Rechnungen (XRechnung, ZUGFeRD, Factur-X)
- XML-Anhänge im Format einer E-Rechnung nach EN 16931 werden ohne KI-Modell gelesen, in beiden Syntaxen: UBL (`Invoice`) und CII (`CrossIndustryInvoice`), erkannt am Namensraum des Wurzelelements
- Ebenso das in ein PDF eingebettete XML einer ZUGFeRD- oder Factur-X-Rechnung: Die App sucht im PDF nach einer eingebetteten Datei `factur-x.xml`, `zugferd-invoice.xml` oder `xrechnung.xml` (Groß-/Kleinschreibung egal) und liest sie wie einen XML-Anhang; auch ein PDF ohne Textebene wird so erkannt. Als Dokumenttext bleibt der sichtbare PDF-Text gespeichert, Klassifikationsregeln prüfen weiter ihn. Fehlt das XML oder ist es keine lesbare E-Rechnung, prüft wie bisher das Modell den PDF-Text
- Übernommen werden Zahlbetrag (fehlt er, der Bruttobetrag), Rechnungsdatum, Verkäufer als Aussteller und die Rechnungsnummer (UBL `cbc:ID`, CII `ExchangedDocument/ID`). Die Spalte *Regel* zeigt „E-Rechnung“
- Gutschriften (UBL `CreditNote` oder Rechnungsart 381) erscheinen ebenfalls in der Übersicht und im Export, damit sie dem Steuerberater vorliegen. Erkennbar sind sie an „E-Rechnung (Gutschrift)“ in der Spalte *Regel*; der Betrag steht wie im Beleg, ohne Minuszeichen
- Klassifikationsregeln gelten weiter: Ausschließen lehnt auch eine E-Rechnung ab, bei Einschließen steht der Regelname in der Spalte *Regel*
- Ollama wird für E-Rechnungen nicht gebraucht; das gilt auch für *Neu klassifizieren*, das bereits gespeicherte E-Rechnungen so nachträglich erkennt. Bei ZUGFeRD-PDFs liest es das XML aus dem gespeicherten Anhang
- Das XML wird sicher gelesen (keine DTD, keine externen Verweise, höchstens 20 Mio. Zeichen bzw. bei eingebetteten Dateien 20 MB). Anderes oder defektes XML geht wie bisher als Text an das Modell

### Klassifikationsregeln
Unter *Datei → Klassifikationsregeln* legst du Regeln mit Name, Muster und Aktion an. Sie werden fest vor dem KI-Modell angewendet, das Ergebnis hängt also nicht vom Modell ab:

- **Muster:** Standard ist ein Textteil, Groß-/Kleinschreibung egal (`gehaltsabrechnung` trifft „Ihre Gehaltsabrechnung“). Ein Muster in Schrägstrichen ist ein regulärer Ausdruck, ebenfalls ohne Beachtung der Groß-/Kleinschreibung (`/RE-\d{4}-\d+/`). Ungültige Ausdrücke weist der Dialog beim Speichern zurück.
- **Geprüft werden** Dokumenttext, Absender, Betreff und Anhangsname.
- **Ausschließen:** Das Dokument gilt als keine Rechnung, das Modell wird gar nicht erst gefragt.
- **Einschließen:** Das Dokument gilt als Rechnung; das Modell ermittelt nur noch Betrag, Datum, Aussteller und Rechnungsnummer.
- **Vorrang:** Ausschließen geht vor Einschließen. Greift keine Regel, entscheidet das Modell wie bisher; die Regeln stehen dann zusätzlich als Hinweis im Prompt.
- **Vorschläge:** Unter der Regelliste schlägt das Fenster Ausschlussregeln vor, die aus deinen manuellen Entscheidungen folgen: ein Absender (Adresse oder Domain), von dem du mindestens **2** Dokumente von Hand als „keine Rechnung“ eingeordnet hast. Ein Vorschlag fällt weg, sobald er ein von Hand als Rechnung eingeordnetes oder bereits exportiertes Dokument träfe, oder wenn eine Ausschlussregel diese Dokumente schon abdeckt. Geprüft wird wie bei einer echten Regel, also auch im Dokumenttext (eine Adresse im Impressum zählt). Domain-Vorschläge gibt es nur, wenn die Treffer von mindestens zwei verschiedenen Adressen stammen, nie für gängige Freemail-Anbieter (gmail.com, gmx.de, web.de, t-online.de usw.). Die Spalte *Weitere Rechnungen getroffen* zeigt, wie viele derzeit als Rechnung eingestufte (nicht von Hand eingeordnete) Dokumente das Muster zusätzlich träfe. *Übernehmen…* öffnet den Regel-Dialog mit dem Muster zum Prüfen und Speichern, *Verwerfen* blendet den Vorschlag dauerhaft aus (gemerkt in der Tabelle `RejectedRuleSuggestions`). Die Regel gilt erst bei der nächsten Suche bzw. *Neu klassifizieren*.
- Welche Regel gegriffen hat, zeigt die Spalte *Regel* in der Übersicht. Bei *Neu klassifizieren* werden die aktuellen Regeln erneut angewendet.

### Dokumenten-Cache
- Alle unterstützten Anhänge werden mit Inhalt und extrahiertem Text lokal in der SQLite-Datenbank gespeichert, auch die, die nicht als Rechnung erkannt wurden (mit „keine Rechnung“ und ggf. der Regel, die gegriffen hat). Nicht prüfbare Anhänge und PDFs ohne Text landen ebenfalls im Cache, damit du sie über den Filter findest und von Hand einordnen kannst
- Klassifizierungsergebnisse werden persistent gespeichert und beim Start automatisch geladen
- **Speicherbedarf:** Da jeder Anhang vollständig in `accounts.db` liegt, wächst die Datenbank etwa um die Größe aller unterstützten Anhänge im Postfach. Anhänge über 50 MB werden ohne Inhalt gespeichert (siehe Größengrenzen oben); eine automatische Bereinigung gibt es nicht

### Neuklassifizierung
- *🔄 Neu klassifizieren* prüft alle gecachten Dokumente erneut mit den aktuellen Klassifikationsregeln und dem Modell, ohne Zugriff auf den Mailserver. Ein zuvor abgelehntes Dokument kann so nach einer Regeländerung zur Rechnung werden und umgekehrt; gelöscht wird dabei nichts
- So erhalten auch Dokumente, die gespeichert wurden, bevor die App Rechnungsnummern kannte, nachträglich ihre Nummer
- Von Hand eingeordnete Dokumente (siehe [Verwaltung & Anzeige](#verwaltung--anzeige)) bleiben unverändert
- Dokumente ohne Text werden übersprungen; ist Ollama nicht erreichbar, bricht die Neuklassifizierung mit einer Fehlermeldung ab
- Fehlende Embeddings (siehe [Ähnlichkeit zu manuellen Entscheidungen](#ähnlichkeit-zu-manuellen-entscheidungen)) berechnet sie nach, auch für die von Hand eingeordneten Dokumente

### Ähnlichkeit zu manuellen Entscheidungen
- Die App merkt sich zu jedem Dokument ein Embedding seines Texts (ein Zahlenvektor, berechnet von Ollama mit dem Modell `bge-m3`, aus den ersten 8.000 Zeichen) samt Modellname. Ändert sich das Modell, werden die Embeddings neu berechnet
- Vor dem Modell vergleicht die App ein Dokument mit allen von Hand eingeordneten (Kosinus-Ähnlichkeit). Ähnelt es einem davon zu mindestens 80 %, erfährt das Modell im Prompt, wie du das ähnliche Dokument eingeordnet hast. Die Entscheidung trifft weiter das Modell; die App übernimmt sie nicht selbst, weil das in den Testdaten Rechnungen ausgeschlossen hätte, deren Text einem abgelehnten Dokument fast gleicht
- Die Spalte *Regel* nennt das Vorbild: „Ähnlich wie „…“ (manuell, 93 %)“, wenn das Modell der Entscheidung folgt, „Abweichend von „…“ (manuell, 93 %)“, wenn nicht. Solche Dokumente lohnt es sich anzusehen und ggf. von Hand einzuordnen
- **Vorrang:** Klassifikationsregeln und E-Rechnungen gehen vor; für sie wird kein Hinweis erzeugt
- Ohne `bge-m3` (oder wenn Ollama das Modell nicht liefert) läuft alles wie bisher; Statuszeile bzw. Protokoll weisen darauf hin
- **Gesammelt einordnen:** *Datei → Ähnlich zu deinen Entscheidungen…* zeigt Gruppen: oben je ein von Hand eingeordnetes Dokument als Vorbild, darunter die Dokumente, die ihm zu mindestens 80 % ähneln, aber anders eingestuft sind (mit Ähnlichkeit, aktueller Einstufung, Absender, Betreff und Anhang). Ein Dokument steht nur beim Vorbild, dem es am meisten ähnelt, und nur, wenn dieses anders entschieden wurde; von mehreren Exemplaren desselben Anhangs erscheint eines
  - *Alle wie Vorbild einordnen…* bzw. *Ausgewählte wie Vorbild…* ordnet die Dokumente nach einer Rückfrage von Hand so ein wie das Vorbild, samt weiteren Exemplaren desselben Anhangs; die Übersicht zeigt das sofort
  - *Als Regel übernehmen…* bietet sich an, wenn die Dokumente (die ausgewählten, sonst die ganze Gruppe, mindestens zwei) einen gemeinsamen Absender oder eine gemeinsame Domain haben, aber keine öffentliche wie gmx.de. Die Regel (Ausschließen oder Einschließen, je nach Vorbild) öffnet sich zum Prüfen im Regel-Dialog; sie wird nicht angeboten, wenn sie ein von Hand oder per Export bestätigtes Dokument der anderen Art träfe. Wie viele weitere Dokumente sie träfe, steht daneben
  - Für die Anzeige braucht es kein laufendes Ollama, nur die gespeicherten Embeddings. Gibt es noch keine (z. B. ohne `bge-m3`), ist der Menüpunkt ausgegraut; der Tooltip sagt, wie sie entstehen

### Export
- Konfigurierbarer Standard-Ablageort für Rechnungen
- Batch-Export aller nicht ausgeschlossenen, noch nicht exportierten Rechnungen (Dokumente, die keine Rechnung sind, werden nie exportiert)
- Automatische Gruppierung in Verzeichnisse nach Jahr und Monat des Rechnungsdatums (`<Jahr>\<MM Monat>`, z. B. `2026\01 Januar`); Rechnungen ohne erkennbares Datum landen in `Unbekannt`. Rechnungen mit unplausiblem Rechnungsdatum (mehr als 7 Tage nach dem Eingang der Mail, in der Übersicht mit ⚠) landen nicht im Monatsordner des vermutlich falschen Datums, sondern im Ordner `Zu prüfen` direkt im Ablageort; Statuszeile und Protokoll des Exports nennen sie, die Kommandozeile schon bei der Suche mit Aussteller, Rechnungsdatum, Mail-Eingang und Dateiname. Bereits exportierte Dateien werden nicht verschoben.
- Dateinamen von Anhängen werden vor dem Speichern bereinigt (keine Pfadanteile, keine ungültigen Zeichen oder reservierten Windows-Namen); bei Namensgleichheit wird ` (1)`, ` (2)` … angehängt
- Export-Zeitstempel wird pro Dokument gespeichert und in der Übersicht angezeigt
- Dubletten werden nur einmal exportiert: Derselbe Anhang (gleicher Inhalt, erkannt per SHA-256), z. B. dieselbe Rechnung in zwei Konten, landet nur einmal im Ablageort. Die weiteren Exemplare bekommen das Exportdatum des exportierten, auch wenn sie erst bei einer späteren Suche dazukommen

### Betrieb ohne Oberfläche
- Suche, Neuklassifizierung und Export laufen auf Wunsch ohne Fenster und Dialoge, z. B. über die Windows-Aufgabenplanung (siehe [Kommandozeile](#kommandozeile))
- Es arbeitet immer nur ein Lauf gleichzeitig, egal ob im Fenster oder per Kommandozeile; ein zweiter bricht mit einer Meldung ab

### Verwaltung & Anzeige
- DataGrid-Übersicht mit Sortierung: Absender, Eingangsdatum, Betreff, Anhang, Rechnungsbetrag, Rechnungsdatum, Rechnungsersteller, Rechnungsnummer, Regel, Exportiert, Dublette
- **⚠-Markierungen:** Auffällige Werte stehen in der Übersicht fett mit ⚠, der Tooltip nennt den Grund. Gesetzt werden sie nur bei Rechnungen aus PDFs und Texten, nicht bei E-Rechnungen mit Werten aus dem XML:
  - *Rechnungsdatum* ⚠: liegt mehr als 7 Tage nach dem Eingang der Mail, vermutlich sind Tag und Monat vertauscht. Der Export legt solche Rechnungen in den Ordner `Zu prüfen`
  - *Rechnungsbetrag* ⚠: der Betrag steht nicht im Dokumenttext, das Modell hat ihn womöglich erfunden
  - *Rechnungsersteller* ⚠ und *Rechnungsnummer* ⚠: der Wert steht nicht im Dokumenttext (großzügiger Abgleich, siehe [KI-gestützte Rechnungserkennung](#ki-gestützte-rechnungserkennung))
- Die Spalte *Dublette* kennzeichnet Anhänge, die mehrfach vorliegen: Das zuerst eingegangene Exemplar ist das „Original“, die übrigen sind „Dublette“, jeweils mit der Zahl der Exemplare. Ausschließen, Einschließen und das manuelle Einordnen gelten immer für alle Exemplare; ein später gefundenes Exemplar übernimmt sie
- Die Übersicht zeigt standardmäßig nur Rechnungen. Mit *Auch Nicht-Rechnungen zeigen* erscheinen alle gecachten Dokumente, dazu die Spalte *Rechnung*
- Manuelles Einordnen per Kontextmenü (Mehrfachauswahl): *Als Rechnung markieren* / *Als keine Rechnung markieren*. Die Entscheidung bleibt bei *Neu klassifizieren* und bei erneuter Suche erhalten
- Manuelles Ausschließen/Einschließen einzelner Dokumente vom Export (Mehrfachauswahl), unabhängig davon, ob ein Dokument als Rechnung gilt
- Filter: Ausgeschlossene, bereits exportierte Dokumente und/oder Dubletten ausblenden
- Anhänge direkt aus der App heraus öffnen (nur PDF und Text; jeweils in einem eigenen Unterordner unter `%TEMP%\InvoiceSearch\`, Unterordner älter als ein Tag werden beim nächsten Öffnen entfernt)
- Fensterposition und -größe werden sitzungsübergreifend gespeichert

### Sicherheit
- Passwörter werden mit DPAPI (Windows Data Protection API) verschlüsselt gespeichert
- Keine Klartext-Speicherung von Zugangsdaten
- Anhänge kommen von beliebigen Absendern: Größe und Entpackgröße sind begrenzt (siehe [E-Mail-Anbindung](#e-mail-anbindung-imap)), XML wird ohne DTD und externe Verweise gelesen

## Voraussetzungen

- **Windows 10/11** (WPF-Anwendung)
- [**.NET 10 SDK**](https://dotnet.microsoft.com/download/dotnet/10.0)
- Für Outlook-Profile: das klassische **Outlook für Windows** mit eingerichtetem Profil
- [**Ollama**](https://ollama.com/) lokal installiert mit dem Modell `llama3`:
  ```bash
  ollama pull llama3
  ```
  Optional für die [Ähnlichkeit zu manuellen Entscheidungen](#ähnlichkeit-zu-manuellen-entscheidungen) das Embedding-Modell `bge-m3`:
  ```bash
  ollama pull bge-m3
  ```

## Bauen & Starten

```bash
cd InvoiceSearch
dotnet build
dotnet run
```

## Erste Schritte

1. **E-Mail-Konto anlegen:** *Datei → Konten* – Kontotyp wählen. Bei *Outlook-Profil* genügt das Profil (Vorgabe: Standardprofil); *Ordner laden* zeigt alle Mailordner, abgewählte werden übersprungen. Bei *IMAP* IMAP-Server, Port, Benutzername und Passwort eingeben. Die Verbindung kann direkt getestet werden. Mit *Ordner laden* holt der Dialog die Ordner des Postfachs vom Server; per Häkchen wählst du, welche durchsucht werden (ohne Laden bleibt es bei der gespeicherten Auswahl, anfangs `INBOX`). Die Übersicht zeigt den Ordner je Dokument in der Spalte „Ordner“.
2. **Ollama starten:** Sicherstellen, dass Ollama lokal läuft (`http://localhost:11434`).
3. **Suche starten:** Über die Toolbar *🔍 Suche starten* – neue E-Mails werden geladen, ihre Anhänge klassifiziert und gecacht.
4. **Ablageort festlegen:** *Datei → Ablageort festlegen…* – Zielverzeichnis für den Export wählen.
5. **Exportieren:** *📁 Exportieren* – Alle nicht ausgeschlossenen, noch nicht exportierten Rechnungen werden in den Ablageort exportiert.

## Kommandozeile

Konten, Regeln und Ablageort richtest du einmal in der Oberfläche ein, danach geht es ohne sie:

```powershell
.\InvoiceSearch.Cli.exe --search --export
.\InvoiceSearch.Cli.exe --export --export-path "D:\Rechnungen"
```

| Schalter | Wirkung |
|---|---|
| `--search` | Alle Konten durchsuchen und Anhänge klassifizieren |
| `--reclassify` | Gecachte Dokumente neu klassifizieren |
| `--export` | Offene Rechnungen exportieren |
| `--export-path <Ordner>` | Ablageort nur für diesen Lauf, sonst gilt der gespeicherte. Ein Pfad in Anführungszeichen darf nicht mit `\` enden |
| `--help` | Hilfe anzeigen |

Mehrere Schalter sind kombinierbar, die Reihenfolge ist immer Suche, Neuklassifizierung, Export. Bricht ein Schritt ab, laufen die folgenden nicht mehr. Strg+C beendet den Lauf; noch nicht verarbeitete E-Mails kommen bei der nächsten Suche dran.

| Exitcode | Bedeutung |
|---|---|
| `0` | Erfolg |
| `1` | Teilfehler: Konto nicht durchsucht, Ordner nicht gefunden, Anhänge nicht geprüft oder Export fehlgeschlagen. Die übrigen Schritte sind gelaufen |
| `2` | Abbruch: Ollama nicht verfügbar, keine Konten oder keines durchsuchbar, kein Ablageort, anderer Lauf aktiv oder sonstiger Fehler |
| `3` | Ungültige Argumente |

**Protokoll:** Alle Meldungen stehen zusätzlich in `%LocalAppData%\InvoiceSearch\logs\<Jahr>-<Monat>.log`. Es enthält Konto-, Ordner- und Anhangsnamen, aber keine Passwörter und keine Mail- oder Dokumentinhalte. Alte Protokolle löscht die App nicht.

**Zwei Programme:** `InvoiceSearch.Cli.exe` ist für die Shell gedacht, sie wartet auf das Ende und bekommt Ausgabe und Exitcode. `InvoiceSearch.exe` versteht dieselben Schalter und öffnet dann weder App- noch Konsolenfenster; eine Shell wartet darauf aber nicht. Ohne Schalter startet `InvoiceSearch.exe` wie gewohnt mit Fenster.

### Aufgabenplanung einrichten

1. *Aufgabenplanung → Aufgabe erstellen*, einen Zeitplan unter *Trigger* anlegen.
2. Unter *Aktionen* → *Programm starten* den vollen Pfad zu `InvoiceSearch.exe` eintragen, als Argumente `--search --export`.
3. Die Aufgabe muss unter **demselben Windows-Konto** laufen, mit dem die Konten angelegt wurden: Die Passwörter sind an dieses Konto gebunden (DPAPI).
4. Für Outlook-Profile *Nur ausführen, wenn der Benutzer angemeldet ist* wählen. Outlook braucht eine angemeldete Sitzung; „Unabhängig von der Benutzeranmeldung ausführen“ wird dafür nicht unterstützt.
5. Ollama muss zum Zeitpunkt des Laufs erreichbar sein.

Der Exitcode steht danach in der Spalte *Ergebnis der letzten Ausführung*.

## Technologie-Stack

| Komponente | Technologie |
|---|---|
| Framework | .NET 10, C# 14 |
| UI | WPF (XAML + Code-behind) |
| E-Mail | MailKit (IMAP/SSL), Outlook-Objektmodell (COM, späte Bindung) |
| PDF-Extraktion | PdfPig |
| KI-Klassifizierung | Ollama REST API (Llama 3, Embeddings mit bge-m3) |
| Datenbank | SQLite (Microsoft.Data.Sqlite) |
| Verschlüsselung | DPAPI (System.Security.Cryptography.ProtectedData) |

## Projektstruktur

```
InvoiceSearch/
├── Data/                          # SQLite-Repositories
│   ├── AccountRepository.cs       # E-Mail-Konten CRUD
│   ├── ClassificationRuleRepository.cs  # Klassifikationsregeln CRUD
│   ├── DocumentCacheRepository.cs # Dokumenten-Cache mit Schemamigration
│   └── SqliteDatabase.cs          # Öffnet die Datenbank (Fremdschlüssel aktiv)
├── Models/                        # Datenmodelle (Records)
│   ├── CachedDocument.cs          # Gecachter E-Mail-Anhang
│   ├── ClassificationRule.cs      # Benutzerdefinierte Regel
│   ├── EmailAccount.cs            # Kontokonfiguration (IMAP oder Outlook-Profil)
│   ├── InvoiceAnalysis.cs         # KI-Analyseergebnis
│   └── InvoiceSearchResult.cs     # Anzeige-DTO für das DataGrid
├── Services/                      # Geschäftslogik
│   ├── AppSettingsService.cs      # App-Einstellungen (Ablageort)
│   ├── AttachmentFileService.cs   # Anhänge exportieren/öffnen, Dateinamen bereinigen
│   ├── AttachmentTextExtractor.cs # Unterstützte Anhänge, Text mit Zeichensatz decodieren
│   ├── ClassificationRuleMatcher.cs  # Feste Anwendung der Klassifikationsregeln
│   ├── ClassificationService.cs   # Ollama-Kommunikation & Prompt-Aufbau (IInvoiceClassifier)
│   ├── ClassifierUnavailableException.cs  # Ausfall des Klassifizierers
│   ├── CredentialProtector.cs     # DPAPI-Verschlüsselung
│   ├── EInvoiceReader.cs          # E-Rechnungen (UBL, CII) ohne Modell lesen
│   ├── ImapTestService.cs         # IMAP-Verbindungstest
│   ├── ManualDecisionIndex.cs     # Ähnlichkeit zu von Hand eingeordneten Dokumenten
│   ├── SimilarGroupService.cs     # Gruppen ähnlicher, anders eingestufter Dokumente
│   ├── TextEmbeddingService.cs    # Embeddings über Ollama (bge-m3, ITextEmbedder)
│   ├── MailProcessor.cs           # Verarbeitung geholter E-Mails: Text, Klassifizierung, Fehlerzählung
│   ├── ExportWorkflow.cs          # Ablauf: offene Rechnungen exportieren
│   ├── ReclassificationWorkflow.cs  # Ablauf: Cache neu klassifizieren
│   ├── SearchWorkflow.cs          # Ablauf: alle Konten und Ordner durchsuchen
│   ├── RunLock.cs                 # Nur ein Lauf gleichzeitig
│   ├── MailAccountSession.cs      # Konto für die Suche öffnen (IMAP oder Outlook)
│   ├── IMailFolderSearch.cs       # Gemeinsame Schnittstelle der Ordnersuche
│   ├── MailSearchService.cs       # IMAP-Abruf neuer E-Mails
│   ├── OutlookFolders.cs          # Auswahl der zu durchsuchenden Outlook-Ordner
│   ├── OutlookItemSelector.cs     # Neue Outlook-Elemente erkennen und nummerieren
│   ├── OutlookProfiles.cs         # Outlook-Profile aus der Registry
│   ├── OutlookSearchService.cs    # Suche in einem Outlook-Ordner
│   ├── OutlookSession.cs          # COM-Zugriff auf Outlook (nur lesend)
│   ├── LimitedFilterProvider.cs   # Begrenzt die Entpackgröße der PDF-Streams (Zip-Bombe)
│   ├── PdfTextExtractor.cs        # PDF-Text und eingebettetes ZUGFeRD-XML (PdfPig)
│   ├── XrefStreamGuard.cs         # Prüft Querverweis-Streams vor PdfPig (Zip-Bombe)
│   └── WindowPlacementService.cs  # Fensterposition speichern/laden
├── AccountDialog.xaml/.cs         # Dialog: Konto anlegen/bearbeiten
├── AccountsWindow.xaml/.cs        # Fenster: Kontoverwaltung
├── ClassificationRuleDialog.xaml/.cs  # Dialog: Regel anlegen/bearbeiten
├── ClassificationRulesWindow.xaml/.cs # Fenster: Regelverwaltung
├── MainWindow.xaml/.cs            # Hauptfenster mit DataGrid & Toolbar
├── SimilarDocumentsWindow.xaml/.cs # Fenster: ähnliche Dokumente gesammelt einordnen
├── CommandLine/                   # Lauf ohne Oberfläche
│   ├── CommandLineOptions.cs      # Schalter auswerten, Hilfetext
│   ├── ExitCode.cs                # Exitcodes
│   ├── HeadlessHost.cs            # Einstieg: Sperre, Datenbank, Nachrichtenschleife für Outlook
│   ├── HeadlessRunner.cs          # Suche, Neuklassifizierung, Export in fester Reihenfolge
│   └── RunLog.cs                  # Ausgabe und Logdatei
├── Program.cs                     # Start mit Fenster oder, mit Schaltern, ohne
└── InvoiceSearch.csproj           # Projektdatei

InvoiceSearch.Cli/                 # Konsolenprogramm für die Shell, ruft HeadlessHost auf
```

## Datenspeicherung

Alle lokalen Daten liegen unter `%LocalAppData%\InvoiceSearch\`:

| Datei | Inhalt |
|---|---|
| `accounts.db` | SQLite-Datenbank (Konten mit gewählten bzw. bei Outlook abgewählten Ordnern, Nummern der Outlook-Elemente, Suchstand je Konto und Ordner, Dokumenten-Cache mit allen Anhängen, Klassifikationsregeln); wächst mit den Anhängen im Postfach |
| `window-placement.json` | Fensterposition und -größe |
| `app-settings.json` | App-Einstellungen (Standard-Ablageort) |
| `logs\` | Protokolle der Läufe ohne Oberfläche, eine Datei je Monat |
| `run.lock` | Sperre, damit nur ein Lauf gleichzeitig arbeitet |
