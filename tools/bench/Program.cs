using System;
using System.Diagnostics;
using System.IO;
using IpTrxCtrl.Audio;

namespace IpTrxCtrl.Audio
{
    // al posto del motore audio vero: solo le costanti che usano i componenti misurati
    public sealed class AudioEngine { public const int SampleRate = 8000, FrameMs = 40, FrameSamples = SampleRate * FrameMs / 1000; }
}

public static class Bench
{
    const int Frames = 1500;   // 60 s di audio
    static byte[][] MakeAudio()
    {
        var rnd = new Random(1);
        var frames = new byte[Frames][];
        double ph = 0;
        for (int f = 0; f < Frames; f++)
        {
            var b = new byte[640];
            for (int i = 0; i < 320; i++)
            {
                int n = f * 320 + i;
                double pitch = 140 + 40 * Math.Sin(n * 0.0007);
                ph += 2 * Math.PI * pitch / 8000;
                double voiced = ((n / 4000) % 3 != 0) ? 1 : 0;
                double v = voiced * 0.25 * (Math.Sin(ph) + 0.5 * Math.Sin(2 * ph) + 0.3 * Math.Sin(3 * ph)) + 0.05 * (rnd.NextDouble() * 2 - 1);
                short s = (short)Math.Clamp(v * 32767, -32768, 32767);
                b[2 * i] = (byte)s; b[2 * i + 1] = (byte)(s >> 8);
            }
            frames[f] = b;
        }
        return frames;
    }

