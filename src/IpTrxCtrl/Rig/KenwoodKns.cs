// Kenwood TS-890S in rete con KNS (Kenwood Network Command System), dalla 0.5.0.
// Protocollo ricostruito dalle descrizioni pubbliche, senza copiare codice:
//  - open890/kenwood-ts890 (LAN-HOWTO.md, VOIP-HOWTO.md): ##CN, ##ID, ##VP, RTP a 16 kHz, PS; ogni 5 s;
//  - open890rc (HB9INA, MIT): tipo di utente 0 = amministratore / 1 = utente, audio TX in PCM 16 bit
//    little endian dalla porta 60002 (come ARCP-890), intestazione RTP con SSRC «890»;
//  - KenwoodTCPServer (VU3ESV), mini890 (tonyc): sequenza di accesso;
//  - Hamlib: modello TS-890S 2041 (rigs/kenwood/ts890s.c) per il CAT testuale.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using IpTrxCtrl.Core;

namespace IpTrxCtrl.Rig
{
    /// <summary>
    /// Collegamento al TS-890S: CAT testuale (comandi terminati da «;») su TCP 60000 dopo l'accesso KNS, audio VoIP
    /// in RTP su UDP 60001 (PCM 16 bit a 16 kHz, 320 campioni ogni 20 ms), ricampionato a 8 kHz per il programma.
    /// Il CAT passa a rigctld (Hamlib TS-890S) tramite il ponte TCP locale, come per le Icom in rete.
    /// </summary>
    public sealed class KenwoodKnsLink : LanRadioLink
    {
        public const int DefaultTcpPort = 60000, VoipPort = 60001, TxSourcePort = 60002;
        public const int WireRate = 16000;
        private const int FrameSamples = 320;   // 20 ms a 16 kHz
        // l'audio TX va attenuato: la radio lo porta a piena scala molto prima del PCM pieno (misura di open890rc su ARCP-890)
        public const float TxAttenuation = 0.09f;

        private readonly string _host, _user, _pass;
        private readonly int _port;
        private readonly CancellationTokenSource _cts = new();
        private TcpClient? _tcp;
        private NetworkStream? _stream;
        private UdpClient? _rx, _tx;
        private IPAddress? _radioIp;
        private volatile bool _loggedIn;
        private readonly object _sendLock = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private long _lastSent, _lastAudio = -100000;
        private int _pendingPs;
        private char _userType = '0';   // 0 amministratore, 1 utente: se l'accesso fallisce si prova l'altro
        private int _idFailures;
        private readonly IntResampler _rxDec = new(WireRate / Rate), _txInt = new(WireRate / Rate);
        private readonly object _rsLock = new();
        private readonly List<short> _txPending = new();
        private ushort _txSeq;
        private int _lastRxSeq = -1;
        private long _rxPackets, _txPackets;

        public override bool CivReady => _loggedIn;
        public override bool AudioReady => _clock.ElapsedMilliseconds - Interlocked.Read(ref _lastAudio) < 2000;

        public KenwoodKnsLink(string host, int port, string user, string pass) : base("KENWOOD KNS")
        {
            _host = host.Trim(); _port = port > 0 ? port : DefaultTcpPort; _user = user ?? ""; _pass = pass ?? "";
            Profile = IcomRadioProfiles.TS890S;
            RadioName = "TS-890S";
            LanRadioLink.Current = this;
            if (_user.Length is 0 or > 32 || _pass.Length > 32)
            {
                SetStatus("nome utente (da 1 a 32 caratteri) e password (al massimo 32) dell'utente KNS della radio");
                return;
            }
            _ = Task.Run(() => RunAsync(_cts.Token));
        }

