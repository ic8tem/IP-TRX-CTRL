// Server TCI (dalla 0.5.0) per JTDX, WSJT-X improved, MSHV e gli altri programmi che parlano TCI (protocollo
// ExpertSDR 1.9): il programma digitale si collega a ws://127.0.0.1:40001 e riceve CAT e audio senza cavi virtuali.
// Stesso formato dei flussi binari del client TCI già presente (Rig/TciLink.cs): intestazione di 64 byte
// (ricevitore, frequenza, formato, codec, crc, lunghezza, tipo, canali, 8 riservati), tipo 1 audio RX,
// 2 audio TX, 3 TX_CHRONO (richiesta di audio da trasmettere).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using IpTrxCtrl.Audio;
using IpTrxCtrl.Core;

namespace IpTrxCtrl.Net
{
    /// <summary>Quello che il server TCI chiede al client: comandi della radio, PTT e audio da trasmettere.</summary>
    public interface ITciHost
    {
        RigTelemetry Telemetry { get; }
        void TciSetFreqMode(long hz, string mode);
        void TciSetVfoB(long hz);
        void TciSetSplit(bool on);
        void TciPtt(bool on);
        bool TciPttOn { get; }
        /// <summary>Audio da trasmettere: un blocco PCM 16 bit a 8 kHz (byte little endian).</summary>
        void TciTxAudio(byte[] pcm, int len);
    }

    public sealed class TciServer : IDisposable
    {
        private readonly ITciHost _host;
        private readonly int _port;
        private readonly CancellationTokenSource _cts = new();
        private TcpListener? _listener;
        private readonly List<Session> _sessions = new();

        public string Status { get; private set; } = "spento";
        public int Clients { get { lock (_sessions) return _sessions.Count; } }

        public TciServer(ITciHost host, int port)
        {
            _host = host;
            _port = port > 0 ? port : 40001;
            try
            {
                _listener = new TcpListener(IPAddress.Loopback, _port);
                _listener.Start();
                Status = $"in ascolto su ws://127.0.0.1:{_port}";
                SessionLog.Write("TCI SERVER " + Status + " (JTDX, WSJT-X improved, MSHV: CAT e audio via TCI)");
                _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
                _ = Task.Run(() => NotifyLoopAsync(_cts.Token));
            }
            catch (Exception ex)
            {
                _listener = null;
                Status = $"porta {_port} occupata ({ex.Message}): chiudi l'altro programma TCI o cambia porta";
                SessionLog.Write("TCI SERVER " + Status);
            }
        }

