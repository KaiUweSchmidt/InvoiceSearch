# Changelog

Alle nennenswerten Änderungen für Anwender. Neueste Version oben.

## Unveröffentlicht

### Behoben
- **Versionsnummer der Kommandozeile:** `InvoiceSearch.Cli.exe` trägt jetzt dieselbe Versionsnummer wie die App, statt immer `1.0.0` zu melden.

## 1.3.0 (2026-12-29)

### Neu
- **Regelvorschläge aus manuellen Entscheidungen:** Das Fenster *Klassifikationsregeln* schlägt Ausschlussregeln vor, wenn du Dokumente eines Absenders mehrfach von Hand als „keine Rechnung“ eingeordnet hast. Ein Vorschlag trifft nie ein von Hand als Rechnung eingeordnetes oder exportiertes Dokument und zeigt, wie viele weitere als Rechnung eingestufte Dokumente er träfe. Du kannst ihn übernehmen (im Regel-Dialog zum Prüfen) oder dauerhaft verwerfen. Die vorhandene Datenbank wird beim ersten Start ohne Datenverlust erweitert.
- **E-Rechnungen (XRechnung) werden direkt gelesen:** XML-Anhänge in UBL- oder CII-Syntax erkennt die App als Rechnung und übernimmt Zahlbetrag, Rechnungsdatum und Aussteller aus den Feldern, ohne das KI-Modell zu fragen, also auch ohne laufendes Ollama. Die Spalte „Regel“ zeigt dann „E-Rechnung“; Gutschriften erscheinen ebenfalls, damit sie dem Steuerberater vorliegen, und sind dort mit „E-Rechnung (Gutschrift)“ gekennzeichnet. Ausschlussregeln greifen weiter, und *Neu klassifizieren* erkennt auch bereits gespeicherte E-Rechnungen.
- **Rechnungsnummer in der Übersicht:** Eine neue, sortierbare Spalte „Rechnungsnummer“ zeigt die Nummer jeder Rechnung. E-Rechnungen liefern sie direkt aus dem XML, bei PDFs ermittelt sie das KI-Modell, sofern es eine findet. Für bereits gespeicherte Dokumente füllt *Neu klassifizieren* die Nummer nach; die vorhandene Datenbank wird beim ersten Start ohne Datenverlust erweitert.
- **ZUGFeRD und Factur-X:** Steckt in einem PDF das XML einer E-Rechnung (`factur-x.xml`, `zugferd-invoice.xml`, `xrechnung.xml`), übernimmt die App Betrag, Datum, Aussteller und Rechnungsnummer daraus, ohne KI-Modell, auch bei PDFs ohne Textebene. *Neu klassifizieren* erkennt so auch bereits gespeicherte ZUGFeRD-Rechnungen. PDFs ohne eingebettetes XML prüft wie bisher das Modell.
- **Dubletten aus mehreren Konten:** Liegt derselbe Anhang in mehreren Konten oder Ordnern, z. B. weil eine Rechnung an zwei Adressen ging, exportiert die App ihn nur noch einmal statt zusätzlich als `… (1).pdf`. Die übrigen Exemplare gelten als exportiert, auch wenn sie erst bei einer späteren Suche auftauchen. Die neue Spalte „Dublette“ kennzeichnet sie, *Dubletten ausblenden* blendet sie aus. Ausschließen und das manuelle Einordnen als Rechnung oder keine Rechnung gelten für alle Exemplare. Die vorhandene Datenbank wird beim ersten Start ohne Datenverlust erweitert.
- **Manuelle Entscheidungen helfen bei ähnlichen Dokumenten:** Hast du ein Dokument von Hand als Rechnung oder keine Rechnung eingeordnet, erfährt das KI-Modell davon, sobald ein neues Dokument ihm stark ähnelt (ab 80 %), auch wenn es von einem anderen Absender kommt, z. B. der Gehaltsnachweis eines neuen Arbeitgebers. Die Spalte „Regel“ nennt das Vorbild („Ähnlich wie … (manuell, 93 %)“) oder zeigt mit „Abweichend von …“, dass das Modell anders entschieden hat. Dafür braucht Ollama zusätzlich das Modell `bge-m3` (`ollama pull bge-m3`); fehlt es, läuft alles wie bisher und die Statuszeile bzw. das Protokoll weist darauf hin. *Neu klassifizieren* berechnet die nötigen Daten für bereits gespeicherte Dokumente nach; die vorhandene Datenbank wird beim ersten Start ohne Datenverlust erweitert.
- **Ähnliche Dokumente gesammelt einordnen:** *Datei → Ähnlich zu deinen Entscheidungen…* zeigt zu jedem von Hand eingeordneten Dokument die Dokumente, die ihm stark ähneln (ab 80 %), aber anders eingestuft sind, mit Ähnlichkeit, Einstufung, Absender, Betreff und Anhang. Du kannst alle oder ausgewählte nach einer Rückfrage so einordnen wie das Vorbild, auch weitere Exemplare desselben Anhangs; die Übersicht zeigt das sofort. Haben die Dokumente einen gemeinsamen Absender, lässt er sich als Regel übernehmen, die du im Regel-Dialog prüfst. Dafür braucht es kein laufendes Ollama, nur die mit `bge-m3` gespeicherten Daten; fehlen sie, ist der Menüpunkt ausgegraut.
- **Unplausibles Rechnungsdatum im Export und im Protokoll:** Rechnungen, deren Datum mehr als 7 Tage nach dem Eingang der Mail liegt (in der Übersicht mit ⚠), legt der Export nicht mehr in den Monatsordner des vermutlich falschen Datums, sondern in den Ordner `Zu prüfen` im Ablageort. Dort lassen sie sich prüfen und von Hand einsortieren. Statuszeile und Protokoll des Exports nennen die Anzahl; die Kommandozeile führt jede betroffene Rechnung im Protokoll mit Aussteller, Rechnungsdatum, Mail-Eingang und Dateiname auf, schon bei der Suche.
- **Grund für verworfene Anhänge im Protokoll:** Die Kommandozeile nennt im Protokoll jetzt für jeden Anhang, der nicht als Rechnung übernommen wird, den Grund: keine Rechnung laut Modell (gegebenenfalls mit dem Hinweis aus einer ähnlichen manuellen Entscheidung) oder laut einer Ausschlussregel, oder warum er nicht geprüft wurde (kein Inhalt, nicht lesbar, PDF ohne Text, keine verwertbare Antwort). Das gilt für die Suche und für *Neu klassifizieren*; im Fenster erscheinen dieselben Meldungen in der Statuszeile.

