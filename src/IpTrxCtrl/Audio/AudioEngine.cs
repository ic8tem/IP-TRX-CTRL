using System;
using System.Collections.Generic;
using System.Threading;

namespace IpTrxCtrl.Audio
{
    /// <summary>
    /// Keyer dei messaggi WAV (da WavPTT): coda di messaggi, ritardo dopo il PTT, 50 ms di pausa
    /// tra un messaggio e il successivo senza rilasciare il PTT. Mentre suona, il microfono è escluso.
    /// </summary>
    public sealed class WavKeyer
    {
        private readonly object _lock = new();
        private readonly Queue<(int index, short[] clip)> _queue = new();
        private short[]? _clip;
        private int _pos, _wait;
        private bool _active;

        public int DelayMs = 100;
        public int CurrentIndex { get; private set; } = -1;
        public int Queued { get { lock (_lock) return _queue.Count; } }
        public bool Active { get { lock (_lock) return _active; } }

        /// <summary>true = serve il PTT, false = rilascialo.</summary>
        public event Action<bool>? PttRequest;
        public event Action? Changed;

        public void Enqueue(int index, short[] clip)
        {
            bool start;
            lock (_lock)
            {
                _queue.Enqueue((index, clip));
                start = !_active;
                if (start)
                {
                    _active = true;
                    _clip = null;
                    _wait = Math.Max(0, DelayMs) * AudioEngine.SampleRate / 1000;
                }
            }
            if (start) PttRequest?.Invoke(true);
            Changed?.Invoke();
        }

        public void Stop()
        {
            bool was;
            lock (_lock)
            {
                was = _active;
                _queue.Clear();
                _clip = null;
                _active = false;
                CurrentIndex = -1;
            }
            if (was) PttRequest?.Invoke(false);
            Changed?.Invoke();
        }

        /// <summary>Chiamato dalla cattura: se attivo riempie il blocco con il messaggio (o silenzio) e restituisce true.</summary>
        internal bool Fill(short[] frame)
        {
            bool finished = false, changed = false;
            lock (_lock)
            {
                if (!_active) return false;
                for (int i = 0; i < frame.Length; i++)
                {
                    if (_wait > 0) { _wait--; frame[i] = 0; continue; }
                    if (_clip == null)
                    {
                        if (_queue.Count == 0)
                        {
                            frame[i] = 0;
                            if (!finished) { finished = true; _active = false; CurrentIndex = -1; }
                            continue;
                        }
                        var next = _queue.Dequeue();
                        _clip = next.clip; _pos = 0; CurrentIndex = next.index;
                        changed = true;
                    }
                    frame[i] = _pos < _clip.Length ? _clip[_pos++] : (short)0;
                    if (_pos >= _clip.Length)
                    {
                        _clip = null;
                        changed = true;
                        if (_queue.Count > 0) _wait = AudioEngine.SampleRate * 50 / 1000;   // 50 ms tra i messaggi
                    }
                }
            }
            if (finished) PttRequest?.Invoke(false);
            if (finished || changed) Changed?.Invoke();
            return true;
        }
    }

    /// <summary>
    /// Cattura e riproduzione a 8 kHz, 16 bit, mono. Tutta l'elaborazione (keyer, rete, spettro,
    /// decodificatore CW) lavora a 8 kHz; il sistema operativo converte dalla frequenza della scheda.
    /// </summary>
    public sealed class AudioEngine : IDisposable
    {
        public const int SampleRate = 8000;
        public const int FrameMs = 40;
        public const int FrameSamples = SampleRate * FrameMs / 1000;   // 320

        private readonly IAudioBackend _native = AudioBackends.Create();
        private readonly TciAudioBackend _tci = new();
        private readonly IcomLanAudioBackend _icom = new();
        /// <summary>Server con la radio Icom in rete: negli elenchi compare anche «Icom LAN».</summary>
        public bool OfferIcomLan { get; set; }
        private IAudioBackend? _active;
        /// <summary>Server con il CAT via TCI: negli elenchi delle schede compare anche «TCI».</summary>
        public bool OfferTci { get; set; }
        private readonly short[] _rxCopy = new short[FrameSamples];
        private readonly object _localLock = new();
        private short[]? _local;
        private int _localPos;

