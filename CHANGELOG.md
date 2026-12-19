# Changelog

Alle wichtigen Änderungen an diesem Projekt stehen in dieser Datei.
Das Format folgt [Keep a Changelog](https://keepachangelog.com/de/1.1.0/), die Versionen folgen [Semantic Versioning](https://semver.org/lang/de/).

## [Unreleased]

## [1.0.0] - 2026-12-19

### Hinzugefügt

- Eigener Live-TV-Tuner „Init7 TV7“ für Jellyfin 12.x mit allen Sendern der Init7-Multicast-Liste, Logos, Nummern und Sprachgruppen.
- Full HD (HEVC 1080p50) für die SRG-Sender: ersetzt die 720p-Version, als zusätzlicher Sender oder aus.
- Direkter Multicast-Empfang ohne udpxy: eigener Empfangs-Thread, einstellbarer Socket-Puffer, Ringpuffer im Arbeitsspeicher und erneute IGMP-Anmeldung, wenn keine Daten mehr kommen.
- Aufbereitung des Transport-Streams: Null- und Datenpakete werden entfernt, PAT und PMT neu geschrieben, Continuity Counter geprüft, Start am Keyframe, PAT/PMT vor jedem Keyframe.
- Jeder Zuschauer, jede Aufnahme und jede Direktwiedergabe startet am neuesten Keyframe. Ein zu langsamer Leser springt nach vorne, statt den Empfang zu bremsen.
- Letzten Sender halten: einstellbare Haltezeit und Anzahl gehaltener Sender.
- Tonspuren: Erkennung von Audiodeskription und klarer Sprache aus den DVB-Deskriptoren, Benennung, Sortierung und Standardspur. Optional Dolby Digital zuerst oder Audiodeskription entfernen.
- Eigene Probe der Stream-Informationen mit Cache pro Sender, Stream-Layout und Bildformat, echte Bitrate statt Schätzung.
- Programmführer direkt aus der Init7-API ohne XMLTV, mit Staffel und Folge, Kategorien, Altersfreigabe, Regie und Besetzung. Jede Sendung (ausser Filme) ist als Serie aufnehmbar.
- Automatische Einrichtung von Tuner und Programmquelle unter Live TV.
- Einstellungsseite auf Deutsch mit Status: Init7-Freigabe, Sender, Programmführer und aktive Sender mit Bitrate, Format, Verlusten und Startzeit.
- GitHub-Workflows für Build/Test und Releases mit automatisch gepflegter `manifest.json` als Jellyfin-Plugin-Repository.

[Unreleased]: ../../compare/v1.0.0...HEAD
[1.0.0]: ../../releases/tag/v1.0.0
