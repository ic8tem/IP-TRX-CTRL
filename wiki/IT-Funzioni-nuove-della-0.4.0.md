# Funzioni nuove della 0.4.0

## .NET 10

Il programma passa da .NET 8 a **.NET 10**, che riceve correzioni fino a novembre 2028: .NET 8 non ne riceve più dal 10 novembre 2026. I pacchetti per Windows 7, 8 e 8.1 restano su .NET 6 e funzionano come prima.

## Aggiornamenti firmati

Ogni release porta il file **SHA256SUMS**, con l'impronta di tutti i pacchetti, firmato con la chiave privata dell'autore (**SHA256SUMS.sig**). Dalla 0.4.0 l'aggiornamento automatico installa un pacchetto solo se la firma è valida e l'impronta è nell'elenco. Se qualcuno sostituisse un file su GitHub, o se una release non fosse firmata, il programma non la installa da solo: si può sempre scaricare a mano dalla pagina delle versioni.

Chi vuole controllare a mano un pacchetto scaricato può usare la chiave pubblica `packaging/firma-aggiornamenti.pub.pem` del repository:

```
openssl dgst -sha256 -verify firma-aggiornamenti.pub.pem -signature SHA256SUMS.sig SHA256SUMS
sha256sum -c SHA256SUMS --ignore-missing
```

## Nuovi modi per installarlo

- **Flatpak** per Linux x86_64 e ARM64 (`…-linux-x86_64.flatpak`, `…-linux-aarch64.flatpak`): si apre con un doppio clic o con `flatpak install --user ./IP-TRX-CTRL-…flatpak`. Dentro ci sono anche rigctld (Hamlib) e gli strumenti per i cavi audio virtuali. Si aggiorna scaricando il file nuovo.
- **Homebrew** sui Mac (Apple Silicon e Intel):
  ```
  brew tap ic8tem/tap
  brew trust --cask ic8tem/tap/ip-trx-ctrl
  brew install --cask ic8tem/tap/ip-trx-ctrl
  ```
- **winget** su Windows (x64, x86, ARM64): `winget install ic8tem.IP-TRX-CTRL`, appena Microsoft approva il pacchetto. Le versioni successive vengono proposte a winget in automatico.

## Meno memoria per l'audio

La codifica Opus usa Concentus 2.2: circa un sesto di memoria temporanea in meno per ogni blocco da 40 ms.

Compatibile con tutte le 0.3.x.


---

[Indice](Italiano) · Altre lingue: [English](EN-New-in-0.4.0) · [Español](ES-Novedades-de-la-0.4.0) · [Français](FR-Nouveautés-de-la-0.4.0) · [Deutsch](DE-Neu-in-0.4.0)