    static void Measure(string name, Action<byte[]> work, byte[][] frames)
    {
        for (int i = 0; i < 100; i++) work((byte[])frames[i].Clone());   // riscaldamento (JIT)
        GC.Collect(); GC.WaitForPendingFinalizers();
        long alloc0 = GC.GetAllocatedBytesForCurrentThread();
        var copies = new byte[Frames][];
        for (int i = 0; i < Frames; i++) copies[i] = (byte[])frames[i].Clone();
        long allocCopies = GC.GetAllocatedBytesForCurrentThread() - alloc0;
        var t0 = Process.GetCurrentProcess().TotalProcessorTime;
        var sw = Stopwatch.StartNew();
        long a0 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < Frames; i++) work(copies[i]);
        sw.Stop();
        long a1 = GC.GetAllocatedBytesForCurrentThread();
        double usPerFrame = sw.Elapsed.TotalMilliseconds * 1000 / Frames;
        double corePct = usPerFrame / 40000.0 * 100;
        Console.WriteLine($"{name,-38} {usPerFrame,9:F1} µs/blocco  {corePct,6:F2} % di un core  {(a1 - a0) / (double)Frames,8:F0} byte allocati/blocco");
    }

    public static void Main()
    {
        Console.WriteLine($"{RuntimeInfo()}");
        var frames = MakeAudio();
        var enc = new OpusTx(); enc.SetBitrate(16000);
        Measure("Opus codifica 16 kbit/s", f => enc.Encode(f, f.Length), frames);
        var enc2 = new OpusTx();
        var packets = new byte[Frames][];
        for (int i = 0; i < Frames; i++) packets[i] = enc2.Encode(frames[i], 640);
        var dec = new OpusRx(); uint seq = 0;
        Measure("Opus decodifica", f => dec.Decode(++seq, packets[seq % Frames]), frames);
        var nrv = new NeuralDenoiser { Enabled = true };
        Measure("NR neurale HamNoise (fonia)", f => nrv.Process(f, f.Length, false), frames);
        var nrc = new NeuralDenoiser { Enabled = true };
        Measure("NR neurale HamNoise (CW)", f => nrc.Process(f, f.Length, true), frames);
        var sq = new VoiceSquelch { Enabled = true };
        Measure("Squelch vocale", f => sq.Process(f, f.Length), frames);
        var shorts = new short[320];
        void ToShort(byte[] f) { for (int i = 0; i < 320; i++) shorts[i] = (short)(f[2 * i] | f[2 * i + 1] << 8); }
        var cw = new CwDecoder(600, 100);
        Measure("Decodificatore CW (1 canale)", f => { ToShort(f); cw.Process(shorts, 320); }, frames);
        var cws = new CwDecoder[6]; for (int i = 0; i < 6; i++) cws[i] = new CwDecoder(400 + 100 * i, 100);
        Measure("Decodificatore CW (6 canali)", f => { ToShort(f); foreach (var d in cws) d.Process(shorts, 320); }, frames);
        var sp = new Spectrum(); int rows = 0; sp.Row += _ => rows++;
        Measure("Spettro della cascata CW", f => { ToShort(f); sp.Process(shorts, 320); }, frames);
        Console.WriteLine($"memoria gestita dopo le prove: {GC.GetTotalMemory(true) / 1024.0 / 1024:F1} MB");
        int fails = DeepCwTests();
        if (fails > 0) { Console.WriteLine($"DeepCW: {fails} prove fallite"); Environment.Exit(1); }
    }

    // ------------------------------------------------------------------ DeepCW
    static int DeepCwTests()
    {
        int fails = 0;
        var model = DeepCwModel.Shared;
        // 1) uscita della rete identica a onnxruntime (deepcw-ref.bin: spettrogramma e log-probabilità di riferimento)
        string refPath = Path.Combine(AppContext.BaseDirectory, "deepcw-ref.bin");
        using (var r = new BinaryReader(File.OpenRead(refPath)))
        {
            int T = r.ReadInt32(), To = r.ReadInt32();
            var spec = new float[T * 3]; for (int i = 0; i < spec.Length; i++) spec[i] = r.ReadSingle();
            var refOut = new float[To * 42]; for (int i = 0; i < refOut.Length; i++) refOut[i] = r.ReadSingle();
            var outp = new float[To * 42];
            var scr = new DeepCwModel.Scratch();
            model.Forward(spec, T, outp, scr);
            // confronto sulle probabilità (le log-probabilità vicine a −30 non contano) e sul carattere più probabile
            double maxErr = 0, maxLogErr = 0; int argDiff = 0;
            for (int t = 0; t < To; t++)
            {
                int am = 0, ar = 0;
                for (int k = 0; k < 42; k++)
                {
                    int i = t * 42 + k;
                    maxErr = Math.Max(maxErr, Math.Abs(Math.Exp(outp[i]) - Math.Exp(refOut[i])));
                    if (refOut[i] > -10) maxLogErr = Math.Max(maxLogErr, Math.Abs(outp[i] - refOut[i]));
                    if (outp[i] > outp[t * 42 + am]) am = k;
                    if (refOut[i] > refOut[t * 42 + ar]) ar = k;
                }
                if (am != ar) argDiff++;
            }
            bool ok = maxErr < 5e-3 && argDiff == 0;
            Console.WriteLine($"DeepCW rete contro onnxruntime: probabilità ±{maxErr:E2}, log-prob. (> −10) ±{maxLogErr:E2}, caratteri diversi {argDiff}/{To} {(ok ? "OK" : "SBAGLIATO")}");
            if (!ok) fails++;
            foreach (int frames in new[] { 401, 801 })
            {
                var sp = new float[frames * 3]; Array.Copy(spec, sp, Math.Min(spec.Length, sp.Length));
                for (int i = spec.Length; i < sp.Length; i++) sp[i] = spec[i % spec.Length];
                var o = new float[DeepCwModel.OutputFrames(frames) * 42];
                model.Forward(sp, frames, o, scr);
                var sw = Stopwatch.StartNew();
                for (int k = 0; k < 5; k++) model.Forward(sp, frames, o, scr);
                Console.WriteLine($"DeepCW una finestra di {frames * 15 / 1000.0:F0} s: {sw.Elapsed.TotalMilliseconds / 5:F1} ms");
            }
        }
        // 2) decodifica in flusso di CW sintetico
        var tests = new (string text, double wpm, double tone, double tuned, double snr, string expect)[]
        {
            ("CQ CQ DE IC8TEM IC8TEM K", 22, 650, 650, 0, "IC8TEM"),
            ("TEST DE IK0ABC 5NN 599 TU", 28, 650, 650, -8, "IK0ABC"),
            ("CQ TEST DE IC8TEM", 18, 712, 700, -3, "IC8TEM"),
            ("VVV DE IC8TEM 73", 35, 810, 800, 0, "IC8TEM"),
        };
        foreach (var t in tests)
        {
            var audio = SynthCw(t.text, t.wpm, t.tone, t.snr);
            var ch = new DeepCwChannel(model, t.tuned, 100) { Synchronous = true };
            var sb = new System.Text.StringBuilder();
            ch.Text += x => sb.Append(x);
            var blk = new short[320];
            var p0 = Process.GetCurrentProcess().TotalProcessorTime;
            for (int i = 0; i + 320 <= audio.Length; i += 320) { Array.Copy(audio, i, blk, 0, 320); ch.Process(blk, 320); }
            double cpu = (Process.GetCurrentProcess().TotalProcessorTime - p0).TotalSeconds / (audio.Length / 8000.0) * 100;
            bool ok = sb.ToString().Contains(t.expect);
            Console.WriteLine($"DeepCW {t.wpm} WPM, tono {t.tone} Hz su {t.tuned} Hz, SNR {t.snr} dB: «{sb.ToString().Trim()}» ({t.text}) · {cpu:F2} % di un core · AFC {ch.CenterHz:F0} Hz {(ok ? "OK" : "SBAGLIATO")}");
            if (!ok) fails++;
        }
        return fails;
    }

    static readonly System.Collections.Generic.Dictionary<char, string> Morse = new()
    {
        ['A'] = ".-", ['B'] = "-...", ['C'] = "-.-.", ['D'] = "-..", ['E'] = ".", ['F'] = "..-.", ['G'] = "--.", ['H'] = "....", ['I'] = "..", ['J'] = ".---",
        ['K'] = "-.-", ['L'] = ".-..", ['M'] = "--", ['N'] = "-.", ['O'] = "---", ['P'] = ".--.", ['Q'] = "--.-", ['R'] = ".-.", ['S'] = "...", ['T'] = "-",
        ['U'] = "..-", ['V'] = "...-", ['W'] = ".--", ['X'] = "-..-", ['Y'] = "-.--", ['Z'] = "--..", ['0'] = "-----", ['1'] = ".----", ['2'] = "..---",
        ['3'] = "...--", ['4'] = "....-", ['5'] = ".....", ['6'] = "-....", ['7'] = "--...", ['8'] = "---..", ['9'] = "----.", ['/'] = "-..-.", ['?'] = "..--..",
    };

    /// <summary>CW a 8 kHz con fronti morbidi da 5 ms e rumore bianco; SNR riferito a 2500 Hz.</summary>
    static short[] SynthCw(string text, double wpm, double tone, double snrDb)
    {
        double dot = 1.2 / wpm;
        var env = new System.Collections.Generic.List<float>();
        void Add(float v, double units) { int n = (int)Math.Round(units * dot * 8000); for (int i = 0; i < n; i++) env.Add(v); }
        Add(0, 7);
        foreach (var w in text.Split(' '))
        {
            foreach (char c in w)
            {
                foreach (char s in Morse[c]) { Add(1, s == '.' ? 1 : 3); Add(0, 1); }
                Add(0, 2);
            }
            Add(0, 4);
        }
        Add(0, 7);
        Add(0, 4.0 / dot);   // 4 s di coda: il testo esce quando la finestra è passata
        int k = 40;
        var sm = new float[env.Count];
        for (int i = 0; i < env.Count; i++) { double a = 0; int c = 0; for (int j = -k; j <= k; j++) { int q = i + j; if (q >= 0 && q < env.Count) { a += env[q]; c++; } } sm[i] = (float)(a / c); }
        // rumore con un generatore congruenziale a 64 bit: lo stesso audio si rifà in Python (tools/bench/deepcw_ref.py)
        ulong st = 12345;
        double U() { st = st * 6364136223846793005UL + 1442695040888963407UL; return ((st >> 11) + 0.5) / 9007199254740992.0; }
        double ps = 0.3 * 0.3 / 2, pn = ps / Math.Pow(10, snrDb / 10) * (4000.0 / 2500.0), sd = Math.Sqrt(pn);
        var o = new short[env.Count];
        for (int i = 0; i < o.Length; i++)
        {
            double u1 = U(), u2 = U();
            double g = Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
            double v = 0.3 * sm[i] * Math.Sin(2 * Math.PI * tone * i / 8000) + sd * g;
            o[i] = (short)Math.Clamp(v * 32767, -32768, 32767);
        }
        return o;
    }

    static string RuntimeInfo() => $".NET {Environment.Version} · {System.Runtime.InteropServices.RuntimeInformation.OSDescription} · {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture} · {Environment.ProcessorCount} core";
}
