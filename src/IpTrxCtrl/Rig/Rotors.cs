using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using IpTrxCtrl.Core;
using IpTrxCtrl.Net;

namespace IpTrxCtrl.Rig
{
    // 0.6.5 (Claude, richiesta di IC8TEM e S55OO, 28/12/2026): rotori d'antenna della stazione remota.
    // Lato radio (server) IP-TRX-CTRL non pilota i motori: parla con chi lo fa già bene, sullo stesso PC o in rete:
    //  - «rotctld»: YA-ROT in modo server (4533 per il rotore principale, 4534, 4535, 4536 per gli altri) o rotctld di Hamlib;
    //    comandi p (posizione), P az el, S (stop);
    //  - «pst»: UDP compatibile PstRotator (PstRotator, YA-ROT, Node-RED come quello di S55OO): <PST><AZIMUTH>az</AZIMUTH></PST>,
    //    <PST><STOP>1</STOP></PST>, richiesta <PST>AZ?</PST> con risposta «AZ:123.4» sulla porta+1.
    // Settori vietati, overlap, rampe e stop di sicurezza restano a YA-ROT o PstRotator, che li gestiscono già.
    // Lato operatore (client) RotorUdpEmu fa vedere i rotori remoti come un PstRotator e un rotore N1MM.

    /// <summary>Un rotore configurato sul server.</summary>
    public sealed class RotorDef
    {
        public string Name { get; set; } = "R1";
        public string Kind { get; set; } = "rotctld";   // rotctld | pst
        public string Host { get; set; } = "127.0.0.1";
        public int Port { get; set; } = 4533;
        public double Offset { get; set; }               // gradi aggiunti quando si girano tutti insieme (180 = antenna posteriore)
        public string Color { get; set; } = "#E8A33D";

        /// <summary>Una riga delle Impostazioni: «nome; tipo; host:porta; scostamento; colore».</summary>
        public static RotorDef? Parse(string line)
        {
            var p = line.Split(';').Select(x => x.Trim()).ToArray();
            if (p.Length < 3 || p[0].Length == 0 || p[0].StartsWith('#')) return null;
            var d = new RotorDef { Name = p[0], Kind = p[1].ToLowerInvariant().StartsWith("pst") ? "pst" : "rotctld" };
            string hp = p[2]; int c = hp.LastIndexOf(':');
            if (c > 0) { d.Host = hp[..c].Trim('[', ']'); if (int.TryParse(hp[(c + 1)..], out int port) && port is > 0 and < 65536) d.Port = port; }
            else if (hp.Length > 0) d.Host = hp;
            if (c <= 0) d.Port = d.Kind == "pst" ? 12000 : 4533;
            if (p.Length > 3 && double.TryParse(p[3].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double off)) d.Offset = off;
            if (p.Length > 4 && p[4].StartsWith('#')) d.Color = p[4];
            return d;
        }

        public string ToLine() => $"{Name}; {Kind}; {Host}:{Port}; {Offset.ToString(CultureInfo.InvariantCulture)}; {Color}";
    }

    /// <summary>Stato di un rotore, uguale sul server e sul client.</summary>
    public sealed class RotorState
    {
        public string Name = "", Color = "#E8A33D", Error = "";
        public bool HasElevation;
        public float Az = float.NaN, El = float.NaN, Target = float.NaN;
        public bool Moving;
    }

    /// <summary>Server: i rotori della stazione, interrogati ogni secondo.</summary>
    public sealed class RotorBridge : IDisposable
    {
        private readonly List<Worker> _w = new();
        public event Action? Changed;
        public IReadOnlyList<RotorState> States => _w.Select(x => x.State).ToList();
        public int Count => _w.Count;

        public void Start(IEnumerable<RotorDef> defs)
        {
            Stop();
            int i = 0;
            foreach (var d in defs.Take(4))
            {
                var w = new Worker(d, i++);
                w.Changed += () => Changed?.Invoke();
                _w.Add(w);
                w.Start();
            }
            if (_w.Count > 0) SessionLog.Write("ROTORI: " + string.Join(", ", _w.Select(x => x.Def.Name + " (" + x.Def.Kind + " " + x.Def.Host + ":" + x.Def.Port + ")")));
            Changed?.Invoke();
        }

        public void Stop()
        {
            foreach (var w in _w) w.Dispose();
            _w.Clear();
        }

        /// <summary>Gira un rotore (indice) o tutti (-1, ognuno con il suo scostamento).</summary>
        public void Goto(int index, double az, double el)
        {
            if (double.IsNaN(az)) return;
            for (int i = 0; i < _w.Count; i++)
            {
                if (index >= 0 && i != index) continue;
                double a = index < 0 ? az + _w[i].Def.Offset : az;
                _w[i].Goto(Norm360(a), el);
            }
        }

