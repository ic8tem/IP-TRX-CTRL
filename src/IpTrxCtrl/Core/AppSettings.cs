using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace IpTrxCtrl.Core
{
    public enum NodeRole { Server, Client }

    /// <summary>Metodo con cui il server manda in trasmissione la radio.</summary>
    public enum PttMethod { Cat, Rts, Dtr, Vox, Tci }

    /// <summary>Linea di ingresso della porta seriale del client (tasto, pedale, porta virtuale).</summary>
    public enum InputPin { None, Cts, Dsr, Dcd }

    /// <summary>Come il server trasmette il testo CW: keyer della radio via CAT oppure tasto su linea seriale.</summary>
    public enum CwMethod { Cat, Dtr, Rts }

    public sealed class CwMacro
    {
        public string Name { get; set; } = "";
        public string Text { get; set; } = "";
    }

    /// <summary>Una memoria di frequenza (sul client, oppure sul server e comune a tutti i client).</summary>
    public sealed class MemoryEntry
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public long FreqHz { get; set; }
        public string Mode { get; set; } = "";
    }

    /// <summary>Ultima frequenza usata su una banda (pulsanti delle bande).</summary>
    public sealed class BandSlot
    {
        public long FreqHz { get; set; }
        public string Mode { get; set; } = "";
    }

    /// <summary>Un server abbinato al client (dalla 0.3.0): la sua chiave sta nel deposito sicuro con questo Id.</summary>
    public sealed class ServerEntry
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Callsign { get; set; } = "";
        public string Ip { get; set; } = "";
        public int ControlPort { get; set; }
        public int AudioPort { get; set; }
        public string Lan { get; set; } = "";
        public DateTime PairedAt { get; set; }
        public DateTime LastUsed { get; set; }

        public override string ToString() => Name + (Callsign.Length > 0 && Callsign != Name ? $" · {Callsign}" : "");
    }

    /// <summary>Un client abbinato al server (dalla 0.3.0 il server ne ricorda più d'uno, uno collegato per volta).</summary>
    public sealed class ClientEntry
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Callsign { get; set; } = "";
        public string How { get; set; } = "";        // numero temporaneo, codice fisso, abbinamento precedente, scambio dei ruoli
        public bool CanTransmit { get; set; } = true; // false = solo ascolto
        public DateTime PairedAt { get; set; }
        public DateTime LastUsed { get; set; }

        public override string ToString() => Name + (Callsign.Length > 0 && Callsign != Name ? $" · {Callsign}" : "");
    }

    public sealed class AppSettings
    {
        public bool FirstRunDone { get; set; }
        public NodeRole Role { get; set; } = NodeRole.Server;
        public string Callsign { get; set; } = "";
        public string PeerCallsign { get; set; } = "";
        public bool DeclarationAccepted { get; set; }
        public string Theme { get; set; } = "chiaro";
        /// <summary>0.6.0: lingua dell'interfaccia (codice di UI/Lang.cs: it, en, de…); vuota = mai scelta, si prende quella del sistema.</summary>
        public string Language { get; set; } = "";

        // ---------------- Radio (solo server)
        public int RigModel { get; set; }
        public string RigModelName { get; set; } = "";
        public string RigCom { get; set; } = "";
        public int RigBaud { get; set; } = 38400;
        public PttMethod PttMethod { get; set; } = PttMethod.Cat;
        public string PttCom { get; set; } = "";
        public int PttDelayMs { get; set; } = 100;
        public CwMethod CwMethod { get; set; } = CwMethod.Cat;
        public string CwCom { get; set; } = "";       // vuoto = stessa porta del PTT
        public string TciHost { get; set; } = "127.0.0.1";
        public int TciPort { get; set; } = 40001;
        // CAT tramite TCI (ExpertSDR, Thetis…) al posto di Hamlib; l'audio TCI si sceglie come scheda «TCI»
        public bool CatViaTci { get; set; }
        public string TxGainLevel { get; set; } = "MICGAIN";
        public bool UseExternalRigctld { get; set; }
        public string ExternalRigctldHost { get; set; } = "127.0.0.1";
        public int ExternalRigctldPort { get; set; } = 4532;
        public string RigctldPath { get; set; } = "";
        public bool AutoUnmute { get; set; }
        // protezione ROS (decide il server): attiva già all'installazione
        public bool SwrProtection { get; set; } = true;
        public double SwrWarn { get; set; } = 1.9;    // da qui la barra del ROS lampeggia
        public double SwrTrip { get; set; } = 2.5;    // da qui la trasmissione si blocca
        // sicurezza in trasmissione (decide il server)
        public bool TxTimeoutEnabled { get; set; } = true;
        public int TxTimeoutSec { get; set; } = 180;  // tempo massimo di una trasmissione comandata dal programma
        public bool QsyLockInTx { get; set; } = true; // niente cambi di frequenza o modo durante la trasmissione
        public bool LocalPriority { get; set; } = true;
        public int LocalPriorityMin { get; set; } = 3; // minuti di blocco della trasmissione remota dopo una trasmissione locale
        public bool FixedCodeRxOnly { get; set; } = true; // i client abbinati con il codice fisso partono in solo ascolto
        // memorie comuni a tutti i client (sul server)
        public List<MemoryEntry> ServerMemories { get; set; } = new();
        // panadapter della radio (server): TCI se il CAT passa dal TCI, altrimenti porta CI-V Icom dedicata
        public bool PanEnabled { get; set; }
        public string PanCom { get; set; } = "";
        public int PanBaud { get; set; } = 115200;
        public string PanCivAddr { get; set; } = "94";
        // accesso dal browser (pagina web HTTPS servita dal server, dalla 0.3.1): si entra con il codice fisso
        public bool WebEnabled { get; set; }
        // 0.3.6: altri client (o pagine web) in solo ascolto mentre un operatore usa la radio
        public bool AllowListeners { get; set; } = true;
        // 0.3.6: tasto CW USB (VBand, Vail in modo tastiera: Ctrl sinistro e destro) e MIDI (Vail, TinyMIDI)
        public bool UsbKeyEnabled { get; set; }
        public bool UsbKeyIambic { get; set; } = true;     // false = tasto verticale (un solo contatto)
        public bool UsbKeyModeB { get; set; } = true;
        public bool UsbKeySwap { get; set; }
        public int UsbKeyWpm { get; set; } = 20;
        public bool MidiKeyEnabled { get; set; }
        public string MidiKeyDevice { get; set; } = "";
        public bool KeySidetone { get; set; } = true;
        // 0.3.6: registro dei QSO e invio ai programmi (protocollo UDP di WSJT-X)
        public bool QsoUdpEnabled { get; set; } = true;
        public string QsoUdpHost { get; set; } = "127.0.0.1";
        public int QsoUdpPort { get; set; } = 2237;
        // 0.6.0 (Claude, richiesta di IC8TEM): ogni QSO anche direttamente nel database SQLite di QLog
        public bool QLogDbEnabled { get; set; }
        // 0.6.5 (Claude, richiesta di IC8TEM e S55OO): rotori d'antenna. Server: elenco dei rotori della stazione,
        // una riga ciascuno «nome; rotctld|pst; host:porta; scostamento; colore». Client: rotori remoti visti come PstRotator/N1MM.
        public List<string> RotorLines { get; set; } = new();
        public bool RotorUdpEnabled { get; set; }
        public int RotorPstPort { get; set; } = 12000;
        public int RotorN1mmPort { get; set; } = 12040;
        public int RotorUdpTarget { get; set; } = -1;        // rotore comandato dai messaggi senza nome: -1 = tutti
        public string QLogDbPath { get; set; } = "";         // vuoto = percorso predefinito di QLog (Core.QLogDb.DefaultPath)
        public string QsoLastRstSent { get; set; } = "59";
        public string MyGrid { get; set; } = "";
        // 0.3.6: radio Icom collegata in rete (protocollo LAN Icom, come RS-BA1 e wfview), senza cavi al PC
        public bool IcomLan { get; set; }
        public string IcomLanHost { get; set; } = "";
        public int IcomLanPort { get; set; } = 50001;
        public string IcomLanUser { get; set; } = "";
        // 0.5.0: modello della radio in rete («Automatico» o IC-9700, IC-7610, IC-7760, IC-7300MK2, IC-705)
        public string IcomLanModel { get; set; } = "";
        // il modello Hamlib è stato preso dal profilo della radio (si aggiorna se cambia la radio)
        public bool IcomLanAutoModel { get; set; }
        // 0.5.0: client diretto: questo PC comanda la radio Icom in rete senza un server IP-TRX-CTRL in mezzo
        public bool DirectLan { get; set; }
        // 0.5.0: registro verboso per il debug (debug.log), acceso di serie
        public bool VerboseLog { get; set; } = true;
        // 0.5.0: server TCI sul client (JTDX, WSJT-X improved, MSHV con TCI): CAT e audio senza cavi virtuali
        public bool TciServerEnabled { get; set; }
        public int TciServerPort { get; set; } = 40001;
        // 0.3.7 (soluzioni adottate da remoteAudio, PiRO, rustyrig, rigcontrol, CAESAR)
        [System.Text.Json.Serialization.JsonIgnore]
        public bool VoxEnabled { get; set; }                 // client: PTT automatico quando si parla (remoteAudio); solo dal pulsante, non si salva
        public int VoxThresholdDb { get; set; } = -32;       // dBFS sul microfono
        public int VoxHoldMs { get; set; } = 700;            // tenuta dopo l'ultima parola
        public int OpusBitrate { get; set; } = 16000;        // 8000-32000 bit/s (remoteAudio)
        public bool EchoTxToListeners { get; set; } = true;  // server: gli ascoltatori sentono anche l'operatore (PiRO)
        public bool VoiceSquelch { get; set; }               // squelch vocale in SSB, AM, FM (PiRO)
        public bool NeuralNr { get; set; }                   // riduzione del rumore neurale HamNoise (PiRO, HamNoise di e04)
        public int NeuralNrPercent { get; set; } = 100;      // quanto filtrare: 25, 50, 75, 100
        public int VoiceSquelchHoldMs { get; set; } = 1200;
        public bool RecordEveryQso { get; set; }             // registrazione automatica durante il QSO aperto nel registro (rustyrig)
        public bool Ipv6Direct { get; set; } = true;         // collegamento diretto IPv6 quando entrambi i PC lo hanno (rigcontrol)
        public bool PcpEnabled { get; set; } = true;         // apertura delle porte con PCP (RFC 6887), anche IPv6
        public bool WinKeyerEnabled { get; set; }            // client: emulazione WinKeyer per i programmi di log (CAESAR)
        public string WinKeyerPort { get; set; } = "";       // porta seriale (Windows: un lato della coppia com0com) o «virtuale»
        // 0.6.0 (Claude, richiesta di S55OO): radio Kenwood finta sul client per il CAT dei programmi di log (N1MM+…)
        public bool KenwoodCatEnabled { get; set; }
        public string KenwoodCatPort { get; set; } = "";     // porta seriale (Windows: un lato della coppia com0com) o «virtuale»
        public int KenwoodCatModel { get; set; }             // 0 TS-2000, 1 TS-480, 2 TS-590SG (Rig.KenwoodCatEmu.Models)
        public int WebPort { get; set; } = 8443;
        public bool WebOpenRouter { get; set; }             // apre la porta anche sul router (UPnP)
        public bool WebRxOnly { get; set; }                  // il browser parte in solo ascolto

        // ---------------- Audio
        public string InputDeviceServer { get; set; } = "";
        public string OutputDeviceServer { get; set; } = "";
        public string InputDeviceClient { get; set; } = "";
        public string OutputDeviceClient { get; set; } = "";
        // 0.6.6 (Claude): canale dell'ingresso stereo · 0 = entrambi (media), 1 = sinistro, 2 = destro
        public int InputChannelServer { get; set; }
        public int InputChannelClient { get; set; }
        // 0.6.7 (Claude): guadagno automatico dell'ingresso dalla radio sul server (alza solo i livelli bassi)
        public bool InputAutoGain { get; set; } = true;

        [JsonIgnore]
        public int InputChannel
        {
            get => Role == NodeRole.Server ? InputChannelServer : InputChannelClient;
            set { if (Role == NodeRole.Server) InputChannelServer = value; else InputChannelClient = value; }
        }

        [JsonIgnore]
        public string InputDevice
        {
            get => Role == NodeRole.Server ? InputDeviceServer : InputDeviceClient;
            set { if (Role == NodeRole.Server) InputDeviceServer = value; else InputDeviceClient = value; }
        }

        [JsonIgnore]
        public string OutputDevice
        {
            get => Role == NodeRole.Server ? OutputDeviceServer : OutputDeviceClient;
            set { if (Role == NodeRole.Server) OutputDeviceServer = value; else OutputDeviceClient = value; }
        }

        public int RxVolume { get; set; } = 80;
        public int TxVolume { get; set; } = 70;
        public int RxBoost { get; set; }
        public int TxBoost { get; set; }
        public int PrefillMs { get; set; } = 160;
        public bool PttWithSpace { get; set; } = true;

        // ---------------- Keyer WAV (client, modi fonia) - da WavPTT
        public List<string> WavMemories { get; set; } = new() { "", "", "", "", "", "", "", "" };
        public int KeyerVolume { get; set; } = 100;
        public int KeyerFilter { get; set; } = 1;      // 0 nessuno, 1 300-2700, 2 500-2400, 3 500-2100
        public int KeyerCompDb { get; set; } = 3;      // 0 off, 3..13

        // ---------------- Keyer CW (client, modo CW)
        public List<CwMacro> CwMacros { get; set; } = DefaultMacros();
        public int CwSpeedWpm { get; set; } = 24;
        public string CwCall { get; set; } = "";
        public int CwNr { get; set; } = 1;
        public string CwRst { get; set; } = "5NN";

        // ---------------- Decodificatore CW
        public int CwPitch { get; set; } = 600;
        public int CwDecodeWidth { get; set; } = 100;
        public int CwThreshold { get; set; } = 40;
        public int CwRxWpm { get; set; }               // 0 = automatico
        public int WfIntensity { get; set; } = 50;     // cursore intensità della cascata 0..100 (luminosità, come in SkyRoof)
        public int WfContrast { get; set; } = 50;      // contrasto della cascata 10..100
        public int WfPalette { get; set; }             // colori della cascata e del panadapter (UI.WaterfallPalettes)
        public bool CwNeural { get; set; } = true;     // decodifica CW con la rete DeepCW (false = decodificatore classico)
        public bool CwWideFilter { get; set; } = true; // in CW apri il filtro della radio per vedere la cascata
        public int CwFilterHz { get; set; } = 3000;

        // ---------------- Finestra principale: parti facoltative (Impostazioni › Finestra principale)
        public bool ShowBands { get; set; } = true;          // pulsanti delle bande e passo di sintonia
        public bool ShowRadioControls { get; set; } = true;  // NR, NB, Notch, ATT, preamplificatore, AGC, compressore, squelch
        public bool ShowMemories { get; set; } = true;
        public bool ShowPanadapter { get; set; } = true;     // se il server lo fornisce
        // 0.6.0 (Claude, su richiesta di IC8TEM): flusso a banda larga (panadapter) facoltativo.
        // 0 = automatico: solo quando il collegamento è stabile; 1 = sempre; 2 = mai (solo comandi e audio in cuffia).
        public int WideBandMode { get; set; }
        public bool ShowAlc { get; set; } = true;            // strumento ALC accanto a ROS e Po
        public int TuneStepHz { get; set; } = 100;
        public Dictionary<string, BandSlot> BandLast { get; set; } = new();
        public List<MemoryEntry> Memories { get; set; } = new();   // memorie di questo PC
        public int PanIntensity { get; set; } = 50;
        public bool CheckUpdates { get; set; } = true;
        public string UpdateSeen { get; set; } = "";         // versione nuova già segnalata
        public bool AutoUpdate { get; set; } = true;         // scarica e installa da solo la versione nuova (0.3.2), fuori dalle sessioni

        // ---------------- Porta seriale del client: PTT e tasto CW da hardware (o porta virtuale)
        public string InputCom { get; set; } = "";
        public InputPin InputPttPin { get; set; } = InputPin.Cts;
        public InputPin InputCwPin { get; set; } = InputPin.Dsr;
        public int CwKeyDelayMs { get; set; } = 250;   // ritardo fisso con cui il server ripete il tasto manuale

        // ---------------- Programmi digitali (client)
        public bool DigitalEnabled { get; set; }
        public string DigitalToProgram { get; set; } = "";     // uscita: audio ricevuto verso il programma digitale
        public string DigitalFromProgram { get; set; } = "";   // ingresso: audio del programma digitale verso la radio
        public int RigctlPort { get; set; } = 4532;

        // ---------------- Rete (gestita in automatico)
        public string LastServerIp { get; set; } = "";
        public int LastServerControlPort { get; set; }
        public int LastServerAudioPort { get; set; }
        public string LastServerLan { get; set; } = "";
        // client: tutti i server abbinati e quello in uso (uno solo per volta)
        public List<ServerEntry> Servers { get; set; } = new();
        public string ActiveServerId { get; set; } = "";
        // server: client abbinati e codice fisso (le cifre stanno nel deposito sicuro, non qui)
        public List<ClientEntry> Clients { get; set; } = new();
        public bool FixedCodeEnabled { get; set; }
        // 0.3.4: due porte aperte a mano sul router (controllo TCP, audio TCP e UDP), stesso numero dentro e fuori; 0 = automatiche
        public int ManualControlPort { get; set; }
        public int ManualAudioPort { get; set; }
        // 0.3.0: la chiave unica delle 0.2.x è già passata negli elenchi
        public bool KeysMigratedV3 { get; set; }   // IP di rete locale del server (stessa rete del client)
        // 0.3.8: porte cifrate (TLS); se la porta cifrata non riesce il programma usa la 1883 da solo.
        // (mqtt.eclipseprojects.io, provato come quarto broker, non risponde né su 8883 né su 1883)
        public static readonly string[] DefaultBrokers = { "broker.hivemq.com:8883", "test.mosquitto.org:8886", "broker.emqx.io:8883" };
        private static readonly string[] OldDefaultBrokers = { "broker.hivemq.com:1883", "test.mosquitto.org:1883", "broker.emqx.io:1883" };
        public List<string> MqttBrokers { get; set; } = new(DefaultBrokers);

        /// <summary>Le impostazioni con l'elenco di serie delle versioni precedenti passano a quello nuovo; gli elenchi modificati a mano restano.</summary>
        public bool MigrateBrokers()
        {
            var cur = MqttBrokers.Select(b => b.Trim().ToLowerInvariant()).OrderBy(x => x).ToList();
            if (!cur.SequenceEqual(OldDefaultBrokers.OrderBy(x => x))) return false;
            MqttBrokers = new List<string>(DefaultBrokers);
            return true;
        }

        public static List<CwMacro> DefaultMacros() => new()
        {
            new() { Name = "CQ", Text = "CQ TEST {MYCALL} {MYCALL} TEST" },
            new() { Name = "Mio nominativo", Text = "{MYCALL}" },
            new() { Name = "Rapporto", Text = "{CALL} {RST} {NR}" },
            new() { Name = "QRZ?", Text = "QRZ? {MYCALL}" },
            new() { Name = "TU", Text = "TU {MYCALL} TEST" },
            new() { Name = "Ripeti", Text = "{NR} {NR}" },
            new() { Name = "AGN?", Text = "AGN?" },
            new() { Name = "73", Text = "{CALL} TU 73 {MYCALL} SK" },
        };

        public static string Folder
        {
            get
            {
                string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "IP-TRX-CTRL");
                Directory.CreateDirectory(f);
                return f;
            }
        }

        public static string WavFolder
        {
            get
            {
                string f = Path.Combine(Folder, "WAV");
                Directory.CreateDirectory(f);
                return f;
            }
        }

        private static string FilePath => Path.Combine(Folder, "settings.json");
        private static string BackupPath => FilePath + ".bak";

        /// <summary>0.6.0: legge un file di impostazioni; null se manca, è vuoto o non è JSON valido.</summary>
        private static AppSettings? TryRead(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                string text = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(text)) return null;
                return JsonSerializer.Deserialize<AppSettings>(text);
            }
            catch { return null; }
        }
        private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

        public static AppSettings Load()
        {
            // 0.6.0: se settings.json si è rovinato (crash o corrente mancata durante il salvataggio) si riparte
            // dalla copia di sicurezza settings.json.bak; il file rovinato si conserva a parte e non si sovrascrive
            AppSettings s = TryRead(FilePath) ?? new AppSettings();
            if (File.Exists(FilePath) && TryRead(FilePath) == null)
            {
                string broken = Path.Combine(Folder, $"settings.rovinato-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                try { File.Copy(FilePath, broken, true); } catch { }
                var bak = TryRead(BackupPath);
                if (bak != null)
                {
                    s = bak;
                    try { File.Copy(BackupPath, FilePath, true); } catch { }
                    SessionLog.Write($"IMPOSTAZIONI settings.json rovinato: riprese dalla copia di sicurezza (il file rovinato è in {Path.GetFileName(broken)})");
                }
                else SessionLog.Write($"IMPOSTAZIONI settings.json rovinato e nessuna copia di sicurezza leggibile: si riparte dalle impostazioni iniziali (il file rovinato è in {Path.GetFileName(broken)})");
            }
            while (s.WavMemories.Count < 8) s.WavMemories.Add("");
            var def = DefaultMacros();
            while (s.CwMacros.Count < 8) s.CwMacros.Add(def[s.CwMacros.Count]);
            s.CwPitch = Math.Clamp(s.CwPitch, 200, 1000);
            if (File.Exists(FilePath) && s.MigrateBrokers())
            {
                SessionLog.Write("MQTT elenco dei broker aggiornato alle porte cifrate: " + string.Join(", ", s.MqttBrokers));
                try { s.Save(); } catch { }
            }
            return s;
        }

        private readonly object _saveLock = new();

        /// <summary>
        /// 0.5.0: impostazioni del server interno del client diretto. Non si scrivono su file: al salvataggio
        /// passano a <see cref="SaveTo"/> (il client copia nelle sue le scelte da conservare, per esempio il ROS).
        /// </summary>
        [JsonIgnore] public bool Transient { get; set; }
        [JsonIgnore] public Action<AppSettings>? SaveTo { get; set; }

        public void Save()
        {
            if (Transient) { try { SaveTo?.Invoke(this); } catch { } return; }
            lock (_saveLock)
            {
                // 0.6.0: prima su un file temporaneo scritto fino in fondo sul disco, poi lo scambio: il vecchio
                // settings.json diventa la copia di sicurezza settings.json.bak. Un crash o la corrente che manca
                // a metà salvataggio lasciano intatto il file buono.
                string tmp = FilePath + ".tmp";
                try
                {
                    using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                    using (var w = new StreamWriter(fs))
                    {
                        w.Write(JsonSerializer.Serialize(this, JsonOpts));
                        w.Flush();
                        fs.Flush(true);
                    }
                    if (File.Exists(FilePath) && TryRead(FilePath) != null) File.Replace(tmp, FilePath, BackupPath, true);
                    else File.Move(tmp, FilePath, true);
                }
                catch
                {
                    try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOpts)); } catch { }
                    try { File.Delete(tmp); } catch { }
                }
            }
        }

        /// <summary>Sostituisce le variabili delle macro CW.</summary>
        public string ExpandMacro(string text)
        {
            return (text ?? "")
                .Replace("{MYCALL}", Callsign, StringComparison.OrdinalIgnoreCase)
                .Replace("{CALL}", CwCall, StringComparison.OrdinalIgnoreCase)
                .Replace("{NR}", CwNr.ToString("D3"), StringComparison.OrdinalIgnoreCase)
                .Replace("{RST}", CwRst, StringComparison.OrdinalIgnoreCase)
                .ToUpperInvariant();
        }
    }

    /// <summary>Registro delle sessioni, conservato per eventuali richieste delle autorità.</summary>
    public static class SessionLog
    {
        private static readonly object Lock = new();
        public static string FilePath => Path.Combine(AppSettings.Folder, "sessioni.log");
        /// <summary>Server senza finestra: ogni riga va anche sulla console (journalctl).</summary>
        public static bool Echo { get; set; }

        public static void Write(string line)
        {
            lock (Lock)
            {
                try { File.AppendAllText(FilePath, $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z | {line}{Environment.NewLine}"); } catch { }
                DebugLog.Write("SESSIONE", line);
                if (Echo) { try { Console.WriteLine(line); } catch { } }
            }
        }

        public static string ReadAll()
        {
            lock (Lock)
            {
                try { return File.Exists(FilePath) ? File.ReadAllText(FilePath) : ""; } catch { return ""; }
            }
        }
    }
}
