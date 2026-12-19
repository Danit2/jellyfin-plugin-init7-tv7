# Changelog

Alle wichtigen Änderungen an diesem Plugin. Das Format folgt [Keep a Changelog](https://keepachangelog.com/de/1.1.0/), die Versionen folgen [Semantic Versioning](https://semver.org/lang/de/).

## [Unreleased]

## [1.0.4] - 2026-12-19

Version 1.0.3 wurde zurückgezogen, weil das Paket versehentlich den Stand von 1.0.2 enthielt.

### Behoben

- Schauen mehrere Geräte denselben Sender und beendet eines die Wiedergabe, läuft der Sender auf den anderen Geräten weiter.

### Geändert

- Neues Logo, überarbeitete Beschreibung und Einstellungsseite.
- Releases werden automatisch erstellt, sobald eine neue Version auf `main` liegt. Version, Tag und Changelog werden vorher auf Übereinstimmung geprüft.

## [1.0.2] - 2026-12-19

### Hinzugefügt

- Logo im Plugin-Katalog.
- Hinweis an Administratoren, wenn ein Update installiert ist und Jellyfin neu starten muss, mit einem Knopf zum Neustarten auf der Einstellungsseite.
- Option, Jellyfin nach einem Update automatisch neu zu starten, sobald nichts mehr läuft.
- Bilder im Programmführer aus einer frei wählbaren XMLTV-Quelle.
- Die Statusseite zeigt die laufende Plugin-Version.

### Behoben

- Nach einem kurzen Empfangsunterbruch bleibt die Wiedergabe nicht mehr hängen.
- Direkt nach einem Unterbruch gibt es keine Bildfehler mehr.

### Geändert

- Bleiben die Daten aus, meldet sich das Plugin schon nach 2 statt 5 Sekunden neu an der Multicast-Gruppe an.
- Die Statusseite zeigt Empfangslücken und die überbrückte Zeit pro Sender.
- Stream-Informationen werden 30 Tage statt 72 Stunden wiederverwendet.

## [1.0.1] - 2026-12-19

### Behoben

- Der Programmführer blieb leer.
- Die Wiedergabe brach ab, bevor ein Bild kam.

### Geändert

- Unerwartete Werte in der Init7-API lassen nicht mehr ganze Einträge wegfallen.
- „Untertitel und Videotext behalten“ gilt nur noch für Aufnahmen und ist standardmässig aus.

## [1.0.0] - 2026-12-19

### Hinzugefügt

- Live-TV-Tuner „Init7 TV7“ mit allen Sendern der Init7-Multicast-Liste, mit Logos, Nummern und Sprachgruppen.
- Full HD (HEVC 1080p50) für die SRG-Sender.
- Direkter Multicast-Empfang ohne udpxy.
- Start am Keyframe und gehaltener letzter Sender für schnelle Senderwechsel.
- Tonspuren mit verständlichen Namen, Audiodeskription und klare Sprache am Ende der Liste.
- Programmführer direkt aus der Init7-API. Jede Sendung ausser Filmen ist als Serie aufnehmbar.
- Automatische Einrichtung von Tuner und Programmquelle.
- Einstellungsseite mit Status der Init7-API, der Sender und des Empfangs.

[Unreleased]: ../../compare/v1.0.4...HEAD
[1.0.4]: ../../compare/v1.0.2...v1.0.4
[1.0.2]: ../../compare/v1.0.1...v1.0.2
[1.0.1]: ../../compare/v1.0.0...v1.0.1
[1.0.0]: ../../releases/tag/v1.0.0