        public JitterBuffer Playback { get; } = new();
        public WavKeyer Keyer { get; } = new();
        public volatile float TxGain = 1.0f;
        /// <summary>Tono di ascolto del tasto CW locale (0.3.6): suona finché il tasto è giù, con rampe da 5 ms.</summary>
        public volatile bool SidetoneOn;
        public volatile int SidetonePitch = 600;
        private double _stPhase;
        private float _stEnv;
        public volatile float RxGain = 1.0f;
        public float TxPeak, RxPeak;
        public string LastError => (_active ?? _native).LastError;

        /// <summary>Blocco PCM catturato (16 bit LE), con guadagno o messaggio WAV già applicato.</summary>
        public event Action<byte[], int>? Captured;
        /// <summary>Audio ricevuto prima del volume, per cascata e decodificatori CW.</summary>
        public event Action<short[], int>? RxSamples;

        public List<string> Inputs() => WithTci(_native.Inputs());
        public List<string> Outputs() => WithTci(_native.Outputs());

        private List<string> WithTci(List<string> list)
        {
            if (OfferTci && !list.Contains(TciAudioBackend.DeviceName)) list.Insert(0, TciAudioBackend.DeviceName);
            if (OfferIcomLan && !list.Contains(IcomLanAudioBackend.DeviceName)) list.Insert(0, IcomLanAudioBackend.DeviceName);
            return list;
        }

        public void Start(string input, string output)
        {
            Playback.Reset();
            // «TCI» come ingresso o uscita: tutto l'audio passa dal TCI (niente schede né cavi virtuali)
            bool tci = input == TciAudioBackend.DeviceName || output == TciAudioBackend.DeviceName;
            bool icom = input == IcomLanAudioBackend.DeviceName || output == IcomLanAudioBackend.DeviceName;
            _active = icom ? _icom : tci ? _tci : _native;
            _active.Start(input, output, OnCapture, OnFill);
        }

        public void Stop() { _native.Stop(); _tci.Stop(); _icom.Stop(); }

        /// <summary>0.6.6 (Claude): canale dell'ingresso stereo (0 entrambi, 1 sinistro, 2 destro); lo legge il driver MME.</summary>
        public static int InputChannel { get; set; }

        // 0.6.7 (Claude): guadagno automatico dell'ingresso dalla radio (solo sul server).
        // Alza i livelli bassi fino a un picco di circa -12 dBFS, al massimo di 40 dB, e non abbassa mai sotto 0 dB:
        // chi ha già un livello giusto non vede differenze. Attacco immediato (niente saturazione), rilascio lento (~8 s per 40 dB).
        public volatile bool AutoGain;
        public float AutoGainDb => 20f * (float)Math.Log10(_agc);
        private float _agc = 1f;
        private bool _agcWarned;
        private const float AgcTarget = 0.25f, AgcMax = 100f, AgcRelease = 1.012f;

        private float NextAgc(short[] frame)
        {
            if (!AutoGain) { _agc = 1f; return 1f; }
            int max = 0;
            for (int i = 0; i < frame.Length; i++) { int a = Math.Abs((int)frame[i]); if (a > max) max = a; }
            float want = max > 0 ? AgcTarget * 32768f / max : AgcMax;
            want = Math.Clamp(want, 1f, AgcMax);
            if (want < _agc) _agc = want;
            else _agc = Math.Min(want, _agc * AgcRelease);
            return _agc;
        }

        // 0.6.6 (Claude): controllo dell'ingresso · picco nel registro verboso ogni 30 s, avviso se resta muto 15 s
        private int _inFrames, _inSilentFrames;
        private float _inPeakWindow;
        private bool _inSilentWarned;