        // ================================================================ collegamenti

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _listener != null)
            {
                TcpClient tcp;
                try { tcp = await _listener.AcceptTcpClientAsync(ct); } catch { break; }
                tcp.NoDelay = true;
                _ = Task.Run(() => ServeAsync(tcp, ct));
            }
        }

        private async Task ServeAsync(TcpClient tcp, CancellationToken ct)
        {
            Session? s = null;
            try
            {
                var stream = tcp.GetStream();
                if (!await HandshakeAsync(stream, ct)) { tcp.Dispose(); return; }
                var ws = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(20) });
                s = new Session(this, ws, tcp.Client.RemoteEndPoint?.ToString() ?? "?");
                lock (_sessions) _sessions.Add(s);
                Status = $"ws://127.0.0.1:{_port} · {Clients} programma/i collegato/i";
                SessionLog.Write($"TCI SERVER collegato un programma da {s.Who}");
                await s.SendInitAsync();
                await s.ReceiveLoopAsync(ct);
            }
            catch (Exception ex) { DebugLog.Write("TCI", "sessione chiusa: " + ex.Message); }
            finally
            {
                if (s != null)
                {
                    lock (_sessions) _sessions.Remove(s);
                    if (s.Ptt) { s.Ptt = false; _host.TciPtt(false); }
                    SessionLog.Write($"TCI SERVER scollegato il programma da {s.Who}");
                    s.Dispose();
                }
                Status = _listener != null ? $"in ascolto su ws://127.0.0.1:{_port}" + (Clients > 0 ? $" · {Clients} collegato/i" : "") : Status;
                try { tcp.Dispose(); } catch { }
            }
        }

        /// <summary>Richiesta HTTP «Upgrade: websocket» e risposta 101 (RFC 6455).</summary>
        private static async Task<bool> HandshakeAsync(NetworkStream stream, CancellationToken ct)
        {
            var buf = new byte[8192];
            int n = 0;
            using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
            t.CancelAfter(5000);
            while (n < buf.Length)
            {
                int r = await stream.ReadAsync(buf.AsMemory(n, buf.Length - n), t.Token);
                if (r <= 0) return false;
                n += r;
                if (Encoding.ASCII.GetString(buf, 0, n).Contains("\r\n\r\n")) break;
            }
            string req = Encoding.ASCII.GetString(buf, 0, n);
            string? key = req.Split("\r\n").Select(l => l.Trim())
                .FirstOrDefault(l => l.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))?.Split(':', 2)[1].Trim();
            if (string.IsNullOrEmpty(key)) return false;
            string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            string resp = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(resp), t.Token);
            return true;
        }

        // ================================================================ stato della radio verso i programmi

        private async Task NotifyLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try { await Task.Delay(100, ct); } catch { break; }
                Session[] list;
                lock (_sessions) list = _sessions.ToArray();
                foreach (var s in list) { try { await s.NotifyChangesAsync(); } catch { } }
                foreach (var s in list) { try { await s.TxChronoTickAsync(); } catch { } }
            }
        }

        /// <summary>Audio ricevuto (8 kHz): va ai programmi che hanno chiesto «audio_start».</summary>
        public void PushRx(short[] frame, int count)
        {
            Session[] list;
            lock (_sessions) list = _sessions.ToArray();
            foreach (var s in list) s.PushRx(frame, count);
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener?.Stop(); } catch { }
            Session[] list;
            lock (_sessions) { list = _sessions.ToArray(); _sessions.Clear(); }
            foreach (var s in list) { if (s.Ptt) _host.TciPtt(false); s.Dispose(); }
        }

        // ================================================================ un programma collegato

        private sealed class Session : IDisposable
        {
            private readonly TciServer _srv;
            private readonly WebSocket _ws;
            private readonly SemaphoreSlim _sendLock = new(1, 1);
            public string Who { get; }
            public volatile bool Ptt;
            private volatile bool _audio;
            private int _rate = 48000, _channels = 2;
            private uint _format = 3;            // 0 int16, 1 int24, 2 int32, 3 float32
            private StreamResampler? _rxRs, _txRs;
            private int _rsRate;
            private readonly List<short> _txFrame = new();
            private long _lastF = -1, _lastFb = -1;
            private string _lastMod = "";
            private bool? _lastTrx, _lastSplit;
            private DateTime _nextChrono = DateTime.MinValue;
            private long _rxBlocks, _txBlocks;

            public Session(TciServer srv, WebSocket ws, string who) { _srv = srv; _ws = ws; Who = who; }

            private ITciHost H => _srv._host;

            public async Task SendInitAsync()
            {
                var t = H.Telemetry;
                long f = t.FreqHz > 0 ? t.FreqHz : 14074000;
                var lines = new List<string>
                {
                    "protocol:ExpertSDR3,1.9",
                    "device:IP-TRX-CTRL",
                    "receive_only:false",
                    "trx_count:1",
                    "channels_count:1",
                    "vfo_limits:10000,10500000000",
                    "if_limits:-48000,48000",
                    "modulations_list:AM,LSB,USB,CW,NFM,DIGL,DIGU",
                    "audio_samplerate:48000",
                    "iq_samplerate:48000",
                    "dds:0," + f.ToString(CultureInfo.InvariantCulture),
                    "if:0,0,0",
                    "vfo:0,0," + f.ToString(CultureInfo.InvariantCulture),
                    "modulation:0," + ToTci(t.Mode),
                    "rx_enable:0,true",
                    "tx_enable:0,true",
                    "trx:0," + B(t.Transmitting || Ptt),
                    "split_enable:0," + B(t.Split),
                    "ready",
                    "start",
                };
                if (t.FreqBHz > 0) lines.Insert(lines.Count - 2, "vfo:0,1," + t.FreqBHz.ToString(CultureInfo.InvariantCulture));
                foreach (var l in lines) await SendTextAsync(l + ";");
                _lastF = t.FreqHz; _lastFb = t.FreqBHz; _lastMod = ToTci(t.Mode); _lastTrx = t.Transmitting || Ptt; _lastSplit = t.Split;
            }

            public async Task ReceiveLoopAsync(CancellationToken ct)
            {
                var buf = new byte[1 << 16];
                var msg = new MemoryStream();
                while (!ct.IsCancellationRequested && _ws.State == WebSocketState.Open)
                {
                    var r = await _ws.ReceiveAsync(buf.AsMemory(), ct);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    msg.Write(buf, 0, r.Count);
                    if (!r.EndOfMessage) continue;
                    var data = msg.ToArray();
                    msg.SetLength(0);
                    if (r.MessageType == WebSocketMessageType.Text)
                        foreach (var cmd in Encoding.UTF8.GetString(data).Split(';'))
                        {
                            string c = cmd.Trim();
                            if (c.Length > 0) await OnCommandAsync(c);
                        }
                    else OnBinary(data);
                }
            }

            // ---------------------------------------------------------- comandi testuali

            private async Task OnCommandAsync(string c)
            {
                DebugLog.Write("TCI", "← " + c + ";");
                int colon = c.IndexOf(':');
                string name = (colon < 0 ? c : c[..colon]).Trim().ToLowerInvariant();
                string[] a = colon < 0 ? Array.Empty<string>() : c[(colon + 1)..].Split(',').Select(x => x.Trim()).ToArray();
                var t = H.Telemetry;
                switch (name)
                {
                    case "vfo":
                        // vfo:ricevitore,canale[,Hz]
                        if (a.Length >= 3 && long.TryParse(a[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long hz) && hz > 0)
                        {
                            if (a[1] == "1") H.TciSetVfoB(hz); else H.TciSetFreqMode(hz, "");
                            await SendTextAsync($"vfo:0,{a[1]},{hz};");
                        }
                        else if (a.Length >= 2)
                            await SendTextAsync($"vfo:0,{a[1]},{(a[1] == "1" && t.FreqBHz > 0 ? t.FreqBHz : t.FreqHz)};");
                        break;
                    case "dds":
                        if (a.Length >= 2 && long.TryParse(a[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long dds) && dds > 0) H.TciSetFreqMode(dds, "");
                        await SendTextAsync($"dds:0,{(a.Length >= 2 ? a[1] : t.FreqHz.ToString(CultureInfo.InvariantCulture))};");
                        break;
                    case "if":
                        await SendTextAsync("if:0,0,0;");
                        break;
                    case "modulation":
                        if (a.Length >= 2 && FromTci(a[1]) is { } m) { H.TciSetFreqMode(0, m); await SendTextAsync($"modulation:0,{a[1].ToUpperInvariant()};"); }
                        else await SendTextAsync($"modulation:0,{ToTci(t.Mode)};");
                        break;
                    case "trx":
                        if (a.Length >= 2)
                        {
                            bool on = IsTrue(a[1]);
                            Ptt = on;
                            if (on) _nextChrono = DateTime.UtcNow;
                            else lock (_txFrame) _txFrame.Clear();
                            H.TciPtt(on);
                            SessionLog.Write($"TCI SERVER PTT {(on ? "acceso" : "spento")} dal programma {Who}" + (a.Length >= 3 ? $" (sorgente {a[2]})" : ""));
                            await SendTextAsync($"trx:0,{B(on)};");
                            _lastTrx = on;
                        }
                        else await SendTextAsync($"trx:0,{B(t.Transmitting || Ptt)};");
                        break;
                    case "tune":
                        // la sintonia d'antenna dal programma digitale non si comanda da qui: si risponde «spento»
                        await SendTextAsync("tune:0,false;");
                        break;
                    case "split_enable":
                        if (a.Length >= 2) { bool on = IsTrue(a[1]); H.TciSetSplit(on); await SendTextAsync($"split_enable:0,{B(on)};"); _lastSplit = on; }
                        else await SendTextAsync($"split_enable:0,{B(t.Split)};");
                        break;
                    case "audio_samplerate":
                        if (a.Length >= 1 && int.TryParse(a[0], out int rate) && rate is 8000 or 12000 or 24000 or 48000) { _rate = rate; _rxRs = null; _txRs = null; }
                        await SendTextAsync($"audio_samplerate:{_rate};");
                        break;
                    case "audio_stream_sample_type":
                        if (a.Length >= 1)
                            _format = a[0].ToLowerInvariant() switch { "int16" => 0u, "int24" => 1u, "int32" => 2u, _ => 3u };
                        await SendTextAsync($"audio_stream_sample_type:{(_format switch { 0 => "int16", 1 => "int24", 2 => "int32", _ => "float32" })};");
                        break;
                    case "audio_stream_channels":
                        if (a.Length >= 1 && int.TryParse(a[0], out int ch) && ch is 1 or 2) _channels = ch;
                        await SendTextAsync($"audio_stream_channels:{_channels};");
                        break;
                    case "audio_start":
                        _audio = true;
                        SessionLog.Write($"TCI SERVER audio avviato per {Who}: {_rate} Hz, {_channels} canali, formato {_format}");
                        await SendTextAsync("audio_start:0;");
                        break;
                    case "audio_stop":
                        _audio = false;
                        await SendTextAsync("audio_stop:0;");
                        break;
                    case "rx_smeter":
                        {
                            float dbm = float.IsNaN(t.StrengthDb) ? -127f : -73f + t.StrengthDb;   // S9 = -73 dBm
                            await SendTextAsync($"rx_smeter:0,0,{dbm.ToString("0.0", CultureInfo.InvariantCulture)};");
                        }
                        break;
                    default:
                        // comandi non gestiti (drive, rit, xit, filtri…): si conferma l'impostazione così com'è
                        if (a.Length > 0) await SendTextAsync(c + ";");
                        break;
                }
            }

            /// <summary>Cambi della radio (anche dal pannello o dalla finestra principale) verso il programma.</summary>
            public async Task NotifyChangesAsync()
            {
                var t = H.Telemetry;
                if (!t.CatOk) return;
                if (t.FreqHz > 0 && t.FreqHz != _lastF) { _lastF = t.FreqHz; await SendTextAsync($"dds:0,{t.FreqHz};"); await SendTextAsync($"vfo:0,0,{t.FreqHz};"); }
                if (t.FreqBHz > 0 && t.FreqBHz != _lastFb) { _lastFb = t.FreqBHz; await SendTextAsync($"vfo:0,1,{t.FreqBHz};"); }
                string mod = ToTci(t.Mode);
                if (t.Mode.Length > 0 && mod != _lastMod) { _lastMod = mod; await SendTextAsync($"modulation:0,{mod};"); }
                bool trx = t.Transmitting || Ptt;
                if (_lastTrx != trx) { _lastTrx = trx; await SendTextAsync($"trx:0,{B(trx)};"); }
                if (_lastSplit != t.Split) { _lastSplit = t.Split; await SendTextAsync($"split_enable:0,{B(t.Split)};"); }
            }

            // ---------------------------------------------------------- audio

            public void PushRx(short[] frame, int count)
            {
                if (!_audio || Ptt || count <= 0) return;
                if (_rxRs == null || _rsRate != _rate) { _rxRs = new StreamResampler(AudioEngine.SampleRate, _rate); _rsRate = _rate; }
                var x = new float[count];
                for (int i = 0; i < count; i++) x[i] = frame[i] / 32768f;
                var y = _rxRs.Process(x, count);
                if (y.Count == 0) return;
                var d = Block(1, y.Count, _channels, _format, y.Count * _channels);
                int bps = Bytes(_format);
                for (int i = 0; i < y.Count; i++)
                    for (int c = 0; c < _channels; c++) WriteSample(d, 64 + (i * _channels + c) * bps, _format, y[i]);
                if (++_rxBlocks % 250 == 1) DebugLog.Write("TCI", $"audio RX → {Who}: blocchi {_rxBlocks}, {y.Count} campioni a {_rate} Hz, {_channels} canali, formato {_format}");
                _ = SendBinaryAsync(d);
            }

            /// <summary>In trasmissione: ogni 40 ms un TX_CHRONO chiede al programma il blocco successivo.</summary>
            public async Task TxChronoTickAsync()
            {
                if (!Ptt) return;
                var now = DateTime.UtcNow;
                if (now < _nextChrono) return;
                _nextChrono = (now - _nextChrono > TimeSpan.FromMilliseconds(200) ? now : _nextChrono) + TimeSpan.FromMilliseconds(40);
                int frames = _rate / 25;
                await SendBinaryAsync(Block(3, frames, _channels, _format, frames, withData: false));
            }

            private void OnBinary(byte[] d)
            {
                if (d.Length < 64) return;
                uint rate = U(d, 4), format = U(d, 8), type = U(d, 24), channels = U(d, 28);
                if (type != 2 || !Ptt) return;
                if (rate == 0) rate = (uint)_rate;
                if (channels != 1 && channels != 2) channels = 2;
                int bps = Bytes(format);
                if (bps == 0) return;
                int frames = (d.Length - 64) / (bps * (int)channels);
                if (frames <= 0) return;
                var mono = new float[frames];
                for (int i = 0; i < frames; i++) mono[i] = ReadSample(d, 64 + i * (int)channels * bps, format);
                if (_txRs == null) _txRs = new StreamResampler((int)rate, AudioEngine.SampleRate);
                var y = _txRs.Process(mono, frames);
                if (++_txBlocks % 100 == 1) DebugLog.Write("TCI", $"audio TX ← {Who}: blocchi {_txBlocks}, {frames} campioni a {rate} Hz, formato {format}");
                var ready = new List<byte[]>();
                lock (_txFrame)
                {
                    foreach (float v in y) _txFrame.Add((short)Math.Clamp((int)(v * 32767f), short.MinValue, short.MaxValue));
                    while (_txFrame.Count >= AudioEngine.FrameSamples)
                    {
                        var b = new byte[AudioEngine.FrameSamples * 2];
                        for (int i = 0; i < AudioEngine.FrameSamples; i++) { short s = _txFrame[i]; b[2 * i] = (byte)s; b[2 * i + 1] = (byte)(s >> 8); }
                        _txFrame.RemoveRange(0, AudioEngine.FrameSamples);
                        ready.Add(b);
                    }
                }
                foreach (var b in ready) H.TciTxAudio(b, b.Length);
            }

            private static byte[] Block(uint type, int frames, int channels, uint format, int length, bool withData = true)
            {
                var d = new byte[64 + (withData ? frames * channels * Bytes(format) : 0)];
                void W(int idx, uint v) => BitConverter.TryWriteBytes(d.AsSpan(idx * 4), v);
                W(0, 0); W(1, 0); W(2, format); W(3, 0); W(4, 0); W(5, (uint)length); W(6, type); W(7, (uint)channels);
                return d;
            }

            private async Task SendTextAsync(string text)
            {
                DebugLog.Write("TCI", "→ " + text);
                await SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text);
            }

            private async Task SendBinaryAsync(byte[] d)
            {
                // frequenza nell'intestazione: quella concordata con il programma
                BitConverter.TryWriteBytes(d.AsSpan(4), (uint)_rate);
                await SendAsync(d, WebSocketMessageType.Binary);
            }

            private async Task SendAsync(byte[] d, WebSocketMessageType type)
            {
                if (_ws.State != WebSocketState.Open) return;
                await _sendLock.WaitAsync();
                try { await _ws.SendAsync(d, type, true, CancellationToken.None); }
                catch { }
                finally { _sendLock.Release(); }
            }

            public void Dispose()
            {
                try { _ws.Abort(); } catch { }
                try { _ws.Dispose(); } catch { }
            }
        }

        // ================================================================ utilità

        private static uint U(byte[] d, int o) => BitConverter.ToUInt32(d, o);
        private static int Bytes(uint format) => format switch { 0 => 2, 1 => 3, 2 => 4, 3 => 4, _ => 0 };
        private static string B(bool b) => b ? "true" : "false";
        private static bool IsTrue(string s) => s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1";

        private static float ReadSample(byte[] d, int o, uint format) => format switch
        {
            0 => BitConverter.ToInt16(d, o) / 32768f,
            1 => ((d[o] | (d[o + 1] << 8) | (d[o + 2] << 16)) << 8 >> 8) / 8388608f,
            2 => BitConverter.ToInt32(d, o) / 2147483648f,
            _ => BitConverter.ToSingle(d, o)
        };

        private static void WriteSample(byte[] d, int o, uint format, float v)
        {
            v = Math.Clamp(v, -1f, 1f);
            switch (format)
            {
                case 0: BitConverter.TryWriteBytes(d.AsSpan(o), (short)(v * 32767)); break;
                case 1: { int x = (int)(v * 8388607); d[o] = (byte)x; d[o + 1] = (byte)(x >> 8); d[o + 2] = (byte)(x >> 16); break; }
                case 2: BitConverter.TryWriteBytes(d.AsSpan(o), (int)(v * 2147483647.0)); break;
                default: BitConverter.TryWriteBytes(d.AsSpan(o), v); break;
            }
        }

        /// <summary>Modo di Hamlib → modulazione TCI.</summary>
        public static string ToTci(string hamlibMode) => (hamlibMode ?? "").ToUpperInvariant() switch
        {
            "LSB" => "LSB",
            "USB" => "USB",
            "CW" or "CWR" => "CW",
            "AM" or "PKTAM" => "AM",
            "FM" or "PKTFM" or "WFM" => "NFM",
            "PKTLSB" or "RTTYR" => "DIGL",
            "PKTUSB" or "RTTY" => "DIGU",
            _ => "USB"
        };

        /// <summary>Modulazione TCI → modo di Hamlib (null se sconosciuta).</summary>
        public static string? FromTci(string tci) => (tci ?? "").ToUpperInvariant() switch
        {
            "LSB" => "LSB",
            "USB" => "USB",
            "CW" => "CW",
            "AM" or "SAM" or "DSB" => "AM",
            "NFM" or "FM" or "WFM" => "FM",
            "DIGL" => "PKTLSB",
            "DIGU" => "PKTUSB",
            _ => null
        };
    }
}