        public void StopRotor(int index)
        {
            for (int i = 0; i < _w.Count; i++) if (index < 0 || i == index) _w[i].StopMotion();
        }

        public void Dispose() => Stop();

        public static double Norm360(double a) { a %= 360; return a < 0 ? a + 360 : a; }

        // ------------------------------------------------------------ un rotore
        private sealed class Worker : IDisposable
        {
            public readonly RotorDef Def;
            public readonly RotorState State;
            public event Action? Changed;
            private readonly CancellationTokenSource _cts = new();
            private readonly SemaphoreSlim _io = new(1, 1);
            private TcpClient? _tcp; private StreamReader? _rd; private StreamWriter? _wr;
            private UdpClient? _udp;
            private DateTime _lastAnswer = DateTime.MinValue, _targetAt = DateTime.MinValue;

            public Worker(RotorDef d, int index)
            {
                Def = d;
                State = new RotorState { Name = d.Name.Length > 0 ? d.Name : "R" + (index + 1), Color = d.Color };
            }

            public void Start() => _ = Task.Run(() => LoopAsync(_cts.Token));

            private async Task LoopAsync(CancellationToken ct)
            {
                while (!ct.IsCancellationRequested)
                {
                    try { await PollAsync(ct); }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex) { SetError(ex.Message); CloseLinks(); }
                    try { await Task.Delay(1000, ct); } catch { break; }
                }
            }

            private async Task PollAsync(CancellationToken ct)
            {
                float az = float.NaN, el = float.NaN;
                if (Def.Kind == "pst")
                {
                    EnsureUdp();
                    var ans = await PstAskAsync("AZ?", ct);
                    if (ans != null && ans.StartsWith("AZ:", StringComparison.OrdinalIgnoreCase)) az = ParseF(ans[3..]);
                    if (State.HasElevation || float.IsNaN(State.El))
                    {
                        var e = await PstAskAsync("EL?", ct);
                        if (e != null && e.StartsWith("EL:", StringComparison.OrdinalIgnoreCase)) { el = ParseF(e[3..]); State.HasElevation = !float.IsNaN(el) && el != 0; }
                    }
                    if (float.IsNaN(az)) { if ((DateTime.UtcNow - _lastAnswer).TotalSeconds > 5) SetError("nessuna risposta su UDP " + Def.Host + ":" + (Def.Port + 1)); return; }
                }
                else
                {
                    var lines = await RotctlAsync("p", 2, ct);
                    if (lines == null || lines.Count == 0) { SetError("rotctld non risponde a «p»"); return; }
                    az = ParseF(lines[0]);
                    if (lines.Count > 1) { el = ParseF(lines[1]); State.HasElevation = !float.IsNaN(el) && Math.Abs(el) > 0.05f; }
                }
                _lastAnswer = DateTime.UtcNow;
                bool changed = State.Error.Length > 0 || Math.Abs(Diff(State.Az, az)) >= 0.5 || Math.Abs(Diff(State.El, el)) >= 0.5;
                State.Error = "";
                State.Az = az; State.El = el;
                bool moving = !float.IsNaN(State.Target) && Math.Abs(AngDiff(az, State.Target)) > 2 && (DateTime.UtcNow - _targetAt).TotalSeconds < 180;
                if (moving != State.Moving) { State.Moving = moving; changed = true; }
                if (changed) Changed?.Invoke();
            }