        private void WatchInput(short[] frame)
        {
            int max = 0;
            for (int i = 0; i < frame.Length; i++) { int a = Math.Abs((int)frame[i]); if (a > max) max = a; }
            float p = max / 32768f;
            if (p > _inPeakWindow) _inPeakWindow = p;
            int perSec = Math.Max(1, SampleRate / Math.Max(1, frame.Length));
            if (max <= 2) _inSilentFrames++;
            else
            {
                if (_inSilentWarned) IpTrxCtrl.Core.SessionLog.Write("AUDIO ingresso: il segnale è tornato");
                _inSilentFrames = 0; _inSilentWarned = false;
            }
            if (!_inSilentWarned && _inSilentFrames >= 15 * perSec)
            {
                _inSilentWarned = true;
                IpTrxCtrl.Core.SessionLog.Write("AUDIO ingresso MUTO da 15 s (solo zeri dalla scheda): controlla di aver scelto la scheda giusta, il canale (sinistro/destro) e il livello in Windows");
            }
            if (++_inFrames >= 30 * perSec)
            {
                double db = _inPeakWindow > 0 ? 20 * Math.Log10(_inPeakWindow) : -120;
                IpTrxCtrl.Core.DebugLog.Write("AUDIO", $"ingresso: picco {db:0.0} dBFS negli ultimi 30 s" + (AutoGain ? $" · guadagno automatico +{AutoGainDb:0} dB" : ""));
                // 0.6.7 (Claude): ingresso molto basso (es. -60 dBFS: i programmi FT8 decodificano ancora, l'orecchio non sente niente)
                if (db > -119 && db < -30 && !_agcWarned)
                {
                    _agcWarned = true;
                    IpTrxCtrl.Core.SessionLog.Write(AutoGain
                        ? $"AUDIO ingresso dalla radio molto basso (picco {db:0} dBFS): il guadagno automatico lo alza di {AutoGainDb:0} dB; per un audio più pulito alza il livello d'uscita della radio o dell'interfaccia"
                        : $"AUDIO ingresso molto basso (picco {db:0} dBFS): alza il livello d'uscita della radio o dell'interfaccia, oppure attiva il guadagno automatico dell'ingresso");
                }
                _inFrames = 0; _inPeakWindow = 0;
            }
        }

        private void OnCapture(short[] frame)
        {
            byte[] buf = new byte[frame.Length * 2];
            float peak = 0;
            if (_active == _native) WatchInput(frame);
            if (Keyer.Fill(frame))
            {
                for (int i = 0; i < frame.Length; i++)
                {
                    short s = frame[i];
                    buf[2 * i] = (byte)s; buf[2 * i + 1] = (byte)(s >> 8);
                    float a = Math.Abs(s / 32768f);
                    if (a > peak) peak = a;
                }
            }
            else
            {
                float g = TxGain * NextAgc(frame);   // 0.6.7 (Claude): guadagno automatico sul server
                for (int i = 0; i < frame.Length; i++)
                {
                    float v = frame[i] * g;
                    if (v > 32767) v = 32767; else if (v < -32768) v = -32768;
                    short s = (short)v;
                    buf[2 * i] = (byte)s; buf[2 * i + 1] = (byte)(s >> 8);
                    float a = Math.Abs(v) / 32768f;
                    if (a > peak) peak = a;
                }
            }
            TxPeak = peak;
            Captured?.Invoke(buf, buf.Length);
        }

