# Changelog

Alle nennenswerten Änderungen für Anwender. Neueste Version oben.

## Unveröffentlicht

- Outlook-Profil als Quelle: Ein Profil des klassischen Outlook wird als ein Konto angelegt. Die Suche durchläuft alle Konten und Mailordner des Profils, ohne Gelöschte Elemente, Junk, Entwürfe, Postausgang und Gesendete Elemente. Ordner lassen sich abwählen, Outlook wird nur gelesen. In Outlook verschobene Mails werden nicht doppelt verarbeitet oder exportiert.
- Gleichnamige Anhänge einer E-Mail überschreiben sich nicht mehr, der zweite heißt z. B. `Rechnung (2).pdf`.
- Textanhänge ohne Zeichensatzangabe (u. a. alle aus Outlook) werden mit erkanntem Zeichensatz gelesen, Windows-1252-Dateien zeigen richtige Umlaute.
- Mehrere Ordner je Konto: Neben dem Posteingang lassen sich weitere IMAP-Ordner auswählen. Eine erneute Suche holt nur noch neue E-Mails vom Server und ist dadurch deutlich schneller.
- Alle Anhänge werden zwischengespeichert, nicht nur erkannte Rechnungen. Die Neuklassifizierung kann so auch abgelehnte Dokumente nachträglich als Rechnung erkennen. Mit „Auch Nicht-Rechnungen zeigen“ sind sie sichtbar und lassen sich von Hand als Rechnung oder keine Rechnung markieren.
- Klassifikationsregeln greifen jetzt zuverlässig: Ein Ausschluss lehnt ein Dokument immer ab, ein Einschluss erkennt es immer als Rechnung. Muster in `/…/` gelten als regulärer Ausdruck. Die Spalte „Regel“ zeigt, welche Regel gegriffen hat.
- Ist Ollama nicht erreichbar, bricht die Suche mit einer Meldung ab. Die betroffenen E-Mails werden bei der nächsten Suche erneut geprüft und gehen nicht mehr verloren.
- Export nach Jahr und Monat (`2026\01 Januar`) statt nur nach Monat.
- Sicherheit: Anhangsnamen werden beim Export und Öffnen bereinigt, sodass keine Datei außerhalb des Zielordners landen kann. Geöffnet werden nur noch PDF- und Textdateien.
- Textanhänge werden mit ihrem Zeichensatz gelesen (Umlaute in Latin-1-Dateien). PDFs ohne Text (Scans) werden in der Statuszeile gemeldet.
- Intern: Release-Ablauf ohne automatischen Merge, Prüfung auf UTF-8 ohne BOM in der CI, Aufräumen alter Dateien, Tests für die Kernlogik.

## 1.0.1 (2026-04-17)

- Release-Paket: Zu jeder Version gibt es jetzt ein ZIP mit der fertigen App als GitHub-Release.
- Intern: Unit-Tests für Datenzugriff, Modelle und Dienste ergänzt.

## 1.0.0 (2026-04-15)

- Erste Version: Durchsuchen von IMAP-Postfächern nach Rechnungsanhängen.
- KI-gestützte Erkennung von Rechnungen mit einem lokalen Modell (Ollama), mit Zwischenspeicher und Export.
- Eigene Klassifizierungsregeln.
