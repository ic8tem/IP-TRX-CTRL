# Funzioni nuove della 0.3.9

## Decodifica CW con la rete neurale DeepCW

Nella scheda **CW** il menu **Decodifica** sceglie tra **DeepCW (rete neurale)**, di serie, e **Classico**, il decodificatore delle versioni precedenti.

DeepCW è il modello «stretto» di [deepcw-engine](https://github.com/e04/deepcw-engine) di e04 (licenza MIT), riscritto in C# senza librerie esterne: funziona uguale su Windows (anche 7), Mac, Linux e Raspberry Pi. La rete ascolta tre righe da 12,5 Hz centrate sul segnale e legge il CW anche sotto il rumore: nelle prove decodifica senza errori un CW a 28 WPM con un rapporto segnale/rumore di −8 dB su 2500 Hz.

- Il testo esce con 2–3 secondi di ritardo, quando la rete è sicura: ogni secondo riascolta gli ultimi secondi e unisce le finestre.
- La **sintonia fine automatica** tiene la rete centrata sul segnale. La **Larghezza** (50–200 Hz) diventa il campo in cui cerca: ±25–100 Hz attorno al pitch o al punto cliccato.
- Vale anche per le finestre di decodifica in più (clic fuori dalla fascia del pitch).
- Ogni canale usa 1–2 % di un core. Il decodificatore classico continua a stimare la velocità in WPM.
- Con **Classico** tornano soglia e velocità RX come prima.

## Cascata CW in stile SkyRoof

La cascata riprende il metodo di [SkyRoof](https://github.com/VE3NEA/SkyRoof) di Alex Shovkoplyas VE3NEA (AGPL 3.0, la stessa licenza di IP-TRX-CTRL):

- finestra di **Blackman**: i segnali forti non hanno più le «ali» ai lati;
- ogni riga è riferita al **suo rumore** (la mediana): il fondo resta uniforme anche quando l'AGC della radio sale e scende;
- **Intensità** (luminosità) e **Contrasto** separati;
- **Colori**: le sei tavolozze di SkyRoof più quella azzurra delle versioni precedenti; la scelta vale anche per il panadapter;
- quando la cascata è più bassa delle 256 righe dello spettro, ogni pixel prende il **massimo** delle righe che copre: i segnali deboli e stretti non spariscono.

## Meno RAM e meno CPU

- L'eseguibile non è più compresso al suo interno: il programma usa 26–40 MB di RAM in meno. I file da scaricare sono già compressi e non diventano più grandi.
- **Ricerca del router (UPnP)**: prima la libreria Open.NAT, durante la ricerca, poteva occupare fino a tre core per 30 secondi ogni minuto e mezzo (anche nelle 0.3.6–0.3.8). Ora il programma chiede prima al router se risponde (SSDP e NAT-PMP) e usa Open.NAT solo dopo. Server senza finestra: 0,2–1 % di un core.
- Linux: niente giri a vuoto se la scheda audio USB si stacca.

Compatibile con tutte le 0.3.x.


---

[Indice](Italiano) · Altre lingue: [English](EN-New-in-0.3.9) · [Español](ES-Novedades-de-la-0.3.9) · [Français](FR-Nouveautés-de-la-0.3.9) · [Deutsch](DE-Neu-in-0.3.9)
