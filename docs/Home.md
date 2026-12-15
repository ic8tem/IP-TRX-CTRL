# IP-TRX-CTRL

IP-TRX-CTRL serve a usare una radio HF a distanza, via internet, come se fosse sul proprio tavolo. Un programma unico gira su due PC:

- **server**: il PC collegato alla radio (audio, CAT tramite Hamlib/rigctld, PTT);
- **client**: il PC dell'operatore, che riceve l'audio della radio, trasmette con il proprio microfono e comanda la radio.

I ruoli si scelgono al primo avvio e si possono invertire in qualsiasi momento.

> **Stato del progetto:** versione 0.2, compilata automaticamente ma non ancora provata con le radio. Le immagini sono bozzetti dell'interfaccia.

## In breve

- Audio bidirezionale sempre a **8 kHz, 16 bit mono**, cifrato AES-256.
- Porte, chiavi e riconnessioni gestite in automatico; il server viene ritrovato anche quando cambia indirizzo IP, tramite un broker MQTT pubblico.
- Controllo CAT della radio: frequenza, modo, VFO A/B con split, potenza TX, letture di S-meter, potenza e SWR, protezione ROS con blocco della trasmissione.
- **Keyer** integrato sul client (deriva dal programma WavPTT): in SSB otto messaggi WAV su F1…F8, in CW otto macro di testo trasmesse dalla radio.
- In modo CW: cascata 0–2000 Hz con la QRG reale dei segnali, decodificatore sul pitch e finestre di decodifica aggiuntive per gli altri segnali.
- Programmi digitali sul client (WSJT-X, JTDX, fldigi…) tramite un rigctld locale e cavi audio virtuali: vedi [Programmi digitali, pedale PTT e tasto CW](Programmi-digitali-e-pedale.md).
- Pedale PTT e tasto CW meccanico su una porta seriale del client.
- Ciclo delle porte tra server e client (UPnP verificato dall'esterno, collegamento inverso, 20 giri) e audio su UDP quando possibile: vedi [Porte e collegamento](Porte-e-collegamento.md).
- Dalla 0.3.0: sicurezza in trasmissione (tempo massimo, niente cambi di frequenza in trasmissione, precedenza a chi è alla radio, client in solo ascolto), comandi della radio (NR, NB, Notch, ATT, preamplificatore, AGC, compressore, squelch, ALC), bande, passo e memorie, [panadapter della radio](Panadapter.md), rapporto per segnalare un problema e avviso di versione nuova. Vedi [Radio, split e potenza](Radio-split-e-potenza.md) e [Finestra principale](Finestra-principale.md).
- Dalla 0.3.1: [accesso dal browser](Accesso-dal-browser.md) di telefono, tablet e PC, con la pagina «Trova il server».
- Dalla 0.3.2: aggiornamenti automatici (non per i pacchetti .deb, .rpm, Arch e Slackware) e pacchetti per Windows ARM, Fedora/openSUSE, Arch, Slackware, AppImage e Alpine: vedi [Registri e risoluzione dei problemi](Registri-e-risoluzione-problemi.md).
- Dalla 0.5.0: [client diretto alla radio in rete](Client-diretto-Icom-LAN.md) (Icom IC-9700, IC-7610, IC-7760, IC-7300MK2, IC-705, IC-905; Kenwood TS-890S), senza PC server, con un profilo LAN per ogni radio e il panadapter dallo scopio.
- Sei temi di colore: Chiaro, Notte, Nero, Blu, Viola, Verde.

Prima di aggiornare uno dei due PC guarda le [Versioni compatibili](Versioni-compatibili.md).
- Un unico codice sorgente per **Windows 64 bit, 32 bit e ARM, macOS, Linux (anche Alpine) e Raspberry Pi**.

![Bozzetto in modo CW, tema Chiaro](images/IP-TRX-CTRL_CW_Chiaro.png)