        private void OnFill(short[] frame)
        {
            Playback.Read(frame, frame.Length);
            Array.Copy(frame, _rxCopy, frame.Length);
            try { RxSamples?.Invoke(_rxCopy, _rxCopy.Length); } catch { }
            float g = RxGain, peak = 0;
            lock (_localLock)
            {
                for (int i = 0; i < frame.Length; i++)
                {
                    float v = frame[i] * g;
                    if (_local != null)
                    {
                        v += _local[_localPos++];
                        if (_localPos >= _local.Length) _local = null;
                    }
                    float target = SidetoneOn ? 1f : 0f;
                    if (_stEnv != target || _stEnv > 0)
                    {
                        _stEnv += Math.Sign(target - _stEnv) * (1f / (SampleRate * 0.005f));
                        _stEnv = Math.Clamp(_stEnv, 0f, 1f);
                        _stPhase += 2 * Math.PI * SidetonePitch / SampleRate;
                        if (_stPhase > 2 * Math.PI) _stPhase -= 2 * Math.PI;
                        v += (float)(Math.Sin(_stPhase) * 7000 * _stEnv);
                    }
                    if (v > 32767) v = 32767; else if (v < -32768) v = -32768;
                    frame[i] = (short)v;
                    float a = Math.Abs(v) / 32768f;
                    if (a > peak) peak = a;
                }
            }
            RxPeak = peak;
        }

        /// <summary>Ascolto locale di prova (Play dei WAV, Prova delle macro CW), senza PTT.</summary>
        public void PlayLocal(short[] samples)
        {
            lock (_localLock) { _local = samples.Length > 0 ? samples : null; _localPos = 0; }
        }

        public void StopLocal()
        {
            lock (_localLock) _local = null;
        }

        public bool LocalPlaying { get { lock (_localLock) return _local != null; } }

        public void Dispose() { _native.Dispose(); _tci.Dispose(); _icom.Dispose(); }

        /// <summary>Guadagno = volume (0–100 %) × (1 + boost oltre soglia in %).</summary>
        public static float GainFrom(int volumePercent, int boostPercent)
            => Math.Max(0, volumePercent) / 100f * (1f + Math.Max(0, boostPercent) / 100f);

        /// <summary>Genera il CW di prova (sidetone) per un testo, alla velocità e al pitch indicati.</summary>
        public static short[] Sidetone(string text, int wpm, int pitch)
        {
            var morse = new Dictionary<char, string>
            {
                ['A'] = ".-", ['B'] = "-...", ['C'] = "-.-.", ['D'] = "-..", ['E'] = ".", ['F'] = "..-.", ['G'] = "--.", ['H'] = "....",
                ['I'] = "..", ['J'] = ".---", ['K'] = "-.-", ['L'] = ".-..", ['M'] = "--", ['N'] = "-.", ['O'] = "---", ['P'] = ".--.",
                ['Q'] = "--.-", ['R'] = ".-.", ['S'] = "...", ['T'] = "-", ['U'] = "..-", ['V'] = "...-", ['W'] = ".--", ['X'] = "-..-",
                ['Y'] = "-.--", ['Z'] = "--..", ['0'] = "-----", ['1'] = ".----", ['2'] = "..---", ['3'] = "...--", ['4'] = "....-",
                ['5'] = ".....", ['6'] = "-....", ['7'] = "--...", ['8'] = "---..", ['9'] = "----.", ['?'] = "..--..", ['/'] = "-..-.",
                ['.'] = ".-.-.-", [','] = "--..--", ['='] = "-...-", ['+'] = ".-.-.", ['-'] = "-....-",
            };
            int dot = SampleRate * 1200 / Math.Clamp(wpm, 5, 60) / 1000;
            var outp = new List<short>();
            int ramp = SampleRate * 5 / 1000;
            void Tone(int n, bool on)
            {
                for (int i = 0; i < n; i++)
                {
                    if (!on) { outp.Add(0); continue; }
                    double env = Math.Min(1, Math.Min(i, n - 1 - i) / (double)ramp);
                    outp.Add((short)(Math.Sin(2 * Math.PI * pitch * i / SampleRate) * 9000 * env));
                }
            }
            foreach (char c in (text ?? "").ToUpperInvariant())
            {
                if (c == ' ') { Tone(dot * 4, false); continue; }
                if (!morse.TryGetValue(c, out string? code)) continue;
                foreach (char s in code) { Tone(s == '-' ? dot * 3 : dot, true); Tone(dot, false); }
                Tone(dot * 2, false);
            }
            return outp.ToArray();
        }
    }
}
