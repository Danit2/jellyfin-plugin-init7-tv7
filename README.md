# Init7 TV7 für Jellyfin

<p align="center"><img src="images/logo.png" alt="Init7 TV7 für Jellyfin" width="480"></p>

Ein Jellyfin-Plugin, das **Init7 TV7 direkt per Multicast** in Live TV bringt: ohne udpxy, ohne M3U-Umweg und ohne XMLTV. Ziel ist ein Bild so nah am Live-Signal wie möglich, das trotzdem schnell startet und ohne Stocker und Tonversatz läuft. Aufnahmen funktionieren über den eingebauten DVR von Jellyfin.

> Inoffizielles Projekt, nicht von Init7. Es funktioniert nur an einem Init7-Anschluss (Fiber7 / Crossover7 mit Multicast).

## Funktionen

- **Eigener Tuner „Init7 TV7“**: alle Sender der Multicast-Liste (auch die rund 140 ohne HLS), mit Logos, Nummern und Sprachgruppen.
- **Full HD (HEVC 1080p50)** für SRF 1, SRF zwei, SRF info, RTS 1, RTS 2, RSI LA 1 und RSI LA 2: ersetzt die 720p-Version, kommt als eigener Sender dazu oder ist aus.
- **Direkter Multicast-Empfang** mit eigenem Empfangs-Thread, grossem Socket-Puffer und Ringpuffer im Arbeitsspeicher. Der Empfang wartet nie auf Jellyfin. Darum gehen keine Pakete verloren, wenn ffmpeg kurz langsamer liest.
- **Sauberer Start am Keyframe**: Jeder Zuschauer, jede Aufnahme und jede Direktwiedergabe beginnt mit PAT, PMT und einem Keyframe. Dadurch gibt es keine Bildfehler und keinen Tonversatz am Anfang, und der Stream startet schneller.
- **Bereinigter Stream**: Null-Pakete, SCTE-35, HbbTV und andere Datenströme fallen weg. Das Plugin schreibt eine eigene PMT mit fester Reihenfolge, damit ffmpeg nicht auf unbekannte Streams wartet.
- **Letzten Sender halten**: Nach dem Wegschalten bleibt der Sender eine Weile verbunden. Zurückschalten startet dann sofort, auch wenn Init7 eine erneute Anmeldung sonst bis zu 12 Sekunden verzögert.
- **Tonspuren mit klaren Namen**: Audiodeskription und klare Sprache werden aus den DVB-Deskriptoren erkannt, benannt und ans Ende gestellt. Die normale Spur ist Standard. Alle Tonspuren sind in Jellyfin wählbar.
- **Schnelle Stream-Infos**: Statt Jellyfins Live-Probe, die erst 3 Sekunden wartet und nur eine Tonspur behält, liest das Plugin eine kurze, saubere Probe. Das Ergebnis wird pro Sender gespeichert, spätere Starts brauchen gar keine Probe mehr. Ändert ein Sender Bildformat oder Tonspuren, wird automatisch neu gelesen.
- **Echte Bitrate** statt pauschal 20 Mbit/s. Damit entscheidet Jellyfin richtig zwischen Direktwiedergabe und Transkodieren.
- **Programmführer direkt aus der Init7-API**, ohne XMLTV: Titel, Episodentitel, Beschreibung, Staffel und Folge, Kategorien, Altersfreigabe, Regie und Besetzung. Bilder auf Wunsch aus einer zusätzlichen XMLTV-Quelle.
- **Jede Sendung als Serie aufnehmbar**, auch Tagesschau oder 10vor10, obwohl Init7 dort keine Folgennummern liefert.
- **Aufnahmen** als unveränderte `.ts`-Datei über den DVR von Jellyfin, inklusive Serienaufnahmen, Vor- und Nachlauf.
- **Statusseite** in den Plugin-Einstellungen: Init7-Freigabe, Sender, Programmführer und pro aktivem Sender Bitrate, Format, Paketverluste, Startzeit und wirksamer Socket-Puffer.
- **Updates ohne Rätselraten**: Nach einem Update meldet das Plugin, dass Jellyfin neu starten muss, und startet es auf Wunsch selbst neu, sobald nichts läuft (siehe [Updates und Neustart](#updates-und-neustart)).

## Voraussetzungen

- Jellyfin **12.x**
- Init7-Anschluss mit Multicast und funktionierendem IGMP im Heimnetz
- Jellyfin im **Host-Netzwerk** (Docker, TrueNAS-App) oder direkt installiert, sonst kommt kein Multicast an
- Der Jellyfin-Server muss die Init7-API über die Init7-Leitung erreichen (`api.tv.init7.net`)

## Installation

### Über das Plugin-Repository (empfohlen, mit Updates)

1. In Jellyfin: **Dashboard → Plugins → Repositories → +**
2. Name: `Init7 TV7`, URL:
   ```
   https://raw.githubusercontent.com/Danit2/jellyfin-plugin-init7-tv7/main/manifest.json
   ```
3. Unter **Katalog** das Plugin **Init7 TV7** installieren und Jellyfin neu starten.

Die `manifest.json` füllt der Release-Workflow selbst, siehe [Entwicklung](#entwicklung).

### Manuell

1. Die Zip-Datei aus den [Releases](../../releases) herunterladen.
2. In den Plugin-Ordner von Jellyfin entpacken, z. B. `/config/plugins/Init7 TV7_1.0.2.0/`.
3. Jellyfin neu starten.

## Einrichtung

Nach dem Neustart legt das Plugin unter **Dashboard → Live TV** selbst den Tuner **Init7 TV7** und die Programmquelle **Init7 TV7** an. Danach aktualisiert es den Programmführer. Das dauert beim ersten Mal ein bis zwei Minuten.

Danach:

1. Einen bisherigen **M3U-Tuner** mit Init7-Sendern (udpxy oder HLS) und die dazugehörige **XMLTV-Quelle** entfernen, sonst gibt es jeden Sender doppelt.
2. In den Plugin-Einstellungen mit **Status aktualisieren** prüfen, ob die Init7-Freigabe grün ist.
3. Falls nötig mit **Live TV einrichten** die Einträge erneut anlegen.

## Updates und Neustart

Jellyfin lädt Plugins nur beim Start. Ein installiertes Update liegt deshalb bereit, aktiv wird es aber erst nach einem **Neustart von Jellyfin**. Bis dahin läuft die alte Version weiter. Jellyfin selbst zeigt das nach einem Update nirgends an.

Das Plugin übernimmt das ab Version 1.0.2:

- Sobald ein Update installiert ist, erscheint bei angemeldeten Administratoren ein kurzer Hinweis, und im Log steht eine Warnung (`version … has been installed`).
- Oben in den Plugin-Einstellungen steht ein Hinweis mit der installierten und der laufenden Version und dem Knopf **Jellyfin jetzt neu starten**. Unter **Status** zeigt „Plugin-Version“, welche Version gerade läuft.
- Mit **Nach einem Plugin-Update automatisch neu starten** (Standard: an) startet Jellyfin von selbst neu, sobald drei Minuten lang nichts abgespielt oder aufgenommen wird, keine Aufnahme in den nächsten 10 Minuten ansteht und keine geplante Aufgabe läuft. Das passt gut zur automatischen Plugin-Aktualisierung von Jellyfin, die meist nachts läuft. Lädt Jellyfin die neue Version nach dem Neustart nicht, versucht das Plugin es für diese Version kein zweites Mal.

Das Update von 1.0.1 auf 1.0.2 braucht noch einen Neustart von Hand, weil 1.0.1 diese Erkennung noch nicht hat.

### Empfohlene Einstellungen (Beispiel TrueNAS mit NVIDIA-GPU)

- **Dashboard → Wiedergabe → Transkodierung**: Hardwarebeschleunigung NVENC, Hardware-Dekodierung für H.264, HEVC und MPEG-2 einschalten, HEVC-Kodierung erlauben. Als Deinterlacing-Methode BWDIF wählen und die Bildrate beim Deinterlacing verdoppeln. Dann bleiben 50-Hz-Sendungen flüssig.
- **Socket-Puffer des Hosts vergrössern**: Unter TrueNAS → System → Advanced Settings → Sysctl → Add den Eintrag `net.core.rmem_max` mit dem Wert `16777216` anlegen (aktiviert), danach die Jellyfin-App neu starten. Ob er wirkt, zeigt die Spalte „Puffer“ auf der Statusseite.
- **Unterwegs**: Im Jellyfin-Client die Qualität fest auf etwa 8 Mbit/s stellen. Mit HEVC reicht das für 1080p50.

## Einstellungen

| Bereich | Einstellung | Standard | Wozu |
|---|---|---|---|
| Sender | Full HD der SRG-Sender | Ersetzt 720p | Ersetzen, als zusätzlicher Sender oder aus |
| Sender | Reihenfolge der Sprachgruppen | `de,fr,it,en` | Bestimmt die Sendernummern |
| Sender | Ausgeblendete Gruppen | leer | z. B. `world` |
| Empfang | Letzten Sender halten | 30 s | Zurückschalten ohne Wartezeit |
| Empfang | Höchstens gehaltene Sender | 1 | Jeder gehaltene Sender belegt Bandbreite |
| Empfang | Puffer pro Sender | 64 MB | Rund 20 s Full HD im Arbeitsspeicher |
| Empfang | Empfangspuffer des Netzwerks | 8 MB | Begrenzt durch `net.core.rmem_max` |
| Empfang | Neu verbinden nach | 2 s ohne Daten | Erneute IGMP-Anmeldung bei einem Ausfall, weitere Versuche frühestens nach 15 s |
| Empfang | Empfangslücken überbrücken | an | Nach einem Ausfall weiter am nächsten Keyframe, Zeitstempel fortlaufend |
| Empfang | Start am Keyframe | an | Sauberer Start ohne Bildfehler |
| Ton | Audiodeskription und klare Sprache nach hinten | an | Normale Spur bleibt Standard |
| Ton | Dolby Digital 5.1 vor Stereo | aus | |
| Ton | Audiodeskription entfernen | aus | |
| Ton | Untertitel und Videotext in Aufnahmen behalten | aus | Beim Live-Schauen kann Jellyfin sie nicht anzeigen, dort werden sie nie angeboten |
| Wiedergabe | Direktwiedergabe | an | Geräte, die MPEG-TS können, bekommen den Stream unverändert |
| Wiedergabe | Direct Stream (Remux) | aus | Aus: Jellyfin nutzt HLS und kopiert trotzdem, wenn möglich |
| Wiedergabe | fMP4-HLS | an | Nötig für HEVC an Geräte |
| Wiedergabe | ffmpeg-Analysedauer | 1000 ms | Kürzer heisst schnellerer Start |
| Wiedergabe | Probe-Dauer | 1.5 s | Nur beim ersten Start eines Senders |
| Wiedergabe | Stream-Infos wiederverwenden | 720 h | Bei jedem Start wird geprüft, ob Bildformat und Tonspuren noch stimmen, sonst wird neu gelesen |
| Programm | Tage im Voraus | 4 | |
| Programm | Jede Sendung als Serie aufnehmbar | an | |
| Programm | Regie, Besetzung, Land in der Beschreibung | an | |
| Programm | Bilder zu den Sendungen | an | Ein- und ausschalten der Bilder |
| Programm | Bilder aus einer XMLTV-Quelle | leer | Adresse oder voller Pfad einer XMLTV-Datei (auch `.gz`), siehe [Bilder im Programmführer](#bilder-im-programmführer) |
| Einrichtung | Nach einem Plugin-Update automatisch neu starten | an | Nur wenn nichts läuft, siehe [Updates und Neustart](#updates-und-neustart) |

## Bilder im Programmführer

Die Init7-API liefert zu den Sendungen keine Bilder. Wer Bilder möchte, trägt unter **Bilder aus einer XMLTV-Quelle** eine XMLTV-Datei mit den gleichen Sendern ein, als Adresse (`https://…/epg.xml.gz`) oder als vollen Pfad im Container. Das Plugin übernimmt daraus nur die Bilder, alles andere bleibt aus der Init7-API.

- Die Sender werden über den Init7-Namen (z. B. `srf1`), die Logo-Datei oder den Sendernamen zugeordnet.
- Eine Sendung bekommt ein Bild, wenn in der Datei auf dem gleichen Sender eine Sendung mit gleichem Titel höchstens 10 Minuten daneben beginnt, oder ohne gleichen Titel höchstens 2 Minuten daneben.
- Die Datei wird alle 12 Stunden neu geladen. Nach dem Speichern einer neuen Quelle aktualisiert das Plugin den Programmführer gleich selbst.
- Unter **Status** steht „Bilder“ mit der Zahl der Sendungen und Sender oder mit der Fehlermeldung.

Jellyfin lädt die Bilder der Sendungen der nächsten zwei Tage in seinen Cache. Das braucht etwas Speicherplatz und Bandbreite.

## So funktioniert es

```
Init7 Multicast ──► Empfangs-Thread ──► TS-Aufbereitung ──► Ringpuffer ──┬─► Wiedergabe (ffmpeg / HLS)
 (233.50.230.x)     (eigener Socket)    · Null/Daten weg                  ├─► Direktwiedergabe
                                         · eigene PAT/PMT                  └─► Aufnahme (.ts)
                                         · CC-Prüfung                      (jeder Leser startet
                                         · Keyframe-Marken                  am neuesten Keyframe)
Init7-API ──► Senderliste (M3U + API + Full HD) ──► Tuner „Init7 TV7“
          └─► Programmführer (JSON)             ──► Programmquelle „Init7 TV7“
```

Pro Multicast-Gruppe gibt es genau einen Empfänger, egal wie viele Geräte zuschauen oder aufnehmen. Der Empfänger liefert an Jellyfin über `/LiveTv/LiveStreamFiles/…`, so wie Jellyfins eigener HDHomeRun-Tuner. Darum funktionieren Stream-Sharing und Aufnahmen ohne Umwege.

## Wie nah am Live-Signal?

- **Direktwiedergabe** (Geräte, die MPEG-TS abspielen, z. B. ein LG-TV mit Jellyfin): etwa 2 Sekunden hinter dem Multicast, das ist der Puffer des Players.
- **HLS im Browser** (auch wenn nur der Ton umgewandelt wird): Jellyfin schneidet 3-Sekunden-Stücke, der Player startet, sobald das erste fertig ist. Zusammen etwa 5 Sekunden.
- **Apple-Geräte** (Jellyfin iOS, Safari): Jellyfin nimmt 6-Sekunden-Stücke und wartet auf zwei davon, der Apple-Player hält zusätzlich Abstand zum Live-Rand. Das sind 15 Sekunden und mehr, unterwegs kommt der Puffer fürs Mobilnetz dazu.

Die Stücklänge legt Jellyfin fest. Das Plugin verkürzt den Teil davor: kein udpxy, Start am Keyframe, keine 3-Sekunden-Probe und ein gehaltener letzter Sender.

## Fehlersuche

- **„no multicast data arrived“** im Log: IGMP im Netz prüfen. Läuft Jellyfin im Host-Netzwerk? Hängt der Server an mehreren Netzen? Dann in den Einstellungen die Netzwerkschnittstelle eintragen.
- **Init7-Freigabe rot**: Der Server erreicht die Init7-API nicht über die Init7-Leitung, z. B. wegen eines VPN oder einer anderen Route.
- **Verluste > 0** auf der Statusseite: Pakete kommen schon beschädigt oder unvollständig an. Prüfe den Socket-Puffer (`net.core.rmem_max`), WLAN statt Kabel oder Switches ohne IGMP-Snooping.
- **„no data from … joined the group again“** und **Lücken > 0**: Die Multicast-Daten blieben mitten im Schauen aus. Das Plugin überbrückt die Lücke, ein kurzes Stocken bleibt. Kommt es oft vor und jeweils rund 2 Sekunden nachdem ein anderer Sender verlassen wurde, verwirft wahrscheinlich ein Switch oder Router mit IGMP-Snooping zu viel. Dann im Switch „Fast Leave“/„Immediate Leave“ ausschalten, einen IGMP-Querier aktivieren oder testweise auf dem Server IGMPv2 erzwingen (`net.ipv4.conf.all.force_igmp_version` = `2` als Sysctl).
- **Sprünge > 0**: Ein Leser, meist ffmpeg, war länger als die Puffergrösse zu langsam und wurde zum neuesten Keyframe vorgesetzt. Die Hardware-Transkodierung prüfen oder den Puffer vergrössern.
- **Falsche Tonspur oder falsches Bildformat** nach einer Senderänderung: **Stream-Informationen löschen** drücken.
- **Programmführer leer**: Im Log nach `Init7 TV7: guide updated, … programmes` suchen. Steht dort eine Warnung zu `epg/`, kann der Server die Init7-API nicht richtig lesen. Danach auf der Einstellungsseite **Sender und Programm neu laden** drücken.
- **Wiedergabe bricht sofort ab** mit `has no subtitle cache` im Log: Das betraf Version 1.0.0, als Videotext als Untertitel angeboten wurde. Ab 1.0.1 werden beim Live-Schauen keine Untertitel mehr angeboten.
- **„Jellyfin closed …, but … player(s) still read it“** im Log: Jellyfin hat einen Sender geschlossen, den noch ein Gerät abspielt. Das passiert, wenn Jellyfin die Zuschauer zu niedrig zählt, etwa nachdem ein Handy unterwegs kurz die Verbindung verloren hat. Ab 1.0.3 läuft der Sender auf dem anderen Gerät weiter, bis es selbst stoppt.
- Log-Einträge des Plugins beginnen mit `Init7 TV7:`.

## Entwicklung

```bash
dotnet build
dotnet test
python3 scripts/package.py --version 1.0.2   # baut dist/init7-tv7_1.0.2.0.zip
```

**Release**: Den Eintrag in `CHANGELOG.md` ergänzen und einen Tag pushen:

```bash
git tag v1.0.2
git push origin v1.0.2
```

Der Workflow `Release` testet und baut dann das Plugin, hängt die Zip an das GitHub-Release und trägt die Version in `manifest.json` ein. Jellyfin findet sie darüber im Katalog. Ist der Hauptzweig geschützt, braucht der Workflow das Recht, `manifest.json` dorthin zu pushen.

**Logo**: `images/logo.png` (960×540) kommt als `logo.png` in die Zip und ist als `imageUrl` im Katalog eingetragen. Neu zeichnen lässt es sich mit `python3 images/draw_logo.py images/logo.png` (braucht `cairocffi` und die Schrift Inter).

## Lizenz

GPL-3.0, siehe [LICENSE](LICENSE). Init7 und TV7 sind Marken der Init7 (Schweiz) AG. Dieses Projekt steht in keiner Verbindung zu Init7.
