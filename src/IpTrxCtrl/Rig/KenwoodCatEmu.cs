using System;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Threading;
using IpTrxCtrl.Core;
using IpTrxCtrl.Net;
using IpTrxCtrl.Platform;

namespace IpTrxCtrl.Rig
{
    /// <summary>
    /// 0.6.0 (Claude, su richiesta di S55OO Goran e IC8TEM): una radio Kenwood finta sul client, per i programmi
    /// di log che vogliono il CAT su una porta COM (N1MM+, DXLog, Win-Test, TR4W…) e non parlano Hamlib «NET rigctl».
    /// Il programma apre la porta come una TS-2000 (oppure TS-480 o TS-590SG); i comandi diventano comandi di
    /// IP-TRX-CTRL verso il server, le risposte vengono dalla telemetria della radio vera.
    /// Insieme al WinKeyer emulato (WinKeyerEmu) permette di fare un contest dal client: CAT, PTT e CW.
    /// Windows: una coppia di porte virtuali com0com (il programma di log sull'una, IP-TRX-CTRL sull'altra).
    /// Linux e macOS: con «virtuale» crea uno pseudo-terminale e il collegamento «kenwood-cat» nella cartella delle impostazioni.
    /// Comandi gestiti: ID, AI, PS, IF, FA, FB, MD, FR, FT, TX, RX, KS, KY, SM, PC, RT, XT, FW, SH, SL, NB, NR, PA, RA, GT;
    /// gli altri ricevono «?;» come da una radio vera che non li conosce.
    /// Il cambio di VFO (FR/FT) è rifiutato durante la trasmissione (idea dallo script ToggleActiveVfo di YO3HEX).
    /// </summary>
    public sealed class KenwoodCatEmu : IDisposable
    {
        public static readonly string[] Models = { "Kenwood TS-2000", "Kenwood TS-480", "Kenwood TS-590SG" };
        private static readonly string[] Ids = { "019", "020", "023" };
        private const string LinkName = "kenwood-cat";

        private readonly Node _node;
        private readonly AppSettings _s;
        private SerialPort? _port;
        private Pty? _pty;
        private Thread? _thread;
        private volatile bool _stop;
        private readonly StringBuilder _cmd = new();
        private int _ai;                       // 0 = nessuna informazione automatica, 1/2 = manda IF ai cambiamenti
        private string _lastIf = "";
        private DateTime _lastAiCheck = DateTime.MinValue;
        private int _wpm;
        private bool _ptt;                     // PTT chiesto con TX; (rilasciato con RX; o alla chiusura)
        public string Where { get; private set; } = "";

        public KenwoodCatEmu(Node node, AppSettings s) { _node = node; _s = s; _wpm = Math.Clamp(s.CwSpeedWpm, 5, 60); }

        private string Id => Ids[Math.Clamp(_s.KenwoodCatModel, 0, Ids.Length - 1)];

        public void Start()
        {
            string name = (_s.KenwoodCatPort ?? "").Trim();
            if (!OperatingSystem.IsWindows() && (name.Length == 0 || name.Equals("virtuale", StringComparison.OrdinalIgnoreCase)))
            {
                _pty = new Pty();
                string link = Path.Combine(AppSettings.Folder, LinkName);
                try { try { File.Delete(link); } catch { } File.CreateSymbolicLink(link, _pty.SlavePath); Where = $"{link} → {_pty.SlavePath}"; }
                catch { Where = _pty.SlavePath; }
            }
            else
            {
                if (name.Length == 0) throw new InvalidOperationException("scegli la porta in Impostazioni › CAT Kenwood per i programmi di log");
                // con com0com la velocità non conta; 57600 8N1 è quella che si sceglie di solito nel programma di log
                _port = new SerialPort(name, 57600, Parity.None, 8, StopBits.One) { ReadTimeout = 100, WriteTimeout = 500, Encoding = Encoding.ASCII };
                _port.Open();
                Where = name;
            }
            SessionLog.Write($"CAT KENWOOD emulato ({Models[Math.Clamp(_s.KenwoodCatModel, 0, Models.Length - 1)]}) su {Where}");
            _thread = new Thread(Loop) { IsBackground = true, Name = "KenwoodCat" };
            _thread.Start();
        }

        private int ReadSome(byte[] buf)
        {
            if (_pty != null) return _pty.Read(buf, 100);
            try { return _port!.Read(buf, 0, buf.Length); } catch (TimeoutException) { return 0; }
        }

        private void Write(string s)
        {
            byte[] b = Encoding.ASCII.GetBytes(s);
            try { if (_pty != null) _pty.Write(b); else _port?.Write(b, 0, b.Length); } catch { }
        }

