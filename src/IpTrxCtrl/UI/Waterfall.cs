using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using IpTrxCtrl.Audio;

namespace IpTrxCtrl.UI
{
    /// <summary>
    /// Cascata 0-2000 Hz: tempo in orizzontale (scorre verso sinistra), frequenza in verticale.
    /// A sinistra la QRG reale di sintonia, a destra lo scostamento dal pitch (000 sul pitch).
    /// Evidenzia la fascia del pitch (200-1000 Hz), la linea del pitch e i segnali aperti in altre finestre.
    /// 0.3.9, come in SkyRoof di VE3NEA: ogni riga è riferita alla propria mediana (il fondo non «respira» con l'AGC),
    /// luminosità e contrasto separati, tavolozze di SkyRoof e, quando le righe dello spettro sono più dei pixel,
    /// il pixel prende il massimo delle righe che copre (i segnali deboli e stretti non spariscono).
    /// </summary>
    public sealed class Waterfall : Control
    {
        private const int Cols = 640;
        private static readonly int Rows = Spectrum.Bins;
        private const double AxisL = 84, AxisR = 48;   // a sinistra la QRG, a destra lo scostamento dal pitch
        private readonly float[] _levels = new float[Cols * Rows];   // [riga dello spettro, colonna]: neper sopra la mediana
        private int[] _pixels = Array.Empty<int>();                   // [pixel verticale, colonna]
        private int _pixH;
        private int _head;   // colonna più vecchia: la prossima riga dello spettro si scrive qui (buffer circolare)
        private WriteableBitmap? _bmp;
        private readonly ConcurrentQueue<float[]> _queue = new();
        private int[] _palette = WaterfallPalettes.Get(0);
        private bool _repaint = true;
        private double _intensity = 50, _contrast = 50;

        public double PitchHz { get; set; } = 600;
        /// <summary>Luminosità 0..100: valori bassi scuriscono il rumore e fanno risaltare i segnali.</summary>
        public double Intensity { get => _intensity; set { _intensity = value; _repaint = true; InvalidateVisual(); } }
        /// <summary>Contrasto 10..100: quanti colori per ogni dB sopra il rumore.</summary>
        public double Contrast { get => _contrast; set { _contrast = value; _repaint = true; InvalidateVisual(); } }
        public int PaletteIndex { set { _palette = WaterfallPalettes.Get(value); _repaint = true; InvalidateVisual(); } }
        public List<(double hz, IBrush brush)> Markers { get; } = new();
        public event Action<double>? FrequencyClicked;

        public Waterfall()
        {
            Array.Fill(_levels, -10f);
            ClipToBounds = true;
            Cursor = new Cursor(StandardCursorType.Cross);
        }

        /// <summary>Chiamato dal thread audio.</summary>
        public void Push(float[] row)
        {
            if (_queue.Count < 256) _queue.Enqueue(row);
        }

        private float[] _sortBuf = new float[Spectrum.Bins];

        /// <summary>Chiamato dal timer dell'interfaccia: aggiunge le righe arrivate e ridisegna.</summary>
        public void Flush()
        {
            bool any = false;
            while (_queue.TryDequeue(out var row))
            {
                any = true;
                // riferimento della riga: la sua mediana (in SkyRoof: log naturale della potenza meno quello della mediana)
                Array.Copy(row, _sortBuf, Rows);
                Array.Sort(_sortBuf);
                float med = _sortBuf[Rows / 2];
                for (int bin = 0; bin < Rows; bin++) _levels[bin * Cols + _head] = (row[bin] - med) / 4.3429448f;   // dB → neper
                if (!_repaint) PaintColumn(_head);
                _head = (_head + 1) % Cols;
            }
            if (any) InvalidateVisual();
        }

        private int ColorOf(float neper)
        {
            // come AudioWaterfallWidget di SkyRoof: indice = −40 + luminosità + livello × contrasto
            int v = (int)(-40 + _intensity + neper * _contrast);
            return _palette[v < 0 ? 0 : v > 255 ? 255 : v];
        }

