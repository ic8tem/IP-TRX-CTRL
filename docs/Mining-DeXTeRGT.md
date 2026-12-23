# Mining dei repository di DeXTeRGT (YO3HEX), 23/12/2026

Fonti segnalate da S55OO Goran. Analizzate le copie del 23/12/2026 (clone superficiale).
Nessuna contiene il codice di porte virtuali CAT + WinKeyer per N1MM di cui parlava Goran:
quello sembra essere GhostLink (vedi HRS_Installer), che non è pubblico.

## Licenze (cosa si può riusare)

| Repository | Contenuto | Licenza | Uso per noi |
|---|---|---|---|
| DxLogCustomBMap | DLL di bandmap per VFO B (SO2R) + script C# ToggleActiveVfo | GPL-3.0 | riusabile (compatibile con la nostra AGPL-3.0) |
| RotateIt | programma Python/PyQt5 per rotore (GS-232, UDP N1MM) | GPL-3.0 | riusabile (compatibile con la nostra AGPL-3.0) |
| SO2RMINI | commutatore audio SO2R (KiCad + sketch Arduino Nano) | CC0 | liberamente riusabile |
| DxLogLinearAmp | solo DLL compilata + README (ACOM 2000A) | nessuna | solo idee |
| DxLogRotorController | solo DLL compilata + README | nessuna | solo idee |
| StationLinkRelease | solo firmware ESP32 compilato (.bin) | nessuna | solo idee |
| HRS_Installer | solo README dell'installatore per Raspberry Pi | nessuna | solo idee |

IP-TRX-CTRL è AGPL-3.0-or-later: il codice GPL-3.0 (RotateIt, DxLogCustomBMap) si può riusare, citando l'autore e tenendo la licenza; quello senza licenza no (solo idee).

## Idee utili per IP-TRX-CTRL

1. **Rotore dal programma di log (RotateIt, DxLogRotorController)**
   - N1MM manda in UDP (porta 12040) un XML `<N1MMRotor>` con `goazi` (azimut) e `stop`.
   - RotateIt lo traduce nel comando GS-232 `Mxxx` sulla seriale; supporta anche Prosistel.
   - Per noi: il client ascolta l'UDP di N1MM e manda l'azimut al lato radio, che pilota il rotore
     (GS-232/Prosistel su seriale o TCP, oppure PstRotator in UDP). Oggi IP-TRX-CTRL non ha il rotore.
2. **Frequenza ai band decoder (StationLink)**
   - StationLink decodifica la banda da datagrammi UDP XML (RadioInfo di N1MM/DXLog) o da BCD,
     e fa da «DXLog Antenna Server» su TCP.
   - Per noi: il client può mandare RadioInfo UDP in stile N1MM, così band decoder, commutatori
     d'antenna e amplificatori della stazione del client seguono la radio remota.
3. **Assegnazione a tempo (StationLink, «SINFO lease» di 30 s)**
   - Una stazione «prende» un'antenna e la perde se non rinnova entro 30 s.
   - Per noi: con più client, il diritto di trasmettere come prestito a tempo che scade da solo.
4. **Abbinamento con finestra di 5 minuti (StationLink)**
   - I nodi si abbinano solo mentre sul nodo è aperta una finestra di 5 minuti.
   - Per noi: un nuovo client si registra solo se sul lato radio è stata aperta la finestra
     (si somma al blocco dopo 5 errori del piano 0.6.0).
5. **VFO B e split per N1MM (DxLogCustomBMap)**
   - Lo script cambia VFO A/B solo se la radio lo supporta, e lo blocca mentre si trasmette.
   - Per noi: nella futura emulazione CAT (Kenwood) per N1MM, gestire VFO B/split e rifiutare il cambio VFO in TX.
6. **Amplificatore (DxLogLinearAmp)**
   - ACOM 2000A su seriale: accensione con RTS/DTR, STANDBY/OPERATE, potenza diretta e riflessa,
     guasti, conto alla rovescia di riscaldamento, log del protocollo.
   - Per noi: controllo dell'amplificatore dal lato radio, mostrato nel client (protocollo dai manuali ACOM).
7. **Server su Raspberry Pi (HRS_Installer)**
   - Installatore con `--check`, `--verify`, `--no-start`; servizi systemd, uno per radio (radio-1, radio-2);
     PTT remoto e band decoder separati; amministrazione web; aggiornamento con copia di sicurezza e
     ripristino automatico se fallisce; profilo «headless» (niente Bluetooth/audio di bordo/grafica).
   - Per noi: pacchetto server per Raspberry Pi senza schermo, con due radio e aggiornamento sicuro.
8. **SO2R (SO2RMINI, CC0)**
   - Comandi seriali semplici RX1, RX2, TX1, TX2, RX1S/RX2S (ascolto stereo) per commutare l'audio.
   - Per noi: solo se un giorno si fa SO2R remoto; libero da usare.