        private void Loop()
        {
            var buf = new byte[256];
            while (!_stop)
            {
                int n;
                try { n = ReadSome(buf); } catch { Thread.Sleep(200); continue; }
                for (int i = 0; i < n; i++)
                {
                    char c = (char)buf[i];
                    if (c == ';')
                    {
                        string cmd = _cmd.ToString().Trim('\r', '\n', ' ');
                        _cmd.Clear();
                        if (cmd.Length > 0)
                        {
                            try { Handle(cmd); } catch (Exception ex) { SessionLog.Write("CAT KENWOOD errore su «" + cmd + ";»: " + ex.Message); Write("?;"); }
                        }
                    }
                    else if (c >= 0x20 && _cmd.Length < 64) _cmd.Append(c);
                }
                AutoInfo();
            }
        }

        // ================================================================ comandi

        private void Handle(string cmd)
        {
            string op = cmd.Length >= 2 ? cmd[..2].ToUpperInvariant() : cmd.ToUpperInvariant();
            string arg = cmd.Length > 2 ? cmd[2..] : "";
            var t = _node.LastTelemetry;
            switch (op)
            {
                case "ID": Write($"ID{Id};"); return;
                case "PS": if (arg.Length == 0) Write("PS1;"); return;   // sempre accesa; l'accensione non si comanda da qui
                case "AI":
                    if (arg.Length == 0) Write($"AI{_ai};");
                    else { _ai = arg[0] - '0'; if (_ai < 0 || _ai > 4) _ai = 0; _lastIf = ""; }
                    return;
                case "IF": Write(IfAnswer(t)); return;
                case "FA":
                    if (arg.Length == 0) { Write($"FA{Freq(t.FreqHz)};"); return; }
                    if (TryHz(arg, out long fa)) _node.SetFreqMode(fa, t.Mode ?? "");
                    return;
                case "FB":
                    if (arg.Length == 0) { Write($"FB{Freq(t.FreqBHz > 0 ? t.FreqBHz : t.FreqHz)};"); return; }
                    if (TryHz(arg, out long fb)) _node.SetVfoB(fb);
                    return;
                case "MD":
                    if (arg.Length == 0) { Write($"MD{ModeDigit(t.Mode)};"); return; }
                    string? m = ModeFromDigit(arg[0], t.Mode);
                    if (m != null && !string.Equals(m, t.Mode, StringComparison.OrdinalIgnoreCase)) _node.SetFreqMode(t.FreqHz, m);
                    return;
                case "FR":   // VFO di ricezione: qui solo A
                    if (arg.Length == 0) { Write("FR0;"); return; }
                    if (arg[0] != '0') SessionLog.Write("CAT KENWOOD: ricezione su VFO B non gestita, resta A");
                    return;
                case "FT":   // VFO di trasmissione: B = split
                    if (arg.Length == 0) { Write(t.Split ? "FT1;" : "FT0;"); return; }
                    if (t.Transmitting) { SessionLog.Write("CAT KENWOOD: cambio di VFO rifiutato durante la trasmissione"); return; }
                    bool split = arg[0] == '1';
                    if (split != t.Split) _node.SetSplit(split);
                    return;
                case "TX":   // TX; TX0; (microfono) TX1; (dati): per IP-TRX-CTRL è sempre il suo PTT, con i suoi controlli
                    if (!_ptt) { _ptt = true; _node.SetPttLocal(true); }
                    return;
                case "RX":
                    if (_ptt) { _ptt = false; _node.SetPttLocal(false); }
                    return;
                case "KS":
                    if (arg.Length == 0) { Write($"KS{(t.KeySpeed > 0 ? t.KeySpeed : _wpm):000};"); return; }
                    if (int.TryParse(arg, NumberStyles.None, CultureInfo.InvariantCulture, out int ks) && ks >= 5 && ks <= 60) { _wpm = ks; _node.SetKeySpeed(ks); }
                    return;
                case "KY":   // KY; = c'è posto nel buffer? / KY testo; = trasmetti in CW
                    if (arg.Length == 0) { Write("KY0;"); return; }
                    string text = arg.Length > 1 && arg[0] == ' ' ? arg[1..] : arg;
                    text = text.Trim();
                    if (text.Length > 0) _node.SendMorse(text, _wpm);
                    return;
                case "SM": Write($"SM0{SMeter(t.StrengthDb):0000};"); return;
                case "PC":
                    if (arg.Length == 0) { Write($"PC{PowerW(t):000};"); return; }
                    if (int.TryParse(arg, NumberStyles.None, CultureInfo.InvariantCulture, out int pc) && pc >= 0 && pc <= 200) _node.SetPower(pc, true);
                    return;
                case "RT": case "XT": case "NB": case "NR": case "PA": case "RA":
                    if (arg.Length == 0) Write(op == "RA" ? "RA0000;" : op == "PA" ? "PA00;" : op + "0;");
                    return;   // le impostazioni si lasciano alla finestra di IP-TRX-CTRL
                case "GT": if (arg.Length == 0) Write("GT002;"); return;
                case "FW": if (arg.Length == 0) Write("FW0000;"); return;
                case "SH": if (arg.Length == 0) Write("SH00;"); return;
                case "SL": if (arg.Length == 0) Write("SL00;"); return;
                case "RC": case "RD": case "RU": return;   // RIT: non gestito, si accetta senza fare niente
                default:
                    Write("?;");
                    return;
            }
        }