        private async Task RunAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    _radioIp = IPAddress.TryParse(_host, out var ip) ? ip
                        : (await Dns.GetHostAddressesAsync(_host, ct)).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                    if (_radioIp == null) throw new Exception($"indirizzo {_host} non trovato");
                    SetStatus($"collegamento a {_radioIp}:{_port} (KNS)…");
                    _tcp = new TcpClient { NoDelay = true };
                    using (var t = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        t.CancelAfter(5000);
                        await _tcp.ConnectAsync(_radioIp, _port, t.Token);
                    }
                    _stream = _tcp.GetStream();
                    _pendingPs = 0;
                    Write("##CN;");
                    var session = _stream;
                    _ = Task.Run(() => KeepAliveAsync(session, ct), ct);
                    await ReadLoopAsync(_stream, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception ex) { SetStatus("errore: " + ex.Message); }
                CloseSession();
                try { await Task.Delay(_idFailures >= 2 ? 30000 : 5000, ct); } catch { break; }
            }
        }

        private async Task ReadLoopAsync(NetworkStream s, CancellationToken ct)
        {
            var buf = new byte[4096];
            var pending = new StringBuilder();
            while (!ct.IsCancellationRequested)
            {
                int n = await s.ReadAsync(buf.AsMemory(0, buf.Length), ct);
                if (n <= 0) throw new Exception("la radio ha chiuso il collegamento");
                pending.Append(Encoding.ASCII.GetString(buf, 0, n));
                string all = pending.ToString();
                int last = all.LastIndexOf(';');
                if (last < 0) continue;
                pending.Clear().Append(all[(last + 1)..]);
                var forward = new StringBuilder();
                foreach (var msg in all[..last].Split(';'))
                {
                    if (msg.Length == 0) continue;
                    if (!HandleKns(msg)) forward.Append(msg).Append(';');
                }
                if (forward.Length > 0) RaiseCiv(Encoding.ASCII.GetBytes(forward.ToString()));
            }
        }

        /// <summary>Messaggi dell'accesso e del VoIP (##…) e risposte ai «PS;» del collegamento: restano qui.</summary>
        private bool HandleKns(string msg)
        {
            if (!(msg is "PS1" or "PS0" && _pendingPs > 0)) DebugLog.Write("KNS", "← " + (msg.StartsWith("##ID", StringComparison.Ordinal) && msg.Length > 5 ? "##ID…" : msg) + ";");
            if (msg.StartsWith("##", StringComparison.Ordinal))
            {
                switch (msg)
                {
                    case "##CN1":
                        Write($"##ID{_userType}{_user.Length:00}{_pass.Length:00}{_user}{_pass};");
                        SetStatus("la radio accetta il collegamento, accesso in corso…");
                        break;
                    case "##CN0":
                        SetStatus("la radio rifiuta il collegamento: un altro programma (ARCP-890, wfview…) è già collegato, o KNS è spento nel menu");
                        break;
                    case "##ID1":
                        _idFailures = 0;
                        _loggedIn = true;
                        StartVoip();
                        Write("##VP1;");            // VoIP ad alta qualità: PCM 16 bit a 16 kHz
                        SetStatus($"collegato al TS-890S {_radioIp} (CAT TCP {_port}, audio UDP {VoipPort})");
                        RaiseProfile();
                        break;
                    case "##ID0":
                        _idFailures++;
                        _userType = _userType == '0' ? '1' : '0';
                        SetStatus(_idFailures >= 2
                            ? "nome utente o password KNS sbagliati (provati amministratore e utente): controlla il menu KNS della radio"
                            : "accesso rifiutato, riprovo come " + (_userType == '0' ? "amministratore" : "utente"));
                        try { _tcp?.Close(); } catch { }
                        break;
                }
                return true;
            }
            if ((msg == "PS1" || msg == "PS0") && _pendingPs > 0) { _pendingPs--; return true; }
            return false;
        }

        /// <summary>La radio chiude il TCP dopo 10 s di silenzio: «PS;» se nessuno ha scritto per 5 s (come ARCP-890).</summary>
        private async Task KeepAliveAsync(NetworkStream session, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && ReferenceEquals(_stream, session))
            {
                try { await Task.Delay(1000, ct); } catch { break; }
                if (_clock.ElapsedMilliseconds - Interlocked.Read(ref _lastSent) >= 5000)
                {
                    Interlocked.Increment(ref _pendingPs);
                    if (!Write("PS;")) break;
                }
            }
        }

        private bool Write(string text) => Write(Encoding.ASCII.GetBytes(text));

        private bool Write(byte[] data)
        {
            var s = _stream;
            if (s == null) return false;
            if (DebugLog.Enabled)
            {
                string t = Encoding.ASCII.GetString(data);
                if (t != "PS;") DebugLog.Write("KNS", "→ " + (t.StartsWith("##ID", StringComparison.Ordinal) ? $"##ID{_userType} (utente {_user.Length} caratteri, password {_pass.Length})" : t));
            }
            try
            {
                lock (_sendLock) s.Write(data, 0, data.Length);
                Interlocked.Exchange(ref _lastSent, _clock.ElapsedMilliseconds);
                return true;
            }
            catch { return false; }
        }

        /// <summary>CAT da rigctld: passa solo ad accesso fatto (prima la radio non accetta comandi).</summary>
        public override void SendCiv(byte[] data)
        {
            if (!_loggedIn || data.Length == 0) return;
            Write(data);
        }

        // ================================================================ audio VoIP (RTP)

        private void StartVoip()
        {
            StopVoip();
            try
            {
                // la radio manda l'audio all'IP da cui è arrivato l'accesso, sulla porta 60001
                _rx = new UdpClient(new IPEndPoint(IPAddress.Any, VoipPort));
            }
            catch (Exception ex)
            {
                SetStatus($"porta UDP {VoipPort} occupata ({ex.Message}): chiudi ARCP-890 o un altro programma KNS; il CAT funziona, l'audio no");
            }
            try { _tx = new UdpClient(new IPEndPoint(IPAddress.Any, TxSourcePort)); }
            catch { try { _tx = new UdpClient(new IPEndPoint(IPAddress.Any, 0)); } catch { } }
            var rx = _rx;
            if (rx != null) _ = Task.Run(() => VoipReceiveAsync(rx, _cts.Token));
        }

        private void StopVoip()
        {
            try { _rx?.Dispose(); } catch { }
            try { _tx?.Dispose(); } catch { }
            _rx = null; _tx = null;
            _lastRxSeq = -1;
        }

        private async Task VoipReceiveAsync(UdpClient rx, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                UdpReceiveResult res;
                try { res = await rx.ReceiveAsync(ct); } catch { break; }
                var b = res.Buffer;
                if (_radioIp != null && !res.RemoteEndPoint.Address.Equals(_radioIp) && !res.RemoteEndPoint.Address.Equals(_radioIp.MapToIPv6())) continue;
                if (b.Length <= 12 || (b[0] & 0xC0) != 0x80) continue;   // RTP versione 2
                int cc = b[0] & 0x0F;
                int head = 12 + 4 * cc;
                if (b.Length <= head) continue;
                ushort seq = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(2));
                if (_lastRxSeq >= 0)
                {
                    int gap = (seq - _lastRxSeq) & 0xFFFF;
                    // doppione o in ritardo: si scarta; un salto enorme è la radio che ricomincia il flusso
                    if (gap == 0 || (gap > 0x8000 && 0x10000 - gap < 1000)) continue;
                }
                _lastRxSeq = seq;
                int end = b.Length;
                if ((b[0] & 0x20) != 0) end -= b[^1];                    // riempimento RTP: l'ultimo byte dice quanto
                if (end <= head) continue;
                int n = (end - head) / 2;
                var pcm = new short[n];
                for (int i = 0; i < n; i++) pcm[i] = BinaryPrimitives.ReadInt16LittleEndian(b.AsSpan(head + 2 * i));
                Interlocked.Exchange(ref _lastAudio, _clock.ElapsedMilliseconds);
                if (++_rxPackets % 500 == 1) DebugLog.Write("KNS", $"audio RTP ← pacchetti {_rxPackets}, seq {seq}, {n} campioni a 16 kHz, inviati {_txPackets}");
                short[] out8;
                lock (_rsLock) out8 = _rxDec.Decimate(pcm);
                if (out8.Length > 0) RaiseAudio(out8);
            }
        }

        /// <summary>Audio verso la radio: 8 kHz → 16 kHz, pacchetti RTP da 320 campioni (20 ms) sulla porta 60001.</summary>
        public override void SendAudio(short[] pcm)
        {
            var tx = _tx;
            var ip = _radioIp;
            if (!_loggedIn || tx == null || ip == null) return;
            short[] wire;
            lock (_rsLock)
            {
                wire = _txInt.Interpolate(pcm);
                _txPending.AddRange(wire);
                var ep = new IPEndPoint(ip, VoipPort);
                while (_txPending.Count >= FrameSamples)
                {
                    var p = new byte[12 + FrameSamples * 2];
                    p[0] = 0x80;                                   // RTP v2
                    p[1] = 96;                                     // tipo dinamico
                    BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(2), _txSeq++);
                    BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(8), 0x38393000);   // SSRC «890»
                    for (int i = 0; i < FrameSamples; i++)
                        BinaryPrimitives.WriteInt16LittleEndian(p.AsSpan(12 + 2 * i),
                            (short)Math.Clamp((int)MathF.Round(_txPending[i] * TxAttenuation), short.MinValue, short.MaxValue));
                    _txPending.RemoveRange(0, FrameSamples);
                    try { tx.Send(p, p.Length, ep); _txPackets++; } catch (Exception ex) { DebugLog.Write("KNS", "audio RTP → errore " + ex.Message); }
                }
                if (_txPending.Count > WireRate / 2) _txPending.RemoveRange(0, _txPending.Count - WireRate / 2);
            }
        }

        private void CloseSession()
        {
            if (_loggedIn) { Write("##VP0;"); }
            _loggedIn = false;
            StopVoip();
            try { _stream?.Dispose(); } catch { }
            try { _tcp?.Dispose(); } catch { }
            _stream = null; _tcp = null;
        }

        public override void Dispose()
        {
            _cts.Cancel();
            CloseSession();
            ClearCurrent();
        }
    }
}
