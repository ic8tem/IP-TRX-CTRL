# Piano della 0.6.0 (decisioni di IC8TEM, 17 dicembre 2026)

**23/12/2026: IC8TEM ha deciso di pubblicare subito la 0.6.0 con quanto pronto (37 lingue, CAT Kenwood per N1MM+, banda larga facoltativa, QSO in QLog, impostazioni protette). Il resto di questo piano passa alla versione successiva.**

Una sola uscita, la 0.6.0, con tutto quanto segue (confermato il 23 dicembre 2026, anche con FlexRadio, app Android e le 37 lingue).

## Già uscito nella 0.5.4
- Radio Icom in rete riconosciuta da sola: nome in rete, identificativo CI-V 19 00, indirizzo che risponde (IC-7300MK2: B6h poi 94h); passaggio a tempo (15 s) tra le combinazioni CAT.

## Da fare
- **Audio**: Opus 12 kbit/s con banda a 3,6 kHz **come valori predefiniti**, in ricezione e in trasmissione. Decisione del 23/12/2026: la regolazione del bitrate (8-32 kbit/s) nelle Impostazioni resta, per chi ha una linea buona.
- **Latenza**: buffer di riascolto adattivo, FEC di Opus, latenza e pacchetti persi nel debug.log.
- **Panadapter** compresso verso il client remoto.
- **4G/5G**: accanto alla radio sia il server su mini PC Windows sia una versione senza schermo per Raspberry Pi, configurata da **pagina web** sulla rete di casa. Il protocollo LAN Icom resta in locale.
- **CGNAT da tutte e due le parti**: solo CAT via MQTT. Cifratura: scambio della chiave ECDH P-521, SHA-512, AES-256-GCM con chiave nuova a ogni sessione, TLS verso il broker se c'è. Niente audio in quel caso.
- **CW**: decoder di CWKey (IZ0JNY, GPL-3) come lo ha fatto lui: classico con peso e rapporto punto-linea adattivi, DeepCW, skimmer dentro la banda passante; **funzione 599 opzionale**, a scelta.
- **Protezione ROS**: lettura veloce dal flusso CI-V (15 12, ogni 100 ms in trasmissione); soglia di emergenza (da 3,0 basta una lettura); dopo il blocco è permesso solo il TUNE a potenza ridotta.
- **Pagina web del Raspberry Pi**: con password; da fuori casa solo attraverso il client (vedi sotto).
- **Panadapter remoto automatico**: 10 righe al secondo su linea buona, scende a 5 o si spegne quando la linea peggiora.
- **CAT via MQTT**: sugli stessi broker pubblici già usati per trovarsi.
- **Kenwood TS-890S riconosciuto da solo**: se sulla porta Icom non risponde nessuno, si prova KNS sulla 60000.
- **Transverter** (richiesta del 29/11/2026, deciso il 23/12/2026: elenco con scelta automatica): nelle Impostazioni un elenco di transverter, ognuno con nome, banda reale (es. 144-146 MHz), oscillatore locale, FI della radio (es. 28-30 MHz), potenza massima in FI e correzione di frequenza in Hz. Quando si sintonizza su quella banda il transverter si attiva da solo: sul display la frequenza vera, alla radio la FI, potenza limitata. IP-TRX-CTRL copre 0-1296 MHz; oltre, con i transverter.
- **Keyer al client (OpenCWKeyerMK2 / WinKeyer) con scelta** nelle impostazioni: testo dal keyer → CW generato dalla radio (CI-V 17), oppure ripetizione del tasto come oggi (per il tasto verticale).
- **Testo del decoder CW e dello skimmer** in una finestra separata, come in FT991A-CTRL.
- **Collegamento perso in trasmissione**: il lato radio toglie il PTT da solo dopo 1 secondo.
- **Pagina web del Raspberry Pi**: si apre solo attraverso il collegamento cifrato di IP-TRX-CTRL, nessuna porta aperta su internet (sostituisce «apribile anche da internet»).
- **Manuale completo, pieno di descrizioni, in tutte le 37 lingue di IP-DESK-CTRL**: ogni funzione nuova e vecchia spiegata (anche quelle della 0.6.0), con le immagini.
- **Interfaccia tradotta nelle stesse 37 lingue, con il metodo di YA-NEC** (decisione del 23/12/2026, segnalazione #2 di KR4RLU; sostituisce «file JSON come IP-DESK-CTRL»): testi italiani come chiavi, file `lingue/<codice>.txt` (chiave TAB traduzione), scelta della lingua nelle Impostazioni, lingua del sistema al primo avvio; voce mancante in inglese. Tutte le 37 lingue subito; l'inglese lo controlla KR4RLU. Lavoro sul ramo `traduzione/inglese`.
- **Termini tecnici nelle traduzioni**: in **arabo, ebraico e urdu** i termini tecnici restano in inglese (split, SWR, keying, PTT, CAT, skimmer…), il resto del testo nella lingua. Nelle altre lingue tradotti.
- **Due client sulla stessa radio**: trasmette uno solo; l'altro viene avvisato.
- **Blocco per ROS alto**: si sblocca solo a mano dal client.
- **Accensione e spegnimento della radio da remoto** (CI-V 18): pulsante nel client, se nel menu della radio è attivo.
- **Versioni diverse tra client e lato radio**: appena collegato, il client chiede al lato radio di aggiornarsi (solo senza trasmissione in corso).
- **Secondo client**: ascolta soltanto (audio, panadapter, decoder), non comanda.
- **Due modalità CW nuove**: **CQ-pileup** (sei tu il DX che chiama: la funzione 599 non fa nulla) e **risposta in split** (stai chiamando un DX: la funzione 599 ti avvisa dove ascolta il DX, cioè dove andare).
- **Spegnimento automatico**: senza client collegati per 2 ore il lato radio spegne la radio (CI-V 18); si riaccende dal client.
- **Finestra CW con due righe**: una per il decoder classico (subito) e una per DeepCW (circa 2 s dopo).
- **Impostazioni protette** (scritto, da compilare): `settings.json` si salva prima su un file temporaneo scritto fino in fondo sul disco e poi si scambia; il vecchio diventa la copia di sicurezza `settings.json.bak`. Se all'avvio `settings.json` è rovinato si riprende la copia e il file rovinato si conserva a parte (`settings.rovinato-…json`), con una riga in sessioni.log.
- **Modalità CQ-pileup**: lo skimmer mette chi ti chiama in un elenco con frequenza e forza; un clic porta il VFO su quella stazione e prepara il nominativo per le macro.
- **Log**: spot dei nominativi decodificati e QSO verso N1MM+ e Log4OM via UDP, come WSJT-X.
- **Registrazione audio sul client**: pulsante REC, file WAV con ricezione e trasmissione insieme.
- **Accessi sbagliati al lato radio**: dopo 5 errori quell'indirizzo IP è rifiutato per 1 ora, con una riga nel registro.
- **Crediti a IZ0JNY per CWKey** ovunque: THIRD-PARTY-NOTICES (già scritto), intestazione dei file adattati, finestra «Informazioni», finestra CW, manuale in tutte le lingue e note della release 0.6.0.
- **DX cluster + skimmer sul panadapter**: spot del cluster telnet e nominativi letti dallo skimmer scritti sulle loro frequenze, con colori diversi; clic = VFO lì.
- **Funzioni da contest** nelle macro CW e nel voice keyer: numero progressivo {NR} che sale da solo, controllo dei doppioni nel log della gara, tasti F1-F8 ed Esc/Insert/+ come in N1MM.
- **App Android** come client, come IP-DESK-CTRL: audio, frequenza, PTT, panadapter ridotto.
- **Riduzione del rumore con rete neurale (RNNoise)** sull'audio del client; si spegne da sola in CW e nei modi digitali.
- **Reverse Beacon Network**: elenco degli spot RBN del proprio nominativo (chi ti riceve e con che rapporto segnale/rumore).
- **Banda larga facoltativa (richiesta di IC8TEM, 23/12/2026)** — FATTO nel codice (da compilare e provare):
  - se il collegamento è stabile il client riceve anche il flusso a banda larga (panadapter); altrimenti solo comandi e audio in cuffia;
  - Impostazioni › Finestra principale: «Banda larga: automatica (solo con collegamento stabile) / sempre / mai»;
  - automatico: sospesa con perdita > 3 %, jitter > 40 ms o latenza > 400 ms per 4 s; riattivata dopo 10 s di linea buona
    (perdita < 1 %, jitter < 20 ms, latenza < 250 ms), tempo che raddoppia a ogni sospensione fino a 2 minuti;
  - accanto al panadapter compare «banda larga sospesa: collegamento instabile».
- **CAT Kenwood emulato per N1MM+ (richiesta di S55OO)** — FATTO nel codice (da compilare e provare con N1MM+):
  - `Rig/KenwoodCatEmu.cs`: TS-2000 / TS-480 / TS-590SG su coppia com0com (Windows) o porta «virtuale» `kenwood-cat` (Linux/Mac);
  - comandi: ID AI PS IF FA FB MD FR FT TX RX KS KY SM PC (+ risposte neutre a RT XT NB NR PA RA GT FW SH SL); AI1/AI2 mandano IF ai cambiamenti;
  - TX/RX usano il PTT di IP-TRX-CTRL con tutti i suoi controlli; cambio di VFO rifiutato in trasmissione; alla chiusura il PTT viene sempre rilasciato;
  - Impostazioni › «CAT KENWOOD PER I PROGRAMMI DI LOG (CLIENT)»: attivazione, porta, radio.
  - Da fare dopo: RIT/XIT, ricezione su VFO B, filtri; testi nuovi da aggiungere a lingue/*.txt (ora escono in italiano).
- **QSO direttamente nel database SQLite di QLog (richiesta di IC8TEM, 23/12/2026)** — FATTO nel codice:
  - `Core/QLogDb.cs` con Microsoft.Data.Sqlite; Impostazioni › REGISTRO DEI QSO: attivazione e percorso di qlog.db (vuoto = quello di QLog);
  - schema dal sorgente di QLog: funzione REGEXP registrata per il trigger `insert_contacts_autovalue`, date ISO UTC con «Z»,
    DXCC/paese/continente/zone CQ e ITU dalle tabelle di prefissi di QLog, solo le colonne presenti, doppioni entro 30 minuti scartati.
- **Richieste di S55OO Goran (23/12/2026), per lavorare i contest con N1MM+ dal client** (il club vuole collegare il logger e fare contest):
  - già c'è (dalla 0.3.7): WinKeyer emulato sul client su porta virtuale (com0com su Windows, pseudo-terminale su Linux/Mac); il testo di N1MM va al lato radio e lì esce col keyer della radio via CAT oppure col tasto su linea DTR/RTS (keyer software del lato radio, alla velocità chiesta da N1MM).
  - **CAT per N1MM su porta seriale virtuale**: oggi il client offre solo rigctld (TCP 4532) e TCI (40001), che N1MM+ non usa come porta COM. Da fare: emulazione dei comandi Kenwood TS-2000/TS-480 su una porta virtuale (N1MM la apre come «Kenwood»), tradotti nel CAT remoto (frequenza, modo, split, VFO B, PTT). Prima verificare se N1MM+ si collega direttamente al server TCI del client: in quel caso basterebbe quello.
  - **WinKeyer vero sul lato radio**: terza uscita per il CW nelle Impostazioni del lato radio, oltre a keyer della radio (CAT) e linea DTR/RTS: un WinKeyer USB collegato al computer della radio, a cui il lato radio passa testo e velocità (protocollo K1EL).
  - Codice di riferimento promesso da Goran: repository di DeXTeRGT (YO3HEX), analizzati il 23/12/2026 in `docs/Mining-DeXTeRGT.md`. Il codice delle porte virtuali (GhostLink) non è pubblico; il codice GPL-3.0 sarebbe riusabile (siamo AGPL-3.0), quello senza licenza no.
  - Idee scelte da quei repository, da valutare con IC8TEM: rotore comandato da N1MM (UDP 12040, `<N1MMRotor>`), frequenza ai band decoder con RadioInfo UDP, VFO B/split bloccati in TX nell'emulazione CAT, finestra di abbinamento di 5 minuti per i nuovi client.
- Escluse per decisione di IC8TEM: rotore (YA-ROT o rotctld) nel client, avvisi per lista di nominativi, più radio dallo stesso client.
- **FlexRadio 6000/8000 senza computer accanto**: controllo diretto con l'API SmartSDR (TCP 4992, scoperta e flussi VITA-49 su UDP 4991), audio Opus generato dalla radio (remote_audio), panadapter dai dati FFT della radio, spot di skimmer e cluster scritti anche sul panadapter della Flex (comando spot). IP-TRX-CTRL fa da client grafico al posto di SmartSDR (la radio dà un solo flusso Opus, al client grafico: da riverificare sulle versioni attuali). Collegamento da internet con il sistema di IP-TRX-CTRL, non SmartLink. Riconoscimento automatico come per Icom e Kenwood.

## Stato al 23 dicembre 2026 (confronto con il ramo sviluppo/0.6.0)
Sul ramo `sviluppo/0.6.0`, oltre a questo piano, c'è finora una sola modifica di codice: le impostazioni salvate in modo sicuro (`settings.json.bak`). La traduzione è sul ramo `traduzione/inglese`.

**Già presenti nel programma (dalla 0.3.x alla 0.5.4), da rifinire secondo il piano**
- PTT tolto dal lato radio dopo 1 s senza rinnovo (watchdog): fatto.
- Secondo client e pagine web in solo ascolto (fino a 8), avviso «server occupato»: fatto.
- Registrazione WAV con ricezione e trasmissione: c'è (pulsante «● Registra» nella scheda Audio).
- QSO verso Log4OM, N1MM, GridTracker con il protocollo UDP di WSJT-X: c'è; mancano gli spot dei nominativi decodificati.
- Riduzione del rumore neurale: c'è HamNoise (MIT, modelli fonia e CW, fermo nei modi dati), non RNNoise.
- Kenwood TS-890S con KNS: c'è dalla 0.5.0 (scelto nel menu o con la porta 60000); manca il passaggio automatico a KNS quando la porta Icom non risponde.
- WinKeyer emulato per i programmi di log: c'è; manca il keyer fisico (OpenCWKeyerMK2 / WinKeyer) al client con la scelta CI-V 17 o ripetizione del tasto.
- Opus con FEC: c'è (16 kbit/s predefiniti, 8-32); da portare a 12 kbit/s e 3,6 kHz predefiniti.
- Protezione ROS: c'è (avviso 1,9, blocco 2,5 per due letture, sblocco dalla finestra); mancano lettura CI-V 15 12 ogni 100 ms, soglia di emergenza 3,0, TUNE a potenza ridotta dopo il blocco, sblocco solo dal client.
- Blocco dei codici sbagliati: c'è (per indirizzo e 30 codici in 10 minuti); il piano chiede 5 errori → indirizzo rifiutato 1 ora.
- Server senza schermo (`--senza-finestra`) e pagina web della stazione: ci sono; manca la pagina di configurazione del Raspberry Pi con password, raggiungibile solo attraverso il collegamento cifrato.
- Chiavi effimere ECDH: ci sono, ma P-256; il piano chiede P-521 con SHA-512 per il CAT via MQTT.

**Da fare**
- Buffer di riascolto adattivo, latenza e pacchetti persi nel debug.log.
- Panadapter compresso verso il client remoto, automatico 10/5 righe al secondo o spento.
- CAT via MQTT quando c'è CGNAT da tutte e due le parti.
- Decoder di CWKey (IZ0JNY), skimmer, funzione 599, modalità CQ-pileup e risposta in split, finestra CW separata con due righe.
- Accensione e spegnimento della radio (CI-V 18), spegnimento dopo 2 ore senza client.
- Aggiornamento del lato radio chiesto dal client quando le versioni sono diverse.
- DX cluster e skimmer sul panadapter; funzioni da contest ({NR} che sale, doppioni, tasti come N1MM).
- Elenco RBN degli spot del proprio nominativo (solo lettura).
- Transverter.
- Manuale completo in 37 lingue (interfaccia: tutte le 37 lingue fatte il 23/12/2026 sul ramo `traduzione/inglese`, 1128 voci ciascuna; da unire a questo ramo e provare in una build).
- App Android; FlexRadio 6000/8000 senza computer.
- Crediti a IZ0JNY nell'intestazione dei file adattati, «Informazioni», finestra CW, manuale e note (THIRD-PARTY-NOTICES già scritto).

- Note della release 0.6.0: ringraziare IV3FSG Elvira, KR4RLU Robert (revisione dell'inglese) e S55OO Goran (N1MM+ e contest). Già nel README e in «Informazioni e licenze».
- Traduzione inglese rivista da KR4RLU il 23/12/2026 (grid square, messaggi senza «I …», ecc.): applicata.
- 27/12/2026: S55OO conferma che CAT Kenwood ed emulazione K1EL funzionano con N1MM+; chiede filtro CW e accordatore d'antenna. Fatti nella **0.6.3** (pre-release): pulsanti ATU e TUNE, scelta FIL del filtro; stato TUNER in coda alla telemetria (compatibile).
- 28/12/2026: **0.6.5** (pronta, non ancora pubblicata): rotori d'antenna della stazione remota (richiesta di S55OO e IC8TEM): ponte verso YA-ROT/rotctld o PstRotator UDP sul server, scheda «Rotori» sul client, emulazione PstRotator (12000/12001) e N1MM (12040) sul client, messaggi 0x80–0x83.
- 01/01/2027: **0.6.6** (pre-release): IK6BFH (FTDX5000MP + microKEYER III) senza audio dal browser; dal registro l'ingresso del server era «Microfono (MKIII)» invece di «Linea (MKIII LINE)». Aggiunti la scelta del canale dell'ingresso stereo (Windows, MME) e il registro dell'apertura della scheda, del picco e dell'ingresso muto.
- 02/01/2027: **0.6.7** (pre-release): con la 0.6.6 e «Linea (MKIII LINE)» IK6BFH vede un livello quasi nullo (sinistro basso, destro niente), WAV muto; NBMODES indica 25 dB, cioè un audio intorno a -60 dBFS che basta al FT8 ma non all'ascolto, e il Boost dà al massimo +6 dB (sul server, poi, il Boost dell'ingresso è quello TX). Aggiunto il guadagno automatico dell'ingresso dalla radio sul server (fino a +40 dB, mai sotto 0 dB) e l'avviso di ingresso molto basso.
