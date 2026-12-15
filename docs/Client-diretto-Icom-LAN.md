# Client diretto alla radio Icom in rete (dalla 0.5.0)

Con il **client diretto** un PC solo comanda una radio Icom che ha la presa di rete, **senza un PC server** e senza abbinamento: il programma si collega alla radio con il suo protocollo di rete, lo stesso di RS-BA1, wfview e Hamlib.

| Radio | Indirizzo CI-V | Modello Hamlib (CAT) | Modello Hamlib 5 «Network» | Scopio (livello massimo) | Note |
|---|---|---|---|---|---|
| IC-9700 | A2h | 3081 | 3096 | 160 | 144/430/1200 MHz |
| IC-7610 | 98h | 3078 | 3095 | 200 | |
| IC-7760 | B2h | 3092 | 3099 | 200 | la presa [LAN] porta l'audio (niente I/Q) |
| IC-7300MK2 | B6h | 3094 | 3100 | 160 | accetta solo l'audio a 48 kHz |
| IC-705 | A4h | 3085 | 3097 | 160 | anche via Wi-Fi |

«Automatico» riconosce la radio dall'indirizzo CI-V che annuncia al collegamento; se la radio è un'altra da quella scelta, vince quella riconosciuta (lo scrive `sessioni.log`).

## Sulla radio

1. **Set › Network**: Network Control **ON**, indirizzo IP fisso o assegnato dal router (annotalo).
2. **Network User1**: nome utente e password, **al massimo 16 caratteri** ciascuno (il protocollo non ne porta di più).
3. IC-705: rete Wi-Fi o LAN collegata (modo stazione).
4. La porta di controllo è la **50001** (UDP); la radio usa poi altre due porte per CI-V e audio (di solito 50002 e 50003).

## Nel programma

- Al primo avvio scegli **CLIENT DIRETTO** e compila radio, indirizzo, porta (50001), utente e password. Più tardi: **Impostazioni › Ruolo di questo PC › Client diretto**, poi il riquadro **Radio Icom in rete (collegamento diretto)**.
- Microfono e altoparlante sono quelli di questo PC (scheda **Audio** della finestra principale), come nel client normale.
- PTT e CW passano dal CAT; i comandi della radio, le bande, le memorie, il keyer, le macro CW, il decodificatore, i programmi digitali (rigctld locale e cavi audio virtuali), il pedale e il tasto CW funzionano come con un server.
- **Panadapter**: dallo scopio della radio, con i comandi CI-V 27 10 e 27 11 sul flusso di rete; non serve una seconda porta. Si spegne nelle Impostazioni.
- Non servono abbinamento, router, UPnP, broker MQTT né lo scambio dei ruoli: i relativi pulsanti spariscono.

## Da fuori casa

Il protocollo della radio non è cifrato. Da fuori casa usa una **VPN** verso la rete della radio (Tailscale, WireGuard, la VPN del router). Aprire sul router le porte UDP 50001-50003 verso la radio funziona, ma espone la radio a internet con la sola password della radio.

## Come funziona

Il client diretto avvia dentro di sé un **server interno**: lo stesso codice del server, che parla con la radio in rete, senza porte, router né broker. Client e server interno si scambiano i soliti messaggi su canali in memoria, che non escono dal programma. Le impostazioni del server interno vengono da quelle del client (protezione ROS, tempo massimo di trasmissione, memorie) e i cambi fatti dalla finestra principale restano nelle impostazioni del client.

Collegamento alla radio (tre flussi UDP):

```
controllo 50001: are you there → I am here → are you ready → login (utente e password codificati)
                 → token → capacità (nome, CI-V, frequenze ammesse) → richiesta dei flussi
                 → stato (porte di CI-V e audio)
CI-V:  FE FE … FD in pacchetti numerati; i doppioni si scartano; le righe dello scopio (27 00)
       vanno al panadapter, il resto a rigctld tramite un ponte TCP locale
audio: LPCM 16 bit mono a 48 kHz, trame da 20 ms (960 campioni = 1920 byte, inviati in pacchetti
       da 1364 + 556 byte); il programma ricampiona a 8 kHz con un filtro FIR a fase lineare
```

Scelte prese dalle fonti (vedi `THIRD-PARTY-NOTICES.txt`):

- **48 kHz** è la frequenza predefinita di RS-BA1, Hamlib e MSHV, l'unica provata con l'IC-7300MK2. Con LPCM 16 bit mono il programma non chiede mai i 24 kHz: fanno esattamente 48000 byte/s, combinazione che IC-7610 e IC-9700 accettano senza poi mandare audio (Hamlib, `rigs/icom/ICOM.md`).
- I pacchetti indirizzati a un'altra sessione si scartano: dopo un ricollegamento la radio può mandare ancora pacchetti della sessione precedente.
- Se la radio annuncia più apparati (un server RS-BA1 o uno splitter), si sceglie quello del modello impostato.

## Problemi

| Messaggio | Cosa fare |
|---|---|
| la radio non risponde | indirizzo e porta giusti? Network Control ON? Il firewall del PC lascia passare UDP? |
| nome utente o password della radio sbagliati | controlla Network User1 nel menu della radio |
| la radio è in uso da … | un altro programma (RS-BA1, wfview, un server) ha la radio: chiudilo |
| collegamento rifiutato dalla radio | la radio tiene ancora la sessione precedente per qualche decina di secondi: aspetta e riprova |
| radio Icom in rete non riconosciuta | scegli il modello nelle Impostazioni |

I dettagli sono in `sessioni.log` con i prefissi `ICOM LAN`, `DIRETTO` e `PANADAPTER`.
