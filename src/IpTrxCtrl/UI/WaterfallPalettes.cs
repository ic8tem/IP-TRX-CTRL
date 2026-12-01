using System;

namespace IpTrxCtrl.UI
{
    /// <summary>
    /// Tavolozze della cascata. Le prime sei sono quelle di SkyRoof di Alex Shovkoplyas VE3NEA
    /// (Resources/DefaultPalettes.txt, licenza AGPL-3.0, https://github.com/VE3NEA/SkyRoof), interpolate su 256
    /// colori allo stesso modo; l'ultima è la tavolozza originale di IP-TRX-CTRL.
    /// </summary>
    public static class WaterfallPalettes
    {
        public static readonly string[] Names =
        {
            "SkyRoof classica", "SkyRoof verde", "SkyRoof fuoco", "SkyRoof chiara", "SkyRoof spettro", "SkyRoof viola", "IP-TRX-CTRL azzurra",
        };

        private static readonly string[][] Stops =
        {
            new[] { "#000d4e", "#00d8ff", "#b3ff46", "#ffe900", "#ff0000" },
            new[] { "#132a13", "#31572c", "#4f772d", "#90a955", "#ecf39e" },
            new[] { "#000000", "#7c0000", "#ff7c00", "#ffff7c", "#fdffe5" },
            new[] { "#e5fffd", "#7cffff", "#007cff", "#00007c", "#000000" },
            new[] { "#000000", "#00006e", "#00786e", "#28a500", "#d27d00", "#ff211e", "#ffffff" },
            new[] { "#0d004e", "#d800ff", "#ffb346", "#e9ff00", "#00ff00" },
        };

        private static readonly int[][] _cache = new int[Names.Length][];

        public static int[] Get(int index)
        {
            index = Math.Clamp(index, 0, Names.Length - 1);
            return _cache[index] ??= index < Stops.Length ? Interpolate(Stops[index]) : Classic();
        }

        /// <summary>Come Palette.Interpolate di SkyRoof: tappe equidistanti, segmenti lineari, 256 colori.</summary>
        private static int[] Interpolate(string[] hex)
        {
            int cnt = hex.Length - 1;
            var r = new double[256]; var g = new double[256]; var b = new double[256];
            void Set(int i, string h)
            {
                int v = Convert.ToInt32(h.TrimStart('#'), 16);
                r[i] = (v >> 16) & 255; g[i] = (v >> 8) & 255; b[i] = v & 255;
            }
            double dI = 255.0 / cnt;
            Set(0, hex[0]);
            int idxE = 0;
            for (int i = 1; i <= cnt; i++)
            {
                int idxB = idxE;
                idxE = (int)Math.Round(dI * i);
                Set(idxE, hex[i]);
                int n = idxE - idxB;
                for (int k = 1; k < n; k++)
                {
                    double t = (double)k / n;
                    r[idxB + k] = r[idxB] + (r[idxE] - r[idxB]) * t;
                    g[idxB + k] = g[idxB] + (g[idxE] - g[idxB]) * t;
                    b[idxB + k] = b[idxB] + (b[idxE] - b[idxB]) * t;
                }
            }
            var pal = new int[256];
            for (int i = 0; i < 256; i++) pal[i] = unchecked((int)0xFF000000) | ((int)r[i] << 16) | ((int)g[i] << 8) | (int)b[i];
            return pal;
        }

        /// <summary>Blu notte, verde acqua, azzurro, bianco: la cascata delle versioni fino alla 0.3.8.</summary>
        private static int[] Classic()
        {
            var stops = new (double p, byte r, byte g, byte b)[] { (0, 6, 41, 58), (0.45, 18, 92, 110), (0.7, 70, 190, 210), (0.88, 142, 235, 245), (1, 255, 255, 255) };
            var pal = new int[256];
            for (int i = 0; i < 256; i++)
            {
                double x = i / 255.0;
                int k = 0;
                while (k < stops.Length - 2 && x > stops[k + 1].p) k++;
                var a = stops[k]; var c = stops[k + 1];
                double t = Math.Clamp((x - a.p) / (c.p - a.p), 0, 1);
                byte rr = (byte)(a.r + (c.r - a.r) * t), gg = (byte)(a.g + (c.g - a.g) * t), bb = (byte)(a.b + (c.b - a.b) * t);
                pal[i] = unchecked((int)0xFF000000) | (rr << 16) | (gg << 8) | bb;
            }
            return pal;
        }
    }
}