### Sicherheit
- **Größengrenze für Anhänge:** Anhänge über 50 MB werden nicht mehr geöffnet und nicht in der Datenbank gespeichert, sondern als nicht prüfbar mit Absender, Betreff und Namen abgelegt; die Statuszeile meldet sie. Ein präpariertes PDF, das beim Entpacken riesig wird („Zip-Bombe“), kann die App nicht mehr zum Absturz bringen: Mehr als 256 MB entpackt gilt ebenfalls als nicht prüfbar, auch wenn die Bombe im Querverweis-Stream des PDFs steckt. Gewöhnliche Rechnungen sind davon nicht betroffen.
- **Aussteller aus E-Rechnungen bereinigt:** Der Verkäufername aus dem XML einer E-Rechnung (UBL und CII, auch aus ZUGFeRD/Factur-X) durchläuft jetzt dieselbe Bereinigung wie die Antwort des KI-Modells: Steuer- und Richtungszeichen sowie Zeilenumbrüche werden entfernt, ein Name über 200 Zeichen bleibt leer. Gewöhnliche Namen bleiben unverändert. Bereits gespeicherte E-Rechnungen erfasst *Neu klassifizieren*.

### Behoben
- **Beträge und Daten deutsch formatiert:** Die Übersicht zeigte Beträge und Daten in amerikanischer Schreibweise (`1,234.56 €`). Jetzt erscheinen sie deutsch (`1.234,56 €`, `29.12.2026`). Sortierung und Export sind unverändert.
- **Kurze Störungen von Ollama brechen den Lauf nicht mehr ab:** Antwortet Ollama mit HTTP 500, 502 oder 503 oder reißt die Verbindung ab (z. B. weil das Modell abgestürzt ist und neu startet), versucht die App die Anfrage nach 5 und dann nach 15 Sekunden erneut und meldet das in der Statuszeile bzw. im Protokoll. Das gilt für die Klassifizierung und für den Vergleich mit manuellen Entscheidungen. Erst wenn auch der letzte Versuch scheitert, bricht der Lauf wie bisher ab bzw. läuft ohne Vergleich weiter. Ein fehlendes Modell (404) und eine Zeitüberschreitung werden nicht wiederholt.
- **Textanhänge in UTF-16 ohne BOM lesbar:** Textanhänge (TXT, CSV, HTML, XML) in UTF-16 ohne Byte-Order-Mark und ohne angegebenen Zeichensatz wurden zeichenweise auseinandergerissen (`R e c h n u n g`). Die App erkennt sie jetzt. Bei bereits gespeicherten Anhängen dieser Art liest *Neu klassifizieren* den Text neu und ersetzt den zerstückelten.
- **Vollständiger Dokumenttext auch bei Steuerzeichen:** Enthielt der Text eines PDFs ein Nullzeichen (PdfPig liefert es z. B. für Bindestriche in Rechnungsnummern), wurde er in der Datenbank nur bis dorthin gespeichert. Die erste Suche klassifizierte richtig, *Neu klassifizieren* sah aber nur den Anfang und konnte die Rechnung als „keine Rechnung“ einstufen oder Betrag und Datum verlieren; auch Regeln auf den Dokumenttext griffen nicht. Nullzeichen und andere Steuerzeichen außer Zeilenumbruch und Tabulator werden jetzt durch Leerzeichen ersetzt. Bei bereits gespeicherten PDFs liest *Neu klassifizieren* den Text aus dem gespeicherten Anhang neu und ersetzt den abgeschnittenen.
- **Keine Zeitüberschreitung mehr bei sehr langen Anhängen:** Lange Textanhänge oder PDFs gingen vollständig an das KI-Modell, was sehr lange dauerte und die Suche mit „Ollama nicht erreichbar“ abbrechen konnte. Jetzt erhält das Modell höchstens 12.000 Zeichen, nämlich Anfang und Ende des Dokuments; dazwischen markiert die App die Auslassung. Außerdem fordert die App das volle Kontextfenster von Llama 3 an, damit Ollama die Anweisung an das Modell nicht abschneidet. Kurze Dokumente sind nicht betroffen; gespeichert und für Klassifikationsregeln genutzt wird weiter der vollständige Text.
- **Tag und Monat im Rechnungsdatum nicht mehr vertauscht:** Bei Rechnungen mit Datum wie `09/11/2026` (z. B. deutsche Microsoft-Rechnungen) machte das KI-Modell daraus den 11. September statt des 9. November, und der Export legte die Rechnung in den falschen Monatsordner. Die App prüft das Datum jetzt am Dokumenttext nach und korrigiert es, wenn es dort nur in vertauschter Lesart steht; US-Rechnungen bleiben unverändert. Ein Rechnungsdatum, das deutlich (mehr als 7 Tage) nach dem Eingang der Mail liegt, ist in der Übersicht fett mit ⚠ markiert. Bereits gespeicherte Rechnungen korrigiert *Neu klassifizieren*.
- **Rechnungsdatum englischer Rechnungen mit Hilfe des Mail-Eingangs:** Bei englischen Rechnungen, deren Datum wie `05/03/2026` in beiden Lesarten möglich ist, blieb das Datum des KI-Modells bisher stehen, auch wenn es Wochen nach dem Eingang der Mail lag. Liegt es mehr als 7 Tage danach und die andere Lesart aus dem Dokument am oder vor dem Eingangstag, übernimmt die App jetzt diese. US-Rechnungen mit eindeutigem Datum bleiben unverändert. Bereits gespeicherte Rechnungen prüft *Neu klassifizieren* mit ihrem gespeicherten Eingangsdatum.
- **Erfundene Beträge erkennbar:** Die App prüft den Betrag, den das KI-Modell liefert, am Dokumenttext nach (deutsche und englische Schreibweise, mit oder ohne Tausendertrennzeichen). Steht er dort nicht, bleibt er stehen, ist in der Übersicht aber fett mit ⚠ markiert; der Tooltip bittet um Prüfung im Anhang. Typische Verlegenheitsantworten des Modells (123,45 und 0,00), die nicht im Dokument stehen, werden verworfen; der Betrag bleibt dann leer. Das Modell übernimmt außerdem keine Beispielwerte aus seiner Anweisung mehr, und bei einer Rechnung über 0,00 € (z. B. Gratis-Testphase) zählt der berechnete Betrag, nicht der spätere Monatspreis aus dem Hinweistext. E-Rechnungen sind nicht betroffen. Bereits gespeicherte Rechnungen prüft *Neu klassifizieren*; die vorhandene Datenbank wird beim ersten Start ohne Datenverlust erweitert.
- **Erfundene Rechnungsersteller und Rechnungsnummern erkennbar:** Wie beim Betrag prüft die App jetzt auch Rechnungsersteller und Rechnungsnummer, die das KI-Modell liefert, am Dokumenttext nach. Steht einer davon nicht im Dokument, bleibt er stehen, ist in der Übersicht aber fett mit ⚠ markiert; der Tooltip bittet um Prüfung im Anhang. Der Abgleich ist großzügig: Bei der Nummer zählen Groß-/Kleinschreibung, Leerzeichen und Satzzeichen nicht, beim Rechnungsersteller außerdem Rechtsformen wie GmbH oder AG, Umlaute in der Schreibweise ae/oe/ue und die Reihenfolge der Wörter. E-Rechnungen sind nicht betroffen. Bereits gespeicherte Rechnungen prüft *Neu klassifizieren*; die vorhandene Datenbank wird beim ersten Start ohne Datenverlust erweitert.
- **Weniger „nicht prüfbar“ bei ungewöhnlichen Modellantworten:** Liefert das KI-Modell Aussteller oder Rechnungsdatum in unerwarteter Form (z. B. als Zahl oder Liste), bleiben nur diese Felder leer; Rechnungsentscheidung, Betrag und Rechnungsnummer werden trotzdem übernommen. Ein Rechnungsdatum, das nicht im Format JJJJ-MM-TT kommt, bleibt leer statt unlesbar übernommen zu werden. Steuerzeichen, Zeilenumbrüche und überlange Texte im Aussteller werden bereinigt. Bereits gespeicherte Anhänge, bei denen das passiert ist, erfasst *Neu klassifizieren*.

