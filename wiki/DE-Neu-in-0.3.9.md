# Neu in 0.3.9

## CW-Dekodierung mit dem neuronalen Netz DeepCW

Im Reiter **CW** wählt das Menü **Dekodierung** zwischen **DeepCW (neuronales Netz)**, voreingestellt, und **Klassisch**, dem Decoder der früheren Versionen.

DeepCW ist das „schmale“ Modell von [deepcw-engine](https://github.com/e04/deepcw-engine) von e04 (MIT-Lizenz), ohne externe Bibliotheken in C# neu geschrieben: Es läuft gleich unter Windows (auch 7), Mac, Linux und Raspberry Pi. Das Netz hört drei 12,5-Hz-Zeilen um das Signal und liest CW auch unter dem Rauschen: In den Tests dekodiert es CW mit 28 WPM bei einem Signal-Rausch-Verhältnis von −8 dB in 2500 Hz fehlerfrei.

- Der Text erscheint mit 2–3 Sekunden Verzögerung, sobald das Netz sicher ist: Jede Sekunde hört es die letzten Sekunden erneut und fügt die Fenster zusammen.
- Die **automatische Feinabstimmung** hält das Netz auf dem Signal. Die **Breite** (50–200 Hz) wird zum Suchbereich: ±25–100 Hz um den Pitch oder den angeklickten Punkt.
- Das gilt auch für die zusätzlichen Dekodierfenster (Klick außerhalb des Pitch-Bereichs).
- Jeder Kanal braucht 1–2 % eines Kerns. Der klassische Decoder schätzt weiterhin die Geschwindigkeit in WPM.
- Mit **Klassisch** gelten Schwelle und RX-Geschwindigkeit wie bisher.

## CW-Wasserfall im SkyRoof-Stil

Der Wasserfall folgt der Methode von [SkyRoof](https://github.com/VE3NEA/SkyRoof) von Alex Shovkoplyas VE3NEA (AGPL 3.0, dieselbe Lizenz wie IP-TRX-CTRL):

- **Blackman**-Fenster: starke Signale haben keine „Flügel“ mehr;
- jede Zeile wird auf **ihr eigenes Rauschen** (den Median) bezogen: Der Hintergrund bleibt gleichmäßig, auch wenn die AGC des Funkgeräts steigt und fällt;
- **Intensität** (Helligkeit) und **Kontrast** getrennt;
- **Farben**: die sechs Paletten von SkyRoof und die blaue der früheren Versionen; die Wahl gilt auch für den Panadapter;
- ist der Wasserfall niedriger als die 256 Spektrumzeilen, nimmt jedes Pixel das **Maximum** der Zeilen, die es abdeckt: schwache, schmale Signale verschwinden nicht.

## Weniger RAM und weniger CPU

- Die ausführbare Datei ist intern nicht mehr komprimiert: Das Programm braucht 26–40 MB weniger RAM. Die Download-Dateien sind schon komprimiert und werden nicht größer.
- **Routersuche (UPnP)**: Während der Suche konnte die Bibliothek Open.NAT bis zu drei Kerne 30 Sekunden lang alle anderthalb Minuten belegen (auch in 0.3.6–0.3.8). Jetzt fragt das Programm zuerst, ob der Router antwortet (SSDP und NAT-PMP), und nutzt Open.NAT erst danach. Server ohne Fenster: 0,2–1 % eines Kerns.
- Linux: keine Leerlaufschleife mehr, wenn die USB-Soundkarte abgezogen wird.

Kompatibel mit allen 0.3.x.


---

[Inhalt](Deutsch) · Andere Sprachen: [Italiano](IT-Funzioni-nuove-della-0.3.9) · [English](EN-New-in-0.3.9) · [Español](ES-Novedades-de-la-0.3.9) · [Français](FR-Nouveautés-de-la-0.3.9)