            public void Goto(double az, double el)
            {
                State.Target = (float)az; _targetAt = DateTime.UtcNow; State.Moving = true;
                Changed?.Invoke();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        string a = az.ToString("0.0", CultureInfo.InvariantCulture);
                        string e = (double.IsNaN(el) ? 0 : el).ToString("0.0", CultureInfo.InvariantCulture);
                        if (Def.Kind == "pst")
                        {
                            EnsureUdp();
                            string body = "<AZIMUTH>" + a + "</AZIMUTH>" + (double.IsNaN(el) ? "" : "<ELEVATION>" + e + "</ELEVATION>");
                            await PstSendAsync("<PST>" + body + "</PST>");
                        }
                        else if (await RotctlAsync("P " + a + " " + e, 1, _cts.Token) == null) SetError("rotctld ha rifiutato P " + a);
                        SessionLog.Write($"ROTORE {State.Name}: vai a {a}°");
                    }
                    catch (Exception ex) { SetError(ex.Message); CloseLinks(); }
                });
            }

            public void StopMotion()
            {
                State.Target = float.NaN; State.Moving = false;
                Changed?.Invoke();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        if (Def.Kind == "pst") { EnsureUdp(); await PstSendAsync("<PST><STOP>1</STOP></PST>"); }
                        else await RotctlAsync("S", 1, _cts.Token);
                        SessionLog.Write($"ROTORE {State.Name}: STOP");
                    }
                    catch (Exception ex) { SetError(ex.Message); CloseLinks(); }
                });
            }

            // ---- rotctld (protocollo di testo di Hamlib, una richiesta alla volta)
            private async Task<List<string>?> RotctlAsync(string cmd, int valueLines, CancellationToken ct)
            {
                await _io.WaitAsync(ct);
                try
                {
                    if (_tcp == null || !_tcp.Connected)
                    {
                        CloseTcp();
                        var t = new TcpClient { NoDelay = true };
                        using (var cto = CancellationTokenSource.CreateLinkedTokenSource(ct)) { cto.CancelAfter(3000); await t.ConnectAsync(Def.Host, Def.Port, cto.Token); }
                        _tcp = t; var s = t.GetStream();
                        _rd = new StreamReader(s, Encoding.ASCII); _wr = new StreamWriter(s, Encoding.ASCII) { AutoFlush = true, NewLine = "\n" };
                    }
                    await _wr!.WriteLineAsync(cmd);
                    var lines = new List<string>();
                    using var to = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    to.CancelAfter(3000);
                    for (int i = 0; i < Math.Max(1, valueLines); i++)
                    {
                        string? line = await _rd!.ReadLineAsync(to.Token);
                        if (line == null) throw new IOException("rotctld ha chiuso la connessione");
                        if (line.StartsWith("RPRT", StringComparison.Ordinal))
                            return int.TryParse(line[4..].Trim(), out int code) && code == 0 ? lines : null;
                        lines.Add(line.Trim());
                    }
                    return lines;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { CloseTcp(); throw new IOException("rotctld non risponde"); }
                finally { _io.Release(); }
            }

            // ---- UDP compatibile PstRotator: si manda sulla porta, la risposta torna sulla porta+1
            private void EnsureUdp()
            {
                if (_udp != null) return;
                var u = new UdpClient(AddressFamily.InterNetwork);
                u.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                u.Client.Bind(new IPEndPoint(IPAddress.Any, Def.Port + 1));
                _udp = u;
            }

            private async Task PstSendAsync(string msg)
            {
                byte[] b = Encoding.ASCII.GetBytes(msg);
                await _udp!.SendAsync(b, b.Length, Def.Host, Def.Port);
            }

            private async Task<string?> PstAskAsync(string what, CancellationToken ct)
            {
                await _io.WaitAsync(ct);
                try
                {
                    while (_udp!.Available > 0) { _ = await _udp.ReceiveAsync(ct); }   // risposte vecchie
                    await PstSendAsync("<PST>" + what + "</PST>");
                    using var to = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    to.CancelAfter(800);
                    try
                    {
                        var r = await _udp.ReceiveAsync(to.Token);
                        return Encoding.ASCII.GetString(r.Buffer).Trim();
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
                }
                finally { _io.Release(); }
            }

            private void SetError(string e)
            {
                if (State.Error == e) return;
                State.Error = e;
                SessionLog.Write($"ROTORE {State.Name}: {e}");
                Changed?.Invoke();
            }

            private void CloseTcp() { try { _tcp?.Dispose(); } catch { } _tcp = null; _rd = null; _wr = null; }
            private void CloseLinks() { CloseTcp(); try { _udp?.Dispose(); } catch { } _udp = null; }

            public void Dispose() { _cts.Cancel(); CloseLinks(); }
        }

        private static float ParseF(string s) =>
            float.TryParse(s.Trim().Split(' ', '\t')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : float.NaN;
        private static double Diff(float a, float b) => float.IsNaN(a) || float.IsNaN(b) ? (float.IsNaN(a) == float.IsNaN(b) ? 0 : 999) : a - b;
        public static double AngDiff(double a, double b) { double d = (a - b) % 360; if (d > 180) d -= 360; if (d < -180) d += 360; return d; }
    }

    /// <summary>
    /// Client: i rotori remoti visti come un PstRotator (UDP 12000, risposta «AZ:…» sulla porta+1 dell'indirizzo che chiede)
    /// e come un rotore N1MM (UDP 12040, &lt;N1MMRotor&gt;&lt;rotor&gt;nome&lt;/rotor&gt;&lt;goazi&gt;az&lt;/goazi&gt;).
    /// Così N1MM+, YA-CONTEST, Win-Test con PstRotator e gli altri log girano le antenne remote senza codice nuovo.
    /// </summary>
    public sealed class RotorUdpEmu : IDisposable
    {
        private readonly Func<IReadOnlyList<RotorState>> _states;
        private readonly Action<int, double, double> _goto;
        private readonly Action<int> _stop;
        private readonly int _target;   // rotore comandato dai messaggi senza nome: -1 = tutti
        private UdpClient? _pst, _n1mm;
        private CancellationTokenSource? _cts;
        public string Where { get; private set; } = "";

        public RotorUdpEmu(Func<IReadOnlyList<RotorState>> states, Action<int, double, double> go, Action<int> stop, int target)
        { _states = states; _goto = go; _stop = stop; _target = target; }

        public void Start(int pstPort, int n1mmPort)
        {
            _cts = new CancellationTokenSource();
            var parts = new List<string>();
            if (pstPort > 0) { _pst = Bind(pstPort); if (_pst != null) { parts.Add("PstRotator " + pstPort); _ = Task.Run(() => PstLoop(_pst, pstPort, _cts.Token)); } }
            if (n1mmPort > 0) { _n1mm = Bind(n1mmPort); if (_n1mm != null) { parts.Add("N1MM " + n1mmPort); _ = Task.Run(() => N1mmLoop(_n1mm, _cts.Token)); } }
            Where = string.Join(", ", parts);
            if (Where.Length > 0) SessionLog.Write("ROTORI remoti visibili come " + Where + " (UDP)");
        }

        private static UdpClient? Bind(int port)
        {
            try { return new UdpClient(new IPEndPoint(IPAddress.Any, port)); }
            catch (Exception ex) { SessionLog.Write($"ROTORI: porta UDP {port} non disponibile ({ex.Message}): c'è già un PstRotator o YA-ROT su questo PC?"); return null; }
        }

        private int Index(string name)
        {
            if (name.Length == 0) return _target;
            var s = _states();
            for (int i = 0; i < s.Count; i++) if (string.Equals(s[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
            return _target;
        }

        private async Task PstLoop(UdpClient u, int port, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                UdpReceiveResult r;
                try { r = await u.ReceiveAsync(ct); } catch { break; }
                string s = Encoding.ASCII.GetString(r.Buffer);
                try
                {
                    var st = _states();
                    int i = Math.Max(0, _target);
                    var rs = i < st.Count ? st[i] : null;
                    if (s.Contains("AZ?") || s.Contains("EL?"))
                    {
                        string ans = s.Contains("AZ?") ? "AZ:" + F(rs?.Az) : "EL:" + F(rs?.El);
                        byte[] b = Encoding.ASCII.GetBytes(ans);
                        using var reply = new UdpClient();
                        await reply.SendAsync(b, b.Length, new IPEndPoint(r.RemoteEndPoint.Address, port + 1));
                        continue;
                    }
                    if (Tag(s, "STOP") != null) { _stop(_target); continue; }
                    double az = Num(Tag(s, "AZIMUTH")), el = Num(Tag(s, "ELEVATION"));
                    if (!double.IsNaN(az)) _goto(_target, az, el);
                }
                catch { }
            }
        }

        private async Task N1mmLoop(UdpClient u, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                UdpReceiveResult r;
                try { r = await u.ReceiveAsync(ct); } catch { break; }
                string s = Encoding.UTF8.GetString(r.Buffer);
                try
                {
                    if (!s.Contains("<N1MMRotor", StringComparison.OrdinalIgnoreCase)) continue;
                    int i = Index(Tag(s, "rotor") ?? "");
                    if (Tag(s, "stop") != null) { _stop(i); continue; }
                    double az = Num(Tag(s, "goazi"));
                    if (!double.IsNaN(az)) _goto(i, az, double.NaN);
                }
                catch { }
            }
        }

        private static string? Tag(string s, string tag)
        {
            int a = s.IndexOf("<" + tag + ">", StringComparison.OrdinalIgnoreCase);
            if (a < 0) return null;
            a += tag.Length + 2;
            int b = s.IndexOf("</" + tag + ">", a, StringComparison.OrdinalIgnoreCase);
            return b < 0 ? s[a..].Trim() : s[a..b].Trim();
        }

        private static double Num(string? s) =>
            s != null && double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN;
        private static string F(float? v) => (v is float f && !float.IsNaN(f) ? f : 0f).ToString("0.0", CultureInfo.InvariantCulture);

        public void Dispose()
        {
            _cts?.Cancel();
            try { _pst?.Dispose(); } catch { }
            try { _n1mm?.Dispose(); } catch { }
        }
    }
}