## 1.2.0 (2026-12-16)

### Neu
- **Suche und Export ohne Oberfläche:** `InvoiceSearch.Cli.exe --search --export` läuft ohne Fenster und Rückfragen, z. B. über die Windows-Aufgabenplanung. Exitcode und Protokoll zeigen, ob alles geklappt hat. Aufruf und Einrichtung stehen im README.
- **Nur ein Lauf gleichzeitig:** Suche, Neuklassifizierung und Export starten nicht, solange ein anderes Fenster oder ein geplanter Lauf arbeitet. So wird nichts doppelt verarbeitet oder exportiert.

### Verbessert
- **Ein defektes Konto stoppt die Suche nicht mehr:** Lehnt ein Server die Anmeldung ab oder ist Outlook nicht verfügbar, durchsucht die App die übrigen Konten und nennt am Ende das betroffene Konto mit dem Grund.

### Behoben
- **Fenster nach Monitorwechsel wieder sichtbar:** Lag das gespeicherte Fenster nach geänderter Monitoranordnung außerhalb aller Bildschirme, wurde es nirgends angezeigt. Jetzt erscheint es dann zentriert auf dem Hauptmonitor.

## 1.1.0 (2026-12-14)

### Neu
- **Outlook-Profil als Quelle:** Ein Profil des klassischen Outlook lässt sich als ein Konto anlegen. Die Suche durchläuft alle Konten und Mailordner des Profils, ohne Gelöschte Elemente, Junk, Entwürfe, Postausgang und Gesendete Elemente. Ordner lassen sich abwählen, Outlook wird nur gelesen. In Outlook verschobene Mails werden nicht doppelt verarbeitet oder exportiert.
- **Mehrere Ordner je IMAP-Konto:** Neben dem Posteingang lassen sich weitere Ordner auswählen. Eine erneute Suche holt nur noch neue E-Mails und ist dadurch deutlich schneller.
- **Alle Anhänge werden zwischengespeichert,** nicht nur erkannte Rechnungen. Die Neuklassifizierung kann so auch abgelehnte Dokumente nachträglich als Rechnung erkennen. Mit „Auch Nicht-Rechnungen zeigen“ sind sie sichtbar und lassen sich von Hand als Rechnung oder keine Rechnung markieren.
- **Export nach Jahr und Monat** (`2026\01 Januar`) statt nur nach Monat.

