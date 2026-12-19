# Changelog

Alle wichtigen Änderungen an diesem Projekt stehen in dieser Datei.
Das Format folgt [Keep a Changelog](https://keepachangelog.com/de/1.1.0/), die Versionen folgen [Semantic Versioning](https://semver.org/lang/de/).

## [Unreleased]

## [1.0.3] - 2026-12-19

### Behoben

- Ein Sender brach auf einem Gerät ab, sobald ein anderes Gerät denselben Sender beendete. Jellyfin zählt die Zuschauer eines Live-Streams manchmal zu niedrig, zum Beispiel wenn ein Handy unterwegs kurz die Verbindung verliert und seinen Stopp danach doppelt meldet. Jellyfin schliesst den Stream dann, obwohl noch ein Gerät schaut. Das Plugin hält den Sender jetzt so lange, wie ein Player den Stream tatsächlich liest (Direct Play, ffmpeg oder Aufnahme). Ein Player, der 60 Sekunden lang nichts mehr liest, zählt nicht mehr, damit ein hängender Player den Sender nicht ewig belegt. Das Log meldet solche Fälle mit „Jellyfin closed …, but … player(s) still read it“.

## [1.0.2] - 2026-12-19

### Hinzugefügt

- Logo für das Plugin, im Katalog und in der Plugin-Liste von Jellyfin.
- Hinweis nach einem Update: Jellyfin lädt eine neue Plugin-Version erst nach einem Neustart und zeigt das selbst nirgends an. Das Plugin meldet ein installiertes Update jetzt den angemeldeten Administratoren, schreibt eine Warnung ins Log und zeigt in den Einstellungen die installierte und die laufende Version mit dem Knopf „Jellyfin jetzt neu starten“.
- Neue Einstellung „Nach einem Plugin-Update automatisch neu starten, sobald Jellyfin frei ist“ (Standard: an). Jellyfin startet erst neu, wenn drei Minuten lang nichts abgespielt oder aufgenommen wird, keine Aufnahme in den nächsten 10 Minuten ansteht und keine geplante Aufgabe läuft. Lädt Jellyfin die neue Version danach nicht, gibt es für sie keinen zweiten automatischen Neustart.
- Bilder zu den Sendungen im Programmführer. Init7 liefert selbst keine, darum lassen sie sich aus einer zusätzlichen XMLTV-Quelle übernehmen (Adresse oder Datei, auch `.gz`). Das Plugin nimmt daraus nur die Bilder und ordnet sie über Sender, Startzeit und Titel den Init7-Sendungen zu. Die Quelle wird alle 12 Stunden neu geladen, eine geänderte Einstellung aktualisiert den Programmführer sofort. Die Statusseite zeigt, wie viele Sendungen und Sender ein Bild haben.
- Die Statusseite zeigt die laufende Plugin-Version.

### Behoben

- Nach einem Empfangsunterbruch blieb die Wiedergabe hängen: Die Zeitstempel sprangen um die Länge der Lücke, und der Player wartete an diesem Sprung. Jetzt geht der Stream nach einer Lücke am nächsten Keyframe weiter, und alle folgenden Zeitstempel (PCR, PTS, DTS) werden um die Lücke zurückgesetzt. Der Player sieht einen Stream, der kurz pausiert hat.
- Nach einer Lücke kamen zuerst Bruchstücke eines Bildes ohne Keyframe, was Decoder-Fehler und Artefakte gab. Diese Pakete werden bis zum nächsten Keyframe verworfen.

### Geändert

- Erneute Anmeldung an der Multicast-Gruppe schon nach 2 statt 5 Sekunden ohne Daten. Weitere Versuche folgen frühestens nach 15 Sekunden, weil jedes Verlassen die Wartezeit im Netz neu starten kann. Eine langsame erste Anmeldung wird nicht mehr unterbrochen. Wer den alten Standardwert 5 hatte, bekommt beim Update automatisch 2.
- Ein Unterbruch wird erst als Lücke gezählt, wenn Pakete wirklich fehlen (Continuity Counter oder Zeitstempel springen). Hat nur der Empfangs-Thread kurz gewartet, ändert sich nichts.
- Im Log steht, wann die Daten nach einem Unterbruch zurückkommen (`back after … ms`). Die Statusseite zeigt pro Sender die Lücken und die überbrückte Zeit.
- Neue Einstellung „Empfangslücken überbrücken“ (Standard: an).
- Stream-Informationen werden 30 Tage statt 72 Stunden wiederverwendet. Weil bei jedem Start geprüft wird, ob Bildformat und Tonspuren noch stimmen, braucht es seltener eine neue Probe. Wer den alten Standardwert hatte, bekommt den neuen automatisch.

## [1.0.1] - 2026-12-19

### Behoben

- Programmführer blieb leer: Init7 liefert die IDs von Sendern und Sendungen als UUID, das Plugin erwartete Zahlen und verwarf deshalb jeden Eintrag. IDs werden jetzt als Text gelesen.
- Wiedergabe brach mit einem Player-Fehler ab, bevor ein Bild kam: Jellyfin bot Videotext als Untertitel an und scheiterte beim Live-Stream daran („has no subtitle cache“). Beim Live-Schauen werden nur noch Bild und Ton gemeldet.

### Geändert

- Die Init7-API wird nachsichtig gelesen: Ein Feld mit unerwartetem Typ macht nur dieses Feld leer, statt den ganzen Eintrag zu verwerfen. Werden trotzdem Einträge übersprungen, steht eine Warnung mit Beispiel im Log.
- Nach jedem Laden des Programmführers steht die Zahl der Sendungen und Sender im Log (`guide updated`), bei einer leeren Antwort eine Warnung.
- Die Einstellung „Untertitel und Videotext behalten“ heisst jetzt „… in Aufnahmen behalten“ und ist standardmässig aus.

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

[Unreleased]: ../../compare/v1.0.3...HEAD
[1.0.3]: ../../compare/v1.0.2...v1.0.3
[1.0.2]: ../../compare/v1.0.1...v1.0.2
[1.0.1]: ../../compare/v1.0.0...v1.0.1
[1.0.0]: ../../releases/tag/v1.0.0
