// IP-TRX-CTRL 0.6.0 - traduzione dell'interfaccia con il metodo di YA-NEC (stesso sistema di YA-MS, E-LAYER ANALYZER, LIVETROPOVHF e
// YAEC, le stesse 37 lingue). Richiesta di KR4RLU nella segnalazione #2, decisione di IC8TEM del 23/12/2026: «la traduzione inglese la
// facciamo noi con il metodo di YA-NEC», tutte le 37 lingue subito.
//  - L'italiano è la lingua di partenza: le chiavi sono i testi italiani, scritti nel codice come sempre (per chi usa l'italiano non cambia nulla).
//  - File di traduzione <codice>.txt (UTF-8), una voce per riga: <chiave italiana><TAB><traduzione>. Le righe che iniziano con # sono
//    commenti; in tutte e due le colonne i due caratteri \n indicano un a capo. I segnaposto {0}, {1}… restano uguali.
//  - I file sono dentro il programma (risorse «lingue/<codice>.txt»: l'eseguibile è un file unico). Un file con lo stesso nome nella
//    cartella «lingue» accanto alle impostazioni (Windows %APPDATA%\IP-TRX-CTRL\lingue, Linux e macOS ~/.config/IP-TRX-CTRL/lingue) ha
//    la precedenza: così chi controlla una traduzione la corregge e la vede al riavvio, senza ricompilare.
//  - Voce mancante: si mostra l'inglese; in inglese, l'italiano (come YA-NEC dalla 1.3.0).
//  - In arabo, ebraico e urdu i termini tecnici restano in inglese (split, SWR, keying, PTT, CAT, skimmer…): decisione del piano 0.6.0.
// Le scritte si traducono da sole nel momento in cui una casella, un pulsante, un fumetto o un titolo le riceve (Installa), come in
// YA-NEC: non serve cambiare le migliaia di righe che scrivono i testi. I testi composti con numeri e nomi si traducono «a frammenti».
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace IpTrxCtrl.UI
{
    public static class Lang
    {
        public static string Code { get; private set; } = "it";

        // codice, nome nella lingua stessa (stesso ordine di YA-NEC)
        public static readonly string[][] Languages =
        {
            new[] { "it", "Italiano" },
            new[] { "en", "English" },
            new[] { "de", "Deutsch" },
            new[] { "fr", "Français" },
            new[] { "es", "Español" },
            new[] { "pt", "Português" },
            new[] { "pt-br", "Português (Brasil)" },
            new[] { "nl", "Nederlands" },
            new[] { "sv", "Svenska" },
            new[] { "nb", "Norsk (bokmål)" },
            new[] { "da", "Dansk" },
            new[] { "is", "Íslenska" },
            new[] { "et", "Eesti" },
            new[] { "lv", "Latviešu" },
            new[] { "lt", "Lietuvių" },
            new[] { "pl", "Polski" },
            new[] { "cs", "Čeština" },
            new[] { "sk", "Slovenčina" },
            new[] { "sl", "Slovenščina" },   // 24/12/2026: chiesta da IC8TEM per S55OO
            new[] { "hu", "Magyar" },
            new[] { "ro", "Română" },
            new[] { "el", "Ελληνικά" },
            new[] { "ru", "Русский" },
            new[] { "uk", "Українська" },
            new[] { "tr", "Türkçe" },
            new[] { "af", "Afrikaans" },
            new[] { "ar", "العربية" },
            new[] { "he", "עברית" },
            new[] { "ur", "اردو" },
            new[] { "hi", "हिन्दी" },
            new[] { "bn", "বাংলা" },
            new[] { "id", "Bahasa Indonesia" },
            new[] { "tl", "Tagalog" },
            new[] { "zh", "中文 (简体)" },
            new[] { "zh-tw", "中文 (繁體)" },
            new[] { "th", "ไทย" },
            new[] { "ja", "日本語" },
            new[] { "ko", "한국어" },
        };

        /// <summary>Nomi delle lingue per il menu delle Impostazioni.</summary>
        public static string[] Names
        {
            get
            {
                var n = new string[Languages.Length];
                for (int i = 0; i < n.Length; i++) n[i] = Languages[i][1];
                return n;
            }
        }

        public static int IndexOf(string? code)
        {
            for (int i = 0; i < Languages.Length; i++) if (string.Equals(Languages[i][0], code, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        static string? Canonical(string? code) { int i = IndexOf(code?.Trim()); return i < 0 ? null : Languages[i][0]; }

        // il dizionario si sostituisce per intero (lettura sicura anche dai thread secondari)
        static Dictionary<string, string> map = new(StringComparer.Ordinal);
        static HashSet<string> valori = new(StringComparer.Ordinal);
        static KeyValuePair<string, string>[] frammenti = Array.Empty<KeyValuePair<string, string>>();
        static ConcurrentDictionary<string, string?> cacheFr = new(StringComparer.Ordinal);

        /// <summary>
        /// Lingua all'avvio: quella salvata nelle impostazioni; se non è mai stata scelta, quella del sistema se è tra le 38.
        /// Altrimenti l'inglese per una installazione nuova (come YA-NEC) e l'italiano per chi aggiorna da una versione precedente.
        /// </summary>
        public static void Init(string? saved, bool existingInstall)
        {
            // Claude (miglioria di mia iniziativa): chi aggiorna e ha il sistema in una lingua non prevista resta in italiano come prima,
            // invece di trovarsi il programma in inglese all'improvviso.
            string code = Canonical(saved) ?? Canonical(SystemLanguage()) ?? (existingInstall ? "it" : "en");
            Load(code);
        }

        /// <summary>
        /// Lingua del sistema operativo. Il programma è compilato con InvariantGlobalization (niente ICU su Linux e Raspberry Pi),
        /// quindi CultureInfo.CurrentUICulture non la dice: si chiede al sistema.
        /// </summary>
        public static string? SystemLanguage()
        {
            string? name = null;
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    var sb = new StringBuilder(85);
                    if (GetUserDefaultLocaleName(sb, sb.Capacity) > 0) name = sb.ToString();
                }
                else
                {
                    foreach (string v in new[] { "LC_ALL", "LC_MESSAGES", "LANG", "LANGUAGE" })
                    {
                        string? e = Environment.GetEnvironmentVariable(v);
                        if (!string.IsNullOrWhiteSpace(e) && e != "C" && e != "POSIX" && !e.StartsWith("C.", StringComparison.Ordinal)) { name = e.Split(':')[0]; break; }
                    }
                    // macOS: le app aperte dal Finder spesso non hanno LANG
                    if (name == null && OperatingSystem.IsMacOS())
                    {
                        var p = Process.Start(new ProcessStartInfo("defaults", "read -g AppleLocale") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
                        if (p != null) { name = p.StandardOutput.ReadToEnd().Trim(); p.WaitForExit(2000); }
                    }
                }
            }
            catch { }
            if (string.IsNullOrWhiteSpace(name)) return null;
            name = name.Split('.')[0].Split('@')[0].Replace('_', '-');   // it_IT.UTF-8 → it-IT
            string two = name.Split('-')[0].ToLowerInvariant();
            if (name.StartsWith("pt-BR", StringComparison.OrdinalIgnoreCase)) return "pt-br";
            if (two == "zh" && (name.Contains("TW") || name.Contains("HK") || name.Contains("MO") || name.Contains("Hant"))) return "zh-tw";
            if (two == "no" || two == "nn") return "nb";
            if (two == "fil") return "tl";
            return two;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetUserDefaultLocaleName(StringBuilder lpLocaleName, int cchLocaleName);

        /// <summary>Carica la lingua (per «it» nessun file: si usano le chiavi). Prima l'inglese, poi la lingua scelta.</summary>
        public static void Load(string? code)
        {
            code = Canonical(code) ?? "it";
            var m = new Dictionary<string, string>(StringComparer.Ordinal);
            if (code != "it")
                foreach (string c in code == "en" ? new[] { "en" } : new[] { "en", code })
                    foreach (string raw in ReadLines(c))
                    {
                        string l = raw.TrimEnd('\r').TrimStart('\uFEFF');
                        if (l.Length == 0 || l[0] == '#') continue;
                        int tab = l.IndexOf('\t');
                        if (tab <= 0) continue;
                        string key = Unescape(l.Substring(0, tab)), val = Unescape(l.Substring(tab + 1));
                        if (val.Trim().Length == 0) continue;   // traduzione vuota: resta quella di prima
                        m[key] = val;
                    }
            map = m;
            valori = new HashSet<string>(m.Values, StringComparer.Ordinal);
            // frammenti = voci che nel codice si attaccano a numeri o ad altri testi (iniziano o finiscono con uno spazio o con ( ) : , ; · =)
            var fr = new List<KeyValuePair<string, string>>();
            foreach (var kv in m)
                if (kv.Key.Length >= 4 && kv.Value != kv.Key && (Bordo(kv.Key[0]) || Bordo(kv.Key[^1])) && ConLettere(kv.Key)) fr.Add(kv);
            fr.Sort((a, b) => b.Key.Length.CompareTo(a.Key.Length));
            frammenti = fr.ToArray();
            cacheFr = new ConcurrentDictionary<string, string?>(StringComparer.Ordinal);
            Code = code;
        }

        /// <summary>Righe del file della lingua: prima la cartella «lingue» accanto alle impostazioni, poi quello dentro il programma.</summary>
        static IEnumerable<string> ReadLines(string code)
        {
            string[]? lines = null;
            try
            {
                string f = Path.Combine(Core.AppSettings.Folder, "lingue", code + ".txt");
                if (File.Exists(f)) lines = File.ReadAllLines(f, Encoding.UTF8);
            }
            catch { }
            if (lines == null)
                try
                {
                    using var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("lingue/" + code + ".txt");
                    if (st != null)
                    {
                        using var rd = new StreamReader(st, Encoding.UTF8);
                        lines = rd.ReadToEnd().Split('\n');
                    }
                }
                catch { }
            return lines ?? Array.Empty<string>();
        }

        // la sequenza di due caratteri \n diventa un a capo
        public static string Unescape(string s) => s.Replace("\\n", "\n");
        public static string Escape(string s) => s.Replace("\r\n", "\n").Replace("\n", "\\n");

        public static bool Attiva => Code != "it" && map.Count > 0;

        /// <summary>Testo tradotto (o l'italiano se manca la traduzione).</summary>
        public static string T(string it)
        {
            if (string.IsNullOrEmpty(it)) return it;
            return map.TryGetValue(it, out var t) ? t : it;
        }

        /// <summary>Come T, ma un testo composto (numeri e pezzi noti) si traduce a frammenti.</summary>
        public static string TC(string it)
        {
            if (string.IsNullOrEmpty(it) || !Attiva) return it;
            if (map.TryGetValue(it, out var t)) return t;
            if (valori.Contains(it)) return it;
            return Frammenti(it) ?? it;
        }

        /// <summary>Testo tradotto con segnaposto {0}, {1}… Se la traduzione ha segnaposto sbagliati si usa l'italiano.</summary>
        public static string F(string it, params object[] args)
        {
            try { return string.Format(T(it), args); }
            catch (FormatException)
            {
                try { return string.Format(it, args); } catch (FormatException) { return it; }
            }
        }

        // Claude (miglioria di mia iniziativa): oltre ai bordi di YA-NEC anche il punto e le virgolette « », perché in IP-TRX-CTRL molte
        // frasi composte continuano dopo un punto (es. «… è collegato IK0NHT. Riprovo da solo tra 30 secondi.»)
        static readonly System.Text.RegularExpressions.Regex Separatori = new("(: | · |\n)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        static bool Bordo(char c) => c == ' ' || c == '(' || c == ')' || c == ':' || c == ',' || c == ';' || c == '·' || c == '=' || c == '\n'
                                     || c == '.' || c == '«' || c == '»';
        static bool ConLettere(string s) { int n = 0; foreach (char c in s) { if (char.IsLetter(c)) { if (++n >= 3) return true; } else n = 0; } return false; }

        /// <summary>Testo composto (frammenti di codice più numeri): sostituisce i frammenti noti, dal più lungo; null se non cambia nulla.</summary>
        public static string? Frammenti(string testo)
        {
            var fr = frammenti;
            if (fr.Length == 0 || testo.Length < 4 || testo.Length > 8000 || !ConLettere(testo)) return null;
            if (cacheFr.TryGetValue(testo, out var r)) return r;
            string t = testo;
            bool cambiato = false;
            // Claude (miglioria di mia iniziativa): prima i pezzi interi separati da «: », « · » o da un a capo che sono chiavi
            // (es. «Radio in rete: » + «la radio risponde, accesso in corso…», scritto da due parti diverse del codice)
            string[] pezzi = Separatori.Split(t);
            if (pezzi.Length > 1)
            {
                var sb = new StringBuilder(t.Length + 16);
                foreach (string pz in pezzi)
                    if (pz.Length > 0 && map.TryGetValue(pz, out var tp) && tp != pz) { sb.Append('\u0001').Append(tp).Append('\u0002'); cambiato = true; }
                    else sb.Append(pz);
                t = sb.ToString();
            }
            // le parti già tradotte non si toccano più: si segnano con \u0001 … \u0002 e si tolgono alla fine
            foreach (var kv in fr)
            {
                if (kv.Key.Length > t.Length) continue;
                int i = t.IndexOf(kv.Key, StringComparison.Ordinal);
                while (i >= 0)
                {
                    int a = t.LastIndexOf('\u0001', i), b = t.LastIndexOf('\u0002', i);
                    // solo parole intere, e non dentro una parte già tradotta (come YA-NEC 1.10.4)
                    bool dentro = a > b
                        || (char.IsLetter(kv.Key[0]) && i > 0 && char.IsLetter(t[i - 1]))
                        || (char.IsLetter(kv.Key[^1]) && i + kv.Key.Length < t.Length && char.IsLetter(t[i + kv.Key.Length]));
                    if (dentro) { i = t.IndexOf(kv.Key, i + 1, StringComparison.Ordinal); continue; }
                    string v = "\u0001" + kv.Value + "\u0002";
                    t = t.Substring(0, i) + v + t.Substring(i + kv.Key.Length);
                    cambiato = true;
                    i = t.IndexOf(kv.Key, i + v.Length, StringComparison.Ordinal);
                }
            }
            r = cambiato ? t.Replace("\u0001", "").Replace("\u0002", "") : null;
            if (cacheFr.Count < 50000) cacheFr[testo] = r;
            return r;
        }

        // ------------------------------------------------------------------------------------------------
        // Traduzione automatica delle scritte (come YA-NEC): ogni testo che arriva a una casella, un pulsante, un fumetto o un titolo,
        // se è una chiave del file della lingua, viene sostituito dalla traduzione.
        [ThreadStatic] static bool inTraduzione;
        static bool installata;
        static readonly ConditionalWeakTable<AvaloniaObject, object?> esclusi = new();

        public static void Installa()
        {
            if (installata) return;
            installata = true;
            Aggancia<TextBlock>(TextBlock.TextProperty.Changed, (t, v) => Sostituisci(t, TextBlock.TextProperty, v as string));
            Aggancia<ContentControl>(ContentControl.ContentProperty.Changed, (c, v) =>
            {
                if (v is string s && c is not Window) Sostituisci(c, ContentControl.ContentProperty, s);
            });
            Aggancia<HeaderedContentControl>(HeaderedContentControl.HeaderProperty.Changed, (c, v) => { if (v is string s) Sostituisci(c, HeaderedContentControl.HeaderProperty, s); });
            Aggancia<HeaderedItemsControl>(HeaderedItemsControl.HeaderProperty.Changed, (c, v) => { if (v is string s) Sostituisci(c, HeaderedItemsControl.HeaderProperty, s); });
            Aggancia<Window>(Window.TitleProperty.Changed, (w, v) => Sostituisci(w, Window.TitleProperty, v as string));
            Aggancia<TextBox>(TextBox.WatermarkProperty.Changed, (t, v) => Sostituisci(t, TextBox.WatermarkProperty, v as string));
            Aggancia<ComboBox>(ComboBox.PlaceholderTextProperty.Changed, (c, v) => Sostituisci(c, ComboBox.PlaceholderTextProperty, v as string));
            Aggancia<Control>(ToolTip.TipProperty.Changed, (c, v) => { if (v is string s) Sostituisci(c, ToolTip.TipProperty, s); });
        }

        static void Aggancia<T>(IObservable<AvaloniaPropertyChangedEventArgs> evento, Action<T, object?> azione) where T : AvaloniaObject
            => evento.AddClassHandler<T>((o, e) => azione(o, e.NewValue));

        /// <summary>Controlli con testo dell'utente (nominativi, macro, registri, testo decodificato) che non si traducono.</summary>
        public static void NonTradurre(AvaloniaObject? o) { if (o != null && !esclusi.TryGetValue(o, out _)) esclusi.Add(o, null); }

        static void Sostituisci(AvaloniaObject o, AvaloniaProperty p, string? testo)
        {
            if (inTraduzione || string.IsNullOrEmpty(testo) || !Attiva || esclusi.TryGetValue(o, out _)) return;
            // i campi in cui si scrive (nominativo, macro, indirizzi) non si traducono mai
            if (o is TextBox && p != TextBox.WatermarkProperty) return;
            string? t;
            if (!map.TryGetValue(testo, out t)) t = valori.Contains(testo) ? null : Frammenti(testo);
            if (t == null || t == testo) return;
            inTraduzione = true;
            // SetCurrentValue e non SetValue: il testo tradotto non stacca il collegamento (binding) della scritta
            try { o.SetCurrentValue(p, t); }
            catch { }
            finally { inTraduzione = false; }
        }
    }
}
