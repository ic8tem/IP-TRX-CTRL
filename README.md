# IP-TRX-CTRL

Comando a distanza di una radio HF via internet: audio bidirezionale cifrato AES-256 (Opus dalla 0.3.6, PCM a 8 kHz con versioni precedenti e browser), controllo CAT con Hamlib o TCI (anche l'audio della radio via TCI, senza schede né cavi), PTT (CAT, RTS, DTR, VOX, TCI), keyer con messaggi WAV in SSB e macro di testo in CW, cascata e decodificatore CW, VFO B con split, potenza TX, accesso anche dal browser di telefono, tablet e PC senza installare niente (dalla 0.3.1), protezione ROS (avviso e blocco della trasmissione), tempo massimo di trasmissione, precedenza a chi è alla radio, client in solo ascolto, comandi della radio (NR, NB, Notch, ATT, preamplificatore, AGC, compressore, squelch, ALC), bande, passo e memorie, panadapter della radio (Icom via CI-V, SDR via TCI), mute delle schede audio del server. Sul client: programmi digitali (WSJT-X, JTDX, fldigi…) con rigctld locale e cavi audio virtuali, pedale PTT e tasto CW meccanico su porta seriale, tasto CW USB e MIDI (VBand, Vail) con manipolatore iambico, registro dei QSO con invio UDP ai programmi di log (GridTracker, JTAlert, Log4OM) ed esportazione ADIF. Sul server: più ascoltatori contemporanei mentre uno opera e radio Icom collegate in rete (IC-7610, IC-9700, IC-705…) senza cavi USB, come wfview (dalla 0.3.6). Dalla 0.6.7: guadagno automatico dell'ingresso dalla radio sul server (fino a +40 dB per le interfacce con audio molto basso). Dalla 0.6.6: scelta del canale (sinistro, destro o entrambi) dell'ingresso audio stereo del server e avviso di ingresso muto nel registro. Dalla 0.6.5: rotori d'antenna della stazione remota (YA-ROT, rotctld, PstRotator UDP), scheda «Rotori» sul client ed emulazione PstRotator/N1MM per i programmi di log. Dalla 0.6.3: accordatore d'antenna (ATU e TUNE) e filtro della radio dal client. Dalla 0.6.0: interfaccia in 38 lingue, CAT Kenwood emulato per N1MM+ e gli altri programmi di log (contest dal client con il WinKeyer emulato), banda larga facoltativa secondo la qualità del collegamento, QSO direttamente nel database di QLog. Dalla 0.5.0: **client diretto** alle radio in rete (Icom IC-9700, IC-7610, IC-7760, IC-7300MK2, IC-705, IC-905; Kenwood TS-890S con KNS) senza PC server, con profili LAN per ogni radio, panadapter dallo scopio, server TCI per JTDX e registro verboso `debug.log` (vedi [docs/Client-diretto-Icom-LAN.md](docs/Client-diretto-Icom-LAN.md)). Dalla 0.4.0: .NET 10, aggiornamenti firmati dall'autore, Flatpak per Linux, installazione con Homebrew (Mac) e winget (Windows). Dalla 0.3.9: decodifica CW con la rete neurale DeepCW (anche sotto il rumore, con sintonia fine automatica) e cascata CW in stile SkyRoof (VE3NEA), con contrasto e tavolozze; meno RAM e niente CPU sprecata nella ricerca del router. Dalla 0.3.8: collegamento cifrato (TLS) ai broker MQTT, chiavi effimere per ogni sessione e limite globale ai tentativi di codice. Dalla 0.3.7: riduzione del rumore neurale (HamNoise) per fonia e CW, VOX con il pulsante accanto al PTT, squelch vocale, note tra operatore e ascoltatori, registrazione dei QSO, collegamento diretto IPv6 con PCP, server senza finestra (Raspberry Pi senza schermo, servizio di systemd) ed emulazione WinKeyer per i programmi di log. Porte aperte con UPnP e verificate dall'esterno, collegamento inverso e audio su UDP quando possibile.

Un unico programma per i due PC: **server** (la radio è collegata qui) e **client** (l'operatore). I ruoli si scelgono al primo avvio e si possono invertire. Dalla 0.5.0 c'è un terzo ruolo, **client diretto**: un PC solo comanda una radio Icom o Kenwood TS-890S con la presa di rete, senza server.

Versioni: Windows 10/11 64 e 32 bit e ARM, Windows 7 SP1, 8 e 8.1 (64 e 32 bit), Linux (Debian e derivate, Fedora, openSUSE, Arch, Slackware, Alpine, AppImage per tutte), Raspberry Pi 64 e 32 bit, macOS Apple Silicon e Intel.

## Scaricare

I file sono nella pagina **Releases**; in cima a ogni release c'è la tabella «Scarica la versione per il tuo sistema» con il collegamento diretto a ogni pacchetto.

| Distribuzione | File da scaricare | Si aggiorna da solo | Note |
|---|---|---|---|
| **Windows 64 bit** | `IP-TRX-CTRL-…-win-x64-setup.exe` (portatile: `…-win-x64-portatile.zip`) | sì | Hamlib incluso; il setup propone anche il cavo audio virtuale VB-CABLE per i programmi digitali |
| **Windows 32 bit** | `IP-TRX-CTRL-…-win-x86-setup.exe` (portatile: `…-win-x86-portatile.zip`) | sì | Hamlib incluso |
| **Windows 7 SP1, 8, 8.1** (64 e 32 bit) | `IP-TRX-CTRL-…-win7-x64-setup.exe` o `…-win7-x86-setup.exe` (portatile: `…-win7-x64-portatile.zip`, `…-win7-x86-portatile.zip`) | sì | dalla 0.3.5, con .NET 6 (l'ultimo che gira su questi Windows); Hamlib incluso. I pacchetti `-win-` richiedono Windows 10 o 11 |
| **Windows ARM** (Snapdragon) | `IP-TRX-CTRL-…-win-arm64-setup.exe` (portatile: `…-win-arm64-portatile.zip`) | sì | Hamlib incluso (rigctld per x64, eseguito dall'emulazione di Windows 11) |
| **Debian, Ubuntu, Mint** (x86_64) | `ip-trx-ctrl_…_amd64.deb` | no, avvisa | `sudo apt install ./<file>.deb` installa anche Hamlib |
| **Fedora, openSUSE, RHEL** | `ip-trx-ctrl-….x86_64.rpm` (o `.aarch64.rpm`, `.armv7hl.rpm`) | no, avvisa | `sudo dnf install ./<file>.rpm` o `sudo zypper install ./<file>.rpm`; Hamlib consigliato (`hamlib`) |
| **Arch, Manjaro, EndeavourOS, Arch Linux ARM** | `ip-trx-ctrl-…-x86_64.pkg.tar.zst` (o `-aarch64`) | no, avvisa | `sudo pacman -U ./<file>.pkg.tar.zst` installa anche Hamlib |
| **Slackware** (x86_64 e ARM64) | `ip-trx-ctrl-…-x86_64-1_ic8tem.txz` (o `-aarch64-`) | no, avvisa | da root `installpkg <file>.txz` (versioni successive: `upgradepkg`); Hamlib da SlackBuilds |
| **Qualsiasi Linux** (x86_64 e ARM64) | `IP-TRX-CTRL-…-x86_64.AppImage` (o `-aarch64`) | sì | un solo file: rendilo eseguibile e avvialo; Hamlib e ALSA quelli del sistema |
| **Linux x86_64 portatile** | `IP-TRX-CTRL-…-linux-x64-portatile.tar.gz` | sì | si scompatta e si avvia; Hamlib dal gestore di pacchetti |
| **Linux i686** (32 bit) | — | — | non disponibile: .NET, su cui è costruito il programma, non esiste per Linux a 32 bit su PC |
| **Alpine Linux** (musl, x86_64 e ARM64) | `IP-TRX-CTRL-…-linux-musl-x64-portatile.tar.gz` (o `-linux-musl-arm64-`) | sì | `apk add libstdc++ fontconfig libx11 libice libsm alsa-lib hamlib` |
| **Raspberry Pi (ARM)** | `ip-trx-ctrl_…_arm64.deb` (Raspberry Pi OS 64 bit) o `…_armhf.deb` (32 bit) | no, avvisa | `sudo apt install ./<file>.deb` installa anche Hamlib; per l'aggiornamento automatico c'è il portatile `…-linux-arm64-` / `…-linux-arm-portatile.tar.gz` |
| **Raspberry Pi Slackware ARM64** | `ip-trx-ctrl-…-aarch64-1_ic8tem.txz` o `IP-TRX-CTRL-…-linux-arm64-portatile.tar.gz` | il portatile sì | Hamlib da SlackBuilds (`hamlib`) |
| **Linux armv7l** | `ip-trx-ctrl_…_armhf.deb`, `ip-trx-ctrl-….armv7hl.rpm` o `IP-TRX-CTRL-…-linux-arm-portatile.tar.gz` | il portatile sì | ARM a 32 bit; Hamlib dal gestore di pacchetti |
| **FreeBSD amd64** | — | — | non disponibile: .NET non ha una versione ufficiale per FreeBSD (solo prove della comunità, non adatte a un programma che comanda un trasmettitore) |
| **macOS** | `…-osx-arm64.dmg` (Apple Silicon) o `…-osx-x64.dmg` (Intel); app sola: `…-app.zip` | sì, se l'app è in Applicazioni o in un'altra cartella scrivibile | Hamlib con `brew install hamlib`; al primo avvio clic destro sull'app › Apri |

## Aggiornamenti automatici

Dalla **0.3.2** il programma si aggiorna da solo. All'avvio e poi ogni 6 ore guarda l'ultima versione pubblicata qui su GitHub; se è più nuova scarica il pacchetto adatto al PC, ne controlla dimensione e impronta SHA-256 e si riavvia nella versione nuova. Lo fa **solo quando non c'è una sessione in corso e non si trasmette**: se la sessione è aperta, la versione nuova resta pronta e si installa appena finisce. Un server lasciato acceso si aggiorna e riparte da solo, con le stesse impostazioni. Impostazioni, chiavi, abbinamenti e registri non si toccano.

Si aggiornano da soli: installatore e zip portatile di Windows, tar.gz portatili (Linux, Raspberry Pi, Alpine), AppImage, IP-TRX-CTRL.app sul Mac (spostata in Applicazioni o in un'altra cartella in cui l'utente può scrivere).

**Non** si aggiornano da soli i pacchetti dei gestori di sistema: **.deb** (Debian, Ubuntu, Mint, Raspberry Pi OS), **.rpm** (Fedora, openSUSE), **Arch** e **Slackware**. Sono installati da root in `/opt` e appartengono al gestore dei pacchetti: il programma mostra solo l'avviso della versione nuova, che si installa con lo stesso comando della prima volta. Chi li vuole automatici può usare l'AppImage o il tar.gz portatile.

Si spengono in **Impostazioni › Finestra principale** (casella «Aggiornamenti automatici»): resta l'avviso, con il pulsante «Aggiorna adesso». La 0.3.0 e la 0.3.1 non si aggiornano da sole: la 0.3.2 va installata a mano una volta, le successive arrivano da sole. Le versioni nuove dello stesso protocollo si parlano con le precedenti; se un giorno cambierà il protocollo, i due PC si allineano da soli al primo controllo (all'avvio o entro 6 ore).

Senza installare niente si può usare anche il **browser** (dalla 0.3.1): vedi [docs/Accesso-dal-browser.md](docs/Accesso-dal-browser.md).

## Errori e registri

Il programma scrive gli errori in `errori.log` e il registro dei collegamenti in `sessioni.log`, nella cartella dei dati:

- Windows: `%APPDATA%\IP-TRX-CTRL` (Win+R, scrivi il percorso e premi Invio)
- Linux e Raspberry Pi: `~/.config/IP-TRX-CTRL`
- macOS: `~/.config/IP-TRX-CTRL`

Dal programma: **Impostazioni › Apri cartella dati**. Per segnalare un problema apri una **Issue** e allega `errori.log` (e `sessioni.log` per i problemi di collegamento). Dettagli in `docs/Registri-e-risoluzione-problemi.md`.

La documentazione è nella cartella `docs`. Le note sulle licenze dei componenti di terze parti sono in `THIRD-PARTY-NOTICES.txt` e nella finestra «Informazioni e licenze» del programma.

Uso dichiarato: attività radioamatoriale.

## Versioni compatibili

Server e client devono avere versioni dello stesso protocollo:

| Versioni | Protocollo | Compatibili con |
|---|---|---|
| 0.1.0 – 0.1.3 | 1 | solo le 0.1.x |
| 0.2.0 – 0.2.8 | 2 | tutte le 0.2.x (alcune funzioni richiedono una versione minima su entrambi i PC) |
| 0.3.0 – 0.6.7 | 3 | solo le 0.3.x (numero a 10 cifre, codice fisso del server, più client sul server, sicurezza in trasmissione, panadapter; dalla 0.3.1 accesso dal browser; dalla 0.3.2 aggiornamenti automatici) |

Dettagli e controllo automatico: [docs/Versioni-compatibili.md](docs/Versioni-compatibili.md).

## Ringraziamenti

Grazie a **IV3FSG Elvira**, **KR4RLU Robert** (revisione della traduzione inglese) e **S55OO Goran** (CAT e WinKeyer per N1MM+ e i contest dal client) per gli sviluppi della 0.6.0.

## Sostieni il progetto

IP-TRX-CTRL è gratuito. Se ti è utile e vuoi sostenerne lo sviluppo: [ko-fi.com/ic8tem](https://ko-fi.com/ic8tem).

## Licenza

IP-TRX-CTRL è software libero, Copyright (C) 2026 Costantino Cerrotta IC8TEM, distribuito secondo la **GNU Affero General Public License versione 3 o successiva** (AGPL-3.0-or-later, file [`LICENSE`](LICENSE)), senza alcuna garanzia. È la GPL 3 con una clausola in più per i programmi usati in rete: chi modifica il programma e fa usare la sua versione ad altri attraverso la rete (per esempio la pagina «Accesso dal browser») deve offrire anche a loro il codice sorgente. Dalla 0.3.6; le versioni fino alla 0.3.5 restano sotto la GPL 3.0 o successiva. Il codice GPL 3 di altri progetti (per esempio wfview) resta utilizzabile, perché le due licenze si possono combinare. Le licenze dei componenti di terze parti sono in `THIRD-PARTY-NOTICES.txt`.
