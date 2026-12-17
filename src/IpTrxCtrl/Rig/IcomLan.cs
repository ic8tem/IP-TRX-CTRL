// Protocollo di rete delle radio Icom (IC-7610, IC-9700, IC-705, IC-7300MK2, IC-905, IC-R8600…), lo stesso di RS-BA1.
// Portato in C# da wfview (src/radio/icomudp*.cpp, include/packettypes.h), Copyright 2020-2024 Phil Taylor M0VSE
// e gli autori di wfview, GNU GPL 3; wfview a sua volta si basa su «kappanhang» di HA2NON, ES1AKOS e W6EL.
// In IP-TRX-CTRL (GNU AGPL 3 o successiva) il codice GPL 3 si combina come previsto dalla sezione 13 delle due licenze.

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
    /// Collegamento alla radio Icom in rete: tre flussi UDP (controllo sulla porta 50001, CI-V e audio sulle porte
    /// che la radio comunica dopo l'accesso). Il CI-V va a rigctld tramite un ponte TCP locale; l'audio (PCM 16 bit
    /// a 8 kHz) diventa la «scheda audio» del server.
    /// </summary>
    public sealed class IcomLanLink : LanRadioLink
    {
        /// <summary>Il collegamento Icom attivo (null se in rete c'è un'altra marca).</summary>
        public static new IcomLanLink? Current => LanRadioLink.Current as IcomLanLink;
        private readonly string _host, _user, _pass, _preferredModel;
        private IntResampler _rxDec = new(1), _txInt = new(1);
        private readonly object _rsLock = new();
        private readonly int _port;
        private readonly CancellationTokenSource _cts = new();
        private IcomControlStream? _ctl;
        private IcomDataStream? _civ, _audio;
        private IPAddress? _radioIp, _localIp;

        public override bool CivReady => _civ?.Ready == true;
        public override bool AudioReady => _audio?.Ready == true;
        /// <summary>Frequenza di campionamento concordata con la radio sul cavo di rete.</summary>
        public int WireRate { get; private set; } = 48000;
        public string PreferredModel => _preferredModel;

        public IcomLanLink(string host, int port, string user, string pass, string preferredModel = "") : base("ICOM LAN")
        {
            _host = host.Trim(); _port = port > 0 ? port : 50001; _user = user ?? ""; _pass = pass ?? "";
            _preferredModel = preferredModel ?? "";
            Profile = IcomRadioProfiles.ByKey(_preferredModel);
            LanRadioLink.Current = this;
            // il campo del protocollo porta al massimo 16 caratteri: oltre, l'accesso fallirebbe come «password sbagliata»
            if (_user.Length > 16 || _pass.Length > 16)
            {
                SetStatus("nome utente e password della radio: al massimo 16 caratteri (come nel menu Network User della radio)");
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
                    _localIp = LocalIpFor(_radioIp);
                    SetStatus($"collegamento a {_radioIp}:{_port}…");
                    using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    _ctl = new IcomControlStream(this, _localIp, _radioIp, _port, _user, _pass);
                    await _ctl.RunAsync(session.Token);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception ex) { SetStatus("errore: " + ex.Message); }
                CloseStreams();
                try { await Task.Delay(5000, ct); } catch { break; }
            }
        }

        internal void OnStatus(string s) => SetStatus(s);
        internal void OnRadioName(string name) => RadioName = name;

        /// <summary>Radio scelta tra quelle annunciate: profilo e frequenza di campionamento sul cavo.</summary>
        internal void OnRadioChosen(string name, byte civ, int wireRate)
        {
            if (civ == RadioCivAddr && wireRate == WireRate && name == RadioName && Profile != null) return;   // stessa radio, già pronta
            RadioName = name;
            RadioCivAddr = civ;
            var detected = IcomRadioProfiles.Detect(name, 0, civ);
            var wanted = IcomRadioProfiles.ByKey(_preferredModel);
            if (wanted != null && detected != null && wanted != detected)
                SessionLog.Write($"ICOM LAN scelto {wanted.Key} nelle impostazioni, ma la radio si presenta come {detected.Key} (CI-V {civ:X2}h): uso {detected.Key}");
            Profile = detected ?? wanted;
            WireRate = wireRate;
            lock (_rsLock)
            {
                int f = Math.Max(1, wireRate / Rate);
                _rxDec = new IntResampler(f);
                _txInt = new IntResampler(f);
            }
            SessionLog.Write($"ICOM LAN radio {name} · CI-V {civ:X2}h · profilo {(Profile?.Key ?? "sconosciuto")}"
                + (Profile != null ? $" (Hamlib {Profile.HamlibModel}, in Hamlib 5 «Network» {Profile.HamlibNetModel})" : "")
                + $" · audio LPCM 16 bit a {wireRate} Hz, ricampionato a {Rate} Hz");
            RaiseProfile();
        }
        /// <summary>La radio ha dato le porte di CI-V e audio: apre i due flussi.</summary>
        internal void OpenStreams(UdpClient civSock, UdpClient audioSock, int civPort, int audioPort)
        {
            CloseStreams();
            _civ = new IcomDataStream(IcomStreamKind.Civ, _localIp!, _radioIp!, civPort, civSock, this);
            _audio = new IcomDataStream(IcomStreamKind.Audio, _localIp!, _radioIp!, audioPort, audioSock, this);
            _civ.Start(_cts.Token);
            _audio.Start(_cts.Token);
        }

        internal void CloseStreams()
        {
            try { _civ?.Close(); } catch { }
            try { _audio?.Close(); } catch { }
            _civ = null; _audio = null;
        }

        /// <summary>
        /// Byte CI-V dalla radio. Le righe dello scopio (27 00) vanno solo al panadapter: sono molte e lunghe,
        /// e rigctld le prenderebbe per risposte ai suoi comandi. Il resto va a rigctld come prima.
        /// </summary>
        internal void OnCiv(byte[] data)
        {
            if (!HasScopeListener) { RaiseCiv(data); return; }
            var rest = new List<byte>(data.Length);
            int i = 0;
            while (i < data.Length)
            {
                int end = Array.IndexOf(data, (byte)0xFD, i);
                int stop = end < 0 ? data.Length : end + 1;
                var f = data.AsSpan(i, stop - i);
                // FE FE [destinatario] [mittente] 27 00 …
                int s0 = 0;
                while (s0 < f.Length && f[s0] == 0xFE) s0++;
                bool isScope = end >= 0 && s0 >= 2 && f.Length >= s0 + 4 && f[s0 + 2] == 0x27 && f[s0 + 3] == 0x00;
                if (isScope) RaiseScope(f.ToArray());
                else rest.AddRange(f.ToArray());
                i = stop;
            }
            if (rest.Count > 0) RaiseCiv(rest.ToArray());
        }

        /// <summary>Audio dalla radio alla frequenza del cavo: si porta a 8 kHz.</summary>
        internal void OnAudio(short[] wire)
        {
            short[] pcm;
            lock (_rsLock) pcm = _rxDec.Decimate(wire);
            if (pcm.Length == 0) return;
            RaiseAudio(pcm);
        }

        public override void SendCiv(byte[] data) => _civ?.SendCiv(data);

        /// <summary>
        /// 0.6.0: c'è una radio a questo indirizzo CI-V e che modello è? Si chiede l'identificativo (FE FE addr E0 19 00 FD)
        /// e si aspetta la risposta FE FE E0 addr 19 00 id FD. Risultato: l'identificativo; 0 se da quell'indirizzo arriva
        /// qualcosa ma non l'identificativo; -1 se non arriva niente. Due richieste, «timeoutMs» in tutto.
        /// </summary>
        public async Task<int> ProbeCivAsync(byte addr, int timeoutMs, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool heard = false;
            void On(byte[] d)
            {
                for (int i = 0; i + 3 < d.Length; i++)
                {
                    if (d[i] != 0xFE || d[i + 1] != 0xFE || (d[i + 2] != 0xE0 && d[i + 2] != 0x00) || d[i + 3] != addr) continue;
                    heard = true;
                    if (i + 7 < d.Length && d[i + 4] == 0x19 && d[i + 5] == 0x00 && d[i + 7] == 0xFD) { tcs.TrySetResult(d[i + 6]); return; }
                }
            }
            CivReceived += On;
            try
            {
                for (int k = 0; k < 2 && !tcs.Task.IsCompleted; k++)
                {
                    SendCiv(new byte[] { 0xFE, 0xFE, addr, 0xE0, 0x19, 0x00, 0xFD });
                    await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs / 2, ct));
                }
                int r = tcs.Task.IsCompleted ? tcs.Task.Result : heard ? 0 : -1;
                DebugLog.Write("ICOM", $"prova CI-V all'indirizzo {addr:X2}h: " + (r > 0 ? $"la radio risponde, identificativo {r:X2}h"
                    : r == 0 ? "la radio risponde ma non dà l'identificativo" : "nessuna risposta"));
                return r;
            }
            finally { CivReceived -= On; }
        }

        /// <summary>
        /// 0.6.0: la radio ha risposto alla prova CI-V. L'indirizzo che risponde diventa quello in uso (CAT e panadapter)
        /// e, se serve, il profilo si corregge con l'identificativo del modello.
        /// </summary>
        public void OnTransceiverId(byte addr, int id)
        {
            RadioCivAddr = addr;
            var p = IcomRadioProfiles.Detect(RadioName, id, addr);
            string msg = $"ICOM LAN la radio risponde all'indirizzo CI-V {addr:X2}h" + (id > 0 ? $", identificativo {id:X2}h" : "");
            if (p != null && p != Profile)
            {
                msg += $": riconosciuta come {p.Key}" + (Profile != null ? $" (prima {Profile.Key})" : "");
                Profile = p;
                SessionLog.Write(msg);
                RaiseProfile();
            }
            else SessionLog.Write(msg + (Profile != null ? $" · {Profile.Key}" : " · modello non riconosciuto"));
        }

        /// <summary>Audio da trasmettere: campioni a 8 kHz, portati alla frequenza del cavo e spediti a trame da 20 ms.</summary>
        public override void SendAudio(short[] pcm)
        {
            var a = _audio;
            if (a == null) return;
            short[] wire;
            lock (_rsLock) wire = _txInt.Interpolate(pcm);
            a.SendAudio(wire, WireRate);
        }

        private static IPAddress LocalIpFor(IPAddress remote)
        {
            try
            {
                using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                s.Connect(remote, 50001);
                return ((IPEndPoint)s.LocalEndPoint!).Address;
            }
            catch { return IPAddress.Loopback; }
        }

        public override void Dispose()
        {
            _ctl?.Shutdown();
            CloseStreams();
            _cts.Cancel();
            ClearCurrent();
        }

        /// <summary>Codifica di nome utente e password del protocollo Icom (tabella di sostituzione di wfview).</summary>
        internal static byte[] Passcode(string s)
        {
            byte[] seq =
            {
                0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
                0x47,0x5d,0x4c,0x42,0x66,0x20,0x23,0x46,0x4e,0x57,0x45,0x3d,0x67,0x76,0x60,0x41,0x62,0x39,0x59,0x2d,0x68,0x7e,
                0x7c,0x65,0x7d,0x49,0x29,0x72,0x73,0x78,0x21,0x6e,0x5a,0x5e,0x4a,0x3e,0x71,0x2c,0x2a,0x54,0x3c,0x3a,0x63,0x4f,
                0x43,0x75,0x27,0x79,0x5b,0x35,0x70,0x48,0x6b,0x56,0x6f,0x34,0x32,0x6c,0x30,0x61,0x6d,0x7b,0x2f,0x4b,0x64,0x38,
                0x2b,0x2e,0x50,0x40,0x3f,0x55,0x33,0x37,0x25,0x77,0x24,0x26,0x74,0x6a,0x28,0x53,0x4d,0x69,0x22,0x5c,0x44,0x31,
                0x36,0x58,0x3b,0x7a,0x51,0x5f,0x52,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0
            };
            byte[] a = Encoding.ASCII.GetBytes(s ?? "");
            var res = new List<byte>();
            for (int i = 0; i < a.Length && i < 16; i++)
            {
                int p = a[i] + i;
                if (p > 126) p = 32 + p % 127;
                res.Add(p < seq.Length ? seq[p] : (byte)0);
            }
            return res.ToArray();
        }

        // ---- password della radio custodita come le chiavi dell'abbinamento (DPAPI, Portachiavi, file cifrato)
        private const string SecretId = "icom-lan";

        public static string LoadPassword()
        {
            var b = KeyStore.LoadMaster(SecretId);
            if (b == null || b[0] > 31) return "";
            return Encoding.UTF8.GetString(b, 1, b[0]);
        }

        public static void SavePassword(string pass)
        {
            var raw = Encoding.UTF8.GetBytes(pass ?? "");
            if (raw.Length == 0) { KeyStore.DeleteMaster(SecretId); return; }
            var b = new byte[32];
            int n = Math.Min(raw.Length, 31);
            b[0] = (byte)n;
            Array.Copy(raw, 0, b, 1, n);
            KeyStore.SaveMaster(b, SecretId);
        }
    }

    internal enum IcomStreamKind { Control, Civ, Audio }

    /// <summary>Parte comune dei tre flussi: numeri di sequenza, ritrasmissioni chieste dalla radio, ping.</summary>
    internal abstract class IcomStreamBase
    {
        protected const int ControlSize = 0x10, PingSize = 0x15, OpenCloseSize = 0x16, TokenSize = 0x40, StatusSize = 0x50,
            LoginResponseSize = 0x60, LoginSize = 0x80, ConnInfoSize = 0x90, CapabilitiesSize = 0x42, RadioCapSize = 0x66;

        protected readonly UdpClient Udp;
        protected readonly IPEndPoint Remote;
        protected readonly uint MyId;
        protected uint RemoteId;
        // 0.5.2: i pacchetti numerati partono da 1 (come MSHV-IC8TEM e lo splitter dell'IC-7300MK2). Con 0 la radio
        // crede che il contatore abbia fatto il giro, chiede di nuovo i pacchetti 65409-65535 e non risponde all'accesso.
        private ushort _sendSeq = 1, _pingSeq;
        private readonly Dictionary<ushort, byte[]> _txBuf = new();
        private readonly Queue<ushort> _txOrder = new();
        private readonly object _sendLock = new();
        protected readonly Stopwatch Clock = Stopwatch.StartNew();
        protected long LastTracked, LastReceived;
        protected volatile bool Closed;

        protected IcomStreamBase(IPAddress local, IPAddress radio, int port, UdpClient? sock)
        {
            Udp = sock ?? new UdpClient(new IPEndPoint(IPAddress.Any, 0));
            Remote = new IPEndPoint(radio, port);
            int lport = ((IPEndPoint)Udp.Client.LocalEndPoint!).Port;
            byte[] a = local.GetAddressBytes();
            MyId = (uint)(a[2] << 24 | a[3] << 16 | (lport & 0xffff));
        }

        protected void Raw(byte[] d)
        {
            if (Closed) return;
            try { lock (_sendLock) Udp.Send(d, d.Length, Remote); } catch { }
        }

        protected static byte[] Header(int len, ushort type, ushort seq, uint sent, uint rcvd)
        {
            var p = new byte[len];
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(0), (uint)len);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(4), type);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(6), seq);
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(8), sent);
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(12), rcvd);
            return p;
        }

        public void SendControl(bool tracked, byte type, ushort seq)
        {
            var p = Header(ControlSize, type, seq, MyId, RemoteId);
            if (tracked) SendTracked(p); else Raw(p);
        }

        protected void SendTracked(byte[] d)
        {
            lock (_sendLock)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(6), _sendSeq);
                if (_sendSeq == 0) { _txBuf.Clear(); _txOrder.Clear(); }
                _txBuf[_sendSeq] = d;
                _txOrder.Enqueue(_sendSeq);
                while (_txOrder.Count > 500) _txBuf.Remove(_txOrder.Dequeue());
                _sendSeq++;
                LastTracked = Clock.ElapsedMilliseconds;
                if (!Closed) { try { Udp.Send(d, d.Length, Remote); } catch { } }
            }
        }

        protected void SendPing()
        {
            var p = Header(PingSize, 0x07, _pingSeq, MyId, RemoteId);
            p[0x10] = 0;
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(0x11), (uint)DateTime.Now.TimeOfDay.TotalMilliseconds);
            Raw(p);
        }

        /// <summary>Gestione comune: ritrasmissioni, ping, «I am here». Restituisce false se il pacchetto è già consumato.</summary>
        protected bool HandleBase(byte[] r)
        {
            if (r.Length < ControlSize) return false;
            LastReceived = Clock.ElapsedMilliseconds;
            ushort type = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(4));
            ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6));
            if (type == 0x01)
            {
                // la radio chiede di nuovo uno o più pacchetti
                var seqs = new List<ushort>();
                if (r.Length == ControlSize) seqs.Add(seq);
                else
                    // coppie «da, a» di 4 byte (MSHV-IC8TEM, lo splitter dell'IC-7300MK2); al massimo 10 pacchetti
                    for (int i = ControlSize; i + 3 < r.Length && seqs.Count < 10; i += 4)
                    {
                        ushort a = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(i)), b = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(i + 2));
                        if (a == 0 && b == 0) continue;
                        for (int n = 0; n <= ((b - a) & 0xFFFF) && seqs.Count < 10; n++) seqs.Add((ushort)(a + n));
                    }
                DebugLog.Write("ICOM", $"{GetType().Name[4..]} la radio chiede di nuovo {seqs.Count} pacchetti: {string.Join(",", seqs.Distinct().Take(12))}");
                foreach (var s in seqs.Distinct())
                {
                    byte[]? d;
                    lock (_sendLock) _txBuf.TryGetValue(s, out d);
                    if (d != null) Raw(d); else SendControl(false, 0x00, s);
                }
                return false;
            }
            if (r.Length == ControlSize && type == 0x04)
            {
                // «I am here»: la radio dà il suo identificativo, si chiede «are you ready»
                RemoteId = BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8));
                OnIAmHere();
                SendControl(false, 0x06, 0x01);
                return false;
            }
            if (r.Length == PingSize && type == 0x07)
            {
                if (r[0x10] == 0x00)
                {
                    var p = Header(PingSize, 0x07, seq, MyId, RemoteId);
                    p[0x10] = 0x01;
                    Array.Copy(r, 0x11, p, 0x11, 4);
                    Raw(p);
                }
                else if (seq == _pingSeq) _pingSeq++;
                return false;
            }
            return true;
        }

        protected virtual void OnIAmHere() { }

        public virtual void Close()
        {
            if (Closed) return;
            SendControl(false, 0x05, 0);
            Closed = true;
            try { Udp.Dispose(); } catch { }
        }
    }

    /// <summary>Flusso di controllo: accesso con nome e password, gettone rinnovato ogni minuto, richiesta dei flussi.</summary>
    internal sealed class IcomControlStream : IcomStreamBase
    {
        private readonly IcomLanLink _link;
        private readonly string _user, _pass;
        private bool _hereReceived, _authenticated, _streamOpen, _radioSelected, _loginSent;
        // 0.5.1: sequenza di MSHV-IC8TEM (provata sull'IC-7300MK2): conferma e rinnovo del gettone subito dopo
        // l'accesso, richiesta dei flussi solo dopo la risposta al rinnovo, flussi aperti alla concessione (144 byte)
        private bool _renewAcked, _requested, _granted;
        private int _statusCivPort, _statusAudioPort;
        private long _requestedAt;
        private volatile string? _fatal;
        private ushort _authSeq = 0, _tokRequest;   // 0.5.1: da 0 come MSHV-IC8TEM
        private uint _token;
        private readonly List<byte[]> _radios = new();
        private int _sel = -1;
        private byte[] _radioCap = Array.Empty<byte>();
        private UdpClient? _civSock, _audioSock;
        private long _lastToken;
        private readonly TaskCompletionSource<bool> _done = new();

        public IcomControlStream(IcomLanLink link, IPAddress local, IPAddress radio, int port, string user, string pass)
            : base(local, radio, port, null)
        {
            _link = link; _user = user; _pass = pass;
        }

        public async Task RunAsync(CancellationToken ct)
        {
            using var reg = ct.Register(() => _done.TrySetResult(true));
            _ = Task.Run(() => ReceiveLoopAsync(ct));
            long lastAyt = -1000, lastPing = 0;
            while (!ct.IsCancellationRequested && !_done.Task.IsCompleted)
            {
                long now = Clock.ElapsedMilliseconds;
                if (!_hereReceived)
                {
                    if (now - lastAyt >= 500) { SendControl(false, 0x03, 0); lastAyt = now; }
                    if (now > 15000) throw new Exception("la radio non risponde (accesa? rete attiva nel menu? indirizzo e porta giusti?)");
                }
                else
                {
                    if (now - lastPing >= 500) { SendPing(); lastPing = now; }
                    if (now - LastTracked >= 100) SendControl(true, 0x00, 0);   // pacchetto «idle»
                    if (_authenticated && now - _lastToken >= 60000) { SendToken(0x05); _lastToken = now; }
                    if (now - LastReceived > 15000) throw new Exception("la radio non risponde più");
                    if (_fatal != null) throw new Exception(_fatal);
                    if (_requested && !_granted && now - _requestedAt > 3000)
                    {
                        DebugLog.Write("ICOM", "nessuna concessione dei flussi in 3 s: ripeto la richiesta");
                        _requestedAt = now;
                        SendRequestStream();
                    }
                }
                try { await Task.Delay(50, ct); } catch { break; }
            }
        }

        public void Shutdown()
        {
            if (_authenticated) { try { SendToken(0x01); } catch { } }
            Thread.Sleep(50);
            Close();
            _done.TrySetResult(true);
        }

        protected override void OnIAmHere()
        {
            if (_hereReceived) return;
            _hereReceived = true;
            _link.OnStatus("la radio risponde, accesso in corso…");
        }

        private async Task ReceiveLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && !Closed)
            {
                UdpReceiveResult res;
                try { res = await Udp.ReceiveAsync(ct); }
                catch { break; }
                try { Handle(res.Buffer); } catch (Exception ex) { SessionLog.Write("ICOM LAN pacchetto non valido: " + ex.Message); }
            }
        }

        private void Handle(byte[] r)
        {
            if (r.Length != ControlSize && r.Length != PingSize)
                DebugLog.Write("ICOM", $"controllo ← {r.Length} byte tipo {BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(4)):X2}: {DebugLog.Hex(r, 160)}");
            else if (r.Length == ControlSize && r[4] != 0x00)
                DebugLog.Write("ICOM", $"controllo ← tipo {r[4]:X2} (3 ci sei, 4 eccomi, 5 chiudo, 6 pronto) seq {BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))}");
            if (!HandleBase(r)) return;
            ushort type = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(4));
            switch (r.Length)
            {
                case ControlSize:
                    if (type == 0x06 && !_loginSent) { _loginSent = true; SendLogin(); }   // «I am ready»
                    else if (type == 0x05) _link.OnStatus("la radio ha chiuso il collegamento");
                    break;
                case TokenSize:
                    if (r[0x15] == 0x05 && r[0x14] == 0x02 && type != 0x01)
                    {
                        uint resp = BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(0x30));
                        bool initial = !_renewAcked;
                        DebugLog.Write("ICOM", $"risposta al rinnovo del gettone: {resp:X8}{(initial ? " (primo rinnovo)" : "")}");
                        if (resp == 0 || (initial && resp == 0xffffffff))
                        {
                            // al primo rinnovo la radio può dare un gettone nuovo: si adotta (come MSHV)
                            _tokRequest = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(0x1a));
                            _token = BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(0x1c));
                            _renewAcked = true;
                            _authenticated = true;
                            RequestStreamIfReady();
                        }
                        else _fatal = "la radio ha rifiutato il rinnovo dell'accesso: mi ricollego";
                    }
                    break;
                case StatusSize:
                    if (type == 0x01) break;
                    {
                        uint err = BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(0x30));
                        byte disc = r[0x40];
                        int civPort = BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(0x42));
                        int audioPort = BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(0x46));
                        DebugLog.Write("ICOM", $"stato: errore {err:X8}, chiusura {disc}, porte CI-V {civPort} audio {audioPort}");
                        if (civPort > 0 && audioPort > 0) { _statusCivPort = civPort; _statusAudioPort = audioPort; }
                        if (err == 0xffffffff && !_granted) _fatal = "accesso rifiutato dalla radio (sessione precedente ancora aperta?): mi ricollego";
                        else if (err == 0 && disc == 0x01)
                        {
                            _link.OnStatus("la radio ha chiuso i flussi di CI-V e audio");
                            _link.CloseStreams();
                            _streamOpen = false;
                            _fatal = "la radio ha chiuso la sessione: mi ricollego";
                        }
                        else if (_granted && !_streamOpen) OpenStreamsNow();
                    }
                    break;
                case LoginResponseSize:
                    if (type == 0x01) break;
                    {
                        if (_authenticated || _renewAcked) break;
                        if (BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(0x1a)) != _tokRequest) { DebugLog.Write("ICOM", "risposta all'accesso con un altro identificativo: ignorata"); break; }
                        uint err = BinaryPrimitives.ReadUInt32BigEndian(r.AsSpan(0x30));
                        DebugLog.Write("ICOM", $"risposta all'accesso: errore {err:X8}");
                        if (err != 0) { _link.OnStatus("nome utente o password della radio sbagliati"); _fatal = "accesso rifiutato (nome utente o password): riprovo"; break; }
                        _token = BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(0x1c));
                        // conferma e subito il primo rinnovo, come MSHV-IC8TEM: i flussi si chiedono alla risposta al rinnovo
                        SendToken(0x02);
                        SendToken(0x05);
                        _lastToken = Clock.ElapsedMilliseconds;
                        _link.OnStatus("accesso riuscito");
                    }
                    break;
                case ConnInfoSize:
                    {
                        if (type == 0x01) break;
                        // 144 byte: risposta alla richiesta dei flussi. 0x14=3, 0x15=0, identificativo della radio a 0x20,
                        // 0x60=1 concessi (MSHV-IC8TEM, IC7300MK2 LAN Splitter)
                        bool same = _radioCap.Length >= 16 && r.AsSpan(0x20, 16).SequenceEqual(_radioCap.AsSpan(0, 16));
                        DebugLog.Write("ICOM", $"risposta ai flussi: {r[0x14]:X2}/{r[0x15]:X2}, stessa radio {same}, concessi {r[0x60]}, computer «{CStr(r, 0x64, 16)}»");
                        if (r[0x14] == 0x03 && r[0x15] == 0x00 && same && r[0x60] == 1 && !_granted)
                        {
                            _granted = true;
                            _tokRequest = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(0x1a));
                            _token = BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(0x1c));
                            _link.OnStatus("la radio concede CI-V e audio, apertura dei flussi…");
                            OpenStreamsNow();
                        }
                        else if (_streamOpen && r[0x14] == 0x03 && r[0x15] == 0x00 && same && r[0x60] == 0)
                            _fatal = "la radio ha tolto CI-V e audio (un altro programma?): mi ricollego";
                        else if (!_granted && r[0x60] != 0 && !same)
                        {
                            string computer = CStr(r, 0x64, 16);
                            if (computer.Length > 0) _link.OnStatus($"la radio è in uso da {computer}");
                        }
                    }
                    break;
                default:
                    if (type == 0x01 || r.Length < CapabilitiesSize || (r.Length - CapabilitiesSize) % RadioCapSize != 0) break;
                    _radios.Clear();
                    for (int f = CapabilitiesSize; f + RadioCapSize <= r.Length; f += RadioCapSize) _radios.Add(r.AsSpan(f, RadioCapSize).ToArray());
                    foreach (var cap in _radios)
                        SessionLog.Write($"ICOM LAN radio annunciata: {CStr(cap, 0x10, 32)} · audio {CStr(cap, 0x30, 32)} · CI-V {cap[0x52]:X2}"
                            + $" · frequenze RX {BinaryPrimitives.ReadUInt16LittleEndian(cap.AsSpan(0x53)):X4}h TX {BinaryPrimitives.ReadUInt16LittleEndian(cap.AsSpan(0x55)):X4}h");
                    if (_radios.Count > 0)
                    {
                        int pick = PickRadio();
                        _link.OnRadioName(CStr(_radios[pick], 0x10, 32));
                        SelectRadio(pick);
                        RequestStreamIfReady();
                    }
                    break;
            }
        }

        private static string CStr(byte[] b, int off, int len)
        {
            int end = off;
            while (end < off + len && end < b.Length && b[end] != 0) end++;
            return Encoding.ASCII.GetString(b, off, end - off).Trim();
        }

        private static string CompName()
        {
            string n = Environment.MachineName;
            return (n.Length > 8 ? n[..8] : n) + "-iptrx";
        }

        private void SendLogin()
        {
            DebugLog.Write("ICOM", $"controllo → accesso utente «{_user}» ({_user.Length} caratteri), password di {_pass.Length} caratteri, computer «{CompName()}»");
            _tokRequest = (ushort)Random.Shared.Next(1, 65535);
            var p = Header(LoginSize, 0, 0, MyId, RemoteId);
            BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(0x10), LoginSize - 0x10);
            p[0x14] = 0x01; p[0x15] = 0x00;
            BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(0x16), _authSeq++);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(0x1a), _tokRequest);
            var u = IcomLanLink.Passcode(_user); Array.Copy(u, 0, p, 0x40, Math.Min(16, u.Length));
            var w = IcomLanLink.Passcode(_pass); Array.Copy(w, 0, p, 0x50, Math.Min(16, w.Length));
            var c = Encoding.ASCII.GetBytes(CompName()); Array.Copy(c, 0, p, 0x60, Math.Min(16, c.Length));
            SendTracked(p);
        }

        private void SendToken(byte magic)
        {
            DebugLog.Write("ICOM", $"controllo → token tipo {magic:X2} (2 conferma, 5 rinnovo, 1 rilascio) gettone {_token:X8}");
            var p = Header(TokenSize, 0, 0, MyId, RemoteId);
            BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(0x10), TokenSize - 0x10);
            p[0x14] = 0x01; p[0x15] = magic;
            BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(0x16), _authSeq++);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(0x1a), _tokRequest);
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(0x1c), _token);
            BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(0x24), 0x0798);
            SendTracked(p);
        }

        private void RequestStreamIfReady()
        {
            if (!_radioSelected && _radios.Count >= 1) SelectRadio(PickRadio());
            if (!_radioSelected || !_renewAcked || _requested || _streamOpen) return;
            _requested = true;
            _requestedAt = Clock.ElapsedMilliseconds;
            SendRequestStream();
        }

        /// <summary>Flussi concessi: CI-V e audio sulle porte dello stato, o su quelle dopo la porta di controllo (50002, 50003).</summary>
        private void OpenStreamsNow()
        {
            if (_streamOpen || _civSock == null || _audioSock == null) return;
            int civPort = _statusCivPort > 0 ? _statusCivPort : Remote.Port + 1;
            int audioPort = _statusAudioPort > 0 ? _statusAudioPort : Remote.Port + 2;
            _streamOpen = true;
            _link.OpenStreams(_civSock, _audioSock, civPort, audioPort);
            _link.OnStatus($"collegato a {_link.RadioName} (CI-V {civPort}, audio {audioPort})");
        }

        /// <summary>
        /// Con più radio annunciate (un server RS-BA1 o uno «splitter» con più apparati) si sceglie quella del
        /// profilo impostato, per nome o indirizzo CI-V; altrimenti la prima, come fa Hamlib (net_radio_index -1).
        /// </summary>
        private int PickRadio()
        {
            if (_sel >= 0 && _sel < _radios.Count) return _sel;
            var want = IcomRadioProfiles.ByKey(_link.PreferredModel);
            if (want != null)
            {
                for (int i = 0; i < _radios.Count; i++)
                    if (_radios[i][0x52] == want.CivAddr || IcomRadioProfiles.ByRadioName(CStr(_radios[i], 0x10, 32)) == want) return _sel = i;
                if (_radios.Count > 1) SessionLog.Write($"ICOM LAN nessuna delle {_radios.Count} radio annunciate è un {want.Key}: uso la prima");
            }
            return _sel = 0;
        }

        private void SelectRadio(int i)
        {
            if (i >= _radios.Count || _streamOpen) return;
            _radioCap = _radios[i];
            {
                byte civ = _radioCap[0x52];
                string name = CStr(_radioCap, 0x10, 32);
                var prof = IcomRadioProfiles.Detect(name, 0, civ) ?? IcomRadioProfiles.ByKey(_link.PreferredModel);
                ushort rxBits = BinaryPrimitives.ReadUInt16LittleEndian(_radioCap.AsSpan(0x53));
                _link.OnRadioChosen(name, civ, IcomRadioProfiles.RateFromBitmap(rxBits, prof?.PreferredRate ?? 48000));
            }
            _civSock ??= new UdpClient(new IPEndPoint(IPAddress.Any, 0));
            _audioSock ??= new UdpClient(new IPEndPoint(IPAddress.Any, 0));
            _radioSelected = true;
        }

        private void SendRequestStream()
        {
            if (_radioCap.Length < RadioCapSize || _civSock == null || _audioSock == null) return;
            var p = Header(ConnInfoSize, 0, 0, MyId, RemoteId);
            BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(0x10), ConnInfoSize - 0x10);
            p[0x14] = 0x01; p[0x15] = 0x03;
            // identificativo della radio: sempre tutti i 16 byte (MSHV-IC8TEM e lo splitter dell'IC-7300MK2;
            // la variante di wfview con 0x8010 a 0x27 non va con l'MK2)
            Array.Copy(_radioCap, 0x00, p, 0x20, 16);
            BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(0x16), _authSeq++);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(0x1a), _tokRequest);
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(0x1c), _token);
            Array.Copy(_radioCap, 0x10, p, 0x40, 32);                       // nome della radio
            var u = IcomLanLink.Passcode(_user); Array.Copy(u, 0, p, 0x60, Math.Min(16, u.Length));
            // 0x55: frequenze ammesse in trasmissione (0 = la radio non riceve audio dalla rete)
            ushort txRates = BinaryPrimitives.ReadUInt16LittleEndian(_radioCap.AsSpan(0x55));
            bool tx = txRates != 0;
            int rate = _link.WireRate;
            p[0x70] = 1;                                                     // ricezione
            p[0x71] = (byte)(tx ? 1 : 0);                                    // trasmissione
            p[0x72] = 0x04;                                                  // LPCM 16 bit mono in ricezione
            p[0x73] = (byte)(tx ? 0x04 : 0);                                 // e in trasmissione
            BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(0x74), (uint)rate);
            BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(0x78), (uint)(tx ? rate : 0));
            BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(0x7c), (uint)((IPEndPoint)_civSock.Client.LocalEndPoint!).Port);
            BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(0x80), (uint)((IPEndPoint)_audioSock.Client.LocalEndPoint!).Port);
            BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(0x84), 150);    // buffer di trasmissione della radio (ms)
            p[0x88] = 1;
            DebugLog.Write("ICOM", $"controllo → richiesta flussi: RX LPCM16 {rate} Hz, TX {(tx ? rate + " Hz" : "no")}, porte locali CI-V {((IPEndPoint)_civSock.Client.LocalEndPoint!).Port} audio {((IPEndPoint)_audioSock.Client.LocalEndPoint!).Port}: {DebugLog.Hex(p, 160)}");
            SendTracked(p);
        }

        public override void Close()
        {
            base.Close();
            try { _civSock?.Dispose(); } catch { }
            try { _audioSock?.Dispose(); } catch { }
        }
    }

    /// <summary>Flusso del CI-V o dell'audio.</summary>
    internal sealed class IcomDataStream : IcomStreamBase
    {
        private readonly IcomStreamKind _kind;
        private readonly IcomLanLink _link;
        private ushort _seqB;          // numerazione interna (big endian) di CI-V e audio
        private bool _here, _civStarted;
        public bool Ready { get; private set; }
        private readonly List<short> _txPending = new();
        private readonly object _txLock = new();
        // 0.5.0: pacchetti già visti (la radio ripete i pacchetti; una risposta CI-V doppia sembrerebbe la risposta
        // al comando successivo) e ordine dell'audio (un pacchetto arrivato in ritardo non si suona fuori posto)
        private readonly HashSet<ushort> _seen = new();
        private readonly Queue<ushort> _seenOrder = new();
        private int _lastAudioSeq = -1;
        public long Duplicates, Late, Foreign, CivIn, CivOut, AudioIn, AudioOut;

        public IcomDataStream(IcomStreamKind kind, IPAddress local, IPAddress radio, int port, UdpClient sock, IcomLanLink link)
            : base(local, radio, port, sock)
        {
            _kind = kind; _link = link;
        }

        public void Start(CancellationToken ct)
        {
            _ = Task.Run(() => ReceiveLoopAsync(ct));
            _ = Task.Run(() => TimerLoopAsync(ct));
        }

        protected override void OnIAmHere() => _here = true;

        private async Task TimerLoopAsync(CancellationToken ct)
        {
            long lastAyt = -1000, lastPing = 0, lastOpen = 0, lastStats = 0;
            while (!ct.IsCancellationRequested && !Closed)
            {
                long now = Clock.ElapsedMilliseconds;
                if (now - lastStats >= 10000)
                {
                    lastStats = now;
                    DebugLog.Write("ICOM", _kind == IcomStreamKind.Civ
                        ? $"statistiche CI-V: ricevuti {CivIn}, inviati {CivOut}, doppioni {Duplicates}, di altre sessioni {Foreign}, pronto {Ready}"
                        : $"statistiche audio: pacchetti ricevuti {AudioIn}, inviati {AudioOut}, doppioni {Duplicates}, in ritardo {Late}, di altre sessioni {Foreign}, pronto {Ready}");
                }
                if (!_here) { if (now - lastAyt >= 500) { SendControl(false, 0x03, 0); lastAyt = now; } }
                else
                {
                    if (now - lastPing >= 500) { SendPing(); lastPing = now; }
                    if (_kind == IcomStreamKind.Civ)
                    {
                        if (now - LastTracked >= 100) SendControl(true, 0x00, 0);
                        // nessun dato CI-V da 2 s (o non ancora partito): si chiede di nuovo l'apertura
                        if (_civStarted && (now - LastReceived > 2000 || !Ready) && now - lastOpen >= 500) { SendOpenClose(false); lastOpen = now; }
                    }
                }
                try { await Task.Delay(50, ct); } catch { break; }
            }
        }

        private async Task ReceiveLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && !Closed)
            {
                UdpReceiveResult res;
                try { res = await Udp.ReceiveAsync(ct); }
                catch { break; }
                try { Handle(res.Buffer); } catch { }
            }
        }

        private void Handle(byte[] r)
        {
            // pacchetto per un altro programma (la radio può ancora servire la sessione precedente): si ignora
            if (r.Length >= ControlSize && RemoteId != 0)
            {
                uint to = BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(12));
                if (to != 0 && to != MyId) { Foreign++; return; }
            }
            if (!HandleBase(r)) return;
            ushort type = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(4));
            if (r.Length == ControlSize)
            {
                if (type == 0x04 || type == 0x06) DebugLog.Write("ICOM", $"flusso {_kind}: ← tipo {type:X2} (4 eccomi, 6 pronto)");
                if (type == 0x06 && _kind == IcomStreamKind.Civ)
                {
                    RemoteId = BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8));
                    _civStarted = true;
                    SendOpenClose(false);
                    // 0.5.3: pronto appena la radio risponde «pronto», come MSHV-IC8TEM. Prima si aspettavano dati CI-V,
                    // ma la radio non ne manda finché non riceve un comando, e rigctld (che i comandi li manda) partiva
                    // solo a flusso pronto: un'attesa reciproca, CAT mai partito.
                    if (!Ready) { Ready = true; DebugLog.Write("ICOM", "flusso CI-V pronto (seriale aperta)"); }
                }
                else if (type == 0x06 && _kind == IcomStreamKind.Audio) Ready = true;
                return;
            }
            if (type == 0x01) return;
            if (_kind == IcomStreamKind.Civ)
            {
                if (r.Length <= 0x15) return;
                int datalen = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(0x11));
                uint len = BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(0));
                if ((ushort)(datalen + 0x15) != (ushort)len) return;
                Ready = true;
                if (!FirstTime(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))) { Duplicates++; return; }
                CivIn++;
                if (DebugLog.Enabled && !(datalen > 6 && r[0x15 + 4] == 0x27 && r[0x15 + 5] == 0x00))
                    DebugLog.Write("ICOM", "CI-V ← " + DebugLog.Hex(r.AsSpan(0x15), 64));
                _link.OnCiv(r.AsSpan(0x15).ToArray());
            }
            else
            {
                uint len = BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(0));
                if (len < 0x20 || r.Length <= 0x18) return;
                Ready = true;
                // in ordine: un doppione o un pacchetto più vecchio dell'ultimo suonato si scarta (come Hamlib con net_rx_latency=0)
                ushort aseq = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6));
                if (_lastAudioSeq >= 0)
                {
                    int gap = (aseq - _lastAudioSeq) & 0xFFFF;
                    if (gap == 0) { Duplicates++; return; }
                    if (gap > 0x8000) { Late++; return; }
                }
                _lastAudioSeq = aseq;
                AudioIn++;
                int n = (r.Length - 0x18) / 2;
                var pcm = new short[n];
                for (int i = 0; i < n; i++) pcm[i] = BinaryPrimitives.ReadInt16LittleEndian(r.AsSpan(0x18 + 2 * i));
                _link.OnAudio(pcm);
            }
        }

        private void SendOpenClose(bool close)
        {
            var p = Header(OpenCloseSize, 0, 0, MyId, RemoteId);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(0x10), 0x01c0);
            BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(0x13), _seqB++);
            p[0x15] = (byte)(close ? 0x00 : 0x05);
            DebugLog.Write("ICOM", "CI-V → " + (close ? "chiusura" : "apertura") + " della seriale");   // 5 come MSHV-IC8TEM e lo splitter dell'IC-7300MK2
            SendTracked(p);
        }

        public void SendCiv(byte[] d)
        {
            if (_kind != IcomStreamKind.Civ || Closed || d.Length == 0) return;
            CivOut++;
            DebugLog.Write("ICOM", "CI-V → " + DebugLog.Hex(d, 64));
            var p = Header(0x15 + d.Length, 0, 0, MyId, RemoteId);
            p[0x10] = 0xc1;
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(0x11), (ushort)d.Length);
            BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(0x13), _seqB++);
            Array.Copy(d, 0, p, 0x15, d.Length);
            SendTracked(p);
        }

        private bool FirstTime(ushort seq)
        {
            if (!_seen.Add(seq)) return false;
            _seenOrder.Enqueue(seq);
            while (_seenOrder.Count > 256) _seen.Remove(_seenOrder.Dequeue());
            return true;
        }

        /// <summary>Byte massimi di audio in un pacchetto: la radio e RS-BA1 dividono la trama da 20 ms in pezzi da 1364.</summary>
        private const int MaxAudioPayload = 1364;

        /// <summary>
        /// Audio verso la radio a trame da 20 ms come fa RS-BA1: a 48 kHz 960 campioni (1920 byte) in due pacchetti
        /// da 1364 e 556 byte; a 8 kHz 160 campioni in un pacchetto solo.
        /// </summary>
        public void SendAudio(short[] pcm, int rate)
        {
            if (_kind != IcomStreamKind.Audio || Closed || !_here) return;
            int per = Math.Max(1, rate / 50);
            lock (_txLock)
            {
                _txPending.AddRange(pcm);
                while (_txPending.Count >= per)
                {
                    int bytes = per * 2;
                    for (int off = 0; off < bytes; off += MaxAudioPayload)
                    {
                        int n = Math.Min(MaxAudioPayload, bytes - off);
                        var p = Header(0x18 + n, 0, 0, MyId, RemoteId);
                        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(0x10), 0x0080);
                        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(0x12), _seqB++);
                        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(0x16), (ushort)n);
                        for (int i = 0; i < n / 2; i++) BinaryPrimitives.WriteInt16LittleEndian(p.AsSpan(0x18 + 2 * i), _txPending[off / 2 + i]);
                        SendTracked(p);
                        AudioOut++;
                    }
                    _txPending.RemoveRange(0, per);
                }
                // mai più di mezzo secondo in coda (se la radio si ferma non si accumula ritardo)
                if (_txPending.Count > rate / 2) _txPending.RemoveRange(0, _txPending.Count - rate / 2);
            }
        }

        public override void Close()
        {
            if (Closed) return;
            if (_kind == IcomStreamKind.Civ && _civStarted) { try { SendOpenClose(true); } catch { } }
            base.Close();
        }
    }

    /// <summary>
    /// Ricampionatore a fattore intero (0.5.0) tra la frequenza del cavo di rete (48 kHz) e quella del programma
    /// (8 kHz): filtro FIR a fase lineare (seno cardinale con finestra di Blackman, taglio a 3,5 kHz, 24 prese
    /// per ogni passo del fattore), in decimazione e, a fasi separate, in interpolazione.
    /// </summary>
    internal sealed class IntResampler
    {
        private readonly int _f, _n, _l;
        private readonly float[] _h, _dBuf, _iBuf;
        private int _dPos, _dCount, _iPos;

        public IntResampler(int factor)
        {
            _f = Math.Max(1, factor);
            if (_f == 1) { _h = _dBuf = _iBuf = Array.Empty<float>(); return; }
            _n = 24 * _f + 1;
            _h = new float[_n];
            double fc = 3500.0 / (_f * (double)IcomLanLink.Rate);
            double sum = 0;
            for (int i = 0; i < _n; i++)
            {
                double x = i - (_n - 1) / 2.0;
                double sinc = x == 0 ? 2 * fc : Math.Sin(2 * Math.PI * fc * x) / (Math.PI * x);
                double w = 0.42 - 0.5 * Math.Cos(2 * Math.PI * i / (_n - 1)) + 0.08 * Math.Cos(4 * Math.PI * i / (_n - 1));
                _h[i] = (float)(sinc * w);
                sum += _h[i];
            }
            for (int i = 0; i < _n; i++) _h[i] = (float)(_h[i] / sum);   // guadagno 1 in continua
            _dBuf = new float[2 * _n];
            _l = (_n + _f - 1) / _f;
            _iBuf = new float[2 * _l];
        }

        /// <summary>Dalla frequenza alta a quella bassa: un campione ogni «fattore».</summary>
        public short[] Decimate(short[] input)
        {
            if (_f == 1) return input;
            var o = new List<short>(input.Length / _f + 1);
            foreach (short v in input)
            {
                _dBuf[_dPos] = v; _dBuf[_dPos + _n] = v;
                _dPos = (_dPos + 1) % _n;
                if (++_dCount < _f) continue;
                _dCount = 0;
                float acc = 0;
                for (int i = 0; i < _n; i++) acc += _h[i] * _dBuf[_dPos + i];
                o.Add(Clip(acc));
            }
            return o.ToArray();
        }

        /// <summary>Dalla frequenza bassa a quella alta: «fattore» campioni per ognuno in ingresso.</summary>
        public short[] Interpolate(short[] input)
        {
            if (_f == 1) return input;
            var o = new short[input.Length * _f];
            int k = 0;
            foreach (short v in input)
            {
                _iBuf[_iPos] = v; _iBuf[_iPos + _l] = v;
                _iPos = (_iPos + 1) % _l;
                for (int p = 0; p < _f; p++)
                {
                    float acc = 0;
                    for (int m = 0; m < _l; m++)
                    {
                        int t = p + m * _f;
                        if (t >= _n) break;
                        acc += _h[t] * _iBuf[_iPos + _l - 1 - m];
                    }
                    o[k++] = Clip(acc * _f);
                }
            }
            return o;
        }

        private static short Clip(float v) => (short)Math.Clamp((int)MathF.Round(v), short.MinValue, short.MaxValue);
    }

    /// <summary>
    /// Ponte TCP locale per rigctld: Hamlib apre «127.0.0.1:porta» come se fosse la seriale CI-V della radio
    /// (Hamlib tratta host:porta come una porta di rete), e i byte passano dal flusso CI-V del protocollo Icom.
    /// </summary>
    public sealed class IcomCivBridge : IDisposable
    {
        private readonly LanRadioLink _link;
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private NetworkStream? _client;
        public int Port { get; }

        public IcomCivBridge(LanRadioLink link)
        {
            _link = link;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _link.CivReceived += OnCiv;
            _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }

        private void OnCiv(byte[] d)
        {
            var c = _client;
            if (c == null) return;
            try { c.Write(d, 0, d.Length); } catch { }
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient tcp;
                try { tcp = await _listener.AcceptTcpClientAsync(ct); } catch { break; }
                tcp.NoDelay = true;
                var s = tcp.GetStream();
                Interlocked.Exchange(ref _client, s)?.Dispose();
                _ = Task.Run(async () =>
                {
                    var buf = new byte[1024];
                    try
                    {
                        while (!ct.IsCancellationRequested)
                        {
                            int n = await s.ReadAsync(buf.AsMemory(0, buf.Length), ct);
                            if (n <= 0) break;
                            _link.SendCiv(buf.AsSpan(0, n).ToArray());
                        }
                    }
                    catch { }
                    Interlocked.CompareExchange(ref _client, null, s);
                    try { tcp.Dispose(); } catch { }
                }, ct);
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _link.CivReceived -= OnCiv;
            try { _listener.Stop(); } catch { }
            try { _client?.Dispose(); } catch { }
        }
    }
}
