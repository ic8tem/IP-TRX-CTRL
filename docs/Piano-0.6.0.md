# Piano della 0.6.0 (decisioni di IC8TEM, 17 dicembre 2026)

Una sola uscita, la 0.6.0, con tutto quanto segue.

## Fatto (ramo sviluppo/0.6.0)
- Radio Icom in rete riconosciuta da sola: nome in rete, identificativo CI-V 19 00, indirizzo che risponde (IC-7300MK2: B6h poi 94h); passaggio a tempo (15 s) tra le combinazioni CAT.

## Da fare
- **Audio**: Opus 12 kbit/s con banda a 3,6 kHz **sempre**, in ricezione e in trasmissione.
- **Latenza**: buffer di riascolto adattivo, FEC di Opus, latenza e pacchetti persi nel debug.log.
- **Panadapter** compresso verso il client remoto.
- **4G/5G**: accanto alla radio sia il server su mini PC Windows sia una versione senza schermo per Raspberry Pi, configurata da **pagina web** sulla rete di casa. Il protocollo LAN Icom resta in locale.
- **CGNAT da tutte e due le parti**: solo CAT via MQTT. Cifratura: scambio della chiave ECDH P-521, SHA-512, AES-256-GCM con chiave nuova a ogni sessione, TLS verso il broker se c'è. Niente audio in quel caso.
- **CW**: decoder di CWKey (IZ0JNY, GPL-3) come lo ha fatto lui: classico con peso e rapporto punto-linea adattivi, DeepCW, skimmer dentro la banda passante; **funzione 599 opzionale**, a scelta.
- **Protezione ROS**: lettura veloce dal flusso CI-V (15 12, ogni 100 ms in trasmissione); soglia di emergenza (da 3,0 basta una lettura); dopo il blocco è permesso solo il TUNE a potenza ridotta.
- **Pagina web del Raspberry Pi**: apribile anche da internet, sempre con password (HTTPS, tentativi limitati).
- **Panadapter remoto automatico**: 10 righe al secondo su linea buona, scende a 5 o si spegne quando la linea peggiora.
- **CAT via MQTT**: sugli stessi broker pubblici già usati per trovarsi.
- **Kenwood TS-890S riconosciuto da solo**: se sulla porta Icom non risponde nessuno, si prova KNS sulla 60000.