        /// <summary>Con AI1/AI2 il programma vuole sapere da solo quando cambiano frequenza, modo o trasmissione.</summary>
        private void AutoInfo()
        {
            if (_ai == 0 || DateTime.UtcNow - _lastAiCheck < TimeSpan.FromMilliseconds(100)) return;
            _lastAiCheck = DateTime.UtcNow;
            string s = IfAnswer(_node.LastTelemetry);
            if (s == _lastIf) return;
            _lastIf = s;
            Write(s);
        }

        // ================================================================ formati

        /// <summary>Risposta IF (35 caratteri tra «IF» e «;», come TS-2000/TS-480/TS-590).</summary>
        private static string IfAnswer(RigTelemetry t)
        {
            var sb = new StringBuilder(38);
            sb.Append("IF").Append(Freq(t.FreqHz));
            sb.Append("     ");                 // P2: passo, spazi
            sb.Append("+0000");                 // P3: scostamento RIT/XIT
            sb.Append('0').Append('0');         // P4 RIT, P5 XIT
            sb.Append('0').Append("00");        // P6 banco, P7 canale di memoria
            sb.Append(t.Transmitting ? '1' : '0');
            sb.Append(ModeDigit(t.Mode));
            sb.Append('0');                     // P10: VFO A
            sb.Append('0');                     // P11: scansione
            sb.Append(t.Split ? '1' : '0');
            sb.Append('0').Append("00").Append('0');   // tono, numero del tono, shift
            sb.Append(';');
            return sb.ToString();
        }

        private static string Freq(long hz) => Math.Clamp(hz, 0, 99_999_999_999).ToString("00000000000", CultureInfo.InvariantCulture);

        private static bool TryHz(string arg, out long hz)
            => long.TryParse(arg.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out hz) && hz > 0;

        /// <summary>Modo Hamlib → cifra Kenwood (1 LSB, 2 USB, 3 CW, 4 FM, 5 AM, 6 FSK, 7 CW-R, 9 FSK-R).</summary>
        private static char ModeDigit(string? mode) => (mode ?? "").ToUpperInvariant() switch
        {
            "LSB" or "PKTLSB" => '1',
            "USB" or "PKTUSB" => '2',
            "CW" => '3',
            "FM" or "PKTFM" or "WFM" => '4',
            "AM" => '5',
            "RTTY" => '6',
            "CWR" => '7',
            "RTTYR" => '9',
            _ => '2',
        };

        /// <summary>Cifra Kenwood → modo Hamlib; se il modo attuale è la versione dati dello stesso modo, lo si lascia.</summary>
        private static string? ModeFromDigit(char d, string? current)
        {
            string cur = (current ?? "").ToUpperInvariant();
            return d switch
            {
                '1' => cur == "PKTLSB" ? "PKTLSB" : "LSB",
                '2' => cur == "PKTUSB" ? "PKTUSB" : "USB",
                '3' => "CW",
                '4' => cur == "PKTFM" ? "PKTFM" : "FM",
                '5' => "AM",
                '6' => "RTTY",
                '7' => "CWR",
                '9' => "RTTYR",
                _ => null,
            };
        }

        /// <summary>S-meter 0..30: S0..S9 → 0..15, S9+60 dB → 30 (scala della TS-2000).</summary>
        private static int SMeter(float dbOverS9)
        {
            if (float.IsNaN(dbOverS9)) return 0;
            double v = dbOverS9 <= 0 ? 15 + dbOverS9 / 6.0 * (15.0 / 9.0) : 15 + dbOverS9 / 4.0;
            return (int)Math.Clamp(Math.Round(v), 0, 30);
        }

        private static int PowerW(RigTelemetry t)
        {
            if (!float.IsNaN(t.PowerSetW)) return (int)Math.Clamp(Math.Round(t.PowerSetW), 0, 200);
            if (!float.IsNaN(t.PowerSetRel)) return (int)Math.Clamp(Math.Round(t.PowerSetRel * 100), 0, 100);
            return 100;
        }

        public void Dispose()
        {
            _stop = true;
            if (_ptt) { _ptt = false; try { _node.SetPttLocal(false); } catch { } }   // mai lasciare la radio in trasmissione
            try { _thread?.Join(500); } catch { }
            try { _port?.Close(); } catch { }
            _port?.Dispose();
            _pty?.Dispose();
            try { string link = Path.Combine(AppSettings.Folder, LinkName); if (_pty != null) File.Delete(link); } catch { }
        }
    }
}