### Verbessert
- Klassifikationsregeln greifen zuverlässig: Ein Ausschluss lehnt ein Dokument immer ab, ein Einschluss erkennt es immer als Rechnung. Muster in `/…/` gelten als regulärer Ausdruck. Die Spalte „Regel“ zeigt, welche Regel gegriffen hat.
- Ist Ollama nicht erreichbar, bricht die Suche mit einer Meldung ab. Die betroffenen E-Mails werden bei der nächsten Suche erneut geprüft und gehen nicht mehr verloren.
- Textanhänge werden mit dem richtigen Zeichensatz gelesen, auch ohne Angabe in der Mail (Umlaute in Latin-1- und Windows-1252-Dateien). PDFs ohne Text (Scans) werden in der Statuszeile gemeldet.
- Gleichnamige Anhänge einer E-Mail überschreiben sich nicht mehr, der zweite heißt z. B. `Rechnung (2).pdf`.

- **Unplausibles Rechnungsdatum im Export und im Protokoll:** Rechnungen, deren Datum mehr als 7 Tage nach dem Eingang der Mail liegt (in der Übersicht mit ⚠), legt der Export nicht mehr in den Monatsordner des vermutlich falschen Datums, sondern in den Ordner `Zu prüfen` im Ablageort. Dort lassen sie sich prüfen und von Hand einsortieren. Statuszeile und Protokoll des Exports nennen die Anzahl; die Kommandozeile führt jede betroffene Rechnung im Protokoll mit Aussteller, Rechnungsdatum, Mail-Eingang und Dateiname auf, schon bei der Suche.

### Sicherheit
- Anhangsnamen werden beim Export und Öffnen bereinigt, sodass keine Datei außerhalb des Zielordners landen kann. Geöffnet werden nur noch PDF- und Textdateien.

### Hinweis
- Die Datenbank `accounts.db` wird beim ersten Start automatisch erweitert; vorhandene Konten, Suchstände und zwischengespeicherte Dokumente bleiben erhalten.

### Intern
- Release-Ablauf ohne automatischen Merge, Prüfung auf UTF-8 ohne BOM in der CI, Aufräumen alter Dateien, Tests für die Kernlogik.

## 1.0.1 (2026-04-17)

- Release-Paket: Zu jeder Version gibt es jetzt ein ZIP mit der fertigen App als GitHub-Release.
- Intern: Unit-Tests für Datenzugriff, Modelle und Dienste ergänzt.

## 1.0.0 (2026-04-15)

- Erste Version: Durchsuchen von IMAP-Postfächern nach Rechnungsanhängen.
- KI-gestützte Erkennung von Rechnungen mit einem lokalen Modell (Ollama), mit Zwischenspeicher und Export.
- Eigene Klassifizierungsregeln.