        private void PaintColumn(int col)
        {
            int h = _pixH;
            if (h <= 0) return;
            double scale = (double)Rows / h;   // righe dello spettro per pixel
            for (int y = 0; y < h; y++)
            {
                float v;
                if (scale > 1)
                {
                    // riduzione: il massimo delle righe coperte dal pixel (in alto le frequenze alte)
                    int lo = (int)Math.Floor((1 - (y + 1.0) / h) * Rows), hi = (int)Math.Ceiling((1 - (double)y / h) * Rows);
                    lo = Math.Clamp(lo, 0, Rows - 1); hi = Math.Clamp(hi, lo + 1, Rows);
                    v = float.NegativeInfinity;
                    for (int bin = lo; bin < hi; bin++) v = Math.Max(v, _levels[bin * Cols + col]);
                }
                else
                {
                    // ingrandimento: interpolazione fra due righe
                    double pos = (1 - (y + 0.5) / h) * Rows - 0.5;
                    int b0 = Math.Clamp((int)Math.Floor(pos), 0, Rows - 1), b1 = Math.Min(b0 + 1, Rows - 1);
                    float a = (float)Math.Clamp(pos - b0, 0, 1);
                    v = _levels[b0 * Cols + col] * (1 - a) + _levels[b1 * Cols + col] * a;
                }
                _pixels[y * Cols + col] = ColorOf(v);
            }
        }

        private static double Y(double hz, double h) => (1 - hz / Spectrum.MaxHz) * h;
        private static double HzAt(double y, double h) => Math.Clamp((1 - y / h) * Spectrum.MaxHz, 0, Spectrum.MaxHz);

        /// <summary>QRG della radio in ricezione (0 = sconosciuta): a sinistra si legge la frequenza reale dei segnali.</summary>
        public long DialHz { get; set; }
        /// <summary>CW-R (banda laterale inferiore): la QRG scende quando il tono sale.</summary>
        public bool Reverse { get; set; }

        private double _hoverY = -1;

        /// <summary>Frequenza reale di un segnale che si sente a <paramref name="audioHz"/>: la radio in CW mostra la
        /// frequenza del segnale che si sente sul pitch.</summary>
        public long QrgAt(double audioHz) => DialHz <= 0 ? 0 : DialHz + (long)Math.Round((Reverse ? -1 : 1) * (audioHz - PitchHz));

        private static string FormatQrg(long hz) => $"{hz / 1_000_000}.{(hz / 1000) % 1000:D3}.{hz % 1000:D3}";
        private static string FormatOffset(double d)
        {
            int v = (int)Math.Round(d);
            return v == 0 ? "000" : (v > 0 ? "+" : "-") + Math.Abs(v).ToString(CultureInfo.InvariantCulture);
        }

        public override void Render(DrawingContext context)
        {
            // prima dell'impaginazione (o con la cascata nascosta) le dimensioni possono essere nulle
            if (Bounds.Width < AxisL + AxisR + 20 || Bounds.Height < 40) return;
            try { RenderCore(context); }
            catch (Exception ex)
            {
                if (!_errorLogged) { _errorLogged = true; Program.LogError("Cascata: " + ex); }
            }
        }

        private bool _errorLogged;

        // bordi dell'immagine calcolati a ogni disegno dalla larghezza delle scritte delle due scale
        private double _x0 = AxisL, _x1 = -1;

