# Neu in 0.4.0

## .NET 10

Das Programm wechselt von .NET 8 zu **.NET 10**, das bis November 2028 Korrekturen erhält: .NET 8 bekommt seit dem 10. November 2026 keine mehr. Die Pakete für Windows 7, 8 und 8.1 bleiben bei .NET 6 und funktionieren wie bisher.

## Signierte Updates

Jede Version enthält die Datei **SHA256SUMS** mit den Prüfsummen aller Pakete, signiert mit dem privaten Schlüssel des Autors (**SHA256SUMS.sig**). Ab 0.4.0 installiert das automatische Update ein Paket nur, wenn die Signatur gültig ist und die Prüfsumme in der Liste steht. Würde jemand eine Datei auf GitHub austauschen oder wäre eine Version nicht signiert, installiert das Programm sie nicht von selbst: Man kann sie immer von Hand von der Versionsseite herunterladen.

Zur Prüfung eines heruntergeladenen Pakets von Hand dient der öffentliche Schlüssel `packaging/firma-aggiornamenti.pub.pem` im Repository:

```
openssl dgst -sha256 -verify firma-aggiornamenti.pub.pem -signature SHA256SUMS.sig SHA256SUMS
sha256sum -c SHA256SUMS --ignore-missing
```

## Neue Installationswege

- **Flatpak** für Linux x86_64 und ARM64 (`…-linux-x86_64.flatpak`, `…-linux-aarch64.flatpak`): per Doppelklick öffnen oder mit `flatpak install --user ./IP-TRX-CTRL-…flatpak`. Enthalten sind auch rigctld (Hamlib) und die Werkzeuge für die virtuellen Audiokabel. Aktualisiert wird durch Herunterladen der neuen Datei.
- **Homebrew** auf dem Mac (Apple Silicon und Intel):
  ```
  brew tap ic8tem/tap
  brew trust --cask ic8tem/tap/ip-trx-ctrl
  brew install --cask ic8tem/tap/ip-trx-ctrl
  ```
- **winget** unter Windows (x64, x86, ARM64): `winget install ic8tem.IP-TRX-CTRL`, sobald Microsoft das Paket freigibt. Spätere Versionen werden winget automatisch vorgeschlagen.

## Weniger Speicher für das Audio

Die Opus-Kodierung nutzt Concentus 2.2: etwa ein Sechstel weniger temporärer Speicher pro 40-ms-Block.

Kompatibel mit allen 0.3.x.


---

[Inhalt](Deutsch) · Andere Sprachen: [Italiano](IT-Funzioni-nuove-della-0.4.0) · [English](EN-New-in-0.4.0) · [Español](ES-Novedades-de-la-0.4.0) · [Français](FR-Nouveautés-de-la-0.4.0)
