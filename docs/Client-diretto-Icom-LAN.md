# Client diretto alla radio in rete: Icom e Kenwood TS-890S (dalla 0.5.0)

Con il **client diretto** un PC solo comanda una radio che ha la presa di rete, **senza un PC server** e senza abbinamento: il programma si collega alla radio con il suo protocollo di rete. Per le Icom è quello di RS-BA1, wfview e Hamlib; per il Kenwood TS-890S è KNS, quello di ARCP-890 e open890.

| Radio | Indirizzo CI-V | Modello Hamlib (CAT) | Modello Hamlib 5 «Network» | Scopio (livello massimo) | Note |
|---|---|---|---|---|---|
| IC-9700 | A2h | 3081 | 3096 | 160 | 144/430/1200 MHz |
| IC-7610 | 98h | 3078 | 3095 | 200 | |
| IC-7760 | B2h | 3092 | 3099 | 200 | la presa [LAN] porta l'audio (niente I/Q) |
| IC-7300MK2 | B6h | 3094 | 3100 | 160 | accetta solo l'audio a 48 kHz |
| IC-705 | A4h | 3085 | 3097 | 160 | anche via Wi-Fi |
| IC-905 | ACh | 3090 | 3098 | — | panadapter non ancora (frequenze dello scopio a 6 byte) |
| Kenwood TS-890S | — | 2041 | — (Hamlib non fa l'accesso KNS) | — | KNS: CAT TCP 60000, audio UDP 60001; panadapter non ancora |

I numeri e le scale dello scopio vengono da Hamlib (`include/hamlib/riglist.h`, `rigs/icom/icom.c`, `data_level_max` nei file dei modelli, modelli «Network» 3095-3100 di Hamlib 5).

«Automatico» (dalla 0.6.0 non serve scegliere la radio) la riconosce in quest'ordine: dal nome con cui si presenta in rete, dall'identificativo che dà al comando CI-V 19 00 (l'indirizzo di fabbrica del modello, anche se nel menu è stato cambiato; 94h in rete è sempre un IC-7300MK2) e per ultimo dall'indirizzo CI-V annunciato. Prima di avviare rigctld il programma prova gli indirizzi possibili e usa quello che risponde. Se la radio è un'altra da quella scelta, vince quella riconosciuta (lo scrive `sessioni.log`).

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

## JTDX e gli altri programmi digitali: server TCI

Il client (diretto o normale) può fare da **server TCI**, come una radio SDR: **Impostazioni › Server TCI per JTDX** (acceso di serie quando si sceglie il client diretto), porta **40001**, solo su questo PC.

In JTDX: **Impostazioni › Radio › Rig: TCI Client**, indirizzo `127.0.0.1:40001`; nella scheda Audio JTDX prende l'audio dal TCI, senza cavi virtuali. Lo stesso per WSJT-X improved, MSHV e gli altri programmi con TCI.

Cosa passa:
- frequenza (VFO A e B), modo (DIGU = PKTUSB di Hamlib, DIGL = PKTLSB), split, PTT (`trx`), S-meter;
- audio ricevuto: dal client a 8 kHz, portato alla frequenza chiesta dal programma (48 kHz di serie), float32 o interi, mono o stereo;
- audio da trasmettere: il server manda `TX_CHRONO` ogni 40 ms mentre il PTT è acceso, il programma risponde con l'audio, che va alla radio al posto del microfono.

Cambi di frequenza e modo fatti dalla finestra principale o dalla radio arrivano al programma entro 100 ms. I programmi che usano Hamlib possono sempre usare il rigctld locale dei «Programmi digitali».

## Registro verboso per il debug

Dalla 0.5.0 il programma scrive anche **`debug.log`** (cartella dei dati: Impostazioni › Apri cartella dati), acceso di serie e spegnibile in **Impostazioni › Abbinamento e registri**. Contiene, con l'ora al millisecondo: i pacchetti di controllo Icom (accesso, token, capacità, richiesta dei flussi, in esadecimale), ogni comando CI-V nei due versi (non le righe dello scopio), i messaggi KNS del TS-890S (senza la password), i comandi TCI nei due versi, e ogni 10 secondi le statistiche di CI-V e audio (pacchetti, doppioni, in ritardo, di altre sessioni). Ci sono anche tutte le righe di `sessioni.log`. Due file da 10 MB a rotazione (`debug.log`, `debug.1.log`). Per segnalare un problema allega `debug.log`.

## Kenwood TS-890S (KNS)

1. Menu della radio: **KNS** acceso, un utente (amministratore o normale, nome e password fino a 32 caratteri), indirizzo IP della radio.
2. Ingresso audio di trasmissione: **LAN** (menu dell'audio di trasmissione per i modi in uso), altrimenti in trasmissione la radio prende il microfono.
3. Nel programma scegli **TS-890S**: la porta diventa 60000.

Come funziona: il programma apre il TCP 60000, manda `##CN;`, poi `##ID` con il tipo di utente e le lunghezze di nome e password (se la radio rifiuta riprova con l'altro tipo di utente); dopo `##ID1` accende il VoIP con `##VP1;` (PCM 16 bit a 16 kHz in RTP, 320 campioni ogni 20 ms) e manda `PS;` se per 5 secondi nessuno ha scritto (la radio chiude dopo 10 s di silenzio). Le risposte `##…` e quelle ai `PS;` del collegamento restano nel programma; tutto il resto va a rigctld (Hamlib TS-890S, 2041). L'audio arriva sulla porta UDP **60001** di questo PC (deve essere libera: chiudi ARCP-890) e parte dalla 60002, come fa ARCP-890, attenuato a 0,09 come misurato da open890rc.

## Da fuori casa

Il protocollo della radio non è cifrato. Da fuori casa usa una **VPN** verso la rete della radio (Tailscale, WireGuard, la VPN del router). Aprire sul router le porte verso la radio (Icom UDP 50001-50003, Kenwood TCP 60000 e UDP 60001) funziona, ma espone la radio a internet con la sola password della radio (KNS la manda in chiaro).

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
| radio Icom in rete non riconosciuta | nessun indirizzo ha risposto alla prova CI-V (vedi `debug.log`): controlla CI-V nel menu della radio, oppure scegli il modello nelle Impostazioni |

| la radio rifiuta il collegamento (TS-890S) | ARCP-890 o un altro programma KNS è collegato, oppure KNS è spento |
| porta UDP 60001 occupata (TS-890S) | chiudi ARCP-890: il CAT funziona, l'audio no |

I dettagli sono in `sessioni.log` con i prefissi `ICOM LAN`, `KENWOOD KNS`, `DIRETTO` e `PANADAPTER`.