        private void RenderCore(DrawingContext context)
        {
            double h = Bounds.Height;

            // scale: a destra lo scostamento dal pitch (000 sul pitch), a sinistra la QRG reale di sintonia
            var axisBrush = Application.Current?.FindResource("B.Muted") as IBrush ?? Brushes.Gray;
            var pitchBrush = new SolidColorBrush(Color.FromRgb(34, 164, 71));
            var tf = new Typeface("Consolas, Menlo, DejaVu Sans Mono, monospace");
            double step = 500;
            foreach (double st in new double[] { 50, 100, 200, 250, 500 })
                if (st / Spectrum.MaxHz * h >= 18) { step = st; break; }
            int kMin = (int)Math.Ceiling((0 - PitchHz) / step), kMax = (int)Math.Floor((Spectrum.MaxHz - PitchHz) / step);
            var ticks = new List<(double y, FormattedText left, FormattedText right)>();
            double wl = 0, wr = 0;
            for (int k = kMin; k <= kMax; k++)
            {
                double f = PitchHz + k * step;
                var brush = k == 0 ? pitchBrush : axisBrush;
                var right = new FormattedText(FormatOffset(k * step), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, 11, brush);
                string leftTxt = DialHz > 0 ? FormatQrg(QrgAt(f)) : f.ToString("0", CultureInfo.InvariantCulture) + " Hz";
                var left = new FormattedText(leftTxt, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, 11, brush);
                ticks.Add((Y(f, h), left, right));
                wl = Math.Max(wl, left.Width);
                wr = Math.Max(wr, right.Width);
            }
            // le scritte entrano sempre per intero (anche a 144 MHz e con caratteri più larghi)
            double x0 = Math.Max(AxisL, Math.Ceiling(wl) + 14);
            double x1 = Bounds.Width - Math.Max(AxisR, Math.Ceiling(wr) + 20);
            if (x1 - x0 < 20) x1 = x0 + 20;
            double w = x1 - x0;
            _x0 = x0; _x1 = x1;

            // altezza dell'immagine = pixel veri del controllo (niente ricampionamento verticale)
            double scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            int pixH = Math.Clamp((int)Math.Round(h * scaling), 16, 2048);
            if (pixH != _pixH || _bmp == null)
            {
                _pixH = pixH;
                _pixels = new int[Cols * pixH];
                _bmp = new WriteableBitmap(new PixelSize(Cols, pixH), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                _repaint = true;
            }
            if (_repaint)
            {
                _repaint = false;
                for (int c = 0; c < Cols; c++) PaintColumn(c);
            }
            using (var fb = _bmp.Lock())
            {
                // dalla colonna più vecchia (a sinistra) alla più nuova (a destra)
                int older = Cols - _head;
                for (int y = 0; y < _pixH; y++)
                {
                    IntPtr line = fb.Address + y * fb.RowBytes;
                    Marshal.Copy(_pixels, y * Cols + _head, line, older);
                    if (_head > 0) Marshal.Copy(_pixels, y * Cols, line + older * 4, _head);
                }
            }
            context.DrawImage(_bmp, new Rect(0, 0, Cols, _pixH), new Rect(x0, 0, w, h));

            // fascia del pitch (senza linea sul pitch: lo indicano la freccia e lo 000 a destra) e decodificatori in più
            double y1000 = Y(1000, h), y200 = Y(200, h), yp = Y(PitchHz, h);
            context.FillRectangle(new SolidColorBrush(Color.FromArgb(26, 124, 242, 154)), new Rect(x0, y1000, w, y200 - y1000));
            foreach (var (hz, brush) in Markers)
            {
                double ym = Y(hz, h);
                context.DrawLine(new Pen(brush, 1, new DashStyle(new double[] { 6, 4 }, 0)), new Point(x0, ym), new Point(x1, ym));
            }

            var tick = new Pen(axisBrush, 1);
            foreach (var (yt, left, right) in ticks)
            {
                context.DrawText(right, new Point(x1 + 16, Math.Clamp(yt - right.Height / 2, 0, h - right.Height)));
                context.DrawText(left, new Point(x0 - 8 - left.Width, Math.Clamp(yt - left.Height / 2, 0, h - left.Height)));
                context.DrawLine(tick, new Point(x0 - 4, yt), new Point(x0, yt));
            }
            var arrow = new StreamGeometry();
            using (var g = arrow.Open())
            {
                g.BeginFigure(new Point(x1 + 2, yp), true);
                g.LineTo(new Point(x1 + 12, yp - 7));
                g.LineTo(new Point(x1 + 12, yp + 7));
                g.EndFigure(true);
            }
            context.DrawGeometry(pitchBrush, null, arrow);

            // sotto il mouse: QRG precisa e scostamento dal pitch
            if (_hoverY >= 0 && _hoverY <= h)
            {
                double f = HzAt(_hoverY, h);
                context.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(160, 255, 255, 255)), 1), new Point(x0, _hoverY), new Point(x1, _hoverY));
                string txt = (DialHz > 0 ? FormatQrg(QrgAt(f)) + "  " : "") + FormatOffset(f - PitchHz) + " Hz";
                var ft = new FormattedText(txt, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, 12, Brushes.White);
                double ty = _hoverY - ft.Height - 4 < 0 ? _hoverY + 4 : _hoverY - ft.Height - 4;
                var box = new Rect(x0 + 6, ty - 1, ft.Width + 10, ft.Height + 2);
                context.FillRectangle(new SolidColorBrush(Color.FromArgb(200, 0, 0, 0)), box);
                context.DrawText(ft, new Point(x0 + 11, ty));
            }
        }

        private bool InImage(Point p) => p.X >= _x0 && p.X <= (_x1 > 0 ? _x1 : Bounds.Width - AxisR);

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var p = e.GetPosition(this);
            _hoverY = InImage(p) ? p.Y : -1;
            InvalidateVisual();
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            _hoverY = -1;
            InvalidateVisual();
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var p = e.GetPosition(this);
            if (!InImage(p)) return;
            double hz = HzAt(p.Y, Bounds.Height);
            FrequencyClicked?.Invoke(Math.Round(hz / 10) * 10);
        }
    }
}
