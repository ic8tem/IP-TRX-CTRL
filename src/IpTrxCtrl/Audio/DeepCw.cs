using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace IpTrxCtrl.Audio
{
    /// <summary>
    /// Rete neurale DeepCW (modello «stretto» di deepcw-engine, licenza MIT, https://github.com/e04/deepcw-engine),
    /// riscritta in C# senza librerie esterne: gira uguale su tutte le piattaforme del programma.
    /// Ingresso: spettrogramma [tempo, 3] (tre righe da 12,5 Hz centrate sul tono, una ogni 15 ms), normalizzato
    /// sul rumore con log1p. Uscita: log-probabilità CTC [tempo/2, 42] (41 caratteri più il «vuoto»).
    /// Architettura: due convoluzioni 3×3 con GroupNorm, proiezione a 64, posizione sinusoidale, tre blocchi
    /// Conformer (FFN a metà, attenzione a 4 teste, convoluzione GLU con depthwise da 15, FFN a metà), classificatore.
    /// </summary>
    public sealed class DeepCwModel
    {
        public const int D = 64, Heads = 4, HeadDim = 16, Ffn = 128, Classes = 42, Blank = 41, Bins = 3, Kernel = 15;
        public const string Chars = ",./0123456789?ABCDEFGHIJKLMNOPQRSTUVWXYZ ";
        public const int SpaceIndex = 40;

        private static readonly Lazy<DeepCwModel> _shared = new(() => Load("deepcw/narrow"));
        public static DeepCwModel Shared => _shared.Value;

        private readonly Dictionary<string, float[]> _t = new();
        private float[] W(string name) => _t.TryGetValue(name, out var a) ? a : throw new InvalidDataException("DeepCW: manca " + name);

        private float _q0, _q1;
        private float[] _c0w = null!, _c0s = null!, _c0b = null!, _c1w = null!, _c1s = null!, _c1b = null!;
        private float[] _inW = null!, _inB = null!, _inLnW = null!, _inLnB = null!, _peExp = null!;
        private float[] _outLnW = null!, _outLnB = null!, _clsW = null!, _clsB = null!;
        private Block[] _blocks = null!;

        private sealed class Block
        {
            public float[] F1LnW = null!, F1LnB = null!, F1W1 = null!, F1B1 = null!, F1W2 = null!, F1B2 = null!;
            public float[] AtLnW = null!, AtLnB = null!, AtWi = null!, AtBi = null!, AtWo = null!, AtBo = null!;
            public float[] CvLnW = null!, CvLnB = null!, CvPiW = null!, CvPiB = null!, CvDwW = null!, CvDwB = null!, CvPoW = null!, CvPoB = null!;
            public float[] F2LnW = null!, F2LnB = null!, F2W1 = null!, F2B1 = null!, F2W2 = null!, F2B2 = null!;
            public float[] FnW = null!, FnB = null!;
        }

        public static DeepCwModel Load(string resource)
        {
            using var st = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
                           ?? throw new InvalidOperationException("modello " + resource + " mancante");
            return Load(st);
        }

        public static DeepCwModel Load(Stream st)
        {
            using var r = new BinaryReader(st);
            if (new string(r.ReadChars(4)) != "DCW1") throw new InvalidDataException("modello DeepCW non valido");
            var m = new DeepCwModel();
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                string name = Encoding.ASCII.GetString(r.ReadBytes(r.ReadInt32()));
                int nd = r.ReadInt32();
                int count = 1;
                for (int d = 0; d < nd; d++) count *= r.ReadInt32();
                var a = new float[count];
                var bytes = r.ReadBytes(count * 4);
                Buffer.BlockCopy(bytes, 0, a, 0, bytes.Length);
                if (!BitConverter.IsLittleEndian)
                    for (int k = 0; k < count; k++) a[k] = BitConverter.Int32BitsToSingle(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(BitConverter.SingleToInt32Bits(a[k])));
                m._t[name] = a;
            }
            m.Bind();
            return m;
        }

        private void Bind()
        {
            _q0 = W("q0")[0]; _q1 = W("q1")[0];
            _c0w = W("c0.w"); _c0s = W("c0.s"); _c0b = W("c0.b");
            _c1w = W("c1.w"); _c1s = W("c1.s"); _c1b = W("c1.b");
            _inW = W("in.w"); _inB = W("in.b"); _inLnW = W("in.ln.w"); _inLnB = W("in.ln.b"); _peExp = W("pe.exp");
            _outLnW = W("out.ln.w"); _outLnB = W("out.ln.b"); _clsW = W("cls.w"); _clsB = W("cls.b");
            _blocks = new Block[3];
            for (int b = 0; b < 3; b++)
            {
                string p = "b" + b + ".";
                _blocks[b] = new Block
                {
                    F1LnW = W(p + "f1.ln.w"), F1LnB = W(p + "f1.ln.b"), F1W1 = W(p + "f1.w1"), F1B1 = W(p + "f1.b1"), F1W2 = W(p + "f1.w2"), F1B2 = W(p + "f1.b2"),
                    AtLnW = W(p + "at.ln.w"), AtLnB = W(p + "at.ln.b"), AtWi = W(p + "at.wi"), AtBi = W(p + "at.bi"), AtWo = W(p + "at.wo"), AtBo = W(p + "at.bo"),
                    CvLnW = W(p + "cv.ln.w"), CvLnB = W(p + "cv.ln.b"), CvPiW = W(p + "cv.pi.w"), CvPiB = W(p + "cv.pi.b"),
                    CvDwW = W(p + "cv.dw.w"), CvDwB = W(p + "cv.dw.b"), CvPoW = W(p + "cv.po.w"), CvPoB = W(p + "cv.po.b"),
                    F2LnW = W(p + "f2.ln.w"), F2LnB = W(p + "f2.ln.b"), F2W1 = W(p + "f2.w1"), F2B1 = W(p + "f2.b1"), F2W2 = W(p + "f2.w2"), F2B2 = W(p + "f2.b2"),
                    FnW = W(p + "fn.w"), FnB = W(p + "fn.b"),
                };
            }
        }

        public static int OutputFrames(int inputFrames) => (inputFrames - 1) / 2 + 1;

        /// <summary>Memoria di lavoro: una per canale (il modello è condiviso e non cambia).</summary>
        public sealed class Scratch
        {
            internal int Cap;
            internal float[] A = Array.Empty<float>(), B = Array.Empty<float>(), X = Array.Empty<float>(), H = Array.Empty<float>(),
                             H2 = Array.Empty<float>(), Qkv = Array.Empty<float>(), O = Array.Empty<float>(), P = Array.Empty<float>();
            internal void Ensure(int t)
            {
                if (t <= Cap) return;
                Cap = t + 64;
                int c = Cap;
                A = new float[12 * c * 2]; B = new float[24 * c];
                X = new float[c * D]; H = new float[c * Ffn]; H2 = new float[c * D];
                Qkv = new float[c * 3 * D]; O = new float[c * D]; P = new float[c];
            }
        }

        /// <summary>
        /// <paramref name="spec"/>: T righe da 3 valori (già normalizzati). Scrive in <paramref name="logProbs"/>
        /// OutputFrames(T) righe da 42 log-probabilità.
        /// </summary>
        public void Forward(float[] spec, int T, float[] logProbs, Scratch s)
        {
            int T1 = OutputFrames(T);
            s.Ensure(T1);

            // --- prima convoluzione: ingresso quantizzato a 8 bit senza segno (come nel modello), 1→12 canali, passo 2×2
            var a = s.A;   // [12, T1, 2]
            for (int o = 0; o < 12; o++)
                for (int t = 0; t < T1; t++)
                    for (int f = 0; f < 2; f++)
                    {
                        float acc = 0;
                        for (int kt = 0; kt < 3; kt++)
                        {
                            int ti = 2 * t + kt - 1;
                            if (ti < 0 || ti >= T) continue;
                            for (int kf = 0; kf < 3; kf++)
                            {
                                int fi = 2 * f + kf - 1;
                                if (fi < 0 || fi >= Bins) continue;
                                acc += _c0w[o * 9 + kt * 3 + kf] * Q(spec[ti * Bins + fi], _q0);
                            }
                        }
                        a[(o * T1 + t) * 2 + f] = acc;
                    }
            GroupNormRelu(a, 12, T1 * 2, 6, _c0s, _c0b);
            for (int i = 0; i < 12 * T1 * 2; i++) a[i] = Q(a[i], _q1);

            // --- seconda convoluzione: 12→24 canali, passo 1×2 (frequenza 2→1)
            var b = s.B;   // [24, T1]
            for (int o = 0; o < 24; o++)
                for (int t = 0; t < T1; t++)
                {
                    float acc = 0;
                    for (int c = 0; c < 12; c++)
                        for (int kt = 0; kt < 3; kt++)
                        {
                            int ti = t + kt - 1;
                            if (ti < 0 || ti >= T1) continue;
                            int wi = ((o * 12 + c) * 3 + kt) * 3;
                            int ai = (c * T1 + ti) * 2;
                            acc += _c1w[wi + 1] * a[ai] + _c1w[wi + 2] * a[ai + 1];   // kf=0 cade fuori (riempimento)
                        }
                    b[o * T1 + t] = acc;
                }
            GroupNormRelu(b, 24, T1, 8, _c1s, _c1b);

            // --- proiezione 24→64, LayerNorm, posizione sinusoidale
            var x = s.X;
            var row = s.H2;
            for (int t = 0; t < T1; t++)
            {
                for (int c = 0; c < 24; c++) row[c] = b[c * T1 + t];
                for (int o = 0; o < D; o++) x[t * D + o] = _inB[o] + Dot(_inW, o * 24, row, 0, 24);
                LayerNorm(x, t * D, x, t * D, _inLnW, _inLnB);
                for (int i = 0; i < D / 2; i++)
                {
                    float arg = t * _peExp[i];
                    x[t * D + 2 * i] += MathF.Sin(arg);
                    x[t * D + 2 * i + 1] += MathF.Cos(arg);
                }
            }

            foreach (var blk in _blocks) RunBlock(blk, T1, s);

            // --- uscita
            var ln = s.H2;
            for (int t = 0; t < T1; t++)
            {
                LayerNorm(x, t * D, ln, 0, _outLnW, _outLnB);
                int lo = t * Classes;
                float max = float.NegativeInfinity;
                for (int k = 0; k < Classes; k++)
                {
                    float v = _clsB[k] + Dot(_clsW, k * D, ln, 0, D);
                    logProbs[lo + k] = v;
                    if (v > max) max = v;
                }
                double sum = 0;
                for (int k = 0; k < Classes; k++) sum += Math.Exp(logProbs[lo + k] - max);
                float lse = max + (float)Math.Log(sum);
                for (int k = 0; k < Classes; k++) logProbs[lo + k] -= lse;
            }
        }

        private void RunBlock(Block k, int T, Scratch s)
        {
            var x = s.X; var h = s.H; var h2 = s.H2;
            // metà FFN
            FeedForward(x, T, k.F1LnW, k.F1LnB, k.F1W1, k.F1B1, k.F1W2, k.F1B2, s);

            // attenzione a 4 teste
            var qkv = s.Qkv;
            for (int t = 0; t < T; t++)
            {
                LayerNorm(x, t * D, h2, 0, k.AtLnW, k.AtLnB);
                for (int o = 0; o < 3 * D; o++) qkv[t * 3 * D + o] = k.AtBi[o] + Dot(k.AtWi, o * D, h2, 0, D);
            }
            var att = s.O; var p = s.P;
            for (int hd = 0; hd < Heads; hd++)
            {
                int qo = hd * HeadDim, ko = D + hd * HeadDim, vo = 2 * D + hd * HeadDim;
                for (int t = 0; t < T; t++)
                {
                    float max = float.NegativeInfinity;
                    for (int u = 0; u < T; u++)
                    {
                        float v = 0.25f * Dot(qkv, t * 3 * D + qo, qkv, u * 3 * D + ko, HeadDim);
                        p[u] = v;
                        if (v > max) max = v;
                    }
                    float sum = 0;
                    for (int u = 0; u < T; u++) { float e = MathF.Exp(p[u] - max); p[u] = e; sum += e; }
                    float inv = 1f / sum;
                    var dst = new Span<float>(att, t * D + qo, HeadDim);
                    dst.Clear();
                    for (int u = 0; u < T; u++) Axpy(p[u] * inv, qkv, u * 3 * D + vo, att, t * D + qo, HeadDim);
                }
            }
            for (int t = 0; t < T; t++)
                for (int o = 0; o < D; o++) h2[t * D + o] = k.AtBo[o] + Dot(k.AtWo, o * D, att, t * D, D);
            for (int i = 0; i < T * D; i++) x[i] += h2[i];

            // convoluzione: punto→128, GLU, depthwise da 15, SiLU, punto→64
            for (int t = 0; t < T; t++)
            {
                LayerNorm(x, t * D, h2, 0, k.CvLnW, k.CvLnB);
                for (int c = 0; c < D; c++)
                {
                    float g1 = k.CvPiB[c] + Dot(k.CvPiW, c * D, h2, 0, D);
                    float g2 = k.CvPiB[D + c] + Dot(k.CvPiW, (D + c) * D, h2, 0, D);
                    h[t * D + c] = g1 * Sigmoid(g2);
                }
            }
            var dw = s.O;
            for (int t = 0; t < T; t++)
                for (int c = 0; c < D; c++)
                {
                    float acc = k.CvDwB[c];
                    for (int j = 0; j < Kernel; j++)
                    {
                        int ti = t + j - Kernel / 2;
                        if ((uint)ti < (uint)T) acc += k.CvDwW[c * Kernel + j] * h[ti * D + c];
                    }
                    dw[t * D + c] = acc * Sigmoid(acc);
                }
            for (int t = 0; t < T; t++)
                for (int o = 0; o < D; o++) x[t * D + o] += k.CvPoB[o] + Dot(k.CvPoW, o * D, dw, t * D, D);

            // seconda metà FFN e normalizzazione finale del blocco
            FeedForward(x, T, k.F2LnW, k.F2LnB, k.F2W1, k.F2B1, k.F2W2, k.F2B2, s);
            for (int t = 0; t < T; t++) LayerNorm(x, t * D, x, t * D, k.FnW, k.FnB);
        }

        private static void FeedForward(float[] x, int T, float[] lnW, float[] lnB, float[] w1, float[] b1, float[] w2, float[] b2, Scratch s)
        {
            var ln = s.H2; var h = s.H;
            for (int t = 0; t < T; t++)
            {
                LayerNorm(x, t * D, ln, 0, lnW, lnB);
                for (int o = 0; o < Ffn; o++)
                {
                    float v = b1[o] + Dot(w1, o * D, ln, 0, D);
                    h[o] = v * Sigmoid(v);
                }
                for (int o = 0; o < D; o++) x[t * D + o] += 0.5f * (b2[o] + Dot(w2, o * Ffn, h, 0, Ffn));
            }
        }

        private static float Q(float v, float scale)
        {
            float q = MathF.Round(v / scale);   // arrotondamento al pari, come QuantizeLinear
            if (q < 0) q = 0; else if (q > 255) q = 255;
            return q * scale;
        }

        private static float Sigmoid(float v) => 1f / (1f + MathF.Exp(-v));

        /// <summary>GroupNorm (media e varianza su gruppi di canali e su tutto il tempo), scala e scarto per canale, ReLU.</summary>
        private static void GroupNormRelu(float[] a, int channels, int perChannel, int groups, float[] scale, float[] bias)
        {
            int cpg = channels / groups;
            for (int g = 0; g < groups; g++)
            {
                int start = g * cpg * perChannel, len = cpg * perChannel;
                double sum = 0;
                for (int i = 0; i < len; i++) sum += a[start + i];
                double mean = sum / len, var = 0;
                for (int i = 0; i < len; i++) { double d = a[start + i] - mean; var += d * d; }
                float inv = (float)(1.0 / Math.Sqrt(var / len + 1e-5)), m = (float)mean;
                for (int c = g * cpg; c < (g + 1) * cpg; c++)
                    for (int i = 0; i < perChannel; i++)
                    {
                        int idx = c * perChannel + i;
                        float v = (a[idx] - m) * inv * scale[c] + bias[c];
                        a[idx] = v > 0 ? v : 0;
                    }
            }
        }

        private static void LayerNorm(float[] src, int so, float[] dst, int dOff, float[] w, float[] b)
        {
            float sum = 0;
            for (int i = 0; i < D; i++) sum += src[so + i];
            float mean = sum / D, var = 0;
            for (int i = 0; i < D; i++) { float d = src[so + i] - mean; var += d * d; }
            float inv = 1f / MathF.Sqrt(var / D + 1e-5f);
            for (int i = 0; i < D; i++) dst[dOff + i] = (src[so + i] - mean) * inv * w[i] + b[i];
        }

        private static float Dot(float[] a, int ao, float[] b, int bo, int n)
        {
            var va = MemoryMarshal.Cast<float, Vector<float>>(new ReadOnlySpan<float>(a, ao, n));
            var vb = MemoryMarshal.Cast<float, Vector<float>>(new ReadOnlySpan<float>(b, bo, n));
            var acc = Vector<float>.Zero;
            for (int i = 0; i < va.Length; i++) acc += va[i] * vb[i];
            float s = Vector.Dot(acc, Vector<float>.One);
            for (int i = va.Length * Vector<float>.Count; i < n; i++) s += a[ao + i] * b[bo + i];
            return s;
        }

        private static void Axpy(float k, float[] src, int so, float[] dst, int dOff, int n)
        {
            var vs = MemoryMarshal.Cast<float, Vector<float>>(new ReadOnlySpan<float>(src, so, n));
            var vd = MemoryMarshal.Cast<float, Vector<float>>(new Span<float>(dst, dOff, n));
            var vk = new Vector<float>(k);
            for (int i = 0; i < vs.Length; i++) vd[i] += vk * vs[i];
            for (int i = vs.Length * Vector<float>.Count; i < n; i++) dst[dOff + i] += k * src[so + i];
        }
    }

    /// <summary>
    /// Un canale di decodifica DeepCW sul flusso audio a 8 kHz. Lo spettrogramma si calcola direttamente a 8 kHz
    /// (finestra di Hann di 640 campioni = 80 ms, passo 120 = 15 ms, tre righe a −12,5 / 0 / +12,5 Hz dal tono):
    /// è lo stesso spettrogramma del modello originale (3200 Hz, 256 punti, passo 48) senza ricampionare.
    /// Ogni secondo la rete ascolta gli ultimi ~6 s (al massimo 12) su un thread a parte; le finestre successive si
    /// cuciono mediando le probabilità come nell'esempio di deepcw-engine, e il testo esce quando è stabile.
    /// Una sintonia fine automatica (AFC) tiene le tre righe centrate sul segnale entro la larghezza scelta.
    /// </summary>
    public sealed class DeepCwChannel
    {
        private const int Fs = 8000, Win = 640, Hop = 120, OutHop = 2 * Hop;
        private const int StepSamples = Fs, FirstSamples = 2 * Fs, MaxSegmentSamples = 12 * Fs;
        private const double FramesPerSecond = (double)Fs / OutHop;
        private static readonly int LeftContextFrames = (int)Math.Round(4.0 * Fs / OutHop);
        private static readonly int FreezeGuardFrames = (int)Math.Round(2.0 * Fs / OutHop);
        private const int WordBoundaryFrames = 67;   // 134 passi d'ingresso / 2
        private const float NoiseQuantile = 0.9f;

        private readonly DeepCwModel _model;
        private readonly DeepCwModel.Scratch _scratch = new();
        private readonly float[] _window = new float[Win];

        // campioni recenti (anello) e frame dello spettrogramma (magnitudini grezze)
        private readonly float[] _ring = new float[2048];
        private long _samples;          // campioni ricevuti in tutto
        private long _nextFrame;        // prossimo frame da calcolare (centrato sul campione 120·g)
        private readonly object _specLock = new();
        private float[] _spec = new float[3 * 2048];
        private long _specBase;         // indice globale del primo frame conservato
        private long _originFrame;      // frame dell'ultimo azzeramento: il tempo del canale parte da qui
        private int _specCount;

        private double _center;          // frequenza delle tre righe
        private double _nominal, _afcRange;
        private float[][] _cos = new float[3][], _sin = new float[3][];

        // AFC: potenza media su 21 scostamenti
        private const int AfcSteps = 21;
        private readonly double[] _afcPow = new double[AfcSteps];
        private float[][] _afcCos = new float[AfcSteps][], _afcSin = new float[AfcSteps][];
        private double _afcStep = 5;
        private int _afcCounter;

        // lavoro della rete
        private int _busy;
        private long _lastEnd;
        private readonly Stitcher _st = new();
        private bool _emitted;
        private int _generation;

        public event Action<string>? Text;
        /// <summary>Solo per le prove: la rete gira nel thread chiamante invece che in un thread a parte.</summary>
        public bool Synchronous { get; set; }
        public double CenterHz => _center;
        public string LastError { get; private set; } = "";

        public DeepCwChannel(DeepCwModel model, double freqHz, double rangeHz)
        {
            _model = model;
            for (int n = 0; n < Win; n++) _window[n] = 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * n / Win);   // Hann periodica
            Configure(freqHz, rangeHz);
        }

        /// <summary>Cambia il tono (riparte da capo se si sposta di più di 5 Hz) e il campo dell'AFC.</summary>
        public void Configure(double freqHz, double rangeHz)
        {
            freqHz = Math.Clamp(freqHz, 100, 3500);
            _afcRange = Math.Clamp(rangeHz / 2, 15, 100);
            if (Math.Abs(freqHz - _nominal) > 5 || _cos[0] == null)
            {
                _nominal = freqHz;
                SetCenter(freqHz);
                BuildAfcTables();
                Reset();
            }
            else BuildAfcTables();
        }

        public void Reset()
        {
            lock (_specLock)
            {
                Interlocked.Increment(ref _generation);
                _specBase = _nextFrame; _specCount = 0; _originFrame = _nextFrame;
                _lastEnd = _samples;
                _st.Clear();
                _emitted = false;
                Array.Clear(_afcPow);
            }
        }

        private void SetCenter(double hz)
        {
            _center = hz;
            for (int k = 0; k < 3; k++)
            {
                double f = hz + (k - 1) * 12.5;
                var c = new float[Win]; var s = new float[Win];
                for (int n = 0; n < Win; n++)
                {
                    double ph = 2 * Math.PI * f * n / Fs;
                    c[n] = (float)Math.Cos(ph) * _window[n];
                    s[n] = (float)Math.Sin(ph) * _window[n];
                }
                _cos[k] = c; _sin[k] = s;
            }
        }

        private void BuildAfcTables()
        {
            _afcStep = _afcRange * 2 / (AfcSteps - 1);
            for (int k = 0; k < AfcSteps; k++)
            {
                double f = _nominal - _afcRange + k * _afcStep;
                var c = new float[Win / 2]; var s = new float[Win / 2];
                // finestra più corta (40 ms) e decimata di 2: basta per trovare il picco, costa un quarto
                for (int n = 0; n < Win / 2; n++)
                {
                    double ph = 2 * Math.PI * f * (2 * n) / Fs;
                    float w = 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * n / (Win / 2));
                    c[n] = (float)Math.Cos(ph) * w; s[n] = (float)Math.Sin(ph) * w;
                }
                _afcCos[k] = c; _afcSin[k] = s;
            }
            Array.Clear(_afcPow);
        }

        /// <summary>Dal thread audio: campioni a 8 kHz.</summary>
        public void Process(short[] x, int count)
        {
            for (int i = 0; i < count; i++)
            {
                _ring[_samples & (_ring.Length - 1)] = x[i] / 32768f;
                _samples++;
                // frame g pronto quando ci sono i campioni fino a 120·g + 320
                while (_nextFrame * Hop + Win / 2 <= _samples) ComputeFrame();
            }
            if (_samples - _lastEnd >= StepSamples && _samples - Win / 2 - _originFrame * Hop >= FirstSamples && Volatile.Read(ref _busy) == 0)
            {
                _lastEnd = _samples;
                Interlocked.Exchange(ref _busy, 1);
                long end = _samples - Win / 2;
                int gen = _generation;
                if (Synchronous)
                {
                    try { RunStep(end, gen); } finally { Volatile.Write(ref _busy, 0); }
                    return;
                }
                Task.Run(() =>
                {
                    try { RunStep(end, gen); }
                    catch (Exception ex) { LastError = ex.Message; }
                    finally { Volatile.Write(ref _busy, 0); }
                });
            }
        }

        private void ComputeFrame()
        {
            long g = _nextFrame++;
            long start = g * Hop - Win / 2;
            float m0 = 0, m1 = 0, m2 = 0;
            for (int k = 0; k < 3; k++)
            {
                float re = 0, im = 0;
                var c = _cos[k]; var s = _sin[k];
                for (int n = 0; n < Win; n++)
                {
                    long idx = start + n;
                    if (idx < 0) continue;
                    float v = _ring[idx & (_ring.Length - 1)];
                    re += v * c[n]; im -= v * s[n];
                }
                float mag = MathF.Sqrt(re * re + im * im);
                if (k == 0) m0 = mag; else if (k == 1) m1 = mag; else m2 = mag;
            }
            lock (_specLock)
            {
                if (_specCount * 3 >= _spec.Length)
                {
                    // tiene gli ultimi ~15 s
                    int keep = 1000;
                    int drop = _specCount - keep;
                    Array.Copy(_spec, drop * 3, _spec, 0, keep * 3);
                    _specBase += drop; _specCount = keep;
                }
                if (g < _specBase) return;
                if (g != _specBase + _specCount) { _specBase = g; _specCount = 0; }
                _spec[_specCount * 3] = m0; _spec[_specCount * 3 + 1] = m1; _spec[_specCount * 3 + 2] = m2;
                _specCount++;
            }
            if ((++_afcCounter & 3) == 0) UpdateAfc(start);
        }

        private void UpdateAfc(long start)
        {
            for (int k = 0; k < AfcSteps; k++)
            {
                float re = 0, im = 0;
                var c = _afcCos[k]; var s = _afcSin[k];
                for (int n = 0; n < c.Length; n++)
                {
                    long idx = start + 2 * n;
                    if (idx < 0) continue;
                    float v = _ring[idx & (_ring.Length - 1)];
                    re += v * c[n]; im -= v * s[n];
                }
                _afcPow[k] = _afcPow[k] * 0.98 + (re * re + im * im) * 0.02;   // ~3 s
            }
            int best = 0;
            for (int k = 1; k < AfcSteps; k++) if (_afcPow[k] > _afcPow[best]) best = k;
            var sorted = (double[])_afcPow.Clone();
            Array.Sort(sorted);
            double med = sorted[AfcSteps / 2];
            if (med <= 0 || _afcPow[best] < 3 * med) return;   // nessun segnale chiaro: resta dov'è
            // picco affinato con la parabola sui tre punti vicini
            double off = 0;
            if (best > 0 && best < AfcSteps - 1)
            {
                double y0 = _afcPow[best - 1], y1 = _afcPow[best], y2 = _afcPow[best + 1];
                double den = y0 - 2 * y1 + y2;
                if (den < 0) off = Math.Clamp(0.5 * (y0 - y2) / den, -0.5, 0.5);
            }
            double target = _nominal - _afcRange + (best + off) * _afcStep;
            if (Math.Abs(target - _center) >= 4) SetCenter(_center + (target - _center) * 0.5);
        }

        private float[] _segment = Array.Empty<float>(), _logits = Array.Empty<float>();

        private void RunStep(long endSample, int gen)
        {
            int startFrame;
            float[] seg;
            int n;
            lock (_specLock)
            {
                if (gen != _generation) return;
                long end = endSample - _originFrame * Hop;
                startFrame = _st.WindowStartFrame(end);
                long g0 = _originFrame + 2L * startFrame;
                n = (int)(1 + (end - (long)startFrame * OutHop) / Hop);
                int avail = (int)(_specBase + _specCount - g0);
                if (n > avail) n = avail;
                if (n < 8 || g0 < _specBase) return;
                if (_segment.Length < n * 3) _segment = new float[n * 3 + 300];
                Array.Copy(_spec, (int)(g0 - _specBase) * 3, _segment, 0, n * 3);
                seg = _segment;
            }
            Normalize(seg, n);
            int to = DeepCwModel.OutputFrames(n);
            if (_logits.Length < to * DeepCwModel.Classes) _logits = new float[(to + 100) * DeepCwModel.Classes];
            _model.Forward(seg, n, _logits, _scratch);
            if (gen != _generation) return;
            _st.AddWindow(startFrame, _logits, to, false);
            var committed = _st.Take(false);
            if (committed is { } c && c.Text.Length > 0)
            {
                string text = (c.PrependSpace && _emitted ? " " : "") + c.Text;
                _emitted = true;
                Text?.Invoke(text);
            }
        }

        private float[] _sortBuf = Array.Empty<float>();

        /// <summary>log1p(x / rumore), con il rumore stimato dal 90° percentile diviso il fattore di Rayleigh.</summary>
        private void Normalize(float[] s, int n)
        {
            int len = n * 3;
            if (_sortBuf.Length < len) _sortBuf = new float[len + 300];
            Array.Copy(s, _sortBuf, len);
            Array.Sort(_sortBuf, 0, len);
            float rayleigh = MathF.Sqrt(-2f * MathF.Log(1f - NoiseQuantile));
            float noise = Math.Max(_sortBuf[(int)Math.Floor(NoiseQuantile * (len - 1))] / rayleigh, Math.Max(_sortBuf[len - 1] * 1e-3f, 1e-5f));
            for (int i = 0; i < len; i++) s[i] = MathF.Log(1f + s[i] / noise);
        }

        public readonly record struct LaneText(string Text, bool PrependSpace);

        /// <summary>Cucitura delle finestre e decodifica CTC golosa (dall'esempio di deepcw-engine).</summary>
        private sealed class Stitcher
        {
            private const int C = DeepCwModel.Classes, BlankI = DeepCwModel.Blank, SpaceI = DeepCwModel.SpaceIndex;
            private const float MinViewWeight = 1e-3f, Uncovered = -30f;
            private int _rowBase, _rows;
            private float[] _sums = new float[512 * C], _weights = new float[512];
            private int _coveredEnd, _frozenEnd, _committedEnd;
            private int _prevSymbol;   // 0 nessuno, 1 carattere, 2 spazio
            private int _blankFrames;
            private bool _hasCommitted;
            private float[] _lp = Array.Empty<float>(), _dil = Array.Empty<float>(), _scores = Array.Empty<float>();
            private int[] _argmax = Array.Empty<int>(), _idx = Array.Empty<int>();

            public void Clear()
            {
                _rowBase = 0; _rows = 0; _coveredEnd = 0; _frozenEnd = 0; _committedEnd = 0;
                _prevSymbol = 0; _blankFrames = 0; _hasCommitted = false;
            }

            private int ContextStartFrame => Math.Max(0, _frozenEnd - LeftContextFrames);

            public int WindowStartFrame(long endSample) =>
                Math.Max(ContextStartFrame, (int)Math.Ceiling((endSample - MaxSegmentSamples) / (double)OutHop));

            private static float Smooth(double v) { double t = Math.Clamp(v, 0, 1); return (float)(t * t * (3 - 2 * t)); }

            public void AddWindow(int startFrame, float[] logits, int frames, bool final)
            {
                if (frames <= 0) { if (final) _frozenEnd = _coveredEnd; return; }
                int endFrame = startFrame + frames;
                EnsureRows(endFrame);
                if (_lp.Length < frames * C) { _lp = new float[frames * C + 1000]; _dil = new float[frames * C + 1000]; }
                for (int t = 0; t < frames; t++) LogSoftmax(logits, t * C, _lp, t * C);
                // dilatazione di un frame per i caratteri (non per il vuoto), poi di nuovo log-softmax
                for (int t = 0; t < frames; t++)
                {
                    for (int k = 0; k < C; k++)
                    {
                        float v = _lp[t * C + k];
                        if (k != BlankI)
                        {
                            if (t > 0) v = Math.Max(v, _lp[(t - 1) * C + k]);
                            if (t < frames - 1) v = Math.Max(v, _lp[(t + 1) * C + k]);
                        }
                        _dil[t * C + k] = v;
                    }
                    LogSoftmax(_dil, t * C, _dil, t * C);
                }
                for (int f = Math.Max(0, _frozenEnd - startFrame); f < frames; f++)
                {
                    double left = startFrame == 0 ? double.PositiveInfinity : f / FramesPerSecond;
                    double right = final ? double.PositiveInfinity : (frames - 1 - f) / FramesPerSecond;
                    float w = Math.Max(MinViewWeight, Smooth(left / 2.0) * Smooth(right / 1.0));
                    int row = startFrame + f - _rowBase;
                    for (int k = 0; k < C; k++) _sums[row * C + k] += w * _dil[f * C + k];
                    _weights[row] += w;
                }
                _coveredEnd = Math.Max(_coveredEnd, endFrame);
                _frozenEnd = final ? _coveredEnd : Math.Max(_frozenEnd, endFrame - FreezeGuardFrames);
            }

            private static void LogSoftmax(float[] src, int so, float[] dst, int dOff)
            {
                float max = float.NegativeInfinity;
                for (int k = 0; k < C; k++) if (src[so + k] > max) max = src[so + k];
                double sum = 0;
                for (int k = 0; k < C; k++) sum += Math.Exp(src[so + k] - max);
                float lse = max + (float)Math.Log(sum);
                for (int k = 0; k < C; k++) dst[dOff + k] = src[so + k] - lse;
            }

            private void EnsureRows(int endFrame)
            {
                int need = endFrame - _rowBase;
                if (need <= _rows) return;
                if (need > _weights.Length)
                {
                    int cap = need + 256;
                    Array.Resize(ref _weights, cap);
                    Array.Resize(ref _sums, cap * C);
                }
                Array.Clear(_weights, _rows, need - _rows);
                Array.Clear(_sums, _rows * C, (need - _rows) * C);
                _rows = need;
            }

            private void DropRowsBefore(int frame)
            {
                int drop = Math.Min(frame - _rowBase, _rows);
                if (drop <= 0) return;
                Array.Copy(_weights, drop, _weights, 0, _rows - drop);
                Array.Copy(_sums, drop * C, _sums, 0, (_rows - drop) * C);
                _rows -= drop; _rowBase += drop;
            }

            private readonly record struct Span(int Index, int Start, int End);

            public LaneText? Take(bool final)
            {
                int startFrame = _committedEnd;
                int n = _coveredEnd - startFrame;
                if (n <= 0) return null;
                bool startsWord = !_hasCommitted || _prevSymbol == 2;
                if (_scores.Length < n * C) { _scores = new float[n * C + 1000]; _argmax = new int[n + 100]; _idx = new int[n + 100]; }
                for (int t = 0; t < n; t++)
                {
                    int row = startFrame + t - _rowBase;
                    float w = row >= 0 && row < _rows ? _weights[row] : 0;
                    for (int k = 0; k < C; k++)
                        _scores[t * C + k] = w > 0 ? _sums[row * C + k] / w : (k == BlankI ? 0 : Uncovered);
                }
                var spans = DecodeGreedy(n);
                for (int i = 0; i < spans.Count; i++) spans[i] = spans[i] with { Start = spans[i].Start + startFrame, End = spans[i].End + startFrame };

                long commitLimit = final ? long.MaxValue : _frozenEnd;
                int committedCount = 0;
                for (int i = 0; i < spans.Count; i++)
                {
                    if (spans[i].End + 1 >= commitLimit) break;
                    if (spans[i].Index != SpaceI) committedCount = i + 1;
                }
                LaneText? committed = null;
                if (committedCount > 0)
                {
                    committed = ToText(spans, 0, committedCount, startsWord);
                    _hasCommitted = true;
                    _committedEnd = spans[committedCount - 1].End + 1;
                    _prevSymbol = 1;
                    _blankFrames = 0;
                }
                int nextStart = int.MaxValue;
                for (int i = committedCount; i < spans.Count; i++) if (spans[i].Index != SpaceI) { nextStart = spans[i].Start; break; }
                long releaseEnd = Math.Min(final ? _coveredEnd : _frozenEnd, (long)nextStart) - 1;
                int ps = _prevSymbol, bf = _blankFrames;
                for (long f = _committedEnd; f < releaseEnd; f++)
                {
                    if (_argmax[f - startFrame] == SpaceI) { ps = 2; bf = 0; }
                    else bf++;
                }
                if (releaseEnd > _committedEnd)
                {
                    _prevSymbol = ps; _blankFrames = bf;
                    _committedEnd = (int)releaseEnd;
                }
                DropRowsBefore(_committedEnd);
                return committed;
            }

            private List<Span> DecodeGreedy(int n)
            {
                for (int t = 0; t < n; t++)
                {
                    int best = 0;
                    for (int k = 1; k < C; k++) if (_scores[t * C + k] > _scores[t * C + best]) best = k;
                    _argmax[t] = best; _idx[t] = best;
                }
                // lunghe pause senza caratteri fra due parole: spazio
                int previous = _prevSymbol == 1 ? -2 : _prevSymbol == 2 ? SpaceI : -1;
                int fr = 0;
                while (fr < n)
                {
                    if (_idx[fr] != BlankI) { previous = _idx[fr]; fr++; continue; }
                    int runStart = fr;
                    while (fr < n && _idx[fr] == BlankI) fr++;
                    int following = fr < n ? _idx[fr] : -1;
                    int runLength = fr - runStart + (runStart == 0 ? _blankFrames : 0);
                    if (runLength >= WordBoundaryFrames && previous != -1 && previous != SpaceI && following >= 0 && following != SpaceI)
                        for (int i = runStart; i < fr; i++) _idx[i] = SpaceI;
                }
                var spans = new List<Span>();
                int prevIndex = -1;
                int active = -1;
                for (int t = 0; t < n; t++)
                {
                    int index = _idx[t];
                    if (index == BlankI) { prevIndex = -1; active = -1; continue; }
                    if (index == prevIndex)
                    {
                        if (active >= 0) spans[active] = spans[active] with { End = t };
                        continue;
                    }
                    prevIndex = index;
                    if (index >= DeepCwModel.Chars.Length) { active = -1; continue; }
                    spans.Add(new Span(index, t, t));
                    active = spans.Count - 1;
                }
                return spans;
            }

            private static LaneText ToText(List<Span> spans, int from, int to, bool prependSpace)
            {
                var sb = new StringBuilder();
                bool leading = prependSpace, pending = false;
                for (int i = from; i < to; i++)
                {
                    if (spans[i].Index == SpaceI)
                    {
                        if (sb.Length == 0) leading = true; else pending = true;
                        continue;
                    }
                    if (pending) { sb.Append(' '); pending = false; }
                    sb.Append(DeepCwModel.Chars[spans[i].Index]);
                }
                return new LaneText(sb.ToString(), leading);
            }
        }
    }
}
