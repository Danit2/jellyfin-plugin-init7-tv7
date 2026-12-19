# Init7 TV7 für Jellyfin

<p align="center"><img src="images/logo.png" alt="Init7 TV7 für Jellyfin" width="480"></p>

Mit diesem Plugin empfängt Jellyfin die Sender von Init7 TV7 direkt per Multicast. Es braucht weder udpxy noch eine M3U-Liste oder eine XMLTV-Datei: Sender, Programmführer und Aufnahmen kommen aus einem Plugin.

Das Projekt ist inoffiziell und hat nichts mit Init7 zu tun. Es funktioniert nur an einem Init7-Anschluss mit TV7.

## Funktionen

- Alle Sender der Init7-Multicast-Liste mit Logos, Nummern und Sprachgruppen
- SRF 1, SRF zwei, SRF info, RTS 1, RTS 2, RSI LA 1 und RSI LA 2 in Full HD (HEVC, 1080p50)
- Programmführer direkt von Init7, auf Wunsch mit Bildern aus einer XMLTV-Quelle
- Schneller Senderwechsel: Der Stream beginnt am nächsten Keyframe, und der zuletzt gesehene Sender bleibt eine Weile verbunden
- Tonspuren mit verständlichen Namen, Audiodeskription und klare Sprache stehen am Ende der Liste
- Aufnahmen über den DVR von Jellyfin, auch als Serie
- Kurze Aussetzer im Netz werden überbrückt, ohne dass die Wiedergabe hängen bleibt
- Statusseite mit Empfang, Bitrate und Fehlerzählern pro Sender

## Voraussetzungen

- Jellyfin 12
- Init7-Anschluss mit TV7 und funktionierendem IGMP im Heimnetz
- Jellyfin muss Multicast empfangen können. In Docker oder als TrueNAS-App heisst das: Host-Netzwerk.
- Der Server erreicht `api.tv.init7.net` über den Init7-Anschluss, nicht über ein VPN.

## Installation

1. In Jellyfin unter **Dashboard → Plugins → Repositories** ein Repository hinzufügen:
   - Name: `Init7 TV7`
   - URL: `https://raw.githubusercontent.com/Danit2/jellyfin-plugin-init7-tv7/main/manifest.json`
2. Im **Katalog** das Plugin **Init7 TV7** installieren.
3. Jellyfin neu starten.

Ohne Repository geht es auch von Hand: Die Zip-Datei aus den [Releases](../../releases) in einen eigenen Ordner im Plugin-Verzeichnis von Jellyfin entpacken (z. B. `/config/plugins/Init7 TV7/`) und Jellyfin neu starten.

## Einrichtung

Nach dem Neustart legt das Plugin unter **Dashboard → Live TV** den Tuner und die Programmquelle „Init7 TV7“ selbst an und lädt den Programmführer. Das dauert beim ersten Mal ein bis zwei Minuten.

Wer Init7 bisher über einen M3U-Tuner (udpxy oder HLS) mit XMLTV eingebunden hat, entfernt diese beiden Einträge. Sonst erscheint jeder Sender doppelt.

Auf der Einstellungsseite des Plugins zeigt der **Status**, ob die Init7-API erreichbar ist und wie viele Sender und Sendungen geladen sind.

## Einstellungen

Die Standardwerte passen in den meisten Fällen. Die wichtigsten Einstellungen:

| Einstellung | Standard | Beschreibung |
|---|---|---|
| Full HD der SRG-Sender | ersetzt 720p | Full HD statt 720p, als zusätzlicher Sender oder gar nicht |
| Reihenfolge der Sprachgruppen | `de,fr,it,en` | bestimmt die Sendernummern |
| Ausgeblendete Gruppen | leer | z. B. `world` |
| Letzten Sender halten | 30 s | so lange bleibt ein Sender nach dem Wegschalten verbunden |
| Audiodeskription und klare Sprache nach hinten stellen | an | die normale Tonspur bleibt Standard |
| Tage im Voraus | 4 | Umfang des Programmführers |
| Jede Sendung als Serie aufnehmbar | an | auch Sendungen ohne Folgennummer, etwa die Tagesschau |
| Bilder aus einer XMLTV-Quelle | leer | siehe [Bilder im Programmführer](#bilder-im-programmführer) |
| Nach einem Update automatisch neu starten | an | siehe [Updates](#updates) |

Unter **Empfang** und **Wiedergabe** lassen sich Puffer, Netzwerkschnittstelle und Wartezeiten anpassen. Das ist nur bei Problemen nötig.

### Bilder im Programmführer

Init7 liefert zu den Sendungen keine Bilder. Unter **Bilder aus einer XMLTV-Quelle** kann eine XMLTV-Datei mit denselben Sendern angegeben werden, als Adresse oder als Pfad, auch gzip-komprimiert. Das Plugin übernimmt daraus nur die Bilder und ordnet sie über Sender, Startzeit und Titel zu. Die Datei wird alle 12 Stunden neu geladen. Eine Quelle bringt das Plugin nicht mit.

### Updates

Eine neue Version wird erst nach einem Neustart von Jellyfin aktiv. Nach einem Update erscheint deshalb ein Hinweis, und auf der Einstellungsseite gibt es einen Knopf zum Neustarten. Mit **Nach einem Update automatisch neu starten** startet Jellyfin von selbst neu, sobald niemand schaut, keine Aufnahme läuft oder in den nächsten zehn Minuten beginnt und keine geplante Aufgabe läuft.

## Verzögerung zum Live-Signal

Wie weit das Bild hinter dem Multicast liegt, hängt vom Gerät ab:

- Geräte, die den Stream direkt abspielen: etwa 2 Sekunden
- Browser und andere Geräte mit HLS: etwa 5 Sekunden, weil Jellyfin den Stream in Stücke von 3 Sekunden teilt
- Apple-Geräte: deutlich mehr, Jellyfin verwendet dort Stücke von 6 Sekunden

Die Länge der Stücke legt Jellyfin fest, nicht das Plugin.

## Tipps für den Server

- Hardware-Transkodierung einschalten und die Hardware-Dekodierung für H.264, HEVC und MPEG-2 aktivieren. Für Sender mit Zeilensprung (1080i, 576i) als Deinterlacing BWDIF mit doppelter Bildrate wählen.
- Den maximalen Empfangspuffer des Hosts erhöhen, z. B. mit dem Sysctl `net.core.rmem_max = 16777216`. Unter TrueNAS geht das unter **System → Advanced Settings → Sysctl**. Ob der Wert ankommt, zeigt die Spalte „Puffer“ auf der Statusseite.
- Unterwegs reichen mit HEVC etwa 8 Mbit/s für 1080p.

## Fehlersuche

Die Log-Einträge des Plugins beginnen mit `Init7 TV7:`.

- **„no multicast data arrived“**: Es kommt kein Multicast an. Läuft Jellyfin im Host-Netzwerk, und funktioniert IGMP im Netz? Hat der Server mehrere Netzwerke, die richtige Schnittstelle in den Einstellungen eintragen.
- **Init7-Freigabe rot**: Der Server geht nicht über den Init7-Anschluss ins Internet, z. B. wegen eines VPN.
- **Verluste auf der Statusseite**: Pakete kommen beschädigt an. Empfangspuffer prüfen, Kabel statt WLAN verwenden, IGMP-Snooping im Switch prüfen.
- **„no data from … joined the group again“**: Während des Schauens blieben die Daten aus. Passiert das regelmässig kurz nachdem ein anderer Sender beendet wurde, im Switch „Fast Leave“ ausschalten oder einen IGMP-Querier aktivieren. Zum Testen hilft auch, auf dem Server IGMPv2 zu erzwingen (`net.ipv4.conf.all.force_igmp_version = 2`).
- **Sprünge auf der Statusseite**: ffmpeg hat zu langsam gelesen und wurde nach vorne gesetzt. Hardware-Transkodierung prüfen oder den Puffer pro Sender vergrössern.
- **Falsche Tonspur oder falsches Bildformat**: **Stream-Informationen löschen** drücken.
- **Leerer Programmführer**: Im Log nach `guide updated` suchen und auf der Einstellungsseite **Sender und Programm neu laden** drücken.

## Selbst bauen

Dafür braucht es das .NET 10 SDK und Python 3.

```bash
dotnet build
dotnet test
python3 scripts/package.py --version 1.2.3   # erstellt dist/init7-tv7_1.2.3.0.zip
```

Für ein neues Release die Version in `Directory.Build.props` und `build.yaml` erhöhen und in `CHANGELOG.md` einen Abschnitt dazu schreiben. Sobald das auf `main` liegt, prüft der Workflow `Release`, ob alles zusammenpasst, baut das Plugin, erstellt das GitHub-Release und trägt es in `manifest.json` ein.

## Lizenz

GPL-3.0, siehe [LICENSE](LICENSE). Init7 und TV7 sind Marken der Init7 (Schweiz) AG.
